// A design review as slides: 16:9 pages of text, tables, key figures and pictures, in one vector PDF. The deck is a JSON
// document (a plugin's Report button writes one, and so can a person); the pictures arrive drawn, by whoever drew them.
using System.Text.Json;
using System.Text.Json.Serialization;
using SkiaSharp;
using static CircuitRF.Render.ReportFurniture;

namespace CircuitRF.Render;

public sealed record SlideDeck
{
    public string Title { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public string Footer { get; init; } = "";
    /// <summary>What has to be read with any slide on its own, such as the unit of its dimensions: at the foot of each.</summary>
    public string Note { get; init; } = "";
    public IReadOnlyList<Slide> Slides { get; init; } = [];

    /// <summary>Reads a deck. A field it does not know is an error naming it, so a misspelled one is not lost.</summary>
    public static SlideDeck Read(string json) => JsonSerializer.Deserialize<SlideDeck>(json, Options) ?? throw new JsonException("it holds no deck.");

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
    };
}

/// <summary>One slide: a title, the one sentence it is there to say, and its items in columns.</summary>
/// <param name="Large">The takeaway is a figure to be read at a glance, and is set larger.</param>
/// <param name="Mark">What its numbers stand on, in a few words: small, at the right of the title.</param>
/// <param name="Columns">Each column's share of the width; one full-width column when absent.</param>
public sealed record Slide(string Title, string? Takeaway = null, IReadOnlyList<double>? Columns = null, IReadOnlyList<SlideItem>? Items = null, bool Large = false, string? Mark = null);

/// <summary>One thing on a slide; exactly one of its kinds.</summary>
public sealed record SlideItem
{
    /// <summary>The column it stands in, from 0; a column's items stand under each other.</summary>
    public int Column { get; init; }
    /// <summary>A picture's share of the height its column has left after the text and tables.</summary>
    public double Height { get; init; } = 1;
    /// <summary>Its top stands level with the other columns' items that say so, at the lowest of them.</summary>
    public bool Level { get; init; }
    public string? Heading { get; init; }
    public string? Text { get; init; }
    public IReadOnlyList<string>? Bullets { get; init; }
    public SlideTable? Table { get; init; }
    public IReadOnlyList<SlideFigure>? Figures { get; init; }
    /// <summary>A <c>plot</c> or <c>render</c> command without its <c>-o</c>.</summary>
    public IReadOnlyList<string>? Picture { get; init; }
    public string? Caption { get; init; }
}

public sealed record SlideTable(IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows);

/// <summary>A key figure: a large value over what it is. <paramref name="Met"/> marks it against its goal; a goal missed by a little is <paramref name="Near"/>.</summary>
public sealed record SlideFigure(string Value, string Label, string? Goal = null, bool? Met = null, bool Near = false);

/// <summary>A finished drawing of a stated size, which a slide scales to fit.</summary>
public sealed record SlidePicture(float Width, float Height, Action<SKCanvas> Draw);

public static class SlideDeckDocument
{
    private static readonly SKColor NearInk = new(0xd9, 0x7a, 0x00);
    /// <summary>16:9, points.</summary>
    public const float W = 960, H = 540;
    private const float Side = 36, Top = 78, End = H - 34, Gutter = 18, Between = 10;

    /// <summary>The item with what its picture leaves out added to its caption: a part drawn without its mould compound always says so.</summary>
    private static SlideItem Said(SlideItem i)
    {
        if (i.Picture is not { } argv) return i;
        var off = argv.Select((a, n) => (a, n)).Where(q => q.a is "--hide" or "--hide-layers" && q.n + 1 < argv.Count).Select(q => argv[q.n + 1].Replace(",", ", ")).ToList();
        return off.Count == 0 ? i : i with { Caption = (i.Caption is { Length: > 0 } c ? c.TrimEnd('.') + ". " : "") + "Not shown: " + string.Join(", ", off) + "." };
    }

    /// <summary>The deck as a PDF. <paramref name="picture"/> draws an item's command at the size of its place.</summary>
    public static byte[] Pdf(SlideDeck deck, Func<SlideItem, float, float, SlidePicture> picture)
    {
        ArgumentNullException.ThrowIfNull(deck);
        var metadata = new SKDocumentPdfMetadata { Creator = "circuitRF", Title = deck.Title };
        using var stream = new SKDynamicMemoryWStream();
        using (var doc = SKDocument.CreatePdf(stream, metadata))
        {
            Cover(doc.BeginPage(W, H), deck);
            doc.EndPage();
            for (int i = 0; i < deck.Slides.Count; i++)
            {
                Draw(doc.BeginPage(W, H), deck, deck.Slides[i], i + 2, picture);
                doc.EndPage();
            }
            doc.Close();
        }
        return stream.DetachAsData().ToArray();
    }

    private static void Cover(SKCanvas c, SlideDeck deck)
    {
        using var white = Fill(SKColors.White);
        using var accent = Fill(Accent);
        using var ink = Fill(Ink);
        c.DrawRect(0, 0, W, H, white);
        c.DrawRect(0, 0, 14, H, accent);
        using var big = Font(SkiaFonts.PlexSemiBold, 38);
        using var mid = Font(SkiaFonts.PlexRegular, 17);
        float y = 200;
        foreach (string line in Wrap(deck.Title, big, W - 160)) { c.DrawText(line, 72, y, SKTextAlign.Left, big, ink); y += 46; }
        Paragraph(c, deck.Subtitle, 72, y - 18, W - 200, mid, Muted);
        using var small = Font(SkiaFonts.PlexRegular, 10);
        using var muted = Fill(Muted);
        c.DrawText(deck.Footer, 72, H - 40, SKTextAlign.Left, small, muted);
    }

    private static void Draw(SKCanvas c, SlideDeck deck, Slide s, int page, Func<SlideItem, float, float, SlidePicture> picture)
    {
        using var white = Fill(SKColors.White);
        using var accent = Fill(Accent);
        using var ink = Fill(Ink);
        using var muted = Fill(Muted);
        using var rule = Stroke(Rule, 0.7f);
        using var title = Font(SkiaFonts.PlexSemiBold, 22);
        using var say = Font(s.Large ? SkiaFonts.PlexSemiBold : SkiaFonts.PlexRegular, s.Large ? 18 : 12.5f);
        // a sentence that would be cut is set smaller, on two lines
        if (!s.Large && s.Takeaway is { } whole && Wrap(whole, say, W - 2 * Side).Count > 1) say.Size = 10;
        using var small = Font(SkiaFonts.PlexRegular, 8.5f);
        c.DrawRect(0, 0, W, H, white);
        c.DrawRect(0, 0, 7, H, accent);
        using var mark = Font(SkiaFonts.PlexSemiBold, 9);
        float marked = s.Mark is { Length: > 0 } m ? mark.MeasureText(m) : 0;
        if (marked > 0) c.DrawText(s.Mark!, W - Side, 38, SKTextAlign.Right, mark, muted);
        float titled = W - 2 * Side - (marked > 0 ? marked + Gutter : 0);
        // a long one is set smaller before it is cut
        if (title.MeasureText(s.Title) is var long1 && long1 > titled) title.Size = Math.Max(15, title.Size * titled / long1 - 0.05f);
        c.DrawText(Clip(s.Title, title, titled), Side, 38, SKTextAlign.Left, title, ink);
        if (s.Takeaway is { } t) Paragraph(c, t, Side, 40, W - 2 * Side, say, Accent, maxY: Top - 4);
        c.DrawLine(Side, H - 24, W - Side, H - 24, rule);
        c.DrawText(deck.Title + (deck.Footer.Length > 0 ? "  ·  " + deck.Footer : ""), Side, H - 12, SKTextAlign.Left, small, muted);
        if (deck.Note.Length > 0)
        {
            using var strong = Font(SkiaFonts.PlexSemiBold, 8.5f);
            c.DrawText(deck.Note, W / 2, H - 12, SKTextAlign.Center, strong, ink);
        }
        c.DrawText(page.ToString(System.Globalization.CultureInfo.InvariantCulture), W - Side, H - 12, SKTextAlign.Right, small, muted);

        double[] shares = s.Columns is { Count: > 0 } given ? [.. given.Select(v => Math.Max(v, 0.01))] : [1];
        float x = Side, room = W - 2 * Side - Gutter * (shares.Length - 1);
        var columns = shares.Select((share, k) => (Items: (s.Items ?? []).Where(i => Math.Clamp(i.Column, 0, shares.Length - 1) == k).Select(Said).ToList(), W: (float)(room * share / shares.Sum()))).ToList();
        // a column with a picture above its level item has no height for that item until the picture has one, so it is left as it is
        float level = columns.Select(q => (q.W, Above: q.Items.TakeWhile(i => !i.Level).ToList(), q.Items)).Where(q => q.Above.Count < q.Items.Count && q.Above.All(i => i.Picture is null))
            .Select(q => q.Above.Sum(i => Fixed(null, i, 0, 0, q.W) + Between)).DefaultIfEmpty(0).Max();
        foreach (var (items, w) in columns)
        {
            Column(c, items, x, w, level, picture);
            x += w + Gutter;
        }
    }

    private static void Column(SKCanvas c, IReadOnlyList<SlideItem> items, float x, float w, float level, Func<SlideItem, float, float, SlidePicture> picture)
    {
        // the pictures share what the text and tables leave
        float between = Between, left = End - Top - Between * Math.Max(0, items.Count - 1) - items.Sum(i => Fixed(null, i, x, 0, w));
        // a full column of text and tables is set closer before it runs into the footer
        if (left < 6 && items.Count > 1 && items.All(i => i.Picture is null)) between = Math.Max(3, Between + (left - 6) / (items.Count - 1));
        var above = items.TakeWhile(i => !i.Level).ToList();
        float drop = above.Count == items.Count || above.Any(i => i.Picture is not null) ? 0 : level - above.Sum(i => Fixed(null, i, x, 0, w) + Between);
        left -= drop;
        double shares = items.Where(i => i.Picture is not null).Sum(i => Math.Max(i.Height, 0.01));
        float y = Top;
        foreach (var (i, n) in items.Select((i, n) => (i, n)))
        {
            if (n == above.Count) y += drop;
            y += Fixed(c, i, x, y, w);
            if (i.Picture is not null)
            {
                float h = Math.Max(40, (float)(left * Math.Max(i.Height, 0.01) / shares));
                Picture(c, picture(i, w, h), new SKRect(x, y, x + w, y + h));
                y += h;
            }
            if (i.Caption is { } note && i.Picture is not null) y += Caption(c, note, x, y, w);
            y += between;
        }
    }

    private static void Picture(SKCanvas c, SlidePicture p, SKRect at)
    {
        float k = Math.Min(at.Width / p.Width, at.Height / p.Height), w = p.Width * k, h = p.Height * k;
        c.Save();
        c.Translate(at.MidX - w / 2, at.MidY - h / 2);
        c.Scale(k);
        c.ClipRect(new SKRect(0, 0, p.Width, p.Height));
        p.Draw(c);
        c.Restore();
    }

    private static float Caption(SKCanvas? c, string text, float x, float y, float w)
    {
        using var f = Font(SkiaFonts.PlexRegular, 9);
        if (c is not null) Paragraph(c, text, x, y, w, f, Muted, 1.3f);
        return Wrap(text, f, w).Count * 9 * 1.3f + 3;
    }

    /// <summary>Draws what an item has besides its picture, or with no canvas only measures it. Returns the height.</summary>
    private static float Fixed(SKCanvas? c, SlideItem i, float x, float y0, float w)
    {
        float y = y0;
        using var ink = Fill(Ink);
        using var muted = Fill(Muted);
        if (i.Heading is { } head)
        {
            using var f = Font(SkiaFonts.PlexSemiBold, 11.5f);
            if (f.MeasureText(head) is var long1 && long1 > w) f.Size = Math.Max(9, f.Size * w / long1 - 0.05f);
            c?.DrawText(Clip(head, f, w), x, y + 11, SKTextAlign.Left, f, ink);
            y += 18;
        }
        using var body = Font(SkiaFonts.PlexRegular, 11);
        if (i.Text is { } text)
        {
            if (c is not null) Paragraph(c, text, x, y - 3, w, body, Ink);
            y += Wrap(text, body, w).Count * 11 * 1.4f + 3;
        }
        using var accent = Fill(Accent);
        foreach (string b in i.Bullets ?? [])
        {
            c?.DrawCircle(x + 4, y + 9, 2, accent);
            if (c is not null) Paragraph(c, b, x + 14, y - 3, w - 14, body, Ink);
            y += Wrap(b, body, w - 14).Count * 11 * 1.4f + 4;
        }
        if (i.Figures is { Count: > 0 } figures)
        {
            using var value = Font(SkiaFonts.PlexSemiBold, 21);
            using var label = Font(SkiaFonts.PlexRegular, 9);
            using var band = Fill(Band);
            int across = Math.Max(1, Math.Min(figures.Count, (int)((w + 8) / 128)));
            float cell = (w - 8 * (across - 1)) / across;
            // a goal of two lines makes all of them higher
            float high = 58 + 11 * (figures.Max(g => g.Goal?.Split('\n').Length ?? 1) - 1);
            for (int n = 0; n < figures.Count; n++)
            {
                var g = figures[n];
                float cx = x + n % across * (cell + 8), cy = y + n / across * (high + 8);
                if (c is null) continue;
                c.DrawRoundRect(new SKRect(cx, cy, cx + cell, cy + high), 3, 3, band);
                using var tone = Fill(g.Met switch { true => PassInk, false when g.Near => NearInk, false => FailInk, _ => Ink });
                c.DrawRect(cx, cy, 3, high, tone);
                c.DrawText(Clip(g.Value, value, cell - 16), cx + 11, cy + 25, SKTextAlign.Left, value, tone);
                c.DrawText(Clip(g.Label, label, cell - 16), cx + 11, cy + 39, SKTextAlign.Left, label, ink);
                foreach (var (line, k) in (g.Goal?.Split('\n') ?? []).Select((v, k) => (v, k))) c.DrawText(Clip(line, label, cell - 16), cx + 11, cy + 51 + 11 * k, SKTextAlign.Left, label, muted);
            }
            y += (figures.Count + across - 1) / across * (high + 8);
        }
        if (i.Table is { } table) y += Table(c, table, x, y, w);
        if (i.Caption is { } note) y += i.Picture is null ? Caption(c, note, x, y, w) : c is null ? Caption(null, note, x, y, w) : 0;
        return y - y0;
    }

    /// <summary>The width at which no cell of a table is cut.</summary>
    internal static float TableWidth(SlideTable t)
    {
        using var f = Font(SkiaFonts.PlexRegular, 9.5f);
        using var hf = Font(SkiaFonts.PlexSemiBold, 9);
        return Enumerable.Range(0, t.Columns.Count).Sum(k => Math.Max(Widest(t.Columns[k], hf), t.Rows.Select(r => k < r.Count ? f.MeasureText(r[k] ?? "") : 0).DefaultIfEmpty(0).Max()) + 10);
    }

    private static float Widest(string head, SKFont f) => head.Split('\n').Max(v => f.MeasureText(v));

    /// <summary>A column's head may have more than one line.</summary>
    internal static float Table(SKCanvas? c, SlideTable t, float x, float y, float w)
    {
        const float Row = 16.5f, Pad = 5, Line = 11;
        float head = Row + Line * (t.Columns.Select(v => (v ?? "").Split('\n').Length).DefaultIfEmpty(1).Max() - 1);
        if (c is not null)
        {
            using var f = Font(SkiaFonts.PlexRegular, 9.5f);
            using var hf = Font(SkiaFonts.PlexSemiBold, 9);
            using var ink = Fill(Ink);
            using var muted = Fill(Muted);
            using var band = Fill(Band);
            using var rule = Stroke(Rule, 0.5f);
            // a column as wide as its widest cell, the rest shared out
            int n = Math.Max(t.Columns.Count, 1);
            string Cell(IReadOnlyList<string> r, int k) => k < r.Count ? r[k] ?? "" : "";
            float[] want = [.. Enumerable.Range(0, n).Select(k => Math.Max(Widest(Cell(t.Columns, k), hf), t.Rows.Select(r => f.MeasureText(Cell(r, k))).DefaultIfEmpty(0).Max()) + 2 * Pad)];
            // too wide, the widest give way and the rest keep their room
            if (want.Sum() > w)
            {
                float left = w, cap = 0;
                int more = n;
                foreach (float v in want.Order()) { cap = left / more; if (v > cap) break; left -= v; more--; }
                want = [.. want.Select(v => Math.Min(v, cap))];
            }
            float extra = Math.Max(0, (w - want.Sum()) / n);
            c.DrawRect(x, y, w, head, band);
            float cx = x;
            for (int k = 0; k < n; k++)
            {
                float cw = want[k] + extra;
                // a word among many numbers leaves them numbers
                string[] cells = [.. t.Rows.Select(r => Cell(r, k)).Where(v => v.Length > 0)];
                int words = cells.Count(v => !(char.IsAsciiDigit(v[0]) || v[0] is '-' or '−' or '+' or '<' or '>' or '–'));
                bool number = k > 0 && t.Rows.Count > 0 && 3 * words <= cells.Length;
                float tx = number ? cx + cw - Pad : cx + Pad;
                var align = number ? SKTextAlign.Right : SKTextAlign.Left;
                foreach (var (line, l) in Cell(t.Columns, k).Split('\n').Select((v, l) => (v, l))) c.DrawText(Clip(line, hf, cw - Pad), tx, y + 11.5f + Line * l, align, hf, muted);
                for (int r = 0; r < t.Rows.Count; r++) c.DrawText(Clip(Cell(t.Rows[r], k), f, cw - Pad), tx, y + head + Row * r + 11.5f, align, f, ink);
                cx += cw;
            }
            for (int r = 1; r <= t.Rows.Count; r++) c.DrawLine(x, y + head + Row * r, x + w, y + head + Row * r, rule);
        }
        return head + Row * t.Rows.Count + 4;
    }
}
