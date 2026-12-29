using System.Globalization;
using System.Numerics;
using System.Text;
using CircuitRF.Core.Design;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Devices.External;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Expressions;
using CircuitRF.Core.Netlist.Spice;

namespace CircuitRF.Core.Netlist.Vacask;

/// <summary>What <see cref="VacaskDeckWriter.Write"/> writes, and from what.</summary>
public sealed record VacaskDeckRequest
{
    /// <summary>The elaborated bench.</summary>
    public required ElaboratedNetlist Netlist { get; init; }
    /// <summary>The analyses the deck runs, as <see cref="VacaskDeckWriter.Plan"/> chose them.</summary>
    public required IReadOnlyList<Analysis> Analyses { get; init; }
    /// <summary>The operating-point voltage of each oscillator analysis's kick net (brief VCK-5), by analysis name: the kick is added to it.
    /// Absent, the net's operating point is taken as 0 V, which is what a deck written for inspection (<c>netlist -o x.sim</c>) shows.</summary>
    public IReadOnlyDictionary<string, double>? KickDc { get; init; }
    /// <summary>The operating point a harmonic balance starts from, by circuitRF net name; absent, VACASK starts it from 0 V everywhere. VACASK 0.3.4
    /// takes no operating point as an <c>hb</c> start (it crashes on one), so every net is held at its voltage by a source through 1 Ω, solved once
    /// with the tones off and stored, and the holds are opened for the analysis itself. The hold is no stiffer because a net another source fixes sends
    /// the round-off between the two voltages through the hold, and a circuit that senses its own current reads it.</summary>
    public IReadOnlyDictionary<string, double>? StartDc { get; init; }
    /// <summary>False writes a transient without VACASK's check of the residual, leaving its check of the solution's change
    /// (<c>VacaskRunner</c> says when).</summary>
    public bool ResidualCheck { get; init; } = true;
    public string BenchName { get; init; } = "";
    public string Version { get; init; } = "";
    /// <summary>The design the netlist was elaborated from, to find placed SPICE files, which VACASK cannot read.</summary>
    public TestBench? Bench { get; init; }
    public Library? Library { get; init; }
    /// <summary>The transient engine's fits, for <c>SpiceFit=yes</c> and <c>SnpAs=fit</c>.</summary>
    public ISpiceFitSource? Fits { get; init; }
    /// <summary>What converts an S-parameter block's file for <c>SnpAs=snp2le</c> (brief VCK-7).</summary>
    public ISnpModelSource? SnpModels { get; init; }
    /// <summary>A check: no file is converted, and <see cref="VacaskDeck.Touchstone"/> says which would be. The text is not a deck to run.</summary>
    public bool LookOnly { get; init; }
    public CancellationToken Cancel { get; init; }
}

/// <summary>A Verilog-A source the deck loads: its name beside the deck, and where it is now.</summary>
public sealed record VacaskSource(string FileName, string Path)
{
    private static readonly System.Text.RegularExpressions.Regex Include = new("^[ \\t]*`include[ \\t]+\"([^\"\\r\\n]+)\"", System.Text.RegularExpressions.RegexOptions.Multiline);

    /// <summary>Writes the source beside a deck in <paramref name="dir"/>. A file it includes from its own folder is written into it, since the copy
    /// has no such folder; a standard header the compiler supplies stays an include.</summary>
    public void WriteInto(string dir)
    {
        string to = System.IO.Path.Combine(dir, FileName), text = File.ReadAllText(Path);
        string whole = Expand(text, Path, [System.IO.Path.GetFullPath(Path)]);
        if (whole == text) File.Copy(Path, to, overwrite: true);
        else File.WriteAllText(to, whole, new UTF8Encoding(false));
    }

    private static string Expand(string text, string path, string[] open) => Include.Replace(text, m =>
    {
        string file = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!, m.Groups[1].Value));
        return !File.Exists(file) ? m.Value : open.Contains(file) ? "" : Expand(File.ReadAllText(file), file, [.. open, file]) + "\n";
    });
}

/// <summary>What <see cref="VacaskDeckWriter.Plan"/> chose: the analyses a deck runs, those it cannot, and what it says about them.</summary>
public sealed record VacaskPlan(IReadOnlyList<Analysis> Analyses, IReadOnlyList<(string Name, string Why)> Skipped,
                                IReadOnlyList<string> Notes);

/// <summary>A deck: its text (null when anything was refused), its names, and what it says about itself.</summary>
public sealed class VacaskDeck
{
    public string? Text { get; init; }
    public required SpiceNameMap Names { get; init; }
    public IReadOnlyList<SpiceRefusal> Refusals { get; init; } = [];
    /// <summary>Elements written as circuitRF's fit (<c>SpiceFit=yes</c>), each with its note.</summary>
    public IReadOnlyList<(string Instance, string Sentence)> Fits { get; init; } = [];
    /// <summary>The Verilog-A sources the deck loads, which go beside it.</summary>
    public IReadOnlyList<VacaskSource> Sources { get; init; } = [];
    /// <summary>snp2le's models the deck includes, which go beside it.</summary>
    public IReadOnlyList<DeckInclude> Includes { get; init; } = [];
    /// <summary>How each S-parameter block was written, a refused deck's included.</summary>
    public IReadOnlyList<SnpUse> Touchstone { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];
    /// <summary>The analyses written, each with the rawfile it writes (<c>&lt;name&gt;.raw</c>).</summary>
    public IReadOnlyList<(string Name, string Kind, string RawFile)> Written { get; init; } = [];
    /// <summary>For each AC analysis, the rawfile of the operating point written beside it (brief VCK-4).</summary>
    public IReadOnlyList<(string Name, string RawFile)> AcOperatingPoints { get; init; } = [];
    /// <summary>Each HB and oscillator analysis as it was written (brief VCK-5), by name: what the runner reads the result back by.</summary>
    public IReadOnlyDictionary<string, VacaskPeriodic> Periodic { get; init; } = new Dictionary<string, VacaskPeriodic>();
    public bool Ok => Text is not null;
}

/// <summary>
/// Writes an elaborated bench as one flat deck in VACASK's netlist dialect (docs/design/vacask-and-snp2le.md §2.5, brief VCK-2).
/// The element table (<see cref="SpiceElementTable"/>) and the device tables (<see cref="SpiceDeviceTable"/>) are the ones
/// <see cref="SpiceDeckWriter"/> writes ngspice's from; each row says whether VACASK's spelling is exact, and a row that is
/// not is refused by name. <b>Exact or refused (D7)</b>: every refusal is collected before anything is written, and nothing is
/// written when there is one.
///
/// <para><b>The only writer of the dialect in circuitRF.</b> The CLI's <c>netlist -o x.sim</c>, MCP's <c>netlist</c>, Generate
/// Netlist and <c>check</c> all come here.</para>
/// </summary>
public static class VacaskDeckWriter
{
    /// <summary>The file extension a deck is written with.</summary>
    public const string Extension = ".sim";

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    /// <summary>A number as VACASK reads a real. A whole number written bare is an integer, and VACASK's integers are 32 bits
    /// (measured: <c>values=[3000000000]</c> read as −1294967296), so a whole value gets a decimal point.</summary>
    private static string N(double v)
    {
        string s = SpiceDeckWriter.N(v);
        return s.All(c => char.IsAsciiDigit(c) || c == '-') ? s + ".0" : s;
    }
    private static string Q(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    /// <summary>Which of a bench's analyses a deck can run. <paramref name="names"/> limits them (null: every enabled one a VACASK
    /// deck can hold). A parametric sweep is run point by point, so a sweep's deck is its inner analysis at the bench's values.</summary>
    public static VacaskPlan Plan(TestBench tb, IReadOnlyList<string>? names)
    {
        var write = new List<Analysis>();
        var skipped = new List<(string, string)>();
        var notes = new List<string>();
        Analysis? Find(string n) => tb.Analyses.FirstOrDefault(a => a.Name.Equals(n, StringComparison.OrdinalIgnoreCase));

        IEnumerable<Analysis> candidates;
        if (names is null) candidates = tb.Analyses.Where(a => a.Enabled);
        else
        {
            var chosen = new List<Analysis>();
            foreach (var n in names)
            {
                if (Find(n) is { } a) chosen.Add(a);
                else skipped.Add((n, "it is not an analysis of this bench"));
            }
            candidates = chosen;
        }
        foreach (var a0 in candidates)
        {
            var a = a0;
            int guard = 0;
            while (a is ParametricSweepAnalysis sweep && guard++ < 16)
            {
                notes.Add($"{sweep.Name}: the sweep of {sweep.SweepVarName} is run point by point by circuitRF, so the deck holds "
                        + $"{sweep.InnerAnalysisName} at the bench's own values.");
                a = Find(sweep.InnerAnalysisName)!;
                if (a is null) break;
            }
            if (a is null) { skipped.Add((a0.Name, "its inner analysis is not in this bench")); continue; }
            if (write.Any(w => w.Name == a.Name)) continue;
            switch (a)
            {
                case DcAnalysis or SParameterAnalysis or TransientAnalysis or AcAnalysis or HarmonicBalanceAnalysis or OscillatorAnalysis: write.Add(a); break;
                case LoadpullAnalysis or LoadpullPursuitAnalysis:
                    skipped.Add((a.Name, "the tuner presents impedances per harmonic, which VACASK's dialect has no element for")); break;
                default:
                    skipped.Add((a.Name, "VACASK does not run this analysis type in this version")); break;
            }
        }
        return new VacaskPlan(write, skipped, notes);
    }

    /// <summary>The name an analysis has in the deck, which is also the stem of the rawfile it writes (<c>&lt;name&gt;.raw</c>).</summary>
    public static string AnalysisId(string analysisName) =>
        SpiceNameMap.Sanitize(analysisName, null) is var n && n.Length > 0 && !char.IsAsciiDigit(n[0]) ? n : "a_" + n;

    /// <summary>The name of one of an S-parameter noise run's <c>noise</c> analyses (brief VCK-6): <c>v1</c> is port 1's voltage, <c>p1_2</c> the sum of
    /// ports 1 and 2, <c>q1_2</c> port 1 plus port 2 through the quadrature network. The rawfile it writes is <c>&lt;this&gt;.raw</c>.</summary>
    public static string NoiseId(string analysisName, string tag) => AnalysisId(analysisName) + "__" + tag;

    /// <summary>The frequency at which the quadrature network's scale is 1 (brief VCK-6): the geometric mean of the sweep's ends, so the
    /// scale κ = f / f_ref stays near 1 across it. The deck and the runner both read it, so the scale the deck wrote is the one divided out.</summary>
    public static double NoiseQuadratureRefHz(IReadOnlyList<double> freqs)
    {
        double lo = freqs.Where(f => f > 0).DefaultIfEmpty(1).Min(), hi = freqs.DefaultIfEmpty(1).Max();
        return Math.Sqrt(lo * Math.Max(hi, lo));
    }

    /// <summary>The name of the <c>hbac</c> that excites port <paramref name="port"/> (1-based) of an HB analysis's S-parameters under drive (brief VCK-6);
    /// the rawfile it writes is <c>&lt;this&gt;.raw</c>.</summary>
    public static string SsId(string analysisName, int port) => AnalysisId(analysisName) + "__ss" + port.ToString(CultureInfo.InvariantCulture);

    /// <summary>Writes the deck, or refuses every element that cannot be written.</summary>
    public static VacaskDeck Write(VacaskDeckRequest request)
    {
        var writer = new Writer(request);
        try { return writer.Run(); }
        finally { writer.Repeat(); }
    }

    private sealed class TranPlan
    {
        public required TransientAnalysis A;
        public double Stop, Step, Start, MaxStep, RelTol, VTol, ITol;
        public bool Gear, Uic, Fit, Noise;
        /// <summary>Transient noise (brief VCK-6): the highest frequency generated, Hz, and the seed.</summary>
        public double NoiseFMax;
        public long NoiseSeed;
        public readonly Dictionary<string, double> Ic = new(StringComparer.Ordinal);
    }

    private sealed class Writer(VacaskDeckRequest req)
    {
        private ElaboratedNetlist _nl = req.Netlist;
        private readonly SpiceNameMap _names = new(DeckDialect.Vacask);
        private readonly StringBuilder _el = new();
        private readonly List<SpiceRefusal> _refusals = [];
        private readonly List<(string, string)> _fits = [];
        private readonly List<string> _loads = [];
        private readonly List<string> _models = [];
        private readonly HashSet<string> _modelSet = new(StringComparer.Ordinal);
        private readonly List<VacaskSource> _sources = [];
        private readonly Dictionary<string, string> _vsourceDeck = new(StringComparer.Ordinal);
        private readonly List<(string A, string B, double V)> _capIc = [];
        private readonly Dictionary<int, (string V, string R)> _ports = [];
        private readonly Dictionary<string, double> _globals = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Value> _globalValues = new(StringComparer.Ordinal);
        private readonly List<TranPlan> _trans = [];
        private SpiceFitSet? _fitSet;
        /// <summary>circuitRF's fits of the S-parameter blocks, for <c>SnpAs=fit</c>.</summary>
        private SpiceFitSet? _snpFits;
        private SnpRoute _snp = null!;
        private readonly List<(ElaboratedComponent, SnpModel)> _snpBlocks = [];
        private bool _hasSparam, _hasTran, _hasPeriodic, _allUic;
        /// <summary>The driven shooting runs, whose sources are waveforms that have to repeat in their period.</summary>
        private VacaskPeriodic[] _shooting = [];

        // VACASK's operating point takes a time source at its value at t = 0, where circuitRF's takes its DC value, a tone's being the DC it
        // rides on. So a deck writes a source as its waveform only when an analysis plays it, and an analysis of that deck that
        // does not is preceded by an alter that sets the source to its DC value.
        private sealed class Wave(string deck, string type, double dc, bool tone)
        {
            public readonly string Deck = deck, Type = type;
            public readonly double Dc = dc;
            public readonly bool Tone = tone;
            public bool AtDc;
        }
        private readonly List<Wave> _waves = [];
        private bool TonesPlay => _hasTran || _hasPeriodic;
        private bool WaveformsPlay => _hasTran || _shooting.Length > 0;

        /// <summary>The <c>alter</c> lines that put every time source where the next analysis reads it: tones and waveforms each at their DC value,
        /// or as they are.</summary>
        private string Sources(bool tones, bool waveforms)
        {
            var sb = new StringBuilder();
            foreach (var w in _waves)
            {
                bool dc = !(w.Tone ? tones : waveforms);
                if (dc == w.AtDc) continue;
                w.AtDc = dc;
                sb.Append("  alter instance(").Append(Q(w.Deck)).Append(") type=").Append(Q(dc ? "dc" : w.Type)).AppendLine(dc ? $" dc={N(w.Dc)}" : "");
            }
            return sb.ToString();
        }

        /// <summary>A tone's Delay, Ramp and Damping, which only a transient plays: every other analysis is at the steady state.</summary>
        private (double Delay, double Ramp, double Damping) ToneShape(ElaboratedComponent ec) => _hasTran ? SpiceDeckWriter.Shape(ec) : (0, 0, 0);

        /// <summary>One deck cannot hold a tone both as a transient shapes it and as a periodic steady state has it.</summary>
        private bool ShapeConflict(ElaboratedComponent ec, double delay, double ramp, double damping)
        {
            if (!_hasPeriodic || !(delay > 0 || ramp > 0 || damping != 0)) return false;
            Refuse(ec, "its Delay, Ramp or Damping shapes it in the transient only, and the harmonic balance or oscillator analysis in the same deck takes it "
                     + "without; write the two analyses one at a time.");
            return true;
        }

        /// <summary>Why a waveform source cannot be part of a driven shooting run, or null: one period has to contain it.</summary>
        private string? NotInThePeriod(WaveformSourceModel w)
        {
            foreach (var s in _shooting)
            {
                bool Whole(double hz) => hz > 0 && Math.Abs(hz / s.FundamentalHz - Math.Round(hz / s.FundamentalHz)) < 1e-6 && Math.Round(hz / s.FundamentalHz) >= 1;
                bool repeats = w.Waveform switch
                {
                    WaveformKind.Pulse => w.PulseShape.Period > 0 && Whole(1 / w.PulseShape.Period),
                    WaveformKind.Pwl => w.PwlShape is { Repeat: true, Times.Count: > 0 } p && Whole(1 / p.Times[^1]),
                    WaveformKind.Sffm => Whole(w.SffmShape.Carrier) && (w.SffmShape.ModIndex == 0 || Whole(w.SffmShape.Signal)),
                    _ => false,
                };
                if (!repeats)
                    return $"its waveform does not repeat in {s.Name}'s shooting period of {N(1e9 / s.FundamentalHz)} ns, which has to contain the whole drive; "
                         + "give it a Period that divides it, or use Method=hb, which takes it at its DC value.";
                double delay = w.Waveform == WaveformKind.Pulse ? w.PulseShape.Delay : 0;
                if (delay > s.TStabS) return $"its Delay is longer than {s.Name}'s stabilisation of {N(s.TStabS * 1e9)} ns, so it has not started when the period is taken; raise TStab.";
            }
            return null;
        }

        /// <summary>A tone that no product of a periodic analysis's grid holds is refused, as the native run refuses it: VACASK would sample it off the
        /// grid and answer for another drive.</summary>
        private bool OffGrid(ElaboratedComponent ec, double hz)
        {
            foreach (var s in _periodic.Values)
                if (!s.Oscillator && !s.Holds(hz))
                {
                    Refuse(ec, $"its frequency {N(hz / 1e9)} GHz is not on {s.Name}'s grid ({string.Join(", ", s.ToneHz.Select(f => N(f / 1e9) + " GHz"))}, "
                             + (s.ToneHz.Length == 1 ? $"MaxHarm={s.MaxHarm}" : $"MaxMixOrder={s.MaxMix}") + ").");
                    return true;
                }
            return false;
        }
        private double _fMax;

        private void Refuse(string path, string type, string reason) => _refusals.Add(new SpiceRefusal(path, type, reason));
        private void Refuse(ElaboratedComponent ec, string reason) => Refuse(ec.InstancePath, ec.ComponentType, reason);
        private string Node(int index) => index <= 0 ? "0" : _names.Net(_nl.Nodes.NameOf(index));
        private string NodeList(IEnumerable<int> nodes) => "(" + string.Join(' ', nodes.Select(Node)) + ")";
        private void Line(string text, string path) => _el.Append(text).Append(" // ").AppendLine(path);

        private static double Real(ElaboratedComponent ec, string key, double def) => SpiceDeckWriter.Real(ec, key, def);
        private static bool Has(ElaboratedComponent ec, string key) => SpiceDeckWriter.Has(ec, key);

        /// <summary>What a fit said of the netlist the deck is written from, said of the request's.</summary>
        public void Repeat() { if (!ReferenceEquals(_nl, req.Netlist)) _nl.Repeat(req.Netlist); }

        public VacaskDeck Run()
        {
            foreach (var kv in _nl.ResolvedGlobals) _globalValues[kv.Key] = kv.Value;
            foreach (var (k, v) in _globalValues) if (v.Kind == ValueKind.Real) _globals[k] = v.AsReal();
            _hasSparam = req.Analyses.Any(a => a is SParameterAnalysis);
            _hasTran = req.Analyses.Any(a => a is TransientAnalysis);

            foreach (var a in req.Analyses.OfType<TransientAnalysis>()) ResolveTran(a);
            foreach (var a in req.Analyses)
            {
                try
                {
                    if (a is HarmonicBalanceAnalysis hb) _periodic[a.Name] = VacaskPeriodic.Resolve(hb, _nl);
                    else if (a is OscillatorAnalysis osc) _periodic[a.Name] = VacaskPeriodic.Resolve(osc, _nl);
                }
                catch (InvalidOperationException ex) { Refuse(a.Name, a is HarmonicBalanceAnalysis ? "hb" : "osc", ex.Message); }
            }
            _hbSs = _periodic.Values.Any(p => p.SsHz.Length > 0);
            _hasPeriodic = req.Analyses.Any(a => a is HarmonicBalanceAnalysis or OscillatorAnalysis);
            _shooting = [.. _periodic.Values.Where(p => p.Shooting && !p.Oscillator)];
            _hbSsTones = _periodic.Values.Where(p => p.SsHz.Length > 0).Select(p => p.ToneHz.Length).DefaultIfEmpty(1).Max();
            _allUic = _trans.Count > 0 && _trans.Count == req.Analyses.Count && _trans.All(t => t.Uic);
            _noiseSparam = req.Analyses.OfType<SParameterAnalysis>().Any(a => Truthy(a.NoiseExpr));
            foreach (var a in req.Analyses.OfType<SParameterAnalysis>()) if (Truthy(a.NoiseExpr) && Truthy(a.NoiseContribExpr))
                Refuse(a.Name, "sparam", "NoiseContrib=yes asks for each part's share of the noise, which VACASK's noise analysis reports per instance but not per port pair; "
                                       + "remove NoiseContrib, or run it native.");
            _portsQuiet = _noiseSparam && !_trans.Any(t => t.Noise);

            _nl = DeckNetlist.For(_nl, WrittenAsV, UsedHz(), _noiseSparam || _trans.Any(t => t.Noise));
            var under = PlacedSpice();
            if (_trans.Any(t => t.Fit) && _refusals.Count == 0)
            {
                if (req.Fits is null) Refuse(_trans.First(t => t.Fit).A.Name, "tran", "SpiceFit=yes writes circuitRF's own fits, and none were supplied.");
                else _fitSet = req.Fits.Realize(_nl, _fMax);
            }
            _snp = new SnpRoute(_nl, DeckDialect.Vacask, req.Analyses, req.SnpModels, _noiseSparam || _trans.Any(t => t.Noise), req.Cancel) { LookOnly = req.LookOnly };
            if (_snp.As == Analysis.SnpAsFit && _refusals.Count == 0 && _nl.Components.Any(c => c.Model is SnpModel or ZPortModel))
                _snpFits = _fitSet ?? req.Fits?.Realize(_nl, TopHz());

            foreach (var ec in _nl.Components)
            {
                if (under.Contains(ec.InstancePath)) continue;
                try { One(ec); }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Refuse(ec, $"it could not be written ({ex.Message.TrimEnd('.')}).");
                }
            }

            if (_snpBlocks.Count > 0 && _snp.Conflict is { } conflict) Refuse("SnpAs", "", conflict);
            // last, so that a deck refused for another reason converts nothing
            foreach (var (ec, snp) in _snpBlocks) Touchstone(ec, snp);

            if (_noiseSparam && _refusals.Count == 0) NoiseSensors();
            WriteHolds();
            string control = Control();
            if (_refusals.Count > 0) return new VacaskDeck { Names = _names, Refusals = _refusals, Touchstone = _snp.Uses };
            return new VacaskDeck
            {
                Text = Assemble(control), Names = _names, Fits = _fits, Sources = _sources,
                Includes = _snp.Includes, Touchstone = _snp.Uses, Warnings = _snp.Warnings,
                Written = [.. req.Analyses.Select(a => (a.Name, KindOf(a), AnalysisId(a.Name) + ".raw"))],
                AcOperatingPoints = [.. req.Analyses.OfType<AcAnalysis>().Select(a => (a.Name, OpId(a) + ".raw"))],
                Periodic = _periodic,
            };
        }

        private readonly Dictionary<string, VacaskPeriodic> _periodic = new(StringComparer.Ordinal);
        private bool _noiseSparam;
        /// <summary>The ports' resistors are written noiseless; false in a deck whose transient plays noise, where they are switched off for the
        /// S-parameter noise alone.</summary>
        private bool _portsQuiet;
        /// <summary>True when an HB analysis asks for S-parameters under drive (brief VCK-6): every port is then a source in series with its resistor,
        /// carrying a small-signal excitation (<c>spur</c>, <c>smag</c>) that each <c>hbac</c> switches on for one port.</summary>
        private bool _hbSs;
        private int _hbSsTones = 1;
        private string SsSpur => " spur={[" + string.Join(',', Enumerable.Repeat("0", _hbSsTones)) + "]} smag=[0]";
        private readonly Dictionary<int, double> _portZ0 = [];
        /// <summary>Each port's two nets by number, for the noiseless sensing outputs of an S-parameter noise run (brief VCK-6).</summary>
        private readonly Dictionary<int, (string A, string B)> _portNodes = [];

        private static string KindOf(Analysis a) => a switch
        {
            DcAnalysis => "op", SParameterAnalysis => "acsp", AcAnalysis => "ac",
            HarmonicBalanceAnalysis hb => Analysis.PeriodicMethodOf(hb) == Analysis.MethodShooting ? "pss" : "hb",
            OscillatorAnalysis => "pss", _ => "tran",
        };
        private static string OpId(AcAnalysis a) => AnalysisId(a.Name + "_op");
        private static bool Truthy(string? s) => Analysis.ParseNdf(s);

        // ── the analyses ─────────────────────────────────────────────────

        private double Eval(string expr, double def)
        {
            string t = expr.Trim();
            if (t.Length == 0 || t.Equals("auto", StringComparison.OrdinalIgnoreCase)) return def;
            if (double.TryParse(t, NumberStyles.Float, Inv, out double d)) return d;
            var ev = new Evaluator();
            var scope = new Scope("vacask-deck");
            foreach (var (k, v) in _globalValues) { scope.Bind(k, v.ToString()!); ev.InjectResolved("vacask-deck", k, v); }
            var val = ev.Eval(t, scope);
            return val.Kind == ValueKind.Real ? val.AsReal() : val.Kind == ValueKind.Complex ? val.AsComplex().Real : double.NaN;
        }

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

        private void ResolveTran(TransientAnalysis a)
        {
            string who = a.Name;
            var t = new TranPlan { A = a };
            try
            {
                if (string.IsNullOrWhiteSpace(a.StopExpr)) { Refuse(who, "tran", "Stop is required."); return; }
                t.Stop = Eval(a.StopExpr, 0);
                t.Step = Eval(a.StepExpr, t.Stop / 1000);
                t.Start = Eval(a.StartExpr, 0);
                t.RelTol = Eval(a.RelTolExpr, 1e-3);
                t.VTol = Eval(a.VTolExpr, 1e-6);
                t.ITol = Eval(a.ITolExpr, 1e-12);
                double fSrc = SourceFrequencies().DefaultIfEmpty(0).Max();
                double maxAuto = fSrc > 0 ? Math.Min(t.Step, 1 / (20 * fSrc)) : t.Step;
                t.MaxStep = Eval(a.MaxStepExpr, maxAuto);
                if (!(t.MaxStep > 0)) t.MaxStep = maxAuto;
                var icNodes = new HashSet<int>();
                foreach (var item in a.IcExpr.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    int eq = item.IndexOf('=');
                    if (eq <= 0) { Refuse(who, "tran", $"IC entries are net=value, not '{item}'."); continue; }
                    string icNet = item[..eq].Trim();
                    if (!_nl.Nodes.TryGetIndex(icNet, out int icIdx) || icIdx <= 0)
                    {
                        Refuse(who, "tran", $"IC names '{icNet}', which is not a net of the circuit.");
                        continue;
                    }
                    t.Ic[_nl.Nodes.NameOf(icIdx)] = Eval(item[(eq + 1)..], 0);
                    icNodes.Add(icIdx);
                }
                foreach (var (node, v) in _nl.StartingVoltages(icNodes)) t.Ic[_nl.Nodes.NameOf(node)] = v;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Refuse(who, "tran", ex.Message.TrimEnd('.') + ".");
                return;
            }
            foreach (var (key, v) in new[] { ("Stop", t.Stop), ("Step", t.Step), ("Start", t.Start), ("RelTol", t.RelTol), ("VTol", t.VTol),
                                             ("ITol", t.ITol), ("MaxStep", t.MaxStep) })
                if (!double.IsFinite(v)) { Refuse(who, "tran", $"{key} does not evaluate to a finite number."); return; }
            foreach (var (net, v) in t.Ic)
                if (!double.IsFinite(v)) { Refuse(who, "tran", $"IC on '{net}' does not evaluate to a finite number."); return; }
            if (!(t.Stop > 0)) Refuse(who, "tran", "Stop must be a positive time.");
            if (!(t.Step > 0)) Refuse(who, "tran", "Step must be a positive time.");

            bool Bad(string key, string what, string value) { Refuse(who, "tran", $"{key} must be {what}, not '{value}'."); return false; }
            t.Gear = a.Method.Trim().ToLowerInvariant() switch
            {
                TransientAnalysis.MethodTrap or "" => false,
                TransientAnalysis.MethodGear2 => true,
                _ => Bad("Method", "trap or gear2", a.Method),
            };
            t.Uic = a.InitialState.Trim().ToLowerInvariant() switch
            {
                TransientAnalysis.InitialOp or "" => false,
                TransientAnalysis.InitialZero => true,
                _ => Bad("InitialState", "op or zero", a.InitialState),
            };
            string lines = a.SpiceLines.Trim().ToLowerInvariant();
            if (lines is not ("" or TransientAnalysis.SpiceLinesDefault or "rlgc")) Bad("SpiceLines", "refuse or rlgc", a.SpiceLines);
            if (lines == "rlgc")
                Refuse(who, "tran", "SpiceLines=rlgc writes ngspice's TXL and CPL, which VACASK has no counterpart for: its device set has "
                                  + "the lossless tline_ideal only. SpiceFit=yes writes a lossy line as circuitRF's own fit.");
            string fit = a.SpiceFit.Trim();
            t.Fit = Analysis.ParseNdf(fit);
            if (!t.Fit && fit.Length > 0 && !fit.Equals("no", StringComparison.OrdinalIgnoreCase) && !fit.Equals("off", StringComparison.OrdinalIgnoreCase)
                && !fit.Equals("false", StringComparison.OrdinalIgnoreCase) && fit != "0")
                Bad("SpiceFit", "yes or no", a.SpiceFit);
            if (t.Fit) _fMax = Math.Max(_fMax, 1 / (2 * t.MaxStep));
            t.Noise = a.Noise;
            if (t.Noise)
            {
                // the highest frequency the output grid resolves, unless the directive names one
                t.NoiseFMax = a.NoiseFMaxExpr.Trim().Length > 0 ? Eval(a.NoiseFMaxExpr, double.NaN) : 1 / (2 * t.Step);
                if (!(t.NoiseFMax > 0) || !double.IsFinite(t.NoiseFMax)) Refuse(who, "tran", $"NoiseFMax must be a positive frequency, not '{a.NoiseFMaxExpr.Trim()}'.");
                if (!long.TryParse(a.NoiseSeedExpr.Trim(), NumberStyles.Integer, Inv, out t.NoiseSeed) || t.NoiseSeed < 0 || t.NoiseSeed > int.MaxValue)
                    Refuse(who, "tran", $"NoiseSeed must be a whole number from 0 to {int.MaxValue}, not '{a.NoiseSeedExpr.Trim()}'.");
            }
            else if (a.NoiseFMaxExpr.Trim().Length > 0 || !a.NoiseSeedExpr.Trim().Equals(TransientAnalysis.NoiseSeedDefault, StringComparison.OrdinalIgnoreCase))
                Refuse(who, "tran", "NoiseFMax and NoiseSeed shape the noise, and Noise is off; set Noise=yes or remove them.");
            _trans.Add(t);
        }

        // ── placed SPICE files ──────────────────────────────────

        /// <summary>VACASK reads its own dialect, never a SPICE file, so a placed SPICE part is written from circuitRF's translation; one
        /// with none is refused.</summary>
        private List<string> PlacedSpice()
        {
            var none = _nl.SpiceCalls.Where(c => c.Untranslated is not null).ToList();
            foreach (var c in none) Refuse(c.Path, c.Name, c.NgspiceOnly[(c.Path.Length + c.Name.Length + 4)..]);
            return [.. none.Select(c => c.Path)];
        }

        // ── loads and models ─────────────────────────────────────────────

        /// <summary>Loads a VACASK-shipped model file and declares its module as a model of the same name.</summary>
        private string Load(string osdi, string module)
        {
            if (!_loads.Contains(osdi)) _loads.Add(osdi);
            return Builtin(module);
        }

        /// <summary>Declares a module (built in, or loaded) as a model of its own name; returns that name.</summary>
        private string Builtin(string module)
        {
            if (_modelSet.Add(module)) _models.Add($"model {module} {module}");
            return module;
        }

        // ── one element ──────────────────────────────────────────────────

        private void One(ElaboratedComponent ec)
        {
            string t = ec.ComponentType;
            var entry = SpiceElementTable.For(t);
            if (entry is not null && entry.TranslationIn(DeckDialect.Vacask) == SpiceTranslation.Refused)
            {
                Refuse(ec, entry.Spelling(DeckDialect.Vacask).Replace("refused: ", "") + (entry.VacaskNote.Length > 0 ? " " + entry.VacaskNote : "") + ".");
                return;
            }
            if (ec.Multiplicity != 1 && SpiceDeviceTable.For(t) is null && ec.Model is not ExternalDeviceModel)
            {
                Refuse(ec, $"its device multiplier m={N(ec.Multiplicity)} has no place on this element in VACASK's dialect.");
                return;
            }
            switch (ec.Model)
            {
                case ResistorModel r: Resistor(ec, r); return;
                case CapacitorModel: Capacitor(ec); return;
                case InductorModel: Inductor(ec); return;
                case MutualInductanceModel: Mutual(ec); return;
                case IdealTransformerModel: Transformer(ec); return;
                case VccsModel: Controlled(ec, "vccs", "G", 0); return;
                case VcvsModel: Controlled(ec, "vcvs", "E", 1); return;
                case CccsModel f: CurrentControlled(ec, "cccs", "F", 'F', f.ProbePath); return;
                case CcvsModel h: CurrentControlled(ec, "ccvs", "H", 'H', h.ProbePath); return;
                case IProbeModel: Probe(ec); return;
                // the oscillator's marker: a short in series (a zero-volt source, whose current is the loop current) or an open in shunt
                case OscProbeModel: if (!OscProbeModel.IsShunt(ec)) Probe(ec); return;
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
                case ICoupledPair: Refuse(ec, "a coupled pair has no counterpart in VACASK's dialect."); return;
                case ILumpedNetwork ln: Lumped(ec, ln); return;
                case SnpModel snp: _snpBlocks.Add((ec, snp)); return;
            }
            if (SpiceDeviceTable.For(t) is { } device) { Device(ec, device); return; }
            if (_fitSet is not null && _fitSet.Blocks.TryGetValue(ec.InstancePath, out var block)) { FitBlock(ec, block); return; }
            if (ec.Model is ZPortModel && _snpFits?.Blocks.TryGetValue(ec.InstancePath, out var fitted) == true)
            {
                FitBlock(ec, fitted);
                if (_noiseSparam || _trans.Any(x => x.Noise)) _snp.Warnings.Add(SnpRoute.NoiselessFit(ec.InstancePath));
                return;
            }
            Refuse(ec, WhyNot(ec));
        }

        /// <summary>The frequencies a <c>Z_Port</c>'s impedance is used at.</summary>
        private double[] UsedHz()
        {
            if (req.Analyses.Count > 0 && req.Analyses.All(a => a is DcAnalysis)) return [0];
            var stated = new List<double>();
            foreach (var a in req.Analyses)
                try
                {
                    if (a is SParameterAnalysis s) stated.AddRange(s.Expand(_nl.ResolvedGlobals, _nl.GlobalsWithExplicitUnit));
                    else if (a is AcAnalysis c) stated.AddRange(c.Expand(_nl.ResolvedGlobals, _nl.GlobalsWithExplicitUnit));
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) { /* refused where its line is written */ }
            foreach (var p in _periodic.Values)
                foreach (double tone in p.ToneHz.Append(p.FundamentalHz))
                    stated.AddRange(Enumerable.Range(1, Math.Max(1, p.MaxHarm)).Select(k => k * tone));
            return DeckNetlist.Frequencies(TopHz(), stated);
        }

        /// <summary>The highest frequency the deck's analyses reach; with none (an operating point), the S-parameter files' own.</summary>
        private double TopHz()
        {
            double top = _fMax;
            foreach (var t in _trans) top = Math.Max(top, 1 / (2 * t.MaxStep));
            foreach (var p in _periodic.Values)
                top = Math.Max(top, p.Shooting ? p.FundamentalHz * p.Harmonics : p.ToneHz.DefaultIfEmpty(0).Max() * Math.Max(1, p.MaxHarm));
            foreach (var a in req.Analyses)
                try
                {
                    top = a switch
                    {
                        SParameterAnalysis s => Math.Max(top, s.Expand(_nl.ResolvedGlobals, _nl.GlobalsWithExplicitUnit).Max()),
                        AcAnalysis s => Math.Max(top, s.Expand(_nl.ResolvedGlobals, _nl.GlobalsWithExplicitUnit).Max()),
                        _ => top,
                    };
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) { /* refused where its line is written */ }
            return top > 0 ? top : SnpRoute.FilesTopHz(_nl);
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
            var (include, why) = _snp.Model(ec, snp, convert: _refusals.Count == 0);
            if (why is not null) { Refuse(ec, why); return; }
            if (include is null) return;
            // snp2le writes the elements and leaves their models, and the ground it calls GND, to the deck
            foreach (string module in SnpRoute.VacaskPrimitives(include.Text))
                _ = module is "resistor" or "capacitor" or "inductor" ? Load(module + ".osdi", module) : Builtin(module);
            Line($"{_names.Instance(ec.InstancePath, 'X')} {NodeList(ec.Nodes.Take(snp.PortCount))} {include.Subckt}", ec.InstancePath);
            _fits.Add((ec.InstancePath, _snp.Sentence(ec.InstancePath, include)));
        }

        /// <summary>SpiceFit is a transient's key; no other analysis is told of it.</summary>
        private string FitHint(string hint) => _hasTran ? hint : "";

        private string WhyNot(ElaboratedComponent ec)
        {
            string t = ec.ComponentType;
            if (_fitSet is not null && _fitSet.Refusals.TryGetValue(ec.InstancePath, out var why))
                return $"SpiceFit=yes could not realize it: {why}";
            if (ec.Model is ZPortModel) return SnpRoute.NoZPort(_snp.As, _snpFits, ec.InstancePath);
            string? fitHint = t is "Filter" or "Duplexer"
                ? FitHint(" SpiceFit=yes writes circuitRF's rational fit of it as behavioural sources.") : null;
            if (t.StartsWith("FET_", StringComparison.OrdinalIgnoreCase) || t.StartsWith("PFET_", StringComparison.OrdinalIgnoreCase) ||
                t is "ComposedFET" or "ComposedCore" or "JFET_N" or "JFET_P" or "IGBT_N" or "IGBT_P" or "VDMOS_N" or "VDMOS_P"
                    or "NonlinearC" or "SemiC" or "Bead")
                return "a device law VACASK's dialect does not have with circuitRF's equations; refused in v1.";
            if (fitHint is not null) return "a frequency-defined element has no exact counterpart in VACASK's dialect." + fitHint;
            return "it has no counterpart in VACASK's dialect.";
        }

        // ── passives ─────────────────────────────────────────────────────

        private static bool Off(ElaboratedComponent ec, string key) =>
            ec.Parameters.TryGetValue(key, out var v) && v.Kind == ValueKind.String
            && v.AsString().Trim().Trim('"').ToLowerInvariant() is "off" or "no" or "false" or "0";

        private void Resistor(ElaboratedComponent ec, ResistorModel model)
        {
            double r = Real(ec, "R", double.NaN) * model.TemperatureFactor;
            if (!double.IsFinite(r)) { Refuse(ec, "it has no resistance."); return; }
            if (r == 0) { Refuse(ec, "R=0 is stamped as a 1e12 S conductance, which VACASK's resistor has no spelling for; state the resistance."); return; }
            if (r < 0) { Refuse(ec, "a negative resistance is outside VACASK's resistor, which takes r in [0, inf]."); return; }
            string m = Load("resistor.osdi", "resistor");
            Line($"{_names.Instance(ec.InstancePath, 'R')} {NodeList(ec.Nodes.Take(2))} {m} r={N(r)}{(ec.NoiseOff || Off(ec, "Noise") ? " noisy=0" : "")}", ec.InstancePath);
        }

        private void Capacitor(ElaboratedComponent ec)
        {
            double c = Real(ec, "C", double.NaN);
            if (!double.IsFinite(c)) { Refuse(ec, "it has no capacitance."); return; }
            if (c < 0) { Refuse(ec, "a negative capacitance is outside VACASK's capacitor, which takes c in [0, inf]."); return; }
            if (Has(ec, "IC"))
            {
                double ic = Real(ec, "IC", 0);
                if (ec.Nodes[1] == 0) _capIc.Add((Node(ec.Nodes[0]), "0", ic));
                else if (ec.Nodes[0] == 0) _capIc.Add((Node(ec.Nodes[1]), "0", -ic));
                else _capIc.Add((Node(ec.Nodes[0]), Node(ec.Nodes[1]), ic));
            }
            string m = Load("capacitor.osdi", "capacitor");
            Line($"{_names.Instance(ec.InstancePath, 'C')} {NodeList(ec.Nodes.Take(2))} {m} c={N(c)}", ec.InstancePath);
        }

        private void Inductor(ElaboratedComponent ec)
        {
            double l = Real(ec, "L", double.NaN);
            if (!double.IsFinite(l)) { Refuse(ec, "it has no inductance."); return; }
            if (l < 0) { Refuse(ec, "a negative inductance is outside VACASK's inductor, which takes l in [0, inf]."); return; }
            if (Has(ec, "IC")) { Refuse(ec, "IC= on an inductor has no counterpart in VACASK's dialect: its inductor takes no initial current."); return; }
            double r = Real(ec, "R", 0);
            bool hasC = Has(ec, "C");
            string a = Node(ec.Nodes[0]), b = Node(ec.Nodes[1]);
            string end = r != 0 || hasC ? _names.Internal(ec.InstancePath + "_l") : b;
            string ml = Load("inductor.osdi", "inductor");
            Line($"{_names.Instance(ec.InstancePath, 'L')} ({a} {end}) {ml} l={N(l)}", ec.InstancePath);
            if (r != 0 && hasC)
            {
                string mid = _names.Internal(ec.InstancePath + "_r");
                string mr = Load("resistor.osdi", "resistor"), mc = Load("capacitor.osdi", "capacitor");
                Line($"{_names.Instance(ec.InstancePath, 'R', "r")} ({end} {mid}) {mr} r={N(r)}", ec.InstancePath + " (series R)");
                Line($"{_names.Instance(ec.InstancePath, 'C', "c")} ({mid} {b}) {mc} c={N(Real(ec, "C", 0))}", ec.InstancePath + " (series C)");
            }
            else if (r != 0)
                Line($"{_names.Instance(ec.InstancePath, 'R', "r")} ({end} {b}) {Load("resistor.osdi", "resistor")} r={N(r)}", ec.InstancePath + " (series R)");
            else if (hasC)
                Line($"{_names.Instance(ec.InstancePath, 'C', "c")} ({end} {b}) {Load("capacitor.osdi", "capacitor")} c={N(Real(ec, "C", 0))}", ec.InstancePath + " (series C)");
        }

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
            if (Math.Abs(k) > 1) { Refuse(ec, $"its coupling coefficient M/√(L1·L2) = {N(k)} exceeds 1, which VACASK refuses."); return; }
            if (k < 0) { Refuse(ec, $"its coupling coefficient M/√(L1·L2) = {N(k)} is negative, and VACASK's mutual takes k in [0, 1]."); return; }
            string mm = Builtin("mutual");
            Line($"{_names.Instance(ec.InstancePath, 'K')} () {mm} k={N(k)} ind1={Q(_names.Instance(l1.InstancePath, 'L'))} ind2={Q(_names.Instance(l2.InstancePath, 'L'))}",
                 ec.InstancePath);
        }

        private void Transformer(ElaboratedComponent ec)
        {
            double n = Real(ec, "N", 1);
            string pp = Node(ec.Nodes[0]), pm = Node(ec.Nodes[1]), sp = Node(ec.Nodes[2]), sm = Node(ec.Nodes[3]);
            string e = _names.Instance(ec.InstancePath, 'E');
            string mid = _names.Internal(ec.InstancePath + "_p");
            string sense = _names.Instance(ec.InstancePath, 'V', "ip");
            Line($"{e} ({pp} {mid} {sp} {sm}) {Builtin("vcvs")} gain={N(n)}", ec.InstancePath);
            Line($"{sense} ({mid} {pm}) {Builtin("vsource")} dc=0", ec.InstancePath + " (primary current)");
            Line($"{_names.Instance(ec.InstancePath, 'F', "s")} ({sm} {sp}) {Builtin("cccs")} gain={N(n)} ctlinst={Q(sense)}", ec.InstancePath + " (secondary)");
        }

        private void Controlled(ElaboratedComponent ec, string module, string key, double def)
        {
            if (Real(ec, "T", 0) != 0) { Refuse(ec, "its delay T has no counterpart on VACASK's controlled source."); return; }
            double g = module == "vcvs" && !Has(ec, "E") && Has(ec, "Gain") ? Real(ec, "Gain", def) : Real(ec, key, def);
            Line($"{_names.Instance(ec.InstancePath, module == "vcvs" ? 'E' : 'G')} {NodeList(ec.Nodes.Take(4))} {Builtin(module)} gain={N(g)}", ec.InstancePath);
        }

        /// <summary>The <c>cccs</c> and <c>ccvs</c> (brief S2L-3): the gain, and the zero-volt source an IProbe is written as, named by <c>ctlinst</c>.</summary>
        private void CurrentControlled(ElaboratedComponent ec, string module, string key, char letter, string? probePath)
        {
            if (probePath is null) { Refuse(ec, "its control IProbe was not resolved."); return; }
            Line($"{_names.Instance(ec.InstancePath, letter)} {NodeList(ec.Nodes.Take(2))} {Builtin(module)} gain={N(Real(ec, key, 1))} ctlinst={Q(_names.Instance(probePath, 'V'))}",
                 ec.InstancePath);
        }

        private void Probe(ElaboratedComponent ec)
        {
            string deck = _names.Instance(ec.InstancePath, 'V');
            _vsourceDeck[ec.InstancePath] = deck;
            Line($"{deck} {NodeList(ec.Nodes.Take(2))} {Builtin("vsource")} dc=0", ec.InstancePath);
        }

        private void Termination(ElaboratedComponent ec)
        {
            if (ec.InstancePath.Contains('.')) return;
            Complex z = new(50, 0);
            if (ec.Parameters.TryGetValue("Z", out var v))
                z = v.Kind switch { ValueKind.Real => v.AsReal(), ValueKind.Complex => v.AsComplex(), _ => Complex.NaN };
            if (z.Imaginary != 0 || !(z.Real > 0))
            {
                Refuse(ec, $"its impedance Z={z.Real.ToString("G6", Inv)}{(z.Imaginary >= 0 ? "+" : "-")}j{Math.Abs(z.Imaginary).ToString("G6", Inv)} Ω "
                         + "is not a positive resistance, and a complex or frequency-dependent port impedance is not one acsp takes.");
                return;
            }
            string a = Node(ec.Nodes[0]), b = Node(ec.Nodes.Length > 1 ? ec.Nodes[1] : 0);
            string mr = Load("resistor.osdi", "resistor");
            if (!_hasSparam && !_hbSs)
            {
                Line($"{_names.Instance(ec.InstancePath, 'R')} ({a} {b}) {mr} r={N(z.Real)}", ec.InstancePath);
                return;
            }
            string drv = _names.Internal(ec.InstancePath + "_drv");
            string vname = _names.Instance(ec.InstancePath, 'V', "p"), rname = _names.Instance(ec.InstancePath, 'R');
            Line($"{vname} ({drv} {b}) {Builtin("vsource")} dc=0{(_hbSs ? SsSpur : "")}", ec.InstancePath + " (port source)");
            // a port's own termination adds no noise of its own: the S-parameter noise run counts the circuit's (brief VCK-6)
            Line($"{rname} ({drv} {a}) {mr} r={N(z.Real)}{(_portsQuiet ? " noisy=0" : "")}", ec.InstancePath);
            int num = (int)Real(ec, "Num", _ports.Count + 1);
            _ports[num] = (vname, rname);
            _portNodes[num] = (a, b);
            _portZ0[num] = z.Real;
        }

        // ── sources ──────────────────────────────────────────────────────

        // brief VCK-4 — a VOLTAGE source with an AC stimulus ends on an internal net, and a second source carrying only the stimulus
        // goes from there to its real second terminal: the two in series are the source's own value plus AcMag, whatever form its own
        // line takes (DC, a waveform, a tone, a behavioural expression). A current source's stimulus is a source beside it.
        private readonly Dictionary<string, (string Mid, string To)> _acSplit = [];

        private (string A, string B) Nets(ElaboratedComponent ec, bool current)
        {
            if (current) return (Node(ec.Nodes[1]), Node(ec.Nodes[0]));
            string b = Node(ec.Nodes[1]);
            if (ec.AcStimulus is { } ac && ac != Complex.Zero)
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
            if (ec.AcStimulus is not { } ac || ac == Complex.Zero) return;
            string keys = $"dc=0 mag={N(ac.Magnitude)} phase={N(Math.Round(ac.Phase * 180 / Math.PI, 9))}";
            if (current)
            {
                var (a, b) = Nets(ec, true);
                Line($"{_names.Instance(ec.InstancePath, 'I', "ac")} ({a} {b}) {Builtin("isource")} {keys}", ec.InstancePath + " (AC stimulus)");
            }
            else if (_acSplit.TryGetValue(ec.InstancePath, out var m))
                Line($"{_names.Instance(ec.InstancePath, 'V', "ac")} ({m.Mid} {m.To}) {Builtin("vsource")} {keys}", ec.InstancePath + " (AC stimulus)");
        }

        private void DcSource(ElaboratedComponent ec, bool current)
        {
            double v = current ? (Has(ec, "Idc") ? Real(ec, "Idc", 0) : Real(ec, "I", 0)) : (Has(ec, "Vdc") ? Real(ec, "Vdc", 0) : Real(ec, "V", 0));
            var (a, b) = Nets(ec, current);
            string deck = _names.Instance(ec.InstancePath, current ? 'I' : 'V');
            if (!current) _vsourceDeck[ec.InstancePath] = deck;
            Line($"{deck} ({a} {b}) {Builtin(current ? "isource" : "vsource")} dc={N(v)}", ec.InstancePath);
        }

        private string? Behavioural(Expr expr, Func<string, string?> reference, ElaboratedComponent ec)
        {
            string? text = SpiceExpressionWriter.Write(expr, reference, out string? why, DeckDialect.Vacask);
            if (text is null) Refuse(ec, why!.Replace("the SPICE dialect", "VACASK's dialect") + (why.EndsWith('.') ? "" : "."));
            return text;
        }

        private void Waveform(ElaboratedComponent ec, WaveformSourceModel w)
        {
            bool current = w.IsCurrent;
            var (a, b) = Nets(ec, current);
            double at0 = w.ValueAt(0);
            if (!WaveformsPlay)
            {
                // no analysis here plays it: every one but a transient (and a shooting run) sees its DC value, whatever it does at t = 0
                string still = _names.Instance(ec.InstancePath, current ? 'I' : 'V');
                if (!current) _vsourceDeck[ec.InstancePath] = still;
                Line($"{still} ({a} {b}) {Builtin(current ? "isource" : "vsource")} dc={N(w.SteadyValue)}", ec.InstancePath);
                return;
            }
            if (NotInThePeriod(w) is { } aperiodic) { Refuse(ec, aperiodic); return; }
            if (w.Waveform == WaveformKind.Expr && req.Analyses.Any(x => x is not TransientAnalysis))
            {
                Refuse(ec, "an expression in time plays in the transient only, and the deck's other analyses take its DC value; write them one at a time.");
                return;
            }
            if (w.SteadyValue != at0 && !_allUic && (_shooting.Length > 0 || _trans.Any(t => !t.Uic)))
            {
                Refuse(ec, $"its Dc ({N(w.SteadyValue)}) differs from its value at t = 0 ({N(at0)}): VACASK's operating point takes a "
                         + "waveform source at t = 0, so the operating point would not be circuitRF's. Use InitialState=zero, or remove Dc.");
                return;
            }
            string module = Builtin(current ? "isource" : "vsource");
            string body;
            switch (w.Waveform)
            {
                case WaveformKind.Pulse:
                {
                    var p = w.PulseShape;
                    if (p.Rise <= 0)
                    {
                        Refuse(ec, "Rise=0: VACASK's pulse divides by its rise time, which must be greater than 0. State a nonzero time.");
                        return;
                    }
                    bool noFall = double.IsPositiveInfinity(p.Width);
                    if (!noFall && p.Fall <= 0)
                    {
                        Refuse(ec, "Fall=0: VACASK reads a zero fall as no fall at all (the pulse stays at its top), so the pulse would not be "
                                 + "this one. State a nonzero time.");
                        return;
                    }
                    double period = noFall ? 0 : Math.Max(p.Period, 0);
                    if (period > 0 && !(period > p.Rise + p.Fall + p.Width))
                    {
                        Refuse(ec, "Period does not exceed Rise + Width + Fall, which VACASK's pulse requires.");
                        return;
                    }
                    body = $"type=\"pulse\" val0={N(p.V1)} val1={N(p.V2)} delay={N(p.Delay)} rise={N(p.Rise)} fall={N(noFall ? 0 : p.Fall)} "
                         + $"width={N(noFall ? 0 : p.Width)} period={N(period)}";
                    break;
                }
                case WaveformKind.Exp:
                {
                    var e = w.ExpShape;
                    double td2 = double.IsPositiveInfinity(e.Delay2) ? 1e30 : e.Delay2 - e.Delay1;
                    if (!(td2 > 0)) { Refuse(ec, "Delay2 does not follow Delay1: VACASK's exp takes the length of its rising phase, which must be greater than 0."); return; }
                    if (!(e.Tau1 > 0) || !(e.Tau2 > 0)) { Refuse(ec, "Tau1 and Tau2 must be greater than 0: VACASK's exp divides by them."); return; }
                    body = $"type=\"exp\" val0={N(e.V1)} val1={N(e.V2)} delay={N(e.Delay1)} td2={N(td2)} tau1={N(e.Tau1)} tau2={N(e.Tau2)}";
                    break;
                }
                case WaveformKind.Sffm:
                {
                    var s = w.SffmShape;
                    if (s.Carrier == 0) { Refuse(ec, "Carrier=0: VACASK's fm has no frequency to modulate."); return; }
                    double sig = s.Signal == 0 ? 1 : s.Signal;
                    if (s.Signal == 0 && s.ModIndex != 0) { Refuse(ec, "Signal=0 with a modulation index: the modulating tone has no frequency."); return; }
                    body = $"type=\"fm\" sinedc={N(s.Offset)} ampl={N(s.Amplitude)} freq={N(s.Carrier)} modfreq={N(sig)} modindex={N(s.ModIndex)}";
                    break;
                }
                case WaveformKind.Pwl:
                {
                    var p = w.PwlShape;
                    if (p.Times.Count < 2) { Refuse(ec, "a PWL needs at least two points."); return; }
                    if (p.Times[0] < 0) { Refuse(ec, "a PWL's first time must not be negative."); return; }
                    for (int i = 1; i < p.Times.Count; i++)
                        if (!(p.Times[i] > p.Times[i - 1])) { Refuse(ec, "a PWL's times must increase strictly: VACASK's pwl has no vertical step."); return; }
                    var pts = string.Join(", ", Enumerable.Range(0, p.Times.Count).Select(i => $"{N(p.Times[i])}, {N(p.Values[i])}"));
                    string period = "";
                    if (p.Repeat)
                    {
                        if (p.Times[0] != 0 || p.Values[0] != p.Values[^1])
                        {
                            Refuse(ec, "a repeating PWL is written only when it starts at 0 and returns to its first value: VACASK's period wraps "
                                     + "the whole waveform and needs its last point to meet its first.");
                            return;
                        }
                        period = $" period={N(p.Times[^1])}";
                    }
                    body = $"type=\"pwl\" wave=[{pts}]{period}";
                    break;
                }
                default:
                {
                    var (expr, scope) = w.ExprShape;
                    if (expr is null) { Refuse(ec, "it has no expression."); return; }
                    string? text = Behavioural(expr, name =>
                        name == TimeVariable.Name ? "$abstime"
                        : scope.TryGetValue(name, out var v) && v.Kind == ValueKind.Real ? $"({SpiceExpressionWriter.VacaskNumber(v.AsReal())})"
                        : _globals.TryGetValue(name, out var g) ? $"({SpiceExpressionWriter.VacaskNumber(g)})"
                        : null, ec);
                    if (text is null) return;
                    Line($"{_names.Instance(ec.InstancePath, 'B')} ({a} {b}) {(current ? "i" : "v")}={text}", ec.InstancePath);
                    return;
                }
            }
            string deck = _names.Instance(ec.InstancePath, current ? 'I' : 'V');
            if (!current) _vsourceDeck[ec.InstancePath] = deck;
            _waves.Add(new Wave(deck, body[(body.IndexOf('"') + 1)..body.IndexOf('"', body.IndexOf('"') + 1)], w.SteadyValue, tone: false));
            Line($"{deck} ({a} {b}) {module} {body}", ec.InstancePath);
        }

        private static string Sine(double dc, double hz, Complex phasor, double damping) =>
            $"type=\"sine\" sinedc={N(dc)} ampl={N(phasor.Magnitude)} freq={N(hz)} tdphase={N(phasor.Phase * 180 / Math.PI + 90)} theta={N(damping)}";

        /// <summary>A ramped or delayed tone as an expression in time: dc + env(t)·Σ|p|·cos(2πf(t − Delay) + arg p) — the transient
        /// engine's own envelope, which VACASK's sine (holding its t = Delay value before its delay) is not.</summary>
        private static string Ramped(double dc, IEnumerable<(double Hz, Complex P)> tones, double delay, double ramp, double damping)
        {
            string tau = $"($abstime-({N(delay)}))";
            string env = ramp > 0
                ? $"(($abstime<({N(delay)})) ? 0 : (({tau}<({N(ramp)})) ? (0.5*(1-cos({N(Math.PI / ramp)}*{tau}))) : 1))"
                : $"(($abstime<({N(delay)})) ? 0 : 1)";
            if (damping != 0) env = $"({env}*exp(-({N(damping)})*{tau}))";
            var sum = string.Join("+", tones.Select(t => $"({N(t.P.Magnitude)})*cos({N(2 * Math.PI * t.Hz)}*{tau}+({N(t.P.Phase)}))"));
            return $"({N(dc)})+{env}*({sum})";
        }

        /// <summary>A Delay with no Ramp is a step in time, and as a behavioural source it has no breakpoint: measured on VACASK 0.3.4, the
        /// integrator aborts ("Timestep too small") looking for it. VACASK's own sine would hold its t = Delay value before the delay,
        /// which circuitRF's tone does not, so there is no exact spelling: refused, and a Ramp makes it continuous.</summary>
        private bool StepDelay(ElaboratedComponent ec, double delay, double ramp)
        {
            if (!(delay > 0) || ramp > 0) return false;
            Refuse(ec, "its Delay with no Ramp starts the tone with a step in time: as a behavioural source that step has no breakpoint and "
                     + "VACASK's integrator aborts at it, and VACASK's own sine holds its value at the delay before it, which a circuitRF tone "
                     + "does not. Give it a Ramp, or remove the Delay.");
            return true;
        }

        private void Tone(ElaboratedComponent ec, ToneSourceModelBase ts)
        {
            bool current = ts is CurrentToneSourceModel;
            var (a, b) = Nets(ec, current);
            var (delay, ramp, damping) = ToneShape(ec);
            double dc = ts.DcValue;
            var tones = new List<(double Hz, Complex P)>();
            foreach (var (hz, p) in ts.Tones)
            {
                if (Math.Abs(hz) < 1e-9) dc += p.Real;
                else if (TonesPlay) tones.Add((hz, p));     // no analysis of the deck plays it otherwise: a tone is its DC value
            }
            if (tones.Any(t => OffGrid(ec, t.Hz)) || (tones.Count > 0 && ShapeConflict(ec, delay, ramp, damping))) return;
            string src = Builtin(current ? "isource" : "vsource");
            if (tones.Count > 0 && StepDelay(ec, delay, ramp)) return;
            if ((ramp > 0 || delay > 0) && tones.Count > 0)
            {
                Line($"{_names.Instance(ec.InstancePath, 'B')} ({a} {b}) {(current ? "i" : "v")}={Ramped(dc, tones, delay, ramp, damping)}", ec.InstancePath);
                return;
            }
            if (tones.Count == 0)
            {
                string d = _names.Instance(ec.InstancePath, current ? 'I' : 'V');
                if (!current) _vsourceDeck[ec.InstancePath] = d;
                Line($"{d} ({a} {b}) {src} dc={N(dc)}", ec.InstancePath);
                return;
            }
            if (!current)
            {
                string from = a;
                for (int k = 0; k < tones.Count; k++)
                {
                    string to = k == tones.Count - 1 ? b : _names.Internal($"{ec.InstancePath}_t{k + 1}");
                    string deck = k == 0 ? _names.Instance(ec.InstancePath, 'V') : _names.Instance(ec.InstancePath, 'V', $"t{k + 1}");
                    if (k == 0) _vsourceDeck[ec.InstancePath] = deck;
                    _waves.Add(new Wave(deck, "sine", k == 0 ? dc : 0, tone: true));
                    Line($"{deck} ({from} {to}) {src} {Sine(k == 0 ? dc : 0, tones[k].Hz, tones[k].P, damping)}",
                         k == 0 ? ec.InstancePath : $"{ec.InstancePath} (tone {k + 1})");
                    from = to;
                }
                return;
            }
            for (int k = 0; k < tones.Count; k++)
            {
                string deck = k == 0 ? _names.Instance(ec.InstancePath, 'I') : _names.Instance(ec.InstancePath, 'I', $"t{k + 1}");
                _waves.Add(new Wave(deck, "sine", k == 0 ? dc : 0, tone: true));
                Line($"{deck} ({a} {b}) {src} {Sine(k == 0 ? dc : 0, tones[k].Hz, tones[k].P, damping)}",
                     k == 0 ? ec.InstancePath : $"{ec.InstancePath} (tone {k + 1})");
            }
        }

        private void P1Tone(ElaboratedComponent ec, P1ToneModel p1)
        {
            if (p1.HasHarmonicTerminations)
            {
                Refuse(ec, "its harmonic terminations Z[k] other than Z[1] are a frequency-defined impedance, which VACASK's dialect has no element for.");
                return;
            }
            Complex z = p1.GetDeclaredZ(1);
            if (z.Imaginary != 0 || !(z.Real > 0))
            {
                Refuse(ec, "its impedance Z is not a positive resistance, and a reactive source impedance is a frequency-defined element.");
                return;
            }
            double pavl = Math.Pow(10.0, (p1.PavlDbm - 30.0) / 10.0);
            double vs = Math.Sqrt(8.0 * pavl * z.Real);
            var phasor = Complex.FromPolarCoordinates(vs, p1.PhaseRad);
            var (delay, ramp, damping) = ToneShape(ec);
            string ext = Node(ec.Nodes[0]), rf = Node(ec.Nodes.Length > 1 ? ec.Nodes[1] : 0);
            string drv = _names.Internal(ec.InstancePath + "_drv");
            if (TonesPlay && OffGrid(ec, p1.FreqHz)) return;
            if (ShapeConflict(ec, delay, ramp, damping) || StepDelay(ec, delay, ramp)) return;
            bool behavioural = ramp > 0 || delay > 0;
            string vname;
            if (behavioural)
            {
                if (_hasSparam || _hbSs)
                {
                    Refuse(ec, "with a Ramp or a Delay it is a behavioural source, which a small-signal analysis cannot take as a port; remove them for the S-parameter analysis.");
                    return;
                }
                vname = _names.Instance(ec.InstancePath, 'B');
                Line($"{vname} ({drv} {rf}) v={Ramped(0, [(p1.FreqHz, phasor)], delay, ramp, damping)}", ec.InstancePath);
            }
            else
            {
                vname = _names.Instance(ec.InstancePath, 'V');
                if (TonesPlay) _waves.Add(new Wave(vname, "sine", 0, tone: true));
                Line($"{vname} ({drv} {rf}) {Builtin("vsource")} {(TonesPlay ? Sine(0, p1.FreqHz, phasor, damping) : "dc=0")}{(_hbSs ? SsSpur : "")}", ec.InstancePath);
            }
            string rname = _names.Instance(ec.InstancePath, 'R', "z");
            Line($"{rname} ({ext} {drv}) {Load("resistor.osdi", "resistor")} r={N(z.Real)}{(_portsQuiet ? " noisy=0" : "")}", ec.InstancePath + " (Z)");
            if (_hasSparam || _hbSs)
            {
                int num = (int)Real(ec, "Num", _ports.Count + 1);
                _ports[num] = (vname, rname);
                _portNodes[num] = (ext, rf);
                _portZ0[num] = z.Real;
            }
        }

        // ── the switch, the SDD ──────────────────────────────────────────

        private void Switch(ElaboratedComponent ec, VSwitchModel sw)
        {
            if (sw.Hyst != 0) { Refuse(ec, "its hysteresis is a state a behavioural source cannot hold."); return; }
            string p = Node(ec.Nodes[0]), n = Node(ec.Nodes[1]), cp = Node(ec.Nodes[2]), cn = Node(ec.Nodes[3]);
            double lnOff = -Math.Log(sw.Roff), lnOn = -Math.Log(sw.Ron);
            string u = $"min(max((v({cp},{cn})-({N(sw.Voff)}))/({N(sw.Von - sw.Voff)}),0),1)";
            string g = $"exp(({N(lnOff)})+({N(lnOn - lnOff)})*(3*{u}*{u}-2*{u}*{u}*{u}))";
            Line($"{_names.Instance(ec.InstancePath, 'B')} ({p} {n}) i=v({p},{n})*{g}", ec.InstancePath);
        }

        /// <summary>Whether <paramref name="src"/> is written as a voltage source of its own name, whose current <c>i()</c> can read.</summary>
        private bool WrittenAsV(ElaboratedComponent src) => src.Model switch
        {
            IProbeModel or VdcModel => true,
            ToneSourceModel => ToneShape(src) is { Delay: <= 0, Ramp: <= 0 },
            WaveformSourceModel w => !w.IsCurrent && (w.Waveform != WaveformKind.Expr || !WaveformsPlay),
            _ => false,
        };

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
                    if (Text() != "1") { Refuse(ec, $"its {key} names a port of a multi-port control reference, which VACASK's i() cannot read."); return; }
                }
            }
            foreach (var (n, target) in controls)
                if (Sibling(ec.InstancePath, target) is { } src && !WrittenAsV(src))
                {
                    Refuse(ec, $"it reads the current of '{target}' ({src.ComponentType}), which VACASK cannot (C[{n}]).");
                    return;
                }
            string Pin(int p, int k) => Node(ec.Nodes[2 * (p - 1) + k]);
            string? Ref(string name)
            {
                if (name == TimeVariable.Name) return "$abstime";
                if (name.Length > 2 && name[0] == '_' && name[1] == 'v' && int.TryParse(name[2..], NumberStyles.None, Inv, out int p) && p >= 1 && p <= ports)
                    return $"v({Pin(p, 0)},{Pin(p, 1)})";
                if (name.Length > 2 && name[0] == '_' && name[1] == 'c' && int.TryParse(name[2..], NumberStyles.None, Inv, out int c) && controls.TryGetValue(c, out var target))
                {
                    var src = Sibling(ec.InstancePath, target);
                    if (src is null || !WrittenAsV(src)) return null;
                    return $"i({_names.Instance(src.InstancePath, 'V')})";
                }
                if (numeric.TryGetValue(name, out double d)) return $"({SpiceExpressionWriter.VacaskNumber(d)})";
                if (_globals.TryGetValue(name, out double g)) return $"({SpiceExpressionWriter.VacaskNumber(g)})";
                return null;
            }
            string? Expr(string text, string what)
            {
                Expressions.Expr ast;
                try { ast = Parser.Parse(text); }
                catch (Exception ex) { Refuse(ec, $"its {what} does not parse ({ex.Message.TrimEnd('.')})."); return null; }
                string? s = SpiceExpressionWriter.Write(ast, Ref, out string? why, DeckDialect.Vacask);
                if (s is null) Refuse(ec, why!.Replace("the SPICE dialect", "VACASK's dialect") + (why.Contains("i()") ? "" : $" (in {what})") + ".");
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
                string? i = current.TryGetValue(p, out var ie) ? Expr(ie, $"I[{p},0]") : null;
                string? q = charge.TryGetValue(p, out var qe) ? Expr(qe, $"I[{p},1]") : null;
                if (i is not null || q is not null)
                {
                    // the current is I plus the charge's time derivative, on one source: the dialect has ddt
                    string body = string.Join("+", new[] { i, q is null ? null : $"ddt({q})" }.Where(x => x is not null));
                    Line($"{_names.Instance(ec.InstancePath, 'B', $"i{p}")} ({a} {b}) i={body}", $"{ec.InstancePath} I[{p},0]" + (q is null ? "" : " + ddt I[" + p + ",1]"));
                }
                if (voltage.TryGetValue(p, out var ve) && Expr(ve, $"V[{p}]") is { } v)
                    Line($"{_names.Instance(ec.InstancePath, 'B', $"v{p}")} ({a} {b}) v={v}", $"{ec.InstancePath} V[{p}]");
            }
        }

        // ── Verilog-A ────────────────────────────────────────────────────

        private string? SourceFor(string compiled)
        {
            string neutral = OsdiBuilds.NeutralPath(compiled);
            foreach (var c in new[] { Path.ChangeExtension(neutral, ".va"), Path.ChangeExtension(compiled, ".va") })
                if (File.Exists(c)) return Path.GetFullPath(c);
            return null;
        }

        private void VerilogA(ElaboratedComponent ec, ExternalDeviceModel ext)
        {
            if (VerilogAFileResolver.ModelFileIn(ext.ProviderName) is not { Length: > 0 } file)
            {
                Refuse(ec, "a device a kit's worker evaluates has no Verilog-A source VACASK can load.");
                return;
            }
            string? va = OsdiBuilds.IsCompiled(file) ? SourceFor(file) : File.Exists(file) ? Path.GetFullPath(file) : null;
            if (va is null)
            {
                Refuse(ec, "its model is a compiled .osdi with no Verilog-A source beside it, and the deck loads the source so that VACASK's own "
                         + "compiler builds it.");
                return;
            }
            double tC = Temperature.ResolveDeviceC(ec.Parameters, _nl.AmbientC);
            if (Math.Abs(tC - _nl.AmbientC) > 1e-9)
            {
                Refuse(ec, $"it runs at {N(tC)} °C, not the ambient {N(_nl.AmbientC)} °C, and a Verilog-A model has no instance temperature "
                         + "in VACASK's dialect.");
                return;
            }
            string fileName = Path.GetFileName(va);
            var have = _sources.FirstOrDefault(s => string.Equals(s.Path, va, StringComparison.Ordinal));
            if (have is null)
            {
                string unique = fileName;
                for (int k = 2; _sources.Any(s => s.FileName.Equals(unique, StringComparison.OrdinalIgnoreCase)); k++)
                    unique = Path.GetFileNameWithoutExtension(fileName) + "_" + k + Path.GetExtension(fileName);
                have = new VacaskSource(unique, va);
                _sources.Add(have);
            }
            if (!_loads.Contains(have.FileName)) _loads.Add(have.FileName);
            int pins = ext.ConnectedPinCount ?? ext.ExternalPinCount;
            string model = _names.Model("va_", ec.InstancePath);
            var parms = new List<string>();
            foreach (var (k, v) in ec.Parameters)
            {
                if (k.StartsWith("__", StringComparison.Ordinal) || k is "File" or "Model" or "Pins" or "m" || k == Temperature.AbsoluteParamName
                    || k == Temperature.DeltaParamName) continue;
                if (v.Kind == ValueKind.Real) parms.Add($"{k.ToLowerInvariant()}={N(v.AsReal())}");
                else { Refuse(ec, $"its parameter {k} is {v.Kind}, which the dialect's model line cannot carry."); return; }
            }
            // VACASK knows a compiled module and its parameters by their lower-case names, and takes on the instance line only the few a module
            // declares type="instance"; the model line takes them all, and each device has a model line of its own
            Line($"model {model} {ext.Descriptor.TypeId.ToLowerInvariant()}" + (parms.Count > 0 ? " " + string.Join(' ', parms) : ""), ec.InstancePath + " (model)");
            Line($"{_names.Instance(ec.InstancePath, 'N')} {NodeList(ec.Nodes.Take(pins))} {model}"
                 + (ec.Multiplicity != 1 ? $" $mfactor={N(ec.Multiplicity)}" : ""), ec.InstancePath);
        }

        // ── the four device models ───────────────────────────────────────

        private void Device(ElaboratedComponent ec, SpiceDeviceModel m)
        {
            double tDev = Temperature.ResolveDeviceC(ec.Parameters, _nl.AmbientC);
            double tnom = Real(ec, "Tnom", Temperature.NominalC);
            if (Math.Abs(tDev - tnom) > 1e-9)
            {
                Refuse(ec, $"it runs at {N(tDev)} °C, not its Tnom of {N(tnom)} °C, and circuitRF's junction temperature relations "
                         + "(a temperature-dependent bandgap) are not VACASK's; away from Tnom the two models are different equations.");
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
                if (m.Level == 3 && row.CircuitRf is "Eta" or "Delta" or "Vmax") continue;
                switch (row.Status)
                {
                    case SpiceParameterStatus.NoEffect: continue;
                    case SpiceParameterStatus.NoCounterpart:
                        if (value != row.CircuitRfDefault)
                        {
                            Refuse(ec.InstancePath, "", SpiceDeviceTable.NoCounterpart(ec.InstancePath, row, m)
                                .Replace("the SPICE dialect's", "VACASK's")[(ec.InstancePath.Length + 2)..] + ".");
                            refused = true;
                        }
                        continue;
                }
                // Bv = 0 is "breakdown not modelled" in circuitRF; VACASK's model reads a written bv=0 as a breakdown at 0 V, which its
                // harmonic balance cannot converge on, and has no breakdown when bv is left out
                if (row.CircuitRf == "Bv" && value == 0) continue;
                // every mapped parameter is written: the two dialects' defaults differ, and an omitted one is the dialect's own
                (row.OnInstance ? inst : card).Add($"{SpiceDeviceModel.VacaskName(row)}={N(value)}");
            }
            if (refused) return;
            if (m.Level == 3)
            {
                // circuitRF's level-3 card states no oxide, so it has no gate charge; the model's own default would be 100 nm
                card.Add("tox=1e6");
                _el.Append("// ").Append(ec.InstancePath)
                   .AppendLine(": tox=1e6 — circuitRF's card states no oxide, so it has no gate charge; the model's default would be 100 nm.");
            }
            if (m.VacaskType(ec.ComponentType) is int type) card.Insert(0, $"type={type}");
            if (!_loads.Contains(m.VacaskOsdi)) _loads.Add(m.VacaskOsdi);
            string cardName = _names.Model("m_", ec.InstancePath);
            Line($"model {cardName} {m.VacaskModule}{(card.Count > 0 ? " " + string.Join(' ', card) : "")}", ec.InstancePath + " (model)");
            if (ec.Multiplicity != 1) inst.Add($"$mfactor={N(ec.Multiplicity)}");
            inst.Add($"temp={N(tDev)}");
            Line($"{_names.Instance(ec.InstancePath, m.Letter)} {NodeList(SpiceDeckWriter.DrawnTerminals(ec).Take(m.Terminals))} {cardName} {string.Join(' ', inst)}",
                 ec.InstancePath);
        }

        // ── lines and fits ───────────────────────────────────────────────

        private void UniformLine(ElaboratedComponent ec, IUniformLine line)
        {
            if (line.Ends(ec.Nodes) is not { } ends) { Refuse(ec, "it is not a ground-referenced two-conductor line here."); return; }
            string a = Node(ends.A), b = Node(ends.B), rf = Node(ec.ReferenceNode);
            // judged at the highest frequency the deck reaches: at 1 Hz every dispersive line is an ideal one
            double fHi = Math.Max(TopHz(), 1), fLo = fHi / 3;
            if (SpiceDeckWriter.Lossless(line, fHi, fLo, out double z0, out double tau))
            {
                if (tau == 0) { Refuse(ec, "it has no length."); return; }
                Line($"{_names.Instance(ec.InstancePath, 'T')} ({a} {rf} {b} {rf}) {Load("tline_ideal.osdi", "tline_ideal")} z0={N(z0)} td={N(tau)}", ec.InstancePath);
                return;
            }
            if (_fitSet is not null && _fitSet.Lines.TryGetValue(ec.InstancePath, out var res)) { FitLine(ec, res); return; }
            if (_fitSet is not null && _fitSet.Blocks.TryGetValue(ec.InstancePath, out var blk)) { FitBlock(ec, blk); return; }
            Refuse(ec, _fitSet is not null && _fitSet.Refusals.TryGetValue(ec.InstancePath, out var why)
                ? $"SpiceFit=yes could not realize it: {why}"
                : "a lossy or dispersive line has no exact counterpart in VACASK's dialect, which has the lossless tline_ideal only."
                + FitHint(" SpiceFit=yes writes it as circuitRF's delay and causal residual."));
        }

        private void Lumped(ElaboratedComponent ec, ILumpedNetwork ln)
        {
            if (ln.Lumped is not { } net)
            {
                if (_fitSet is not null && _fitSet.Blocks.TryGetValue(ec.InstancePath, out var blk)) { FitBlock(ec, blk); return; }
                Refuse(ec, _fitSet is not null && _fitSet.Refusals.TryGetValue(ec.InstancePath, out var why)
                    ? $"SpiceFit=yes could not realize it: {why}"
                    : "its model varies with frequency (its arms are lines), so it is not a fixed lumped network."
                    + FitHint(" SpiceFit=yes writes circuitRF's rational fit of it."));
                return;
            }
            var internals = Enumerable.Range(0, net.Internal).Select(k => _names.Internal($"{ec.InstancePath}_n{k + 1}")).ToArray();
            string At(int k) => k == LumpedNetwork.Ground ? Node(ec.ReferenceNode) : k < net.Ports ? Node(ec.Nodes[k]) : internals[k - net.Ports];
            string Name(int index, char kind) => _names.Instance(ec.InstancePath, kind, index == 1 ? null : $"e{index}");
            int i = 0;
            foreach (var e in net.Elements)
            {
                i++;
                string label = i == 1 ? ec.InstancePath : $"{ec.InstancePath} ({e.Kind}{i})";
                switch (e.Kind)
                {
                    case 'K':
                        Line($"{Name(i, 'K')} () {Builtin("mutual")} k={N(e.Value)} ind1={Q(Name(e.A + 1, 'L'))} ind2={Q(Name(e.B + 1, 'L'))}", label);
                        break;
                    case 'R': Line($"{Name(i, 'R')} ({At(e.A)} {At(e.B)}) {Load("resistor.osdi", "resistor")} r={N(e.Value)}", label); break;
                    case 'C': Line($"{Name(i, 'C')} ({At(e.A)} {At(e.B)}) {Load("capacitor.osdi", "capacitor")} c={N(e.Value)}", label); break;
                    case 'L': Line($"{Name(i, 'L')} ({At(e.A)} {At(e.B)}) {Load("inductor.osdi", "inductor")} l={N(e.Value)}", label); break;
                    default: Refuse(ec, $"its network holds a '{e.Kind}' element, which has no counterpart in VACASK's dialect."); return;
                }
            }
        }

        private string States(string prefix, string u, IReadOnlyList<Complex> poles, Func<int, Complex> residue, string path)
        {
            var terms = new List<string>();
            string mc = Load("capacitor.osdi", "capacitor");
            for (int k = 0; k < poles.Count; k++)
            {
                var a = poles[k];
                double m = a.Magnitude;
                if (a.Imaginary == 0)
                {
                    string y = _names.Internal($"{prefix}_x{k}");
                    Line($"{_names.Instance(path, 'C', $"{prefix}_x{k}")} ({y} 0) {mc} c={N(1 / m)}", path + " (state)");
                    Line($"{_names.Instance(path, 'B', $"{prefix}_x{k}")} (0 {y}) i={u}+({N(a.Real / m)})*v({y})", path + " (state)");
                    terms.Add($"({N(residue(k).Real / m)})*v({y})");
                    continue;
                }
                string y1 = _names.Internal($"{prefix}_x{k}a"), y2 = _names.Internal($"{prefix}_x{k}b");
                double sg = a.Real / m, om = a.Imaginary / m;
                Line($"{_names.Instance(path, 'C', $"{prefix}_x{k}a")} ({y1} 0) {mc} c={N(1 / m)}", path + " (state)");
                Line($"{_names.Instance(path, 'B', $"{prefix}_x{k}a")} (0 {y1}) i=2*({u})+({N(sg)})*v({y1})+({N(om)})*v({y2})", path + " (state)");
                Line($"{_names.Instance(path, 'C', $"{prefix}_x{k}b")} ({y2} 0) {mc} c={N(1 / m)}", path + " (state)");
                Line($"{_names.Instance(path, 'B', $"{prefix}_x{k}b")} (0 {y2}) i=({N(-om)})*v({y1})+({N(sg)})*v({y2})", path + " (state)");
                var r = residue(k);
                terms.Add($"({N(r.Real / m)})*v({y1})+({N(r.Imaginary / m)})*v({y2})");
                k++;
            }
            return terms.Count == 0 ? "0" : string.Join("+", terms);
        }

        private void FitBlock(ElaboratedComponent ec, SpiceBlockFit fit)
        {
            int n = fit.Nodes.Count;
            string rf = Node(fit.ReferenceNode);
            var sense = new string[n];
            var u = new string[n];
            _el.Append("// ").Append(ec.InstancePath).AppendLine(": circuitRF's rational fit, not the element itself");
            var tail = new string[n];
            string vs = Builtin("vsource"), mr = Load("resistor.osdi", "resistor");
            for (int j = 0; j < n; j++)
            {
                string p = Node(fit.Nodes[j]);
                tail[j] = _names.Internal($"{ec.InstancePath}_p{j + 1}");
                sense[j] = _names.Instance(ec.InstancePath, 'V', $"p{j + 1}");
                Line($"{sense[j]} ({p} {tail[j]}) {vs} dc=0", $"{ec.InstancePath} (port {j + 1})");
                u[j] = $"(v({p},{rf})+({N(fit.Z0)})*i({sense[j]}))";
            }
            var stateSum = new List<string>[n];
            for (int i = 0; i < n; i++) stateSum[i] = [];
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                {
                    int ii = i, jj = j;
                    string s = States($"{ec.InstancePath}_s{i + 1}{j + 1}", u[jj], fit.Poles, k => fit.Residues[ii * n + jj][k], ec.InstancePath);
                    if (s != "0") stateSum[i].Add(s);
                }
            for (int i = 0; i < n; i++)
            {
                var terms = new List<string>();
                for (int j = 0; j < n; j++)
                    if (fit.D[i * n + j] != 0) terms.Add($"({N(fit.D[i * n + j])})*{u[j]}");
                terms.AddRange(stateSum[i]);
                string mid = _names.Internal($"{ec.InstancePath}_w{i + 1}");
                Line($"{_names.Instance(ec.InstancePath, 'R', $"z{i + 1}")} ({tail[i]} {mid}) {mr} r={N(fit.Z0)} noisy=0", $"{ec.InstancePath} (port {i + 1} Z0)");
                Line($"{_names.Instance(ec.InstancePath, 'B', $"w{i + 1}")} ({mid} {rf}) v={(terms.Count == 0 ? "0.0" : string.Join("+", terms))}",
                     $"{ec.InstancePath} (port {i + 1} wave)");
            }
            _fits.Add((ec.InstancePath, SnpRoute.FitSentence("VACASK", ec.InstancePath)));
        }

        private void FitLine(ElaboratedComponent ec, SpiceLineResidual r)
        {
            _el.Append("// ").Append(ec.InstancePath).AppendLine(": a lossless line plus circuitRF's causal residual, not the line itself");
            string a = Node(r.NodeA), b = Node(r.NodeB);
            var ends = new[] { (Near: a, Far: b, Tag: "a"), (Near: b, Far: a, Tag: "b") };
            var sense = new Dictionary<string, string>();
            var tail = new Dictionary<string, string>();
            string vs = Builtin("vsource"), mr = Load("resistor.osdi", "resistor"), tl = Load("tline_ideal.osdi", "tline_ideal");
            foreach (var e in ends)
            {
                tail[e.Tag] = _names.Internal($"{ec.InstancePath}_{e.Tag}");
                sense[e.Tag] = _names.Instance(ec.InstancePath, 'V', e.Tag);
                Line($"{sense[e.Tag]} ({e.Near} {tail[e.Tag]}) {vs} dc=0", $"{ec.InstancePath} (end {e.Tag})");
            }
            foreach (var e in ends)
            {
                string other = e.Tag == "a" ? "b" : "a";
                string w = _names.Internal($"{ec.InstancePath}_w{other}"), wd = _names.Internal($"{ec.InstancePath}_wd{other}");
                Line($"{_names.Instance(ec.InstancePath, 'B', $"w{other}")} ({w} 0) v=v({e.Far})+({N(r.Zc)})*i({sense[other]})", $"{ec.InstancePath} (wave)");
                Line($"{_names.Instance(ec.InstancePath, 'T', $"d{other}")} ({w} 0 {wd} 0) {tl} z0=1 td={N(r.TauS)}", $"{ec.InstancePath} (delay)");
                Line($"{_names.Instance(ec.InstancePath, 'R', $"d{other}")} ({wd} 0) {mr} r=1", $"{ec.InstancePath} (delay termination)");
                string sum = States($"{ec.InstancePath}_h{e.Tag}", $"v({wd})", r.Poles, k => r.Residues[k], ec.InstancePath);
                string drive = $"({N(r.D)})*v({wd})" + (sum == "0" ? "" : "+" + sum);
                string mid = _names.Internal($"{ec.InstancePath}_e{e.Tag}");
                Line($"{_names.Instance(ec.InstancePath, 'R', $"z{e.Tag}")} ({tail[e.Tag]} {mid}) {mr} r={N(r.Zc)}", $"{ec.InstancePath} (Zc)");
                Line($"{_names.Instance(ec.InstancePath, 'B', $"h{e.Tag}")} ({mid} 0) v={drive}", $"{ec.InstancePath} (residual)");
            }
            _fits.Add((ec.InstancePath, $"VACASK ran circuitRF's fit of {ec.InstancePath}, not the element itself"));
        }

        // ── the control block ────────────────────────────────────────────

        private string IcList(TranPlan t)
        {
            var single = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var (net, v) in t.Ic) if (net != "0") single[_names.Net(net)] = v;
            var parts = new List<string>();
            foreach (var (a, b, v) in _capIc)
            {
                if (b == "0")
                {
                    if (single.TryGetValue(a, out double other) && other != v)
                    {
                        Refuse(t.A.Name, "tran", $"a capacitor's IC of {N(v)} V on net {a} disagrees with the {N(other)} V that the analysis's IC, "
                                              + "an InitC or another capacitor gives it.");
                        continue;
                    }
                    single[a] = v;
                }
                else parts.Add($"{Q(a)}, {Q(b)}, {N(v)}");
            }
            foreach (var (net, v) in single) parts.Insert(0, $"{Q(net)}, {N(v)}");
            return parts.Count == 0 ? "" : " ic={" + string.Join(", ", parts) + "}";
        }

        private string Control()
        {
            var sb = new StringBuilder();
            sb.Append("  options temp=").Append(N(_nl.AmbientC)).Append(" tnom=").AppendLine(N(Temperature.NominalC));
            foreach (var a in req.Analyses)
            {
                switch (a)
                {
                    case DcAnalysis:
                        sb.Append(Sources(false, false)).Append("  analysis ").Append(AnalysisName(a)).AppendLine(" op");
                        break;
                    case SParameterAnalysis sp:
                        sb.Append(Sources(false, false)).Append(SParam(sp));
                        break;
                    case AcAnalysis ac:
                        sb.Append(Sources(false, false)).Append(Ac(ac));
                        break;
                    case HarmonicBalanceAnalysis or OscillatorAnalysis:
                        if (_periodic.TryGetValue(a.Name, out var per)) sb.Append(Sources(true, per.Shooting && !per.Oscillator)).Append(Periodic(per));
                        break;
                    case TransientAnalysis tr:
                    {
                        var t = _trans.FirstOrDefault(x => x.A == tr);
                        if (t is null) break;
                        sb.Append(Sources(true, true));
                        sb.Append("  options reltol=").Append(N(t.RelTol)).Append(" vntol=").Append(N(t.VTol)).Append(" abstol=").Append(N(t.ITol))
                          .Append(" tran_method=").Append(t.Gear ? "\"gear2\"" : "\"trap\"").AppendLine(req.ResidualCheck ? "" : " nr_residualcheck=0");
                        sb.Append("  analysis ").Append(AnalysisName(a)).Append(" tran stop=").Append(N(t.Stop)).Append(" step=").Append(N(t.Step))
                          .Append(" start=").Append(N(t.Start)).Append(" maxstep=").Append(N(t.MaxStep))
                          .Append(" icmode=").Append(t.Uic ? "\"uic\"" : "\"op\"")
                          .Append(t.Noise ? $" noisefmax={N(t.NoiseFMax)} noiseseed={t.NoiseSeed.ToString(Inv)}" : "").AppendLine(IcList(t));
                        break;
                    }
                }
            }
            return sb.ToString();
        }

        private static string AnalysisName(Analysis a) => AnalysisId(a.Name);

        private readonly List<string> _holds = [];

        /// <summary>The sources and resistors that hold each net at <see cref="VacaskDeckRequest.StartDc"/>, open until an <c>hb</c> closes them.</summary>
        private void WriteHolds()
        {
            if (req.StartDc is not { } at) return;
            string vs = Builtin("vsource"), mr = Load("resistor.osdi", "resistor");
            foreach (var (net, deck) in _names.Nets.ToArray())
            {
                if (!at.TryGetValue(net, out double v) || !double.IsFinite(v)) continue;
                string n = (_holds.Count + 1).ToString(Inv), mid = "crf_hold_n" + n;
                _el.Append("crf_hold_v").Append(n).Append(" (").Append(mid).Append(" 0) ").Append(vs).Append(" dc=").AppendLine(N(v));
                _el.Append("crf_hold_r").Append(n).Append(" (").Append(deck).Append(' ').Append(mid).Append(") ").Append(mr).AppendLine(" r=1e30 noisy=0");
                _holds.Add("crf_hold_r" + n);
            }
        }

        /// <summary>
        /// The <c>hb</c> or <c>pss</c> line of one periodic analysis (brief VCK-5). Tight tolerances go with it: the deck's own are a
        /// transient's (reltol 1e-3), under which a shooting run's harmonics are good to about 0.02 dB, and the harmonic balance it is
        /// compared against is good to 1e-6. A single tone is solved on <c>samplefac=1 shift=0</c>, the colocation points a plain
        /// FFT has, which is what the native harmonic balance's spectrum is; several tones keep VACASK's own sampling, which
        /// an almost-periodic transform needs.
        /// </summary>
        private string Periodic(VacaskPeriodic s)
        {
            string id = AnalysisId(s.Name);
            var sb = new StringBuilder();
            int minpts = Math.Max(2000, 100 * Math.Max(s.Harmonics, 1));
            sb.Append("  options reltol=1e-6 vntol=1e-9 abstol=1e-12");
            if (s.Shooting) sb.Append(" pss_minpts=").Append(minpts.ToString(Inv));
            sb.AppendLine();
            if (s.Oscillator)
            {
                double dc = req.KickDc is not null && req.KickDc.TryGetValue(s.Name, out double v) ? v : 0;
                sb.Append("  analysis ").Append(id).Append(" pss tper=").Append(N(1 / s.FundamentalHz)).Append(" tstab=").Append(N(s.TStabS))
                  .Append(" ic={").Append(Q(_names.Net(s.KickNet!))).Append(", ").Append(N(dc + s.KickV)).AppendLine("}");
            }
            else if (s.Shooting)
                sb.Append("  analysis ").Append(id).Append(" pss driven=1 tper=").Append(N(1 / s.FundamentalHz)).Append(" tstab=").Append(N(s.TStabS))
                  .Append(" maxacfreq=").Append(N(s.Harmonics * s.FundamentalHz)).AppendLine();
            else
            {
                string hbKeys = s.ToneHz.Length == 1
                    ? $"freq=[{N(s.ToneHz[0])}] nharm={s.MaxHarm.ToString(Inv)} truncate=\"box\" samplefac=1 shift=0"
                    : $"freq=[{string.Join(", ", s.ToneHz.Select(N))}] nharm={s.MaxMix.ToString(Inv)} immax={s.MaxMix.ToString(Inv)} truncate=\"diamond\"";
                if (_holds.Count > 0)
                {
                    string start = id + "_start", all = string.Join(", ", _holds.Select(Q));
                    sb.Append(Sources(false, false)).Append("  alter instance(").Append(all).AppendLine(") r=1");
                    sb.Append("  analysis ").Append(start).Append(" hb ").Append(hbKeys).Append(" store=").Append(Q(start)).AppendLine(" write=0");
                    sb.Append("  alter instance(").Append(all).AppendLine(") r=1e30").Append(Sources(true, false));
                    hbKeys += $" nodeset={Q(start)}";
                }
                sb.Append("  analysis ").Append(id).Append(" hb ").AppendLine(hbKeys);
                // S-parameters under drive (brief VCK-6): one hbac per port, that port's source the only one with a small-signal magnitude. The
                // magnitude 2·√Z0 is a unit incident power wave, so the port voltages read back are the waves the native run reads.
                if (s.SsHz.Length > 0 && _ports.Count > 0)
                {
                    string outspur = "[" + string.Join(',', Enumerable.Repeat("0", s.ToneHz.Length)) + "]";
                    string values = string.Join(", ", s.SsHz.Select(N));
                    string maxharm = s.SsMaxHarm >= 0 ? $" maxharm={s.SsMaxHarm.ToString(Inv)}" : "";
                    var ordered = _ports.OrderBy(p => p.Key).ToArray();
                    for (int k = 0; k < ordered.Length; k++)
                    {
                        string v = ordered[k].Value.V;
                        double mag = 2 * Math.Sqrt(_portZ0[ordered[k].Key]);
                        sb.Append("  alter instance(").Append(Q(v)).Append(") smag=[").Append(N(mag)).AppendLine("]");
                        sb.Append("  analysis ").Append(SsId(s.Name, k + 1)).Append(" hbac ").Append(hbKeys).Append(" outspur=").Append(outspur)
                          .Append(maxharm).Append(" values=[").Append(values).AppendLine("]");
                        sb.Append("  alter instance(").Append(Q(v)).AppendLine(") smag=[0]");
                    }
                }
            }
            return sb.ToString();
        }

        private string Ac(AcAnalysis ac)
        {
            double[] freqs;
            try { freqs = ac.Expand(_nl.ResolvedGlobals, _nl.GlobalsWithExplicitUnit); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Refuse(ac.Name, "ac", $"its frequencies do not resolve ({ex.Message.TrimEnd('.')}).");
                return "";
            }
            if (freqs.Length == 0) { Refuse(ac.Name, "ac", "its sweep holds no frequency."); return ""; }
            if (!_nl.Components.Any(c => c.AcStimulus is { } a && a != Complex.Zero))
            {
                Refuse(ac.Name, "ac", "no source states a stimulus; give a voltage or current source AcMag (a source with AcMag=0 is not one).");
                return "";
            }
            // the operating point is its own analysis, so the run can report OP.V as the native one does
            return $"  analysis {OpId(ac)} op\n  analysis {AnalysisName(ac)} ac values=[{string.Join(", ", freqs.Select(N))}]\n";
        }

        private string SParam(SParameterAnalysis sp)
        {
            double[] freqs;
            try { freqs = sp.Expand(_nl.ResolvedGlobals, _nl.GlobalsWithExplicitUnit); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Refuse(sp.Name, "sparam", $"its frequencies do not resolve ({ex.Message.TrimEnd('.')}).");
                return "";
            }
            if (_ports.Count == 0) { Refuse(sp.Name, "sparam", "the bench has no top-level Port, Term or P1Tone, and acsp needs a port to excite."); return ""; }
            if (freqs.Length == 0) { Refuse(sp.Name, "sparam", "its sweep holds no frequency."); return ""; }
            var ports = string.Join(", ", _ports.OrderBy(p => p.Key).SelectMany(p => new[] { Q(p.Value.V), Q(p.Value.R) }));
            string line = $"  analysis {AnalysisName(sp)} acsp ports=[{ports}] values=[{string.Join(", ", freqs.Select(N))}]\n";
            if (!Truthy(sp.NoiseExpr) || _noiseNets.Count == 0) return line;

            // Noise (brief VCK-6): one `noise` analysis per sensing output, the circuit's own noise at each. The ports' voltages give the
            // diagonal of the noise correlation matrix, and each pair its sum (the real part of the cross density) and its quadrature
            // combination (the imaginary part).
            var sb = new StringBuilder(line);
            var nums = _ports.Keys.OrderBy(k => k).ToArray();
            string input = Q(_ports[nums[0]].V), values = string.Join(", ", freqs.Select(N));
            void Noise(string tag, string outNet) =>
                sb.Append("  analysis ").Append(NoiseId(sp.Name, tag)).Append(" noise out=").Append(Q(outNet)).Append(" in=").Append(input)
                  .Append(" values=[").Append(values).AppendLine("]");
            void Ports(int noisy)
            {
                if (_portsQuiet) return;
                foreach (int k in nums) sb.Append("  alter instance(").Append(Q(_ports[k].R)).Append(") noisy=").AppendLine(noisy.ToString(Inv));
            }
            Ports(0);
            for (int i = 0; i < nums.Length; i++) Noise($"v{i + 1}", _noiseNets[$"v{i}"]);
            for (int i = 0; i < nums.Length; i++)
                for (int j = i + 1; j < nums.Length; j++)
                {
                    Noise($"p{i + 1}_{j + 1}", _noiseNets[$"p{i}_{j}"]);
                    Noise($"q{i + 1}_{j + 1}", _noiseNets[$"q{i}_{j}"]);
                }
            Ports(1);
            return sb.ToString();
        }

        /// <summary>The net each sensing output sits on, by tag (<c>v0</c>, <c>p0_1</c>, <c>q0_1</c>; ports counted from 0).</summary>
        private readonly Dictionary<string, string> _noiseNets = [];

        /// <summary>
        /// The noiseless sensing outputs of an S-parameter noise run (brief VCK-6): ideal voltage-controlled sources that read each port's
        /// voltage (they draw no current and have no noise), their sums, and, for the imaginary part of a cross density, port i's voltage plus
        /// port j's through a network whose output is jωL·g times it (a current source into an inductor), so that the output's density is
        /// S_ii + κ²·S_jj + 2κ·Im S_ij with κ = ω·L·g = f / f_ref, known at every frequency and divided out by the runner.
        /// </summary>
        private void NoiseSensors()
        {
            var sp = req.Analyses.OfType<SParameterAnalysis>().First(a => Truthy(a.NoiseExpr));
            double[] freqs;
            try { freqs = sp.Expand(_nl.ResolvedGlobals, _nl.GlobalsWithExplicitUnit); } catch (Exception) { return; }
            if (freqs.Length == 0 || _ports.Count == 0) return;
            if (freqs.Any(f => !(f > 0)))
            {
                Refuse(sp.Name, "sparam", "Noise=yes needs every frequency above 0 Hz: the noise analysis has no operating-point answer at DC.");
                return;
            }
            var nums = _ports.Keys.OrderBy(k => k).ToArray();
            string vc = Builtin("vcvs"), cc = Builtin("vccs"), ind = Load("inductor.osdi", "inductor");
            double l = 1 / (2 * Math.PI * NoiseQuadratureRefHz(freqs));
            string E(string what) => _names.Instance("__noise_" + what, 'E');
            void Sense(string net, string a, string b, string what) =>
                Line($"{E(what)} ({net} 0 {a} {b}) {vc} gain=1", "(S-parameter noise sensor)");
            // the port voltages
            for (int i = 0; i < nums.Length; i++)
            {
                string net = _names.Internal($"noise_v{i + 1}");
                _noiseNets[$"v{i}"] = net;
                var (a, b) = _portNodes[nums[i]];
                Sense(net, a, b, $"v{i + 1}");
            }
            // the quadrature network of each port j that is the second of a pair: an inductor fed the port's voltage as a current
            var q = new Dictionary<int, string>();
            for (int j = 1; j < nums.Length; j++)
            {
                string qn = _names.Internal($"noise_d{j + 1}");
                var (a, b) = _portNodes[nums[j]];
                Line($"{_names.Instance("__noise_g" + (j + 1), 'G')} (0 {qn} {a} {b}) {cc} gain=1", "(S-parameter noise sensor)");
                Line($"{_names.Instance("__noise_l" + (j + 1), 'L')} ({qn} 0) {ind} l={N(l)}", "(S-parameter noise sensor)");
                q[j] = qn;
            }
            for (int i = 0; i < nums.Length; i++)
                for (int j = i + 1; j < nums.Length; j++)
                {
                    var (ai, bi) = _portNodes[nums[i]];
                    var (aj, bj) = _portNodes[nums[j]];
                    string mid = _names.Internal($"noise_pm{i + 1}_{j + 1}"), sum = _names.Internal($"noise_p{i + 1}_{j + 1}");
                    Line($"{E($"pa{i + 1}_{j + 1}")} ({mid} 0 {ai} {bi}) {vc} gain=1", "(S-parameter noise sensor)");
                    Line($"{E($"pb{i + 1}_{j + 1}")} ({sum} {mid} {aj} {bj}) {vc} gain=1", "(S-parameter noise sensor)");
                    _noiseNets[$"p{i}_{j}"] = sum;
                    string qmid = _names.Internal($"noise_qm{i + 1}_{j + 1}"), quad = _names.Internal($"noise_q{i + 1}_{j + 1}");
                    Line($"{E($"qa{i + 1}_{j + 1}")} ({qmid} 0 {ai} {bi}) {vc} gain=1", "(S-parameter noise sensor)");
                    Line($"{E($"qb{i + 1}_{j + 1}")} ({quad} {qmid} {q[j]} 0) {vc} gain=1", "(S-parameter noise sensor)");
                    _noiseNets[$"q{i}_{j}"] = quad;
                }
        }

        // ── the deck ─────────────────────────────────────────────────────

        private string Assemble(string control)
        {
            var sb = new StringBuilder();
            // the first line of a VACASK deck is its title
            sb.Append("circuitRF deck: bench ").AppendLine(req.BenchName.Length > 0 ? req.BenchName : "(unnamed)");
            sb.Append("// written by circuitRF ").AppendLine(req.Version.Length > 0 ? req.Version : "(unknown version)");
            sb.AppendLine("// names (deck = circuitRF):");
            foreach (var (net, deck) in _names.Nets) sb.Append("//   net ").Append(deck).Append(" = ").AppendLine(net);
            foreach (var (path, deck) in _names.Instances) sb.Append("//   instance ").Append(deck).Append(" = ").AppendLine(path);
            foreach (var (_, s) in _fits) sb.Append("// ").AppendLine(s);
            sb.AppendLine();
            foreach (var l in _loads) sb.Append("load ").AppendLine(Q(l));
            foreach (var m in _models) sb.AppendLine(m);
            if (_snp.Includes.Count > 0)
            {
                // both names: with GND alone, circuitRF's 0 is an ordinary node (measured on VACASK 0.3.4)
                sb.AppendLine("ground 0 GND");
                foreach (var i in _snp.Includes) sb.Append("include ").AppendLine(Q(i.FileName));
            }
            sb.AppendLine();
            sb.Append(_el);
            sb.AppendLine();
            sb.AppendLine("control");
            sb.Append(control);
            sb.AppendLine("endc");
            return sb.ToString();
        }
    }
}
