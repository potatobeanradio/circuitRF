using System.Globalization;
using System.Numerics;
using System.Text;
using CircuitRF.Core.Design;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Devices.External;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Expressions;
using RfCore;

namespace CircuitRF.Core.Netlist.Spice;

/// <summary>What <see cref="SpiceDeckWriter.Write"/> writes, and from what.</summary>
public sealed record SpiceDeckRequest
{
    /// <summary>The elaborated bench.</summary>
    public required ElaboratedNetlist Netlist { get; init; }
    /// <summary>The transient analysis the deck runs.</summary>
    public required TransientAnalysis Analysis { get; init; }
    /// <summary>The bench's name, for the header.</summary>
    public string BenchName { get; init; } = "";
    /// <summary>circuitRF's version, for the header.</summary>
    public string Version { get; init; } = "";
    /// <summary>The transient engine's fits, for <c>SpiceFit=yes</c> and <c>SnpAs=fit</c>.</summary>
    public ISpiceFitSource? Fits { get; init; }
    /// <summary>What converts an S-parameter block's file for <c>SnpAs=snp2le</c> (brief VCK-7).</summary>
    public ISnpModelSource? SnpModels { get; init; }
    /// <summary>A check: no file is converted, and <see cref="SpiceDeck.Touchstone"/> says which would be. The text is not a deck to run.</summary>
    public bool LookOnly { get; init; }
    public CancellationToken Cancel { get; init; }
    /// <summary>Compile a placed Verilog-A source to find its <c>.osdi</c>; false (a check) names the source and writes no
    /// path.</summary>
    public bool CompileVerilogA { get; init; } = true;
    /// <summary>brief VCK-4 — when set, the deck runs this AC analysis (<c>.op</c> then <c>.ac</c>) and <see cref="Analysis"/> only supplies the
    /// transient defaults the shared element writing reads; build it with <see cref="ForAc"/>.</summary>
    public AcAnalysis? Ac { get; init; }
    /// <summary>When set, the deck runs this DC analysis (<c>.op</c>), on <see cref="Ac"/>'s terms; build it with <see cref="ForDc"/>.</summary>
    public DcAnalysis? Dc { get; init; }
    /// <summary>When set, the deck runs this S-parameter analysis (<c>.sp</c>, and <c>.noise</c> with its noise on), on <see cref="Ac"/>'s terms; build
    /// it with <see cref="ForSParam"/>.</summary>
    public SParameterAnalysis? Sp { get; init; }

    /// <summary>The analysis the deck is for.</summary>
    public Analysis Target => (Analysis?)Ac ?? (Analysis?)Dc ?? (Analysis?)Sp ?? Analysis;
    /// <summary>The deck runs a transient: every source is written with its waveform. Any other is written with its DC value alone.</summary>
    public bool IsTransient => Target is TransientAnalysis;

    /// <summary>A request for <paramref name="ac"/> on <paramref name="netlist"/>.</summary>
    public static SpiceDeckRequest ForAc(ElaboratedNetlist netlist, AcAnalysis ac, string benchName = "", string version = "") => new()
    {
        Netlist = netlist, Analysis = new TransientAnalysis(ac.Name) { StopExpr = "1" }, Ac = ac, BenchName = benchName, Version = version,
    };

    /// <summary>A request for <paramref name="dc"/> on <paramref name="netlist"/>.</summary>
    public static SpiceDeckRequest ForDc(ElaboratedNetlist netlist, DcAnalysis dc, string benchName = "", string version = "") => new()
    {
        Netlist = netlist, Analysis = new TransientAnalysis(dc.Name) { StopExpr = "1" }, Dc = dc, BenchName = benchName, Version = version,
    };

    /// <summary>A request for <paramref name="sp"/> on <paramref name="netlist"/>.</summary>
    public static SpiceDeckRequest ForSParam(ElaboratedNetlist netlist, SParameterAnalysis sp, string benchName = "", string version = "") => new()
    {
        Netlist = netlist, Analysis = new TransientAnalysis(sp.Name) { StopExpr = "1" }, Sp = sp, BenchName = benchName, Version = version,
    };
}

/// <summary>One element the translation refused, with the reason.</summary>
public sealed record SpiceRefusal(string Instance, string Type, string Reason)
{
    public string Message => Type.Length == 0 ? $"{Instance}: {Reason}" : $"{Instance} ({Type}): {Reason}";
    public override string ToString() => Message;
}

/// <summary>One line written as the dialect's lossy line under <c>SpiceLines=rlgc</c>: its fit and how far it drifts.</summary>
/// <param name="Element">TXL or CPL.</param>
/// <param name="Rlgc">TXL: R, L, G, C over the whole line. CPL: the self terms (11 = 22).</param>
/// <param name="Mutual">CPL only: the mutual terms (12), R and G zero.</param>
public sealed record SpiceLineReport(string Instance, string Element, double FitHz, double MaxDeltaS, double AtHz,
                                     double LoHz, double HiHz, SpiceRlgc Rlgc, SpiceRlgc? Mutual)
{
    public string Sentence => string.Format(CultureInfo.InvariantCulture,
        "ngspice ran {0} as a {1} fitted at {2}; largest |ΔS| {3:G3} at {4}", Instance, Element, SpiceDeckWriter.Hz(FitHz), MaxDeltaS,
        SpiceDeckWriter.Hz(AtHz));
}

/// <summary>A deck: its text (null when anything was refused), its names, and what it says about itself.</summary>
public sealed class SpiceDeck
{
    public string? Text { get; init; }
    public required SpiceNameMap Names { get; init; }
    public IReadOnlyList<SpiceRefusal> Refusals { get; init; } = [];
    /// <summary>Lines written as TXL or CPL (<c>SpiceLines=rlgc</c>), each with its largest |ΔS| — the run's notes.</summary>
    public IReadOnlyList<SpiceLineReport> Lines { get; init; } = [];
    /// <summary>Elements written as circuitRF's fit (<c>SpiceFit=yes</c>), each with its note — the run's notes.</summary>
    public IReadOnlyList<(string Instance, string Sentence)> Fits { get; init; } = [];
    /// <summary>snp2le's models the deck includes, which go beside it.</summary>
    public IReadOnlyList<DeckInclude> Includes { get; init; } = [];
    /// <summary>The files the deck reads by name, which go beside it: Touchstone files as they are (<c>SnpAs=file</c>) and compiled Verilog-A.</summary>
    public IReadOnlyList<DeckFile> Files { get; init; } = [];
    /// <summary>With an S-parameter analysis, the frequencies its <c>.sp</c> lines run, in the order the lines are written: a list no one line can
    /// say is several. Each noise output is one <c>.noise</c> per entry too.</summary>
    public IReadOnlyList<double[]> SweepPieces { get; init; } = [];
    /// <summary>The noise outputs of an S-parameter analysis with its noise on, in the order their <c>.noise</c> lines are written.</summary>
    public IReadOnlyList<string> NoiseTags { get; init; } = [];
    /// <summary>How each S-parameter block was written, a refused deck's included.</summary>
    public IReadOnlyList<SnpUse> Touchstone { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];
    /// <summary>Every vector the deck saves, as the dialect names it, and the circuitRF net or probe it is.</summary>
    public IReadOnlyList<(string Vector, string CircuitRf)> Saved { get; init; } = [];
    /// <summary>The nets and probes among <see cref="Saved"/> that are inside a SPICE part given to ngspice as it is, by their
    /// circuitRF names: one ngspice does not report is left out of the results.</summary>
    public IReadOnlySet<string> Inner { get; init; } = new HashSet<string>();
    /// <summary>ngspice's compatibility mode for the files the deck includes (<c>ngbehavior</c>), or null for none. Its own dialect's
    /// files read the same in it.</summary>
    public string? Compatibility { get; init; }
    /// <summary>The placed SPICE parts the deck includes as their files, by instance path.</summary>
    public IReadOnlyList<string> PassedThrough { get; init; } = [];

    /// <summary>ngspice's own name for a net (or, with <c>i(v.</c>, a probe) inside a part of <see cref="PassedThrough"/>; null for one of
    /// the deck's.</summary>
    public string? InnerNet(string net, string kind = "v(") => InnerNet(Names, PassedThrough, net, kind);

    internal static string? InnerNet(SpiceNameMap names, IReadOnlyList<string> under, string net, string kind)
    {
        string? path = under.FirstOrDefault(p => net.StartsWith(p + ".", StringComparison.Ordinal));
        return path is null ? null : $"{kind}{names.Instance(path, 'X')}.{net[(path.Length + 1)..]})".ToLowerInvariant();
    }

    /// <summary>True when the deck was written.</summary>
    public bool Ok => Text is not null;
}

/// <summary>
/// Writes an elaborated bench with a transient analysis as one flat deck in the SPICE dialect (docs/design/transient.md §9.2,
/// brief TRN-6). <b>Exact or refused (D7):</b> every element is written with the same meaning or refused by name with its
/// reason; every refusal is collected before anything is written, and nothing is written when there is one. The approximate
/// translations — lossy lines as the dialect's TXL/CPL (<c>SpiceLines=rlgc</c>) and frequency-defined elements as circuitRF's
/// own fit (<c>SpiceFit=yes</c>) — are written only when asked for, and each is reported.
///
/// <para><b>The only writer of the dialect in circuitRF.</b> The CLI's <c>netlist -o x.cir</c>, MCP's <c>netlist</c> and
/// <c>check</c>'s <c>check.tran.untranslatable</c> all come here, and so does <c>snp --fit -o x.cir</c>'s subcircuit
/// (<see cref="WriteSubcircuit"/>); a source scan holds that shut.</para>
/// </summary>
public static class SpiceDeckWriter
{
    /// <summary>The file extension a deck is written with.</summary>
    public const string Extension = ".cir";

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>The first of <see cref="SpiceDeck.NoiseTags"/>: a 1 Ω resistor at 27 °C, whose known density tells the order of the noise plots.</summary>
    public const string NoiseMark = "mark";

    /// <summary>The mode included SPICE files are read in (<see cref="SpiceDeck.Compatibility"/>).</summary>
    public const string Compatibility = "ps";

    internal static string N(double v) => v.ToString("R", Inv);

    /// <summary>
    /// An N-port rational S matrix <c>S(s) = D + Σ_k R_k/(s − a_k)</c> referred to <paramref name="z0"/> (entries <c>i·N + j</c>,
    /// complex poles in conjugate pairs, the upper member first) as a <c>.subckt</c> with pins <c>p1 … pN ref</c>, built of R,
    /// C, E and G only, so any SPICE reads it (docs/design/sparameter-viewer.md, "The subcircuit"). It is RationalSnpModel's
    /// realization in elements:
    /// <list type="bullet">
    /// <item>Port i: Z0 from p_i to w_i, and an E holding w_i at e_i = V_i − Z0·I_i, the node t_i.</item>
    /// <item>u_j = V_j + Z0·I_j = 2·V(p_j) − V(w_j): a 1 Ω node fed by two G's.</item>
    /// <item>Each pole's state y = |a|·u_j/(s − a): a node on 1/|a| F with |a|/(−Re a) Ω across it, fed by a G from u_j; a
    /// conjugate pair is two such nodes, x1 = z + z* and x2 = j(z − z*), coupled by two G's of ±Im a/|a|.</item>
    /// <item>t_i: a 1 Ω node fed by G's of D_ij from u_j and of the residues over |a| from the states.</item>
    /// </list>
    /// Every node is referred to <c>ref</c>, never to ground, so the block floats on its reference pin as the model does.
    /// </summary>
    public static string WriteSubcircuit(string name, double z0, IReadOnlyList<Complex> poles,
                                         IReadOnlyList<IReadOnlyList<Complex>> residues, IReadOnlyList<double> d,
                                         IEnumerable<string> comments)
    {
        int n = (int)Math.Round(Math.Sqrt(d.Count));
        string sub = SpiceNameMap.Sanitize(name, null);
        var sb = new StringBuilder();
        void L(string s) => sb.AppendLine(s);
        foreach (var c in comments) sb.Append("* ").AppendLine(c);
        sb.Append(".subckt ").Append(sub);
        for (int i = 1; i <= n; i++) sb.Append(" p").Append(i);
        sb.AppendLine(" ref");
        var groups = new List<int>();   // each real pole, and each pair by its upper member
        for (int k = 0; k < poles.Count; k++) { groups.Add(k); if (poles[k].Imaginary != 0) k++; }

        for (int j = 1; j <= n; j++)
        {
            L($"RZ{j} p{j} w{j} {N(z0)}");
            L($"EW{j} w{j} ref t{j} ref 1");
            L($"RU{j} u{j} ref 1");
            L($"GU{j}P ref u{j} p{j} ref 2");
            L($"GU{j}W ref u{j} w{j} ref -1");
            for (int g = 1; g <= groups.Count; g++)
            {
                var a = poles[groups[g - 1]];
                double m = a.Magnitude;
                string x = $"x{j}_{g}";
                foreach (string s in a.Imaginary == 0 ? new[] { "" } : ["a", "b"])
                {
                    L($"CX{j}_{g}{s} {x}{s} ref {N(1 / m)}");
                    if (a.Real != 0) L($"RX{j}_{g}{s} {x}{s} ref {N(m / -a.Real)}");
                }
                if (a.Imaginary == 0) { L($"GX{j}_{g} ref {x} u{j} ref 1"); continue; }
                L($"GX{j}_{g}a ref {x}a u{j} ref 2");
                L($"GX{j}_{g}ab ref {x}a {x}b ref {N(a.Imaginary / m)}");
                L($"GX{j}_{g}ba ref {x}b {x}a ref {N(-a.Imaginary / m)}");
            }
        }
        for (int i = 1; i <= n; i++)
        {
            L($"RT{i} t{i} ref 1");
            for (int j = 1; j <= n; j++)
            {
                int r = (i - 1) * n + (j - 1);
                if (d[r] != 0) L($"GT{i}_{j} ref t{i} u{j} ref {N(d[r])}");
                for (int g = 1; g <= groups.Count; g++)
                {
                    var a = poles[groups[g - 1]];
                    var res = residues[r][groups[g - 1]] / a.Magnitude;
                    string x = $"x{j}_{g}";
                    if (a.Imaginary == 0) { L($"GT{i}_{j}_{g} ref t{i} {x} ref {N(res.Real)}"); continue; }
                    L($"GT{i}_{j}_{g}a ref t{i} {x}a ref {N(res.Real)}");
                    L($"GT{i}_{j}_{g}b ref t{i} {x}b ref {N(res.Imaginary)}");
                }
            }
        }
        sb.Append(".ends ").AppendLine(sub);
        return sb.ToString();
    }

    internal static string Hz(double hz) => hz switch
    {
        >= 1e9 => (hz / 1e9).ToString("0.###", Inv) + " GHz",
        >= 1e6 => (hz / 1e6).ToString("0.###", Inv) + " MHz",
        >= 1e3 => (hz / 1e3).ToString("0.###", Inv) + " kHz",
        _ => hz.ToString("0.###", Inv) + " Hz",
    };

internal static double Real(ElaboratedComponent ec, string key, double def)
        {
            if (!ec.Parameters.TryGetValue(key, out var v)) return def;
            return v.Kind switch
            {
                ValueKind.Real => v.AsReal(),
                ValueKind.Complex when v.AsComplex().Imaginary == 0 => v.AsComplex().Real,
                ValueKind.Bool => v.AsBool() ? 1 : 0,
                _ => v.AsReal(),   // a string or a complex value where a number belongs: Value's own refusal, caught as the element's
            };
        }

internal static bool Has(ElaboratedComponent ec, string key) => ec.Parameters.ContainsKey(key);

internal static (double Delay, double Ramp, double Damping) Shape(ElaboratedComponent ec) =>
            (Real(ec, "Delay", 0), Real(ec, "Ramp", 0), Real(ec, "Damping", 0));

internal static int[] DrawnTerminals(ElaboratedComponent ec)
        {
            var n = ec.Nodes;
            switch (ec.Model)
            {
                case DiodeModel { HasSeriesResistance: true } when n.Length == 4:
                    return [n[0], n[3]];
                case BjtModel bjt when n.Length >= 8:
                {
                    int k = 8;
                    int c = bjt.HasCollectorResistance ? n[(k += 2) - 2] : n[4];
                    int b = n[6];
                    if (bjt.HasBaseResistance) k += 2;
                    int e = bjt.HasEmitterResistance ? n[k] : n[1];
                    return [c, b, e];
                }
                case Devices.Mos.MosfetModelBase mos when n.Length >= 12:
                {
                    int d = mos.HasDrainResistance ? n[12] : n[0];
                    int src = mos.HasSourceResistance ? n[mos.HasDrainResistance ? 14 : 12] : n[1];
                    return [d, n[6], src, n[2]];
                }
                default:
                    return n;
            }
        }

internal static bool Lossless(IUniformLine line, double f1, double f2, out double z0, out double tau)
        {
            var (za, ga) = line.LineAt(f1);
            var (zb, gb) = line.LineAt(f2);
            z0 = za;
            tau = ga.Imaginary / (2 * Math.PI * f1);
            double tb = gb.Imaginary / (2 * Math.PI * f2);
            return ga.Real == 0 && gb.Real == 0 && za == zb && Math.Abs(tau - tb) <= 1e-12 * Math.Abs(tau) && tau >= 0;
        }

    /// <summary>Whether an element is written as a V line of its own name, whose current the dialect's i() reads: a source an expression in time
    /// plays is a B line, and no deck but a transient plays one.</summary>
    internal static bool WrittenAsV(ElaboratedComponent src, bool transient) => src.Model switch
        {
            IProbeModel or VdcModel => true,
            ToneSourceModel => !transient || Shape(src) is { Delay: <= 0, Ramp: <= 0 },
            WaveformSourceModel w => !w.IsCurrent && (!transient || w.Waveform != WaveformKind.Expr),
            _ => false,
        };

    /// <summary>Writes the deck, or refuses every element that cannot be written.</summary>
    public static SpiceDeck Write(SpiceDeckRequest request)
    {
        var writer = new Writer(request);
        try { return writer.Run(); }
        finally { writer.Repeat(); }
    }

    private sealed class Writer(SpiceDeckRequest req)
    {
        private ElaboratedNetlist _nl = req.Netlist;
        private readonly SpiceNameMap _names = new();
        private readonly StringBuilder _el = new();
        private readonly List<SpiceRefusal> _refusals = [];
        private readonly List<SpiceLineReport> _lines = [];
        private readonly List<(string, string)> _fits = [];
        private readonly List<DeckFile> _osdi = [];
        private readonly List<string> _includes = [];
        private readonly HashSet<string> _probePaths = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _vsourceDeck = new(StringComparer.Ordinal);
        private readonly List<(string Prefix, string Line, string Path)> _placed = [];
        private Dictionary<string, Value> _globals = new(StringComparer.Ordinal);

        // the analysis, resolved
        private double _stop, _step, _start, _maxStep, _relTol, _vTol, _iTol, _fMax;
        private bool _uic, _gear, _rlgc, _fitOn;
        private double? _lineHz;
        private Dictionary<string, double> _ic = new(StringComparer.Ordinal);
        /// <summary>The placed SPICE subcircuits' paths: their internal nets live inside an X line, not in the flat deck.</summary>
        private List<string> _under = [];
        private SpiceFitSet? _fitSet;
        /// <summary>circuitRF's fits of the S-parameter blocks, for <c>SnpAs=fit</c>.</summary>
        private SpiceFitSet? _snpFits;
        private SnpRoute _snp = null!;
        private readonly List<(ElaboratedComponent, SnpModel)> _snpBlocks = [];

        private void Refuse(string path, string type, string reason) => _refusals.Add(new SpiceRefusal(path, type, reason));
        private void Refuse(ElaboratedComponent ec, string reason) => Refuse(ec.InstancePath, ec.ComponentType, reason);

        private string Node(int index) => index <= 0 ? "0" : _names.Net(_nl.Nodes.NameOf(index));

        private void Line(string text, string path) => _el.Append(text).Append(" ; ").AppendLine(path);

        /// <summary>What a fit said of the netlist the deck is written from, said of the request's.</summary>
        public void Repeat() { if (!ReferenceEquals(_nl, req.Netlist)) _nl.Repeat(req.Netlist); }

        public SpiceDeck Run()
        {
            foreach (var kv in _nl.ResolvedGlobals) _globals[kv.Key] = kv.Value;
            ResolveAnalysis();
            _noiseSparam = req.Sp is { Noise: true };

            _nl = DeckNetlist.For(_nl, c => WrittenAsV(c, req.IsTransient), UsedHz(), _noiseSparam);
            var under = PlacedSpiceFiles();
            _under = under;
            if (_fitOn && _refusals.Count == 0)
            {
                if (req.Fits is null) Refuse(req.Analysis.Name, "tran", "SpiceFit=yes writes circuitRF's own fits, and none were supplied.");
                else _fitSet = req.Fits.Realize(_nl, _fMax);
            }
            if (!req.IsTransient) _fMax = TopHz();     // what a line's loss and delay are judged at
            if (_noiseSparam && req.Sp!.NoiseContrib)
                Refuse(req.Sp.Name, "sparam", "NoiseContrib=yes asks for each part's share of the noise per port pair, which ngspice does not report; "
                                            + "remove NoiseContrib, or use circuitRF.");
            _snp = new SnpRoute(_nl, DeckDialect.Ngspice, [req.Target], req.SnpModels, _noiseSparam, req.Cancel) { LookOnly = req.LookOnly };
            if (_snp.As == Analysis.SnpAsFit && _refusals.Count == 0 && _nl.Components.Any(c => c.Model is SnpModel or ZPortModel))
                _snpFits = _fitSet ?? req.Fits?.Realize(_nl, TopHz());

            foreach (var ec in _nl.Components)
            {
                if (under.Any(p => ec.InstancePath.StartsWith(p, StringComparison.Ordinal)
                                   && (ec.InstancePath.Length == p.Length || ec.InstancePath[p.Length] == '.'))) continue;
                try { One(ec); }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Refuse(ec, $"it could not be written ({ex.Message.TrimEnd('.')}).");
                }
            }

            if (req.Ac is { } ac) AcLines(ac);
            if (req.Sp is { } sp) SpLines(sp);
            // last, so that a deck refused for another reason converts nothing
            foreach (var (ec, snp) in _snpBlocks) Touchstone(ec, snp);

            if (_refusals.Count > 0)
                return new SpiceDeck { Names = _names, Refusals = _refusals, Touchstone = _snp.Uses };

            return new SpiceDeck
            {
                Text = Assemble(out var saved), Names = _names, Lines = _lines, Fits = _fits, Saved = saved,
                Includes = [.. _snp.Includes, .. _spiceText], Files = [.. _snp.Files, .. _osdi], Touchstone = _snp.Uses,
                Warnings = [.. _snp.Warnings, .. _spiceWarnings], Inner = _innerNets, PassedThrough = _under,
                Compatibility = Mode,
                SweepPieces = _pieces, NoiseTags = [.. _noiseOutputs.Select(o => o.Tag)],
            };
        }

        // ── the S-parameter analysis ─────────────────────────────────────

        private bool _noiseSparam;
        private readonly SortedDictionary<int, (string Path, string A, string B, double Z0)> _ports = [];
        private readonly List<double[]> _pieces = [];
        private readonly List<(string Tag, string Net)> _noiseOutputs = [];
        private string _noiseSource = "";

        /// <summary>The port sources, the sweep as <c>.sp</c> lines, and the noise outputs. ngspice's <c>portnum</c> source carries its own impedance;
        /// the ports are numbered from 1 in the order of their Num, and the results read back in that order.</summary>
        private void SpLines(SParameterAnalysis sp)
        {
            double[] f;
            try { f = sp.Expand(_nl.ResolvedGlobals, _nl.GlobalsWithExplicitUnit); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Refuse(sp.Name, "sparam", $"its frequencies do not resolve ({ex.Message.TrimEnd('.')}).");
                return;
            }
            if (f.Length == 0) { Refuse(sp.Name, "sparam", "its sweep holds no frequency."); return; }
            if (_ports.Count == 0) { if (_refusals.Count == 0) Refuse(sp.Name, "sparam", "the bench has no port (a Port or a Term with a Num)."); return; }
            if (_noiseSparam && f.Any(x => !(x > 0)))
                Refuse(sp.Name, "sparam", "Noise=yes needs every frequency above 0 Hz: the noise analysis has no answer at DC.");
            if (_refusals.Count > 0) return;
            _pieces.AddRange(Pieces(f));

            int k = 0;
            foreach (var (_, p) in _ports)
            {
                string v = _names.Instance(p.Path, 'V', "port");
                if (k == 0) _noiseSource = v;
                Line($"{v} {p.A} {p.B} DC 0 AC 1 portnum {++k} z0 {N(p.Z0)}", p.Path);
            }
            if (k == 1)
            {
                // ngspice refuses .sp on one port: a second one that touches nothing leaves S11 as it is
                string idle = _names.Internal("second_port");
                Line($"{_names.Instance("__second_port", 'V')} {idle} 0 DC 0 AC 1 portnum 2 z0 50", "(ngspice needs two ports)");
                Line($"{_names.Instance("__second_port_load", 'R')} {idle} 0 50 noisy=0", "(ngspice needs two ports)");
            }
            if (_noiseSparam) NoiseSensors(f);
        }

        /// <summary>The sweep as runs ngspice's linear, per-decade or per-octave line reproduces exactly, longest first from the left; one point
        /// always is, so any list has an answer.</summary>
        internal static List<double[]> Pieces(double[] f)
        {
            var list = new List<double[]>();
            int s = 0;
            while (s < f.Length)
            {
                if (AcSweep(f[s..]) is not null) { list.Add(f[s..]); break; }
                int lin = s + 1, log = s + 1;
                if (s + 1 < f.Length)
                {
                    double d = f[s + 1] - f[s];
                    while (lin < f.Length && Math.Abs(f[lin] - (f[s] + (lin - s) * d)) <= 1e-9 * Math.Abs(f[lin])) lin++;
                    if (f[s] > 0)
                    {
                        double r = f[s + 1] / f[s];
                        while (log < f.Length && Math.Abs(f[log] - f[s] * Math.Pow(r, log - s)) <= 1e-9 * Math.Abs(f[log])) log++;
                    }
                }
                int e = log > lin && AcSweep(f[s..log]) is not null ? log : lin;
                while (e > s + 1 && AcSweep(f[s..e]) is null) e--;
                list.Add(f[s..e]);
                s = e;
            }
            return list;
        }

        /// <summary>
        /// The nets the noise is read at. ngspice's <c>.noise</c> gives the density of one voltage, so the correlation of two port waves comes from
        /// densities, as it does on VACASK (brief VCK-6): each port's voltage, the sum of each pair, and the sum with the second turned 90 degrees by an
        /// inductor. ngspice's own noise option on <c>.sp</c> is not used: it is wrong for a network with no impedance matrix (a shunt element alone).
        ///
        /// <para>The first output is a 1 Ω resistor of its own, whose density is known: ngspice writes its plots in the reverse of the lines' order and
        /// names none of them, and this one says which way they came.</para>
        /// </summary>
        private void NoiseSensors(double[] freqs)
        {
            const string what = "(S-parameter noise sensor)";
            string mark = _names.Internal("noise_mark");
            Line($"{_names.Instance("__noise_mark", 'R')} {mark} 0 1 temp={N(Temperature.NominalC)}", "(marks the order of the noise plots)");
            _noiseOutputs.Add((NoiseMark, mark));
            void Sense(string name, string a, string b, string p, string n) => Line($"{_names.Instance("__noise_" + name, 'E')} {a} {b} {p} {n} 1", what);
            double l = 1 / (2 * Math.PI * Vacask.VacaskDeckWriter.NoiseQuadratureRefHz(freqs));
            var ports = _ports.Values.ToArray();
            for (int i = 0; i < ports.Length; i++)
            {
                string v = _names.Internal($"noise_v{i + 1}");
                Sense($"v{i + 1}", v, "0", ports[i].A, ports[i].B);
                _noiseOutputs.Add(($"v{i + 1}", v));
            }
            for (int j = 1; j < ports.Length; j++)
            {
                string q = _names.Internal($"noise_d{j + 1}");
                Line($"{_names.Instance($"__noise_g{j + 1}", 'G')} 0 {q} {ports[j].A} {ports[j].B} 1", what);
                Line($"{_names.Instance($"__noise_l{j + 1}", 'L')} {q} 0 {N(l)}", what);
                for (int i = 0; i < j; i++)
                    foreach (var (kind, a, b) in new[] { ("p", ports[j].A, ports[j].B), ("q", q, "0") })
                    {
                        string tag = $"{kind}{i + 1}_{j + 1}", mid = _names.Internal("noise_m" + tag), sum = _names.Internal("noise_" + tag);
                        Sense(tag + "a", mid, "0", ports[i].A, ports[i].B);
                        Sense(tag + "b", sum, mid, a, b);
                        _noiseOutputs.Add((tag, sum));
                    }
            }
        }

        /// <summary>What follows a resistor's value: nothing, or in a noise run that it makes none, or its own temperature when it states one.</summary>
        private string Noise(ElaboratedComponent ec)
        {
            if (ec.NoiseOff) return " noisy=0";
            if (!_noiseSparam) return "";
            double t = Temperature.ResolveDeviceC(ec.Parameters, _nl.AmbientC);
            return t == _nl.AmbientC ? "" : $" temp={N(t)}";
        }

        // ── the AC analysis (brief VCK-4) ────────────────────────────────

        /// <summary>The <c>.ac</c> lines, or a refusal. ngspice's sweep is linear, per-decade or per-octave and no list, so a grid none of the three
        /// reproduces exactly is several lines: the deck must not run a different band than the bench states (D7).</summary>
        private void AcLines(AcAnalysis ac)
        {
            double[] f;
            try { f = ac.Expand(_nl.ResolvedGlobals, _nl.GlobalsWithExplicitUnit); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Refuse(ac.Name, "ac", $"its frequencies do not resolve ({ex.Message.TrimEnd('.')}).");
                return;
            }
            if (f.Length == 0 || f.Any(x => !(x > 0))) { Refuse(ac.Name, "ac", "its sweep holds no frequency above 0 Hz."); return; }
            if (!_nl.Components.Any(c => c.AcStimulus is { } a && a != System.Numerics.Complex.Zero))
            {
                Refuse(ac.Name, "ac", "no source states a stimulus; give a voltage or current source AcMag (a source with AcMag=0 is not one).");
                return;
            }
            _pieces.AddRange(Pieces(f));
        }

        /// <summary>The <c>.ac</c> sweep that reproduces <paramref name="f"/> exactly (to 1e-9 relative), or null. Two points are never
        /// a linear one: ngspice runs the first point only of <c>lin 2</c>.</summary>
        internal static string? AcSweep(double[] f)
        {
            int n = f.Length;
            if (n == 1) return $"lin 1 {N(f[0])} {N(f[0])}";
            bool Close(double a, double b) => Math.Abs(a - b) <= 1e-9 * Math.Max(Math.Abs(a), Math.Abs(b));
            double step = (f[^1] - f[0]) / (n - 1);
            if (n > 2 && step > 0 && Enumerable.Range(0, n).All(i => Close(f[i], f[0] + i * step))) return $"lin {n} {N(f[0])} {N(f[^1])}";
            if (!(f[^1] > f[0])) return null;
            foreach (var (word, perUnit) in new[] { ("dec", 10.0), ("oct", 2.0) })
            {
                double units = Math.Log(f[^1] / f[0]) / Math.Log(perUnit);
                double pts = (n - 1) / units;
                int np = (int)Math.Round(pts);
                if (np < 1 || Math.Abs(pts - np) > 1e-9 * np) continue;
                double r = Math.Pow(perUnit, 1.0 / np);
                if (Enumerable.Range(0, n).All(i => Close(f[i], f[0] * Math.Pow(r, i)))) return $"{word} {np} {N(f[0])} {N(f[^1])}";
            }
            return null;
        }

        // ── the analysis ─────────────────────────────────────────────────

        private double Eval(string key, string expr, double def)
        {
            string t = expr.Trim();
            if (t.Length == 0 || t.Equals("auto", StringComparison.OrdinalIgnoreCase)) return def;
            if (double.TryParse(t, NumberStyles.Float, Inv, out double d)) return d;
            var ev = new Evaluator();
            var scope = new Scope("spice-deck");
            foreach (var (k, v) in _globals) { scope.Bind(k, v.ToString()!); ev.InjectResolved("spice-deck", k, v); }
            var val = ev.Eval(t, scope);
            return val.Kind == ValueKind.Real ? val.AsReal() : val.Kind == ValueKind.Complex ? val.AsComplex().Real : double.NaN;
        }

        private void ResolveAnalysis()
        {
            var a = req.Analysis;
            string who = a.Name;
            try
            {
                if (string.IsNullOrWhiteSpace(a.StopExpr)) { Refuse(who, "tran", "Stop is required."); return; }
                _stop = Eval("Stop", a.StopExpr, 0);
                _step = Eval("Step", a.StepExpr, _stop / 1000);
                _start = Eval("Start", a.StartExpr, 0);
                _relTol = Eval("RelTol", a.RelTolExpr, 1e-3);
                _vTol = Eval("VTol", a.VTolExpr, 1e-6);
                _iTol = Eval("ITol", a.ITolExpr, 1e-12);
                double fSrc = SourceFrequencies().DefaultIfEmpty(0).Max();
                double maxAuto = fSrc > 0 ? Math.Min(_step, 1 / (20 * fSrc)) : _step;
                _maxStep = Eval("MaxStep", a.MaxStepExpr, maxAuto);
                if (!(_maxStep > 0)) _maxStep = maxAuto;
                _fMax = 1 / (2 * _maxStep);
                var icNodes = new HashSet<int>();
                foreach (var item in a.IcExpr.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    int eq = item.IndexOf('=');
                    if (eq <= 0) { Refuse(who, "tran", $"IC entries are net=value, not '{item}'."); continue; }
                    // the net's own name, as the native run resolves it: an alias (a VProbe's) or an unknown name would
                    // otherwise become a deck node nothing connects to, and the IC be silently lost
                    string icNet = item[..eq].Trim();
                    if (!_nl.Nodes.TryGetIndex(icNet, out int icIdx) || icIdx <= 0)
                    {
                        Refuse(who, "tran", $"IC names '{icNet}', which is not a net of the circuit.");
                        continue;
                    }
                    _ic[_nl.Nodes.NameOf(icIdx)] = Eval("IC", item[(eq + 1)..], 0);
                    icNodes.Add(icIdx);
                }
                foreach (var (node, v) in _nl.StartingVoltages(icNodes)) _ic[_nl.Nodes.NameOf(node)] = v;   // the InitC parts
                string lineFreq = a.SpiceLineFreq.Trim();
                _lineHz = lineFreq.Length == 0 || lineFreq.Equals("auto", StringComparison.OrdinalIgnoreCase)
                    ? (fSrc > 0 ? fSrc : null)
                    : Eval("SpiceLineFreq", lineFreq, 0);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Refuse(who, "tran", ex.Message.TrimEnd('.') + ".");
                return;
            }
            foreach (var (key, v) in new[] { ("Stop", _stop), ("Step", _step), ("Start", _start), ("RelTol", _relTol), ("VTol", _vTol),
                                             ("ITol", _iTol), ("MaxStep", _maxStep) })
                if (!double.IsFinite(v)) { Refuse(who, "tran", $"{key} does not evaluate to a finite number."); return; }
            foreach (var (net, v) in _ic)
                if (!double.IsFinite(v)) { Refuse(who, "tran", $"IC on '{net}' does not evaluate to a finite number."); return; }
            if (_lineHz is double lf && !double.IsFinite(lf)) { Refuse(who, "tran", "SpiceLineFreq does not evaluate to a finite number."); return; }
            if (!(_stop > 0)) Refuse(who, "tran", "Stop must be a positive time.");
            if (!(_step > 0)) Refuse(who, "tran", "Step must be a positive time.");

            _gear = a.Method.Trim().ToLowerInvariant() switch
            {
                TransientAnalysis.MethodTrap or "" => false,
                TransientAnalysis.MethodGear2 => true,
                _ => Bad("Method", "trap or gear2", a.Method),
            };
            _uic = a.InitialState.Trim().ToLowerInvariant() switch
            {
                TransientAnalysis.InitialOp or "" => false,
                TransientAnalysis.InitialZero => true,
                _ => Bad("InitialState", "op or zero", a.InitialState),
            };
            _rlgc = a.SpiceLines.Trim().ToLowerInvariant() switch
            {
                "" or TransientAnalysis.SpiceLinesDefault => false,
                "rlgc" => true,
                _ => Bad("SpiceLines", "refuse or rlgc", a.SpiceLines),
            };
            string fit = a.SpiceFit.Trim();
            _fitOn = Analysis.ParseNdf(fit);
            if (!_fitOn && fit.Length > 0 && !fit.Equals("no", StringComparison.OrdinalIgnoreCase) && !fit.Equals("off", StringComparison.OrdinalIgnoreCase)
                && !fit.Equals("false", StringComparison.OrdinalIgnoreCase) && fit != "0")
                Bad("SpiceFit", "yes or no", a.SpiceFit);
            if (a.SpiceOptions.Contains('\n') || a.SpiceOptions.Contains('\r'))
                Refuse(who, "tran", "SpiceOptions is one .options line and holds no line break.");

            bool Bad(string key, string what, string value)
            {
                Refuse(who, "tran", $"{key} must be {what}, not '{value}'.");
                return false;
            }
        }

        /// <summary>Every positive frequency a source plays.</summary>
        private IEnumerable<double> SourceFrequencies()
        {
            foreach (var ec in _nl.Components)
            {
                IEnumerable<double> hz = ec.Model switch
                {
                    ToneSourceModelBase ts => ts.ToneFreqsHz,
                    P1ToneModel p1 => [p1.FreqHz],
                    PnToneModel pn => pn.ToneFreqsHz,
                    ITransientWaveform w => [w.HighestFrequencyHz],
                    _ => [],
                };
                foreach (double f in hz) if (f > 0 && double.IsFinite(f)) yield return f;
            }
        }

        // ── placed SPICE parts (R-trn6-5) ────────────────────────────────

        private readonly List<DeckInclude> _spiceText = [];
        private readonly List<string> _spiceWarnings = [];
        private readonly HashSet<string> _innerNets = new(StringComparer.Ordinal);

        /// <summary>The placed SPICE parts ngspice is given as they are: each file is included, each part is one line here, and
        /// what circuitRF translated from it is skipped. Returns their paths.</summary>
        private List<string> PlacedSpiceFiles()
        {
            var paths = new List<string>();
            var defined = new Dictionary<string, (string Text, string File)>(StringComparer.OrdinalIgnoreCase);
            var included = new HashSet<string>(StringComparer.Ordinal);
            foreach (var call in _nl.SpiceCalls)
            {
                string? why = call.Translate
                    ? call.Untranslated is { } no ? $"Always translate to circuitRF is on, and circuitRF cannot translate it: {no}" : null
                    : !File.Exists(call.File) ? $"its file '{call.File}' was not found."
                    : call.Problem ?? (call.NoiseOff && _noiseSparam ? "Noise=no cannot reach inside a SPICE file; tick Always translate to circuitRF." : null);
                if (why is null && call.Translate) continue;
                SpiceFileText? text = null;
                try { if (why is null) text = SpiceFileText.Read(call.File, call.Block ? call.Name : null); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { why = $"its file could not be read ({ex.Message.TrimEnd('.')})."; }
                if (text?.Statistical is { } draw)
                {
                    _spiceWarnings.Add($"{call.Path} ({call.Name}): its file calls {draw}, which ngspice draws at random on every run"
                                       + (call.Untranslated is null ? ", so ngspice was given circuitRF's translation." : "."));
                    if (call.Untranslated is null) continue;
                }
                paths.Add(call.Path);
                if (why is not null) { Refuse(call.Path, call.Name, why); continue; }
                if (included.Add($"{call.File}|{call.Section}|{(call.Block ? call.Name : "")}") && !Include(call, text!, defined)) continue;

                string deck = _names.Instance(call.Path, call.Letter ?? 'X');
                Line($"{deck} {string.Join(' ', call.Nodes.Select(Node))} {call.Name}"
                     + (call.Parameters.Count == 0 ? "" : (call.Letter is null ? " params: " : " ")
                        + string.Join(' ', call.Parameters.Select(p => $"{p.Name}={N(p.Value)}"))), call.Path);
            }
            if (_ownMode is { } bsim3 && _needsMode is { } temperature)
                _spiceWarnings.Add($"'{Path.GetFileName(bsim3)}' holds a BSIM3 card, so ngspice reads every included SPICE file in its own mode, "
                                   + $"which ignores T_ABS and does not know TEMP, and '{Path.GetFileName(temperature)}' uses them. "
                                   + "Tick Always translate to circuitRF on the part from one of the two.");
            return paths;
        }

        /// <summary>The first file holding a BSIM3 card, which ngspice reads right only in its own mode.</summary>
        private string? _ownMode;
        /// <summary>The first file with a temperature word only the compatibility mode reads.</summary>
        private string? _needsMode;
        private string? Mode => _under.Count > 0 && _ownMode is null ? Compatibility : null;

        private bool Include(SpiceCall call, SpiceFileText text, Dictionary<string, (string Text, string File)> defined)
        {
            if (text.Bsim3) _ownMode ??= call.File;
            if (text.NeedsMode) _needsMode ??= call.File;
            if (call.Section is { } section) { _includes.Add($".lib \"{call.File}\" {section}"); return true; }
            // ngspice keeps one of two definitions of a name and says so only in its log
            foreach (var (name, body) in text.Defines)
            {
                if (defined.TryGetValue(name, out var other) && other.Text != body)
                {
                    Refuse(call.Path, call.Name, $"its file and '{other.File}' define the {name} differently, and one deck can hold only "
                                                 + "one of them. Tick Always translate to circuitRF on one of the two parts, or rename it.");
                    return false;
                }
                defined.TryAdd(name, (body, call.File));
                _names.Reserve(name[(name.IndexOf(' ') + 1)..]);
            }
            if (text.Rewritten is not { } rewritten) _includes.Add($".include \"{call.File}\"");
            else
            {
                string name = $"spice{_spiceText.Count + 1}_{SpiceNameMap.Sanitize(call.Name, null).ToLowerInvariant()}.lib";
                _spiceText.Add(new DeckInclude(name, $"* from {call.File}\n{rewritten}"));
                _includes.Add($".include \"{name}\"");
            }
            return true;
        }

        private string? InnerVector(string net, string kind) => SpiceDeck.InnerNet(_names, _under, net, kind);

        // ── one element ──────────────────────────────────────────────────

        

        

        private void One(ElaboratedComponent ec)
        {
            string t = ec.ComponentType;
            if (ec.Multiplicity != 1 && SpiceDeviceTable.For(t) is null && ec.Model is not ExternalDeviceModel)
            {
                Refuse(ec, $"its device multiplier m={N(ec.Multiplicity)} has no place on this element in the SPICE dialect.");
                return;
            }
            switch (ec.Model)
            {
                case ResistorModel r: Resistor(ec, r); return;
                case CapacitorModel: Capacitor(ec); return;
                case InductorModel: Inductor(ec); return;
                case MutualInductanceModel: Mutual(ec); return;
                case IdealTransformerModel: Transformer(ec); return;
                case VccsModel: Controlled(ec, 'G', "G", 0); return;
                case VcvsModel: Controlled(ec, 'E', "E", 1); return;
                case CccsModel f: CurrentControlled(ec, 'F', "F", f.ProbePath); return;
                case CcvsModel h: CurrentControlled(ec, 'H', "H", h.ProbePath); return;
                case IProbeModel: Probe(ec); return;
                case PortModel or TermModel: Termination(ec); return;
                case VdcModel: DcSource(ec, current: false); AcStimulusElement(ec, false); return;
                case IdcModel: DcSource(ec, current: true); AcStimulusElement(ec, true); return;
                case WaveformSourceModel w: Waveform(ec, w); AcStimulusElement(ec, w.IsCurrent); return;
                case ToneSourceModelBase ts: Tone(ec, ts); AcStimulusElement(ec, ts is CurrentToneSourceModel); return;
                case P1ToneModel p1: P1Tone(ec, p1); return;
                case VSwitchModel sw: Switch(ec, sw); return;
                case SddModel: Sdd(ec); return;
                case ExternalDeviceModel ext: VerilogA(ec, ext); return;
                case IUniformLine line: UniformLine(ec, line); return;
                case ICoupledPair pair: CoupledPair(ec, pair); return;
                case ILumpedNetwork ln: Lumped(ec, ln); return;
                case SnpModel snp: _snpBlocks.Add((ec, snp)); return;
            }
            if (SpiceDeviceTable.For(t) is { } device) { Device(ec, device); return; }
            if (_fitSet is not null && _fitSet.Blocks.TryGetValue(ec.InstancePath, out var block)) { FitBlock(ec, block); return; }
            if (ec.Model is ZPortModel && _snpFits?.Blocks.TryGetValue(ec.InstancePath, out var fitted) == true)
            {
                FitBlock(ec, fitted);
                if (_noiseSparam) _snp.Warnings.Add(SnpRoute.NoiselessFit(ec.InstancePath));
                return;
            }
            Refuse(ec, WhyNot(ec));
        }

        /// <summary>The frequencies a <c>Z_Port</c>'s impedance is used at.</summary>
        private double[] UsedHz()
        {
            if (req.Dc is not null) return [0];
            double[] stated = [];
            try
            {
                stated = req.Ac is { } ac ? ac.Expand(_nl.ResolvedGlobals, _nl.GlobalsWithExplicitUnit)
                       : req.Sp is { } sp ? sp.Expand(_nl.ResolvedGlobals, _nl.GlobalsWithExplicitUnit) : [];
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }     // refused where its line is written
            return DeckNetlist.Frequencies(TopHz(), stated);
        }

        private double TopHz()
        {
            if (req.IsTransient) return _fMax;
            try
            {
                return req.Ac is { } ac ? ac.Expand(_nl.ResolvedGlobals, _nl.GlobalsWithExplicitUnit).Max()
                     : req.Sp is { } sp ? sp.Expand(_nl.ResolvedGlobals, _nl.GlobalsWithExplicitUnit).Max() : SnpRoute.FilesTopHz(_nl);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return SnpRoute.FilesTopHz(_nl); }     // refused where its line is written
        }

        /// <summary>One S-parameter block, as <c>SnpAs</c> says (brief VCK-7).</summary>
        private void Touchstone(ElaboratedComponent ec, SnpModel snp)
        {
            if (_snp.Refused(ec, snp) is { } refused) { Refuse(ec, refused); return; }
            if (_snp.As == Analysis.SnpAsFit)
            {
                if (_snpFits is not null && _snpFits.Blocks.TryGetValue(ec.InstancePath, out var block)) { FitBlock(ec, block); _snp.Fitted(ec, snp); }
                else Refuse(ec, SnpRoute.NoFit(_snpFits, ec.InstancePath));
                return;
            }
            if (_snp.As == Analysis.SnpAsFile) { TouchstoneFile(ec, snp); return; }
            var (include, why) = _snp.Model(ec, snp, convert: _refusals.Count == 0);
            if (why is not null) { Refuse(ec, why); return; }
            if (include is null) return;
            Line($"{_names.Instance(ec.InstancePath, 'X')} {string.Join(' ', ec.Nodes.Take(snp.PortCount).Select(Node))} {include.Subckt}", ec.InstancePath);
            _fits.Add((ec.InstancePath, _snp.Sentence(ec.InstancePath, include)));
        }

        /// <summary>
        /// A block as ngspice's own <c>xfer</c> code model reads it from its file, one per S-parameter (<c>SnpAs=file</c>). Port i is Z0 in series with a
        /// source holding 2 b_i = Σ_j S_ij u_j, where u_j = V_j + Z0 I_j = 2 V(port j) − V(source j); s_i sums the currents of its row's <c>xfer</c>s
        /// in 1 Ω. The file is referred to one Z0, the option line's. ngspice reads its numbers, unit and format from the file itself; only the two
        /// format flags are said again, which it otherwise matches in capitals only.
        /// </summary>
        private void TouchstoneFile(ElaboratedComponent ec, SnpModel snp)
        {
            var (data, file, why) = _snp.OwnFile(ec, snp, frequencies: req.Dc is null);
            if (why is not null) { Refuse(ec, why); return; }
            int n = snp.PortCount;
            string rf = Node(ec.ReferenceNode), path = ec.InstancePath;
            string format = data!.Format switch { MatrixFormat.RI => "r_i=true db=false", MatrixFormat.DB => "r_i=false db=true", _ => "r_i=false db=false" };
            _el.Append("* ").Append(path).AppendLine(": its S-parameters, read from its file by ngspice's xfer");
            var u = Enumerable.Range(1, n).Select(j => _names.Internal($"{path}_u{j}")).ToArray();
            for (int i = 0; i < n; i++)
            {
                string p = Node(ec.Nodes[i]), src = _names.Internal($"{path}_e{i + 1}"), s = _names.Internal($"{path}_s{i + 1}"), mid = _names.Internal($"{path}_x{i + 1}");
                Line($"{_names.Instance(path, 'R', $"z{i + 1}")} {p} {src} {N(data.Z0.Real)} noisy=0", $"{path} (port {i + 1} Z0)");
                Line($"{_names.Instance(path, 'E', $"b{i + 1}")} {src} {rf} {s} 0 1", $"{path} (port {i + 1} reflected wave)");
                Line($"{_names.Instance(path, 'R', $"s{i + 1}")} {s} 0 1 noisy=0", $"{path} (port {i + 1} sum)");
                Line($"{_names.Instance(path, 'E', $"u{i + 1}")} {u[i]} {mid} {p} {rf} 2", $"{path} (port {i + 1} incident wave)");
                Line($"{_names.Instance(path, 'E', $"x{i + 1}")} {mid} 0 {rf} {src} 1", $"{path} (port {i + 1} incident wave)");
                for (int j = 0; j < n; j++)
                {
                    // a version 1 two-port states S21 before S12
                    int at = n == 2 ? j * 2 + i : i * n + j;
                    string model = _names.Model("MXF_", $"{path}_{i + 1}_{j + 1}");
                    Line($"{_names.Instance(path, 'A', $"{i + 1}_{j + 1}")} %v({u[j]}) %id(0 {s}) {model}", $"{path} (S{i + 1},{j + 1})");
                    _el.AppendLine($".model {model} xfer(file=\"{file}\" span={1 + 2 * n * n} offset={1 + 2 * at} {format})");
                }
            }
        }

        /// <summary>SpiceFit and SpiceLines are a transient's keys; no other analysis is told of them.</summary>
        private string Hint(string hint) => req.IsTransient ? hint : "";

        private string WhyNot(ElaboratedComponent ec)
        {
            string t = ec.ComponentType;
            if (_fitSet is not null && _fitSet.Refusals.TryGetValue(ec.InstancePath, out var why))
                return $"SpiceFit=yes could not realize it: {why}";
            if (ec.Model is ZPortModel) return SnpRoute.NoZPort(_snp.As, _snpFits, ec.InstancePath);
            string? fitHint = t is "Filter" or "Duplexer"
                ? Hint(" SpiceFit=yes writes circuitRF's rational fit of it as a subcircuit.") : null;
            if (t.StartsWith("FET_", StringComparison.OrdinalIgnoreCase) || t.StartsWith("PFET_", StringComparison.OrdinalIgnoreCase) ||
                t is "ComposedFET" or "ComposedCore" or "JFET_N" or "JFET_P" or "IGBT_N" or "IGBT_P" or "VDMOS_N" or "VDMOS_P"
                    or "NonlinearC" or "SemiC" or "Bead")
                return "a device law the SPICE dialect does not have with circuitRF's equations; refused in v1.";
            if (fitHint is not null) return "a frequency-defined element has no exact counterpart in the SPICE dialect." + fitHint;
            return "it has no counterpart in the SPICE dialect.";
        }

        // ── passives ─────────────────────────────────────────────────────

        private void Resistor(ElaboratedComponent ec, ResistorModel model)
        {
            double r = Real(ec, "R", double.NaN) * model.TemperatureFactor;
            if (!double.IsFinite(r)) { Refuse(ec, "it has no resistance."); return; }
            if (r == 0) { Refuse(ec, "R=0 is stamped as a 1e12 S conductance, which the SPICE dialect has no spelling for; state the resistance."); return; }
            // brief S2L-3 R-s2l3-2: a resistor whose thermal noise no analysis counts says so to the solver that would count it: ngspice's noisy=0
            Line($"{_names.Instance(ec.InstancePath, 'R')} {Node(ec.Nodes[0])} {Node(ec.Nodes[1])} {N(r)}{Noise(ec)}", ec.InstancePath);
        }

        /// <summary>IC= on a capacitor or inductor: the device's IC under InitialState=zero (the dialect's uic); under op, a
        /// capacitor's to ground becomes an .ic node hold, which is the dialect's held-through-the-operating-point rule.</summary>
        private string? DeviceIc(ElaboratedComponent ec, bool capacitor)
        {
            if (!Has(ec, "IC")) return null;
            double ic = Real(ec, "IC", 0);
            if (_uic) return $" IC={N(ic)}";
            if (capacitor && (ec.Nodes[0] == 0 || ec.Nodes[1] == 0))
            {
                string net = _nl.Nodes.NameOf(ec.Nodes[0] == 0 ? ec.Nodes[1] : ec.Nodes[0]);
                double v = ec.Nodes[0] == 0 ? -ic : ic;
                if (_ic.TryGetValue(net, out double other) && other != v)
                {
                    Refuse(ec, $"its IC={N(ic)} disagrees with the {N(other)} V that the analysis's IC, an InitC or another capacitor gives net {net}.");
                    return null;
                }
                _ic[net] = v;
                return "";
            }
            Refuse(ec, capacitor
                ? "IC= on a capacitor between two nets is held through the operating point with InitialState=op, which the SPICE "
                + "dialect can say only for a node against ground; use InitialState=zero or IC on the analysis."
                : "IC= on an inductor is held through the operating point with InitialState=op, which the SPICE dialect cannot "
                + "say; use InitialState=zero.");
            return null;
        }

        private void Capacitor(ElaboratedComponent ec)
        {
            double c = Real(ec, "C", double.NaN);
            if (!double.IsFinite(c)) { Refuse(ec, "it has no capacitance."); return; }
            string? ic = DeviceIc(ec, capacitor: true);
            if (ic is null && Has(ec, "IC")) return;
            Line($"{_names.Instance(ec.InstancePath, 'C')} {Node(ec.Nodes[0])} {Node(ec.Nodes[1])} {N(c)}{ic}", ec.InstancePath);
        }

        private void Inductor(ElaboratedComponent ec)
        {
            double l = Real(ec, "L", double.NaN);
            if (!double.IsFinite(l)) { Refuse(ec, "it has no inductance."); return; }
            string? ic = DeviceIc(ec, capacitor: false);
            if (ic is null && Has(ec, "IC")) return;
            double r = Real(ec, "R", 0);
            bool hasC = Has(ec, "C");
            string a = Node(ec.Nodes[0]), b = Node(ec.Nodes[1]);
            string end = r != 0 || hasC ? _names.Internal(ec.InstancePath + "_l") : b;
            Line($"{_names.Instance(ec.InstancePath, 'L')} {a} {end} {N(l)}{ic}", ec.InstancePath);
            if (r != 0 && hasC)
            {
                string mid = _names.Internal(ec.InstancePath + "_r");
                Line($"{_names.Instance(ec.InstancePath, 'R', "r")} {end} {mid} {N(r)}{Noise(ec)}", ec.InstancePath + " (series R)");
                Line($"{_names.Instance(ec.InstancePath, 'C', "c")} {mid} {b} {N(Real(ec, "C", 0))}", ec.InstancePath + " (series C)");
            }
            else if (r != 0) Line($"{_names.Instance(ec.InstancePath, 'R', "r")} {end} {b} {N(r)}{Noise(ec)}", ec.InstancePath + " (series R)");
            else if (hasC) Line($"{_names.Instance(ec.InstancePath, 'C', "c")} {end} {b} {N(Real(ec, "C", 0))}", ec.InstancePath + " (series C)");
        }

        /// <summary>A name an element refers to (a Mutual's inductor, an SDD's control current), as an instance path: the sibling
        /// of <paramref name="from"/> first, then the name as a path.</summary>
        private ElaboratedComponent? Sibling(string from, string name)
        {
            int dot = from.LastIndexOf('.');
            string sibling = dot < 0 ? name : from[..(dot + 1)] + name;
            return _nl.Components.FirstOrDefault(c => c.InstancePath == sibling)
                ?? _nl.Components.FirstOrDefault(c => c.InstancePath == name);
        }

        private void Mutual(ElaboratedComponent ec)
        {
            string Name(string key) => ec.Parameters.TryGetValue(key, out var v) && v.Kind == ValueKind.String ? v.AsString().Trim('"') : "";
            var l1 = Sibling(ec.InstancePath, Name("Inductor1"));
            var l2 = Sibling(ec.InstancePath, Name("Inductor2"));
            if (l1?.Model is not InductorModel || l2?.Model is not InductorModel)
            {
                Refuse(ec, $"its inductors '{Name("Inductor1")}' and '{Name("Inductor2")}' are not both inductors of this netlist.");
                return;
            }
            double m = Real(ec, "M", double.NaN), la = Real(l1, "L", double.NaN), lb = Real(l2, "L", double.NaN);
            if (!(la > 0) || !(lb > 0) || !double.IsFinite(m)) { Refuse(ec, "its coupling needs M and two positive inductances."); return; }
            double k = m / Math.Sqrt(la * lb);
            if (Math.Abs(k) > 1) { Refuse(ec, $"its coupling coefficient M/√(L1·L2) = {N(k)} exceeds 1, which the SPICE dialect refuses."); return; }
            Line($"{_names.Instance(ec.InstancePath, 'K')} {_names.Instance(l1.InstancePath, 'L')} {_names.Instance(l2.InstancePath, 'L')} {N(k)}",
                 ec.InstancePath);
        }

        private void Transformer(ElaboratedComponent ec)
        {
            double n = Real(ec, "N", 1);
            string pp = Node(ec.Nodes[0]), pm = Node(ec.Nodes[1]), sp = Node(ec.Nodes[2]), sm = Node(ec.Nodes[3]);
            string e = _names.Instance(ec.InstancePath, 'E');   // first, so the map names the element by it
            string mid = _names.Internal(ec.InstancePath + "_p");
            string sense = _names.Instance(ec.InstancePath, 'V', "ip");
            // V(p+) − V(p−) = N (V(s+) − V(s−)); the primary current i_p senses through a zero-volt V; i_s = −N i_p into s+.
            Line($"{e} {pp} {mid} {sp} {sm} {N(n)}", ec.InstancePath);
            Line($"{sense} {mid} {pm} DC 0", ec.InstancePath + " (primary current)");
            Line($"{_names.Instance(ec.InstancePath, 'F', "s")} {sm} {sp} {sense} {N(n)}", ec.InstancePath + " (secondary)");
        }

        private void Controlled(ElaboratedComponent ec, char letter, string key, double def)
        {
            if (Real(ec, "T", 0) != 0) { Refuse(ec, "its delay T has no counterpart on the SPICE dialect's controlled source."); return; }
            double g = letter == 'E' && !Has(ec, "E") && Has(ec, "Gain") ? Real(ec, "Gain", def) : Real(ec, key, def);
            Line($"{_names.Instance(ec.InstancePath, letter)} {Node(ec.Nodes[0])} {Node(ec.Nodes[1])} {Node(ec.Nodes[2])} {Node(ec.Nodes[3])} {N(g)}",
                 ec.InstancePath);
        }

        /// <summary>The F and H elements (brief S2L-3): the controlling current is that of the zero-volt <c>V</c> an IProbe is written as, named in the line.</summary>
        private void CurrentControlled(ElaboratedComponent ec, char letter, string key, string? probePath)
        {
            if (probePath is null) { Refuse(ec, "its control IProbe was not resolved."); return; }
            Line($"{_names.Instance(ec.InstancePath, letter)} {Node(ec.Nodes[0])} {Node(ec.Nodes[1])} {_names.Instance(probePath, 'V')} {N(Real(ec, key, 1))}",
                 ec.InstancePath);
        }

        private void Probe(ElaboratedComponent ec)
        {
            string deck = _names.Instance(ec.InstancePath, 'V');
            _vsourceDeck[ec.InstancePath] = deck;
            _probePaths.Add(ec.InstancePath);
            Line($"{deck} {Node(ec.Nodes[0])} {Node(ec.Nodes[1])} DC 0", ec.InstancePath);
        }

        private void Termination(ElaboratedComponent ec)
        {
            // a Port or Term inside a sub-cell loads nothing (PortModel.TerminationAdmittance, which the native run stamps
            // through): written as a resistor it added a load the native run does not have
            if (ec.InstancePath.Contains('.')) return;
            Complex z = new(50, 0);
            if (ec.Parameters.TryGetValue("Z", out var v))
                z = v.Kind switch { ValueKind.Real => v.AsReal(), ValueKind.Complex => v.AsComplex(), _ => Complex.NaN };
            if (z.Imaginary != 0 || !(z.Real > 0))
            {
                Refuse(ec, $"its impedance Z={z.Real.ToString("G6", Inv)}{(z.Imaginary >= 0 ? "+" : "-")}j{Math.Abs(z.Imaginary).ToString("G6", Inv)} Ω "
                         + "is not a positive resistance, and a reactive termination is a frequency-defined element.");
                return;
            }
            if (req.Sp is not null) { SpPort(ec, z.Real); return; }
            Line($"{_names.Instance(ec.InstancePath, 'R')} {Node(ec.Nodes[0])} {Node(ec.Nodes.Length > 1 ? ec.Nodes[1] : 0)} {N(z.Real)}",
                 ec.InstancePath);
        }

        /// <summary>A port of the S-parameter analysis: kept until every port is known, since ngspice numbers them from 1 without a gap.</summary>
        private void SpPort(ElaboratedComponent ec, double z0)
        {
            int num = (int)Real(ec, "Num", _ports.Count + 1);
            if (!_ports.TryAdd(num, (ec.InstancePath, Node(ec.Nodes[0]), Node(ec.Nodes.Length > 1 ? ec.Nodes[1] : 0), z0)))
                Refuse(ec, $"port {num} is also {_ports[num].Path}; give each port its own Num.");
        }

        // ── sources ──────────────────────────────────────────────────────

        /// <summary>A current source's nets, written swapped: the dialect's I sinks from its first node, circuitRF's delivers
        /// into it.</summary>
        // brief VCK-4 — a VOLTAGE source with an AC stimulus ends on an internal net, and a second source carrying only the stimulus goes from
        // there to its real second terminal: the two in series are the source's own value plus AcMag, whatever form its line takes. A
        // current source's stimulus is a source beside it.
        private readonly Dictionary<string, (string Mid, string To)> _acSplit = new(StringComparer.Ordinal);

        private (string A, string B) Nets(ElaboratedComponent ec, bool current)
        {
            if (current) return (Node(ec.Nodes[1]), Node(ec.Nodes[0]));
            string b = Node(ec.Nodes[1]);
            if (req.Ac is not null && ec.AcStimulus is { } ac && ac != System.Numerics.Complex.Zero)
            {
                string mid = _names.Internal(ec.InstancePath + "_ac");
                _acSplit[ec.InstancePath] = (mid, b);
                b = mid;
            }
            return (Node(ec.Nodes[0]), b);
        }

        /// <summary>The element that states a source's AcMag and AcPhase (degrees), after the source's own line(s).</summary>
        private void AcStimulusElement(ElaboratedComponent ec, bool current)
        {
            if (req.Ac is null || ec.AcStimulus is not { } ac || ac == System.Numerics.Complex.Zero) return;
            string keys = $"DC 0 AC {N(ac.Magnitude)} {N(Math.Round(ac.Phase * 180 / Math.PI, 9))}";
            if (current)
            {
                var (a, b) = Nets(ec, true);
                Line($"{_names.Instance(ec.InstancePath, 'I', "ac")} {a} {b} {keys}", ec.InstancePath + " (AC stimulus)");
            }
            else if (_acSplit.TryGetValue(ec.InstancePath, out var m))
                Line($"{_names.Instance(ec.InstancePath, 'V', "ac")} {m.Mid} {m.To} {keys}", ec.InstancePath + " (AC stimulus)");
        }

        private void DcSource(ElaboratedComponent ec, bool current)
        {
            double v = current ? (Has(ec, "Idc") ? Real(ec, "Idc", 0) : Real(ec, "I", 0)) : (Has(ec, "Vdc") ? Real(ec, "Vdc", 0) : Real(ec, "V", 0));   // VdcModel reads Vdc, else V
            var (a, b) = Nets(ec, current);
            string deck = _names.Instance(ec.InstancePath, current ? 'I' : 'V');
            if (!current) _vsourceDeck[ec.InstancePath] = deck;
            Line($"{deck} {a} {b} DC {N(v)}", ec.InstancePath);
        }

        private void Waveform(ElaboratedComponent ec, WaveformSourceModel w)
        {
            bool current = w.IsCurrent;
            var (a, b) = Nets(ec, current);
            string deck = _names.Instance(ec.InstancePath, w.Waveform == WaveformKind.Expr ? 'B' : current ? 'I' : 'V');
            double at0 = w.ValueAt(0);
            if (!req.IsTransient)
            {
                // no time in this deck: the waveform is its DC value, whatever it does at t = 0
                deck = _names.Instance(ec.InstancePath, current ? 'I' : 'V');
                if (!current) _vsourceDeck[ec.InstancePath] = deck;
                Line($"{deck} {a} {b} DC {N(w.SteadyValue)}", ec.InstancePath);
                return;
            }
            if (w.SteadyValue != at0 && !_uic)
            {
                Refuse(ec, $"its Dc ({N(w.SteadyValue)}) differs from its value at t = 0 ({N(at0)}): the SPICE dialect's operating point "
                         + "takes a waveform source at t = 0, so the operating point would not be circuitRF's. Use InitialState=zero, "
                         + "or remove Dc.");
                return;
            }
            string body;
            switch (w.Waveform)
            {
                case WaveformKind.Pulse:
                {
                    var p = w.PulseShape;
                    foreach (var (key, value) in new[] { ("Rise", p.Rise), ("Fall", p.Fall), ("Width", p.Width) })
                        if (value == 0)
                        {
                            Refuse(ec, $"{key}=0: the SPICE dialect reads a zero {key.ToLowerInvariant()} as its default (the output step "
                                     + "or the stop time), so the pulse would not be this one. State a nonzero time.");
                            return;
                        }
                    double width = double.IsPositiveInfinity(p.Width) ? Math.Max(_stop, p.Delay + p.Rise) * 2 : p.Width;
                    double period = p.Period > 0 ? p.Period : Math.Max(2 * _stop, p.Delay + p.Rise + width + p.Fall) * 2;
                    body = $"PULSE({N(p.V1)} {N(p.V2)} {N(p.Delay)} {N(p.Rise)} {N(p.Fall)} {N(width)} {N(period)})";
                    break;
                }
                case WaveformKind.Exp:
                {
                    var e = w.ExpShape;
                    double d2 = double.IsPositiveInfinity(e.Delay2) ? 2 * Math.Max(_stop, e.Delay1) + 1 : e.Delay2;
                    if (d2 == 0) { Refuse(ec, "Delay2=0: the SPICE dialect reads it as Delay1 plus its output step."); return; }
                    body = $"EXP({N(e.V1)} {N(e.V2)} {N(e.Delay1)} {N(e.Tau1)} {N(d2)} {N(e.Tau2)})";
                    break;
                }
                case WaveformKind.Sffm:
                {
                    var s = w.SffmShape;
                    if (s.Carrier == 0) { Refuse(ec, "Carrier=0: the SPICE dialect reads it as 1/Stop."); return; }
                    if (s.Signal == 0 && s.ModIndex != 0) { Refuse(ec, "Signal=0 with a modulation index: the SPICE dialect reads it as 1/Stop."); return; }
                    body = $"SFFM({N(s.Offset)} {N(s.Amplitude)} {N(s.Carrier)} {N(s.ModIndex)} {N(s.Signal == 0 ? 1 / _stop : s.Signal)})";
                    break;
                }
                case WaveformKind.Pwl:
                {
                    var p = w.PwlShape;
                    var pts = new StringBuilder();
                    for (int i = 0; i < p.Times.Count; i++) pts.Append(i == 0 ? "" : " ").Append(N(p.Times[i])).Append(' ').Append(N(p.Values[i]));
                    body = $"PWL({pts})" + (p.Repeat ? $" r={N(p.Times[0])}" : "");
                    break;
                }
                default:
                {
                    var (expr, scope) = w.ExprShape;
                    if (expr is null) { Refuse(ec, "it has no expression."); return; }
                    string? text = SpiceExpressionWriter.Write(expr, name =>
                        name == TimeVariable.Name ? "time"
                        : scope.TryGetValue(name, out var v) && v.Kind == ValueKind.Real ? $"({N(v.AsReal())})"
                        : _globals.TryGetValue(name, out var g) && g.Kind == ValueKind.Real ? $"({N(g.AsReal())})"
                        : null, out string? why);
                    if (text is null) { Refuse(ec, why!); return; }
                    Line($"{deck} {a} {b} {(current ? "I" : "V")}={text}", ec.InstancePath);
                    return;
                }
            }
            if (!current) _vsourceDeck[ec.InstancePath] = deck;
            Line($"{deck} {a} {b} DC {N(at0)} {body}", ec.InstancePath);
        }

        /// <summary>The shaping keys of a tone source (note §6.2): Delay, Ramp, Damping.</summary>
        

        /// <summary>One tone as the dialect's SIN: offset, amplitude, frequency, delay, damping and the SINE's phase in degrees
        /// (a tone's phasor is a cosine's: cos(x + φ) = sin(x + φ + 90°)).</summary>
        private static string Sin(double dc, double hz, Complex phasor, double delay, double damping) =>
            $"SIN({N(dc)} {N(phasor.Magnitude)} {N(hz)} {N(delay)} {N(damping)} {N(phasor.Phase * 180 / Math.PI + 90)})";

        /// <summary>A ramped tone as a behavioural source in time: dc + env(t)·|p|·cos(2πf(t − Delay) + arg p), env the raised
        /// cosine over Ramp times e^(−Damping (t − Delay)), zero before Delay — the transient engine's own envelope.</summary>
        private static string Ramped(double dc, IEnumerable<(double Hz, Complex P)> tones, double delay, double ramp, double damping)
        {
            string tau = $"(time-({N(delay)}))";
            string env = ramp > 0
                ? $"((time<({N(delay)})) ? 0 : ((({tau})<({N(ramp)})) ? (0.5*(1-cos({N(Math.PI / ramp)}*{tau}))) : 1))"
                : $"((time<({N(delay)})) ? 0 : 1)";
            if (damping != 0) env = $"({env}*pow({SpiceExpressionWriter.E},-({N(damping)})*{tau}))";
            var sum = string.Join("+", tones.Select(t => $"({N(t.P.Magnitude)})*cos({N(2 * Math.PI * t.Hz)}*{tau}+({N(t.P.Phase)}))"));
            return $"({N(dc)})+{env}*({sum})";
        }

        private void Tone(ElaboratedComponent ec, ToneSourceModelBase ts)
        {
            bool current = ts is CurrentToneSourceModel;
            var (a, b) = Nets(ec, current);
            var (delay, ramp, damping) = Shape(ec);
            double dc = ts.DcValue;
            var tones = new List<(double Hz, Complex P)>();
            foreach (var (hz, p) in ts.Tones)
            {
                if (Math.Abs(hz) < 1e-9) dc += p.Real;   // a tone at 0 Hz is part of the DC level, its real part
                else if (req.IsTransient) tones.Add((hz, p));     // no time in any other deck: a tone is its DC value
            }
            // A delayed tone is the behavioural source too: the dialect's SIN holds VO + VA·sin(PHASE) before its delay (measured on
            // ngspice 47: a cosine tone sat at its full amplitude), where circuitRF's tone is zero until Delay.
            if ((ramp > 0 || delay > 0) && tones.Count > 0)
            {
                Line($"{_names.Instance(ec.InstancePath, 'B')} {a} {b} {(current ? "I" : "V")}={Ramped(dc, tones, delay, ramp, damping)}",
                     ec.InstancePath);
                return;
            }
            if (tones.Count == 0)
            {
                string d = _names.Instance(ec.InstancePath, current ? 'I' : 'V');
                if (!current) _vsourceDeck[ec.InstancePath] = d;
                Line($"{d} {a} {b} DC {N(dc)}", ec.InstancePath);
                return;
            }
            if (!current)
            {
                // one SIN per tone in series, the first carrying the offset; the branch current every one carries is the source's
                string from = a;
                for (int k = 0; k < tones.Count; k++)
                {
                    string to = k == tones.Count - 1 ? b : _names.Internal($"{ec.InstancePath}_t{k + 1}");
                    string deck = k == 0 ? _names.Instance(ec.InstancePath, 'V') : _names.Instance(ec.InstancePath, 'V', $"t{k + 1}");
                    if (k == 0) _vsourceDeck[ec.InstancePath] = deck;
                    Line($"{deck} {from} {to} {Sin(k == 0 ? dc : 0, tones[k].Hz, tones[k].P, delay, damping)}",
                         k == 0 ? ec.InstancePath : $"{ec.InstancePath} (tone {k + 1})");
                    from = to;
                }
                return;
            }
            for (int k = 0; k < tones.Count; k++)
            {
                string deck = k == 0 ? _names.Instance(ec.InstancePath, 'I') : _names.Instance(ec.InstancePath, 'I', $"t{k + 1}");
                Line($"{deck} {a} {b} {Sin(k == 0 ? dc : 0, tones[k].Hz, tones[k].P, delay, damping)}",
                     k == 0 ? ec.InstancePath : $"{ec.InstancePath} (tone {k + 1})");
            }
        }

        private void P1Tone(ElaboratedComponent ec, P1ToneModel p1)
        {
            if (p1.HasHarmonicTerminations)
            {
                Refuse(ec, "its harmonic terminations Z[k] other than Z[1] are a frequency-defined impedance.");
                return;
            }
            Complex z = p1.GetDeclaredZ(1);
            if (z.Imaginary != 0 || !(z.Real > 0))
            {
                Refuse(ec, "its impedance Z is not a positive resistance, and a reactive source impedance is a frequency-defined element.");
                return;
            }
            if (req.Sp is not null && !ec.InstancePath.Contains('.')) { SpPort(ec, z.Real); return; }
            if (!req.IsTransient)
            {
                Line($"{_names.Instance(ec.InstancePath, 'R')} {Node(ec.Nodes[0])} {Node(ec.Nodes.Length > 1 ? ec.Nodes[1] : 0)} {N(z.Real)}", ec.InstancePath + " (Z)");
                return;
            }
            double pavl = Math.Pow(10.0, (p1.PavlDbm - 30.0) / 10.0);
            double vs = Math.Sqrt(8.0 * pavl * z.Real);
            var phasor = Complex.FromPolarCoordinates(vs, p1.PhaseRad);
            var (delay, ramp, damping) = Shape(ec);
            string ext = Node(ec.Nodes[0]), rf = Node(ec.Nodes.Length > 1 ? ec.Nodes[1] : 0);
            string drv = _names.Internal(ec.InstancePath + "_drv");
            string src = ramp > 0 || delay > 0   // a delayed tone as the behavioural source, for the reason Tone gives
                ? $"{_names.Instance(ec.InstancePath, 'B')} {drv} {rf} V={Ramped(0, [(p1.FreqHz, phasor)], delay, ramp, damping)}"
                : $"{_names.Instance(ec.InstancePath, 'V')} {drv} {rf} {Sin(0, p1.FreqHz, phasor, delay, damping)}";
            Line(src, ec.InstancePath);
            Line($"{_names.Instance(ec.InstancePath, 'R', "z")} {ext} {drv} {N(z.Real)}", ec.InstancePath + " (Z)");
        }

        // ── the switch, the SDD ──────────────────────────────────────────

        private void Switch(ElaboratedComponent ec, VSwitchModel sw)
        {
            if (sw.Hyst != 0) { Refuse(ec, "its hysteresis is a state the SPICE dialect's behavioural source cannot hold."); return; }
            string p = Node(ec.Nodes[0]), n = Node(ec.Nodes[1]), cp = Node(ec.Nodes[2]), cn = Node(ec.Nodes[3]);
            double lnOff = -Math.Log(sw.Roff), lnOn = -Math.Log(sw.Ron);
            // ln g = ln gOff + (ln gOn − ln gOff)(3u² − 2u³), u = (vc − Voff)/(Von − Voff) clamped to [0, 1] (VSwitchModel)
            string u = $"min(max((V({cp},{cn})-({N(sw.Voff)}))/({N(sw.Von - sw.Voff)}),0),1)";
            string g = $"pow({SpiceExpressionWriter.E},({N(lnOff)})+({N(lnOn - lnOff)})*(3*{u}*{u}-2*{u}*{u}*{u}))";
            Line($"{_names.Instance(ec.InstancePath, 'B')} {p} {n} I=V({p},{n})*{g}", ec.InstancePath);
        }

        private void Sdd(ElaboratedComponent ec)
        {
            int ports = (int)Real(ec, "SddPortCount", 0);
            if (ports <= 0 || ec.Nodes.Length < 2 * ports) { Refuse(ec, "its port count does not match its nets."); return; }
            var current = new Dictionary<int, string>();
            var charge = new Dictionary<int, string>();
            var voltage = new Dictionary<int, string>();
            var controls = new Dictionary<int, string>();
            var numeric = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var (key, v) in ec.Parameters)
            {
                var m = ComponentModelFactory.RxSddEquation.Match(key);
                string Text() => v.Kind == ValueKind.String ? v.AsString().Trim().Trim('"') : v.ToString()!;
                if (!m.Success)
                {
                    if (v.Kind == ValueKind.Real && !key.StartsWith("__", StringComparison.Ordinal)) numeric[key] = v.AsReal();
                    continue;
                }
                if (m.Groups[1].Success)
                {
                    int p = int.Parse(m.Groups[2].Value, Inv), w = m.Groups[3].Success ? int.Parse(m.Groups[3].Value, Inv) : 0;
                    if (w == 0) current[p] = Text();
                    else if (w == 1) charge[p] = Text();
                    else { Refuse(ec, $"its {key} is a frequency-weighted term (H[{w}]), which has no time-domain spelling."); return; }
                }
                else if (m.Groups[12].Success) charge[int.Parse(m.Groups[13].Value, Inv)] = Text();
                else if (m.Groups[4].Success) voltage[int.Parse(m.Groups[5].Value, Inv)] = Text();
                else if (m.Groups[6].Success) controls[int.Parse(m.Groups[7].Value, Inv)] = Text();
                else if (m.Groups[8].Success)
                {
                    if (Text() != "1") { Refuse(ec, $"its {key} names a port of a multi-port control reference, which the SPICE dialect's i() cannot read."); return; }
                }
            }
            foreach (var (n, target) in controls)
                if (Sibling(ec.InstancePath, target) is { } src && !WrittenAsV(src, req.IsTransient))
                {
                    Refuse(ec, $"it reads the current of '{target}' ({src.ComponentType}), which ngspice cannot (C[{n}]).");
                    return;
                }
            string Pin(int p, int k) => Node(ec.Nodes[2 * (p - 1) + k]);
            string? Ref(string name)
            {
                if (name == TimeVariable.Name) return "time";
                if (name.Length > 2 && name[0] == '_' && name[1] == 'v' && int.TryParse(name[2..], NumberStyles.None, Inv, out int p) && p >= 1 && p <= ports)
                    return $"V({Pin(p, 0)},{Pin(p, 1)})";
                if (name.Length > 2 && name[0] == '_' && name[1] == 'c' && int.TryParse(name[2..], NumberStyles.None, Inv, out int c) && controls.TryGetValue(c, out var target))
                {
                    var src = Sibling(ec.InstancePath, target);
                    if (src is null || !WrittenAsV(src, req.IsTransient)) return null;
                    return $"i({_names.Instance(src.InstancePath, 'V')})";
                }
                if (numeric.TryGetValue(name, out double d)) return $"({N(d)})";
                if (_globals.TryGetValue(name, out var g) && g.Kind == ValueKind.Real) return $"({N(g.AsReal())})";
                return null;
            }
            string? Expr(string text, string what)
            {
                Expressions.Expr ast;
                try { ast = Parser.Parse(text); }
                catch (Exception ex) { Refuse(ec, $"its {what} does not parse ({ex.Message.TrimEnd('.')})."); return null; }
                string? s = SpiceExpressionWriter.Write(ast, Ref, out string? why);
                if (s is null) Refuse(ec, why! + (why!.Contains("i()") ? "" : $" (in {what})") + ".");
                return s;
            }
            for (int p = 1; p <= ports; p++)
            {
                if (voltage.ContainsKey(p) && (current.ContainsKey(p) || charge.ContainsKey(p)))
                {
                    Refuse(ec, $"its port {p} holds both a voltage and a current or charge equation.");
                    return;
                }
                string a = Pin(p, 0), b = Pin(p, 1);
                if (current.TryGetValue(p, out var ie) && Expr(ie, $"I[{p},0]") is { } i)
                    Line($"{_names.Instance(ec.InstancePath, 'B', $"i{p}")} {a} {b} I={i}", $"{ec.InstancePath} I[{p},0]");
                if (voltage.TryGetValue(p, out var ve) && Expr(ve, $"V[{p}]") is { } v)
                    Line($"{_names.Instance(ec.InstancePath, 'B', $"v{p}")} {a} {b} V={v}", $"{ec.InstancePath} V[{p}]");
                if (charge.TryGetValue(p, out var qe) && Expr(qe, $"I[{p},1]") is { } q)
                {
                    // the charge idiom inverted (spice-models.md §8.8): V(a) − V(mid) = V(a,b) − q holds V(mid,b) = q on a 1 F
                    // capacitor, whose current a → mid → b is dq/dt.
                    string mid = _names.Internal($"{ec.InstancePath}_q{p}");
                    Line($"{_names.Instance(ec.InstancePath, 'B', $"q{p}")} {a} {mid} V=V({a},{b})-({q})", $"{ec.InstancePath} I[{p},1]");
                    Line($"{_names.Instance(ec.InstancePath, 'C', $"q{p}")} {mid} {b} 1", $"{ec.InstancePath} I[{p},1] (1 F)");
                }
            }
        }

        // ── Verilog-A (R-trn6-5) ─────────────────────────────────────────

        private void VerilogA(ElaboratedComponent ec, ExternalDeviceModel ext)
        {
            if (VerilogAFileResolver.ModelFileIn(ext.ProviderName) is not { Length: > 0 } file)
            {
                Refuse(ec, "a device a kit's worker evaluates has no compiled model the SPICE dialect can load.");
                return;
            }
            string? osdi = file;
            if (!OsdiBuilds.IsCompiled(file))
            {
                if (!req.CompileVerilogA) osdi = null;     // a check writes no deck, so there is nothing to name
                else
                {
                    try { osdi = VerilogASourceCompiler.Compile(file); }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        Refuse(ec, $"its Verilog-A source could not be compiled to the .osdi the SPICE dialect loads ({ex.Message.TrimEnd('.')}).");
                        return;
                    }
                }
            }
            // beside the deck under a plain name: pre_osdi reads the rest of its line as the path, quotes included, and cannot open one with a space
            // (measured on ngspice 47)
            if (osdi is not null && _osdi.All(o => o.SourcePath != osdi)) _osdi.Add(new DeckFile($"veriloga{_osdi.Count + 1}.osdi", osdi));
            int pins = ext.ConnectedPinCount ?? ext.ExternalPinCount;
            string model = _names.Model("osdi_", ec.InstancePath);
            var parms = new List<string>();
            foreach (var (k, v) in ec.Parameters)
            {
                if (k.StartsWith("__", StringComparison.Ordinal) || k is "File" or "Model" or "Pins" or "m" || k == Temperature.AbsoluteParamName
                    || k == Temperature.DeltaParamName) continue;
                if (v.Kind == ValueKind.Real) parms.Add($"{k}={N(v.AsReal())}");
                else { Refuse(ec, $"its parameter {k} is {v.Kind}, which the dialect's model line cannot carry."); return; }
            }
            double tC = Temperature.ResolveDeviceC(ec.Parameters, _nl.AmbientC);
            string nodes = string.Join(' ', ec.Nodes.Take(pins).Select(Node));
            // the instance line takes only the parameters a module declares type="instance"; the model line takes them all, and each device has one of its own
            Line($".model {model} {ext.Descriptor.TypeId}" + (parms.Count > 0 ? " " + string.Join(' ', parms) : ""), ec.InstancePath + " (model)");
            Line($"{_names.Instance(ec.InstancePath, 'N')} {nodes} {model}"
                 + (ec.Multiplicity != 1 ? $" m={N(ec.Multiplicity)}" : "") + $" temp={N(tC)}", ec.InstancePath);
        }

        // ── the four device models (R-trn6-3) ────────────────────────────

        private void Device(ElaboratedComponent ec, SpiceDeviceModel m)
        {
            double tDev = Temperature.ResolveDeviceC(ec.Parameters, _nl.AmbientC);
            double tnom = Real(ec, "Tnom", Temperature.NominalC);
            if (Math.Abs(tDev - tnom) > 1e-9)
            {
                Refuse(ec, $"it runs at {N(tDev)} °C, not its Tnom of {N(tnom)} °C, and circuitRF's junction temperature relations "
                         + "(a temperature-dependent bandgap) are not the SPICE dialect's; away from Tnom the two models are different equations.");
                return;
            }
            var card = new List<string>();
            var inst = new List<string>();
            bool refused = false;
            foreach (var row in m.Parameters)
            {
                bool stated = Has(ec, row.CircuitRf);
                double value = stated ? Real(ec, row.CircuitRf, row.CircuitRfDefault) : row.CircuitRfDefault;
                if (double.IsNaN(value) && !stated && row.CircuitRf == "Vto")
                    value = ec.ComponentType.EndsWith("_P", StringComparison.OrdinalIgnoreCase) ? -1.0 : 1.0;
                // Level 3 with no Tox (the only Tox that reaches here; a stated one is refused): circuitRF has no oxide, so ETA,
                // DELTA and VMAX, which act through Cox, do nothing, and the card's TOX below switches them off in the dialect too
                if (m.Level == 3 && row.CircuitRf is "Eta" or "Delta" or "Vmax") continue;
                switch (row.Status)
                {
                    case SpiceParameterStatus.NoEffect: continue;
                    case SpiceParameterStatus.NoCounterpart:
                        if (value != row.CircuitRfDefault)
                        {
                            Refuse(ec.InstancePath, "", SpiceDeviceTable.NoCounterpart(ec.InstancePath, row, m)
                                [(ec.InstancePath.Length + 2)..] + ".");
                            refused = true;
                        }
                        continue;
                }
                if (row.CircuitRf == "Nbv")
                {
                    // the dialect's NBV defaults to N; written unless it already equals N
                    double nEm = Has(ec, "N") ? Real(ec, "N", 1) : 1;
                    if (value != nEm) card.Add($"NBV={N(value)}");
                    continue;
                }
                bool sameDefault = row.DialectDefault is double dd && dd == row.CircuitRfDefault && !double.IsNaN(row.CircuitRfDefault);
                if (sameDefault && value == row.CircuitRfDefault) continue;
                (row.OnInstance ? inst : card).Add($"{row.Dialect}={N(value)}");
            }
            if (refused) return;
            if (m.Level == 3)
            {
                // Measured on ngspice 47: a level-3 card with no TOX takes 100 nm, and with it Meyer's gate capacitance (2.3 pF
                // on a 100 um x 100 um device in saturation) that circuitRF's card, stating no Tox, does not have. At 1e6 m that
                // charge is 1e-13 of it and every Cox-dependent term is off, as circuitRF's are.
                card.Add("TOX=1e6");
                _el.Append("* ").Append(ec.InstancePath)
                   .AppendLine(": TOX=1e6 — circuitRF's card states no oxide, so it has no gate charge; the dialect's level 3 would take 100 nm.");
            }
            string type = m.CardType(ec.ComponentType);
            string cardName = _names.Model("m_", ec.InstancePath);
            string level = m.Level is int lv ? $" LEVEL={lv}" : "";
            Line($".model {cardName} {type}({level.TrimStart()}{(level.Length > 0 && card.Count > 0 ? " " : "")}{string.Join(' ', card)})",
                 ec.InstancePath + " (model)");
            string nodes = string.Join(' ', DrawnTerminals(ec).Take(m.Terminals).Select(Node));
            if (ec.Multiplicity != 1) inst.Add($"m={N(ec.Multiplicity)}");
            inst.Add($"temp={N(tDev)}");
            Line($"{_names.Instance(ec.InstancePath, m.Letter)} {nodes} {cardName} {string.Join(' ', inst)}", ec.InstancePath);
        }

        /// <summary>
        /// brief TRN-7 — a device's DRAWN terminals in the dialect's order (diode a k; BJT c b e; MOS d g s b). The elaborator
        /// expands them into the model's ports (Elaborator: a diode with Rs is (a, int), (int, k); a BJT's four junction ports and a
        /// MOS's six branches come first, its ohmic resistors' pairs after), so the first nets of <see cref="ElaboratedComponent.Nodes"/>
        /// are internal pins, not terminals. The dialect's card carries RS/RB/RE/RC/RD itself and makes its own internal nodes.
        /// </summary>
        

        // ── lines (R-trn6-9) and fits (R-trn6-8) ─────────────────────────

        

        private void UniformLine(ElaboratedComponent ec, IUniformLine line)
        {
            if (line.Ends(ec.Nodes) is not { } ends) { Refuse(ec, "it is not a ground-referenced two-conductor line here."); return; }
            string a = Node(ends.A), b = Node(ends.B), rf = Node(ec.ReferenceNode);
            double fHi = Math.Max(_fMax, 1), fLo = fHi / 3;
            if (Lossless(line, fHi, fLo, out double z0, out double tau))
            {
                if (tau == 0) { Refuse(ec, "it has no length."); return; }
                Line($"{_names.Instance(ec.InstancePath, 'T')} {a} {rf} {b} {rf} Z0={N(z0)} TD={N(tau)}", ec.InstancePath);
                return;
            }
            if (_rlgc)
            {
                if (ec.ReferenceNode != 0) { Refuse(ec, "the SPICE dialect's TXL is referred to ground, and this line has a reference net."); return; }
                if (_lineHz is not double f || !(f > 0))
                {
                    Refuse(ec, "SpiceLineFreq=auto takes the highest frequency a source plays, and no source plays one; state SpiceLineFreq.");
                    return;
                }
                var (zc, gl) = line.LineAt(f);
                var rlgc = SpiceLineFit.FromLine(zc, gl, f);
                if (!(rlgc.L > 0) || !(rlgc.C > 0)) { Refuse(ec, $"its fit at {Hz(f)} has a non-positive L or C."); return; }
                double lo = 1 / _stop, hi = Math.Max(_fMax, lo * 1.0001);
                var (worst, at) = SpiceLineFit.LargestDeltaS(x => line.LineAt(x), rlgc, SpiceLineFit.Grid(lo, hi));
                var rep = new SpiceLineReport(ec.InstancePath, "TXL", f, worst, at, lo, hi, rlgc, null);
                _lines.Add(rep);
                string model = _names.Model("txl_", ec.InstancePath);
                _el.Append("* ").AppendLine(rep.Sentence);
                Line($".model {model} txl R={N(rlgc.R)} L={N(rlgc.L)} G={N(rlgc.G)} C={N(rlgc.C)} length=1", ec.InstancePath + " (model)");
                Line($"{_names.Instance(ec.InstancePath, 'Y')} {a} 0 {b} 0 {model} LEN=1", ec.InstancePath);
                return;
            }
            if (_fitSet is not null && _fitSet.Lines.TryGetValue(ec.InstancePath, out var res)) { FitLine(ec, res); return; }
            if (_fitSet is not null && _fitSet.Blocks.TryGetValue(ec.InstancePath, out var blk)) { FitBlock(ec, blk); return; }
            Refuse(ec, _fitSet is not null && _fitSet.Refusals.TryGetValue(ec.InstancePath, out var why)
                ? $"SpiceFit=yes could not realize it: {why}"
                : "a lossy or dispersive line has no exact counterpart in the SPICE dialect."
                + Hint(" SpiceLines=rlgc writes it as the dialect's TXL fitted at SpiceLineFreq; SpiceFit=yes as circuitRF's delay and causal residual."));
        }

        private void CoupledPair(ElaboratedComponent ec, ICoupledPair pair)
        {
            if (!_rlgc)
            {
                Refuse(ec, "a coupled pair has no exact counterpart in the SPICE dialect."
                         + Hint(" SpiceLines=rlgc writes it as the dialect's CPL fitted at SpiceLineFreq."));
                return;
            }
            if (ec.Nodes.Length != 4 || ec.ReferenceNode != 0) { Refuse(ec, "the SPICE dialect's CPL is referred to ground, four nets."); return; }
            if (_lineHz is not double f || !(f > 0))
            {
                Refuse(ec, "SpiceLineFreq=auto takes the highest frequency a source plays, and no source plays one; state SpiceLineFreq.");
                return;
            }
            var m = pair.PairAt(f);
            var (p, _, _) = SpiceLineFit.FromPair(m.Ze, m.GammaLengthEven, m.Zo, m.GammaLengthOdd, f);
            double scaleR = Math.Max(Math.Abs(p.Self.R), 1e-300), scaleG = Math.Max(Math.Abs(p.Self.G), 1e-300);
            if (Math.Abs(p.Mutual.R) > 1e-9 * scaleR && Math.Abs(p.Mutual.R) > 0 || Math.Abs(p.Mutual.G) > 1e-9 * scaleG && Math.Abs(p.Mutual.G) > 0)
            {
                Refuse(ec, $"its two modes lose differently at {Hz(f)}, so its resistance or conductance matrix has an off-diagonal term, and the "
                         + "SPICE dialect's CPL takes R and G as diagonals only.");
                return;
            }
            var written = new SpiceRlgcPair(p.Self, p.Mutual with { R = 0, G = 0 });
            double lo = 1 / _stop, hi = Math.Max(_fMax, lo * 1.0001);
            var (worst, at) = SpiceLineFit.LargestDeltaS(x => pair.PairAt(x), written, SpiceLineFit.Grid(lo, hi));
            var rep = new SpiceLineReport(ec.InstancePath, "CPL", f, worst, at, lo, hi, written.Self, written.Mutual);
            _lines.Add(rep);
            string model = _names.Model("cpl_", ec.InstancePath);
            var s = written.Self; var mu = written.Mutual;
            _el.Append("* ").AppendLine(rep.Sentence);
            Line($".model {model} CPL length=1 R={N(s.R)} 0 {N(s.R)} L={N(s.L)} {N(mu.L)} {N(s.L)} G={N(s.G)} 0 {N(s.G)} C={N(s.C)} {N(mu.C)} {N(s.C)}",
                 ec.InstancePath + " (model)");
            Line($"{_names.Instance(ec.InstancePath, 'P')} {Node(ec.Nodes[0])} {Node(ec.Nodes[2])} 0 {Node(ec.Nodes[1])} {Node(ec.Nodes[3])} 0 {model} LEN=1",
                 ec.InstancePath);
        }

        private void Lumped(ElaboratedComponent ec, ILumpedNetwork ln)
        {
            if (ln.Lumped is not { } net)
            {
                if (_fitSet is not null && _fitSet.Blocks.TryGetValue(ec.InstancePath, out var blk)) { FitBlock(ec, blk); return; }
                Refuse(ec, _fitSet is not null && _fitSet.Refusals.TryGetValue(ec.InstancePath, out var why)
                    ? $"SpiceFit=yes could not realize it: {why}"
                    : "its model varies with frequency (its arms are lines), so it is not a fixed lumped network."
                    + Hint(" SpiceFit=yes writes circuitRF's rational fit of it."));
                return;
            }
            var internals = Enumerable.Range(0, net.Internal).Select(k => _names.Internal($"{ec.InstancePath}_n{k + 1}")).ToArray();
            string At(int k) => k == LumpedNetwork.Ground ? Node(ec.ReferenceNode) : k < net.Ports ? Node(ec.Nodes[k]) : internals[k - net.Ports];
            int i = 0;
            string Name(int index, char kind) => _names.Instance(ec.InstancePath, kind, index == 1 ? null : $"e{index}");
            foreach (var e in net.Elements)
            {
                i++;
                // A coupling names its two inductors, by their place in the list.
                string ends = e.Kind == 'K' ? $"{Name(e.A + 1, 'L')} {Name(e.B + 1, 'L')}" : $"{At(e.A)} {At(e.B)}";
                Line($"{Name(i, e.Kind)} {ends} {N(e.Value)}", i == 1 ? ec.InstancePath : $"{ec.InstancePath} ({e.Kind}{i})");
            }
        }

        /// <summary>The state rows of a rational transfer driven by <paramref name="u"/> (a dialect expression), each pole a node
        /// on a 1/|a| F capacitor so it carries the size of <paramref name="u"/> — as RationalSnpModel scales its rows — and the
        /// sum Σ R_k x_k as a dialect expression.</summary>
        private string States(string prefix, string u, IReadOnlyList<Complex> poles, Func<int, Complex> residue, string path)
        {
            var terms = new List<string>();
            for (int k = 0; k < poles.Count; k++)
            {
                var a = poles[k];
                double m = a.Magnitude;
                if (a.Imaginary == 0)
                {
                    // (s − a) x = u, y = |a| x: (1/|a|) dy/dt = u + (a/|a|) y; R x = (R/|a|) y
                    string y = _names.Internal($"{prefix}_x{k}");
                    Line($"{_names.Instance(path, 'C', $"{prefix}_x{k}")} {y} 0 {N(1 / m)}", path + " (state)");
                    Line($"{_names.Instance(path, 'B', $"{prefix}_x{k}")} 0 {y} I={u}+({N(a.Real / m)})*V({y})", path + " (state)");
                    terms.Add($"({N(residue(k).Real / m)})*V({y})");
                    continue;
                }
                // the pair a, a*: x1 = z + z~, x2 = j(z − z~); s x1 = σx1 + ωx2 + 2u, s x2 = −ωx1 + σx2; y = |a| x
                string y1 = _names.Internal($"{prefix}_x{k}a"), y2 = _names.Internal($"{prefix}_x{k}b");
                double sg = a.Real / m, om = a.Imaginary / m;
                Line($"{_names.Instance(path, 'C', $"{prefix}_x{k}a")} {y1} 0 {N(1 / m)}", path + " (state)");
                Line($"{_names.Instance(path, 'B', $"{prefix}_x{k}a")} 0 {y1} I=2*({u})+({N(sg)})*V({y1})+({N(om)})*V({y2})", path + " (state)");
                Line($"{_names.Instance(path, 'C', $"{prefix}_x{k}b")} {y2} 0 {N(1 / m)}", path + " (state)");
                Line($"{_names.Instance(path, 'B', $"{prefix}_x{k}b")} 0 {y2} I=({N(-om)})*V({y1})+({N(sg)})*V({y2})", path + " (state)");
                var r = residue(k);
                terms.Add($"({N(r.Real / m)})*V({y1})+({N(r.Imaginary / m)})*V({y2})");
                k++;   // the conjugate is covered by the pair
            }
            return terms.Count == 0 ? "0" : string.Join("+", terms);
        }

        /// <summary>An S-matrix fit as a subcircuit of the deck: per port a current sensor, Z0 in series and a behavioural source
        /// holding V − Z0·I = Σ_j D_ij u_j + Σ R x, with u_j = V_j + Z0·I_j and (s − a) x = u — RationalSnpModel's rows.</summary>
        private void FitBlock(ElaboratedComponent ec, SpiceBlockFit fit)
        {
            int n = fit.Nodes.Count;
            string rf = Node(fit.ReferenceNode);
            var sense = new string[n];
            var u = new string[n];
            _el.Append("* ").Append(ec.InstancePath).AppendLine(": circuitRF's rational fit, not the element itself");
            var tail = new string[n];
            for (int j = 0; j < n; j++)
            {
                string p = Node(fit.Nodes[j]);
                tail[j] = _names.Internal($"{ec.InstancePath}_p{j + 1}");
                sense[j] = _names.Instance(ec.InstancePath, 'V', $"p{j + 1}");
                Line($"{sense[j]} {p} {tail[j]} DC 0", $"{ec.InstancePath} (port {j + 1})");
                u[j] = $"(V({p},{rf})+({N(fit.Z0)})*i({sense[j]}))";
            }
            var stateSum = new List<string>[n];
            for (int i = 0; i < n; i++) stateSum[i] = [];
            for (int j = 0; j < n; j++)
            {
                for (int i = 0; i < n; i++)
                {
                    int ii = i, jj = j;
                    string s = States($"{ec.InstancePath}_s{i + 1}{j + 1}", u[jj], fit.Poles, k => fit.Residues[ii * n + jj][k], ec.InstancePath);
                    if (s != "0") stateSum[i].Add(s);
                }
            }
            for (int i = 0; i < n; i++)
            {
                var terms = new List<string>();
                for (int j = 0; j < n; j++)
                    if (fit.D[i * n + j] != 0) terms.Add($"({N(fit.D[i * n + j])})*{u[j]}");
                terms.AddRange(stateSum[i]);
                string mid = _names.Internal($"{ec.InstancePath}_w{i + 1}");
                Line($"{_names.Instance(ec.InstancePath, 'R', $"z{i + 1}")} {tail[i]} {mid} {N(fit.Z0)} noisy=0", $"{ec.InstancePath} (port {i + 1} Z0)");
                Line($"{_names.Instance(ec.InstancePath, 'B', $"w{i + 1}")} {mid} {rf} V={(terms.Count == 0 ? "0" : string.Join("+", terms))}",
                     $"{ec.InstancePath} (port {i + 1} wave)");
            }
            _fits.Add((ec.InstancePath, SnpRoute.FitSentence("ngspice", ec.InstancePath)));
        }

        /// <summary>A lossy line as its delay and causal residual (brief TRN-4b): at each end V − Zc·I = H~ * W_far(t − τ), the
        /// far wave W = V + Zc·I delayed by a lossless T driven ideally and terminated in its own impedance.</summary>
        private void FitLine(ElaboratedComponent ec, SpiceLineResidual r)
        {
            _el.Append("* ").Append(ec.InstancePath).AppendLine(": a lossless T plus circuitRF's causal residual, not the line itself");
            string a = Node(r.NodeA), b = Node(r.NodeB);
            var ends = new[] { (Near: a, Far: b, Tag: "a"), (Near: b, Far: a, Tag: "b") };
            var sense = new Dictionary<string, string>();
            var tail = new Dictionary<string, string>();
            foreach (var e in ends)
            {
                tail[e.Tag] = _names.Internal($"{ec.InstancePath}_{e.Tag}");
                sense[e.Tag] = _names.Instance(ec.InstancePath, 'V', e.Tag);
                Line($"{sense[e.Tag]} {e.Near} {tail[e.Tag]} DC 0", $"{ec.InstancePath} (end {e.Tag})");
            }
            foreach (var e in ends)
            {
                string other = e.Tag == "a" ? "b" : "a";
                // the far end's outgoing wave, delayed
                string w = _names.Internal($"{ec.InstancePath}_w{other}"), wd = _names.Internal($"{ec.InstancePath}_wd{other}");
                Line($"{_names.Instance(ec.InstancePath, 'B', $"w{other}")} {w} 0 V=V({e.Far})+({N(r.Zc)})*i({sense[other]})", $"{ec.InstancePath} (wave)");
                Line($"{_names.Instance(ec.InstancePath, 'T', $"d{other}")} {w} 0 {wd} 0 Z0=1 TD={N(r.TauS)}", $"{ec.InstancePath} (delay)");
                Line($"{_names.Instance(ec.InstancePath, 'R', $"d{other}")} {wd} 0 1", $"{ec.InstancePath} (delay termination)");
                string sum = States($"{ec.InstancePath}_h{e.Tag}", $"V({wd})", r.Poles, k => r.Residues[k], ec.InstancePath);
                string drive = $"({N(r.D)})*V({wd})" + (sum == "0" ? "" : "+" + sum);
                string mid = _names.Internal($"{ec.InstancePath}_e{e.Tag}");
                Line($"{_names.Instance(ec.InstancePath, 'R', $"z{e.Tag}")} {tail[e.Tag]} {mid} {N(r.Zc)}", $"{ec.InstancePath} (Zc)");
                Line($"{_names.Instance(ec.InstancePath, 'B', $"h{e.Tag}")} {mid} 0 V={drive}", $"{ec.InstancePath} (residual)");
            }
            _fits.Add((ec.InstancePath, $"ngspice ran circuitRF's fit of {ec.InstancePath}, not the element itself"));
        }

        // ── the deck ─────────────────────────────────────────────────────

        private string Assemble(out List<(string Vector, string CircuitRf)> saved)
        {
            var a = req.Analysis;
            var sb = new StringBuilder();
            sb.Append(req.Target switch { AcAnalysis => "* circuitRF AC deck: bench ", DcAnalysis => "* circuitRF DC deck: bench ",
                                          SParameterAnalysis => "* circuitRF S-parameter deck: bench ", _ => "* circuitRF transient deck: bench " }).Append(req.BenchName.Length > 0 ? req.BenchName : "(unnamed)")
              .Append(", analysis ").AppendLine(a.Name);
            sb.Append("* written by circuitRF ").AppendLine(req.Version.Length > 0 ? req.Version : "(unknown version)");
            sb.AppendLine("* names (deck = circuitRF):");
            foreach (var (net, deck) in _names.Nets) sb.Append("*   net ").Append(deck).Append(" = ").AppendLine(net);
            foreach (var (path, deck) in _names.Instances) sb.Append("*   instance ").Append(deck).Append(" = ").AppendLine(path);
            foreach (var l in _lines) sb.Append("* ").AppendLine(l.Sentence);
            foreach (var (_, s) in _fits) sb.Append("* ").AppendLine(s);
            sb.AppendLine();
            if (Mode is { } mode) sb.Append("* the included SPICE files are read as: ngspice -D ngbehavior=").AppendLine(mode);
            foreach (var inc in _includes) sb.AppendLine(inc);
            foreach (var inc in _snp.Includes) sb.Append(".include \"").Append(inc.FileName).AppendLine("\"");
            sb.Append(".temp ").AppendLine(N(_nl.AmbientC));
            if (req.IsTransient)
                sb.Append(".options TNOM=").Append(N(Temperature.NominalC))
                  .Append(" RELTOL=").Append(N(_relTol)).Append(" VNTOL=").Append(N(_vTol)).Append(" ABSTOL=").Append(N(_iTol))
                  .AppendLine(_gear ? " METHOD=GEAR MAXORD=2" : " METHOD=TRAP");
            else sb.Append(".options TNOM=").Append(N(Temperature.NominalC)).AppendLine(req.Ac is null ? " RELTOL=1e-6 VNTOL=1e-9 ABSTOL=1e-13" : "");
            if (a.SpiceOptions.Trim().Length > 0) sb.Append(".options ").AppendLine(a.SpiceOptions.Trim());
            sb.Append(_el);
            if (req.Ac is not null)
            {
                sb.AppendLine(".op");
                foreach (var piece in _pieces) sb.Append(".ac ").AppendLine(AcSweep(piece));
            }
            else if (req.Dc is not null) sb.AppendLine(".op");
            else if (req.Sp is not null)
            {
                foreach (var piece in _pieces) sb.Append(".sp ").AppendLine(AcSweep(piece));
                foreach (var (_, net) in _noiseOutputs)
                    foreach (var piece in _pieces) sb.Append(".noise v(").Append(net).Append(") ").Append(_noiseSource).Append(' ').AppendLine(AcSweep(piece));
            }
            else
            {
                var ics = _ic.Where(kv => kv.Key != "0").ToList();
                if (ics.Count > 0)
                    sb.Append(".ic ").AppendLine(string.Join(' ', ics.Select(kv => $"{InnerVector(kv.Key, "v(") ?? $"v({_names.Net(kv.Key)})"}={N(kv.Value)}")));
                sb.Append(".tran ").Append(N(_step)).Append(' ').Append(N(_stop)).Append(' ').Append(N(_start)).Append(' ').Append(N(_maxStep))
                  .AppendLine(_uic ? " uic" : "");
            }

            saved = [];
            var (_, all) = _nl.Nodes.ResultRows(excludeInternal: true);
            var labeled = all.Where(n => _nl.Nodes.LabeledNames.Contains(n)).ToList();
            // Each net by its OWN name (an alias — a VProbe's — saved as itself named a deck node no element connects to, and
            // the run was refused for the missing vector); nets inside a placed .subckt are the X line's, not the flat deck's.
            foreach (var net in (labeled.Count > 0 ? labeled : all.ToList()).Distinct())
                if (_nl.Nodes.TryGetIndex(net, out int idx) && idx > 0)
                {
                    // an alias and its net both map to the one vector; the .save line names it once
                    string v = InnerVector(_nl.Nodes.NameOf(idx), "v(") is { } inner && _innerNets.Add(net) ? inner
                             : $"v({_names.Net(_nl.Nodes.NameOf(idx))})";
                    if (!saved.Any(x => x.Vector == v && x.CircuitRf == net)) saved.Add((v, net));
                }
            foreach (var p in _probePaths) saved.Add(($"i({_vsourceDeck[p]})", p));
            foreach (var ec in _nl.Components.Where(c => c.Model is IProbeModel))
                if (InnerVector(ec.InstancePath, "i(v.") is { } inner && _innerNets.Add(ec.InstancePath))
                {
                    saved.Add((inner, ec.InstancePath));
                    if (ec.Nodes.Length < 2 || ec.Nodes[0] <= 0) continue;
                    string net = _nl.Nodes.NameOf(ec.Nodes[0]);   // its first net, as below
                    if (InnerVector(net, "v(") is { } within) { if (_innerNets.Add(net)) saved.Add((within, net)); }
                    else if ($"v({_names.Net(net)})" is var v && !saved.Any(x => x.Vector == v && x.CircuitRf == net)) saved.Add((v, net));
                }
            // brief TRN-7 R-trn7-6 — each IProbe's first net too, as the native engine records it, so the probe's power v·i is the
            // same product on either solver
            foreach (var ec in _nl.Components)
                if (_probePaths.Contains(ec.InstancePath) && ec.Nodes.Length >= 2 && ec.Nodes[0] > 0)
                {
                    string net = _nl.Nodes.NameOf(ec.Nodes[0]);
                    string v = $"v({_names.Net(net)})";
                    if (!saved.Any(x => x.Vector == v && x.CircuitRf == net)) saved.Add((v, net));
                }
            // a .save line would drop ngspice's S vectors, and a DC run keeps every node
            if (saved.Count > 0 && req.Dc is null && req.Sp is null) sb.Append(".save ").AppendLine(string.Join(' ', saved.Select(s => s.Vector).Distinct(StringComparer.Ordinal)));
            if (_osdi.Count > 0)
            {
                sb.AppendLine(".control");
                foreach (var o in _osdi) sb.Append("pre_osdi ").AppendLine(o.FileName);
                sb.AppendLine(".endc");
            }
            sb.AppendLine(".end");
            return sb.ToString();
        }
    }
}
