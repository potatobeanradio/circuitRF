using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Styling;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Mom.LineSolver;
using CircuitRF.Render;
using SkiaSharp;

namespace CircuitRF.Ui.Controls;

/// <summary>
/// Thin Avalonia control that hosts <see cref="LineCrossSectionRenderer"/> via an
/// <see cref="ICustomDrawOperation"/>. All drawing logic lives in <c>CircuitRF.Render</c> below
/// the UI firewall.
/// </summary>
public sealed class LineCrossSectionCanvas : Control
{
    public static readonly StyledProperty<LineStructureKind> StructureKindProperty =
        AvaloniaProperty.Register<LineCrossSectionCanvas, LineStructureKind>(
            nameof(StructureKind), LineStructureKind.CoatedMicrostrip);

    public static readonly StyledProperty<LineStructureParameters?> ParametersProperty =
        AvaloniaProperty.Register<LineCrossSectionCanvas, LineStructureParameters?>(nameof(Parameters));

    public static readonly StyledProperty<CrossSectionProblem?> ProblemProperty =
        AvaloniaProperty.Register<LineCrossSectionCanvas, CrossSectionProblem?>(nameof(Problem));

    public static readonly StyledProperty<CrossSectionUnit> DisplayUnitProperty =
        AvaloniaProperty.Register<LineCrossSectionCanvas, CrossSectionUnit>(
            nameof(DisplayUnit), CrossSectionUnit.Microns);

    public static readonly StyledProperty<bool> ShowDimensionsProperty =
        AvaloniaProperty.Register<LineCrossSectionCanvas, bool>(nameof(ShowDimensions), true);

    public static readonly StyledProperty<bool> ShowMeshProperty =
        AvaloniaProperty.Register<LineCrossSectionCanvas, bool>(nameof(ShowMesh), false);

    public static readonly StyledProperty<IReadOnlyList<EmSegment>?> PreviewSegmentsProperty =
        AvaloniaProperty.Register<LineCrossSectionCanvas, IReadOnlyList<EmSegment>?>(nameof(PreviewSegments));

    public static readonly StyledProperty<double?> SolvedZOhmsProperty =
        AvaloniaProperty.Register<LineCrossSectionCanvas, double?>(nameof(SolvedZOhms));

    public static readonly StyledProperty<double?> SolvedEeffProperty =
        AvaloniaProperty.Register<LineCrossSectionCanvas, double?>(nameof(SolvedEeff));

    public static readonly StyledProperty<CrossSectionFieldMap?> FieldMapProperty =
        AvaloniaProperty.Register<LineCrossSectionCanvas, CrossSectionFieldMap?>(nameof(FieldMap));

    public static readonly StyledProperty<bool> FieldIsPotentialProperty =
        AvaloniaProperty.Register<LineCrossSectionCanvas, bool>(nameof(FieldIsPotential));

    static LineCrossSectionCanvas()
    {
        AffectsRender<LineCrossSectionCanvas>(
            StructureKindProperty,
            ParametersProperty,
            ProblemProperty,
            DisplayUnitProperty,
            ShowDimensionsProperty,
            ShowMeshProperty,
            PreviewSegmentsProperty,
            SolvedZOhmsProperty,
            SolvedEeffProperty,
            FieldMapProperty,
            FieldIsPotentialProperty);
    }

    public LineCrossSectionCanvas()
    {
        ClipToBounds = true;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    public LineStructureKind StructureKind
    {
        get => GetValue(StructureKindProperty);
        set => SetValue(StructureKindProperty, value);
    }

    public LineStructureParameters? Parameters
    {
        get => GetValue(ParametersProperty);
        set => SetValue(ParametersProperty, value);
    }

    public CrossSectionProblem? Problem
    {
        get => GetValue(ProblemProperty);
        set => SetValue(ProblemProperty, value);
    }

    public CrossSectionUnit DisplayUnit
    {
        get => GetValue(DisplayUnitProperty);
        set => SetValue(DisplayUnitProperty, value);
    }

    public bool ShowDimensions
    {
        get => GetValue(ShowDimensionsProperty);
        set => SetValue(ShowDimensionsProperty, value);
    }

    public bool ShowMesh
    {
        get => GetValue(ShowMeshProperty);
        set => SetValue(ShowMeshProperty, value);
    }

    public IReadOnlyList<EmSegment>? PreviewSegments
    {
        get => GetValue(PreviewSegmentsProperty);
        set => SetValue(PreviewSegmentsProperty, value);
    }

    public double? SolvedZOhms
    {
        get => GetValue(SolvedZOhmsProperty);
        set => SetValue(SolvedZOhmsProperty, value);
    }

    public double? SolvedEeff
    {
        get => GetValue(SolvedEeffProperty);
        set => SetValue(SolvedEeffProperty, value);
    }

    public CrossSectionFieldMap? FieldMap
    {
        get => GetValue(FieldMapProperty);
        set => SetValue(FieldMapProperty, value);
    }

    public bool FieldIsPotential
    {
        get => GetValue(FieldIsPotentialProperty);
        set => SetValue(FieldIsPotentialProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 2 || bounds.Height <= 2) return;

        var p = Parameters ?? LineStructureCatalog.DefaultParameters(StructureKind);
        var prob = Problem ?? LineStructureCatalog.BuildProblem(StructureKind, p);
        var opts = new LineCrossSectionRenderOptions(
            IsDark: ActualThemeVariant == ThemeVariant.Dark,
            Unit: DisplayUnit,
            ShowDimensions: ShowDimensions,
            ShowMesh: ShowMesh,
            PreviewSegments: PreviewSegments,
            SolvedZOhms: SolvedZOhms,
            SolvedEeff: SolvedEeff,
            Field: FieldMap,
            FieldIsPotential: FieldIsPotential);

        context.Custom(new DrawOp(bounds, StructureKind, p, prob, opts));
    }

    private sealed class DrawOp(
        Rect bounds,
        LineStructureKind kind,
        LineStructureParameters parameters,
        CrossSectionProblem problem,
        LineCrossSectionRenderOptions options) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;
        public void Dispose() { }
        public bool Equals(ICustomDrawOperation? other) => false;
        public bool HitTest(Point p) => bounds.Contains(p);

        public void Render(ImmediateDrawingContext context)
        {
            var leaseFeature = context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) as ISkiaSharpApiLeaseFeature;
            if (leaseFeature is null) return;
            using var lease = leaseFeature.Lease();
            var canvas = lease.SkCanvas;
            LineCrossSectionRenderer.Draw(
                canvas,
                new SKRect(0, 0, (float)bounds.Width, (float)bounds.Height),
                kind,
                parameters,
                problem,
                options);
        }
    }
}
