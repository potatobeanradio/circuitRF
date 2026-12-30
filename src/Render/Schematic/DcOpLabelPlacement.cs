using SkiaSharp;

namespace CircuitRF.Render;

/// <summary>
/// Moves the DC operating-point values clear of the net names they would be written over. A value that covers no net
/// name stays where the run put it. World units throughout, so where a value goes does not change with the zoom.
/// </summary>
internal static class DcOpLabelPlacement
{
    internal const float NetNameWorldHeight = 65f;
    private const float ValueWorldHeight = (float)SchematicComponent.LabelWorldHeight;
    private const float Gap = 10f;

    /// <summary>The labels as drawn. <paramref name="netNameAt"/> overrides a net name's position while it is dragged.</summary>
    public static IReadOnlyList<DcOpLabel> Clear(IReadOnlyList<DcOpLabel> labels, SchematicModel model,
        IReadOnlyDictionary<string, (double X, double Y)>? netNameAt = null)
    {
        if (labels.Count == 0 || model.NetLabels.Count == 0) return labels;

        using var nameFont  = new SKFont(SkiaFonts.PlexItalic,  NetNameWorldHeight);
        using var valueFont = new SKFont(SkiaFonts.PlexRegular, ValueWorldHeight);

        var names = new List<SKRect>(model.NetLabels.Count);
        foreach (var n in model.NetLabels)
        {
            var (x, y) = netNameAt is not null && netNameAt.TryGetValue(n.Id, out var at) ? at : (n.X, n.Y);
            names.Add(TextBox(nameFont, n.Name, x, y));
        }

        var boxes = new SKRect[labels.Count];
        var moved = new List<int>();
        for (int i = 0; i < labels.Count; i++)
        {
            boxes[i] = TextBox(valueFont, labels[i].Text, labels[i].X, labels[i].Y);
            if (Hits(names, boxes[i])) moved.Add(i);
        }
        if (moved.Count == 0) return labels;

        var drawing = Drawing(model, valueFont);
        var result  = labels.ToArray();
        foreach (int i in moved)
        {
            SKRect home = boxes[i];
            SKRect? best = null, fallback = null;
            // Beside, above or below any net name near by; the nearest place clear of everything wins, and failing
            // that the nearest clear of the net names.
            var reach = SKRect.Inflate(home, home.Width + Gap, home.Height * 2);
            foreach (var n in names)
            {
                if (!n.IntersectsWith(reach)) continue;
                Try(SKRect.Create(home.Left, n.Top - Gap - home.Height, home.Width, home.Height));
                Try(SKRect.Create(n.Right + Gap, home.Top, home.Width, home.Height));
                Try(SKRect.Create(n.Left - Gap - home.Width, home.Top, home.Width, home.Height));
                Try(SKRect.Create(home.Left, n.Bottom + Gap, home.Width, home.Height));
            }
            if ((best ?? fallback) is not { } to) continue;
            boxes[i]  = to;
            result[i] = labels[i] with { X = labels[i].X + (to.Left - home.Left), Y = labels[i].Y + (to.Top - home.Top) };

            void Try(SKRect r)
            {
                if (Hits(names, r)) return;
                for (int k = 0; k < boxes.Length; k++)
                    if (k != i && boxes[k].IntersectsWith(r)) return;
                if (Nearer(r, fallback)) fallback = r;
                if (Nearer(r, best) && !Hits(drawing, r)) best = r;
            }

            bool Nearer(SKRect r, SKRect? than) => than is not { } t || Distance(r) < Distance(t);
            float Distance(SKRect r) => Math.Abs(r.Left - home.Left) + Math.Abs(r.Top - home.Top);
        }
        return result;
    }

    /// <summary>What a moved value should not land on if it can help it: symbols, their label rows, and wires.</summary>
    private static List<SKRect> Drawing(SchematicModel model, SKFont font)
    {
        var boxes = new List<SKRect>();
        foreach (var c in model.Components)
        {
            boxes.Add(new SKRect((float)c.GlyphBbMinX, (float)c.GlyphBbMinY, (float)c.GlyphBbMaxX, (float)c.GlyphBbMaxY));
            for (int i = 0; i < c.Labels.Count; i++)
            {
                if (string.IsNullOrEmpty(c.Labels[i])) continue;
                var (dx, dy) = SchematicComponent.LabelOffsetAt(c.LabelOffsets, i);
                var (x, y, _, _) = SchematicComponent.LabelRowGeometry(c.X, c.Y, i, dx, dy, c.Symbol, c.Ports.Count / 2, c.GlyphBbMaxY - c.Y);
                boxes.Add(TextBox(font, c.Labels[i], x, y));
            }
        }
        foreach (var w in model.Wires)
            for (int i = 1; i < w.Points.Count; i++)
            {
                var (a, b) = (w.Points[i - 1], w.Points[i]);
                boxes.Add(new SKRect((float)Math.Min(a.X, b.X) - 2, (float)Math.Min(a.Y, b.Y) - 2,
                                     (float)Math.Max(a.X, b.X) + 2, (float)Math.Max(a.Y, b.Y) + 2));
            }
        return boxes;
    }

    private static bool Hits(List<SKRect> boxes, SKRect r)
    {
        foreach (var b in boxes) if (b.IntersectsWith(r)) return true;
        return false;
    }

    /// <summary>The box of one line of text drawn from its left baseline: ascenders above, descenders below.</summary>
    internal static SKRect TextBox(SKFont font, string text, double x, double y)
        => new((float)x, (float)y - 0.78f * font.Size, (float)x + font.MeasureText(text), (float)y + 0.22f * font.Size);
}
