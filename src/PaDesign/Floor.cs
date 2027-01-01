// The floor plan of a die (form factor MMIC): where each block's parts stand, where the blocks, the transistor and the bond pads are, and the metal
// between them. Everything is worked out on the outlines the part generators draw, so a block that is moved or turned is joined again.
using System.Globalization;
using System.Text.Json.Nodes;

namespace CircuitRF.PaDesign;

/// <summary>A rectangle, m.</summary>
public readonly record struct Rect(double X1, double Y1, double X2, double Y2)
{
    public double W => X2 - X1;
    public double H => Y2 - Y1;
    public double Cx => (X1 + X2) / 2;
    public double Cy => (Y1 + Y2) / 2;
    public static Rect Of(double x0, double y0, double x1, double y1) => new(Math.Min(x0, x1), Math.Min(y0, y1), Math.Max(x0, x1), Math.Max(y0, y1));
    public Rect Union(Rect o) => new(Math.Min(X1, o.X1), Math.Min(Y1, o.Y1), Math.Max(X2, o.X2), Math.Max(Y2, o.Y2));
    public Rect Grow(double by) => new(X1 - by, Y1 - by, X2 + by, Y2 + by);
    /// <summary>Whether the insides meet, by more than a nanometre.</summary>
    public bool Meets(Rect o) => X1 < o.X2 - 1e-9 && o.X1 < X2 - 1e-9 && Y1 < o.Y2 - 1e-9 && o.Y1 < Y2 - 1e-9;
}

/// <summary>Where something stands: its origin, m, and its turn in quarter turns' degrees, counter-clockwise.</summary>
public readonly record struct Pose(double X, double Y, double Turn)
{
    public (double X, double Y) At(double x, double y) => (((int)Math.Round(Turn / 90) % 4 + 4) % 4) switch { 1 => (X - y, Y + x), 2 => (X - x, Y - y), 3 => (X + y, Y - x), _ => (X + x, Y + y) };
    public Rect Of(Rect r) { var (a, b) = At(r.X1, r.Y1); var (c, d) = At(r.X2, r.Y2); return Rect.Of(a, b, c, d); }
    public FloorPin Of(FloorPin p) { var (x, y) = At(p.X, p.Y); return p with { X = x, Y = y, Dir = Facing(p.Dir + Turn) }; }
    public Pose Of(Pose p) { var (x, y) = At(p.X, p.Y); return new(x, y, Facing(p.Turn + Turn)); }
    public static double Facing(double deg) => (Math.Round(deg / 90) * 90 % 360 + 360) % 360;
}

/// <summary>A place metal joins at: its middle, m, how wide it is, and which way out it faces, degrees.</summary>
public readonly record struct FloorPin(string Name, double X, double Y, double W, double Dir);

/// <summary>A part as its generator draws it, in its own coordinates.</summary>
public sealed record FloorPart(string Block, string Name, Rect Box, IReadOnlyList<FloorPin> Pins)
{
    public double W => Box.W;
    public double H => Box.H;
}

/// <summary>A block laid out in its own coordinates, its first net to the left and its second to the right.</summary>
public sealed record FloorBlock(string Block, IReadOnlyList<(string Part, Pose At)> Place, IReadOnlyList<(string Net, Rect Box)> Joins, Rect Box, FloorPin A, FloorPin B);

/// <summary>A bond pad: the net it is on, the side of the die, where along that side from the middle, m (null: where its block is), its size, m, and
/// whether a ground pad stands on each side of it for a probe.</summary>
public sealed record DiePad(string Net, string Side, double? Along, double Size, bool Probe)
{
    public const string Ground = "GND", Unused = "NC";
    /// <summary>How much further in from the edge it stands than a pad of its size does, m: a ground pad beside a transistor.</summary>
    public double In { get; init; }
    /// <summary>A solve is known by this text: it says nothing more of a pad at the edge than it did before one could be elsewhere.</summary>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"DiePad {{ Net = {Net}, Side = {Side}, Along = {Along}, Size = {Size}, Probe = {Probe} }}{(In > 0 ? $" {In:R}" : "")}");
}

/// <summary>How a die is arranged: the arrangement, how far each block was moved from its place in it and what it was turned by, and the size typed.</summary>
public sealed record FloorSpec(string Arrangement, IReadOnlyDictionary<string, (double X, double Y)> Moved, IReadOnlyDictionary<string, double> Turned, double W, double H)
{
    public const string Straight = "Straight", Folded = "Folded", Mirrored = "Mirrored";
    public static readonly string[] Arrangements = [Straight, Folded, Mirrored];
    /// <summary>The arrangements a die has: a Doherty is as high as its two paths and has nothing to fold.</summary>
    public static string[] Of(DieSpec s) => s.Two ? [Straight, Mirrored] : Arrangements;

    /// <summary>The pads of a die with these nets, as an arrangement has them: RF in and out for a probe, the supplies on the other two sides. A Doherty's two gates have their
    /// supplies on the sides their transistors are at.</summary>
    /// <param name="lines">Whether the output is matched with lines: a Doherty's drain feed then leaves on the peaking path's side, straight from where the drains meet.</param>
    public static IReadOnlyList<DiePad> Ready(string arrangement, IReadOnlyList<string> nets, bool two = false, bool lines = false)
    {
        bool down = arrangement == Mirrored;
        string Side(string n) => n switch
        {
            "RF" or "SM" or "SP" or "WP" => "left",
            "OUT" => arrangement == Folded && !two ? "top" : "right",
            "VDD" => arrangement == Folded && !two ? "right" : down != (two && lines) ? "bottom" : "top",
            "VG" => two != down ? "top" : "bottom",
            "VGP" => down ? "top" : "bottom",
            "G" => nets.Contains("RF") ? Side("VG") : "left",
            "GP" => nets.Contains("RF") ? Side("VGP") : "left",
            _ => nets.Contains("OUT") ? Side("VDD") : "right",
        };
        return [.. nets.Select(n => new DiePad(n, Side(n), null, 100e-6, n is "RF" or "OUT"))];
    }
}

/// <summary>A straight piece of the metal between two blocks as a line of the circuit, from its end at <paramref name="A"/>.</summary>
public sealed record DieWay(string Name, string Net, string A, string B, double W, double L, Pose At);

/// <summary>The lines between the blocks where a match is made of lines, and the node each end of a block or transistor is on, by <c>X_comb.1</c>, where that is not the net's own.</summary>
public sealed record DieWays(IReadOnlyList<DieWay> Lines, IReadOnlyDictionary<string, string> Nodes)
{
    public string Node(string end, string net) => Nodes.GetValueOrDefault(end, net);

    /// <summary>The length of line between two ends of a net, m.</summary>
    public double Between(string net, string from, string to)
    {
        double Walk(string at, string came) => at == Node(to, net) ? 0 : Lines.Where(l => l.Net == net && (l.A == at || l.B == at)).Select(l => (l.L, To: l.A == at ? l.B : l.A)).Where(l => l.To != came)
            .Select(l => l.L + Walk(l.To, at)).DefaultIfEmpty(double.PositiveInfinity).Min();
        double l = Walk(Node(from, net), "");
        return double.IsFinite(l) ? l : 0;
    }
}

/// <summary>A die laid out: its edge, each block and the transistor in it, its pads with their ground pads and vias, and the metal between them.</summary>
/// <param name="Blocks">Each block's pose, the rectangle it takes, and that rectangle's middle where the arrangement alone puts it.</param>
/// <param name="Pads">The parts at the die's edge, by name.</param>
/// <param name="Laid">Each block's own layout.</param>
/// <param name="NeedW">The least width it can have with everything where it is.</param>
public sealed record DieFloor(Rect Die, IReadOnlyDictionary<string, (Pose At, Rect Box, (double X, double Y) Auto)> Blocks, IReadOnlyList<(string Name, Pose At, Rect Box, string Net)> Pads,
    IReadOnlyList<(string Net, Rect Box)> Routes, IReadOnlyList<FloorPin> Pins, IReadOnlyList<string> Problems, double NeedW, double NeedH, IReadOnlyDictionary<string, FloorBlock> Laid, DieWays Ways)
{
    /// <summary>All the metal between the blocks, the lines of the circuit among it.</summary>
    public IEnumerable<(string Net, Rect Box)> Metal => Routes.Concat(Ways.Lines.Select(w => (w.Net, w.At.Of(new Rect(0, -w.W / 2, w.L, w.W / 2)))));

    /// <summary>Room between metals of two nets, and between two blocks beyond that of the metal in between.</summary>
    public const double Clear = 20e-6;
    /// <summary>How far metal goes into what it joins, so that no hair is left between them.</summary>
    private const double Into = 1e-6;
    private const string Pad = "pad";
    /// <summary>A probe's pitch.</summary>
    public const double Pitch = 150e-6;   // from a probed pad to the ground pad beside it, where none is given

    // ── a block ─────────────────────────────────────────────────────────────────

    /// <summary>A block's parts in a row from its first net to its second, what hangs on a net between them above it.</summary>
    public static FloorBlock Lay(DieSpec s, string block, IReadOnlyDictionary<(string Block, string Name), FloorPart> drawn, bool under = false)
    {
        var (_, a, z, _) = s.Of(block);
        var parts = PaDie.Parts(s, block).Select(q => (Part: drawn[(block, q.Name)], From: q.Nets.Split(' ')[0], To: q.Nets.Split(' ')[1])).ToList();
        List<(FloorPart Part, string From, string To)>? Way(string from, string to, IReadOnlyList<(FloorPart Part, string From, string To)> of)
        {
            foreach (var q in of.Where(q => q.From == from))
                if (q.To == to) return [q];
                else if (Way(q.To, to, of) is { } rest) return [q, .. rest];
            return null;
        }
        var row = Way(a, z, parts) ?? throw new ArgumentException($"The {block} has no way from {a} to {z}.");
        var others = parts.Where(q => row.All(r => r.Part != q.Part)).ToList();
        string[] ends = [.. others.Select(q => q.To).Except(others.Select(q => q.From))];
        // one way up from each net of the row that has one: two of them may end on the same ground
        var hung = row.Select(r => r.From).Append(z).Distinct().Select(n => (Net: n, Row: ends.Select(e => Way(n, e, others)).FirstOrDefault(w => w is not null))).Where(w => w.Row is not null).ToDictionary(w => w.Net, w => w.Row!);

        // what stands beside the drain's line is a line and its capacitor straight on to ground, with no bend between them
        if (block == PaDie.MainShunt && hung.Remove(z, out var on1)) row = [.. row, .. on1];
        // lines of one net meet: room between them would be metal the circuit does not have
        var lines = PaDie.Parts(s, block).Where(p => p.Type == "MLIN").Select(p => p.Name).ToHashSet();
        bool Line(FloorPart p) => lines.Contains(p.Name);

        List<(string, Pose)> place = [];
        List<(string Net, Rect Box)> joins = [];
        Rect box = default;
        bool any = false;
        void Take(Rect r) => (box, any) = (any ? box.Union(r) : r, true);
        // a part from (x, y) on, facing right: where it leaves
        (Rect Box, FloorPin In, FloorPin Out) Put(FloorPart p, double x, double y, List<(string, Pose)> into)
        {
            if (p.Pins.Count == 1)
            {
                // a via: its pad's edge just inside what comes before it
                var via = new Pose(x - p.Box.X1 - 5e-6, y - p.Box.Cy, 0);
                into.Add((p.Name, via));
                return (via.Of(p.Box), new("", x, y, p.H, 180), new("", x, y, p.H, 0));
            }
            double turn = Pose.Facing(180 - p.Pins[0].Dir);
            var (px, py) = new Pose(0, 0, turn).At(p.Pins[0].X, p.Pins[0].Y);
            var at = new Pose(x - px, y - py, turn);
            var (first, last) = (at.Of(p.Pins[0]), at.Of(p.Pins[1]));
            if (last.Dir != 0) throw new ArgumentException($"{block}, {p.Name}: its two ends are on one side. Use turns of a half more, such as 2.5.");
            into.Add((p.Name, at));
            return (at.Of(p.Box), first, last);
        }
        // parts one after the other, room between them for a trace up where something hangs
        void Run(List<(FloorPart Part, string From, string To)> of, bool main, List<(string, Pose)> into, List<(string, Rect)> metal, Action<Rect> take)
        {
            double x = 0, y = 0;
            Rect? before = null;
            FloorPin? left = null;
            for (int i = 0; i <= of.Count; i++)
            {
                string net = i < of.Count ? of[i].From : of[^1].To;
                var up = main ? hung.GetValueOrDefault(net) : null;
                bool via = i < of.Count && of[i].Part.Pins.Count == 1;
                double next = i < of.Count && !via ? of[i].Part.Pins[0].W : left?.W ?? 0, wide = Math.Min(left?.W ?? next, next);
                double trace = up is null ? 0 : Math.Min(up[0].Part.Pins[0].W, Math.Max(left?.W ?? 0, next));
                double before0 = i > 0 && Line(of[i - 1].Part) ? 0 : Clear, after0 = i < of.Count && Line(of[i].Part) ? 0 : Clear;
                double gap = up is not null ? trace + before0 + after0 : i == 0 || i == of.Count || via ? 0 : Clear;
                if (gap > 0) { var r = new Rect(x - Into, y - wide / 2, x + gap + Into, y + wide / 2); metal.Add((net, r)); take(r); }
                double middle = x + before0 + trace / 2;
                x += gap;
                Rect? after = null;
                if (i < of.Count)
                {
                    var (b, _, o) = Put(of[i].Part, x, y, into);
                    take(b);
                    after = b;
                    if (up is not null) Hang(up, middle, y, trace, before, after, i > 0 && Line(of[i - 1].Part));
                    (x, y, before, left) = (o.X, o.Y, b, o);
                }
                else if (up is not null) Hang(up, middle, y, trace, before, null, Line(of[^1].Part));
            }
        }
        void Hang(List<(FloorPart Part, string From, string To)> up, double x, double y, double trace, Rect? l, Rect? r, bool met)
        {
            double Top(Rect? b) => b is not { } o ? y : under ? 2 * y - o.Y1 : o.Y2;
            // a line no wider than its trace passes its neighbours and starts at the row's own line
            double from = Line(up[0].Part) && up[0].Part.Pins[0].W <= trace + 1e-9 ? Math.Max(met ? Top(l) : y, y + trace / 2) : Math.Max(Math.Max(Top(l), Top(r)), y + trace / 2) + Clear;
            var stand = new Pose(x, from, 90);
            List<(string, Pose)> on = [];
            List<(string Net, Rect Box)> metal = [];
            Run(up, false, on, metal, _ => { });
            foreach (var (name, at) in on) { var p = Below(stand.Of(at), drawn[(block, name)]); place.Add((name, p)); Take(p.Of(drawn[(block, name)].Box)); }
            foreach (var (net, m) in metal.Append((up[0].From, new Rect(y - from, -trace / 2, Into, trace / 2)))) { var r0 = stand.Of(m); if (under) r0 = new(r0.X1, 2 * y - r0.Y2, r0.X2, 2 * y - r0.Y1); joins.Add((net, r0)); Take(r0); }
            // the same under the row: turned the other way about its own axis
            Pose Below(Pose at, FloorPart p)
            {
                if (!under) return at;
                double axis = p.Pins.Count == 1 ? p.Box.Cy : p.Pins[0].Y, turn = Pose.Facing(-at.Turn);
                var (dx, dy) = new Pose(0, 0, turn).At(0, -2 * axis);
                return new(at.X + dx, 2 * y - at.Y + dy, turn);
            }
        }
        Run(row, true, place, joins, Take);

        // its two ends brought to its edge
        var firstAt = new Dictionary<string, Pose>(place.Select(q => KeyValuePair.Create(q.Item1, q.Item2)));
        FloorPin pa = firstAt[row[0].Part.Name].Of(row[0].Part.Pins[0]), pb = row.First(r => r.To == z).Part is var last ? firstAt[last.Name].Of(last.Pins[1]) : default!;
        if (pa.X > box.X1 + 1e-9) joins.Add((a, new(box.X1, pa.Y - pa.W / 2, pa.X + Into, pa.Y + pa.W / 2)));
        if (pb.X < box.X2 - 1e-9 && row[^1].To == z) joins.Add((z, new(pb.X - Into, pb.Y - pb.W / 2, box.X2, pb.Y + pb.W / 2)));
        return new(block, place, joins, box, new(a, box.X1, pa.Y, pa.W, 180), new(z, row[^1].To == z ? box.X2 : pb.X, pb.Y, pb.W, 0));
    }

    // ── the die ─────────────────────────────────────────────────────────────────

    /// <summary>The die, as <paramref name="f"/> arranges it.</summary>
    /// <param name="drawn">Every part of the blocks and the transistors, as drawn.</param>
    /// <param name="via">The ground via, as drawn.</param>
    public static DieFloor Of(DieSpec s, FloorSpec f, IReadOnlyDictionary<(string Block, string Name), FloorPart> drawn, FloorPart via)
    {
        // lines: what hangs on a path points away from the other one, and what hangs on a drain's feed away from the transistor
        bool Under(string block) => s.Two && block switch
        {
            PaDie.InputMatch => s.Input != DieMatch.Lumped && f.Arrangement == FloorSpec.Mirrored, PaDie.InputMatch2 => s.Input != DieMatch.Lumped && f.Arrangement != FloorSpec.Mirrored,
            PaDie.MainShunt => f.Arrangement != FloorSpec.Mirrored,
            PaDie.DrainFeed or PaDie.OutputMatch => Fed() && f.Arrangement == FloorSpec.Mirrored,
            _ => false,
        };
        // the drain feed on the peaking path's own side, where its pad is
        bool Fed() => s.Two && s.Output != DieMatch.Lumped && s.Pads.Any(p => p.Net == "VDD" && p.Side == (f.Arrangement == FloorSpec.Mirrored ? "top" : "bottom"));
        var laid = s.Blocks.Where(b => s.On(b.Block)).ToDictionary(b => b.Block, b => Lay(s, b.Block, drawn, Under(b.Block)));
        var fet = drawn[(PaDie.Transistor, "Q1")];
        FloorPin gate = fet.Pins[0], drain = fet.Pins[1];
        List<string> problems = [];
        double wd = Math.Max(Math.Max(s.FeedW, s.SeriesW), s.Two ? s.CombinerW : 0), wg = Math.Max(2 * s.Process.Least, 10e-6), laneD = wd + 2 * Clear, laneG = wg + 2 * Clear;
        double Width(string net) => net switch { "D" => s.Two ? s.CombinerW : wd, "DP" => wd, "VDD" => s.FeedW, "OUT" => s.SeriesW, "RF" or "SM" or "SP" or "WP" => s.Input == DieMatch.Distributed ? Math.Round(PaDie.WidthOf(s.Process, 50) * 1e6) * 1e-6 : 2 * wg, _ => wg };

        // each where the arrangement has it, in the order that later ones make way for earlier ones
        var at = new Dictionary<string, (Pose At, Rect Box, (double X, double Y) Auto)> { [PaDie.Transistor] = (new(0, 0, 0), fet.Box, (fet.Box.Cx, fet.Box.Cy)) };
        double Turn(string block, double own) => Pose.Facing(f.Turned.TryGetValue(block, out double t) ? own + t : own);
        void Stand(string block, double turn, Func<Rect, FloorPin, (double X, double Y)> to)
        {
            if (!laid.TryGetValue(block, out var b)) return;
            var pose = new Pose(0, 0, Turn(block, turn));
            var (x, y) = to(pose.Of(b.Box), pose.Of(block is PaDie.InputMatch or PaDie.InputMatch2 or PaDie.Delay or PaDie.MainArm or PaDie.PeakingArm ? b.B : b.A));
            var (mx, my) = f.Moved.GetValueOrDefault(block);
            var box = pose.Of(b.Box);
            at[block] = (new(Fine(x + mx), Fine(y + my), pose.Turn), new Pose(Fine(x + mx), Fine(y + my), 0).Of(box), (box.Cx + x, box.Cy + y));
        }
        // above or below a level and everything it would lie over there
        double Past(Rect box, double x, bool up, double lane, double? level = null)
        {
            double y = up ? (level ?? drain.Y) + lane : (level ?? gate.Y) - lane;
            foreach (var o in at.Values.Select(v => v.Box).Where(o => o.X1 < box.X2 + x + Clear && box.X1 + x - Clear < o.X2)) y = up ? Math.Max(y, o.Y2 + lane) : Math.Min(y, o.Y1 - lane);
            return y - (up ? box.Y1 : box.Y2);
        }
        bool folded = f.Arrangement == FloorSpec.Folded, mirrored = f.Arrangement == FloorSpec.Mirrored;
        if (s.Two) Pair();
        else
        {
            Stand(PaDie.InputMatch, 0, (_, p) => (fet.Box.X1 - laneG - p.X, gate.Y - p.Y));
            if (folded)
            {
                Stand(PaDie.OutputMatch, 90, (b, _) => (fet.Box.X2 + laneD - b.X1, drain.Y + laneD - b.Y1));
                Stand(PaDie.DrainFeed, 0, (b, p) => (fet.Box.X2 + laneD - b.X1, drain.Y - Clear - wd / 2 - (at.ContainsKey(PaDie.OutputMatch) ? Math.Max(b.Y2, p.Y) : p.Y)));
            }
            else
            {
                Stand(PaDie.OutputMatch, 0, (_, p) => (fet.Box.X2 + laneD - p.X, drain.Y - p.Y));
                Stand(PaDie.DrainFeed, mirrored ? 270 : 90, (b, p) => { double x = fet.Box.X2 + laneD / 2 - p.X; return (x, Past(b, x, !mirrored, laneD)); });
            }
            Stand(PaDie.GateFeed, mirrored ? 90 : 270, (b, p) => { double x = fet.Box.X1 - laneG / 2 - p.X; return (x, Past(b, x, mirrored, laneG)); });
        }

        // a Doherty: each path in a row from the left, the peaking one below the main (mirrored: above), the combiner down the right between the two drains, the output match
        // beside it at the peaking drain, and the drain feed from there back past the main path
        void Pair()
        {
            bool up = !mirrored;
            double laneS = Width("SP") + 2 * Clear;
            // a delay that is a line lies in the peaking path's row: upright it would keep the two drains further apart than the combiner is long
            bool lying = s.Input == DieMatch.Distributed;
            var fet2 = drawn[(PaDie.Transistor2, "Q2")];
            Rect Box(string block, double turn) => laid.TryGetValue(block, out var b) ? new Pose(0, 0, Turn(block, turn)).Of(b.Box) : default;
            // how far a block whose end is on its path's line reaches towards the other path
            double Reach(string block, bool above) => laid.TryGetValue(block, out var b) ? new Pose(0, 0, Turn(block, 0)) is var q && q.Of(b.Box) is var box && q.Of(b.B) is var p ? above ? box.Y2 - p.Y : p.Y - box.Y1 : 0 : 0;
            double Between(string main, string peaking) => Reach(main, !up) + Reach(peaking, up);
            // the splitter's arms one above the other at the main's row, the resistor between their ends, and the delay from there down to the peaking path
            double turned = up ? 270 : 90, arms = Between(PaDie.MainArm, PaDie.PeakingArm) + Box(PaDie.Isolation, turned).H + 2 * laneS;
            bool lines = s.Blocks.Any(b => b.Block == PaDie.MainShunt);
            double down = new[]
            {
                (up ? drain.Y - fet.Box.Y1 + fet2.Box.Y2 - fet2.Pins[1].Y : fet.Box.Y2 - drain.Y + fet2.Pins[1].Y - fet2.Box.Y1) + 2 * Clear + laneD,
                laid.ContainsKey(PaDie.Combiner) ? Box(PaDie.Combiner, 270).H + (lines ? laneD : 2 * laneD) : 0,
                Between(PaDie.InputMatch, PaDie.InputMatch2) + 2 * Clear + laneG,
                lying && laid.ContainsKey(PaDie.PeakingArm) ? arms + laneS : 0,
                laid.ContainsKey(PaDie.Delay) && !lying ? arms + Box(PaDie.Delay, turned).H + 2 * laneS : 0,
            }.Max();
            var (qx, qy) = f.Moved.GetValueOrDefault(PaDie.Transistor2);
            double y2 = Fine(up ? drain.Y - down - fet2.Pins[1].Y : drain.Y + down - fet2.Pins[1].Y);
            var q2 = new Pose(Fine(qx), Fine(y2 + qy), 0);
            at[PaDie.Transistor2] = (q2, q2.Of(fet2.Box), (fet2.Box.Cx, fet2.Box.Cy + y2));
            FloorPin gate2 = q2.Of(fet2.Pins[0]), drain2 = q2.Of(fet2.Pins[1]);
            Rect first = at[PaDie.Transistor].Box, second = at[PaDie.Transistor2].Box;

            Stand(PaDie.InputMatch, 0, (_, p) => (first.X1 - laneG - p.X, gate.Y - p.Y));
            Stand(PaDie.InputMatch2, 0, (_, p) => (second.X1 - laneG - p.X, gate2.Y - p.Y));
            Stand(PaDie.GateFeed, up ? 90 : 270, (b, p) => { double x = first.X1 - laneG / 2 - p.X; return (x, Past(b, x, up, laneG, gate.Y)); });
            Stand(PaDie.GateFeed2, up ? 270 : 90, (b, p) => { double x = second.X1 - laneG / 2 - p.X; return (x, Past(b, x, !up, laneG, gate2.Y)); });
            double Left(string block, double other) => at.TryGetValue(block, out var v) ? v.Box.X1 : other;
            double in1 = Left(PaDie.InputMatch, first.X1 - laneG), in2 = Left(PaDie.InputMatch2, second.X1 - laneG);
            double along = Math.Min(in1, in2) - laneS, next = gate.Y + (up ? -arms : arms);
            if (lying) Stand(PaDie.Delay, 0, (_, p) => (in2 - laneS - p.X, gate2.Y - p.Y));
            else Stand(PaDie.Delay, turned, (b, _) => (along - b.X2, up ? next - laneS - b.Y2 : next + laneS - b.Y1));
            double split = Math.Min(Left(PaDie.Delay, along + laneS) - laneS, along);
            Stand(PaDie.MainArm, 0, (_, p) => (split - p.X, gate.Y - p.Y));
            Stand(PaDie.PeakingArm, 0, (_, p) => (split - p.X, next - p.Y));
            double top = at.TryGetValue(PaDie.PeakingArm, out var arm) ? up ? arm.Box.Y2 : arm.Box.Y1 : next;
            Stand(PaDie.Isolation, turned, (b, p) => { double x = split + laneS / 2 - p.X; return (x, Past(b, x, up, laneS, top)); });

            double right = Math.Max(first.X2, second.X2);
            // lines start at the drain itself, one above the other: the combiner to the one side and the main shunt to the other
            double near = lines ? laneD / 2 : laneD;
            // and as far from the transistors as the widest thing in that column
            double meet = right + Math.Max(laneD / 2, lines ? Math.Max(laid[PaDie.MainShunt].Box.H, laid.TryGetValue(PaDie.Combiner, out var lc) ? lc.Box.H : 0) / 2 + Clear : 0);
            Stand(PaDie.Combiner, up ? 270 : 90, (b, p) => (lines ? meet - p.X : right + laneD - b.X1, (up ? drain.Y - near : drain.Y + near) - p.Y));
            Stand(PaDie.MainShunt, up ? 90 : 270, (_, p) => (meet - p.X, (up ? drain.Y + near : drain.Y - near) - p.Y));
            double beside = at.TryGetValue(PaDie.Combiner, out var c) ? c.Box.X2 : right;
            // the feed as near to where the drains meet as it can be: over the output match, straight up or clear of the combiner, or the output match after it
            void Output(double x) => Stand(PaDie.OutputMatch, 0, (_, p) => (x - p.X, drain2.Y - p.Y));
            void Feed(bool clear) => Stand(PaDie.DrainFeed, up ? 90 : 270, (b, p) => { double x = clear ? beside + Clear - b.X1 : beside + laneD / 2 - p.X; return (x, Past(b, x, up, laneD, drain2.Y)); });
            double Way() => at.TryGetValue(PaDie.DrainFeed, out var d) && d.At.Of(laid[PaDie.DrainFeed].A) is var p ? Math.Abs(p.Y - drain2.Y) + p.X - beside : 0;
            // or on the peaking path's own side, where its pad is: straight from there, the output match after it
            if (Fed())
            {
                if (at.ContainsKey(PaDie.Combiner)) meet = c.At.Of(laid[PaDie.Combiner].B).X;
                Output(lines ? meet + laneD / 2 : beside + laneD);
                double row = at.TryGetValue(PaDie.OutputMatch, out var o) ? up ? drain2.Y - o.Box.Y1 : o.Box.Y2 - drain2.Y : 0, off = Math.Max(near, row + 1.05 * Clear);
                Stand(PaDie.DrainFeed, up ? 270 : 90, (_, p) => (meet - p.X, (up ? drain2.Y - off : drain2.Y + off) - p.Y));
                return;
            }
            Action[] places =
            [
                () => { Output(beside + laneD); Feed(false); },
                () => { Output(beside + laneD); Feed(true); },
                () => { Feed(true); Output((at.TryGetValue(PaDie.DrainFeed, out var d) ? d.Box.X2 : beside) + laneD); },
            ];
            double Try(int k) { at.Remove(PaDie.OutputMatch); at.Remove(PaDie.DrainFeed); places[k](); return Way() + (k == 2 && at.TryGetValue(PaDie.DrainFeed, out var d) ? d.Box.X2 - beside : 0); }
            Try(Enumerable.Range(0, 3).MinBy(Try));
        }
        var names = at.Keys.ToList();
        for (int i = 0; i < names.Count; i++)
            for (int j = i + 1; j < names.Count; j++)
                if (at[names[i]].Box.Grow(Clear).Meets(at[names[j]].Box)) problems.Add($"The {names[i]} and the {names[j]} overlap.");

        // the die round them: a pad's depth, its trace's and the edge's distance on each side that has a pad
        var all = at.Values.Select(v => v.Box).Aggregate((a, b) => a.Union(b));
        double Side(string side) => s.Process.Edge + (s.Pads.Where(p => p.Side == side).Select(p => p.Size + (p.Probe ? via.W : 0) + 3 * Clear + Width(p.Net)).DefaultIfEmpty(Clear).Max());
        var need = new Rect(all.X1 - Side("left"), all.Y1 - Side("bottom"), all.X2 + Side("right"), all.Y2 + Side("top"));
        double moreX = Math.Max(0, f.W - need.W) / 2, moreY = Math.Max(0, f.H - need.H) / 2;
        var die = new Rect(Fine(need.X1 - moreX, 1e-6), Fine(need.Y1 - moreY, 1e-6), Fine(need.X2 + moreX, 1e-6), Fine(need.Y2 + moreY, 1e-6));

        // what each net joins, the pads last
        var ends = new Dictionary<string, List<FloorPin>>();
        var whose = new Dictionary<string, List<string>>();
        void End(string net, FloorPin p, string of) { if (!ends.TryGetValue(net, out var on)) { ends[net] = on = []; whose[net] = []; } on.Add(p); whose[net].Add(of); }
        foreach (var t in s.Transistors) { End(t.Gate, at[t.Block].At.Of(drawn[(t.Block, t.Name)].Pins[0]), t.Name + ".1"); End(t.Drain, at[t.Block].At.Of(drawn[(t.Block, t.Name)].Pins[1]), t.Name + ".2"); }
        foreach (var (block, b) in laid) { string part = PaDie.Part(s, block); End(b.A.Name, at[block].At.Of(b.A), part + ".1"); End(b.B.Name, at[block].At.Of(b.B), part + ".2"); }

        List<(string Name, Pose At, Rect Box, string Net)> pads = [];
        List<FloorPin> pins = [];
        for (int k = 0; k < s.Pads.Count; k++)
        {
            var p = s.Pads[k];
            bool wired = p.Net is not (DiePad.Ground or DiePad.Unused);
            if (wired && !ends.ContainsKey(p.Net)) { problems.Add($"No block on the die is on {p.Net}, so it has no pad."); continue; }
            var (put, inward) = PadAt(p, PaDie.PadParts(s, k), die, wired ? ends[p.Net][0] : default);
            pads.AddRange(put);
            if (!wired) continue;
            if (pins.All(q => q.Name != p.Net)) pins.Add(new(p.Net, put[0].At.X, put[0].At.Y, p.Size, Pose.Facing(inward.Dir + 180)));
            End(p.Net, inward, Pad);
        }
        foreach (string net in PaDie.Pins(s).Where(n => pins.All(q => q.Name != n))) problems.Add($"{net} has no pad.");
        // every one in its side's row, clear of the corner
        (List<(string, Pose At, Rect Box, string)> Put, FloorPin Inward) PadAt(DiePad p, IReadOnlyList<(string Name, string Net, int Row, bool Via, string Line)> parts, Rect on, FloorPin aligned)
        {
            bool upright = p.Side is "left" or "right";
            double half = p.Size / 2, off = s.Process.Edge + half + p.In, span = half + (p.Probe ? s.PadPitch : 0) + s.Process.Edge;
            double along = p.Along is { } typed ? (upright ? on.Cy : on.Cx) + typed : aligned.W == 0 ? (upright ? on.Cy : on.Cx) : upright ? aligned.Y : aligned.X;
            along = Fine(upright ? Held(along, on.Y1 + span, on.Y2 - span) : Held(along, on.X1 + span, on.X2 - span), 1e-6);
            // the pad in a frame whose x points into the die
            var frame = p.Side switch { "left" => new Pose(on.X1 + off, along, 0), "right" => new Pose(on.X2 - off, along, 180), "top" => new Pose(along, on.Y2 - off, 270), _ => new Pose(along, on.Y1 + off, 90) };
            List<(string, Pose, Rect, string)> put = [];
            foreach (var q in parts)
            {
                var stands = q.Via ? new Pose(half - 5e-6 - via.Box.X1, q.Row * s.PadPitch - via.Box.Cy, 0) : new Pose(0, q.Row * s.PadPitch, 0);
                put.Add((q.Name, frame.Of(stands), frame.Of(stands.Of(q.Via ? via.Box : new Rect(-half, -half, half, half))), q.Net));
            }
            var (x0, y0) = frame.At(half, 0);
            return (put, new(p.Net, x0, y0, p.Size, frame.Turn));
        }
        for (int i = 0; i < pads.Count; i++)
            for (int j = i + 1; j < pads.Count; j++)
                if (pads[i].Net != pads[j].Net && pads[i].Box.Grow(5e-6).Meets(pads[j].Box)) problems.Add($"Pads {pads[i].Name} and {pads[j].Name} are too close.");
        foreach (var p in pads.Where(p => p.Net[0] == 'p' && s.Pads.Any(q => q.In > 0)))
            if (at.FirstOrDefault(b => b.Value.Box.Grow(5e-6).Meets(p.Box)).Key is { } hit) problems.Add($"Pad {p.Name} is on the {hit}.");

        List<(string Net, Rect Box)> routes = [];
        List<DieWay> ways = [];
        var nodes = new Dictionary<string, string>();
        bool Router(string net, bool say)
        {
            // a line of 50 Ω stays one whatever it meets
            double w = net is "RF" or "SM" or "SP" or "WP" && s.Input == DieMatch.Distributed ? Width(net) : Math.Min(Width(net), ends[net].Min(e => Math.Max(e.W, wg)));
            var others = at.Values.Select(v => v.Box).Concat(pads.Select(p => p.Box)).Concat(routes.Where(r => r.Net != net).Select(r => r.Box)).ToList();
            var (metal, lost, middle) = Tracks.Join(ends[net], others, die.Grow(-s.Process.Edge), w, Clear, Into);
            // the end that has the net's own name: its pad, or its transistor
            int own = Math.Max(0, whose[net].FindIndex(e => e == Pad) is >= 0 and var pad0 ? pad0 : whose[net].FindIndex(e => e[0] == 'Q'));
            if (!lost && Supplied(net) is false && (net is "D" or "DP" or "OUT" ? s.Output : s.Input) != DieMatch.Lumped && whose[net].Count(e => e == Pad || e[0] == 'Q') < 2)
            {
                var (lines, on, joints) = Tracks.Lines(ends[net], middle, w, Into, own, net);
                for (int k = 0; k < on.Count; k++) if (on[k] != net) nodes[whose[net][k]] = on[k];
                ways.AddRange(lines);
                metal = joints;
            }
            routes.AddRange(metal.Select(m => (net, m)));
            if (lost && say) problems.Add(s.Pads.FirstOrDefault(p => p.Net == net) is { } pad
                ? $"No way to the pad {net} on the {pad.Side}.{Else(pad)}" : $"No way between the blocks on {net}: move one, or turn it.");
            return !lost;
        }
        static bool Supplied(string net) => net is "VDD" or "VG" or "VGP";
        // the sides a pad that is not reached could be on
        string Else(DiePad pad)
        {
            int k = s.Pads.ToList().IndexOf(pad);
            var on = ends[pad.Net].Take(ends[pad.Net].Count - s.Pads.Count(p => p.Net == pad.Net)).ToList();
            var own = PaDie.PadParts(s, k).Select(q => q.Name).ToList();
            var free = new[] { "left", "right", "top", "bottom" }.Where(side => side != pad.Side).Where(side =>
            {
                var (put, inward) = PadAt(pad with { Side = side, Along = null }, PaDie.PadParts(s, k), die, on[0]);
                var others = pads.Where(p => !own.Contains(p.Name)).Select(p => p.Box).ToList();
                if (put.Any(q => others.Concat(at.Values.Select(v => v.Box)).Any(o => o.Grow(5e-6).Meets(q.Box)))) return false;
                return !Tracks.Join([.. on, inward], [.. at.Values.Select(v => v.Box), .. others, .. put.Select(q => q.Box), .. routes.Where(r => r.Net != pad.Net).Select(r => r.Box)], die.Grow(-s.Process.Edge), wg, Clear, Into).Lost;
            }).ToList();
            return free.Count > 0 ? $" It can be on the {string.Join(" or the ", free)}." : "";
        }
        // the shortest ways first, so that the pad that is refused is the one far from its block
        double Far(string n) => ends[n].Max(e => e.X) - ends[n].Min(e => e.X) + ends[n].Max(e => e.Y) - ends[n].Min(e => e.Y);
        foreach (string net in ends.Keys.Where(n => ends[n].Count > 1).OrderBy(n => n is "D" or "DP" ? 0 : n is "G" or "GP" ? 1 : 2).ThenBy(Far)) Router(net, true);
        return new(die, at, pads, routes, pins, problems, need.W, need.H, laid, new(ways, nodes));
    }

    private static double Held(double v, double low, double high) => low > high ? (low + high) / 2 : Math.Clamp(v, low, high);
    public static double Fine(double m, double step = 1e-7) => Math.Round(m / step) * step;

    // ── files ───────────────────────────────────────────────────────────────────

    /// <summary>A cell with the artwork its parts are put on, and where each of them stands.</summary>
    internal static PlacedCell Drawn(PlacedCell c, FloorLayers on, IEnumerable<(string Part, Pose At)> place, IEnumerable<(string Tag, Rect Box)> metal, IEnumerable<FloorPin> pins, Rect? edge, string keep)
    {
        var derive = new JsonObject { ["frame"] = "layout", ["place"] = new JsonArray([.. place.Select(p => (JsonNode)Placed(p.Part, p.At))]), ["keep"] = keep };
        return c with { Files = new Dictionary<string, string>(c.Files) { [c.Name + ".clay"] = Artwork(on, metal, pins, edge) }, Derive = derive.ToJsonString() };
    }

    /// <summary>A part's place as <c>derive</c> takes it.</summary>
    internal static string Placed(string part, Pose at) => string.Create(CultureInfo.InvariantCulture, $"{part}={at.X * 1e3:0.######}mm,{at.Y * 1e3:0.######}mm,{Pose.Facing(at.Turn):0}");

    /// <summary>The artwork a cell's parts are put on: metal, the die's edge where there is one, and the cell's pins. Metal under one
    /// tag is changed by hand, and kept, as one thing.</summary>
    internal static string Artwork(FloorLayers on, IEnumerable<(string Tag, Rect Box)> metal, IEnumerable<FloorPin> pins, Rect? edge)
    {
        static long D(double m) => (long)Math.Round(m * 1e9);
        static JsonObject Layer((int L, int D) l) => new() { ["Layer"] = l.L, ["Datatype"] = l.D };
        JsonNode Shape(Rect r, (int, int) l, string? tag) => new JsonObject { ["$type"] = "Rect", ["Generated"] = tag is null ? null : "placed:" + tag, ["X1"] = D(r.X1), ["Y1"] = D(r.Y1), ["X2"] = D(r.X2), ["Y2"] = D(r.Y2), ["Layer"] = Layer(l) };
        return new JsonObject
        {
            ["FormatVersion"] = 1, ["DbuPerMicron"] = 1000, ["DisplayUnit"] = "Um", ["SnapDbu"] = 1000,
            ["Pins"] = new JsonArray([.. pins.Select(p => (JsonNode)new JsonObject { ["Name"] = p.Name, ["X"] = D(p.X), ["Y"] = D(p.Y), ["WidthDbu"] = D(p.W), ["OutwardDeg"] = p.Dir, ["Layer"] = Layer(on.Metal) })]),
            ["Shapes"] = new JsonArray([.. edge is { } e && on.Edge is { } l ? new[] { Shape(e, l, null) } : [], .. metal.Select(m => Shape(m.Box, on.Metal, m.Tag))]),
            ["Instances"] = new JsonArray(),
        }.ToJsonString();
    }
}

/// <summary>The drawing layers the floor plan's own metal and the die's edge are on.</summary>
public sealed record FloorLayers((int L, int D) Metal, (int L, int D)? Edge);

/// <summary>Metal between pins, round what is in the way: along the lines through the pins and past the edges of the obstacles, the shortest way with the fewest bends.</summary>
internal static class Tracks
{
    /// <summary>The metal a net's pins are joined by, as lines of the circuit: every straight piece between two pins, corners or branches, and
    /// the metal of the rest. Each pin's node comes with them, that of pin <paramref name="own"/> being the net's own name.</summary>
    public static (List<DieWay> Lines, List<string> Nodes, List<Rect> Joints) Lines(IReadOnlyList<FloorPin> ends, IReadOnlyList<(double X1, double Y1, double X2, double Y2)> middle, double w, double into, int own, string net)
    {
        // to 10 nm: the ways run a nanometre inside what they pass
        static (long, long) Key(double x, double y) => ((long)Math.Round(x * 1e8), (long)Math.Round(y * 1e8));
        static (double X, double Y) On(double x, double y) => (Math.Round(x * 1e8) / 1e8, Math.Round(y * 1e8) / 1e8);
        middle = [.. middle.Select(m => (On(m.X1, m.Y1), On(m.X2, m.Y2)) is var (p, q) ? (p.X, p.Y, q.X, q.Y) : default)];
        var at = new Dictionary<(long, long), (double X, double Y)>();
        foreach (var m in middle) { at[Key(m.X1, m.Y1)] = (m.X1, m.Y1); at[Key(m.X2, m.Y2)] = (m.X2, m.Y2); }
        HashSet<(long, long)> pins = [.. ends.Select(e => Key(e.X, e.Y))];
        // each piece cut where another one meets it
        var edges = new HashSet<((long, long) A, (long, long) B)>();
        foreach (var m in middle)
        {
            var on = at.Where(q => q.Value.X >= Math.Min(m.X1, m.X2) - 1e-9 && q.Value.X <= Math.Max(m.X1, m.X2) + 1e-9 && q.Value.Y >= Math.Min(m.Y1, m.Y2) - 1e-9 && q.Value.Y <= Math.Max(m.Y1, m.Y2) + 1e-9)
                .OrderBy(q => q.Value.X).ThenBy(q => q.Value.Y).Select(q => q.Key).ToList();
            for (int i = 1; i < on.Count; i++) edges.Add((on[i - 1], on[i]));
        }
        // and joined again where it only goes on straight
        bool Upright(((long X, long) A, (long X, long) B) e) => Math.Abs(e.A.X - e.B.X) < Math.Abs(e.A.Item2 - e.B.Item2);
        foreach (var n in at.Keys.Where(n => !pins.Contains(n)).ToList())
            if (edges.Where(e => e.A == n || e.B == n).ToList() is { Count: 2 } two && Upright(two[0]) == Upright(two[1]))
            {
                var far = two.Select(e => e.A == n ? e.B : e.A).OrderBy(k => at[k].X).ThenBy(k => at[k].Y).ToList();
                edges.ExceptWith(two);
                edges.Add((far[0], far[1]));
            }
        var root = at.Keys.ToDictionary(k => k, k => k);
        (long, long) Root((long, long) k) { while (root[k] != k) k = root[k]; return k; }
        List<Rect> joints = [];
        List<((long, long) A, (long, long) B, double X, double Y, double Turn, double L)> long1 = [];
        foreach (var (a, b) in edges)
        {
            var (p, q) = (at[a], at[b]);
            bool upright = Upright((a, b));
            double from = pins.Contains(a) ? 0 : w / 2, to = pins.Contains(b) ? 0 : w / 2, whole = upright ? q.Y - p.Y : q.X - p.X, l = DieFloor.Fine(whole - from - to);
            if (l < 10e-6)
            {
                root[Root(a)] = Root(b);
                double i = pins.Contains(a) ? into : w / 2, j = pins.Contains(b) ? into : w / 2;
                joints.Add(upright ? new(p.X - w / 2, p.Y - i, p.X + w / 2, q.Y + j) : new(p.X - i, p.Y - w / 2, q.X + j, p.Y + w / 2));
                continue;
            }
            double x = DieFloor.Fine(p.X + (upright ? 0 : from)), y = DieFloor.Fine(p.Y + (upright ? from : 0));
            long1.Add((a, b, x, y, upright ? 90 : 0, l));
            // the metal that joins each of its ends to what is there
            foreach (var (near, x0, y0, dir) in new[] { (from, x, y, 1), (to, x + (upright ? 0 : l), y + (upright ? l : 0), -1) })
                joints.Add(upright ? Rect.Of(x0 - w / 2, y0 - dir * (near > 0 ? w : into), x0 + w / 2, y0 + dir * into) : Rect.Of(x0 - dir * (near > 0 ? w : into), y0 - w / 2, x0 + dir * into, y0 + w / 2));
        }
        var names = new Dictionary<(long, long), string> { [Root(Key(ends[own].X, ends[own].Y))] = net };
        string Name((long, long) k) => names.TryGetValue(Root(k), out string? had) ? had : names[Root(k)] = $"{net}_{names.Count}";
        List<DieWay> lines = [.. long1.Select((e, k) => new DieWay($"W{net}{k + 1}", net, Name(e.A), Name(e.B), w, e.L, new(e.X, e.Y, e.Turn)))];
        return (lines, [.. ends.Select(e => Name(Key(e.X, e.Y)))], joints);
    }

    public static (List<Rect> Metal, bool Lost, List<(double X1, double Y1, double X2, double Y2)> Middle) Join(IReadOnlyList<FloorPin> ends, IReadOnlyList<Rect> others, Rect inside, double w, double clear, double into)
    {
        double keep = clear + w / 2;
        var blocked = others.Select(o => o.Grow(keep - 1e-9)).ToList();       // open: a line along an edge is clear of it
        var room = inside.Grow(-w / 2);
        List<Rect> metal = [];
        List<(double X1, double Y1, double X2, double Y2)> tree = [], middle = [];
        // each pin straight out until it is clear of what it is on
        (double X, double Y) Out(FloorPin p) => p.Dir switch { 0 => (p.X + keep, p.Y), 90 => (p.X, p.Y + keep), 180 => (p.X - keep, p.Y), _ => (p.X, p.Y - keep) };
        bool Free(double x1, double y1, double x2, double y2)
        {
            var r = Rect.Of(x1, y1, x2, y2);
            return r.X1 >= room.X1 - 1e-9 && r.Y1 >= room.Y1 - 1e-9 && r.X2 <= room.X2 + 1e-9 && r.Y2 <= room.Y2 + 1e-9
                && !blocked.Any(b => r.X1 < b.X2 && b.X1 < r.X2 && r.Y1 < b.Y2 && b.Y1 < r.Y2);
        }
        void Draw(double x1, double y1, double x2, double y2) => metal.Add(Rect.Of(x1, y1, x2, y2).Grow(w / 2));
        bool lost = false;
        for (int k = 0; k < ends.Count; k++)
        {
            var (x, y) = Out(ends[k]);
            var p = ends[k];
            // the stub ends flat on the pin and not half a width into it
            var stub = p.Dir is 0 or 180 ? Rect.Of(p.X - (p.Dir == 0 ? into : -into), y - w / 2, x + (p.Dir == 0 ? w / 2 : -w / 2), y + w / 2) : Rect.Of(x - w / 2, p.Y - (p.Dir == 90 ? into : -into), x + w / 2, y + (p.Dir == 90 ? w / 2 : -w / 2));
            if (k > 0)
            {
                if (Way(x, y) is not { } path) { lost = true; continue; }
                for (int i = 1; i < path.Count; i++)
                {
                    Draw(path[i - 1].X, path[i - 1].Y, path[i].X, path[i].Y);
                    tree.Add((path[i - 1].X, path[i - 1].Y, path[i].X, path[i].Y));
                    middle.Add(tree[^1]);
                }
            }
            metal.Add(stub);
            tree.Add((x, y, x, y));
            middle.Add((p.X, p.Y, x, y));
        }
        return (metal, lost, middle);

        List<(double X, double Y)>? Way(double x0, double y0)
        {
            double[] xs = Lines([x0, .. tree.SelectMany(t => new[] { t.X1, t.X2 }), .. blocked.SelectMany(b => new[] { b.X1, b.X2 }), room.X1, room.X2]);
            double[] ys = Lines([y0, .. tree.SelectMany(t => new[] { t.Y1, t.Y2 }), .. blocked.SelectMany(b => new[] { b.Y1, b.Y2 }), room.Y1, room.Y2]);
            int nx = xs.Length, ny = ys.Length, start = Index(xs, x0) * ny + Index(ys, y0);
            bool Reached(int n) { double x = xs[n / ny], y = ys[n % ny]; return tree.Any(t => x >= Math.Min(t.X1, t.X2) - 1e-9 && x <= Math.Max(t.X1, t.X2) + 1e-9 && y >= Math.Min(t.Y1, t.Y2) - 1e-9 && y <= Math.Max(t.Y1, t.Y2) + 1e-9); }
            var best = new Dictionary<(int, int), double> { [(start, -1)] = 0 };
            var from = new Dictionary<(int, int), (int, int)>();
            var open = new PriorityQueue<(int Node, int Dir), double>();
            open.Enqueue((start, -1), 0);
            while (open.TryDequeue(out var on, out double cost))
            {
                if (cost > best[on] + 1e-12) continue;
                if (Reached(on.Node))
                {
                    List<(double, double)> path = [];
                    for (var n = on; ; n = from[n]) { path.Add((xs[n.Item1 / ny], ys[n.Item1 % ny])); if (!from.ContainsKey(n)) break; }
                    return path;
                }
                int ix = on.Node / ny, iy = on.Node % ny;
                for (int d = 0; d < 4; d++)
                {
                    int jx = ix + (d == 0 ? 1 : d == 2 ? -1 : 0), jy = iy + (d == 1 ? 1 : d == 3 ? -1 : 0);
                    if (jx < 0 || jy < 0 || jx >= nx || jy >= ny || !Free(xs[ix], ys[iy], xs[jx], ys[jy])) continue;
                    var to = (jx * ny + jy, d);
                    double c = cost + Math.Abs(xs[jx] - xs[ix]) + Math.Abs(ys[jy] - ys[iy]) + (on.Dir >= 0 && on.Dir != d ? 2 * w + 20e-6 : 0);
                    if (best.TryGetValue(to, out double had) && had <= c) continue;
                    (best[to], from[to]) = (c, on);
                    open.Enqueue(to, c);
                }
            }
            return null;
        }
        static double[] Lines(IEnumerable<double> of)
        {
            List<double> kept = [];
            foreach (double v in of.Order()) if (kept.Count == 0 || v - kept[^1] > 1e-10) kept.Add(v);
            return [.. kept];
        }
        static int Index(double[] of, double v) => Enumerable.Range(0, of.Length).MinBy(i => Math.Abs(of[i] - v));
    }
}
