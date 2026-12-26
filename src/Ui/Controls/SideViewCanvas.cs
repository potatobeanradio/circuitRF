using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Styling;
using CircuitRF.Design.Layout.SideView;
using CircuitRF.Ui.Capture;
using CircuitRF.Ui.Layout;
using CircuitRF.Ui.Theming;

namespace CircuitRF.Ui.Controls;

/// <summary>
/// The side view's picture (<see cref="SideViewRenderer"/>). A cut along x stands under the layout, its x the layout's: panning or zooming
/// either moves both. A cut any other way has its own ruler, pan and zoom. The mouse and the keys do here what they do on the layout, and the
/// magnifier is the layout's own: armed from either, the next drag on either uses it.
/// </summary>
public sealed class SideViewCanvas : Control
{
    private LayoutViewport? _own;         // pan and zoom of a cut that is not lined up; null fits it
    private const double MostStretch = 3;
    private (double Pan, double Zoom)? _up; // heights: the bottom of the picture, DBU over the metal; null fits them
    private Point? _drag;
    private (Point From, Point To)? _box;
    private SidePiece? _under;
    private IReadOnlyList<SidePiece> _pieces = [];
    private SideCut? _cut;
    private LayoutSideView? _of;
    private ColorTheme _theme = ColorTheme.BuiltIn;

    public LayoutCanvas? Plan { get; set; }

    private LayoutEditorViewModel? Vm => Plan?.ViewModel;

    public SideViewCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
        ((IResourceHost)this).ResourcesChanged += (_, _) => InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ThemeService.ThemeChanged += OnThemeChanged;
        _theme = ThemeService.Active;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ThemeService.ThemeChanged -= OnThemeChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnThemeChanged(object? sender, EventArgs e) { _theme = ThemeService.Active; InvalidateVisual(); }

    /// <summary>The cut moved, or the layout was read again.</summary>
    public void Recut()
    {
        var (side, cut) = (Vm?.SideView, Vm?.SideCutNow);
        if (cut != _cut || !ReferenceEquals(side, _of))
        {
            if (cut?.IsHorizontal != _cut?.IsHorizontal || cut?.IsVertical != _cut?.IsVertical) _own = null;
            (_cut, _of) = (cut, side);
            _pieces = side is not null && cut is { } c ? side.At(c) : [];
            _under = null;
        }
        InvalidateVisual();
    }

    /// <summary>Back to all of it. The layout it is lined up with is fitted too, so they stay lined up.</summary>
    public void Fit()
    {
        (_own, _up) = (null, null);
        if (LinedUp) Plan?.ZoomToFit();
        InvalidateVisual();
        ViewMoved?.Invoke();
    }

    /// <summary><see cref="Fit"/> would move something.</summary>
    internal bool CanFit => _cut is not null && (_up is not null || (LinedUp ? Plan?.IsAtFit == false : _own is not null));

    /// <summary>Raised when it was panned or zoomed, or fitted.</summary>
    internal event Action? ViewMoved;

    /// <summary>Back to the heights it opens on.</summary>
    public void FitHeights() { _up = null; InvalidateVisual(); }

    private bool LinedUp => _cut is { IsHorizontal: true } && Vm?.Model.SideCut?.Line is null;

    internal SideViewFrame? Frame()
    {
        if (Vm is not { } vm || Bounds.Width <= SideViewRenderer.Left) return null;
        double dbu = vm.Model.DbuPerMicron * 1e6, w = Bounds.Width - SideViewRenderer.Left, h = Bounds.Height;
        if (_cut is not { } cut || _of is not { } side)
            return new([], new(0, 0, 1, w, h), new(0, 0, 1, w, h), 0, 0, vm.Model.DbuPerMicron, vm.DisplayUnit, false, null, vm.SideViewMessage);

        bool lined = LinedUp;
        if (!lined) h = Math.Max(1, h - SideViewRenderer.Top);
        double origin = vm.Model.SideCut?.Line is not null ? 0 : (cut.IsHorizontal ? cut.From.X : cut.From.Y) * dbu;
        LayoutViewport along;
        if (lined) along = new(Plan!.CurrentPanX, 0, Plan.CurrentZoom, w, h);
        else if (_own is { } own) along = own with { Width = w, Height = h };
        else
        {
            double length = cut.Length * dbu, zoom = w / (length * 1.04);
            along = new(origin - 0.02 * length, 0, zoom, w, h);
        }

        var (lo, hi) = side.Heights();
        (lo, hi) = ((lo - side.ZeroM) * dbu, (hi - side.ZeroM) * dbu);
        LayoutViewport up;
        // Auto fills the pane, but no further than still looks like the thing.
        if (vm.SideHeightScale.Times is not null || _up is null)
        {
            double zoom = along.Zoom * (vm.SideHeightScale.Times ?? Math.Min(MostStretch, h / Math.Max(1, hi - lo) / along.Zoom)), seen = h / zoom;
            // Taller than the pane: from its top down, where the parts are.
            up = new(0, _up?.Pan ?? (seen >= hi - lo ? (lo + hi - seen) / 2 : hi - seen), zoom, w, h);
        }
        else up = new(0, _up.Value.Pan, _up.Value.Zoom, w, h);
        return new(_pieces, along, up, origin, side.ZeroM, vm.Model.DbuPerMicron, vm.DisplayUnit, !lined, _under,
                   vm.SideViewMessage ?? (_pieces.Count == 0 ? "The cut misses the layout." : null)) { GridDbu = vm.SnapDbu };
    }

    public override void Render(DrawingContext context)
    {
        if (Frame() is not { } frame) return;
        var variant = ActualThemeVariant == ThemeVariant.Dark ? ColorVariant.Dark : ColorVariant.Light;
        var theme = LayoutRenderTheme.FromTheme(_theme, variant);
        context.Custom(new Drawing(new Rect(Bounds.Size), frame, theme));
        if (_box is not { } box) return;
        var ink = Color.FromRgb(theme.Selection.Red, theme.Selection.Green, theme.Selection.Blue);
        context.DrawRectangle(new SolidColorBrush(ink, 0.12), new Pen(new SolidColorBrush(ink)), new Rect(box.From, box.To));
    }

    private sealed class Drawing(Rect bounds, SideViewFrame frame, LayoutRenderTheme theme) : ICustomDrawOperation
    {
        public bool Equals(ICustomDrawOperation? other) => false;
        public Rect Bounds => bounds;
        public bool HitTest(Point p) => bounds.Contains(p);

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
            using var lease = feature.Lease();
            SideViewRenderer.Draw(lease.SkCanvas, (bounds.Width, bounds.Height), frame, theme);
        }

        public void Dispose() { }
    }

    /// <summary>The picture to copy or export, light or dark and on a background or none as Settings say; null when there is nothing to show.</summary>
    internal CopiedPicture? Picture()
    {
        if (Frame() is not { Pieces.Count: > 0 } shown) return null;
        // On its own it has no layout above it to read lengths from.
        var frame = shown with { Under = null, Message = null, GridDbu = 0, OwnRuler = true };
        var (variant, transparent) = ClipboardRenderPolicy.Resolve();
        var theme = LayoutRenderTheme.FromTheme(_theme, variant);
        (double Width, double Height) size = (Bounds.Width, Bounds.Height + (shown.OwnRuler ? 0 : SideViewRenderer.Top));
        return new((canvas, _) => SideViewRenderer.Draw(canvas, size, frame, theme, paper: !transparent), (float)size.Width, (float)size.Height, AnyThread: true);
    }

    // ── The mouse ────────────────────────────────────────────────────────────
    //
    // As on the layout: the wheel zooms about the pointer, the middle button pans, and the left button draws the magnifier's box while that is
    // armed. The left button pans the rest of the time, because there is nothing here to select. Resting on a thing names it.

    private const double Step = 1.15, LeastZoom = 1e-9, MostZoom = 1e5, LeastBox = 4;

    private bool Armed => Plan?.ZoomBoxArmed == true;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var button = e.GetCurrentPoint(this).Properties;
        Focus();
        Point(null);
        // The right button is the menu's.
        if (!button.IsLeftButtonPressed && !button.IsMiddleButtonPressed) return;
        var p = e.GetPosition(this);
        if (Armed && button.IsLeftButtonPressed) _box = (p, p);
        else _drag = p;
        e.Pointer.Capture(this);
        ShowCursor();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        ShowCursor();
        if (_box is { } box) { _box = (box.From, p); InvalidateVisual(); return; }
        if (Frame() is not { } f) return;
        if (_drag is { } from)
        {
            _drag = p;
            Pan(f, p.X - from.X, p.Y - from.Y);
            return;
        }
        Point(SideViewRenderer.HitTest(f, p.X, p.Y));
    }

    internal void Point(SidePiece? under)
    {
        if (ReferenceEquals(under, _under)) return;
        _under = under;
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_box is { } box)
        {
            _box = null;
            ZoomTo(new Rect(box.From, e.GetPosition(this)));
            // One shot, as on the layout.
            Plan?.DisarmZoomBox();
        }
        _drag = null;
        e.Pointer.Capture(null);
        ShowCursor();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        (_drag, _box) = (null, null);
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); Point(null); }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (e.Delta.Y != 0) Zoom(e.Delta.Y > 0 ? Step : 1 / Step, e.GetPosition(this));
        e.Handled = true;
    }

    /// <summary>The magnifier was armed or put away, from here or from the layout.</summary>
    internal void ShowCursor()
        => Cursor = new Cursor(_drag is not null ? StandardCursorType.Hand : Armed ? StandardCursorType.Cross : StandardCursorType.Arrow);

    // ── The keys, while it has the focus ─────────────────────────────────────

    /// <summary>Ctrl+C with the focus here: this picture, and not what is selected on the layout.</summary>
    public event Action? CopyRequested;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        bool ctrl = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        var middle = new Point(Bounds.Width / 2, Bounds.Height / 2);
        if (ctrl && e.Key == Key.C && (e.KeyModifiers & (KeyModifiers.Shift | KeyModifiers.Alt)) == 0) CopyRequested?.Invoke();
        else if (!ctrl && e.Key == Key.F) Fit();
        else if (!ctrl && e.Key == Key.Z) ToggleZoomBox();
        else if (e.Key == Key.Escape && Armed) { _box = null; Plan!.DisarmZoomBox(); InvalidateVisual(); }
        else if (ctrl && e.Key is Key.OemPlus or Key.Add) Zoom(Step, middle);
        else if (ctrl && e.Key is Key.OemMinus or Key.Subtract) Zoom(1 / Step, middle);
        else if (CanvasArrowPan.ScreenStep(e.Key, e.KeyModifiers) is { } step && Frame() is { } f) Pan(f, -step.Dx, -step.Dy);
        else return;
        e.Handled = true;
    }

    /// <summary>Arms the magnifier, for a box here or on the layout, or puts it away.</summary>
    internal void ToggleZoomBox()
    {
        if (Armed) Plan!.DisarmZoomBox(); else Plan?.ArmZoomBox();
    }

    // ── Pan and zoom ─────────────────────────────────────────────────────────

    private static double Below(SideViewFrame f) => f.OwnRuler ? SideViewRenderer.Top : 0;

    // By how far the picture moves on the screen.
    private void Pan(SideViewFrame f, double dx, double dy)
    {
        if (_cut is null) return;
        if (dy != 0) _up = (f.Up.PanY + dy / f.Up.Zoom, f.Up.Zoom);
        Along(f.Along with { PanX = f.Along.PanX - dx / f.Along.Zoom });
    }

    private void Zoom(double factor, Point about)
    {
        if (_cut is null || Frame() is not { } f || f.Along.Zoom * factor is < LeastZoom or > MostZoom) return;
        var up = f.Up.WithZoomAnchoredAt(f.Up.Zoom * factor, 0, about.Y - Below(f));
        _up = (up.PanY, up.Zoom);
        Along(f.Along.WithZoomAnchoredAt(f.Along.Zoom * factor, about.X - SideViewRenderer.Left, 0));
    }

    /// <summary>Frames a box drawn on the screen: exactly, or, where heights are tied to lengths, all of it and what is beside it.</summary>
    internal void ZoomTo(Rect box)
    {
        InvalidateVisual();
        if (_cut is null || Frame() is not { } f || box.Width < LeastBox || box.Height < LeastBox) return;
        double x0 = f.Along.ScreenToWorldX(box.Left - SideViewRenderer.Left), x1 = f.Along.ScreenToWorldX(box.Right - SideViewRenderer.Left);
        double y0 = f.Up.ScreenToWorldY(box.Bottom - Below(f)), y1 = f.Up.ScreenToWorldY(box.Top - Below(f));
        double along = f.Along.Width / (x1 - x0), up = f.Up.Height / (y1 - y0);
        if (Vm!.SideHeightScale.Times is { } times) { along = Math.Min(along, up / times); up = along * times; }
        along = Math.Clamp(along, LeastZoom, MostZoom);
        _up = ((y0 + y1 - f.Up.Height / up) / 2, up);
        Along(f.Along with { Zoom = along, PanX = (x0 + x1 - f.Along.Width / along) / 2 });
    }

    private void Along(LayoutViewport along)
    {
        if (LinedUp && Plan is { } plan)
        {
            // The layout zooms about the cut, so the line stays where it is on the screen.
            var now = plan.CurrentViewport;
            double at = now.WorldToScreenY(_cut!.Value.From.Y * Vm!.Model.DbuPerMicron * 1e6);
            plan.SetViewport(now.WithZoomAnchoredAt(along.Zoom, 0, at) with { PanX = along.PanX });
        }
        else _own = along;
        InvalidateVisual();
        ViewMoved?.Invoke();
    }
}
