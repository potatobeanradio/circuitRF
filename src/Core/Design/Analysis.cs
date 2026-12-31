using System;
using System.Collections.Generic;
using System.Globalization;
using CircuitRF.Core.Expressions;

namespace CircuitRF.Core.Design;

// ── Analysis hierarchy (data-model §4) ───────────────────────────────────────
// Typed shapes exist for Phase 2; the Phase-1 .cnl reader does NOT populate them —
// it fills RawDirective records instead. Types defined here so the design-layer
// shape is correct when the directive grammar is settled.

/// <summary>What an analysis's circuit is built from (brief-sdl-6 R-sdl6-1).</summary>
public enum AnalysisModel { Circuit, Em }

public abstract class Analysis(string name)
{
    public string Name    { get; } = name;
    /// <summary>When false, the analysis stays configured but is skipped at run time.</summary>
    public bool   Enabled { get; set; } = true;

    // ── What simulates it (brief-sdl-6 R-sdl6-1) ─────────────────────────────

    /// <summary>
    /// <c>model=</c>: what the circuit this analysis runs on is built from. <see cref="AnalysisModel.Circuit"/> (the
    /// default, and every analysis written before the key existed) is the circuit models; <see cref="AnalysisModel.Em"/>
    /// is the EM result of the schematic's own layout, at whatever values its variables have (SDL-6 Path A), and switches
    /// every EM-capable cell instance below it to EM too. The run host does the switching — the elaborator only ever sees
    /// the instances it produces.
    /// </summary>
    public AnalysisModel Model { get; set; } = AnalysisModel.Circuit;

    /// <summary><c>emSetup=</c>: the <c>.cem</c> that solves it when the layout has several, or null for the one there is.
    /// A path relative to the netlist's base, or a setup name. Meaningless with <see cref="AnalysisModel.Circuit"/>.</summary>
    public string? EmSetup { get; set; }

    /// <summary>The <c>model=</c> spelling of <paramref name="model"/>.</summary>
    public static string ModelToken(AnalysisModel model) => model == AnalysisModel.Em ? "em" : "circuit";

    /// <summary>Reads a <c>model=</c> value: <c>em</c> is EM, anything else the circuit models — a mistyped switch must not
    /// start EM solves nobody asked for.</summary>
    public static AnalysisModel ParseModel(string? token) =>
        token?.Trim().Trim('"').Equals("em", StringComparison.OrdinalIgnoreCase) == true ? AnalysisModel.Em : AnalysisModel.Circuit;

    // ── The WSProbe stability-margin threshold (WSP-9 R-wsp9-3) ──────────────

    /// <summary>The default <c>MarginThreshold=</c>, in dB — [M] §IV's own rule of thumb.</summary>
    public const string MarginThresholdDefault = "-15";

    // ── brief TRN-8: the transient seed's words and defaults, shared by hb and osc ──
    public const string InitialGuessDc = "dc", InitialGuessTransient = "transient", InitialGuessFallback = "fallback";
    public const string SeedTolDefault = "1e-3", SeedPeriodsDefault = "auto", SeedFastBiasDefault = "yes", KickVDefault = "auto";

    /// <summary>Whether <paramref name="initialGuess"/> is the default DC start.</summary>
    public static bool IsDcStart(string? initialGuess)
        => string.IsNullOrWhiteSpace(initialGuess) || initialGuess.Trim().Equals(InitialGuessDc, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a <c>SeedFastBias=</c> word turns it off — every word the engine reads as off (no, false, 0, off), so a
    /// card opening a hand-written <c>off</c> does not save it back as yes.</summary>
    public static bool SeedFastBiasOff(string? word)
        => (word ?? "").Trim().ToLowerInvariant() is "no" or "false" or "0" or "off";

    // ── Which program solves it (brief VCK-3 R-vck3-1, docs/design/vacask-and-snp2le.md V-2) ──────────

    /// <summary>The values of the <c>Solver=</c> key: circuitRF's own engine, or an external program that runs a deck.</summary>
    public const string SolverNative = "native", SolverNgspice = "ngspice", SolverVacask = "vacask";

    /// <summary>The <c>Solver=</c> an analysis names, lower case and trimmed: <c>native</c> when the key is absent or the analysis type
    /// has none. <b>Only DC, S-parameters, AC and transient carry it for now</b> (the others arrive with VCK-5).</summary>
    public static string SolverOf(Analysis a)
    {
        string s = a switch
        {
            TransientAnalysis t => t.Solver,
            DcAnalysis d => d.Solver,
            SParameterAnalysis sp => sp.Solver,
            AcAnalysis ac => ac.Solver,
            HarmonicBalanceAnalysis hb => hb.Solver,
            OscillatorAnalysis osc => osc.Solver,
            _ => SolverNative,
        };
        s = s.Trim().ToLowerInvariant();
        return s.Length == 0 ? SolverNative : s;
    }

    // ── What stands for an S-parameter block on an external solver (brief VCK-7, V-6) ──────────

    /// <summary>The values of <c>SnpAs=</c>: the block's file itself, read by the solver (ngspice, in a DC, AC or S-parameter analysis: the default there),
    /// snp2le's model of the file (the default everywhere else), circuitRF's own rational fit, or neither.</summary>
    public const string SnpAsFile = "file", SnpAsSnp2le = "snp2le", SnpAsFit = "fit", SnpAsRefuse = "refuse";

    /// <summary>Whether <paramref name="solver"/> reads a Touchstone file itself in this kind of analysis: ngspice's <c>xfer</c> does, except in a
    /// transient, which it does not support.</summary>
    public static bool ReadsTouchstone(Analysis a, string solver) => solver == SolverNgspice && a is (DcAnalysis or AcAnalysis or SParameterAnalysis);

    /// <summary><c>SnpAs=</c>, verbatim; blank when the directive does not state it. Read through <see cref="SnpAsOf"/>. Only an analysis with an
    /// external solver reads it.</summary>
    public string SnpAs { get; set; } = "";

    /// <summary>The <c>SnpAs=</c> in force. Unstated it is <c>file</c> where the solver reads one (<see cref="ReadsTouchstone"/>), else <c>snp2le</c>, except on a transient with <c>SpiceFit=yes</c>, which already asks for
    /// circuitRF's fit of every frequency-defined element.</summary>
    public static string SnpAsOf(Analysis a) => SnpAsOf(a, SolverOf(a));

    /// <summary>The same, as a deck for <paramref name="solver"/> reads it, whatever <c>Solver=</c> the analysis names. <c>file</c> stated for a solver
    /// that cannot read one means nothing to it, so the default stands.</summary>
    public static string SnpAsOf(Analysis a, string solver)
    {
        string s = a.SnpAs.Trim().Trim('"').ToLowerInvariant();
        if (s.Length > 0 && (s != SnpAsFile || ReadsTouchstone(a, solver))) return s;
        return ReadsTouchstone(a, solver) ? SnpAsFile : a is TransientAnalysis t && ParseNdf(t.SpiceFit) ? SnpAsFit : SnpAsSnp2le;
    }

    private static string? SnpAsRefusal(Analysis a)
    {
        if (a.SnpAs.Trim().Length == 0) return null;
        if (SolverOf(a) == SolverNative)
            return $"'{a.Name}': SnpAs is read by an external solver only; the native solver reads the file itself. Remove it, or set Solver.";
        bool file = ReadsTouchstone(a, SolverOf(a));
        return a.SnpAs.Trim().Trim('"').ToLowerInvariant() is var s && (s is SnpAsSnp2le or SnpAsFit or SnpAsRefuse || s == SnpAsFile && file) ? null
            : $"'{a.Name}': SnpAs must be {(file ? "file, " : "")}snp2le, fit or refuse, not '{a.SnpAs.Trim()}'.";
    }

    /// <summary>The solvers an analysis type can use: DC, S-parameters, AC and transient take ngspice and VACASK, harmonic balance and the oscillator VACASK. Null for a type
    /// with no <c>Solver=</c> key.</summary>
    public static IReadOnlyList<string>? SolversFor(Analysis a) => a switch
    {
        DcAnalysis or SParameterAnalysis or AcAnalysis or TransientAnalysis => [SolverNative, SolverNgspice, SolverVacask],
        HarmonicBalanceAnalysis or OscillatorAnalysis => [SolverNative, SolverVacask],
        _ => null,
    };

    /// <summary>The refusal for a <c>Solver=</c> value the analysis type cannot use, or null when it can (brief VCK-3 R-vck3-1).</summary>
    public static string? SolverRefusal(Analysis a)
    {
        if (SolversFor(a) is not { } allowed) return null;
        string s = SolverOf(a);
        if (s == SolverNative && PeriodicKeysRefusal(a) is { } periodic) return periodic;
        if (allowed.Contains(s)) return PeriodicKeysRefusal(a) ?? SnpAsRefusal(a);
        string kind = a switch { TransientAnalysis => "transient", DcAnalysis => "DC", AcAnalysis => "AC",
                                 HarmonicBalanceAnalysis => "harmonic balance", OscillatorAnalysis => "oscillator", _ => "S-parameter" };
        return $"{kind} '{a.Name}': Solver must be {string.Join(", ", allowed.Take(allowed.Count - 1))} or {allowed[^1]}, not '{s}'" +
               (s is SolverNgspice ? " (ngspice runs DC, S-parameters, AC and transient only)." : ".");
    }

    // ── Harmonic balance and shooting on VACASK (brief VCK-5) ─────────────────────────────────────────────────

    /// <summary>The values of <c>Method=</c> on an HB analysis: harmonic balance (the default) or shooting, VACASK's time-domain
    /// periodic steady state.</summary>
    public const string MethodHb = "hb", MethodShooting = "shooting";

    /// <summary>The method an HB or oscillator analysis runs by when <c>Solver=vacask</c>: lower case, <see cref="MethodHb"/> when blank
    /// on an HB analysis, and always <see cref="MethodShooting"/> on an oscillator (its only method). Null for any other analysis.</summary>
    public static string? PeriodicMethodOf(Analysis a)
    {
        string m = a switch { HarmonicBalanceAnalysis hb => hb.Method, OscillatorAnalysis osc => osc.Method, _ => "" };
        m = m.Trim().Trim('"').ToLowerInvariant();
        return a switch
        {
            HarmonicBalanceAnalysis => m.Length == 0 ? MethodHb : m,
            OscillatorAnalysis => m.Length == 0 ? MethodShooting : m,
            _ => null,
        };
    }

    /// <summary>The refusal for <c>Method=</c> and <c>TStab=</c> on an analysis that cannot read them, or for a <c>Method=</c> this type has
    /// no such value of; null otherwise (brief VCK-5 R-vck5-1). The two keys are read by VACASK only: with <c>Solver=native</c> they are
    /// refused rather than ignored, because a bench that says shooting and runs harmonic balance has answered another question.</summary>
    public static string? PeriodicKeysRefusal(Analysis a)
    {
        if (a is not (HarmonicBalanceAnalysis or OscillatorAnalysis)) return null;
        string kind = a is HarmonicBalanceAnalysis ? "harmonic balance" : "oscillator";
        string method = a is HarmonicBalanceAnalysis hb ? hb.Method : ((OscillatorAnalysis)a).Method;
        string tstab = a is HarmonicBalanceAnalysis hb2 ? hb2.TStab : ((OscillatorAnalysis)a).TStab;
        if (SolverOf(a) == SolverNative)
        {
            if (method.Trim().Length > 0) return $"{kind} '{a.Name}': Method is read by VACASK only; with Solver=native it is refused. Remove it, or set Solver=vacask.";
            if (tstab.Trim().Length > 0) return $"{kind} '{a.Name}': TStab is read by VACASK only; with Solver=native it is refused. Remove it, or set Solver=vacask.";
            return null;
        }
        string m = method.Trim().Trim('"').ToLowerInvariant();
        bool ok = a is HarmonicBalanceAnalysis ? m is "" or MethodHb or MethodShooting : m is "" or MethodShooting;
        if (!ok)
            return a is HarmonicBalanceAnalysis
                ? $"{kind} '{a.Name}': Method must be hb or shooting, not '{method.Trim()}'."
                : $"{kind} '{a.Name}': Method must be shooting, VACASK's only method for a free-running circuit, not '{method.Trim()}'.";
        if (tstab.Trim().Length > 0 && PeriodicMethodOf(a) == MethodHb)
            return $"{kind} '{a.Name}': TStab is the stabilisation transient of Method=shooting; Method=hb has none.";
        return null;
    }

    /// <summary>The spelling that turns the margin diagnostic off.</summary>
    public const string MarginThresholdNone = "none";

    /// <summary>
    /// <c>MarginThreshold=</c> as the engine wants it: a threshold in dB, or <b>null</b> for
    /// <c>none</c> — the spelling that disables the report.
    ///
    /// <para>Deliberately a plain number rather than an expression: it is a fixed reporting
    /// threshold, not a swept quantity, and one that varied over a sweep would make the run's notes
    /// depend on which point produced them. Anything unreadable falls back to the default rather
    /// than failing the run, because a mistyped REPORTING threshold must never stop a simulation
    /// from producing its result.</para>
    /// </summary>
    // ── The NDF knob (brief-wsprobe-6 R-wsp6-2) ──────────────────────────────

    /// <summary>The default <c>NDF=</c> — off, so nothing about an existing analysis changes.</summary>
    public const string NdfDefault = "no";

    /// <summary>The default <c>Noise=</c> of an S-parameter analysis — off, so nothing about an existing analysis
    /// changes. Read as a flag through <see cref="ParseNdf"/>, the one yes/no spelling list.</summary>
    public const string NoiseDefault = "no";

    /// <summary>The default <c>NoiseContrib=</c> of an S-parameter analysis — off: each part's share of <c>Cs</c> is the
    /// cube that grows with parts × frequencies × ports², so it is written only when asked for.</summary>
    public const string NoiseContribDefault = "no";

    /// <summary>
    /// <c>NDF=</c> as a flag. <c>yes</c>/<c>true</c>/<c>on</c>/<c>1</c> turn the normalized
    /// determinant function on; anything else leaves it off, because a mistyped flag must not make a
    /// run do EXTRA work the user did not ask for — the failure direction that matters here is the
    /// one that produces an unexpected refusal on a design that was simulating happily.
    /// </summary>
    public static bool ParseNdf(string? expr)
    {
        string t = (expr ?? NdfDefault).Trim();
        return t.Equals("yes",  StringComparison.OrdinalIgnoreCase)
            || t.Equals("true", StringComparison.OrdinalIgnoreCase)
            || t.Equals("on",   StringComparison.OrdinalIgnoreCase)
            || t == "1";
    }

    public static double? ParseMarginThresholdDb(string? expr)
    {
        string t = (expr ?? MarginThresholdDefault).Trim();
        if (t.Length == 0) t = MarginThresholdDefault;
        if (t.Equals(MarginThresholdNone, StringComparison.OrdinalIgnoreCase) ||
            t.Equals("off",               StringComparison.OrdinalIgnoreCase))
            return null;
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double db)
            ? db
            : double.Parse(MarginThresholdDefault, CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// brief VCK-4 — <c>analysis AC1 type=ac Start=… Stop=… Points=… [Log=yes]</c>: the small-signal response of every labelled net and
/// every <c>IProbe</c> to the sources' <c>AcMag</c>/<c>AcPhase</c>, around the DC operating point. The frequency keys are the S-parameter
/// directive's own (one segment), so the two read a band the same way.
/// </summary>
public sealed class AcAnalysis : Analysis
{
    public AcAnalysis(string name, FrequencySpec freq) : base(name) => Freq = freq;

    /// <summary>The sweep, in the S-parameter directive's own terms.</summary>
    public FrequencySpec Freq { get; }

    /// <summary><c>Solver=</c>: <c>native</c> (the default), <c>ngspice</c> or <c>vacask</c>.</summary>
    public string Solver { get; init; } = SolverNative;

    /// <summary>The frequency points, in Hz: <see cref="Freq"/> resolved against the run's variables.</summary>
    public double[] Expand(IReadOnlyDictionary<string, Value>? globals = null, IReadOnlyCollection<string>? globalsWithUnit = null)
        => Freq.Expand(globals, globalsWithUnit);

    /// <summary>This analysis under <paramref name="name"/>, every key carried across (a duplicate, and an edit of the sweep).</summary>
    public AcAnalysis With(string name, FrequencySpec? freq = null, string? solver = null) => new(name, freq ?? Freq)
    {
        Enabled = Enabled, Model = Model, EmSetup = EmSetup, Solver = solver ?? Solver,
        SnpAs = (solver ?? Solver).Trim().Equals(SolverNative, StringComparison.OrdinalIgnoreCase) ? "" : SnpAs,
    };
}

public sealed class DcAnalysis(string name) : Analysis(name)
{
    /// <summary><c>Solver=</c>: <c>native</c> (the default) or <c>vacask</c> (brief VCK-3 R-vck3-1). Verbatim; read through
    /// <see cref="Analysis.SolverOf"/>.</summary>
    public string Solver { get; init; } = SolverNative;
}

/// <summary>
/// brief-sar-9 R-sar9-3 — the field of an EM block in this circuit: the block's per-port fields (kept beside its <c>.sNp</c> by a
/// 3D run with <c>Sar.PerPortFields</c>) recombined with the incident waves this circuit delivers to each of its ports when
/// circuit port <see cref="DriveExpr"/> is driven. Gives SAR, B1± and their scalars at one frequency, normalised to the drive's
/// accepted or available power, with no new EM run. Every value is the directive's text, resolved at run time.
/// </summary>
public sealed class FieldsAnalysis(string name) : Analysis(name)
{
    /// <summary>The EM Field Data block's instance path (<c>EM1</c>, or <c>X1.EM1</c> inside a cell).</summary>
    public string Block { get; init; } = "";

    /// <summary>The frequency the fields are taken at: one the 3D run kept (its Sar.FrequenciesGHz, or a frequency of its far field), or
    /// <see cref="EveryFrequency"/> for every frequency of the far field.</summary>
    public string FreqExpr { get; init; } = "";

    /// <summary>The unit of <see cref="FreqExpr"/>.</summary>
    public string FreqUnit { get; init; } = "Hz";

    /// <summary>The circuit port number that drives the circuit; every other circuit port is terminated in its Z0. Several,
    /// comma-separated (<c>1,2</c>), drive at once (brief-sar-10 R-sar10-4), each with its <see cref="WeightsExpr"/>.</summary>
    public string DriveExpr { get; init; } = "1";

    /// <summary>brief-sar-10 R-sar10-4 — each driven port's incident-wave amplitude, comma-separated in <see cref="DriveExpr"/>'s
    /// order: complex expressions over the globals (<c>W1,W2</c>, or <c>1,polar(1,-90)</c>), so a channel's magnitude and phase
    /// are tunables of a complex VAR (<c>tune mag(W2)</c>, <c>tune phase(W2)</c>). Empty: 1 for every one.</summary>
    public string WeightsExpr { get; init; } = "";

    /// <summary><c>accepted</c> (the default) or <c>available</c>: the power at the drive every result is per watt of.</summary>
    public string Norm { get; init; } = NormAccepted;

    /// <summary><c>yes</c> (the default): the averaged SAR too. <c>no</c>: local SAR and B1 only, the fast path.</summary>
    public string AverageExpr { get; init; } = "yes";

    /// <summary>brief-paa-6 R-paa6-1 — <c>waves=</c>: the harmonic-balance analysis of the same bench whose solution gives the block's waves, in place
    /// of the linear solve; empty for the linear solve. When it is stated the frequency is <see cref="HarmonicExpr"/> times that analysis's fundamental and
    /// <see cref="FreqExpr"/> is not needed.</summary>
    public string Waves { get; init; } = "";

    /// <summary>brief-paa-6 R-paa6-1 — <c>harmonic=</c>: which harmonic of <see cref="Waves"/>'s solution the waves are read at; 1 when blank.</summary>
    public string HarmonicExpr { get; init; } = "";

    /// <summary>brief-paa-6b — <c>dirs=</c>, with an envelope analysis in <see cref="Waves"/>: the directions the radiated envelope is formed in,
    /// <c>peak</c> (the time-averaged pattern's maximum; the default) or <c>theta,phi</c> pairs in degrees separated by semicolons.</summary>
    public string DirsExpr { get; init; } = "";

    /// <summary>brief-paa-11 R-paa11-1 — <c>cuts=</c>, on a Phased Antenna Array: the planes φc, in degrees and comma-separated, that the
    /// fine pattern cuts (<c>farfield.CutU</c> and its companions) are formed in. Blank for the lattice's two principal planes, 0 and 90.</summary>
    public string CutsExpr { get; init; } = "";

    /// <summary>Whether the waves come from a harmonic-balance solution rather than the linear solve.</summary>
    public bool FromHarmonicBalance => Waves.Trim().Length > 0;

    public const string NormAccepted = "accepted", NormAvailable = "available";

    /// <summary>brief-cosim-pattern-3 R-cp3-4 — <c>freq=all</c>: every frequency the run's far field holds. Not an expression, so every
    /// reader of <see cref="FreqExpr"/> asks <see cref="AtEveryFrequency"/> before evaluating it.</summary>
    public const string EveryFrequency = "all";

    /// <summary>Whether <see cref="FreqExpr"/> is <see cref="EveryFrequency"/>.</summary>
    public bool AtEveryFrequency => FreqExpr.Trim().Equals(EveryFrequency, StringComparison.OrdinalIgnoreCase);

    /// <summary>The frequency in words, for a summary line.</summary>
    public string FrequencyText => FromHarmonicBalance ? $"harmonic {(HarmonicExpr.Trim().Length == 0 ? "1" : HarmonicExpr.Trim())} of {Waves.Trim()}"
                                 : AtEveryFrequency ? "every frequency of its far field" : $"{FreqExpr} {FreqUnit}";

    /// <summary>Whether <see cref="Norm"/> asks for the available power; anything but <c>available</c> is accepted.</summary>
    public bool PerAvailable => Norm.Trim().Equals(NormAvailable, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the averaged SAR is asked for (<see cref="Analysis.ParseNdf"/>'s spellings of yes; empty is yes).</summary>
    public bool Average => AverageExpr.Trim().Length == 0 || ParseNdf(AverageExpr);
}

/// <summary>
/// brief-de-4 — Thru-Reflect-Line calibration: the two fixtures between an instrument and a part, solved from three SnP blocks on
/// this bench holding the measured standards, written as two Touchstone files a Deembed reads. It solves no circuit: the blocks
/// are named, not stamped, so they may sit between ports for an S-parameter run to plot the raw standards, or anywhere at all.
/// Fixture A's port 1 is the instrument side and port 2 the part's; fixture B's port 1 is the part's side and port 2 the
/// instrument's — the order a measurement chain reads left to right, so <c>Port — Deembed(A) — measured — Deembed(B) — Port</c>.
/// </summary>
public sealed class TrlAnalysis(string name) : Analysis(name)
{
    /// <summary>The SnP instance holding the measured Thru (its path inside a cell, <c>X1.THRU</c>, where it is nested).</summary>
    public string Thru { get; init; } = "";

    /// <summary>The SnP instance holding the measured Reflect: the same standard on both ports, port 1's in S11 and port 2's in S22.</summary>
    public string Reflect { get; init; } = "";

    /// <summary>The SnP instance holding the measured Line.</summary>
    public string Line { get; init; } = "";

    /// <summary><c>open</c> or <c>short</c>: which side of the Smith chart the Reflect is on. Its exact value is solved for.</summary>
    public string ReflectType { get; init; } = ReflectShort;

    /// <summary>Where fixture A is written, resolved exactly as an SnP's <c>File</c>; blank for <see cref="DefaultFixture"/>'s.</summary>
    public string FixtureA { get; init; } = "";

    /// <summary>Where fixture B is written, resolved exactly as an SnP's <c>File</c>; blank for <see cref="DefaultFixture"/>'s.</summary>
    public string FixtureB { get; init; } = "";

    public const string ReflectOpen = "open", ReflectShort = "short";

    /// <summary>Whether <see cref="ReflectType"/> says open; anything else is a short.</summary>
    public bool ReflectIsOpen => ReflectType.Trim().Equals(ReflectOpen, StringComparison.OrdinalIgnoreCase);

    /// <summary>A fixture's file when none is named: <c>&lt;analysis name&gt;_A.s2p</c> or <c>_B.s2p</c>, relative, so resolved as an
    /// SnP's File is. A function of the name, not a stored value, so a renamed copy left at the defaults writes its own files.</summary>
    public static string DefaultFixture(string analysisName, char side) => $"{analysisName}_{side}.s2p";

    /// <summary>The stored spelling of fixture A's path, the default when blank.</summary>
    public string FixtureAPath => string.IsNullOrWhiteSpace(FixtureA) ? DefaultFixture(Name, 'A') : FixtureA.Trim();

    /// <summary>The stored spelling of fixture B's path, the default when blank.</summary>
    public string FixtureBPath => string.IsNullOrWhiteSpace(FixtureB) ? DefaultFixture(Name, 'B') : FixtureB.Trim();
}

/// <summary>
/// Brief NZ-9 — the oscillator analysis, <c>type=osc</c>: harmonic balance with the fundamental frequency as an unknown.
/// An auxiliary generator at <see cref="Probe"/> (an <c>OscProbe</c>) is solved for the amplitude and frequency at which it
/// does no work, which is where the circuit sustains itself. Every value is the directive's text, resolved at run time.
/// </summary>
public sealed class OscillatorAnalysis(string name) : Analysis(name)
{
    /// <summary><c>Probe=</c>: the OscProbe's instance path (<c>X1</c>, or <c>CORE.X1</c> inside a cell). Blank when the
    /// circuit holds exactly one, which is then the one used.</summary>
    public string Probe        { get; init; } = "";
    /// <summary><c>Fguess=</c>: where the start-up search is centred.</summary>
    public string FguessExpr   { get; init; } = "1";
    /// <summary><c>Fstart=</c>: the start-up search's low end; blank for half of Fguess.</summary>
    public string FstartExpr   { get; init; } = "";
    /// <summary><c>Fstop=</c>: the start-up search's high end; blank for 1.5 × Fguess.</summary>
    public string FstopExpr    { get; init; } = "";
    /// <summary><c>Unit=</c>, applied to Fguess, Fstart and Fstop alike.</summary>
    public string Unit         { get; init; } = "GHz";
    /// <summary><c>MaxHarm=</c>, as HB's.</summary>
    public string MaxHarmonicExpr { get; init; } = "7";
    /// <summary><c>FFTOverSample=</c>, as HB's.</summary>
    public string FFTOverSampleExpr { get; init; } = "1";
    /// <summary><c>Tol=</c>, as HB's: the KCL tolerance of every harmonic-balance solve, in amperes.</summary>
    public string TolExpr      { get; init; } = "1e-6";
    /// <summary><c>Aguess=</c>: the generator amplitude to start from (volts for a shunt probe, amperes for a series one);
    /// blank to ramp up from a small one.</summary>
    public string AguessExpr   { get; init; } = "";

    /// <summary><c>Solver=</c>: <c>native</c> (the default) or <c>vacask</c> (brief VCK-5: its <c>pss</c> of a free-running circuit).</summary>
    public string Solver { get; init; } = SolverNative;
    /// <summary><c>Method=</c>: only <c>shooting</c> is possible, and only with VACASK; blank is it. Refused with <c>Solver=native</c>.</summary>
    public string Method { get; init; } = "";
    /// <summary><c>TStab=</c>, VACASK only: the stabilisation transient that lets the oscillation build up, s. Blank is a hundred periods of Fguess.</summary>
    public string TStab { get; init; } = "";

    // ── brief TRN-8: transient-assisted harmonic balance (docs/design/transient.md §10) ─────────

    /// <summary><c>InitialGuess=</c>: <c>dc</c> (the default: the DC point, the drive stepped up), <c>transient</c> (a native transient
    /// run's last period) or <c>fallback</c> (DC, then the transient seed when that fails). A word, read by the engine.</summary>
    public string InitialGuess    { get; init; } = InitialGuessDc;
    /// <summary><c>SeedTol=</c>: how closely consecutive periods of the seed must agree, relative.</summary>
    public string SeedTolExpr     { get; init; } = SeedTolDefault;
    /// <summary><c>SeedPeriods=</c>: <c>auto</c> (until settled, at most 200) or a number of periods.</summary>
    public string SeedPeriodsExpr { get; init; } = SeedPeriodsDefault;
    /// <summary><c>SeedFastBias=</c>: <c>yes</c> scales RF chokes and blocks in the seed run only.</summary>
    public string SeedFastBias    { get; init; } = SeedFastBiasDefault;
    /// <summary><c>KickV=</c> (osc): the kick at the OscProbe's node that starts the seed, volts; <c>auto</c> for 1 % of the largest DC
    /// supply.</summary>
    public string KickVExpr       { get; init; } = KickVDefault;

    // ── Brief NZ-10: phase noise ─────────────────────────────────────────────

    /// <summary><c>PhaseNoise=yes</c>: the oscillation's phase and amplitude noise over an offset sweep. Off by default, and a
    /// run without it is the one from before.</summary>
    public bool   PhaseNoise   { get; init; }
    /// <summary><c>PnStart=</c>: the lowest offset from the carrier, with an optional Hz/kHz/MHz/GHz (Hz when bare).</summary>
    public string PnStartExpr  { get; init; } = DefaultPnStart;
    /// <summary><c>PnStop=</c>: the highest offset from the carrier, as <see cref="PnStartExpr"/>.</summary>
    public string PnStopExpr   { get; init; } = DefaultPnStop;
    /// <summary><c>PnNpts=</c>: how many offsets.</summary>
    public string PnNptsExpr   { get; init; } = DefaultPnNpts;
    /// <summary><c>PnLog=</c>: offsets spaced evenly in log-frequency (the default) or linearly.</summary>
    public bool   PnLog        { get; init; } = true;
    /// <summary><c>PnPort=</c>: the Num of the Port or Term the noise is read at. Blank reads it across a shunt OscProbe,
    /// or at the circuit's one Port or Term when the OscProbe is in series.</summary>
    public string PnPortExpr   { get; init; } = "";

    public const string DefaultPnStart = "100 Hz", DefaultPnStop = "10 MHz", DefaultPnNpts = "61";
}

/// <summary>
/// S-parameter analysis. Carries one or more frequency-sweep segments; at engine time all
/// segments are unioned into a single sorted/deduped flat frequency array via <see cref="Expand"/>.
/// </summary>
public sealed class SParameterAnalysis : Analysis
{
    /// <summary>Ordered list of frequency-sweep segments. At least one segment is required.</summary>
    public IReadOnlyList<FrequencySpec> Sweeps { get; }

    // ── Single-segment convenience constructor (backward compat) ──────────────
    public SParameterAnalysis(string name, FrequencySpec freq) : base(name)
        => Sweeps = [freq];

    // ── Multi-segment constructor ─────────────────────────────────────────────
    public SParameterAnalysis(string name, IReadOnlyList<FrequencySpec> sweeps) : base(name)
    {
        if (sweeps.Count < 1)
            throw new ArgumentException("SParameterAnalysis requires at least one FrequencySpec.", nameof(sweeps));
        Sweeps = sweeps;
    }

    // ── Backward-compat: single-segment via the old Freq property ─────────────
    /// <summary>Returns the first segment. Use <see cref="Sweeps"/> when there may be multiple.</summary>
    public FrequencySpec Freq => Sweeps[0];

    /// <summary>
    /// <c>MarginThreshold=</c> from the directive, verbatim — the WSProbe stability margin in dB
    /// below which the run notes a probe as worth looking at, or <c>none</c> to disable the note
    /// (WSP-9 R-wsp9-3). Read through <see cref="Analysis.ParseMarginThresholdDb"/>.
    /// </summary>
    public string MarginThresholdExpr { get; init; } = MarginThresholdDefault;

    /// <summary>
    /// <c>NDF=</c> from the directive, verbatim — <c>yes</c> makes the engine emit the normalized
    /// determinant function over the sweep (brief-wsprobe-6). Read through
    /// <see cref="Analysis.ParseNdf"/>.
    /// </summary>
    public string NdfExpr { get; init; } = NdfDefault;

    /// <summary>
    /// <c>PassiveVars=</c> — globals the passive assembly re-elaborates at 0, the route by which a
    /// user-defined device (an SDD) declares which of its terms is the controlled source
    /// (R-wsp6-4). Verbatim; split by <c>NdfPassivation.ParseList</c>.
    /// </summary>
    public string PassiveVarsExpr { get; init; } = "";

    /// <summary>
    /// <c>PassiveParams=</c> — instance parameters (<c>X1.gmscale</c>) the passive assembly
    /// re-elaborates at 0, the only route into a compiled model. Verbatim; split by
    /// <c>NdfPassivation.ParseList</c>.
    /// </summary>
    public string PassiveParamsExpr { get; init; } = "";

    /// <summary>
    /// <c>Noise=</c> from the directive, verbatim — <c>yes</c> adds the small-signal noise cubes (<c>Cs</c>, and for a
    /// two-port <c>NF</c>, <c>Fn</c>, <c>NFmin</c>, <c>Fmin</c>, <c>Te</c>, <c>Tmin</c>, <c>Rn</c>, <c>Sopt</c>, <c>Zopt</c>). Read through <see cref="Noise"/>.
    /// </summary>
    public string NoiseExpr { get; init; } = NoiseDefault;

    /// <summary>Whether <see cref="NoiseExpr"/> turns the noise analysis on.</summary>
    public bool Noise => ParseNdf(NoiseExpr);

    /// <summary>
    /// <c>NoiseContrib=</c> from the directive, verbatim — <c>yes</c> adds <c>NCs</c> [freq, part, i, j], each noisy part's
    /// share of <c>Cs</c>, to a <c>Noise=yes</c> run. A two-port's <c>NFc</c> and <c>NFpct</c> come either way. Read through
    /// <see cref="NoiseContrib"/>.
    /// </summary>
    public string NoiseContribExpr { get; init; } = NoiseContribDefault;

    /// <summary><c>Solver=</c>: <c>native</c> (the default) or <c>vacask</c> (brief VCK-3 R-vck3-1).</summary>
    public string Solver { get; init; } = SolverNative;

    /// <summary>Whether <see cref="NoiseContribExpr"/> asks for each part's share of <c>Cs</c>.</summary>
    public bool NoiseContrib => ParseNdf(NoiseContribExpr);

    /// <summary>
    /// This analysis under <paramref name="name"/> over <paramref name="sweeps"/>, every directive key carried across —
    /// what a duplicate and an edit of the sweeps both need, so a key added here reaches both. <paramref name="noiseExpr"/>,
    /// when given, replaces <c>Noise=</c> (the analysis editor's Noise check box), and <paramref name="noiseContribExpr"/>
    /// <c>NoiseContrib=</c> (its per-part box).
    /// </summary>
    public SParameterAnalysis WithSweeps(string name, IReadOnlyList<FrequencySpec> sweeps, string? noiseExpr = null,
                                         string? noiseContribExpr = null, string? solver = null) => new(name, sweeps)
    {
        Enabled             = Enabled,
        Model               = Model,
        EmSetup             = EmSetup,
        SnpAs               = SnpAs,
        MarginThresholdExpr = MarginThresholdExpr,
        Solver              = solver ?? Solver,
        NdfExpr             = NdfExpr,
        PassiveVarsExpr     = PassiveVarsExpr,
        PassiveParamsExpr   = PassiveParamsExpr,
        NoiseExpr           = noiseExpr ?? NoiseExpr,
        NoiseContribExpr    = noiseContribExpr ?? NoiseContribExpr,
    };

    // ── Whole-analysis expand: union all segments into one sorted/deduped array ─
    /// <summary>
    /// Expands all <see cref="Sweeps"/> segments, unions their points, and returns a single
    /// sorted, deduplicated <c>double[]</c> — the flat frequency array the engine expects.
    /// </summary>
    public double[] Expand(IReadOnlyDictionary<string, Value>? globals = null,
                           IReadOnlyCollection<string>? globalsWithUnit = null)
    {
        var all = new SortedSet<double>();
        foreach (var seg in Sweeps)
            foreach (var f in seg.Expand(globals, globalsWithUnit))
                all.Add(f);
        return [.. all];
    }
}

/// <summary>
/// Circuit-envelope analysis directive (<c>type=env</c>). Every field is a raw expression/keyword string
/// resolved at engine time, like <see cref="HarmonicBalanceAnalysis"/>. The modulated stimulus comes
/// from the circuit's MOD_Source instances; the fundamental is the first source's centre frequency.
/// </summary>
public sealed class EnvelopeAnalysis(string name) : Analysis(name)
{
    /// <summary>Simulated time after the start point (s).</summary>
    public string StopExpr      { get; init; } = "100e-6";
    /// <summary>Envelope step (s) or <c>auto</c> (signal rate x the accuracy preset's oversampling).</summary>
    public string StepExpr      { get; init; } = "auto";
    /// <summary><c>draft</c> (1x), <c>standard</c> (4x, default), <c>fine</c> (8x) — oversampling of the signal rate, finer
    /// for a carrier off the envelope's centre.</summary>
    public string Accuracy      { get; init; } = "standard";
    public string MaxHarmExpr   { get; init; } = "5";
    /// <summary><c>auto</c> (default): the faster of the other two that holds the signal, one envelope in most cases;
    /// <c>single</c>: ONE envelope around the first source's Fc spans every carrier and their IM3; <c>lattice</c>:
    /// carriers farther apart than 3x their bandwidth each get their own fundamental.</summary>
    public string Envelope      { get; init; } = "auto";
    /// <summary>Mixing order kept when widely spaced carriers get their own fundamentals (|k1|+|k2| &lt;= order).</summary>
    public string MaxMixOrderExpr { get; init; } = "7";
    /// <summary>Retired (brief ENV-MEAS-3): a run records every labeled net's voltage and every IProbe's power. Kept only as
    /// an old file stated it, so the nodes it lists join the recorded voltages, with one note; no writer emits it.</summary>
    public string Probes        { get; init; } = "";
    /// <summary>Retired (brief ENV-MEAS-1): node powers are into 50 Ω. Kept only as an old file stated it, so a value other
    /// than 50 runs at 50 with a warning; no writer emits it.</summary>
    public string ZmeasExpr     { get; init; } = "50";
    /// <summary>Parallel-in-time segments: <c>auto</c> (one per core, or one when the circuit's memory is too long to warm up
    /// in parallel), or a count (1 = sequential).</summary>
    public string SegmentsExpr  { get; init; } = "auto";
    /// <summary>Warm-up before each segment (s) or <c>auto</c>: 5 us, or with <c>Segments</c> auto five of the circuit's slowest
    /// time constants when longer.</summary>
    public string WarmupExpr    { get; init; } = "auto";
    /// <summary>Signal-record time of t = 0 (s).</summary>
    public string StartExpr     { get; init; } = "0";
    /// <summary>Newton residual tolerance per step (A). The run uses at most 1e-4 of its RF excitation at the record's RMS
    /// drive (<c>EnvelopeEngine.RunTolerance</c>), so a small signal is not solved to a percent of itself.</summary>
    public string TolExpr       { get; init; } = "1e-6";
    /// <summary>Keep the probe envelopes as a time cube (<c>yes</c>) or measurements only (<c>no</c>).</summary>
    public string SaveWaveforms { get; init; } = "yes";

    // ── Noise (brief NZ-7) — every default leaves a run exactly as it was (overview D3) ─────────────

    /// <summary>The default <c>Seed=</c>.</summary>
    public const string SeedDefault = "1";

    /// <summary><c>Noise=</c>, verbatim — <c>yes</c> injects thermal noise from every part the S-parameter noise analysis
    /// makes noisy. Read through <see cref="Noise"/>.</summary>
    public string NoiseExpr { get; init; } = NoiseDefault;
    /// <summary><c>Seed=</c>: the seed of every random draw in the run, thermal noise and phase noise alike.</summary>
    public string SeedExpr { get; init; } = SeedDefault;
    /// <summary><c>SeedPerPoint=</c>: <c>yes</c> gives each point of a parametric sweep its own seed; by default every point
    /// draws the same noise, so a swept result's differences are the circuit's.</summary>
    public string SeedPerPointExpr { get; init; } = NoiseDefault;

    /// <summary>Whether <see cref="NoiseExpr"/> turns thermal noise on.</summary>
    public bool Noise => ParseNdf(NoiseExpr);
    /// <summary>Whether <see cref="SeedPerPointExpr"/> asks for a seed per sweep point.</summary>
    public bool SeedPerPoint => ParseNdf(SeedPerPointExpr);

    /// <summary><c>EvmSplit=</c> (brief NZ-8): <c>yes</c> runs the record a second time with every noise source and phase-noise
    /// mask off, so EVM splits into distortion and noise and the in-channel SNR is measured. Twice the run time.</summary>
    public string EvmSplitExpr { get; init; } = NoiseDefault;
    /// <summary>Whether <see cref="EvmSplitExpr"/> asks for the split.</summary>
    public bool EvmSplit => ParseNdf(EvmSplitExpr);

    // ── The far end (brief PCH-4) — every default leaves a run's EVM exactly as it was ───────────────

    public const string EqualizerDefault = "none", PilotsDefault = "6,4", TapsDefault = "11", TrainingDefault = "64";

    /// <summary><c>Equalizer=none|genie|pilot</c>: how every probe's carriers are equalized before EVM and decisions.</summary>
    public string EqualizerExpr { get; init; } = EqualizerDefault;
    /// <summary><c>Pilots=</c>: the pilot comb, "subcarriers,symbols", for <c>Equalizer=pilot</c> on OFDM.</summary>
    public string PilotsExpr { get; init; } = PilotsDefault;
    /// <summary><c>Taps=</c>: a single carrier's trained FIR, for <c>Equalizer=pilot</c>.</summary>
    public string TapsExpr { get; init; } = TapsDefault;
    /// <summary><c>Training=</c>: the symbols a single carrier's FIR is trained on.</summary>
    public string TrainingExpr { get; init; } = TrainingDefault;
}

/// <summary>
/// Transient analysis directive (<c>type=tran</c>, docs/design/transient.md §3). Every field is the directive's raw text,
/// resolved at run time like <see cref="EnvelopeAnalysis"/>'s; the defaults are the note's.
/// </summary>
public sealed class TransientAnalysis(string name) : Analysis(name)
{
    public const string MethodTrap = "trap", MethodGear2 = "gear2";
    public const string InitialOp = "op", InitialZero = "zero";
    public const string MaxStepsDefault = "10000000";
    public const string SpiceLinesDefault = "refuse", SpiceLineFreqDefault = "auto", SpiceFitDefault = "no";

    /// <summary>End time (s). Required.</summary>
    public string StopExpr { get; init; } = "";
    /// <summary>Output grid spacing (s); blank is <c>Stop/1000</c>. Also the largest step unless <see cref="MaxStepExpr"/> says otherwise.</summary>
    public string StepExpr { get; init; } = "";
    /// <summary>First reported time (s); the run still starts at 0.</summary>
    public string StartExpr { get; init; } = "0";
    /// <summary>Largest accepted step (s), or <c>auto</c>: the smaller of the step and 1/(20 f) for the highest source frequency.</summary>
    public string MaxStepExpr { get; init; } = "auto";
    /// <summary><c>trap</c> or <c>gear2</c>.</summary>
    public string Method { get; init; } = MethodTrap;
    public string RelTolExpr { get; init; } = "1e-3";
    /// <summary>Absolute voltage tolerance (V).</summary>
    public string VTolExpr { get; init; } = "1e-6";
    /// <summary>Absolute current tolerance (A).</summary>
    public string ITolExpr { get; init; } = "1e-12";
    /// <summary><c>op</c> (the DC operating point, <see cref="IcExpr"/> held during it) or <c>zero</c>.</summary>
    public string InitialState { get; init; } = InitialOp;
    /// <summary>Net voltages held through the operating-point solve and released at t = 0⁺: <c>out=0, bias=1.2</c>.</summary>
    public string IcExpr { get; init; } = "";
    /// <summary><c>native</c>, <c>ngspice</c> or <c>vacask</c>.</summary>
    public string Solver { get; init; } = SolverNative;
    /// <summary><c>yes</c> adds the accepted-step cubes beside the output grid.</summary>
    public string SaveSteps { get; init; } = NoiseDefault;
    /// <summary>The most steps a run may take; refused before the run when Stop/MaxStep exceeds it.</summary>
    public string MaxStepsExpr { get; init; } = MaxStepsDefault;
    /// <summary>ngspice only: one <c>.options</c> line, verbatim.</summary>
    public string SpiceOptions { get; init; } = "";
    /// <summary>ngspice only: <c>refuse</c> or <c>rlgc</c> (transient.md §9.2.3).</summary>
    public string SpiceLines { get; init; } = SpiceLinesDefault;
    /// <summary>ngspice only: the frequency <c>rlgc</c> lines are fitted at, or <c>auto</c>.</summary>
    public string SpiceLineFreq { get; init; } = SpiceLineFreqDefault;
    /// <summary>ngspice only: <c>yes</c> writes frequency-defined elements as subcircuits of circuitRF's fit.</summary>
    public string SpiceFit { get; init; } = SpiceFitDefault;

    // ── brief VCK-6: transient noise (VACASK only) ────────────────────────
    /// <summary>The default <c>NoiseSeed=</c>: 0, so a run repeats.</summary>
    public const string NoiseSeedDefault = "0";
    /// <summary><c>Noise=</c>, VACASK only: <c>yes</c> injects the devices' own noise sources in the time domain. Refused with the native and ngspice solvers.</summary>
    public string NoiseExpr { get; init; } = NoiseDefault;
    /// <summary><c>NoiseFMax=</c>, VACASK only: the highest frequency of the generated noise, Hz. Blank is the highest frequency the output grid
    /// resolves, 1/(2·Step).</summary>
    public string NoiseFMaxExpr { get; init; } = "";
    /// <summary><c>NoiseSeed=</c>, VACASK only: the random generator's seed; the same seed repeats the record.</summary>
    public string NoiseSeedExpr { get; init; } = NoiseSeedDefault;
    /// <summary>Whether <see cref="NoiseExpr"/> turns transient noise on.</summary>
    public bool Noise => ParseNdf(NoiseExpr);

    // ── brief MTR-2: the results of a modulated transient ─────────────────
    public const string StoreAuto = "auto", StoreBaseband = "baseband", StoreRf = "rf";
    public const string StoreHarmDefault = "3", MeasureFromDefault = "auto";
    /// <summary><c>Store=</c>: <c>auto</c> (baseband when the bench has a MOD_Source, RF otherwise), <c>baseband</c> (the
    /// envelopes about the MOD_Source's Fc, at the signal's rate, measured as the envelope analysis measures them) or <c>rf</c>
    /// (every output point of the waveform).</summary>
    public string Store { get; init; } = StoreAuto;
    /// <summary><c>StoreHarm=</c>: the harmonics of Fc baseband storage keeps, 0 to K.</summary>
    public string StoreHarmExpr { get; init; } = StoreHarmDefault;
    /// <summary><c>MeasureFrom=</c>: where baseband measurements start (s); <c>auto</c> after the largest MOD_Source Ramp.</summary>
    public string MeasureFromExpr { get; init; } = MeasureFromDefault;

    /// <summary>Whether <see cref="SaveSteps"/> asks for the accepted-step cubes.</summary>
    public bool SaveStepsOn => ParseNdf(SaveSteps);
}

/// <summary>
/// HB analysis directive (harmonic-balance.md §3.2).
/// Key=value fields store raw expression strings (resolved later via ResolvedGlobals).
///
/// Two spellings — one model (harmonic-balance.md §3.2):
///   Single-tone:  Tone=f0  MaxHarm=K
///   Multi-tone:   NumFreqs=N  Tone[1]=f1 … Tone[N]=fN  MaxMixOrder=M  MaxHarm=K
/// </summary>
public sealed class HarmonicBalanceAnalysis(string name) : Analysis(name)
{
    // Raw expression strings from the .cnl directive; resolved at engine time.

    // ── Single-tone spelling ───────────────────────────────────────────────────
    /// <summary>Single-tone fundamental raw expression (not baked to Hz). Ignored when NumFreqsExpr &gt; 1.</summary>
    public string ToneExpr          { get; init; } = "0";
    /// <summary>Unit for ToneExpr. Default "Hz" for back-compatibility (field unit × eval = Hz value).</summary>
    public string ToneUnit          { get; init; } = "Hz";

    // ── Multi-tone spelling ────────────────────────────────────────────────────
    /// <summary>Number of independent tones. "1" = single-tone (ToneExpr used). Default "1".</summary>
    public string NumFreqsExpr      { get; init; } = "1";
    /// <summary>
    /// Multi-tone frequencies: ToneExprs[i] is the raw expression for Tone[i+1] (0-based).
    /// Empty for single-tone (use ToneExpr instead).
    /// </summary>
    public string[] ToneExprs       { get; init; } = [];
    /// <summary>Units for ToneExprs (parallel). Missing/short entries default "Hz".</summary>
    public string[] ToneUnits       { get; init; } = [];
    /// <summary>Diamond mixing-order bound |k₁|+|k₂| ≤ MaxMixOrder (§6). Multi-tone only.</summary>
    public string MaxMixOrderExpr   { get; init; } = "5";

    // ── Common ─────────────────────────────────────────────────────────────────
    public string MaxHarmonicExpr   { get; init; } = "7";
    public string FFTOverSampleExpr { get; init; } = "1";
    public string TolExpr           { get; init; } = "1e-6";
    public string DriveSteppingExpr { get; init; } = "IfNecessary";
    public string GuardHarmonicExpr { get; init; } = "0";
    /// <summary>Newton step damping factor λ ∈ (0,1]. 1 = full Newton step (default). B2.</summary>
    public string LambdaExpr        { get; init; } = "1";
    /// <summary>Max Newton iterations per HB solve before continuation backoff. Default 100.</summary>
    public string MaxIterExpr       { get; init; } = "100";
    /// <summary>brief R-hbv-1 — <c>VRelTol=</c>: the relative tolerance of the Newton voltage-update test, which a solve must
    /// pass beside <see cref="TolExpr"/>. Blank takes the engine's default; 0 turns the test off.</summary>
    public string VRelTolExpr       { get; init; } = "";

    // ── The electrothermal loop (docs/user/src/reference/thermal.md#electrothermal-loop) ─────────
    // Every key blank by default: a directive without ThermalDevices runs, and round-trips, as it always did.

    /// <summary><c>ThermalDevices=</c>: the instance paths the loop heats, in the Rth matrix's order (<c>X1 X2</c>), or with a
    /// thermal-result <c>Rth</c> the <c>device=source</c> pairs. Blank: no loop.</summary>
    public string ThermalDevices     { get; init; } = "";
    /// <summary><c>Rth=</c>: the thermal-resistance matrix in °C/W, rows separated by <c>;</c>, or a thermal result's <c>.npy</c>.</summary>
    public string ThermalRthExpr     { get; init; } = "";
    /// <summary><c>ThermalTol=</c>, K. Blank: 0.1.</summary>
    public string ThermalTolExpr     { get; init; } = "";
    /// <summary><c>ThermalMaxIter=</c>. Blank: 20.</summary>
    public string ThermalMaxIterExpr { get; init; } = "";
    /// <summary><c>ThermalDamping=</c>, in (0, 1]. Blank: 1.</summary>
    public string ThermalDampingExpr { get; init; } = "";

    // ── brief TRN-8: transient-assisted harmonic balance (docs/design/transient.md §10) ─────────

    /// <summary><c>InitialGuess=</c>: <c>dc</c> (the default: the DC point, the drive stepped up), <c>transient</c> (a native transient
    /// run's last period) or <c>fallback</c> (DC, then the transient seed when that fails). A word, read by the engine.</summary>
    public string InitialGuess    { get; init; } = InitialGuessDc;
    /// <summary><c>SeedTol=</c>: how closely consecutive periods of the seed must agree, relative.</summary>
    public string SeedTolExpr     { get; init; } = SeedTolDefault;
    /// <summary><c>SeedPeriods=</c>: <c>auto</c> (until settled, at most 200) or a number of periods.</summary>
    public string SeedPeriodsExpr { get; init; } = SeedPeriodsDefault;
    /// <summary><c>SeedFastBias=</c>: <c>yes</c> scales RF chokes and blocks in the seed run only.</summary>
    public string SeedFastBias    { get; init; } = SeedFastBiasDefault;
    /// <summary>
    /// <c>MarginThreshold=</c>, as on a <c>sparam</c> directive — the WSProbe stability margin in dB
    /// below which the run notes a probe as worth looking at, or <c>none</c> to disable the note.
    /// It is read over the small-signal (<c>ssfreq</c>) sweep of a probed HB run, which is WSP-5's
    /// work; it is declared here so the key is spelled once and a document written today survives
    /// the round trip when that lands.
    /// </summary>
    public string MarginThresholdExpr { get; init; } = MarginThresholdDefault;

    /// <summary><c>Solver=</c>: <c>native</c> (the default) or <c>vacask</c> (brief VCK-5).</summary>
    public string Solver { get; init; } = SolverNative;
    /// <summary><c>Method=</c>, VACASK only: <c>hb</c> (its harmonic balance) or <c>shooting</c> (its periodic steady state, one period in
    /// time). Blank is hb. Refused with <c>Solver=native</c>. Read through <see cref="Analysis.PeriodicMethodOf"/>.</summary>
    public string Method { get; init; } = "";
    /// <summary><c>TStab=</c>, VACASK shooting only: the stabilisation transient's length, s. Blank is ten periods of the fundamental.
    /// Refused with <c>Solver=native</c>.</summary>
    public string TStab { get; init; } = "";

    // ── The small-signal (probe-tickle) sweep — WSP-5 R-wsp5-1 ────────────────
    //
    // Spelled like the S-parameter sweep and honouring its unit rules (cli.md §10A.3): SSStart /
    // SSStop with either SSStep or SSNpts, SSUnit applying to all three, SSLog for a log grid.
    // ABSENT means no small-signal solve at all and a run byte-identical to one from before WSP-5
    // (R-wsp5-9(a)) — which is why every field defaults to the empty string rather than to a
    // number: a default of "0.1" would silently give every existing HB document a sweep.

    /// <summary><c>SSStart=</c>. Empty ⇒ no small-signal sweep.</summary>
    public string SsStartExpr    { get; init; } = "";
    /// <summary><c>SSStop=</c>. Empty ⇒ no small-signal sweep.</summary>
    public string SsStopExpr     { get; init; } = "";
    /// <summary><c>SSStep=</c> — the step-size spelling. Mutually exclusive with SSNpts.</summary>
    public string SsStepExpr     { get; init; } = "";
    /// <summary><c>SSNpts=</c> — the point-count spelling. Mutually exclusive with SSStep.</summary>
    public string SsNptsExpr     { get; init; } = "";
    /// <summary><c>SSUnit=</c>, applied to SSStart/SSStop/SSStep alike (the AUT-8 lesson: one unit
    /// for the whole sweep, never a bare coefficient read as base SI).</summary>
    public string SsUnit         { get; init; } = "Hz";
    /// <summary><c>SSLog=</c> — <c>true</c>/<c>yes</c>/<c>1</c> for a logarithmic grid.</summary>
    public string SsLogExpr      { get; init; } = "";
    /// <summary><c>SSMaxHarm=</c> — the sideband order K_ss ≤ K. Empty ⇒ K.</summary>
    public string SsMaxHarmExpr  { get; init; } = "";

    /// <summary>True when the directive asked for a small-signal sweep at all.</summary>
    public bool HasSsSweep
        => SsStartExpr.Trim().Length > 0 && SsStopExpr.Trim().Length > 0;

    // ── Noise on the conversion matrix (brief NZ-5) ───────────────────────────
    //
    // Every key defaults to the spelling that leaves an HB run exactly as it was (overview D3): a run with Noise absent
    // writes nothing new. Noise=yes needs the small-signal sweep keys, whose frequencies are the OUTPUT frequencies.

    /// <summary>The default <c>NoiseIn=</c>: port 1.</summary>
    public const string NoiseInDefault = "1";
    /// <summary>The default <c>NoiseOut=</c>: port 2.</summary>
    public const string NoiseOutDefault = "2";
    /// <summary>The default <c>NoiseSideband=</c>: 0, the same frequency in and out (an amplifier).</summary>
    public const string NoiseSidebandDefault = "0";

    /// <summary><c>Noise=</c>, verbatim — <c>yes</c> adds the noise cubes over <c>ssfreq</c>. Read through <see cref="Noise"/>.</summary>
    public string NoiseExpr         { get; init; } = Analysis.NoiseDefault;
    /// <summary><c>NoiseIn=</c>: the port whose termination the noise figure is referred to.</summary>
    public string NoiseInExpr       { get; init; } = NoiseInDefault;
    /// <summary><c>NoiseOut=</c>: the port the output noise is read at.</summary>
    public string NoiseOutExpr      { get; init; } = NoiseOutDefault;
    /// <summary><c>NoiseSideband=</c>: the input sideband carrying the signal, <c>k</c> (one tone) or <c>k1,k2,…</c> (a lattice);
    /// the input frequency is <c>f_out + k·f0</c>.</summary>
    public string NoiseSidebandExpr { get; init; } = NoiseSidebandDefault;
    /// <summary><c>NoiseContrib=</c>: <c>yes</c> adds <c>NFc</c>/<c>NFpct</c> [ssfreq, part].</summary>
    public string NoiseContribExpr  { get; init; } = Analysis.NoiseContribDefault;

    /// <summary>Whether <see cref="NoiseExpr"/> turns HB noise on.</summary>
    public bool Noise        => ParseNdf(NoiseExpr);
    /// <summary>Whether <see cref="NoiseContribExpr"/> asks for each part's share.</summary>
    public bool NoiseContrib => ParseNdf(NoiseContribExpr);

    /// <summary><c>SParams=</c>, verbatim — <c>yes</c> adds <c>S</c> [ssfreq, i, j] and <c>Z0</c> [port], the ports' S-parameters
    /// under drive, over the small-signal sweep. The default <c>no</c> leaves the run as it was.</summary>
    public string SParamsExpr { get; init; } = Analysis.NoiseDefault;

    /// <summary>Whether <see cref="SParamsExpr"/> asks for S-parameters under drive.</summary>
    public bool SParams => ParseNdf(SParamsExpr);

    /// <summary>
    /// <see cref="NoiseSidebandExpr"/> as integers: one per tone, comma-separated (<c>-1</c>, <c>1,-1</c>), surrounding
    /// parentheses allowed. Null when it is not a list of integers.
    /// </summary>
    public static int[]? ParseSideband(string? expr)
    {
        string t = (expr ?? "").Trim().Trim('(', ')', '"').Trim();
        if (t.Length == 0) return [0];
        var parts = t.Split(',', StringSplitOptions.TrimEntries);
        var k = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
            if (!int.TryParse(parts[i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out k[i])) return null;
        return k;
    }

    /// <summary>
    /// The small-signal sweep as the ordinary <see cref="FrequencySpec"/> every other frequency
    /// sweep in circuitRF is — so <c>SSUnit</c> resolves through <see cref="FreqUnit.ResolveHz"/>
    /// with the same var-unit-wins rule, and <c>SSLog</c> reaches the same log grid. Null when the
    /// directive declared none.
    /// </summary>
    public FrequencySpec? SsSweep()
    {
        if (!HasSsSweep) return null;
        var kind = ParseBool(SsLogExpr) ? SweepKind.Log : SweepKind.Linear;
        string npts = SsNptsExpr.Trim();
        if (npts.Length > 0 &&
            int.TryParse(npts, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n >= 1)
            return new FrequencySpec(SsStartExpr, SsStopExpr, n, kind, SsUnit, SsUnit);
        string step = SsStepExpr.Trim();
        if (step.Length == 0) return new FrequencySpec(SsStartExpr, SsStopExpr, 1, kind, SsUnit, SsUnit);
        return new FrequencySpec(SsStartExpr, SsStopExpr, step, kind, SsUnit, SsUnit, SsUnit);
    }

    /// <summary><c>true</c>/<c>yes</c>/<c>on</c>/<c>1</c>, case-insensitively; anything else false.</summary>
    public static bool ParseBool(string? s)
    {
        string t = (s ?? "").Trim();
        return t.Equals("true", StringComparison.OrdinalIgnoreCase)
            || t.Equals("yes",  StringComparison.OrdinalIgnoreCase)
            || t.Equals("on",   StringComparison.OrdinalIgnoreCase)
            || t == "1";
    }

    // Sweep fields — deprecated. Use ParametricSweepAnalysis to sweep HB.
    // Retained as init-only for .cnl back-compat read; the engine ignores them.
    [Obsolete("Deprecated — wrap the HB analysis in a ParametricSweepAnalysis to sweep. " +
              "Retained for .cnl read compatibility; not used by the engine.")]
    public string? SweepVarName  { get; init; }
    [Obsolete("Deprecated — wrap the HB analysis in a ParametricSweepAnalysis to sweep. " +
              "Retained for .cnl read compatibility; not used by the engine.")]
    public string? SweepStartExpr{ get; init; }
    [Obsolete("Deprecated — wrap the HB analysis in a ParametricSweepAnalysis to sweep. " +
              "Retained for .cnl read compatibility; not used by the engine.")]
    public string? SweepStopExpr { get; init; }
    [Obsolete("Deprecated — wrap the HB analysis in a ParametricSweepAnalysis to sweep. " +
              "Retained for .cnl read compatibility; not used by the engine.")]
    public string? SweepStepExpr { get; init; }
}

/// <summary>
/// The noise keys a loadpull and a loadpull pursuit share (brief NZ-6). Every default leaves a run exactly as it was:
/// <c>Noise=no</c> writes nothing new. With <c>Noise=yes</c> the engine reads harmonic-balance noise (brief NZ-5) at every
/// converged rung of every grid point's drive ladder and adds <c>NF</c> [gridPoint, pinStep] beside Pout, Gt and PAE.
/// </summary>
public interface ILoadpullNoiseKeys
{
    /// <summary><c>Noise=</c>, verbatim.</summary>
    string NoiseExpr { get; }
    /// <summary><c>NoiseFreq=</c>: the output frequency the noise is read at. Empty reads 1 % above the tone.</summary>
    string NoiseFreqExpr { get; }
    /// <summary><c>NoiseFreqUnit=</c>: the unit of <see cref="NoiseFreqExpr"/>, var-unit-wins as the tone's.</summary>
    string NoiseFreqUnit { get; }
    /// <summary><c>NoiseIn=</c>: empty for the source tuner, else a tuner's instance name or a port number.</summary>
    string NoiseInExpr { get; }
    /// <summary><c>NoiseOut=</c>: empty for the load tuner, else a tuner's instance name or a port number.</summary>
    string NoiseOutExpr { get; }
    /// <summary><c>NoiseSideband=</c>: the input sideband k (the input frequency is <c>f_out + k·f0</c>); 0 for an amplifier.</summary>
    string NoiseSidebandExpr { get; }
    /// <summary>Whether <see cref="NoiseExpr"/> turns the noise on.</summary>
    bool Noise { get; }
}

/// <summary>
/// Loadpull analysis directive (loadpull.md §2.1).
/// Key=value fields store raw expression strings (resolved at engine time).
/// </summary>
public sealed class LoadpullAnalysis(string name) : Analysis(name), ILoadpullNoiseKeys
{
    // ── Required ───────────────────────────────────────────────────────────────
    public string ToneExpr        { get; init; } = "0";
    /// <summary>Unit for ToneExpr. Default "Hz" for back-compatibility (field unit × eval = Hz value).
    /// Resolved via the same var-unit-wins rule HB uses (FreqUnit.ResolveHz).</summary>
    public string ToneUnit        { get; init; } = "Hz";
    public string LoadTunerName   { get; init; } = "";   // instance name of the load Tuner
    public string SourceTunerName { get; init; } = "";   // instance name of the source Tuner
    public string GridPath        { get; init; } = "";   // path to .gam grid file, or a grid as LoadpullGridText writes it (required)
    public string PinStartExpr    { get; init; } = "-20";
    public string PinMaxExpr      { get; init; } = "10"; // safety cap — always required

    // ── Optional with defaults ─────────────────────────────────────────────────
    public string MaxHarmonicExpr   { get; init; } = "5";
    public string SweepExpr         { get; init; } = "Load";   // "Load" or "Source"
    public string TuneHarmExpr      { get; init; } = "1";
    public string CompressionExpr   { get; init; } = "3";
    public string GainTypeExpr      { get; init; } = "Gt";     // "Gt" or "Gp"
    public string PinStepExpr       { get; init; } = "1";
    public string TickleExpr        { get; init; } = "-50";    // dBm; "off" to disable
    public string MaxIterExpr       { get; init; } = "100";
    public string FFTOverSampleExpr { get; init; } = "1";
    public string TolExpr           { get; init; } = "1e-6";
    public string DriveSteppingExpr { get; init; } = "IfNecessary";
    public string GuardHarmonicExpr { get; init; } = "0";
    /// <summary>
    /// Round 11 — the drive-up continuity guard's margin, dB. A Pin rung whose Pout moves further than
    /// its own Pin step did, by more than this, is re-walked by bisection continuation instead of being
    /// taken in one leap (<c>DriveLadder</c>). <c>0</c> disables the guard. Default 3 dB.
    /// </summary>
    public string ContinuityMarginExpr { get; init; } = "3";
    /// <summary>LP-1 — how many loads are solved at once: 0 (the default) one per core, 1 the serial loop, n at most n.
    /// The result is the same bits at every value; only the time changes.</summary>
    public string WorkersExpr { get; init; } = "0";

    // ── Two-tone drive ─────────────────────────────────────────────────────────
    /// <summary><c>ToneSpacing=</c>: the spacing Δf of a two-tone run, whose tones are <c>Tone</c> ∓ Δf/2. Empty or 0 is the
    /// single-tone run. Resolved as <see cref="ToneExpr"/> is, var-unit-wins.</summary>
    public string ToneSpacingExpr { get; init; } = "";
    /// <summary><c>ToneSpacingUnit=</c>: the unit of <see cref="ToneSpacingExpr"/>.</summary>
    public string ToneSpacingUnit { get; init; } = "Hz";
    /// <summary><c>MaxMixOrder=</c>: the mixing order a two-tone run retains (|k1| + |k2| ≤ order), as on <c>hb</c>.</summary>
    public string MaxMixOrderExpr { get; init; } = "5";

    // ── Noise figure at each rung (brief NZ-6) — see ILoadpullNoiseKeys ────────
    public string NoiseExpr         { get; init; } = Analysis.NoiseDefault;
    public string NoiseFreqExpr     { get; init; } = "";
    public string NoiseFreqUnit     { get; init; } = "Hz";
    public string NoiseInExpr       { get; init; } = "";
    public string NoiseOutExpr      { get; init; } = "";
    public string NoiseSidebandExpr { get; init; } = HarmonicBalanceAnalysis.NoiseSidebandDefault;
    public bool   Noise => ParseNdf(NoiseExpr);

    // Optional: source directory for resolving relative Grid paths (set by reader).
    public string? SourceDirectory  { get; init; }
}

/// <summary>
/// Resolved directive for a loadpull_pursuit analysis (Phase 4b-2).
/// All loadpull keys except Grid, plus pursuit-specific keys.
/// loadpull_pursuit.md §3.
/// </summary>
public sealed class LoadpullPursuitAnalysis(string name) : Analysis(name), ILoadpullNoiseKeys
{
    // ── Shared with LoadpullAnalysis (no Grid) ────────────────────────────────
    public string ToneExpr          { get; init; } = "0";
    /// <summary>Unit for ToneExpr. Default "Hz" for back-compatibility. Resolved via the same
    /// var-unit-wins rule HB uses (FreqUnit.ResolveHz).</summary>
    public string ToneUnit          { get; init; } = "Hz";
    public string LoadTunerName     { get; init; } = "";
    public string SourceTunerName   { get; init; } = "";
    public string PinStartExpr      { get; init; } = "-20";
    public string PinMaxExpr        { get; init; } = "10";
    public string MaxHarmonicExpr   { get; init; } = "5";
    public string SweepExpr         { get; init; } = "Load";
    public string TuneHarmExpr      { get; init; } = "1";
    public string CompressionExpr   { get; init; } = "3";
    public string GainTypeExpr      { get; init; } = "Gt";
    public string PinStepExpr       { get; init; } = "1";
    public string TickleExpr        { get; init; } = "-50";
    public string MaxIterExpr       { get; init; } = "100";
    public string FFTOverSampleExpr { get; init; } = "1";
    public string TolExpr           { get; init; } = "1e-6";
    public string DriveSteppingExpr { get; init; } = "IfNecessary";
    public string GuardHarmonicExpr { get; init; } = "0";
    /// <summary>Round 11 — see <see cref="LoadpullAnalysis.ContinuityMarginExpr"/>; the pursuit's own
    /// inner drive-up is the same one, so it takes the same key.</summary>
    public string ContinuityMarginExpr { get; init; } = "3";
    /// <summary>LP-1 — see <see cref="LoadpullAnalysis.WorkersExpr"/>; read by the follow-on loadpull only, the search
    /// being one load at a time.</summary>
    public string WorkersExpr { get; init; } = "0";

    // ── Noise figure at each rung (brief NZ-6) — see ILoadpullNoiseKeys; read by the follow-on loadpull only ────────
    public string NoiseExpr         { get; init; } = Analysis.NoiseDefault;
    public string NoiseFreqExpr     { get; init; } = "";
    public string NoiseFreqUnit     { get; init; } = "Hz";
    public string NoiseInExpr       { get; init; } = "";
    public string NoiseOutExpr      { get; init; } = "";
    public string NoiseSidebandExpr { get; init; } = HarmonicBalanceAnalysis.NoiseSidebandDefault;
    public bool   Noise => ParseNdf(NoiseExpr);

    // ── Pursuit-specific keys ─────────────────────────────────────────────────
    public string EffTypeExpr                { get; init; } = "DE";            // "DE" or "PAE"
    public string ZsourceOBOExpr             { get; init; } = "5";             // dB backoff
    public string SearchMethodExpr           { get; init; } = "SteepestAscent"; // SearchMethod enum name
    /// <summary>The impedance the search starts at, Ω, real or complex.</summary>
    public string ZstartExpr                 { get; init; } = "50";
    public string? OutputGridPath            { get; init; }             // null = no file
    public string Vswr1Expr                  { get; init; } = "1.5";
    public string Vswr1ResolutionExpr        { get; init; } = "4";
    public string Vswr2Expr                  { get; init; } = "3";
    public string Vswr2ResolutionExpr        { get; init; } = "4";
    public string KeepNonconvergingExpr      { get; init; } = "false";
    public string NonconvergentVswrExpr      { get; init; } = "1.05";
    public string CreateLoadpullResultExpr   { get; init; } = "true";  // default on
    public string LoadpullResultZsourceExpr  { get; init; } = "MXE";   // MXE | MXP | None

    public string? SourceDirectory           { get; init; }
}

/// <summary>
/// Composable parametric sweep that wraps an inner analysis (or another parametric sweep).
/// Each nesting level prepends one named axis to every cube in the resulting DataSet.
/// </summary>
public sealed class ParametricSweepAnalysis : Analysis
{
    /// <summary>The global variable to override at each sweep point.</summary>
    public string    SweepVarName      { get; }
    /// <summary>Expanded sweep values (ordered, outer→inner). Always populated.</summary>
    public double[]  SweepValues       { get; }
    /// <summary>Name of the inner analysis (HarmonicBalanceAnalysis or another ParametricSweepAnalysis).</summary>
    public string    InnerAnalysisName { get; }
    /// <summary>
    /// Compact spec used to build <see cref="SweepValues"/>. Non-null only when the sweep was
    /// defined via Start/Stop/Step or Start/Stop/Npts (not an explicit values list). Preserved so
    /// the .cnl writer can re-emit the compact form on round-trip.
    /// </summary>
    public SweepSpec? Spec             { get; }

    /// <summary>Array constructor — used when values are specified as an explicit list.</summary>
    public ParametricSweepAnalysis(string name, string sweepVarName,
                                   double[] sweepValues, string innerAnalysisName)
        : base(name)
    {
        SweepVarName      = sweepVarName;
        SweepValues       = (double[])sweepValues.Clone();
        InnerAnalysisName = innerAnalysisName;
    }

    /// <summary>
    /// Spec constructor — used when the sweep is defined via Start/Stop/Step or Start/Stop/Npts.
    /// Expands <paramref name="spec"/> into <see cref="SweepValues"/> at construction time and
    /// retains the spec for round-trip .cnl emission.
    /// </summary>
    public ParametricSweepAnalysis(string name, string sweepVarName,
                                   SweepSpec spec, string innerAnalysisName)
        : base(name)
    {
        SweepVarName      = sweepVarName;
        Spec              = spec;
        // Apply unit multiplier so SweepValues are always in base units.
        // Start and Stop are always scaled; StepOrCount is scaled only in StepSize mode
        // (in PointCount mode the count is dimensionless and must not be scaled).
        double m = Units.Scale(spec.Unit) ?? 1.0;
        SweepValues       = SweepExpander.ExpandSweep(
                                spec.Start * m,
                                spec.Stop  * m,
                                spec.Mode == SweepAxisMode.StepSize ? spec.StepOrCount * m : spec.StepOrCount,
                                spec.Mode, spec.Kind);
        InnerAnalysisName = innerAnalysisName;
    }
}

// ── Supporting types ──────────────────────────────────────────────────────────

public enum SweepKind { Linear, Log }

/// <summary>Whether a <see cref="FrequencySpec"/> segment is defined by step size or point count.</summary>
public enum FreqSpecMode { StepSize, PointCount }

/// <summary>
/// Compact spec for a parametric sweep defined by Start/Stop/StepOrCount (not an explicit list).
/// Stored on <see cref="ParametricSweepAnalysis.Spec"/> so the .cnl writer can re-emit the
/// compact Start/Stop/Step or Start/Stop/Npts form on round-trip.
/// </summary>
public sealed class SweepSpec(double start, double stop, double stepOrCount,
                               SweepAxisMode mode, SweepKind kind = SweepKind.Linear,
                               string unit = "")
{
    public double        Start        { get; } = start;
    public double        Stop         { get; } = stop;
    /// <summary>Step size (StepSize mode) or point count (PointCount mode).</summary>
    public double        StepOrCount  { get; } = stepOrCount;
    /// <summary>StepSize or PointCount (never List — use explicit array for list sweeps).</summary>
    public SweepAxisMode Mode         { get; } = mode;
    public SweepKind     Kind         { get; } = kind;
    /// <summary>
    /// General unit for Start/Stop/Step coefficients (empty = base units, scale 1).
    /// Applied at materialization so <see cref="ParametricSweepAnalysis.SweepValues"/> are always in base units.
    /// </summary>
    public string        Unit         { get; } = unit;
}

/// <summary>
/// One frequency-sweep segment: Start/Stop expressed as raw expression strings (so
/// <c>stop = "2*f0"</c> works), plus either a step-size expression or a point count.
/// Call <see cref="Expand"/> to resolve expressions and produce the concrete double[] array.
/// </summary>
public sealed class FrequencySpec
{
    // ── Stored intent (what the user typed) ───────────────────────────────────
    public string       StartExpr  { get; }
    public string       StopExpr   { get; }
    /// <summary>Step-size raw expression. Non-empty in <see cref="FreqSpecMode.StepSize"/> mode only.</summary>
    public string       StepExpr   { get; }
    /// <summary>Number of points. Non-null in <see cref="FreqSpecMode.PointCount"/> mode only. ≥ 1.</summary>
    public int?         NumPoints  { get; }
    public FreqSpecMode Mode       { get; }
    public SweepKind    Kind       { get; }
    /// <summary>Unit for StartExpr. Default "Hz" for back-compatibility.</summary>
    public string       StartUnit  { get; }
    /// <summary>Unit for StopExpr. Default "Hz" for back-compatibility.</summary>
    public string       StopUnit   { get; }
    /// <summary>Unit for StepExpr. Default "Hz" for back-compatibility.</summary>
    public string       StepUnit   { get; }

    // ── StepSize constructor (expression strings) ─────────────────────────────
    public FrequencySpec(string startExpr, string stopExpr, string stepExpr,
                         SweepKind kind = SweepKind.Linear,
                         string startUnit = "Hz", string stopUnit = "Hz", string stepUnit = "Hz")
    {
        StartExpr = startExpr;
        StopExpr  = stopExpr;
        StepExpr  = stepExpr;
        Mode      = FreqSpecMode.StepSize;
        Kind      = kind;
        StartUnit = startUnit;
        StopUnit  = stopUnit;
        StepUnit  = stepUnit;
    }

    // ── PointCount constructor ────────────────────────────────────────────────
    public FrequencySpec(string startExpr, string stopExpr, int numPoints,
                         SweepKind kind = SweepKind.Linear,
                         string startUnit = "Hz", string stopUnit = "Hz")
    {
        if (numPoints < 1)
            throw new ArgumentOutOfRangeException(nameof(numPoints), "NumPoints must be ≥ 1");
        StartExpr = startExpr;
        StopExpr  = stopExpr;
        StepExpr  = "";
        NumPoints = numPoints;
        Mode      = FreqSpecMode.PointCount;
        Kind      = kind;
        StartUnit = startUnit;
        StopUnit  = stopUnit;
        StepUnit  = "Hz";
    }

    // ── Backward-compat (doubles → expression strings, StepSize) ─────────────
    public FrequencySpec(double start, double stop, double step,
                         SweepKind kind = SweepKind.Linear)
        : this(start.ToString("R", CultureInfo.InvariantCulture),
               stop.ToString("R", CultureInfo.InvariantCulture),
               step.ToString("R", CultureInfo.InvariantCulture),
               kind) { }   // units default "Hz": inputs are already in Hz

    // ── Expand: resolve expressions → concrete freq-point array ──────────────

    /// <summary>
    /// Resolves Start/Stop/Step expressions against <paramref name="globals"/> — applying
    /// each field's unit via <see cref="FreqUnit.ResolveHz"/> with the var-unit-wins rule —
    /// and returns the concrete double[] of frequency points this segment covers.
    /// </summary>
    public double[] Expand(IReadOnlyDictionary<string, Value>? globals = null,
                           IReadOnlyCollection<string>? globalsWithUnit = null)
    {
        double start = ResolveFreqHz(StartExpr, StartUnit, globals, globalsWithUnit);
        double stop  = ResolveFreqHz(StopExpr,  StopUnit,  globals, globalsWithUnit);

        if (Mode == FreqSpecMode.PointCount)
        {
            int n = NumPoints!.Value;
            return Kind == SweepKind.Log
                ? SweepSpacing.LogSpace(start, stop, n)
                : SweepSpacing.LinSpace(start, stop, n);
        }

        double step = ResolveFreqHz(StepExpr, StepUnit, globals, globalsWithUnit);
        return Kind == SweepKind.Log
            ? SweepSpacing.LogStepSpace(start, stop, step)
            : SweepSpacing.LinearStepSpace(start, stop, step);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    // Resolve a frequency expression to Hz using FreqUnit when globals are available.
    // Falls back to the legacy numeric path (× unit multiplier) when globals is null or throws.
    private static double ResolveFreqHz(string expr, string unit,
        IReadOnlyDictionary<string, Value>? globals, IReadOnlyCollection<string>? globalsWithUnit)
    {
        if (globals is not null)
        {
            try { return FreqUnit.ResolveHz(expr, unit, globals, globalsWithUnit); }
            catch { }
        }
        // Legacy / fallback: resolve numerically and apply the field unit multiplier.
        return ResolveExpr(expr, globals) * FreqUnit.Multiplier(unit);
    }

    private static double ResolveExpr(string expr, IReadOnlyDictionary<string, Value>? globals)
    {
        // Fast path: plain numeric literal (covers the common "1e9", "1000000000" cases)
        if (double.TryParse(expr,
                NumberStyles.Float | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out var d))
            return d;

        // Full expression path: bind Real globals into a scope and evaluate
        var scope = new Scope("freq");
        if (globals is not null)
            foreach (var (k, v) in globals)
                if (v.Kind == ValueKind.Real)
                    scope.Bind(k, v.AsReal().ToString("R", CultureInfo.InvariantCulture));

        return new Evaluator().Eval(expr, scope).AsReal();
    }
}

/// <summary>
/// The one implementation of a sweep's spacing — linear or log, by point count or by step — that a frequency segment
/// (<see cref="FrequencySpec.Expand"/>) and a 3D view's variable sweep both expand through, so the two never space a range
/// differently. A step sweep rises: it runs from start up to stop.
/// </summary>
public static class SweepSpacing
{
    // N points linearly spaced [start, stop]
    public static double[] LinSpace(double start, double stop, int n)
    {
        if (n == 1) return [start];
        var pts = new double[n];
        for (int i = 0; i < n; i++)
            pts[i] = start + (stop - start) * i / (n - 1);
        return pts;
    }

    // N points log-spaced [start, stop]
    public static double[] LogSpace(double start, double stop, int n)
    {
        if (n == 1) return [start];
        var pts = new double[n];
        double logRatio = Math.Log10(stop / start);
        for (int i = 0; i < n; i++)
            pts[i] = start * Math.Pow(10, logRatio * i / (n - 1));
        return pts;
    }

    // Linear additive step sweep
    public static double[] LinearStepSpace(double start, double stop, double step)
    {
        if (step <= 0) step = (stop - start) / 100.0;
        var list = new List<double>();
        for (double f = start; f <= stop + step * 1e-9; f += step)
            list.Add(f);
        return [.. list];
    }

    // Log sweep: step = multiplicative ratio per step (> 1). If ≤ 1, falls back to 100 log-pts.
    public static double[] LogStepSpace(double start, double stop, double step)
    {
        if (step <= 1.0) return LogSpace(start, stop, 100);
        var list = new List<double>();
        for (double f = start; f <= stop * (1.0 + 1e-9); f *= step)
            list.Add(f);
        return [.. list];
    }
}

// ── Measurement (declared on TestBench) ──────────────────────────────────────

/// <summary>
/// A performance expression evaluated against result cubes after simulation.
/// The grammar for measurement expressions is Phase 2+; stored as a raw string here.
/// </summary>
public sealed class Measurement(string name, string expression, string? unit = null)
{
    public string  Name       { get; } = name;
    public string  Expression { get; } = expression;
    public string? Unit       { get; } = unit;
}
