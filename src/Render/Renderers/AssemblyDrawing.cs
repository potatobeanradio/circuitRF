// The sheets a packaging house builds a package's inside from: where the dies go, where every wire group's feet go, how high the loops are, and the
// two lists. Drawn from AssemblyPlan, everything from the package's centre.
using System.Globalization;
using CircuitRF.Core.Packages;
using CircuitRF.Design.Layout.Drawings;
using SkiaSharp;
using static CircuitRF.Render.DrawingSheet;
using static CircuitRF.Render.ReportFurniture;

namespace CircuitRF.Render;

public static class AssemblyDrawing
{
    /// <summary>The sheets, in the order a part is built: <c>die-attach</c> has the dies and no wire on it, <c>wire-bond</c> the dies as they then stand and
    /// only the wires dimensioned, and <c>wire-loops</c> each wire group from the side, <c>package-side</c> all of them over the dies with the bonding tool at their feet. <c>package</c> is the whole on its board with nothing dimensioned, and the
    /// other three are lists.</summary>
    public static readonly IReadOnlyList<string> Sheets = ["package", "package-on-board", "die-attach", "wire-bond", "wire-loops", "package-side", "package-bom", "wire-table", "wire-list"];

    /// <summary>Draws one sheet over a page of that size; false where there is no such sheet.</summary>
    public static bool Draw(SKCanvas c, AssemblyPlan plan, string sheet, float w, float h)
    {
        ArgumentNullException.ThrowIfNull(plan);
        switch (sheet)
        {
            case "package": OnBoard(c, plan, w, h, false); return true;
            case "package-on-board": OnBoard(c, plan, w, h, plan.Board.Count > 0); return true;
            case "die-attach": DieAttach(c, plan, w, h); return true;
            case "wire-bond": WireBond(c, plan, w, h); return true;
            case "wire-loops": Sections(c, plan, w, h); return true;
            case "package-side": AssemblySideDrawing.Draw(c, plan, Wires, w, h); return true;
            case "package-bom": Fit(c, Bom(plan), w, h); return true;
            case "wire-table": Fit(c, Bonds(plan), w, h); return true;
            case "wire-list": Fit(c, Feet(plan), w, h); return true;
            default: return false;
        }
    }

    /// <summary>A table at its own size; one longer than the page in as many columns as leave it largest.</summary>
    internal static void Fit(SKCanvas c, SlideTable t, float w, float h)
    {
        const float Gap = 14;
        var (cols, k) = Enumerable.Range(1, 6).Select(n =>
        {
            var part = t with { Rows = [.. t.Rows.Take((t.Rows.Count + n - 1) / n)] };
            float high = SlideDeckDocument.Table(null, part, 0, 0, w), wide = SlideDeckDocument.TableWidth(t);
            return (n, k: Math.Min(1, Math.Min(h / high, n == 1 ? 1 : (w - Gap * (n - 1)) / n / wide)));
        }).MaxBy(q => q.k);
        int rows = (t.Rows.Count + cols - 1) / cols;
        for (int i = 0; i < cols; i++)
        {
            c.Save();
            c.Translate(i * (w + Gap) / cols, 0);
            c.Scale(k);
            SlideDeckDocument.Table(c, t with { Rows = [.. t.Rows.Skip(i * rows).Take(rows)] }, 0, 0, (w - Gap * (cols - 1)) / cols / k);
            c.Restore();
        }
    }

    private static string Mil(double mm) => (mm / 0.0254).ToString("0.##", CultureInfo.InvariantCulture);
    private static string Pitch(AssemblyPlan plan, AssemblyWires a) => a.Count < 2 ? "" : a.PitchMaxMm - a.PitchMm < 2e-3 ? plan.Unit.Of(Whole(a) / (a.Count - 1)) : $"{plan.Unit.Of(a.PitchMm)} to {plan.Unit.Of(a.PitchMaxMm)}";
    private static double Whole(AssemblyWires a) => Math.Sqrt(Math.Pow(a.Wires[^1][0].X - a.Wires[0][0].X, 2) + Math.Pow(a.Wires[^1][0].Y - a.Wires[0][0].Y, 2));
    private static string Turn(double deg) => deg.ToString("0.#", CultureInfo.InvariantCulture) + "°";
    private static SKColor ColorOf(AssemblyPlan plan, AssemblyWires a) => Wires[plan.Wires.ToList().IndexOf(a) % Wires.Length];

    /// <summary>What stands in the package, the package itself and the wire.</summary>
    public static SlideTable Bom(AssemblyPlan plan)
    {
        var rows = new List<string[]>
        {
            new[] { "", "", "1", plan.Package.Name, "Package", plan.Unit.Of((double)plan.Package.Largest.X), plan.Unit.Of((double)plan.Package.Largest.Y), plan.Unit.Of((double)(plan.Package.HeightMm)), plan.Unit.Of(0), plan.Unit.Of(0), "0°" },
        };
        foreach (var p in plan.Parts)
        {
            // as it is ordered: its own cell's x and y, not the turned one's
            bool across = Math.Abs(p.Turn % 180 - 90) < 45;
            rows.Add([$"{p.Item}", p.Ref, "1", p.Name, p.What, plan.Unit.Of(across ? p.Box.H : p.Box.W), plan.Unit.Of(across ? p.Box.W : p.Box.H), plan.Unit.Of(p.ThickMm), plan.Unit.Of(p.Box.Cx), plan.Unit.Of(p.Box.Cy), Turn(p.Turn)]);
        }
        foreach (var g in plan.Wires.GroupBy(a => (a.Material, Math.Round(a.DiameterMm, 4))))
            rows.Add(["", string.Join(" ", g.Select(a => a.Item)), $"{g.Sum(a => a.Count)}", $"{g.Key.Material} wire, {Mil(g.Key.Item2)} mil", string.Create(CultureInfo.InvariantCulture, $"{g.Sum(a => a.Count * a.LengthMm) / 1000:0.00} m in all"), "", "", "", "", "", ""]);
        return new SlideTable(["Item", "Ref", "Qty", "Die or part", "What it is", $"X, {plan.Unit.Name}", $"Y, {plan.Unit.Name}", $"Z, {plan.Unit.Name}", $"Centre X, {plan.Unit.Name}", $"Centre Y, {plan.Unit.Name}", "Turned"], rows);
    }

    /// <summary>A height, and that it is the lowest there is where that was asked for.</summary>
    internal static string Low(AssemblyWires a, string height) => a.AsLowAsPossible ? height + " ALAP" : height;

    /// <summary>Every wire group: how many, of what, from where to where, and its shape.</summary>
    public static SlideTable Bonds(AssemblyPlan plan) => new(
        ["Group", "Wires", "Metal, mil", "From", "To", $"Pitch, {plan.Unit.Name}", $"Span, {plan.Unit.Name}", $"Loop, {plan.Unit.Name}", $"Length, {plan.Unit.Name}", $"First wire X, Y, {plan.Unit.Name}", $"to X, Y, {plan.Unit.Name}"],
        [.. plan.Wires.Select(a => new[] { a.Name, $"{a.Count}", $"{a.Material}, {Mil(a.DiameterMm)}", a.From.On, a.To.On, a.Count < 2 ? "" : Pitch(plan, a), plan.Unit.Of(a.SpanMm), Low(a, plan.Unit.Of(a.LoopMm)), plan.Unit.Of(a.LengthMm),
            $"{plan.Unit.Of(a.Wires[0][0].X)}, {plan.Unit.Of(a.Wires[0][0].Y)}", $"{plan.Unit.Of(a.Wires[0][^1].X)}, {plan.Unit.Of(a.Wires[0][^1].Y)}" })]);

    /// <summary>Both feet of every wire, for the bonder.</summary>
    public static SlideTable Feet(AssemblyPlan plan) => new(["Wire", $"X, {plan.Unit.Name}", $"Y, {plan.Unit.Name}", $"to X, {plan.Unit.Name}", $"to Y, {plan.Unit.Name}"],
        [.. plan.Wires.SelectMany(a => a.Wires.Select((v, i) => new[] { $"{a.Item}-{i + 1}", plan.Unit.Of(v[0].X), plan.Unit.Of(v[0].Y), plan.Unit.Of(v[^1].X), plan.Unit.Of(v[^1].Y) }))]);

    /// <summary>How far past the body the leads are drawn; less on the wire sheet, whose room goes to the feet.</summary>
    private const double LeadReach = 1.2, WireReach = 0.55;

    private static (double X, double Y)[] Points(IEnumerable<(decimal X, decimal Y)> q) => [.. q.Select(v => ((double)v.X, (double)v.Y))];

    /// <summary>A lead from above, its far end cut square across a little past the body. A bent one runs on beside the body and is cut the way it points.</summary>
    private static (double X, double Y)[] Trimmed(PackageBody body, PackageLeadBody lead, double reach)
    {
        double bx = (double)body.BodyXMm / 2, by = (double)body.BodyYMm / 2;
        var q = Points(lead.Plan);
        bool up = q.Max(v => Math.Abs(v.Y)) - by >= 0.5;
        return [.. q.Select(v => up ? (v.X, Math.Clamp(v.Y, -by - reach, by + reach)) : (Math.Clamp(v.X, -bx - reach, bx + reach), v.Y))];
    }

    private static MmBox Whole(PackageBody body, double reach)
        => body.Leads.SelectMany(l => Trimmed(body, l, reach)).Aggregate(new MmBox(-(double)body.Largest.X / 2, -(double)body.Largest.Y / 2, (double)body.Largest.X / 2, (double)body.Largest.Y / 2), (b, q) => b.With(q.X, q.Y));

    /// <summary>The package from above: its flange, on that the area its dies stand in, then the leads and the outline of the body.
    /// <paramref name="solid"/>: the flange in one colour all over, the die area only an outline on it.</summary>
    private static void Package(DrawingSheet s, AssemblyPlan plan, double reach, bool solid = false)
    {
        var body = plan.Package;
        if (body.SlugXMm > 0) s.Shape(Rect(-(double)body.SlugXMm / 2, -(double)body.SlugYMm / 2, (double)body.SlugXMm / 2, (double)body.SlugYMm / 2), Flange, Ink, 0.7f);
        else if (body.Pad is { } pad) s.Shape(Points(pad), Flange, Ink, 0.7f);
        // a ceramic frame's window; in a moulded body, round the parts
        var land = body.WindowMm.X > 0 ? new MmBox(-(double)body.WindowMm.X / 2, -(double)body.WindowMm.Y / 2, (double)body.WindowMm.X / 2, (double)body.WindowMm.Y / 2) : plan.Parts.Aggregate(MmBox.Empty, (b, p) => b.With(p.Box));
        double round = body.WindowMm.X > 0 ? 0 : 0.35;
        s.Shape(Rect(land.X0 - round, land.Y0 - round, land.X1 + round, land.Y1 + round), solid ? null : Land, solid ? Ink : Muted, 0.4f, dashed: solid);
        foreach (var lead in body.Leads) s.Shape(Trimmed(body, lead, reach), Lead.WithAlpha(150), Ink, 0.5f);
        double bx = (double)body.BodyXMm / 2, by = (double)body.BodyYMm / 2;
        s.Shape(Rect(-bx, -by, bx, by), null, Muted, 0.6f, dashed: true);
    }

    private static readonly (string, SKColor)[] Colors = [("Flange", Flange), ("Die area", Land), ("Lead", Lead.WithAlpha(150)), ("Die or capacitor", Die), ("Bond pad", Pad)];

    private static void Parts(DrawingSheet s, IEnumerable<AssemblyPart> parts)
    {
        foreach (var p in parts)
        {
            s.Shape(Rect(p.Box.X0, p.Box.Y0, p.Box.X1, p.Box.Y1), Die, Ink, 0.7f);
            foreach (var q in p.Pads) s.Shape(Rect(q.Box.X0, q.Box.Y0, q.Box.X1, q.Box.Y1), Pad, Muted, 0.35f);
        }
    }

    private static void Bonded(DrawingSheet s, AssemblyWires a, SKColor color, float width)
    {
        using var line = Stroke(color, width);
        using var foot = Fill(color);
        foreach (var w in a.Wires)
        {
            s.C.DrawLine(s.X(w[0].X), s.Y(w[0].Y), s.X(w[^1].X), s.Y(w[^1].Y), line);
            foreach (var q in new[] { w[0], w[^1] }) s.C.DrawCircle(s.X(q.X), s.Y(q.Y), width * 0.95f, foot);
        }
    }

    /// <summary>Each lead's name at its far end, clear of the lines that cross it.</summary>
    /// <param name="lines">Where those are along the page.</param>
    private static void Named(DrawingSheet s, PackageBody body, double reach, IReadOnlyList<float> lines)
    {
        double bx = (double)body.BodyXMm / 2, by = (double)body.BodyYMm / 2;
        foreach (var lead in body.Leads)
        {
            var q = Trimmed(body, lead, reach);
            double Out((double X, double Y) v) => Math.Max(Math.Abs(v.X) - bx, Math.Abs(v.Y) - by);
            double far = q.Max(Out);
            // a bent lead's side runs beyond the body too: its end is what is furthest along y
            var tip = q.Where(v => Math.Abs(v.Y) > by + 0.5 ? Math.Abs(v.Y) > q.Max(u => Math.Abs(u.Y)) - 0.01 : Out(v) > far - 0.01 && q.All(u => Math.Abs(u.Y) <= by + 0.5)).ToArray();
            double lx = tip.Average(v => v.X), ly = tip.Average(v => v.Y), across = tip.Max(v => v.X) - tip.Min(v => v.X);
            float half = s.Bold.MeasureText(lead.Name) / 2 + 2;
            float at = new[] { 0, 0.3, -0.3, 0.38, -0.38, 0.15, -0.15 }.Select(f => s.X(lx + (across > 2 ? across * f : 0))).OrderBy(x => lines.Any(v => Math.Abs(v - x) < half) ? 1 : 0).First();
            s.Say(lead.Name, at, s.Y(ly) + (Math.Abs(ly) < by ? 2.6f : ly > 0 ? 11 : -5), bold: true, color: Ink, patch: false);
        }
    }

    /// <summary>The package on its board, its lid off and its leads whole, with the wires.</summary>
    /// <param name="sized">With the board's width and height, where the laminate drawn is the board and not a patch to stand the package on.</param>
    private static void OnBoard(SKCanvas c, AssemblyPlan plan, float w, float h, bool sized)
    {
        const double Far = 100;
        var all = plan.Board.SelectMany(r => r[0]).Aggregate(Whole(plan.Package, Far), (b, q) => b.With(q.X, q.Y));
        const float Foot = 30;
        // a long board lies along the page, its input at the left: the package's top to the right
        bool lying = all.H > 1.3 * all.W && w > h;
        // a board's two dimensions stand above it and at its right
        float dims = sized ? 22 : 0, wide = w - dims, high = h - Foot - dims;
        float across = lying ? high - 4 : wide - 4, up = lying ? wide - 4 : high - 4;
        float k = (float)Math.Min(across / all.W, up / all.H);
        c.Save();
        c.Translate(wide / 2, dims + high / 2);
        if (lying) c.RotateDegrees(90);
        using (var s = new DrawingSheet(c, k, -(float)all.Cx * k, (float)all.Cy * k))
        {
            s.Area(plan.Board, Laminate, Muted);
            c.Save();
            // the copper ends with the board: a line's end drawn past it is a port's
            if (plan.Board.Count > 0) c.ClipRect(new SKRect(s.X(all.X0), s.Y(all.Y1), s.X(all.X1), s.Y(all.Y0)));
            s.Area(plan.Copper, BoardCopper, null);
            c.Restore();
            Package(s, plan, Far);
            Parts(s, plan.Parts);
            foreach (var a in plan.Wires) Bonded(s, a, ColorOf(plan, a), Math.Clamp((float)a.DiameterMm * k, 0.5f, 3));
            if (!lying) Named(s, plan.Package, Far, []);
        }
        c.Restore();
        using var page = new DrawingSheet(c, k, wide / 2, dims + high / 2);
        if (sized)
        {
            var board = plan.Board.SelectMany(r => r[0]).Aggregate(MmBox.Empty, (b, q) => b.With(q.X, q.Y));
            var (x0, x1, y0, y1) = lying ? (board.Y0 - all.Cy, board.Y1 - all.Cy, all.Cx - board.X1, all.Cx - board.X0) : (board.X0 - all.Cx, board.X1 - all.Cx, board.Y0 - all.Cy, board.Y1 - all.Cy);
            float left = page.X(x0), right = page.X(x1), top = page.Y(y1), foot = page.Y(y0);
            page.Linear(false, left, right, top - 12, (top - 2, top - 2), plan.Unit.Overall(x1 - x0));
            page.Linear(true, top, foot, right + 12, (right + 2, right + 2), plan.Unit.Overall(y1 - y0));
        }
        if (lying)
            foreach (var lead in plan.Package.Leads)
            {
                // beyond the lead's outer end
                var box = Trimmed(plan.Package, lead, Far).Aggregate(MmBox.Empty, (b, q) => b.With(q.X, q.Y));
                bool top = box.Cy > 0;
                page.Say(lead.Name, page.X((top ? box.Y1 : box.Y0) - all.Cy) + (top ? 4 : -4), page.Y(-(box.Cx - all.Cx)) + 3, top ? SKTextAlign.Left : SKTextAlign.Right, true);
            }
        page.Key(w, h - 11, Colors);
        page.Key(w, h, ("Board", Laminate), ("Board copper", BoardCopper));
        page.Say("Mould compound not shown.", 0, h - 2, SKTextAlign.Left, color: Muted, patch: false);
    }

    /// <summary>For the die attach: the flange, the leads and every part on it, with its number, its size and its centre from the datum. No wire.</summary>
    private static void DieAttach(SKCanvas c, AssemblyPlan plan, float w, float h)
    {
        var body = plan.Package;
        var all = Whole(body, LeadReach);
        const float List = 178, Left = 52, Right = 74, Head = 62, Foot = 72;
        float k = (float)Math.Min((w - List - Left - Right) / all.W, (h - Head - Foot) / all.H), cx = List + Left + (w - List - Left - Right) / 2, cy = Head + (h - Head - Foot) / 2;
        using var s = new DrawingSheet(c, k, cx, cy);
        Package(s, plan, LeadReach, solid: true);
        Parts(s, plan.Parts);
        float top = s.Y(all.Y1), foot = s.Y(all.Y0), left = s.X(all.X0), right = s.X(all.X1);
        s.Datum(0, 0, new SKRect(left - 8, top - 6, right + 8, foot + 6));
        Named(s, body, LeadReach, [.. plan.Parts.Select(p => s.X(p.Box.Cx))]);

        // the numbers: those nearer the top above, the rest below
        foreach (bool up in new[] { true, false })
        {
            var row = plan.Parts.Where(p => p.Box.Cy >= 0 == up).OrderBy(p => p.Box.Cx).ThenByDescending(p => p.Box.Cy).ToList();
            float[] at = Spread([.. row.Select(p => s.X(p.Box.Cx))], 16, left, right);
            for (int i = 0; i < row.Count; i++) s.Balloon($"{row[i].Item}", at[i], up ? top - 12 : foot + 12, s.X(row[i].Box.Cx), s.Y(row[i].Box.Cy), Ink);
        }
        s.Ordinates(false, [.. plan.Parts.GroupBy(p => Math.Round(p.Box.Cx, 3)).Select(g => (s.X(g.Key), s.Y(g.Min(p => p.Box.Cy)), plan.Unit.Of(g.Key))), (s.X(0), s.Y(0), plan.Unit.Of(0))], foot + 28, left, right, after: true);
        s.Ordinates(true, [.. plan.Parts.GroupBy(p => Math.Round(p.Box.Cy, 3)).Select(g => (s.Y(g.Key), s.X(g.Min(p => p.Box.Cx)), plan.Unit.Of(g.Key))), (s.Y(0), s.X(0), plan.Unit.Of(0))], left - 14, top, foot, after: false);
        void Size(double x, double y, float up, float over, string what)
        {
            if (x <= 0 || y <= 0) return;
            s.Linear(false, s.X(-x), s.X(x), top - up, (s.Y(y) - 2, s.Y(y) - 2), $"{what} {plan.Unit.With(2 * x)}");
            s.Linear(true, s.Y(y), s.Y(-y), right + over, (s.X(x) + 2, s.X(x) + 2), $"{what} {plan.Unit.With(2 * y)}");
        }
        Size((double)body.BodyXMm / 2, (double)body.BodyYMm / 2, 46, 40, "body");
        Size((double)body.SlugXMm / 2, (double)body.SlugYMm / 2, 31, 22, "flange");

        float py = 10, step = Math.Min(44, (h - 24) / Math.Max(1, plan.Parts.Count));
        foreach (var p in plan.Parts)
        {
            bool across = Math.Abs(p.Turn % 180 - 90) < 45;
            void Line(string text, int n, bool bold = false) { if (text.Length > 0 && 9 * n + 6 < step) s.Say(Clip(text, bold ? s.Bold : s.Text, List - 20), 19, py - 1 + 9 * n, SKTextAlign.Left, bold, bold ? Ink : Muted); }
            s.Ring($"{p.Item}", 8, py, Ink);
            Line($"{p.Ref}  {p.Name}", 0, true);
            Line($"{plan.Unit.Of(across ? p.Box.H : p.Box.W)} × {plan.Unit.Of(across ? p.Box.W : p.Box.H)} × {plan.Unit.With(p.ThickMm)}{(p.Turn is > 0.05 and < 359.95 ? $", turned {Turn(p.Turn)}" : "")}", 1);
            Line(p.What, 2);
            Line(Pads(p), 3);
            py += step;
        }
        Note(c, $"{plan.Name}, die attach, from above. All dimensions in {plan.Unit.Word}, from the package's centre to each part's centre. Dashed on the flange: the die area. Leads cut short.", h);
        s.Key(w, h, [.. Colors.Where(q => q.Item1 != "Die area")]);
    }

    // which way round a part goes: its pads in the order they stand
    private static string Pads(AssemblyPart p)
    {
        if (p.Pads.Count < 2 || p.Pads.Any(q => q.Name.Length == 0)) return "";
        bool up = p.Pads.Max(q => q.Box.Cy) - p.Pads.Min(q => q.Box.Cy) > p.Pads.Max(q => q.Box.Cx) - p.Pads.Min(q => q.Box.Cx);
        return $"Pads, {(up ? "bottom to top" : "left to right")}: {string.Join(", ", p.Pads.OrderBy(q => up ? q.Box.Cy : q.Box.Cx).Select(q => q.Name))}";
    }

    /// <summary>For the wire bonding: the parts as they were attached, and of the wires every row of feet from the datum, every pitch, and what each group is.</summary>
    private static void WireBond(SKCanvas c, AssemblyPlan plan, float w, float h)
    {
        var body = plan.Package;
        var all = Whole(body, WireReach);
        // a group whose feet are in a row along x is dimensioned above or below the package; one that runs across, by the ordinates at the foot
        var rows = plan.Wires.Where(a => a.Count > 1 && Math.Abs(a.Wires[^1][0].X - a.Wires[0][0].X) >= Math.Abs(a.Wires[^1][0].Y - a.Wires[0][0].Y)).ToList();
        var stacks = plan.Wires.Except(rows).ToList();
        double Mid(AssemblyWires a) => (a.Wires[0][0].Y + a.Wires[0][^1].Y) / 2;
        double From(AssemblyWires a) => a.Wires.Min(v => v[0].X);
        double To(AssemblyWires a) => a.Wires.Max(v => v[0].X);
        // groups side by side share a row
        static List<List<AssemblyWires>> Packed(IEnumerable<AssemblyWires> groups, Func<AssemblyWires, AssemblyWires, bool> clear)
        {
            var into = new List<List<AssemblyWires>>();
            foreach (var a in groups)
                if (into.FirstOrDefault(r => r.All(b => clear(a, b))) is { } room) room.Add(a); else into.Add([a]);
            return into;
        }
        bool Clear(AssemblyWires a, AssemblyWires b) => From(a) > To(b) + 3 || From(b) > To(a) + 3;
        var above = Packed(rows.Where(a => Mid(a) > 0).OrderBy(Mid), Clear);
        var below = Packed(rows.Where(a => Mid(a) <= 0).OrderByDescending(Mid), Clear);

        double flange = (double)body.SlugYMm / 2, mould = (double)body.BodyYMm / 2;
        double[] busy = [.. plan.Parts.SelectMany(p => new[] { p.Box.Y0, p.Box.Y1 }).Concat(plan.Wires.SelectMany(a => new[] { a.Wires[0][0].Y, a.Wires[0][^1].Y }))
                            .Concat(body.Leads.SelectMany(l => Trimmed(body, l, WireReach)).Select(q => q.Y)).Concat([-flange, flange, -mould, mould]).Order()];
        // a stretch only wires cross is cut short, so the feet are drawn as large as they can be
        List<(double From, double To, double Keep)> cuts = [.. busy.Zip(busy.Skip(1)).Where(q => q.Second - q.First > 1.3 && !plan.Parts.Any(p => p.Box.Y0 < q.Second - 1e-6 && p.Box.Y1 > q.First + 1e-6))
                                                                  .Select(q => (q.First + 0.3, q.Second - 0.3, 0.3))];
        const float Row = 13, Left = 62, Right = 14, Entry = 22;
        // the numbers at the foot stand on end, each after its groups' names
        float marks = stacks.Count == 0 ? 6 : 6 * stacks.Max(a => a.Item.Length);
        int cols = 4, lines = (plan.Wires.Count + cols - 1) / cols;
        float head = 8 + Row * above.Count, list = 14 + Entry * lines, foot = 12 + Row * below.Count + 50 + marks + list;
        float k = (float)Math.Min((w - Left - Right) / all.W, (h - head - foot) / (all.Y1 - Shown(all.Y0, cuts)));
        using var s = new DrawingSheet(c, k, Left + (w - Left - Right) / 2 - (float)all.Cx * k, head + (float)all.Y1 * k) { Cuts = cuts };
        Package(s, plan, WireReach);
        Parts(s, plan.Parts);
        foreach (var a in plan.Wires) Bonded(s, a, ColorOf(plan, a), Math.Clamp((float)a.DiameterMm * k, 0.5f, 3));
        float top = s.Y(all.Y1), low = s.Y(all.Y0), left = s.X(all.X0), right = s.X(all.X1);
        s.Datum(0, 0, new SKRect(left - 8, top - 4, right + 8, low + 4));
        s.Break(left - 6, right + 6);
        Named(s, body, WireReach, [.. rows.SelectMany(a => new[] { s.X(From(a)), s.X(To(a)) })]);

        // each group's letter beside it, on no part's edge, no wire and no other letter
        var taken = plan.Wires.SelectMany(a => a.Wires).SelectMany(v => Enumerable.Range(0, 31).Select(i => new SKPoint(s.X(v[0].X + (v[^1].X - v[0].X) * i / 30), s.Y(v[0].Y + (v[^1].Y - v[0].Y) * i / 30)))).ToList();
        bool Free(SKPoint q, float half) => taken.All(v => Math.Abs(v.X - q.X) > half + 2.5f || Math.Abs(v.Y - q.Y) > 9) && !cuts.Any(v => Math.Abs((s.Y(v.From) + s.Y(v.To)) / 2 - q.Y) < 13)
                                && !plan.Parts.Any(p => q.X > s.X(p.Box.X0) - half - 1 && q.X < s.X(p.Box.X1) + half + 1 && q.Y > s.Y(p.Box.Y1) - 7 && q.Y < s.Y(p.Box.Y0) + 7);
        var tags = new List<Action>();
        foreach (var a in stacks.Concat(rows))
        {
            var last = a.Wires.MaxBy(v => v[0].X + v[^1].X)!;
            var lowest = a.Wires.MinBy(v => v[0].Y + v[^1].Y)!;
            (SKPoint At, SKPoint To)? found = null;
            for (float far = 5 + (stacks.Contains(a) ? 6.4f : s.Half(a.Item)); found is null && far < 90; far += 4)
                foreach (float t in new[] { 0.5f, 0.35f, 0.65f, 0.2f, 0.8f, 0.1f, 0.9f })
                    foreach (var way in stacks.Contains(a) ? [new SKPoint(0, 1), new(0, -1)] : new[] { new SKPoint(1, 0), new(-1, 0) })
                    {
                        var v = way.Y > 0 ? lowest : way.Y < 0 ? a.Wires.MaxBy(u => u[0].Y + u[^1].Y)! : way.X < 0 ? a.Wires.MinBy(u => u[0].X + u[^1].X)! : last;
                        var to = new SKPoint(s.X(v[0].X) + (s.X(v[^1].X) - s.X(v[0].X)) * t, s.Y(v[0].Y) + (s.Y(v[^1].Y) - s.Y(v[0].Y)) * t);
                        var at = new SKPoint(to.X + way.X * far, to.Y + way.Y * far);
                        if (found is null && Free(at, s.Half(a.Item)) && at.X > left && at.X < right) found = (at, to);
                    }
            if (found is not { } f) continue;
            taken.AddRange([f.At, new(f.At.X - s.Half(a.Item), f.At.Y), new(f.At.X + s.Half(a.Item), f.At.Y), new(f.At.X, f.At.Y - 5), new(f.At.X, f.At.Y + 5)]);
            tags.Add(() => s.Balloon(a.Item, f.At.X, f.At.Y, f.To.X, f.To.Y, ColorOf(plan, a)));
        }

        // the rows of feet from the datum; a stack's by its first and last wire
        var heights = new Dictionary<double, (double X, List<string> Say)>();
        var acrosses = new Dictionary<double, (double Y, List<string> Say)>();
        static void Mark(Dictionary<double, (double, List<string>)> into, double at, double from, string item)
        {
            at = Math.Round(at, 3);
            if (!into.TryGetValue(at, out var had)) had = (from, []);
            if (!had.Item2.Contains(item)) had.Item2.Add(item);
            into[at] = (Math.Min(had.Item1, from), had.Item2);
        }
        foreach (var a in rows) foreach (int e in new[] { 0, a.Wires[0].Length - 1 }) Mark(heights, a.Wires[0][e].Y, a.Wires.Min(v => v[e].X), a.Item);
        foreach (var a in stacks)
            foreach (int e in new[] { 0, a.Wires[0].Length - 1 })
            {
                Mark(acrosses, a.Wires[0][e].X, a.Wires.Min(v => v[e].Y), a.Item);
                foreach (var v in new[] { a.Wires[0], a.Wires[^1] }) Mark(heights, v[e].Y, v[e].X, a.Item);
            }
        s.Ordinates(true, [.. heights.Select(q => (s.Y(q.Key), s.X(q.Value.X), $"{string.Join(" ", q.Value.Say.Order())}  {plan.Unit.Of(q.Key)}")), (s.Y(0), left - 2, $"datum  {plan.Unit.Of(0)}")], left - 18, 4, low, after: false);
        s.Ordinates(false, [.. acrosses.Select(q => (s.X(q.Key), s.Y(q.Value.Y), $"{string.Join(" ", q.Value.Say.Order())}  {plan.Unit.Of(q.Key)}")), (s.X(0), low + 2, $"datum  {plan.Unit.Of(0)}")],
                    low + 16 + Row * below.Count + 8, left, right, after: true);

        // over the lines of the numbers
        foreach (var tag in tags) tag();

        var ringsLast = new List<Action>();
        void Chain(AssemblyWires a, float at, double yFrom)
        {
            var xs = a.Wires.Select(v => v[0].X).Order().ToArray();
            float from = s.Y(yFrom);
            s.Linear(false, s.X(xs[0]), s.X(xs[^1]), at, (from, from), $"{a.Count - 1} × {Pitch(plan, a)} = {plan.Unit.With(xs[^1] - xs[0])}", xs.Skip(1).SkipLast(1).Select(v => s.X(v)));
            ringsLast.Add(() => s.Ring(a.Item, s.X(xs[0]) - 6 - s.Half(a.Item), at, ColorOf(plan, a)));
        }
        for (int i = 0; i < above.Count; i++) foreach (var a in above[i]) Chain(a, top - 9 - Row * i, Math.Max(a.Wires[0][0].Y, a.Wires[0][^1].Y));
        for (int i = 0; i < below.Count; i++) foreach (var a in below[i]) Chain(a, low + 10 + Row * i, Math.Min(a.Wires[0][0].Y, a.Wires[0][^1].Y));

        foreach (var mark in ringsLast) mark();

        // what each group is
        float wide = plan.Wires.Count == 0 ? 0 : plan.Wires.Max(a => s.Half(a.Item)), text = 2 * wide + 5;
        for (int i = 0; i < plan.Wires.Count; i++)
        {
            var a = plan.Wires[i];
            float lx = i / lines * (w / cols), ly = h - list + 6 + i % lines * Entry;
            s.Ring(a.Item, lx + wide, ly, ColorOf(plan, a));
            s.Say(Clip($"{a.Count} × {Mil(a.DiameterMm)} mil {a.Material}{(a.Count > 1 ? $", pitch {Pitch(plan, a)} {plan.Unit.Name}" : "")}", s.Bold, w / cols - text - 8), lx + text, ly - 1, SKTextAlign.Left, bold: true, color: Ink);
            string where = stacks.Contains(a) ? "" : $", X {plan.Unit.Of(From(a))} to {plan.Unit.With(To(a))}";
            s.Say(Clip($"{a.From.On} to {a.To.On}{where}", s.Text, w / cols - text - 8), lx + text, ly + 8, SKTextAlign.Left, color: Muted);
        }
        Note(c, $"{plan.Name}, wire bonding, from above. All dimensions in {plan.Unit.Word}, from the package's centre." + (cuts.Count == 0 ? "" : " Drawn shorter at the broken lines.") + " Leads cut short.", h);
        s.Key(w, h, Colors);
    }

    // said rather than redrawn: the wires are what the design holds
    private static string Off(AssemblyPlan plan)
        => plan.Wires.Where(a => a.From.OffItsPart || a.To.OffItsPart).Select(a => a.Item).ToArray() is { Length: > 0 } off ? $" Feet not at the top of their part: {string.Join(" ", off)}." : "";

    /// <summary>Each wire group from the side: its loop, what it stands on at each end, and how far its feet are from the pads' and the parts' edges. Groups
    /// alike in every number share one picture.</summary>
    private static void Sections(SKCanvas c, AssemblyPlan plan, float w, float h)
    {
        string Same(AssemblyFoot f) => $"{plan.Unit.Of(f.ToPadEdgeMm)}/{plan.Unit.Of(f.ToPartEdgeMm)}/{plan.Unit.Of(f.BehindMm)}/{plan.Unit.Of(f.HeightMm)}";
        var kinds = plan.Wires.GroupBy(a => $"{plan.Unit.Of(a.SpanMm)} {plan.Unit.Of(a.LoopMm)} {plan.Unit.Of(a.LengthMm)} {a.AsLowAsPossible} {Same(a.From)} {Same(a.To)}").Select(q => q.ToList()).ToList();
        int cols = kinds.Count <= 3 ? Math.Max(1, kinds.Count) : kinds.Count <= 8 ? 4 : 5, lines = (kinds.Count + cols - 1) / cols;
        float cw = w / cols, ch = (h - 12) / Math.Max(1, lines);
        Note(c, $"{plan.Name}, each group from the side, at its own scale. All dimensions in {plan.Unit.Word}, from the foot to the edge its wire leaves over.{Off(plan)}", h);
        for (int i = 0; i < kinds.Count; i++)
        {
            c.Save();
            c.Translate(i % cols * cw, i / cols * ch);
            Section(c, plan, kinds[i], cw - 10, ch - 8);
            c.Restore();
        }
    }

    private static void Section(SKCanvas c, AssemblyPlan plan, List<AssemblyWires> like, float w, float h)
    {
        var a = like[0];
        var (ux, uy) = a.Along;
        double At((double X, double Y, double Z) q) => (q.X - a.Wires[0][0].X) * ux + (q.Y - a.Wires[0][0].Y) * uy;
        double lead = a.SpanMm * 0.1 + 0.25, before = Math.Max(lead, Known(a.From.BehindMm) + 0.15), past = Math.Max(lead, Known(a.To.BehindMm) + 0.15);
        before = Math.Min(before, 0.35 * a.SpanMm + 0.4);
        past = Math.Min(past, 0.35 * a.SpanMm + 0.4);
        double high = a.Wires[0].Max(q => q.Z), wide = before + a.SpanMm + past;
        const float Top = 50, Low = 58, SideRoom = 34;
        float k = (float)Math.Min((w - SideRoom) / wide, (h - Top - Low) / (high * 1.06 + 0.12));
        using var s = new DrawingSheet(c, k, (w - SideRoom - (float)wide * k) / 2 + (float)before * k, h - Low);
        using (var frame = Stroke(Rule, 0.6f)) c.DrawRect(0, 0, w, h, frame);
        float rx = 11;
        rx -= 6.4f;
        foreach (var q in like) { s.Ring(q.Item, rx + s.Half(q.Item), 11, ColorOf(plan, q)); rx += 2 * s.Half(q.Item) + 2; }
        rx += 6;
        s.Say(string.Join(", ", like.Select(q => q.Count == 1 ? "1 wire" : $"{q.Count} wires").Distinct()), rx - 2, 14, SKTextAlign.Left, bold: true, color: Ink);
        for (int i = 0; i < Math.Min(2, like.Count); i++) s.Say(Clip($"{like[i].From.On} to {like[i].To.On}", s.Text, w - 8), 5, 28 + 9 * i, SKTextAlign.Left, color: Muted);

        double end = a.SpanMm + past, thin = 0.05;
        s.Shape(Rect(-before, -0.12, end, 0), Flange, Ink, 0.5f);
        void Under(AssemblyFoot f, double at, int out_)
        {
            // out_: the way the wire leaves
            double near = Known(f.ToPadEdgeMm), part = Known(f.ToPartEdgeMm), behind = Known(f.BehindMm);
            double back = Math.Max(at - out_ * 100, -before), lo, hi;
            if (f.Part is { } p)
            {
                double depth = Math.Abs(ux) * p.Box.W + Math.Abs(uy) * p.Box.H;
                (lo, hi) = out_ > 0 ? (at + part - depth, at + part) : (at - part, at - part + depth);
                s.Shape(Rect(Math.Max(lo, -before), p.RestsMm, Math.Min(hi, end), p.RestsMm + p.ThickMm), Die, Ink, 0.5f);
            }
            else if (double.IsFinite(f.ToPadEdgeMm))
            {
                (lo, hi) = out_ > 0 ? (-before, at + near) : (at - near, end);
                s.Shape(Rect(lo, f.HeightMm - 0.2, hi, f.HeightMm), Lead, Ink, 0.5f);
                return;
            }
            if (!double.IsFinite(f.ToPadEdgeMm)) return;
            (lo, hi) = out_ > 0 ? (at - behind, at + near) : (at - near, at + behind);
            s.Shape(Rect(Math.Max(lo, -before), f.HeightMm - thin / 2, Math.Min(hi, end), f.HeightMm), Pad, Muted, 0.35f);
        }
        Under(a.From, 0, 1);
        Under(a.To, a.SpanMm, -1);
        using (var path = new SKPath())
        using (var line = Stroke(ColorOf(plan, a), Math.Clamp((float)a.DiameterMm * k, 0.9f, 3)))
        {
            for (int i = 0; i < a.Wires[0].Length; i++)
            {
                var q = a.Wires[0][i];
                if (i == 0) path.MoveTo(s.X(At(q)), s.Y(q.Z)); else path.LineTo(s.X(At(q)), s.Y(q.Z));
            }
            c.DrawPath(path, line);
        }
        double floor = a.Wires[0].Min(q => q.Z), crest = a.Wires[0].MaxBy(q => q.Z).X;
        string span = $"span {plan.Unit.With(a.SpanMm)}";
        bool fits = s.Text.MeasureText(span) + 16 < s.X(a.SpanMm) - s.X(0);
        s.Linear(false, s.X(0), s.X(a.SpanMm), s.Y(-0.12) + 12, (s.Y(a.From.HeightMm), s.Y(a.To.HeightMm)), fits ? span : "");
        // under a line it does not fit in: beside it, it would run into the frame
        if (!fits) s.Say(span, s.X(a.SpanMm / 2), s.Y(-0.12) + 23, color: Dim);
        float right = s.X(end) + 10;
        string tall = AssemblyDrawing.Low(a, plan.Unit.With(high - floor));
        bool low = s.Y(floor) - s.Y(high) < 14 || s.Y(floor) - s.Y(high) < s.Text.MeasureText(tall) - 6;
        s.Linear(true, s.Y(high), s.Y(floor), right, (s.X(At(a.Wires[0].MaxBy(q => q.Z))), s.X(a.From.HeightMm <= a.To.HeightMm ? 0 : a.SpanMm)), low ? "" : tall);
        // a loop too low for its number between the lines has it above them, inside the frame
        if (low) s.Say(tall, w - 5, s.Y(high) - 14, SKTextAlign.Right, color: Dim);
        string Say(AssemblyFoot f) => (double.IsFinite(f.ToPadEdgeMm) ? $"{plan.Unit.With(f.ToPadEdgeMm)} to {(f.Part is null ? "lead" : "pad")} edge" : "") + (double.IsFinite(f.ToPartEdgeMm) ? $", {plan.Unit.With(f.ToPartEdgeMm)} to die edge" : "");
        if (Say(a.From) is { Length: > 0 }) s.Say(Clip("Start: " + Say(a.From), s.Text, w - 8), 5, h - 14, SKTextAlign.Left, color: Ink);
        if (Say(a.To) is { Length: > 0 }) s.Say(Clip("End: " + Say(a.To), s.Text, w - 8), 5, h - 4.5f, SKTextAlign.Left, color: Ink);
    }

    private static double Known(double v) => double.IsFinite(v) ? v : 0;
}
