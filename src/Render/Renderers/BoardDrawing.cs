// The sheets a circuit board is made and fitted from: its size and its openings, where every part goes, every line's width and length, and the parts
// list. Drawn from BoardPlan, everything in millimetres from the board's lower left corner.
using System.Globalization;
using CircuitRF.Design.Layout.Drawings;
using SkiaSharp;
using static CircuitRF.Render.DrawingSheet;
using static CircuitRF.Render.ReportFurniture;

namespace CircuitRF.Render;

public static class BoardDrawing
{
    public static readonly IReadOnlyList<string> Sheets = ["board", "board-lines", "board-planes", "line-list", "board-bom", "metal-density", "die-section"];

    /// <summary>Draws one sheet over a page of that size; false where there is no such sheet.</summary>
    public static bool Draw(SKCanvas c, BoardPlan plan, string sheet, float w, float h)
    {
        ArgumentNullException.ThrowIfNull(plan);
        switch (sheet)
        {
            case "board": Outline(c, plan, w, h); return true;
            case "board-lines": Lines(c, plan, w, h); return true;
            case "board-planes": Planes(c, plan, w, h); return true;
            case "line-list": AssemblyDrawing.Fit(c, LineList(plan), w, h); return true;
            case "board-bom": AssemblyDrawing.Fit(c, Bom(plan), w, h); return true;
            case "metal-density": Density(c, plan, w, h); return true;
            default: return false;
        }
    }

    /// <summary>Every metal on its own small board, its copper as it is, and under them what each covers. The windows outside a rule are counted in the table and not
    /// drawn: there are as many as there are places to put one, and over the copper they read as cuts in it.</summary>
    private static void Density(SKCanvas c, BoardPlan plan, float w, float h)
    {
        var metals = plan.Metals.Where(m => !m.Via).ToList();
        if (metals.Count == 0) return;
        int across = metals.Count <= 3 ? metals.Count : (metals.Count + 1) / 2, down = (metals.Count + across - 1) / across;
        float table = h * 0.42f, cell = w / across, tall = (h - table) / down;
        for (int i = 0; i < metals.Count; i++)
        {
            var m = metals[i];
            c.Save();
            c.Translate(i % across * cell, i / across * tall);
            using (var s = Sheet(c, plan, cell, tall, 8, 8, 18, 4))
            {
                foreach (var edge in plan.Edge) s.Shape(edge, Laminate, Ink, 0.6f);
                s.Area([[.. m.Copper]], Flange, null);
                s.Say(m.Name, cell / 2, 13, bold: true, patch: false);
            }
            c.Restore();
        }
        c.Save();
        c.Translate(0, h - table + 6);
        AssemblyDrawing.Fit(c, DensityTable(plan), w, table - 6);
        c.Restore();
    }

    /// <summary>What each metal covers of the board, and in a window; of the vias only the first, their windows say nothing.</summary>
    public static SlideTable DensityTable(BoardPlan plan)
    {
        static string P(double v) => double.IsFinite(v) ? string.Create(CultureInfo.InvariantCulture, $"{100 * v:0.#} %") : "";
        return new SlideTable(["Level", "Whole", "Window, mm", "Least", "Most", "Limits", "Windows outside"],
            [.. plan.Metals.Select(m => m.Via ? new[] { m.Name, P(m.Whole), "", "", "", "", "" } : [m.Name, P(m.Whole), m.WindowMm.ToString("0.##", CultureInfo.InvariantCulture), P(m.Least), P(m.Most),
                m.Min is null && m.Max is null ? "none set" : $"{(m.Min is { } lo ? P(lo) : "0 %")} to {(m.Max is { } hi ? P(hi) : "100 %")}", m.Min is null && m.Max is null ? "" : m.Out.Count == 0 ? "none" : $"{m.Out.Count(o => !o.High)} low, {m.Out.Count(o => o.High)} high"])]);
    }

    /// <summary>What the board takes: itself, its packages and every fitted part, like parts on one row.</summary>
    public static SlideTable Bom(BoardPlan plan)
    {
        var rows = new List<string[]> { new[] { "1", "1", "", $"Board, {plan.Laminate}", "", $"{plan.Unit.Of(plan.Outline.W)} × {plan.Unit.Of(plan.Outline.H)} {plan.Unit.Name}" } };
        foreach (var p in plan.Packages) rows.Add([$"{rows.Count + 1}", "1", p.Ref, p.Cell, "", p.Name]);
        foreach (var g in plan.Parts.GroupBy(p => (p.Entry.Value, p.Entry.Footprint, p.Entry.Description)))
            rows.Add([$"{rows.Count + 1}", $"{g.Count()}", string.Join(" ", g.Select(p => p.Entry.Refdes)), What(g.Key.Description), Value(g.Key.Description, g.Key.Value), Size(g.Key.Footprint)]);
        return new SlideTable(["Item", "Qty", "Ref", "Part", "Value", "Size"], rows);
    }

    private static string What(string? type) => type switch { "C" or "SRLC" or "SRC" or "SLC" => "Chip capacitor", "R" => "Chip resistor", "L" or "SRL" => "Chip inductor", null => "", _ => type };

    private static string Value(string? type, string? v) => What(type) is var what && what.StartsWith("Chip ", StringComparison.Ordinal) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double x)
        ? SheetValue.Of(x, what switch { "Chip capacitor" => "F", "Chip inductor" => "H", _ => "Ω" }) : v ?? "";

    // smt:0603@N is an 0603 in its nominal land pattern
    private static string Size(string? footprint)
    {
        if (footprint is not { Length: > 0 }) return "";
        string s = footprint[(footprint.IndexOf(':') + 1)..];
        return s.IndexOf('@') is > 0 and var i ? s[..i] : s;
    }

    /// <summary>Every line, those of one width and length on one row.</summary>
    public static SlideTable LineList(BoardPlan plan) => new(["Line", $"Width, {plan.Unit.Name}", $"Length, {plan.Unit.Name}", $"X, {plan.Unit.Name}", $"Y, {plan.Unit.Name}"],
        [.. plan.Lines.Select(l => new[] { l.Ref, plan.Unit.Of(l.WidthMm), plan.Unit.Of(l.LengthMm), plan.Unit.Of(l.Box.Cx), plan.Unit.Of(l.Box.Cy) })]);

    private static DrawingSheet Sheet(SKCanvas c, BoardPlan plan, float w, float h, float left, float right, float head, float foot)
    {
        float k = (float)Math.Min((w - left - right) / plan.Outline.W, (h - head - foot) / plan.Outline.H);
        return new DrawingSheet(c, k, left + (w - left - right - (float)plan.Outline.W * k) / 2, head + (h - head - foot + (float)plan.Outline.H * k) / 2);
    }

    private static void Board(DrawingSheet s, BoardPlan plan, SKColor copper)
    {
        foreach (var edge in plan.Edge) s.Shape(edge, Laminate, Ink, 0.9f);
        foreach (var shape in plan.Copper) foreach (var ring in shape) s.Shape(ring, copper, null);
        foreach (var o in plan.Openings) s.Shape(Rect(o.X0, o.Y0, o.X1, o.Y1), SKColors.White, Ink, 0.8f);
        foreach (var b in plan.Bars) s.Shape(Rect(b.X0, b.Y0, b.X1, b.Y1), Flange, Muted, 0.3f);
        foreach (var v in plan.Vias) s.Shape(Enumerable.Range(0, 16).Select(i => (v.Cx + v.W / 2 * Math.Cos(i * Math.PI / 8), v.Cy + v.H / 2 * Math.Sin(i * Math.PI / 8))), SKColors.White, Muted, 0.3f);
    }

    private static void Outline(SKCanvas c, BoardPlan plan, float w, float h)
    {
        using var s = Sheet(c, plan, w, h, 78, 74, 62, 88);
        Board(s, plan, BoardCopper);
        float left = s.X(0), right = s.X(plan.Outline.X1), top = s.Y(plan.Outline.Y1), foot = s.Y(0);
        foreach (var p in plan.Parts) s.Shape(Rect(p.Box.X0, p.Box.Y0, p.Box.X1, p.Box.Y1), Die, Ink, 0.5f);
        s.Ordinates(false, [.. plan.Parts.Select(p => p.Box).GroupBy(b => Math.Round(b.Cx, 3)).Select(g => (s.X(g.Key), foot, plan.Unit.Of(g.Key))),
                            .. plan.Openings.SelectMany(o => new[] { o.X0, o.X1 }).Select(v => Math.Round(v, 3)).Distinct().Select(v => (s.X(v), foot, plan.Unit.Of(v))), (left, foot, plan.Unit.Of(0))], foot + 44, left, right, after: true);
        s.Ordinates(true, [.. plan.Parts.Select(p => p.Box).GroupBy(b => Math.Round(b.Cy, 3)).Select(g => (s.Y(g.Key), left, plan.Unit.Of(g.Key))),
                           .. plan.Openings.SelectMany(o => new[] { o.Y0, o.Y1 }).Select(v => Math.Round(v, 3)).Distinct().Select(v => (s.Y(v), left, plan.Unit.Of(v))), (foot, left, plan.Unit.Of(0))], left - 26, top, foot, after: false);
        foreach (bool up in new[] { true, false })
        {
            var row = plan.Parts.Where(p => p.Box.Cy >= plan.Outline.Cy == up).OrderBy(p => p.Box.Cx).ToList();
            float[] at = Spread([.. row.Select(p => s.X(p.Box.Cx))], 26, left + 10, right - 10);
            for (int i = 0; i < row.Count; i++)
            {
                float ty = up ? top - 9 : foot + 13, px = s.X(row[i].Box.Cx), py = s.Y(row[i].Box.Cy);
                using var line = Stroke(Muted, 0.4f);
                c.DrawLine(at[i], up ? ty + 2 : ty - 7, px, py, line);
                s.Say(row[i].Entry.Refdes, at[i], ty, bold: true, color: Ink);
            }
        }
        foreach (var o in plan.Openings)
        {
            s.Say("opening", s.X(o.Cx), s.Y(o.Cy) - 9, color: Muted);
            s.Say($"{plan.Unit.Of(o.W)} ×", s.X(o.Cx), s.Y(o.Cy) + 1, color: Ink, bold: true);
            s.Say(plan.Unit.With(o.H), s.X(o.Cx), s.Y(o.Cy) + 11, color: Ink, bold: true);
        }
        s.Linear(false, left, right, top - 40, (top - 2, top - 2), plan.Unit.Overall(plan.Outline.W));
        s.Linear(true, top, foot, right + 34, (right + 2, right + 2), plan.Unit.Overall(plan.Outline.H));
        Note(c, $"{plan.Name}, from above. All dimensions in {plan.Unit.Word}, from the lower left corner to each part's centre and the opening's edges.", h);
    }

    private static readonly SKColor Plane = new(0xc2, 0x18, 0x5b);

    // small on a slide: the board plain, and each plane a dashed line across its trace, named past the board's nearer edge
    private static void Planes(SKCanvas c, BoardPlan plan, float w, float h)
    {
        const float Room = 14, Past = 5, Row = 9;
        // across a line that runs up the board, the name goes to the side the line comes from
        var rows = new[] { true, false }.ToDictionary(up => up, up => plan.Planes.Select(p => (p.Label, Line: plan.Lines.FirstOrDefault(l => l.Ref == p.Ref.Split('@')[0]), At: plan.PlaneOf(p.Ref)))
            .Where(p => p.At is { } q && (q.Upright ? q.Y >= plan.Outline.Cy : p.Line!.Box.Cy >= q.Y) == up).OrderBy(p => p.At!.Value.X).ToList());
        // names that would run into each other stand one under the other
        float Of(bool up) => Room + Row * Math.Clamp(rows[up].Count - 1, 0, 2);
        using var s = Sheet(c, plan, w, h, 2, 2, Of(true), Of(false));
        Board(s, plan, BoardCopper);
        foreach (var p in plan.Parts) s.Shape(Rect(p.Box.X0, p.Box.Y0, p.Box.X1, p.Box.Y1), Die, null);
        foreach (var o in plan.Openings)
        {
            float room = s.Text.MeasureText("package") + 2;
            if (room > (float)Math.Max(o.W, o.H) * s.Scale) continue;
            c.Save();
            if (room > (float)o.W * s.Scale) c.RotateDegrees(-90, s.X(o.Cx), s.Y(o.Cy));
            s.Say("package", s.X(o.Cx), s.Y(o.Cy) + 2.6f, color: Muted, patch: false);
            c.Restore();
        }
        using var line = Stroke(Plane, 1.6f);
        using var leader = Stroke(Plane, 0.5f);
        using var dash = SKPathEffect.CreateDash([3, 1.5f], 0);
        line.PathEffect = dash;
        foreach (bool up in new[] { true, false })
        {
            var ends = new List<float>();
            foreach (var (label, trace, place) in rows[up])
            {
                var at = place!.Value;
                float x = s.X(at.X), y = s.Y(at.Y), half = (float)(at.Upright ? trace!.Box.H : trace!.Box.W) * s.Scale / 2 + Past, edge = up ? s.Y(plan.Outline.Y1) : s.Y(plan.Outline.Y0);
                if (at.Upright) c.DrawLine(x, y - half, x, y + half, line); else c.DrawLine(x - half, y, x + half, y, line);
                if (!at.Upright) x += half;
                float wide = s.Bold.MeasureText(label) / 2 + 2, mid = Math.Clamp(x, wide, w - wide);
                int level = ends.FindIndex(e => e <= mid - wide);
                if (level < 0) { level = ends.Count; ends.Add(0); }
                ends[level] = mid + wide;
                float down = Row * level;
                c.DrawLine(x, at.Upright ? y + (up ? -half : half) : y, x, edge + (up ? -2 - down : 2 + down), leader);
                s.Say(label, mid, edge + (up ? -4 - down : 10 + down), bold: true, color: Plane, patch: false);
            }
        }
    }

    private static void Lines(SKCanvas c, BoardPlan plan, float w, float h)
    {
        using var s = Sheet(c, plan, w, h, 8, 8, 40, 52);
        Board(s, plan, new SKColor(0xea, 0xd3, 0xb3));
        float left = s.X(0), right = s.X(plan.Outline.X1), top = s.Y(plan.Outline.Y1), foot = s.Y(0);
        foreach (var l in plan.Lines) s.Shape(Rect(l.Box.X0, l.Box.Y0, l.Box.X1, l.Box.Y1), new SKColor(0xe2, 0xb8, 0x86), Muted, 0.35f);
        Note(c, $"{plan.Name}: every line's width × length. All dimensions in {plan.Unit.Word}. Those without room for it are in the list.", h);
        // a line with room for its size carries it; the others are named above or below, their sizes in the list
        var small = new List<BoardLine>();
        foreach (var l in plan.Lines)
        {
            string size = $"{plan.Unit.Of(l.WidthMm)} × {plan.Unit.With(l.LengthMm)}";
            float need = s.Text.MeasureText(size) + 4, bw = (float)l.Box.W * s.Scale, bh = (float)l.Box.H * s.Scale;
            if (bw >= need && bh >= 18) { s.Say(l.Ref, s.X(l.Box.Cx), s.Y(l.Box.Cy) - 1.5f, bold: true, color: Ink, patch: false); s.Say(size, s.X(l.Box.Cx), s.Y(l.Box.Cy) + 7, color: Ink, patch: false); }
            else if (bh >= need && bw >= 18)
            {
                c.Save();
                c.RotateDegrees(-90, s.X(l.Box.Cx), s.Y(l.Box.Cy));
                s.Say(l.Ref, s.X(l.Box.Cx), s.Y(l.Box.Cy) - 1.5f, bold: true, color: Ink, patch: false);
                s.Say(size, s.X(l.Box.Cx), s.Y(l.Box.Cy) + 7, color: Ink, patch: false);
                c.Restore();
            }
            else small.Add(l);
        }
        foreach (bool up in new[] { true, false })
        {
            var row = small.Where(l => l.Box.Cy >= plan.Outline.Cy == up).OrderBy(l => l.Box.Cx).ToList();
            float[] at = Spread([.. row.Select(l => s.X(l.Box.Cx))], 11, left, right);
            using var line = Stroke(Dim, 0.35f);
            for (int i = 0; i < row.Count; i++)
            {
                float y = up ? top - 6 : foot + 6;
                c.DrawLine(at[i], y, s.X(row[i].Box.Cx), s.Y(row[i].Box.Cy), line);
                c.Save();
                c.RotateDegrees(-90, at[i], y);
                s.Say(row[i].Ref, at[i] + (up ? 2 : -2), y + 2.6f, up ? SKTextAlign.Left : SKTextAlign.Right, bold: true, patch: false);
                c.Restore();
            }
        }
    }
}
