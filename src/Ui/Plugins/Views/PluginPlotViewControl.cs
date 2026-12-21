using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Styling;
using Avalonia.VisualTree;
using CircuitRF.Cli;
using CircuitRF.Design.Plugins;
using CircuitRF.Render.DataDisplay;
using CircuitRF.Ui.DataDisplay.Controls;
using CircuitRF.Ui.DataDisplay.ViewModels;
using CircuitRF.Ui.Views.DataDisplay;

namespace CircuitRF.Ui.Plugins.Views;

/// <summary>A view gesture as a view raises it: the kind, its fields, and the parameter it changed with its new text.</summary>
public delegate void PluginViewGesture(string kind, JsonObject fields, string? param, string? text);

/// <summary>
/// A <c>plot</c> or <c>smith</c> view (brief-plg-3 §1): the Data Display's own <see cref="PlotControl"/>, embedded as the
/// RF Chain Budget embeds it, over a plot composed by <c>circuitRF plot</c>'s code (<see cref="PluginPlots"/>). Zoom,
/// marker placement, readouts, copy and export are the control's. A marker the plugin bound to a parameter is an
/// ordinary Data Display marker: dropping it somewhere else sends <c>event {kind: "marker", marker, x}</c> and sets the
/// parameter. Markers the user adds are the user's, kept across replies and never sent. So is what they change in Plot
/// Properties or by dragging the legend: each reply redraws the plugin's plot with those changes on it (<see cref="PlotEdits"/>).
/// </summary>
public sealed class PluginPlotViewControl : DockPanel, IPluginViewControl
{
    public const string OpenText = "Open in Data Display";

    private readonly string _name;
    private readonly PluginManifest _manifest;
    private readonly PluginViewGesture _gesture;
    private readonly Func<string, bool>? _openDocument;
    private readonly DataDisplayViewModel _host = new(new DataSourceLibraryViewModel(), addEmptyPlot: false, selectEmptyPlot: false);
    private readonly PlotControl _plotControl;
    private readonly Button _open;
    private PlotContainerViewModel? _container;
    private PluginPlotComposition? _composition;
    private PluginPlotView? _view;
    private readonly Dictionary<Marker, double> _boundAt = new();
    private readonly HashSet<Marker> _pluginMarkers = new();
    private bool _userMovedAxes;
    private (PlotRect, PlotRect) _drawnWindow;
    private bool _filling;
    private readonly PluginViewContext? _context;
    private readonly PluginCursorOverlay? _cursors;
    private readonly Dictionary<Marker, double> _liveAt = new();
    private bool _dragging;
    private PluginPlotView? _deferred;
    private readonly Panel _layers = new() { ClipToBounds = true };
    /// <summary>This plot's configuration as the plugin last drew it, what the person's changes are read against.</summary>
    private JsonNode? _asDrawn;
    /// <summary>A Smith chart's legend stays in the plot's top right corner, off the disc, until the person moves it.</summary>
    private bool _legendInCorner;
    /// <summary>Where that corner put it last.</summary>
    private Point? _cornerAt;
    private const double LegendPadding = 12;

    public PluginPlotViewControl(string name, PluginManifest manifest, PluginViewGesture gesture, Func<string, bool>? openDocument,
                                 PluginViewContext? context = null)
    {
        _name = name;
        _manifest = manifest;
        _context = context;
        if (context is not null) _cursors = new PluginCursorOverlay(manifest, context);
        _gesture = gesture;
        _openDocument = openDocument;

        _open = PluginUi.ToolButton(Material.Icons.MaterialIconKind.ChartLine, OpenText, OpenInDataDisplay, 14);
        _open.HorizontalAlignment = HorizontalAlignment.Right;
        _open.IsEnabled = false;
        var bar = new Border { Padding = new Thickness(6, 4, 6, 0), Child = _open };
        SetDock(bar, Avalonia.Controls.Dock.Top);
        Children.Add(bar);

        _plotControl = new PlotControl { ClipToBounds = true, CanDeletePlot = false, DrawsCard = false };
        _plotControl.ContainerProvider = () => _container;
        _plotControl.NextMarkerIndexProvider = () => _container?.GetNextMarkerIndex() ?? 1;
        _plotControl.FindMarkerInfoBoxVmProvider = m => _container?.FindMarkerInfoBoxVm(m);
        _plotControl.SelectedMarkersProvider = () => _container?.GetSelectedMarkers() ?? [];
        _plotControl.StepSelectedMarkersHandler = d => _container?.StepSelectedMarkers(d) ?? false;
        _plotControl.DoubleTapped += (_, e) => { _plotControl.HandleDoubleTapAt(e.GetPosition(_plotControl)); e.Handled = true; };
        _plotControl.PlotChanged += (s, e) => { _container?.OnPlotChanged(s, e); OnPlotChanged(); };
        _plotControl.MarkerMoved += (_, _) => _container?.OnMarkerMoved();
        _plotControl.MarkerAdded += (m, t) => _container?.OnMarkerAdded(m, t);
        // X4: a bound marker sends while it is dragged, under the slider's rule; the drop still sends its event.
        _plotControl.MarkerMoved += (_, _) => OnMarkerMoved();
        _plotControl.AddHandler(PointerReleasedEvent, (_, _) => EndDrag(),
                                Avalonia.Interactivity.RoutingStrategies.Tunnel | Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        // The Data Display's own boxes over the plot, in its canvas's order: a legend dragged off its corner, a marker
        // table, the markers' readouts. Their layers have no background, so a press beside a box is the plot's.
        _layers.Children.Add(_plotControl);
        _layers.Children.Add(BoxLayer(_host.LegendBoxes, () => new LegendBoxView()));
        _layers.Children.Add(BoxLayer(_host.MarkerTables, () => new MarkerTableView()));
        _layers.Children.Add(BoxLayer(_host.MarkerInfoBoxes, () => new MarkerInfoBoxView()));
        _layers.LayoutUpdated += (_, _) => FitContainer();
        _layers.AddHandler(PointerReleasedEvent, (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(KeepBoxesInside),
                           Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        _layers.AddHandler(PointerPressedEvent, OnPressed, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnKeyDown, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        Children.Add(_layers);

        ActualThemeVariantChanged += (_, _) => SyncTheme();
        AttachedToVisualTree += (_, _) => SyncTheme();
    }

    /// <summary>The plot drawn, or null — what a test reads.</summary>
    public Plot? Plot => _container?.PlotVM.Plot;
    public PlotControl PlotControl => _plotControl;

    public string? Show(PluginView view)
    {
        var v = (PluginPlotView)view;
        // While one of this plot's bound markers is being dragged its traces stay as they are — replacing them would
        // take the marker out from under the pointer. The newest reply is drawn when the drag ends; every other view
        // follows the drag live.
        if (_dragging) { _deferred = v; return null; }
        string? unit = CircuitRF.Ui.Theming.PreferredUnits.Frequency;
        var c = PluginPlots.Compose(v, _manifest, unit, OnCard);
        if (c.Problem is not null) return c.Problem;
        // What the person has changed since the plugin last drew this plot, read before it is drawn again.
        KeepLegendInCorner();
        var was = _asDrawn;
        var now = _container is null ? null : Settings(_container);

        // The user's markers, by trace and sample, before the traces are replaced.
        var kept = new List<(int Trace, Marker Marker, double X)>();
        if (Plot is { } old)
            for (int t = 0; t < old.Traces.Count; t++)
                foreach (var m in old.Traces[t].Markers.Where(m => !_pluginMarkers.Contains(m)))
                    if (PluginPlots.XOf(old.Traces[t], m) is { } x) kept.Add((t, m, x));

        var pc = c.Container!;
        if (_container is null || _container.PlotVM.Plot.PlotType != pc.PlotType)
        {
            if (_container is not null) _host.Plots.Remove(_container);
            _container = _host.AddPlot(pc.PlotType, pc.FreqUnit, 0, 0, pc.Width, pc.Height);
            _container.PlotVM.Plot.IsFixedReadout = true;     // the plugin's traces and plot type; the person's look
            _container.PlotNeedsRedraw += (_, _) => { _plotControl.InvalidateVisual(); FrameOrCard(); };
            _host.SelectOnly((PlotContainerViewModel?)null);
            _plotControl.Library = _host.Library;
            _userMovedAxes = false;
            was = now = null;
            _legendInCorner = pc.PlotType == PlotType.Smith;
        }

        _filling = true;
        try
        {
            var plot = _container.PlotVM.Plot;
            void Draw()
            {
                if (plot.FreqUnits != pc.FreqUnit) plot.FreqUnits = pc.FreqUnit;
                PlotConfigLoader.ApplySettings(plot, pc);
                _cornerAt = null;
                plot.Traces.Clear();
                foreach (var t in c.Plot!.Traces) plot.Traces.Add(t);
            }
            Draw();
            _asDrawn = Settings(_container);
            if (was is not null && now is not null && !JsonNode.DeepEquals(was, now))
            {
                var edited = PluginPlots.Compose(v, _manifest, unit, p => PlotEdits.Apply(OnCard(p), was, now));
                if (edited.Problem is null) { c = edited; pc = c.Container!; Draw(); }
            }
            _pluginMarkers.Clear();
            foreach (var t in plot.Traces)
                foreach (var m in t.Markers)
                {
                    m.InfoBoxCard ??= plot.Card;
                    _pluginMarkers.Add(m);
                }
            // The plugin's window each time, unless the user has zoomed or panned since: then theirs stands.
            if (!_userMovedAxes) PlotConfigLoader.RestoreAxes(plot, pc.Axes);
            foreach (var (t, m, x) in kept)
                if (t < plot.Traces.Count && PluginPlots.Place(plot.Traces[t], m, x)) plot.Traces[t].Markers.Add(m);

            _boundAt.Clear();
            _liveAt.Clear();
            foreach (var (_, marker, trace) in c.Bound)
                if (PluginPlots.XOf(trace, marker) is { } at) { _boundAt[marker] = at; _liveAt[marker] = at; }
            _plotControl.Plot = plot;
            _container.OnPlotChanged(_container, EventArgs.Empty);
            _container.RebuildLegendBox();
            _container.Inspector.ReloadTraceCards();     // its cards are the old traces'
            _container.RequestPlotRedraw();
        }
        finally { _filling = false; }

        _composition = c;
        _drawnWindow = Window(_container.PlotVM.Plot);
        _view = v;
        if (_cursors is not null)
        {
            _cursors.Plot = _container.PlotVM.Plot;
            _cursors.Cursors = v.Cursors;
            _cursors.XScale = c.XUnit == "Hz" ? _container.PlotVM.Plot.FreqUnits.Scale() : 1.0;
            _plotControl.Overlay = v.Cursors.Count > 0 ? _cursors : null;
        }
        _open.IsEnabled = _openDocument is not null;
        _plotControl.InvalidateVisual();
        return null;
    }

    /// <summary>The plot's display, whose boxes (legend, marker table, readouts) are drawn over it. What a test reads.</summary>
    public DataDisplayViewModel Display => _host;

    /// <summary>The panel's frame round this plot is its card.</summary>
    private void FrameOrCard() => this.FindAncestorOfType<PluginViewFrame>()?.ShowCard(Plot is { Card: true } ? _host.Theme : null);

    /// <summary>The plot's settings as a Data Display would save them.</summary>
    private JsonNode Settings(PlotContainerViewModel c)
    {
        var pc = DataDisplayViewModel.BuildPlotContainerConfig(c, "");
        if (_legendInCorner) (pc.LegendLeft, pc.LegendTop) = (null, null);      // the corner's place, not the person's
        return PlotEdits.Of(pc);
    }

    /// <summary>A panel's plots start on a card as a Data Display's do (Settings ▸ Appearance ▸ Background cards), and their markers' readouts
    /// with them; Plot Properties changes one.</summary>
    private static PlotContainerConfig OnCard(PlotContainerConfig pc) 
    {
        pc.Card = CircuitRF.Ui.DataDisplay.PlotCardPreference.NewPlots;
        if (pc is { PlotType: PlotType.Smith, Legend: LegendPlacement.Inside }) pc.Legend = LegendPlacement.Floating;
        return pc;
    }

    private void KeepLegendInCorner()
    {
        if (!_legendInCorner || _plotControl.Bounds.Width < 1 || _host.LegendBoxes.FirstOrDefault() is not { IsDragging: false } box) return;
        if (_cornerAt is { } put && (Math.Abs(put.X - box.LogicalLeft) > 0.5 || Math.Abs(put.Y - box.LogicalTop) > 0.5)) { _legendInCorner = false; return; }
        var corner = new Point(Math.Max(0, _plotControl.Bounds.Width - box.BoxWidth - LegendPadding), LegendPadding);
        if (_cornerAt == corner) return;
        _cornerAt = corner;
        box.SetLogicalPosition(corner.X, corner.Y);
    }

    private static ItemsControl BoxLayer(System.Collections.IEnumerable boxes, Func<Control> view) => new()
    {
        ItemsSource = boxes,
        ItemsPanel = new FuncTemplate<Panel?>(() => new Canvas()),
        ItemTemplate = new FuncDataTemplate<CanvasBoxViewModel>((_, _) => view()),
        ItemContainerTheme = new ControlTheme(typeof(ContentPresenter))
        {
            Setters =
            {
                new Setter(Canvas.LeftProperty, new ReflectionBinding(nameof(CanvasBoxViewModel.ViewLeft))),
                new Setter(Canvas.TopProperty, new ReflectionBinding(nameof(CanvasBoxViewModel.ViewTop))),
            },
        },
    };

    /// <summary>Keeps the container's canvas on the plot control, corner to corner, so a box's position is the overlay's own
    /// coordinate. A container's own box leaves out the label columns its canvas has.</summary>
    private void FitContainer()
    {
        double w = _plotControl.Bounds.Width, h = _plotControl.Bounds.Height;
        if (_container is not { } c || w < 1 || h < 1) return;
        if (Math.Abs(c.ViewLeft) < 0.5 && Math.Abs(c.ViewTop) < 0.5 && Math.Abs(c.ViewWidth - w) < 0.5 && Math.Abs(c.ViewHeight - h) < 0.5) { KeepBoxesInside(); return; }     // a readout has its size only once it is laid out
        for (int pass = 0; pass < 3; pass++)     // the columns and rows outside the box follow its size
        {
            c.Width = Math.Max(1, c.Width + w - c.ViewWidth);
            c.Height = Math.Max(1, c.Height + h - c.ViewHeight);
            c.Left -= c.ViewLeft;
            c.Top -= c.ViewTop;
        }
        c.NotifyViewProperties();
        KeepBoxesInside();
    }

    /// <summary>A box dragged past the plot's edge, or left outside by a narrower window, comes back inside, where it can be reached.</summary>
    private void KeepBoxesInside()
    {
        double w = _plotControl.Bounds.Width, h = _plotControl.Bounds.Height;
        if (w < 1 || h < 1) return;
        KeepLegendInCorner();
        foreach (var b in _host.LegendBoxes.Concat<CanvasBoxViewModel>(_host.MarkerTables).Concat(_host.MarkerInfoBoxes).ToList())
        {
            if (b.IsDragging) continue;
            double x = Math.Max(0, Math.Min(b.LogicalLeft, w - b.BoxWidth)), y = Math.Max(0, Math.Min(b.LogicalTop, h - b.BoxHeight));
            if (Math.Abs(x - b.LogicalLeft) > 0.5 || Math.Abs(y - b.LogicalTop) > 0.5) b.SetLogicalPosition(x, y);
        }
    }

    /// <summary>A press on the plot, beside every box, lets the selected boxes go.</summary>
    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        for (var v = e.Source as Visual; v is not null && v != _layers; v = v.GetVisualParent())
            if (v is ItemsControl) return;
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0) _host.SelectOnly((PlotContainerViewModel?)null);
    }

    /// <summary>The plot and a readout step the selected markers on the arrow keys themselves; one bound to a parameter then sets it,
    /// as a drag does. Escape lets the selection go. Delete removes the selected markers, the plugin's own excepted.</summary>
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled && e.Key is (Key.Up or Key.Down or Key.Left or Key.Right)) { SendMovedMarker(); return; }
        if (e.Handled || e.Source is TextBox) return;
        if (e.Key == Key.Escape && _host.MarkerInfoBoxes.Concat<CanvasBoxViewModel>(_host.LegendBoxes).Concat(_host.MarkerTables).Any(b => b.IsSelected))
        {
            _host.SelectOnly((PlotContainerViewModel?)null);
            e.Handled = true;
            return;
        }
        if (e.Key is not (Key.Delete or Key.Back)) return;
        var selected = _host.MarkerInfoBoxes.Where(b => b.IsSelected && !_pluginMarkers.Contains(b.Marker)).ToList();
        foreach (var box in selected) box.Container.RemoveMarkerWithUndo(box.Marker, box.Trace);
        e.Handled = selected.Count > 0;
    }

    /// <summary>
    /// After a gesture: a bound marker that now sits on another sample was dragged, so the plugin hears it and the
    /// parameter becomes that sample's value — exactly as the axis holds it. Anything else (a pan, a zoom) is the
    /// user's own view, kept until a reply's axes are asked for again.
    /// </summary>
    private void OnPlotChanged()
    {
        if (_filling || _composition is null || SendMovedMarker()) return;
        // A marker added or a legend changed is not a zoom: the window follows the replies until it is moved itself.
        if (_container is { } c && Window(c.PlotVM.Plot) != _drawnWindow) _userMovedAxes = true;
    }

    private static (PlotRect, PlotRect) Window(Plot p) => (p.Axes.Window, p.Axes.WindowSecondary);

    /// <summary>Tells the plugin of a bound marker that is on another sample than it was; false when none is.</summary>
    private bool SendMovedMarker()
    {
        if (_filling || _composition is null) return false;
        foreach (var (spec, marker, trace) in _composition.Bound)
        {
            if (!_boundAt.TryGetValue(marker, out double was) || PluginPlots.XOf(trace, marker) is not { } now || now == was) continue;
            _boundAt[marker] = now;
            DropBoundMarker(spec, now);
            return true;
        }
        return false;
    }

    /// <summary>The cursors of this plot, or null when it has none — what a harness drags.</summary>
    public PluginCursorOverlay? Cursors => _cursors is { Cursors.Count: > 0 } ? _cursors : null;

    /// <summary>A parameter changed somewhere: redraw the cursors that follow it.</summary>
    public void RefreshCursors()
    {
        if (_cursors is { Cursors.Count: > 0 }) _plotControl.InvalidateVisual();
    }

    /// <summary>A marker moved under the pointer: a bound one that is now on another sample sets its parameter at once.</summary>
    private void OnMarkerMoved()
    {
        if (_filling || _composition is null || _context?.SetLive is null) return;
        foreach (var (spec, marker, trace) in _composition.Bound)
        {
            if (!_liveAt.TryGetValue(marker, out double was) || PluginPlots.XOf(trace, marker) is not { } now || now == was) continue;
            _liveAt[marker] = now;
            _dragging = true;
            var param = _manifest.Params.First(p => p.Name == spec.Bind);
            _context.SetLive(param.Name, PluginViews.QuantityText(param, now, new PluginParamContext(null)));
            return;
        }
    }

    /// <summary>The pointer let go: a held reply is drawn, and a bound marker that moved reports its drop.</summary>
    private void EndDrag()
    {
        if (!_dragging) return;
        _dragging = false;
        OnPlotChanged();
        if (_deferred is { } v) { _deferred = null; Show(v); }
    }

    /// <summary>Drags bound marker <paramref name="index"/> through <paramref name="xs"/> (base SI) as a pointer would —
    /// each step sent live — and lets go at the last. False when there is no such marker. What a harness measures.</summary>
    public bool DragBoundMarkerLive(int index, IEnumerable<double> xs)
    {
        if (_composition is null) return false;
        var bound = _composition.Bound.FirstOrDefault(b => b.Spec.Index == index);
        if (bound.Marker is null) return false;
        foreach (double x in xs)
        {
            if (!PluginPlots.Place(bound.Trace, bound.Marker, x)) return false;
            OnMarkerMoved();
        }
        EndDrag();
        return true;
    }

    /// <summary>A bound marker dropped at <paramref name="x"/> (base SI): the <c>event</c>, and the parameter's new text.
    /// Public so a harness can drop one exactly where a drag would.</summary>
    public void DropBoundMarker(PluginPlotMarker spec, double x)
    {
        var param = _manifest.Params.First(p => p.Name == spec.Bind);
        string text = PluginViews.QuantityText(param, x, new PluginParamContext(null));
        _gesture("marker", new JsonObject { ["marker"] = spec.Index, ["x"] = x }, param.Name, text);
    }

    /// <summary>Moves bound marker <paramref name="index"/> onto the sample nearest <paramref name="x"/> and drops it there,
    /// as a drag that ends there does. False when there is no such marker.</summary>
    public bool DragBoundMarker(int index, double x)
    {
        if (_composition is null) return false;
        foreach (var (spec, marker, trace) in _composition.Bound)
        {
            if (spec.Index != index) continue;
            if (!PluginPlots.Place(trace, marker, x)) return false;
            _plotControl.InvalidateVisual();
            OnPlotChanged();
            return true;
        }
        return false;
    }

    private void OpenInDataDisplay()
    {
        if (_composition is null || _view is null || _openDocument is null || _view.StagingDir.Length == 0) return;
        try
        {
            _openDocument(PluginPlots.WriteDataDisplay(_composition, _view.StagingDir, _name));
            ToolTip.SetTip(_open, null);
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ToolTip.SetTip(_open, $"The {_name} view could not be written for a Data Display: {e.Message}");
        }
    }

    private void SyncTheme()
    {
        _host.Theme = ActualThemeVariant == ThemeVariant.Dark ? RenderTheme.Dark : RenderTheme.Light;
        _plotControl.SetValue(PlotControl.PlotThemeProperty, _host.Theme);
        _plotControl.InvalidateVisual();
        FrameOrCard();
    }
}
