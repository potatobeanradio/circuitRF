using System.Globalization;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Engine.Mom.LineSolver;
using CircuitRF.Render;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CircuitRF.Ui.Layout;

/// <summary>What the trace's section is drawn with.</summary>
public enum TraceCutShown { Dimensions, Electric, Magnetic }

/// <summary>
/// The cut across a trace that the strip under the layout shows: the cross-section the Impedance Analysis, or the right-click Trace
/// Impedance, solved there, with its dimensions or its field, the width that would meet the target, and the way to the Line Calculator.
/// </summary>
public sealed partial class TraceCutViewModel(LayoutEditorViewModel layout) : ObservableObject
{
    private TraceImpedanceReport? _report;
    private TraceRun? _trace;
    private int _index = -1;
    private double? _z0;
    private double _target, _tolerance;
    private CancellationTokenSource? _reading, _mapping;

    /// <summary>The section on show, or null for none.</summary>
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(OpenInLineCalculatorCommand))] private TraceSection? _section;

    /// <summary>Its field, over the part of it that was in sight when it was asked for; null until there is one.</summary>
    [ObservableProperty] private CrossSectionFieldMap? _field;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowsDimensions), nameof(ShowsElectric), nameof(ShowsMagnetic))] private TraceCutShown _shown;

    /// <summary>The field drawn with arrows along it, and coloured in dB, as in the Line Calculator.</summary>
    [ObservableProperty] private bool _fieldArrows;
    [ObservableProperty] private bool _fieldInDb;

    /// <summary>The trace, its impedance here and its size.</summary>
    [ObservableProperty] private string _readout = "";

    /// <summary>What would bring it to the target; empty within the pass band.</summary>
    [ObservableProperty] private string _fix = "";

    /// <summary>The layout has changed since this was solved.</summary>
    [ObservableProperty] private bool _isStale;

    /// <summary>The Line Calculator is being matched to the cut.</summary>
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(OpenInLineCalculatorCommand))] private bool _isMatching;

    /// <summary>Raised when the cut is another one: where it is on the layout has changed too.</summary>
    internal event Action? Moved;

    /// <summary>What was found to open: set by the view that can open a window.</summary>
    internal Action<TraceLineMatch>? OpenLine { get; set; }

    public bool ShowsDimensions => Shown == TraceCutShown.Dimensions;
    public bool ShowsElectric => Shown == TraceCutShown.Electric;
    public bool ShowsMagnetic => Shown == TraceCutShown.Magnetic;

    [RelayCommand]
    private void Show(string what)
    {
        Shown = Enum.Parse<TraceCutShown>(what);
        OnPropertyChanged(nameof(Shown));   // a toggle turns itself off when it is pressed again
    }

    partial void OnShownChanged(TraceCutShown value) { _mapping?.Cancel(); Field = null; }

    /// <summary>The middle of the cut on the layout, DBU, and the way it runs: to the right of the picture.</summary>
    internal (double X, double Y, double Ux, double Uy)? Place { get; private set; }

    /// <summary>The highest frequency the review was given; 1 GHz without one.</summary>
    internal double FrequencyHz { get; private set; } = 1e9;

    /// <summary>The reads under way.</summary>
    internal Task Reading { get; private set; } = Task.CompletedTask;
    internal Task Mapping { get; private set; } = Task.CompletedTask;

    // ── what is shown ───────────────────────────────────────────────────────────────────────────

    /// <summary>The cut that shows <paramref name="issue"/>, or the trace's own worst; false when none can be drawn.</summary>
    internal bool Show(TraceImpedanceReport report, TraceRun trace, TraceIssue? issue)
    {
        if (trace.CutOf(issue, report.TargetOf(trace)) is not { } at) return false;
        (_report, _trace) = (report, trace);
        Take(trace.Stations.ToList().IndexOf(at));
        return true;
    }

    /// <summary>It is on the cut that <see cref="Show(TraceImpedanceReport, TraceRun, TraceIssue?)"/> would go to.</summary>
    internal bool IsOn(TraceImpedanceReport report, TraceRun trace, TraceIssue? issue)
        => ReferenceEquals(_trace, trace) && _index >= 0 && trace.CutOf(issue, report.TargetOf(trace)) is { } at && ReferenceEquals(trace.Stations[_index], at);

    /// <summary>The cut a right-click solved. <paramref name="target"/> and its tolerance are the review's.</summary>
    /// <param name="turn">Takes a pad's cut the other way; null for a trace, which has one way only.</param>
    internal bool Show(TraceImpedanceResult probe, double target, double tolerancePercent, double? frequencyHz, Action? turn = null)
    {
        if (!probe.Ok || probe.Section is not { } section) return false;
        (_report, _trace, _index) = (null, null, -1);
        (_target, _tolerance, FrequencyHz) = (target, tolerancePercent, frequencyHz ?? 1e9);
        Take(section, probe.Z0Ohms, probe.Eeff, probe.CentreX, probe.CentreY, probe.CutUx, probe.CutUy, probe.Pad is { } p ? $"Pad {p.Name}".TrimEnd() + " · " : "", probe.Pad, turn);
        return true;
    }

    /// <summary>The same place in a new report: the trace that runs there now.</summary>
    internal bool Follow(TraceImpedanceReport? report)
    {
        if (report is null || Place is not { } p) return false;
        var near = report.AllTraces.Where(t => t.LayerName == Section?.Layer || t.Stations.Any(s => s.Section?.Layer == Section?.Layer))
            .SelectMany(t => t.Stations.Select((s, i) => (Trace: t, Index: i, Cut: s))).Where(c => c.Cut.Section is not null)
            .Select(c => (c.Trace, c.Index, Far: Math.Sqrt(Math.Pow(c.Cut.X - p.X, 2) + Math.Pow(c.Cut.Y - p.Y, 2)), Reach: c.Cut.Length + c.Trace.WidthMax))
            .Where(c => c.Far <= c.Reach).OrderBy(c => c.Far).FirstOrDefault();
        if (near.Trace is null) return false;
        (_report, _trace) = (report, near.Trace);
        Take(near.Index);
        return true;
    }

    /// <summary>It came from the review, and not from a right-click.</summary>
    internal bool IsOfReport => _trace is not null;

    internal void Clear()
    {
        _reading?.Cancel();
        _mapping?.Cancel();
        (_report, _trace, _index, Place, _pad, _turn) = (null, null, -1, null, null, null);
        (Section, Field, Readout, Fix) = (null, null, "", "");
        Steps();
        Moved?.Invoke();
    }

    private void Take(int index)
    {
        _index = index;
        var st = _trace!.Stations[index];
        (_target, _tolerance, FrequencyHz) = (_report!.TargetOf(_trace), _report.TolerancePercent, _report.MaxFrequencyHz ?? 1e9);
        Take(st.Section!, st.Z0, st.Eeff, st.X, st.Y, st.Ux, st.Uy, _trace.Id + " · ");
    }

    private void Take(TraceSection section, double? z0, double? eeff, double x, double y, double ux, double uy, string name, PadReading? pad = null, Action? turn = null)
    {
        (_pad, _turn) = (pad, turn);
        _reading?.Cancel();
        _mapping?.Cancel();
        var cancel = _reading = new();
        int way = TraceSection.Flips(ux, uy) ? -1 : 1;
        (Place, _z0, IsStale) = ((x, y, way * ux, way * uy), z0, layout.IsImpedanceStale && _trace is not null);
        (Field, Section, Fix) = (null, section, "");
        string said = name + (z0 is { } z ? string.Create(CultureInfo.InvariantCulture, $"{section.Z0Name} {z:0.0} Ω") : "no Z0")
            + $" · W {Length(section.WidthM)}" + (section.SpacingM is { } s ? $" · S {Length(s)}" : "")
            + (pad is not null ? $" · L {Length(pad.LengthM)}" : "") + Capacitance(section, z0, eeff, pad) + $" · {section.Configuration}";
        Readout = said;
        Steps();
        Moved?.Invoke();
        Reading = Read(section, said, cancel.Token);
    }

    // A pad's own, or a line's for each length of it. A pair has more than one to give
    private string Capacitance(TraceSection section, double? z0, double? eeff, PadReading? pad)
    {
        if (pad is not null)
            return string.Create(CultureInfo.InvariantCulture, $" · C {pad.CapacitanceF * 1e12:0.00#} pF") + (pad.WithEnds ? "" : " without its ends");
        if (section.IsPair || section.IsApart || z0 is not { } z || eeff is not { } e) return "";
        var (per, name) = PerLength;
        return string.Create(CultureInfo.InvariantCulture, $" · C {TraceSection.CapacitanceOf(z, e) * per * 1e12:0.00#} pF/{name}");
    }

    private (double Metres, string Name) PerLength => layout.DisplayUnit is LayoutUnit.Mil or LayoutUnit.Inch ? (0.0254, "in") : (1e-2, "cm");

    private string Length(double metres) => layout.FormatMicrons(TraceSection.Rounded(metres) * 1e6);

    // The width and the loss take a few solves each, so the picture does not wait for them
    private async Task Read(TraceSection section, string said, CancellationToken cancel)
    {
        var (report, trace, index, z0, target, tolerance, f, unit) = (_report, _trace, _index, _z0, _target, _tolerance, FrequencyHz, layout.DisplayUnit);
        var (per, name) = PerLength;
        bool sized = _pad is not null;   // the part it is for sets a pad's width
        try
        {
            await Task.Delay(60, cancel);   // stepping along a trace passes most of them by
            string? fix = await Task.Run(() => trace is not null ? trace.FixFor(trace.Stations[index], report!, cancel)
                : !sized && z0 is { } z && Math.Abs(z / target - 1) > tolerance / 100 ? section.SuggestWidth(target, unit, cancel).Text : null, cancel);
            cancel.ThrowIfCancellationRequested();
            Fix = fix ?? "";
            var point = await Task.Run(() => LineCalcElement.Guard(() => CrossSectionBemSolver.Solve(section.Drawing.Problem, [f], ct: cancel).Points[0]), cancel);
            cancel.ThrowIfCancellationRequested();
            Readout = said + string.Create(CultureInfo.InvariantCulture, $" · {point.AlphaTotalDbPerM * per:0.###} dB/{name} at {f / 1e9:0.###} GHz");
        }
        catch (OperationCanceledException) { }
        catch (TransmissionLineException) { }   // no loss to show for it; the impedance stands
    }

    // ── along the trace ─────────────────────────────────────────────────────────────────────────

    private int? Next(int way)
    {
        if (_trace is null) return null;
        for (int i = _index + way; i >= 0 && i < _trace.Stations.Count; i += way) if (_trace.Stations[i].Section is not null) return i;
        return null;
    }

    private void Steps() { NextCutCommand.NotifyCanExecuteChanged(); PreviousCutCommand.NotifyCanExecuteChanged(); TurnCommand.NotifyCanExecuteChanged(); }

    private PadReading? _pad;
    private Action? _turn;
    private bool CanTurn() => _turn is not null;

    /// <summary>A pad's cut the other way.</summary>
    [RelayCommand(CanExecute = nameof(CanTurn))]
    private void Turn() => _turn?.Invoke();

    private bool CanNext() => Next(1) is not null;
    private bool CanPrevious() => Next(-1) is not null;

    [RelayCommand(CanExecute = nameof(CanNext))]
    private void NextCut() { if (Next(1) is { } i) Take(i); }

    [RelayCommand(CanExecute = nameof(CanPrevious))]
    private void PreviousCut() { if (Next(-1) is { } i) Take(i); }

    // ── its field ───────────────────────────────────────────────────────────────────────────────

    /// <summary>Solves the field over <paramref name="view"/>, for a drawing this large. The one before stays until this one is there.</summary>
    internal void WantField(LineDrawingView view, double width, double height, int wait)
    {
        _mapping?.Cancel();
        if (Section is not { } section || ShowsDimensions) return;
        var cancel = _mapping = new();
        Mapping = Map(section, view, LineCrossSectionRenderer.FieldGrid(section.Drawing, width, height), ShowsMagnetic, wait, cancel.Token);
    }

    private async Task Map(TraceSection section, LineDrawingView view, (int, int) grid, bool magnetic, int wait, CancellationToken cancel)
    {
        try
        {
            if (wait > 0) await Task.Delay(wait, cancel);
            double f = FrequencyHz;
            var map = await Task.Run(() => LineCrossSectionRenderer.FieldMap(section.Drawing, f, magnetic, ct: cancel, grid: grid, view: view), cancel);
            cancel.ThrowIfCancellationRequested();
            Field = map;
        }
        catch (OperationCanceledException) { }
        catch (TransmissionLineException e) { layout.ReportError($"No field for this cut: {e.Message}"); }
    }

    // ── the Line Calculator ─────────────────────────────────────────────────────────────────────

    private bool CanOpenInLineCalculator() => Section is not null && !IsMatching;

    [RelayCommand(CanExecute = nameof(CanOpenInLineCalculator))]
    private async Task OpenInLineCalculator()
    {
        if (Section is not { } section) return;
        IsMatching = true;
        try
        {
            var (z0, f) = (_z0, FrequencyHz);
            var (match, why) = await Task.Run(() => (z0 ?? section.SolveOhms()) is { } z ? TraceLineMatch.Of(section, z, f) : (null, "This cut has no impedance."));
            if (match is not null) OpenLine?.Invoke(match);
            else layout.ReportError(why!);
        }
        finally { IsMatching = false; }
    }
}
