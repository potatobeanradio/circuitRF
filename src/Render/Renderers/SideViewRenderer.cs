using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.SideView;
using CircuitRF.Engine.Em3d;
using SkiaSharp;

namespace CircuitRF.Render;

/// <summary>One picture of a cut: what it met, and where it goes on the screen.</summary>
/// <param name="Along">Across the picture, DBU: the layout's own x or y for a cut along one, else the distance along the drawn line.</param>
/// <param name="Up">Heights, DBU over the top of the layout's metal.</param>
/// <param name="AlongOrigin">Where the cut starts on <paramref name="Along"/>, DBU.</param>
/// <param name="OwnRuler">The picture is not lined up with the layout above it, so it has a ruler of its own.</param>
public sealed record SideViewFrame(IReadOnlyList<SidePiece> Pieces, LayoutViewport Along, LayoutViewport Up, double AlongOrigin, double ZeroM,
                                   int DbuPerMicron, LayoutUnit Unit, bool OwnRuler, SidePiece? Under, string? Message)
{
    /// <summary>The layout's snap, for the grid across; 0 draws none.</summary>
    public long GridDbu { get; init; }

    private double Dbu => DbuPerMicron * 1e6;
    public float X(double along) => (float)(SideViewRenderer.Left + Along.WorldToScreenX(along * Dbu + AlongOrigin));
    public float Y(double z) => (float)((OwnRuler ? SideViewRenderer.Top : 0) + Up.WorldToScreenY((z - ZeroM) * Dbu));
}

/// <summary>Draws the side view: a cut through a layout at its true heights, with a height ruler on the left.</summary>
public static class SideViewRenderer
{
    public const double Left = LayoutRulerRenderer.VerticalThickness, Top = LayoutRulerRenderer.Thickness;

    // What a material looks like where its technology states no color.
    private static readonly (string Word, uint Rgb)[] Looks =
    [
        ("solder", 0xA9B1BD), ("sac", 0xA9B1BD), ("sn", 0xA9B1BD), ("copper", 0xD88A5B), ("cu", 0xD88A5B), ("gold", 0xE3B93B), ("au", 0xE3B93B),
        ("alum", 0xC9CFD8), ("gaas", 0x6E7487), ("silicon", 0x8E97B5), ("sic", 0x7C88A0), ("gan", 0x7C88A0), ("mold", 0x5D6068), ("epoxy", 0xC7B98F),
        ("underfill", 0xD9C98F), ("fr-4", 0x9CC3AE), ("fr4", 0x9CC3AE), ("module", 0xD9CBA3), ("ild", 0xC9DDEB), ("nitride", 0xBFD0E6),
    ];

    private static readonly uint[] Insulators = [0xBFD3C6, 0xC9D3BC, 0xDCD3BA, 0xC5D0D8, 0xD5CDBF, 0xC4D8D2];

    /// <summary>The color a material is drawn in.</summary>
    public static SKColor ColorOf(SideViewItem item)
    {
        if (MaterialValidation.ParseColour(item.Color) is { } own) return new(own.R, own.G, own.B);
        string name = item.Material.ToLowerInvariant();
        foreach (var (word, rgb) in Looks) if (word.Length > 2 ? name.Contains(word, StringComparison.Ordinal) : name == word) return new(0xFF000000 | rgb);
        return item.Kind == SideViewKind.Dielectric ? new(0xFF000000 | Insulators[name.Sum(c => c) % Insulators.Length]) : new(0xFFB9BCC2);
    }

    /// <param name="paper">Whether to paint the background; without it a copy lies on whatever it is pasted on.</param>
    public static void Draw(SKCanvas canvas, (double W, double H) size, SideViewFrame f, LayoutRenderTheme theme, bool paper = true)
    {
        canvas.Save();
        try
        {
            float w = (float)size.W, h = (float)size.H, left = (float)Left, top = f.OwnRuler ? (float)Top : 0;
            canvas.ClipRect(new(0, 0, w, h));
            using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = theme.Background };
            if (paper) canvas.DrawRect(0, 0, w, h, fill);
            using var font = new SKFont(SkiaFonts.PlexRegular, 11);

            canvas.Save();
            canvas.ClipRect(new(left, top, w, h));
            if (f.GridDbu > 0)
            {
                canvas.Save();
                canvas.Translate(left, top);
                LayoutRenderer.DrawGrid(canvas, f.GridDbu, f.Along, HeightStep(f), f.Up, theme);
                canvas.Restore();
            }
            using var edge = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 0.6f };
            // Air is hollowed out of the insulators under it rather than painted over them.
            var hollows = f.Pieces.Select((p, i) => (p, i)).Where(p => p.p.Item.Kind == SideViewKind.Air).Select(p => (Path: PathOf(p.p, f), p.i)).ToList();
            for (int i = 0; i < f.Pieces.Count; i++)
            {
                var p = f.Pieces[i];
                if (p.Item.Kind == SideViewKind.Air) continue;
                using var path = PathOf(p, f);
                if (p.Item.Kind == SideViewKind.Dielectric)
                    foreach (var hollow in hollows)
                        if (hollow.i > i && path.Bounds.IntersectsWith(hollow.Path.Bounds)) path.Op(hollow.Path, SKPathOp.Difference, path);
                if (path.Bounds.Right < left || path.Bounds.Left > w || path.Bounds.Bottom < top || path.Bounds.Top > h) continue;
                var c = ColorOf(p.Item);
                fill.Color = p.Beyond ? c.WithAlpha(70) : c;
                canvas.DrawPath(path, fill);
                // A film too thin to see is still there.
                edge.Color = path.Bounds.Height < 1 ? fill.Color : new SKColor(40, 40, 40, (byte)(p.Beyond ? 60 : 120));
                // A dark outline would swamp a line this thin.
                if (p.Item.Kind == SideViewKind.Wire && !p.Beyond) edge.Color = new SKColor((byte)(c.Red * 0.7), (byte)(c.Green * 0.7), (byte)(c.Blue * 0.7), 160);
                else if (p.Beyond) edge.Color = fill.Color;
                canvas.DrawPath(path, edge);
            }
            foreach (var hollow in hollows) hollow.Path.Dispose();
            DrawNames(canvas, f, (left, top, w, h), font, theme, paper);
            // Heights are seldom drawn as lengths are, and a picture that does not say so looks wrong.
            double stretch = f.Up.Zoom / f.Along.Zoom;
            string times = stretch.ToString(stretch >= 10 ? "0" : stretch >= 0.95 ? "0.#" : "0.##", System.Globalization.CultureInfo.InvariantCulture);
            if (f.Pieces.Count > 0 && times != "1")
            {
                using var note = new SKPaint { IsAntialias = true, Color = theme.RulerText.WithAlpha(170) };
                canvas.DrawText("Heights × " + times, w - 8, top + 15, SKTextAlign.Right, font, note);
            }
            if (f.Under is { } u) DrawUnder(canvas, f, u, (left, top, w, h), font, theme);
            if (f.Message is { Length: > 0 } message)
            {
                using var text = new SKPaint { IsAntialias = true, Color = theme.RulerText };
                canvas.DrawText(Fit(message, font, w - left - 24), (left + w) / 2, (top + h) / 2, SKTextAlign.Center, font, text);
            }
            canvas.Restore();

            canvas.Save();
            canvas.Translate(0, top);
            LayoutRulerRenderer.Draw(canvas, (Left, size.H - top), LayoutRulerOrientation.Vertical, f.Up, f.DbuPerMicron, f.Unit, null, theme, wholeLabels: true, paper: paper);
            canvas.Restore();
            if (f.OwnRuler)
            {
                canvas.Save();
                canvas.Translate(left, 0);
                LayoutRulerRenderer.Draw(canvas, (size.W - Left, Top), LayoutRulerOrientation.Horizontal, f.Along, f.DbuPerMicron, f.Unit, null, theme, paper: paper);
                canvas.Restore();
                fill.Color = theme.RulerBackground;
                if (paper) canvas.DrawRect(0, 0, left, top, fill);
            }
        }
        finally { canvas.Restore(); }
    }

    // Heights have no snap: the finest step is about a micrometer, a round number of the layout's unit so the grid falls on the ruler's marks.
    private static long HeightStep(SideViewFrame f)
    {
        long step = LayoutUnits.ToDbu(1m, f.Unit, f.DbuPerMicron);
        while (step > f.DbuPerMicron && step % 10 == 0) step /= 10;
        return Math.Max(1, step);
    }

    /// <summary>What is under a point of the picture: what is painted last there, and near enough for a thin film.</summary>
    public static SidePiece? HitTest(SideViewFrame f, double x, double y)
    {
        if (x < Left || f.OwnRuler && y < Top) return null;
        SidePiece? near = null;
        foreach (var p in f.Pieces.Reverse())
        {
            using var path = PathOf(p, f);
            if (path.Contains((float)x, (float)y)) return p.Item.Kind == SideViewKind.Air ? null : near ?? p;
            var b = path.Bounds;
            if (b.Height < 6 && p.Item.Kind is SideViewKind.Metal or SideViewKind.Wire && x >= b.Left && x <= b.Right && y >= b.Top - 2 && y <= b.Bottom + 2) near ??= p;
        }
        return near;
    }

    /// <summary>What a thing is, in two lines: which, and its material and size.</summary>
    public static (string Name, string Size) Describe(SideViewFrame f, SidePiece p)
    {
        var words = (p.Item.Wire ?? p.Item.Name).Split('/').ToList();
        // A level's pieces are numbered as they come; the number says nothing.
        if (p.Item.Kind is SideViewKind.Metal or SideViewKind.Dielectric && words.Count > 1 && words[^1].All(char.IsDigit)) words.RemoveAt(words.Count - 1);
        string Length(double m) => LayoutUnits.Format((long)Math.Round(m * f.DbuPerMicron * 1e6), f.Unit, f.DbuPerMicron) + " " + LayoutUnits.Suffix(f.Unit);
        var all = p.Rings.SelectMany(r => r).ToList();
        string size = p.Item.Kind switch
        {
            SideViewKind.Wire when p.Item.Primitive is Em3dSweep s => $"{Length(s.Diameter)} diameter · top {Length(s.Path.Max(q => q.Z) + s.Diameter / 2 - f.ZeroM)} up",
            SideViewKind.Bump => $"{Length(Math.Round(Across(p.Item.Primitive), 7))} wide · {Length(p.Item.Box.Z1 - p.Item.Box.Z0)} high",
            _ => $"{Length(all.Max(q => q.Y) - all.Min(q => q.Y))} thick",
        };
        return (string.Join(' ', words), $"{p.Item.Material} · {size}");
    }

    // Corner to corner: a round bump is drawn with flat sides.
    private static double Across(Em3dPrimitive shape)
    {
        var at = shape switch
        {
            Em3dPolyhedron h => h.Vertices.Select(v => new Point2(v.X, v.Y)).ToList(),
            Em3dExtrudedPolygon e => [.. e.Outline],
            _ => [],
        };
        if (at.Count <= 4) { var b = Em3dProblem.Bounds(shape); return Math.Min(b.X1 - b.X0, b.Y1 - b.Y0); }
        double x = at.Average(q => q.X), y = at.Average(q => q.Y);
        return 2 * at.Max(q => Math.Sqrt((q.X - x) * (q.X - x) + (q.Y - y) * (q.Y - y)));
    }

    private static SKPath PathOf(SidePiece p, SideViewFrame f)
    {
        if (p.Width > 0) return WireOf(p, f);
        var path = new SKPath { FillType = SKPathFillType.EvenOdd };
        foreach (var ring in p.Rings) path.AddPoly([.. ring.Select(q => new SKPoint(f.X(q.X), f.Y(q.Y)))], true);
        return path;
    }

    // Widened at its true size and then put on the screen, whose two scales differ.
    private static SKPath WireOf(SidePiece p, SideViewFrame f)
    {
        const double um = 1e6;
        var origin = p.Rings[0][0];
        using var line = new SKPath();
        line.MoveTo(0, 0);
        foreach (var q in p.Rings[0].Skip(1)) line.LineTo((float)((q.X - origin.X) * um), (float)((q.Y - origin.Y) * um));
        // Seen end on.
        if (line.Bounds is { Width: < 1e-3f, Height: < 1e-3f }) line.LineTo(0, 1e-3f);
        using var pen = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = (float)(p.Width * um), StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round };
        var wide = new SKPath();
        pen.GetFillPath(line, wide, 50f);
        using (var one = wide.Simplify()) if (one is not null) { wide.Dispose(); wide = new SKPath(one); }
        float x = f.X(origin.X), y = f.Y(origin.Y);
        wide.Transform(SKMatrix.CreateScaleTranslation((float)((f.X(origin.X + 1e-3) - x) / 1e3), (float)((f.Y(origin.Y + 1e-3) - y) / 1e3), x, y));
        return wide;
    }

    private static void DrawNames(SKCanvas canvas, SideViewFrame f, (float L, float T, float R, float B) area, SKFont font, LayoutRenderTheme theme, bool paper)
    {
        using var ink = new SKPaint { IsAntialias = true, Color = theme.RulerText };
        using var halo = new SKPaint { IsAntialias = true, Color = theme.Background.WithAlpha(210) };
        var taken = new List<SKRect>();
        // Beside each part, where its body ends. The inmost first: it has the least room.
        foreach (var g in f.Pieces.Where(p => p.Item.Part.Length > 0 && p.Item.Kind is SideViewKind.Dielectric or SideViewKind.Metal).GroupBy(p => p.Item.Part)
                          .OrderByDescending(g => g.Key.Count(c => c == '/')).ThenBy(g => g.Key, StringComparer.Ordinal))
        {
            var points = g.SelectMany(p => p.Rings).SelectMany(r => r).ToList();
            float x = f.X(points.Max(q => q.X)) + 8, y = (f.Y(points.Min(q => q.Y)) + f.Y(points.Max(q => q.Y))) / 2;
            string name = g.Key[(g.Key.LastIndexOf('/') + 1)..];
            float width = font.MeasureText(name);
            if (f.X(points.Min(q => q.X)) > area.R || x < area.L) continue;
            x = Math.Min(x, area.R - width - 4);
            var box = new SKRect(x - 2, y - 7, x + width + 2, y + 7);
            for (int k = 1; k < 12 && taken.Any(t => t.IntersectsWith(box)); k++) box = new(box.Left, y - 7 + (k % 2 == 1 ? 1 : -1) * (k + 1) / 2 * 15, box.Right, y + 7 + (k % 2 == 1 ? 1 : -1) * (k + 1) / 2 * 15);
            if (box.Top < area.T || box.Bottom > area.B || taken.Any(t => t.IntersectsWith(box))) continue;
            taken.Add(box);
            if (paper) canvas.DrawRoundRect(box, 2, 2, halo);
            canvas.DrawText(name, box.Left + 2, box.MidY + 4, SKTextAlign.Left, font, ink);
        }
    }

    private static void DrawUnder(SKCanvas canvas, SideViewFrame f, SidePiece u, (float L, float T, float R, float B) area, SKFont font, LayoutRenderTheme theme)
    {
        using var ring = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.8f, Color = new(0xFF1E78D7) };
        // All of the wire, not the ball the pointer is on.
        var whole = u.Item.Wire is { } wire ? f.Pieces.Where(p => p.Item.Wire == wire).ToList() : [u];
        var at = SKRect.Empty;
        foreach (var p in whole)
        {
            using var path = PathOf(p, f);
            canvas.DrawPath(path, ring);
            at = at.IsEmpty ? path.Bounds : SKRect.Union(at, path.Bounds);
        }
        var (name, size) = Describe(f, u.Item.Wire is not null ? whole.FirstOrDefault(p => p.Item.Primitive is Em3dSweep) ?? u : u);
        float width = Math.Max(font.MeasureText(name), font.MeasureText(size)) + 14, height = 36;
        // Clear of the thing itself: over it, or beside it where there is no room over it.
        float x = Math.Clamp((Math.Max(at.Left, area.L) + Math.Min(at.Right, area.R)) / 2 - width / 2, area.L + 4, Math.Max(area.L + 4, area.R - width - 4)), y = at.Top - height - 8;
        if (y < area.T + 4)
            (x, y) = at.Right + 10 + width < area.R ? (Math.Max(at.Right, area.L) + 10, Math.Clamp(at.MidY - height / 2, area.T + 4, Math.Max(area.T + 4, area.B - height - 4)))
                   : at.Left - 10 - width > area.L ? (at.Left - 10 - width, Math.Clamp(at.MidY - height / 2, area.T + 4, Math.Max(area.T + 4, area.B - height - 4)))
                   : (x, area.T + 4);
        var box = SKRect.Create(x, y, width, height);
        using var paper = new SKPaint { IsAntialias = true, Color = new(0xFFFFFFF2) };
        using var line = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, Color = SKColors.Gray };
        using var ink = new SKPaint { IsAntialias = true, Color = new(0xFF202020) };
        canvas.DrawRoundRect(box, 3, 3, paper);
        canvas.DrawRoundRect(box, 3, 3, line);
        canvas.DrawText(name, box.Left + 7, box.Top + 14, SKTextAlign.Left, font, ink);
        canvas.DrawText(size, box.Left + 7, box.Top + 29, SKTextAlign.Left, font, ink);
    }

    private static string Fit(string text, SKFont font, float width)
    {
        if (font.MeasureText(text) <= width) return text;
        while (text.Length > 1 && font.MeasureText(text + "…") > width) text = text[..^1];
        return text + "…";
    }
}
