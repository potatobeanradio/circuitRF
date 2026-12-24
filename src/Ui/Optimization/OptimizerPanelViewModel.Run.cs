// ================================================================
//  OptimizerPanelViewModel.Run.cs  —  Run / Pause / Stop, the per-
//  iteration readouts, the Data Display following the best point, and
//  keeping the result (brief-tuneopt-10 R-to10-6…R-to10-9, D16)
//
//  The run is TO-6's OptimizationRun on a background thread; its
//  progress is posted to the UI thread and nothing else crosses. Each
//  time the best point improves its DataSet is published under the
//  schematic's own results path (the TO-3 path) — the display's frame
//  coalescing does the skipping. On finish the best point is evaluated
//  ONCE more with every enabled analysis, published whole and written
//  to the results file with the tuned-values provenance.
// ================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CircuitRF.Core.Design;
using CircuitRF.Design.Circuit;
using CircuitRF.Design.Matching;
using CircuitRF.Design.Optimization;
using CircuitRF.Design.Remote;
using CircuitRF.Ui.Messages;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.Tuning;
using CircuitRF.Ui.ViewModels;
using RfCore.Data;

namespace CircuitRF.Ui.Optimization;

/// <summary>One member of a multi-objective run's front as the panel lists it: each goal's value.</summary>
public sealed record OptimizerFrontRow(ParetoMember Member, string Text);

/// <summary>Where the Optimizer's results go: the Data Display, and on finish the results file.</summary>
public interface IOptimizerDisplay
{
    /// <summary>Shows the best point's DataSet in place of the results file (UI thread).
    /// <paramref name="partial"/>: what it does not hold stays from the file, stale: the analyses outside the goals' scope, and the far-field cubes an evaluation does not form.</summary>
    void Publish(DataSet data, bool partial);

    /// <summary>Writes the finished run's full DataSet to the results file, stating the values.</summary>
    void Commit(DataSet data, IReadOnlyDictionary<string, string> values);

    /// <summary>Drops whatever was published; the display returns to the file.</summary>
    void Drop();
}

/// <summary>Where a run is.</summary>
public enum OptimizerRunState { Idle, Running, Paused, Finished }

public sealed partial class OptimizerPanelViewModel
{
    // ---- What the workspace supplies ----------------------------------------

    /// <summary>The bench as Simulate would netlist it, prepared once; null when it cannot be.</summary>
    public Func<SchematicViewModel, PreparedCircuit?>? PrepareCircuit { get; set; }

    /// <summary>The display a run publishes to; null publishes nothing.</summary>
    public Func<SchematicViewModel, IOptimizerDisplay?>? DisplayFor { get; set; }

    /// <summary>Hands work to the UI thread. Inline by default (tests).</summary>
    public Action<Action> PostToUi { get; set; } = a => a();

    /// <summary>Starts the run's thread.</summary>
    public Func<Action, Task> StartBackground { get; set; } = a => Task.Run(a);

    /// <summary>
    /// brief-sdl-7 R-sdl7-8 — after Push writes an EM-verified best into the schematic: run Update Layout from Schematic
    /// (the menu command, so it is undoable in the layout) and check the layout is the geometry EM verified, given the
    /// best point's key and the EM setup that solved it (a cell with several setups names none by itself). Returns the
    /// sentence for the status line; null when there is nothing to say.
    /// </summary>
    public Func<SchematicViewModel, string?, string?, string?>? UpdateLayoutAfterEm { get; set; }

    /// <summary>Opens a live row in the Messages panel: one per EM solve, its points counted as they are solved.</summary>
    public Func<string, IProgressMessage>? BeginMessage { get; set; }

    /// <summary>The preferred-value ladders <c>discrete=preferred</c> snaps to (the user's).</summary>
    public Func<PreferredLadders?>? Ladders { get; set; }

    /// <summary>Called as a run (or a snap) takes this schematic's display: the Tuning panel ends a live
    /// session on the same schematic WITHOUT writing it, since the run's result replaces what it shows and
    /// a session left running would later write its own older result over the run's.</summary>
    public Action<SchematicViewModel>? TakingDisplay { get; set; }

    // ---- Run state -----------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning), nameof(IsPaused), nameof(IsFinished), nameof(IsRunActive),
                              nameof(PauseResumeTip))]
    private OptimizerRunState _state;

    public bool IsRunning   => State == OptimizerRunState.Running;
    public bool IsPaused    => State == OptimizerRunState.Paused;
    public bool IsFinished  => State == OptimizerRunState.Finished;
    public bool IsRunActive => State is OptimizerRunState.Running or OptimizerRunState.Paused;

    public string PauseResumeTip => IsPaused ? "Resume" : "Pause — finishes the evaluations in flight, then holds";

    partial void OnStateChanged(OptimizerRunState value) => NotifyRunCommands();

    private OptimizationRun?        _run;
    private PreparedCircuit?        _circuit;
    private IOptimizerDisplay?      _display;
    private CancellationTokenSource? _cts;
    private Task?                   _task;

    /// <summary>Where a run goes that is not for this computer (Settings ▸ Remote, Simulate ▸ Run On). Null, or a null answer: here.</summary>
    public Func<SchematicViewModel, HostStudyAsk, HostStudy?>? OnHost { get; set; }

    /// <summary>Asked before a Push that would write over values changed since the run was sent. Null: it goes ahead.</summary>
    public Func<string, Task<bool>>? ConfirmPush { get; set; }

    private RemoteHost? _host;                                      // the host the run in hand was made on
    private OptimizationOptions? _options;
    private OptimizationProgress? _told;                            // what it last said of itself, where the run object here cannot know
    private IReadOnlyDictionary<string, string>? _drawnThen;        // the optimized values as drawn when it was sent
    private bool                    _snapAfterStop;
    private double                  _publishedCost = double.PositiveInfinity;
    private IProgressMessage?       _emRow;                        // the EM solve under way, in Messages
    private bool                    _stopAsked;

    private IReadOnlyDictionary<string, string>? _bestValues;
    private double?                       _bestCost;
    private IReadOnlyList<GoalReport>?    _lastGoals;
    private IReadOnlyList<RailedVariable>? _lastRailed;

    /// <summary>The background work of the current run (or snap, or sensitivity); null when none.</summary>
    public Task? RunTask => _task;

    /// <summary>The run in hand — live, paused, or finished and kept for snap and sensitivity.</summary>
    internal OptimizationRun? CurrentRun => _run;

    /// <summary>The result of the last run that finished; null before one.</summary>
    public OptimizationResult? Result { get; private set; }

    /// <summary>The best point's values — what lock-in stores and Push writes; null before any.</summary>
    public IReadOnlyDictionary<string, string>? BestValues => _bestValues;

    /// <summary>Best-point DataSets handed to the display (R-to10-7) — the display coalesces them.</summary>
    public long BestPublishes { get; private set; }

    /// <summary>Full re-runs of the best point with every enabled analysis (R-to10-7): one per finish.</summary>
    public int FinalEvaluations => _finalEvaluations;
    private int _finalEvaluations;

    // ---- Readouts (R-to10-6) --------------------------------------------------

    /// <summary><c>Iter 37 · 412 evals · 1:08</c>, the stage, and failed / infeasible counts when any.</summary>
    [ObservableProperty] private string _runStatusText = "";

    /// <summary><c>0.0123</c> — the best cost so far; empty before a run.</summary>
    [ObservableProperty] private string _bestCostText = "";

    /// <summary><c>Goals met 3/4</c>.</summary>
    [ObservableProperty] private string _goalsMetText = "";

    /// <summary>The best cost after each iteration — the sparkline (log scale). Replaced whole.</summary>
    [ObservableProperty] private IReadOnlyList<double> _costHistory = [];

    [ObservableProperty] private int _iteration;

    public bool HasRunReadouts => CostHistory.Count > 0 || BestCostText.Length > 0;

    /// <summary>A multi-objective run's front (docs/design/tuning-optimization.md §11a), by its first goal; empty for
    /// every other method. Choosing a member makes it the point lock-in, Push and Send to Tuning take.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasFront))]
    private IReadOnlyList<OptimizerFrontRow> _frontRows = [];

    [ObservableProperty] private OptimizerFrontRow? _selectedFrontRow;

    public bool HasFront => FrontRows.Count > 0;

    partial void OnSelectedFrontRowChanged(OptimizerFrontRow? value)
    {
        if (value?.Member is { } m) ShowBest(m.Values, m.Cost, m.Goals, m.Railed);
    }

    partial void OnCostHistoryChanged(IReadOnlyList<double> value) => OnPropertyChanged(nameof(HasRunReadouts));
    partial void OnBestCostTextChanged(string value) => OnPropertyChanged(nameof(HasRunReadouts));

    private void ClearRunReadouts()
    {
        CloseEmRow();
        _stopAsked = false;
        _run = null;
        _circuit = null;
        _display = null;
        _task = null;
        _host = null;
        _told = null;
        _drawnThen = null;
        Result = null;
        _bestValues = null;
        _bestCost = null;
        _lastGoals = null;
        _lastRailed = null;
        _publishedCost = double.PositiveInfinity;
        RunStatusText = BestCostText = GoalsMetText = "";
        CostHistory = [];
        FrontRows = [];
        SelectedFrontRow = null;
        Iteration = 0;
        State = OptimizerRunState.Idle;
        foreach (var g in Goals) g.ShowReport(null);
        foreach (var v in Variables)
        {
            v.ShowBest(null);
            v.ShowRailed(null);
            v.SensitivityText = "";
        }
    }

    // ---- Run (R-to10-6) --------------------------------------------------------

    /// <summary>
    /// Validates and starts a run. A setup that cannot run — nothing to optimize, no enabled goal,
    /// three parts of one complex value, an unknown algorithm — is refused with the reason in the
    /// status line, never a dialog; a goal that cannot be scored at the start point is refused the
    /// same way when the first evaluation finds it.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private void Run()
    {
        if (_tuned is null || IsRunActive) return;
        var circuit = PrepareCircuit?.Invoke(_tuned);
        if (circuit is null) { Problem("Refused: the schematic could not be netlisted."); return; }
        if (circuit.ReadError is { } readError) { Problem($"Refused: {readError}"); return; }
        circuit = WithStart(circuit);

        Start(circuit, new OptimizationOptions { Setup = Setup?.Clone() ?? new TuningSetup(), Ladders = Ladders?.Invoke() }, _here ? null : OnHost);
    }

    private bool _here;

    /// <summary>Run, on this computer whatever Run On says.</summary>
    internal void RunHere()
    {
        _here = true;
        try { if (RunCommand.CanExecute(null)) RunCommand.Execute(null); } finally { _here = false; }
    }

    /// <summary>brief-em3d-146 R-em3d146-28 — the run <paramref name="host"/> has of this schematic is followed from where it is, with every
    /// report it has made.</summary>
    internal bool TakeUp(RemoteRunRecord record, Func<SchematicViewModel, HostStudyAsk, HostStudy?> host)
    {
        if (_tuned is null || IsRunActive) return false;
        var circuit = HostStudy.CircuitOf(record);
        var options = (HostStudy.OptionsOf<OptimizationOptions>(record) ?? new()) with { Ladders = Ladders?.Invoke() };
        Start(circuit, options, host);
        return IsRunActive;
    }

    private void Start(PreparedCircuit circuit, OptimizationOptions options, Func<SchematicViewModel, HostStudyAsk, HostStudy?>? onHost)
    {
        var cts = new CancellationTokenSource();
        OptimizationRun? run = null;
        options = options with
        {
            Cancellation = cts.Token,
            Progress     = p => { var r = run; PostToUi(() => ApplyProgress(r, p)); },
            EmActivity   = a => { var r = run; PostToUi(() => ApplyEmActivity(r, a)); },
        };
        run = OptimizationRun.Create(circuit, options);
        if (run.Refusal is { } refusal)
        {
            Problem($"Refused: {refusal.Render()}");
            return;
        }

        ClearRunReadouts();
        var tuned = _tuned!;
        TakingDisplay?.Invoke(tuned);
        _run     = run;
        _cts     = cts;
        _circuit = circuit;
        _options = options;
        _display = DisplayFor?.Invoke(tuned);
        _snapAfterStop = false;
        // Said before the run rather than among its notes at the end: EM was asked for and none will be used.
        StatusText = run.Notes.Any(n => n.Id == OptimizationDiagnostics.EmNotInvolvedId)
            ? "No EM: no goal's analysis is set to Simulate by EM" : "";
        State = OptimizerRunState.Running;
        _perPoint = run.EvaluationsPerPoint;
        RunStatusText = _perPoint > 1 ? $"Starting… {_perPoint} evaluations per point ({string.Join(", ", run.CornerNames)})" : "Starting…";

        var host = onHost?.Invoke(tuned, AskHost(run, circuit, cts.Token));
        _host = host?.Host;
        _drawnThen = host?.Drawn;
        _task = StartBackground(() => Background(run, () => There(host, run, "run") ?? Here(run, circuit, cts.Token, run.Run)));
    }

    private HostStudyAsk AskHost(OptimizationRun run, PreparedCircuit circuit, CancellationToken ct, RemoteHost? same = null)
        => new(circuit, "optimize", ct, stage => PostToUi(() => { if (ReferenceEquals(run, _run) && IsRunning) StatusText = stage; }),
               Catalog is { } catalog && run.Variables is { } varied ? AsDrawn(catalog, varied.ValueKeys) : null, same);

    private (OptimizationResult? Result, DataSet? Full) Here(OptimizationRun run, PreparedCircuit circuit, CancellationToken ct, Func<OptimizationResult> work)
    {
        var result = work();
        if (!ct.IsCancellationRequested && result.Outcome is OptimizationOutcome.GoalsMet or OptimizationOutcome.GoalsUnmet) Interlocked.Increment(ref _finalEvaluations);
        return (result, HostedStudy.WholeBest(circuit, run, result, ct));
    }

    /// <summary>The same on the host. Null: there is none, or the user would rather have it here after all.</summary>
    private (OptimizationResult? Result, DataSet? Full)? There(HostStudy? host, OptimizationRun run, string work, OptimizationResult? from = null)
    {
        if (host is null || _options is not { } options || _circuit is not { } circuit) return null;
        var answer = host.Run<OptimizationResult, OptimizationProgress>(circuit, options, null, run.Hold, options.Progress, data => PostToUi(() => ApplyPicture(run, data)), work, from);
        if (answer.Result is not { } result)
        {
            PostToUi(() => { if (ReferenceEquals(run, _run)) { _host = null; StatusText = ""; } });
            return null;
        }
        run.Adopt(result);
        return (result, answer.Full);
    }

    // Cost honesty across corners (brief-yield-7 R-ya7-5): what one point costs, beside the evaluation count.
    private int _perPoint = 1;
    private string PerPointText => _perPoint > 1 ? $" ({_perPoint} per point)" : "";

    private bool CanRun() => _tuned is not null && !IsRunActive && PrepareCircuit is not null;

    /// <summary>The run's thread: the run (or snap), then ONE full evaluation of its best point.</summary>
    private void Background(OptimizationRun run, Func<(OptimizationResult? Result, DataSet? Full)> work)
    {
        OptimizationResult? result = null;
        DataSet? full = null;
        string? crash = null;
        try { (result, full) = work(); }
        catch (Exception ex) { crash = ex.Message; }
        PostToUi(() => Finish(run, result, full, crash));
    }

    private void ApplyProgress(OptimizationRun? run, OptimizationProgress p)
    {
        if (run is null || !ReferenceEquals(run, _run)) return;
        _told = p;
        Iteration = p.Iteration;
        var parts = new List<string>
        {
            $"Iter {p.Iteration}",
            $"{p.Evaluations} eval{(p.Evaluations == 1 ? "" : "s")}" + PerPointText,
            Clock(p.Elapsed),
        };
        if (p.Stage is { } stage) parts.Add(stage);
        if (p.Failures > 0) parts.Add($"{p.Failures} failed");
        if (p.Infeasible > 0) parts.Add($"{p.Infeasible} infeasible");
        RunStatusText = string.Join(" · ", parts);

        if (double.IsFinite(p.BestCost)) CostHistory = [.. CostHistory, p.BestCost];
        ShowBest(p.BestValues, double.IsFinite(p.BestCost) ? p.BestCost : null, p.Goals, p.Railed);

        // The display follows the best point, and only when it improves (R-to10-7).
        if (p.BestData is { } data && p.BestCost < _publishedCost && _display is { } display)
        {
            _publishedCost = p.BestCost;
            BestPublishes++;
            // Partial whatever the scope: an analysis in the goals' scope still leaves out its far-field cubes (brief-cosim-pattern-4 R-cp4-1), which the merge keeps, dimmed.
            display.Publish(data, partial: true);
        }
    }

    /// <summary>What the EM solve under way is doing: in the status line, and on its own row in Messages. One solve is
    /// minutes or hours, and no iteration is reported until it has scored.</summary>
    private void ApplyEmActivity(OptimizationRun? run, EmSolveActivity a)
    {
        if (run is null || !ReferenceEquals(run, _run) || !IsRunActive) return;
        StatusText = (_stopAsked ? "Stopping… " : IsPaused ? "Pausing… " : "") + a.Text;
        if (a.Solve == 0) return;
        if (Iteration == 0) RunStatusText = "";   // the status line says more than "Starting…"
        if (a.Outcome is { } outcome)
        {
            _emRow?.Finish(a.Failed ? MessageLevel.Warning : MessageLevel.Info, outcome, keepBar: false);
            _emRow = null;
            return;
        }
        string title = $"Optimizer: {a.Title}";
        if (a.Progress is null) { CloseEmRow(); _emRow = BeginMessage?.Invoke(title); }
        _emRow?.Update(title, string.Join(" · ", new[] { a.Points, a.Stage }.Where(t => t.Length > 0)), a.Percent, indeterminate: a.Percent is null);
    }

    /// <summary>A run that ends with a solve under way (cancelled, refused, another schematic) leaves no bar moving.</summary>
    private void CloseEmRow()
    {
        _emRow?.Finish(MessageLevel.Info, "stopped", keepBar: false);
        _emRow = null;
    }

    /// <summary>The plots of the best point so far, which come from a host by themselves and not with each report.</summary>
    private void ApplyPicture(OptimizationRun run, DataSet data)
    {
        if (!ReferenceEquals(run, _run) || !IsRunActive || _display is not { } display) return;
        BestPublishes++;
        display.Publish(data, partial: true);
    }

    private void ShowBest(IReadOnlyDictionary<string, string>? values, double? cost,
                          IReadOnlyList<GoalReport> goals, IReadOnlyList<RailedVariable> railed)
    {
        if (values is { Count: > 0 }) _bestValues = values;
        _bestCost   = cost ?? _bestCost;
        _lastGoals  = goals;
        _lastRailed = railed;
        BestCostText = _bestCost is { } c ? c.ToString("G4", CultureInfo.InvariantCulture) : "";
        int enabled = Goals.Count(g => g.Goal.Enabled);
        GoalsMetText = goals.Count > 0 ? $"Goals met {goals.Count(g => g.Met)}/{enabled}" : "";
        foreach (var g in Goals) g.ShowReport(goals.FirstOrDefault(r => r.Name == g.Name));
        foreach (var v in Variables)
        {
            v.ShowBest(_bestValues);
            v.ShowRailed(railed.FirstOrDefault(r => r.Key == v.Key));
        }
        NotifyRunCommands();
    }

    private void Finish(OptimizationRun run, OptimizationResult? result, DataSet? full, string? crash)
    {
        if (!ReferenceEquals(run, _run)) return;            // abandoned meanwhile
        CloseEmRow();

        if (result is null)
        {
            State = OptimizerRunState.Idle;
            RunStatusText = "";
            Problem($"The run failed: {crash}");
            _display?.Drop();
            return;
        }
        Result = result;

        switch (result.Outcome)
        {
            case OptimizationOutcome.Refused:
                State = OptimizerRunState.Idle;
                RunStatusText = "";
                Problem($"Refused: {result.Refusal?.Render() ?? result.FinishReason}");
                _display?.Drop();
                return;
            case OptimizationOutcome.Cancelled:
                State = OptimizerRunState.Idle;
                RunStatusText = "";
                StatusText = "Cancelled";
                _display?.Drop();
                return;
        }

        ShowBest(result.BestValues, result.BestCost, result.Goals, result.Railed);
        FrontRows = [.. result.Front.Select(m => new OptimizerFrontRow(m, string.Join(" · ",
            m.Goals.Select(g => $"{g.Name} {g.WorstValue.ToString("G4", CultureInfo.InvariantCulture)}"))))];
        RunStatusText = $"Iter {result.Iterations} · {result.Evaluations} evals" + PerPointText
                        + (result.Failures > 0 ? $" · {result.Failures} failed" : "")
                        + (result.Infeasible > 0 ? $" · {result.Infeasible} infeasible" : "");
        State = OptimizerRunState.Finished;

        // Every plot current: the best point, every enabled analysis, written with its provenance.
        if (full is not null && _display is { } display)
        {
            display.Publish(full, partial: false);
            display.Commit(full, result.BestValues);
        }
        else if (result.Outcome == OptimizationOutcome.NoConvergence) _display?.Drop();

        var (summary, lines) = FinishSummary(result);
        StatusText   = summary;
        StatusDetail = string.Join(Environment.NewLine, lines);
        ReportMessages?.Invoke($"Optimizer: {summary}", lines);

        if (_snapAfterStop)
        {
            _snapAfterStop = false;
            SnapAndPolishCore();
        }
    }

    /// <summary>R-to10-9: the reason, every goal met or which are not, the best cost — and, for
    /// Messages, one line per goal and every note.</summary>
    internal static (string Summary, IReadOnlyList<string> Lines) FinishSummary(OptimizationResult r)
    {
        var parts = new List<string> { Capitalize(r.FinishReason) };
        if (r.Outcome == OptimizationOutcome.NoConvergence)
            parts.Add(r.Refusal?.Render() ?? "no evaluation converged");
        else
        {
            var unmet = r.Goals.Where(g => !g.Met).Select(g => g.Name).ToList();
            parts.Add(unmet.Count == 0 ? "all goals met" : $"not met: {string.Join(", ", unmet)}");
            if (r.BestCost is { } c) parts.Add($"best cost {c.ToString("G4", CultureInfo.InvariantCulture)}");
        }
        // What the ideal stand-ins hid (brief vendorlib-4 R-vl4-3b): said where it is seen, not only in Messages.
        if (r.Snap is { Parts: > 0 } snap)
            parts.Add($"ideal parts {snap.CostBefore.ToString("G4", CultureInfo.InvariantCulture)} → real parts " +
                      snap.CostSnapped.ToString("G4", CultureInfo.InvariantCulture));
        if (r.Front.Count > 0) parts.Add($"front of {r.Front.Count}");
        if (r.Infeasible > 0) parts.Add($"{r.Infeasible} infeasible");
        if (r.Failures > 0) parts.Add($"{r.Failures} failed");

        var lines = new List<string>();
        foreach (var g in r.Goals)
        {
            string at = g.WorstAt is { } x ? $" at {g.Axis} = {AxisText(x, g.Axis)}" : "";
            lines.Add(g.Met
                ? $"{g.Name}: met (worst value {g.WorstValue.ToString("G4", CultureInfo.InvariantCulture)}{at})"
                : $"{g.Name}: not met — worst value {g.WorstValue.ToString("G4", CultureInfo.InvariantCulture)}{at}, " +
                  $"short by {g.WorstViolation.ToString("G4", CultureInfo.InvariantCulture)}");
        }
        foreach (var (k, v) in r.BestValues) lines.Add($"{k} = {v}");
        foreach (var n in r.Notes) lines.Add(n.Render());
        return (string.Join(" · ", parts), lines);
    }

    /// <summary>A point on a goal's range axis as a designer reads it: <c>0.95 GHz</c> on a frequency axis
    /// (WorstAt is base SI), the plain number on any other.</summary>
    internal static string AxisText(double x, string? axis)
    {
        if (axis is not ("freq" or "frequency") || x == 0 || !double.IsFinite(x))
            return x.ToString("G4", CultureInfo.InvariantCulture);
        (double scale, string unit) = Math.Abs(x) switch
        {
            >= 1e9 => (1e9, "GHz"),
            >= 1e6 => (1e6, "MHz"),
            >= 1e3 => (1e3, "kHz"),
            _      => (1.0, "Hz"),
        };
        return (x / scale).ToString("G4", CultureInfo.InvariantCulture) + " " + unit;
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    private static string Clock(TimeSpan t)
        => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    // ---- Pause, Resume and Stop (D16) --------------------------------------------

    /// <summary>Pause finishes the evaluations in flight, then holds the algorithm's whole state;
    /// Resume continues exactly as if never paused. One button.</summary>
    [RelayCommand(CanExecute = nameof(IsRunActive))]
    private void PauseResume()
    {
        if (_run is not { } run) return;
        if (IsPaused)
        {
            run.Resume();
            State = OptimizerRunState.Running;
            StatusText = "";
            return;
        }
        run.Pause();
        State = OptimizerRunState.Paused;
        StatusText = "Pausing…";
        _ = Task.Run(() =>
        {
            WaitHandle.WaitAny([run.Held, _cts?.Token.WaitHandle ?? new ManualResetEvent(false)]);
            PostToUi(() => { if (ReferenceEquals(run, _run) && IsPaused) StatusText = "Paused"; });
        });
    }

    /// <summary>Ends the run after the batch in flight and keeps the best point.</summary>
    [RelayCommand(CanExecute = nameof(IsRunActive))]
    private void Stop()
    {
        if (_run is not { } run) return;
        run.Stop();
        _stopAsked = true;
        State = OptimizerRunState.Running;
        StatusText = "Stopping…";
    }

    /// <summary>The focus moved to another schematic or the bench closed: the run is cancelled and
    /// whatever it published is dropped.</summary>
    private void Abandon()
    {
        _cts?.Cancel();
        _run?.Stop();
        _display?.Drop();
        CloseEmRow();
        _run = null;
        State = OptimizerRunState.Idle;
    }

    // ---- Keeping the result (R-to10-8) --------------------------------------------

    private bool CanKeep() => (IsPaused || IsFinished) && _bestValues is { Count: > 0 };

    /// <summary>Whether the best values may be WRITTEN somewhere (Lock in, Push, Send to Tuning). Not while
    /// paused with a standard-series row between its rungs — a gradient algorithm searches continuously —
    /// until Stop (or Snap and polish) puts it on them (designer report, round 20).</summary>
    private bool CanKeepValues() => CanKeep() && !(IsPaused && (_host is null ? _run?.BestOffSeries : _told?.BestOffSeries) == true);

    /// <summary>The best values as Lock in, Push and Send to Tuning write them: to the panel's digits,
    /// the figures the rows show.</summary>
    private IReadOnlyDictionary<string, string>? KeptValues()
        => _bestValues is { } values ? TuningDigits.Round(values, Digits) : null;

    /// <summary>Lock in (TO-5): the best values as a new preset, with the cost they scored.</summary>
    [RelayCommand(CanExecute = nameof(CanKeepValues))]
    private void LockIn()
    {
        if (_tuned is null || KeptValues() is not { } values) return;
        var (setup, preset) = TuningPresets.LockIn(Setup, values, UtcNow(), _bestCost);
        Execute(setup, "Lock in optimizer result");
        StatusText = $"Locked in {preset.Name}";
    }

    /// <summary>Push (TO-4 R-to4-8): the best values into the documents that own them, one undo step
    /// per document.</summary>
    [RelayCommand(CanExecute = nameof(CanKeepValues))]
    private async Task Push()
    {
        if (await ChangedSinceSent() is false) return;
        // brief-sdl-7 R-sdl7-8 — an EM-verified point is written as it was solved: rounding it to the panel's digits could
        // land it on a neighbouring geometry, which the layout check would then report as not the one EM verified.
        bool byEm = _run is { EmMode: not OptimizerEmMode.Off };
        var values = byEm ? _bestValues : KeptValues();
        if (_tuned is null || values is null || Catalog is not { } catalog) return;
        var drawn = AsDrawn(catalog, values.Keys);
        var report = TuningPush.Push(catalog, values, _tuned, SessionForDrawing ?? (_ => null));
        if (report.UndoSession(_tuned) is { } undo) EditCommitted?.Invoke(undo);
        // Reset's way back: the value each key had BEFORE the first Push of this panel, so a second Push
        // does not make the first one's result the "as drawn".
        foreach (var key in report.WrittenKeys)
            if (drawn.TryGetValue(key, out var before)) _pushedFrom.TryAdd(key, before);
        _catalog = null;
        RefreshNow();
        StatusText = report.StatusLine;
        // brief-sdl-7 R-sdl7-8: an EM-verified result is applied to the layout too, and checked against what was solved.
        // A paused EM run's best is EM-verified too (the circuit model only proposes), checked against the key so far.
        if (report.Written > 0 && byEm && _run is { } emRun
            && UpdateLayoutAfterEm?.Invoke(_tuned, Result?.BestEmKey ?? (_host is null ? emRun.BestEmKeySoFar : _told?.BestEmKey), Result?.EmSetup ?? emRun.EmSetup) is { } layout)
            StatusText = report.StatusLine + " · " + layout;
        ResetCommand.NotifyCanExecuteChanged();
    }

    /// <summary>R-em3d146-29 — the run was made somewhere else, perhaps for hours, and the design was free meanwhile: values that are not as
    /// they were when it was sent are named before they are written over. False: the user would rather not.</summary>
    private async Task<bool> ChangedSinceSent()
    {
        if (_drawnThen is not { } then || ConfirmPush is not { } ask || Catalog is not { } catalog) return true;
        var now = AsDrawn(catalog, then.Keys);
        var changed = then.Where(t => now.GetValueOrDefault(t.Key) is { } v && v != t.Value && !_pushedFrom.ContainsKey(t.Key)).Select(t => $"{t.Key} was {t.Value} and is now {now[t.Key]}").ToList();
        return changed.Count == 0 || await ask($"The schematic has changed since this run was sent: {string.Join("; ", changed)}. Push writes the run's values over {(changed.Count == 1 ? "it" : "them")}.");
    }

    /// <summary>brief-sdl-7 D10 — the last run scanned at least one variable whose layout keeps its connectivity over only
    /// part of its range.</summary>
    private bool HasNarrowConnectedRanges() => !IsRunActive && Result?.ConnectedRanges.Any(r => !r.Whole) == true;

    /// <summary>D10 — sets each such variable's min and max to its connected interval (one undo step).</summary>
    [RelayCommand(CanExecute = nameof(HasNarrowConnectedRanges))]
    private void TightenToConnected()
    {
        if (Setup is not { } current || Result is not { } r) return;
        var next = current.Clone();
        int n = 0;
        // An interval the scan found no wider than the start itself would leave nothing to vary: such a row is kept.
        foreach (var range in r.ConnectedRanges.Where(c => !c.Whole && c.Hi > c.Lo))
        {
            if (next.Variables.FirstOrDefault(e => e.Key == range.Key) is not { } entry) continue;
            entry.Min = TunableValue.Format(range.Lo, range.Unit);
            entry.Max = TunableValue.Format(range.Hi, range.Unit);
            n++;
        }
        if (n == 0) return;
        Execute(next, "Tighten bounds to the connected ranges");
        StatusText = $"Bounds of {n} value{(n == 1 ? "" : "s")} tightened to where the layout stays connected";
    }

    // Key → the value text the schematic held before this panel first pushed it (Reset puts it back).
    private readonly Dictionary<string, string> _pushedFrom = new(StringComparer.Ordinal);

    /// <summary>The schematic's own values of <paramref name="keys"/>, spelled as Push spells them.</summary>
    private static Dictionary<string, string> AsDrawn(TunableCatalog catalog, IEnumerable<string> keys)
    {
        var drawn = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            if (catalog.FindValue(key) is not { } t) continue;
            drawn[key] = t.IsVendorPart ? t.ValueText
                : t.Part is null
                ? TunableValue.Format(t.Value, t.Unit)
                : ComplexValue.Format(t.Whole, t.WholeUnit, t.Form, "G15");
        }
        return drawn;
    }

    private bool CanReset() => _tuned is not null && !IsRunActive
                               && (HasRunReadouts || _pushedFrom.Count > 0 || HasStartFrom || Result is not null);

    /// <summary>
    /// Back to the start: the values this panel pushed return to what the schematic held before (one undo
    /// step), a handed-over start point is cleared, and the run's readouts go — so the next run, with this
    /// algorithm or another, starts from the design as drawn rather than from the last run's answer.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanReset))]
    private void Reset()
    {
        if (_tuned is null || IsRunActive) return;
        string status = "Reset";
        if (_pushedFrom.Count > 0 && Catalog is { } catalog)
        {
            var report = TuningPush.Push(catalog, new Dictionary<string, string>(_pushedFrom), _tuned, SessionForDrawing ?? (_ => null));
            if (report.UndoSession(_tuned) is { } undo) EditCommitted?.Invoke(undo);
            if (report.Written > 0)
                status = $"Reset: {report.Written} value{(report.Written == 1 ? "" : "s")} back as drawn";
            _catalog = null;
        }
        _pushedFrom.Clear();
        if (HasStartFrom) ClearStartFrom();
        ClearRunReadouts();
        RefreshNow();
        StatusText = status;
        NotifyRunCommands();
    }

    /// <summary>Loads the best values into the Tuning session so the user hand-tunes from there.</summary>
    [RelayCommand(CanExecute = nameof(CanKeepValues))]
    private void SendToTuning()
    {
        if (KeptValues() is not { } values || SendToTuningTarget is null) return;
        SendToTuningTarget(values);
        StatusText = $"Sent {values.Count} value{(values.Count == 1 ? "" : "s")} to Tuning";
    }

    private bool CanSnap() => CanKeep() && _run?.Variables?.DiscreteCoordinates.Any() == true;

    /// <summary>
    /// Snap and polish (TO-8 R-to8-4) — offered when any variable is integer, stepped or preferred.
    /// While paused the run is stopped first and the snap follows its finish.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSnap))]
    private void SnapAndPolish()
    {
        if (IsPaused)
        {
            _snapAfterStop = true;
            Stop();
            return;
        }
        SnapAndPolishCore();
    }

    /// <summary>More work on a result a host made is that host's too; on one made here, this computer's.</summary>
    private HostStudy? OnTheSame(OptimizationRun run, PreparedCircuit circuit, CancellationToken ct)
        => _host is { } same && _tuned is { } tuned ? OnHost?.Invoke(tuned, AskHost(run, circuit, ct, same)) : null;

    private void SnapAndPolishCore()
    {
        if (_run is not { } run || _circuit is not { } circuit || _cts is null) return;
        if (_tuned is not null) TakingDisplay?.Invoke(_tuned);
        State = OptimizerRunState.Running;
        StatusText = "Snapping…";
        var ct = _cts.Token;
        var host = OnTheSame(run, circuit, ct);
        var from = Result;
        _task = StartBackground(() => Background(run, () => There(host, run, "snap", from) ?? Here(run, circuit, ct, () => run.SnapAndPolish(ct))));
    }

    /// <summary>With no run: the Sensitivity panel on the same schematic (brief-sens-3 R-sens3-8) — one nominal
    /// sensitivity, not two. Null leaves the button for a finished run only.</summary>
    public Action<SchematicViewModel, string?>? OpenSensitivityPanel { get; set; }

    private bool CanSensitivity() => CanKeep() || (_run is null && _tuned is not null && OpenSensitivityPanel is not null);

    /// <summary>The button's tooltip: what it does now.</summary>
    public string SensitivityTip => CanKeep() ? "Sensitivity at the best point" : "Open the Sensitivity panel";

    /// <summary>The sensitivity at the best point (TO-8 R-to8-6): each variable's share, on its row. With no run, the
    /// Sensitivity panel on this schematic.</summary>
    [RelayCommand(CanExecute = nameof(CanSensitivity))]
    private void Sensitivity()
    {
        if (!CanKeep())
        {
            if (_run is null && _tuned is { } bench) OpenSensitivityPanel?.Invoke(bench, HeaderLabel);
            return;
        }
        if (_run is not { } run || _cts is null) return;
        var ct = _cts.Token;
        StatusText = "Sensitivity…";
        var circuit = _circuit;
        var from = Result;
        var host = from is null || circuit is null ? null : OnTheSame(run, circuit, ct);
        _task = StartBackground(() =>
        {
            SensitivityReport? rep = null;
            try
            {
                rep = host is not null && _options is { } options && from is not null
                    ? host.Run<SensitivityReport, OptimizationProgress>(circuit!, options, null, null, null, null, "sensitivity", from).Result
                    : run.Sensitivity(ct: ct);
            }
            catch { }
            PostToUi(() =>
            {
                if (!ReferenceEquals(run, _run)) return;
                if (rep is null) { StatusText = "No sensitivity: the best point has no successful evaluation"; return; }
                foreach (var row in Variables)
                    row.SensitivityText = rep.Variables.FirstOrDefault(v => v.Key == row.Key) is { } s
                        ? OptimizerVariableRowViewModel.Share(s.Share) : "";
                StatusText = $"Sensitivity: {rep.Evaluations} evaluation{(rep.Evaluations == 1 ? "" : "s")}";
            });
        });
    }

    private void NotifyRunCommands()
    {
        RunCommand.NotifyCanExecuteChanged();
        PauseResumeCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        LockInCommand.NotifyCanExecuteChanged();
        PushCommand.NotifyCanExecuteChanged();
        SendToTuningCommand.NotifyCanExecuteChanged();
        SnapAndPolishCommand.NotifyCanExecuteChanged();
        TightenToConnectedCommand.NotifyCanExecuteChanged();
        SensitivityCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(SensitivityTip));
        ResetCommand.NotifyCanExecuteChanged();
    }
}
