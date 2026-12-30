// The pen of an engineering drawing: an object at one scale, dimensioned from a datum. Shared by the assembly and the board drawings.
using System.Globalization;
using SkiaSharp;
using static CircuitRF.Render.ReportFurniture;

namespace CircuitRF.Render;

/// <summary>A part of a page with an object on it: millimetres, y up, to points, y down.</summary>
internal sealed class DrawingSheet(SKCanvas canvas, float scale, float x0, float y0) : IDisposable
{
    public const float TextSize = 7.4f;
    public static readonly SKColor Dim = new(0x2b, 0x4a, 0x6f), Flange = new(0xd8, 0xa2, 0x6e), Land = new(0xf3, 0xe9, 0xd8), Laminate = new(0xf4, 0xf0, 0xe4), BoardCopper = new(0xe6, 0xc3, 0x9b), Lead = new(0x7d, 0x9c, 0xb8), Die = new(0xc9, 0xcf, 0xd6), Pad = new(0xe6, 0xc6, 0x5c);
    public static readonly SKColor[] Wires =
        [new(0xb4, 0x23, 0x18), new(0x1e, 0x7b, 0x3c), new(0x6a, 0x3d, 0x9a), new(0x00, 0x6d, 0x8f), new(0xb0, 0x5a, 0x00), new(0x9c, 0x1c, 0x6b)];

    public SKCanvas C { get; } = canvas;
    public float Scale { get; } = scale;
    public readonly SKFont Text = Font(SkiaFonts.PlexRegular, TextSize), Bold = Font(SkiaFonts.PlexSemiBold, TextSize);
    private readonly SKPaint _dim = Stroke(Dim, 0.45f), _ink = Fill(Dim), _white = Fill(SKColors.White);

    public float X(double mm) => x0 + (float)mm * Scale;
    public float Y(double mm) => y0 - (float)Shown(mm, Cuts) * Scale;

    /// <summary>Stretches of y with nothing in them but what runs straight through, drawn shorter: from, to, and what is left of each.</summary>
    public IReadOnlyList<(double From, double To, double Keep)> Cuts { get; init; } = [];

    /// <summary>Where a height stands once the cuts are taken out; what is above them all keeps its place.</summary>
    public static double Shown(double mm, IReadOnlyList<(double From, double To, double Keep)> cuts)
        => mm + cuts.Sum(c => mm >= c.To ? 0 : (c.To - Math.Max(mm, c.From)) * (1 - c.Keep / (c.To - c.From)));

    /// <summary>The two broken lines of each cut, across the drawing.</summary>
    public void Break(float left, float right)
    {
        foreach (var cut in Cuts) Break(left, right, (Y(cut.From) + Y(cut.To)) / 2);
    }

    private void Break(float left, float right, float mid)
    {
        using var line = Stroke(Ink, 0.6f);
        using var band = new SKPath();
        SKPoint[] Edge(float y)
        {
            var q = new List<SKPoint>();
            for (float x = left; x + 38 < right; x += 60) q.AddRange([new(x, y), new(Math.Min(x + 26, right), y), new(Math.Min(x + 29, right), y - 5), new(Math.Min(x + 35, right), y + 5), new(Math.Min(x + 38, right), y)]);
            q.Add(new(right, y));
            return [.. q];
        }
        var (up, down) = (Edge(mid - 3), Edge(mid + 3));
        band.AddPoly([.. up, .. down.Reverse()]);
        C.DrawPath(band, _white);
        foreach (var e in new[] { up, down }) for (int i = 1; i < e.Length; i++) C.DrawLine(e[i - 1], e[i], line);
    }

    public void Dispose() { Text.Dispose(); Bold.Dispose(); _dim.Dispose(); _ink.Dispose(); _white.Dispose(); }

    /// <summary>Shapes with holes, in one colour and as one: where they meet or overlap no edge shows.</summary>
    public void Area(IEnumerable<(double X, double Y)[][]> shapes, SKColor color, SKColor? edge)
    {
        using var fill = Fill(color);
        foreach (var rings in shapes)
        {
            using var path = new SKPath { FillType = SKPathFillType.EvenOdd };
            foreach (var r in rings.Where(r => r.Length > 2)) path.AddPoly([.. r.Select(q => new SKPoint(X(q.X), Y(q.Y)))]);
            C.DrawPath(path, fill);
            if (edge is not { } e) continue;
            using var line = Stroke(e, 0.5f);
            C.DrawPath(path, line);
        }
    }

    public void Shape(IEnumerable<(double X, double Y)> outline, SKColor? fill, SKColor? edge, float width = 0.5f, bool dashed = false)
    {
        using var path = new SKPath();
        bool first = true;
        foreach (var (x, y) in outline) { if (first) path.MoveTo(X(x), Y(y)); else path.LineTo(X(x), Y(y)); first = false; }
        path.Close();
        if (fill is { } f) { using var p = Fill(f); C.DrawPath(path, p); }
        if (edge is not { } e) return;
        using var s = Stroke(e, width);
        if (dashed) s.PathEffect = SKPathEffect.CreateDash([3, 2], 0);
        C.DrawPath(path, s);
    }

    public static (double, double)[] Rect(double x0, double y0, double x1, double y1) => [(x0, y0), (x1, y0), (x1, y1), (x0, y1)];

    /// <summary>The two chain lines through the datum, and its mark.</summary>
    public void Datum(double x, double y, SKRect across)
    {
        using var s = Stroke(new SKColor(0xb4, 0x23, 0x18), 0.4f);
        s.PathEffect = SKPathEffect.CreateDash([9, 2, 2, 2], 0);
        C.DrawLine(across.Left, Y(y), across.Right, Y(y), s);
        C.DrawLine(X(x), across.Top, X(x), across.Bottom, s);
        using var ring = Stroke(new SKColor(0xb4, 0x23, 0x18), 0.8f);
        C.DrawCircle(X(x), Y(y), 3.5f, ring);
    }

    private void Head(float x, float y, float dx, float dy)
    {
        using var b = new SKPath();
        b.MoveTo(x, y); b.LineTo(x - dx * 4.5f - dy * 1.3f, y - dy * 4.5f - dx * 1.3f); b.LineTo(x - dx * 4.5f + dy * 1.3f, y - dy * 4.5f + dx * 1.3f); b.Close();
        C.DrawPath(b, _ink);
    }

    /// <summary>How wide <see cref="Say"/> draws a text.</summary>
    public float Wide(string text) => Text.MeasureText(text);

    /// <summary>Text on a white patch, so a line behind it does not strike it through.</summary>
    public void Say(string text, float x, float y, SKTextAlign align = SKTextAlign.Center, bool bold = false, SKColor? color = null, bool patch = true)
    {
        var font = bold ? Bold : Text;
        float w = font.MeasureText(text), left = align == SKTextAlign.Center ? x - w / 2 : align == SKTextAlign.Right ? x - w : x;
        if (patch) C.DrawRect(left - 1, y - TextSize * 0.85f, w + 2, TextSize * 1.1f, _white);
        using var ink = Fill(color ?? Dim);
        C.DrawText(text, x, y, align, font, ink);
    }

    /// <summary>A dimension between two points of the page along x or y, its line at <paramref name="at"/>; <paramref name="from"/> is where each extension
    /// line starts. Narrow, it stands between outside arrows with its text beside it.</summary>
    public void Linear(bool vertical, float a, float b, float at, (float A, float B) from, string text, IEnumerable<float>? ticks = null)
    {
        if (a > b) (a, b, from) = (b, a, (from.B, from.A));
        void Line(float u0, float v0, float u1, float v1) { if (vertical) C.DrawLine(v0, u0, v1, u1, _dim); else C.DrawLine(u0, v0, u1, v1, _dim); }
        float Past(float f) => at + (at >= f ? 3 : -3);
        Line(a, from.A, a, Past(from.A));
        Line(b, from.B, b, Past(from.B));
        foreach (float t in ticks ?? []) Line(t, at - 2, t, at + 2);
        float w = Text.MeasureText(text);
        bool narrow = b - a < 14;
        void Tip(float u, float d) { if (vertical) Head(at, u, 0, d); else Head(u, at, d, 0); }
        if (narrow) { Line(a - 11, at, a, at); Line(b, at, b + 11, at); Tip(a, 1); Tip(b, -1); }
        else { Line(a, at, b, at); Tip(a, -1); Tip(b, 1); }
        if (vertical)
        {
            if (narrow || b - a < TextSize + 8) { Say(text, at + 5, narrow ? b + 13 : (a + b) / 2 + 3, SKTextAlign.Left); return; }
            C.Save();
            C.RotateDegrees(-90, at, (a + b) / 2);
            Say(text, at, (a + b) / 2 + 2.6f);
            C.Restore();
        }
        else if (narrow || w > b - a - 12) Say(text, b + 14, at + 2.6f, SKTextAlign.Left);
        else Say(text, (a + b) / 2, at + 2.6f);
    }

    /// <summary>Positions from the datum, written in a row beside the object: each a line from its feature to its number, the numbers pushed apart where
    /// features are close. <paramref name="at"/> is the row's place across the lines, and the numbers go on away from the object.</summary>
    public void Ordinates(bool vertical, IReadOnlyList<(float Pos, float From, string Text)> marks, float at, float lo, float hi, bool after)
    {
        var m = marks.OrderBy(q => q.Pos).ToList();
        float[] place = Spread([.. m.Select(q => q.Pos)], TextSize + 1.8f, lo, hi);
        float d = after ? 1 : -1;
        for (int i = 0; i < m.Count; i++)
        {
            float bend = at - d * 14;
            if (vertical)
            {
                C.DrawLine(m[i].From, m[i].Pos, bend, m[i].Pos, _dim);
                C.DrawLine(bend, m[i].Pos, at - d * 3, place[i], _dim);
                Say(m[i].Text, at, place[i] + 2.6f, after ? SKTextAlign.Left : SKTextAlign.Right, patch: false);
            }
            else
            {
                C.DrawLine(m[i].Pos, m[i].From, m[i].Pos, bend, _dim);
                C.DrawLine(m[i].Pos, bend, place[i], at - d * 3, _dim);
                C.Save();
                C.RotateDegrees(-90, place[i], at);
                Say(m[i].Text, place[i], at + 2.6f, after ? SKTextAlign.Right : SKTextAlign.Left, patch: false);
                C.Restore();
            }
        }
    }

    /// <summary>The nearest places to <paramref name="at"/>, in order, that stand <paramref name="gap"/> apart between two ends.</summary>
    public static float[] Spread(float[] at, float gap, float lo, float hi)
    {
        if (at.Length == 0) return [];
        gap = Math.Min(gap, (hi - lo) / Math.Max(1, at.Length - 1));
        // runs that touch settle round their own middle
        var runs = new List<(double Sum, int N)>();
        double Start((double Sum, int N) r) => Math.Clamp(r.Sum / r.N - (r.N - 1) * gap / 2.0, lo, Math.Max(lo, hi - (r.N - 1) * gap));
        foreach (float v in at)
        {
            runs.Add((v, 1));
            while (runs.Count > 1 && Start(runs[^2]) + runs[^2].N * gap > Start(runs[^1]))
            {
                var (p, q) = (runs[^2], runs[^1]);
                runs.RemoveRange(runs.Count - 2, 2);
                runs.Add((p.Sum + q.Sum, p.N + q.N));
            }
        }
        return [.. runs.SelectMany(r => Enumerable.Range(0, r.N).Select(i => (float)(Start(r) + i * gap)))];
    }

    /// <summary>What the sheet is and how to read it, along the foot of the page.</summary>
    public static void Note(SKCanvas c, string text, float h)
    {
        using var f = Font(SkiaFonts.PlexRegular, TextSize);
        using var ink = Fill(Muted);
        c.DrawText(text, 0, h - 2, SKTextAlign.Left, f, ink);
    }

    /// <summary>What each colour is, along the foot of the page from the right.</summary>
    public void Key(float right, float h, params (string Say, SKColor Color)[] all)
    {
        foreach (var (say, color) in all.Reverse())
        {
            right -= Text.MeasureText(say);
            Say(say, right, h - 2, SKTextAlign.Left, color: Muted, patch: false);
            using var fill = Fill(color);
            using var edge = Stroke(Muted, 0.35f);
            var box = new SKRect(right - 13, h - 8, right - 3, h - 2);
            C.DrawRect(box, fill);
            C.DrawRect(box, edge);
            right -= 23;
        }
    }

    /// <summary>An item's number or letter in a ring, with a line to what it is.</summary>
    public void Balloon(string item, float x, float y, float toX, float toY, SKColor color)
    {
        using var s = Stroke(color, 0.6f);
        using var dot = Fill(color);
        float d = Math.Max(1, MathF.Sqrt((toX - x) * (toX - x) + (toY - y) * (toY - y))), r = 6.4f;
        float side = Math.Abs(toX - x) > Math.Abs(toY - y) ? Half(item) : r;
        C.DrawLine(x + (toX - x) / d * side, y + (toY - y) / d * r, toX, toY, s);
        C.DrawCircle(toX, toY, 1.3f, dot);
        Ring(item, x, y, color);
    }

    /// <summary>Half the width of an item's ring: a circle for a number, longer for a name.</summary>
    public float Half(string item) => Math.Max(6.4f, Bold.MeasureText(item) / 2 + 3.5f);

    public void Ring(string item, float x, float y, SKColor color)
    {
        using var s = Stroke(color, 0.8f);
        using var ink = Fill(color);
        float half = Half(item);
        var box = new SKRect(x - half, y - 6.4f, x + half, y + 6.4f);
        C.DrawRoundRect(box, 6.4f, 6.4f, _white);
        C.DrawRoundRect(box, 6.4f, 6.4f, s);
        C.DrawText(item, x, y + 2.7f, SKTextAlign.Center, Bold, ink);
    }
}
