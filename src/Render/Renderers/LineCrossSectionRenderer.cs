using System.Globalization;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Mom.LineSolver;
using SkiaSharp;

namespace CircuitRF.Render;

/// <summary>Display unit for dimension callouts drawn on the cross-section canvas.</summary>
public enum CrossSectionUnit
{
    Microns,
    Mils,
    Millimeters,
}

/// <summary>Rendering options for <see cref="LineCrossSectionRenderer"/>.</summary>
public sealed record LineCrossSectionRenderOptions(
    bool                     IsDark = false,
    CrossSectionUnit         Unit = CrossSectionUnit.Microns,
    bool                     ShowDimensions = true,
    bool                     ShowMesh = false,
    IReadOnlyList<EmSegment>? PreviewSegments = null,
    double?                  SolvedZOhms = null,
    double?                  SolvedEeff = null,
    CrossSectionFieldMap?    Field = null,
    bool                     FieldIsPotential = false);

/// <summary>
/// Framework-free Skia renderer for 2D PCB transmission-line cross sections. Lives below the UI
/// firewall in <c>CircuitRF.Render</c> so both the desktop Avalonia canvas and headless CLI/test
/// exports draw the exact same diagram.
/// </summary>
public static class LineCrossSectionRenderer
{
    private const double MicronsPerMil = 25.4;

    public static void Draw(
        SKCanvas                    canvas,
        SKRect                      bounds,
        LineStructureKind           kind,
        LineStructureParameters     parameters,
        CrossSectionProblem         problem,
        LineCrossSectionRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(problem);
        var opt = options ?? new LineCrossSectionRenderOptions();
        if (bounds.Width <= 4 || bounds.Height <= 4) return;

        var info = LineStructureCatalog.Info(kind);
        var pal = Palette.ForTheme(opt.IsDark);

        canvas.Save();
        canvas.ClipRect(bounds);

        // Background
        using (var bg = new SKPaint { Color = pal.Background, Style = SKPaintStyle.Fill })
            canvas.DrawRect(bounds, bg);

        // Compute world bounding box around signal conductors, ground planes, and solder mask.
        ComputeWorldBounds(kind, parameters, problem, out double xMin, out double xMax, out double yMin, out double yMax);

        // Margins hold the dimension lanes. They stay small enough that a short pane still
        // leaves the board tall enough to read, including the Er label inside each dielectric.
        bool dims = opt.ShowDimensions;
        bool coat = parameters.C1 > 1e-9 || parameters.C2 > 1e-9;
        float padLeft = dims ? 124f : 28f;
        // C2 sits to the right of T1, so the right margin holds both values.
        float padRight = dims ? 168f : 28f;
        if (opt.Field is not null) padRight += 36f;
        float padTop = dims ? 46f : 26f;
        float padBottom = dims ? 46f : 18f;
        FitPadding(bounds, ref padLeft, ref padRight, ref padTop, ref padBottom);
        var plot = new SKRect(
            bounds.Left + padLeft,
            bounds.Top + padTop,
            Math.Max(bounds.Left + padLeft + 20f, bounds.Right - padRight),
            Math.Max(bounds.Top + padTop + 20f, bounds.Bottom - padBottom));

        double wWorld = Math.Max(xMax - xMin, 1e-6);
        double hWorld = Math.Max(yMax - yMin, 1e-6);

        // Use uniform aspect when close, or mildly clamped anisotropic scaling so thin substrates
        // and wide traces remain clearly legible without distortion.
        double sx = plot.Width / wWorld;
        double sy = plot.Height / hWorld;
        double ratio = sy / sx;
        if (ratio > 2.6) sy = sx * 2.6;
        else if (ratio < 0.65) sx = sy / 0.65;

        double cxW = 0.5 * (xMin + xMax);
        double cyW = 0.5 * (yMin + yMax);
        float cxS = plot.MidX;
        float cyS = plot.MidY;

        float ToX(double x) => (float)(cxS + (x - cxW) * sx);
        float ToY(double y) => (float)(cyS - (y - cyW) * sy);

        float slabLeft = plot.Left;
        float slabRight = plot.Right;
        // With a field on, the colour and the metal share one rectangle. Otherwise the grounds,
        // which are drawn to the edge of the pane, run out past the heatmap.
        if (opt.Field is { } shown)
        {
            slabLeft = Math.Max(plot.Left, ToX(shown.XMin));
            slabRight = Math.Min(plot.Right, ToX(shown.XMax));
        }
        float planeThickPx = Math.Clamp((float)(parameters.T * sy * 0.65), 7f, 14f);

        // 1. Horizontal dielectric slabs (skip infinite air above the board).
        DrawDielectricSlabs(canvas, problem, slabLeft, slabRight, ToY, pal);

        // 2. Conformal dielectric polygons (e.g. solder mask).
        DrawDielectricPolygons(canvas, problem, slabLeft, slabRight, ToX, ToY, pal);

        // 2b. Solved field, drawn over the dielectrics and under the metal. The scale comes later,
        // after the conductors, so it is not painted behind them.
        if (opt.Field is { } field)
            DrawField(canvas, field, opt.FieldIsPotential, ToX, ToY, pal);

        // 3. Bottom and optional top ground reference planes.
        if (problem.BottomGround is not null)
        {
            float yG = ToY(problem.BottomGround.Y);
            DrawGroundPlane(canvas, new SKRect(slabLeft, yG, slabRight, yG + planeThickPx), "GND", pal);
        }
        if (problem.TopGround is not null)
        {
            float yG = ToY(problem.TopGround.Y);
            DrawGroundPlane(canvas, new SKRect(slabLeft, yG - planeThickPx, slabRight, yG), "GND", pal);
        }

        // 4. Coplanar ground conductors (V = 0).
        foreach (var gc in problem.GroundConductors)
            DrawConductorPolygon(canvas, gc.Outline, ToX, ToY, pal.CoplanarGroundFill, pal.CopperStroke, "GND", pal.OnMetalInk, clipLeft: slabLeft, clipRight: slabRight);

        // 5. Signal conductors (trapezoidal copper traces).
        for (int i = 0; i < problem.SignalConductors.Count; i++)
        {
            var sc = problem.SignalConductors[i];
            string lbl = problem.SignalConductors.Count == 1
                ? "SIG"
                : i == 0 ? "SIG+" : "SIG−";
            DrawConductorPolygon(canvas, sc.Outline, ToX, ToY, pal.CopperFill, pal.CopperStroke, lbl, pal.OnMetalInk);
        }

        // 6. Optional BEM mesh segment overlay.
        if (opt.ShowMesh && opt.PreviewSegments is { Count: > 0 } segs)
            DrawMeshOverlay(canvas, segs, ToX, ToY, plot, pal);

        // 7. Engineering dimension callouts.
        if (opt.ShowDimensions)
            DrawDimensions(canvas, kind, parameters, info, problem, plot, slabLeft, slabRight, ToX, ToY, opt.Unit, pal);

        // 7b. Field scale, in the margin reserved above, clear of the metal.
        if (opt.Field is { } legendField)
            DrawFieldLegend(canvas, legendField, opt.FieldIsPotential, slabRight + 12f, plot.Top + 8f, plot.Height, pal);

        // 8. Header title + solved badge.
        float badgeRight = opt.Field is null ? bounds.Right - 12f : Math.Min(bounds.Right - 12f, slabRight - 8f);
        DrawHeader(canvas, bounds, info, opt, pal, badgeRight);

        canvas.Restore();
    }

    /// <summary>Headless PNG rasterizer for CLI/tests (no Avalonia dependency).</summary>
    public static byte[] RenderToPngBytes(
        LineStructureKind             kind,
        LineStructureParameters       parameters,
        CrossSectionProblem           problem,
        int                           width = 760,
        int                           height = 360,
        LineCrossSectionRenderOptions? options = null)
    {
        var imageInfo = new SKImageInfo(Math.Max(width, 64), Math.Max(height, 64), SKColorType.Rgba8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(imageInfo);
        Draw(surface.Canvas, new SKRect(0, 0, imageInfo.Width, imageInfo.Height), kind, parameters, problem, options);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    // ── Sub-drawers ───────────────────────────────────────────────────────────────────────────

    /// <summary>The world window <see cref="Draw"/> frames the cross section in, in metres.</summary>
    public static void ComputeWorldBounds(
        LineStructureKind kind, LineStructureParameters p, CrossSectionProblem prob,
        out double xMin, out double xMax, out double yMin, out double yMax)
    {
        double sigXMin = double.MaxValue, sigXMax = double.MinValue;
        double sigYMax = 0.0;
        foreach (var sc in prob.SignalConductors)
        {
            foreach (var pt in sc.Outline)
            {
                if (pt.X < sigXMin) sigXMin = pt.X;
                if (pt.X > sigXMax) sigXMax = pt.X;
                if (pt.Y > sigYMax) sigYMax = pt.Y;
            }
        }
        if (sigXMin > sigXMax) { sigXMin = -p.W1; sigXMax = p.W1; }

        double spanX = Math.Max(sigXMax - sigXMin, p.W1);
        double marginX = LineStructureCatalog.Info(kind).HasCoplanarGround
            ? Math.Max(p.D1 * 2.4, spanX * 0.85)
            : Math.Max(spanX * 0.95, p.H1 * 1.4);

        xMin = sigXMin - marginX;
        xMax = sigXMax + marginX;

        yMin = prob.BottomGround?.Y ?? 0.0;
        foreach (var gc in prob.GroundConductors)
        foreach (var pt in gc.Outline)
            if (pt.Y < yMin) yMin = pt.Y;
        yMax = prob.TopGround?.Y ?? (sigYMax + Math.Max(p.C2 * 1.3, p.H1 * 0.18));
        foreach (var slab in prob.Slabs)
            if (!double.IsInfinity(slab.YTop) && slab.YTop > yMax) yMax = slab.YTop;
        foreach (var poly in prob.DielectricPolygons)
        foreach (var pt in poly.Outline)
            if (pt.Y > yMax) yMax = pt.Y;
        if (kind == LineStructureKind.EmbeddedMicrostrip)
            yMax = Math.Max(yMax, p.H1 + p.T + p.H2 + p.H1 * 0.12);

        double padY = Math.Max((yMax - yMin) * 0.06, p.T * 0.45);
        yMin -= padY * 0.30;
        yMax += padY * 0.40;
    }

    /// <summary>
    /// The window the field is solved and drawn on: the same width the cross-section frames, and
    /// only the board plus a little air above the metal. The framing padding would paint a block of
    /// colour above the dielectric and leave the grounds sticking out of it.
    /// </summary>
    public static void ComputeFieldBounds(
        LineStructureKind kind, LineStructureParameters p, CrossSectionProblem prob,
        out double xMin, out double xMax, out double yMin, out double yMax)
    {
        ComputeWorldBounds(kind, p, prob, out xMin, out xMax, out _, out _);
        yMin = (prob.BottomGround?.Y ?? 0.0) - Math.Max(p.T, 1e-6);
        double top = 0.0;
        foreach (var sc in prob.SignalConductors)
        foreach (var pt in sc.Outline)
            if (pt.Y > top) top = pt.Y;
        foreach (var gc in prob.GroundConductors)
        foreach (var pt in gc.Outline)
            if (pt.Y > top) top = pt.Y;
        if (prob.TopGround is { } tg && tg.Y > top) top = tg.Y;
        yMax = top + Math.Max(p.C2, 0.2 * Math.Max(p.H1, 1e-6));
        if (yMax <= yMin) yMax = yMin + Math.Max(p.H1, 1e-4);
    }

    private static void DrawField(
        SKCanvas canvas, CrossSectionFieldMap field, bool potential,
        Func<double, float> toX, Func<double, float> toY, Palette pal)
    {
        int nx = field.Nx, ny = field.Ny;
        if (nx < 2 || ny < 2) return;
        double dx = (field.XMax - field.XMin) / (nx - 1);
        double dy = (field.YMax - field.YMin) / (ny - 1);
        double scale = potential
            ? Math.Max(Math.Max(Math.Abs(field.PotentialMax), Math.Abs(field.PotentialMin)), 1e-9)
            : field.EScale;

        using var bmp = new SKBitmap(nx, ny, SKColorType.Rgba8888, SKAlphaType.Premul);
        for (int row = 0; row < ny; row++)
        for (int col = 0; col < nx; col++)
        {
            int k = row * nx + col;
            double v = potential ? field.Potential[k] / scale : Math.Min(field.EMagnitude[k] / scale, 1.0);
            bmp.SetPixel(col, ny - 1 - row, FieldColor(v, potential, pal));
        }

        var dst = new SKRect(
            toX(field.XMin - 0.5 * dx), toY(field.YMax + 0.5 * dy),
            toX(field.XMax + 0.5 * dx), toY(field.YMin - 0.5 * dy));
        using var paint = new SKPaint { IsAntialias = false };
        canvas.DrawBitmap(bmp, dst, paint);
    }

    private static void DrawFieldLegend(
        SKCanvas canvas, CrossSectionFieldMap field, bool potential,
        float x, float y, float available, Palette pal)
    {
        double scale = potential
            ? Math.Max(Math.Max(Math.Abs(field.PotentialMax), Math.Abs(field.PotentialMin)), 1e-9)
            : field.EScale;
        float barH = Math.Min(Math.Max(available * 0.55f, 48f), 120f);
        using var legend = new SKBitmap(1, 64);
        for (int i = 0; i < 64; i++) legend.SetPixel(0, i, FieldColor(1.0 - i / 63.0, potential, pal));
        canvas.DrawBitmap(legend, new SKRect(x, y, x + 10f, y + barH));
        using var legendFont = new SKFont(SkiaFonts.PlexRegular, 9.5f);
        using var legendInk = new SKPaint { Color = pal.SubtleInk, IsAntialias = true };
        string top = potential ? $"{scale:0.##} V" : "max";
        canvas.DrawText(top, x + 14f, y + 8f, legendFont, legendInk);
        canvas.DrawText("0", x + 14f, y + barH, legendFont, legendInk);
        canvas.DrawText(potential ? "Potential" : "|E|", x, y + barH + 13f, legendFont, legendInk);
    }

    /// <summary>Viridis for |E|, blue–white–red for the signed potential.</summary>
    private static SKColor FieldColor(double t, bool potential, Palette pal)
    {
        t = Math.Clamp(t, -1.0, 1.0);
        byte a = pal.IsDark ? (byte)210 : (byte)185;
        if (!potential)
        {
            // A short viridis ramp: dark purple through teal to yellow.
            (double r, double g, double b)[] stops =
                [(0.267, 0.005, 0.329), (0.190, 0.407, 0.557), (0.208, 0.719, 0.471), (0.993, 0.906, 0.144)];
            double x = t * (stops.Length - 1);
            int i = Math.Min((int)x, stops.Length - 2);
            double f = x - i;
            return new SKColor(
                (byte)((stops[i].r + (stops[i + 1].r - stops[i].r) * f) * 255),
                (byte)((stops[i].g + (stops[i + 1].g - stops[i].g) * f) * 255),
                (byte)((stops[i].b + (stops[i + 1].b - stops[i].b) * f) * 255), a);
        }
        double m = Math.Abs(t);
        byte hi = (byte)(255 * m), lo = (byte)(255 * (1.0 - m));
        return t >= 0 ? new SKColor(hi, lo, lo, a) : new SKColor(lo, lo, hi, a);
    }

    private static void DrawDielectricSlabs(
        SKCanvas canvas, CrossSectionProblem prob,
        float left, float right, Func<double, float> toY, Palette pal)
    {
        using var textFont = new SKFont(SkiaFonts.PlexRegular, 10.5f);
        using var textPaint = new SKPaint { Color = pal.SubtleInk, IsAntialias = true };
        using var strokePaint = new SKPaint { Color = pal.DielectricEdge, Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = true };

        int slabIdx = 0;
        foreach (var slab in prob.Slabs)
        {
            if (double.IsInfinity(slab.YTop)) continue;
            float yTopPx = toY(slab.YTop);
            float yBotPx = toY(slab.YBottom);
            var rect = new SKRect(left, Math.Min(yTopPx, yBotPx), right, Math.Max(yTopPx, yBotPx));
            if (rect.Height < 1f) continue;

            var fillCol = (slabIdx % 2 == 0) ? pal.DielectricFill1 : pal.DielectricFill2;
            using (var fill = new SKPaint { Color = fillCol, Style = SKPaintStyle.Fill })
                canvas.DrawRect(rect, fill);

            // Subtle diagonal weave hatch
            DrawDiagonalHatch(canvas, rect, pal.DielectricHatch, spacing: 11f);
            canvas.DrawRect(rect, strokePaint);

            // Permittivity only. Loss tangent stays in the specification pane.
            if (rect.Height >= 12f)
            {
                string matText = $"Er {slab.Material.EpsRRef:F2}";
                float tw = textFont.MeasureText(matText);
                if (tw + 14f < rect.Width)
                    canvas.DrawText(matText, rect.Left + 8f, rect.MidY + 3.5f, SKTextAlign.Left, textFont, textPaint);
            }
            slabIdx++;
        }
    }

    private static void DrawDielectricPolygons(
        SKCanvas canvas, CrossSectionProblem prob,
        float clipLeft, float clipRight, Func<double, float> toX, Func<double, float> toY, Palette pal)
    {
        if (prob.DielectricPolygons.Count == 0) return;

        canvas.Save();
        canvas.ClipRect(new SKRect(clipLeft, -10000f, clipRight, 10000f));

        using var fill = new SKPaint { Color = pal.MaskFill, Style = SKPaintStyle.Fill, IsAntialias = true };
        using var stroke = new SKPaint { Color = pal.MaskStroke, Style = SKPaintStyle.Stroke, StrokeWidth = 1.25f, IsAntialias = true };
        using var textFont = new SKFont(SkiaFonts.PlexRegular, 10.5f);
        using var textPaint = new SKPaint { Color = pal.SubtleInk, IsAntialias = true };

        foreach (var dp in prob.DielectricPolygons)
        {
            if (dp.Outline.Count < 3) continue;
            bool coat = IsCoat(dp.Name);
            string matText = $"Er {dp.Material.EpsRRef:F2}";
            if (coat)
            {
                // Drawn as one band across the board, a little taller than the entered thickness.
                double yLo = dp.Outline.Min(pt => pt.Y);
                double yHi = dp.Outline.Max(pt => pt.Y);
                float lift = CoatLiftPx(Math.Abs(toY(yLo) - toY(yHi)));
                float top = Math.Min(toY(yHi) - lift, toY(yLo));
                float bot = Math.Max(toY(yHi) - lift, toY(yLo));
                var band = new SKRect(clipLeft, top, clipRight, bot);
                canvas.DrawRect(band, fill);
                canvas.DrawRect(band, stroke);
                if (band.Width > textFont.MeasureText(matText) + 16f && band.Height > 10f)
                    canvas.DrawText(matText, band.Right - 8f, band.MidY + 3.5f, SKTextAlign.Right, textFont, textPaint);
                continue;
            }

            using var path = new SKPath();
            float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue;
            for (int i = 0; i < dp.Outline.Count; i++)
            {
                float px = toX(dp.Outline[i].X);
                float py = toY(dp.Outline[i].Y);
                if (i == 0) path.MoveTo(px, py);
                else path.LineTo(px, py);
                if (px < minX) minX = px;
                if (px > maxX) maxX = px;
                if (py < minY) minY = py;
            }
            path.Close();

            canvas.DrawPath(path, fill);
            canvas.DrawPath(path, stroke);

            float right = Math.Min(maxX, clipRight) - 8f;
            float left = Math.Max(minX, clipLeft);
            float maxY = float.MinValue;
            foreach (var pt in dp.Outline)
                maxY = Math.Max(maxY, toY(pt.Y));
            if (right - left > textFont.MeasureText(matText) + 8f && maxY - minY > 10f)
                canvas.DrawText(matText, right - 8f, 0.5f * (minY + maxY) + 3.5f, SKTextAlign.Right, textFont, textPaint);
        }

        canvas.Restore();
    }

    private static void DrawGroundPlane(SKCanvas canvas, SKRect rect, string label, Palette pal)
    {
        using var fill = new SKPaint { Color = pal.GroundFill, Style = SKPaintStyle.Fill };
        using var stroke = new SKPaint { Color = pal.CopperStroke, Style = SKPaintStyle.Stroke, StrokeWidth = 1.2f };
        canvas.DrawRect(rect, fill);
        canvas.DrawRect(rect, stroke);

        using var font = new SKFont(SkiaFonts.PlexSemiBold, 9.5f);
        using var ink = new SKPaint { Color = pal.OnMetalInk, IsAntialias = true };
        canvas.DrawText(label, rect.Left + 8f, rect.MidY + 3.2f, SKTextAlign.Left, font, ink);
    }

    private static void DrawConductorPolygon(
        SKCanvas canvas,
        IReadOnlyList<EmPoint> outline,
        Func<double, float> toX,
        Func<double, float> toY,
        SKColor fillCol,
        SKColor strokeCol,
        string label,
        SKColor labelCol,
        float? clipLeft = null,
        float? clipRight = null)
    {
        if (outline.Count < 3) return;
        if (clipLeft.HasValue && clipRight.HasValue)
        {
            canvas.Save();
            canvas.ClipRect(new SKRect(clipLeft.Value, -10000f, clipRight.Value, 10000f));
        }

        using var path = new SKPath();
        float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
        for (int i = 0; i < outline.Count; i++)
        {
            float px = toX(outline[i].X);
            float py = toY(outline[i].Y);
            if (i == 0) path.MoveTo(px, py);
            else path.LineTo(px, py);
            if (px < minX) minX = px;
            if (px > maxX) maxX = px;
            if (py < minY) minY = py;
            if (py > maxY) maxY = py;
        }
        path.Close();

        using var fill = new SKPaint { Color = fillCol, Style = SKPaintStyle.Fill, IsAntialias = true };
        using var stroke = new SKPaint { Color = strokeCol, Style = SKPaintStyle.Stroke, StrokeWidth = 1.3f, IsAntialias = true };
        canvas.DrawPath(path, fill);
        canvas.DrawPath(path, stroke);

        float visMinX = clipLeft.HasValue ? Math.Max(minX, clipLeft.Value) : minX;
        float visMaxX = clipRight.HasValue ? Math.Min(maxX, clipRight.Value) : maxX;
        if (visMaxX - visMinX >= 26f && maxY - minY >= 11f)
        {
            using var font = new SKFont(SkiaFonts.PlexBold, 9.5f);
            using var ink = new SKPaint { Color = labelCol, IsAntialias = true };
            canvas.DrawText(label, 0.5f * (visMinX + visMaxX), 0.5f * (minY + maxY) + 3.2f, SKTextAlign.Center, font, ink);
        }

        if (clipLeft.HasValue && clipRight.HasValue)
            canvas.Restore();
    }

    private static void DrawMeshOverlay(
        SKCanvas canvas, IReadOnlyList<EmSegment> segments,
        Func<double, float> toX, Func<double, float> toY, SKRect clip, Palette pal)
    {
        canvas.Save();
        canvas.ClipRect(clip);
        using var condDot = new SKPaint { Color = pal.MeshConductor, Style = SKPaintStyle.Fill, IsAntialias = true };
        using var dielDot = new SKPaint { Color = pal.MeshDielectric, Style = SKPaintStyle.Fill, IsAntialias = true };

        foreach (var seg in segments)
        {
            float mx = toX(seg.Mid.X);
            float my = toY(seg.Mid.Y);
            if (mx < clip.Left || mx > clip.Right || my < clip.Top || my > clip.Bottom) continue;
            canvas.DrawCircle(mx, my, seg.Kind == EmSegmentKind.Conductor ? 2.2f : 1.6f,
                seg.Kind == EmSegmentKind.Conductor ? condDot : dielDot);
        }
        canvas.Restore();
    }

    private static void DrawDimensions(
        SKCanvas canvas,
        LineStructureKind kind,
        LineStructureParameters p,
        LineStructureInfo info,
        CrossSectionProblem problem,
        SKRect plot,
        float slabLeft,
        float slabRight,
        Func<double, float> toX,
        Func<double, float> toY,
        CrossSectionUnit unit,
        Palette pal)
    {
        using var linePaint = new SKPaint { Color = pal.DimLine, Style = SKPaintStyle.Stroke, StrokeWidth = 1.0f, IsAntialias = true };
        using var font = new SKFont(SkiaFonts.PlexSemiBold, 10f);
        using var ink = new SKPaint { Color = pal.DimText, IsAntialias = true };

        if (problem.SignalConductors.Count == 0) return;

        // W1 is the bottom edge and W2 is the top edge. Each dimension sits on its own side of
        // the metal, and neighbouring spans share a baseline only when they do not overlap.
        var lower = problem.SignalConductors.OrderBy(c => c.Outline.Min(pt => pt.Y)).ThenBy(c => c.Outline.Average(pt => pt.X)).First();
        var upper = problem.SignalConductors.OrderByDescending(c => c.Outline.Max(pt => pt.Y)).ThenBy(c => c.Outline.Average(pt => pt.X)).First();
        EdgeSpan(lower.Outline, top: false, out double w1a, out double w1b, out double yBot);
        EdgeSpan(upper.Outline, top: true, out double w2a, out double w2b, out double yTop);

        double coatTop = yTop;
        float coatLift = 0f;
        foreach (var poly in problem.DielectricPolygons)
        {
            if (!IsCoat(poly.Name) || poly.Outline.Count < 3) continue;
            double top = poly.Outline.Max(pt => pt.Y);
            double bot = poly.Outline.Min(pt => pt.Y);
            if (top > coatTop) coatTop = top;
            coatLift = Math.Max(coatLift, CoatLiftPx(Math.Abs(toY(bot) - toY(top))));
        }

        // Outside dimensions keep every value. T1's guides run to the copper it measures,
        // and C2 sits on its own line to the right of T1.
        float coatScreenTop = toY(coatTop) - coatLift;
        float topEdge = coatScreenTop;
        if (problem.TopGround is not null)
            topEdge = Math.Min(topEdge, toY(problem.TopGround.Y) - 12f);
        float yTopLane = topEdge - 16f;
        double boardBot = yBot;
        foreach (var slab in problem.Slabs)
        {
            if (double.IsInfinity(slab.YTop)) continue;
            if (slab.YBottom < boardBot) boardBot = slab.YBottom;
        }
        if (problem.BottomGround is not null && problem.BottomGround.Y < boardBot)
            boardBot = problem.BottomGround.Y;
        float structureBot = toY(boardBot);
        if (problem.BottomGround is not null) structureBot += 14f;
        float yBotLane = structureBot + 16f;

        var topDims = new List<(float X0, float X1, float YFeature, string Text)>();
        var botDims = new List<(float X0, float X1, float YFeature, string Text)>();
        topDims.Add((toX(w2a), toX(w2b), toY(yTop), DimLabel("W2", w2b - w2a, unit)));
        botDims.Add((toX(w1a), toX(w1b), toY(yBot), DimLabel("W1", w1b - w1a, unit)));

        if (info.IsDifferential && problem.SignalConductors.Count >= 2 && !info.HasBroadsideOffset
            && kind != LineStructureKind.BroadsideCoupledStripline)
        {
            var right = problem.SignalConductors.OrderBy(c => c.Outline.Average(pt => pt.X)).Last();
            EdgeSpan(right.Outline, top: false, out double r0, out _, out _);
            botDims.Add((toX(w1b), toX(r0), toY(yBot), DimLabel("S1", r0 - w1b, unit)));
        }

        if (info.HasCoplanarGround && problem.GroundConductors.Count > 0)
        {
            var ground = problem.GroundConductors
                .Where(g => g.Outline.Average(pt => pt.X) > 0.5 * (w2a + w2b))
                .OrderBy(g => g.Outline.Average(pt => pt.X))
                .FirstOrDefault() ?? problem.GroundConductors[0];
            EdgeSpan(ground.Outline, top: true, out double g2a, out double g2b, out double gTop);
            EdgeSpan(ground.Outline, top: false, out double g1a, out double g1b, out double gBot);
            topDims.Add((toX(w2b), toX(g2a), toY(yTop), DimLabel("D1", g2a - w2b, unit)));
            if (info.HasGroundStrips)
            {
                topDims.Add((toX(g2a), toX(g2b), toY(gTop), DimLabel("G2", g2b - g2a, unit)));
                botDims.Add((toX(g1a), toX(g1b), toY(gBot), DimLabel("G1", g1b - g1a, unit)));
            }
        }

        DrawHorizontalLane(canvas, topDims, yTopLane, labelBelow: false, linePaint, font, ink);
        DrawHorizontalLane(canvas, botDims, yBotLane, labelBelow: true, linePaint, font, ink);

        double yFloor = problem.BottomGround?.Y ?? boardBot;
        string hLabel = Math.Abs((yBot - yFloor) - p.H1) > 1e-9 ? "H" : "H1";
        bool hasC1 = p.C1 > 1e-9;
        bool hasC2 = p.C2 > 1e-9;
        float xLeft = slabLeft - 18f;
        float xT1 = slabRight + 18f;
        // C2 is its own dimension, to the right of T1.
        float xOuter = hasC2 || info.HasH2 ? xT1 + 36f : xT1;

        // Left chain: coating over the substrate, then the substrate height.
        if (hasC1)
            DrawVerticalDim(canvas, xLeft, coatScreenTop, toY(yBot), $"C1 {Fmt(p.C1, unit)}",
                leftSide: true, slabLeft, slabLeft, linePaint, font, ink);
        DrawVerticalDim(canvas, xLeft, toY(yBot), toY(yFloor), $"{hLabel} {Fmt(yBot - yFloor, unit)}",
            leftSide: true, slabLeft, slabLeft, linePaint, font, ink);

        // T1 measures the copper, so its guides run from the trace edges out to the dimension.
        DrawVerticalDim(canvas, xT1, toY(yTop), toY(yBot), $"T1 {Fmt(yTop - yBot, unit)}",
            leftSide: false, toX(w2b), toX(w1b), linePaint, font, ink);

        // C2 sits to the right of T1. Its guides start at the board edge.
        if (hasC2)
            DrawVerticalDim(canvas, xOuter, coatScreenTop, toY(yTop), $"C2 {Fmt(p.C2, unit)}",
                leftSide: false, slabRight, slabRight, linePaint, font, ink);

        if (info.HasH2)
        {
            double yBase = yTop;
            double yCover = yBase + p.H2;
            DrawVerticalDim(canvas, xOuter, toY(yCover), toY(yBase), $"H2 {Fmt(p.H2, unit)}",
                leftSide: false, slabRight, slabRight, linePaint, font, ink);
        }
    }

    private static void DrawHorizontalLane(
        SKCanvas canvas,
        List<(float X0, float X1, float YFeature, string Text)> dims,
        float y, bool labelBelow, SKPaint line, SKFont font, SKPaint ink)
    {
        dims.Sort((a, b) => Math.Min(a.X0, a.X1).CompareTo(Math.Min(b.X0, b.X1)));
        var labels = new List<(float Left, float Right, float Center, string Text)>();
        foreach (var dim in dims)
        {
            DrawHorizontalDim(canvas, dim.X0, dim.X1, y, dim.YFeature, line);
            float l = Math.Min(dim.X0, dim.X1);
            float r = Math.Max(dim.X0, dim.X1);
            float tw = font.MeasureText(dim.Text);
            float center = 0.5f * (l + r);
            labels.Add((center - 0.5f * tw, center + 0.5f * tw, center, dim.Text));
        }

        // Keep neighbouring values on the shared line from running into each other.
        for (int i = 1; i < labels.Count; i++)
        {
            float overlap = labels[i - 1].Right + 6f - labels[i].Left;
            if (overlap <= 0f) continue;
            var prev = labels[i - 1];
            var cur = labels[i];
            labels[i - 1] = (prev.Left - 0.5f * overlap, prev.Right - 0.5f * overlap, prev.Center - 0.5f * overlap, prev.Text);
            labels[i] = (cur.Left + 0.5f * overlap, cur.Right + 0.5f * overlap, cur.Center + 0.5f * overlap, cur.Text);
        }

        float textY = labelBelow ? y + 12f : y - 4f;
        foreach (var label in labels)
            canvas.DrawText(label.Text, label.Center, textY, SKTextAlign.Center, font, ink);
    }

    /// <summary>Shrink margins only when the pane cannot otherwise keep a readable board.</summary>
    private static void FitPadding(SKRect bounds, ref float padLeft, ref float padRight, ref float padTop, ref float padBottom)
    {
        float minPlotH = Math.Min(78f, Math.Max(48f, bounds.Height * 0.46f));
        float minPlotW = Math.Min(160f, Math.Max(80f, bounds.Width * 0.42f));
        if (bounds.Height - padTop - padBottom < minPlotH)
        {
            float spare = Math.Max(24f, bounds.Height - minPlotH);
            float scale = spare / Math.Max(1f, padTop + padBottom);
            padTop = Math.Max(32f, padTop * scale);
            padBottom = Math.Max(28f, padBottom * scale);
        }
        if (bounds.Width - padLeft - padRight < minPlotW)
        {
            float spare = Math.Max(40f, bounds.Width - minPlotW);
            float scale = spare / Math.Max(1f, padLeft + padRight);
            padLeft *= scale;
            padRight *= scale;
        }
    }

    private static bool IsCoat(string name) =>
        name is "SolderMask" or "Coat" or "Coat2" || name.StartsWith("Coat", StringComparison.Ordinal);

    /// <summary>A little extra drawn height so the coat reads as a layer, not a hairline.</summary>
    private static float CoatLiftPx(float heightPx) => Math.Max(5f, heightPx * 0.35f);

    private static void EdgeSpan(IReadOnlyList<EmPoint> outline, bool top, out double x0, out double x1, out double y)
    {
        y = top ? outline.Max(pt => pt.Y) : outline.Min(pt => pt.Y);
        x0 = double.MaxValue;
        x1 = double.MinValue;
        foreach (var pt in outline)
        {
            if (Math.Abs(pt.Y - y) > 1e-9) continue;
            if (pt.X < x0) x0 = pt.X;
            if (pt.X > x1) x1 = pt.X;
        }
    }

    private static string DimLabel(string name, double metres, CrossSectionUnit unit) =>
        $"{name} {Fmt(Math.Abs(metres), unit)}";

    private static void DrawHeader(
        SKCanvas canvas, SKRect bounds, LineStructureInfo info, LineCrossSectionRenderOptions opt, Palette pal, float badgeRight)
    {
        using var titleFont = new SKFont(SkiaFonts.PlexSemiBold, 11.5f);
        using var titleInk = new SKPaint { Color = pal.LabelInk, IsAntialias = true };
        canvas.DrawText(info.Name, bounds.Left + 12f, bounds.Top + 19f, SKTextAlign.Left, titleFont, titleInk);

        if (opt.SolvedZOhms is { } z && z > 0)
        {
            string zLbl = info.IsDifferential ? "Zdiff" : "Z0";
            string badge = opt.SolvedEeff is { } ee && ee > 0
                ? $"{zLbl} = {z:F2} Ω   εeff = {ee:F3}"
                : $"{zLbl} = {z:F2} Ω";
            using var badgeFont = new SKFont(SkiaFonts.PlexSemiBold, 11f);
            using var badgeInk = new SKPaint { Color = pal.AccentInk, IsAntialias = true };
            // Coplanar ground dimensions occupy the upper right, so the badge sits beside the title.
            if (info.HasCoplanarGround)
            {
                float badgeX = bounds.Left + 20f + titleFont.MeasureText(info.Name);
                canvas.DrawText(badge, badgeX, bounds.Top + 19f, SKTextAlign.Left, badgeFont, badgeInk);
            }
            else
                canvas.DrawText(badge, badgeRight, bounds.Top + 19f, SKTextAlign.Right, badgeFont, badgeInk);
        }
    }

    private static void DrawVerticalDim(
        SKCanvas canvas, float x, float y0, float y1, string text, bool leftSide,
        float xFeature0, float xFeature1,
        SKPaint line, SKFont font, SKPaint ink)
    {
        float top = Math.Min(y0, y1);
        float bot = Math.Max(y0, y1);
        float xTop = y0 <= y1 ? xFeature0 : xFeature1;
        float xBot = y0 <= y1 ? xFeature1 : xFeature0;
        const float gap = 2f;
        const float over = 4f;
        if (leftSide)
        {
            canvas.DrawLine(x - over, top, xTop - gap, top, line);
            canvas.DrawLine(x - over, bot, xBot - gap, bot, line);
        }
        else
        {
            canvas.DrawLine(xTop + gap, top, x + over, top, line);
            canvas.DrawLine(xBot + gap, bot, x + over, bot, line);
        }

        // Short stacked spans keep the arrows inside, but smaller, so neighbouring
        // dimensions do not pile arrowheads onto the shared edge.
        float span = bot - top;
        bool outside = span < 16f;
        float arrow = span < 36f ? 4.5f : 7f;
        canvas.DrawLine(x, top, x, bot, line);
        DrawArrow(canvas, x, top, 0f, outside ? -1f : 1f, line, arrow);
        DrawArrow(canvas, x, bot, 0f, outside ? 1f : -1f, line, arrow);

        // The value stays beside its own span, clear of the arrows and the guide lines.
        float midY = 0.5f * (top + bot) + 3.5f;
        if (leftSide)
            canvas.DrawText(text, x - 12f, midY, SKTextAlign.Right, font, ink);
        else
            canvas.DrawText(text, x + 12f, midY, SKTextAlign.Left, font, ink);
    }

    private static void DrawHorizontalDim(
        SKCanvas canvas, float x0, float x1, float y, float yFeature, SKPaint line)
    {
        float l = Math.Min(x0, x1);
        float r = Math.Max(x0, x1);
        const float gap = 2f;
        const float over = 4f;
        if (y < yFeature)
        {
            canvas.DrawLine(l, yFeature - gap, l, y - over, line);
            canvas.DrawLine(r, yFeature - gap, r, y - over, line);
        }
        else
        {
            canvas.DrawLine(l, yFeature + gap, l, y + over, line);
            canvas.DrawLine(r, yFeature + gap, r, y + over, line);
        }
        bool outside = r - l < 18f;
        canvas.DrawLine(outside ? l - 8f : l, y, outside ? r + 8f : r, y, line);
        DrawArrow(canvas, l, y, outside ? -1f : 1f, 0f, line);
        DrawArrow(canvas, r, y, outside ? 1f : -1f, 0f, line);
    }

    private static void DrawArrow(SKCanvas canvas, float x, float y, float dx, float dy, SKPaint line, float length = 7f)
    {
        float px = -dy, py = dx;
        float wing = length * 0.34f;
        using var fill = new SKPaint { Color = line.Color, Style = SKPaintStyle.Fill, IsAntialias = true };
        using var path = new SKPath();
        path.MoveTo(x, y);
        path.LineTo(x + dx * length + px * wing, y + dy * length + py * wing);
        path.LineTo(x + dx * length - px * wing, y + dy * length - py * wing);
        path.Close();
        canvas.DrawPath(path, fill);
    }

    private static void DrawDiagonalHatch(SKCanvas canvas, SKRect rect, SKColor color, float spacing)
    {
        canvas.Save();
        canvas.ClipRect(rect);
        using var p = new SKPaint { Color = color, Style = SKPaintStyle.Stroke, StrokeWidth = 0.8f, IsAntialias = true };
        float span = rect.Width + rect.Height;
        for (float d = -rect.Height; d < span; d += spacing)
            canvas.DrawLine(rect.Left + d, rect.Bottom, rect.Left + d + rect.Height, rect.Top, p);
        canvas.Restore();
    }

    public static string Fmt(double meters, CrossSectionUnit unit) => unit switch
    {
        CrossSectionUnit.Mils        => string.Format(CultureInfo.InvariantCulture, "{0:F2} mil", meters * 1e6 / MicronsPerMil),
        CrossSectionUnit.Millimeters => string.Format(CultureInfo.InvariantCulture, "{0:F3} mm", meters * 1e3),
        _                            => string.Format(CultureInfo.InvariantCulture, "{0:F1} µm", meters * 1e6),
    };

    private sealed record Palette(
        SKColor Background,
        SKColor DielectricFill1,
        SKColor DielectricFill2,
        SKColor DielectricEdge,
        SKColor DielectricHatch,
        SKColor MaskFill,
        SKColor MaskStroke,
        SKColor CopperFill,
        SKColor GroundFill,
        SKColor CoplanarGroundFill,
        SKColor CopperStroke,
        SKColor LabelInk,
        SKColor SubtleInk,
        SKColor OnMetalInk,
        SKColor AccentInk,
        SKColor DimLine,
        SKColor DimText,
        SKColor MeshConductor,
        SKColor MeshDielectric,
        bool IsDark)
    {
        public static Palette ForTheme(bool dark) => dark
            ? new(
                Background:         new(0x16, 0x1A, 0x20),
                DielectricFill1:    new(0x23, 0x30, 0x2A),
                DielectricFill2:    new(0x24, 0x2D, 0x3A),
                DielectricEdge:     new(0x47, 0x56, 0x62),
                DielectricHatch:    new(0xFF, 0xFF, 0xFF, 0x10),
                MaskFill:           new(0x2E, 0x9E, 0x5B, 0x66),
                MaskStroke:         new(0x48, 0xC7, 0x7A),
                CopperFill:         new(0xD9, 0x82, 0x3B),
                GroundFill:         new(0xB4, 0x68, 0x2E),
                CoplanarGroundFill: new(0xB8, 0x6E, 0x34),
                CopperStroke:       new(0xF2, 0xAE, 0x68),
                LabelInk:           new(0xE6, 0xEB, 0xF2),
                SubtleInk:          new(0x9E, 0xAD, 0xBC),
                OnMetalInk:         new(0x1A, 0x10, 0x06),
                AccentInk:          new(0x63, 0xB3, 0xED),
                DimLine:            new(0x88, 0x98, 0xAA),
                DimText:            new(0xC9, 0xD5, 0xE2),
                MeshConductor:      new(0xFF, 0xE0, 0x66),
                MeshDielectric:     new(0x66, 0xD9, 0xEF),
                IsDark:             true)
            : new(
                Background:         new(0xF8, 0xFA, 0xFC),
                DielectricFill1:    new(0xDF, 0xEC, 0xDF),
                DielectricFill2:    new(0xDF, 0xE8, 0xF3),
                DielectricEdge:     new(0x9A, 0xAA, 0xB8),
                DielectricHatch:    new(0x2A, 0x42, 0x34, 0x16),
                MaskFill:           new(0x28, 0x99, 0x55, 0x52),
                MaskStroke:         new(0x1E, 0x7B, 0x43),
                CopperFill:         new(0xCC, 0x72, 0x2B),
                GroundFill:         new(0xB5, 0x62, 0x22),
                CoplanarGroundFill: new(0xBD, 0x6A, 0x29),
                CopperStroke:       new(0x7C, 0x3F, 0x10),
                LabelInk:           new(0x1A, 0x22, 0x2D),
                SubtleInk:          new(0x47, 0x55, 0x69),
                OnMetalInk:         new(0xFF, 0xFA, 0xF2),
                AccentInk:          new(0x16, 0x5D, 0xA8),
                DimLine:            new(0x52, 0x61, 0x71),
                DimText:            new(0x24, 0x30, 0x3F),
                MeshConductor:      new(0xD9, 0x26, 0x38),
                MeshDielectric:     new(0x0B, 0x6B, 0xC4),
                IsDark:             false);
    }
}
