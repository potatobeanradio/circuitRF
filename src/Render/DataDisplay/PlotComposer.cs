// ================================================================
//  PlotComposer.cs  —  laying several plots, their axis label strips and
//  their marker info boxes onto one page, and drawing them
//
//  RND-4 (brief-render-4-data-display.md R-rnd4-2 / R-rnd4-6). Every
//  number here was `PlotExporter.RenderContainersToCanvas`'s, and the
//  arithmetic is unchanged on purpose: it is what makes a marker info
//  box the user DRAGGED land in the exported page exactly where it sits
//  on screen, at any zoom, any aspect and even when the box was dragged
//  outside the plot area. R-rnd4-6 asks for the page to become a
//  parameter and for nothing else about the composition to move.
//
//  WHAT CHANGED IS THE INPUT, NOT THE MATH. The exporter read a
//  `PlotContainerViewModel` and a `MarkerInfoBoxViewModel`; this reads
//  `PlacedPlot` and `PlacedMarkerBox`, which are the same six numbers
//  with no view model behind them. src/Ui fills them from its containers,
//  src/Cli fills them from a `.cdd`, and there is one composition rather
//  than two that agree by inspection.
//
//  THE COORDINATES ARE SCREEN (VIEW) PIXELS, i.e. logical × zoom + pan,
//  which is what the exporter always used. Zoom cancels: the bounding box
//  scales with it, `S` scales inversely, and every product is
//  zoom-invariant — which is why an export looks the same whatever the
//  canvas is zoomed to. A caller with no canvas (the CLI) passes logical
//  coordinates, which is zoom = 1 and pan = 0.
// ================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using SkiaSharp;

namespace CircuitRF.Render.DataDisplay;

/// <summary>The page a composition is laid out on, in points at 72 dpi.</summary>
/// <remarks>
/// <see cref="Letter"/> — 792 × 612 with 36 pt margins — is the size the Data Display's Export and
/// Copy have always written, and is the default everywhere so an unadorned export is byte-identical
/// to what it was before the page became a parameter.
/// </remarks>
public readonly record struct PagePlacement(float Width, float Height, float Margin)
{
    public static PagePlacement Letter { get; } = new(792f, 612f, 36f);

    public float UsableWidth  => Width  - 2f * Margin;
    public float UsableHeight => Height - 2f * Margin;
}

/// <summary>One trace's Y-axis label strip, as the composition needs it.</summary>
/// <param name="AutoLabel">
/// <b>The plot-level MINIMAL label</b> (<see cref="TraceLabeler.ComputeMinimalLabels"/>) — what the
/// window's own strip shows. Null falls back to the trace's own description, which is what every
/// caller written before this passed.
///
/// <para><b>It is here because the headless strip did not have it, and the two diverged.</b> RND-4's
/// rule is that a headless render produces what the window produces; the strip text did not, because
/// the window read its AutoLabel and the composer read <see cref="Trace.Description"/> — which for a
/// cube trace is <c>Expression ?? CubeName</c> and nothing else. Two cuts of one pattern, differing
/// only in their pinned φ, therefore printed the SAME strip ("farfield.U" twice) in every exported
/// and CLI-drawn picture while the window told them apart correctly.</para>
/// </param>
public sealed record PlacedLabelStrip(Trace Trace, string? CustomLabel, bool ShowFilePrefix,
                                      string? AutoLabel = null);

/// <summary>One marker info box, positioned in the same screen space as the plots.</summary>
public sealed record PlacedMarkerBox(
    Marker                Marker,
    Trace                 Trace,
    FreqUnit              FreqUnit,
    double                ViewLeft,
    double                ViewTop,
    double                BoxWidth,
    double                BoxHeight,
    IReadOnlyList<Trace>? PlotTraces);

/// <summary>
/// One plot's placement on the canvas — everything <c>PlotContainerViewModel</c> exposed to the
/// exporter and nothing else.
/// </summary>
/// <summary>A floating legend (<see cref="LegendPlacement.Floating"/>), positioned in the same screen space as the plots.
/// <paramref name="Lw"/> is its plot canvas's line-width unit in LOGICAL units, which its text is measured at.</summary>
public sealed record PlacedLegend(double ViewLeft, double ViewTop, double BoxWidth, double BoxHeight, double Lw);

public sealed record PlacedMarkerTable(double ViewLeft, double ViewTop, double BoxWidth, double BoxHeight);

public sealed class PlacedPlot
{
    public required Plot   Plot         { get; init; }
    public required double ViewLeft     { get; init; }
    public required double ViewTop      { get; init; }
    public required double ViewWidth    { get; init; }
    public required double ViewHeight   { get; init; }

    /// <summary>
    /// The container's LOGICAL width — the denominator of a Table plot's own zoom factor, which is
    /// the ratio of drawn width to authored width. Not <see cref="ViewWidth"/>: that carries the
    /// canvas zoom, and the ratio must not.
    /// </summary>
    public required double LogicalWidth { get; init; }

    /// <summary>Screen width of ONE label strip (zero when there are none).</summary>
    public double LabelStripViewWidth { get; init; }

    public IReadOnlyList<PlacedLabelStrip> LeftLabelStrips  { get; init; } = Array.Empty<PlacedLabelStrip>();
    public IReadOnlyList<PlacedLabelStrip> RightLabelStrips { get; init; } = Array.Empty<PlacedLabelStrip>();
    public IReadOnlyList<PlacedMarkerBox>  MarkerBoxes      { get; init; } = Array.Empty<PlacedMarkerBox>();

    /// <summary>This plot's legend when it floats on the canvas; null when it is docked in the plot or off.</summary>
    public PlacedLegend?                   Legend           { get; init; }
    public PlacedMarkerTable?              MarkerTable      { get; init; }

    /// <summary>Only the floating parts this placement carries — its legend, marker table and marker boxes — are drawn
    /// and measured, not the plot: parts selected and copied without their plot.</summary>
    public bool PartsOnly { get; init; }

    /// <summary>Whether a trace label carries its source's name — the library-count heuristic, already resolved.</summary>
    public bool ShowFilePrefix   { get; init; }
    public bool AlwaysShowSource { get; init; }

    /// <summary>A trace's source alias, when the display has one. Null means "no aliases".</summary>
    public Func<Trace, string?>? AliasFor { get; init; }

    /// <summary>
    /// Transient chrome this plot draws above its traces — the Smith Chart's grippers, its arrowheads
    /// and its load labels.
    /// </summary>
    /// <remarks>
    /// <b>On the PLACEMENT and not on the <see cref="Plot"/>, because it is not data</b>: it is what a
    /// host chose to draw over this plot, and a copy is a picture OF what the host drew. Without it
    /// here, an overlay that a <c>PlotControl</c> draws on every frame is silently absent from every
    /// export — the picture is still produced, it still looks correct, and the arrowheads and the
    /// frequency labels the user copied it for are gone. That is the same failure shape railRF's own
    /// copy gate was written for (an overlay nobody added to the list).
    ///
    /// <para><b>A delegate rather than the control's <c>IPlotOverlay</c></b>: that interface lives
    /// above the firewall with the rest of the input seam, and drawing needs only its draw half. The
    /// canvas and the transform are ARGUMENTS of the frame — <c>ContourRenderer</c> once drew every
    /// contour on every Smith plot to the first target it had been handed.</para>
    /// </remarks>
    public Action<SKCanvas, TransformSet, RenderTheme>? Overlay { get; init; }
}

public static class PlotComposer
{
    /// <summary>
    /// The common bounding box of everything <see cref="Render"/> would draw — plots with their label strips, floating
    /// legends, marker tables and boxes, annotations and controls — in display screen pixels; null when there is nothing.
    /// </summary>
    public static (double L, double T, double R, double B)? ContentBounds(
        IReadOnlyList<PlacedPlot> plots,
        IReadOnlyList<CanvasAnnotation>? annotations = null,
        double annotationZoom = 1, double annotationOffsetX = 0, double annotationOffsetY = 0,
        IReadOnlyList<DisplayControl>? controls = null)
    {

        double bndL = double.PositiveInfinity;
        double bndT = double.PositiveInfinity;
        double bndR = double.NegativeInfinity;
        double bndB = double.NegativeInfinity;

        void Include(double left, double top, double width, double height)
        {
            bndL = Math.Min(bndL, left);
            bndT = Math.Min(bndT, top);
            bndR = Math.Max(bndR, left + width);
            bndB = Math.Max(bndB, top + height);
        }

        foreach (var c in plots)
        {
            if (c.PartsOnly)
            {
                if (c.Legend is { } lgOnly) Include(lgOnly.ViewLeft, lgOnly.ViewTop, lgOnly.BoxWidth, lgOnly.BoxHeight);
                if (c.MarkerTable is { } tableOnly) Include(tableOnly.ViewLeft, tableOnly.ViewTop, tableOnly.BoxWidth, tableOnly.BoxHeight);
                foreach (var boxOnly in c.MarkerBoxes) Include(boxOnly.ViewLeft, boxOnly.ViewTop, boxOnly.BoxWidth, boxOnly.BoxHeight);
                continue;
            }

            double sw     = c.LabelStripViewWidth;
            int    nLeft  = c.LeftLabelStrips.Count;
            int    nRight = c.RightLabelStrips.Count;

            // THE STRIPS SIT AGAINST THE CHART, NOT AGAINST THE CANVAS — see
            // PlotCanvasGeometry.ChartInset, and the loop below that draws them. Measured here too,
            // or a wide Smith container would reserve page margin for strips that are drawn well
            // inside it and the composed picture would sit off-centre.
            double inset = PlotCanvasGeometry.ChartInset(c.Plot, c.ViewWidth, c.ViewHeight)
                         - PlotCanvasGeometry.StripGap(sw);

            bndL = Math.Min(bndL, c.ViewLeft + inset - nLeft  * sw);
            bndT = Math.Min(bndT, c.ViewTop);
            bndR = Math.Max(bndR, c.ViewLeft + c.ViewWidth - inset + nRight * sw);
            bndB = Math.Max(bndB, c.ViewTop  + c.ViewHeight);

            // The canvas itself is content whatever the strips do: a plot with no strip at all, or
            // one whose strips fit inside the inset, must still contribute its own rectangle.
            bndL = Math.Min(bndL, c.ViewLeft);
            bndR = Math.Max(bndR, c.ViewLeft + c.ViewWidth);

            if (c.Legend is { } lg)
            {
                bndL = Math.Min(bndL, lg.ViewLeft);
                bndT = Math.Min(bndT, lg.ViewTop);
                bndR = Math.Max(bndR, lg.ViewLeft + lg.BoxWidth);
                bndB = Math.Max(bndB, lg.ViewTop  + lg.BoxHeight);
            }

            if (c.MarkerTable is { } table)
            {
                bndL = Math.Min(bndL, table.ViewLeft);
                bndT = Math.Min(bndT, table.ViewTop);
                bndR = Math.Max(bndR, table.ViewLeft + table.BoxWidth);
                bndB = Math.Max(bndB, table.ViewTop + table.BoxHeight);
            }

            foreach (var box in c.MarkerBoxes)
            {
                bndL = Math.Min(bndL, box.ViewLeft);
                bndT = Math.Min(bndT, box.ViewTop);
                bndR = Math.Max(bndR, box.ViewLeft + box.BoxWidth);
                bndB = Math.Max(bndB, box.ViewTop  + box.BoxHeight);
            }
        }

        if (annotations is not null)
            foreach (var annotation in annotations)
            {
                var bounds = AnnotationRenderer.Bounds(annotation);
                bndL = Math.Min(bndL, bounds.Left * annotationZoom + annotationOffsetX);
                bndT = Math.Min(bndT, bounds.Top * annotationZoom + annotationOffsetY);
                bndR = Math.Max(bndR, bounds.Right * annotationZoom + annotationOffsetX);
                bndB = Math.Max(bndB, bounds.Bottom * annotationZoom + annotationOffsetY);
            }

        // Display controls (brief-ddl-5 R-ddl5-6) are in the annotations' logical space, under the same zoom and pan.
        if (controls is not null)
            foreach (var control in controls)
            {
                bndL = Math.Min(bndL, control.Left * annotationZoom + annotationOffsetX);
                bndT = Math.Min(bndT, control.Top * annotationZoom + annotationOffsetY);
                bndR = Math.Max(bndR, (control.Left + control.Width) * annotationZoom + annotationOffsetX);
                bndB = Math.Max(bndB, (control.Top + control.Height) * annotationZoom + annotationOffsetY);
            }


        return double.IsInfinity(bndL) ? null : (bndL, bndT, bndR, bndB);
    }

    /// <summary>
    /// A page cropped to the content: the scale <paramref name="within"/> would draw it at, with only
    /// <paramref name="margin"/> around it — for a picture pasted into another application, where a whole page of
    /// empty space only has to be cropped away again.
    /// </summary>
    public static PagePlacement CroppedPage(
        IReadOnlyList<PlacedPlot> plots, PagePlacement within, float margin,
        IReadOnlyList<CanvasAnnotation>? annotations = null,
        double annotationZoom = 1, double annotationOffsetX = 0, double annotationOffsetY = 0,
        IReadOnlyList<DisplayControl>? controls = null)
    {
        if (ContentBounds(plots, annotations, annotationZoom, annotationOffsetX, annotationOffsetY, controls)
            is not { } content) return within;
        var (l, t, r, b) = content;
        if (r - l <= 0 || b - t <= 0) return within;
        float S = (float)Math.Min(within.UsableWidth / (r - l), within.UsableHeight / (b - t));
        return new PagePlacement(MathF.Ceiling((float)(r - l) * S + 2 * margin),
                                 MathF.Ceiling((float)(b - t) * S + 2 * margin), margin);
    }

    /// <summary>
    /// Draws every plot in <paramref name="plots"/> onto <paramref name="canvas"/>, scaled
    /// uniformly so their common bounding box — plots, label strips and marker info boxes together
    /// — fills the page's usable area and is centred on it.
    /// </summary>
    /// <remarks>
    /// The background is cleared here, from <paramref name="settings"/>, and the theme is put
    /// through the export override — both were the exporter's first two statements and both belong
    /// with the composition rather than with the caller, so the CLI cannot forget one.
    /// </remarks>
    public static void Render(
        SKCanvas                  canvas,
        IReadOnlyList<PlacedPlot> plots,
        RenderTheme               theme,
        AppSettings               settings,
        PagePlacement             page,
        IReadOnlyList<CanvasAnnotation>? annotations = null,
        double annotationZoom = 1, double annotationOffsetX = 0, double annotationOffsetY = 0,
        IReadOnlyList<DisplayControl>? controls = null)
    {
        float usableW = page.UsableWidth;
        float usableH = page.UsableHeight;
        float margin  = page.Margin;

        theme = settings.GetExportRenderTheme(theme);

        canvas.Clear(settings.ExportTransparentBackground
            ? SKColors.Transparent
            : theme.BackgroundColor);
        if (plots.Count == 0 && annotations is not { Count: > 0 } && controls is not { Count: > 0 }) return;

        // ---- Bounding box in DataDisplay screen-pixel space --------

        if (ContentBounds(plots, annotations, annotationZoom, annotationOffsetX, annotationOffsetY, controls)
            is not { } content) return;
        var (bndL, bndT, bndR, bndB) = content;

        double bndW = bndR - bndL;
        double bndH = bndB - bndT;

        float S    = (bndW > 0 && bndH > 0)
            ? (float)Math.Min(usableW / bndW, usableH / bndH)
            : 1f;
        float padX = (usableW - (float)bndW * S) / 2f;
        float padY = (usableH - (float)bndH * S) / 2f;

        // Panels under everything, then the plots, then every other control — the window's stacking, and within each
        // layer the saved order (DisplayControl.ZIndex).
        void DrawControls(bool panels)
        {
            if (controls is not { Count: > 0 }) return;
            var layer = controls.Where(c => c.IsPanel == panels).OrderBy(c => c.ZIndex).ToList();
            if (layer.Count == 0) return;
            canvas.Save();
            canvas.Translate(margin + padX + (float)(annotationOffsetX - bndL) * S,
                             margin + padY + (float)(annotationOffsetY - bndT) * S);
            canvas.Scale((float)annotationZoom * S);
            foreach (var control in layer)
                ControlRenderer.Draw(canvas, control, theme,
                    SKRect.Create((float)control.Left, (float)control.Top, (float)control.Width, (float)control.Height));
            canvas.Restore();
        }

        DrawControls(panels: true);

        // A plot's floating legend, marker table and marker boxes — over the plot, in the order the window stacks them.
        void DrawFloatingParts(PlacedPlot c)
        {
            var plot = c.Plot;
            if (c.Legend is { } legend)
            {
                canvas.Save();
                canvas.Translate(margin + padX + (float)(legend.ViewLeft - bndL) * S,
                                 margin + padY + (float)(legend.ViewTop  - bndT) * S);
                LegendRenderer.DrawFloating(canvas, (legend.BoxWidth * S, legend.BoxHeight * S), plot, legend.Lw, theme,
                    c.AliasFor, c.AlwaysShowSource, settings.MarkerBoxTransparentBackground);
                canvas.Restore();
            }

            if (c.MarkerTable is { } markerTable)
            {
                canvas.Save();
                canvas.Translate(margin + padX + (float)(markerTable.ViewLeft - bndL) * S,
                                 margin + padY + (float)(markerTable.ViewTop - bndT) * S);
                var rows = MarkerTable.Rows(plot, c.AlwaysShowSource);
                canvas.Scale((float)(markerTable.BoxWidth * S / MarkerTableRenderer.MeasureAll(rows).W));
                MarkerTableRenderer.Draw(canvas, rows, theme, showAll: true, card: plot.MarkerTableOnCard);
                canvas.Restore();
            }

            foreach (var box in c.MarkerBoxes)
            {
                float bx = margin + padX + (float)(box.ViewLeft - bndL) * S;
                float by = margin + padY + (float)(box.ViewTop  - bndT) * S;
                float bw = (float)box.BoxWidth  * S;
                float bh = (float)box.BoxHeight * S;

                canvas.Save();
                canvas.Translate(bx, by);
                MarkerRenderer.DrawInfoBox(
                    canvas, (bw, bh),
                    plot.ResolveMarker(box.Trace, box.Marker), box.Trace, box.FreqUnit,
                    theme, c.ShowFilePrefix,
                    transparentBackground: settings.MarkerBoxTransparentBackground,
                    plotTraces: box.PlotTraces);
                canvas.Restore();
            }
        }

        // ---- Draw each plot ----------------------------------------

        foreach (var c in plots)
        {
            if (c.PartsOnly) { DrawFloatingParts(c); continue; }
            var plot = c.Plot;

            double sw     = c.LabelStripViewWidth;
            int    nLeft  = c.LeftLabelStrips.Count;
            int    nRight = c.RightLabelStrips.Count;

            float plotX  = margin + padX + (float)(c.ViewLeft - bndL) * S;
            float plotY  = margin + padY + (float)(c.ViewTop  - bndT) * S;
            float plotW  = (float)c.ViewWidth  * S;
            float plotH  = (float)c.ViewHeight * S;
            float stripW = (float)sw * S;

            // The card, under the strips: over a Smith or Polar plot it reaches past the canvas to take them in.
            if (plot.Card && plotW > 2 && plotH > 2)
            {
                var (cl, cr) = PlotCanvasGeometry.CardSpan(plot, plotW, plotH, nLeft, nRight, stripW);
                CardStyle.Draw(canvas, theme, new SKRect(plotX + (float)cl, plotY, plotX + (float)cr, plotY + plotH),
                               PlotCanvasGeometry.CardRadius(plotW, plotH));
            }

            // Label strips (Smith / Polar only)
            if (nLeft + nRight > 0)
            {
                var   tf       = PlotRenderer.BuildTransforms(plot, (plotW, plotH));
                float ring     = (float)(SmithChartPaper.RingMargin(plot) * Math.Min(plotW, plotH));   // outside the rim rings
                float vpTop    = (float)(tf.Viewport.Y * plotH) - ring;
                float vpBottom = (float)((tf.Viewport.Y + tf.Viewport.Height) * plotH) + ring;
                float chartH   = vpBottom - vpTop;
                float chartY   = plotY + vpTop;

                // AGAINST THE DISC'S OWN EDGES. The strips already take their TOP and HEIGHT from the
                // viewport — because a label taller than the chart it names reads as belonging to
                // something else — and their left and right were the only two of the four still
                // measured from the canvas. On a container much wider than it is tall that put the
                // Y label a whole empty band away from the chart; PlotCanvasGeometry.ChartInset has
                // the owner report it comes from.
                float gap     = (float)PlotCanvasGeometry.StripGap(stripW);
                float vpLeft  = (float)(tf.Viewport.X * plotW) - gap - ring;
                float vpRight = (float)((tf.Viewport.X + tf.Viewport.Width) * plotW) + gap + ring;

                for (int i = 0; i < nLeft; i++)
                {
                    var s = c.LeftLabelStrips[i];
                    DrawAxisLabelStrip(canvas, plotX + vpLeft - (i + 1) * stripW, chartY,
                        stripW, chartH, s.Trace, false, theme, s.CustomLabel, s.ShowFilePrefix,
                        s.AutoLabel);
                }
                for (int i = 0; i < nRight; i++)
                {
                    var s = c.RightLabelStrips[i];
                    DrawAxisLabelStrip(canvas, plotX + vpRight + i * stripW, chartY,
                        stripW, chartH, s.Trace, true, theme, s.CustomLabel, s.ShowFilePrefix,
                        s.AutoLabel);
                }
            }

            // Main plot content
            float cTableZoom = (plot.PlotType == PlotType.Table)
                ? plotW / (float)c.LogicalWidth
                : 1f;

            canvas.Save();
            canvas.Translate(plotX, plotY);
            PlotRenderer.Draw(canvas, (plotW, plotH), plot, PlotDetail.Full, theme, c.ShowFilePrefix,
                zoomLevel: cTableZoom,
                aliasFor: c.AliasFor,
                alwaysShowSource: c.AlwaysShowSource,
                overlay: c.Overlay is { } ov ? (cv, tf) => ov(cv, tf, theme) : null,
                drawCard: false);
            canvas.Restore();

            DrawFloatingParts(c);
        }
        DrawControls(panels: false);
        if (annotations is not null)
        {
            canvas.Save();
            canvas.Translate(margin + padX + (float)(annotationOffsetX - bndL) * S,
                             margin + padY + (float)(annotationOffsetY - bndT) * S);
            canvas.Scale((float)annotationZoom * S);
            foreach (var annotation in annotations) AnnotationRenderer.Draw(canvas, annotation, theme.TextColor);
            canvas.Restore();
        }
    }

    // ---- Axis label strip (mirrors AxisLabelControl.LabelDrawOperation.Render) ----

    private static void DrawAxisLabelStrip(
        SKCanvas    canvas,
        float       x,
        float       y,
        float       w,
        float       h,
        Trace       trace,
        bool        isRight,
        RenderTheme theme,
        string?     customLabel,
        bool        showFilePrefix,
        string?     autoLabel)
    {
        float cap        = w * 0.85f;
        float fontSizePx = MathF.Min(MathF.Max(h * 0.04f, MathF.Min(6f, cap)), cap);

        bool    useCustom   = !string.IsNullOrEmpty(customLabel);
        string  displayText = useCustom ? customLabel!
                            : !string.IsNullOrEmpty(autoLabel) ? autoLabel!
                            : (showFilePrefix ? trace.Description : trace.ShortDescription);
        SKColor textColor   = useCustom ? theme.TextColor
                            : theme.ToSKColor(trace.Properties.LineColor);

        // Per-glyph DejaVu fallback — this is a TRACE label, so it carries whatever the group and
        // cube names carry, and IBM Plex does not cover all of it (U+25B8 "▸", the group separator,
        // is the one that reached a plot). Skia draws a missing glyph as a NOTDEF box.
        using var font     = new SKFont(SkiaFonts.PlexRegular, fontSizePx);
        using var fallback = new SKFont(SkiaFonts.DejaVuRegular, fontSizePx);
        using var paint = new SKPaint { Color = textColor, IsAntialias = true };

        string text   = displayText;
        float  maxLen = h - 12f;
        while (text.Length > 1 && RendererText.MeasureTextWithFallback(text, font, fallback) > maxLen)
            text = text[..^1];
        if (text.Length < displayText.Length)
            text = text.TrimEnd() + "…";

        float tw = RendererText.MeasureTextWithFallback(text, font, fallback);
        float cx = x + w / 2f;
        float cy = y + h / 2f;

        canvas.Save();
        canvas.Translate(cx, cy);
        canvas.RotateDegrees(isRight ? 90f : -90f);
        RendererText.DrawLeftTextWithFallback(
            canvas, text, -tw / 2f, font.Size * 0.35f, font, fallback, paint);
        canvas.Restore();
    }
}
