using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.SideView;
using CircuitRF.Engine.Em3d;
using CircuitRF.WBond;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CircuitRF.Ui.Layout;

/// <summary>How tall heights are drawn in the side view, against lengths. Auto fills the pane.</summary>
public sealed record SideHeightScale(string Text, double? Times)
{
    public static IReadOnlyList<SideHeightScale> All { get; } = [new("Auto", null), new("1:1", 1), new("× 2", 2), new("× 5", 5), new("× 10", 10)];
    public override string ToString() => Text;
}

/// <summary>
/// The Side View under the layout: a cut through it, showing dies, bumps, fills and bond wires at their heights. The layout is read in the
/// background and once for each change to it; the cut then only looks at what was read, so it follows a drag.
/// </summary>
public sealed partial class LayoutEditorViewModel
{
    /// <summary>Whether it is open. Session state, as the Layers list's is; where it cuts is in the layout.</summary>
    [ObservableProperty] private bool _showSideView;

    [RelayCommand]
    private void ToggleSideView() => ShowSideView = !ShowSideView;

    partial void OnShowSideViewChanged(bool value)
    {
        if (value) RefreshSideView();
        else SideCutArmed = false;
        // The next time it opens as the side view again, unless a section is asked for
        if (!value) SideShowsTrace = false;
        ShowTraceSectionCommand.NotifyCanExecuteChanged();
    }

    // ── a trace's section in its place ───────────────────────────────────────

    /// <summary>The strip shows the cut across a trace, and not the cut through the layout.</summary>
    [ObservableProperty] private bool _sideShowsTrace;

    /// <summary>The cut across a trace it can show.</summary>
    internal TraceCutViewModel TraceCut
    {
        get
        {
            if (_traceCut is null) (_traceCut = new(this)).Moved += ShowTraceSectionCommand.NotifyCanExecuteChanged;
            return _traceCut;
        }
    }
    private TraceCutViewModel? _traceCut;

    partial void OnSideShowsTraceChanged(bool value)
    {
        SideCutArmed = false;
        if (!value && ShowSideView) RefreshSideView();
        SideCutChanged();
        ShowTraceSectionCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void ShowLayoutCut() { SideShowsTrace = false; OnPropertyChanged(nameof(SideShowsTrace)); }

    [RelayCommand]
    private void ShowTraceCut()
    {
        if (TraceCut.Section is null && !ShowTraceOfReport())
        {
            // Nothing to show yet: the panel is where to get it, and the strip says so
            OpenImpedancePanel?.Invoke();
            SideShowsTrace = Technology is not null;
        }
        else SideShowsTrace = true;
        OnPropertyChanged(nameof(SideShowsTrace));
        OnPropertyChanged(nameof(NoTraceText));
    }

    /// <summary>Shows and focuses the Impedance panel for this layout.</summary>
    internal Action? OpenImpedancePanel { get; set; }

    /// <summary>What the strip says in place of a section, empty while it has one.</summary>
    public string NoTraceText => TraceCut.Section is not null ? ""
        : ImpedanceReport is null ? "Right-click a trace or a pad, or run the Impedance Analysis." : "This run has no trace to show.";

    /// <summary>Takes the selected trace, or the one furthest out.</summary>
    private bool ShowTraceOfReport()
    {
        if (ImpedanceReport is not { } report) return false;
        if (_impedanceSelectedTrace is { } selected && TraceCut.Show(report, selected, _impedanceSelectedIssue)) return true;
        return report.AllTraces.OrderByDescending(t => t.Verdict == TraceVerdict.Fail ? 2 : t.Verdict == TraceVerdict.Warning ? 1 : 0)
            .ThenByDescending(t => t.CutOf(null, report.TargetOf(t))?.Z0 is { } z ? Math.Abs(TraceImpedanceReport.Off(z, report.TargetOf(t))) : -1)
            .Any(t => TraceCut.Show(report, t, null));
    }

    /// <summary>How tall the user dragged it, or null for a third of the tab. Saved with the Layers list's width.</summary>
    [ObservableProperty] private double? _sideViewHeight;

    public const double MinSideViewHeight = 110;

    /// <summary>The end of a drag, or a double-click back to the default.</summary>
    internal void CommitSideViewHeight(double? height)
    {
        SideViewHeight = height;
        LayerViewChanged?.Invoke(this);
    }

    [ObservableProperty] private SideHeightScale _sideHeightScale = SideHeightScale.All[0];

    // ── What the layout holds ────────────────────────────────────────────────

    /// <summary>The layout as last read, or null before the first time.</summary>
    [ObservableProperty] private LayoutSideView? _sideView;

    /// <summary>What to say in place of a picture, or null.</summary>
    [ObservableProperty] private string? _sideViewMessage;

    private CancellationTokenSource? _sideViewRead;
    private bool _sideViewStale = true;

    /// <summary>The read under way.</summary>
    internal Task SideViewRead { get; private set; } = Task.CompletedTask;

    /// <summary>The layout, its technology or its wires changed.</summary>
    private void SideViewChanged()
    {
        _sideViewStale = true;
        if (ShowSideView) RefreshSideView();
    }

    private void RefreshSideView()
    {
        if (!_sideViewStale || SideShowsTrace) return;   // a trace's section needs none of it
        _sideViewRead?.Cancel();
        _sideViewRead = new();
        SideViewRead = ReadSideViewAsync(SideViewRead, _sideViewRead.Token);
    }

    private async Task ReadSideViewAsync(Task before, CancellationToken cancel)
    {
        if (SideView is null) SideViewMessage = "Reading the layout…";
        try
        {
            // A drag or a run of edits is read once, when it stops.
            if (SideView is not null) await Task.Delay(200, cancel);
            // One at a time: a read that was given up still has to reach a place to stop.
            await before;
            cancel.ThrowIfCancellationRequested();
            string text = LayoutPersistence.Serialize(Model);
            string? wires = WireDesign is { } w && w.AllWires().Any() ? WBondIo.Write(w) : null;
            var tech = Technology;
            string path = CurrentLayoutPath is { Length: > 0 } p ? p : Path.Combine(Path.GetTempPath(), "unsaved.clay");
            string? cws = WorkspaceRootDir is { Length: > 0 } root ? Path.Combine(root, ".cws") : SourceWorkspaceCwsPath;
            var reading = Task.Run(() => LayoutSideView.Build(path, LayoutPersistence.Deserialize(text), wires is null ? new WBondDesign() : WBondIo.Read(wires), cws, tech, cancel), cancel);
            // A large layout takes seconds: the picture still there is of the layout as it was.
            if (await Task.WhenAny(reading, Task.Delay(1000, cancel)) != reading) SideViewMessage = "Reading the layout…";
            var read = await reading;
            cancel.ThrowIfCancellationRequested();
            _sideViewStale = false;
            SideView = read;
            SideViewMessage = read.Refusal;
        }
        catch (OperationCanceledException) { return; }
        catch (Exception e)
        {
            SideView = null;
            SideViewMessage = $"The side view cannot be drawn: {e.Message}";
        }
        SideCutChanged();
    }

    // ── Where it is cut ──────────────────────────────────────────────────────

    /// <summary>Raised when the cut, or what it meets, changed.</summary>
    internal event Action? SideCutMoved;

    private double MetresPerDbu => 1e-6 / Model.DbuPerMicron;

    /// <summary>The cut on the layout, or null while there is nothing to cut.</summary>
    internal SideCut? SideCutNow
    {
        get
        {
            if (SideView is not { Refusal: null } side) return null;
            double m = MetresPerDbu;
            return Model.SideCut switch
            {
                { Y: { } y } => side.AlongX(y * m),
                { X: { } x } => side.AlongY(x * m),
                { Line: [var x0, var y0, var x1, var y1] } when x0 != x1 || y0 != y1 => new SideCut(new(x0 * m, y0 * m), new(x1 * m, y1 * m)),
                _ => _sideCutDefault ??= OnGrid(side, side.DefaultCut()),
            };
        }
    }

    private SideCut? _sideCutDefault;

    // On the snap grid where that meets as many bumps and wires, so its position reads as the layout's own do.
    private SideCut OnGrid(LayoutSideView side, SideCut cut)
    {
        double snap = Math.Max(1, SnapDbu) * MetresPerDbu;
        var near = cut.IsHorizontal ? side.AlongX(Math.Round(cut.From.Y / snap) * snap) : side.AlongY(Math.Round(cut.From.X / snap) * snap);
        return Met(near) >= Met(cut) ? near : cut;

        int Met(SideCut c) => side.At(c).Count(p => !p.Beyond && p.Item.Kind is SideViewKind.Bump or SideViewKind.Wire);
    }

    partial void OnSideViewChanged(LayoutSideView? value) => _sideCutDefault = null;

    /// <summary>Moves the cut. It is kept in the layout, so the layout is changed when the move ends (<paramref name="done"/>).</summary>
    internal void MoveSideCut(LayoutSideCut? cut, bool done = true)
    {
        bool moved = !Same(cut, Model.SideCut);
        Model.SideCut = cut;
        _sideCutTouched |= moved;
        if (done && _sideCutTouched)
        {
            _sideCutTouched = false;
            MarkBookkeepingDirty();
        }
        if (moved || done) SideCutChanged();

        static bool Same(LayoutSideCut? a, LayoutSideCut? b)
            => a?.X == b?.X && a?.Y == b?.Y && (a?.Line ?? []).SequenceEqual(b?.Line ?? []);
    }

    private bool _sideCutTouched;

    private void SideCutChanged()
    {
        OnPropertyChanged(nameof(IsSideCutAlongX));
        OnPropertyChanged(nameof(IsSideCutAlongY));
        OnPropertyChanged(nameof(IsSideCutDrawn));
        OnPropertyChanged(nameof(SideCutAxisText));
        OnPropertyChanged(nameof(SideCutPositionText));
        SideCutMoved?.Invoke();
    }

    /// <summary>The next drag on the layout draws the cut.</summary>
    [ObservableProperty] private bool _sideCutArmed;

    partial void OnSideCutArmedChanged(bool value) => SideCutChanged();

    public bool IsSideCutAlongX => !SideCutArmed && Model.SideCut?.Line is null && SideCutNow is { IsHorizontal: true };
    public bool IsSideCutAlongY => !SideCutArmed && Model.SideCut?.Line is null && SideCutNow is { IsVertical: true };
    public bool IsSideCutDrawn => SideCutArmed || Model.SideCut?.Line is not null;

    /// <summary>Cuts along x, or along y, where that meets the most bumps.</summary>
    [RelayCommand]
    private void CutAlong(string axis)
    {
        SideCutArmed = false;
        if (SideView is not { Refusal: null } side || (axis == "x" ? IsSideCutAlongX : IsSideCutAlongY)) { SideCutChanged(); return; }
        var cut = OnGrid(side, side.DefaultCut(axis == "x"));
        MoveSideCut(axis == "x" ? new() { Y = ToDbu(cut.From.Y) } : new() { X = ToDbu(cut.From.X) });
    }

    [RelayCommand]
    private void DrawSideCut() => SideCutArmed = !SideCutArmed;

    internal long ToDbu(double metres) => (long)Math.Round(metres / MetresPerDbu);

    public string SideCutAxisText => IsSideCutAlongX ? "at Y" : IsSideCutAlongY ? "at X" : "";

    /// <summary>Where a cut along x or y is, in the layout's unit. Emptied, the cut goes back to the most bumps.</summary>
    public string SideCutPositionText
        => SideCutNow is not { } cut || !IsSideCutAlongX && !IsSideCutAlongY ? ""
           : $"{LayoutUnits.Format(ToDbu(cut.IsHorizontal ? cut.From.Y : cut.From.X), DisplayUnit, Model.DbuPerMicron)} {LayoutUnits.Suffix(DisplayUnit)}";

    internal void CommitSideCutPosition(string? text)
    {
        bool y = IsSideCutAlongX;
        if (string.IsNullOrWhiteSpace(text)) MoveSideCut(null);
        else if ((y || IsSideCutAlongY) && LayoutUnits.TryParse(text, DisplayUnit, Model.DbuPerMicron, out long at) && text.Trim() != SideCutPositionText)
            MoveSideCut(y ? new() { Y = at } : new() { X = at });
        else SideCutChanged();
    }
}
