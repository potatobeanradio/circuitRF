// ================================================================
//  PlotControl.cs  —  Avalonia custom control for Plot rendering
//
//  Interaction:
//    Left-drag         → pan Window + WindowSecondary together
//    Right-drag        → pan WindowSecondary Y only (when visible)
//    Ctrl+scroll       → zoom centred on cursor world position
//    Double-click      → opens Plot Inspector flyout (or adds marker)
// ================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;
using Material.Icons;
using Material.Icons.Avalonia;
using RfCore;
using CircuitRF.Ui.DataDisplay;
using CircuitRF.Ui.DataDisplay.ViewModels;
using CircuitRF.Ui.Views.DataDisplay;
using CircuitRF.Ui.Renderers;

namespace CircuitRF.Ui.DataDisplay.Controls
{
    public class PlotControl : Control
    {
        // ============================================================
        //  Direct Property: Plot
        // ============================================================

        public static readonly DirectProperty<PlotControl, Plot?> PlotProperty =
            AvaloniaProperty.RegisterDirect<PlotControl, Plot?>(
                nameof(Plot),
                o => o.Plot,
                (o, v) => o.Plot = v);

        private Plot? _plot;

        /// <summary>The Plot model to render.  Bind from AXAML or set in code-behind.</summary>
        public Plot? Plot
        {
            get => _plot;
            set
            {
                SetAndRaise(PlotProperty, ref _plot, value);
                InvalidateVisual();
            }
        }

        // ============================================================
        //  Direct Property: PlotTheme
        // ============================================================

        public static readonly DirectProperty<PlotControl, RenderTheme> PlotThemeProperty =
            AvaloniaProperty.RegisterDirect<PlotControl, RenderTheme>(
                nameof(PlotTheme),
                o => o.PlotTheme,
                (o, v) => o.PlotTheme = v);

        private RenderTheme _theme = RenderTheme.Light;

        /// <summary>Visual theme.  Defaults to <see cref="RenderTheme.Light"/>.</summary>
        public RenderTheme PlotTheme
        {
            get => _theme;
            set
            {
                SetAndRaise(PlotThemeProperty, ref _theme, value);
                InvalidateVisual();
            }
        }

        // ============================================================
        //  Plain CLR property: ZoomFactor
        // ============================================================

        /// <summary>
        /// Zoom factor per scroll-wheel notch.
        /// 1.15 = each notch zooms in or out by 15 %.
        /// </summary>
        public double ZoomFactor { get; set; } = 1.15;

        // ============================================================
        //  Styled Property: EnablePanning
        // ============================================================

        public static readonly StyledProperty<bool> EnablePanningProperty =
            AvaloniaProperty.Register<PlotControl, bool>(nameof(EnablePanning), defaultValue: true);

        /// <summary>
        /// When false, left-drag does not pan the axes window.
        /// Events bubble up to the parent so PlotContainerView can handle moving.
        /// </summary>
        public bool EnablePanning
        {
            get => GetValue(EnablePanningProperty);
            set => SetValue(EnablePanningProperty, value);
        }

        // ============================================================
        //  Styled Properties: CanDeletePlot / CanEditPlotProperties
        // ============================================================

        public static readonly StyledProperty<bool> CanDeletePlotProperty =
            AvaloniaProperty.Register<PlotControl, bool>(nameof(CanDeletePlot), defaultValue: true);

        /// <summary>
        /// When false, the context menu's <b>Delete Plot</b> is shown disabled.
        /// </summary>
        /// <remarks>
        /// <b>Owner, 2026-08-20:</b> <i>"the plot's context menu shows Delete Plot as enabled. It
        /// should be disabled in a Match Designer window."</i> A plot hosted OUTSIDE the Data Display
        /// canvas has no owner to be removed from — <c>DeletePlotRequested</c> reaches nobody, so the
        /// item did nothing and looked as though it should. Disabled rather than hidden: the menu is
        /// the Data Display's, and a user who knows it should see the same entries in the same
        /// places, greyed where this host does not offer them.
        /// </remarks>
        public bool CanDeletePlot
        {
            get => GetValue(CanDeletePlotProperty);
            set => SetValue(CanDeletePlotProperty, value);
        }

        public static readonly StyledProperty<bool> CanEditPlotPropertiesProperty =
            AvaloniaProperty.Register<PlotControl, bool>(nameof(CanEditPlotProperties), defaultValue: true);

        /// <summary>
        /// When false, the context menu's <b>Plot Properties…</b> is shown disabled and a double-tap
        /// does not open the inspector flyout. Same report and same reasoning as
        /// <see cref="CanDeletePlot"/>.
        /// </summary>
        public bool CanEditPlotProperties
        {
            get => GetValue(CanEditPlotPropertiesProperty);
            set => SetValue(CanEditPlotPropertiesProperty, value);
        }

        public static readonly StyledProperty<bool> CanEditAxesLabelsProperty =
            AvaloniaProperty.Register<PlotControl, bool>(nameof(CanEditAxesLabels), defaultValue: true);

        /// <summary>
        /// When false, the context menu's <b>Axes Labels…</b> is shown disabled and a double-tap on the title or an axis
        /// label opens nothing — for a host that writes the labels itself on every rebuild (the Model Composer), where an
        /// edit would be gone at the next one.
        /// </summary>
        public bool CanEditAxesLabels
        {
            get => GetValue(CanEditAxesLabelsProperty);
            set => SetValue(CanEditAxesLabelsProperty, value);
        }

        public static readonly StyledProperty<bool> CanAddMarkersProperty =
            AvaloniaProperty.Register<PlotControl, bool>(nameof(CanAddMarkers), defaultValue: true);

        /// <summary>
        /// When false, the context menu's <b>Add Marker</b> is shown disabled and a double-tap near a trace adds none — for
        /// a host whose plot draws no marker (the RF Chain Budget's), where the item looked live and did nothing.
        /// </summary>
        public bool CanAddMarkers
        {
            get => GetValue(CanAddMarkersProperty);
            set => SetValue(CanAddMarkersProperty, value);
        }

        // ============================================================
        //  Events
        // ============================================================

        /// <summary>
        /// Raised after every pan, zoom, or reset so the host can
        /// update derived state (marker readouts, axis-limit editors, …).
        /// </summary>
        public event EventHandler? PlotChanged;

        /// <summary>
        /// Raised after a marker has been taken off its trace by this control's own marker context
        /// menu — <b>whichever of the three removal paths that menu took</b>.
        /// </summary>
        /// <remarks>
        /// <b>A removal had no event of its own, and that was a defect</b> (owner report,
        /// 2026-09-19: a marker deleted from the context menu came back on the next component
        /// edit). A host whose DOCUMENT is the authority for the marker set — the Smith Chart tool,
        /// whose traces are all rebuilt from the design on every edit — has to be told, or its copy
        /// of the marker simply survives and is re-attached on the next rebuild. Two of the three
        /// paths route through the container's view model and never reach
        /// <see cref="PlotChanged"/> at all; the third raises it, and a host listening only to that
        /// one saw the removal only sometimes.
        ///
        /// <para><b>Not folded into <see cref="PlotChanged"/></b>: that event already fires on the
        /// container path by its own route, so raising it here as well would rebuild the Data
        /// Display's info boxes twice for one removal.</para>
        /// </remarks>
        public event EventHandler? MarkerRemoved;

        /// <summary>
        /// Raised when the user chooses "Delete Plot" from the context menu.
        /// The host (PlotContainerView) should remove this plot from the DataDisplay.
        /// </summary>
        public event EventHandler? DeletePlotRequested;

        /// <summary>
        /// Raised immediately after a marker is added to a trace via the context menu.
        /// The host (PlotContainerView) should record an undo command.
        /// Parameters: (Marker added, Trace it was added to).
        /// </summary>
        public event Action<Marker, Trace>? MarkerAdded;

        /// <summary>
        /// Raised when a marker is moved (freq or stability position updated) or added/removed.
        /// The host should refresh marker info boxes on this event.
        /// </summary>
        public event EventHandler? MarkerMoved;

        // ============================================================
        //  Private interaction state
        // ============================================================

        private PlotDetail  _renderDetail        = PlotDetail.Full;

        /// <summary>The trial families' member pictures (TrialLayerCache): a page pan redraws this plot unchanged every
        /// frame, and the members are the costly part. Read only on the render thread, by the draw operation.</summary>
        private readonly TrialLayerCache _trialCache = new();

        // ---- ANT-10: the 3D pattern surface's own gesture state ----------
        //
        //  Three things and no more (§3): rotate, zoom, reset. The surface owns the LEFT DRAG on its
        //  own plot, which on every other kind is the move/select gesture — a 3D view whose rotate
        //  needs a modifier is a 3D view nobody turns, and there is no axis window here for the
        //  move/select conflict of Axes.LockedPanning to be about.
        //
        //  THAT REASONING WAS HALF RIGHT AND COST THE PLOT ITS SELECTION (owner report, 2026-09-11:
        //  a 3D plot could not be selected). There is indeed no axis window — but the container's
        //  SELECT gesture is on the same left press, and marking the press handled meant
        //  PlotContainerView never armed and its release never selected. Selection is not a drag:
        //  it is decided by a press that does NOT move, so the two can share the gesture. The press
        //  selects through the container's own commands — the same RequestSelectOnly /
        //  RequestToggleSelect the container calls, not a second selection path — and THEN takes
        //  the rotate drag.
        private bool           _surfaceRotating;
        private Point          _surfaceRotateStart;
        private PatternCamera  _surfaceRotateFrom;
        private PatternCamera  _surfaceUndoCamera;
        private bool        _isDragging;
        private bool        _isDraggingSecondary;
        /// <summary>The left-drag pan under way began with Ctrl/Cmd, so it moves the axes even while panning is locked.</summary>
        private bool        _panEvenIfLocked;
        private Point       _dragStartScreen;

        // The axis windows as they were when the current pan began — the "before" half of the undo
        // entry pushed on release. Kept separately from Axes.WindowState, which the pan itself
        // rewrites as it goes.
        private AxesRanges _panUndo;

        /// <summary>The extra axis whose numbers the pan began over: it moves alone. Null moves every axis.</summary>
        private ExtraAxis? _panExtraAxis;

        // Ctrl/Cmd over a plot with an X2 shows grips on X2's line: its ends set its width, its middle its offset.
        private bool   _x2GripsShown, _x2GripCursor;
        private static Cursor? _x2MoveCursor, _x2EndCursor;
        private static Cursor X2MoveCursor => _x2MoveCursor ??= new Cursor(StandardCursorType.SizeAll);
        private static Cursor X2EndCursor  => _x2EndCursor  ??= new Cursor(StandardCursorType.SizeWestEast);
        private X2Grip _x2Drag;
        private (double From, double To) _x2DragStart;

        /// <summary>Pointer travel below which a press-release is a CLICK rather than a pan, in
        /// canvas pixels. Matches <c>PlotContainerView.DragThreshold</c> deliberately: the two
        /// decide the same question about the same gesture, and a plot whose click-to-select needed
        /// a different amount of stillness than the one beside it would just feel broken.</summary>
        private const double ClickSelectThreshold = 4.0;
        private bool        _rightButtonDown;
        private bool        _rightDragOccurred;
        private ContextMenu _contextMenu = null!;
        // brief-datadisplay-fix-context-menu-stacking.md: one reused instance per DYNAMIC-content
        // menu (Pattern B — populate-then-open, never `new ContextMenu()` per click). _contextMenu
        // above is the existing correct Pattern A (static content, cached once).
        private ContextMenu? _markerContextMenu;
        private ContextMenu? _traceHeaderContextMenu;
        private ContextMenu? _tableContextMenu;
        private MaterialIcon _iconAxesLocked = new MaterialIcon();
        private MaterialIcon _iconPositionLocked = new MaterialIcon();
        private MenuItem? _positionLockMenuItem;
        private MaterialIcon _iconCard = new MaterialIcon();
        private MenuItem? _cardMenuItem;

        /// <summary>Shows the Lock Position row: only where the plot sits on a canvas it can be moved on (the Data
        /// Display), not in a tool window that lays its plots out itself.</summary>
        public bool ShowPositionLock { get; set; }

        // The admittance grid's own checkbox glyph and its row — the same two-object pattern the
        // lock above uses, and for the same reason: the menu instance is cached for the control's
        // lifetime, so the tick has to be re-read on every open rather than set once at build time.
        private MaterialIcon _iconAdmittance = new MaterialIcon();
        private MenuItem?    _admittanceMenuItem;
        private MenuItem?    _axesLabelsMenuItem;

        // The Smith chart's Chart submenu (SmithChartLook, docs/design/smith-chart.md §5.4a) — rebuilt from
        // the plot on every open, for the reason the admittance row's tick is re-read.
        private MenuItem?    _smithChartMenuItem;

        // Marker symbol drag state
        private Marker? _draggingMarker;
        private Marker? _markerBeforeDrag;
        private Trace?  _draggingTrace;

        // VSWR locus drag state
        private Marker? _draggingVswrMarker;
        private Trace?  _draggingVswrTrace;
        private Point   _vswrReadoutPt;
        private bool    _vswrReadoutActive;

        // Right-click state
        private Point    _lastRightClickPos;
        private Marker?  _rightClickedMarker;
        private Trace?   _rightClickedTrace;
        private Trace?   _rightClickedLegendTrace;   // a legend entry under the right-press (DFR27-3)

        // A left-press on a DOCKED legend: it is selected at once, and a drag past the click threshold lifts it out of
        // the plot as a floating box (LegendPlacement.Floating) that the rest of the drag moves.
        private bool    _legendPressed;
        private bool    _legendLifted;
        private SKRect  _legendPressRect;
        private Point   _legendPressWindowPt;
        private ContextMenu? _legendContextMenu;
        private MenuItem? _addMarkerMenuItem;
        private MenuItem? _markerTableMenuItem;
        private MenuItem? _addAsGoalMenuItem;
        private MenuItem? _addMapMenuItem;
        private MenuItem? _trialMenuItem;
        private MenuItem? _selectAllMarkersMenuItem;
        private MenuItem? _plotPropertiesMenuItem;
        private MenuItem? _deletePlotMenuItem;
        private MenuItem? _axesLimitsMenuItem;
        private MenuItem? _autoscaleMenuItem;

        // Inspector flyout state
        private Flyout?                  _inspectorFlyout;
        private PlotInspectorViewModel?  _inspectorVm;

        /// <summary>
        /// Tells the inspector the camera moved, so its four named-view buttons stop showing
        /// themselves as active the moment a drag or a wheel leaves the view they name. The
        /// CONTAINER's inspector, not <see cref="_inspectorVm"/> — that one is only set when the
        /// flyout has been opened, and the Properties pane's inspector is the one usually on screen.
        /// </summary>
        private void NotifySurfaceCamera()
        {
            (ContainerProvider?.Invoke()?.Inspector ?? _inspectorVm)?.NotifySurfaceCameraChanged();
        }
        private PlotInspectorView?       _inspectorView;
        private Control?                 _inspectorFlyoutAnchor;
        // When true, a color-picker dialog is open; the flyout Closed handler re-shows instead of cleaning up.
        private bool                     _suppressInspectorDismiss;

        // Table column-resize drag state
        private bool   _tableColResizeDragging;
        private int    _tableResizeColIndex;
        private double _tableResizeStartWidth;
        private Point  _tableResizeStartPt;

        // Table right-click context
        private Trace? _rightClickedDataTrace;
        private double _rightClickedDataFreq = double.NaN;

        // Table marker drag state
        private Marker? _tableDraggingMarker;
        private Trace?  _tableDraggingTrace;
        private int     _tableDraggingColIndex;

        // Axes-labels flyout state
        private Flyout?              _labelsflyout;
        private AxesLabelsViewModel? _labelsVm;

        // Axes-limits flyout state
        private Flyout?              _axesLimitsFlyout;
        private AxesLimitsViewModel? _axesLimitsVm;

        /// <summary>
        /// Returns the next globally-unique marker index (lowest unused m-number).
        /// Set by PlotContainerView.axaml.cs once the DataContext is resolved.
        /// Falls back to trace.Markers.Count+1 when null.
        /// </summary>
        public Func<int>? NextMarkerIndexProvider { get; set; }

        /// <summary>
        /// Looks up the <see cref="MarkerInfoBoxViewModel"/> for a given marker.
        /// Set by PlotContainerView.axaml.cs once the DataContext is resolved.
        /// </summary>
        public Func<Marker, MarkerInfoBoxViewModel?>? FindMarkerInfoBoxVmProvider { get; set; }

        /// <summary>
        /// Returns the <see cref="PlotContainerViewModel"/> that hosts this control.
        /// Set by PlotContainerView.axaml.cs; used by <see cref="PlotExporter"/> to
        /// retrieve label strips, marker info-box positions, and screen-space layout.
        /// </summary>
        public Func<PlotContainerViewModel?>? ContainerProvider { get; set; }

        /// <summary>
        /// A tool is armed on the display (marker, drawing or magnifier): the plot shows the canvas's crosshair instead of
        /// its own arrow, so the pointer does not say "no tool" the moment it crosses onto a plot. Set by
        /// <c>PlotContainerView</c>, which follows the display.
        /// </summary>
        public bool ToolArmed
        {
            get => _toolArmed;
            set
            {
                if (_toolArmed == value) return;
                _toolArmed = value;
                // Unarmed it inherits the canvas's cursor, which is the arrow, or the copy cursor while Alt duplicates.
                Cursor = value ? new Cursor(StandardCursorType.Cross) : null;
            }
        }
        private bool _toolArmed;

        /// <summary>
        /// Returns the set of markers that currently have selected InfoBoxes, filtered
        /// to this container.
        /// </summary>
        public Func<IEnumerable<Marker>>? SelectedMarkersProvider { get; set; }

        // ============================================================
        //  The overlay seam (brief-smith-5-chart.md R-smith5-6)
        // ============================================================

        /// <summary>
        /// Transient chrome with a gesture of its own, drawn above the traces and below the markers
        /// — the Smith Chart tool's grippers, and brief 9's constant-Q arcs.
        /// </summary>
        /// <remarks>
        /// <b>Additive, and null is the whole of the old behaviour.</b> With no overlay set this
        /// control draws what it always drew and every press reaches the handler it always reached:
        /// the hit test below is the only new branch on the pointer path and it is guarded on this
        /// property being non-null AND answering with a handle. See <see cref="IPlotOverlay"/> for
        /// the four rules the seam carries.
        /// </remarks>
        public IPlotOverlay? Overlay { get; set; }

        /// <summary>The handle an overlay drag is in flight on, or null. Null is also what makes
        /// Escape and the release path no-ops when no overlay gesture is running.</summary>
        private object? _overlayDragHandle;

        /// <summary>What the pointer is hovering, so a move that does not change it raises no
        /// redraw — a hover test runs on every pointer move over the plot.</summary>
        private object? _overlayHoverHandle;

        private readonly DispatcherTimer _hoverPreviewTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
        private Point _hoverPreviewPosition;
        private HoverReadout? _hoverPreview;
        private Marker? _hoveredMarker;
        private Trace? _hoveredMarkerTrace;
        private bool _hoverPointerPressed;

        /// <summary>
        /// The world point under a canvas position, on the PRIMARY axis — Γ on a Smith plot.
        /// </summary>
        /// <remarks>
        /// Built from the live plot and this control's own bounds on every call rather than cached:
        /// the transform depends on the window, and the window moves under a pan and a zoom.
        /// </remarks>
        private System.Numerics.Complex OverlayWorldAt(Point pos)
        {
            var tf = PlotRenderer.BuildTransforms(_plot!, (Bounds.Width, Bounds.Height));
            var (wx, wy) = tf.PrimaryFromCanvas((float)pos.X, (float)pos.Y);
            return new System.Numerics.Complex(wx, wy);
        }

        /// <summary>The overlay's answer for a canvas position, or null when there is no overlay,
        /// no plot, or nothing of the overlay's under the cursor.</summary>
        private object? OverlayHitTest(Point pos, bool shift = false)
        {
            if (Overlay is not { } ov || _plot is null) return null;
            var tf = PlotRenderer.BuildTransforms(_plot, (Bounds.Width, Bounds.Height));
            return ov.HitTest(pos.X, pos.Y, tf, shift);
        }

        private void ScheduleHoverPreview(Point position)
        {
            if (_plot is null)
            {
                ClearHoverState();
                return;
            }
            var markerHit = HitTestMarker(position);
            Marker? marker = markerHit?.Marker;
            Trace? trace = markerHit?.Trace;
            bool markerChanged = !ReferenceEquals(marker, _hoveredMarker)
                              || !ReferenceEquals(trace, _hoveredMarkerTrace);
            _hoveredMarker = marker;
            _hoveredMarkerTrace = trace;
            if (markerChanged) InvalidateVisual();
            if (markerHit.HasValue)
            {
                ClearHoverPreview();
                return;
            }
            if (_plot is null || _plot.PlotType is not (PlotType.Rect or PlotType.Smith or PlotType.Polar)
                || _hoverPointerPressed || _isDragging || _isDraggingSecondary || _surfaceRotating
                || _legendPressed || _legendLifted || _tableColResizeDragging || _tableDraggingMarker is not null
                || _draggingMarker is not null || _draggingVswrMarker is not null || _overlayDragHandle is not null
                || _rightButtonDown || ContainerProvider?.Invoke()?.MarkerToolArmed == true)
            {
                ClearHoverPreview();
                return;
            }
            _hoverPreviewPosition = position;
            _hoverPreviewTimer.Stop();
            _hoverPreviewTimer.Start();
        }

        private void ClearHoverPreview()
        {
            _hoverPreviewTimer.Stop();
            if (_hoverPreview is null) return;
            _hoverPreview = null;
            InvalidateVisual();
        }

        private void ClearHoverState()
        {
            ClearHoverPreview();
            if (_hoveredMarker is null) return;
            _hoveredMarker = null;
            _hoveredMarkerTrace = null;
            InvalidateVisual();
        }

        private void UpdateHoverPreview()
        {
            _hoverPreviewTimer.Stop();
            if (_plot is null || _hoverPointerPressed || _isDragging || _isDraggingSecondary
                || _surfaceRotating || _legendPressed || _legendLifted || _tableColResizeDragging
                || _tableDraggingMarker is not null || _draggingMarker is not null
                || _draggingVswrMarker is not null || _overlayDragHandle is not null || _rightButtonDown)
            {
                ClearHoverPreview();
                return;
            }

            var next = BuildHoverPreview(_hoverPreviewPosition);
            if (_hoverPreview is { } previous && next is { } current
                && previous.PointerPx == current.PointerPx && previous.Lines.SequenceEqual(current.Lines)) return;
            _hoverPreview = next;
            InvalidateVisual();
        }

        private HoverReadout? BuildHoverPreview(Point position)
        {
            if (_plot is not { PlotType: PlotType.Rect or PlotType.Smith or PlotType.Polar } plot
                || Bounds.Width <= 0 || Bounds.Height <= 0) return null;

            var transforms = PlotRenderer.BuildTransforms(plot, (Bounds.Width, Bounds.Height));
            var viewport = transforms.Viewport;
            double normalizedX = position.X / Bounds.Width;
            double normalizedY = position.Y / Bounds.Height;
            if (normalizedX < viewport.X || normalizedX > viewport.X + viewport.Width
                || normalizedY < viewport.Y || normalizedY > viewport.Y + viewport.Height) return null;

            const double hitRadius = 20;
            double bestDistance = hitRadius * hitRadius;
            Trace? bestTrace = null;
            System.Numerics.Vector2 bestPoint = default;
            int bestCurve = -1;
            int bestPointIndex = -1;

            void ConsiderPoint(Trace trace, System.Numerics.Vector2 point, int pointIndex, int curveIndex)
            {
                if (!float.IsFinite(point.X) || !float.IsFinite(point.Y)) return;
                var screen = transforms.ToCanvas(point.X, point.Y, trace.Slot);
                if (!transforms.Draws(trace.Slot, screen.X)) return;
                double dx = screen.X - position.X;
                double dy = screen.Y - position.Y;
                double distance = dx * dx + dy * dy;
                if (distance >= bestDistance) return;
                bestDistance = distance;
                bestTrace = trace;
                bestPoint = point;
                bestCurve = curveIndex;
                bestPointIndex = pointIndex;
            }

            foreach (var trace in plot.Traces)
            {
                if (trace.IsHidden || trace.IsAnnotation || trace.IsContourTrace || trace.IsSummaryColumn) continue;
                if (trace.IsStabilityCircle)
                {
                    var world = transforms.PrimaryFromCanvas((float)position.X, (float)position.Y);
                    var nearest = trace.FindNearestTraceData(new System.Numerics.Vector2((float)world.Wx, (float)world.Wy),
                        transforms.XLog, transforms);
                    if (nearest is { } hit) ConsiderPoint(trace, hit.NearestPoint, hit.FreqIndex, -1);
                    continue;
                }
                if (trace.IsFamily)
                {
                    for (int curve = 0; curve < trace.FamilyCurves.Count; curve++)
                        for (int index = 0; index < trace.FamilyCurves[curve].Points.Count; index++)
                            ConsiderPoint(trace, trace.FamilyCurves[curve].Points[index], index, curve);
                }
                else
                    for (int index = 0; index < trace.Points.Count; index++)
                        ConsiderPoint(trace, trace.Points[index], index, -1);
            }

            if (bestTrace is null || bestPointIndex < 0) return null;
            double frequency = 0;
            if (!bestTrace.IsCubeBound && bestTrace.Data.Frequencies.Length > 0)
            {
                var frequencies = bestTrace.Data.Frequencies;
                // A stability circle's hit is already a frequency index; any other trace's is a point, read back to the
                // sample it was drawn from. Only a Rect plot's X is a frequency: on a Smith or Polar chart it is Re(Γ),
                // and matching it against the frequencies read the lowest one wherever the pointer was.
                int frequencyIndex = Math.Clamp(
                    bestTrace.IsStabilityCircle ? bestPointIndex : bestTrace.SampleOfPoint(bestPointIndex),
                    0, frequencies.Length - 1);
                if (plot.PlotType == PlotType.Rect && bestTrace.XIsFrequency && !bestTrace.IsStabilityCircle)
                {
                    double scale = plot.FreqUnits.Scale();
                    double bestXDistance = double.PositiveInfinity;
                    for (int index = 0; index < frequencies.Length; index++)
                    {
                        double distance = Math.Abs(frequencies[index] * scale - bestPoint.X);
                        if (distance >= bestXDistance) continue;
                        bestXDistance = distance;
                        frequencyIndex = index;
                    }
                }
                frequency = frequencies[frequencyIndex];
            }
            var markerPosition = bestTrace.IsFamily
                ? new System.Numerics.Vector2(bestPoint.X, bestCurve)
                : bestPoint;
            var marker = new Marker(bestTrace, frequency, false, false, 1, plot.FreqUnits)
            {
                PositionStatic = markerPosition,
            };
            var coordinateIndices = new List<int>();
            var lines = bestTrace.BuildMarkerBoxLines(marker, plot.FreqUnits, showFilePrefix: false,
                plotTraces: [bestTrace], coordinateIndices: coordinateIndices);
            var previewLines = new List<string> { bestTrace.ReadoutDescription(false) };
            previewLines.AddRange(coordinateIndices.Select(index => lines[index].Text));
            for (int index = 1; index < lines.Count; index++)
                if (!coordinateIndices.Contains(index))
                    previewLines.Add(MarkerTable.CellValue(bestTrace, lines[index].Text));
            return new HoverReadout(previewLines, new SkiaSharp.SKPoint((float)position.X, (float)position.Y));
        }

        // ============================================================
        //  Direct Property: Library
        // ============================================================

        public static readonly DirectProperty<PlotControl, DataSourceLibraryViewModel?> LibraryProperty =
            AvaloniaProperty.RegisterDirect<PlotControl, DataSourceLibraryViewModel?>(
                nameof(Library),
                o => o.Library,
                (o, v) => o.Library = v);

        private DataSourceLibraryViewModel? _library;

        /// <summary>
        /// SNP library reference forwarded to the flyout PlotInspectorViewModel.
        /// </summary>
        public DataSourceLibraryViewModel? Library
        {
            get => _library;
            set => SetAndRaise(LibraryProperty, ref _library, value);
        }

        // ============================================================
        //  Constructor
        // ============================================================

        public PlotControl()
        {
            Focusable = true;
            PointerPressed      += OnPointerPressed;
            PointerMoved        += OnPointerMoved;
            PointerReleased     += OnPointerReleased;
            PointerExited       += (_, _) => { ClearHoverState(); ShowX2Grips(false); };
            PointerWheelChanged += OnPointerWheel;
            _hoverPreviewTimer.Tick += (_, _) => UpdateHoverPreview();

            ((Avalonia.Controls.IResourceHost)this).ResourcesChanged += (_, _) => InvalidateVisual();
        }

        // ============================================================
        //  Visual tree attach / detach — subscribe to window resize
        // ============================================================

        /// <summary>The window this is subscribed to. Kept because by the time a control hears it was detached it has no
        /// top level to ask for, and handlers left behind keep a closed plot alive and hearing every key.</summary>
        private TopLevel? _attachedTo;

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (TopLevel.GetTopLevel(this) is TopLevel topLevel)
            {
                _attachedTo = topLevel;
                topLevel.SizeChanged += OnTopLevelSizeChanged;
                topLevel.AddHandler(KeyDownEvent, OnTopLevelKey, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
                topLevel.AddHandler(KeyUpEvent,   OnTopLevelKey, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
            }
        }

        /// <summary>The grips come and go with the key itself, without the pointer having to move.</summary>
        private void OnTopLevelKey(object? sender, KeyEventArgs e)
        {
            if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LWin or Key.RWin)
                ShowX2Grips(e.RoutedEvent == KeyDownEvent && IsPointerOver);
        }

        private void ShowX2Grips(bool show)
        {
            show = _x2Drag != X2Grip.None
                || show && _plot is { PlotType: PlotType.Rect } p && p.Axes.X2.Show && ContainerProvider?.Invoke() is not null;
            if (!show && _x2GripCursor) { Cursor = null; _x2GripCursor = false; }
            if (show == _x2GripsShown) return;
            _x2GripsShown = show;
            InvalidateVisual();
        }

        private X2Grip X2GripAt(Point at) => _plot is null ? X2Grip.None
            : AxesRenderer.HitTestX2Grip(_plot, PlotRenderer.BuildTransforms(_plot, (Bounds.Width, Bounds.Height)), (float)at.X, (float)at.Y);

        private void DrawX2Grips(DrawingContext context)
        {
            if (!_x2GripsShown || _plot is null
                || AxesRenderer.X2Grips(_plot, PlotRenderer.BuildTransforms(_plot, (Bounds.Width, Bounds.Height))) is not { } g) return;
            var accent = PlotAccentColor.GetTransparentAccent(255);
            var fill = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.FromRgb(accent.Red, accent.Green, accent.Blue));
            var edge = new Pen(Brushes.White, 1.5);
            foreach (var end in new[] { g.Left, g.Right })
                context.DrawRectangle(fill, edge, new Rect(end.X - 4, end.Y - 8, 8, 16), 3, 3);
            if (g.Move is { } m)
                context.DrawRectangle(fill, edge, new Rect(m.X - 12, m.Y - 5, 24, 10), 5, 5);
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            ClearHoverState();
            _x2Drag = X2Grip.None;
            ShowX2Grips(false);
            base.OnDetachedFromVisualTree(e);
            if (_attachedTo is { } topLevel)
            {
                _attachedTo = null;
                topLevel.SizeChanged -= OnTopLevelSizeChanged;
                topLevel.RemoveHandler(KeyDownEvent, OnTopLevelKey);
                topLevel.RemoveHandler(KeyUpEvent,   OnTopLevelKey);
            }
        }

        private void OnTopLevelSizeChanged(object? sender, SizeChangedEventArgs e) =>
            InvalidateVisual();

        // ============================================================
        //  Arrow-key fine movement of the selected marker(s)
        // ============================================================

        /// <summary>
        /// Steps the selected marker(s) by one x-axis sample. Set by the host container to the same
        /// handler the info box uses, so arrow keys behave identically whether the canvas or an info box
        /// has focus. Returns true when a selected marker was eligible (the arrow key is then consumed).
        /// </summary>
        public Func<int, bool>? StepSelectedMarkersHandler { get; set; }

        /// <summary>
        /// On a Rect, Smith or Polar plot, Up/Right steps the selected marker(s) to the next-higher x-axis
        /// sample and Down/Left to the next-lower — fine movement that snaps to actual data points. For
        /// harmonic / mixIndex spectral axes the step follows frequency (useful for tight two-tone IMD
        /// spacings); on Smith / Polar it walks the locus in frequency order.
        /// </summary>
        protected override void OnKeyDown(KeyEventArgs e)
        {
            // ---- Escape abandons an overlay drag (R-smith5-8) ----
            //
            //  The before-value is restored and NOTHING is pushed, so an abandoned gesture leaves no
            //  trace on the undo stack at all.
            if (e.Key == Key.Escape && _overlayDragHandle is not null)
            {
                _overlayDragHandle = null;
                Overlay?.DragEnd(cancelled: true);
                e.Handled = true;
                InvalidateVisual();
                return;
            }

            // ---- Escape clears the trial selection (brief-yield-9 R-ya9-6) ----
            if (e.Key == Key.Escape && TrialSelection.Shared.All.Count > 0)
            {
                TrialSelection.Shared.Clear();
                e.Handled = true;
                return;
            }

            if (_plot is not null && (_plot.PlotType.IsRect() || _plot.PlotType.IsComplex()) &&
                e.Key is Key.Up or Key.Down or Key.Left or Key.Right)
            {
                int direction = e.Key is Key.Up or Key.Right ? +1 : -1;
                if (StepSelectedMarkersHandler?.Invoke(direction) == true)
                {
                    e.Handled = true;
                    return;
                }
            }
            base.OnKeyDown(e);
        }

        // ============================================================
        //  Context menu
        // ============================================================

        private ContextMenu BuildContextMenu()
        {
            var menu = new ContextMenu();

            var icon = new MaterialIcon { Kind = MaterialIconKind.Settings };
            var item1 = new MenuItem { Header = "Plot Properties…", Icon = icon };
            item1.Click += OnMenuPlotProperties;
            _plotPropertiesMenuItem = item1;
            // Set NOW as well as on every open (RefreshContextMenuState, below), so the item is
            // right from the moment the menu exists.
            ApplyMenuAvailability();

            icon = new MaterialIcon { Kind = MaterialIconKind.Numeric };
            var item2 = new MenuItem { Header = "Axes…", Icon = icon };
            item2.Click += OnMenuActionTwo;
            _axesLimitsMenuItem = item2;

            icon = new MaterialIcon { Kind = MaterialIconKind.Alphabetical };
            var item3 = new MenuItem { Header = "Axes Labels…", Icon = icon };
            item3.Click += OnMenuActionThree;
            _axesLabelsMenuItem = item3;
            ApplyMenuAvailability();

            // THE ADMITTANCE GRID, below Axes Labels… (owner instruction, 2026-09-19). It is a
            // property of the PLOT and not of this window, so it is here rather than in the Smith
            // Chart document's own chrome: every Smith chart in a Data Display gets it, and it
            // persists in the `.cdd` and in a `.csmith` alike. The tick is drawn with the Lock Axes
            // Panning row's own checkbox glyphs — one idea, one appearance.
            _iconAdmittance.Kind = _plot?.ShowSmithAdmittanceGrid ?? false
                ? MaterialIconKind.CheckboxOutline
                : MaterialIconKind.CheckboxBlankOutline;
            var itemAdmittance = new MenuItem { Header = "Show Admittance Grid", Icon = _iconAdmittance };
            itemAdmittance.Click += (_, _) =>
            {
                if (_plot is null) return;
                _plot.ShowSmithAdmittanceGrid ^= true;
                _iconAdmittance.Kind = _plot.ShowSmithAdmittanceGrid
                    ? MaterialIconKind.CheckboxOutline
                    : MaterialIconKind.CheckboxBlankOutline;
                InvalidateVisual();
                // PlotChanged is what a host listens to in order to HARVEST the change into its own
                // document — the Smith Chart's window does exactly that for the chart's pan and zoom.
                PlotChanged?.Invoke(this, EventArgs.Empty);
            };
            _admittanceMenuItem = itemAdmittance;

            // THE CHART SUBMENU: grid and density, rings, rulers and outer |Γ| — the Smith chart's look,
            // Smith only. The same builder fills the Smith Chart tool's Chart button.
            _smithChartMenuItem = new MenuItem { Header = "Chart", Icon = new MaterialIcon { Kind = MaterialIconKind.Grid } };

            icon = new MaterialIcon { Kind = MaterialIconKind.TriangleDown };
            var item4 = new MenuItem { Header = "Add Marker", Icon = icon };
            _addMarkerMenuItem = item4;

            _markerTableMenuItem = new MenuItem { Header = "Show Marker Table", Icon = new MaterialIcon { Kind = MaterialIconKind.Table } };
            _markerTableMenuItem.Click += (_, _) => ContainerProvider?.Invoke()?.ToggleMarkerTable();

            icon = new MaterialIcon { Kind = MaterialIconKind.Target };
            _addAsGoalMenuItem = new MenuItem { Header = "Add as Goal", Icon = icon };

            _addMapMenuItem = new MenuItem { Header = "Add Map", Icon = new MaterialIcon { Kind = MaterialIconKind.Palette }, IsVisible = false };

            icon = new MaterialIcon { Kind = MaterialIconKind.Dice5Outline };
            _trialMenuItem = new MenuItem { Header = "Trial", Icon = icon, IsVisible = false };

            icon = new MaterialIcon { Kind = MaterialIconKind.SelectGroup };
            var itemSelectAll = new MenuItem
            {
                Header    = "Select All Markers",
                Icon      = icon,
                IsEnabled = _plot?.Traces.Any(t => t.Markers.Count > 0) ?? false,
            };
            itemSelectAll.Click += (_, _) => ContainerProvider?.Invoke()?.SelectAllMarkers();
            _selectAllMarkersMenuItem = itemSelectAll;

            _iconAxesLocked.Kind = _plot?.Axes.LockedPanning ?? false
                ? MaterialIconKind.CheckboxOutline
                : MaterialIconKind.CheckboxBlankOutline;
            // Lock Position, above Lock Axes Panning: the plot stays where it is and keeps its size, as a locked
            // display control does. A property of the plot, saved with it, so it is a Plot edit like any other.
            var itemPositionLock = new MenuItem { Header = "Lock Position", Icon = _iconPositionLocked };
            itemPositionLock.Click += (_, _) => TogglePositionLock();
            _positionLockMenuItem = itemPositionLock;

            // Card Background, beside Lock Position and shown where it is: the plot's own Card, as the Plot
            // inspector's Labels section sets it.
            _cardMenuItem = new MenuItem { Header = "Card Background", Icon = _iconCard };
            _cardMenuItem.Click += (_, _) => ToggleCard();

            var item5 = new MenuItem { Header = "Lock Axes Panning", Icon = _iconAxesLocked };
            item5.Click += (_, _) =>
            {
                if (_plot is null) return;
                _plot.Axes.LockedPanning ^= true;
                _iconAxesLocked.Kind = _plot.Axes.LockedPanning
                    ? MaterialIconKind.CheckboxOutline
                    : MaterialIconKind.CheckboxBlankOutline;
            };

            icon = new MaterialIcon { Kind = MaterialIconKind.FitToPageOutline };
            var item6 = new MenuItem { Header = "Autoscale", Icon = icon };
            item6.Click += OnMenuActionAutoscale;
            _autoscaleMenuItem = item6;

            icon = new MaterialIcon { Kind = MaterialIconKind.ContentCopy };
            var item7 = new MenuItem { Header = "Copy", Icon = icon };
            item7.Click += async (_, _) => await OnMenuCopyPlot();

            icon = new MaterialIcon { Kind = MaterialIconKind.FileExportOutline };
            var item8 = new MenuItem { Header = "Export…", Icon = icon };
            item8.Click += OnMenuExport;

            icon = new MaterialIcon { Kind = MaterialIconKind.DeleteOutline };
            var item9 = new MenuItem { Header = "Delete Plot", Icon = icon };
            item9.Click += (_, _) => DeletePlotRequested?.Invoke(this, EventArgs.Empty);
            _deletePlotMenuItem = item9;

            menu.Items.Add(item1);
            menu.Items.Add(item2);
            menu.Items.Add(item3);
            menu.Items.Add(itemAdmittance);
            menu.Items.Add(_smithChartMenuItem);
            menu.Items.Add(new Separator());
            menu.Items.Add(item4);
            menu.Items.Add(_markerTableMenuItem);
            menu.Items.Add(_addAsGoalMenuItem);
            menu.Items.Add(_addMapMenuItem);
            menu.Items.Add(_trialMenuItem);
            menu.Items.Add(itemSelectAll);
            menu.Items.Add(itemPositionLock);
            menu.Items.Add(_cardMenuItem);
            menu.Items.Add(item5);
            menu.Items.Add(item6);
            menu.Items.Add(new Separator());
            menu.Items.Add(item7);
            menu.Items.Add(item8);
            menu.Items.Add(new Separator());
            menu.Items.Add(item9);

            // Everything that depends on the plot's CURRENT state is applied here and again before
            // every open — see RefreshContextMenuState for why an Opening handler cannot do it.
            RefreshContextMenuState();

            return menu;
        }

        /// <summary>
        /// One Chart-submenu choice: through the Plot Inspector where there is one, which makes it the
        /// Data Display's undo step and re-frames a new outer |Γ|; then PlotChanged, which is how a host
        /// with its own document — the Smith Chart tool — harvests it.
        /// </summary>
        private void ApplySmithLook(CircuitRF.Design.Smith.SmithChartLook look)
        {
            if (_plot is null) return;
            if (ContainerProvider?.Invoke()?.Inspector is { } inspector)
                inspector.SmithLook = look;
            else
            {
                bool reframe = _plot.SmithLook.OuterGamma != look.OuterGamma;
                _plot.SmithLook = look;
                if (reframe) _plot.Autoscale(force: true);
            }
            InvalidateVisual();
            PlotChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Re-reads the plot into the cached context menu: the two checkbox glyphs, the Smith-only
        /// rows, and the enablement <see cref="ApplyMenuAvailability"/> owns.
        /// </summary>
        /// <remarks>
        /// <b>This is deliberately NOT a <c>ContextMenu.Opening</c> handler, and it used to be
        /// (owner-reported, 2026-09-20: "Show Admittance Grid" showing on rect, polar, table and 3D
        /// plots).</b> Avalonia raises <c>Opening</c> from ONE place — the static
        /// <c>ControlContextRequested</c> handler, which runs only for a menu the framework opens
        /// because it is a control's <c>ContextMenu</c> PROPERTY. This menu is opened by hand,
        /// <c>_contextMenu.Open(this)</c> from the right-button-up handler, so the public
        /// <c>Open(Control)</c> overload runs straight to the popup and the event never fires at
        /// all. Nothing errors and the menu appears correctly — it just appears carrying whatever
        /// state it was BUILT with, which for a row built before the first right-click means the
        /// default <see cref="Visual.IsVisible"/> of true on every plot type.
        ///
        /// <para>That also explains the 2026-08-28 greying report: applying the availability at
        /// build time did not merely cover a case the Opening hook missed, it replaced a hook that
        /// had never run once.</para>
        ///
        /// <para>Called from build time and from the right-click that opens the menu, beside
        /// <see cref="RefreshAddMarkerSubmenu"/>, which is refreshed the same way for the same
        /// reason.</para>
        /// </remarks>
        private void RefreshContextMenuState()
        {
            _iconPositionLocked.Kind = _plot?.PositionLocked ?? false
                ? MaterialIconKind.CheckboxOutline
                : MaterialIconKind.CheckboxBlankOutline;
            if (_positionLockMenuItem is not null) _positionLockMenuItem.IsVisible = ShowPositionLock;
            _iconCard.Kind = _plot?.Card ?? false
                ? MaterialIconKind.CheckboxOutline
                : MaterialIconKind.CheckboxBlankOutline;
            if (_cardMenuItem is not null) _cardMenuItem.IsVisible = ShowPositionLock && ContainerProvider?.Invoke() is not null;

            if (_markerTableMenuItem is not null)
            {
                _markerTableMenuItem.IsVisible = ContainerProvider?.Invoke() is not null;
                _markerTableMenuItem.Header = _plot?.ShowMarkerTable == true ? "Hide Marker Table" : "Show Marker Table";
            }
            _iconAxesLocked.Kind = _plot?.Axes.LockedPanning ?? false
                ? MaterialIconKind.CheckboxOutline
                : MaterialIconKind.CheckboxBlankOutline;

            // ONLY ON A SMITH CHART. There is no admittance grid to show on a rectangular or polar
            // plot, a table or a 3D pattern, and a row that did nothing would be worse than no row.
            if (_admittanceMenuItem is not null)
            {
                _admittanceMenuItem.IsVisible = _plot?.PlotType == PlotType.Smith;
                _iconAdmittance.Kind = _plot?.ShowSmithAdmittanceGrid ?? false
                    ? MaterialIconKind.CheckboxOutline
                    : MaterialIconKind.CheckboxBlankOutline;
            }
            if (_smithChartMenuItem is not null)
            {
                _smithChartMenuItem.IsVisible = _plot?.PlotType == PlotType.Smith;
                if (_plot is { PlotType: PlotType.Smith } smith)
                    _smithChartMenuItem.ItemsSource = CircuitRF.Ui.Smith.SmithChartLookMenu.Items(smith.SmithLook, ApplySmithLook);
            }

            ApplyMenuAvailability();
        }

        /// <summary>
        /// Keeps the two gated menu items in step when a host moves either flag.
        /// </summary>
        /// <remarks>
        /// The menu is built lazily, on the first right-click, and cached for the control's lifetime
        /// — so a flag set BEFORE it exists is picked up by the build-time call above and one set
        /// after it exists is picked up here. Neither waits for the next open.
        /// </remarks>
        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == CanDeletePlotProperty || change.Property == CanEditPlotPropertiesProperty
                || change.Property == CanEditAxesLabelsProperty)
                ApplyMenuAvailability();
            else if (change.Property == CanAddMarkersProperty)
                RefreshAddMarkerSubmenu();
        }

        /// <summary>
        /// Applies <see cref="CanEditPlotProperties"/> / <see cref="CanDeletePlot"/> to the two menu
        /// items they gate — <b>enablement and the greying that goes with it</b>.
        /// </summary>
        /// <remarks>
        /// <b>Owner-reported, 2026-08-20:</b> <i>"the Plot Properties context menu item (in the plot)
        /// is not greyed out (at least on macOS)."</i> The item was disabled and behaved as disabled
        /// — clicking it did nothing, and <see cref="ShowPlotInspector"/> refuses a second time — but
        /// it did not READ as disabled, which is the same bug from where the user sits: an item that
        /// looks live and ignores the click is worse than one that is plainly unavailable.
        ///
        /// <para>So the dimming is applied here rather than left to the theme's <c>:disabled</c>
        /// selector, which greys the header text and nothing else — the icon beside it keeps its full
        /// colour and, at a glance and on a platform whose disabled foreground is close to its enabled
        /// one, the row still reads as live. <c>Opacity</c> on the item takes the icon with it and is
        /// the same on every platform.</para>
        ///
        /// <para>Called from BOTH build time and every open, so the state is right even if the
        /// <c>Opening</c> event never reaches this menu.</para>
        /// </remarks>
        private void ApplyMenuAvailability()
        {
            Set(_plotPropertiesMenuItem, CanEditPlotProperties);
            Set(_axesLabelsMenuItem, CanEditAxesLabels);
            Set(_deletePlotMenuItem, CanDeletePlot);

            // —— THE THREE A 3D PATTERN HAS NOTHING FOR ——
            //
            //  Owner, 2026-09-11. All three act on the 2D AXES: "Axes Limits" edits the window a
            //  surface has none of (Plot.SetAxesViewport hands it the whole canvas and says why),
            //  "Autoscale" fits that same window, and a marker is a point on a 2D curve. The scene
            //  is framed by the camera instead — the Iso/Broadside/φ buttons and Reset on the Plot
            //  Inspector, and the drag and wheel on the plot itself.
            //
            //  Greyed rather than removed, the rule the Plot Inspector's own pattern row follows:
            //  a menu whose length changes with the plot type is a menu whose items move under the
            //  pointer, and the greyed row says the action exists and does not apply here.
            //  ADD MARKER IS NOT HERE: RefreshAddMarkerSubmenu owns it, because its enablement
            //  also depends on whether the plot carries a trace to put one on, and two writers on
            //  one flag would make the answer depend on which ran last.
            bool onAxes = _plot?.PlotType != PlotType.Surface3D;
            Set(_axesLimitsMenuItem, onAxes);
            Set(_autoscaleMenuItem,  onAxes);

            static void Set(MenuItem? item, bool on)
            {
                if (item is null) return;
                item.IsEnabled = on;
                item.Opacity = on ? 1.0 : 0.4;
            }
        }

        private void OnMenuPlotProperties(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        {
            ShowPlotInspector();
        }

        private void ShowPlotInspector(int scrollToTraceIndex = -1,
                                       InspectorSection section = InspectorSection.Traces)
        {
            if (_plot is null || !CanEditPlotProperties) return;

            _inspectorFlyout?.Hide();

            // Reuse the container's single inspector so flyout edits and the Properties-pane inspector
            // stay in sync (one VM per plot). Fall back to a fresh VM only if no container is wired
            // (e.g. PlotControl used outside PlotContainerView).
            _inspectorVm = ContainerProvider?.Invoke()?.Inspector
                           ?? new PlotInspectorViewModel(_plot, () => { }, _library);
            _inspectorVm.Section = section;

            // Point the shared inspector's close (the flyout's ✕) at this flyout while it is open.
            _inspectorVm.SetCloseAction(() => _inspectorFlyout?.Hide());
            _inspectorVm.PlotNeedsRedraw += OnInspectorPlotNeedsRedraw;

            // Inject owner-window resolver so color pickers use the main window, not PopupRoot.
            _inspectorVm.GetOwnerWindow = () => TopLevel.GetTopLevel(this) as Window;
            _inspectorVm.ColorPickStarted += OnInspectorColorPickStarted;
            _inspectorVm.ColorPickEnded   += OnInspectorColorPickEnded;

            var view = new PlotInspectorView { DataContext = _inspectorVm, IsFlyout = true };
            _inspectorView = view;

            var (flyoutAnchor, hOffset, vOffset) = ComputeInspectorPlacement();

            _inspectorFlyoutAnchor   = flyoutAnchor;
            _suppressInspectorDismiss = false;

            // The top-left corner is placed exactly where ComputeInspectorPlacement chose, and the popup may only SLIDE to
            // stay on screen: a flip mirrors the offset across the whole canvas and lands the panel on its far side.
            _inspectorFlyout = new Flyout
            {
                Content              = view,
                Placement            = PlacementMode.AnchorAndGravity,
                PlacementAnchor      = Avalonia.Controls.Primitives.PopupPositioning.PopupAnchor.TopLeft,
                PlacementGravity     = Avalonia.Controls.Primitives.PopupPositioning.PopupGravity.BottomRight,
                PlacementConstraintAdjustment =
                    Avalonia.Controls.Primitives.PopupPositioning.PopupPositionerConstraintAdjustment.SlideX
                  | Avalonia.Controls.Primitives.PopupPositioning.PopupPositionerConstraintAdjustment.SlideY
                  | Avalonia.Controls.Primitives.PopupPositioning.PopupPositionerConstraintAdjustment.ResizeY,
                HorizontalOffset     = hOffset,
                VerticalOffset       = vOffset,
                ShowMode             = FlyoutShowMode.Standard,
                OverlayInputPassThroughElement = this,
            };

            _inspectorFlyout.Closed += (_, _) =>
            {
                if (_suppressInspectorDismiss && _inspectorFlyoutAnchor is { } anchor)
                {
                    // Dialog stole focus and light-dismissed the flyout; re-show immediately.
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => _inspectorFlyout?.ShowAt(anchor));
                    return;
                }
                if (_inspectorVm is not null)
                {
                    _inspectorVm.ColorPickStarted -= OnInspectorColorPickStarted;
                    _inspectorVm.ColorPickEnded   -= OnInspectorColorPickEnded;
                    _inspectorVm.PlotNeedsRedraw  -= OnInspectorPlotNeedsRedraw;
                    // Restore a no-op so a stale flyout reference is never invoked by the Properties pane.
                    _inspectorVm.SetCloseAction(() => { });
                }
            };

            _inspectorFlyout.ShowAt(flyoutAnchor);

            if (scrollToTraceIndex >= 0)
                view.ScrollToTrace(scrollToTraceIndex);
        }

        private void OnInspectorPlotNeedsRedraw(object? sender, EventArgs e)
        {
            InvalidateVisual();
            PlotChanged?.Invoke(this, EventArgs.Empty);
        }

        private void OnInspectorColorPickStarted(object? sender, EventArgs e)
            => _suppressInspectorDismiss = true;

        private void OnInspectorColorPickEnded(object? sender, EventArgs e)
            => _suppressInspectorDismiss = false;

        // The limits and the labels are sections of the Plot Inspector; the stand-alone flyouts remain for a plot
        // whose inspector cannot be opened (a fixed read-out), where they are the only way in.
        private void OnMenuActionTwo(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        {
            if (CanEditPlotProperties && _plot is { PlotType: PlotType.Rect or PlotType.Smith or PlotType.Polar })
                ShowPlotInspector(section: InspectorSection.Axes);
            else
                ShowAxesLimitsFlyout();
        }

        private void ShowAxesLimitsFlyout()
        {
            if (_plot is null) return;

            _axesLimitsFlyout?.Hide();

            _axesLimitsVm = new AxesLimitsViewModel(_plot, () => _axesLimitsFlyout?.Hide());
            _axesLimitsVm.PlotNeedsRedraw += (_, _) =>
            {
                InvalidateVisual();
                PlotChanged?.Invoke(this, EventArgs.Empty);
            };

            bool picking = false;
            _axesLimitsVm.ColorPicker = async seed =>
            {
                if (TopLevel.GetTopLevel(this) is not Window owner) return null;
                picking = true;
                try     { return await new CircuitRF.Ui.Views.Dialogs.ColorPickerDialog(seed).ShowDialog<CircuitRF.Design.Theming.Rgba?>(owner); }
                finally { picking = false; }
            };

            var view = new AxesLimitsView { DataContext = _axesLimitsVm };

            var (flyoutAnchor, hOffset, vOffset) = ComputeStableAnchor(
                new Point(0, Bounds.Height), PlacementMode.BottomEdgeAlignedLeft);

            _axesLimitsFlyout = new Flyout
            {
                Content          = view,
                Placement        = PlacementMode.BottomEdgeAlignedLeft,
                HorizontalOffset = hOffset,
                VerticalOffset   = vOffset,
                ShowMode         = FlyoutShowMode.Standard,
                OverlayInputPassThroughElement = this,
            };

            // The colour picker takes the focus, which dismisses the flyout: it comes back behind it.
            var flyout = _axesLimitsFlyout;
            flyout.Closed += (_, _) =>
            {
                if (picking) Avalonia.Threading.Dispatcher.UIThread.Post(() => flyout.ShowAt(flyoutAnchor));
            };
            _axesLimitsFlyout.ShowAt(flyoutAnchor);
        }

        private void OnMenuActionThree(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
            => ShowLabelsEditor();

        private void ShowLabelsEditor()
        {
            if (CanEditPlotProperties && _plot is { PlotType: PlotType.Rect or PlotType.Smith or PlotType.Polar })
                ShowPlotInspector(section: InspectorSection.Labels);
            else
                ShowAxesLabelsFlyout();
        }

        private void ShowAxesLabelsFlyout()
        {
            if (_plot is null || !CanEditAxesLabels) return;

            _labelsflyout?.Hide();

            _labelsVm = new AxesLabelsViewModel(_plot, () => _labelsflyout?.Hide());
            _labelsVm.PlotNeedsRedraw += (_, _) =>
            {
                InvalidateVisual();
                PlotChanged?.Invoke(this, EventArgs.Empty);
            };

            var view = new AxesLabelsFlyout { DataContext = _labelsVm };

            var (flyoutAnchor, hOffset, vOffset) = ComputeStableAnchor(
                new Point(0, Bounds.Height), PlacementMode.BottomEdgeAlignedLeft);

            _labelsflyout = new Flyout
            {
                Content          = view,
                Placement        = PlacementMode.BottomEdgeAlignedLeft,
                HorizontalOffset = hOffset,
                VerticalOffset   = vOffset,
                ShowMode         = FlyoutShowMode.Standard,
                OverlayInputPassThroughElement = this,
            };

            _labelsflyout.ShowAt(flyoutAnchor);
        }

        private void OnMenuActionAutoscale(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        {
            if (_plot is null) return;

            // force: an explicit menu command must DO the thing it names. Plot.Autoscale() without
            // it is gated on the per-axis autoscale flags, which the Axes Limits panel clears the
            // moment a user types a limit — so the command silently did nothing for precisely the
            // user who would reach for it. Forcing bypasses the gate WITHOUT rewriting the flags,
            // so their standing preference for later, automatic autoscales is untouched.
            var before = _plot.Axes.Ranges;

            _plot.Autoscale(force: true);

            // And the control has to be told to repaint. Nothing else was doing it: Autoscale
            // mutates the axes model, which raises no notification, so the new window sat unpainted
            // until some later gesture happened to invalidate the visual (owner, 2026-08-21: "The
            // plot doesn't render as autoscaled after I issue the command. I need to start a pan to
            // see it render properly"). Every other window-changing handler here already does both.
            InvalidateVisual();
            PlotChanged?.Invoke(this, EventArgs.Empty);

            // Autoscale moves the same saved state a pan does, so it dirties and undoes the same way.
            ContainerProvider?.Invoke()?.PushAxesWindowChange(before);
        }

        /// <summary>What Copy and Export… do in a window whose plot is a picture and not part of a Data Display, so has nothing to paste
        /// back as one; null for the Data Display's own.</summary>
        public Func<Task>? CopyPictureHandler   { get; set; }
        public Func<Task>? ExportPictureHandler { get; set; }

        private async void OnMenuExport(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        {
            if (_plot is null) return;
            if (ExportPictureHandler is { } export) { await export(); return; }
            bool showFilePrefix = AppSettingsViewModel.Instance.EffectiveShowFilePrefix(
                (_library?.Entries.Where(entry => entry.Snp is not null && !entry.Snp.IsEmpty).Count() ?? 0) > 1);
            await PlotExporter.ExportAsync(this, _plot, _theme, showFilePrefix, ContainerProvider?.Invoke());
        }

        private async Task OnMenuCopyPlot()
        {
            if (_plot is null) return;
            if (CopyPictureHandler is { } copy) { await copy(); return; }
            bool showFilePrefix = AppSettingsViewModel.Instance.EffectiveShowFilePrefix(
                (_library?.Entries.Count(e => e.Snp is not null && !e.Snp.IsEmpty) ?? 0) > 1);
            await PlotExporter.CopyPlotToClipboardAsync(
                this, _plot, _theme, showFilePrefix, ContainerProvider?.Invoke());
        }

        /// <summary>
        /// "Add as Goal" (brief-tuneopt-9 R-to9-4): one row per curve, each handing on the goal
        /// pre-filled from that trace — its analysis, its expression, the visible X range and the
        /// visible marker's value as the limit. A trace with no expression equivalent stays in the
        /// list, greyed, with the reason on its tooltip.
        /// </summary>
        private void RefreshAddAsGoalSubmenu()
        {
            if (_addAsGoalMenuItem is null) return;
            _addAsGoalMenuItem.Items.Clear();
            var traces = _plot?.Traces.Where(t => !t.IsAnnotation).ToList() ?? [];
            var items = _plot is null || _plot.PlotType == PlotType.Surface3D
                ? [] : traces.Select(t => AddAsGoalItem(t, t.HasLabel ? t.Label! : t.Description)).ToList();
            foreach (var item in items) _addAsGoalMenuItem.Items.Add(item);
            // Lit only when some curve can be added: a lit row whose every curve is greyed — the whole menu, where there is
            // no schematic to add a goal to, such as the Model Composer's plots — offers an action that does nothing.
            bool any = items.Any(i => i.IsEnabled);
            _addAsGoalMenuItem.IsEnabled = any;
            _addAsGoalMenuItem.Opacity   = any ? 1.0 : 0.4;
            var reasons = items.Select(i => ToolTip.GetTip(i) as string).Distinct().ToList();
            ToolTip.SetTip(_addAsGoalMenuItem, any ? null : reasons.Count == 1 ? reasons[0] : null);
            ToolTip.SetShowOnDisabled(_addAsGoalMenuItem, true);
        }

        /// <summary>
        /// "Add Map" on a Smith chart: a gain map (<see cref="GammaMap"/>) of one of the four gains of a two-port this
        /// plot draws. One row per gain; with more than one such source, one submenu per source. Shown only where the
        /// plot has a two-port to map and an inspector to add the trace through, which is what makes it one undo step.
        /// </summary>
        private void RefreshAddMapSubmenu()
        {
            if (_addMapMenuItem is null) return;
            _addMapMenuItem.Items.Clear();
            var inspector = ContainerProvider?.Invoke()?.Inspector;
            var sources = new LibraryDataSources(_library);
            var nets = _plot?.PlotType != PlotType.Smith || inspector is null ? []
                : _plot.Traces.Where(t => !t.IsContourTrace && t.SourcePath is not null)
                      .GroupBy(t => t.SourcePath!, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
                      .Select(t => (Trace: t, Net: sources.NetworkFor(t.SourcePath!)))
                      .Where(x => x.Net is { IsEmpty: false, Ports: >= 2 }).ToList();
            _addMapMenuItem.IsVisible = nets.Count > 0;
            foreach (var (t, net) in nets)
            {
                var parent = nets.Count == 1 ? _addMapMenuItem
                    : new MenuItem { Header = sources.DisplayNameFor(t.SourcePath!) ?? System.IO.Path.GetFileName(t.SourcePath) };
                if (parent != _addMapMenuItem) _addMapMenuItem.Items.Add(parent);
                foreach (var m in GammaMap.All)
                {
                    var item = new MenuItem { Header = GammaMap.Label(m) };
                    item.Click += (_, _) => inspector!.AddGammaMap(t.SourcePath!, t.SourceRef, net!, m);
                    parent.Items.Add(item);
                }
            }
        }

        /// <summary>
        /// The single selected trial's actions (brief-yield-9 R-ya9-6) — Send Trial to Tuning, Re-run Trial, Copy
        /// Values, Save as Corner… — shown only while exactly one trial is selected in a source this plot draws.
        /// </summary>
        private void RefreshTrialSubmenu()
        {
            if (_trialMenuItem is null) return;
            _trialMenuItem.Items.Clear();
            var one = _plot is null ? null : TrialActions.SingleSelected(_plot);
            _trialMenuItem.IsVisible = one is not null && _library is not null;
            if (one is not { } sel || _library is not { } lib) return;
            var (source, trial) = sel;
            _trialMenuItem.Header = $"Trial {trial}";

            var send = new MenuItem { Header = "Send Trial to Tuning", IsEnabled = lib.SendTrialToTuning is not null };
            send.Click += (_, _) => TrialActions.SendToTuning(lib, source, trial);
            var rerun = new MenuItem { Header = "Re-run Trial" };
            rerun.Click += async (_, _) =>
            {
                if (await TrialActions.RerunAsync(lib, source, trial) is { } why) lib.TrialMessage?.Invoke(why);
            };
            var copy = new MenuItem { Header = "Copy Values" };
            copy.Click += async (_, _) =>
            {
                if (lib.DataFor(source) is { } ds && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
                    await clipboard.SetTextAsync(TrialActions.ValuesText(ds, trial));
            };
            var corner = new MenuItem { Header = "Save as Corner…", IsEnabled = lib.SaveTrialAsCorner is not null };
            corner.Click += (_, _) =>
            {
                if (lib.DataFor(source) is { } ds) lib.SaveTrialAsCorner?.Invoke(source, trial, ds);
            };
            foreach (var item in new[] { send, rerun, copy, corner }) _trialMenuItem.Items.Add(item);
        }

        /// <summary>Selects the trial(s) under <paramref name="pos"/> in their source; false when the click hit none.</summary>
        private bool TryPickTrial(Point pos)
        {
            if (_plot is null || _plot.PlotType is PlotType.Table or PlotType.Surface3D) return false;
            var tf = PlotRenderer.BuildTransforms(_plot, (Bounds.Width, Bounds.Height));
            if (TrialPick.At(_plot, tf, new SkiaSharp.SKPoint((float)pos.X, (float)pos.Y)) is not { } hit
                || hit.Trace.SourcePath is not { } source) return false;
            TrialSelection.Shared.Select(source, hit.Trials);
            return true;
        }

        /// <summary>The "Add as Goal" row for one trace, enabled, or greyed with its reason.</summary>
        private MenuItem AddAsGoalItem(Trace trace, string header)
        {
            var item = new MenuItem { Header = header };
            string? reason;
            CircuitRF.Core.Design.OptimizationGoal? goal = null;
            if (_plot is null || _library?.AddAsGoal is null)
                reason = "There is no schematic here to add a goal to.";
            else
            {
                var result = TraceGoalReader.Translate(trace, _plot, _library.DataFor(trace.EffectiveSourcePath));
                goal = result.Goal;
                reason = result.Reason;
            }
            if (goal is null)
            {
                item.IsEnabled = false;
                ToolTip.SetTip(item, reason);
                ToolTip.SetShowOnDisabled(item, true);
                return item;
            }
            string? source = trace.EffectiveSourcePath;
            item.Click += (_, _) => _library?.AddAsGoal?.Invoke(goal, source);
            return item;
        }

        private void RefreshAddMarkerSubmenu()
        {
            if (_addMarkerMenuItem is null) return;

            _addMarkerMenuItem.Items.Clear();
            // A marker is a point on a 2D CURVE, and a 3D pattern draws a surface — there is nothing
            // to put one on (owner, 2026-09-11). Greyed rather than removed, the same rule the two
            // axis items beside it follow; see ApplyMenuAvailability.
            //
            // AND AN ANNOTATION TRACE IS NOT A CURVE EITHER (owner-reported, 2026-09-19 — the submenu
            // offered many rows that are not curves). A target ceiling and a frequency marker line
            // are drawn as traces only because the Data Display has no other way to draw them, and
            // on railRF's |Z| plot eleven of the thirteen rows here were those — burying the two
            // that answer anything. Counted as well as listed, so a plot carrying only annotation
            // greys the item out rather than opening an empty submenu.
            bool hasTraces  = CanAddMarkers
                           && _plot?.Traces.Any(t => !t.IsAnnotation) == true
                           && _plot.PlotType != PlotType.Surface3D;
            bool hasMarkers = _plot?.Traces.Any(t => t.Markers.Count > 0) ?? false;
            _addMarkerMenuItem.IsEnabled = hasTraces;
            _addMarkerMenuItem.Opacity   = hasTraces ? 1.0 : 0.4;
            if (_selectAllMarkersMenuItem is not null)
                _selectAllMarkersMenuItem.IsEnabled = hasMarkers;

            if (!hasTraces) return;

            // A FREE-MARKER PLOT GETS NO SUBMENU (owner instruction, 2026-09-19). On the Smith Chart
            // tool a marker is not a reading of one curve — it is a position anywhere on the chart
            // (Plot.FreeMarkers) — so asking which trace to put it on offers a choice that changes
            // nothing about where it lands or what it reads. The trace it is STORED on still has to
            // be one of them, and the first non-annotation trace is as good an answer as the menu's
            // own first row was.
            if (_plot!.FreeMarkers)
            {
                var host = _plot.Traces.First(t => !t.IsAnnotation);
                _addMarkerMenuItem.Click -= OnAddFreeMarkerHere;
                _addMarkerMenuItem.Click += OnAddFreeMarkerHere;
                _freeMarkerHostTrace = host;
                return;
            }

            _freeMarkerHostTrace = null;

            foreach (var t in _plot.Traces)
            {
                if (t.IsAnnotation) continue;

                var sub      = new MenuItem { Header = t.HasLabel ? t.Label! : t.Description };
                var captured = t;
                sub.Click += (_, _) => AddMarkerAtCanvasPoint(captured, _lastRightClickPos);
                _addMarkerMenuItem.Items.Add(sub);
            }
        }

        /// <summary>The trace a free-marker plot's flat <b>Add Marker</b> row stores its marker on —
        /// see <see cref="RefreshAddMarkerSubmenu"/>. Null on every plot that keeps the submenu.</summary>
        private Trace? _freeMarkerHostTrace;

        private void OnAddFreeMarkerHere(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        {
            if (_freeMarkerHostTrace is { } host) AddMarkerAtCanvasPoint(host, _lastRightClickPos);
        }

        /// <summary>The menus' Card Background: through the container, so the inspector's Card box follows.</summary>
        private void ToggleCard()
        {
            if (_plot is null || ContainerProvider?.Invoke() is not { } container) return;
            container.SetCard(!_plot.Card);
            RefreshContextMenuState();
            InvalidateVisual();
        }

        private void TogglePositionLock()
        {
            if (_plot is null) return;
            _plot.PositionLocked ^= true;
            RefreshContextMenuState();
            InvalidateVisual();
            PlotChanged?.Invoke(this, EventArgs.Empty);
        }

        private static MaterialIcon CheckboxIcon(bool on)
            => new() { Kind = on ? MaterialIconKind.CheckboxOutline : MaterialIconKind.CheckboxBlankOutline };

        // ============================================================
        //  Avalonia render override
        // ============================================================

        /// <summary>Draws the plot's card (Plot.Card) itself. A host that draws label strips beside the plot turns this
        /// off and draws a card wide enough for them (the Data Display's PlotContainerView).</summary>
        public bool DrawsCard { get; set; } = true;

        /// <summary>The part of the control that takes the pointer, in its own coordinates, for a control size; null is
        /// all of it. The Data Display sets it to the plot's card, so a press beside a Rect plot's labels reaches the
        /// canvas rather than the plot.</summary>
        public Func<Size, Rect>? HitArea { get; set; }

        /// <summary>Raised after every frame is recorded, so a host drawing around the plot (its card) follows it.</summary>
        public event Action? Rendered;

        public override void Render(DrawingContext context)
        {
            bool showFilePrefix = AppSettingsViewModel.Instance.EffectiveShowFilePrefix(
                (_library?.Entries.Where(e => e.Snp is not null && !e.Snp.IsEmpty).Count() ?? 0) > 1);

            var selectedMarkers = SelectedMarkersProvider?.Invoke()?.ToHashSet();
            SkiaSharp.SKColor selColor = selectedMarkers?.Count > 0
                ? PlotAccentColor.GetTransparentAccent(RenderTheme.SelectionAlpha)
                : default;

            float zoom = (float)(ContainerProvider?.Invoke()?.ZoomLevel ?? 1.0);

            VswrReadout? readout = null;
            if (_vswrReadoutActive && _draggingVswrMarker is { } rMark)
                readout = new VswrReadout(
                    $"VSWR: {rMark.VswrValue:F4}",
                    new SkiaSharp.SKPoint((float)_vswrReadoutPt.X, (float)_vswrReadoutPt.Y));

            // R-dd-1 (post-ship): the Rect Y-axis margin label uses the same alias resolver the
            // trace-card labels and Smith/Polar label strips already do — captured as a plain
            // delegate here (not the library reference itself) so PlotDrawOperation stays a snapshot
            // of what THIS frame needs, matching every other captured field on it.
            Func<Trace, string?>? aliasFor = _library is { } lib ? t => lib.AliasFor(t.EffectiveSourcePath) : null;
            // Snapshot the library-level prefix decision, like every other draw-op field.
            bool alwaysShowSource = AppSettingsViewModel.Instance.EffectiveShowFilePrefix(
                _library?.HasMultipleSources ?? false);

            // A selected docked legend is outlined in the plot as a selected info box is; the colour is resolved here, on
            // the UI thread, for the reason the info box gives.
            SkiaSharp.SKColor legendSel = ContainerProvider?.Invoke()?.IsLegendSelected == true
                ? PlotAccentColor.GetTransparentAccent(RenderTheme.SelectionAlpha)
                : default;

            context.Custom(new PlotDrawOperation(
                new Rect(Bounds.Size),
                // A SNAPSHOT, never the live plot: this method only records the draw operation —
                // the compositor runs it later, by which time a fast drag has already moved the
                // axes out from under it. See Plot.RenderSnapshot.
                _plot?.RenderSnapshot(),
                _theme,
                _renderDetail,
                showFilePrefix,
                selectedMarkers,
                selColor,
                zoom,
                readout,
                aliasFor,
                alwaysShowSource,
                // The overlay is captured like every other field on the draw op — a SNAPSHOT of what
                // this frame needs, taken HERE alongside the trace snapshot above, so the chrome and
                // the curves beneath it come from the same pointer position (IPlotOverlay.CaptureFrame).
                // The theme stays an argument, so it is the draw op's own.
                Overlay?.CaptureFrame(),
                legendSel,
                _trialCache,
                DrawsCard,
                HitArea?.Invoke(Bounds.Size),
                _hoverPreview,
                _hoveredMarker));
            DrawX2Grips(context);
            Rendered?.Invoke();
        }

        // ============================================================
        //  ICustomDrawOperation implementation (private nested class)
        // ============================================================

        private sealed class PlotDrawOperation : ICustomDrawOperation
        {
            private readonly Rect              _bounds;
            private readonly Plot?             _plot;
            private readonly RenderTheme       _theme;
            private readonly PlotDetail        _detail;
            private readonly bool              _showFilePrefix;
            private readonly HashSet<Marker>?  _selectedMarkers;
            private readonly SKColor           _selectionColor;
            private readonly float             _zoomLevel;
            private readonly VswrReadout?      _vswrReadout;
            private readonly Func<Trace, string?>? _aliasFor;
            private readonly bool _alwaysShowSource;
            private readonly Action<SKCanvas, TransformSet, RenderTheme>? _overlay;
            private readonly SKColor _legendSelection;
            private readonly TrialLayerCache? _trialCache;
            private readonly bool _drawCard;
            private readonly Rect? _hitArea;
            private readonly HoverReadout? _hoverPreview;
            private readonly Marker? _hoveredMarker;

            public PlotDrawOperation(
                Rect             bounds,
                Plot?            plot,
                RenderTheme      theme,
                PlotDetail       detail,
                bool             showFilePrefix,
                HashSet<Marker>? selectedMarkers = null,
                SKColor          selectionColor  = default,
                float            zoomLevel       = 1f,
                VswrReadout?     vswrReadout     = null,
                Func<Trace, string?>? aliasFor   = null,
                bool alwaysShowSource = false,
                Action<SKCanvas, TransformSet, RenderTheme>? overlay = null,
                SKColor legendSelection = default,
                TrialLayerCache? trialCache = null,
                bool drawCard = true,
                Rect? hitArea = null,
                HoverReadout? hoverPreview = null,
                Marker? hoveredMarker = null)
            {
                _drawCard        = drawCard;
                _hitArea         = hitArea;
                _hoverPreview    = hoverPreview;
                _hoveredMarker   = hoveredMarker;
                _legendSelection = legendSelection;
                _trialCache      = trialCache;
                _bounds          = bounds;
                _plot            = plot;
                _theme           = theme;
                _detail          = detail;
                _showFilePrefix  = showFilePrefix;
                _selectedMarkers = selectedMarkers;
                _selectionColor  = selectionColor;
                _zoomLevel       = zoomLevel;
                _vswrReadout     = vswrReadout;
                _aliasFor        = aliasFor;
                _alwaysShowSource = alwaysShowSource;
                _overlay         = overlay;
            }

            public bool Equals(ICustomDrawOperation? other) => false;

            public Rect Bounds => _bounds;

            public bool HitTest(Point p) => (_hitArea ?? _bounds).Contains(p);

            public void Render(ImmediateDrawingContext context)
            {
                var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
                if (leaseFeature is null) return;

                using var lease = leaseFeature.Lease();
                var canvas     = lease.SkCanvas;
                var canvasSize = (W: _bounds.Width, H: _bounds.Height);

                if (_plot is null)
                {
                    canvas.Clear(SKColors.Transparent);
                    return;
                }

                // §7 (corrected): clip to THIS control's region so antialiased text at the
                // edge can't bleed into the parent DataDisplay canvas during a move.
                // The leased canvas is shared across all plots and is pre-translated so the
                // control's content is positioned by the current matrix; clip in that same
                // local space via LocalClipBounds (NOT a hand-built SKRect(0,0,W,H), which
                // is the surface origin, and NOT canvas.Clear, which wipes the whole shared
                // surface and erases other plots).
                canvas.Save();
                canvas.ClipRect(canvas.LocalClipBounds);
                PlotRenderer.Draw(canvas, canvasSize, _plot, _detail, _theme, _showFilePrefix,
                    selectedMarkers: _selectedMarkers, selectionColor: _selectionColor,
                    zoomLevel: _zoomLevel, vswrReadout: _vswrReadout, aliasFor: _aliasFor,
                    alwaysShowSource: _alwaysShowSource,
                    // R-smith5-6: the canvas and the transform are ARGUMENTS of this frame, never
                    // remembered — ContourRenderer once drew every contour on every Smith plot to
                    // the first target it had been handed.
                    overlay: _overlay is { } ov ? (c, tf) => ov(c, tf, _theme) : null,
                    trialCache: _trialCache,
                    drawCard: _drawCard,
                    hoverReadout: _hoverPreview,
                    hoveredMarker: _hoveredMarker);
                if (_legendSelection != default
                    && LegendRenderer.DockedBounds(canvasSize, _plot, PlotRenderer.BuildTransforms(_plot, canvasSize),
                                                   _aliasFor, _alwaysShowSource) is { } legendRect)
                    LegendRenderer.DrawSelection(canvas, legendRect, _legendSelection);
                canvas.Restore();
            }

            public void Dispose() { }
        }

        // The two labelling inputs a frame is drawn with, so a HIT TEST asks the renderer the same
        // question the last frame answered. Built the same way Render() builds them (see the note
        // there on why the alias resolver is captured as a plain delegate); they reach the hit test
        // because the caption block's HEIGHT depends on them, and the scene is what is left over.
        /// <summary>The pointer in window coordinates — the frame a box's drag is measured in (see CanvasBoxViewModel).</summary>
        private Point WindowPoint(PointerEventArgs e)
            => TopLevel.GetTopLevel(this) is { } root ? e.GetPosition(root) : e.GetPosition(this);

        private Func<Trace, string?>? AliasForTrace()
            => _library is { } lib ? t => lib.AliasFor(t.EffectiveSourcePath) : null;

        private bool AlwaysShowSourceForRender()
            => AppSettingsViewModel.Instance.EffectiveShowFilePrefix(_library?.HasMultipleSources ?? false);

        // ============================================================
        //  Pointer — press
        // ============================================================

        private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (_plot is null) return;
            _hoverPointerPressed = true;
            ClearHoverState();
            Focus();

            var props = e.GetCurrentPoint(this).Properties;
            _dragStartScreen = e.GetPosition(this);

            if (props.IsLeftButtonPressed && ContainerProvider?.Invoke() is { MarkerToolArmed: true } container)
            {
                if (TryAddArmedContourMarker(_dragStartScreen, container.MarkerToolFunction)
                    || TryAddMarkerNearPoint(_dragStartScreen, container.MarkerToolFunction)) container.DisarmMarkerTool();
                e.Handled = true;
                return;
            }

            // ---- ANT-10: rotate the 3D pattern surface ----
            //
            //  ONLY over the pattern itself. Owner report, 2026-09-11: a Surface3D plot could not
            //  be picked up and moved at all, because every left press here started a rotate and
            //  marked itself handled, and a handled press never reaches the PlotContainerView that
            //  moves the plot. A press on the title, on the identity line under the scene, or on
            //  the colour bar now FALLS THROUGH unhandled and drags the plot; so does a press
            //  anywhere on a plot that resolved no surface. SurfaceRenderer owns the test, against
            //  the arithmetic it laid the frame out with.
            if (_plot.PlotType == PlotType.Surface3D)
            {
                if (props.IsLeftButtonPressed
                    && SurfaceRenderer.HitsPattern((Bounds.Width, Bounds.Height), _plot,
                                                   _dragStartScreen.X, _dragStartScreen.Y,
                                                   AliasForTrace(), AlwaysShowSourceForRender()))
                {
                    // Select FIRST, on the container's own commands, because this press will not
                    // reach PlotContainerView — see the note beside _surfaceRotating.
                    if (ContainerProvider?.Invoke() is { } surfaceContainer)
                    {
                        if (e.KeyModifiers.HasFlag(KeyModifiers.Control)
                            || e.KeyModifiers.HasFlag(KeyModifiers.Meta))
                            surfaceContainer.RequestToggleSelect();
                        else
                            surfaceContainer.RequestSelectOnly();
                    }
                    _surfaceRotating    = true;
                    _surfaceRotateStart = _dragStartScreen;
                    _surfaceRotateFrom  = _plot.SurfaceCamera;
                    _surfaceUndoCamera  = _plot.SurfaceCamera;
                    // The frame budget of §6: the full grid is 63,000 triangles at 1° x 1° and
                    // 18 fps, the decimated one is 4,050 and well past 200. Restored on release.
                    _renderDetail       = PlotDetail.Quick;
                    e.Pointer.Capture(this);
                    e.Handled = true;
                }
                else if (props.IsRightButtonPressed)
                {
                    // —— THE CONTEXT MENU, which a 3D plot never had ——
                    //
                    //  Reported 2026-09-11: a right-click on a 3D plot produced no context menu, so
                    //  there was no way to reach the axis labels, the limits or anything else on it.
                    //  The branch returned for EVERY button since ANT-10 added it, so the generic
                    //  right-press below — the
                    //  one that arms the menu OnPointerReleased opens — was never reached. Arming
                    //  it here rather than falling through, because everything between here and
                    //  there is about a 2D plot's own furniture (a marker hit test, a pan) and a
                    //  surface has none of it; the release path needs only this flag.
                    _rightButtonDown    = true;
                    _rightDragOccurred  = false;
                    _lastRightClickPos  = _dragStartScreen;
                    _rightClickedMarker = null;
                    _rightClickedTrace  = null;
                }
                return;
            }

            // ---- Table view interaction ----
            if (_plot.PlotType == PlotType.Table)
            {
                var pos  = e.GetPosition(this);
                float tableZoom = (float)(ContainerProvider?.Invoke()?.ZoomLevel ?? 1.0);
                var hitResult = TableRenderer.HitTest((float)pos.X, (float)pos.Y, _plot, (Bounds.Width, Bounds.Height), tableZoom);

                if (props.IsLeftButtonPressed)
                {
                    if (hitResult.Kind == TableHitKind.ResizeHandle)
                    {
                        _tableColResizeDragging = true;
                        _tableResizeColIndex    = hitResult.ResizeColIndex;
                        _tableResizeStartPt     = pos;
                        var resCols   = TableRenderer.BuildColumns(_plot);
                        var resizeCol = hitResult.ResizeColIndex < resCols.Count
                            ? resCols[hitResult.ResizeColIndex] : null;
                        if (resizeCol?.Kind == TableColKind.TraceValue)
                        {
                            var rt  = _plot.Traces[resizeCol.FirstTraceIndex];
                            int fci = resizeCol.FamilyCurveIndex;
                            _tableResizeStartWidth = fci >= 0 && rt.FamilyColumnWidths.TryGetValue(fci, out var fcw) ? fcw : rt.ColumnWidth;
                        }
                        else if (resizeCol?.Kind == TableColKind.XAxis)
                        {
                            var anchor = _plot.Traces[resizeCol.FirstTraceIndex];
                            _tableResizeStartWidth = anchor.XColumnWidth > 0
                                ? anchor.XColumnWidth : _plot.ColumnWidth;
                        }
                        else
                            _tableResizeStartWidth = _plot.ColumnWidth;
                        e.Pointer.Capture(this);
                        e.Handled = true;
                        return;
                    }

                    if (hitResult.Kind == TableHitKind.MarkerGlyph && hitResult.HitMarker is not null && hitResult.HitTrace is not null)
                    {
                        _tableDraggingMarker   = hitResult.HitMarker;
                        _tableDraggingTrace    = hitResult.HitTrace;
                        _tableDraggingColIndex = hitResult.ColIndex;

                        var infoVm = FindMarkerInfoBoxVmProvider?.Invoke(hitResult.HitMarker);
                        if (infoVm is not null)
                        {
                            bool isCtrlOrMeta = e.KeyModifiers.HasFlag(KeyModifiers.Control) ||
                                                e.KeyModifiers.HasFlag(KeyModifiers.Meta);
                            if (isCtrlOrMeta) infoVm.ToggleSelect();
                            else              infoVm.SelectOnly();
                        }

                        e.Pointer.Capture(this);
                        e.Handled = true;
                        return;
                    }
                }
                else if (props.IsRightButtonPressed)
                {
                    _rightButtonDown       = true;
                    _rightDragOccurred     = false;
                    _lastRightClickPos     = pos;
                    _rightClickedDataTrace = null;
                    _rightClickedDataFreq  = double.NaN;

                    if (hitResult.Kind == TableHitKind.TraceHeader)
                    {
                        _rightClickedTrace = hitResult.HitTrace;
                    }
                    else if (hitResult.RowIndex >= 0)
                    {
                        _rightClickedDataTrace = hitResult.HitTrace;
                        var rcCols = TableRenderer.BuildColumns(_plot);
                        if (hitResult.ColIndex >= 0 && hitResult.ColIndex < rcCols.Count)
                        {
                            var rcCol = rcCols[hitResult.ColIndex];
                            if (hitResult.RowIndex >= 0 && hitResult.RowIndex < rcCol.XValues.Length)
                                _rightClickedDataFreq = rcCol.XValues[hitResult.RowIndex];
                        }
                    }
                }
                return;
            }

            if (props.IsLeftButtonPressed)
            {
                // ---- The overlay, FIRST (R-smith5-6) ----
                //
                //  Before the VSWR locus and before the marker glyph, because a gripper UNDER a
                //  marker is otherwise unreachable and the marker is the thing the user can move out
                //  of the way. A null answer falls straight through and everything below runs exactly
                //  as it did before this seam existed.
                if (Overlay is { } overlay
                    && OverlayHitTest(_dragStartScreen,
                                      e.KeyModifiers.HasFlag(KeyModifiers.Shift)) is { } handle)
                {
                    _overlayDragHandle = handle;
                    overlay.DragBegin(handle);
                    overlay.DragTo(OverlayWorldAt(_dragStartScreen),
                                   e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                    _renderDetail = PlotDetail.Full;
                    e.Pointer.Capture(this);
                    e.Handled = true;
                    InvalidateVisual();
                    return;
                }

                // VSWR locus grab — checked BEFORE the glyph so a tight locus (e.g. VSWR 1.05) sitting
                // inside the marker's hit radius is still draggable; the marker would otherwise always win.
                var vswrHit = HitTestVswrLocus(e.GetPosition(this));
                if (vswrHit.HasValue)
                {
                    _draggingVswrMarker = vswrHit.Value.Marker;
                    _draggingVswrTrace  = vswrHit.Value.Trace;
                    _renderDetail = PlotDetail.Full;
                    // Show the transient VSWR readout on a plain click too (not only while dragging),
                    // so the user can click the locus to read its value without moving it.
                    _vswrReadoutPt     = e.GetPosition(this);
                    _vswrReadoutActive = true;
                    e.Pointer.Capture(this);
                    e.Handled = true;
                    InvalidateVisual();
                    return;
                }

                var hit = HitTestMarker(e.GetPosition(this));
                if (hit.HasValue)
                {
                    (_draggingMarker, _draggingTrace) = hit.Value;
                    _markerBeforeDrag = new Marker(hit.Value.Marker);

                    var infoVm = FindMarkerInfoBoxVmProvider?.Invoke(hit.Value.Marker);
                    if (infoVm is not null)
                    {
                        bool isCtrlOrMeta = e.KeyModifiers.HasFlag(KeyModifiers.Control) ||
                                            e.KeyModifiers.HasFlag(KeyModifiers.Meta);
                        if (isCtrlOrMeta) infoVm.ToggleSelect();
                        else              infoVm.SelectOnly();
                    }

                    _renderDetail = PlotDetail.Full;
                    e.Pointer.Capture(this);
                    e.Handled = true;
                    return;
                }

                // THE DOCKED LEGEND, under the markers and over the curves, so tested after the markers. Handled, so the
                // container neither moves nor selects the plot: the press is the legend's.
                if (ContainerProvider?.Invoke() is { } legendHost
                    && LegendRenderer.DockedBounds((Bounds.Width, Bounds.Height), _plot,
                           PlotRenderer.BuildTransforms(_plot, (Bounds.Width, Bounds.Height)),
                           AliasForTrace(), AlwaysShowSourceForRender()) is { } legendRect
                    && legendRect.Contains((float)_dragStartScreen.X, (float)_dragStartScreen.Y))
                {
                    legendHost.SelectDockedLegend();
                    _legendPressed       = true;
                    _legendLifted        = false;
                    _legendPressRect     = legendRect;
                    _legendPressWindowPt = WindowPoint(e);
                    e.Pointer.Capture(this);
                    e.Handled = true;
                    return;
                }

                // A click on a family member, a scatter point or a histogram bar selects its trial(s) in that
                // source, in every display (brief-yield-9 R-ya9-6). NOT handled: the plot is still selected and
                // dragged exactly as before — a trial pick rides along with the click rather than replacing it.
                TryPickTrial(e.GetPosition(this));

                // A left-drag inside the plot is EITHER an axis pan OR the container's
                // move/select gesture — one gesture, and Axes.LockedPanning decides which owns it.
                // Locked (every new plot): fall through unhandled so PlotContainerView's own
                // handler moves and selects the plot, exactly as before. Unlocked: take the drag
                // and mark it handled, which is what stops the container from ALSO moving the plot
                // out from under the pan (owner, 2026-08-21 — the drag-move is why panning could
                // not be used at all) and, deliberately, what turns selection off for this plot
                // while it is unlocked.
                // Ctrl/Cmd-drag pans a Data Display plot's axes even while panning is locked: a plain drag still moves the
                // plot, Alt-drag copies it. A Ctrl/Cmd-click still toggles the plot in the selection — the pan's release
                // reproduces click-selection. Only on a Data Display (a container): the designers' plots lock panning on
                // purpose.
                bool ctrlPan = (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta))
                               && ContainerProvider?.Invoke() is not null;
                if (ctrlPan && X2GripAt(_dragStartScreen) is var grip and not X2Grip.None)
                {
                    _x2Drag      = grip;
                    _x2DragStart = _plot.Axes.X2Part;
                    ShowX2Grips(true);
                    e.Pointer.Capture(this);
                    e.Handled    = true;
                    return;
                }
                if (EnablePanning && (!_plot.Axes.LockedPanning || ctrlPan))
                {
                    _isDragging                      = true;
                    _panEvenIfLocked                 = ctrlPan;
                    _panUndo                         = _plot.Axes.Ranges;
                    _panExtraAxis                    = AxesRenderer.HitTestExtraAxis(
                        _plot, PlotRenderer.BuildTransforms(_plot, (Bounds.Width, Bounds.Height)),
                        (float)_dragStartScreen.X, (float)_dragStartScreen.Y);
                    _plot.Axes.SnapshotForPan();
                    _renderDetail                    = PlotDetail.Full;
                    e.Pointer.Capture(this);
                    e.Handled                        = true;
                }
            }
            else if (props.IsRightButtonPressed)
            {
                _rightButtonDown   = true;
                _rightDragOccurred = false;
                _lastRightClickPos = _dragStartScreen;

                _rightClickedLegendTrace = null;
                var markerHit = HitTestMarker(_dragStartScreen);
                if (markerHit.HasValue)
                {
                    (_rightClickedMarker, _rightClickedTrace) = markerHit.Value;
                    return;
                }

                _rightClickedMarker = null;
                _rightClickedTrace  = null;

                // A legend entry is under the markers and over the curves, so it is tested after the markers.
                _rightClickedLegendTrace = LegendRenderer.HitEntry(
                    (Bounds.Width, Bounds.Height), _plot,
                    PlotRenderer.BuildTransforms(_plot, (Bounds.Width, Bounds.Height)),
                    _dragStartScreen.X, _dragStartScreen.Y, AliasForTrace(), AlwaysShowSourceForRender());
                if (_rightClickedLegendTrace is not null) return;

                if (_plot.Axes.ShowSecondary)
                {
                    _isDraggingSecondary            = true;
                    _panUndo                        = _plot.Axes.Ranges;
                    _plot.Axes.WindowSecondaryState = _plot.Axes.WindowSecondary;
                    _renderDetail                   = PlotDetail.Full;
                    e.Pointer.Capture(this);
                }
            }
        }

        // ============================================================
        //  Pointer — move (pan)
        // ============================================================

        private void OnPointerMoved(object? sender, PointerEventArgs e)
        {
            if (_plot is null) return;

            var current = e.GetPosition(this);
            // A move with no button held means the press is over, whoever took its release: a click that selects the plot
            // is captured by its container, so the release never reaches this control, and the hover stayed off until the
            // display was reopened.
            var buttons = e.GetCurrentPoint(this).Properties;
            if (_hoverPointerPressed && !buttons.IsLeftButtonPressed && !buttons.IsRightButtonPressed
                && !buttons.IsMiddleButtonPressed)
                _hoverPointerPressed = false;
            ScheduleHoverPreview(current);

            // ---- X2's width and offset, dragged by the grips on its line ----
            if (_x2Drag != X2Grip.None)
            {
                float across = PlotRenderer.ViewportClipRect(
                    PlotRenderer.BuildTransforms(_plot, (Bounds.Width, Bounds.Height)).Viewport, (Bounds.Width, Bounds.Height)).Width;
                if (across > 0) _plot.Axes.DragX2(_x2Drag, _x2DragStart, (current.X - _dragStartScreen.X) / across);
                InvalidateVisual();
                ContainerProvider?.Invoke()?.RefreshMarkerReadouts();
                ContainerProvider?.Invoke()?.Inspector.RefreshLimitTexts();
                e.Handled = true;
                return;
            }
            ShowX2Grips(e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta));
            if (_x2GripsShown)
            {
                var over = X2GripAt(current);
                _x2GripCursor = over != X2Grip.None;
                Cursor = !_x2GripCursor ? null : over == X2Grip.Move ? X2MoveCursor : X2EndCursor;
            }

            // ---- A docked legend dragged out of the plot ----
            if (_legendPressed && ContainerProvider?.Invoke() is { } legendHost)
            {
                if (!_legendLifted)
                {
                    double ddx = current.X - _dragStartScreen.X, ddy = current.Y - _dragStartScreen.Y;
                    if (Math.Sqrt(ddx * ddx + ddy * ddy) < ClickSelectThreshold) { e.Handled = true; return; }
                    var (lx, ly) = legendHost.CanvasToLogical(_legendPressRect.Left, _legendPressRect.Top);
                    legendHost.LiftLegend(lx, ly, _legendPressWindowPt);
                    _legendLifted = true;
                }
                legendHost.UpdateBoxDrag(WindowPoint(e), e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                e.Handled = true;
                return;
            }

            // ---- The overlay's own drag (R-smith5-6) ----
            //
            //  It owns the pointer for the whole gesture: the value pins at a boundary but the
            //  HANDLE keeps tracking the cursor, which is R-smith3-4's rule and the difference
            //  between a pinned drag and one that reads as broken.
            if (_overlayDragHandle is not null && Overlay is { } dragOverlay)
            {
                // THE MODIFIER RIDES THE MOVE IT APPLIES TO and is not remembered between them —
                // see IPlotOverlay.DragTo(Complex, bool) for why that is the point rather than a
                // shortcut.
                dragOverlay.DragTo(OverlayWorldAt(current), e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                e.Handled = true;
                InvalidateVisual();
                return;
            }

            // ---- Hover, so a gripper brightens under the cursor (§5.4) ----
            //
            //  Only while nothing else is in flight, and only when the answer CHANGED — this runs on
            //  every pointer move over the plot, and an unconditional redraw here would repaint the
            //  whole scene for a mouse crossing it.
            if (Overlay is { } hoverOverlay && !_isDragging && !_isDraggingSecondary
                && _draggingMarker is null && _draggingVswrMarker is null)
            {
                var hovered = OverlayHitTest(current, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                if (!ReferenceEquals(hovered, _overlayHoverHandle))
                {
                    _overlayHoverHandle = hovered;
                    if (hoverOverlay.Hover(hovered)) InvalidateVisual();
                }
            }

            // ---- ANT-10: the rotate drag ----
            if (_surfaceRotating && _plot.PlotType == PlotType.Surface3D)
            {
                // A full sweep of the plot's shorter side is half a turn, which is the rate that
                // makes a drag feel like turning the OBJECT rather than flying a camera. Azimuth is
                // NEGATED for the same reason: dragging right must turn the near face toward the
                // right, which is the opposite of moving the eye that way.
                double span = Math.Max(1.0, Math.Min(Bounds.Width, Bounds.Height));
                double dAz  = -(current.X - _surfaceRotateStart.X) / span * 180.0;
                double dEl  =  (current.Y - _surfaceRotateStart.Y) / span * 180.0;

                _plot.SurfaceCamera = _surfaceRotateFrom.RotatedBy(dAz, dEl);
                e.Handled = true;
                InvalidateVisual();
                return;
            }

            // ---- Table column resize drag ----
            if (_tableColResizeDragging)
            {
                float resizeZoom = (float)(ContainerProvider?.Invoke()?.ZoomLevel ?? 1.0);
                double dx        = (current.X - _tableResizeStartPt.X) / resizeZoom;
                double newWidth  = Math.Max(TableRenderer.MinColumnWidth, _tableResizeStartWidth + dx);
                var drCols = TableRenderer.BuildColumns(_plot);
                if (_tableResizeColIndex < drCols.Count)
                {
                    var drCol = drCols[_tableResizeColIndex];
                    if (drCol.Kind == TableColKind.TraceValue)
                    {
                        var dt  = _plot.Traces[drCol.FirstTraceIndex];
                        int fci = drCol.FamilyCurveIndex;
                        if (fci >= 0)
                            dt.FamilyColumnWidths[fci] = newWidth;
                        else
                            dt.ColumnWidth = newWidth;
                    }
                    else  // XAxis: write to per-anchor XColumnWidth
                        _plot.Traces[drCol.FirstTraceIndex].XColumnWidth = newWidth;
                }
                else
                    _plot.ColumnWidth = newWidth;
                InvalidateVisual();
                return;
            }

            // ---- Table marker glyph drag ----
            if (_tableDraggingMarker is not null && _tableDraggingTrace is not null)
            {
                float tableZoom2 = (float)(ContainerProvider?.Invoke()?.ZoomLevel ?? 1.0);
                var hitResult = TableRenderer.HitTest((float)current.X, (float)current.Y, _plot, (Bounds.Width, Bounds.Height), tableZoom2);
                if (hitResult.Kind == TableHitKind.DataCell || hitResult.Kind == TableHitKind.MarkerGlyph)
                {
                    bool traceChanged = false;
                    if (hitResult.ColIndex > 0 && hitResult.HitTrace is not null &&
                        hitResult.HitTrace != _tableDraggingTrace)
                    {
                        _tableDraggingTrace!.Markers.Remove(_tableDraggingMarker);
                        hitResult.HitTrace.Markers.Add(_tableDraggingMarker);
                        _tableDraggingTrace    = hitResult.HitTrace;
                        _tableDraggingColIndex = hitResult.ColIndex;
                        traceChanged           = true;
                    }

                    int mti = _plot.Traces.IndexOf(_tableDraggingTrace);
                    if (mti >= 0)
                    {
                        var mCols   = TableRenderer.BuildColumns(_plot);
                        var mValCol = mCols.FirstOrDefault(c => c.Kind == TableColKind.TraceValue && c.FirstTraceIndex == mti);
                        if (mValCol != null && hitResult.RowIndex >= 0 && hitResult.RowIndex < mValCol.XValues.Length)
                        {
                            double x = mValCol.XValues[hitResult.RowIndex];
                            if (_tableDraggingMarker.Freq != x) _tableDraggingMarker.StopFollowing();
                            _tableDraggingMarker.Freq = x;
                        }
                    }

                    if (traceChanged)
                        PlotChanged?.Invoke(this, EventArgs.Empty);
                    else
                        MarkerMoved?.Invoke(this, EventArgs.Empty);

                    InvalidateVisual();
                }
                return;
            }

            // ---- Table cursor: resize-handle hover feedback ----
            if (_plot.PlotType == PlotType.Table && !_toolArmed)
            {
                float tableZoom3 = (float)(ContainerProvider?.Invoke()?.ZoomLevel ?? 1.0);
                var hover = TableRenderer.HitTest((float)current.X, (float)current.Y,
                    _plot, (Bounds.Width, Bounds.Height), tableZoom3);
                Cursor = hover.Kind == TableHitKind.ResizeHandle
                    ? new Cursor(StandardCursorType.SizeWestEast)
                    : null;
            }

            var tf = PlotRenderer.BuildTransforms(_plot, (Bounds.Width, Bounds.Height));

            // ---- VSWR locus drag ----
            if (_draggingVswrMarker is not null && _draggingVswrTrace is not null)
            {
                var (plane, z0Ref) = ResolveVswrPlaneAndZ0(_draggingVswrTrace);
                var dl = _draggingVswrTrace.GetMarkerDataLocation(_draggingVswrMarker);

                var (pwx, pwy) = tf.FromCanvas((float)current.X, (float)current.Y, _draggingVswrTrace.Slot);

                double vswr;
                if (plane == RfCore.Loadpull.SurfacePlane.Gamma)
                {
                    vswr = RfCore.RfHelpers.VswrFromGamma(
                        new System.Numerics.Complex(dl.X, dl.Y),
                        new System.Numerics.Complex(pwx, pwy));
                }
                else
                {
                    var z0 = z0Ref == System.Numerics.Complex.Zero
                        ? new System.Numerics.Complex(50.0, 0.0) : z0Ref;
                    vswr = RfCore.RfHelpers.VswrFromZ(
                        new System.Numerics.Complex(dl.X, dl.Y) / z0,
                        new System.Numerics.Complex(pwx, pwy) / z0);
                }

                if (double.IsFinite(vswr))
                    _draggingVswrMarker.VswrValue = vswr;

                _vswrReadoutPt     = current;
                _vswrReadoutActive = true;
                InvalidateVisual();
                MarkerMoved?.Invoke(this, EventArgs.Empty);
                return;
            }

            // ---- Marker symbol drag ----
            if (_draggingMarker is not null && _draggingTrace is not null)
            {
                // A marker at another's frequency lets go when it is dragged, so a click that slips a pixel is not a drag.
                if (_draggingMarker.FollowedName is not null
                    && Math.Abs(current.X - _dragStartScreen.X) <= 4 && Math.Abs(current.Y - _dragStartScreen.Y) <= 4) return;
                _draggingMarker.StopFollowing();
                if (_draggingMarker.Function is MarkerFunction.Minimum or MarkerFunction.Maximum)
                {
                    var resolved = _plot.ResolveMarker(_draggingTrace, _draggingMarker);
                    if (resolved.Unavailable) return;
                    _draggingMarker.Freq = resolved.Freq;
                    _draggingMarker.PositionStatic = resolved.PositionStatic;
                    _draggingMarker.Function = MarkerFunction.Normal;
                }
                MoveMarkerToCanvasPoint(_draggingTrace, _draggingMarker, current, tf,
                                        _plot, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                InvalidateVisual();
                MarkerMoved?.Invoke(this, EventArgs.Empty);
                return;
            }

            if (!_isDragging && !_isDraggingSecondary) return;

            double dxPx = current.X - _dragStartScreen.X;
            double dyPx = current.Y - _dragStartScreen.Y;

            if (_isDragging)
            {
                // Over an extra axis's numbers the drag moves that axis alone.
                if (_panExtraAxis is null)
                // Each axis converts the pointer delta with its OWN scale — see
                // Axes.TranslateFromPointer for why sharing the primary's was the bug.
                _plot.Axes.TranslateFromPointer(
                    dxPx, dyPx,
                    tf.Primary.XScale,   tf.Primary.YScale,
                    tf.Secondary.XScale, tf.Secondary.YScale,
                    _panEvenIfLocked);
                _plot.Axes.TranslateExtrasFromPointer(dxPx, dyPx, tf, _panEvenIfLocked, _panExtraAxis);
            }
            else
            {
                _rightDragOccurred = true;
                _plot.Axes.TranslateSecondaryFromPointer(dyPx, tf.Secondary.YScale);
            }

            InvalidateVisual();
            ContainerProvider?.Invoke()?.RefreshMarkerReadouts();
        }

        // ============================================================
        //  Pointer — release
        // ============================================================

        private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            _hoverPointerPressed = false;
            if (_x2Drag != X2Grip.None)
            {
                _x2Drag = X2Grip.None;
                e.Pointer.Capture(null);
                ShowX2Grips(e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta));
                PlotChanged?.Invoke(this, EventArgs.Empty);
                e.Handled = true;
                return;
            }
            // ---- The docked legend's press ends: a click left it selected, a drag dropped it on the canvas ----
            if (_legendPressed)
            {
                if (_legendLifted) ContainerProvider?.Invoke()?.EndBoxDrag();
                _legendPressed = _legendLifted = false;
                e.Pointer.Capture(null);
                e.Handled = true;
                return;
            }

            // ---- The overlay's drag ends (R-smith5-8) ----
            //
            //  ON RELEASE is where the undo entry is pushed, by the overlay, carrying the value it
            //  captured on press. This method only says the gesture finished.
            if (_overlayDragHandle is not null)
            {
                _overlayDragHandle = null;
                Overlay?.DragEnd(cancelled: false);
                e.Pointer.Capture(null);
                e.Handled = true;
                InvalidateVisual();
                return;
            }

            // ---- ANT-10: the rotate drag ends, and the FULL grid comes back ----
            if (_surfaceRotating)
            {
                _surfaceRotating = false;
                _renderDetail    = PlotDetail.Full;
                e.Pointer.Capture(null);
                NotifySurfaceCamera();
                InvalidateVisual();
                if (!_surfaceUndoCamera.Equals(_plot?.SurfaceCamera)) PlotChanged?.Invoke(this, EventArgs.Empty);
                return;
            }

            // ---- Table column resize end ----
            if (_tableColResizeDragging)
            {
                _tableColResizeDragging = false;
                e.Pointer.Capture(null);
                InvalidateVisual();
                PlotChanged?.Invoke(this, EventArgs.Empty);
                return;
            }

            // ---- Table marker drag end ----
            if (_tableDraggingMarker is not null)
            {
                _tableDraggingMarker   = null;
                _tableDraggingTrace    = null;
                _tableDraggingColIndex = -1;
                e.Pointer.Capture(null);
                InvalidateVisual();
                PlotChanged?.Invoke(this, EventArgs.Empty);
                return;
            }

            // ---- Table right-click ----
            if (_plot?.PlotType == PlotType.Table && _rightButtonDown && !_rightDragOccurred)
            {
                if (_rightClickedTrace is not null)
                    ShowTraceHeaderContextMenu(_rightClickedTrace);
                else
                {
                    _tableContextMenu ??= new ContextMenu();
                    PopulateTableContextMenu(_tableContextMenu);
                    _tableContextMenu.Close(); // a second right-click while up replaces, not re-opens
                    _tableContextMenu.Open(this);
                }
                _rightButtonDown    = false;
                _rightDragOccurred  = false;
                _rightClickedTrace  = null;
                _rightClickedMarker = null;
                return;
            }

            if (_draggingVswrMarker is not null)
            {
                _draggingVswrMarker = null;
                _draggingVswrTrace  = null;
                _vswrReadoutActive  = false;
                _renderDetail       = PlotDetail.Full;
                e.Pointer.Capture(null);
                InvalidateVisual();
                PlotChanged?.Invoke(this, EventArgs.Empty);
                return;
            }

            if (_draggingMarker is not null)
            {
                if (_markerBeforeDrag is { } before &&
                    before.Function is MarkerFunction.Minimum or MarkerFunction.Maximum &&
                    _draggingMarker.Function == MarkerFunction.Normal &&
                    FindMarkerInfoBoxVmProvider?.Invoke(_draggingMarker) is { } box)
                    ContainerProvider?.Invoke()?.PushUndoCommand(new MoveMarkerFrequencyCommand(box,
                        before.Freq, before.PositionStatic, _draggingMarker.Freq, _draggingMarker.PositionStatic,
                        before.Function, _draggingMarker.Function));
                _markerBeforeDrag = null;
                _draggingMarker = null;
                _draggingTrace  = null;
                _renderDetail   = PlotDetail.Full;
                e.Pointer.Capture(null);
                InvalidateVisual();
                PlotChanged?.Invoke(this, EventArgs.Empty);
                return;
            }

            if (_isDragging || _isDraggingSecondary)
            {
                // A LEFT press that never became a drag is a click, and a click selects the plot —
                // even though this control swallowed the press to keep the pan (owner, 2026-08-21).
                // PlotContainerView normally owns click-selection, but it only sees a press this
                // control left unhandled, and an unlocked plot's press is always handled here. So
                // the click half is reproduced rather than given back: giving the press back would
                // hand the container the pointer capture and the pan with it.
                //
                // Selection therefore works in BOTH lock states. Only the drag differs — it moves
                // the plot when locked, and pans the axes when not — which is the whole point: one
                // gesture, and only one of them can have it.
                bool wasLeftDrag = _isDragging;

                _isDragging          = false;
                _isDraggingSecondary = false;
                _renderDetail        = PlotDetail.Full;

                e.Pointer.Capture(null);
                InvalidateVisual();
                PlotChanged?.Invoke(this, EventArgs.Empty);

                // The axis windows are saved state, so a pan is an edit: record it, which both
                // makes it undoable and dirties the document (PlotChanged alone does neither).
                // A no-op when nothing moved, so a click leaves no history entry.
                ContainerProvider?.Invoke()?.PushAxesWindowChange(_panUndo);

                if (wasLeftDrag && ContainerProvider?.Invoke() is { } container)
                {
                    var    up = e.GetPosition(this);
                    double dx = up.X - _dragStartScreen.X;
                    double dy = up.Y - _dragStartScreen.Y;
                    if (Math.Sqrt(dx * dx + dy * dy) < ClickSelectThreshold)
                    {
                        bool isCtrlOrMeta = e.KeyModifiers.HasFlag(KeyModifiers.Control) ||
                                            e.KeyModifiers.HasFlag(KeyModifiers.Meta);
                        if (isCtrlOrMeta) container.RequestToggleSelect();
                        else              container.RequestSelectOnly();
                    }
                }
            }

            if (_rightButtonDown && !_rightDragOccurred)
            {
                if (_rightClickedMarker is not null && _rightClickedTrace is not null)
                    ShowMarkerContextMenu(_rightClickedMarker, _rightClickedTrace);
                else if (_rightClickedLegendTrace is { } legendTrace)
                    ShowLegendContextMenu(legendTrace);
                else
                {
                    _contextMenu ??= BuildContextMenu();
                    RefreshAddMarkerSubmenu();
                    RefreshAddAsGoalSubmenu();
                    RefreshAddMapSubmenu();
                    RefreshTrialSubmenu();
                    RefreshContextMenuState();
                    _contextMenu.Open(this);
                }
            }

            _rightButtonDown         = false;
            _rightDragOccurred       = false;
            _rightClickedMarker      = null;
            _rightClickedTrace       = null;
            _rightClickedLegendTrace = null;
        }

        // ============================================================
        //  Scroll wheel — zoom
        // ============================================================

        private void OnPointerWheel(object? sender, PointerWheelEventArgs e)
        {
            if (_plot is null) return;

            // ---- ANT-10: the wheel is the surface's zoom, plain, with no modifier ----
            //
            //  Plain rather than Ctrl+scroll, because a 3D view's wheel is universally its zoom and
            //  the axis-window zoom this handler otherwise performs has nothing to act on here. At
            //  the clamp the event is left UNHANDLED so the canvas can take it, which is what stops
            //  a fully zoomed-out surface from swallowing every scroll over it.
            if (_plot.PlotType == PlotType.Surface3D)
            {
                var before = _plot.SurfaceCamera;
                var after  = before.ZoomedBy(e.Delta.Y > 0 ? 1.12 : 1 / 1.12);
                if (after.Equals(before)) return;
                _plot.SurfaceCamera = after;
                e.Handled = true;
                NotifySurfaceCamera();
                InvalidateVisual();
                PlotChanged?.Invoke(this, EventArgs.Empty);
                return;
            }

            // Table plots: plain scroll moves rows; no Ctrl required.
            // If the table fits entirely on screen (can't scroll), let the event bubble for zoom.
            if (_plot.PlotType == PlotType.Table)
            {
                float tableZoom = (float)(ContainerProvider?.Invoke()?.ZoomLevel ?? 1.0);
                if (!TableRenderer.CanScroll(_plot, (Bounds.Width, Bounds.Height), tableZoom))
                    return;   // leave e.Handled = false so parent can zoom
                int delta = e.Delta.Y > 0 ? -1 : 1;
                int newScroll = Math.Max(0, _plot.TableViewScrollIndex + delta);
                _plot.TableViewScrollIndex = newScroll;
                e.Handled = true;
                InvalidateVisual();
                PlotChanged?.Invoke(this, EventArgs.Empty);
                return;
            }

            // Zoom this plot's axes window on Ctrl+scroll always, and on a PLAIN scroll while the
            // plot's panning is unlocked (owner, 2026-08-21: "if Lock Axes Panning is turned off the
            // scroll wheel will zoom in/out when the mouse cursor is over the plot. When mouse is
            // outside the plot, the scroll wheel zooms the data display instead"). Returning
            // unhandled is what gives the Data Display canvas the wheel — PlotCanvasView's handler
            // bails on an already-handled event — so a locked plot keeps today's behaviour and
            // "over the plot" needs no hit test: the event only reaches here when it is.
            bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) ||
                        e.KeyModifiers.HasFlag(KeyModifiers.Meta);
            if (!ctrl && _plot.Axes.LockedPanning) return;

            var cursor = e.GetPosition(this);
            var tf     = PlotRenderer.BuildTransforms(_plot, (Bounds.Width, Bounds.Height));

            var (wxP, wyP) = tf.PrimaryFromCanvas(  (float)cursor.X, (float)cursor.Y);
            var (wxS, wyS) = tf.SecondaryFromCanvas((float)cursor.X, (float)cursor.Y);
            // Over an extra axis's numbers the wheel zooms that axis alone — X2 there is how a feature is blown up.
            var only = AxesRenderer.HitTestExtraAxis(_plot, tf, (float)cursor.X, (float)cursor.Y);

            double factor = e.Delta.Y > 0 ? 1.0 / ZoomFactor : ZoomFactor;

            var rangesBefore = _plot.Axes.Ranges;
            var axes   = _plot.Axes;

            if (only is null)
            {
                axes.Window          = ZoomedWindow(axes.Window,          wxP, wyP, factor, tf.XLog, tf.YLog);
                axes.WindowSecondary = ZoomedWindow(axes.WindowSecondary, wxS, wyS, factor, tf.XLog);
            }
            foreach (var (axis, slot) in new[]
                     { (axes.Y3, new AxisSlot(YAxisId.Y3)), (axes.Y4, new AxisSlot(YAxisId.Y4)), (axes.X2, new AxisSlot(YAxisId.Y3, true)) })
            {
                if (!axis.Show || only is not null && !ReferenceEquals(only, axis)) continue;
                var (wx, wy) = tf.FromCanvas((float)cursor.X, (float)cursor.Y, slot);
                bool isX = slot.X2;
                var r = ZoomedWindow(isX ? new PlotRect(axis.Min, 0, axis.Span, 1) : new PlotRect(1, axis.Min, 1, axis.Span),
                                     isX ? wx : 1, isX ? 0 : wy, factor, isX && tf.XLog);
                if (isX) axis.SetRange(r.Left, r.Right); else axis.SetRange(r.Top, r.Bottom);
            }
            axes.SnapshotForPan();

            e.Handled = true;
            InvalidateVisual();
            PlotChanged?.Invoke(this, EventArgs.Empty);

            // Same saved state the pan moves, so the same treatment — coalesced, because the wheel
            // has no gesture end and one undo entry per notch would bury the rest of the history.
            ContainerProvider?.Invoke()?.PushAxesWindowChange(rangesBefore, coalesce: true);
        }

        // ============================================================
        //  Double-click — open inspector / add marker
        // ============================================================

        /// <summary>
        /// Called by the host on DoubleTapped, with the position
        /// translated into PlotControl's local coordinate space.
        /// </summary>
        public void HandleDoubleTapAt(Point pos)
        {
            if (_plot is null) return;

            // ---- Table view double-tap ----
            if (_plot.PlotType == PlotType.Table)
            {
                float tableZoom = (float)(ContainerProvider?.Invoke()?.ZoomLevel ?? 1.0);
                var hit = TableRenderer.HitTest((float)pos.X, (float)pos.Y, _plot, (Bounds.Width, Bounds.Height), tableZoom);
                if (hit.Kind == TableHitKind.ResizeHandle)
                {
                    float fitW = TableRenderer.CalcFitWidth(_plot, hit.ResizeColIndex, (Bounds.Width, Bounds.Height), tableZoom);
                    var dtCols = TableRenderer.BuildColumns(_plot);
                    if (hit.ResizeColIndex < dtCols.Count)
                    {
                        var dtCol = dtCols[hit.ResizeColIndex];
                        if (dtCol.Kind == TableColKind.TraceValue)
                        {
                            var dtt  = _plot.Traces[dtCol.FirstTraceIndex];
                            int fci  = dtCol.FamilyCurveIndex;
                            if (fci >= 0)
                                dtt.FamilyColumnWidths[fci] = fitW;
                            else
                                dtt.ColumnWidth = fitW;
                        }
                        else  // XAxis: write to per-anchor XColumnWidth
                            _plot.Traces[dtCol.FirstTraceIndex].XColumnWidth = fitW;
                    }
                    else
                        _plot.ColumnWidth = fitW;
                    InvalidateVisual();
                    PlotChanged?.Invoke(this, EventArgs.Empty);
                }
                else if (hit.Kind == TableHitKind.FreqHeader)
                {
                    _plot.TableViewAscendingSortOrder = !_plot.TableViewAscendingSortOrder;
                    InvalidateVisual();
                    PlotChanged?.Invoke(this, EventArgs.Empty);
                }
                else if (hit.Kind == TableHitKind.TraceHeader && hit.HitTrace is not null)
                {
                    int idx = _plot!.Traces.IndexOf(hit.HitTrace);
                    ShowPlotInspector(idx);
                    _inspectorView?.FocusSpecTextBox(idx);
                }
                else
                {
                    ShowPlotInspector();
                }
                return;
            }

            // Check title / x-label / global Y-label hit targets first.
            var hitRects = AxesRenderer.ComputeLabelHitRects(
                _plot, (Bounds.Width, Bounds.Height));

            if (HitsRect(pos, hitRects.Title)   ||
                HitsRect(pos, hitRects.XLabel)  ||
                HitsRect(pos, hitRects.YLabel)  ||
                HitsRect(pos, hitRects.Y2Label) ||
                HitsRect(pos, hitRects.Y3Label) ||
                HitsRect(pos, hitRects.Y4Label) ||
                HitsRect(pos, hitRects.X2Label))
            {
                ShowLabelsEditor();
                return;
            }

            // Per-trace Y-axis label hit check (Rect only).
            if (_plot.PlotType.IsRect())
            {
                int yLabelTrace = HitTestRectYLabel(pos);
                if (yLabelTrace >= 0) { ShowPlotInspector(yLabelTrace); return; }
            }

            // Double-tap on a marker glyph opens the editor flyout.
            var glyphHit = HitTestMarker(pos);
            if (glyphHit.HasValue)
            {
                ShowMarkerEditorFlyout(glyphHit.Value.Marker, glyphHit.Value.Trace);
                return;
            }

            // Double-tap on a VSWR locus opens its marker's editor flyout (checked after the
            // glyph so a glyph hit always wins). Without this the tap falls through to the
            // Plot Properties inspector, which is not what the user expects when aiming at the locus.
            var vswrDblHit = HitTestVswrLocus(pos);
            if (vswrDblHit.HasValue)
            {
                ShowMarkerEditorFlyout(vswrDblHit.Value.Marker, vswrDblHit.Value.Trace);
                return;
            }

            // If the tap lands close to a trace, add a marker there.
            if (CanAddMarkers && TryAddMarkerNearPoint(pos)) return;

            // Default: show the PlotInspector.
            ShowPlotInspector();
        }

        /// <summary>
        /// Opens the Plot Inspector flyout scrolled to the given trace.
        /// Called from PlotContainerView when the user double-taps a Y-axis label strip.
        /// </summary>
        public void ShowPlotInspectorAtTrace(Trace trace)
        {
            int idx = _plot?.Traces.IndexOf(trace) ?? -1;
            ShowPlotInspector(idx);
        }

        private static bool HitsRect(Point pos, SkiaSharp.SKRect r) =>
            !r.IsEmpty && r.Contains((float)pos.X, (float)pos.Y);

        private bool TryAddMarkerNearPoint(Point canvasPt, MarkerFunction function = MarkerFunction.Normal)
        {
            if (_plot is null) return false;

            var tf = PlotRenderer.BuildTransforms(_plot, (Bounds.Width, Bounds.Height));

            double bestPixDist = double.PositiveInfinity;
            Trace? bestTrace   = null;
            int    bestFi      = -1;
            System.Numerics.Vector2 bestNearPt = default;

            foreach (var trace in _plot.Traces)
            {
                // The same rule the Add Marker submenu applies, and it has to be applied here too:
                // a double-click that snapped to an aggressor line would put a marker on a trace the
                // menu deliberately does not offer, which is one gesture disagreeing with another
                // about what this plot holds.
                if (trace.IsAnnotation) continue;

                var (wx, wy) = tf.FromCanvas((float)canvasPt.X, (float)canvasPt.Y, trace.Slot);

                var hit = trace.FindNearestTraceData(
                    new System.Numerics.Vector2((float)wx, (float)wy), tf.XLog, tf);
                if (!hit.HasValue) continue;

                var nearPx = tf.ToCanvas(hit.Value.NearestPoint.X, hit.Value.NearestPoint.Y,
                                         trace.Slot);
                if (!tf.Draws(trace.Slot, nearPx.X)) continue;
                double d = Math.Sqrt(
                    Math.Pow(canvasPt.X - nearPx.X, 2) +
                    Math.Pow(canvasPt.Y - nearPx.Y, 2));

                if (d < bestPixDist)
                {
                    bestPixDist = d;
                    bestTrace   = trace;
                    bestFi      = hit.Value.FreqIndex;
                    bestNearPt  = hit.Value.NearestPoint;
                }
            }

            const double SnapPx = 20.0;
            if (bestTrace is null || bestPixDist > SnapPx)
            {
                // No trace sample within snap distance. Do NOT free-roam-add a contour marker
                // here: a double-click on empty plot area should fall through to the Plot
                // Properties flyout (handled by the caller). Contour markers are still added
                // explicitly via the right-click "Add Marker" menu (AddMarkerAtCanvasPoint).
                return false;
            }

            if (function != MarkerFunction.Normal &&
                (_plot.PlotType != PlotType.Rect || !bestTrace.XIsFrequency || bestTrace.IsContourTrace))
                return false;

            if (bestTrace.IsHarmonicStem)
                return TryAddStemMarker(bestTrace, canvasPt, function);

            if (bestTrace.IsCubeXMarker)
                return TryAddCubeMarker(bestTrace, canvasPt, function);

            return AddMarkerAtFreqIndex(bestTrace, bestFi, bestNearPt, function);
        }

        // ============================================================
        //  Private helpers
        // ============================================================

        /// <summary>
        /// The window after a wheel notch, keeping the world point under the cursor under the cursor.
        ///
        /// <para><b>A log axis zooms in the RATIO, not the difference.</b> The linear expression
        /// <c>wx − (wx − left)·factor</c> is the right one for an affine map and walks the left edge
        /// straight through zero on a logarithmic one; the same arithmetic performed on the
        /// LOGARITHMS is the log axis's exact equivalent, so the anchor point is preserved to the
        /// same precision. Y is linear in both.</para>
        /// </summary>
        private static PlotRect ZoomedWindow(PlotRect window, double wx, double wy, double factor,
                                             bool logX, bool logY = false)
        {
            if (logY)
            {
                // A log left Y zooms by decades about the cursor, as a log X does (discussion #52).
                double b = Math.Log10(window.Top), t = Math.Log10(window.Bottom), c = Math.Log10(wy);
                if (!double.IsFinite(b) || !double.IsFinite(t) || !double.IsFinite(c) || !(t > b)) return window;
                double lo = Math.Pow(10.0, c - (c - b) * factor), hi = Math.Pow(10.0, c + (t - c) * factor);
                var x = ZoomedWindow(window, wx, wy, factor, logX);
                return double.IsFinite(hi) && hi > lo && (t - b) * factor > 1e-9
                    ? new PlotRect(x.X, lo, x.Width, hi - lo) : window;
            }
            double newH = window.Height * factor;
            if (newH < 1e-12) return window;

            if (logX)
            {
                double l = Math.Log10(window.Left), r = Math.Log10(window.Right), a = Math.Log10(wx);
                if (!double.IsFinite(l) || !double.IsFinite(r) || !double.IsFinite(a) || !(r > l))
                    return window;
                double newLogW = (r - l) * factor;
                if (newLogW < 1e-9) return window;
                double newL = a - (a - l) * factor;
                double left = Math.Pow(10.0, newL), right = Math.Pow(10.0, newL + newLogW);
                if (!double.IsFinite(left) || !double.IsFinite(right) || !(right > left)) return window;
                return new PlotRect(left, wy - (wy - window.Top) * factor, right - left, newH);
            }

            double newW = window.Width * factor;
            if (newW < 1e-12) return window;

            return new PlotRect(
                wx - (wx - window.Left) * factor,
                wy - (wy - window.Top)  * factor,
                newW, newH);
        }

        // ============================================================
        //  Marker hit-test and drag helpers
        // ============================================================

        /// <summary>Whether a marker's glyph is under <paramref name="screenPt"/> — what an overlay that takes clicks asks
        /// first, so a press on a marker stays the marker's to select and drag (IPlotOverlay's rule 3 runs the other
        /// way).</summary>
        public bool HasMarkerAt(Point screenPt) => HitTestMarker(screenPt).HasValue;

        private (Marker Marker, Trace Trace)? HitTestMarker(Point screenPt)
        {
            if (_plot is null) return null;

            var tf          = PlotRenderer.BuildTransforms(_plot, (Bounds.Width, Bounds.Height));
            var canvasSize  = (W: Bounds.Width, H: Bounds.Height);

            for (int ti = _plot.Traces.Count - 1; ti >= 0; ti--)
            {
                var trace = _plot.Traces[ti];
                if (trace.IsHidden) continue;
                for (int mi = trace.Markers.Count - 1; mi >= 0; mi--)
                {
                    var marker   = trace.Markers[mi];
                    var resolved = _plot.ResolveMarker(trace, marker);
                    if (resolved.Unavailable) continue;
                    var dl       = trace.GetMarkerDataLocation(resolved);
                    var symbolPx = tf.ToCanvas(dl.X, dl.Y, trace.Slot);
                    float radius = MarkerRenderer.SymbolHitRadius(marker, canvasSize);

                    float dx = (float)(screenPt.X - symbolPx.X);
                    float dy = (float)(screenPt.Y - symbolPx.Y);
                    if (dx * dx + dy * dy <= radius * radius)
                        return (marker, trace);
                }
            }
            return null;
        }

        // ============================================================
        //  VSWR locus hit-test and plane/Z0 helpers
        // ============================================================

        private (Marker Marker, Trace Trace)? HitTestVswrLocus(Point screenPt)
        {
            if (_plot is null) return null;
            var tf = PlotRenderer.BuildTransforms(_plot, (Bounds.Width, Bounds.Height));
            float grabPx = (float)(Math.Min(Bounds.Width, Bounds.Height) / 200.0) * 4f;

            for (int ti = _plot.Traces.Count - 1; ti >= 0; ti--)
            {
                var trace = _plot.Traces[ti];
                for (int mi = trace.Markers.Count - 1; mi >= 0; mi--)
                {
                    var marker = trace.Markers[mi];
                    if (!marker.VswrEnabled || !PlotRenderer.VswrAvailableFor(_plot, trace, marker)) continue;

                    var (plane, z0Ref) = ResolveVswrPlaneAndZ0(trace);
                    var dl     = trace.GetMarkerDataLocation(marker);
                    var center = new System.Numerics.Complex(dl.X, dl.Y);
                    var pts    = RfCore.Loadpull.LoadpullSurface.VswrLocus(center, marker.VswrValue, plane, z0Ref);
                    if (pts is null || pts.Length < 2) continue;

                    for (int i = 0; i < pts.Length; i++)
                    {
                        var a = tf.ToCanvas(pts[i].Real, pts[i].Imaginary, trace.Slot);
                        var b = tf.ToCanvas(pts[(i + 1) % pts.Length].Real, pts[(i + 1) % pts.Length].Imaginary, trace.Slot);
                        if (DistPointToSegment((float)screenPt.X, (float)screenPt.Y, a.X, a.Y, b.X, b.Y) <= grabPx)
                            return (marker, trace);
                    }
                }
            }
            return null;
        }

        private (RfCore.Loadpull.SurfacePlane Plane, System.Numerics.Complex Z0Ref) ResolveVswrPlaneAndZ0(Trace trace)
        {
            var plane  = (_plot?.PlotType is PlotType.Smith or PlotType.Polar)
                ? RfCore.Loadpull.SurfacePlane.Gamma
                : RfCore.Loadpull.SurfacePlane.Z;
            var z0Ref  = trace.MarkerZ0 == System.Numerics.Complex.Zero
                ? new System.Numerics.Complex(50.0, 0.0)
                : trace.MarkerZ0;
            return (plane, z0Ref);
        }

        private static float DistPointToSegment(
            float px, float py, float ax, float ay, float bx, float by)
        {
            float dx = bx - ax, dy = by - ay;
            float lenSq = dx * dx + dy * dy;
            if (lenSq < 1e-6f) return MathF.Sqrt((px - ax) * (px - ax) + (py - ay) * (py - ay));
            float t = Math.Clamp(((px - ax) * dx + (py - ay) * dy) / lenSq, 0f, 1f);
            float cx = ax + t * dx, cy = ay + t * dy;
            return MathF.Sqrt((px - cx) * (px - cx) + (py - cy) * (py - cy));
        }

        private void AddMarkerAtCanvasPoint(Trace trace, Point canvasPt)
        {
            if (_plot is null) return;

            if (TryAddFreeMarker(trace, canvasPt)) return;
            if (TryAddContourMarker(trace, canvasPt)) return;
            if (TryAddStemMarker(trace, canvasPt)) return;
            if (TryAddCubeMarker(trace, canvasPt)) return;

            var tf = PlotRenderer.BuildTransforms(_plot, (Bounds.Width, Bounds.Height));
            var (wx, wy) = tf.FromCanvas((float)canvasPt.X, (float)canvasPt.Y, trace.Slot);

            var hit = trace.FindNearestTraceData(
                new System.Numerics.Vector2((float)wx, (float)wy), tf.XLog);
            if (!hit.HasValue) return;

            AddMarkerAtFreqIndex(trace, hit.Value.FreqIndex, hit.Value.NearestPoint);
        }

        /// <summary>
        /// Adds a <b>freely placed</b> marker at the cursor, on a plot whose markers are free
        /// (<see cref="Plot.FreeMarkers"/>), and reports whether it did.
        /// </summary>
        /// <remarks>
        /// <b>Where the pointer is, not where the curve is.</b> The marker is stored on
        /// <paramref name="trace"/> because that is where markers live, and it reads its own
        /// position rather than that trace (<see cref="Marker.FreePosition"/>). Shift-dragging it
        /// afterwards is what puts it exactly on a curve.
        /// </remarks>
        private bool TryAddFreeMarker(Trace trace, Point canvasPt)
        {
            if (_plot is null || !_plot.FreeMarkers) return false;

            var tf = PlotRenderer.BuildTransforms(_plot, (Bounds.Width, Bounds.Height));
            var (wx, wy) = tf.PrimaryFromCanvas((float)canvasPt.X, (float)canvasPt.Y);
            if (!double.IsFinite(wx) || !double.IsFinite(wy)) return false;

            int idx    = NextMarkerIndexProvider?.Invoke() ?? (trace.Markers.Count + 1);
            var marker = new Marker(trace, 0.0, false, false, idx, _plot.FreqUnits)
            {
                FreePosition          = true,
                PositionStatic        = new System.Numerics.Vector2((float)wx, (float)wy),
                MaximumFractionDigits = AppSettingsViewModel.Instance.MarkerMaxFractionDigits,
                FormatString          = AppSettingsViewModel.Instance.MarkerPrecisionFormat,
                // A Γ-plane reading is magnitude and angle; the impedance row beside it keeps its
                // own R + jX, which is the number that goes into a matching network.
                MatrixFormat          = _plot.PlotType is PlotType.Smith or PlotType.Polar
                    ? MatrixFormat.MA
                    : MatrixFormat.RI,
            };

            trace.Markers.Add(marker);
            _renderDetail = PlotDetail.Full;
            InvalidateVisual();
            PlotChanged?.Invoke(this, EventArgs.Empty);
            MarkerAdded?.Invoke(marker, trace);
            return true;
        }

        /// <summary>
        /// The toolbar's armed Add Marker, on a plot that holds a contour: a contour has no samples to snap to, so the
        /// marker goes on the plot's FIRST contour — at the click for Normal, or on the measured load where its metric is
        /// highest (Maximum) or lowest (Minimum), snapped to that node. Placed once: the marker keeps the Normal function,
        /// since min/max tracking is a Rect-trace rule that would mark a Γ-plane marker unavailable.
        /// </summary>
        private bool TryAddArmedContourMarker(Point canvasPt, MarkerFunction function)
        {
            if (_plot?.Traces.FirstOrDefault(t => t.IsContourTrace && !t.IsAnnotation) is not { } contour) return false;
            if (function == MarkerFunction.Normal) return TryAddContourMarker(contour, canvasPt);
            if (function is not (MarkerFunction.Minimum or MarkerFunction.Maximum)) return false;
            return contour.ContourData?.ExtremeNode(function == MarkerFunction.Maximum) is { } node
                && TryAddContourMarker(contour, canvasPt, node);
        }

        // Returns true if it added a contour marker at the cursor world point (or at <paramref name="atNode"/>, a measured
        // load, snapped to it).
        private bool TryAddContourMarker(Trace trace, Point canvasPt, System.Numerics.Complex? atNode = null)
        {
            if (_plot is null || !trace.IsContourTrace) return false;

            var tf = PlotRenderer.BuildTransforms(_plot, (Bounds.Width, Bounds.Height));
            var (wx, wy) = tf.PrimaryFromCanvas((float)canvasPt.X, (float)canvasPt.Y);
            var world = atNode is { } n
                ? new System.Numerics.Vector2((float)n.Real, (float)n.Imaginary)
                : new System.Numerics.Vector2((float)wx, (float)wy);

            int idx    = NextMarkerIndexProvider?.Invoke() ?? (trace.Markers.Count + 1);
            var marker = new Marker(trace, 0.0, false, false, idx, _plot.FreqUnits)
            {
                MarkerKind            = MarkerKind.Contour,
                MaximumFractionDigits = AppSettingsViewModel.Instance.MarkerMaxFractionDigits,
                FormatString          = AppSettingsViewModel.Instance.MarkerPrecisionFormat,
                // Initial complex-readout format follows the plot plane: Smith/Polar markers read
                // their coordinate as Γ (mag∠angle → MA); Rect contour markers read it as Z (R+jX → RI).
                MatrixFormat          = _plot.PlotType is PlotType.Smith or PlotType.Polar
                    ? MatrixFormat.MA
                    : MatrixFormat.RI,
                ContourSnapped        = atNode is not null,
            };
            marker.PositionStatic = trace.ResolveContourMarkerPosition(marker, world);

            // Choose an initial VSWR value whose locus fits inside the plot's current visible
            // window, preferring 2. The default 2 is often larger than the contour view, so the
            // circle would be clipped/invisible when the user enables VSWR; step down a ladder of
            // "nice" values and take the largest that fits. (Value only — VswrEnabled stays user-driven.)
            marker.VswrValue = ChooseFittingVswr(trace, marker);

            trace.Markers.Add(marker);
            _renderDetail = PlotDetail.Full;
            InvalidateVisual();
            PlotChanged?.Invoke(this, EventArgs.Empty);
            MarkerAdded?.Invoke(marker, trace);
            return true;
        }

        /// <summary>
        /// Picks an initial VSWR value for a freshly-added contour marker so its locus is visible
        /// inside the plot's current window. Walks a ladder of "nice" values from 2 downward and
        /// returns the largest whose locus bounding box fits entirely within the visible window;
        /// falls back to the smallest ladder value when even that does not fit. Preference to 2.
        /// </summary>
        private double ChooseFittingVswr(Trace trace, Marker marker)
        {
            // Nice ladder, largest-first; 2 is the preferred default.
            double[] ladder = { 2.0, 1.5, 1.2, 1.1, 1.05, 1.02, 1.01 };

            if (_plot is null) return ladder[0];
            var window = _plot.Axes.Window;
            if (window.Width <= 0 || window.Height <= 0) return ladder[0];

            var (plane, z0Ref) = ResolveVswrPlaneAndZ0(trace);
            var center = new System.Numerics.Complex(marker.PositionStatic.X, marker.PositionStatic.Y);

            foreach (double v in ladder)
            {
                var pts = RfCore.Loadpull.LoadpullSurface.VswrLocus(center, v, plane, z0Ref);
                if (pts is null || pts.Length < 2) continue;

                double minRe = double.MaxValue, maxRe = double.MinValue;
                double minIm = double.MaxValue, maxIm = double.MinValue;
                bool allFinite = true;
                foreach (var p in pts)
                {
                    if (!double.IsFinite(p.Real) || !double.IsFinite(p.Imaginary)) { allFinite = false; break; }
                    if (p.Real < minRe) minRe = p.Real;
                    if (p.Real > maxRe) maxRe = p.Real;
                    if (p.Imaginary < minIm) minIm = p.Imaginary;
                    if (p.Imaginary > maxIm) maxIm = p.Imaginary;
                }
                if (!allFinite) continue;

                // window.Left/Right/Top/Bottom are world-space bounds (Top may be > Bottom
                // depending on axis orientation), so compare against the min/max of each pair.
                double wMinX = Math.Min(window.Left, window.Right);
                double wMaxX = Math.Max(window.Left, window.Right);
                double wMinY = Math.Min(window.Top,  window.Bottom);
                double wMaxY = Math.Max(window.Top,  window.Bottom);

                if (minRe >= wMinX && maxRe <= wMaxX && minIm >= wMinY && maxIm <= wMaxY)
                    return v;
            }

            return ladder[^1];
        }

        private bool TryAddStemMarker(Trace trace, Point canvasPt, MarkerFunction function = MarkerFunction.Normal)
        {
            if (_plot is null || !trace.IsHarmonicStem) return false;
            var tf = PlotRenderer.BuildTransforms(_plot, (Bounds.Width, Bounds.Height));
            var (wx, wy) = tf.FromCanvas((float)canvasPt.X, (float)canvasPt.Y, trace.Slot);

            var snap = trace.SnapToStem(new System.Numerics.Vector2((float)wx, (float)wy));
            if (snap is null) return false;

            int idx    = NextMarkerIndexProvider?.Invoke() ?? (trace.Markers.Count + 1);
            var marker = new Marker(trace, 0.0, false, false, idx, _plot.FreqUnits)
            {
                MarkerKind            = MarkerKind.Spectrum,
                MaximumFractionDigits = AppSettingsViewModel.Instance.MarkerMaxFractionDigits,
                FormatString          = AppSettingsViewModel.Instance.MarkerPrecisionFormat,
                PositionStatic        = new System.Numerics.Vector2(snap.Value.HarmonicX, 0f),
                Function              = function,
                IsMulti               = function == MarkerFunction.Vertical,
            };

            if (function is MarkerFunction.Minimum or MarkerFunction.Maximum &&
                !trace.TrySetVisibleExtremum(marker, _plot.Axes.WindowFor(trace.Slot), function == MarkerFunction.Maximum)) return false;

            trace.Markers.Add(marker);
            _renderDetail = PlotDetail.Full;
            InvalidateVisual();
            PlotChanged?.Invoke(this, EventArgs.Empty);
            MarkerAdded?.Invoke(marker, trace);
            return true;
        }

        private bool TryAddCubeMarker(Trace trace, Point canvasPt, MarkerFunction function = MarkerFunction.Normal)
        {
            if (_plot is null || !trace.IsCubeXMarker) return false;

            var tf = PlotRenderer.BuildTransforms(_plot, (Bounds.Width, Bounds.Height));
            var (wx, wy) = tf.FromCanvas((float)canvasPt.X, (float)canvasPt.Y, trace.Slot);

            var snap = trace.SnapToCubeMarker(new System.Numerics.Vector2((float)wx, (float)wy), tf);
            if (snap is null) return false;

            // Family curves iterate the spectral axis (Spectrum kind); a single Pin-swept
            // cube curve is an ordinary Polyline. Either way the marker is keyed by cube-X
            // (PositionStatic.X) + bound curve index (PositionStatic.Y).
            // Exception: on Smith/Polar, single-curve markers store (Re, Im) so draw-time
            // resolution uses 2-D nearest instead of X-only (X-only fails on looping loci).
            int idx    = NextMarkerIndexProvider?.Invoke() ?? (trace.Markers.Count + 1);
            var posStatic = trace.MarkersResolve2D
                ? snap.Value.Pos
                : new System.Numerics.Vector2(snap.Value.CubeX, snap.Value.CurveIndex);
            var marker = new Marker(trace, 0.0, false, false, idx, _plot.FreqUnits)
            {
                MarkerKind            = trace.IsFamily ? MarkerKind.Spectrum : MarkerKind.Polyline,
                MaximumFractionDigits = AppSettingsViewModel.Instance.MarkerMaxFractionDigits,
                FormatString          = AppSettingsViewModel.Instance.MarkerPrecisionFormat,
                PositionStatic        = posStatic,
                Function              = function,
                IsMulti               = function == MarkerFunction.Vertical,
            };

            if (function is MarkerFunction.Minimum or MarkerFunction.Maximum &&
                !trace.TrySetVisibleExtremum(marker, _plot.Axes.WindowFor(trace.Slot), function == MarkerFunction.Maximum)) return false;

            trace.Markers.Add(marker);
            _renderDetail = PlotDetail.Full;
            InvalidateVisual();
            PlotChanged?.Invoke(this, EventArgs.Empty);
            MarkerAdded?.Invoke(marker, trace);
            return true;
        }

        private bool AddMarkerAtFreqIndex(
            Trace trace, int freqIndex,
            System.Numerics.Vector2 nearestWorldPt, MarkerFunction function = MarkerFunction.Normal)
        {
            if (_plot is null || trace.Data.Frequencies.Length == 0) return false;

            int    idx    = NextMarkerIndexProvider?.Invoke() ?? (trace.Markers.Count + 1);
            int    fi     = Math.Clamp(freqIndex, 0, trace.Data.Frequencies.Length - 1);
            double freq   = trace.Data.Frequencies[fi];

            var marker = new Marker(trace, freq, false, false, idx, _plot.FreqUnits);
            marker.Function = function;
            marker.IsMulti = function == MarkerFunction.Vertical;
            if (function is MarkerFunction.Minimum or MarkerFunction.Maximum &&
                !trace.TrySetVisibleExtremum(marker, _plot.Axes.WindowFor(trace.Slot), function == MarkerFunction.Maximum)) return false;

            marker.MaximumFractionDigits = AppSettingsViewModel.Instance.MarkerMaxFractionDigits;
            marker.FormatString          = AppSettingsViewModel.Instance.MarkerPrecisionFormat;

            if (trace.IsStabilityCircle)
                marker.PositionStatic = nearestWorldPt;

            trace.Markers.Add(marker);

            _renderDetail = PlotDetail.Full;
            InvalidateVisual();
            PlotChanged?.Invoke(this, EventArgs.Empty);
            MarkerAdded?.Invoke(marker, trace);
            return true;
        }

        private void ShowMarkerEditorFlyout(Marker marker, Trace trace)
        {
            // Prefer the live InfoBox VM; fall back to a transient one when the marker's
            // info box is hidden so the editor still opens (item: Edit Properties must work
            // even when Show Info Box is off).
            var infoVm = FindMarkerInfoBoxVmProvider?.Invoke(marker)
                         ?? ContainerProvider?.Invoke()?.GetOrCreateInfoBoxVm(marker, trace);
            if (infoVm is null) return;

            var ed = new MarkerEditorView
                { DataContext = new MarkerEditorViewModel(infoVm) };
            new Flyout
            {
                Content   = ed,
                Placement = PlacementMode.RightEdgeAlignedTop,
                ShowMode  = FlyoutShowMode.Standard,
            }.ShowAt(this, showAtPointer: true);
        }

        /// <summary>
        /// Shows the full marker context menu (Edit, Change to Trace, Remove) anchored
        /// to this control.  Shares its item-building logic with
        /// <see cref="MarkerInfoBoxView"/> so both surfaces are identical.
        /// </summary>
        internal void ShowMarkerContextMenu(Marker marker, Trace trace)
        {
            if (_plot is null) return;
            var infoVm = FindMarkerInfoBoxVmProvider?.Invoke(marker);

            // Always provide an editor opener — ShowMarkerEditorFlyout falls back to a transient
            // InfoBox VM when the marker's box is hidden, so "Edit Properties" is never disabled.
            Action openEditor = () => ShowMarkerEditorFlyout(marker, trace);

            bool showFilePrefix = AppSettingsViewModel.Instance.EffectiveShowFilePrefix(
                (_library?.Entries.Count(e => e.Snp is not null && !e.Snp.IsEmpty) ?? 0) > 1);
            _markerContextMenu ??= new ContextMenu();
            var menu = _markerContextMenu;
            MarkerInfoBoxView.PopulateMarkerMenu(
                menu, marker, trace, _plot.Traces, _plot,
                openEditor,
                t =>
                {
                    if (infoVm is not null)
                        infoVm.ChangeToTrace(t);
                    else
                    {
                        trace.Markers.Remove(marker);
                        PlotChanged?.Invoke(this, EventArgs.Empty);
                    }
                },
                () =>
                {
                    if (infoVm is not null)
                    {
                        infoVm.RemoveMarker();
                    }
                    else
                    {
                        var container = ContainerProvider?.Invoke();
                        if (container is not null)
                            container.RemoveMarkerWithUndo(marker, trace);
                        else
                        {
                            trace.Markers.Remove(marker);
                            InvalidateVisual();
                            PlotChanged?.Invoke(this, EventArgs.Empty);
                        }
                    }

                    // ALL THREE PATHS, which is the whole point of the event — see MarkerRemoved.
                    MarkerRemoved?.Invoke(this, EventArgs.Empty);
                },
                showFilePrefix,
                onContourModeToggled: () =>
                {
                    InvalidateVisual();
                    PlotChanged?.Invoke(this, EventArgs.Empty);
                    MarkerMoved?.Invoke(this, EventArgs.Empty);
                },
                onShowInfoBoxToggled: () =>
                {
                    ContainerProvider?.Invoke()?.RequestInfoBoxRebuild();
                    ContainerProvider?.Invoke()?.RequestPlotRedraw();   // a saved change: undoable, and dirty
                    InvalidateVisual();
                },
                onVswrToggled: () =>
                {
                    InvalidateVisual();
                    PlotChanged?.Invoke(this, EventArgs.Empty);
                },
                linkTargets: ContainerProvider?.Invoke()?.LinkTargetsFor(marker),
                frequencySources: ContainerProvider?.Invoke()?.FrequencySourcesFor(marker),
                setFrequencySource: id => ContainerProvider?.Invoke()?.SetSameFrequencyAs(marker, id),
                onSnapToggled: () =>
                {
                    InvalidateVisual();
                    PlotChanged?.Invoke(this, EventArgs.Empty);
                    MarkerMoved?.Invoke(this, EventArgs.Empty);
                });
            menu.Items.Add(new Separator());
            menu.Items.Add(AddAsGoalItem(trace, "Add as Goal…"));
            menu.Close(); // a second right-click while the menu is still up replaces, not re-opens
            menu.Open(this);
        }

        /// <summary>A legend entry's menu (DFR27-3): Rename… opens the trace's card at its Label box.</summary>
        private void ShowLegendContextMenu(Trace trace)
        {
            if (_plot is null) return;
            _legendContextMenu ??= new ContextMenu();
            var menu = _legendContextMenu;
            menu.Items.Clear();

            var rename = new MenuItem { Header = "Rename…", IsEnabled = CanEditPlotProperties };
            rename.Click += (_, _) =>
            {
                int idx = _plot.Traces.IndexOf(trace);
                if (idx < 0) return;
                ShowPlotInspector(idx);
                _inspectorView?.FocusTraceLabel(idx);
            };
            menu.Items.Add(rename);
            if (PhaseNoiseMaskItem(trace) is { } mask) menu.Items.Add(mask);
            menu.Close(); // a second right-click while the menu is still up replaces, not re-opens
            menu.Open(this);
        }

        /// <summary>
        /// Brief NZ-10 — "Copy as Phase-Noise Mask" for an oscillator's phase-noise trace: the curve as a source's
        /// <c>PhaseNoise="…"</c> key on the clipboard, ready to paste onto a source an envelope run reads. Null for any other
        /// trace — one curve of a cube named PN over an <c>offset</c> axis, untransformed.
        /// </summary>
        private MenuItem? PhaseNoiseMaskItem(Trace trace)
        {
            if (PhaseNoiseMaskText(trace) is not { } text) return null;
            var item = new MenuItem { Header = "Copy as Phase-Noise Mask", Icon = new MaterialIcon { Kind = MaterialIconKind.ContentCopy } };
            item.Click += async (_, _) =>
            {
                var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
                if (clipboard is not null) await clipboard.SetTextAsync(text);
            };
            return item;
        }

        /// <summary>The <c>PhaseNoise="…"</c> text of a phase-noise trace (see <see cref="PhaseNoiseMaskItem"/>), or null.</summary>
        internal static string? PhaseNoiseMaskText(Trace trace)
        {
            if (!trace.IsCubeBound || trace.IsFamily || trace.CubeName is not { } name) return null;
            if (name[(name.LastIndexOf('.') + 1)..] != "PN" || trace.CubeXAxisName != "offset") return null;
            if (trace.Transform != CubeTransform.None || trace.CubeXValues is not { } xs || trace.CubeReal is not { } ys) return null;
            int n = Math.Min(xs.Count, ys.Count);
            if (n == 0) return null;
            return RfCore.Signals.PhaseNoiseMask.Assignment(Enumerable.Range(0, n).Select(i => (xs[i], ys[i])));
        }

        private void ShowTraceHeaderContextMenu(Trace trace)
        {
            if (_plot is null) return;

            void Rebuild() {
                trace.BuildPath(_plot.PlotType, _plot.FreqUnits);
                InvalidateVisual();
                PlotChanged?.Invoke(this, EventArgs.Empty);
            }

            _traceHeaderContextMenu ??= new ContextMenu();
            var menu = _traceHeaderContextMenu;
            menu.Items.Clear();

            var matrixTypeMenu = new MenuItem { Header = "Matrix Type" };
            foreach (MatrixType mt in Enum.GetValues<MatrixType>())
            {
                var item = new MenuItem
                {
                    Header  = mt.ToString(),
                    Icon    = trace.MatrixType == mt ? new MaterialIcon { Kind = MaterialIconKind.Check, Width = 12, Height = 12 } : null,
                };
                var capMt = mt;
                item.Click += (_, _) => { trace.MatrixType = capMt; Rebuild(); };
                matrixTypeMenu.Items.Add(item);
            }

            var matrixFmtMenu = new MenuItem { Header = "Number Format" };
            foreach (MatrixFormat mf in Enum.GetValues<MatrixFormat>())
            {
                string label = mf switch
                {
                    MatrixFormat.MA => "MA (Mag/Angle)",
                    MatrixFormat.RI => "RI (Real/Imag)",
                    MatrixFormat.DB => "DB (dB/Angle)",
                    _               => mf.ToString(),
                };
                var item = new MenuItem
                {
                    Header = label,
                    Icon   = trace.MatrixFormat == mf ? new MaterialIcon { Kind = MaterialIconKind.Check, Width = 12, Height = 12 } : null,
                };
                var capMf = mf;
                item.Click += (_, _) => { trace.MatrixFormat = capMf; InvalidateVisual(); PlotChanged?.Invoke(this, EventArgs.Empty); };
                matrixFmtMenu.Items.Add(item);
            }

            // Matrix Type (S/Z/Y conversion) is only meaningful for network/Touchstone traces — NOT for
            // DataCube slices from a simulation (mirrors TraceRowViewModel.ShowMatrixTypeCombo). "Y Axis" is
            // gone entirely: the dependent variable is now chosen via the trace-card expression.
            if (!trace.IsCubeBound && trace.Data is { } d && !d.IsEmpty)
                menu.Items.Add(matrixTypeMenu);
            menu.Items.Add(matrixFmtMenu);
            if (PhaseNoiseMaskItem(trace) is { } mask) menu.Items.Add(mask);
            menu.Items.Add(new Separator());
            menu.Items.Add(AddAsGoalItem(trace, "Add as Goal…"));
            menu.Close(); // a second right-click while the menu is still up replaces, not re-opens
            menu.Open(this);
        }

        /// <summary>Populates (never constructs) the shared table-menu instance — its content
        /// (whether "Add Marker" is enabled, and which cell it targets) depends on
        /// <see cref="_rightClickedDataTrace"/>/<see cref="_rightClickedDataFreq"/>, which change per
        /// click, so this must be a Pattern-B populate step, not a Pattern-A build-once cache
        /// (brief-datadisplay-fix-context-menu-stacking.md §3.1 — despite taking no parameters, its
        /// content is NOT click-independent; it reads that ambient per-click state via fields).</summary>
        private void PopulateTableContextMenu(ContextMenu menu)
        {
            menu.Items.Clear();

            bool canAddMarker = CanAddMarkers && _rightClickedDataTrace is not null && !double.IsNaN(_rightClickedDataFreq);
            var icon = new MaterialIcon { Kind = MaterialIconKind.TriangleDown };
            var itemAddMarker = new MenuItem
            {
                Header    = "Add Marker",
                Icon      = icon,
                IsEnabled = canAddMarker,
            };
            if (canAddMarker)
            {
                var capTrace = _rightClickedDataTrace!;
                var capFreq  = _rightClickedDataFreq;
                itemAddMarker.Click += (_, _) => AddMarkerAtTableCell(capTrace, capFreq);
            }

            bool hasMarkers = _plot?.Traces.Any(t => t.Markers.Count > 0) ?? false;
            icon = new MaterialIcon { Kind = MaterialIconKind.SelectGroup };
            var itemSelectAll = new MenuItem
            {
                Header    = "Select All Markers",
                Icon      = icon,
                IsEnabled = hasMarkers,
            };
            itemSelectAll.Click += (_, _) => ContainerProvider?.Invoke()?.SelectAllMarkers();

            var markerTable = new MenuItem
            {
                Header = _plot?.ShowMarkerTable == true ? "Hide Marker Table" : "Show Marker Table",
                Icon = new MaterialIcon { Kind = MaterialIconKind.Table },
                IsVisible = ContainerProvider?.Invoke() is not null,
            };
            markerTable.Click += (_, _) => ContainerProvider?.Invoke()?.ToggleMarkerTable();

            // A Table plot sits on the canvas as any plot does: the same Lock Position and Card Background rows.
            bool onCanvas = ShowPositionLock && ContainerProvider?.Invoke() is not null;
            var tableLock = new MenuItem { Header = "Lock Position", Icon = CheckboxIcon(_plot?.PositionLocked ?? false), IsVisible = onCanvas };
            tableLock.Click += (_, _) => TogglePositionLock();
            var tableCard = new MenuItem { Header = "Card Background", Icon = CheckboxIcon(_plot?.Card ?? false), IsVisible = onCanvas };
            tableCard.Click += (_, _) => ToggleCard();

            icon = new MaterialIcon { Kind = MaterialIconKind.Settings };
            var itemProps = new MenuItem { Header = "Table Properties…", Icon = icon };
            itemProps.Click += OnMenuPlotProperties;

            icon = new MaterialIcon { Kind = MaterialIconKind.Clipboard };
            var itemCopyData = new MenuItem { Header = "Copy Table Data", Icon = icon };
            itemCopyData.Click += async (_, _) => await CopyTableDataToClipboardAsync();

            icon = new MaterialIcon { Kind = MaterialIconKind.ContentCopy };
            var itemCopy = new MenuItem { Header = "Copy", Icon = icon };
            itemCopy.Click += async (_, _) => await OnMenuCopyPlot();

            icon = new MaterialIcon { Kind = MaterialIconKind.FileExportOutline };
            var itemExport = new MenuItem { Header = "Export…", Icon = icon };
            itemExport.Click += OnMenuExport;

            icon = new MaterialIcon { Kind = MaterialIconKind.DeleteOutline };
            var itemDelete = new MenuItem { Header = "Delete Table", Icon = icon };
            itemDelete.Click += (_, _) => DeletePlotRequested?.Invoke(this, EventArgs.Empty);

            menu.Items.Add(itemAddMarker);
            menu.Items.Add(markerTable);
            menu.Items.Add(itemSelectAll);
            menu.Items.Add(tableLock);
            menu.Items.Add(tableCard);
            menu.Items.Add(new Separator());
            menu.Items.Add(itemProps);
            menu.Items.Add(new Separator());
            menu.Items.Add(itemCopyData);
            menu.Items.Add(itemCopy);
            menu.Items.Add(itemExport);
            menu.Items.Add(new Separator());
            menu.Items.Add(itemDelete);
        }

        private void AddMarkerAtTableCell(Trace trace, double freq)
        {
            if (_plot is null) return;
            int    idx    = NextMarkerIndexProvider?.Invoke() ?? (trace.Markers.Count + 1);
            var    marker = new Marker(trace, freq, false, false, idx, _plot.FreqUnits);
            marker.MaximumFractionDigits = AppSettingsViewModel.Instance.MarkerMaxFractionDigits;
            marker.FormatString          = AppSettingsViewModel.Instance.MarkerPrecisionFormat;
            trace.Markers.Add(marker);
            InvalidateVisual();
            PlotChanged?.Invoke(this, EventArgs.Empty);
            MarkerAdded?.Invoke(marker, trace);
        }

        private async Task CopyTableDataToClipboardAsync()
        {
            if (_plot is null) return;
            var (headers, rows) = TableRenderer.BuildCopyGrid(_plot);

            var sb = new System.Text.StringBuilder();
            sb.AppendLine(string.Join("\t", headers));
            foreach (var row in rows)
                sb.AppendLine(string.Join("\t", row));

            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null)
                await clipboard.SetTextAsync(sb.ToString());
        }

        /// <summary>
        /// Scrolls the table by <paramref name="pageRows"/> full pages (positive = down, negative = up).
        /// Called from DisplayWindow for Page Up / Page Down key handling.
        /// </summary>
        public void ScrollTableRows(int pageRows)
        {
            if (_plot is null || _plot.PlotType != PlotType.Table) return;
            float zoom = (float)(ContainerProvider?.Invoke()?.ZoomLevel ?? 1.0);

            var (pageSize, maxScroll) = TableRenderer.ScrollMetrics(
                _plot, (Bounds.Width, Bounds.Height), zoom);

            int newScroll = _plot.TableViewScrollIndex + pageRows * pageSize;
            _plot.TableViewScrollIndex = Math.Clamp(newScroll, 0, maxScroll);
            InvalidateVisual();
            PlotChanged?.Invoke(this, EventArgs.Empty);
        }

        private static void MoveMarkerToCanvasPoint(
            Trace          trace,
            Marker         marker,
            Point          canvasPt,
            TransformSet   tf,
            Plot?          plot  = null,
            bool           shift = false)
        {
            var clipRect = tf.ClipFor(trace.Slot);

            // ── A FREELY-PLACED MARKER (owner instruction, 2026-09-19) ───────────────────────
            //
            //  It goes where the pointer is. HOLDING SHIFT snaps it to the nearest geometry on the
            //  plot — a stability circle, the cascade's own locus, an overlaid S11 — which is how a
            //  free marker is put EXACTLY on a curve rather than very nearly on one. The search is
            //  over every trace of the plot and not just the one the marker is stored on, because
            //  "the nearest curve" is a question about the picture; and it is measured in CANVAS
            //  pixels, so the nearest curve is the one that looks nearest at whatever zoom the chart
            //  is at rather than the one that wins in Γ.
            if (marker.FreePosition)
            {
                var (fwx, fwy) = tf.PrimaryFromCanvas((float)canvasPt.X, (float)canvasPt.Y);
                if (!double.IsFinite(fwx) || !double.IsFinite(fwy)) return;

                var  world   = new System.Numerics.Vector2((float)fwx, (float)fwy);
                bool snapped = false;
                // A loadpull's own loads snap to a MEASURED load, not to the line drawn between two of them
                // (brief-ddl-3 R-ddl3-1): a point on that line is no load anyone measured.
                if (shift && trace.IsLoadpullLoadTrace && trace.NearestDrawnPoint(world) is { } load)
                {
                    world   = load;
                    snapped = true;
                }
                else if (shift && plot is not null && SnapToNearestCurve(plot, world, tf) is { } onCurve)
                {
                    world   = onCurve;
                    snapped = true;
                }

                var atPx = tf.ToCanvas(world.X, world.Y, false);
                if (!clipRect.Contains(atPx.X, atPx.Y)) return;

                marker.PositionStatic = world;

                // WHICH GLYPH THIS MARKER DRAWS AS (owner instruction, 2026-09-19). A shift-drag
                // that landed on a curve leaves the marker ON it, so it reads as the ordinary
                // triangle; an un-shifted move takes it off again and it goes back to the ring. The
                // flag is written on every move rather than only when it changes, because "am I on
                // a curve" is a fact about where this drag just put it and not a mode the user
                // turned on — see Marker.SnappedToCurve.
                marker.SnappedToCurve = snapped;
                return;
            }

            if (trace.IsContourTrace)
            {
                var (wx, wy) = tf.PrimaryFromCanvas((float)canvasPt.X, (float)canvasPt.Y);
                var snapped  = tf.ToCanvas(wx, wy, false);
                if (!clipRect.Contains(snapped.X, snapped.Y)) return;
                marker.PositionStatic = trace.ResolveContourMarkerPosition(
                    marker, new System.Numerics.Vector2((float)wx, (float)wy));
                return;
            }

            if (trace.IsHarmonicStem)
            {
                var (wx, wy) = tf.FromCanvas((float)canvasPt.X, (float)canvasPt.Y, trace.Slot);
                var snap = trace.SnapToStem(new System.Numerics.Vector2((float)wx, (float)wy));
                if (snap is null) return;
                var snappedPx = tf.ToCanvas(snap.Value.Pos.X, snap.Value.Pos.Y, trace.Slot);
                if (!clipRect.Contains(snappedPx.X, snappedPx.Y)) return;
                marker.PositionStatic = new System.Numerics.Vector2(snap.Value.HarmonicX, 0f);
                return;
            }

            if (trace.IsCubeXMarker)
            {
                var (wx, wy) = tf.FromCanvas((float)canvasPt.X, (float)canvasPt.Y, trace.Slot);
                var snap = trace.SnapToCubeMarker(new System.Numerics.Vector2((float)wx, (float)wy), tf);
                if (snap is null) return;
                var snappedPx = tf.ToCanvas(snap.Value.Pos.X, snap.Value.Pos.Y, trace.Slot);
                if (!clipRect.Contains(snappedPx.X, snappedPx.Y)) return;
                // Smith/Polar single-curve: store (Re, Im) for 2-D draw-time resolution.
                // Rect/family: store (CubeX, curveIndex) for X-only resolution.
                marker.PositionStatic = trace.MarkersResolve2D
                    ? snap.Value.Pos
                    : new System.Numerics.Vector2(snap.Value.CubeX, snap.Value.CurveIndex);
                return;
            }

            if (trace.IsStabilityCircle)
            {
                var (wx, wy) = tf.PrimaryFromCanvas((float)canvasPt.X, (float)canvasPt.Y);
                var hit      = trace.FindNearestTraceData(
                    new System.Numerics.Vector2((float)wx, (float)wy));
                if (!hit.HasValue) return;

                var snapped = tf.ToCanvas(hit.Value.NearestPoint.X,
                                          hit.Value.NearestPoint.Y, false);
                if (!clipRect.Contains(snapped.X, snapped.Y)) return;

                marker.Freq           = trace.Data.Frequencies[hit.Value.FreqIndex];
                marker.PositionStatic = hit.Value.NearestPoint;
            }
            else
            {
                var (wx, wy) = tf.FromCanvas((float)canvasPt.X, (float)canvasPt.Y, trace.Slot);

                var hit = trace.FindNearestTraceData(
                    new System.Numerics.Vector2((float)wx, (float)wy), tf.XLog);
                if (!hit.HasValue) return;

                var snapped = tf.ToCanvas(hit.Value.NearestPoint.X,
                                          hit.Value.NearestPoint.Y,
                                          trace.Slot);
                if (!clipRect.Contains(snapped.X, snapped.Y)) return;

                var freqs = trace.Data.Frequencies;
                if (!trace.IsCubeBound && hit.Value.FreqIndex >= 0 && hit.Value.FreqIndex < freqs.Length)
                    marker.Freq = freqs[hit.Value.FreqIndex];
            }
        }

        /// <summary>
        /// The point on the nearest DRAWN curve to <paramref name="world"/>, or null when the plot
        /// has no geometry to snap to.
        /// </summary>
        /// <remarks>
        /// <b>Nearest in pixels, across every trace.</b> An annotation — the constant-Q arcs, the
        /// conjugate-match glyphs — is deliberately included: it is geometry on the chart, and
        /// "snap to the nearest geometric trace" is about what is drawn rather than about what
        /// carries readings. A trace with no points contributes nothing rather than a zero.
        /// </remarks>
        private static System.Numerics.Vector2? SnapToNearestCurve(
            Plot plot, System.Numerics.Vector2 world, TransformSet tf)
        {
            var    at   = tf.ToCanvas(world.X, world.Y, false);
            double best = double.MaxValue;
            System.Numerics.Vector2? result = null;

            foreach (var t in plot.Traces)
            {
                var hit = t.FindNearestTraceData(world, tf.XLog);
                if (!hit.HasValue) continue;

                var p  = tf.ToCanvas(hit.Value.NearestPoint.X, hit.Value.NearestPoint.Y, t.Slot);
                double d = (p.X - at.X) * (p.X - at.X) + (p.Y - at.Y) * (p.Y - at.Y);
                if (d < best) { best = d; result = hit.Value.NearestPoint; }
            }

            return result;
        }

        // ============================================================
        //  Stable flyout anchor helper
        // ============================================================

        /// <summary>The flyout inspector's widest (its view's MaxWidth plus the flyout's own border and padding), DIPs.</summary>
        private const double InspectorFlyoutWidth = 450;

        /// <summary>
        /// Where the flyout inspector's top-left corner goes, relative to the canvas (<see cref="ComputeStableAnchor"/>'s
        /// anchor): beside the part of the plot that is on screen, never beside an edge that has been panned out of view.
        /// </summary>
        private (Control Anchor, double HOffset, double VOffset) ComputeInspectorPlacement()
        {
            var (anchor, _, _) = ComputeStableAnchor(default, PlacementMode.RightEdgeAlignedTop);
            if (ReferenceEquals(anchor, this)) return (this, Bounds.Width, 0);
            var topLeft = this.TranslatePoint(default, anchor) ?? default;
            var at = InspectorTopLeft(new Rect(topLeft, Bounds.Size), anchor.Bounds.Size, InspectorFlyoutWidth);
            return (anchor, at.X, at.Y);
        }

        /// <summary>
        /// The inspector's top-left corner for a plot at <paramref name="plot"/> on a canvas of <paramref name="canvas"/>,
        /// both in the canvas's coordinates. Only the plot's VISIBLE part counts — a plot half panned off screen would
        /// otherwise put the panel beside an edge nobody can see. Right of it where the panel fits, else left of it,
        /// else against whichever canvas edge leaves it more room; level with its visible top.
        /// </summary>
        internal static Point InspectorTopLeft(Rect plot, Size canvas, double width)
        {
            var view = new Rect(canvas);
            var seen = plot.Intersect(view);
            if (seen.Width <= 0 || seen.Height <= 0)   // wholly off screen: treat it as pressed against the nearer edge
                seen = new Rect(Math.Clamp(plot.X, 0, canvas.Width), Math.Clamp(plot.Y, 0, canvas.Height), 0, 0);

            double x = seen.Right + width <= canvas.Width ? seen.Right
                     : seen.Left - width >= 0 ? seen.Left - width
                     : canvas.Width - seen.Right >= seen.Left ? Math.Max(0, canvas.Width - width) : 0;
            return new Point(x, Math.Max(0, seen.Top));
        }

        private (Control Anchor, double HOffset, double VOffset) ComputeStableAnchor(
            Point localEdgePt, PlacementMode placement)
        {
            Control? stableAnchor = null;
            Visual?  v            = this.GetVisualParent();
            while (v is not null)
            {
                if (v is Grid g && g.Name == "ContentGrid") { stableAnchor = g; break; }
                v = v.GetVisualParent();
            }
            stableAnchor ??= TopLevel.GetTopLevel(this) as Control;

            if (stableAnchor is null)
                return (this, 0, 0);

            var ptInAnchor = this.TranslatePoint(localEdgePt, stableAnchor) ?? new Point(0, 0);

            double hOffset, vOffset;
            if (placement == PlacementMode.RightEdgeAlignedTop ||
                placement == PlacementMode.RightEdgeAlignedBottom)
            {
                hOffset = ptInAnchor.X - stableAnchor.Bounds.Width;
                vOffset = ptInAnchor.Y;
            }
            else
            {
                hOffset = ptInAnchor.X;
                vOffset = ptInAnchor.Y - stableAnchor.Bounds.Height;
            }

            return (stableAnchor, hOffset, vOffset);
        }

        // ============================================================
        //  Per-trace Y-axis label hit testing (Rect plots only)
        // ============================================================

        private int HitTestRectYLabel(Point pos)
        {
            if (_plot is null) return -1;

            var tf = PlotRenderer.BuildTransforms(_plot, (Bounds.Width, Bounds.Height));
            float lw     = AxesRenderer.LineWidth((Bounds.Width, Bounds.Height));
            float vpLeft  = (float)(tf.Viewport.X * Bounds.Width);
            float vpRight = (float)((tf.Viewport.X + tf.Viewport.Width) * Bounds.Width);

            foreach (var side in AxesRenderer.LayoutYAxes(_plot, vpLeft, vpRight, lw))
            {
                if (_plot.YAxisLabelOn(side.Id) || !string.IsNullOrEmpty(_plot.YAxisLabel(side.Id))) continue;
                int column = 0;
                foreach (var t in _plot.TracesOn(side.Id))
                {
                    if (t.IsContourTrace) continue;
                    if (Math.Abs((float)pos.X - side.ColumnCentre(column++)) < side.ColumnWidth * 0.5f)
                        return _plot.Traces.IndexOf(t);
                }
            }

            return -1;
        }
    }
}
