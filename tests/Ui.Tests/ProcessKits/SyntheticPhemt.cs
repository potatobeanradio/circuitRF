// brief-pk-8 R-pk8-1 — the example process kit's transistor, as a device whose equations are known: a 4 × 50 µm pHEMT of
// the invented GaAs process. Its "measurements" are circuitRF simulating it — DC-IV and multi-bias S-parameters written as
// multi-bias MDIF, and a power sweep at one load written as a scalar .sat — so a fit to them has a right answer. Every
// value is invented (brief-pk-0 S1).

using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Core.Tests.Composed;
using CircuitRF.Design.Circuit;
using CircuitRF.Design.Modeling;
using CircuitRF.Engine;
using RfCore.Data;
using Xunit;

namespace CircuitRF.Ui.Tests.ProcessKits;

public static class SyntheticPhemt
{
    /// <summary>The measured size: fingers and unit width.</summary>
    public const int N0 = 4;
    public const string UnitWidth = "50 um";

    public const string Note = "Synthetic: simulated by circuitRF from a known device (an SDD inside the classic single-shell network), not measured.";

    /// <summary>The core's constants, in <see cref="ComposedTestModels"/>' equations: about 200 mA/mm at Vgs = 0, pinch-off
    /// near −0.9 V, a knee near 1 V, a Schottky gate turning on near 0.7 V, and 0.2 pF of gate capacitance.</summary>
    public static readonly (string Name, double Value)[] Core =
    [
        ("beta", 0.05), ("Vto", -0.9), ("Vs", 0.1), ("lambda", 0.04), ("alpha", 2.2),
        ("Isg", 2e-13), ("Vtg", 0.04),
        ("C0", 0.2e-12), ("C1", 0.025e-12), ("Cx", 0.02e-12), ("Cd", 0.04e-12), ("Cy", 0.015e-12),
    ];

    /// <summary>The classic single-shell network's values (its stock variable names).</summary>
    public static readonly (string Name, double Value)[] Network =
    [
        ("Cpg", 15e-15), ("Cpd", 25e-15), ("Cpgd", 3e-15), ("Lg", 30e-12), ("Ld", 35e-12), ("Ls", 6e-12),
        ("Rg", 1.8), ("Rd", 2.5), ("Rs", 1.1),
    ];

    // ── The grids ─────────────────────────────────────────────────────────────

    public static readonly double[] DcVgs = [-3.0, -2.5, -2.0, -1.6, -1.2, -1.0, -0.9, -0.8, -0.7, -0.6, -0.5, -0.4, -0.3, -0.2, -0.1, 0.0, 0.2, 0.4, 0.6, 0.7, 0.8, 0.9, 1.0];
    public static readonly double[] DcVds = [0, 0.25, 0.5, 0.75, 1, 1.5, 2, 3, 4, 5, 6, 7, 8, 10, 12, 14];
    public static readonly double[] SVgs = [-0.8, -0.6, -0.45, -0.3, -0.1, 0.1];
    public static readonly double[] SVds = [0.5, 1, 2, 3, 5, 7];
    public static readonly double[] Freqs = [.. new[] { 1, 2, 4, 6, 8, 10, 12, 14, 16, 18, 20, 25, 30, 35, 40 }.Select(g => g * 1e9)];

    /// <summary>The power sweep: 10 GHz at Vgs −0.45 V, Vds 5 V, from a 50 Ω source into a load away from 50 Ω, its second
    /// harmonic on a stated reactive termination, every higher harmonic shorted.</summary>
    public const double F0 = 10e9, SweepVgs = -0.45, SweepVds = 5;
    public static readonly Complex LoadZ = new(45, 25);
    public static readonly Complex Load2Gamma = Complex.FromPolarCoordinates(0.85, -150 * Math.PI / 180);
    public static readonly double[] SweepPin = [.. Enumerable.Range(0, 29).Select(k => -10.0 + k)];

    // ── The device ────────────────────────────────────────────────────────────

    private static string R(double v) => v.ToString("R", CultureInfo.InvariantCulture);
    private static string Sdd(string eq) => Regex.Replace(Regex.Replace(eq, @"\bvgs\b", "_v1"), @"\bvds\b", "_v2");

    /// <summary>The constants as globals, and the device as a cell <c>phemt (G D S)</c>.</summary>
    public static string Definitions()
    {
        var sb = new StringBuilder();
        foreach (var (n, v) in Core.Concat(Network)) sb.Append($"{n} = {R(v)}\n");
        sb.Append("define phemt (G D S)\n");
        sb.Append("C:C1 G S C=Cpg\nC:C2 D S C=Cpd\nC:C3 G D C=Cpgd\nL:L1 G n1 L=Lg\nL:L2 D n2 L=Ld\nL:L3 S n3 L=Ls\n");
        sb.Append("R:R1 n1 gi R=Rg\nR:R2 n2 di R=Rd\nR:R3 n3 si R=Rs\n");
        sb.Append($"SDD:core gi si di si I[1,0]=({Sdd(ComposedTestModels.IgGsEq)})+({Sdd(ComposedTestModels.IgGdEq)}) " +
                  $"I[2,0]=({Sdd(ComposedTestModels.IdEq)})-({Sdd(ComposedTestModels.IgGdEq)}) " +
                  $"I[1,1]={Sdd(ComposedTestModels.QgEq)} I[2,1]={Sdd(ComposedTestModels.QdEq)}\n");
        return sb.Append("end\n").ToString();
    }

    public sealed record Point(double Vgs, double Vds, double Ig, double Id);

    private static (double Ig, double Id) SolveDc(string cnl)
    {
        var (lib, tb) = new CnlReader().Read(cnl);
        using var nl = new Elaborator(lib).Elaborate(tb);
        var dc = NonlinearDcEngine.Run(nl);
        Assert.True(dc.Converged, $"the truth's DC solve did not converge\n{cnl}");
        return (dc.ProbeCurrents["IPG"], dc.ProbeCurrents["IPD"]);
    }

    public static IReadOnlyList<Point> Dc() =>
    [
        .. from d in DcVds from g in DcVgs
           let s = SolveDc(Definitions() + $"Vdc:VG vg 0 V={R(g)}\nIProbe:IPG vg g\nphemt:X1 g d 0\nIProbe:IPD vd d\nVdc:VD vd 0 V={R(d)}\n")
           select new Point(g, d, s.Ig, s.Id),
    ];

    /// <summary>S (50 Ω) at the device's terminals at each bias, through ideal tees.</summary>
    public static IReadOnlyList<(Point Bias, Complex[,] S)> SParams()
    {
        var list = new List<(Point, Complex[,])>();
        foreach (double g in SVgs)
            foreach (double d in SVds)
            {
                string cnl = Definitions() + "phemt:X1 g d 0\n" +
                    $"Vdc:VG vg 0 V={R(g)}\nIProbe:IPG vg lg\nL:LG lg g L=1\nC:CG pa g C=1\nPort:P1 pa 0 Num=1 Z=50 Ohm\n" +
                    $"Vdc:VD vd 0 V={R(d)}\nIProbe:IPD vd ld\nL:LD ld d L=1\nC:CD pb d C=1\nPort:P2 pb 0 Num=2 Z=50 Ohm\n";
                var dc = SolveDc(cnl);
                var (lib, tb) = new CnlReader().Read(cnl);
                using var nl = new Elaborator(lib).Elaborate(tb);
                var sp = SParameterEngine.Run(nl, Freqs)["S"];
                var m = new Complex[Freqs.Length, 4];
                for (int k = 0; k < Freqs.Length; k++)
                    for (int i = 0; i < 2; i++)
                        for (int j = 0; j < 2; j++)
                            m[k, 2 * i + j] = (Complex)sp[k, i, j];
                list.Add((new Point(g, d, dc.Ig, dc.Id), m));
            }
        return list;
    }

    /// <summary>The conditions of the power sweep, as validation states them.</summary>
    public static LargeSignalConditions SweepConditions => new()
    {
        Measurement = LargeSignalMeasurement.PowerSweep, FrequencyHz = F0, Vgs = SweepVgs, Vds = SweepVds, SourceZ = 50, LoadZ = LoadZ,
        LoadHarmonics = [Z(Load2Gamma)], SourceHarmonics = [50],
    };

    private static Complex Z(Complex g) => 50 * (1 + g) / (1 - g);
    private static Complex Gamma(Complex z) => (z - 50) / (z + 50);

    /// <summary>The power sweep: validation's own bench (<see cref="ValidationBench.PowerSweep"/>) with the known device in
    /// the model's place, so the comparison is between two devices on one bench.</summary>
    public static (double[] Pout, double[] Id, double[] Ig, double[] Pdc) PowerSweep(string workDir)
    {
        string cnl = Definitions() + ValidationBench.PowerSweep("sweep", "phemt:X1 gx dx 0\n", 25, SweepConditions, SweepPin, 5);
        var r = CircuitEvaluation.Evaluate(PreparedCircuit.FromText(cnl, workDir, workDir), new CircuitEvaluationRequest { Measurements = false });
        Assert.True(r.Status == RunStatus.Success, r.StatusMessage);
        var ds = r.Results.First(x => x.Data.Contains("V")).Data;
        var (pout, _, id, ig, pdc) = ModelValidation.Powers(ds, 1);
        return (pout, id, ig, pdc);
    }

    // ── The files, as a foundry delivers them ─────────────────────────────────

    private static string E(double v) => v.ToString("0.000000E+00", CultureInfo.InvariantCulture);
    private static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>DC-IV as multi-bias MDIF: one DCIV block per drain voltage, the gate swept down each.</summary>
    public static string DcMdif(IReadOnlyList<Point> points)
    {
        var sb = new StringBuilder($"! FET-A 4x50 um DC-IV at 25 C, device plane\n! {Note}\n");
        foreach (var block in points.GroupBy(p => p.Vds))
        {
            sb.Append($"VAR vd(real) = {F(block.Key)}\nBEGIN DCIV\n% vg(real) id(real) ig(real)\n");
            foreach (var p in block) sb.Append($"{F(p.Vgs)}\t{E(p.Id)}\t{E(p.Ig)}\n");
            sb.Append("END\n");
        }
        return sb.ToString();
    }

    /// <summary>Multi-bias S-parameters as MDIF: one ACDATA block per bias, its currents stated.</summary>
    public static string SMdif(IReadOnlyList<(Point Bias, Complex[,] S)> sets)
    {
        var sb = new StringBuilder($"! FET-A 4x50 um S-parameters at 25 C, device plane\n! {Note}\n");
        string G(double v) => v.ToString("G10", CultureInfo.InvariantCulture);
        foreach (var (b, s) in sets)
        {
            sb.Append($"VAR VGS(real) = {F(b.Vgs)}\nVAR VDS(real) = {F(b.Vds)}\n");
            sb.Append($"!IDS= {G(1e3 * b.Id)} mA; IGS= {G(1e3 * b.Ig)} mA\n");
            sb.Append("BEGIN ACDATA\n# GHZ S RI R 50\n% F n11x n11y n21x n21y n12x n12y n22x n22y\n");
            for (int k = 0; k < Freqs.Length; k++)
            {
                sb.Append(G(Freqs[k] / 1e9));
                foreach (int ij in new[] { 0, 2, 1, 3 })
                    sb.Append('\t').Append(G(s[k, ij].Real)).Append('\t').Append(G(s[k, ij].Imaginary));
                sb.Append('\n');
            }
            sb.Append("END\n");
        }
        return sb.ToString();
    }

    /// <summary>The power sweep as a scalar <c>.sat</c>: the header states the frequency, both terminations at f0 and 2f0 and
    /// the reference plane; one row per drive level, its Pin the available power at the device.</summary>
    public static string Sat(double[] pout, double[] id, double[] ig, double[] pdc)
    {
        static string P(Complex g) => FormattableString.Invariant($"{g.Magnitude:0.000}<{g.Phase * 180 / Math.PI:0.0}(deg)");
        static string Zs(Complex z) => FormattableString.Invariant($"{z.Real:0.00} {(z.Imaginary < 0 ? "-" : "+")} j{Math.Abs(z.Imaginary):0.00}");
        var gl = Gamma(LoadZ);
        var sb = new StringBuilder();
        sb.Append($"! {Note}\n");
        sb.Append("! Device: FET-A 4x50 um\n");
        sb.Append("! Frequency: 10 GHz\n");
        sb.Append("! Char.Impedances = Source: 50 + 0j Ohm   Load: 50 + 0j Ohm\n");
        sb.Append("! Load Frequencies = F0: 10 GHz   F1: 20 GHz\n");
        sb.Append($"! Load Impedances (Polar) = F0: {P(gl)}  F1: {P(Load2Gamma)}\n");
        sb.Append($"! Load Impedances = F0: {Zs(LoadZ)}  F1: {Zs(Z(Load2Gamma))}\n");
        sb.Append("! Source Frequencies = F0: 10 GHz   F1: 20 GHz\n");
        sb.Append("! Source Impedances (Polar) = F0: 0.000<0.0(deg)  F1: 0.000<0.0(deg)\n");
        sb.Append("! Source Impedances = F0: 50.00 + j0.00  F1: 50.00 + j0.00\n");
        sb.Append("! Reference Plane = DUT\n");
        sb.Append("! --------------------------------------------------------\n");
        sb.Append("! TITLES:  V1[V]  V2[V]  I1[uA]  I2[mA]  Pin[dBm]  Pout[dBm]  Gain[dB]  PAEff[%]  Psource[dBm]  |GL@F0|  PhiL@F0[deg]  |GL@F1|  PhiL@F1[deg]  OutEff[%]\n");
        sb.Append("! --------------------------------------------------------\n");
        for (int k = 0; k < SweepPin.Length; k++)
        {
            double pin = SweepPin[k], poutDbm = 10 * Math.Log10(1e3 * pout[k]);
            double pae = 100 * (pout[k] - 1e-3 * Math.Pow(10, pin / 10)) / pdc[k], de = 100 * pout[k] / pdc[k];
            double[] row = [SweepVgs, SweepVds, 1e6 * ig[k], 1e3 * id[k], pin, poutDbm, poutDbm - pin, pae, pin,
                            gl.Magnitude, gl.Phase * 180 / Math.PI, Load2Gamma.Magnitude, Load2Gamma.Phase * 180 / Math.PI, de];
            sb.Append(string.Join("  ", row.Select(v => v.ToString("G6", CultureInfo.InvariantCulture)))).Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>Writes the three measurement files into <paramref name="dir"/> and returns their names.</summary>
    public static (string Dc, string S, string Sweep) WriteMeasurements(string dir)
    {
        Directory.CreateDirectory(dir);
        const string dc = "fet-a_4x50_dciv.mdf", s = "fet-a_4x50_s.mdf", sweep = "fet-a_4x50_10GHz.sat";
        File.WriteAllText(Path.Combine(dir, dc), DcMdif(Dc()));
        File.WriteAllText(Path.Combine(dir, s), SMdif(SParams()));
        var (pout, id, ig, pdc) = PowerSweep(dir);
        File.WriteAllText(Path.Combine(dir, sweep), Sat(pout, id, ig, pdc));
        return (dc, s, sweep);
    }
}
