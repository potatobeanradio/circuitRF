// ================================================================
//  PlotContainerViewModel.cs
//
//  Wraps one PlotViewModel and its dedicated PlotInspectorViewModel
//  together with canvas layout state (position, size, selection).
//
//  Owned by DataDisplayViewModel; visualised by PlotContainerView.
//  Marker info-box management lives in DataDisplayViewModel so that
//  info boxes are independent of the plot container's position.
// ================================================================

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using RfCore;
using CircuitRF.Ui.DataDisplay;

namespace CircuitRF.Ui.DataDisplay.ViewModels;

public partial class PlotContainerViewModel : ViewModelBase
{
    // ---- Identity ---------------------------------------------------

    public Guid Id { get; } = Guid.NewGuid();

    // ---- Owned child VMs --------------------------------------------

    public PlotViewModel           PlotVM    { get; }
    public PlotInspectorViewModel  Inspector { get; }

    /// <summary>
    /// Transient chrome a HOST draws over this plot — set beside <c>PlotControl.Overlay</c>, by the
    /// same line of the same method, and read only by <see cref="PlotExporter.Place"/>.
    /// </summary>
    /// <remarks>
    /// <b>It is here so a COPY is a picture of what was on screen.</b> <c>PlotControl.Overlay</c>
    /// reaches the on-screen frame and nothing else; the export path composes from CONTAINERS, so an
    /// overlay known only to the control is drawn every frame and absent from every exported picture
    /// — silently, with the picture still produced and still looking correct. The Smith Chart's
    /// arrowheads, load-frequency labels and grippers are all on that overlay
    /// (<c>brief-smith-7-clipboard.md</c> <c>R-smith7-5</c>).
    ///
    /// <para>Null on every other plot in the application, which is the whole of the old
    /// behaviour.</para>
    /// </remarks>
    public CircuitRF.Ui.DataDisplay.Controls.IPlotOverlay? Overlay { get; set; }

    // ---- Canvas layout (logical/model coordinates) ------------------
    //  Width/Height represent the GRAPH AREA (PlotControl inner size).
    //  ViewTotalWidth adds per-trace label strips so the ContentPresenter
    //  grows as traces are added while the graph region stays constant.

    [ObservableProperty] private double _left;
    [ObservableProperty] private double _top;
    [ObservableProperty] private double _width;
    [ObservableProperty] private double _height;

    // ---- Per-trace Y-axis label strip collections -------------------

    public ObservableCollection<LabelStripViewModel> LeftLabelStrips  { get; } = new();
    public ObservableCollection<LabelStripViewModel> RightLabelStrips { get; } = new();

    // ---- Z-order (higher = on top; bumped on select) ----------------

    [ObservableProperty] private int _zIndex;

    /// <summary>Lock Position: the plot is neither moved nor resized on the canvas.</summary>
    public bool IsPositionLocked => PlotVM.Plot.PositionLocked;

    // ---- Selection --------------------------------------------------

    [ObservableProperty] private bool _isSelected;

    /// <summary>This plot's DOCKED legend (Inside or Below) is selected — outlined in the plot, and turned off by Delete.
    /// A floating legend's selection is its <see cref="LegendBoxViewModel"/>'s.</summary>
    [ObservableProperty] private bool _isLegendSelected;

    partial void OnIsLegendSelectedChanged(bool value) => RequestPlotRedraw();

    /// <summary>Asks the display to give this plot the legend box its placement calls for.</summary>
    public void RebuildLegendBox() => _parent.RebuildLegendBoxForContainer(this);

    // ---- The docked legend's gestures, from the PlotControl ----------

    /// <summary>A point on this plot's canvas (PlotControl pixels) in Data Display logical coordinates.</summary>
    public (double X, double Y) CanvasToLogical(double px, double py)
    {
        double z = _parent.ZoomLevel > 0 ? _parent.ZoomLevel : 1.0;
        return (CanvasLeftLogical + px / z, Top - TopLabelExtraLogical + py / z);
    }

    /// <summary>A press on the docked legend selects it, on its own.</summary>
    public void SelectDockedLegend() => _parent.SelectDockedLegend(this);

    /// <summary>The press became a drag: the legend leaves the plot as a floating box whose top-left is at
    /// (<paramref name="left"/>, <paramref name="top"/>), dragged from the press's window point.</summary>
    public void LiftLegend(double left, double top, Point pressWindowPt) => _parent.LiftLegend(this, left, top, pressWindowPt);

    public void UpdateBoxDrag(Point windowPt, bool ortho = false) => _parent.UpdateInfoBoxGroupDrag(windowPt, ortho);
    public void EndBoxDrag()                  => _parent.EndInfoBoxGroupDrag();

    // ---- Theme / library (propagated from DataDisplayViewModel) -----

    [ObservableProperty] private RenderTheme             _theme   = RenderTheme.Light;
    [ObservableProperty] private DataSourceLibraryViewModel?    _library;

    // ---- Derived properties -----------------------------------------

    /// <summary>True for Smith and Polar — resize maintains square aspect ratio.</summary>
    public bool IsSquareAspect =>
        PlotVM.Plot.PlotType is PlotType.Smith or PlotType.Polar;

    /// <summary>Current zoom level, read from parent DataDisplayViewModel.</summary>
    public double ZoomLevel => _parent.ZoomLevel;

    public bool MarkerToolArmed => _parent.MarkerToolArmed;

    /// <summary>The display this plot is on — for a view that has to follow its armed tools.</summary>
    internal DataDisplayViewModel Display => _parent;

    public MarkerFunction MarkerToolFunction => _parent.MarkerToolFunction;

    public void DisarmMarkerTool() => _parent.MarkerToolArmed = false;

    // ---- View (screen) layout — zoom+offset applied -----------------
    //  These are what the ItemContainerTheme actually binds to.
    //  Parent calls NotifyViewProperties() when zoom or offset changes.

    /// <summary>Screen X of the plot CANVAS's left edge — left of <see cref="Left"/> by the Y-label columns a
    /// rectangular plot draws outside its own width (<see cref="LeftLabelExtraLogical"/>).</summary>
    public double ViewLeft   => CanvasLeftLogical * _parent.ZoomLevel + _parent.ViewOffsetX;

    /// <summary>Screen width of the plot canvas: the plot's own width and the label columns outside it.</summary>
    public double ViewWidth  => CanvasWidthLogical * _parent.ZoomLevel;

    /// <summary>The logical X where the plot canvas starts. <see cref="Left"/> is the plot's own box — the one the
    /// grid snaps and a move drags — and a rectangular plot's extra Y-label columns sit to the left of it.</summary>
    public double CanvasLeftLogical  => Left - LeftLabelExtraLogical;

    /// <summary>The logical width of the plot canvas: <see cref="Width"/> plus the label columns outside it.</summary>
    public double CanvasWidthLogical => Width + LeftLabelExtraLogical + RightLabelExtraLogical;
    public double ViewHeight =>
        (Height + TopLabelExtraLogical + BottomLabelExtraLogical) * _parent.ZoomLevel;

    /// <summary>
    /// Screen Y of the container's top edge.  Subtracts TopLabelExtraLogical
    /// so the canvas extends upward by exactly the title-clearance amount.
    /// PlotRenderer.ComputeViewport shifts the chart circle down inside the
    /// canvas by the same amount, keeping the circle stationary on screen.
    /// </summary>
    public double ViewTop =>
        (Top - TopLabelExtraLogical) * _parent.ZoomLevel + _parent.ViewOffsetY;

    // The three canvas-extent formulas moved to PlotCanvasGeometry in RND-4 so the headless
    // composition frames a Smith plot the way this container does. These forward.

    private double StripLogicalWidth        => PlotCanvasGeometry.StripLogicalWidth(Height);
    private double BottomLabelExtraLogical  => PlotCanvasGeometry.BottomLabelExtraLogical(PlotVM.Plot, Width);
    private double TopLabelExtraLogical     => PlotCanvasGeometry.TopLabelExtraLogical(PlotVM.Plot, Width);
    internal double LeftLabelExtraLogical   => PlotCanvasGeometry.LeftLabelExtraLogical(PlotVM.Plot, Width);
    internal double RightLabelExtraLogical  => PlotCanvasGeometry.RightLabelExtraLogical(PlotVM.Plot, Width);

    /// <summary>
    /// Total screen width including per-trace Y-axis label strips on both sides.
    /// Used by the ItemContainerTheme so the ContentPresenter accommodates labels
    /// while the graph region (Width × ZoomLevel) stays constant.
    /// </summary>
    public double ViewTotalWidth =>
        (CanvasWidthLogical + (LeftLabelStrips.Count + RightLabelStrips.Count)
                 * StripLogicalWidth) * _parent.ZoomLevel;

    /// <summary>
    /// Canvas.Left position for the ContentPresenter, adjusted leftward so that
    /// the graph area (centre column) always sits at ViewLeft regardless of how
    /// many left-axis label strips are present.
    /// </summary>
    public double ViewContainerLeft =>
        ViewLeft - LeftLabelStrips.Count * StripLogicalWidth * _parent.ZoomLevel;

    /// <summary>Screen width of one label strip — used by AxisLabelControl Width binding.</summary>
    public double LabelStripViewWidth => StripLogicalWidth * _parent.ZoomLevel;

    /// <summary>
    /// Margin applied to the Y-axis label-strip ItemsControls so they span
    /// exactly the chart-circle area.  Top trims the title extra-canvas space;
    /// bottom trims the X-label extra-canvas space.  With VerticalAlignment=Stretch
    /// the resulting height is Height × ZoomLevel, which is what
    /// AxisLabelControl expects for its h × 0.04 font formula.
    /// </summary>
    /// <remarks>
    /// <b>On a Smith or Polar plot the strips span the DISC</b>, from the chart rectangle the renderer
    /// actually draws — the rule the export already followed (<c>PlotComposer</c>). Taking the span
    /// from the canvas extras instead centred a Y label on the canvas less its label rows, which is the
    /// disc's centre only for a square box with no legend below it: a Smith box taller than it is wide,
    /// or one whose Below legend has grown it, put the label well under the disc's centre.
    /// </remarks>
    public Thickness LabelStripMargin
    {
        get
        {
            var plot = PlotVM.Plot;
            if (plot.PlotType.IsComplex() && ViewWidth > 0 && ViewHeight > 0)
            {
                var chart = PlotCanvasGeometry.ChartRect(plot, ViewWidth, ViewHeight);
                if (chart.Height > 0)
                    return new Thickness(0, chart.Top, 0, Math.Max(0, ViewHeight - chart.Top - chart.Height));
            }
            return new Thickness(0, TopLabelExtraLogical    * _parent.ZoomLevel,
                                 0, BottomLabelExtraLogical * _parent.ZoomLevel);
        }
    }

    /// <summary>
    /// How far the chart disc's edge sits inside the canvas's, in screen pixels — what the label
    /// strips are shifted INWARD by so they sit against the chart rather than against the canvas.
    /// </summary>
    /// <remarks>
    /// <b>The same number the export uses</b> (<c>PlotCanvasGeometry.ChartInset</c>, which carries
    /// the reason), because a strip that is in one place on screen and another in a copied picture
    /// is the class of difference RND-4 exists to make impossible. Zero on a Rect plot, which has no
    /// strips, and about 1% of the width on a roughly square Smith or Polar container — it only
    /// grows to something worth seeing when the container is much wider than it is tall.
    /// </remarks>
    public double ChartInsetView => PlotCanvasGeometry.ChartInset(PlotVM.Plot, ViewWidth, ViewHeight);

    /// <summary>
    /// <see cref="ChartInsetView"/> as a render transform for the left strip column — <b>render, not
    /// layout</b>, so <see cref="ViewTotalWidth"/> and <see cref="ViewContainerLeft"/> keep budgeting
    /// the strips their full width and the graph region stays exactly where it was. What moves is
    /// where the strips are DRAWN.
    /// </summary>
    public ITransform LeftLabelStripTransform  => new TranslateTransform(StripOffsetView,  0);

    /// <inheritdoc cref="LeftLabelStripTransform"/>
    public ITransform RightLabelStripTransform => new TranslateTransform(-StripOffsetView, 0);

    /// <summary>The inset less <see cref="PlotCanvasGeometry.StripGap"/>, so the strips stop a
    /// little short of the disc rather than touching it — the same gap the export leaves.</summary>
    private double StripOffsetView => ChartInsetView - PlotCanvasGeometry.StripGap(LabelStripViewWidth);

    /// <summary>Republishes the two strip transforms. Called wherever
    /// <see cref="LabelStripMargin"/> is: the inset moves with the very same things — the container's
    /// size, the zoom, and anything that changes how tall the canvas is made for its labels.</summary>
    private void NotifyStripTransforms()
    {
        OnPropertyChanged(nameof(ChartInsetView));
        OnPropertyChanged(nameof(LeftLabelStripTransform));
        OnPropertyChanged(nameof(RightLabelStripTransform));
    }

    // When model coordinates change, screen coordinates change too.
    partial void OnLeftChanged(double value)
    {
        OnPropertyChanged(nameof(ViewLeft));
        OnPropertyChanged(nameof(ViewContainerLeft));
    }
    partial void OnTopChanged(double value)    => OnPropertyChanged(nameof(ViewTop));
    partial void OnWidthChanged(double value)
    {
        OnPropertyChanged(nameof(ViewLeft));          // the outside label columns scale with Width
        OnPropertyChanged(nameof(ViewContainerLeft));
        OnPropertyChanged(nameof(ViewWidth));
        OnPropertyChanged(nameof(ViewTotalWidth));
        OnPropertyChanged(nameof(ViewHeight));       // BottomLabelExtraLogical depends on Width
        OnPropertyChanged(nameof(ViewTop));          // TopLabelExtraLogical depends on Width
        OnPropertyChanged(nameof(LabelStripMargin)); // both extras depend on Width
        NotifyStripTransforms();
        _parent?.RefreshLegendBox(this);             // a floating legend reads at its plot's size
    }
    partial void OnHeightChanged(double value)
    {
        _parent?.RefreshLegendBox(this);
        OnPropertyChanged(nameof(ViewHeight));
        // StripLogicalWidth depends on Height, so all strip-derived properties change too.
        OnPropertyChanged(nameof(ViewTotalWidth));
        OnPropertyChanged(nameof(ViewContainerLeft));
        OnPropertyChanged(nameof(LabelStripViewWidth));
        OnPropertyChanged(nameof(LabelStripMargin));   // the disc a Smith strip spans moves with the height
        NotifyStripTransforms();
        UpdateLabelStrips(widthAndThemeOnly: true);
    }

    // Library is assigned via object-initializer AFTER the constructor body runs,
    // so subscriptions must go here, not in the constructor.
    partial void OnLibraryChanged(DataSourceLibraryViewModel? value)
    {
        if (value is null) return;
        value.LibraryChanged            += (_, _) => OnLibraryEntryCountChanged();
        value.Entries.CollectionChanged += (_, _) => OnLibraryEntryCountChanged();

        // And rebuild the strips NOW, against the library that has just arrived.
        //
        // Owner report, 2026-09-09: every plot's Y-axis label honoured the dataset aliases except a
        // Smith chart's, which kept showing the file stem. The alias resolution was never the
        // problem — this ORDER was. A Rect plot's Y label is drawn inside the Skia canvas and is
        // recomputed from the live library on EVERY frame (PlotControl.Render builds its own
        // `aliasFor`), so it picks an alias up whenever one exists. Smith/Polar labels are external
        // strips, computed once per rebuild and cached on LabelStripViewModel.AutoLabel — and the
        // constructor's first UpdateLabelStrips() runs while `Library` is still null, because
        // `Library` is set by the object initializer AFTER the constructor body (see the note above).
        // So the strips were built with `aliasFor` returning null, and nothing rebuilt them: the
        // subscriptions wired just above only fire on a LATER library mutation, which reopening a
        // .cdd never performs.
        UpdateLabelStrips();
    }

    // ---- PlotNeedsRedraw event (forwarded from Inspector) -----------

    public event EventHandler? PlotNeedsRedraw;

    /// <summary>
    /// A marker's editor changed one of the marker's settings. The Data Display records it through the
    /// redraw that comes with it; a host whose document is not the plot (the Smith Chart tool) writes the
    /// marker back on this, or the next rebuild puts the old settings back.
    /// </summary>
    public event Action<Marker>? MarkerEdited;

    internal void OnMarkerEdited(Marker marker) => MarkerEdited?.Invoke(marker);

    // ---- Reference to owning DataDisplayViewModel ------------------

    private readonly DataDisplayViewModel _parent;

    // ---- Constructor ------------------------------------------------

    public PlotContainerViewModel(
        PlotViewModel          plotVM,
        PlotInspectorViewModel inspector,
        DataDisplayViewModel   parent)
    {
        PlotVM    = plotVM;
        Inspector = inspector;
        _parent   = parent;
        // A trace card's Statistics ▸ Contributions adds a Pareto plot beside this one (brief-yield-9 R-ya9-5).
        Inspector.AddPresetPlot = pc => parent.AddPresetPlotAsync(pc);
        Inspector.PushUndo         = PushUndoCommand;
        Inspector.FollowDisplaySource = () => parent.FollowDisplaySource(this);
        Inspector.MarkerBoxesStale = RequestInfoBoxRebuild;
        // Only a tab a Data Display window owns has links; a tool's own plots (Smith, Match, …) do not.
        Inspector.LinkDocumentProvider = () => parent.LinkDocumentProvider is null ? null : parent.CurrentLinkDocument();
        Inspector.FollowLinksForEdit   = () => parent.FollowLinksNow(this);

        // The Data Display widens a rectangular plot's canvas for its extra Y-label columns, so the
        // graph area keeps its size however many traces it carries.
        PlotVM.Plot.LabelColumnsOutside = true;

        UpdateLabelStrips();
        SyncTableWidth();    // size the box correctly if this container starts as a Table plot
        _lastCoercedPlotType = PlotVM.Plot.PlotType;   // baseline — a freshly-added plot is already
                                                        // sized correctly by DataDisplayViewModel.AddPlot;
                                                        // this only needs to detect a LATER transition.

        // Forward redraw requests from the inspector to the view; also bump
        // AppearanceRevision on every strip so AxisLabelControl re-renders live
        // when a trace color or description changes (no strip rebuild needed).
        Inspector.PlotNeedsRedraw += (s, e) =>
        {
            PlotNeedsRedraw?.Invoke(this, e);
            RefreshStripAutoLabels();
            _parent.RefreshLegendBox(this);
            foreach (var st in LeftLabelStrips)  st.AppearanceRevision++;
            foreach (var st in RightLabelStrips) st.AppearanceRevision++;
        };
        Inspector.PlotStructureChanged += (s, e) =>
        {
            CoerceAspectForPlotType();
            UpdateLabelStrips();
            _parent.RebuildLegendBoxForContainer(this);
            EnsureInfoBoxesShownForTable();
            // A trace removed with its markers freezes what followed them, and Messages names it (R-ddl2-8).
            _parent.RequestLinkFollow(released: true, announce: true);
            OnPropertyChanged(nameof(IsSquareAspect));
            NotifyViewProperties();
        };

    }

    /// <summary>
    /// On a Table plot every marker's info box is forced visible. A Table has no on-canvas way to
    /// re-open a hidden box (the box IS the only place the toggle lives), so switching to Table turns
    /// them all on — and the off-toggle is disabled while the plot is a Table (see MarkerEditorViewModel
    /// .CanToggleInfoBox and the info-box context menu). Fired on every structural change so the
    /// invariant also holds when a marker is added while the plot is already a Table.
    /// </summary>
    private void EnsureInfoBoxesShownForTable()
    {
        if (ForceMarkerInfoBoxesOnForTable(PlotVM.Plot))
            RequestInfoBoxRebuild();
    }

    /// <summary>Forces every marker's info box on when <paramref name="plot"/> is a Table; returns true
    /// if any marker changed. No-op (returns false) for non-Table plots. Pure model logic — testable.</summary>
    internal static bool ForceMarkerInfoBoxesOnForTable(Plot plot)
    {
        if (plot.PlotType != PlotType.Table) return false;
        bool changed = false;
        foreach (var trace in plot.Traces)
            foreach (var marker in trace.Markers)
                if (!marker.ShowInfoBox) { marker.ShowInfoBox = true; changed = true; }
        return changed;
    }

    // ---- Library observer -------------------------------------------

    /// <summary>
    /// Called when an SNP is added, removed, or reloaded in the library.
    /// Rebuilds label strips so LabelStripViewModel.ShowFilePrefix
    /// reflects the new library count, and forces a plot redraw so the Rect
    /// Y-axis labels also pick up the updated showFilePrefix flag.
    /// </summary>
    private void OnLibraryEntryCountChanged()
    {
        UpdateLabelStrips();
        RequestPlotRedraw();
    }

    // ---- Methods called from PlotContainerView code-behind ----------

    /// <summary>Request exclusive selection of this container.</summary>
    public void RequestSelectOnly() => _parent.SelectOnly(this);

    /// <summary>Toggle this container's selection (Ctrl+click).</summary>
    public void RequestToggleSelect() => _parent.ToggleSelect(this);

    /// <summary>Move all currently-selected containers by (dx, dy) in logical coords.</summary>
    /// <summary>The drag in progress is an Alt drag, which drops a copy and leaves the selection where it is.</summary>
    internal bool DuplicateDragArmed => _parent.DuplicateDragArmed;

    public void MoveSelected(double dx, double dy, Avalonia.Input.KeyModifiers modifiers = Avalonia.Input.KeyModifiers.None)
        => _parent.MoveSelected(dx, dy, this, modifiers);

    /// <summary>A resize target with the box's far edges put on the display's grid when it is on.</summary>
    internal (double W, double H) SnapResizeTarget(double w, double h)
        => _parent.GridStep > 0
            ? (_parent.SnapToGrid(Left + w) - Left, _parent.SnapToGrid(Top + h) - Top)
            : (w, h);

    /// <summary>
    /// Resize this container to an absolute target size in logical coords,
    /// respecting minimum size and aspect ratio.
    /// </summary>
    public void ResizeTo(double targetW, double targetH)
    {
        double newW = Math.Max(MinLogicalWidth(), targetW);
        double newH = Math.Max(MinLogicalHeight(), targetH);

        if (IsSquareAspect)
        {
            // The drag target height includes extra canvas for label overflow (title at
            // top, X-axis labels at bottom).  Strip both off to recover the square graph
            // area; ViewHeight re-adds them implicitly via the Extra properties.
            double size = Math.Max(200, Math.Max(newW,
                newH - TopLabelExtraLogical - BottomLabelExtraLogical));
            Width = Height = size;
        }
        else
        {
            Width  = newW;
            Height = newH;
        }
    }

    /// <summary>
    /// Minimum container width in LOGICAL (pre-zoom) units: 200 for every plot type EXCEPT a Table,
    /// which is legitimately narrower than that whenever its columns are. A table's width is set by
    /// its columns — a single-column scalar table is ~115 px — and the flat 200 floor made the box
    /// unable to reach its own content: the gripper drag stopped short of the header width, and the
    /// double-click auto-fit computed the right target (<c>TotalColumnWidth</c>) only to have
    /// <see cref="ResizeTo"/> clamp it straight back up to 200. Both symptoms, one floor.
    ///
    /// <para>Wide tables are unaffected: the floor stays 200 for them, so a multi-column table can
    /// still be dragged narrower than its columns and clip, exactly as before. Never below the
    /// renderer's own per-column minimum.</para>
    /// </summary>
    private double MinLogicalWidth()
    {
        var plot = PlotVM.Plot;
        if (plot.PlotType != PlotType.Table) return 200;
        double natural = TableRenderer.TotalColumnWidth(plot);
        // An empty Table has no columns to fit — keep the ordinary floor rather than letting a
        // brand-new, trace-less table collapse to the per-column minimum.
        if (natural <= 0) return 200;
        return Math.Max(TableRenderer.MinColumnWidth, Math.Min(200, natural));
    }

    /// <summary>
    /// Minimum container height in LOGICAL (pre-zoom) units. For a Table this is the summary title
    /// band (0 when there is no title) + the header row + the gap + up to two data rows — but never
    /// more rows than the table actually has, so a single-row summary table can shrink to one row
    /// instead of being floored at two (which left empty space below the last row at large fonts).
    /// For all other plot types it is the legacy 150 px floor. Mirrors TableRenderer.BuildLayout's
    /// row geometry at the unscaled plot font size, and includes the title band via
    /// TableRenderer.RequiredCanvasHeight so the floor and the double-click fit stay consistent.
    /// </summary>
    private double MinLogicalHeight()
    {
        var plot = PlotVM.Plot;
        if (plot.PlotType != PlotType.Table) return 150;

        double fs         = plot.FontSize;
        double headerH    = fs * (1 + TableRenderer.RowPaddingFraction * 2);
        double rowH       = fs * (1 + TableRenderer.RowPaddingFraction);
        double dataStartY = headerH + TableRenderer.HeaderToDataRowPadding;

        // Whole-table logical height (title band + header + gap + every row) at the current font.
        double fullLogical = TableRenderer.RequiredCanvasHeight(plot, 1f);
        // The title band (0 when no title) = full height minus the grid (header + gap + all rows).
        double bandLogical = fullLogical - (dataStartY + RowCountLogical(plot) * rowH);
        // Floor at the band + header + gap + up to two data rows, so multi-row tables stay shrinkable
        // to ~2 rows while never demanding more rows than the table actually has.
        double twoRowFloor = bandLogical + dataStartY + 2 * rowH;
        return Math.Min(fullLogical, twoRowFloor);
    }

    /// <summary>Number of data rows the table will render (longest column), ≥1.</summary>
    private static int RowCountLogical(Plot plot)
        => Math.Max(1, TableRenderer.RowCount(TableRenderer.BuildColumns(plot)));

    /// <summary>Plot type as of the last <see cref="CoerceAspectForPlotType"/> call — lets that method
    /// tell an actual plot-type SWITCH apart from an ordinary structural change (trace add/remove)
    /// at the SAME plot type, both of which raise <c>Inspector.PlotStructureChanged</c>.</summary>
    private PlotType _lastCoercedPlotType;

    /// <summary>
    /// Re-shapes the container box to match the current plot type after a live plot-type switch
    /// (brief-dd-plot-type-integrity.md §2). Smith/Polar → square; Table → natural column
    /// total; Rect → the configured aspect ratio (golden by default), width kept and height derived
    /// — the same rule <see cref="DataDisplayViewModel.AddPlot"/> applies to a freshly-added Rect
    /// plot and <c>PlotContainerView</c> enforces on every drag-resize.
    ///
    /// <para>Arriving at Smith/Polar FROM a non-square type adopts
    /// <see cref="DataDisplayViewModel.DefaultSquareSize"/> — the same box the toolbar's Add Smith
    /// Chart creates — so a converted plot and an added one are the same size. The old rule here
    /// preserved the larger dimension, which handed a converted Rect its own 520 width and produced
    /// a Smith noticeably bigger than every added one. Smith↔Polar (already square) and an ordinary
    /// trace add/remove still preserve the box, so a user's manual resize survives both.</para>
    ///
    /// <para>The Rect branch fires ONLY on an actual plot-type transition, not on every call — this
    /// method also runs on ordinary trace add/remove (both raise the same
    /// <c>PlotStructureChanged</c> broadcast; brief §2 says to reuse it rather than add a new
    /// back-reference), and re-snapping to the golden ratio on every trace add would silently
    /// discard a user's manual resize. The Table branch stays unconditional — fitting an
    /// already-fitted table is a no-op — as does the squaring half of the Smith/Polar branch.</para>
    /// </summary>
    private void CoerceAspectForPlotType()
    {
        var plotType    = PlotVM.Plot.PlotType;
        var prevType    = _lastCoercedPlotType;
        bool typeChanged = plotType != prevType;
        _lastCoercedPlotType = plotType;

        if (IsSquareAspect)
        {
            bool wasSquare = prevType is PlotType.Smith or PlotType.Polar;
            double size = typeChanged && !wasSquare
                ? DataDisplayViewModel.DefaultSquareSize
                : Math.Max(200, Math.Max(Width, Height));
            if (Width != size || Height != size) { Width = size; Height = size; }
        }
        else if (plotType == PlotType.Table)
        {
            SyncTableWidth();
        }
        else if ((plotType == PlotType.Rect || plotType == PlotType.Surface3D) && typeChanged)
        {
            // ANT-10's surface takes the rectangular aspect rather than the square one: the scene is
            // square but the colour bar beside it and the caption block under it are not, and a
            // square box gives the scene the smaller half of it.
            double ratio = AppSettingsViewModel.Instance.RectAspectRatio;
            if (ratio > 0) ResizeTo(Width, Width / ratio);
        }
    }

    /// <summary>
    /// Sets the container Width to the table's natural total column width so the table box exactly
    /// fits its columns (freq column + one per trace value column). Height is left to the user/drag.
    /// </summary>
    private void SyncTableWidth()
    {
        var plot = PlotVM.Plot;
        if (plot.PlotType != PlotType.Table) return;
        double newW = Math.Max(MinLogicalWidth(), TableRenderer.TotalColumnWidth(plot));
        if (Math.Abs(Width - newW) > 0.5) Width = newW;
    }

    /// <summary>Called by parent when ZoomLevel or ViewOffset changes.</summary>
    public void NotifyViewProperties()
    {
        OnPropertyChanged(nameof(ViewLeft));
        OnPropertyChanged(nameof(ViewTop));
        OnPropertyChanged(nameof(ViewWidth));
        OnPropertyChanged(nameof(ViewHeight));
        OnPropertyChanged(nameof(ViewTotalWidth));
        OnPropertyChanged(nameof(ViewContainerLeft));
        OnPropertyChanged(nameof(LabelStripViewWidth));
        OnPropertyChanged(nameof(LabelStripMargin));
        NotifyStripTransforms();
        OnPropertyChanged(nameof(ZoomLevel));
        // Zoom changes LabelStripViewWidth, so push the new width to existing strip VMs.
        UpdateLabelStrips(widthAndThemeOnly: true);
    }

    /// <summary>
    /// Rebuilds or refreshes the per-trace label strip collections.
    /// Pass <c>widthAndThemeOnly = true</c> when only zoom or theme changed
    /// so that existing items are updated in place — no ItemsControl rebuild,
    /// no visual flicker.  Pass <c>false</c> (default) when the trace list
    /// itself has changed.
    /// </summary>
    /// <summary>
    /// Rebuilds or refreshes the per-trace label strip collections.
    ///
    /// Strip rules:
    ///   • Smith / Polar: no strips — all labels are drawn inside the Skia canvas.
    ///   • Rect + custom Y label non-empty: no strips — global label is in the margin.
    ///   • Rect + no custom Y label: first left/right trace goes into the Skia margin;
    ///     external strips start at trace index 1.
    ///
    /// Pass <c>widthAndThemeOnly = true</c> when only zoom or theme changed so that
    /// existing items are updated in place — no ItemsControl rebuild, no visual flicker.
    /// Pass <c>false</c> (default) when the trace list itself has changed.
    /// </summary>
    /// <summary>
    /// Rebuilds or refreshes the per-trace label strip collections.
    ///
    /// Strip rules (apply to all plot types including Smith / Polar):
    ///   • No custom Y label: one strip per left-axis trace, innermost = trace 0.
    ///   • Custom Y label set: strip 0 shows the custom text (trace colour overridden to
    ///     theme text colour); remaining traces still get their own strips at positions 1..N-1.
    ///   • Same logic applies independently to right-axis strips.
    ///
    /// Pass <c>widthAndThemeOnly = true</c> when only zoom or theme changed so that
    /// existing items are updated in place — no ItemsControl rebuild, no visual flicker.
    /// Pass <c>false</c> (default) when the trace list itself has changed.
    /// </summary>
    /// <summary>
    /// <b>The strips' TEXT, without rebuilding the strip set</b> — everything
    /// <see cref="UpdateLabelStrips"/> does that an ordinary trace edit can invalidate, and nothing
    /// it does that only adding, removing or re-sourcing a trace can.
    ///
    /// <para><b>Why this exists.</b> The <c>AutoLabel</c> on a strip is a SNAPSHOT string, and it was
    /// only ever recomputed in <see cref="UpdateLabelStrips"/>, which is wired to
    /// <c>PlotStructureChanged</c>. An ordinary trace edit — a different pinned frequency, a
    /// different azimuth, the whole-plane switch — raises only <c>PlotNeedsRedraw</c>, so the CURVE
    /// moved and the label beside it kept naming the old slice, with nothing to say so. Found
    /// 2026-09-12 while building the antenna pattern figures: two cuts configured identically, and
    /// the second carried the label of the state it was seeded in — a confidently wrong caption on a
    /// correct picture, which is worse than either.</para>
    ///
    /// <para>The strip SET is deliberately left alone. Which traces get a strip, and on which side,
    /// is <c>PlotLabelStrips</c>' rule and it turns on trace identity rather than on trace content;
    /// rebuilding the collections on every redraw would churn the visual tree at frame rate for a
    /// question whose answer has not changed. The caller bumps <c>AppearanceRevision</c> immediately
    /// after this, which is what makes the new text reach the canvas.</para>
    /// </summary>
    private void RefreshStripAutoLabels()
    {
        if (LeftLabelStrips.Count == 0 && RightLabelStrips.Count == 0) return;

        var plot = PlotVM.Plot;
        if (!plot.PlotType.IsComplex()) return;

        bool showFilePrefix = AppSettingsViewModel.Instance.EffectiveShowFilePrefix(
            Library?.HasMultipleSources ?? false);
        var labels = TraceLabeler.ComputeMinimalLabels(plot.Traces, showFilePrefix,
            aliasFor: t => Library?.AliasFor(t.EffectiveSourcePath));

        var map = new Dictionary<Trace, string>();
        for (int i = 0; i < plot.Traces.Count && i < labels.Count; i++) map[plot.Traces[i]] = labels[i];

        // A strip showing a CUSTOM label is the user's own text and is never overwritten — the same
        // rule UpdateLabelStrips follows when it fills AutoLabel in the first place.
        foreach (var st in LeftLabelStrips.Concat(RightLabelStrips))
            if (st.CustomLabel is null && map.TryGetValue(st.Trace, out var l))
                st.AutoLabel = l;
    }

    public void UpdateLabelStrips(bool widthAndThemeOnly = false)
    {
        var    plot      = PlotVM.Plot;
        double sw        = LabelStripViewWidth;   // = StripLogicalWidth * ZoomLevel
        var    th        = Theme;
        bool   isComplex = plot.PlotType.IsComplex();

        // Rect plots render Y-axis labels inside the Skia canvas margin.
        // External label strips are only used for Smith / Polar.

        if (!widthAndThemeOnly)
        {
            LeftLabelStrips.Clear();
            RightLabelStrips.Clear();

            if (isComplex)
            {
                // Show filename prefix when settings force it, or when multiple SNPs are loaded.
                // "Show the source prefix" is a LIBRARY-level convention: more than one source
                // loaded (or the setting forcing it). It must reach ComputeMinimalLabels — the
                // AutoLabel it produces takes priority over the legacy ShowFilePrefix fallback
                // below, so passing only AlwaysDisplayDataSourcePrefix silently dropped the
                // "multiple sources loaded" half: a plot holding ONE trace saw a constant source
                // and dropped the prefix even with several sources loaded.
                bool showFilePrefix = AppSettingsViewModel.Instance.EffectiveShowFilePrefix(
                    Library?.HasMultipleSources ?? false);

                // Compute minimal labels over all traces in the plot.
                var allLabels = TraceLabeler.ComputeMinimalLabels(plot.Traces, showFilePrefix,
                    aliasFor: t => Library?.AliasFor(t.EffectiveSourcePath));
                var  labelMap     = new Dictionary<Trace, string>();
                for (int i = 0; i < plot.Traces.Count; i++)
                    labelMap[plot.Traces[i]] = allLabels[i];

                // WHICH traces get a strip, on which side, and whether the strip carries a
                // custom label is PlotLabelStrips' rule since RND-4 — the export places the same
                // strips from the same function, so a Smith plot's label column cannot be one thing
                // on screen and another in the file. What is added here is what only the on-screen
                // control uses: the strip width, the live theme, and the AutoLabel (the export
                // renders the trace's own description instead, which is what it always did).
                var (left, right) = PlotLabelStrips.For(plot, showFilePrefix,
                    aliasFor: t => Library?.AliasFor(t.EffectiveSourcePath));

                foreach (var s in left)
                    LeftLabelStrips.Add(new LabelStripViewModel(s.Trace, false, sw, th)
                    {
                        CustomLabel    = s.CustomLabel,
                        ShowFilePrefix = s.ShowFilePrefix,
                        AutoLabel      = s.CustomLabel is null ? labelMap.GetValueOrDefault(s.Trace) : null,
                    });

                foreach (var s in right)
                    RightLabelStrips.Add(new LabelStripViewModel(s.Trace, true, sw, th)
                    {
                        CustomLabel    = s.CustomLabel,
                        ShowFilePrefix = s.ShowFilePrefix,
                        AutoLabel      = s.CustomLabel is null ? labelMap.GetValueOrDefault(s.Trace) : null,
                    });
            }
        }
        else
        {
            if (isComplex)
            {
                foreach (var s in LeftLabelStrips)  { s.StripWidth = sw; s.Theme = th; }
                foreach (var s in RightLabelStrips) { s.StripWidth = sw; s.Theme = th; }
            }
        }

        OnPropertyChanged(nameof(ViewHeight));       // BottomLabelExtraLogical depends on trace count
        OnPropertyChanged(nameof(ViewTop));          // TopLabelExtraLogical depends on title / plot type
        OnPropertyChanged(nameof(LabelStripMargin)); // both extras change with traces and title
        NotifyStripTransforms();
        OnPropertyChanged(nameof(ViewTotalWidth));
        OnPropertyChanged(nameof(ViewContainerLeft));
    }

    /// <summary>
    /// Called by PlotContainerView when PlotControl.PlotChanged fires.
    /// Refreshes axis/trace bindings and asks DataDisplayViewModel to
    /// rebuild info boxes for this container's markers.
    /// </summary>
    public void OnPlotChanged(object? sender, EventArgs e)
    {
        PlotVM.OnPlotChanged(sender, e);
        SyncTableWidth();    // re-fits box after column-drag resize
        UpdateLabelStrips();
        Inspector.RefreshLimitTexts();   // a pan or a zoom moved the window the Axes section shows
        _parent.OnContainerPlotChanged(this);
    }

    /// <summary>
    /// Called by PlotContainerView when PlotControl.MarkerMoved fires.
    /// Routes to DataDisplayViewModel so existing info boxes refresh
    /// their text without a full rebuild.
    /// </summary>
    public void OnMarkerMoved() => _parent.OnContainerMarkerMoved(this);

    public void RefreshMarkerReadouts()
    {
        foreach (var box in GetMarkerInfoBoxes()) box.RefreshForViewport();
        _parent.RefreshMarkerTable(this);
        _parent.FollowExtremaOn(this);
    }

    public void ToggleMarkerTable() => _parent.SetMarkerTableVisible(this, !PlotVM.Plot.ShowMarkerTable);

    /// <summary>The plot's card (Plot.Card) from its right-click menu: the inspector's Card box and a marker table that
    /// follows the plot's card come along, and the edit recorder makes it one undo step.</summary>
    public void SetCard(bool on)
    {
        if (PlotVM.Plot.Card == on) return;
        PlotVM.Plot.Card = on;
        Inspector.RefreshAxesEditors();
        _parent.RefreshMarkerTable(this);
        RequestPlotRedraw();
    }

    /// <summary>
    /// Fires PlotNeedsRedraw so PlotContainerView calls InvalidateVisual
    /// on its PlotControl without going through the full PlotChanged pipeline.
    /// </summary>
    public void RequestPlotRedraw() => PlotNeedsRedraw?.Invoke(this, EventArgs.Empty);

    /// <summary>A link source on this plot moved: the display's dependents follow (brief-ddl-2 R-ddl2-3).</summary>
    internal void RequestLinkFollow(bool released = true) => _parent.RequestLinkFollow(released);

    /// <summary>The pins elsewhere in the display that <paramref name="marker"/> can drive, for its context menu's
    /// <b>Link plots ▸</b> (R-ddl2-2), each with the action that links or unlinks it.</summary>
    internal IReadOnlyList<(string Label, bool IsLinked, Action Toggle)> LinkTargetsFor(Marker marker)
        => _parent.LinkTargetsFor(marker);

    /// <summary>The markers <paramref name="marker"/> can sit at the frequency of, for <b>Same Frequency As ▸</b> and the
    /// marker editor; null when it is not on a frequency sweep.</summary>
    internal IReadOnlyList<FrequencySource>? FrequencySourcesFor(Marker marker) => _parent.FrequencySourcesFor(marker);

    /// <summary>Puts <paramref name="marker"/> at another marker's frequency from now on; null stops it.</summary>
    internal void SetSameFrequencyAs(Marker marker, string? leaderId) => _parent.SetSameFrequencyAs(marker, this, leaderId);

    /// <summary>
    /// Puts the box back where and how big an undo says it was. Taken as the plot type's settled size,
    /// so the next structural change does not re-coerce it as though the type had just changed.
    /// </summary>
    internal void RestoreGeometry(double left, double top, double width, double height)
    {
        _lastCoercedPlotType = PlotVM.Plot.PlotType;
        Left = left; Top = top; Width = width; Height = height;
    }

    /// <summary>
    /// Rebuilds the info-box VMs for this container (e.g. when ShowInfoBox is toggled).
    /// </summary>
    public void RequestInfoBoxRebuild() => _parent.OnContainerPlotChanged(this);

    /// <summary>
    /// Targeted add/remove of a single marker's InfoBox VM in response to a ShowInfoBox
    /// toggle. Unlike RequestInfoBoxRebuild this does not recreate the other InfoBox VMs,
    /// so an open MarkerEditor flyout bound to one of them stays alive.
    /// </summary>
    public void SetMarkerInfoBoxVisibility(Marker marker, Trace trace)
        => _parent.SetMarkerInfoBoxVisibility(marker, trace, this);

    /// <summary>
    /// Returns the live InfoBox VM for a marker, or a transient one (not displayed) when the
    /// marker's info box is hidden. Lets the editor flyout open regardless of ShowInfoBox.
    /// </summary>
    public MarkerInfoBoxViewModel GetOrCreateInfoBoxVm(Marker marker, Trace trace)
        => _parent.GetOrCreateInfoBoxVm(marker, trace, this);

    /// <summary>
    /// Returns the lowest m-number not currently used by any marker on any
    /// plot in the whole DataDisplay.
    /// </summary>
    public int GetNextMarkerIndex() => _parent.GetNextMarkerIndex();

    /// <summary>Remove this container from the DataDisplay.</summary>
    public void RequestRemoveSelf() => _parent.RemovePlot(this);

    /// <summary>
    /// Returns the logical right edge of the viewable DataDisplay area.
    /// Pass the DataDisplay control's actual screen width (Bounds.Width).
    /// </summary>
    public double GetViewableRightEdge(double dataDisplayScreenWidth)
        => _parent.GetViewableRightEdge(dataDisplayScreenWidth);


    // ---- Undo / Redo hooks ------------------------------------------

    /// <summary>Pushes an already-applied command onto the parent's undo stack.</summary>
    internal void PushUndoCommand(IUndoableCommand cmd) => _parent.UndoRedo.Push(cmd);

    /// <summary>
    /// Called at the start of a move drag (threshold first crossed).
    /// Routes to DataDisplayViewModel to snapshot positions of all selected items.
    /// </summary>
    internal void BeginMove() => _parent.BeginMoveOperation();

    /// <summary>A drag on the plot's body starts: selected first when it is not, the Properties panel told at the end.</summary>
    internal void BeginMoveSelecting() => _parent.BeginMoveFromPlot(this);

    /// <summary>
    /// Called when the move drag ends.
    /// Routes to DataDisplayViewModel to push a undo command with start/end positions.
    /// </summary>
    internal void EndMove() => _parent.EndMoveOperation();

    /// <summary>
    /// Called by PlotContainerView when PlotControl fires its MarkerAdded event.
    /// Routes to DataDisplayViewModel to record an undo command.
    /// A marker added from a menu is also SELECTED (R-dfr26-6-4), so the arrow keys step it at once
    /// rather than after a click on it.
    /// </summary>
    public void OnMarkerAdded(Marker marker, Trace trace)
    {
        // A new marker's box takes its plot's look: on a card when the plot is on one, the text alone when it is not.
        marker.InfoBoxCard ??= PlotVM.Plot.Card;
        _parent.RecordMarkerAdded(marker, trace, this);
        if (FindMarkerInfoBoxVm(marker) is { } box) _parent.SelectOnly(box);
        GetMarkerTable()?.RevealMarker(marker, trace);
    }

    /// <summary>
    /// Removes the given marker from its trace with undo/redo support.
    /// Called by PlotControl for marker-remove paths that bypass MarkerInfoBoxViewModel.
    /// </summary>
    public void RemoveMarkerWithUndo(Marker marker, Trace trace)
        => _parent.RemoveMarkerWithUndo(marker, trace, this);

    /// <summary>
    /// Records this plot's axis-window change (pan / wheel zoom / Autoscale) on the display's undo
    /// stack, which is also what dirties the document. Pass the windows as they were BEFORE the
    /// gesture; the current ones are read here. See
    /// <see cref="DataDisplayViewModel.PushAxesWindowChange"/> for <paramref name="coalesce"/>.
    /// </summary>
    public void PushAxesWindowChange(PlotRect oldWindow, PlotRect oldSecondary, bool coalesce = false)
        => _parent.PushAxesWindowChange(this, oldWindow, oldSecondary, coalesce);

    /// <summary>The same, from every range as it was before (<see cref="Axes.Ranges"/>).</summary>
    public void PushAxesWindowChange(AxesRanges before, bool coalesce = false)
        => _parent.PushAxesWindowChange(this, before, coalesce);

    /// <summary>
    /// Returns the MarkerInfoBoxViewModel for the given marker,
    /// or null if no info box currently exists (e.g. before the first PlotChanged).
    /// </summary>
    public MarkerInfoBoxViewModel? FindMarkerInfoBoxVm(Marker marker) =>
        _parent.MarkerInfoBoxes.FirstOrDefault(m => m.Marker == marker);

    /// <summary>
    /// Returns all marker info-box VMs currently associated with this container.
    /// Used by PlotExporter to draw info boxes on the export canvas.
    /// </summary>
    public IReadOnlyList<MarkerInfoBoxViewModel> GetMarkerInfoBoxes() =>
        _parent.MarkerInfoBoxes.Where(m => m.Container == this).ToList();

    /// <summary>This plot's floating legend box, or null — for PlotExporter, which draws it as it draws the info boxes.</summary>
    public LegendBoxViewModel? GetLegendBox() => _parent.LegendBoxes.FirstOrDefault(b => b.Container == this);
    public MarkerTableViewModel? GetMarkerTable() => _parent.MarkerTables.FirstOrDefault(table => table.Container == this);

    /// <summary>
    /// Returns the markers belonging to this container whose InfoBoxes are selected.
    /// Called by PlotControl each render frame to drive the
    /// per-glyph selection highlight.
    /// </summary>
    public IEnumerable<Marker> GetSelectedMarkers() =>
        _parent.MarkerInfoBoxes
               .Where(m => m.IsSelected && m.Container == this)
               .Select(m => m.Marker);

    /// <summary>
    /// Arrow-key fine movement: steps every selected marker by one x-axis sample
    /// (<paramref name="direction"/> &gt; 0 = next higher x, &lt; 0 = next lower; spectral axes step in
    /// frequency). Drives the move from EITHER the plot canvas or a focused info box, so both surfaces
    /// behave identically. Rect, Smith and Polar; never a contour. Repositions each info box and redraws via the light
    /// <c>OnMarkerMoved</c> path — NOT a full info-box rebuild — so keyboard focus on the info box
    /// survives repeated presses; the redraw also marks the document dirty. Returns true when at least
    /// one selected marker was eligible (so the caller consumes the arrow key even at an axis end).
    /// </summary>
    public bool StepSelectedMarkers(int direction)
    {
        if (direction == 0 || PlotVM.Plot.PlotType is not (PlotType.Rect or PlotType.Smith or PlotType.Polar)) return false;

        bool eligible = false, moved = false;
        var selected = GetSelectedMarkers().ToList();
        var doc = selected.Any(m => m.FreqFrom is not null) ? _parent.CurrentLinkDocument() : null;
        foreach (var marker in selected)
        {
            // Selected with the marker it follows, it goes where that one goes rather than one step of its own.
            if (doc is not null && marker.FreqFrom is not null && MarkerFollow.FollowsAny(doc, marker, selected)) { eligible = true; continue; }
            var trace = PlotVM.Plot.Traces.FirstOrDefault(t => t.Markers.Contains(marker));
            if (trace is null || trace.IsContourTrace) continue;
            eligible = true;
            double beforeFrequency = marker.Freq;
            var beforePosition = marker.PositionStatic;
            var beforeFunction = marker.Function;
            var resolved = PlotVM.Plot.ResolveMarker(trace, marker);
            if (resolved.Unavailable) continue;
            marker.Freq = resolved.Freq;
            marker.PositionStatic = resolved.PositionStatic;
            if (trace.StepMarkerAlongX(marker, direction))
            {
                marker.StopFollowing();
                if (beforeFunction is MarkerFunction.Minimum or MarkerFunction.Maximum)
                {
                    marker.Function = MarkerFunction.Normal;
                    if (FindMarkerInfoBoxVm(marker) is { } box)
                        PushUndoCommand(new MoveMarkerFrequencyCommand(box, beforeFrequency, beforePosition,
                            marker.Freq, marker.PositionStatic, beforeFunction, marker.Function));
                }
                moved = true;
                FindMarkerInfoBoxVm(marker)?.OnMarkerMoved();   // reposition box + redraw + dirty
            }
            else
            {
                marker.Freq = beforeFrequency;
                marker.PositionStatic = beforePosition;
            }
        }
        if (moved)
        {
            RequestPlotRedraw();   // ensure the glyph redraws (and dirty fires) even if a box is hidden
            RequestLinkFollow();   // and whatever follows the marker follows it (brief-ddl-2)
        }
        return eligible;
    }

    /// <summary>
    /// Selects all marker InfoBoxes that belong to this container,
    /// deselecting all plots and other containers' InfoBoxes.
    /// </summary>
    public void SelectAllMarkers() => _parent.SelectAllMarkersForContainer(this);
}
