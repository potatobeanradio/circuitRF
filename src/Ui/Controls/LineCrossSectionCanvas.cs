using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Styling;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Engine.Mom.LineSolver;
using CircuitRF.Render;
using CircuitRF.Ui.Capture;
using SkiaSharp;

namespace CircuitRF.Ui.Controls;

/// <summary>What a drag on the drawing changes.</summary>
public interface ILineDrag
{
    /// <summary>The dimensions <paramref name="grip"/> sets, as they stand.</summary>
    string Label(CrossSectionGrip grip);

    void Begin(CrossSectionGrip grip);

    /// <summary>The mouse is this far, in metres, from where the drag began.</summary>
    void Move(double dx, double dy);

    /// <summary>The mouse was let go, or the drag given up.</summary>
    void End(bool cancel);
}

/// <summary>Hosts <see cref="LineCrossSectionRenderer"/>, which draws in <c>CircuitRF.Render</c>, below the UI firewall.</summary>
public sealed class LineCrossSectionCanvas : Control
{
    public static readonly StyledProperty<LineCrossSection?> SectionProperty =
        AvaloniaProperty.Register<LineCrossSectionCanvas, LineCrossSection?>(nameof(Section));

    /// <summary>The unit the dimensions are written in, and what one of it is in metres.</summary>
    public static readonly StyledProperty<string> UnitNameProperty =
        AvaloniaProperty.Register<LineCrossSectionCanvas, string>(nameof(UnitName), "mm");
    public static readonly StyledProperty<double> UnitMetresProperty =
        AvaloniaProperty.Register<LineCrossSectionCanvas, double>(nameof(UnitMetres), 1e-3);

    /// <summary>The field to draw in place of the dimensions, or null.</summary>
    public static readonly StyledProperty<CrossSectionFieldMap?> FieldProperty =
        AvaloniaProperty.Register<LineCrossSectionCanvas, CrossSectionFieldMap?>(nameof(Field));

    /// <summary>The field coloured in dB.</summary>
    public static readonly StyledProperty<bool> FieldInDbProperty =
        AvaloniaProperty.Register<LineCrossSectionCanvas, bool>(nameof(FieldInDb));

    /// <summary>The field's direction drawn over its colours.</summary>
    public static readonly StyledProperty<bool> FieldArrowsProperty =
        AvaloniaProperty.Register<LineCrossSectionCanvas, bool>(nameof(FieldArrows));

    /// <summary>What a drag changes; null while the drawing is only to be looked at.</summary>
    public static readonly StyledProperty<ILineDrag?> EditorProperty =
        AvaloniaProperty.Register<LineCrossSectionCanvas, ILineDrag?>(nameof(Editor));

    /// <summary>The scale stays as it is while the line changes.</summary>
    public static readonly StyledProperty<bool> HoldsViewProperty =
        AvaloniaProperty.Register<LineCrossSectionCanvas, bool>(nameof(HoldsView));

    static LineCrossSectionCanvas()
    {
        AffectsRender<LineCrossSectionCanvas>(SectionProperty, UnitNameProperty, UnitMetresProperty, FieldProperty, FieldInDbProperty, FieldArrowsProperty, EditorProperty);
        FocusableProperty.OverrideDefaultValue<LineCrossSectionCanvas>(true);
    }

    public LineCrossSectionCanvas()
    {
        ClipToBounds = true;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    public LineCrossSection? Section { get => GetValue(SectionProperty); set => SetValue(SectionProperty, value); }
    public string UnitName { get => GetValue(UnitNameProperty); set => SetValue(UnitNameProperty, value); }
    public double UnitMetres { get => GetValue(UnitMetresProperty); set => SetValue(UnitMetresProperty, value); }
    public CrossSectionFieldMap? Field { get => GetValue(FieldProperty); set => SetValue(FieldProperty, value); }
    public bool FieldInDb { get => GetValue(FieldInDbProperty); set => SetValue(FieldInDbProperty, value); }
    public bool FieldArrows { get => GetValue(FieldArrowsProperty); set => SetValue(FieldArrowsProperty, value); }

    public ILineDrag? Editor { get => GetValue(EditorProperty); set => SetValue(EditorProperty, value); }

    public bool HoldsView { get => GetValue(HoldsViewProperty); set => SetValue(HoldsViewProperty, value); }

    /// <summary>The colours a field is drawn in, for a picture made of shapes; null for a smooth one, or what the capture being recorded says.</summary>
    public int? FieldBands { get; init; }

    // ── dragging ────────────────────────────────────────────────────────────────────────────────

    private CrossSectionGrip? _hot;       // under the mouse, or held
    private int _held = -1;               // which of the section's grips is held: they are the same ones in the same order while it is dragged
    private Point _from;
    private LineDrawingView? _view;       // from the first press until the line is to be fitted again

    private LineDrawingFrame? Frame => Section is { } s && Bounds.Width > 4 && Bounds.Height > 4
        ? LineCrossSectionRenderer.FrameOf(new SKRect(0, 0, (float)Bounds.Width, (float)Bounds.Height), s, Field is not null, _view) : null;

    private CrossSectionGrip? At(Point p) => Editor is null || Section is not { } s || Frame is not { } frame ? null
        : LineCrossSectionRenderer.GripAt(s.Grips, frame, new((float)p.X, (float)p.Y));

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Editor is not { } editor || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Focus();   // a number half typed in a box counts first
        var at = e.GetPosition(this);
        if (At(at) is not { } grip) return;
        _view ??= LineCrossSectionRenderer.ViewOf(Section!);
        (_hot, _from, _held) = (grip, at, Section!.Grips.ToList().IndexOf(grip));
        editor.Begin(grip);
        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var at = e.GetPosition(this);
        if (_held < 0) { Hover(At(at)); return; }
        if (Frame is not { } frame || _hot is not { } grip) return;
        // Metal that goes both ways leaves an axis only on purpose
        double Meant(double pixels) => grip.Shape == CrossSectionGripShape.Pin || grip.Across is null || grip.Up is null ? pixels : Math.Sign(pixels) * Math.Max(Math.Abs(pixels) - 6, 0);
        double dx = Meant(at.X - _from.X) / frame.ScaleX, dy = Meant(_from.Y - at.Y) / frame.ScaleY;
        if (grip.Shape == CrossSectionGripShape.Round)
        {
            double Out(Point p) => Math.Sqrt(Math.Pow(p.X - frame.X(grip.X0), 2) + Math.Pow(p.Y - frame.Y(grip.Y0), 2)) / frame.ScaleX;
            dx = Out(at) - Out(_from);
        }
        Editor?.Move(dx, dy);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_held < 0) return;
        Drop(cancel: false);
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_held >= 0) Drop(cancel: false);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_held < 0) Hover(null);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key != Key.Escape || _held < 0) return;
        Drop(cancel: true);
        e.Handled = true;
    }

    private void Drop(bool cancel)
    {
        _held = -1;
        Editor?.End(cancel);
        LetGo(Field is null);
        Hover(null);
        InvalidateVisual();
    }

    private void LetGo(bool now)
    {
        if (!now || HoldsView || _held >= 0 || _view is null) return;
        _view = null;
        InvalidateVisual();
    }

    private void Hover(CrossSectionGrip? grip)
    {
        if (Equals(grip, _hot)) return;
        _hot = grip;
        Cursor = grip is null ? null : new Cursor(grip.Shape switch
        {
            CrossSectionGripShape.Edge => StandardCursorType.SizeWestEast,
            CrossSectionGripShape.Level => StandardCursorType.SizeNorthSouth,
            CrossSectionGripShape.Round => StandardCursorType.Hand,
            CrossSectionGripShape.Pin => StandardCursorType.SizeAll,
            _ => grip.Across is null ? StandardCursorType.SizeNorthSouth : grip.Up is null ? StandardCursorType.SizeWestEast : StandardCursorType.SizeAll,
        });
        InvalidateVisual();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // With a field, the line is fitted when the field over all of it arrives
        if (change.Property == FieldProperty || change.Property == SectionProperty && Field is null) LetGo(true);
        if (change.Property == HoldsViewProperty) LetGo(Field is null);
        if (change.Property == EditorProperty && change.NewValue is null)
        {
            if (_held >= 0) Drop(cancel: true);
            Hover(null);
        }
    }

    /// <summary>The grips as they are drawn: the one held where the line now has it.</summary>
    private LineDrawingEdit? Edit(LineCrossSection section)
    {
        if (Editor is not { } editor || WindowCapture.Recording is not null) return null;
        var hot = _held >= 0 && _held < section.Grips.Count ? section.Grips[_held] : _hot;
        return new(section.Grips, hot, hot is null ? null : editor.Label(hot));
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 2 || bounds.Height <= 2 || Section is not { } section) return;
        context.Custom(new DrawOp(bounds, section,
            new LineCrossSectionRenderOptions(ActualThemeVariant == ThemeVariant.Dark, UnitName, UnitMetres, Field,
                WindowCapture.Recording is { IsBitmap: false } capture ? capture.FieldBands : FieldBands, FieldInDb, FieldArrows, Frame, Edit(section))));
    }

    /// <summary>The drawing as shown, to copy or export: in the colours and on the background Copied Pictures asks for.</summary>
    public CopiedPicture? Picture()
    {
        if (Section is not { } section) return null;
        var (variant, transparent) = Theming.ClipboardRenderPolicy.Resolve();
        var (width, height) = ((float)Math.Max(Bounds.Width, 240), (float)Math.Max(Bounds.Height, 140));
        var options = new LineCrossSectionRenderOptions(variant == ColorVariant.Dark, UnitName, UnitMetres, Field, FieldInDb: FieldInDb, FieldArrows: FieldArrows);
        return new((canvas, bands) =>
        {
            if (!transparent) canvas.Clear(LineCrossSectionRenderer.Paper(options.IsDark));
            LineCrossSectionRenderer.Draw(canvas, new SKRect(0, 0, width, height), section, options with { FieldBands = bands });
        }, width, height, AnyThread: true);
    }

    private sealed class DrawOp(Rect bounds, LineCrossSection section, LineCrossSectionRenderOptions options) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;
        public void Dispose() { }
        public bool Equals(ICustomDrawOperation? other) => false;
        public bool HitTest(Point p) => bounds.Contains(p);

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature feature) return;
            using var lease = feature.Lease();
            LineCrossSectionRenderer.Draw(lease.SkCanvas, new SKRect(0, 0, (float)bounds.Width, (float)bounds.Height), section, options);
        }
    }
}
