using Avalonia;
using Avalonia.Controls;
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

    static LineCrossSectionCanvas() =>
        AffectsRender<LineCrossSectionCanvas>(SectionProperty, UnitNameProperty, UnitMetresProperty, FieldProperty, FieldInDbProperty, FieldArrowsProperty);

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

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 2 || bounds.Height <= 2 || Section is not { } section) return;
        context.Custom(new DrawOp(bounds, section,
            new LineCrossSectionRenderOptions(ActualThemeVariant == ThemeVariant.Dark, UnitName, UnitMetres, Field,
                WindowCapture.Recording is { IsBitmap: false } capture ? capture.FieldBands : null, FieldInDb, FieldArrows)));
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
