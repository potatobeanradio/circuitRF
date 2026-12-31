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
}

/// <summary>How a die is arranged: the arrangement, how far each block was moved from its place in it and what it was turned by, and the size typed.</summary>
public sealed record FloorSpec(string Arrangement, IReadOnlyDictionary<string, (double X, double Y)> Moved, IReadOnlyDictionary<string, double> Turned, double W, double H)
{
    public const string Straight = "Straight", Folded = "Folded", Mirrored = "Mirrored";
    public static readonly string[] Arrangements = [Straight, Folded, Mirrored];

    /// <summary>The pads of a die with these nets, as an arrangement has them: RF in and out for a probe, the supplies on the other two sides.</summary>
    public static IReadOnlyList<DiePad> Ready(string arrangement, IReadOnlyList<string> nets) => [.. nets.Select(n => new DiePad(n, (n is "D" && nets.Contains("OUT") ? "VDD" : n is "G" && nets.Contains("RF") ? "VG" : n, arrangement) switch     // a feed off the die: its pad is where the supply's would be
    {
        ("RF" or "G", _) => "left", ("OUT", Folded) => "top", ("OUT" or "D", _) => "right", ("VDD", Folded) => "right", ("VDD", Mirrored) => "bottom", ("VDD", _) => "top", ("VG", Mirrored) => "top", _ => "bottom",
    }, null, 100e-6, n is "RF" or "OUT"))];
}

/// <summary>A die laid out: its edge, each block and the transistor in it, its pads with their ground pads and vias, and the metal between them.</summary>
/// <param name="Blocks">Each block's pose, the rectangle it takes, and that rectangle's middle where the arrangement alone puts it.</param>
/// <param name="Pads">The parts at the die's edge, by name.</param>
/// <param name="Laid">Each block's own layout.</param>
/// <param name="NeedW">The least width it can have with everything where it is.</param>
public sealed record DieFloor(Rect Die, IReadOnlyDictionary<string, (Pose At, Rect Box, (double X, double Y) Auto)> Blocks, IReadOnlyList<(string Name, Pose At, Rect Box, string Net)> Pads,
    IReadOnlyList<(string Net, Rect Box)> Routes, IReadOnlyList<FloorPin> Pins, IReadOnlyList<string> Problems, double NeedW, double NeedH, IReadOnlyDictionary<string, FloorBlock> Laid)
{
    /// <summary>Room between metals of two nets, and between two blocks beyond that of the metal in between.</summary>
    public const double Clear = 20e-6;
    /// <summary>How far metal goes into what it joins, so that no hair is left between them.</summary>
    private const double Into = 1e-6;
    /// <summary>A probe's pitch.</summary>
    public const double Pitch = 150e-6;

    // ── a block ─────────────────────────────────────────────────────────────────

    /// <summary>A block's parts in a row from its first net to its second, what hangs on a net between them above it.</summary>
    public static FloorBlock Lay(DieSpec s, string block, IReadOnlyDictionary<(string Block, string Name), FloorPart> drawn)
    {
        var (_, a, z, _) = PaDie.Blocks.First(b => b.Block == block);
        var parts = PaDie.Parts(s, block).Select(q => (Part: drawn[(block, q.Name)], From: q.Nets.Split(' ')[0], To: q.Nets.Split(' ')[1])).ToList();
        List<(FloorPart Part, string From, string To)>? Way(string from, string to)
        {
            foreach (var q in parts.Where(q => q.From == from))
                if (q.To == to) return [q];
                else if (Way(q.To, to) is { } rest) return [q, .. rest];
            return null;
        }
        var row = Way(a, z) ?? throw new ArgumentException($"The {block} has no way from {a} to {z}.");
        string[] ends = [.. parts.Select(q => q.To).Except(parts.Select(q => q.From)).Where(n => n != z)];
        var hung = ends.Select(e => parts.Where(q => row.All(r => r.Part != q.Part)).Select(q => q.From).Where(n => row.Any(r => r.From == n || r.To == n)).Select(n => (Net: n, Row: Way(n, e))).First(w => w.Row is not null)).ToDictionary(w => w.Net, w => w.Row!);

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
                double gap = up is not null ? trace + 2 * Clear : i == 0 || i == of.Count || via ? 0 : Clear;
                if (gap > 0) { var r = new Rect(x - Into, y - wide / 2, x + gap + Into, y + wide / 2); metal.Add((net, r)); take(r); }
                double middle = x + gap / 2;
                x += gap;
                Rect? after = null;
                if (i < of.Count)
                {
                    var (b, _, o) = Put(of[i].Part, x, y, into);
                    take(b);
                    after = b;
                    if (up is not null) Hang(up, middle, y, trace, before, after);
                    (x, y, before, left) = (o.X, o.Y, b, o);
                }
                else if (up is not null) Hang(up, middle, y, trace, before, null);
            }
        }
        void Hang(List<(FloorPart Part, string From, string To)> up, double x, double y, double trace, Rect? l, Rect? r)
        {
            double from = Math.Max(Math.Max(l?.Y2 ?? y, r?.Y2 ?? y), y + trace / 2) + Clear;
            var stand = new Pose(x, from, 90);
            List<(string, Pose)> on = [];
            List<(string Net, Rect Box)> metal = [];
            Run(up, false, on, metal, _ => { });
            foreach (var (name, at) in on) { place.Add((name, stand.Of(at))); Take(stand.Of(at).Of(drawn[(block, name)].Box)); }
            foreach (var (net, m) in metal.Append((up[0].From, new Rect(y - from, -trace / 2, Into, trace / 2)))) { joins.Add((net, stand.Of(m))); Take(stand.Of(m)); }
        }
        Run(row, true, place, joins, Take);

        // its two ends brought to its edge
        var firstAt = new Dictionary<string, Pose>(place.Select(q => KeyValuePair.Create(q.Item1, q.Item2)));
        FloorPin pa = firstAt[row[0].Part.Name].Of(row[0].Part.Pins[0]), pb = firstAt[row[^1].Part.Name].Of(row[^1].Part.Pins[1]);
        if (pa.X > box.X1 + 1e-9) joins.Add((a, new(box.X1, pa.Y - pa.W / 2, pa.X + Into, pa.Y + pa.W / 2)));
        if (pb.X < box.X2 - 1e-9) joins.Add((z, new(pb.X - Into, pb.Y - pb.W / 2, box.X2, pb.Y + pb.W / 2)));
        return new(block, place, joins, box, new(a, box.X1, pa.Y, pa.W, 180), new(z, box.X2, pb.Y, pb.W, 0));
    }

    // ── the die ─────────────────────────────────────────────────────────────────

    /// <summary>The die, as <paramref name="f"/> arranges it.</summary>
    /// <param name="drawn">Every part of the blocks and the transistor (<see cref="PaDie.Transistor"/>, Q1), as drawn.</param>
    /// <param name="via">The ground via, as drawn.</param>
    public static DieFloor Of(DieSpec s, FloorSpec f, IReadOnlyDictionary<(string Block, string Name), FloorPart> drawn, FloorPart via)
    {
        var laid = PaDie.Blocks.Where(b => s.On(b.Block)).ToDictionary(b => b.Block, b => Lay(s, b.Block, drawn));
        var fet = drawn[(PaDie.Transistor, "Q1")];
        FloorPin gate = fet.Pins[0], drain = fet.Pins[1];
        List<string> problems = [];
        double wd = Math.Max(s.FeedW, s.SeriesW), wg = Math.Max(2 * s.Process.Least, 10e-6), laneD = wd + 2 * Clear, laneG = wg + 2 * Clear;
        double Width(string net) => net switch { "D" => wd, "VDD" => s.FeedW, "OUT" => s.SeriesW, "RF" => 2 * wg, _ => wg };

        // each where the arrangement has it, in the order that later ones make way for earlier ones
        var at = new Dictionary<string, (Pose At, Rect Box, (double X, double Y) Auto)> { [PaDie.Transistor] = (new(0, 0, 0), fet.Box, (fet.Box.Cx, fet.Box.Cy)) };
        double Turn(string block, double own) => Pose.Facing(f.Turned.TryGetValue(block, out double t) ? own + t : own);
        void Stand(string block, double turn, Func<Rect, FloorPin, (double X, double Y)> to)
        {
            if (!laid.TryGetValue(block, out var b)) return;
            var pose = new Pose(0, 0, Turn(block, turn));
            var (x, y) = to(pose.Of(b.Box), pose.Of(block == PaDie.InputMatch ? b.B : b.A));
            var (mx, my) = f.Moved.GetValueOrDefault(block);
            var box = pose.Of(b.Box);
            at[block] = (new(Fine(x + mx), Fine(y + my), pose.Turn), new Pose(Fine(x + mx), Fine(y + my), 0).Of(box), (box.Cx + x, box.Cy + y));
        }
        // above or below everything it would lie over
        double Past(Rect box, double x, bool up, double lane)
        {
            double y = up ? drain.Y + lane : gate.Y - lane;
            foreach (var o in at.Values.Select(v => v.Box).Where(o => o.X1 < box.X2 + x + Clear && box.X1 + x - Clear < o.X2)) y = up ? Math.Max(y, o.Y2 + lane) : Math.Min(y, o.Y1 - lane);
            return y - (up ? box.Y1 : box.Y2);
        }
        bool folded = f.Arrangement == FloorSpec.Folded, mirrored = f.Arrangement == FloorSpec.Mirrored;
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
        void End(string net, FloorPin p) { if (!ends.TryGetValue(net, out var on)) ends[net] = on = []; on.Add(p); }
        End("G", gate); End("D", drain);
        foreach (var (block, b) in laid) { End(b.A.Name, at[block].At.Of(b.A)); End(b.B.Name, at[block].At.Of(b.B)); }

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
            End(p.Net, inward);
        }
        foreach (string net in PaDie.Pins(s).Where(n => pins.All(q => q.Name != n))) problems.Add($"{net} has no pad.");
        // every one in its side's row, clear of the corner
        (List<(string, Pose At, Rect Box, string)> Put, FloorPin Inward) PadAt(DiePad p, IReadOnlyList<(string Name, string Net, int Row, bool Via, string Line)> parts, Rect on, FloorPin aligned)
        {
            bool upright = p.Side is "left" or "right";
            double half = p.Size / 2, off = s.Process.Edge + half, span = half + (p.Probe ? Pitch : 0) + s.Process.Edge;
            double along = p.Along is { } typed ? (upright ? on.Cy : on.Cx) + typed : aligned.W == 0 ? (upright ? on.Cy : on.Cx) : upright ? aligned.Y : aligned.X;
            along = Fine(upright ? Held(along, on.Y1 + span, on.Y2 - span) : Held(along, on.X1 + span, on.X2 - span), 1e-6);
            // the pad in a frame whose x points into the die
            var frame = p.Side switch { "left" => new Pose(on.X1 + off, along, 0), "right" => new Pose(on.X2 - off, along, 180), "top" => new Pose(along, on.Y2 - off, 270), _ => new Pose(along, on.Y1 + off, 90) };
            List<(string, Pose, Rect, string)> put = [];
            foreach (var q in parts)
            {
                var stands = q.Via ? new Pose(half - 5e-6 - via.Box.X1, q.Row * Pitch - via.Box.Cy, 0) : new Pose(0, q.Row * Pitch, 0);
                put.Add((q.Name, frame.Of(stands), frame.Of(stands.Of(q.Via ? via.Box : new Rect(-half, -half, half, half))), q.Net));
            }
            var (x0, y0) = frame.At(half, 0);
            return (put, new(p.Net, x0, y0, p.Size, frame.Turn));
        }
        for (int i = 0; i < pads.Count; i++)
            for (int j = i + 1; j < pads.Count; j++)
                if (pads[i].Net != pads[j].Net && pads[i].Box.Grow(5e-6).Meets(pads[j].Box)) problems.Add($"Pads {pads[i].Name} and {pads[j].Name} are too close.");

        List<(string Net, Rect Box)> routes = [];
        bool Router(string net, bool say)
        {
            double w = Math.Min(Width(net), ends[net].Min(e => Math.Max(e.W, wg)));
            var others = at.Values.Select(v => v.Box).Concat(pads.Select(p => p.Box)).Concat(routes.Where(r => r.Net != net).Select(r => r.Box)).ToList();
            var (metal, lost) = Tracks.Join(ends[net], others, die.Grow(-s.Process.Edge), w, Clear, Into);
            routes.AddRange(metal.Select(m => (net, m)));
            if (lost && say) problems.Add(s.Pads.FirstOrDefault(p => p.Net == net) is { } pad
                ? $"No way to the pad {net} on the {pad.Side}.{Else(pad)}" : $"No way between the blocks on {net}: move one, or turn it.");
            return !lost;
        }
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
        foreach (string net in ends.Keys.Where(n => ends[n].Count > 1).OrderBy(n => n is "D" ? 0 : n is "G" ? 1 : 2).ThenBy(Far)) Router(net, true);
        return new(die, at, pads, routes, pins, problems, need.W, need.H, laid);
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
    public static (List<Rect> Metal, bool Lost) Join(IReadOnlyList<FloorPin> ends, IReadOnlyList<Rect> others, Rect inside, double w, double clear, double into)
    {
        double keep = clear + w / 2;
        var blocked = others.Select(o => o.Grow(keep - 1e-9)).ToList();       // open: a line along an edge is clear of it
        var room = inside.Grow(-w / 2);
        List<Rect> metal = [];
        List<(double X1, double Y1, double X2, double Y2)> tree = [];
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
                }
            }
            metal.Add(stub);
            tree.Add((x, y, x, y));
        }
        return (metal, lost);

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
