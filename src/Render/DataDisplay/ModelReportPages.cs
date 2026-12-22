// ================================================================
//  ModelReportPages.cs  —  the Model Validation Report's PDF pages:
//  the card first, then each tab's plots under the text that
//  reproduces them
//
//  The card (report.json, ModelReportCard) opens the document, for
//  the model's user before its developer: the scorecard — a grade
//  swatch, the test, its result and what the grade means — then where
//  the model is backed by data, how it was fitted, the simulator's
//  settings and every data set. Text flows onto as many pages as it
//  needs.
//
//  Each tab then gets a page headed by its section's conditions and
//  results; its plots fill the rest of that page, or a page of their
//  own when the text leaves them less than half of one. The plots are
//  drawn by the caller's composer into a clipped band, so this file
//  lays out text and nothing else — it reads no data.
// ================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using CircuitRF.Design.Modeling;
using SkiaSharp;

namespace CircuitRF.Render.DataDisplay;

internal static class ModelReportPages
{
    private static readonly SKColor Ink = new(0x22, 0x22, 0x22), Muted = new(0x60, 0x60, 0x60), Rule = new(0xC8, 0xC8, 0xC8);

    internal static SKColor Colour(Grade g) => g switch
    {
        Grade.Green => new SKColor(0x2E, 0x9E, 0x44),
        Grade.Yellow => new SKColor(0xE8, 0xA2, 0x00),
        Grade.NotTested => new SKColor(0xB4, 0xB4, 0xB4),
        _ => new SKColor(0xD0, 0x34, 0x2C),
    };

    /// <summary>The pages: the card, then one per tab (two when its text leaves the plots too little room).</summary>
    public static List<Action<SKCanvas>> Build(ReportCard card, IReadOnlyList<(string Name, IReadOnlyList<PlacedPlot> Plots)> tabs,
                                               Action<SKCanvas, IReadOnlyList<PlacedPlot>, PagePlacement> drawPlots, PagePlacement page)
    {
        var flow = new Flow(page);
        Front(flow, card);
        var withPlots = tabs.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        var textOnly = card.Sections.Where(s => !withPlots.Contains(s.Name) && (s.Conditions.Count > 0 || s.Lines.Count > 0)).ToList();
        if (textOnly.Count > 0)
        {
            flow.Heading("Notes");
            foreach (var s in textOnly) Section(flow, s, heading: false);
        }

        foreach (var (name, plots) in tabs)
        {
            flow.NewPage();
            if (card.Sections.FirstOrDefault(s => s.Name == name) is { } text) Section(flow, text, heading: true);
            else flow.Heading(name);
            var chunks = Paged(plots, page.UsableWidth, page.UsableHeight);
            for (int c = 0; c < chunks.Count; c++)
            {
                if (c > 0)
                {
                    flow.NewPage();
                    flow.Heading($"{name}, continued ({c + 1} of {chunks.Count})");
                }
                // The plots go under the text when they are drawn nearly as large there as on a page of their own, and on
                // a page of their own otherwise (owner, review 3: a long section left its plots a strip at the foot of the page).
                float top = flow.Y + 6;
                var (placed, here) = Arrange(chunks[c], page.UsableWidth, page.Height - page.Margin - top);
                var (alone, fresh) = Arrange(chunks[c], page.UsableWidth, page.UsableHeight);
                // A section with tables (a PA class) keeps its plots on its own page whenever they are drawn at a readable
                // size there: the tables and the charts are read together (owner, review 5).
                bool keep = c == 0 && card.Sections.FirstOrDefault(s => s.Name == name) is { Tables.Count: > 0 } && here >= MinPlotSize;
                if (!keep && here < OwnPage * fresh)
                {
                    flow.NewPage();
                    top = page.Margin;
                    placed = alone;
                }
                float t0 = top;
                var drawn = placed;
                flow.Draw(canvas =>
                {
                    canvas.Save();
                    canvas.ClipRect(new SKRect(0, t0 - 2, page.Width, page.Height));
                    canvas.Translate(0, t0 - page.Margin);
                    drawPlots(canvas, drawn, new PagePlacement(page.Width, page.Height - t0 + page.Margin, page.Margin));
                    canvas.Restore();
                });
            }
        }
        return flow.Pages();
    }

    /// <summary>The smallest a plot is drawn, page points (the root of its area): a tab with more plots than a page holds at
    /// this size continues on further pages, so a report over every measured bias stays readable.</summary>
    internal const float MinPlotSize = 180;

    /// <summary>
    /// A tab's plots in pages: all of them when a page of their own draws them at <see cref="MinPlotSize"/> or larger, else
    /// the most a page holds at that size, an even number so a bias's S21 and its Smith chart stay on one page.
    /// </summary>
    internal static IReadOnlyList<IReadOnlyList<PlacedPlot>> Paged(IReadOnlyList<PlacedPlot> plots, float width, float height)
    {
        if (plots.Count <= 2 || Arrange(plots, width, height).Size >= MinPlotSize) return [plots];
        int n = 2;
        while (n < plots.Count && Arrange([.. plots.Take(n + 1)], width, height).Size >= MinPlotSize) n++;
        if (n > 2 && n % 2 == 1) n--;
        return [.. plots.Chunk(n)];
    }

    /// <summary>A tab's plots go on a page of their own when the room under its text would draw them smaller than this
    /// fraction of a whole page's size.</summary>
    private const float OwnPage = 0.75f;

    /// <summary>The space between plots when they are re-flowed, page points.</summary>
    private const double PlotGap = 14;

    /// <summary>The widest and the tallest a rectangular plot is drawn, width over height.</summary>
    private const double WidestAspect = 1.9, TallestAspect = 0.95;

    /// <summary>
    /// A tab's plots re-flowed into a grid that fills a region of the page, in the number of columns that draws them
    /// largest, and the linear size they are then drawn at (the root of the mean plot area). Each plot takes its cell's
    /// shape within <see cref="TallestAspect"/>…<see cref="WidestAspect"/> — a Smith chart or polar plot stays square — so
    /// the grid fills the region rather than a fixed-shape layout being shrunk until its longer side fits (owner, review 3:
    /// six DC plots in two columns took half the page). The positions and sizes are in page points, so they draw at scale 1.
    /// </summary>
    internal static (IReadOnlyList<PlacedPlot> Plots, float Size) Arrange(IReadOnlyList<PlacedPlot> plots, float width, float height)
    {
        if (plots.Count == 0 || width <= 0 || height <= 0) return (plots, 0f);
        IReadOnlyList<PlacedPlot> best = plots;
        double bestSize = -1;
        for (int cols = 1; cols <= plots.Count; cols++)
        {
            int rows = (plots.Count + cols - 1) / cols;
            double cellW = (width - (cols - 1) * PlotGap) / cols, cellH = (height - (rows - 1) * PlotGap) / rows;
            if (cellW <= 0 || cellH <= 0) continue;
            var placed = new List<PlacedPlot>(plots.Count);
            double area = 0;
            for (int k = 0; k < plots.Count; k++)
            {
                var p = plots[k];
                double w = cellW, h = cellH;
                if (p.Plot.PlotType.IsComplex())
                {
                    // Square, plus the rows a Smith or Polar canvas grows by under its chart (its frequency caption, a
                    // legend below it) and above it (its title), which scale with its width as the Data Display sizes them.
                    double s0 = Math.Min(cellW, cellH);
                    double grow = (PlotCanvasGeometry.BottomLabelExtraLogical(p.Plot, s0) + PlotCanvasGeometry.TopLabelExtraLogical(p.Plot, s0)) / s0;
                    w = Math.Min(cellW, cellH / (1 + grow));
                    h = w * (1 + grow);
                }
                else if (w / h > WidestAspect) w = h * WidestAspect;
                else if (w / h < TallestAspect) h = w / TallestAspect;
                // A table is as tall as its rows — drawn at its width over its authored width, as the composer draws it —
                // and so, like the charts beside it, sits in the middle of its cell rather than hanging from the top of it
                // with empty column rules below (owner, review 3).
                if (p.Plot.PlotType == PlotType.Table && p.LogicalWidth > 0)
                    h = Math.Min(cellH, TableRenderer.RequiredCanvasHeight(p.Plot, (float)(w / p.LogicalWidth)) + 2);
                // Centred in its cell, so a narrowed plot does not leave its gap all on one side.
                double left = k % cols * (cellW + PlotGap) + (cellW - w) / 2, top = k / cols * (cellH + PlotGap) + (cellH - h) / 2;
                placed.Add(Moved(p, left, top, w, h));
                area += w * h;
            }
            double size = Math.Sqrt(area / plots.Count);
            if (size > bestSize) { bestSize = size; best = placed; }
        }
        return (best, (float)bestSize);
    }

    private static PlacedPlot Moved(PlacedPlot p, double left, double top, double width, double height) => new()
    {
        Plot = p.Plot, ViewLeft = left, ViewTop = top, ViewWidth = width, ViewHeight = height,
        // A Table's zoom is drawn width over LogicalWidth, so keeping the authored width scales its text with its cell.
        LogicalWidth = p.LogicalWidth, LabelStripViewWidth = p.LabelStripViewWidth * width / p.ViewWidth,
        LeftLabelStrips = p.LeftLabelStrips, RightLabelStrips = p.RightLabelStrips,
        MarkerBoxes = [.. p.MarkerBoxes.Select(b => b with { ViewLeft = left + (b.ViewLeft - p.ViewLeft) * width / p.ViewWidth,
                                                             ViewTop = top + (b.ViewTop - p.ViewTop) * height / p.ViewHeight })],
        MarkerTable = p.MarkerTable is { } table ? table with
        {
            ViewLeft = left + (table.ViewLeft - p.ViewLeft) * width / p.ViewWidth,
            ViewTop = top + (table.ViewTop - p.ViewTop) * height / p.ViewHeight,
        } : null,
        ShowFilePrefix = p.ShowFilePrefix, AlwaysShowSource = p.AlwaysShowSource, AliasFor = p.AliasFor, Overlay = p.Overlay,
    };

    private static void Front(Flow flow, ReportCard card)
    {
        flow.Title(card.Comparison ? "Model Comparison Report" : "Model Validation Report");
        flow.Para($"{(card.Comparison ? "Models" : "Model")}: {card.Model} · Document: {card.Document}", flow.Small, Muted);
        flow.Space(8);
        // The overall grade alone: a legend of the three grades under it read as three more grades (owner, review 4), and
        // each scorecard row says what its own grade means. How the overall grade is formed is the same in every report,
        // so it lives in the documentation, not in the report (review 7).
        flow.GradeLine("Overall grade", card.Overall, bold: true);
        flow.Space(6);

        flow.Heading("Scorecard");
        if (card.Scores.Count == 0) flow.Para("No test produced a grade.", flow.Body, Muted);
        else
        {
            float[] w = Columns(flow.Width, 54, 150, 230);
            flow.Row(w, [("", flow.SmallBold), ("Test", flow.SmallBold), ("Result", flow.SmallBold), ("What it means", flow.SmallBold)], null);
            for (int i = 0; i < card.Scores.Count; i++)
            {
                var r = card.Scores[i];
                flow.Row(w, [("", flow.Small), ($"{r.Section} · {r.Test}", flow.Small), (r.Result, flow.Small), (r.Meaning, flow.Small)], r.Grade, shaded: i % 2 == 1);
            }
        }

        flow.Heading(card.Comparison ? "What is compared" : "Where the model is supported by data");
        foreach (string l in card.Validity) flow.Bullet(l);
        flow.Heading(card.Comparison ? "The models" : "How the model was fitted");
        foreach (string l in card.Methods) flow.Bullet(l);
        flow.Heading("Simulator settings");
        foreach (string l in card.Simulation) flow.Bullet(l);

        if (card.Comparison) return;     // a comparison reads no data set
        flow.Heading("Data");
        // Sized to its contents, so a set's name (one word) is never wrapped: the wider columns give up the room.
        flow.Table(new ReportTable("", ["Set", "Kind", "Used for", "Points", "Vgs", "Vds", "Ambient", "Also"],
            [.. card.Coverage.Select(c => (IReadOnlyList<string>)[c.Set, c.Kind, c.UsedFor, c.Points + (c.Excluded > 0 ? $" (+{c.Excluded} excl.)" : ""),
                                                                  c.Vgs, c.Vds, c.AmbientC, c.Other])]));
    }

    private static void Section(Flow flow, SectionText s, bool heading)
    {
        if (heading) flow.Heading(s.Name);
        else flow.Para(s.Name, flow.BodyBold, Ink);
        if (s.Conditions.Count > 0)
        {
            flow.Para("Conditions", flow.SmallBold, Ink);
            bool tabled = s.ConditionTables.Count > 0;
            foreach (string c in tabled ? s.ConditionNotes : s.Conditions)
                if (c.StartsWith("  ", StringComparison.Ordinal)) flow.Bullet(c.Trim(), indent: 22);
                else flow.Para(c, flow.Small, Ink, indent: 10);
            foreach (var t in s.ConditionTables) flow.Table(t);
        }
        // Results as tables where the section gives them, the lines they do not carry above; else its lines. With other
        // tables, the section's first line is their summary in a sentence, and only the lines after it are drawn.
        bool resultTables = s.ResultTables.Count > 0;
        var results = resultTables ? [.. s.ResultNotes] : s.Lines.Skip(s.TablesSummarise && s.Tables.Count > 0 ? 1 : 0).ToList();
        if (results.Count > 0 || resultTables)
        {
            flow.Para("Results", flow.SmallBold, Ink);
            foreach (string l in results) flow.Bullet(l);
            foreach (var t in s.ResultTables) flow.Table(t);
        }
        foreach (var t in s.Tables) flow.Table(t);
        foreach (string n in s.TableNotes) flow.Para(n, flow.Tiny, Muted);
    }

    /// <summary>Fixed column widths, the last taking what is left.</summary>
    private static float[] Columns(float width, params float[] fixedWidths) =>
        [.. fixedWidths, Math.Max(60, width - fixedWidths.Sum() - 6 * fixedWidths.Length)];

    /// <summary>Text flowed down pages: each call places its lines at the cursor, starting a page when they do not fit.</summary>
    private sealed class Flow
    {
        private readonly PagePlacement _page;
        private readonly List<List<Action<SKCanvas>>> _pages = [];
        public float Y { get; private set; }
        public float Width => _page.UsableWidth;
        private float Left => _page.Margin;
        private float Bottom => _page.Height - _page.Margin;

        public readonly Style Body, BodyBold, Small, SmallBold, Tiny, TinyBold, Head, Big;

        public Flow(PagePlacement page)
        {
            _page = page;
            Body = new(SkiaFonts.PlexRegular, SkiaFonts.DejaVuRegular, 9.5f);
            BodyBold = new(SkiaFonts.PlexBold, SkiaFonts.DejaVuBold, 9.5f);
            Small = new(SkiaFonts.PlexRegular, SkiaFonts.DejaVuRegular, 8f);
            SmallBold = new(SkiaFonts.PlexBold, SkiaFonts.DejaVuBold, 8f);
            Tiny = new(SkiaFonts.PlexRegular, SkiaFonts.DejaVuRegular, 7f);
            TinyBold = new(SkiaFonts.PlexBold, SkiaFonts.DejaVuBold, 7f);
            Head = new(SkiaFonts.PlexBold, SkiaFonts.DejaVuBold, 13f);
            Big = new(SkiaFonts.PlexBold, SkiaFonts.DejaVuBold, 20f);
            NewPage();
        }

        public void NewPage()
        {
            _pages.Add([c => c.Clear(SKColors.White)]);
            Y = _page.Margin;
        }

        public void Draw(Action<SKCanvas> a) => _pages[^1].Add(a);

        public List<Action<SKCanvas>> Pages() =>
            [.. _pages.Select(list => (Action<SKCanvas>)(c => { foreach (var a in list) a(c); }))];

        private void Need(float h)
        {
            if (Y + h > Bottom && Y > _page.Margin + 1) NewPage();
        }

        public void Space(float h) => Y += h;

        public void Title(string text)
        {
            Need(Big.Line);
            Text(text, Left, Y + Big.Size, Big, Ink);
            Y += Big.Line + 2;
        }

        public void Heading(string text)
        {
            Need(Head.Line + 2 * Body.Line);   // never strand a heading at a page's foot
            Y += 6;
            Text(text, Left, Y + Head.Size, Head, Ink);
            Y += Head.Line;
            float y = Y;
            Draw(c => { using var p = new SKPaint { Color = Rule, StrokeWidth = 0.6f, IsAntialias = true }; c.DrawLine(Left, y, Left + Width, y, p); });
            Y += 4;
        }

        public void Para(string text, Style s, SKColor colour, float indent = 0)
        {
            foreach (string line in Wrap(text, s, Width - indent))
            {
                Need(s.Line);
                Text(line, Left + indent, Y + s.Size, s, colour);
                Y += s.Line;
            }
            Y += 1;
        }

        public void Bullet(string text, float indent = 10)
        {
            var lines = Wrap(text, Small, Width - indent - 8);
            for (int i = 0; i < lines.Count; i++)
            {
                Need(Small.Line);
                if (i == 0) Text("•", Left + indent, Y + Small.Size, Small, Muted);
                Text(lines[i], Left + indent + 8, Y + Small.Size, Small, Ink);
                Y += Small.Line;
            }
            Y += 1.5f;
        }

        /// <summary>A grade swatch with its label beside it.</summary>
        public void GradeLine(string label, Grade g, bool bold = false)
        {
            var s = bold ? BodyBold : Small;
            Need(s.Line + 3);
            float y = Y;
            Swatch(Left, y, 54, s.Line, g);
            Text(label, Left + 62, y + s.Size, s, Ink);
            Y += s.Line + 3;
        }

        /// <summary>One table row: each cell wrapped in its column; a grade, when given, fills the first cell as a swatch.</summary>
        public void Row(float[] widths, (string Text, Style Style)[] cells, Grade? grade, bool shaded = false)
        {
            var wrapped = cells.Select((c, i) => Wrap(c.Text, c.Style, widths[i])).ToArray();
            float h = wrapped.Select((l, i) => Math.Max(1, l.Count) * cells[i].Style.Line).Max() + 4;
            Need(h);
            float x = Left, y = Y;
            if (shaded) Band(y, h, StripeFill);
            if (grade is { } g) Swatch(x, y + 1, widths[0], Small.Line, g);
            for (int i = 0; i < cells.Length; i++)
            {
                for (int k = 0; k < wrapped[i].Count; k++)
                    Text(wrapped[i][k], x, y + cells[i].Style.Size + k * cells[i].Style.Line, cells[i].Style, grade == Grade.NotTested ? Muted : Ink);
                x += widths[i] + 6;
            }
            float ry = y + h - 1;
            Draw(c => { using var p = new SKPaint { Color = Rule, StrokeWidth = 0.4f, IsAntialias = true }; c.DrawLine(Left, ry, Left + Width, ry, p); });
            Y += h;
        }

        /// <summary>A table header's fill, and the very light grey every other row is laid on so a row is easy to follow.</summary>
        private static readonly SKColor HeaderFill = new(0xEE, 0xEE, 0xEE), StripeFill = new(0xF3, 0xF3, 0xF3);

        private void Band(float y, float h, SKColor colour) => Draw(c =>
        {
            using var p = new SKPaint { Color = colour, IsAntialias = true };
            c.DrawRect(new SKRect(Left, y, Left + Width, y + h - 1), p);
        });

        /// <summary>The space between a table's columns, page points.</summary>
        private const float ColumnGap = 8;

        /// <summary>
        /// A table across the page: each column as wide as its widest cell (wrapped where the whole would not fit), numbers
        /// right-aligned, a pass mark coloured. One that runs onto another page repeats its header at the foot of the page it
        /// leaves and at the head of the page it continues on.
        /// </summary>
        public void Table(ReportTable t)
        {
            if (t.Rows.Count == 0) return;
            Space(3);
            int n = t.Headers.Count;
            // Small type when the table fits the width in it, else tiny.
            var (body, head) = (Small, SmallBold);
            float[] natural = Natural(t, body, head);
            if (natural.Sum() + ColumnGap * (n - 1) > Width) { (body, head) = (Tiny, TinyBold); natural = Natural(t, body, head); }
            float[] w = Fit(t, natural, body, head);
            bool[] numeric = [.. Enumerable.Range(0, n).Select(c => t.Rows.All(r => c >= r.Count || IsNumber(r[c])))];

            float RowHeight(IReadOnlyList<string> cells, Style s) =>
                Enumerable.Range(0, n).Max(c => Math.Max(1, Wrap(c < cells.Count ? cells[c] : "", s, w[c]).Count)) * s.Line + 4;
            float headH = RowHeight(t.Headers, head);
            // The title, the header and the first row together — and room for the header at the foot when more rows follow.
            float titleH = t.Title.Length > 0 ? Wrap(t.Title, SmallBold, Width).Count * SmallBold.Line + 1 : 0;
            Need(titleH + headH + RowHeight(t.Rows[0], body) + (t.Rows.Count > 1 ? headH : 0));
            if (t.Title.Length > 0) Para(t.Title, SmallBold, Ink);
            TableRow(t.Headers, w, head, headH, numeric, header: true);
            for (int i = 0; i < t.Rows.Count; i++)
            {
                var r = t.Rows[i];
                float h = RowHeight(r, body);
                // A row other than the last leaves room under it for the header a page break would draw at the foot.
                float need = h + (i < t.Rows.Count - 1 ? headH : 0);
                if (Y + need > Bottom && Y > _page.Margin + headH + 1)
                {
                    TableRow(t.Headers, w, head, headH, numeric, header: true);
                    NewPage();
                    TableRow(t.Headers, w, head, headH, numeric, header: true);
                }
                TableRow(r, w, body, h, numeric, header: false, shaded: i % 2 == 1);
            }
            Y += 3;
        }

        /// <summary>Each column's natural width: its widest cell or header on one line.</summary>
        private static float[] Natural(ReportTable t, Style body, Style head) =>
            [.. Enumerable.Range(0, t.Headers.Count).Select(c => Math.Max(Measure(t.Headers[c], head),
                    t.Rows.Select(r => c < r.Count ? Measure(r[c], body) : 0).DefaultIfEmpty(0).Max()))];

        /// <summary>The columns fitted to the page: their natural widths spread over the width when they fit, else the widest
        /// narrowed (down to their longest word) until they do.</summary>
        private float[] Fit(ReportTable t, float[] natural, Style body, Style head)
        {
            int n = natural.Length;
            float room = Width - ColumnGap * (n - 1);
            float[] min = [.. Enumerable.Range(0, n).Select(c => Math.Min(natural[c], Math.Max(
                t.Headers[c].Split(' ').Max(x => Measure(x, head)),
                t.Rows.SelectMany(r => c < r.Count ? r[c].Split(' ') : []).Select(x => Measure(x, body)).DefaultIfEmpty(0).Max())))];
            if (natural.Sum() <= room)
            {
                // A narrow table keeps its columns near their own widths rather than spreading a few across the page.
                float extra = natural.Sum() < 0.6f * room ? Math.Min(24, (room - natural.Sum()) / n) : (room - natural.Sum()) / n;
                return [.. natural.Select(x => x + extra)];
            }
            float[] w = [.. natural];
            for (int pass = 0; pass < 50 && w.Sum() > room; pass++)
            {
                float over = w.Sum() - room;
                float slack = Enumerable.Range(0, n).Sum(c => w[c] - min[c]);
                if (slack <= 0.5f) break;
                for (int c = 0; c < n; c++) w[c] -= over * (w[c] - min[c]) / slack;
            }
            return w;
        }

        private static bool IsNumber(string s) =>
            s is "" or "—" || (s.Length > 0 && (char.IsDigit(s[0]) || s[0] is '-' or '+' or '−' or '.') && !s.Contains(' ') || s.StartsWith("Infinity", StringComparison.Ordinal));

        private void TableRow(IReadOnlyList<string> cells, float[] w, Style s, float h, bool[] numeric, bool header, bool shaded = false)
        {
            float y = Y;
            if (header || shaded) Band(y, h, header ? HeaderFill : StripeFill);
            float x = Left;
            for (int i = 0; i < w.Length; i++)
            {
                var lines = Wrap(i < cells.Count ? cells[i] : "", s, w[i]);
                SKColor colour = !header && i < cells.Count && cells[i] == "✓" ? Colour(Grade.Green)
                               : !header && i < cells.Count && cells[i] == "✗" ? Colour(Grade.Red) : Ink;
                for (int k = 0; k < lines.Count; k++)
                {
                    float tx = numeric[i] ? x + w[i] - Measure(lines[k], s) : x;
                    // A value followed by its pass mark: the value in ink, the mark in its colour.
                    if (!header && lines[k].Length > 2 && (lines[k].EndsWith(" ✓", StringComparison.Ordinal) || lines[k].EndsWith(" ✗", StringComparison.Ordinal)))
                    {
                        string head = lines[k][..^1];
                        Text(head, tx, y + s.Size + 1 + k * s.Line, s, Ink);
                        Text(lines[k][^1..], tx + Measure(head, s), y + s.Size + 1 + k * s.Line, s, lines[k][^1] == '✓' ? Colour(Grade.Green) : Colour(Grade.Red));
                    }
                    else Text(lines[k], tx, y + s.Size + 1 + k * s.Line, s, colour);
                }
                x += w[i] + ColumnGap;
            }
            float ry = y + h - 1;
            Draw(c => { using var p = new SKPaint { Color = Rule, StrokeWidth = 0.4f, IsAntialias = true }; c.DrawLine(Left, ry, Left + Width, ry, p); });
            Y += h;
        }

        private void Swatch(float x, float y, float w, float h, Grade g) => Draw(c =>
        {
            using var fill = new SKPaint { Color = Colour(g), IsAntialias = true };
            c.DrawRoundRect(new SKRect(x, y, x + w, y + h), 2.5f, 2.5f, fill);
            using var white = new SKPaint { Color = SKColors.White, IsAntialias = true };
            string t = ReportCard.GradeName(g);
            float tw = RendererText.MeasureTextWithFallback(t, SmallBold.Primary, SmallBold.Fallback);
            // The name is capitals, so it is centred by its cap height: the baseline half a cap below the middle.
            float cap = SmallBold.Primary.Metrics.CapHeight is > 0 and var ch ? ch : -0.7f * SmallBold.Primary.Metrics.Ascent;
            RendererText.DrawLeftTextWithFallback(c, t, x + (w - tw) / 2, y + (h + cap) / 2, SmallBold.Primary, SmallBold.Fallback, white);
        });

        private void Text(string text, float x, float y, Style s, SKColor colour) => Draw(c =>
        {
            using var paint = new SKPaint { Color = colour, IsAntialias = true };
            RendererText.DrawLeftTextWithFallback(c, text, x, y, s.Primary, s.Fallback, paint);
        });

        /// <summary>Greedy word wrap to <paramref name="width"/>; a word wider than the column is broken by characters.</summary>
        private static List<string> Wrap(string text, Style s, float width)
        {
            var lines = new List<string>();
            if (string.IsNullOrEmpty(text)) return lines;
            string current = "";
            foreach (string word in text.Split(' '))
            {
                string candidate = current.Length == 0 ? word : current + " " + word;
                if (Measure(candidate, s) <= width) { current = candidate; continue; }
                if (current.Length > 0) lines.Add(current);
                current = word;
                while (current.Length > 1 && Measure(current, s) > width)
                {
                    int n = current.Length - 1;
                    while (n > 1 && Measure(current[..n], s) > width) n--;
                    lines.Add(current[..n]);
                    current = current[n..];
                }
            }
            if (current.Length > 0) lines.Add(current);
            return lines;
        }

        private static float Measure(string t, Style s) => RendererText.MeasureTextWithFallback(t, s.Primary, s.Fallback);
    }

    /// <summary>A font pair (Plex, DejaVu for what Plex lacks) at one size, and its line height.</summary>
    private sealed class Style(SKTypeface primary, SKTypeface fallback, float size)
    {
        public SKFont Primary { get; } = new(primary, size) { Subpixel = true };
        public SKFont Fallback { get; } = new(fallback, size) { Subpixel = true };
        public float Size => size;
        public float Line => size * 1.35f;
    }
}
