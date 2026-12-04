using System.Globalization;
using System.Numerics;
using CircuitRF.Core.Elaboration;
using CircuitRF.Diagnostics;
using RfCore.Data;

namespace CircuitRF.Engine.HarmonicBalance;

/// <summary>
/// S-parameters under drive (<c>SParams=yes</c> on an HB analysis): the circuit's ports, linearised about the converged
/// periodic steady state. The solve is the WSProbe's conversion-matrix solve (<see cref="HbSmallSignal.SolveRange"/>) with
/// a different geometry: a unit current into every port node, read as every port node's voltage. The HB linear partition
/// already holds each port's termination (a Port or Term's <c>1/Z</c>, a P1Tone's band <c>Z_Port</c>), so that current is
/// exactly the S-parameter engine's Norton injection of a unit incident power wave, and the Kurokawa read of the port
/// voltages gives <c>S</c> referred to the termination each port presents at <c>ssfreq</c>.
/// </summary>
internal static class HbPortS
{
    /// <summary>One port: its number, instance, nodes and the reference impedance it presents over the whole grid.</summary>
    internal sealed record Port(int Num, string Label, int Plus, int Minus, Complex Z0);

    /// <summary>
    /// The ports, ordered by number as <see cref="SParameterEngine.CircuitPorts"/> orders them, each with its one Z0 over
    /// <paramref name="gridHz"/>. Refuses no port, a Re Z ≤ 0 at a grid point, and a band impedance that changes across
    /// the grid.
    /// </summary>
    internal static Port[] Ports(ElaboratedNetlist nl, double[] gridHz)
    {
        var all = HbNoise.CircuitPorts(nl).OrderBy(p => p.Num).ToArray();
        if (all.Length == 0) throw new InvalidOperationException(HbPortSDiagnostics.NoPorts().Render());
        var ports = new Port[all.Length];
        for (int i = 0; i < all.Length; i++)
        {
            var p = all[i];
            Complex z0 = Complex.NaN;
            foreach (double hz in gridHz)
            {
                var z = p.Z(2.0 * Math.PI * hz);
                if (!(z.Real > 0) || !double.IsFinite(z.Real) || !double.IsFinite(z.Imaginary))
                    throw new InvalidOperationException(HbPortSDiagnostics.PortZNotPositive(p.Label, z, hz).Render());
                if (Complex.IsNaN(z0)) z0 = z;
                else if (z != z0)
                    throw new InvalidOperationException(HbPortSDiagnostics.PortZVaries(p.Label).Render());
            }
            ports[i] = new Port(p.Num, p.Label, p.Plus, p.Minus, z0);
        }
        return ports;
    }

    /// <summary>The distinct non-ground port nodes, injected and read at their own rows, with nothing negated.</summary>
    internal static int[] Nodes(Port[] ports) =>
        [.. ports.SelectMany(p => new[] { p.Plus, p.Minus }).Where(n => n > 0).Distinct()];

    /// <summary>The cache geometry of <see cref="Nodes"/>: a node's MNA row is <c>node − 1</c>.</summary>
    internal static HbSmallSignalCache.ProbeGeometry Geometry(int[] nodes)
    {
        var rows = nodes.Select(n => n - 1).ToArray();
        return new HbSmallSignalCache.ProbeGeometry(rows, new bool[rows.Length], rows);
    }

    /// <summary>
    /// <c>S</c> at one <c>ssfreq</c> from the node transimpedances <paramref name="w"/> (<c>w[p, c]</c>: the voltage at
    /// node <c>c</c> per unit current into node <c>p</c>). Ports are formed by incidence, <c>+1</c> at the + node and
    /// <c>−1</c> at the − node, so a differential port needs nothing extra; then the Kurokawa read of
    /// <see cref="SParameterEngine"/>'s wave path: <c>a_j = 1</c> is the Norton current <c>2√Re Z0_j / Z0_j</c>,
    /// <c>I_k = I_inj·δ_kj − V_k/Z0_k</c> and <c>b_k = (V_k − Z0_k*·I_k) / (2√Re Z0_k)</c>.
    /// </summary>
    internal static Complex[,] SFrom(Complex[,] w, Port[] ports, int[] nodes)
    {
        int n = ports.Length;
        var s = new Complex[n, n];
        int Row(int node) => node > 0 ? Array.IndexOf(nodes, node) : -1;
        for (int j = 0; j < n; j++)
        {
            Complex iInj = 2.0 * Math.Sqrt(ports[j].Z0.Real) / ports[j].Z0;
            int jp = Row(ports[j].Plus), jm = Row(ports[j].Minus);
            for (int k = 0; k < n; k++)
            {
                int kp = Row(ports[k].Plus), km = Row(ports[k].Minus);
                Complex At(int p, int c) => p < 0 || c < 0 ? Complex.Zero : w[p, c];
                Complex zkj = At(jp, kp) - At(jp, km) - At(jm, kp) + At(jm, km);
                Complex vk  = zkj * iInj;
                Complex ik  = (k == j ? iInj : Complex.Zero) - vk / ports[k].Z0;
                s[k, j] = (vk - Complex.Conjugate(ports[k].Z0) * ik) / (2.0 * Math.Sqrt(ports[k].Z0.Real));
            }
        }
        return s;
    }

    /// <summary>
    /// Adds <c>S</c> [ssfreq, i, j] and <c>Z0</c> [port] to <paramref name="ds"/>. The port axes carry the ports' own
    /// numbers, as the S-parameter engine's do; a NaN point (degenerate or singular) stays NaN.
    /// </summary>
    internal static void AddCubes(DataSet ds, Port[] ports, int[] nodes, double[] gridHz, Complex[][,] w)
    {
        int n = ports.Length;
        var vals = new Complex[gridHz.Length * n * n];
        for (int fi = 0; fi < gridHz.Length; fi++)
        {
            var s = SFrom(w[fi], ports, nodes);
            for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++) vals[(fi * n + i) * n + j] = s[i, j];
        }
        var nums = ports.Select(p => p.Num).ToArray();
        if (nums.Distinct().Count() != n) nums = [.. Enumerable.Range(1, n)];   // a number naming two ports cannot be looked up
        var portAxis = nums.Select(x => (double)x).ToArray();
        ds.Add("S", new DataCube([new Axis("ssfreq", (double[])gridHz.Clone(), "Hz"),
                                  new Axis("i", portAxis, "port"), new Axis("j", (double[])portAxis.Clone(), "port")], vals));
        ds.Add("Z0", DataSetBuilder.WithPortNumbers(DataSetBuilder.BuildZ0Cube([.. ports.Select(p => p.Z0)]), nums));
    }
}

/// <summary>S-parameters under drive's messages (<see cref="HbPortS"/>), as coded diagnostics.</summary>
public static class HbPortSDiagnostics
{
    private static string Ghz(double hz) => (hz / 1e9).ToString("G6", CultureInfo.InvariantCulture);

    /// <summary>SParams=yes with no small-signal sweep to read it at.</summary>
    public static Diagnostic NoSsSweep(string analysis) => Diagnostic.Create(
        "hb.sparams.no-ss-sweep", DiagnosticSeverity.Error,
        "HB '{analysis}' has SParams=yes but no small-signal sweep. S under drive is read at the small-signal " +
        "frequencies: add SSStart, SSStop and SSNpts (or SSStep).",
        ("analysis", analysis));

    /// <summary>No top-level port to take S between.</summary>
    public static Diagnostic NoPorts() => Diagnostic.Create(
        "hb.sparams.no-ports", DiagnosticSeverity.Error,
        "SParams=yes needs at least one top-level Port, Term or P1Tone; this design has none.");

    /// <summary>A port whose impedance has no positive real part at a grid point.</summary>
    public static Diagnostic PortZNotPositive(string instance, Complex z, double hz) => Diagnostic.Create(
        "hb.sparams.port-z-not-positive", DiagnosticSeverity.Error,
        "SParams=yes: port {instance} presents Z = {z} Ω at {f} GHz. A power wave needs Re Z > 0, and harmonic " +
        "balance stamps no termination for such a port. Give it a resistive part.",
        ("instance", instance), ("f", Ghz(hz)),
        ("z", $"{z.Real.ToString("G6", CultureInfo.InvariantCulture)}{(z.Imaginary < 0 ? "-" : "+")}j" +
              Math.Abs(z.Imaginary).ToString("G6", CultureInfo.InvariantCulture)));

    /// <summary>A P1Tone whose band impedance changes across the small-signal grid.</summary>
    public static Diagnostic PortZVaries(string instance) => Diagnostic.Create(
        "hb.sparams.port-z-varies", DiagnosticSeverity.Error,
        "SParams=yes: port {instance} presents a different band impedance at different points of the small-signal " +
        "grid, so S would have no single reference impedance there. Keep the grid inside one band, (n - 1/2)·f0 to " +
        "(n + 1/2)·f0.",
        ("instance", instance));

    /// <summary>Three or more tones.</summary>
    public static Diagnostic TonesUnsupported(int tones) => Diagnostic.Create(
        "hb.sparams.tones-unsupported", DiagnosticSeverity.Error,
        "S under drive supports one and two tones, as the small-signal sweep it runs on does; this analysis declares " +
        "{tones}.",
        ("tones", tones));

    /// <summary>The older two-tone grid path, reached only by a setting.</summary>
    public static Diagnostic TwoToneGridPath() => Diagnostic.Create(
        "hb.sparams.two-tone-grid-path", DiagnosticSeverity.Error,
        "S under drive runs on the mixing-lattice two-tone path, which is the default; this run was sent to the older " +
        "grid path by a setting. Clear HbTwoToneOnLattice=false to run it.");

    /// <summary>The conversion-matrix size refusal, under this feature's code.</summary>
    public static string TooLarge(int nc, int nInt, int sidebands) =>
        HbSmallSignal.TooLargeMessage(nc, nInt, sidebands).Replace("wsprobe.hb-ss-", "hb.sparams.", StringComparison.Ordinal);

    /// <summary>The key a degenerate small-signal frequency is reported once under.</summary>
    public const string DegenerateKey = "hb.sparams.degenerate-frequency";

    /// <summary>A small-signal frequency where the response mixes with its own image.</summary>
    public static Diagnostic Degenerate(double hz, string what) => Diagnostic.Create(
        DegenerateKey, DiagnosticSeverity.Warning,
        "HB S-parameters: the small-signal frequency {f} GHz is commensurate with {what} at order 2, so the response " +
        "there mixes with its own image and depends on the phase of the small wave relative to the drive. S is NaN " +
        "at that point. Offset the grid from it (for S22 at f0, read f0 + 1 MHz).",
        ("f", Ghz(hz)), ("what", what));

    /// <summary>The key a singular conversion matrix is reported once under.</summary>
    public const string SingularKey = "hb.sparams.singular-conversion-matrix";

    /// <summary>A singular conversion matrix at a small-signal frequency.</summary>
    public static Diagnostic Singular(double hz) => Diagnostic.Create(
        SingularKey, DiagnosticSeverity.Warning,
        "HB S-parameters: the conversion matrix is singular at {f} GHz, so S there is NaN. The linearised periodic " +
        "system has a pole at that frequency; read the neighbouring points.",
        ("f", Ghz(hz)));

    /// <summary>The notes the shared solve gives at a degenerate or singular point.</summary>
    internal static HbSmallSignal.SweepNotes Notes(string commensurateWith) => new(
        DegenerateKey, hz => Degenerate(hz, commensurateWith).Render(), SingularKey, hz => Singular(hz).Render());

    /// <summary>The key the unconverged-solve warning is reported once under.</summary>
    public const string UnconvergedKey = "hb.sparams.unconverged";

    /// <summary>S read on a harmonic-balance solve that did not converge.</summary>
    public static Diagnostic Unconverged() => Diagnostic.Create(
        UnconvergedKey, DiagnosticSeverity.Warning,
        "HB S-parameters were read on a harmonic-balance solve that did not converge: S describes that unconverged " +
        "waveform, not the circuit's.");

    /// <summary>
    /// Refuses, before anything is solved, an <c>SParams=yes</c> run with no port or with a port whose impedance has no
    /// positive real part on the small-signal grid — what <c>check</c> asks. A P1Tone is read as an S-parameter run reads
    /// it, at its fundamental band, because no tone context exists yet.
    /// </summary>
    public static void Validate(ElaboratedNetlist nl, HbAnalysisParams p)
    {
        if (p.SParams) _ = HbPortS.Ports(nl, p.SsGrid);
    }
}
