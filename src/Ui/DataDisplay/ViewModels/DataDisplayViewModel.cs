// ================================================================
//  DataDisplayViewModel.cs
// ================================================================

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RfCore;
using SkiaSharp;
using CircuitRF.Ui.DataDisplay;
using CircuitRF.Ui.Theming;

namespace CircuitRF.Ui.DataDisplay.ViewModels;

public enum AnnotationTool { None, Text, Line, Box, Oval }

public partial class DataDisplayViewModel : ViewModelBase, IDisposable
{
    // ---- Undo / Redo ------------------------------------------------
    // One manager per tab — each tab has its own independent undo history.

    public UndoRedoManager UndoRedo { get; } = new();

    // ---- ContentChanged — fired when the saved config may have changed ----
    // Consumers (DisplayWindowViewModel) recompute HasUnsavedChanges() on this.
    // Two channels drive it: undo edits (via UndoRedo.StateChanged) and
    // inspector/redraw edits (via container PlotNeedsRedraw).

    public event EventHandler? ContentChanged;

    // Every content change is first offered to the edit recorder (DataDisplayViewModel.EditHistory.cs),
    // which turns a change no command made into an undo step.
    private void RaiseContentChanged()
    {
        CheckpointEdits();
        ContentChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnContainerRedraw(object? s, EventArgs e)
    {
        // New data for the same traces is not an edit: take it as the plot's checkpoint.
        if (e is DataRefreshEventArgs && s is PlotContainerViewModel c && _editCheckpoint.ContainsKey(c))
            _editCheckpoint[c] = SavedFormOf(c);
        if (s is PlotContainerViewModel container) RefreshMarkerTable(container);
        RaiseContentChanged();
    }

    private void OnPlotsCollectionChanged(object? s, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null)
            foreach (PlotContainerViewModel c in e.NewItems) c.PlotNeedsRedraw += OnContainerRedraw;
        if (e.OldItems is not null)
            foreach (PlotContainerViewModel c in e.OldItems) c.PlotNeedsRedraw -= OnContainerRedraw;
        // A plot arriving or leaving is a command's business (add, remove, paste), never a recorded edit:
        // the arriving one starts from the form it arrives in.
        if (e.NewItems is not null)
            foreach (PlotContainerViewModel c in e.NewItems) _editCheckpoint[c] = SavedFormOf(c);
        if (e.OldItems is not null)
            foreach (PlotContainerViewModel c in e.OldItems) _editCheckpoint.Remove(c);
        if (e.Action == NotifyCollectionChangedAction.Reset) RebaseEditHistory();
        RaiseContentChanged();
    }

    // ---- Collections ------------------------------------------------

    private readonly ObservableCollection<PlotContainerViewModel> _plots = new();
    public  ObservableCollection<PlotContainerViewModel> Plots => _plots;

    private readonly ObservableCollection<CanvasAnnotation> _annotations = new();
    public ReadOnlyObservableCollection<CanvasAnnotation> Annotations { get; }

    internal void AddAnnotation(CanvasAnnotation annotation)
        => UndoRedo.Do(new AddAnnotationCommand(this, _annotations.Count, annotation));

    internal void InsertAnnotation(int index, CanvasAnnotation annotation) => _annotations.Insert(index, annotation);

    internal void RemoveAnnotation(int index)
    {
        if (SelectedAnnotationIndex == index) SetAnnotationSelection(-1);
        else if (SelectedAnnotationIndex > index) SelectedAnnotationIndex--;
        _annotations.RemoveAt(index);
    }

    internal int SelectedAnnotationIndex { get; private set; } = -1;
    public bool AllAnnotationsSelected { get; private set; }
    public CanvasAnnotation? SelectedAnnotation => SelectedAnnotationIndex >= 0
        && SelectedAnnotationIndex < _annotations.Count ? _annotations[SelectedAnnotationIndex] : null;

    internal void SelectAnnotation(int index)
    {
        if (index == SelectedAnnotationIndex && !AllAnnotationsSelected) return;
        if (index >= 0) DeselectAll();
        SetAnnotationSelection(index);
    }

    private void SetAnnotationSelection(int index)
    {
        if (SelectedAnnotationIndex == index && !AllAnnotationsSelected) return;
        AllAnnotationsSelected = false;
        SelectedAnnotationIndex = index;
        OnPropertyChanged(nameof(SelectedAnnotation));
        OnPropertyChanged(nameof(HasAnySelection));
        SelectionChanged?.Invoke();
    }

    /// <summary>Raised when what is selected has settled — after a click, Select All, or a marquee's release, never
    /// on each step of a marquee.</summary>
    public event Action? SelectionChanged;

    internal void EditAnnotation(int index, CanvasAnnotation annotation)
    {
        if (index < 0 || index >= _annotations.Count || _annotations[index] == annotation) return;
        UndoRedo.Do(new EditAnnotationCommand(this, index, _annotations[index], annotation));
    }

    internal void ReplaceAnnotation(int index, CanvasAnnotation annotation)
    {
        _annotations[index] = annotation;
        if (SelectedAnnotationIndex == index) OnPropertyChanged(nameof(SelectedAnnotation));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TextToolArmed), nameof(LineToolArmed), nameof(BoxToolArmed), nameof(OvalToolArmed))]
    private AnnotationTool _drawingTool;

    [ObservableProperty]
    private bool _markerToolArmed;

    public MarkerFunction MarkerToolFunction { get; private set; }

    public void ArmMarkerTool(MarkerFunction function = MarkerFunction.Normal)
    {
        DrawingTool = AnnotationTool.None;
        DisarmZoomBox();
        MarkerToolFunction = function;
        MarkerToolArmed = true;
    }

    public bool DisarmMarkerTool()
    {
        if (!MarkerToolArmed) return false;
        MarkerToolArmed = false;
        return true;
    }

    /// <summary>
    /// Escape's first press: every armed tool off at once — the marker tool, a drawing tool and the magnifier. True when
    /// anything WAS armed, which is what makes the next Escape drop the selection instead.
    /// </summary>
    public bool DisarmAllTools()
    {
        bool any = DisarmMarkerTool();
        if (DrawingTool != AnnotationTool.None) { DrawingTool = AnnotationTool.None; any = true; }
        return DisarmZoomBox() | any;
    }

    /// <summary>True while any tool is armed — marker, drawing or magnifier: the canvas AND every plot on it show a
    /// crosshair for as long as it is.</summary>
    public bool AnyToolArmed => MarkerToolArmed || ZoomBoxArmed || DrawingTool != AnnotationTool.None;

    public bool TextToolArmed => DrawingTool == AnnotationTool.Text;
    public bool LineToolArmed => DrawingTool == AnnotationTool.Line;
    public bool BoxToolArmed => DrawingTool == AnnotationTool.Box;
    public bool OvalToolArmed => DrawingTool == AnnotationTool.Oval;

    [RelayCommand] private void ToggleTextTool() => ToggleAnnotationTool(AnnotationTool.Text);
    [RelayCommand] private void ToggleLineTool() => ToggleAnnotationTool(AnnotationTool.Line);
    [RelayCommand] private void ToggleBoxTool() => ToggleAnnotationTool(AnnotationTool.Box);
    [RelayCommand] private void ToggleOvalTool() => ToggleAnnotationTool(AnnotationTool.Oval);

    public AnnotationInspectorViewModel AnnotationInspector { get; }

    private void ToggleAnnotationTool(AnnotationTool tool)
    {
        DisarmZoomBox();
        MarkerToolArmed = false;
        DrawingTool = DrawingTool == tool ? AnnotationTool.None : tool;
    }

    private readonly ObservableCollection<MarkerInfoBoxViewModel> _markerInfoBoxes = new();
    public  ObservableCollection<MarkerInfoBoxViewModel> MarkerInfoBoxes => _markerInfoBoxes;

    /// <summary>The plots' floating legends (<see cref="LegendPlacement.Floating"/>) — boxes on the canvas beside the info
    /// boxes, and selected, dragged and moved with them.</summary>
    private readonly ObservableCollection<LegendBoxViewModel> _legendBoxes = new();
    public  ObservableCollection<LegendBoxViewModel> LegendBoxes => _legendBoxes;

    private readonly ObservableCollection<MarkerTableViewModel> _markerTables = new();
    public ObservableCollection<MarkerTableViewModel> MarkerTables => _markerTables;

    /// <summary>Every box on the canvas: the info boxes and the floating legends.</summary>
    private IEnumerable<CanvasBoxViewModel> Boxes => _markerInfoBoxes.Concat<CanvasBoxViewModel>(_legendBoxes).Concat(_markerTables);

    // ---- Selection --------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveInspector))]
    [NotifyPropertyChangedFor(nameof(HasSingleSelection))]
    private PlotContainerViewModel? _singleSelectedPlot;

    public PlotInspectorViewModel? ActiveInspector    => SingleSelectedPlot?.Inspector;
    public bool                    HasSingleSelection => SingleSelectedPlot is not null;

    /// <summary>
    /// True when any plot container OR any marker info box is currently selected.
    /// Used to gate the Delete command and similar multi-select operations.
    /// </summary>
    public bool HasAnySelection =>
        SelectedAnnotation is not null || AllAnnotationsSelected && _annotations.Count > 0
        || _plots.Any(p => p.IsSelected || p.IsLegendSelected) || Boxes.Any(m => m.IsSelected)
        || _controls.Any(c => c.IsSelected);

    /// <summary>The selected marker tables, marker boxes and floating legends whose plot is not selected: what a copy
    /// carries on its own. A marker box hidden under its plot's table is not on the canvas to copy.</summary>
    internal IReadOnlyList<CanvasBoxViewModel> SelectedPartsWithoutTheirPlot()
        => Boxes.Where(b => b.IsSelected && !b.Container.IsSelected && b is not MarkerInfoBoxViewModel { IsBoxVisible: false })
                .ToList();

    /// <summary>True when at least one marker InfoBox is selected.</summary>
    public bool HasSelectedInfoBoxes => _markerInfoBoxes.Any(m => m.IsSelected);


    // ---- Zoom / view offset -----------------------------------------

    private double _zoomLevel   = 1.0;
    private double _viewOffsetX = 0.0;
    private double _viewOffsetY = 0.0;

    public double ZoomLevel
    {
        get => _zoomLevel;
        set { if (SetProperty(ref _zoomLevel, value)) PropagateViewProperties(); }
    }

    public double ViewOffsetX
    {
        get => _viewOffsetX;
        set { if (SetProperty(ref _viewOffsetX, value)) PropagateViewProperties(); }
    }

    public double ViewOffsetY
    {
        get => _viewOffsetY;
        set { if (SetProperty(ref _viewOffsetY, value)) PropagateViewProperties(); }
    }

    private void PropagateViewProperties()
    {
        foreach (var p in _plots) p.NotifyViewProperties();
        foreach (var m in Boxes)  m.NotifyViewProperties();
        foreach (var c in _controls) c.NotifyViewProperties();
    }

    /// <summary>
    /// Returns the DataDisplay canvas size in screen pixels (W, H). Injected by
    /// DisplayWindowViewModel (which owns the view's GetCanvasSize action) so new-plot
    /// placement can reason about the visible viewport. Null when not wired (tests / headless);
    /// placement then falls back to a simple cascade.
    /// </summary>
    public Func<(double W, double H)>? CanvasSizeProvider { get; set; }

    // ---- Marker info-box management ---------------------------------

    /// <summary>
    /// Called by PlotContainerViewModel when its PlotControl fires PlotChanged
    /// (marker added/removed, trace changed, etc.).  Rebuilds the overlay info
    /// boxes that belong to <paramref name="container"/>.
    /// </summary>
    public void OnContainerPlotChanged(PlotContainerViewModel container)
    {
        RebuildMarkerInfoBoxesForContainer(container);
        RebuildMarkerTable(container);
        // A marker added, removed, re-pointed or dropped after a drag: its dependents follow (brief-ddl-2).
        RequestLinkFollow(released: true);
    }

    // ---- Links (brief-ddl-2) ----------------------------------------------------------------------

    /// <summary>Set by the owning window: re-resolve the display's links on the next frame — coalesced, so a drag's
    /// many moves in one frame resolve once (R-ddl2-3). <c>announce</c> names newly frozen dependents in Messages.</summary>
    internal Action<bool, bool>? LinkFollowRequested { get; set; }

    /// <summary>Set by the owning window: re-resolve now, after a link on <c>editing</c> was made or changed.</summary>
    internal Action<PlotContainerViewModel>? LinkFollowNow { get; set; }

    /// <summary>Set by the owning window: every display of the document, for a marker's <b>Link plots ▸</b>.</summary>
    internal Func<IReadOnlyList<DataDisplayViewModel>>? DocumentDisplaysProvider { get; set; }

    internal IReadOnlyList<(string Label, bool IsLinked, Action Toggle)> LinkTargetsFor(Marker marker)
    {
        var doc = CurrentLinkDocument();
        var displays = DocumentDisplaysProvider?.Invoke() ?? [this];
        var site = doc.Markers().Where(m => ReferenceEquals(m.Marker, marker)).Select(m => (LinkDocument.MarkerSite?)m).FirstOrDefault();
        if (site is not { } at) return [];
        string id = marker.Id.ToString("D");
        var list = new List<(string, bool, Action)>();
        foreach (var t in LinkCatalog.TargetsFor(doc, at, new LibraryDataSources(Library)))
        {
            var target = t;
            list.Add((t.Label, t.IsLinked, () =>
            {
                string axis = target.Consumer.Slice![target.SliceIndex].AxisName;
                var row = displays.SelectMany(d => d.Plots).SelectMany(c => c.Inspector.Traces)
                                  .FirstOrDefault(vm => ReferenceEquals(vm.Trace, target.Consumer))
                                  ?.AxisRoles.FirstOrDefault(r => r.AxisName == axis);
                if (target.IsLinked) row?.SetLink(null, null);
                else                 row?.SetLink(id, marker.Name);
            }));
        }
        return list;
    }

    /// <summary>The markers <paramref name="marker"/> can sit at the frequency of; null when it is not on a frequency
    /// sweep (discussion #125).</summary>
    internal IReadOnlyList<FrequencySource>? FrequencySourcesFor(Marker marker)
        => MarkerFollow.SourcesFor(CurrentLinkDocument(), marker);

    /// <summary>
    /// <paramref name="marker"/> sits at the frequency of the marker <paramref name="leaderId"/> from now on; null, it stays
    /// where it is and follows none. One undo step, the move to the leader included.
    /// </summary>
    internal void SetSameFrequencyAs(Marker marker, PlotContainerViewModel container, string? leaderId)
    {
        if (string.Equals(marker.FreqFrom, leaderId, StringComparison.OrdinalIgnoreCase)) return;
        CheckpointEdits();   // anything edited before this is its own step
        if (marker.Function is MarkerFunction.Minimum or MarkerFunction.Maximum
            && container.PlotVM.Plot.Traces.FirstOrDefault(t => t.Markers.Contains(marker)) is { } trace
            && container.PlotVM.Plot.ResolveMarker(trace, marker) is { Unavailable: false } shown)
        {
            // It has one place to be, and it is the leader's now; with the leader gone it stays where its peak was.
            (marker.Freq, marker.PositionStatic, marker.Function) = (shown.Freq, shown.PositionStatic, MarkerFunction.Normal);
        }
        marker.StopFollowing();
        marker.FreqFrom = leaderId;
        FollowLinksNow(container);
        container.FindMarkerInfoBoxVm(marker)?.RefreshAfterMove();
        RefreshMarkerTable(container);
        container.RequestPlotRedraw();   // a saved change: undoable, and dirty
    }

    /// <summary>A plot's window moved: a Minimum or Maximum marker on it may sit elsewhere now, and whatever is at its
    /// frequency goes with it.</summary>
    internal void FollowExtremaOn(PlotContainerViewModel container)
    {
        if (container.PlotVM.Plot.Traces.SelectMany(t => t.Markers)
                     .Any(m => m.Function is MarkerFunction.Minimum or MarkerFunction.Maximum)
            && CurrentLinkDocument().Markers().Any(s => s.Marker.FreqFrom is not null))
            RequestLinkFollow(released: false);
    }

    internal void RequestLinkFollow(bool released = true, bool announce = false)
    {
        if (LinkFollowRequested is { } request) request(released, announce);
        else if (LinkDocumentProvider is null) LocalFollow(null);
    }

    internal void FollowLinksNow(PlotContainerViewModel editing)
    {
        if (LinkFollowNow is { } now) now(editing);
        else LocalFollow(editing);
    }

    /// <summary>A display with no window around it (a test, a tool's own plots) follows its own links at once.</summary>
    private void LocalFollow(PlotContainerViewModel? editing)
    {
        if (_localFollowing) return;
        _localFollowing = true;
        try
        {
            var doc   = CurrentLinkDocument();
            var moved = LinkResolve.Resolve(doc, new LibraryDataSources(Library));
            RedrawReadouts();
            if (moved.Count > 0) AfterLinksFollowed(moved, editing);
            AfterMarkersFollowed(doc.FollowedMarkers, editing);
        }
        finally { _localFollowing = false; }
    }

    private bool _localFollowing;

    /// <summary>
    /// What a re-resolution leaves to the tab: the consumers' cards, plots and labels show the new case, and their
    /// saved forms are taken as the edit checkpoint — a dependent is derived and records nothing (R-ddl2-6). The plot
    /// being edited is the exception: its change IS the undo step. Returns the containers touched.
    /// </summary>
    internal List<PlotContainerViewModel> AfterLinksFollowed(IReadOnlyCollection<Trace> resolved, PlotContainerViewModel? editing)
    {
        var touched = _plots.Where(c => c.PlotVM.Plot.Traces.Any(resolved.Contains)).ToList();
        // FIRST: a redraw reports a content change, and the edit recorder would take the new index for an edit.
        foreach (var c in touched)
            if (!ReferenceEquals(c, editing) && _editCheckpoint.ContainsKey(c)) _editCheckpoint[c] = SavedFormOf(c);
        foreach (var c in touched)
        {
            foreach (var vm in c.Inspector.Traces)
                if (resolved.Contains(vm.Trace)) vm.OnLinksFollowed();
            c.UpdateLabelStrips();
            RebuildLegendBoxForContainer(c);
            RefreshMarkerTable(c);
            // A followed trace's label changes ("Pout @ m1 (gridPoint 17)"), and a marker box sized for the old one
            // would cut the new one off: each is measured again, in place, so a focused box keeps its focus.
            foreach (var box in _markerInfoBoxes.Where(b => b.Container == c)) box.RefreshAfterMove();
            c.RequestPlotRedraw();
        }
        return touched;
    }

    /// <summary>
    /// Markers a link pass moved to their leader's frequency (<see cref="MarkerFollow"/>): their boxes, table and glyphs
    /// show the new place, and the edit checkpoint takes <b>those markers alone</b>. Taking the whole plot, as a followed
    /// trace does, would take the leader's own move with it when both are on one plot, and that drag could not be undone.
    /// The plot being edited is the exception: the move is part of its step.
    /// </summary>
    internal void AfterMarkersFollowed(IReadOnlyCollection<LinkDocument.MarkerSite> followed, PlotContainerViewModel? editing)
    {
        if (followed.Count == 0) return;
        foreach (var c in _plots)
        {
            var mine = followed.Where(s => ReferenceEquals(s.Plot, c.PlotVM.Plot)).Select(s => s.Marker).ToList();
            if (mine.Count == 0) continue;
            // FIRST, as in AfterLinksFollowed: a redraw reports a content change.
            if (!ReferenceEquals(c, editing)) CheckpointFollowedMarkers(c, mine);
            foreach (var box in _markerInfoBoxes.Where(b => b.Container == c)) box.RefreshAfterMove();
            RefreshMarkerTable(c);
            c.RequestPlotRedraw();
        }
    }

    /// <summary>
    /// Records a change to one plot's axis windows — a pan, a wheel zoom, an Autoscale — as an undo
    /// entry, which is also what marks the document dirty (<c>UndoRedo.StateChanged</c> is wired to
    /// <see cref="RaiseContentChanged"/>). No-op when nothing actually moved, so a click that never
    /// became a drag leaves no history behind.
    /// </summary>
    /// <param name="oldWindow">The primary window as it was before the gesture began.</param>
    /// <param name="oldSecondary">The secondary window as it was before the gesture began.</param>
    /// <param name="coalesce">
    /// True for a REPEATED gesture with no natural end — the wheel. It extends the entry already on
    /// top of the stack when that entry belongs to this same plot, so a run of notches undoes in one
    /// step instead of ten. A pan passes false: pointer-release ends it, so one drag is one entry.
    /// </param>
    internal void PushAxesWindowChange(
        PlotContainerViewModel container,
        PlotRect oldWindow, PlotRect oldSecondary,
        bool coalesce = false)
        => PushAxesWindowChange(container,
               container.PlotVM.Plot.Axes.Ranges with { Window = oldWindow, WindowSecondary = oldSecondary }, coalesce);

    /// <summary><inheritdoc cref="PushAxesWindowChange(PlotContainerViewModel, PlotRect, PlotRect, bool)"/></summary>
    internal void PushAxesWindowChange(PlotContainerViewModel container, AxesRanges before, bool coalesce = false)
    {
        var axes = container.PlotVM.Plot.Axes;
        if (axes.Ranges == before) return;

        // top.Coalescable is what stops a run from swallowing whatever preceded it: an entry is
        // only extendable if a repeated gesture created it. A pan's entry is closed on push.
        if (coalesce && UndoRedo.Top is AxesWindowCommand { Coalescable: true } top
                     && top.Container == container)
        {
            top.ExtendTo(axes.Ranges);
            // The entry it extends is the undo step for this change too, so it is not an edit to record.
            RebaseEditHistory();
            RaiseContentChanged();
            return;
        }

        UndoRedo.Push(new AxesWindowCommand(
            container, before, axes.Ranges, coalescable: coalesce));
    }

    /// <summary>
    /// Targeted show/hide of a single marker's InfoBox VM, without tearing down and
    /// recreating every InfoBox in the container (which a full rebuild does). Used by the
    /// ShowInfoBox toggle so an open MarkerEditor flyout — bound to a specific
    /// MarkerInfoBoxViewModel — is not orphaned/dismissed when the toggle fires.
    /// Adds the box when newly shown, removes it when hidden; the marker glyph itself is
    /// always drawn by PlotRenderer regardless.
    /// </summary>
    public void SetMarkerInfoBoxVisibility(Marker marker, Trace trace, PlotContainerViewModel container)
    {
        var existing = _markerInfoBoxes.FirstOrDefault(
            m => m.Container == container && ReferenceEquals(m.Marker, marker));

        if (marker.ShowInfoBox)
        {
            if (existing is not null) { existing.RefreshVisibility(); return; }
            var plot = container.PlotVM.Plot;
            if (double.IsNaN(marker.InfoBoxPos.X))
                PlaceInfoBoxInLogicalCoords(marker, trace, plot, container);
            _markerInfoBoxes.Add(new MarkerInfoBoxViewModel(
                marker, trace, container,
                () => plot.FreqUnits,
                () => Theme,
                this,
                marker.InfoBoxPos.X,
                marker.InfoBoxPos.Y));
        }
        else if (existing is { IsSelected: true })
        {
            existing.RefreshVisibility();
        }
        else if (existing is not null)
        {
            _markerInfoBoxes.Remove(existing);
            RefreshSelection();
        }
    }

    /// <summary>
    /// Called by PlotContainerViewModel when PlotControl.MarkerMoved fires
    /// (user dragged a marker symbol to a new frequency).  Refreshes the text
    /// in existing info boxes without a full rebuild.
    /// </summary>
    public void OnContainerMarkerMoved(PlotContainerViewModel container)
    {
        foreach (var vm in _markerInfoBoxes)
            if (vm.Container == container)
                vm.RefreshAfterMove();
        RefreshMarkerTable(container);
        // Mid-drag: dependents follow on the next frame, a slow one on release (R-ddl2-3).
        RequestLinkFollow(released: false);
    }

    /// <summary>
    /// Returns the live InfoBox VM for <paramref name="marker"/> if one exists (ShowInfoBox=true),
    /// otherwise builds a transient VM that is NOT added to the MarkerInfoBoxes collection.
    /// Used by the marker context menu's "Edit Properties" action so the editor flyout can open
    /// even when the marker's info box is hidden (the editor only needs the VM as a model wrapper).
    /// </summary>
    public MarkerInfoBoxViewModel GetOrCreateInfoBoxVm(
        Marker marker, Trace trace, PlotContainerViewModel container)
    {
        var existing = _markerInfoBoxes.FirstOrDefault(
            m => m.Container == container && ReferenceEquals(m.Marker, marker));
        if (existing is not null) return existing;

        var plot = container.PlotVM.Plot;
        double left = double.IsNaN(marker.InfoBoxPos.X) ? container.Left : marker.InfoBoxPos.X;
        double top  = double.IsNaN(marker.InfoBoxPos.Y) ? container.Top  : marker.InfoBoxPos.Y;
        return new MarkerInfoBoxViewModel(
            marker, trace, container,
            () => plot.FreqUnits,
            () => Theme,
            this,
            left, top);
    }

    private void RebuildMarkerInfoBoxesForContainer(PlotContainerViewModel container)
    {
        // Capture which markers were selected before the rebuild so we can restore
        // selection on the new VMs.  This keeps the selection intact when, e.g.,
        // a marker drag ends and PlotChanged triggers a rebuild.
        var previouslySelected = _markerInfoBoxes
            .Where(m => m.Container == container && m.IsSelected)
            .Select(m => m.Marker)
            .ToHashSet(ReferenceEqualityComparer.Instance);

        // Remove existing boxes for this container (iterate backwards for safe removal).
        for (int i = _markerInfoBoxes.Count - 1; i >= 0; i--)
            if (_markerInfoBoxes[i].Container == container)
                _markerInfoBoxes.RemoveAt(i);

        var plot = container.PlotVM.Plot;

        // Pass 1: ensure EVERY shown marker has a finite InfoBoxPos before any VM is
        // created. Restoring selection below sets IsSelected=true, whose setter fires a
        // RequestPlotRedraw → dirty-check → JSON serialization of ALL markers. If any
        // not-yet-processed marker still held its placeholder NaN InfoBoxPos, that
        // mid-rebuild serialization would throw (System.Text.Json rejects NaN/∞). Placing
        // all positions first guarantees the graph is finite whenever the dirty-check runs.
        foreach (var trace in plot.Traces)
            foreach (var marker in trace.Markers)
                if (marker.ShowInfoBox && double.IsNaN(marker.InfoBoxPos.X))
                    PlaceInfoBoxInLogicalCoords(marker, trace, plot, container);

        // Pass 2: build the VMs and restore selection (now safe to fire the dirty-check).
        foreach (var trace in plot.Traces)
        {
            foreach (var marker in trace.Markers)
            {
                if (!marker.ShowInfoBox && !previouslySelected.Contains(marker)) continue;

                var vm = new MarkerInfoBoxViewModel(
                    marker, trace, container,
                    () => plot.FreqUnits,
                    () => Theme,
                    this,
                    marker.InfoBoxPos.X,
                    marker.InfoBoxPos.Y);

                // Restore selection for markers that were selected before the rebuild.
                // IsSelected setter triggers OnIsSelectedChanged → RequestPlotRedraw,
                // which is harmless here since the plot is already being invalidated.
                if (previouslySelected.Contains(marker))
                    vm.IsSelected = true;

                _markerInfoBoxes.Add(vm);
            }
        }
    }

    /// <summary>
    /// Auto-places a marker info box near the marker symbol, converting
    /// from PlotControl screen pixels to DataDisplay logical coordinates.
    /// </summary>
    private void PlaceInfoBoxInLogicalCoords(
        Marker marker, Trace trace, Plot plot, PlotContainerViewModel container)
    {
        // PlotControl fills the container, so its size in screen pixels is ViewWidth x ViewHeight.
        double cW = container.ViewWidth  > 0 ? container.ViewWidth  : container.CanvasWidthLogical;
        double cH = container.ViewHeight > 0 ? container.ViewHeight : container.Height;

        // The placement rule itself is PlotCanvasGeometry's since RND-4: an export draws a
        // never-dragged info box exactly like a dragged one, so a headless render has to put it in
        // the same place or it would move a box that is on screen.
        marker.InfoBoxPos = PlotCanvasGeometry.DefaultInfoBoxPosition(
            marker, trace, plot, cW, cH, container.CanvasLeftLogical, container.Top,
            _zoomLevel > 0 ? _zoomLevel : 1.0);
    }

    private void RemoveMarkerInfoBoxesForContainer(PlotContainerViewModel container)
    {
        for (int i = _markerInfoBoxes.Count - 1; i >= 0; i--)
            if (_markerInfoBoxes[i].Container == container)
                _markerInfoBoxes.RemoveAt(i);
        for (int i = _legendBoxes.Count - 1; i >= 0; i--)
            if (_legendBoxes[i].Container == container)
                _legendBoxes.RemoveAt(i);
        for (int i = _markerTables.Count - 1; i >= 0; i--)
            if (_markerTables[i].Container == container)
            {
                _markerTables[i].RestoreTraceVisibility();
                _markerTables.RemoveAt(i);
            }
    }

    internal void RebuildMarkerTable(PlotContainerViewModel container)
    {
        var plot = container.PlotVM.Plot;
        var existing = _markerTables.FirstOrDefault(table => table.Container == container);
        if (!plot.ShowMarkerTable)
        {
            if (existing is not null)
            {
                existing.RestoreTraceVisibility();
                _markerTables.Remove(existing);
            }
        }
        else
        {
            if (!double.IsFinite(plot.MarkerTablePos.X) || !double.IsFinite(plot.MarkerTablePos.Y))
                plot.MarkerTablePos = new PlotPoint(container.Left, container.Top + container.Height + 24);
            if (existing is null || existing.LogicalLeft != plot.MarkerTablePos.X || existing.LogicalTop != plot.MarkerTablePos.Y)
            {
                if (existing is not null)
                {
                    existing.RestoreTraceVisibility();
                    _markerTables.Remove(existing);
                }
                existing = new MarkerTableViewModel(container, this, plot.MarkerTablePos.X, plot.MarkerTablePos.Y);
                _markerTables.Add(existing);
            }
            existing.Refresh();
        }
        foreach (var box in _markerInfoBoxes.Where(box => box.Container == container)) box.RefreshVisibility();
    }

    internal void RefreshMarkerTable(PlotContainerViewModel container)
    {
        foreach (var table in _markerTables.Where(table => table.Container == container)) table.Refresh();
    }

    public void SetMarkerTableVisible(PlotContainerViewModel container, bool visible)
    {
        if (container.PlotVM.Plot.ShowMarkerTable == visible) return;
        container.PlotVM.Plot.ShowMarkerTable = visible;
        RebuildMarkerTable(container);
        RefreshSelection();
        container.RequestPlotRedraw();
    }

    public void SetMarkerTableBoxes(PlotContainerViewModel container, bool visible)
    {
        if (container.PlotVM.Plot.MarkerTableShowInfoBoxes == visible) return;
        container.PlotVM.Plot.MarkerTableShowInfoBoxes = visible;
        RebuildMarkerTable(container);
        container.RequestPlotRedraw();
    }

    /// <summary>The marker table's Lock Position: it stays where it is when it, or its plot, is dragged.</summary>
    public void SetMarkerTableLocked(PlotContainerViewModel container, bool locked)
    {
        if (container.PlotVM.Plot.MarkerTablePositionLocked == locked) return;
        container.PlotVM.Plot.MarkerTablePositionLocked = locked;
        container.RequestPlotRedraw();   // a saved property: the edit recorder makes it an undo step
    }

    /// <summary>The marker table's Card Background, its own choice from now on rather than its plot's.</summary>
    public void SetMarkerTableCard(PlotContainerViewModel container, bool card)
    {
        var plot = container.PlotVM.Plot;
        if (plot.MarkerTableCard == card) return;
        plot.MarkerTableCard = card;
        RefreshMarkerTable(container);
        container.RequestPlotRedraw();
    }

    internal void SelectMarkerFromTable(PlotContainerViewModel container, Trace trace, Marker marker)
    {
        if (!trace.Markers.Contains(marker)) return;
        var box = GetOrCreateInfoBoxVm(marker, trace, container);
        if (!_markerInfoBoxes.Contains(box)) _markerInfoBoxes.Add(box);
        SelectOnly(box);
        RefreshMarkerTable(container);
    }

    // ---- Floating legends -------------------------------------------

    /// <summary>
    /// Gives <paramref name="container"/> the legend box its plot's placement asks for: one when the legend floats, none
    /// otherwise. Called whenever the plot's structure changes — a placement chosen, a trace added or removed — and when
    /// the container joins the display. A floating legend nobody has placed is put where the Inside box would be.
    /// </summary>
    internal void RebuildLegendBoxForContainer(PlotContainerViewModel container)
    {
        var plot = container.PlotVM.Plot;
        var existing = _legendBoxes.FirstOrDefault(b => b.Container == container);
        if (!LegendRenderer.Floats(plot))
        {
            if (existing is not null) { _legendBoxes.Remove(existing); RefreshSelection(); }
            return;
        }
        if (double.IsNaN(plot.LegendPos.X) || double.IsNaN(plot.LegendPos.Y))
            plot.LegendPos = LegendRenderer.DefaultFloatingPosition(
                plot, container.CanvasWidthLogical, container.ViewHeight / (_zoomLevel > 0 ? _zoomLevel : 1.0),
                container.CanvasLeftLogical, CanvasTopLogical(container),
                _library is { } lib ? t => lib.AliasFor(t.EffectiveSourcePath) : null,
                AppSettingsViewModel.Instance.EffectiveShowFilePrefix(_library?.HasMultipleSources ?? false));
        if (existing is not null
            && existing.LogicalLeft == plot.LegendPos.X && existing.LogicalTop == plot.LegendPos.Y)
        {
            existing.RefreshSize();
            return;
        }
        bool wasSelected = existing?.IsSelected ?? false;
        if (existing is not null) _legendBoxes.Remove(existing);
        var box = new LegendBoxViewModel(container, this, plot.LegendPos.X, plot.LegendPos.Y);
        if (wasSelected) box.IsSelected = true;
        _legendBoxes.Add(box);
    }

    /// <summary>The logical Y of the top of a container's plot canvas, which sits above <c>Top</c> by the title clearance.</summary>
    private double CanvasTopLogical(PlotContainerViewModel c)
        => (c.ViewTop - _viewOffsetY) / (_zoomLevel > 0 ? _zoomLevel : 1.0);

    /// <summary>A plot's legend text changed (a trace renamed, a source added): its floating box is re-measured.</summary>
    internal void RefreshLegendBox(PlotContainerViewModel container)
    {
        foreach (var b in _legendBoxes)
            if (b.Container == container) b.RefreshSize();
    }

    /// <summary>
    /// Lifts <paramref name="container"/>'s docked legend out of the plot as a floating box whose top-left is at
    /// (<paramref name="left"/>, <paramref name="top"/>) and starts dragging it from <paramref name="windowPt"/>, as a
    /// press on an info box starts its drag. The whole gesture — lift and move — is one undo step, recorded when it
    /// ends (<see cref="EndInfoBoxGroupDrag"/>).
    /// </summary>
    internal void LiftLegend(PlotContainerViewModel container, double left, double top, Point windowPt)
    {
        var plot = container.PlotVM.Plot;
        _pendingLift = (container, plot.Legend);
        plot.LegendPos = new PlotPoint(left, top);
        container.Inspector.Legend = LegendPlacement.Floating;   // the structure change builds the box
        RebuildLegendBoxForContainer(container);
        if (_legendBoxes.FirstOrDefault(b => b.Container == container) is { } box)
        {
            SelectOnly(box);
            StartInfoBoxGroupDrag(windowPt);
        }
    }

    private (PlotContainerViewModel Container, LegendPlacement From)? _pendingLift;

    /// <summary>Selects a DOCKED legend — one drawn in its plot — so Delete can turn it off.</summary>
    internal void SelectDockedLegend(PlotContainerViewModel container)
    {
        foreach (var p in _plots) { p.IsSelected = false; p.IsLegendSelected = false; }
        foreach (var m in Boxes)  m.IsSelected = false;
        container.IsLegendSelected = true;
        RefreshSelection();
    }

    /// <summary>
    /// Returns the lowest positive m-number not already in use by any marker in the whole DOCUMENT — every tab
    /// (brief-ddl-1 R-ddl1-2), which the window that owns the tabs answers. A display with no window (a test, a
    /// tool's embedded plot) answers for its own plots.
    /// </summary>
    public int GetNextMarkerIndex()
        => DocumentMarkerIndexProvider?.Invoke()
           ?? LinkDocument.NextMarkerIndex(_plots.SelectMany(c => c.PlotVM.Plot.Traces).SelectMany(t => t.Markers));

    /// <summary>Set by the owning window: the next marker number across every tab.</summary>
    internal Func<int>? DocumentMarkerIndexProvider { get; set; }

    /// <summary>Set by the owning window: every tab and plot, as a link sees them (brief-ddl-1).</summary>
    internal Func<LinkDocument>? LinkDocumentProvider { get; set; }

    /// <summary>The document a link on this tab is resolved in — the window's, or this tab alone without one.</summary>
    internal LinkDocument CurrentLinkDocument()
        => LinkDocumentProvider?.Invoke()
           ?? new LinkDocument([new LinkDocument.Tab("Tab 1", [.. _plots.Select(c => c.PlotVM.Plot)],
                                                     [.. _controls.Select(c => c.Model)])]);

    // ---- Shared state propagated to all containers ------------------

    private RenderTheme          _theme   = RenderTheme.Light;
    private DataSourceLibraryViewModel? _library;

    public RenderTheme Theme
    {
        get => _theme;
        set
        {
            if (SetProperty(ref _theme, value))
            {
                foreach (var p in _plots)           p.Theme = value;
                foreach (var m in _markerInfoBoxes) m.RequestRedraw();
                foreach (var table in _markerTables) table.Refresh();
                foreach (var c in _controls)        c.NotifyViewProperties();
            }
        }
    }

    public DataSourceLibraryViewModel? Library
    {
        get => _library;
        set
        {
            if (SetProperty(ref _library, value))
                foreach (var p in _plots) p.Library = value;
        }
    }

    // ---- Z-order counter --------------------------------------------

    private int _nextZIndex = 1;

    // ---- Internal helpers called by UndoCommands --------------------
    // These keep undo/redo logic centralised and avoid duplicating the
    // side-effect chain (info-box rebuild, selection refresh, etc.).

    /// <summary>Adds a container to the display and rebuilds its info boxes.</summary>
    internal void InternalAddContainer(PlotContainerViewModel container, bool selectIt)
    {
        _plots.Add(container);
        RebuildMarkerInfoBoxesForContainer(container);
        RebuildLegendBoxForContainer(container);
        RebuildMarkerTable(container);
        if (selectIt) SelectOnly(container);
        else          RefreshSelection();
        RequestLinkFollow(released: true);   // an undone delete brings its sources back, live (R-ddl2-6)
    }

    /// <summary>Removes a container and its info boxes from the display.</summary>
    internal void InternalRemoveContainer(PlotContainerViewModel container)
    {
        RemoveMarkerInfoBoxesForContainer(container);
        _plots.Remove(container);
        RefreshSelection();
        // A plot carrying a link source takes it with it: its dependents freeze, and Messages names them (R-ddl2-8).
        RequestLinkFollow(released: true, announce: true);
    }

    /// <summary>Adds a marker to its trace and rebuilds the container's info boxes.</summary>
    internal void InternalAddMarker(Marker marker, Trace trace, PlotContainerViewModel container)
    {
        trace.Markers.Add(marker);
        container.OnPlotChanged(null, EventArgs.Empty);
        container.GetMarkerTable()?.RevealMarker(marker, trace);
        container.RequestPlotRedraw();
    }

    /// <summary>Removes a marker from its trace and rebuilds the container's info boxes.</summary>
    internal void InternalRemoveMarker(Marker marker, Trace trace, PlotContainerViewModel container)
    {
        trace.Markers.Remove(marker);
        container.OnPlotChanged(null, EventArgs.Empty);
        container.RequestPlotRedraw();
    }

    // ---- Move-operation state (for undo of plot/InfoBox drags) ------
    // BeginMoveOperation captures the pre-drag positions of all selected items.
    // EndMoveOperation creates and pushes a MovePlotsCommand with start+end pairs.

    private List<(PlotContainerViewModel Vm, double Left, double Top)>?   _moveStartPlots;
    private List<(CanvasBoxViewModel      Vm, double Left, double Top)>?   _moveStartInfoBoxes;

    /// <summary>
    /// Called at the start of a move gesture (threshold first crossed).
    /// Snapshots the current logical positions of every selected item.
    /// </summary>
    internal void BeginMoveOperation()
    {
        _moveRawDx = _moveRawDy = 0;
        _moveAppliedDx = _moveAppliedDy = 0;
        _moveStartPlots    = _plots.Where(p => p.IsSelected)
                                   .Select(p => (p, p.Left, p.Top)).ToList();
        _moveStartInfoBoxes = MovingBoxes()
                                   .Select(m => (m, m.LogicalLeft, m.LogicalTop)).ToList();
        BeginControlMove();
    }

    /// <summary>
    /// Called when the move gesture ends.  Creates a MovePlotsCommand
    /// from the snapshots captured in BeginMoveOperation and the
    /// current (end) positions, then pushes it onto the undo stack.
    /// </summary>
    internal void EndMoveOperation()
    {
        ReleaseHeldSelection();
        if (_moveStartPlots is null && _moveStartInfoBoxes is null && _moveStartControls is null) return;
        // An Alt drag: everything is back where it started, so the move below records nothing; the copy is the step.
        CommitDuplicateDrag();

        var startPlots    = _moveStartPlots    ?? new List<(PlotContainerViewModel, double, double)>();
        var startInfoBoxes = _moveStartInfoBoxes ?? new List<(CanvasBoxViewModel, double, double)>();

        var plotSnaps = startPlots.Select(s => new PlotMoveSnapshot(
            s.Vm, s.Left, s.Top, s.Vm.Left, s.Vm.Top)).ToList();

        var ibSnaps = startInfoBoxes.Select(s => new InfoBoxMoveSnapshot(
            s.Vm, s.Left, s.Top, s.Vm.LogicalLeft, s.Vm.LogicalTop)).ToList();

        var controlSnaps = EndControlMove();
        bool anyMoved = plotSnaps.Any(s => s.StartLeft != s.EndLeft || s.StartTop != s.EndTop)
                     || ibSnaps.Any(s => s.StartLogLeft != s.EndLogLeft || s.StartLogTop != s.EndLogTop)
                     || controlSnaps.Count > 0;

        if (anyMoved)
            UndoRedo.Push(new MovePlotsCommand(plotSnaps, ibSnaps, controlSnaps));

        _moveStartPlots     = null;
        _moveStartInfoBoxes = null;
    }

    // ---- Marker add recorded from PlotControl -----------------------

    /// <summary>
    /// Called by PlotContainerViewModel when PlotControl fires its MarkerAdded event.
    /// Pushes an undo command for the marker that was just added to the trace.
    /// </summary>
    internal void RecordMarkerAdded(Marker marker, Trace trace, PlotContainerViewModel container)
        => UndoRedo.Push(new AddMarkerCommand(marker, trace, container, this));

    /// <summary>
    /// Removes a marker with undo/redo support.  Called by MarkerInfoBoxViewModel
    /// and PlotContainerViewModel so marker removal is always reversible.
    /// </summary>
    internal void RemoveMarkerWithUndo(Marker marker, Trace trace, PlotContainerViewModel container)
        => UndoRedo.Do(new RemoveMarkerCommand(marker, trace, container, this));

    // ---- Constructor ------------------------------------------------

    public DataDisplayViewModel(DataSourceLibraryViewModel library, bool addEmptyPlot = true, bool selectEmptyPlot = true)
    {
        _library = library;
        Annotations = new(_annotations);
        AnnotationInspector = new(this);
        library.LibraryChanged            += (_, _) => OnLibraryEntryCountChanged();
        library.Entries.CollectionChanged += (_, _) => OnLibraryEntryCountChanged();
        library.SelectedDataSourceChanged += OnSelectedDataSourceChanged;

        // Respond immediately to settings changes that require a visual refresh.
        AppSettingsViewModel.Instance.PropertyChanged += OnSettingsPropertyChanged;

        _plots.CollectionChanged += OnPlotsCollectionChanged;
        // A command is its own undo step: what it changed is the new checkpoint, not an edit to record.
        UndoRedo.StateChanged    += (_, _) =>
        {
            RebaseEditHistory();
            ContentChanged?.Invoke(this, EventArgs.Empty);
        };

        // Braced deliberately: the deselect used to sit at this indentation WITHOUT braces, so it
        // ran whether or not a plot had been added. Harmless only because `addEmptyPlot: false`
        // leaves nothing to deselect — the indentation said one thing and the compiler read another.
        if (addEmptyPlot)
        {
            AddPlot(PlotType.Smith, card: PlotCardPreference.NewPlots);
            if (!selectEmptyPlot)
                SelectOnly((PlotContainerViewModel?) null);
        }
    }

    /// <summary>
    /// Drops the subscription to the <b>static</b> <see cref="AppSettingsViewModel.Instance"/>.
    /// </summary>
    /// <remarks>
    /// <b>Only a display with a bounded lifetime needs to call this, and until 2026-08-20 none had
    /// one.</b> A Data Display window lives about as long as the session, so a subscription to a
    /// process-wide singleton cost nothing and nobody wrote the other half. The Match Designer is
    /// different: it owns a DataDisplayViewModel of its own (see
    /// <c>MatchDesignerViewModel.PlotHost</c>) and is opened and closed per component, so without this
    /// every open would leave a display — its containers, plots, traces and response SNP — reachable
    /// from a static event for the rest of the run.
    ///
    /// <para>Idempotent, and it deliberately does NOT tear down plots or markers: a caller may still
    /// want to read what was on the display after it stops tracking settings.</para>
    /// </remarks>
    public void Dispose()
    {
        AppSettingsViewModel.Instance.PropertyChanged -= OnSettingsPropertyChanged;
        if (_library is { } lib) lib.SelectedDataSourceChanged -= OnSelectedDataSourceChanged;
        GC.SuppressFinalize(this);
    }

    private void OnLibraryEntryCountChanged()
    {
        foreach (var m in _markerInfoBoxes)
            m.OnLibraryEntryCountChanged();
    }

    private async void OnSelectedDataSourceChanged(object? s, EventArgs e)
    {
        if (_library is null) return;
        // Re-point all sentinel traces to the newly-selected datasource, then rebuild via the same
        // path a trace-expression commit uses (Inspector.RebuildAndNotify). Cube traces go through
        // TrySetCubeData ONLY — never BuildPath, which would rebuild Points from the trace's stale
        // cube buffer and resurrect the previous source's curve (the reported bug). Network traces
        // get their SNP re-pointed to the new source (or a broken SNP) so they redraw the new data
        // or fall blank. RebuildAndNotify also autoscales, refreshes trace cards, and redraws.
        // Not an edit: the same traces read another source. What it does to their saved form (nothing,
        // for a trace that follows the selection) becomes the checkpoint rather than an undo step.
        WithoutEditRecording(() =>
        {
            foreach (var c in _plots)
            {
                foreach (var t in c.PlotVM.Plot.Traces)
                {
                    if (t.IsOwnerData) continue;   // no source — it does not follow the selection
                    if (string.IsNullOrEmpty(t.SourceRef) || t.SourceRef == DataSourceRef.Selected)
                    {
                        t.SourcePath = _library.ResolveAbs(t.SourceRef);
                        if (!t.IsCubeBound)
                        {
                            // NetworkView first, Snp second, broken placeholder last — the same order
                            // the picker's bind and the .cdd loader use.
                            //
                            // Reading Snp alone here is what actually made Max Gain and the stability
                            // circles vanish on Run. Every trace whose SourceRef is the "Selected"
                            // sentinel comes through this loop, and for a SIMULATED source
                            // SelectedEntry.Snp is null by design — so each derived trace was handed
                            // SNP.CreateBroken, a ZERO-PORT SNP. BuildDerivedPath clears its geometry
                            // and returns at once below two ports, so the trace went blank; and since
                            // that placeholder belongs to no library entry, the next LibraryChanged
                            // swept it out of the plot for good. This fires on every re-run, because
                            // the post-run refresh re-selects the datasource it just reloaded.
                            var sel = _library.SelectedEntry;
                            t.Data = sel?.NetworkView ?? sel?.Snp ?? SNP.CreateBroken(t.SourcePath ?? "");
                        }
                    }
                }
                c.Inspector.RebuildAndNotify();
                c.UpdateLabelStrips();
            }
        });
        RaiseContentChanged();
        await Task.CompletedTask;
    }

    private void OnSettingsPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppSettingsViewModel.AlwaysDisplayDataSourcePrefix):
                // Rebuild label strips so the prefix toggle takes effect on Y-axis labels.
                // Also request a plot redraw so Rect Y-axis labels (inside the canvas) update.
                foreach (var c in _plots)
                {
                    c.UpdateLabelStrips();
                    c.RequestPlotRedraw();
                }
                foreach (var m in _markerInfoBoxes)
                    m.OnLibraryEntryCountChanged();
                break;

            case nameof(AppSettingsViewModel.MarkerBoxTransparentBackground):
                // InfoBoxDrawOperation reads the setting fresh each Render(), so just
                // invalidate all boxes so they pick up the new value on the next frame.
                foreach (var m in _markerInfoBoxes)
                    m.RequestRedraw();
                break;
        }
    }

    // ---- Plot management --------------------------------------------

    /// <summary>
    /// Creates the PlotContainerViewModel, pushes an AddPlotCommand (which
    /// executes immediately, adding the container and selecting it), then
    /// returns the new container.
    /// </summary>
    /// <summary>Default box size for a square plot (Smith/Polar) in logical units. Also what a
    /// live plot-type switch INTO Smith/Polar adopts, so a converted plot matches an added one.</summary>
    public const double DefaultSquareSize = 420;

    /// <summary>Default box width for a non-square plot (Rect/Table) in logical units.</summary>
    public const double DefaultPlotWidth = 520;

    public PlotContainerViewModel AddPlot(
        PlotType plotType  = PlotType.Smith,
        FreqUnit? freqUnit = null,
        double   left      = -1,
        double   top       = -1,
        double   width     = -1,
        double   height    = -1,
        bool     card      = false)
    {
        Gesture.Note("addPlot", $"{plotType} (now {Plots.Count + 1})");
        bool square = plotType is PlotType.Smith or PlotType.Polar;

        double w = width > 0 ? width : (square ? DefaultSquareSize : DefaultPlotWidth);

        // A NEW Rect plot must open at the configured aspect ratio (golden by default) — the same
        // `height = width / RectAspectRatio` rule PlotContainerView enforces on every resize and on
        // the settings-change snap. The old fixed 520x360 default was 1.444, so an auto-created
        // display (and every Add Plot) opened off-ratio until the user happened to resize it.
        double h;
        if (height > 0)                    h = height;      // explicit (e.g. restoring a .cdd)
        // ANT-10's surface takes the RECTANGULAR aspect, not the square one, and for the reason
        // PlotContainerViewModel.CoerceAspectForPlotType gives: the scene is square but the colour
        // bar beside it and the caption block under it are not. Added here as well as there so an
        // ADDED 3D pattern opens at the same size a CONVERTED one lands at.
        else if (plotType is PlotType.Rect or PlotType.Surface3D)
        {
            double ratio = AppSettingsViewModel.Instance.RectAspectRatio;
            h = ratio > 0 ? w / ratio : 360;
        }
        else                               h = square ? DefaultSquareSize : 360;

        // Auto-place when the caller did not specify a position. ComputeNewPlotPosition
        // centers the first in-view plot and otherwise grows a square grid (see its docs).
        double l, t;
        if (left >= 0 && top >= 0)
        {
            l = left;
            t = top;
        }
        else
        {
            var (px, py) = ComputeNewPlotPosition(w, h);
            l = left >= 0 ? left : px;
            t = top  >= 0 ? top  : py;
        }

        // A new plot's frequency axis and its markers' readouts open in the preferred unit
        // (brief-dfr22-1); a plot restored from a .cdd passes its own saved unit.
        // A plot the user adds starts on a card when Settings says so (PlotCardPreference); the caller decides, so a
        // tool's own panels and a restored plot are never carded by a preference.
        var plot      = new Plot(plotType, freqUnit ?? PreferredUnits.PlotFrequencyUnit) { Card = card };
        var plotVm    = new PlotViewModel(plot);
        var inspector = new PlotInspectorViewModel(plot, () => { }, Library);

        var container = new PlotContainerViewModel(plotVm, inspector, this)
        {
            Left    = l,
            Top     = t,
            Width   = w,
            Height  = h,
            Theme   = Theme,
            Library = Library,
        };

        // Do() executes the command immediately (adds container + selects it).
        UndoRedo.Do(new AddPlotCommand(container, this));
        return container;
    }

    /// <summary>
    /// What a preset's traces read: the display's SELECTED source, as every trace Add Trace makes does — never the file that
    /// happened to be selected when the preset was added. Pinned to that file, a display copied with its cell or saved under
    /// another schematic's name went on drawing the old result after the combo was changed, and the next run of its own
    /// schematic did not reach it.
    /// </summary>
    private const string PresetSourceRef = DataSourceRef.Selected;

    /// <summary>
    /// Adds the statistics table (brief-yield-8 R-ya8-5) of the selected source — a Monte Carlo result's
    /// <c>statistics</c> group as a Table plot, one column per statistic and one row per goal and measure — placed as
    /// Add Plot places one, as one undo step. Null, and nothing added, when the selected source has no table.
    /// </summary>
    public async Task<PlotContainerViewModel?> AddStatisticsTableAsync()
    {
        if (Library?.SelectedEntry is not { FilePath: not null } entry || !StatisticsTablePreset.Available(entry.Data))
            return null;
        var pc = StatisticsTablePreset.Build(entry.Data!, PresetSourceRef);
        if (pc is null) return null;
        (pc.Left, pc.Top) = ComputeNewPlotPosition(pc.Width, pc.Height);

        var container = await LoadPlotContainerConfigAsync(pc, configDir: "");
        // LoadPlotContainerConfigAsync appends; the command re-adds it, so the add is one undoable step.
        InternalRemoveContainer(container);
        UndoRedo.Do(new AddPlotCommand(container, this));
        return container;
    }

    /// <summary>
    /// brief NZ-2 — the <see cref="NoiseCirclesPreset"/> Smith chart of the selected source's two-port noise result: Sopt,
    /// noise, available-gain and source stability circles at one frequency, every one an expression trace. A display that
    /// holds nothing but its empty seeded plot gets the chart in that plot's place. Null, and nothing added, when the
    /// selected source has no noise result.
    /// </summary>
    public async Task<PlotContainerViewModel?> AddNoiseCirclesAsync()
    {
        if (Library?.SelectedEntry is not { FilePath: not null } entry || !NoiseCirclesPreset.Available(entry.Data))
            return null;
        var pc = NoiseCirclesPreset.Build(entry.Data!, PresetSourceRef);
        if (pc is null) return null;
        if (Plots.Count == 1 && Plots[0].Inspector.Traces.Count == 0) InternalRemoveContainer(Plots[0]);
        return await AddPresetPlotAsync(pc);
    }

    /// <summary>
    /// brief NZ-8 — the <see cref="SignalQualityPreset"/> plots of the selected source's envelope result: the constellation
    /// on one scale, EVM per carrier and the spectrum, each placed as Add Plot places one. A display that holds nothing but
    /// its empty seeded plot gets them in that plot's place. Empty, and nothing added, when the source has no EVM.
    /// </summary>
    public async Task<IReadOnlyList<PlotContainerViewModel>> AddSignalQualityAsync()
    {
        if (Library?.SelectedEntry is not { FilePath: not null } entry || !SignalQualityPreset.Available(entry.Data))
            return [];
        return await AddPresetGroupAsync(SignalQualityPreset.Build(entry.Data!, PresetSourceRef), SignalQualityPreset.Gap);
    }

    /// <summary>
    /// brief TRN-5 R-trn5-3 — the <see cref="TransientPreset"/> plots of the selected source's transient result: the recorded
    /// voltages against time, the output's spectrum through fft and the bench's measures as a table, placed together as
    /// <see cref="AddSignalQualityAsync"/> places its plots. Empty, and nothing added, when the source has no transient result.
    /// </summary>
    public async Task<IReadOnlyList<PlotContainerViewModel>> AddTransientAsync()
    {
        if (Library?.SelectedEntry is not { FilePath: not null } entry || !TransientPreset.Available(entry.Data))
            return [];
        return await AddPresetGroupAsync(TransientPreset.Build(entry.Data!, PresetSourceRef), TransientPreset.Gap);
    }

    /// <summary>
    /// R-rdh-2 — the <see cref="HbPreset"/> plots of the selected source's harmonic-balance result: the labelled nets over one
    /// period, the output's spectrum as stems and the measures, placed together as <see cref="AddTransientAsync"/> places its
    /// plots. <paramref name="includeMeasures"/> false leaves the table out, for a run whose Transient plots already hold
    /// it. Empty, and nothing added, when the source has no HB result.
    /// </summary>
    public async Task<IReadOnlyList<PlotContainerViewModel>> AddHbAsync(bool includeMeasures = true)
    {
        if (Library?.SelectedEntry is not { FilePath: not null } entry || !HbPreset.Available(entry.Data))
            return [];
        return await AddPresetGroupAsync(HbPreset.Build(entry.Data!, PresetSourceRef, includeMeasures), HbPreset.Gap);
    }

    /// <summary>
    /// R-rdh-1/2 — the preset a run opens on: what a new display of a run holds, and what the run message's action adds.
    /// Only a transient run has one. A harmonic-balance run deliberately does NOT: circuitRF is harmonic balance first, and
    /// a display opened on an HB run shows the plain seeded trace (its spectrum) with no title of ours, because what a user
    /// wants plotted from a schematic cannot be guessed. The HB preset stays one click away on the toolbar.
    /// </summary>
    public async Task<IReadOnlyList<PlotContainerViewModel>> AddRunPresetsAsync()
        => Library?.SelectedEntry is { } e && AcPreset.Available(e.Data) ? await AddAcAsync() : await AddTransientAsync();

    /// <summary>
    /// brief VCK-4 R-vck4-4 — the <see cref="AcPreset"/> plots of the selected source's AC result: the magnitude (dB) and the phase of the
    /// first labelled net against frequency. Empty, and nothing added, when the source has no AC result.
    /// </summary>
    public async Task<IReadOnlyList<PlotContainerViewModel>> AddAcAsync()
    {
        if (Library?.SelectedEntry is not { FilePath: not null } entry || !AcPreset.Available(entry.Data))
            return [];
        return await AddPresetGroupAsync(AcPreset.Build(entry.Data!, PresetSourceRef), AcPreset.Gap);
    }

    /// <summary>
    /// R-rdh-1 — the plots of the selected source's run: its presets (<see cref="AddRunPresetsAsync"/>), or, for a run with
    /// none, one Rect plot holding the trace Add Trace seeds. Existing plots and traces are not touched. Empty when the
    /// source has nothing to plot.
    /// </summary>
    public async Task<IReadOnlyList<PlotContainerViewModel>> AddRunPlotsAsync()
    {
        var added = await AddRunPresetsAsync();
        if (added.Count > 0 || Library?.SelectedEntry is not { } entry
            || !PlotInspectorViewModel.HasPlottableData(entry, allowScalars: false))
            return added;
        var plot = AddPlot(PlotType.Rect);
        if (plot.Inspector.AddTraceCommand.CanExecute(null)) plot.Inspector.AddTraceCommand.Execute(null);
        return [plot];
    }

    /// <summary>A preset's plots, laid out together from (0, 0), added as Add Plot places a plot their combined size, each one
    /// undo step. A display holding nothing but its empty seeded plot gets them in that plot's place.</summary>
    private async Task<IReadOnlyList<PlotContainerViewModel>> AddPresetGroupAsync(IReadOnlyList<PlotContainerConfig> configs, double gap)
    {
        if (configs.Count == 0) return [];
        if (Plots.Count == 1 && Plots[0].Inspector.Traces.Count == 0) InternalRemoveContainer(Plots[0]);
        // The preset lays its plots out together; the group lands where Add Plot would put a plot its size, moved down
        // past any plot already there — a slot sized for one plot is not room for three.
        double w = configs.Max(c => c.Left + c.Width), h = configs.Max(c => c.Top + c.Height);
        var (x0, y0) = ComputeNewPlotPosition(w, h);
        for (bool moved = true; moved;)
        {
            moved = false;
            foreach (var p in Plots)
                if (p.Left < x0 + w && x0 < p.Left + p.Width && p.Top < y0 + h && y0 < p.Top + p.Height)
                {
                    y0 = p.Top + p.Height + gap;
                    moved = true;
                }
        }
        var added = new List<PlotContainerViewModel>();
        foreach (var pc in configs)
        {
            (pc.Left, pc.Top) = (x0 + pc.Left, y0 + pc.Top);
            var container = await LoadPlotContainerConfigAsync(pc, configDir: "");
            InternalRemoveContainer(container);
            UndoRedo.Do(new AddPlotCommand(container, this));
            added.Add(container);
        }
        return added;
    }

    /// <summary>
    /// Adds a plot a preset built (a contribution Pareto, brief-yield-9 R-ya9-5), placed as Add Plot places one, as
    /// one undo step — the same steps <see cref="AddStatisticsTableAsync"/> takes.
    /// </summary>
    public async Task<PlotContainerViewModel> AddPresetPlotAsync(PlotContainerConfig pc)
    {
        (pc.Left, pc.Top) = ComputeNewPlotPosition(pc.Width, pc.Height);
        var container = await LoadPlotContainerConfigAsync(pc, configDir: "");
        InternalRemoveContainer(container);
        UndoRedo.Do(new AddPlotCommand(container, this));
        return container;
    }

    // ---- New-plot auto-placement ------------------------------------
    //
    //  Goal (per spec): drop a newly-added plot somewhere convenient.
    //   1. If no existing plot is visible in the current viewport, center the new
    //      plot in the viewport.
    //   2. Otherwise infer an approximate grid (cell size + margins) from the
    //      in-view plots and place the new plot in the next grid slot, growing the
    //      grid as a square. With no user moves the fill order is:
    //        (1,1)(1,2)(2,1)(2,2)(1,3)(2,3)(3,3)(1,4)(2,4)(3,4)(4,4)(1,5)... (row,col)
    //      i.e. each new ring fills the new rightmost column top-to-bottom, then the
    //      new bottom row left-to-right. The next slot is chosen from the COUNT of
    //      in-view plots, so the canonical cascade reproduces that order exactly.

    private const double PlacementMargin = 24.0;   // logical px gap between grid cells
    private const double PlacementCluster = 0.40;   // cluster tolerance as a fraction of cell size

    /// <summary>
    /// Computes the logical (Left, Top) for a new plot of size (w, h). See the section
    /// comment above for the algorithm. Falls back to a simple cascade when the viewport
    /// size is unavailable (no CanvasSizeProvider wired).
    /// </summary>
    private (double Left, double Top) ComputeNewPlotPosition(double w, double h)
    {
        // Visible logical viewport. Without a canvas size we cannot reason about "in view",
        // so fall back to the historical cascade.
        if (CanvasSizeProvider is null)
            return (30 + _plots.Count * 30, 30 + _plots.Count * 30);

        var (canvasW, canvasH) = CanvasSizeProvider();
        if (canvasW <= 0 || canvasH <= 0)
            return (30 + _plots.Count * 30, 30 + _plots.Count * 30);

        double zoom = _zoomLevel > 0 ? _zoomLevel : 1.0;
        double vx0  = -_viewOffsetX / zoom;
        double vy0  = -_viewOffsetY / zoom;
        double vx1  = (canvasW - _viewOffsetX) / zoom;
        double vy1  = (canvasH - _viewOffsetY) / zoom;

        // Plots whose logical rect intersects the visible viewport.
        var inView = _plots.Where(p =>
            p.Left < vx1 && p.Left + p.Width  > vx0 &&
            p.Top  < vy1 && p.Top  + p.Height > vy0).ToList();

        // Case 1: nothing in view -> center the new plot in the viewport.
        if (inView.Count == 0)
        {
            double cx = (vx0 + vx1) / 2.0;
            double cy = (vy0 + vy1) / 2.0;
            return (cx - w / 2.0, cy - h / 2.0);
        }

        // Case 2: infer an approximate grid from the in-view plots.
        // Cell size = median in-view plot size (robust to one odd-sized plot).
        double cellW = Median(inView.Select(p => p.Width))  is { } mw && mw > 0 ? mw : w;
        double cellH = Median(inView.Select(p => p.Height)) is { } mh && mh > 0 ? mh : h;

        // Cluster the in-view origins into columns (by Left) and rows (by Top). The cluster
        // tolerance scales with cell size so small drags don't fragment the grid.
        var colXs = ClusterSorted(inView.Select(p => p.Left), cellW * PlacementCluster);
        var rowYs = ClusterSorted(inView.Select(p => p.Top),  cellH * PlacementCluster);

        // Grid origin = top-left of the inferred grid; step = cell size + margin (use the
        // observed column/row spacing when available, else cell size + default margin).
        double originX = colXs[0];
        double originY = rowYs[0];
        double stepX   = colXs.Count > 1 ? colXs[1] - colXs[0] : cellW + PlacementMargin;
        double stepY   = rowYs.Count > 1 ? rowYs[1] - rowYs[0] : cellH + PlacementMargin;
        if (stepX <= 0) stepX = cellW + PlacementMargin;
        if (stepY <= 0) stepY = cellH + PlacementMargin;

        // Next slot in the canonical fill order, from the in-view count (1-based index).
        var (row, col) = GridSlotForIndex(inView.Count + 1);

        // If the user moved plots so the canonical slot is already occupied, scan forward
        // in fill order for the first free (row, col) so the new plot doesn't land on one.
        var occupied = new HashSet<(int, int)>();
        foreach (var p in inView)
        {
            int c = NearestIndex(colXs, p.Left, stepX);
            int r = NearestIndex(rowYs, p.Top,  stepY);
            occupied.Add((r, c));
        }
        for (int probe = inView.Count + 1; occupied.Contains((row, col)); probe++)
            (row, col) = GridSlotForIndex(probe + 1);

        double left = originX + (col - 1) * stepX;
        double top  = originY + (row - 1) * stepY;

        // Visibility guarantee (per spec): the user must always SEE the newly-added plot. If the grid
        // slot would fall outside the viewport — e.g. the in-view plots already fill the visible area,
        // so the grid grows off-screen — place the new plot INSIDE the viewport instead. Otherwise the
        // user presses "Add Plot" and nothing appears to happen.
        if (left < vx0 || top < vy0 || left + w > vx1 || top + h > vy1)
            (left, top) = PlaceInsideViewport(w, h, vx0, vy0, vx1, vy1, inView.Count);

        return (left, top);
    }

    /// <summary>
    /// Places a new plot of size (w, h) inside the visible viewport: cascaded from the top-left by the
    /// in-view plot count so consecutive adds don't perfectly stack, and clamped so the plot stays fully
    /// visible (or, when the plot is larger than the viewport, pinned to the top-left so its title shows).
    /// </summary>
    private static (double Left, double Top) PlaceInsideViewport(
        double w, double h, double vx0, double vy0, double vx1, double vy1, int inViewCount)
    {
        const double margin = 24.0, cascade = 28.0;
        double left    = vx0 + margin + inViewCount * cascade;
        double top     = vy0 + margin + inViewCount * cascade;
        double maxLeft = Math.Max(vx0, vx1 - w);   // collapses to vx0 when the plot is wider than the view
        double maxTop  = Math.Max(vy0, vy1 - h);
        return (Math.Clamp(left, vx0, maxLeft), Math.Clamp(top, vy0, maxTop));
    }

    /// <summary>
    /// Maps a 1-based add index to a (row, col) grid slot (both 1-based). The grid grows as a
    /// square: ring n (indices (n-1)^2+1..n^2) fills the new rightmost column n top-to-bottom
    /// (rows 1..n), then the new bottom row n left-to-right (cols 1..n-1). Reproduces the spec
    /// sequence (1,1)(1,2)(2,1)(2,2)(1,3)(2,3)(3,3)(1,4)...
    /// </summary>
    private static (int Row, int Col) GridSlotForIndex(int k)
    {
        if (k < 1) k = 1;
        int n = (int)Math.Ceiling(Math.Sqrt(k));
        int p = k - (n - 1) * (n - 1);   // 1-based position within ring n (1..2n-1)
        return p <= n ? (p, n) : (n, p - n);
    }

    /// <summary>Median of a sequence, or null when empty.</summary>
    private static double? Median(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        if (sorted.Count == 0) return null;
        int mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2.0;
    }

    /// <summary>
    /// Clusters near-equal values (within <paramref name="tol"/>) and returns the sorted list of
    /// cluster centers (means). Used to recover the distinct column-X or row-Y lines of an
    /// approximate grid from in-view plot origins.
    /// </summary>
    private static List<double> ClusterSorted(IEnumerable<double> values, double tol)
    {
        var sorted = values.OrderBy(v => v).ToList();
        var centers = new List<double>();
        if (sorted.Count == 0) return centers;
        if (tol <= 0) tol = 1.0;

        double sum = sorted[0];
        int    cnt = 1;
        double anchor = sorted[0];
        for (int i = 1; i < sorted.Count; i++)
        {
            if (sorted[i] - anchor <= tol)
            {
                sum += sorted[i];
                cnt++;
            }
            else
            {
                centers.Add(sum / cnt);
                sum = sorted[i];
                cnt = 1;
                anchor = sorted[i];
            }
        }
        centers.Add(sum / cnt);
        return centers;
    }

    /// <summary>
    /// Returns the 1-based index of the cluster center nearest <paramref name="value"/>.
    /// <paramref name="step"/> is unused for the lookup but documents the expected spacing.
    /// </summary>
    private static int NearestIndex(List<double> centers, double value, double step)
    {
        _ = step;
        int best = 0;
        double bestD = double.MaxValue;
        for (int i = 0; i < centers.Count; i++)
        {
            double d = Math.Abs(centers[i] - value);
            if (d < bestD) { bestD = d; best = i; }
        }
        return best + 1;   // 1-based
    }

    public void RemoveSelected()
    {
        var toRemove = _plots.Where(p => p.IsSelected).ToList();
        if (toRemove.Count == 0) return;
        // Do() executes immediately (removes containers) and records for undo.
        UndoRedo.Do(new RemovePlotsCommand(toRemove, this));
    }

    /// <summary>
    /// Deletes all selected items as a single undoable compound action.
    /// Selected InfoBox markers are removed from their traces; selected plot
    /// containers are removed from the display.
    ///
    /// Composite undo order (reverse): containers restored first, then markers
    /// — markers must have their containers present when they are re-added.
    /// </summary>
    public void DeleteSelected()
    {
        if (SelectedAnnotation is { } annotation)
        {
            UndoRedo.Do(new RemoveAnnotationCommand(this, SelectedAnnotationIndex, annotation));
            return;
        }
        var cmds = new List<IUndoableCommand>();

        // Collect marker-remove commands (one per selected marker).
        foreach (var box in _markerInfoBoxes.Where(m => m.IsSelected))
            cmds.Add(new RemoveMarkerCommand(box.Marker, box.Trace, box.Container, this));

        // A selected legend — floating, or docked in its plot — is turned OFF for that plot (owner, 2026-10-25). Its plot
        // stays; a plot selected as well goes with its legend, so only the survivors' legends are recorded.
        foreach (var c in _plots.Where(p => !p.IsSelected
                     && (p.IsLegendSelected || _legendBoxes.Any(b => b.IsSelected && b.Container == p))))
            cmds.Add(new SetLegendCommand(c, c.PlotVM.Plot.Legend, c.PlotVM.Plot.LegendPos,
                                          LegendPlacement.Off, new PlotPoint(double.NaN, double.NaN)));

        foreach (var table in _markerTables.Where(table => table.IsSelected && !table.Container.IsSelected))
            cmds.Add(new SetMarkerTableCommand(this, table.Container, false));

        // Collect plot-remove commands (one per selected container).
        var toRemove = _plots.Where(p => p.IsSelected).ToList();
        if (toRemove.Count > 0)
            cmds.Add(new RemovePlotsCommand(toRemove, this));

        if (AllAnnotationsSelected)
        {
            for (int index = _annotations.Count - 1; index >= 0; index--)
                cmds.Add(new RemoveAnnotationCommand(this, index, _annotations[index]));
            SetAnnotationSelection(-1);
        }

        // Selected display controls, locked or not: deleting is not a move (brief-ddl-5 R-ddl5-9).
        if (_controls.Any(c => c.IsSelected))
            cmds.Add(new RemoveControlsCommand(this, _controls.Where(c => c.IsSelected).ToList()));

        if (cmds.Count == 0) return;

        // Execute all removals as one reversible compound command.
        UndoRedo.Do(new CompositeCommand(cmds));
    }

    // ---- Marker frequency step (arrow keys) -------------------------

    public void IncrementSelectedMarkers() => StepSelectedMarkers(+1);
    public void DecrementSelectedMarkers() => StepSelectedMarkers(-1);

    private void StepSelectedMarkers(int delta)
    {
        foreach (var box in _markerInfoBoxes.Where(m => m.IsSelected))
        {
            var freqs = box.Trace.Data?.Frequencies;
            if (freqs is null || freqs.Length == 0) continue;

            // Find the data index nearest to the marker's current frequency.
            int fi   = 0;
            double best = double.MaxValue;
            for (int i = 0; i < freqs.Length; i++)
            {
                double d = Math.Abs(freqs[i] - box.Marker.Freq);
                if (d < best) { best = d; fi = i; }
            }

            fi = Math.Clamp(fi + delta, 0, freqs.Length - 1);
            box.Marker.Freq = freqs[fi];

            // Stability circle markers use PositionStatic (world coords) for glyph
            // placement, not Freq.  Reset to origin first so the snap always lands
            // on the point of the new circle closest to the Smith-chart centre (0,0).
            if (box.Trace.IsStabilityCircle)
            {
                box.Marker.PositionStatic = System.Numerics.Vector2.Zero;
                box.Trace.SnapMarkerToStabilityCircle(box.Marker, fi);
            }

            box.OnMarkerMoved();
            box.Container.RequestPlotRedraw();
        }
    }

    public void RemovePlot(PlotContainerViewModel container)
    {
        Gesture.Note("removePlot", $"{container.PlotVM.Plot.PlotType} traces={container.PlotVM.Plot.Traces.Count}");
        UndoRedo.Do(new RemovePlotsCommand(new[] { container }, this));
    }

    // ---- Plot selection ---------------------------------------------

    /// <summary>
    /// Selects only <paramref name="vm"/> (or nothing if null) and deselects
    /// all plots and all InfoBoxes — the "regular click" path.
    /// </summary>
    public void SelectOnly(PlotContainerViewModel? vm)
    {
        SetAnnotationSelection(-1);
        foreach (var p in _plots) { p.IsSelected = false; p.IsLegendSelected = false; }
        foreach (var m in Boxes)  m.IsSelected = false;
        DeselectControls();
        if (vm is not null)
        {
            vm.IsSelected = true;
            BringToFront(vm);
        }
        RefreshSelection();
    }

    /// <summary>
    /// Deselects everything selectable in this display — <b>Escape</b> (owner, 2026-08-18:
    /// <i>"Pressing &lt;esc&gt; key with a Data Display in focus should cause anything selected to be
    /// unselected. This includes markers, bitmaps, plots, etc."</i>).
    ///
    /// <para><b>The exact inverse of <see cref="SelectAll"/>, and deliberately written as its mirror
    /// rather than as <c>SelectOnly(null)</c></b> — the two must stay in step, and a reader comparing
    /// them should be able to see that they cover the same collections. Everything a Data Display can
    /// select lives in one of those two: a plot container, or a marker info box (which is how a
    /// selected MARKER is represented — the glyph and its box are one selectable thing).</para>
    /// </summary>
    public void DeselectAll()
    {
        SetAnnotationSelection(-1);
        foreach (var p in _plots) { p.IsSelected = false; p.IsLegendSelected = false; }
        foreach (var m in Boxes)  m.IsSelected = false;
        DeselectControls();
        RefreshSelection();
    }

    /// <summary>Selects everything selectable in this display (Ctrl/Cmd+A): every plot AND every marker
    /// info box.</summary>
    public void SelectAll()
    {
        SetAnnotationSelection(-1);
        foreach (var p in _plots) p.IsSelected = true;
        foreach (var m in Boxes)  m.IsSelected = true;
        foreach (var c in _controls) c.IsSelected = true;
        RefreshSelection();
        AllAnnotationsSelected = _annotations.Count > 0;
        OnPropertyChanged(nameof(SelectedAnnotation));
        OnPropertyChanged(nameof(HasAnySelection));
        OnPropertyChanged(nameof(SelectedControl));
        SelectionChanged?.Invoke();
    }

    /// <summary>
    /// Toggles <paramref name="vm"/> selection without disturbing any other
    /// selected items — the Ctrl+click path.
    /// </summary>
    public void ToggleSelect(PlotContainerViewModel vm)
    {
        vm.IsLegendSelected = false;
        vm.IsSelected = !vm.IsSelected;
        if (vm.IsSelected) BringToFront(vm);
        RefreshSelection();
    }

    // ---- InfoBox selection ------------------------------------------

    /// <summary>
    /// Selects only <paramref name="vm"/> (or nothing if null) and deselects
    /// all plots and all InfoBoxes — the "regular click" path.
    /// </summary>
    public void SelectOnly(CanvasBoxViewModel? vm)
    {
        SetAnnotationSelection(-1);
        foreach (var p in _plots) { p.IsSelected = false; p.IsLegendSelected = false; }
        foreach (var m in Boxes)  m.IsSelected = false;
        DeselectControls();
        if (vm is not null) vm.IsSelected = true;
        RefreshSelection();
    }

    /// <summary>
    /// Toggles <paramref name="vm"/> selection without disturbing any other
    /// selected items — the Ctrl+click path.
    /// </summary>
    public void ToggleSelect(CanvasBoxViewModel vm)
    {
        vm.IsSelected = !vm.IsSelected;
        OnPropertyChanged(nameof(HasAnySelection));
    }

    /// <summary>
    /// Selects every InfoBox that belongs to <paramref name="container"/>,
    /// clearing all plot and other-container InfoBox selections.
    /// This is the "Select All Markers" context-menu action.
    /// </summary>
    public void SelectAllMarkersForContainer(PlotContainerViewModel container)
    {
        foreach (var p in _plots) { p.IsSelected = false; p.IsLegendSelected = false; }
        foreach (var b in _legendBoxes) b.IsSelected = false;
        foreach (var table in _markerTables) table.IsSelected = false;
        foreach (var m in _markerInfoBoxes) m.IsSelected = m.Container == container;
        RefreshSelection();
    }

    /// <summary>
    /// Selects every plot container and marker InfoBox whose screen-space bounds
    /// intersect <paramref name="screenRect"/> (in <c>_plotCanvas</c>-relative pixels).
    /// When <paramref name="addToSelection"/> is true the existing selection is
    /// preserved and only newly intersecting items are added; otherwise only
    /// intersecting items end up selected.
    ///
    /// Intentionally only mutates <see cref="PlotContainerViewModel.IsSelected"/>
    /// and <see cref="MarkerInfoBoxViewModel.IsSelected"/> when the value would
    /// actually change, to avoid triggering redundant <c>RequestPlotRedraw</c>
    /// calls on every mouse-move pixel during a drag.
    /// </summary>
    public void SelectItemsInRect(Rect screenRect, bool addToSelection)
    {
        bool own = _marquee is null;
        if (own) BeginDragSelect(addToSelection);
        var m = _marquee!;

        foreach (var (p, rect) in m.Plots)
        {
            bool newSelected = m.Kept.Contains(p) || screenRect.Intersects(rect);
            if (p.IsSelected != newSelected) p.IsSelected = newSelected;   // a marquee selects; it does not restack
        }
        foreach (var (b, rect) in m.Boxes)
        {
            bool newSelected = m.Kept.Contains(b) || screenRect.Intersects(rect);
            if (b.IsSelected != newSelected) b.IsSelected = newSelected;
        }
        foreach (var (c, rect) in m.Controls)
        {
            bool newSelected = m.Kept.Contains(c) || screenRect.Intersects(rect);
            if (c.IsSelected != newSelected) c.IsSelected = newSelected;
        }

        if (own) EndDragSelect();
        else OnPropertyChanged(nameof(HasAnySelection));
    }

    /// <summary>A marquee in progress: what it measured when it started and what it keeps whatever it covers.</summary>
    private sealed record Marquee(
        HashSet<object> Kept,
        List<(PlotContainerViewModel Item, Rect Rect)> Plots,
        List<(CanvasBoxViewModel Item, Rect Rect)> Boxes,
        List<(ControlContainerViewModel Item, Rect Rect)> Controls);

    private Marquee? _marquee;

    /// <summary>
    /// A marquee starts: each item's screen rectangle is measured once (a plot by its card, what it draws, not its
    /// canvas), and with <paramref name="addToSelection"/> what is selected now stays selected. Until
    /// <see cref="EndDragSelect"/> the selection is shown on the canvas but not published to the Properties panel, which
    /// would otherwise build a plot's or a control's inspector each time the sweep passes over exactly one of them.
    /// </summary>
    public void BeginDragSelect(bool addToSelection)
    {
        var kept = new HashSet<object>();
        if (addToSelection)
        {
            foreach (var p in _plots)    if (p.IsSelected) kept.Add(p);
            foreach (var b in Boxes)     if (b.IsSelected) kept.Add(b);
            foreach (var c in _controls) if (c.IsSelected) kept.Add(c);
        }
        _marquee = new Marquee(
            kept,
            _plots.Select(p => (p, PlotHitRect(p))).ToList(),
            Boxes.Where(b => b is not MarkerInfoBoxViewModel mb || mb.IsBoxVisible)   // a hidden info box is not there to select
                 .Select(b => (b, new Rect(b.ViewLeft, b.ViewTop, b.BoxWidth, b.BoxHeight))).ToList(),
            _controls.Select(c => (c, new Rect(c.ViewLeft, c.ViewTop, c.ViewWidth, c.ViewHeight))).ToList());
    }

    /// <summary>The marquee ends: the selection it left is published once.</summary>
    public void EndDragSelect()
    {
        if (_marquee is null) return;
        _marquee = null;
        RefreshSelection();
    }

    /// <summary>A plot's card on screen — the rectangle it draws, outlines when selected and takes the pointer over.</summary>
    private static Rect PlotHitRect(PlotContainerViewModel p)
    {
        if (p.ViewWidth <= 0 || p.ViewHeight <= 0)
            return new Rect(p.ViewContainerLeft, p.ViewTop, p.ViewTotalWidth, p.ViewHeight);
        var (l, r) = PlotCanvasGeometry.CardSpan(p.PlotVM.Plot, p.ViewWidth, p.ViewHeight,
            p.LeftLabelStrips.Count, p.RightLabelStrips.Count, p.LabelStripViewWidth);
        return new Rect(p.ViewLeft + l, p.ViewTop, Math.Max(0, r - l), p.ViewHeight);
    }

    // A drag that starts on an unselected item selects it on the canvas at once but tells the Properties panel only
    // when it ends: building a plot's inspector (a card per trace) at the first step of the drag stalled the drag.
    private bool _selectionHeld, _selectionPending;

    /// <summary>Selects <paramref name="select"/> for a drag without publishing it until <see cref="EndMoveOperation"/>.</summary>
    private void SelectHeld(Action select)
    {
        _selectionHeld = true;
        select();
    }

    private void ReleaseHeldSelection()
    {
        if (!_selectionHeld) return;
        _selectionHeld = false;
        if (_selectionPending) { _selectionPending = false; RefreshSelection(); }
    }

    /// <summary>Starts a move from a plot's body: it is selected first when it is not.</summary>
    internal void BeginMoveFromPlot(PlotContainerViewModel vm)
    {
        if (!vm.IsSelected) SelectHeld(() => SelectOnly(vm));
        BeginMoveOperation();
    }

    internal void RefreshSelection()
    {
        if (_selectionHeld)
        {
            _selectionPending = true;
            OnPropertyChanged(nameof(HasAnySelection));
            return;
        }
        if (_plots.Any(p => p.IsSelected || p.IsLegendSelected) || Boxes.Any(box => box.IsSelected)
            || _controls.Any(c => c.IsSelected))
            SetAnnotationSelection(-1);
        var selected = _plots.Where(p => p.IsSelected).ToList();
        SingleSelectedPlot = selected.Count == 1 ? selected[0] : null;
        OnPropertyChanged(nameof(HasAnySelection));
        OnPropertyChanged(nameof(SelectedControl));
        SelectionChanged?.Invoke();
    }

    // ---- Coordinated move -------------------------------------------

    /// <summary>
    /// Moves all currently-selected plots and InfoBoxes by (dx, dy) in
    /// logical (pre-zoom) coordinates.  Called during plot-container drag.
    /// </summary>
    /// <param name="modifiers">During a drag (<see cref="BeginMoveOperation"/> first): Shift keeps the move to one axis,
    /// whichever the pointer has travelled further along, and Alt makes the drag a duplicate — the selection stays where it
    /// is and a copy lands where it is dropped (<see cref="DuplicateDragArmed"/>). Both are read on every step, as the
    /// schematic reads them, so either can be pressed or let go partway through the drag.</param>
    public void MoveSelected(double dx, double dy, PlotContainerViewModel? anchor = null,
        Avalonia.Input.KeyModifiers modifiers = Avalonia.Input.KeyModifiers.None)
    {
        if (_moveStartPlots is null)
        {
            TranslateSelected(dx, dy);   // not a drag (a nudge, a script): a plain step
            return;
        }
        _moveRawDx += dx;
        _moveRawDy += dy;
        var (tx, ty) = MoveTarget(anchor, modifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift));
        SetDuplicateDragArmed(modifiers.HasFlag(Avalonia.Input.KeyModifiers.Alt) && HasDuplicableSelection, tx, ty);
        // Armed, the originals go back to where they started; the ghost shows where the copy will land.
        if (DuplicateDragArmed) (tx, ty) = (0, 0);
        TranslateSelected(tx - _moveAppliedDx, ty - _moveAppliedDy);
        _moveAppliedDx = tx;
        _moveAppliedDy = ty;
    }

    private void TranslateSelected(double dx, double dy)
    {
        if (dx == 0 && dy == 0) return;
        // A plot with Lock Position on stays where it is, and so do its boxes; the rest of the selection moves.
        foreach (var p in _plots.Where(p => p.IsSelected && !p.IsPositionLocked))
        {
            p.Left += dx;
            p.Top  += dy;
        }
        foreach (var m in MovingBoxes())
            m.TranslateLogical(dx, dy);
        MoveControls(dx, dy);
    }

    /// <summary>
    /// The boxes a plot move carries: every selected one, and every marker info box and floating legend of a
    /// selected plot whether it is selected or not — a plot's labels keep their place relative to it, rather
    /// than staying behind on the canvas when it is dragged.
    /// </summary>
    private IEnumerable<CanvasBoxViewModel> MovingBoxes()
        => Boxes.Where(m => !m.IsPositionLocked && (m.IsSelected || m.Container is { IsSelected: true, IsPositionLocked: false }));

    // ---- InfoBox group drag (absolute window positions) -------------
    //  Called from MarkerInfoBoxView when the user drags a selected InfoBox.
    //  All currently-selected InfoBoxes are dragged together using the same
    //  reference point so their relative layout is preserved.

    /// <summary>The box the pointer is dragging, whose corner the grid snaps (the rest keep their offsets to it).</summary>
    private CanvasBoxViewModel? _boxDragAnchor;

    internal void StartInfoBoxGroupDrag(Point windowPt, CanvasBoxViewModel? grabbed = null)
    {
        _boxDragAnchor = grabbed ?? Boxes.FirstOrDefault(m => m.IsSelected);
        _boxDragPress = windowPt;
        // Capture pre-drag logical positions for undo before the drag starts.
        _moveStartInfoBoxes = Boxes
            .Where(m => m.IsSelected && !m.IsPositionLocked)
            .Select(m => (m, m.LogicalLeft, m.LogicalTop))
            .ToList();

        // A box with Lock Position on (a marker table) stays selected and stays put.
        foreach (var m in Boxes)
            if (m.IsSelected && !m.IsPositionLocked) m.StartDrag(windowPt);
    }

    /// <summary>Where the box drag was pressed, for Shift's one-axis move.</summary>
    private Point _boxDragPress;

    /// <param name="ortho">Shift: the boxes keep to the axis the pointer has gone further along from the press.</param>
    internal void UpdateInfoBoxGroupDrag(Point windowPt, bool ortho = false)
    {
        if (ortho)
        {
            var d = windowPt - _boxDragPress;
            windowPt = Math.Abs(d.Y) >= Math.Abs(d.X) ? new Point(_boxDragPress.X, windowPt.Y)
                                                      : new Point(windowPt.X, _boxDragPress.Y);
        }
        foreach (var m in Boxes)
            if (m.IsSelected) m.UpdateDrag(windowPt);

        // The grid, when it is on: the grabbed box's corner lands on it, and every box dragged with it moves by the
        // same amount so the group keeps its layout.
        if (GridStep > 0 && _boxDragAnchor is { IsDragging: true } a)
        {
            double dx = SnapToGrid(a.LogicalLeft) - a.LogicalLeft;
            double dy = SnapToGrid(a.LogicalTop)  - a.LogicalTop;
            if (dx != 0 || dy != 0)
                foreach (var m in Boxes)
                    if (m.IsSelected) m.OffsetDrag(dx, dy);
        }
    }

    internal void EndInfoBoxGroupDrag()
    {
        foreach (var m in Boxes)
            if (m.IsSelected) m.EndDrag();

        // A legend just lifted out of its plot: the lift and the move are ONE step, from the docked placement to the
        // floating box where it was dropped — undo puts it back in the plot rather than leaving it floating there.
        if (_pendingLift is { } lift)
        {
            _pendingLift = null;
            _moveStartInfoBoxes = null;
            var plot = lift.Container.PlotVM.Plot;
            UndoRedo.Push(new SetLegendCommand(lift.Container, lift.From, new PlotPoint(double.NaN, double.NaN),
                                               LegendPlacement.Floating, plot.LegendPos));
            return;
        }

        // Push an undo command if anything actually moved.
        if (_moveStartInfoBoxes is { Count: > 0 })
        {
            var ibSnaps = _moveStartInfoBoxes.Select(s => new InfoBoxMoveSnapshot(
                s.Vm, s.Left, s.Top, s.Vm.LogicalLeft, s.Vm.LogicalTop)).ToList();

            bool anyMoved = ibSnaps.Any(s => s.StartLogLeft != s.EndLogLeft || s.StartLogTop != s.EndLogTop);
            if (anyMoved)
                UndoRedo.Push(new MovePlotsCommand(
                    System.Array.Empty<PlotMoveSnapshot>(), ibSnaps));
        }
        _moveStartInfoBoxes = null;
    }

    // ---- Table scroll (Page Up / Page Down) -------------------------

    /// <summary>True when at least one SELECTED plot is a Table — the gate for the Page Up/Down and
    /// Home/End key commands. Without it those commands would report themselves executable with no
    /// table selected, and the key binding would mark the keystroke handled for a scroll that never
    /// happens, swallowing it from anything else in the display that wanted it.</summary>
    public bool HasSelectedTable
    {
        get
        {
            foreach (var p in _plots)
                if (p.IsSelected && p.PlotVM.Plot.PlotType == PlotType.Table) return true;
            return false;
        }
    }

    /// <summary>
    /// Page Up / Page Down: scrolls every SELECTED Table plot by one full page (positive = down /
    /// later rows, negative = up). Non-table selections and unselected plots are untouched, so the
    /// keystroke is a no-op unless a table is actually selected.
    /// </summary>
    /// <remarks>
    /// The row geometry comes from <see cref="TableRenderer.ScrollMetrics"/> so the step matches what
    /// is drawn — a summary table reserves a title band above the grid, which a local FontSize-based
    /// calculation does not know about. <c>ViewHeight</c> is the canvas the renderer gets: a Table is
    /// not a complex plot type, so its top/bottom label extras are both zero and ViewHeight is exactly
    /// Height * zoom.
    /// </remarks>
    public void ScrollSelectedTable(int pageDirection)
    {
        foreach (var container in _plots)
        {
            if (!container.IsSelected) continue;
            var plot = container.PlotVM.Plot;
            if (plot.PlotType != PlotType.Table) continue;

            float zoom = (float)(container.ZoomLevel > 0 ? container.ZoomLevel : 1.0);
            var (pageRows, maxScroll) = TableRenderer.ScrollMetrics(
                plot, (container.ViewWidth, container.ViewHeight), zoom);

            int newScroll = Math.Clamp(
                plot.TableViewScrollIndex + pageDirection * pageRows, 0, maxScroll);
            if (newScroll == plot.TableViewScrollIndex) continue;

            plot.TableViewScrollIndex = newScroll;
            container.RequestPlotRedraw();
        }
    }

    /// <summary>
    /// Home / End: jumps every SELECTED Table plot to its first row (<paramref name="toEnd"/> false)
    /// or its last page (true). Same selection rule as <see cref="ScrollSelectedTable"/>.
    /// </summary>
    /// <remarks>
    /// "Bottom" is the LAST PAGE, not the last row — scrolling until the final row sits alone at the
    /// top would leave the rest of the table blank. <c>MaxScroll</c> from
    /// <see cref="TableRenderer.ScrollMetrics"/> is the same bound <c>BuildLayout</c> clamps to, so
    /// End lands exactly where a Page Down run would stop.
    /// </remarks>
    public void ScrollSelectedTableToEdge(bool toEnd)
    {
        foreach (var container in _plots)
        {
            if (!container.IsSelected) continue;
            var plot = container.PlotVM.Plot;
            if (plot.PlotType != PlotType.Table) continue;

            var (_, maxScroll) = TableRenderer.ScrollMetrics(
                plot, (container.ViewWidth, container.ViewHeight), 
                (float)(container.ZoomLevel > 0 ? container.ZoomLevel : 1.0));

            int newScroll = toEnd ? maxScroll : 0;
            if (newScroll == plot.TableViewScrollIndex) continue;

            plot.TableViewScrollIndex = newScroll;
            container.RequestPlotRedraw();
        }
    }

    /// <summary>
    /// Returns the logical X coordinate of the right edge of the viewable DataDisplay area.
    /// Pass the DataDisplay control's actual screen width.
    /// </summary>
    public double GetViewableRightEdge(double dataDisplayScreenWidth)
    {
        double zoom = _zoomLevel > 0 ? _zoomLevel : 1.0;
        return (dataDisplayScreenWidth - _viewOffsetX) / zoom;
    }

    // ---- Zoom -------------------------------------------------------

    private const double ZoomStep = 1.25;
    private const double ZoomMin  = 0.1;
    private const double ZoomMax  = 8.0;

    // ── Zoom box (the toolbar's magnifier) ────────────────────────────────────

    private bool _zoomBoxArmed;

    /// <summary>
    /// True while the magnifier is armed and the next left-drag on the canvas draws a zoom window
    /// rather than a selection rectangle (owner, 2026-09-11 — the toolbar's Zoom In button ARMS and
    /// no longer zooms).
    ///
    /// <para>Per TAB, because each tab is its own canvas with its own zoom. Arming one and switching
    /// to another would otherwise leave a crosshair over a canvas nobody armed.</para>
    /// </summary>
    public bool ZoomBoxArmed
    {
        get => _zoomBoxArmed;
        private set => SetProperty(ref _zoomBoxArmed, value);
    }

    /// <summary>Arms the magnifier, or disarms it when it is already on — one button, two states.</summary>
    public void ToggleZoomBox()
    {
        DrawingTool = AnnotationTool.None;
        MarkerToolArmed = false;
        ZoomBoxArmed = !ZoomBoxArmed;
    }

    /// <summary>Disarms the magnifier. Returns true when it WAS armed, which is what lets Escape
    /// unwind it before reaching the selection.</summary>
    public bool DisarmZoomBox()
    {
        if (!_zoomBoxArmed) return false;
        ZoomBoxArmed = false;
        return true;
    }

    /// <summary>
    /// Frames exactly the canvas rectangle the user drew, in canvas-local pixels. Same arithmetic as
    /// <see cref="FitAll"/> with the drawn box standing in for the content bounds, so the two cannot
    /// disagree about what "centred with this much of it visible" means — but with no padding, since
    /// the box IS the request. A box of a different aspect ratio than the canvas is LETTERBOXED, not
    /// cropped: everything inside it is visible afterwards.
    /// </summary>
    public void ZoomToScreenRect(double left, double top, double width, double height,
                                 double canvasW, double canvasH)
    {
        if (width <= 0 || height <= 0 || canvasW <= 0 || canvasH <= 0) return;
        double zoom = _zoomLevel > 0 ? _zoomLevel : 1.0;

        // Canvas pixels -> content units, which is what the offsets below are expressed in.
        double contentL = (left - _viewOffsetX) / zoom;
        double contentT = (top  - _viewOffsetY) / zoom;
        double contentW = width  / zoom;
        double contentH = height / zoom;

        double newZoom = Math.Clamp(Math.Min(canvasW / contentW, canvasH / contentH), ZoomMin, ZoomMax);

        _zoomLevel   = newZoom;
        _viewOffsetX = (canvasW - contentW * newZoom) / 2.0 - contentL * newZoom;
        _viewOffsetY = (canvasH - contentH * newZoom) / 2.0 - contentT * newZoom;

        OnPropertyChanged(nameof(ZoomLevel));
        OnPropertyChanged(nameof(ViewOffsetX));
        OnPropertyChanged(nameof(ViewOffsetY));
        PropagateViewProperties();
    }

    public void ZoomIn()  => ZoomLevel = Math.Min(ZoomMax, ZoomLevel * ZoomStep);
    public void ZoomOut() => ZoomLevel = Math.Max(ZoomMin, ZoomLevel / ZoomStep);

    public void ZoomAtPoint(double screenX, double screenY, double factor)
    {
        double newZoom = Math.Clamp(_zoomLevel * factor, ZoomMin, ZoomMax);
        double scale   = newZoom / _zoomLevel;

        _viewOffsetX = screenX - (screenX - _viewOffsetX) * scale;
        _viewOffsetY = screenY - (screenY - _viewOffsetY) * scale;
        _zoomLevel   = newZoom;

        OnPropertyChanged(nameof(ZoomLevel));
        OnPropertyChanged(nameof(ViewOffsetX));
        OnPropertyChanged(nameof(ViewOffsetY));
        PropagateViewProperties();
    }

    public void FitAll(double canvasW, double canvasH)
    {
        if (_plots.Count == 0 || canvasW <= 0 || canvasH <= 0)
        {
            ZoomLevel   = 1.0;
            ViewOffsetX = 0.0;
            ViewOffsetY = 0.0;
            return;
        }

        double minL = _plots.Min(p => p.Left);
        double minT = _plots.Min(p => p.Top);
        double maxR = _plots.Max(p => p.Left + p.Width);
        double maxB = _plots.Max(p => p.Top  + p.Height);

        double contentW = maxR - minL;
        double contentH = maxB - minT;
        if (contentW <= 0 || contentH <= 0) return;

        const double padding = 0.9;
        double zoom = Math.Clamp(
            Math.Min(canvasW / contentW, canvasH / contentH) * padding,
            ZoomMin, ZoomMax);

        double offsetX = (canvasW - contentW * zoom) / 2.0 - minL * zoom;
        double offsetY = (canvasH - contentH * zoom) / 2.0 - minT * zoom;

        _zoomLevel   = zoom;
        _viewOffsetX = offsetX;
        _viewOffsetY = offsetY;
        OnPropertyChanged(nameof(ZoomLevel));
        OnPropertyChanged(nameof(ViewOffsetX));
        OnPropertyChanged(nameof(ViewOffsetY));
        PropagateViewProperties();
    }

    // ---- Save / Load helpers ----------------------------------------

    // One copy, in CircuitRF.Render.DataDisplay since RND-4, because `circuitrf render` reads the
    // same files: without the enum converter every PlotType/FreqUnit/MatrixType in a `.cdd` falls
    // back to its default, and a Smith plot opens as a Rect one — a display that draws and is wrong.
    internal static JsonSerializerOptions JsonOpts => DataDisplayJson.Options;

    /// <summary>
    /// Builds a <see cref="TabConfig"/> snapshot of this DataDisplay —
    /// zoom, offset, and all plot containers.
    /// Called by DisplayWindowViewModel.SaveAllAsync for each tab.
    /// </summary>
    internal TabConfig BuildTabConfig(string name, string configDir)
    {
        var tc = new TabConfig
        {
            Name        = name,
            ZoomLevel   = _zoomLevel,
            ViewOffsetX = _viewOffsetX,
            ViewOffsetY = _viewOffsetY,
            Annotations = _annotations.Count > 0 ? _annotations.ToList() : null,
            Controls    = ControlsForSave(),
        };
        foreach (var c in _plots)
        {
            var pc = BuildPlotContainerConfig(c, configDir, Library);
            pc.ZIndex = c.ZIndex;   // the stacking as it is now: the plot selected last is on top when reopened
            tc.Plots.Add(pc);
        }
        return tc;
    }

    /// <summary>
    /// Clears and restores the display from a <see cref="TabConfig"/>.
    /// Called by DisplayWindowViewModel.LoadAllAsync for each tab.
    /// </summary>
    internal async Task LoadFromTabConfigAsync(TabConfig tabConfig, string configDir)
    {
        foreach (var c in _plots) c.PlotNeedsRedraw -= OnContainerRedraw;
        _plots.Clear();
        _markerInfoBoxes.Clear();
        _legendBoxes.Clear();
        _markerTables.Clear();
        SetAnnotationSelection(-1);
        _annotations.Clear();
        if (tabConfig.Annotations is { } annotations)
            foreach (var annotation in annotations)
                _annotations.Add(annotation);
        LoadControls(tabConfig.Controls);
        RefreshSelection();

        foreach (var pc in tabConfig.Plots)
            await LoadPlotContainerConfigAsync(pc, configDir);
        await LoadControlSourcesAsync();

        _zoomLevel   = tabConfig.ZoomLevel   > 0 ? tabConfig.ZoomLevel : 1.0;
        _viewOffsetX = tabConfig.ViewOffsetX;
        _viewOffsetY = tabConfig.ViewOffsetY;
        OnPropertyChanged(nameof(ZoomLevel));
        OnPropertyChanged(nameof(ViewOffsetX));
        OnPropertyChanged(nameof(ViewOffsetY));
        PropagateViewProperties();

        // The initial AddPlot in the constructor leaves a stale undo entry;
        // loading a config replaces the entire display state so the stack is reset.
        UndoRedo.Clear();
    }

    // Loads a single PlotContainerConfig and appends the resulting container
    // to _plots, including SNP-library lookup, broken-entry fallback, and
    // marker restoration.  Returns the added container so callers such as
    // PasteFromConfigAsync can collect pasted containers.
    // Loads a single PlotContainerConfig and appends the resulting container to _plots. Returns the
    // added container so callers such as PasteFromConfigAsync can collect pasted containers.
    //
    // RND-4 (R-rnd4-2) split this in three. What is HERE is the two halves that need a library or a
    // view model: making every referenced source ready (an await, and a broken-entry placeholder for
    // one that is gone), and building the view models around the finished Plot. The middle — read the
    // config, build and resolve the traces, restore the markers and the axis window — is
    // PlotConfigLoader, below the UI firewall, which is what `circuitrf render` opens a `.cdd` with.
    private async Task<PlotContainerViewModel> LoadPlotContainerConfigAsync(PlotContainerConfig pc, string configDir)
    {
        await EnsureSourcesLoadedAsync(pc);

        var plot = PlotConfigLoader.LoadPlot(pc, new LibraryDataSources(Library));

        var plotVm    = new PlotViewModel(plot);
        var inspector = new PlotInspectorViewModel(plot, () => { }, Library);

        var container = new PlotContainerViewModel(plotVm, inspector, this)
        {
            Left    = pc.Left,
            Top     = pc.Top,
            Width   = pc.Width,
            Height  = pc.Height,
            Theme   = Theme,
            Library = Library,
            ZIndex  = pc.ZIndex,
        };
        if (pc.ZIndex >= _nextZIndex) _nextZIndex = pc.ZIndex + 1;
        _plots.Add(container);
        RebuildMarkerInfoBoxesForContainer(container);
        RebuildLegendBoxForContainer(container);
        RebuildMarkerTable(container);
        return container;
    }

    /// <summary>
    /// Makes every source this plot's traces reference resolvable BEFORE the plot is built: a
    /// cross-schematic ref or an absolute Touchstone is lazily loaded, a file that no longer exists
    /// becomes a broken-entry placeholder (which the trace guards deliberately accept, so the trace
    /// survives to be re-pointed rather than being silently dropped).
    ///
    /// <para>Separated from the build in RND-4. It is idempotent per path and touches only the
    /// library, so doing it for every trace first and building afterwards leaves exactly the library
    /// state — and therefore exactly the lookups — the interleaved version produced.</para>
    /// </summary>
    private async Task EnsureSourcesLoadedAsync(PlotContainerConfig pc)
    {
        if (Library is null) return;

        foreach (var traceConfig in pc.Traces)
        {
            if (traceConfig.SourcePath is null) continue;

            string? sref         = traceConfig.SourcePath;
            string? resolvedPath = Library.ResolveAbs(sref);

            if (resolvedPath is not null &&
                !string.IsNullOrEmpty(sref) && sref != DataSourceRef.Selected)
            {
                await Library.LoadFileAsync(resolvedPath);
            }

            if (resolvedPath is not null && !Library.Entries.Any(e =>
                    string.Equals(e.FilePath, resolvedPath, StringComparison.OrdinalIgnoreCase)))
            {
                if (File.Exists(resolvedPath)) await Library.LoadFileAsync(resolvedPath);
                else                          Library.AddBrokenEntry(resolvedPath);
            }

            // "Plot versus" may take its X from a DIFFERENT loaded file, which is a concrete path
            // and never the "Selected" sentinel.
            if (!string.IsNullOrEmpty(traceConfig.XSourcePath) &&
                Library.ResolveAbs(traceConfig.XSourcePath) is { } xAbs)
            {
                await Library.LoadFileAsync(xAbs);
            }
        }
    }

    /// <summary>
    /// Builds a <see cref="PlotContainerConfig"/> from a live container.
    /// Single authoritative location — both Save and Copy use this so new
    /// Plot properties only need to be added here.
    /// </summary>
    /// <param name="c">The container to snapshot.</param>
    /// <param name="configDir">
    /// Directory used to make trace source paths relative.
    /// Pass <see cref="string.Empty"/> when building an in-memory config
    /// (e.g. clipboard copy) where absolute paths are acceptable.
    /// </param>
    internal static PlotContainerConfig BuildPlotContainerConfig(
        PlotContainerViewModel c, string configDir,
        DataSourceLibraryViewModel? library = null)
    {
        var plot = c.PlotVM.Plot;
        var pc   = new PlotContainerConfig
        {
            Left     = c.Left,
            Top      = c.Top,
            Width    = c.Width,
            Height   = c.Height,
            PlotType = plot.PlotType,
            FreqUnit = plot.FreqUnits,
            CustomTitle     = plot.CustomTitle,
            CustomTitleOn   = plot.CustomTitleOn,
            TitleSize       = plot.TitleSize == 100 ? null : plot.TitleSize,
            Card            = plot.Card,
            Locked          = plot.PositionLocked,
            CustomXLabel    = plot.CustomXLabel,
            CustomXLabelOn  = plot.CustomXLabelOn,
            CustomYLabel    = plot.CustomYLabel,
            CustomYLabelOn  = plot.CustomYLabelOn,
            CustomY2Label   = plot.CustomY2Label,
            CustomY2LabelOn = plot.CustomY2LabelOn,
            TableViewAscendingSortOrder = plot.TableViewAscendingSortOrder,
            TableViewScrollIndex        = plot.TableViewScrollIndex,
            FontSize                    = plot.FontSize,
            FreqColumnWidth             = plot.ColumnWidth,
            TableOptimum                = plot.TableOptimum,
            TableReadMode               = plot.TableReadMode,
            TableCompression            = plot.TableCompression,
            TableMarkerLink             = plot.TableOptimum == TableOptimum.AtMarker ? plot.TableMarkerLink : null,
            TableMarkerLinkName         = plot.TableOptimum == TableOptimum.AtMarker ? plot.TableMarkerLinkName : null,
            TableCompressionReference   = plot.TableCompressionReference,
            TableCompressionType        = plot.TableCompressionType,
            SummaryLoadpullGroup        = plot.SummaryLoadpullGroup,
            PolarRadial                 = plot.PolarRadial,
            PolarDbFloor                = plot.PolarDbFloor,
            PolarDbRingStep             = plot.PolarDbRingStep,
            PolarDbReference            = plot.PolarDbReference,
            PolarDbReferenceValue       = plot.PolarDbReferenceValue,
            PolarDbUnit                 = plot.PolarDbUnit,
            PolarAngleLabels            = plot.ShowPolarAngleLabels,
            SmithAdmittanceGrid         = plot.ShowSmithAdmittanceGrid,
            SmithChart                  = plot.SmithLook.ForFile(),
            Legend                      = plot.Legend,
            LegendLeft                  = FloatingLegendCoord(plot, plot.LegendPos.X),
            LegendTop                   = FloatingLegendCoord(plot, plot.LegendPos.Y),
            ShowMarkerTable             = plot.ShowMarkerTable,
            MarkerTableShowInfoBoxes    = plot.MarkerTableShowInfoBoxes,
            MarkerTableLeft             = double.IsFinite(plot.MarkerTablePos.X) ? plot.MarkerTablePos.X : null,
            MarkerTableTop              = double.IsFinite(plot.MarkerTablePos.Y) ? plot.MarkerTablePos.Y : null,
            MarkerTableCard             = plot.MarkerTableCard,
            MarkerTableLocked           = plot.MarkerTablePositionLocked,
            SpecLines                   = plot.ShowSpecLines,
            LimitAreas                  = plot.LimitAreas.Count > 0
                                          ? plot.LimitAreas.Select(LimitAreaConfig.From).ToList()
                                          : null,
            SurfaceAzimuthDeg           = plot.SurfaceCamera.AzimuthDeg,
            SurfaceElevationDeg         = plot.SurfaceCamera.ElevationDeg,
            SurfaceZoom                 = plot.SurfaceCamera.Zoom,
            SurfaceColorMap             = plot.SurfaceColorMap,
            SurfaceShowGroundDisc       = plot.SurfaceShowGroundDisc,
            SurfaceShowAxes             = plot.SurfaceShowAxes,
            SurfaceShowLegend           = plot.SurfaceShowLegend,
            Axes = new AxesConfig
            {
                AutoscaleX      = plot.AutoscaleX,
                AutoscaleY      = plot.AutoscaleY,
                AutoscaleRightY = plot.AutoscaleRightY,
                AutoscaleMag    = plot.AutoscaleMag,
                // Guarded as the marker fields are: JSON cannot carry a NaN or ±∞, and the dirty-check
                // serializes this on every redraw — a non-finite window crashed the app mid-tuning. A zero
                // width/height reads back as "missing" and is autoscaled on load (RestoreAxesFromConfig).
                WindowX             = Finite(plot.Axes.Window.X),
                WindowY             = Finite(plot.Axes.Window.Y),
                WindowWidth         = Finite(plot.Axes.Window.Width),
                WindowHeight        = Finite(plot.Axes.Window.Height),
                WindowSecondaryX        = Finite(plot.Axes.WindowSecondary.X),
                WindowSecondaryY        = Finite(plot.Axes.WindowSecondary.Y),
                WindowSecondaryWidth    = Finite(plot.Axes.WindowSecondary.Width),
                WindowSecondaryHeight   = Finite(plot.Axes.WindowSecondary.Height),
                XScale                  = plot.Axes.XScale,
                YScale                  = plot.Axes.YScale,
                EqualAspect             = plot.Axes.EqualAspect,
                XStep                   = Finite(plot.Axes.XStep),
                YStep                   = Finite(plot.Axes.YStep),
                Y2Step                  = Finite(plot.Axes.Y2Step),
                Y3                      = ExtraAxisConfig.From(plot.Axes.Y3),
                Y4                      = ExtraAxisConfig.From(plot.Axes.Y4),
                X2                      = ExtraAxisConfig.From(plot.Axes.X2),
                X2AtBottom              = plot.Axes.X2AtBottom,
                X2Width                 = plot.Axes.X2Width  < 1 ? plot.Axes.X2Width  : null,
                X2Offset                = plot.Axes.X2Offset > 0 ? plot.Axes.X2Offset : null,
                Looks                   = AxesConfig.LooksOf(plot.Axes),
            },
        };
        foreach (var t in plot.Traces)
            pc.Traces.Add(BuildTraceConfig(t, configDir, library));
        return pc;
    }

    /// <summary>
    /// Computes the persistence key for a data source's alias (R-res-4) — the same relative-to-
    /// results-root form a trace's own SourceRef uses when the file lives under the results root
    /// (portable across a moved workspace), else the absolute path. Deliberately does NOT resolve
    /// the "Selected" sentinel: an alias belongs to one concrete file, never to "whichever source is
    /// currently selected."
    /// </summary>
    internal static string ComputeSourceKey(string absPath, DataSourceLibraryViewModel? library)
    {
        var root = library?.ResultsRootProvider?.Invoke();
        if (root is not null && absPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            return Path.GetRelativePath(root, absPath).Replace('\\', '/');
        return absPath;
    }

    /// <summary>Derives the logical SourceRef from a trace's absolute SourcePath as a fallback
    /// for traces created before SourceRef was stamped.</summary>
    private static string? DeriveRef(Trace t, DataSourceLibraryViewModel? library)
    {
        string? abs = t.IsCubeBound ? t.SourcePath : (t.Data?.FilePath ?? t.SourcePath);
        if (abs is null || library is null) return abs;

        // Match against the currently-selected datasource → sentinel.
        if (library.SelectedDataSourceAbs is not null &&
            string.Equals(abs, library.SelectedDataSourceAbs, StringComparison.OrdinalIgnoreCase))
            return DataSourceRef.Selected;

        // Under the results root → "<name>.npy" relative id (flat results/, R-res-1).
        var root = library.ResultsRootProvider?.Invoke();
        if (root is not null && abs.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            return Path.GetRelativePath(root, abs).Replace('\\', '/');

        return abs;  // rooted Touchstone or unknown
    }

    internal static TraceConfig BuildTraceConfig(Trace t, string configDir,
        DataSourceLibraryViewModel? library = null)
    {
        // Emit the logical SourceRef (persisted) instead of an absolute/relative path.
        // DeriveRef is the fallback for traces created before SourceRef was populated.
        string? sourceRef = t.SourceRef ?? DeriveRef(t, library);

        var tc = new TraceConfig
        {
            SourcePath            = sourceRef,
            Row                   = t.Row,
            Col                   = t.Col,
            MatrixType            = t.MatrixType,
            Derived               = t.Derived,
            InputPort             = t.InputPort,
            OutputPort            = t.OutputPort,
            PassivityWholeNetwork = t.PassivityWholeNetwork,
            PassiveExtraction     = t.PassiveExtraction,
            YAxis                 = t.YAxis,
            Slot                  = t.Slot,
            Z0                    = ComplexStringHelper.Format(t.Z0),
            Z0Override            = t.Z0OverrideEnabled,
            MatrixFormat          = t.MatrixFormat,
            ColumnWidth           = t.ColumnWidth,
            XColumnWidth          = t.XColumnWidth,
            FamilyColumnWidths    = new Dictionary<int, double>(t.FamilyColumnWidths),
            FormatString          = t.FormatString,
            MaximumFractionDigits = t.MaximumFractionDigits,
            // Cube-bound identity fields (Phase 7.2c-a). Null = network-bound.
            // WSP-4: the probe metric, when this is one. Probes are named, never indexed — see
            // WspTraceConfig.
            WsProbe       = t.Wsp is { IsActive: true } w
                ? new WspTraceConfig
                {
                    Probe      = w.Probe,
                    With       = w.With,
                    Set        = new List<string>(w.Set),
                    Metric     = w.Metric,
                    Z0         = ComplexStringHelper.Format(w.Z0),
                    ActiveSide = w.ActiveSide,
                    SetIndex   = w.SetIndex,
                    SourceProbe   = w.SourceProbe,
                    LoadProbe     = w.LoadProbe,
                    GammaSMags    = new List<double>(w.GammaSMags),
                    GammaLMags    = new List<double>(w.GammaLMags),
                    ThetaStepDeg  = w.ThetaStepDeg,
                    PassiveSource = w.PassiveSource,
                }
                : null,
            CubeName      = t.CubeName,
            CubeTransform = t.Transform,
            // The back branch of a pattern cut. A field the window can DRAW but not SAVE is worse
            // than one it cannot draw: the picture is right until someone saves, and then it is
            // silently a quarter-disc again.
            MirrorPatternAngle = t.MirrorPatternAngle,
            NoLegend           = t.NoLegend,
            PatternWholePlane  = t.PatternWholePlane,
            ReferenceInputPowerDbmOverride = t.ReferenceInputPowerDbmOverride,
            CubeSlice     = t.Slice is null
                ? new()
                : t.Slice.Select(AxisSliceConfig.From).ToList(),
            Expression    = t.Expression,
            XSpec         = t.XSpec,
            ExpressionFreqIndex = t.ExpressionFreqIndex >= 0 ? t.ExpressionFreqIndex : null,
            ExpressionFreqLink     = t.ExpressionFreqLink,
            ExpressionFreqLinkName = t.ExpressionFreqLinkName,
            ShownBy         = t.ShownBy,
            ShownByInverted = t.ShownByInverted,
            XSourcePath   = t.XSourcePath is { Length: > 0 } xp
                ? ComputeSourceKey(xp, library)
                : null,
            Label         = t.HasLabel ? t.Label : null,
            Properties       = new TracePropertiesConfig
            {
                LineEnabled      = t.Properties.LineEnabled,
                LineWidth        = t.Properties.LineWidth,
                LineColorIndex   = t.Properties.LineColorIndex,
                LineType         = t.Properties.LineType,
                LineOpacity      = t.Properties.LineOpacity == 1 ? null : t.Properties.LineOpacity,
                MarkerEnabled    = t.Properties.MarkerEnabled,
                MarkerSize       = t.Properties.MarkerSize,
                MarkerColorIndex = t.Properties.MarkerColorIndex,
                MarkerType       = t.Properties.MarkerType,
                DrawStyle        = t.Properties.DrawStyle,
            },
            NormalFit        = t.ShowNormalFit,
            StatisticsOrigin = StatisticsOriginConfig.From(t.StatisticsOrigin),
            // Set only in code until the Smith Chart tool's overlays needed to persist it, and false
            // in every `.cdd` written before — which is the framing those files already had.
            ExcludeFromAutoscale = t.ExcludeFromAutoscale,
            ShadeRegion          = t.ShadeRegion,
        };

        // Contour trace authoring state (7.4e).
        if (t.ContourData is { } cd)
        {
            tc.ContourTrace = new ContourTraceConfig
            {
                MetricName           = cd.MetricName,
                ConstraintKind       = cd.ContourConstraintKind,
                ConstraintMetricName = cd.ConstraintMetricName,
                ConstraintValue      = cd.ConstraintValue,
                CompressionReference = cd.CompressionReference,
                CompressionType      = cd.CompressionType,
                FreqIndex            = cd.FreqIndex,
                FreqLink             = cd.FreqLink,
                FreqLinkName         = cd.FreqLinkName,
                LoadpullGroup        = cd.LoadpullGroup,
                Map                  = cd.Map,
                LevelMode            = cd.LevelMode,
                LevelStart           = cd.LevelStart,
                LevelStep            = cd.LevelStep,
                LevelStop            = cd.LevelStop,
                LevelCount           = cd.LevelCount,
                ShowIsoLines         = cd.ShowIsoLines,
                ShowFill             = cd.ShowFill,
                DrawLabels           = cd.DrawLabels,
                SelectedFillKind     = cd.SelectedFillKind,
                ColorMap             = cd.ColorMap,
                LabelSpacing         = cd.LabelSpacing,
                DisplayMxp           = cd.DisplayMxp,
                DisplayMxe           = cd.DisplayMxe,
                DisplayGridPoints    = cd.DisplayGridPoints,
                GridPointColor       = (uint)cd.GridPointColor,
                LabelForeground      = (uint)cd.LabelForeground,
                LineColor             = (uint)cd.LineColor,
                StrokeWidth           = cd.StrokeWidth,
                LineColorOverridden   = cd.LineColorOverridden,
                LabelBackground       = (uint)cd.LabelBackground,
                GridPointSize         = cd.GridPointSize,
                LevelFontSize         = cd.LevelFontSize,
                FadeLineOpacity       = cd.FadeLineOpacity,
                InterpKernel         = cd.InterpKernel,
                Smoothing            = cd.Smoothing,
                Epsilon              = cd.Epsilon,
            };
        }

        // The trial views (brief-yield-9), written only where they differ from the default.
        tc.SetTrialViews(t);

        // Summary column authoring state (7.5).
        if (t.SummaryColumn is { } sc)
        {
            tc.SummaryColumn = new SummaryColumnConfig
            {
                Kind           = sc.Kind,
                MetricName     = sc.MetricName,
                Header         = sc.Header,
                FractionDigits = sc.FractionDigits,
                ColumnWidth    = sc.ColumnWidth,
            };
        }

        foreach (var m in t.Markers)
        {
            tc.Markers.Add(new MarkerConfig
            {
                Id                    = m.Id.ToString("D"),
                Name                  = m.Name,
                Index                 = m.Index,
                Freq                  = Finite(m.Freq),
                FreqUnits             = m.FreqUnits,
                MatrixFormat          = m.MatrixFormat,
                MatrixFormatImpedance = m.MatrixFormatImpedance,
                Style                 = m.Style,
                UseNormalizedImpedance= m.UseNormalizedImpedance,
                // Issue #100: each written only when the stored Norm Z switch does not already say it.
                ImpedanceReference    = m.ImpedanceReference == Marker.NormZReference(m, t.IsContourTrace) ? null : m.ImpedanceReference,
                ImpedanceReferenceValue = m.ImpedanceReference == MarkerImpedanceReference.Value
                                        ? ComplexStringHelper.Format(m.ImpedanceReferenceValue, "R") : null,
                ImpedanceReferencePort  = m.ImpedanceReference == MarkerImpedanceReference.Port && m.ImpedanceReferencePort > 0
                                        ? m.ImpedanceReferencePort : null,
                ReadAdmittance        = m.ReadAdmittance,
                Readouts              = m.Readouts == MarkerReadouts.None ? null : m.Readouts,
                MaximumFractionDigits = m.MaximumFractionDigits,
                IsMulti               = m.IsMulti,
                IsDelta               = m.IsDelta,
                DeltaTo               = m.DeltaTo,
                FreqFrom              = m.FreqFrom,
                // Guard every persisted floating-point field to a finite value. System.Text.Json
                // throws on NaN/±∞ (JsonOpts sets no NumberHandling), and the dirty-check serializes
                // on every redraw — so a single non-finite marker number would crash the app. The
                // primary cause (a placeholder-NaN InfoBoxPos serialized mid-rebuild) is fixed in
                // RebuildMarkerInfoBoxesForContainer; this is defense-in-depth for any other path.
                InfoBoxX              = Finite(m.InfoBoxPos.X),
                InfoBoxY              = Finite(m.InfoBoxPos.Y),
                PositionStaticX       = Finite(m.PositionStatic.X),
                PositionStaticY       = Finite(m.PositionStatic.Y),
                FreePosition          = m.FreePosition,
                SnappedToCurve        = m.SnappedToCurve,
                MarkerKind            = m.MarkerKind,
                Function              = m.Function,
                ShowInfoBox           = m.ShowInfoBox,
                InfoBoxCard           = m.InfoBoxCard,
                ContourSnapped        = m.ContourSnapped,
                VswrEnabled           = m.VswrEnabled,
                VswrValue             = Finite(m.VswrValue, fallback: 2.0),
            });
        }

        return tc;
    }

    /// <summary>Returns <paramref name="v"/> when finite, else <paramref name="fallback"/> (default 0).
    /// Used to keep non-finite marker coordinates out of the JSON serializer, which rejects NaN/±∞.</summary>
    private static double Finite(double v, double fallback = 0.0) => double.IsFinite(v) ? v : fallback;

    /// <summary>A floating legend's coordinate, or null — not written — for any other placement and for one not yet placed
    /// (JSON cannot carry a NaN).</summary>
    private static double? FloatingLegendCoord(Plot plot, double v) =>
        plot.Legend == LegendPlacement.Floating && double.IsFinite(v) ? v : null;

    /// <summary>float overload of <see cref="Finite(double,double)"/>.</summary>
    private static float Finite(float v, float fallback = 0f) => float.IsFinite(v) ? v : fallback;

    // ---- Paste ----------------------------------------------------------

    /// <summary>
    /// A name for a pasted marker whose own is taken, added to <paramref name="used"/>. A name ending in a number
    /// continues its sequence past the highest number in use with the same stem — m1 and m2 taken, a pasted m1 is m3 —
    /// keeping the digits' width (m09 → m10, m01 → m03). Any other name takes _2, _3, … after it.
    /// </summary>
    internal static string NextFreeMarkerName(string name, ISet<string> used)
    {
        int stemEnd = name.Length;
        while (stemEnd > 0 && char.IsAsciiDigit(name[stemEnd - 1])) stemEnd--;
        if (stemEnd == name.Length)
        {
            for (int n = 2; ; n++)
                if (used.Add($"{name}_{n}")) return $"{name}_{n}";
        }
        string stem = name[..stemEnd];
        int width = name.Length - stemEnd;
        System.Numerics.BigInteger highest = 0;
        foreach (var taken in used)
            if (taken.Length > stem.Length && taken.StartsWith(stem, StringComparison.Ordinal)
                && taken.AsSpan(stem.Length).IndexOfAnyExceptInRange('0', '9') < 0
                && System.Numerics.BigInteger.Parse(taken.AsSpan(stem.Length)) is var number && number > highest)
                highest = number;
        for (var n = highest + 1; ; n++)
        {
            string candidate = stem + n.ToString().PadLeft(width, '0');
            if (used.Add(candidate)) return candidate;
        }
    }

    /// <summary>
    /// Adds plots from <paramref name="config"/> to the current display without clearing
    /// existing plots.  Each pasted plot is offset by <see cref="PasteOffset"/> logical
    /// pixels so it does not land exactly on top of existing content.
    /// Source files that are not already in the library are loaded (or added as broken
    /// entries when missing) so the DataSourceLibraryView shows every required path.
    /// Returns the list of newly-added containers (used to record a PasteCommand for undo).
    /// </summary>
    /// <summary>
    /// A pasted trace's source path as this display references it: the "selected" sentinel when it is the file
    /// this display has selected (so it follows the selection like the plots already here), a name relative to
    /// this workspace's results folder when it lives there, else the path itself. Anything that is not a rooted
    /// path — a copy made before copies carried paths — is passed through as it was.
    /// </summary>
    private string? PastedSourceRef(string? path, bool followSelection = true)
    {
        if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path) || Library is not { } lib) return path;
        string full = Path.GetFullPath(path);
        if (followSelection && lib.SelectedDataSourceAbs is { } sel &&
            string.Equals(Path.GetFullPath(sel), full, StringComparison.OrdinalIgnoreCase))
            return DataSourceRef.Selected;
        return ComputeSourceKey(full, lib);
    }

    /// <param name="useDisplaySource">Paste with Display Source: every trace that names a file reads this display's
    /// selected source instead (<see cref="BindToDisplaySource"/>), as Use display source would make it. With no
    /// source selected the paste is the ordinary one.</param>
    /// <param name="offset">How far the copy lands from where it was, in logical pixels — 0 for a template's layout.</param>
    /// <param name="offsetY">The downward part of that, when it differs from the rightward (an Alt drag's drop).</param>
    public async Task<IReadOnlyList<PlotContainerViewModel>> PasteFromConfigAsync(DataDisplayConfig config,
        bool useDisplaySource = false, double offset = 20.0, double? offsetY = null)
    {
        double ox = offset, oy = offsetY ?? offset;
        useDisplaySource &= Library?.SelectedDataSourceAbs is not null;

        // Seed with every marker name already in the display; updated as new names are assigned
        // so intra-paste collisions (two source plots both having "m1") are also resolved.
        // Every tab's, since marker names are the document's (brief-ddl-1 R-ddl1-2).
        var usedMarkerNames = new HashSet<string>(
            CurrentLinkDocument().Markers().Select(s => s.Marker.Name),
            StringComparer.Ordinal);

        var pastedContainers = new List<PlotContainerViewModel>();

        // A pasted marker is a NEW marker: it takes a fresh id, and a link inside the pasted set that followed one
        // of the copied markers follows its copy, so a pasted overview and detail pair drives itself; a link to a
        // marker outside the set keeps following the original (brief-ddl-2 R-ddl2-7).
        LinkRemap.Renew(config.Plots);

        foreach (var pc in config.Plots)
        {
            // Offset position so pasted content doesn't land exactly on top of the source.
            pc.Left += ox;
            pc.Top  += oy;
            foreach (var tc in pc.Traces)
                foreach (var mc in tc.Markers)
                {
                    mc.InfoBoxX += ox;
                    mc.InfoBoxY += oy;
                }
            if (pc.LegendLeft is { } ll) pc.LegendLeft = ll + ox;
            if (pc.LegendTop  is { } lt) pc.LegendTop  = lt + oy;
            if (pc.MarkerTableLeft is { } ml) pc.MarkerTableLeft = ml + ox;
            if (pc.MarkerTableTop is { } mt) pc.MarkerTableTop = mt + oy;

            // The copy names each source by its file (PlotExporter.BuildContainersJson). Here it becomes
            // the reference THIS display would save it under, so the pasted plot shows the data it showed
            // where it was copied — from another tab, another window or another workspace alike.
            foreach (var tc in pc.Traces)
            {
                tc.SourcePath  = PastedSourceRef(tc.SourcePath);
                tc.XSourcePath = PastedSourceRef(tc.XSourcePath, followSelection: false);
            }
            if (useDisplaySource) BindToDisplaySource(pc);

            var container = await LoadPlotContainerConfigAsync(pc, configDir: "");

            // Dedup marker names against pre-paste set (incl. names already assigned this paste).
            var renamed = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var trace in container.PlotVM.Plot.Traces)
            {
                foreach (var marker in trace.Markers)
                {
                    string name = marker.Name;
                    if (!usedMarkerNames.Add(name))
                    {
                        string candidate = NextFreeMarkerName(name, usedMarkerNames);
                        marker.Name = candidate;
                        renamed[name] = candidate;
                    }
                }
            }
            // A Δ reference inside the plot follows its marker's new name (Marker.DeltaTo names a marker of the same plot).
            foreach (var trace in container.PlotVM.Plot.Traces)
                foreach (var marker in trace.Markers)
                    if (marker.DeltaTo is { } d && renamed.TryGetValue(d, out var to)) marker.DeltaTo = to;

            pastedContainers.Add(container);
        }

        // Select only the newly pasted containers and their InfoBoxes;
        // deselect everything else first.
        if (pastedContainers.Count > 0)
        {
            foreach (var p in _plots) { p.IsSelected = false; p.IsLegendSelected = false; }
            foreach (var m in Boxes)  m.IsSelected = false;

            foreach (var c in pastedContainers)
            {
                c.IsSelected = true;
                c.ZIndex     = _nextZIndex++;
            }

            var pastedSet = pastedContainers.ToHashSet();
            foreach (var m in Boxes)
                if (pastedSet.Contains(m.Container))
                    m.IsSelected = true;

            RefreshSelection();
        }

        // The pasted pins take their indices from the pasted markers, under their new names.
        if (pastedContainers.Count > 0) RequestLinkFollow(released: true);
        return pastedContainers;
    }

}
