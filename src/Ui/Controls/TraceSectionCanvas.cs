using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Styling;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Render;
using CircuitRF.Ui.Capture;
using CircuitRF.Ui.Layout;
using CircuitRF.Ui.Theming;
using SkiaSharp;

namespace CircuitRF.Ui.Controls;

/// <summary>
/// The cross-section of a trace, under the layout: its dimensions, or its field. The mouse and the keys do what they do on the side view and
/// the layout, and the magnifier is theirs. What is zoomed in on stays while the cuts along one trace are stepped through.
/// </summary>
public sealed class TraceSectionCanvas : Control
{
    private LineDrawingView? _view;   // what is in sight; null fits the section
    private Point? _drag;
    private (Point From, Point To)? _box;
    private LayoutEditorViewModel? _vm;

    public LayoutCanvas? Plan { get; set; }

    public TraceSectionCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        SizeChanged += (_, _) => Ask(200);
    }

    private TraceCutViewModel? Cut => _vm?.TraceCut;
    private LineCrossSection? Section => Cut?.Section?.Drawing;

    internal void Follow(LayoutEditorViewModel? vm)
    {
        if (_vm is not null) _vm.TraceCut.PropertyChanged -= OnChanged;
        (_vm, _view) = (vm, null);
        if (vm is not null) vm.TraceCut.PropertyChanged += OnChanged;
        Ask(0);
        InvalidateVisual();
    }

    private void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TraceCutViewModel.Section) or nameof(TraceCutViewModel.Shown)) Ask(0);
        if (e.PropertyName is nameof(TraceCutViewModel.Section) or nameof(TraceCutViewModel.Shown) or nameof(TraceCutViewModel.Field)
            or nameof(TraceCutViewModel.FieldArrows) or nameof(TraceCutViewModel.FieldInDb)) InvalidateVisual();
    }

    private bool ForField => Cut is { ShowsDimensions: false };

    private LineDrawingFrame? Frame => Section is { } s && Bounds.Width > 4 && Bounds.Height > 4
        ? LineCrossSectionRenderer.FrameOf(new SKRect(0, 0, (float)Bounds.Width, (float)Bounds.Height), s, ForField, _view,
            LayoutUnits.Suffix(_vm!.DisplayUnit), LayoutUnits.Metres(_vm.DisplayUnit)) : null;

    private void Ask(int wait)
    {
        if (ForField && IsEffectivelyVisible && Frame is { } f) Cut!.WantField(f.Seen, f.Plot.Width, f.Plot.Height, wait);
    }

    /// <summary>It has come into sight, with a field to show perhaps.</summary>
    internal void Open() { Ask(0); InvalidateVisual(); }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var all = new Rect(Bounds.Size);
        context.FillRectangle(Brushes.Transparent, all);   // the pointer is caught all over it
        if (Section is not { } section || Frame is not { } frame) return;
        var options = Options(ActualThemeVariant == ThemeVariant.Dark) with { Frame = frame, FieldBands = WindowCapture.Recording is { IsBitmap: false } c ? c.FieldBands : null };
        context.Custom(new Drawing(all, section, options));
        if (_box is not { } box) return;
        var ink = Color.Parse("#1E88E5");
        context.DrawRectangle(new SolidColorBrush(ink, 0.12), new Pen(new SolidColorBrush(ink)), new Rect(box.From, box.To));
    }

    private LineCrossSectionRenderOptions Options(bool dark)
    {
        // Dimensions stay until the field is solved
        var unit = _vm!.DisplayUnit;
        return new(dark, LayoutUnits.Suffix(unit), LayoutUnits.Metres(unit), ForField ? Cut!.Field : null, FieldInDb: Cut!.FieldInDb, FieldArrows: Cut.FieldArrows);
    }

    private sealed class Drawing(Rect bounds, LineCrossSection section, LineCrossSectionRenderOptions options) : ICustomDrawOperation
    {
        public bool Equals(ICustomDrawOperation? other) => false;
        public Rect Bounds => bounds;
        public bool HitTest(Point p) => bounds.Contains(p);

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
            using var lease = feature.Lease();
            LineCrossSectionRenderer.Draw(lease.SkCanvas, new SKRect(0, 0, (float)bounds.Width, (float)bounds.Height), section, options);
        }

        public void Dispose() { }
    }

    /// <summary>The picture once the field asked for is in it, which a copy made right after E or H, or a zoom, would miss.</summary>
    internal async Task<CopiedPicture?> PictureAsync()
    {
        Ask(0);
        while (ForField && Cut!.Mapping is { IsCompleted: false } solving) await solving;
        return Picture();
    }

    /// <summary>The picture to copy or export, as Settings say; null when there is none.</summary>
    internal CopiedPicture? Picture()
    {
        if (Section is not { } section || Frame is not { } frame) return null;
        var (variant, transparent) = ClipboardRenderPolicy.Resolve();
        var options = Options(variant == ColorVariant.Dark) with { Frame = frame };
        var (width, height) = ((float)Bounds.Width, (float)Bounds.Height);
        return new((canvas, bands) =>
        {
            if (!transparent) canvas.Clear(LineCrossSectionRenderer.Paper(options.IsDark));
            LineCrossSectionRenderer.Draw(canvas, new SKRect(0, 0, width, height), section, options with { FieldBands = bands });
        }, width, height, AnyThread: true);
    }

    // ── the mouse ───────────────────────────────────────────────────────────────────────────────

    private const double Step = 1.15, LeastBox = 4;
    private bool Armed => Plan?.ZoomBoxArmed == true;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var button = e.GetCurrentPoint(this).Properties;
        Focus();
        if (!button.IsLeftButtonPressed && !button.IsMiddleButtonPressed) return;
        var p = e.GetPosition(this);
        if (Armed && button.IsLeftButtonPressed) _box = (p, p); else _drag = p;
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
        if (_drag is not { } from) return;
        _drag = p;
        Pan(p.X - from.X, p.Y - from.Y);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_box is { } box)
        {
            _box = null;
            ZoomTo(new Rect(box.From, e.GetPosition(this)));
            Plan?.DisarmZoomBox();   // one shot, as on the layout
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

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (e.Delta.Y != 0) Zoom(e.Delta.Y > 0 ? Step : 1 / Step, e.GetPosition(this));
        e.Handled = true;
    }

    internal void ShowCursor()
        => Cursor = new Cursor(_drag is not null ? StandardCursorType.Hand : Armed ? StandardCursorType.Cross : StandardCursorType.Arrow);

    // ── the keys, while it has the focus ────────────────────────────────────────────────────────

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
        else if (CanvasArrowPan.ScreenStep(e.Key, e.KeyModifiers) is { } step) Pan(-step.Dx, -step.Dy);
        else return;
        e.Handled = true;
    }

    internal void ToggleZoomBox()
    {
        if (Armed) Plan!.DisarmZoomBox(); else Plan?.ArmZoomBox();
    }

    // ── pan and zoom ────────────────────────────────────────────────────────────────────────────

    internal void Fit() => See(null);

    /// <summary><see cref="Fit"/> would move something.</summary>
    internal bool CanFit => Section is not null && _view is not null;

    /// <summary>Raised when it was panned or zoomed, or fitted.</summary>
    internal event Action? ViewMoved;

    private void See(LineDrawingView? view)
    {
        _view = view;
        Ask(200);
        InvalidateVisual();
        ViewMoved?.Invoke();
    }

    private void Pan(double dx, double dy)
    {
        if (Frame is not { } f || Section is not { } s) return;
        var (v, all) = (f.Seen, LineCrossSectionRenderer.ViewOf(s));
        double x = -dx / f.ScaleX, y = dy / f.ScaleY;
        // Some of the section stays in sight
        x = Math.Clamp((v.XMin + v.XMax) / 2 + x, all.XMin, all.XMax) - (v.XMin + v.XMax) / 2;
        y = Math.Clamp((v.YMin + v.YMax) / 2 + y, all.YMin, all.YMax) - (v.YMin + v.YMax) / 2;
        See(new(v.XMin + x, v.XMax + x, v.YMin + y, v.YMax + y));
    }

    internal void Zoom(double factor, Point about)
    {
        if (Frame is not { } f || Section is not { } s) return;
        var (v, all) = (f.Seen, LineCrossSectionRenderer.ViewOf(s));
        double wide = (v.XMax - v.XMin) / factor;
        // Out to a little more than all of it, where the copper that was solved ends; in to a thousandth
        if (factor < 1 && v.XMax - v.XMin >= 1.5 * (all.XMax - all.XMin) && v.YMax - v.YMin >= 1.5 * (all.YMax - all.YMin) || wide < 1e-3 * (all.XMax - all.XMin)) return;
        double x = f.CentreX + (about.X - f.AtX) / f.ScaleX, y = f.CentreY - (about.Y - f.AtY) / f.ScaleY;
        See(new(x - (x - v.XMin) / factor, x + (v.XMax - x) / factor, y - (y - v.YMin) / factor, y + (v.YMax - y) / factor));
    }

    internal void ZoomTo(Rect box)
    {
        InvalidateVisual();
        if (Frame is not { } f || box.Width < LeastBox || box.Height < LeastBox) return;
        See(new(f.CentreX + (box.Left - f.AtX) / f.ScaleX, f.CentreX + (box.Right - f.AtX) / f.ScaleX,
                f.CentreY - (box.Bottom - f.AtY) / f.ScaleY, f.CentreY - (box.Top - f.AtY) / f.ScaleY));
    }
}
