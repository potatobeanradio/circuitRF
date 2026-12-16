// brief-em3d-21 R-em3d21-1 — progress from Palace's and Gmsh's own log lines.
//
// Three pieces, kept apart so each can be tested alone:
//
//   PalaceLogProgress   one line in, zero or one event out. No process, no file, no clock — the gate
//                       feeds it F0's committed logs (testdata/em3d/f0/*/palace*/palace.log, Palace
//                       0.18.1) with nothing installed. Every pattern is anchored on that wording.
//   PalaceStageTracker  events -> RunControl: the stage a user reads, and the stage fraction where
//                       Palace stated a total. Also the run's summary fields, from the same events.
//   GmshLogProgress     Gmsh's own "Meshing 3D" / "Done meshing 3D" lines and its final count.
//
// THE RULE: every figure shown is one Palace printed, and a fraction is shown only where Palace
// stated the total. Refinement passes are numbered as Palace runs them (a setup allowing N passes
// makes up to N + 1 solves; the log's "AMR iteration k" line comes AFTER solve k). The sampling phase
// has no total, so it shows the greedy error converging on its tolerance on a log scale — labelled as
// convergence, never as a percentage done, and worded as the model change it measures (R-dfr31-5-5). The online phase ("It k/N") has a total and shows it.
//
// UNKNOWN WORDING DEGRADES, IT NEVER LIES (R-em3d21-1d). A log with no mesh summary in its first
// MeshSummaryWindow lines, a line that opens like a known one but does not parse, or a phase that ends
// without one of the lines it always prints, turns the parser off for the rest of the run: the
// tracker falls back to an indeterminate stage counting lines, and the run's notes say the log format
// was not recognised. That is the path a new Palace version takes before it is validated.
//
// Designer round 36 — an eigenmode run prints no greedy iteration and no frequency, so it sat on one label until it ended. Its
// own lines give the search's linear solves, the modes found and each mode as it is refined, and a mode's frequency and Q from
// the eigenvalue and the shift Palace printed. A pace on a long adaptive sweep (a minute or more a solve) is circuitRF's clock,
// not Palace's figure, and is worded as a pace.

using System.Globalization;
using System.Text.RegularExpressions;
using CircuitRF.Engine;

namespace CircuitRF.Design.Em3d;

/// <summary>One thing Palace's log said.</summary>
public abstract record PalaceLogEvent;

/// <summary>The mesh summary's <c>elements</c> row: the total tetrahedra over every rank.</summary>
public sealed record PalaceMeshElements(long Elements) : PalaceLogEvent;

/// <summary>The Nédélec unknown count, <c>ND (p = n): N</c>.</summary>
public sealed record PalaceUnknowns(int Order, long Count) : PalaceLogEvent;

/// <summary><c>Adaptive mesh refinement (AMR) iteration k:</c> — printed after solve k, before solve k + 1.</summary>
public sealed record PalaceRefinementIteration(int Iteration) : PalaceLogEvent;

/// <summary>
/// <c>Adding excitation index k (i/n):</c> (sampling) or <c>Sweeping excitation index k (i/n):</c>
/// (frequencies): the i-th of n port excitations begins. Palace prints these only when there is more
/// than one excitation — and circuitRF excites every port, so any multi-port run has them. 0.20 leaves <c>(i/n)</c> out of the
/// online phase's, whose order and number are the sampling phase's.
/// </summary>
public sealed record PalaceExcitation(int Index, int Ordinal, int Count, bool Sampling) : PalaceLogEvent;

/// <summary><c>Greedy iteration k (n = m): … error = e</c> — one adaptive-sampling step.</summary>
public sealed record PalaceGreedyIteration(int Iteration, int Dimension, double FrequencyGHz, double Error) : PalaceLogEvent;

/// <summary><c>Adaptive sampling converged with n frequency samples</c> (or <c>reached maximum</c>).</summary>
public sealed record PalaceSamplingDone(int Samples, bool Converged) : PalaceLogEvent;

/// <summary><c>It k/N: ω/2π = f GHz</c> — one frequency of the online phase, or of a sweep with no sampling.</summary>
public sealed record PalaceFrequency(int Index, int Count, double FrequencyGHz) : PalaceLogEvent;

/// <summary>The closing <c>Completed k iterations of adaptive mesh refinement (AMR)</c> block.</summary>
public sealed record PalaceRefinementDone(int Iterations, double Indicator, long Unknowns, int MaxIterations,
                                          double Tolerance) : PalaceLogEvent;

/// <summary>An <c>Elapsed Time Report</c> table's <c>Total</c> row: the slowest rank's seconds.</summary>
public sealed record PalaceElapsed(double Seconds) : PalaceLogEvent;

/// <summary>A <c>Peak Memory</c> table's <c>Total</c> row: its <c>Total HWM</c> column, in bytes.</summary>
public sealed record PalacePeakMemory(double Bytes) : PalaceLogEvent;

/// <summary>brief-em3d-22 — a static solve's opening: how many terminals (sources) it solves one by one.</summary>
public sealed record PalaceStaticStart(int Count) : PalaceLogEvent;

/// <summary>brief-em3d-22 — static solve <paramref name="Ordinal"/> of <paramref name="Count"/> starting,
/// for terminal (or source) <paramref name="Index"/>.</summary>
public sealed record PalaceTerminalSolve(int Ordinal, int Count, int Index) : PalaceLogEvent;

/// <summary>brief-em3d-22 — Palace's linear solver stopped without reaching its tolerance.</summary>
public sealed record PalaceLinearNotConverged(double RelativeResidual) : PalaceLogEvent;

/// <summary>Designer round 36 — <c>Configuring SLEPc eigenvalue solver:</c>: an eigenmode search begins.</summary>
public sealed record PalaceEigenStart : PalaceLogEvent;

/// <summary><c>Shift-and-invert σ = f GHz (s)</c>: the target in GHz and in Palace's scaled units, which give a mode's frequency.</summary>
public sealed record PalaceEigenShift(double GHz, double Scaled) : PalaceLogEvent;

/// <summary><c>GMRES solver converged in n iterations</c> during an eigenmode search: one linear solve finished.</summary>
public sealed record PalaceLinearSolveDone : PalaceLogEvent;

/// <summary><c>k (restart r) KSP residual norm e</c> during an eigenmode search: the solve in progress, at iteration k.</summary>
public sealed record PalaceLinearIteration(int Iteration) : PalaceLogEvent;

/// <summary><c>Found n converged eigenvalues (first = …)</c>: the search's result, before any refinement.</summary>
public sealed record PalaceEigenFound(int Count) : PalaceLogEvent;

/// <summary><c>Eigenvalue k, Quasi-Newton converged in n iterations (a+bi)</c>: mode k (from 0) refined, with its eigenvalue.</summary>
public sealed record PalaceEigenRefined(int Index, double Real, double Imaginary) : PalaceLogEvent;

/// <summary>The log stopped matching: from here on the parser emits nothing.</summary>
public sealed record PalaceLogUnrecognised(long Line, string Reason) : PalaceLogEvent;

/// <summary>
/// R-em3d21-1a — one line of Palace's log in, zero or one event out. Stateful only across the
/// lines of a multi-line block (the tables, the closing refinement block) and for the checks that
/// turn it off; it holds no process, file or clock.
/// </summary>
public sealed class PalaceLogProgress
{
    /// <summary>How many lines may pass before the first mesh summary. F0's logs print it by line 34,
    /// after the banner, the device lines and the partitioning note.</summary>
    public const int MeshSummaryWindow = 400;

    private const string Num = @"[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?";

    private static readonly Regex Elements   = new(@"^\s*elements\s+(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex Nd         = new(@"\bND \(p = (\d+)\): (\d+)", RegexOptions.CultureInvariant);
    private static readonly Regex H1         = new(@"\bH1 \(p = (\d+)\): (\d+)", RegexOptions.CultureInvariant);
    // brief-em3d-22 — the static solvers' lines (electrostaticsolver.cpp / magnetostaticsolver.cpp, 0.18.1).
    private static readonly Regex StaticRun  = new(@"^Computing (electro|magneto)static fields for (\d+) (terminal|source) ", RegexOptions.CultureInvariant);
    private static readonly Regex StaticIt   = new(@"^It (\d+)/(\d+): (?:Current |FluxLoop )?Index = (\d+) \(elapsed", RegexOptions.CultureInvariant);
    private static readonly Regex NoConverge = new($@"^Linear solver did not converge, norm\(Ax-b\)/norm\(b\) = ({Num})", RegexOptions.CultureInvariant);
    private static readonly Regex Amr        = new(@"^Adaptive mesh refinement \(AMR\) iteration (\d+):\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex Greedy     = new($@"^Greedy iteration (\d+) \(n = (\d+)\): \S+ = ({Num}) GHz \({Num}\), error = ({Num}|inf|nan)\b", RegexOptions.CultureInvariant);
    private static readonly Regex Sampling   = new(@"^Adaptive sampling (converged with|reached maximum) (\d+) frequency samples:\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex Excitation = new(@"^(Adding|Sweeping) excitation index (\d+)(?: \((\d+)/(\d+)\))?:\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex Online     = new($@"^It (\d+)/(\d+)(?:, excitation \d+)?: \S+ = ({Num}) GHz\b", RegexOptions.CultureInvariant);
    private static readonly Regex Completed  = new(@"^Completed (\d+) iterations? of adaptive mesh refinement \(AMR\):\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex Indicator  = new($@"^\s*Indicator norm = ({Num}), global unknowns = (\d+)", RegexOptions.CultureInvariant);
    private static readonly Regex MaxIts     = new($@"^\s*Max\. iterations = (\d+), tol\. = ({Num})", RegexOptions.CultureInvariant);
    private static readonly Regex TimeTotal  = new($@"^Total\s+({Num})\s+({Num})\s+({Num})\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex MemTotal   = new($@"^Total\s+({Num})([KMGT]?)\s+({Num})([KMGT]?)\s+({Num})([KMGT]?)\s*$", RegexOptions.CultureInvariant);

    private static readonly Regex EigenShift = new($@"^\s*Shift-and-invert σ = ({Num}) GHz \(({Num})\)", RegexOptions.CultureInvariant);
    private static readonly Regex EigenFound = new(@"^\s*Found (\d+) converged eigenvalues?\b", RegexOptions.CultureInvariant);
    private static readonly Regex EigenRefined = new($@"^Eigenvalue (\d+), Quasi-Newton converged in \d+ iterations? \(({Num})([-+](?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?)i\)", RegexOptions.CultureInvariant);
    private static readonly Regex LinearDone = new(@"^\w+ solver converged in \d+ iterations?\b", RegexOptions.CultureInvariant);
    private static readonly Regex KspLine = new(@"^\s*(\d+) \(restart \d+\) KSP residual norm\b", RegexOptions.CultureInvariant);

    private enum Block { None, TimeTable, MemoryTable, CompletedIndicator, CompletedMaxIts }

    private long _line;
    private bool _off, _sawMesh, _eigen;
    private Block _block;
    private int _blockLines;
    private int _completedIts;
    private double _completedIndicator;
    private long _completedUnknowns;
    // A phase header seen, and whether the lines it always prints have come.
    private bool _inOffline, _offlineSpoke, _inOnline, _onlineSpoke;
    private int _excitation, _excitations;     // the last one begun, and how many Palace said there are

    /// <summary>True once the log stopped matching (R-em3d21-1d).</summary>
    public bool Unrecognised => _off;

    /// <summary>Lines read so far.</summary>
    public long Lines => _line;

    /// <summary>
    /// brief-em3d-22 — which finite-element space's size is the run's unknown count: ND (Nédélec, the
    /// electric field — driven and magnetostatic) or H1 (the potential — electrostatic). Palace prints
    /// all of them on one line.
    /// </summary>
    public bool CountsH1 { get; init; }

    public PalaceLogEvent? Feed(string? raw)
    {
        if (raw is null) return null;
        _line++;
        if (_off) return null;
        string line = raw.TrimEnd('\r');

        if (!_sawMesh && _line > MeshSummaryWindow)
            return Off($"no mesh summary (an 'elements' row) in the first {MeshSummaryWindow} lines");

        switch (_block)
        {
            case Block.TimeTable or Block.MemoryTable:
                if (++_blockLines > 60) return Off("a timing or memory table had no 'Total' row");
                if (!line.StartsWith("Total", StringComparison.Ordinal)) return null;
                var kind = _block;
                _block = Block.None;
                if (kind == Block.TimeTable)
                {
                    var t = TimeTotal.Match(line);
                    return t.Success ? new PalaceElapsed(D(t.Groups[2].Value)) : Off($"unreadable 'Total' row: “{line.Trim()}”");
                }
                var m = MemTotal.Match(line);
                return m.Success ? new PalacePeakMemory(Bytes(m.Groups[5].Value, m.Groups[6].Value))
                                 : Off($"unreadable 'Total' row: “{line.Trim()}”");
            case Block.CompletedIndicator:
            {
                var i = Indicator.Match(line);
                if (!i.Success) return Off($"the refinement summary's indicator line is unreadable: “{line.Trim()}”");
                (_completedIndicator, _completedUnknowns, _block) = (D(i.Groups[1].Value), long.Parse(i.Groups[2].Value, CultureInfo.InvariantCulture), Block.CompletedMaxIts);
                return null;
            }
            case Block.CompletedMaxIts:
            {
                var i = MaxIts.Match(line);
                _block = Block.None;
                return i.Success
                    ? new PalaceRefinementDone(_completedIts, _completedIndicator, _completedUnknowns,
                                               int.Parse(i.Groups[1].Value, CultureInfo.InvariantCulture), D(i.Groups[2].Value))
                    : Off($"the refinement summary's limits line is unreadable: “{line.Trim()}”");
            }
        }

        string t0 = line.TrimStart();

        if (t0.StartsWith("elements", StringComparison.Ordinal))
        {
            var e = Elements.Match(line);
            if (!e.Success) return Off($"unreadable mesh summary row: “{t0}”");
            _sawMesh = true;
            return new PalaceMeshElements(long.Parse(e.Groups[4].Value, CultureInfo.InvariantCulture));
        }
        if (line.Contains(CountsH1 ? "H1 (p" : "ND (p", StringComparison.Ordinal))
        {
            var n = (CountsH1 ? H1 : Nd).Match(line);
            return n.Success
                ? new PalaceUnknowns(int.Parse(n.Groups[1].Value, CultureInfo.InvariantCulture), long.Parse(n.Groups[2].Value, CultureInfo.InvariantCulture))
                : Off($"unreadable unknown count: “{t0}”");
        }
        if (line.StartsWith("Beginning PROM construction offline phase", StringComparison.Ordinal))
        {
            (_inOffline, _offlineSpoke) = (true, false);
            return null;
        }
        if (line.StartsWith("Beginning fast frequency sweep online phase", StringComparison.Ordinal))
        {
            if (_inOffline && !_offlineSpoke) return Off("the sampling phase ended without a greedy iteration or its summary");
            (_inOffline, _inOnline, _onlineSpoke) = (false, true, false);
            _excitation = 0;
            return null;
        }
        if (line.StartsWith("Adding excitation", StringComparison.Ordinal) ||
            line.StartsWith("Sweeping excitation", StringComparison.Ordinal))
        {
            var x = Excitation.Match(line);
            return x.Success
                ? Excited(x)
                : Off($"unreadable excitation line: “{line}”");
        }
        if (line.StartsWith("Greedy iteration", StringComparison.Ordinal))
        {
            var g = Greedy.Match(line);
            if (!g.Success) return Off($"unreadable greedy iteration: “{line}”");
            _offlineSpoke = true;
            return new PalaceGreedyIteration(I(g.Groups[1].Value), I(g.Groups[2].Value), D(g.Groups[3].Value), D(g.Groups[4].Value));
        }
        if (line.StartsWith("Adaptive sampling", StringComparison.Ordinal))
        {
            var s = Sampling.Match(line);
            if (!s.Success) return Off($"unreadable sampling summary: “{line}”");
            _offlineSpoke = true;
            return new PalaceSamplingDone(I(s.Groups[2].Value), s.Groups[1].Value == "converged with");
        }
        if (line.StartsWith("Computing ", StringComparison.Ordinal) && line.Contains("static fields", StringComparison.Ordinal))
        {
            var c = StaticRun.Match(line);
            return c.Success ? new PalaceStaticStart(I(c.Groups[2].Value)) : Off($"unreadable static solve line: “{line}”");
        }
        if (line.StartsWith("Linear solver did not converge", StringComparison.Ordinal))
        {
            var c = NoConverge.Match(line);
            return c.Success ? new PalaceLinearNotConverged(D(c.Groups[1].Value)) : null;
        }
        if (line.StartsWith("It ", StringComparison.Ordinal) && line.Contains("Index = ", StringComparison.Ordinal))
        {
            var t = StaticIt.Match(line);
            return t.Success
                ? new PalaceTerminalSolve(I(t.Groups[1].Value), I(t.Groups[2].Value), I(t.Groups[3].Value))
                : Off($"unreadable static solve line: “{line}”");
        }
        if (line.StartsWith("It ", StringComparison.Ordinal) && line.Length > 3 && char.IsAsciiDigit(line[3]))
        {
            var o = Online.Match(line);
            if (!o.Success) return Off($"unreadable frequency line: “{line}”");
            _onlineSpoke = true;
            return new PalaceFrequency(I(o.Groups[1].Value), I(o.Groups[2].Value), D(o.Groups[3].Value));
        }
        if (line.StartsWith("Adaptive mesh refinement", StringComparison.Ordinal))
        {
            if (EndOfSolve() is { } off) return off;
            var a = Amr.Match(line);
            return a.Success ? new PalaceRefinementIteration(I(a.Groups[1].Value)) : Off($"unreadable refinement line: “{line}”");
        }
        if (line.StartsWith("Completed", StringComparison.Ordinal) && line.Contains("adaptive mesh refinement", StringComparison.Ordinal))
        {
            if (EndOfSolve() is { } off) return off;
            var c = Completed.Match(line);
            if (!c.Success) return Off($"unreadable refinement summary: “{line}”");
            (_completedIts, _block) = (I(c.Groups[1].Value), Block.CompletedIndicator);
            return null;
        }
        if (line.StartsWith("Elapsed Time Report", StringComparison.Ordinal))
        {
            if (EndOfSolve() is { } off) return off;
            (_block, _blockLines) = (Block.TimeTable, 0);
            return null;
        }
        if (line.StartsWith("Peak Memory", StringComparison.Ordinal))
        {
            (_block, _blockLines) = (Block.MemoryTable, 0);
            return null;
        }
        return Eigen(line);
    }

    /// <summary>An eigenmode run's lines. Nothing here turns the parser off: they add to a run that works without them.</summary>
    private PalaceLogEvent? Eigen(string line)
    {
        if (line.StartsWith("Configuring SLEPc eigenvalue solver", StringComparison.Ordinal))
        {
            _eigen = true;
            return new PalaceEigenStart();
        }
        if (!_eigen) return null;
        if (line.Contains("KSP residual norm", StringComparison.Ordinal))
            return KspLine.Match(line) is { Success: true } k ? new PalaceLinearIteration(I(k.Groups[1].Value)) : null;
        if (LinearDone.IsMatch(line)) return new PalaceLinearSolveDone();
        if (EigenShift.Match(line) is { Success: true } sh) return new PalaceEigenShift(D(sh.Groups[1].Value), D(sh.Groups[2].Value));
        if (EigenFound.Match(line) is { Success: true } f) return new PalaceEigenFound(I(f.Groups[1].Value));
        if (EigenRefined.Match(line) is { Success: true } r) return new PalaceEigenRefined(I(r.Groups[1].Value), D(r.Groups[2].Value), D(r.Groups[3].Value));
        return null;
    }

    /// <summary>A solve is over: the online phase it started must have printed a frequency.</summary>
    private PalaceLogUnrecognised? EndOfSolve()
    {
        if (_inOnline && !_onlineSpoke) return Off("the frequency sweep ended without an 'It k/N' line");
        (_inOffline, _inOnline) = (false, false);
        return null;
    }

    private PalaceExcitation Excited(Match x)
    {
        bool counted = x.Groups[3].Success;
        _excitation = counted ? I(x.Groups[3].Value) : _excitation + 1;
        _excitations = counted ? I(x.Groups[4].Value) : Math.Max(_excitations, _excitation);
        return new PalaceExcitation(I(x.Groups[2].Value), _excitation, _excitations, x.Groups[1].Value == "Adding");
    }

    private PalaceLogUnrecognised Off(string reason)
    {
        _off = true;
        return new PalaceLogUnrecognised(_line, reason);
    }

    private static int I(string s) => int.Parse(s, CultureInfo.InvariantCulture);

    private static double D(string s) => s switch
    {
        "inf" => double.PositiveInfinity,
        "nan" => double.NaN,
        _     => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture),
    };

    /// <summary>Palace's memory figures: a number and a K/M/G/T suffix, read as decimal multiples —
    /// the convention Em3dSizeEstimate's per-unknown figures were taken in.</summary>
    internal static double Bytes(string number, string suffix)
        => D(number) * suffix switch { "K" => 1e3, "M" => 1e6, "G" => 1e9, "T" => 1e12, _ => 1 };
}

/// <summary>
/// R-em3d21-5 — what a Palace run's log said about the run, gathered from the parser's events: the
/// summary line and the <c>.sNp</c> provenance fields come from here and never from a second read.
/// A null field is one the log did not print (or printed after the parser stopped recognising it).
/// </summary>
public sealed record PalaceRunSummary(
    long?   InitialElements,
    long?   FinalElements,
    long?   Unknowns,
    int?    RefinementPasses,
    int?    SweepSamples,
    double? PeakMemoryBytes,
    double? PalaceSeconds,
    bool    LogRecognised);

/// <summary>
/// R-em3d21-1b/c/f — turns the parser's events into the stage a user reads and the stage fraction,
/// on the one <see cref="RunControl"/> the run already carries. Fed one line at a time on the run's
/// own thread (never from a pipe reader), so a cancellation thrown by <see cref="RunControl.TickStage"/>
/// lands where the run can kill its processes.
/// </summary>
public sealed class PalaceStageTracker
{
    /// <summary>The stage fraction's resolution: 1000 steps, so a log-scale fraction moves visibly.</summary>
    public const long ConvergenceSteps = 1000;

    /// <summary>The unit the sampling stage declares. Not a noun to put after a counter: the bar is a
    /// convergence on a LOG scale, so the row shows this instead of "k / 1000".</summary>
    public const string ConvergenceUnit = "(log scale)";

    private readonly PalaceLogProgress _parser;
    private readonly RunControl? _control;
    private readonly List<string> _warnings = [];
    private int _terminalCount;
    private readonly int _maxPasses;          // N: the setup's AdaptiveMaxIterations
    private readonly double _sweepTol;
    private readonly List<string> _notes = [];

    private int _pass = 1;
    private long? _unknowns, _initialElements, _finalElements;
    private int? _refinementPasses, _samples;
    private double? _peak, _seconds;
    private double _firstError = double.NaN;
    private double _lastModelChange = double.NaN;
    private long _stageDone;
    private string _phase = "";
    private bool _degraded;
    private string _excitation = "";          // ", port i of n" when Palace names more than one excitation
    private double? _eigenGHzPerScaled;
    private int _eigenSolves, _eigenIteration, _eigenRefined;
    private int? _eigenFound;
    private string? _eigenLast;
    private long _eigenShown;

    /// <param name="maxRefinementPasses">The setup's <c>AdaptiveMaxIterations</c>: Palace makes up
    /// to that many plus one solves — the total the stage states, because it is the one Palace was
    /// given.</param>
    /// <param name="sweepTolerance">The setup's <c>SweepAdaptiveTol</c>: what the greedy error converges on.</param>
    /// <param name="electrostatic">brief-em3d-22 — the run is electrostatic, whose unknowns are H1's.</param>
    public PalaceStageTracker(int maxRefinementPasses, double sweepTolerance, RunControl? control, bool electrostatic = false)
    {
        _parser = new PalaceLogProgress { CountsH1 = electrostatic };
        _maxPasses = Math.Max(0, maxRefinementPasses);
        _sweepTol  = sweepTolerance;
        _control   = control;
    }

    /// <summary>Solves Palace may make: N + 1.</summary>
    public int TotalPasses => _maxPasses + 1;

    /// <summary>Notes for the run: an early refinement convergence, an unrecognised log.</summary>
    public IReadOnlyList<string> Notes => _notes;

    /// <summary>brief-em3d-22 — findings to act on: a linear solve that did not converge, or an adaptive sweep that
    /// stopped at Palace's sample limit.</summary>
    public IReadOnlyList<string> Warnings => _warnings;

    public PalaceRunSummary Summary => new(_initialElements, _finalElements, _unknowns, _refinementPasses, _samples,
                                           _peak, _seconds, !_parser.Unrecognised);

    /// <summary>brief-em3d-145 — where Palace runs, after its name in the stage, when that is not this computer: "on lab-box".</summary>
    public string? Place { get; init; }

    /// <summary>The stage every Palace run opens on.</summary>
    public void Begin()
    {
        _started = Now();
        _control?.BeginStage(PassLabel());
    }

    /// <summary>One line of Palace's output.</summary>
    public void Line(string line)
    {
        var e = _parser.Feed(line);
        if (_degraded)
        {
            _control?.TickStage();
            return;
        }
        switch (e)
        {
            case PalaceMeshElements m:
                _initialElements ??= m.Elements;
                _finalElements = m.Elements;
                break;
            case PalaceUnknowns u:
                _unknowns = u.Count;
                if (_phase == "") _control?.SetStageLabel(PassLabel());
                break;
            case PalaceRefinementIteration r:
                _pass = r.Iteration + 1;
                _phase = "";
                _excitation = "";
                _unknowns = null;       // the refined mesh's count arrives with its own ND line
                _firstError = double.NaN;
                _started = Now();       // a pace's "left" is this pass's: every pass solves every port again
                _control?.BeginStage(PassLabel());
                break;
            case PalaceExcitation x:
                // Each excitation samples, and sweeps, on its own: a new stage, from the start.
                _excitation = PortOf(x.Ordinal, x.Count);
                _phase = x.Sampling ? "" : "sweeping";
                if (x.Sampling) _portsPace = (x.Ordinal, x.Count, Now());
                break;
            case PalaceGreedyIteration g:
                // Palace solves the sweep's two ends before iteration 1: iteration 8 is "converged with 10 frequency samples".
                _solved = g.Iteration + 2;
                _lastModelChange = g.Error;
                Sampling(g.Error);
                break;
            case PalaceSamplingDone s:
                _samples = s.Samples;
                if (!s.Converged) _warnings.Add(SamplingLimitWarning(_excitation, s.Samples, _lastModelChange, _sweepTol));
                _lastModelChange = double.NaN;
                break;
            case PalaceFrequency f:
                if (_phase != "online")
                {
                    _phase = "online";
                    _stageDone = 0;
                    _control?.BeginStage(EvaluatingLabel + Where(), f.Count, "frequencies");
                }
                if (f.Index > _stageDone)
                {
                    long step = f.Index - _stageDone;
                    _stageDone = f.Index;
                    _control?.TickStage(step);
                }
                break;
            case PalaceRefinementDone d:
                _refinementPasses = d.Iterations;
                if (d.Iterations < d.MaxIterations)
                    _notes.Add(d.Indicator < d.Tolerance
                        ? $"Palace's mesh refinement converged after pass {d.Iterations + 1} of up to {d.MaxIterations + 1}: its " +
                          $"error indicator {Sci(d.Indicator)} is below the tolerance {Sci(d.Tolerance)}."
                        : $"Palace's mesh refinement stopped after pass {d.Iterations + 1} of up to {d.MaxIterations + 1}, with its " +
                          $"error indicator {Sci(d.Indicator)} still above the tolerance {Sci(d.Tolerance)}: the mesh reached " +
                          "the size limit.");
                break;
            case PalaceStaticStart st:
                // brief-em3d-22 R-em3d22-5a — one solve per terminal: "terminal k of N", within the pass.
                _terminalCount = st.Count;
                _phase = "static";
                _stageDone = 0;
                _control?.BeginStage($"{PassLabel()} · terminal 1 of {st.Count}", st.Count, "terminals");
                break;
            case PalaceTerminalSolve ts:
                if (_phase != "static")
                {
                    _phase = "static";
                    _stageDone = 0;
                    _terminalCount = ts.Count;
                    _control?.BeginStage($"{PassLabel()} · terminal {ts.Ordinal} of {ts.Count}", ts.Count, "terminals");
                }
                long done = ts.Ordinal - 1 - _stageDone;
                _stageDone = ts.Ordinal - 1;
                _control?.TickStage(Math.Max(0, done), $"{PassLabel()} · terminal {ts.Ordinal} of {ts.Count}");
                break;
            case PalaceLinearNotConverged nc:
                string what = _terminalCount > 0 ? $"terminal {Math.Min(_stageDone + 1, _terminalCount)} of {_terminalCount}" : "a solve";
                string warning = $"Palace's linear solver did not converge on {what} (refinement pass {_pass}): it stopped at a " +
                                 $"relative residual of {Sci(nc.RelativeResidual)}, short of its tolerance. The numbers from that " +
                                 "solve are not trustworthy.";
                if (!_warnings.Contains(warning)) _warnings.Add(warning);
                break;
            case PalaceEigenStart:
                _phase = "eigen";
                _control?.BeginStage(EigenSearchLabel);
                break;
            case PalaceEigenShift sh when sh.Scaled != 0:
                _eigenGHzPerScaled = sh.GHz / sh.Scaled;
                break;
            case PalaceLinearSolveDone when _phase == "eigen":
                _eigenSolves++;
                _eigenIteration = 0;
                ShowEigen();
                break;
            case PalaceLinearIteration li when _phase == "eigen":
                _eigenIteration = li.Iteration;
                if (Environment.TickCount64 - _eigenShown >= 5000) ShowEigen();
                break;
            case PalaceEigenFound found when _phase == "eigen":
                _eigenFound = found.Count;
                ShowEigen();
                break;
            case PalaceEigenRefined refined when _phase == "eigen":
                _eigenRefined = refined.Index + 1;
                _eigenLast = EigenModeText(refined.Index + 1, refined.Real, refined.Imaginary, _eigenGHzPerScaled);
                ShowEigen();
                break;
            case PalaceElapsed t:
                _seconds = t.Seconds;
                break;
            case PalacePeakMemory p:
                _peak = p.Bytes;
                break;
            case PalaceLogUnrecognised u:
                _degraded = true;
                _notes.Add($"Palace's log was not in the wording circuitRF reads (Palace 0.18.1's and 0.20.0's), so the run's progress was " +
                           $"shown as a count of log lines, with no fraction: at line {u.Line:N0}, {u.Reason}. The run itself " +
                           "is not affected.");
                _control?.BeginStage(UnrecognisedLabel, 0, "lines");
                _control?.TickStage(_parser.Lines);
                break;
        }
    }

    /// <summary>What an eigenmode run's stage opens on.</summary>
    public const string EigenSearchLabel = "Eigenmode search";

    /// <summary>"mode 1 at 2.38 GHz, Q 4.3", from a refined eigenvalue a+bi: f is b in Palace's scaled units, Q is |a+bi|/2|a|, which is what Palace's table prints.</summary>
    public static string EigenModeText(int mode, double real, double imaginary, double? ghzPerScaled)
        => $"mode {mode}" + (ghzPerScaled is { } g ? $" at {(imaginary * g).ToString("G4", CultureInfo.InvariantCulture)} GHz" : "") +
           (real != 0 ? $", Q {QText(Math.Sqrt(real * real + imaginary * imaginary) / (2 * Math.Abs(real)))}" : "");

    private static string QText(double q) => q.ToString(q >= 100 ? "0" : "G3", CultureInfo.InvariantCulture);

    /// <summary>The eigenmode stage's words: the search's linear solves until modes are found, then each mode as it is refined,
    /// with the solve in progress's iteration, which is the figure that moves on a run where one solve takes minutes.</summary>
    private void ShowEigen()
    {
        _eigenShown = Environment.TickCount64;
        string live = _eigenIteration > 0 ? $", solver iteration {_eigenIteration}" : "";
        string text = _eigenFound is not { } n
            ? $"{EigenSearchLabel}: linear solve {_eigenSolves + 1}{live}"
            : _eigenRefined < n
                ? $"Eigenmodes: {n} found, refining {_eigenRefined + 1} of {n}{live}{(_eigenLast is { } m ? $" ({m})" : "")}"
                : $"Eigenmodes: {n} found{(_eigenLast is { } last ? $" ({last})" : "")}";
        _control?.SetStageLabel(text);
    }

    /// <summary>The stage name while the log is unrecognised.</summary>
    public const string UnrecognisedLabel = "Solving (Palace) — log format not recognised";

    /// <summary>The online phase's stage name.</summary>
    public const string EvaluatingLabel = "Sweep: evaluating frequencies";

    /// <summary>The sampling stage's name, before the port and the figures are appended.</summary>
    public const string SamplingLabel = "Adaptive sweep";

    /// <summary>
    /// brief-dfr31-5 R-dfr31-5-5 — what an adaptive sweep's figure means, for the progress bar's tooltip. Palace's greedy
    /// "error" is how far the reduced model was from the solve at the frequency it just added; it falls as samples are
    /// added, and the excitation's sampling stops once it is below <c>SweepAdaptiveTol</c>.
    /// </summary>
    public const string AdaptiveSweepTip =
        "How much the frequency model still changes when a new frequency is solved; the sweep for this port is " +
        "finished once it stays below the tolerance.";

    /// <summary>The same, for a sweep that samples every port together (EMerge).</summary>
    public const string AdaptiveSweepAllPortsTip =
        "How much the frequency model still changes when a new frequency is solved; the sweep is finished once it " +
        "stays below the tolerance.";

    /// <summary>The words an adaptive sweep's figure is introduced with, by either solver.</summary>
    public const string ModelChangeWords = "model change";

    /// <summary>The progress bar's tooltip for a stage, or null when the stage has nothing to explain.</summary>
    public static string? ProgressTipFor(string? stage) =>
        stage is null ? null
        : stage.StartsWith(SamplingLabel, StringComparison.Ordinal) ? AdaptiveSweepTip
        : stage.Contains(ModelChangeWords, StringComparison.Ordinal) ? AdaptiveSweepAllPortsTip
        : null;

    private string PassLabel()
    {
        string solving = Place is { } p ? $"Solving (Palace {p})" : "Solving";
        string pass = TotalPasses > 1 ? $"{solving}: refinement pass {_pass} of {TotalPasses}"
                                      : $"{solving}: pass 1 of 1 (no refinement)";
        return _unknowns is { } n ? $"{pass} · {n.ToString("N0", CultureInfo.InvariantCulture)} unknowns" : pass;
    }

    /// <summary>
    /// R-em3d21-1c — the greedy error against the sweep tolerance on a log scale:
    /// <c>log(e₁/e) / log(e₁/tol)</c>, clamped to [0, 1]. The bar shows the best convergence so far
    /// (it never runs backwards); the label shows Palace's current error, which may rise between steps.
    /// </summary>
    public static double ConvergenceFraction(double firstError, double error, double tolerance)
    {
        if (!(tolerance > 0) || double.IsNaN(error)) return 0;
        if (!double.IsFinite(firstError) || firstError <= tolerance) return error <= tolerance ? 1 : 0;
        if (!(error > 0)) return 1;
        double f = Math.Log(firstError / error) / Math.Log(firstError / tolerance);
        return Math.Clamp(f, 0, 1);
    }

    private void Sampling(double error)
    {
        if (_phase != "sampling")
        {
            _phase = "sampling";
            _stageDone = 0;
            _firstError = error;
            _control?.BeginStage(SamplingText(error), ConvergenceSteps, ConvergenceUnit);
        }
        long target = (long)Math.Round(ConvergenceFraction(_firstError, error, _sweepTol) * ConvergenceSteps);
        long step = Math.Max(0, target - _stageDone);
        _stageDone += step;
        _control?.TickStage(step, SamplingText(error));
    }

    private string SamplingText(double error) => SamplingText(Where(), error, _sweepTol, _solved, Pace());

    /// <summary>
    /// The pass and the port a sweep's stage is in: <c>, refinement pass 1 of 3, port 2 of 9</c>. Palace's mesh refinement solves
    /// every port again on each pass, so with the port alone the count ran 1 to 9 and started again at 1, which read as a run
    /// that had nearly finished and restarted. The pass only when there can be more than one.
    /// </summary>
    private string Where() => (TotalPasses > 1 ? $", refinement pass {_pass} of {TotalPasses}" : "") + _excitation;

    /// <summary>
    /// Designer round 36 — how long a frequency is taking, and once a port has finished how long the rest should take at its
    /// pace, so an eight-port run at half an hour a solve says so on its first day rather than its second. Only at a minute or
    /// more a solve: below that nobody is waiting on the figure. Null until there is something to say.
    /// </summary>
    private string? Pace()
    {
        if (_solved <= 0 || _portsPace is not { } pp) return null;
        double inPort = Now() - pp.Since;
        double each = inPort / _solved;
        if (each < 60) return null;
        string text = $"{PaceWords(each)} each";
        if (pp.Ordinal > 1)
        {
            double perPort = (pp.Since - _started) / (pp.Ordinal - 1);
            double left = perPort * (pp.Count - pp.Ordinal + 1) - inPort;
            if (left > 0) text += $", about {PaceWords(left)} left";
        }
        return text;
    }

    /// <summary>A length of time as a pace reads it: minutes under two hours, then hours.</summary>
    public static string PaceWords(double seconds)
        => seconds < 7200 ? $"{Math.Round(seconds / 60).ToString("0", CultureInfo.InvariantCulture)} min"
                          : $"{(seconds / 3600).ToString(seconds < 36000 ? "0.#" : "0", CultureInfo.InvariantCulture)} h";

    /// <summary>Test seam: seconds on a clock that only moves forward.</summary>
    internal Func<double> Clock { get; init; } = () => Environment.TickCount64 / 1000.0;

    private double Now() => Clock();
    private double _started;
    private (int Ordinal, int Count, double Since)? _portsPace;

    /// <summary>
    /// A port's sampling hit Palace's limit before the model settled, so its S-parameters come from a model short of the
    /// tolerance. The limit is the one Palace printed. A last figure below the tolerance can still stop here, since Palace
    /// wants it to stay there for several samples, hence "settling".
    /// </summary>
    public static string SamplingLimitWarning(string port, int samples, double lastChange, double tolerance)
        => $"Palace's adaptive sweep{port}{(port.Length > 0 ? "," : "")} stopped at its limit of {samples} solved frequencies without " +
           $"the {ModelChangeWords} settling below the tolerance of {Sci(tolerance)}" +
           (double.IsNaN(lastChange) ? "" : $" (it was last {Sci(lastChange)})") + ". " +
           $"{(port.Length > 0 ? "That port's" : "The")} S-parameters come from a model that did not converge. " +
           "Setting Sweep tolerance to 0 solves every frequency instead.";

    private int _solved;

    /// <summary>
    /// R-dfr31-5-5 — <c>Adaptive sweep, port 1 of 6: model change 2.6e-5 (done below 1.0e-3)</c>. The figure falls as
    /// samples are added and the port is done once it is below the tolerance — said that way round, because "error →
    /// tolerance" read as either.
    /// </summary>
    /// <param name="solved">How many frequencies this port has solved so far, when known: the one figure that moves on a run
    /// where each solve takes minutes, and what tells a long sweep from a stuck one.</param>
    /// <param name="pace">A long run's pace (<see cref="Pace"/>), when there is one.</param>
    public static string SamplingText(string port, double error, double tolerance, int? solved = null, string? pace = null)
        => $"{SamplingLabel}{port}: {(solved is { } n ? $"{n} frequencies solved, " : "")}{(pace is null ? "" : pace + ", ")}{ModelChangeWords} {Sci(error)} (done below {Sci(tolerance)})";

    /// <summary>", port i of n" for the i-th of n excitations — circuitRF excites every port, one at a time — and empty
    /// for one.</summary>
    public static string PortOf(int ordinal, int count) => count > 1 ? $", port {ordinal} of {count}" : "";

    internal static string Sci(double v)
        => double.IsFinite(v) ? v.ToString("0.0#e+0", CultureInfo.InvariantCulture) : v.ToString(CultureInfo.InvariantCulture);
}

/// <summary>R-em3d21-1e — Gmsh's own stage lines and its final count, one line in.
/// brief-emb-2 R-emb2-6 — every stage Gmsh names, not only the 3D pass: the 1D/2D/3D passes, the first-order optimiser, the
/// conversion to second order, the high-order curving and optimisation (with the node count it works on — its one long stage
/// on curved geometry) and the write, so a stage that takes minutes says which one it is.</summary>
public sealed class GmshLogProgress(RunControl? control)
{
    public const string MeshingLabel = "Meshing (Gmsh)";

    /// <summary>brief-emb-2 R-emb2-6 — what the progress row calls Gmsh's high-order curving and optimisation.</summary>
    public const string HighOrderWords = "high-order optimisation";

    private static readonly Regex Count = new(@"^Info\s*:\s*(\d+) nodes (\d+) elements\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex Tets  = new(@"^Info\s*:\s*-\s*(\d+) tetrahedra created\b", RegexOptions.CultureInvariant);
    private static readonly Regex HighOrderNodes = new(@"^High-order tools set up: (\d+) nodes", RegexOptions.CultureInvariant);

    /// <summary>Gmsh's stage lines by how they start (Gmsh 4.15's wording, read from its own log), and what the row says for
    /// each; null keeps Gmsh's own words up to its timing bracket. First match wins, so the high-order lines come before the
    /// first-order optimiser's "Optimizing mesh".</summary>
    private static readonly (string Starts, string? Says)[] Stages =
    [
        ("Meshing 1D", "meshing curves"), ("Meshing 2D", "meshing surfaces"), ("Meshing 3D", null), ("Done meshing 3D", null),
        ("Optimizing mesh (HighOrder", HighOrderWords), ("Applying elastic analogy", HighOrderWords),
        ("Optimizing high-order mesh", HighOrderWords), ("Optimizing mesh", "optimising the mesh"),
        ("Meshing order 2", "second-order elements"), ("Writing ", "writing the mesh"),
    ];

    private static readonly Regex GeometryStep = new(@"^\[\s*(\d+)%\]\s+(Difference|Fragments)\s*$", RegexOptions.CultureInvariant);

    /// <summary>The solids the script cuts from each other, for the row while Gmsh builds the geometry; zero leaves the count out.</summary>
    public int GeometryCuts { get; init; }

    private int _cutsStarted;

    /// <summary>brief-emb-2 R-emb2-6 — the stage Gmsh last named, as the progress row shows it after "Meshing (Gmsh): ".</summary>
    public string? Stage { get; private set; }

    /// <summary>brief-emb-2 R-emb2-6 — the nodes the high-order optimisation works on, when Gmsh said.</summary>
    public long? HighOrderNodeCount { get; private set; }

    /// <summary>Test seam: the clock, in <see cref="System.Diagnostics.Stopwatch"/> ticks.</summary>
    internal Func<long> Clock { get; init; } = System.Diagnostics.Stopwatch.GetTimestamp;

    private long? _highOrderSince;

    /// <summary>brief-emb-2 R-emb2-1 — how long the high-order curving has run, or null when it has not started (or is over:
    /// the write that follows ends it).</summary>
    public TimeSpan? CurvingFor => _highOrderSince is { } t
        ? TimeSpan.FromSeconds((double)(Clock() - t) / System.Diagnostics.Stopwatch.Frequency) : null;

    /// <summary>brief-emb-2 R-emb2-1 — the high-order stage has run longer than <paramref name="minutes"/>.</summary>
    public bool CurvingPast(double minutes) => CurvingFor is { } d && d.TotalMinutes > minutes;

    /// <summary>Gmsh's final node and element counts, when it printed them.</summary>
    public (long Nodes, long Elements)? Final { get; private set; }

    /// <summary>
    /// The tetrahedra Gmsh's 3D mesher reported creating (<c>- N tetrahedra created</c>, summed over
    /// its passes), or null. Optimisation removes a few afterwards — F0's case A printed 149,252 and
    /// Palace read 146,769 — so as a size for the memory check it errs high, by about 2 %.
    /// </summary>
    public long? Tetrahedra { get; private set; }

    public void Begin() => control?.BeginStage(MeshingLabel);

    public void Line(string line)
    {
        string t = line.TrimEnd('\r');
        if (!t.StartsWith("Info", StringComparison.Ordinal)) return;
        string said = t[(t.IndexOf(':') + 1)..].Trim();
        if (Tets.Match(t) is { Success: true } made)
        {
            Tetrahedra = (Tetrahedra ?? 0) + long.Parse(made.Groups[1].Value, CultureInfo.InvariantCulture);
            return;
        }
        if (said.StartsWith("Reading ", StringComparison.Ordinal))
        {
            // brief-em3d-140 — the second "Reading" of a run that built the geometry, or the only one of a run that did not.
            Show(said.Contains(GmshGeoWriter.BuiltPrefix, StringComparison.Ordinal) ? "reading the built geometry" : "building the geometry");
            return;
        }
        if (GeometryStep.Match(said) is { Success: true } step)
        {
            if (step.Groups[2].Value == "Fragments") Show("building the geometry, joining the solids");
            else if (step.Groups[1].Value == "0")
            {
                _cutsStarted++;
                Show(GeometryCuts > 0 ? $"building the geometry, cutting solid {_cutsStarted} of {GeometryCuts}" : "building the geometry, cutting the solids");
            }
            return;
        }
        if (HighOrderNodes.Match(said) is { Success: true } ho)
        {
            HighOrderNodeCount = long.Parse(ho.Groups[1].Value, CultureInfo.InvariantCulture);
            _highOrderSince ??= Clock();
            Show(HighOrder());
            return;
        }
        foreach (var (starts, says) in Stages)
        {
            if (!said.StartsWith(starts, StringComparison.Ordinal)) continue;
            if (says == HighOrderWords)
            {
                _highOrderSince ??= Clock();
                Show(HighOrder());
                return;
            }
            if (starts == "Writing ") _highOrderSince = null;
            int paren = said.IndexOf(" (", StringComparison.Ordinal);
            Show(says ?? (paren > 0 ? said[..paren] : said).TrimEnd('.'));
            return;
        }
        var c = Count.Match(t);
        if (!c.Success) return;
        Final = (long.Parse(c.Groups[1].Value, CultureInfo.InvariantCulture), long.Parse(c.Groups[2].Value, CultureInfo.InvariantCulture));
        Show($"{Final.Value.Nodes.ToString("N0", CultureInfo.InvariantCulture)} nodes, " +
             $"{Final.Value.Elements.ToString("N0", CultureInfo.InvariantCulture)} elements");
    }

    /// <summary>The high-order stage's words, with the node count once Gmsh has said it.</summary>
    private string HighOrder() => HighOrderNodeCount is { } n
        ? $"{HighOrderWords}, {n.ToString("N0", CultureInfo.InvariantCulture)} nodes" : HighOrderWords;

    private void Show(string stage)
    {
        Stage = stage;
        control?.SetStageLabel($"{MeshingLabel}: {stage}");
    }
}
