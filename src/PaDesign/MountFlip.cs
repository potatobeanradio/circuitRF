// A die mounted face down on a board: where the board's lines and ground meet its bumps, the blank die its mount is solved with, and how warm it gets. The die's ground is the
// metal on its back, which is in the air now: it reaches the board by the die's own vias and the bumps on its ground pads, and so does the heat.
using System.Globalization;

namespace CircuitRF.PaDesign;

public static partial class PaMount
{
    /// <summary>A ground bump's via through the board: its pad and its drill, how far it stands from the bump, and the second one from the first, m.</summary>
    public const double Via = 0.45e-3, Drill = 0.2e-3, ViaFrom = 0.2e-3, ViaStep = 0.5e-3;

    /// <summary>The side of a land: the bump's, or the least copper of the board.</summary>
    private static double LandOf(MountSpec s) => Math.Ceiling(Math.Max(s.Bump.Land, s.CopperLeast) * 1e5 - 1e-6) / 1e5;
    private static Rect Square(double x, double y, double side) => new(x - side / 2, y - side / 2, x + side / 2, y + side / 2);

    /// <summary>The die's bumps that carry no signal, as the board has them: on ground, or on nothing.</summary>
    private static List<(double X, double Y, bool Ground, string Side)> Others(MountSpec s)
    {
        var f = s.Floor;
        double cx = (f.Die.X1 + f.Die.X2) / 2, cy = (f.Die.Y1 + f.Die.Y2) / 2;
        return [.. s.Die.Pads.SelectMany((p, k) => PaDie.PadParts(s.Die, k).Where(q => !q.Via && (q.Row != 0 || p.Net is DiePad.Ground or DiePad.Unused)).Select(q => (p, q.Name)))
            .Select(q => (f.Pads.First(w => w.Name == q.Name).Box, q.p)).Select(q => (q.Box.Cx - cx, cy - q.Box.Cy, q.p.Net != DiePad.Unused, q.p.Side switch { "top" => "bottom", "bottom" => "top", var side => side }))];
    }

    /// <summary>How many of the die's bumps are on ground.</summary>
    public static int Grounds(MountSpec s) => Others(s).Count(o => o.Ground);

    /// <summary>The line that comes to each net's bumps: from the middle of them out past the die's edge, as wide as 50 Ω or a supply asks for and the bumps beside it leave.</summary>
    private static List<MountLead> Landed(MountSpec s, IReadOnlyList<(string Net, string Side, List<(double X, double Y, double Size)> Pads)> groups)
    {
        double land = LandOf(s);
        var others = Others(s);
        return [.. groups.Select(g =>
        {
            bool up = Upright(g.Side);
            double Along((double X, double Y) p) => up ? p.Y : p.X;
            double Out((double X, double Y) p) => (up ? p.X : p.Y) * (g.Side is "right" or "top" ? 1 : -1);
            double start = g.Pads.Min(p => Out((p.X, p.Y))), low = g.Pads.Min(p => Along((p.X, p.Y))), high = g.Pads.Max(p => Along((p.X, p.Y))), mid = (low + high) / 2;
            // half its width: to a ground bump's land, or half the way to the line of another net
            double half = (g.Net is "RF" or "OUT" ? s.Line50 : 0.5e-3) / 2;
            foreach (var o in others.Where(o => Out((o.X, o.Y)) > start - land - s.CopperGap)) half = Math.Min(half, Math.Abs(Along((o.X, o.Y)) - mid) - land / 2 - s.CopperGap);
            foreach (var o in groups.Where(o => o.Net != g.Net && o.Side == g.Side)) half = Math.Min(half, (Math.Abs(o.Pads.Average(p => Along((p.X, p.Y))) - mid) - s.CopperGap) / 2);
            double w = Math.Floor(Math.Max(2 * half, high - low + land) * 1e5 + 1e-6) / 1e5, sign = g.Side is "right" or "top" ? 1 : -1;
            return up ? new MountLead(g.Net, g.Side, sign * start, mid, land, w, (sign * start, mid)) : new MountLead(g.Net, g.Side, mid, sign * start, w, land, (mid, sign * start));
        })];
    }

    /// <summary>The board's top copper under a die that stands on it face down, but for its lines, and its vias: a land for each bump, and the ground round each ground bump, clear of every line, with two vias where there is room.
    /// What does not fit is said.</summary>
    public static (IReadOnlyList<Rect> Copper, IReadOnlyList<(double X, double Y)> Vias, IReadOnlyList<string> Problems) Ground(MountSpec s)
    {
        double land = LandOf(s), gap = s.CopperGap - 1e-9;
        var joins = Joins(s);
        var others = Others(s);
        // the lead is the land: as wide as its line, half of it in past the bump
        List<Rect> lands = [.. joins.Select(j => new Rect(j.Lead.X - j.Lead.W / 2, j.Lead.Y - j.Lead.H / 2, j.Lead.X + j.Lead.W / 2, j.Lead.Y + j.Lead.H / 2))];
        List<Rect> lines = [.. joins.Select((j, i) =>
        {
            var (ux, uy) = Away(j.Lead.Side);
            double w = Width(s, j) / 2, l = Length(s, j), x = j.Lead.Out.X, y = j.Lead.Out.Y;
            return lands[i].Union(Rect.Of(x - Math.Abs(uy) * w, y - Math.Abs(ux) * w, x + ux * l + Math.Abs(uy) * w, y + uy * l + Math.Abs(ux) * w));
        })];
        lines.AddRange(others.Where(o => !o.Ground).Select(o => Square(o.X, o.Y, land)));
        List<Rect> copper = [.. lands, .. others.Where(o => !o.Ground).Select(o => Square(o.X, o.Y, land))];
        List<(double X, double Y)> vias = [];
        List<string> problems = [];
        string Um(double m) => (m * 1e6).ToString("0", CultureInfo.InvariantCulture);
        for (int i = 0; i < joins.Count; i++)
            for (int k = i + 1; k < lines.Count; k++)
                if (lines[i].Grow(gap).Meets(lines[k])) problems.Add($"The board's copper at {joins[i].Net} is nearer than {Um(s.CopperGap)} µm to {(k < joins.Count ? joins[k].Net : "an unused pad")}: move a pad.");
        if (others.Where(o => o.Ground && lines.Any(l => l.Grow(gap).Meets(Square(o.X, o.Y, land)))).ToList() is { Count: > 0 } near)
            problems.Add($"{near.Count} ground bump{(near.Count == 1 ? " is" : "s are")} too near a line for the board's {Um(s.CopperGap)} µm copper gap: a Probe pitch of {Um(Math.Ceiling((s.Line50 / 2 + s.CopperGap + land / 2) * 1e5 - 1e-6) / 1e5)} µm (Floor plan) leaves room for 50 Ω.");
        int bare = 0;
        foreach (var o in others.Where(o => o.Ground))
        {
            var (ux, uy) = Away(o.Side);
            bool Clear(Rect r) => !lines.Any(l => l.Grow(gap).Meets(r));
            bool Free((double X, double Y) v) => vias.All(q => q == v || Math.Sqrt(Math.Pow(q.X - v.X, 2) + Math.Pow(q.Y - v.Y, 2)) >= Via);
            var bump = Square(o.X, o.Y, land);
            // beside the bump, away from the line it is next to; else in under the die
            double side = joins.Count == 0 ? 1 : joins.Where(j => j.Lead.Side == o.Side).Select(j => Upright(o.Side) ? o.Y - j.Lead.Y : o.X - j.Lead.X).DefaultIfEmpty(1).MinBy(Math.Abs) >= 0 ? 1 : -1;
            (double X, double Y) Beside(double d, double inward) => (o.X + Math.Abs(uy) * d - ux * inward, o.Y + Math.Abs(ux) * d - uy * inward);
            var tried = new[] { Beside(side * ViaFrom, 0), Beside(-side * ViaFrom, 0) }.Concat(Enumerable.Range(0, 8).SelectMany(k => new[] { Beside(0, ViaFrom + k * 0.1e-3), Beside(side * ViaFrom, ViaFrom + k * 0.1e-3) }));
            copper.Add(bump);
            bool found = false;
            foreach (var at in tried)
            {
                var patch = bump.Union(Square(at.X, at.Y, Via));
                if (!Clear(patch) || !Free(at)) continue;
                found = true;
                copper[^1] = patch;
                if (!vias.Contains(at)) vias.Add(at);
                foreach (double step in new[] { ViaStep, -ViaStep })
                    if ((at.X + ux * step, at.Y + uy * step) is var next && Free(next) && Clear(Square(next.Item1, next.Item2, Via).Union(Square(at.X, at.Y, Via))))
                    {
                        copper[^1] = patch.Union(Square(next.Item1, next.Item2, Via)) is var whole && Clear(whole) ? whole : patch;
                        if (copper[^1] != patch) { vias.Add(next); break; }
                    }
                break;
            }
            if (!found) bare++;
        }
        // ground beside ground, nearer than two pieces of copper may be, is one piece
        int pieces = copper.Count, first = lands.Count + others.Count(o => !o.Ground);
        for (int i = first; i < pieces; i++)
            for (int k = i + 1; k < pieces; k++)
            {
                var (a, b) = (copper[i], copper[k]);
                if (!a.Grow(gap).Meets(b) || a.Meets(b)) continue;
                double x0 = Math.Max(a.X1, b.X1), x1 = Math.Min(a.X2, b.X2), y0 = Math.Max(a.Y1, b.Y1), y1 = Math.Min(a.Y2, b.Y2);
                var between = x1 - x0 >= s.CopperLeast || y1 - y0 >= s.CopperLeast ? Rect.Of(x0, y0, x1, y1) : a.Union(b);
                if (!lines.Any(l => l.Grow(gap).Meets(between))) copper.Add(between);
                else problems.Add("Two ground bumps are too near each other for the board's copper gap: move a pad.");
            }
        if (bare > 0) problems.Add($"{bare} ground bump{(bare == 1 ? " has" : "s have")} no room for a via on the board: move {(bare == 1 ? "its pad" : "their pads")}.");
        return (copper, vias, problems);
    }

    /// <summary>The die with nothing on it but its pads and the vias of its ground pads, which hold its back at the board's ground.</summary>
    private static PlacedCell BlankDown(MountSpec s, string name)
    {
        var f = s.Floor;
        var on = s.PadLayers ?? throw new ArgumentException("No layer for the die's pads.");
        string[] pins = [.. Groups(s).Select(g => g.Net).Distinct()];
        var parts = s.Die.Pads.SelectMany((_, k) => PaDie.PadParts(s.Die, k)).ToList();
        string cnl = $"define {name} ({string.Join(" ", pins)})\n{string.Concat(pins.Select(p => $"  R:R{p} {p} 0 R=1e9\n"))}{string.Concat(parts.Select(p => p.Line))}end {name}\n";
        // the pads of one net are joined, and have one port
        List<(string, Rect)> metal = [];
        List<FloorPin> ends = [];
        foreach (string net in pins)
        {
            var mine = s.Die.Pads.Select((p, k) => (p, k)).Where(q => q.p.Net == net).Select(q => (q.p.Side, f.Pads.First(w => w.Name == PaDie.PadParts(s.Die, q.k)[0].Name).Box)).ToList();
            var whole = mine.Select(q => q.Box).Aggregate((a, b) => a.Union(b));
            if (mine.Count > 1) metal.Add((net, whole));
            bool up = Upright(mine[0].Side);
            ends.Add(new(net, whole.Cx, whole.Cy, up ? whole.H : whole.W, Turn(mine[0].Side)));
        }
        return DieFloor.Drawn(new(name, "die", cnl, new Dictionary<string, string>()), on, parts.Select(p => (p.Name, f.Pads.First(w => w.Name == p.Name).At)), metal, ends, f.Die, "nothing");
    }

    /// <summary>How much warmer than the board's ground the die is where its heat is made, K, by what leaves through its ground bumps: the die as a sheet with the heat put in over
    /// <paramref name="hot"/>, and each bump with its vias as the way out. The die's own channel is not in it.</summary>
    /// <param name="sheet">Conductivity times thickness of the die, W/K.</param>
    public static double Warmer(MountSpec s, Rect hot, double watts, double sheet)
    {
        const double wall = 25e-6, copper = 390;
        var d = s.Floor.Die;
        int nx = (int)Math.Ceiling(d.W / 50e-6), ny = (int)Math.Ceiling(d.H / 50e-6), n = nx * ny;
        double hx = d.W / nx, hy = d.H / ny, hole = s.BoardH / (copper * Math.PI * (Drill - wall) * wall);
        int At(double x, double y) => Math.Clamp((int)((y - d.Y1) / hy), 0, ny - 1) * nx + Math.Clamp((int)((x - d.X1) / hx), 0, nx - 1);
        double[] sink = new double[n], q = new double[n];
        foreach (var o in Others(s).Where(o => o.Ground)) sink[At(d.Cx + o.X, d.Cy - o.Y)] += 1 / (s.Bump.Kelvin + hole / 2);
        if (sink.All(v => v == 0)) return double.PositiveInfinity;
        int[] over = [.. Enumerable.Range(0, n).Where(i => d.X1 + (i % nx + 0.5) * hx is var x && d.Y1 + (i / nx + 0.5) * hy is var y && x > hot.X1 && x < hot.X2 && y > hot.Y1 && y < hot.Y2)];
        if (over.Length == 0) over = [At(hot.Cx, hot.Cy)];
        foreach (int i in over) q[i] = watts / over.Length;
        double gx = sheet * hy / hx, gy = sheet * hx / hy;
        void Times(double[] t, double[] to)
        {
            for (int i = 0; i < n; i++)
            {
                double v = sink[i] * t[i];
                if (i % nx > 0) v += gx * (t[i] - t[i - 1]);
                if (i % nx < nx - 1) v += gx * (t[i] - t[i + 1]);
                if (i >= nx) v += gy * (t[i] - t[i - nx]);
                if (i < n - nx) v += gy * (t[i] - t[i + nx]);
                to[i] = v;
            }
        }
        // conjugate gradients: the matrix is symmetric and, with a bump, positive
        double[] at = new double[n], r = [.. q], p = [.. q], a = new double[n];
        double rr = r.Sum(v => v * v), stop = 1e-12 * rr;
        for (int k = 0; k < 4 * n && rr > stop; k++)
        {
            Times(p, a);
            double step = rr / p.Zip(a, (u, v) => u * v).Sum();
            for (int i = 0; i < n; i++) { at[i] += step * p[i]; r[i] -= step * a[i]; }
            double was = rr;
            rr = r.Sum(v => v * v);
            for (int i = 0; i < n; i++) p[i] = r[i] + rr / was * p[i];
        }
        return over.Average(i => at[i]);
    }
}
