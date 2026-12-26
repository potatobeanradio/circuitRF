using System.Globalization;
using Clipper2Lib;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Mom.LineSolver;
using SkiaSharp;

namespace CircuitRF.Render;

/// <summary>Rendering options for <see cref="LineCrossSectionRenderer"/>.</summary>
/// <param name="UnitName">What the dimensions are written in, and <paramref name="UnitMetres"/> what one of it is.</param>
/// <param name="Field">The field to draw in place of the dimensions.</param>
/// <param name="FieldBands">Draws the field as this many bands of colour, as shapes, for a vector picture; null for pixels.</param>
/// <param name="FieldInDb">Colours the field by its level in dB below the scale's top, down to −40 dB, in place of by its size.</param>
/// <param name="FieldArrows">Draws the field's direction over its colours.</param>
/// <param name="Frame">Where the metres go, held while something is dragged; null to fit the line in the bounds.</param>
/// <param name="Edit">What can be dragged, drawn over the rest; null for none.</param>
public sealed record LineCrossSectionRenderOptions(
    bool IsDark = false,
    string UnitName = "mm",
    double UnitMetres = 1e-3,
    CrossSectionFieldMap? Field = null,
    int? FieldBands = null,
    bool FieldInDb = false,
    bool FieldArrows = false,
    LineDrawingFrame? Frame = null,
    LineDrawingEdit? Edit = null);

/// <summary>
/// Framework-free Skia renderer for 2D PCB transmission-line cross sections. Lives below the UI
/// firewall in <c>CircuitRF.Render</c> so both the desktop Avalonia canvas and headless CLI/test
/// exports draw the exact same diagram.
/// </summary>
public static partial class LineCrossSectionRenderer
{
    private const float PlaneThickPx = 14f;

    public static void Draw(SKCanvas canvas, SKRect bounds, LineCrossSection section, LineCrossSectionRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(section);
        var opt = options ?? new LineCrossSectionRenderOptions();
        if (bounds.Width <= 4 || bounds.Height <= 4) return;

        var problem = section.Problem;
        var pal = Palette.ForTheme(opt.IsDark) with { FieldRamp = opt.Field is { Magnetic: true } ? MagneticRamp : ElectricRamp };

        canvas.Save();
        canvas.ClipRect(bounds);
        var frame = opt.Frame ?? FrameOf(bounds, section, opt.Field is not null, null, opt.UnitName, opt.UnitMetres);
        var plot = frame.Plot;
        float ToX(double x) => frame.X(x);
        float ToY(double y) => frame.Y(y);

        float slabLeft = plot.Left;
        float slabRight = plot.Right;
        // With a field on, the colour and the metal share one rectangle. Otherwise the grounds,
        // which are drawn to the edge of the pane, run out past the heatmap.
        bool windowed = section.Window is not null;   // a part of a board, which goes on past every edge of the drawing
        if (opt.Field is { } shown && !windowed)
        {
            slabLeft = Math.Max(plot.Left, ToX(shown.XMin));
            slabRight = Math.Min(plot.Right, ToX(shown.XMax));
        }

        if (section.Bore is { } bore)
        {
            DrawCoaxial(canvas, bounds, section, bore, opt, ToX, ToY, plot, pal);
            if (opt.Edit is { } held) DrawGrips(canvas, frame, held);
            canvas.Restore();
            return;
        }

        canvas.Save();
        if (windowed) canvas.ClipRect(new SKRect(plot.Left, plot.Top - PlaneThickPx, plot.Right, plot.Bottom + PlaneThickPx));

        // 1. Horizontal dielectric slabs (skip infinite air above the board).
        DrawDielectricSlabs(canvas, problem, slabLeft, slabRight, ToY, opt.Field is null, pal);

        // 2. Conformal dielectric polygons (e.g. solder mask).
        DrawDielectricPolygons(canvas, problem, slabLeft, slabRight, ToX, ToY, pal);

        // 2b. Solved field, drawn over the dielectrics and under the metal. The scale comes later,
        // after the conductors, so it is not painted behind them.
        if (opt.Field is { } field)
            {
            if (opt.FieldBands is { } bands) DrawFieldBands(canvas, field, bands, opt.FieldInDb, ToX, ToY, pal);
            else DrawField(canvas, field, opt.FieldInDb, ToX, ToY, pal);
            if (opt.FieldArrows) DrawFieldArrows(canvas, field, opt.FieldInDb, ToX, ToY);
        }

        // 3. Bottom and optional top ground reference planes.
        if (problem.BottomGround is not null)
        {
            float yG = ToY(problem.BottomGround.Y);
            DrawGroundPlane(canvas, new SKRect(slabLeft, yG, slabRight, yG + PlaneThickPx), section.PlaneName, pal);
        }
        if (problem.TopGround is not null)
        {
            float yG = ToY(problem.TopGround.Y);
            DrawGroundPlane(canvas, new SKRect(slabLeft, yG - PlaneThickPx, slabRight, yG), section.HasShield ? "SHIELD" : "GND", pal);
        }

        // 4. Coplanar ground conductors (V = 0).
        foreach (var gc in problem.GroundConductors.Where(g => g.Finish is not null))
            DrawConductorPolygon(canvas, gc.Outline, ToX, ToY, pal.FinishFill, pal.FinishFill, "", pal.OnMetalInk, clipLeft: slabLeft, clipRight: slabRight);
        foreach (var gc in problem.GroundConductors)
            DrawConductorPolygon(canvas, gc.Finish?.Core ?? gc.Outline, ToX, ToY, pal.CoplanarGroundFill, pal.CopperStroke, section.NamesGrounds ? gc.Name : "GND", pal.OnMetalInk, clipLeft: slabLeft, clipRight: slabRight);

        // 5. Signal conductors (trapezoidal copper traces).
        // With a field, no further than it: a strip may have been dragged past the edge
        float? cutLeft = opt.Field is null ? null : slabLeft, cutRight = opt.Field is null ? null : slabRight;
        for (int i = 0; i < problem.SignalConductors.Count; i++)
        {
            var sc = problem.SignalConductors[i];
            string lbl = problem.SignalConductors.Count == 1 ? "" : (i + 1).ToString(CultureInfo.InvariantCulture);
            if (sc.Finish is not null) DrawConductorPolygon(canvas, sc.Outline, ToX, ToY, pal.FinishFill, pal.FinishFill, "", pal.OnMetalInk, cutLeft, cutRight);
            DrawConductorPolygon(canvas, sc.Finish?.Core ?? sc.Outline, ToX, ToY, pal.CopperFill, pal.CopperStroke, lbl, pal.OnMetalInk, cutLeft, cutRight);
        }

        canvas.Restore();

        // 6. The dimensions, or the field's scale in the margin reserved for it.
        if (opt.Field is { } scaled)
            DrawFieldLegend(canvas, slabRight + 12f, plot.Top + 8f, plot.Height, opt.FieldBands, opt.FieldInDb, scaled.Magnetic, pal);
        else
            DrawDimensions(canvas, bounds, section, slabLeft, slabRight, ToX, ToY, opt, pal, windowed ? plot : null);

        if (opt.Edit is { } edit) DrawGrips(canvas, frame, edit);
        canvas.Restore();
    }

    /// <summary>What of the line a drawing that fits it shows, in metres.</summary>
    public static LineDrawingView ViewOf(LineCrossSection section)
    {
        ComputeWorldBounds(section, out double xMin, out double xMax, out double yMin, out double yMax);
        return new(xMin, xMax, yMin, yMax);
    }

    /// <summary>Where <see cref="Draw"/> puts <paramref name="section"/> in <paramref name="bounds"/>.</summary>
    /// <param name="view">What to show; null for all of the line.</param>
    /// <param name="unitName">The unit the dimensions are written in, which the side margins are made to fit. A field has none.</param>
    /// <param name="unitMetres">That unit, in metres.</param>
    public static LineDrawingFrame FrameOf(SKRect bounds, LineCrossSection section, bool forField, LineDrawingView? view = null,
        string unitName = "mm", double unitMetres = 1e-3)
    {
        var problem = section.Problem;
        var (xMin, xMax, yMin, yMax) = view ?? ViewOf(section);

        // Margins hold the dimension lanes. They stay small enough that a short pane still
        // leaves the board tall enough to read, including the εr label inside each dielectric.
        bool dims = !forField;
        float padLeft = dims ? Math.Max(100f, SideMargin(section, DimensionSide.Left, unitName, unitMetres)) : 12f;
        float padRight = dims ? Math.Max(124f, SideMargin(section, DimensionSide.Right, unitName, unitMetres)) : 64f;
        float padTop = dims ? 44f : problem.TopGround is null ? 14f : 16f + PlaneThickPx;   // a plane is drawn above its face
        float padBottom = dims ? 62f : 30f;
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
        if (section.Bore is not null) sx = sy = Math.Min(plot.Width / wWorld, plot.Height / hWorld);   // a circle stays one

        double cxW = 0.5 * (xMin + xMax);
        double cyW = 0.5 * (yMin + yMax);
        float cxS = plot.MidX;
        float cyS = plot.MidY;

        return new(cxW, cyW, sx, sy, cxS, cyS, plot);
    }

    /// <summary>From the board's edge to a height's dimension line, and from there to its value.</summary>
    private const float SideDimGap = 18f, SideLabelGap = 12f;

    /// <summary>What the heights on one side need beside the board, or a long name or number is cut at the drawing's edge.</summary>
    private static float SideMargin(LineCrossSection section, DimensionSide side, string unitName, double unitMetres)
    {
        using var font = new SKFont(SkiaFonts.PlexSemiBold, 10f);
        float widest = 0f;
        foreach (var d in section.Dimensions.Where(d => d.Side == side))
            widest = Math.Max(widest, font.MeasureText($"{d.Name} {Fmt(d.Metres, unitName, unitMetres)}"));
        // In steps, so a value gaining a digit while it is dragged does not move the drawing under the mouse. MeasureText
        // runs a little short of the drawn glyphs.
        return widest <= 0f ? 0f : 20f * MathF.Ceiling((SideDimGap + SideLabelGap + widest * 1.05f + 4f) / 20f);
    }

    private static void DrawCoaxial(SKCanvas canvas, SKRect bounds, LineCrossSection section, CrossSectionBore bore, LineCrossSectionRenderOptions opt,
        Func<double, float> toX, Func<double, float> toY, SKRect plot, Palette pal)
    {
        float cx = toX(0), cy = toY(0), inside = toX(bore.Radius) - cx, outside = toX(bore.Outside) - cx;
        using var hole = new SKPath();
        hole.AddCircle(cx, cy, inside + 0.5f);

        // The dielectric and the field are only inside the shell
        canvas.Save();
        canvas.ClipPath(hole, antialias: true);
        var square = new SKRect(cx - inside, cy - inside, cx + inside, cy + inside);
        using (var fill = new SKPaint { Color = pal.DielectricFill1 }) canvas.DrawRect(square, fill);
        DrawDiagonalHatch(canvas, square, pal.DielectricHatch, spacing: 11f);
        if (opt.Field is { } field)
        {
            if (opt.FieldBands is { } bands) DrawFieldBands(canvas, field, bands, opt.FieldInDb, toX, toY, pal);
            else DrawField(canvas, field, opt.FieldInDb, toX, toY, pal);
            if (opt.FieldArrows) DrawFieldArrows(canvas, field, opt.FieldInDb, toX, toY);
        }
        canvas.Restore();

        using var ring = new SKPath { FillType = SKPathFillType.EvenOdd };
        ring.AddCircle(cx, cy, outside);
        ring.AddCircle(cx, cy, inside);
        using (var metal = new SKPaint { Color = pal.CoplanarGroundFill, IsAntialias = true }) canvas.DrawPath(ring, metal);
        using (var edge = new SKPaint { Color = pal.CopperStroke, Style = SKPaintStyle.Stroke, StrokeWidth = 1.3f, IsAntialias = true }) canvas.DrawPath(ring, edge);
        var pin = section.Problem.SignalConductors[0];
        DrawConductorPolygon(canvas, pin.Outline, toX, toY, pal.CopperFill, pal.CopperStroke, "", pal.OnMetalInk);

        if (opt.Field is not null)
        {
            DrawFieldLegend(canvas, Math.Min(cx + outside + 24f, bounds.Right - 56f), plot.Top + 8f, plot.Height, opt.FieldBands, opt.FieldInDb, opt.Field.Magnetic, pal);
            return;
        }
        float foot = toY(pin.Outline.Min(pt => pt.Y));
        if (cy + inside - foot > 16f)
        {
            using var font = new SKFont(SkiaFonts.PlexRegular, 10.5f);
            using var ink = new SKPaint { Color = pal.SubtleInk, IsAntialias = true };
            canvas.DrawText(string.Create(CultureInfo.InvariantCulture, $"εr {section.Problem.Slabs[0].Material.EpsRRef:0.###}"), cx, (foot + cy + inside) / 2 + 3.5f,
                SKTextAlign.Center, font, ink);
        }
        DrawDimensions(canvas, bounds, section, cx - outside, cx + outside, toX, toY, opt, pal);
        var (px, py) = (section.PinOffset.X, section.PinOffset.Y);
        if (Math.Sqrt(px * px + py * py) is > 0 and var off && section.Dimensions.All(d => d.Name != "Offset"))
        {
            using var line = new SKPaint { Color = pal.DimLine, Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = true };
            using var font = new SKFont(SkiaFonts.PlexSemiBold, 10f);
            using var ink = new SKPaint { Color = pal.DimText, IsAntialias = true };
            canvas.DrawLine(cx, cy, toX(px), toY(py), line);
            canvas.DrawText($"Offset {Fmt(off, opt)}", cx, Math.Max(cy - outside - 10f, bounds.Top + 12f), SKTextAlign.Center, font, ink);
        }
    }

    // ── Sub-drawers ───────────────────────────────────────────────────────────────────────────

    /// <summary>The window <see cref="Draw"/> frames the cross section in, in metres, and the one to solve a field on: the metal
    /// with some board on each side, and a little air over an open board.</summary>
    public static void ComputeWorldBounds(CrossSectionProblem prob, out double xMin, out double xMax, out double yMin, out double yMax)
    {
        var metal = prob.SignalConductors.SelectMany(c => c.Outline).ToList();
        xMin = metal.Min(pt => pt.X);
        xMax = metal.Max(pt => pt.X);
        yMin = prob.Slabs.Min(s => s.YBottom);
        foreach (var g in prob.GroundConductors) yMin = Math.Min(yMin, g.Outline.Min(pt => pt.Y));
        yMax = prob.Slabs.Where(s => !double.IsInfinity(s.YTop)).Max(s => s.YTop);
        double board = Board(prob), margin = Math.Max(0.6 * (xMax - xMin), 0.7 * board), x0 = xMin;
        // Enough of a ground beside the line to show that it goes on
        if (prob.GroundConductors.Count > 0) margin = Math.Max(margin,
            3 * prob.GroundConductors.Max(g => x0 - g.Outline.Max(pt => pt.X)));
        (xMin, xMax) = (xMin - margin, xMax + margin);
        yMax = Math.Max(yMax, metal.Max(pt => pt.Y));
        foreach (var pt in prob.DielectricPolygons.SelectMany(p => p.Outline)) yMax = Math.Max(yMax, pt.Y);
        if (prob.TopGround is null) yMax += 0.12 * board;
    }

    /// <summary>The same for any line: a coaxial one's window is square, round its shell.</summary>
    public static void ComputeWorldBounds(LineCrossSection section, out double xMin, out double xMax, out double yMin, out double yMax)
    {
        if (section.Bore is { } bore)
        {
            (xMin, xMax, yMin, yMax) = (-1.02 * bore.Outside, 1.02 * bore.Outside, -1.02 * bore.Outside, 1.02 * bore.Outside);
            return;
        }
        if (section.Window is { } window) { (xMin, xMax, yMin, yMax) = window; return; }
        ComputeWorldBounds(section.Problem, out xMin, out xMax, out yMin, out yMax);
        if (section.Problem.TopGround is null && section.AirShown is { } air) yMax += air - 0.12 * Board(section.Problem);
    }

    private static double Board(CrossSectionProblem prob) =>
        prob.Slabs.Where(s => !double.IsInfinity(s.YTop)).Max(s => s.YTop) - Math.Min(prob.Slabs.Min(s => s.YBottom),
            prob.GroundConductors.SelectMany(g => g.Outline).Select(pt => pt.Y).DefaultIfEmpty(double.PositiveInfinity).Min());

    private const double DbShown = 40;

    /// <summary>Where each point's field strength lies on the colour scale, 0 to 1.</summary>
    private static double[] Levels(CrossSectionFieldMap field, bool inDb) => Array.ConvertAll(field.EMagnitude, m =>
    {
        double e = Math.Min(m / field.EScale, 1);
        return inDb ? Math.Max(0, 1 + 20 * Math.Log10(Math.Max(e, 1e-12)) / DbShown) : e;
    });

    /// <summary>The level at one corner of a cell of the grid, the corner <paramref name="toCol"/> and <paramref name="toRow"/> (±1) from its others.
    /// A corner in metal, in a cell that is not all metal, takes the corner beside it: the field meets the metal at its strongest, and
    /// the 0 inside would put every weaker colour between the two.</summary>
    private static double Corner(CrossSectionFieldMap field, double[] levels, int col, int row, int toCol, int toRow)
    {
        int nx = field.Nx, at = row * nx + col;
        if (!field.InMetal[at]) return levels[at];
        int across = at + toCol, along = at + toRow * nx, over = along + toCol;
        return (field.InMetal[across], field.InMetal[along]) switch
        {
            (false, false) => 0.5 * (levels[across] + levels[along]),
            (false, true) => levels[across],
            (true, false) => levels[along],
            _ => field.InMetal[over] ? levels[at] : levels[over],
        };
    }

    private static void DrawField(
        SKCanvas canvas, CrossSectionFieldMap field, bool inDb, Func<double, float> toX, Func<double, float> toY, Palette pal)
    {
        int nx = field.Nx, ny = field.Ny;
        if (nx < 2 || ny < 2) return;
        float left = toX(field.XMin), top = toY(field.YMax), width = toX(field.XMax) - left, height = toY(field.YMin) - top;
        // Only what shows: a drawing held at its scale may be much larger than the window
        var shown = SKRect.Intersect(new SKRect(left, top, left + width, top + height), canvas.LocalClipBounds);
        if (!(width > 0 && height > 0 && shown.Width > 0 && shown.Height > 0)) return;

        // One pixel for each of the screen's, between the grid's points, so a large drawing is as smooth as a small one. Drawn on every frame, so the
        // colours come from a table and are written as one block of pixels
        var colours = Enumerable.Range(0, 256).Select(i => SKPMColor.PreMultiply(FieldColor(i / 255.0, pal))).ToArray();
        var levels = Levels(field, inDb);
        float scale = Math.Clamp(Math.Abs(canvas.TotalMatrix.ScaleX), 1f, 4f);
        int w = Math.Clamp((int)Math.Ceiling(shown.Width * scale), 1, 4096), h = Math.Clamp((int)Math.Ceiling(shown.Height * scale), 1, 4096);
        var cell = new int[w];
        var part = new double[w];
        for (int i = 0; i < w; i++)
        {
            double at = Math.Clamp((shown.Left + (i + 0.5) / w * shown.Width - left) / width, 0, 1) * (nx - 1);
            part[i] = at - (cell[i] = Math.Min((int)at, nx - 2));
        }
        var pixels = new SKPMColor[w * h];
        Parallel.For(0, h, j =>
        {
            double at = (1 - Math.Clamp((shown.Top + (j + 0.5) / h * shown.Height - top) / height, 0, 1)) * (ny - 1);
            int r = Math.Min((int)at, ny - 2), last = -1;
            double b = at - r, from = 0, to = 0;
            for (int i = 0; i < w; i++)
            {
                if (cell[i] != last)
                {
                    last = cell[i];
                    from = (1 - b) * Corner(field, levels, last, r, 1, 1) + b * Corner(field, levels, last, r + 1, 1, -1);
                    to = (1 - b) * Corner(field, levels, last + 1, r, -1, 1) + b * Corner(field, levels, last + 1, r + 1, -1, -1);
                }
                pixels[j * w + i] = colours[(int)(255 * (from + part[i] * (to - from)) + 0.5)];
            }
        });
        using var bmp = new SKBitmap(w, h, SKImageInfo.PlatformColorType, SKAlphaType.Premul);
        pixels.CopyTo(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, SKPMColor>(bmp.GetPixelSpan()));
        using var paint = new SKPaint { IsAntialias = false };
        canvas.DrawBitmap(bmp, shown, paint);
    }

    /// <summary>
    /// The field as filled shapes: the board in the lowest band's colour, then for each higher band the region at or above its lower edge.
    /// Each lies wholly inside the one before, so no hairline shows between neighbours, and every colour is opaque: already
    /// mixed with the paper, as the pixels are.
    /// </summary>
    private static void DrawFieldBands(
        SKCanvas canvas, CrossSectionFieldMap field, int count, bool inDb, Func<double, float> toX, Func<double, float> toY, Palette pal)
    {
        int nx = field.Nx, ny = field.Ny;
        if (nx < 2 || ny < 2) return;
        count = Math.Clamp(count, 2, 256);
        const double unit = 1000;   // the unions' whole numbers, per point
        var x = Enumerable.Range(0, nx).Select(i => unit * toX(field.XMin + (field.XMax - field.XMin) * i / (nx - 1))).ToArray();
        var y = Enumerable.Range(0, ny).Select(i => unit * toY(field.YMin + (field.YMax - field.YMin) * i / (ny - 1))).ToArray();
        var levels = Levels(field, inDb);

        using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = OnPaper(FieldColor(0.5 / count, pal), pal) };
        canvas.DrawRect(new SKRect((float)(x[0] / unit), (float)(y[^1] / unit), (float)(x[^1] / unit), (float)(y[0] / unit)), paint);
        for (int k = 1; k < count; k++)
        {
            double level = (double)k / count;
            var pieces = new Paths64();
            for (int row = 0; row + 1 < ny; row++)
            {
                int run = -1;   // where a row of cells wholly at or above the level began: one rectangle for them all
                for (int col = 0; col + 1 <= nx; col++)
                {
                    bool last = col + 1 == nx;
                    double a = last ? 0 : Corner(field, levels, col, row, 1, 1), b = last ? 0 : Corner(field, levels, col + 1, row, -1, 1),
                        c = last ? 0 : Corner(field, levels, col + 1, row + 1, -1, -1), d = last ? 0 : Corner(field, levels, col, row + 1, 1, -1);
                    bool all = !last && a >= level && b >= level && c >= level && d >= level;
                    if (all) { if (run < 0) run = col; continue; }
                    if (run >= 0)
                    {
                        pieces.Add([P(x[run], y[row]), P(x[col], y[row]), P(x[col], y[row + 1]), P(x[run], y[row + 1])]);
                        run = -1;
                    }
                    if (last || (a < level && b < level && c < level && d < level)) continue;
                    var cell = new Path64();
                    Edge(cell, level, a, b, x[col], y[row], x[col + 1], y[row]);
                    Edge(cell, level, b, c, x[col + 1], y[row], x[col + 1], y[row + 1]);
                    Edge(cell, level, c, d, x[col + 1], y[row + 1], x[col], y[row + 1]);
                    Edge(cell, level, d, a, x[col], y[row + 1], x[col], y[row]);
                    if (cell.Count >= 3) pieces.Add(cell);
                }
            }
            if (pieces.Count == 0) break;   // the levels only rise

            using var path = new SKPath { FillType = SKPathFillType.EvenOdd };
            foreach (var ring in Em3dFieldBands.Union(pieces, 0.05 * unit))
                path.AddPoly([.. ring.Select(p => new SKPoint((float)(p.X / unit), (float)(p.Y / unit)))], close: true);
            paint.Color = OnPaper(FieldColor((k + 0.5) / count, pal), pal);
            canvas.DrawPath(path, paint);
        }

        static Point64 P(double px, double py) => new((long)Math.Round(px), (long)Math.Round(py));

        // A cell's side: its first corner when that is in the region, and where the level crosses it
        static void Edge(Path64 cell, double level, double from, double to, double x0, double y0, double x1, double y1)
        {
            if (from >= level) cell.Add(P(x0, y0));
            if (from >= level == to >= level) return;
            double t = (level - from) / (to - from);
            cell.Add(P(x0 + t * (x1 - x0), y0 + t * (y1 - y0)));
        }
    }

    /// <summary>What the drawing is seen on: the window's card, and a copy's background when it has one.</summary>
    /// <summary><paramref name="section"/> with the air to draw over it, where it is open above: <paramref name="air"/> metres, or with none given
    /// enough for a field to be seen in.</summary>
    public static LineCrossSection WithAir(LineCrossSection section, double? air, bool forField)
    {
        if (!HasAir(section)) return section;
        var metal = section.Problem.SignalConductors.SelectMany(c => c.Outline).Select(p => p.X).ToList();
        double board = section.Problem.Slabs.Where(s => double.IsFinite(s.YTop)).Max(s => s.YTop) - section.Problem.Slabs[0].YBottom;
        return section with { AirShown = air is > 0 and var typed ? typed : forField ? Math.Max(0.75 * board, 0.15 * (metal.Max() - metal.Min())) : null };
    }

    /// <summary>The line is open above.</summary>
    public static bool HasAir(LineCrossSection section) => section.Bore is null && section.Problem.TopGround is null;

    /// <summary>The grid to solve a field on for a drawing of this size: finer on a large one, up to where it would take too long.</summary>
    public static (int Columns, int Rows) FieldGrid(LineCrossSection section, double width, double height)
    {
        const double apart = 1.5;
        int Points(double length, int least, int most) => (int)Math.Clamp(length / apart, least, most);
        if (section.Bore is null) return (Points(width, 240, 600), Points(height, 120, 450));
        int n = Points(Math.Min(width, height), 200, 450);
        return (n, n);
    }

    /// <summary>The field over what the drawing of <paramref name="section"/> shows.</summary>
    /// <param name="drive">Each strip's voltage; null for a line at 1 V, or a pair in its odd mode.</param>
    /// <param name="over">The window to solve it over, one shown already; null for the section's own.</param>
    /// <param name="draft">As fine as this instead of in full, for a picture that follows the mouse.</param>
    /// <param name="grid">From <see cref="FieldGrid"/>; null for the coarsest finished one.</param>
    /// <param name="view">The part of the line to solve it over, of a drawing zoomed in on it.</param>
    public static CrossSectionFieldMap FieldMap(LineCrossSection section, double freqHz, bool magnetic, IReadOnlyList<double>? drive = null, CancellationToken ct = default,
        CrossSectionFieldMap? over = null, LineFieldDetail? draft = null, (int Columns, int Rows)? grid = null, LineDrawingView? view = null)
    {
        ComputeWorldBounds(section, out double x0, out double x1, out double y0, out double y1);
        if (view is not null) (x0, x1, y0, y1) = (view.XMin, view.XMax, view.YMin, view.YMax);
        // There is no field under a plane
        if (section.Window is not null && section.Problem.BottomGround is { } plane) y0 = Math.Min(Math.Max(y0, plane.Y), y1 - 0.01 * Math.Abs(y1 - plane.Y));
        // The window shown is kept across, and grows with a line that has come to reach past its top; a shell is solved to its edge
        if (over is not null && section.Bore is null) (x0, x1, y0, y1) = (over.XMin, over.XMax, over.YMin, section.Problem.TopGround is null ? Math.Max(over.YMax, y1) : y1);
        var (nx, ny) = grid ?? FieldGrid(section, 0, 0);
        if (draft is { } d) (nx, ny) = section.Bore is null ? (2 * d.Rows, d.Rows) : ((int)(1.4 * d.Rows), (int)(1.4 * d.Rows));
        var (left, right, bottom, top) = (x0, x1, y0, y1);
        return LineCalcElement.Guard(() => CrossSectionBemSolver.ComputeFieldMap(section.Problem, freqHz, left, right, bottom, top, nx, ny, draft is { FullMesh: false } ? CrossSectionBemSolver.DraftMeshSettings : null, ct: ct, magnetic: magnetic, drive: drive, potential: false));
    }

    public static SKColor Paper(bool dark) => dark ? new SKColor(0x2B, 0x2B, 0x2B) : new SKColor(0xFC, 0xFC, 0xFC);

    /// <summary><paramref name="c"/> as it looks on the paper, opaque.</summary>
    private static SKColor OnPaper(SKColor c, Palette pal)
    {
        var paper = Paper(pal.IsDark);
        byte Mix(byte over, byte under) => (byte)Math.Round((over * c.Alpha + under * (255 - c.Alpha)) / 255.0);
        return new SKColor(Mix(c.Red, paper.Red), Mix(c.Green, paper.Green), Mix(c.Blue, paper.Blue));
    }

    /// <summary>Which way the field points, at even steps on the screen, longer where it is stronger on the scale the colours use, and never too short to
    /// read. Each bends along the field line through its middle, and is turned as the drawing's two scales turn it, so it still lies along the field line drawn there.</summary>
    private static void DrawFieldArrows(SKCanvas canvas, CrossSectionFieldMap field, bool inDb, Func<double, float> toX, Func<double, float> toY)
    {
        int nx = field.Nx, ny = field.Ny;
        if (nx < 2 || ny < 2 || field.Fx.Length != nx * ny) return;
        const float step = 24f, shortest = 3.5f, longest = 11f;
        const int steps = 3;   // each way from the middle
        const double weakest = 1e-3;
        float left = toX(field.XMin), top = toY(field.YMax), width = toX(field.XMax) - left, height = toY(field.YMin) - top;
        double sx = width / (field.XMax - field.XMin), sy = height / (field.YMax - field.YMin);
        int columns = Math.Max((int)(width / step), 1), rows = Math.Max((int)(height / step), 1);
        double[] levels = Levels(field, inDb);
        using var path = new SKPath();
        for (int r = 0; r < rows; r++)
        for (int c = 0; c < columns; c++)
        {
            float u = (c + 0.5f) / columns, v = (r + 0.5f) / rows;
            int k = (int)Math.Round((1 - v) * (ny - 1)) * nx + (int)Math.Round(u * (nx - 1));
            if (field.InMetal[k] || !(field.EMagnitude[k] > weakest * field.EScale)) continue;
            float half = shortest + (longest - shortest) * (float)levels[k], head = Math.Min(4.5f, 0.9f * half);
            var middle = new SKPoint(left + u * width, top + v * height);
            if (Along(middle) is not { } way) continue;
            List<SKPoint> tail = Follow(middle, way, -half / steps), front = Follow(middle, way, half / steps);
            path.MoveTo(tail[^1]);
            for (int i = tail.Count - 2; i >= 0; i--) path.LineTo(tail[i]);
            foreach (var p in front.Skip(1)) path.LineTo(p);
            // The head lies along the last piece drawn
            var (tipX, tipY) = (front[^1].X, front[^1].Y);
            var from = front.Count > 1 ? front[^2] : tail.Count > 1 ? tail[1] : new SKPoint(tipX - way.X, tipY - way.Y);
            float piece = SKPoint.Distance(from, front[^1]), ax = (tipX - from.X) / piece, ay = (tipY - from.Y) / piece;
            path.MoveTo(tipX - head * (ax - 0.6f * ay), tipY - head * (ay + 0.6f * ax));
            path.LineTo(tipX, tipY);
            path.LineTo(tipX - head * (ax + 0.6f * ay), tipY - head * (ay - 0.6f * ax));
        }
        // The field's direction on the screen, between the grid's points; null in metal and off the map
        SKPoint? Along(SKPoint at)
        {
            double col = (at.X - left) / width * (nx - 1), row = (1 - (at.Y - top) / height) * (ny - 1);
            if (!(col >= 0 && col <= nx - 1 && row >= 0 && row <= ny - 1)) return null;
            if (field.InMetal[(int)Math.Round(row) * nx + (int)Math.Round(col)]) return null;
            int i = Math.Min((int)col, nx - 2), j = Math.Min((int)row, ny - 2), k = j * nx + i;
            double a = col - i, b = row - j;
            double Between(double[] f) => (1 - b) * ((1 - a) * f[k] + a * f[k + 1]) + b * ((1 - a) * f[k + nx] + a * f[k + nx + 1]);
            double dx = Between(field.Fx) * sx, dy = -Between(field.Fy) * sy, length = Math.Sqrt(dx * dx + dy * dy);
            return length > 0 ? new((float)(dx / length), (float)(dy / length)) : null;
        }

        // From the middle along the field line, or against it, ending at metal and where the field turns sharply, as it does across a thin strip
        List<SKPoint> Follow(SKPoint at, SKPoint way, float by)
        {
            List<SKPoint> points = [at];
            for (int i = 0; i < steps; i++)
            {
                if (Along(new(at.X + way.X * by / 2, at.Y + way.Y * by / 2)) is not { } next || next.X * way.X + next.Y * way.Y < 0.5f) break;
                at = new(at.X + next.X * by, at.Y + next.Y * by);
                if (Along(at) is not { } there || there.X * next.X + there.Y * next.Y < 0.5f) break;
                points.Add(at);
                way = there;
            }
            return points;
        }

        // White on a dark edge shows on every colour of the scale
        using var pen = new SKPaint { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        (pen.Color, pen.StrokeWidth) = (new SKColor(0, 0, 0, 130), 2.8f);
        canvas.DrawPath(path, pen);
        (pen.Color, pen.StrokeWidth) = (SKColors.White, 1.2f);
        canvas.DrawPath(path, pen);
    }

    private static void DrawFieldLegend(SKCanvas canvas, float x, float y, float available, int? bands, bool inDb, bool magnetic, Palette pal)
    {
        float barH = Math.Min(Math.Max(available * 0.55f, 48f), 120f);
        if (bands is { } count)
        {
            // From the top down, each band to the bottom, so that no hairline shows between two
            using var paint = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true };
            for (int k = count - 1; k >= 0; k--)
            {
                paint.Color = OnPaper(FieldColor((k + 0.5) / count, pal), pal);
                canvas.DrawRect(new SKRect(x, y + barH * (count - 1 - k) / count, x + 10f, y + barH), paint);
            }
        }
        else
        {
            using var legend = new SKBitmap(1, 64);
            for (int i = 0; i < 64; i++) legend.SetPixel(0, i, FieldColor(1.0 - i / 63.0, pal));
            canvas.DrawBitmap(legend, new SKRect(x, y, x + 10f, y + barH));
        }
        using var legendFont = new SKFont(SkiaFonts.PlexRegular, 9.5f);
        using var legendInk = new SKPaint { Color = pal.SubtleInk, IsAntialias = true };
        canvas.DrawText(inDb ? "0 dB" : "max", x + 14f, y + 8f, legendFont, legendInk);
        canvas.DrawText(inDb ? string.Create(CultureInfo.InvariantCulture, $"−{DbShown:0} dB") : "0", x + 14f, y + barH, legendFont, legendInk);
        canvas.DrawText(magnetic ? "|H|" : "|E|", x, y + barH + 13f, legendFont, legendInk);
    }

    /// <summary>A short viridis ramp: dark purple through teal to yellow.</summary>
    private static readonly (double r, double g, double b)[] ElectricRamp =
        [(0.267, 0.005, 0.329), (0.190, 0.407, 0.557), (0.208, 0.719, 0.471), (0.993, 0.906, 0.144)];

    /// <summary>H's own, so the two are not taken for each other: navy through magenta to pale pink. It rises in lightness as E's does, and
    /// has no orange, which is the metal's.</summary>
    private static readonly (double r, double g, double b)[] MagneticRamp =
        [(0.060, 0.070, 0.300), (0.400, 0.130, 0.560), (0.860, 0.240, 0.560), (1.000, 0.850, 0.900)];

    private static SKColor FieldColor(double t, Palette pal)
    {
        var stops = pal.FieldRamp;
        double x = Math.Clamp(t, 0.0, 1.0) * (stops.Length - 1);
        int i = Math.Min((int)x, stops.Length - 2);
        double f = x - i;
        return new SKColor(
            (byte)((stops[i].r + (stops[i + 1].r - stops[i].r) * f) * 255),
            (byte)((stops[i].g + (stops[i + 1].g - stops[i].g) * f) * 255),
            (byte)((stops[i].b + (stops[i + 1].b - stops[i].b) * f) * 255), pal.IsDark ? (byte)210 : (byte)185);
    }

    private static void DrawDielectricSlabs(
        SKCanvas canvas, CrossSectionProblem prob,
        float left, float right, Func<double, float> toY, bool labels, Palette pal)
    {
        using var textFont = new SKFont(SkiaFonts.PlexRegular, 10.5f);
        using var textPaint = new SKPaint { Color = pal.SubtleInk, IsAntialias = true };
        using var strokePaint = new SKPaint { Color = pal.DielectricEdge, Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = true };

        int slabIdx = 0;
        foreach (var slab in prob.Slabs)
        {
            if (double.IsInfinity(slab.YTop) || slab.Material == DispersiveDielectric.Air) continue;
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
            if (labels && rect.Height >= 12f)
            {
                string matText = string.Create(CultureInfo.InvariantCulture, $"εr {slab.Material.EpsRRef:0.###}");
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

        foreach (var dp in prob.DielectricPolygons)
        {
            if (dp.Outline.Count < 3) continue;
            using var path = new SKPath();
            for (int i = 0; i < dp.Outline.Count; i++)
            {
                float px = toX(dp.Outline[i].X);
                float py = toY(dp.Outline[i].Y);
                if (i == 0) path.MoveTo(px, py);
                else path.LineTo(px, py);
            }
            path.Close();

            canvas.DrawPath(path, fill);
            canvas.DrawPath(path, stroke);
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
        using var font = new SKFont(SkiaFonts.PlexBold, 9.5f);
        if (visMaxX - visMinX >= Math.Max(26f, font.MeasureText(label) + 4f) && maxY - minY >= 11f)
        {
            using var ink = new SKPaint { Color = labelCol, IsAntialias = true };
            canvas.DrawText(label, 0.5f * (visMinX + visMaxX), 0.5f * (minY + maxY) + 3.2f, SKTextAlign.Center, font, ink);
        }

        if (clipLeft.HasValue && clipRight.HasValue)
            canvas.Restore();
    }

    /// <summary>The section's own dimensions: widths and gaps in a lane under the board, or over it, and heights beside it.</summary>
    private static void DrawDimensions(
        SKCanvas canvas, SKRect bounds, LineCrossSection section, float slabLeft, float slabRight,
        Func<double, float> toX, Func<double, float> toY, LineCrossSectionRenderOptions opt, Palette pal, SKRect? window = null)
    {
        using var line = new SKPaint { Color = pal.DimLine, Style = SKPaintStyle.Stroke, StrokeWidth = 1.0f, IsAntialias = true };
        using var font = new SKFont(SkiaFonts.PlexSemiBold, 10f);
        using var ink = new SKPaint { Color = pal.DimText, IsAntialias = true };

        var problem = section.Problem;
        double top = problem.Slabs.Where(s => !double.IsInfinity(s.YTop)).Max(s => s.YTop);
        foreach (var c in problem.SignalConductors) top = Math.Max(top, c.Outline.Max(pt => pt.Y));
        double bottom = problem.Slabs.Min(s => s.YBottom);
        if (section.Bore is { } bore) (top, bottom) = (bore.Outside, -bore.Outside);
        float over = Math.Max(toY(top) - (problem.TopGround is null ? 0f : 14f) - 20f, bounds.Top + 20f);
        float under = Math.Min(toY(bottom) + (problem.BottomGround is null ? 0f : 14f) + 18f, bounds.Bottom - 30f);
        if (window is { } w) under = Math.Min(w.Bottom + PlaneThickPx + 18f, bounds.Bottom - 30f);
        // A dimension with an end out of sight would measure what is not shown
        bool Shows(CrossSectionDimension d) => window is not { } seen || (d.Side is DimensionSide.Above or DimensionSide.Below
            ? Math.Min(toX(d.From), toX(d.To)) >= seen.Left - 0.5f && Math.Max(toX(d.From), toX(d.To)) <= seen.Right + 0.5f
              && toY(d.At) >= seen.Top && toY(d.At) <= seen.Bottom + 0.5f
            : Math.Min(toY(d.From), toY(d.To)) >= seen.Top - 0.5f && Math.Max(toY(d.From), toY(d.To)) <= seen.Bottom + 0.5f
              && (double.IsNaN(d.At) || toX(d.At) >= seen.Left && toX(d.At) <= seen.Right));

        List<(float X0, float X1, float YFeature, string Text)> above = [], below = [];
        List<(float X, float Y, string Text, bool Left)> beside = [];
        foreach (var d in section.Dimensions.Where(Shows))
        {
            string text = $"{d.Name} {Fmt(d.Metres, opt)}";
            switch (d.Side)
            {
                case DimensionSide.Above: above.Add((toX(d.From), toX(d.To), toY(d.At), text)); break;
                case DimensionSide.Below: below.Add((toX(d.From), toX(d.To), toY(d.At), text)); break;
                default:
                    bool left = d.Side == DimensionSide.Left;
                    float edge = double.IsNaN(d.At) ? left ? slabLeft : slabRight : toX(d.At);
                    DrawVerticalDim(canvas, left ? slabLeft - SideDimGap : slabRight + SideDimGap, toY(d.To), toY(d.From), text, left, edge, edge, line, beside);
                    break;
            }
        }
        DrawHorizontalLane(canvas, above, over, labelBelow: false, line, font, ink);
        DrawHorizontalLane(canvas, below, under, labelBelow: true, line, font, ink);
        DrawVerticalLabels(canvas, beside, font, ink);
    }

    private static void DrawVerticalLabels(
        SKCanvas canvas, List<(float X, float Y, string Text, bool Left)> labels, SKFont font, SKPaint ink)
    {
        foreach (bool left in new[] { true, false })
        {
            var side = labels.Where(l => l.Left == left).OrderBy(l => l.Y).ToList();
            for (int pass = 0; pass < 4; pass++)
            {
                for (int i = 1; i < side.Count; i++)
                {
                    float gap = side[i].Y - side[i - 1].Y;
                    if (gap >= 13f) continue;
                    float push = 0.5f * (13f - gap);
                    var prev = side[i - 1];
                    var cur = side[i];
                    side[i - 1] = (prev.X, prev.Y - push, prev.Text, prev.Left);
                    side[i] = (cur.X, cur.Y + push, cur.Text, cur.Left);
                }
            }
            foreach (var label in side)
                canvas.DrawText(label.Text, label.X, label.Y, label.Left ? SKTextAlign.Right : SKTextAlign.Left, font, ink);
        }
    }

    private static void DrawHorizontalLane(
        SKCanvas canvas,
        List<(float X0, float X1, float YFeature, string Text)> dims,
        float y, bool labelBelow, SKPaint line, SKFont font, SKPaint ink)
    {
        dims.Sort((a, b) => Math.Min(a.X0, a.X1).CompareTo(Math.Min(b.X0, b.X1)));
        var labels = new List<(float Left, float Right, float Center, string Text, float SpanL, float SpanR, bool Row2)>();
        const float arrowClear = 14f;
        for (int i = 0; i < dims.Count; i++)
        {
            var dim = dims[i];
            DrawHorizontalDim(canvas, dim.X0, dim.X1, y, dim.YFeature, line);
            float l = Math.Min(dim.X0, dim.X1);
            float r = Math.Max(dim.X0, dim.X1);
            // MeasureText runs a little short of the drawn glyphs, and the arrowheads
            // sit inside the span, so the fit test keeps a margin on both counts.
            float tw = font.MeasureText(dim.Text) + 4f;
            float center = 0.5f * (l + r);
            // A span that cannot hold its value between the arrowheads parks the value
            // outside, on a side that has no neighbouring dimension.
            if (tw + 2f * arrowClear > r - l)
            {
                bool neighbourOnRight = false;
                bool neighbourOnLeft = false;
                for (int j = 0; j < dims.Count; j++)
                {
                    if (j == i) continue;
                    float ol = Math.Min(dims[j].X0, dims[j].X1);
                    float or = Math.Max(dims[j].X0, dims[j].X1);
                    if (ol >= r - 0.5f) neighbourOnRight = true;
                    if (or <= l + 0.5f) neighbourOnLeft = true;
                }
                if (!neighbourOnLeft)
                    center = l - 6f - 0.5f * tw;
                else if (!neighbourOnRight)
                    center = r + 6f + 0.5f * tw;
            }
            labels.Add((center - 0.5f * tw, center + 0.5f * tw, center, dim.Text, l, r, false));
        }

        SeparateLabels(labels);

        // A value boxed in by neighbours cannot park outside. It moves to a second text
        // row so it stays clear of the arrows and of the values beside it.
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < labels.Count; i++)
            {
                var label = labels[i];
                if (label.Row2) continue;
                bool parkedOutside = label.Right <= label.SpanL + 1f || label.Left >= label.SpanR - 1f;
                bool clearsArrows = label.Left >= label.SpanL + arrowClear && label.Right <= label.SpanR - arrowClear;
                bool hitsArrow = !parkedOutside && !clearsArrows;
                bool hitsOther = false;
                for (int j = 0; j < labels.Count; j++)
                {
                    if (j == i || labels[j].Row2) continue;
                    if (label.Left < labels[j].Right + 4f && label.Right > labels[j].Left - 4f)
                        hitsOther = true;
                }
                if (hitsArrow || hitsOther)
                    labels[i] = label with { Row2 = true };
            }
        }
        SeparateLabels(labels, row2: true);

        float textY = labelBelow ? y + 12f : y - 4f;
        // A top lane's second row drops below the dimension line. Lifting it would run
        // the value into the outer lane above, such as C3 over W2.
        float textY2 = labelBelow ? y + 24f : y + 12f;
        foreach (var label in labels)
            canvas.DrawText(label.Text, label.Center, label.Row2 ? textY2 : textY, SKTextAlign.Center, font, ink);
    }

    private static void SeparateLabels(List<(float Left, float Right, float Center, string Text, float SpanL, float SpanR, bool Row2)> labels, bool row2 = false)
    {
        var order = new List<int>();
        for (int i = 0; i < labels.Count; i++)
            if (labels[i].Row2 == row2) order.Add(i);
        for (int pass = 0; pass < 4; pass++)
        {
            for (int n = 1; n < order.Count; n++)
            {
                int i = order[n - 1];
                int j = order[n];
                float overlap = labels[i].Right + 6f - labels[j].Left;
                if (overlap <= 0f) continue;
                var prev = labels[i];
                var cur = labels[j];
                labels[i] = (prev.Left - 0.5f * overlap, prev.Right - 0.5f * overlap, prev.Center - 0.5f * overlap, prev.Text, prev.SpanL, prev.SpanR, prev.Row2);
                labels[j] = (cur.Left + 0.5f * overlap, cur.Right + 0.5f * overlap, cur.Center + 0.5f * overlap, cur.Text, cur.SpanL, cur.SpanR, cur.Row2);
            }
        }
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

    private static void DrawVerticalDim(
        SKCanvas canvas, float x, float y0, float y1, string text, bool leftSide,
        float xFeature0, float xFeature1,
        SKPaint line,
        List<(float X, float Y, string Text, bool Left)> labels)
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
        labels.Add((leftSide ? x - SideLabelGap : x + SideLabelGap, midY, text, leftSide));
    }

    private static void DrawHorizontalDim(
        SKCanvas canvas, float x0, float x1, float y, float yFeature, SKPaint line)
    {
        float l = Math.Min(x0, x1);
        float r = Math.Max(x0, x1);
        DrawGuide(canvas, l, yFeature, y, line);
        DrawGuide(canvas, r, yFeature, y, line);
        bool outside = r - l < 18f;
        canvas.DrawLine(outside ? l - 8f : l, y, outside ? r + 8f : r, y, line);
        DrawArrow(canvas, l, y, outside ? -1f : 1f, 0f, line);
        DrawArrow(canvas, r, y, outside ? 1f : -1f, 0f, line);
    }

    /// <summary>Guide from the measured edge to its dimension line.</summary>
    private static void DrawGuide(SKCanvas canvas, float x, float yFeature, float yLane, SKPaint line)
    {
        float sign = yLane < yFeature ? -1f : 1f;
        canvas.DrawLine(x, yFeature + 2f * sign, x, yLane + 4f * sign, line);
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

    internal static string Fmt(double metres, LineCrossSectionRenderOptions opt) => Fmt(metres, opt.UnitName, opt.UnitMetres);

    private static string Fmt(double metres, string unitName, double unitMetres) =>
        (metres / unitMetres).ToString("G4", CultureInfo.InvariantCulture) + " " + unitName;

    private sealed record Palette(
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
        SKColor FinishFill,
        SKColor SubtleInk,
        SKColor OnMetalInk,
        SKColor DimLine,
        SKColor DimText,
        bool IsDark)
    {
        public (double r, double g, double b)[] FieldRamp { get; init; } = ElectricRamp;

        public static Palette ForTheme(bool dark) => dark
            ? new(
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
                FinishFill:         new(0xE8, 0xE2, 0xC4),
                SubtleInk:          new(0x9E, 0xAD, 0xBC),
                OnMetalInk:         new(0x1A, 0x10, 0x06),
                DimLine:            new(0x88, 0x98, 0xAA),
                DimText:            new(0xC9, 0xD5, 0xE2),
                IsDark:             true)
            : new(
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
                FinishFill:         new(0x8E, 0x8E, 0x86),
                SubtleInk:          new(0x47, 0x55, 0x69),
                OnMetalInk:         new(0xFF, 0xFA, 0xF2),
                DimLine:            new(0x52, 0x61, 0x71),
                DimText:            new(0x24, 0x30, 0x3F),
                IsDark:             false);
    }
}
