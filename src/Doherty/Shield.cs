using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CircuitRF.Doherty;

/// <summary>A metal cover over the board: a flat lid on side walls that stand on a ring of copper at the board's edge, with vias to the backside ground. Lengths in m.</summary>
/// <param name="Height">Inside, from the board's top copper to the lid.</param>
/// <param name="Margin">From the board's other copper and parts to the walls, the lines that cross them left out.</param>
/// <param name="Wall">How thick lid and walls are.</param>
/// <param name="Pitch">From via to via along the ring.</param>
public sealed record ShieldSpec(double Height, double Margin, double Wall, double Pitch, double Drill = 0.3e-3)
{
    /// <summary>How high the openings for the lines are.</summary>
    public double Opening { get; init; } = 2e-3;
    /// <summary>The top of the board's top copper in the 3D view, whose zero is the underside of its lowest metal.</summary>
    public double Top { get; init; }
    /// <summary>The board's dielectric: an opening is wider than its line by three heights either side.</summary>
    public double BoardHeight { get; init; }
    public (int Layer, int Datatype) Copper { get; init; } = (1, 0);
    public (int Layer, int Datatype) Via { get; init; } = (7, 0);
    public string Metal { get; init; } = "Copper";

    /// <summary>A pitch of a twentieth of the wavelength in the board at <paramref name="hz"/>, to 0.05 mm, and no less than two drills.</summary>
    public static double PitchAt(double hz, double er, double drill = 0.3e-3) => Math.Max(2 * drill, Math.Floor(299792458 / (hz * Math.Sqrt(er)) / 20 / 5e-5 + 1e-6) * 5e-5);
}

/// <summary>A rectangle of the board, m.</summary>
public readonly record struct Area(double X0, double Y0, double X1, double Y1)
{
    public static Area Of(double xa, double ya, double xb, double yb) => new(Math.Min(xa, xb), Math.Min(ya, yb), Math.Max(xa, xb), Math.Max(ya, yb));
    public Area With(Area o) => new(Math.Min(X0, o.X0), Math.Min(Y0, o.Y0), Math.Max(X1, o.X1), Math.Max(Y1, o.Y1));
    public bool Near(Area o, double by) => X0 < o.X1 + by && o.X0 < X1 + by && Y0 < o.Y1 + by && o.Y0 < Y1 + by;
}

/// <summary>
/// The cover put on a board that is placed (<see cref="DohertyBoard"/>): the board's edge drawn round it, each line that leaves the board run on to that edge
/// through an opening of its own, the ring and its vias in the layout, and lid and walls in the 3D view, where they follow the view's variable ShieldHeight.
///
/// The walls stand flush with the board's edge, so the air box of a solve can end just outside: all that is left of the outside is the field of the openings
/// and of the ports at the lines' ends. Under the walls the view has the row of vias as the wall it is to the field.
/// </summary>
public static class Shield
{
    /// <summary>The view's variables, mm.</summary>
    public const string HeightVar = "ShieldHeight", WallVar = "ShieldWall", OpeningVar = "ShieldOpening", Group = "Shield";

    /// <summary>The ring is wider than the wall by this, inside; clear of its ends in an opening is this much of the pad.</summary>
    private const double Lip = 0.5e-3, Pad = 0.6e-3;

    /// <summary>The air a solve has outside the walls. On a small shielded board every S is within 0.01 of one with 10 mm, at its resonance too; at 1.5 mm that is 0.09 there.</summary>
    public const double Outside = 4e-3;

    /// <summary>How many times finer the solved boards' points are than without a cover.</summary>
    internal const int FinerBy = 8;

    /// <summary>The least room between a part and the lid.</summary>
    public const double Gap = 0.3e-3;

    private static readonly Regex Part = new(@"^\s*(\S+?):(\S+)((?:\s+[^\s=]+)*)((?:\s+\S+=.*)?)$", RegexOptions.Compiled);
    private static readonly Regex Size = new(@"\b(W\d?|L\d?)=([\d.Ee+-]+) mm", RegexOptions.Compiled);

    /// <summary>One piece of the board as it lies: its rectangle, and for a line where it starts, ends and heads.</summary>
    internal sealed record Piece(string Type, string Name, string[] Nets, Area Area, double Width, (double X, double Y) From, (double X, double Y) To, int Heading, double Tall);

    private static double Mm(string v) => double.Parse(v.Replace("mm", "", StringComparison.Ordinal), CultureInfo.InvariantCulture) * 1e-3;

    /// <summary>The board's lines, chips and vias with their rectangles, a tee's a little large: its branch counted to both sides.</summary>
    internal static List<Piece> Pieces(IEnumerable<string> body, IReadOnlyDictionary<string, string> pose)
    {
        var made = new List<Piece>();
        foreach (string l in body)
        {
            if (!l.Contains(':') || Part.Match(l) is not { Success: true } m || !pose.TryGetValue(m.Groups[2].Value, out string? at)) continue;
            string[] v = at.Split(','), nets = m.Groups[3].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var (x, y, turn) = (Mm(v[0]), Mm(v[1]), ((int)Math.Round(double.Parse(v[2], CultureInfo.InvariantCulture)) % 360 + 360) % 360);
            var size = Size.Matches(m.Groups[4].Value).GroupBy(g => g.Groups[1].Value).ToDictionary(g => g.Key, g => Mm(g.First().Groups[2].Value));
            string type = m.Groups[1].Value;
            // along the part's own heading from a0 to a1, and as far to either side
            var (a0, a1, side, wide, tall) = type switch
            {
                "MLIN" => (0, size["L"], size["W"] / 2, size["W"], 0.0),
                "MMITER" => (0, size["W"], size["W"] / 2, size["W"], 0),
                "MTEE" => (0, size["L1"] + size["L2"], Math.Max(size["L3"], Math.Max(size["W1"], size["W2"]) / 2), size["W1"], 0),
                "VIAGND" => (-Pad / 2, Pad / 2, Pad / 2, Pad, 0),
                _ when Regex.Match(m.Groups[4].Value, @"Footprint=smt:(\w+)") is { Success: true } f => Chip(f.Groups[1].Value) is var c ? (-c.Long, c.Long, c.Side, 2 * c.Side, c.Tall) : default,
                _ => (0, 0, 0, 0, 0),
            };
            if (a1 <= a0) continue;
            var (dx, dy) = turn switch { 0 => (1, 0), 90 => (0, 1), 180 => (-1, 0), _ => (0, -1) };
            (double, double) To(double a) => (x + dx * a, y + dy * a);
            var ((p0, q0), (p1, q1)) = (To(a0), To(a1));
            double ax = Math.Abs(dy) * side, ay = Math.Abs(dx) * side;
            made.Add(new(type, m.Groups[2].Value, nets, Area.Of(p0 - ax, q0 - ay, p1 + ax, q1 + ay).With(Area.Of(p0 + ax, q0 + ay, p1 - ax, q1 - ay)), wide, To(a0), To(a1), turn, tall));
        }
        return made;

        // half its lands' length and width, and how tall the part may be
        static (double Long, double Side, double Tall) Chip(string size) => size switch
        {
            "0402" => (0.9e-3, 0.5e-3, 0.55e-3), "0603" => (1.45e-3, 0.75e-3, 0.95e-3), "0805" => (1.7e-3, 0.95e-3, 1.4e-3), _ => (2.4e-3, 1.65e-3, 2.6e-3),
        };
    }

    /// <summary>The opening of a line in a wall: which wall, and from where to where along it.</summary>
    /// <param name="Wall">0 left, 1 right, 2 bottom, 3 top.</param>
    internal readonly record struct Slot(int Wall, double From, double To);

    /// <summary>What the cover is on a board: the board's edge, its openings, and the tallest part under it.</summary>
    internal sealed record Plan(Area Edge, IReadOnlyList<Slot> Slots, IReadOnlyList<string> Lines, IReadOnlyList<string> Places, IReadOnlyDictionary<string, string> Renamed, double Tallest, IReadOnlyList<string> Problems);

    /// <summary>Lays the cover out: the edge a margin and a wall from the board's parts, and every line that leaves it run on to the edge, a supply's by the nearest side.</summary>
    /// <param name="package">The package's body.</param>
    internal static Plan Of(IReadOnlyList<string> body, IReadOnlyDictionary<string, string> pose, IReadOnlyList<string> pins, ShieldSpec s, Area package, double tall)
    {
        var pieces = Pieces(body, pose);
        var ends = pins.Select(p => (Pin: p, Piece: pieces.FirstOrDefault(q => q.Type == "MLIN" && q.Nets.Contains(p)))).Where(e => e.Piece is not null)
            .Select(e => (e.Pin, Piece: e.Piece!, Start: e.Piece!.Nets[0] == e.Pin)).ToList();
        var straight = ends.Where(e => e.Pin is "RF" or "RFOUT").ToList();
        var around = pieces.Where(p => straight.All(e => e.Piece.Name != p.Name)).Select(p => p.Area).Aggregate(package, (a, b) => a.With(b));
        // a supply turns out where it ends, and is copper too
        var turned = ends.Except(straight).Select(e =>
        {
            var (x, y) = e.Start ? e.Piece.From : e.Piece.To;
            int along = Math.Sign(x - (e.Start ? e.Piece.To : e.Piece.From).X), up = y >= (package.Y0 + package.Y1) / 2 ? 1 : -1;
            return (e.Pin, e.Piece, X: x, Y: y, Along: along, Up: up);
        }).ToList();
        foreach (var t in turned) around = around.With(Area.Of(t.X, t.Y - t.Piece.Width / 2, t.X + t.Along * t.Piece.Width, t.Y + t.Piece.Width / 2));
        static double Grid(double m, int up) => Math.Round(up * Math.Ceiling(up * m * 1e4 - 1e-6)) / 1e4;
        double clear = s.Margin + s.Wall;
        var edge = new Area(Grid(around.X0 - clear, -1), Grid(around.Y0 - clear, -1), Grid(around.X1 + clear, 1), Grid(around.Y1 + clear, 1));
        // a connector's line that already goes further
        foreach (var e in straight)
        {
            double x = (e.Start ? e.Piece.From : e.Piece.To).X;
            edge = x < package.X0 ? edge with { X0 = Math.Min(edge.X0, Grid(x, -1)) } : edge with { X1 = Math.Max(edge.X1, Grid(x, 1)) };
        }
        var (lines, places, slots, renamed, problems) = (new List<string>(), new List<string>(), new List<Slot>(), new Dictionary<string, string>(StringComparer.Ordinal), new List<string>());
        void Put(string line, string name, double x, double y, int turn) { lines.Add("  " + line); places.Add(string.Create(CultureInfo.InvariantCulture, $"{name}={x * 1e3:0.####}mm,{y * 1e3:0.####}mm,{turn}")); }
        double beside(double w) => w / 2 + 3 * s.BoardHeight;
        foreach (var e in straight)
        {
            var (x, y) = e.Start ? e.Piece.From : e.Piece.To;
            bool left = x < package.X0;
            double run = left ? x - edge.X0 : edge.X1 - x;
            slots.Add(new(left ? 0 : 1, y - beside(e.Piece.Width), y + beside(e.Piece.Width)));
            if (run < 1e-6) continue;
            string to = renamed[e.Pin] = e.Pin.ToLowerInvariant() + "e";
            Put($"MLIN:TX{e.Pin} {(e.Start ? $"{e.Pin} {to}" : $"{to} {e.Pin}")} W={DohertyBoard.Mm(e.Piece.Width)} L={DohertyBoard.Mm(run)}", "TX" + e.Pin, e.Start ? (left ? edge.X0 : edge.X1) : x, y, e.Piece.Heading);
        }
        foreach (var t in turned)
        {
            double w = t.Piece.Width, x = t.X + t.Along * w / 2, y0 = t.Y + t.Up * w / 2, y1 = t.Up > 0 ? edge.Y1 : edge.Y0;
            string n = t.Pin.ToLowerInvariant();
            renamed[t.Pin] = n + "e";
            int heading = t.Along > 0 ? 0 : 180, angle = ((t.Up > 0 ? 90 : 270) - heading + 540) % 360 - 180;
            Put($"MMITER:TX{t.Pin}B {n}e {n}f W={DohertyBoard.Mm(w)} Angle={angle} deg M=0.5", $"TX{t.Pin}B", t.X, t.Y, heading);
            Put($"MLIN:TX{t.Pin} {n}f {t.Pin} W={DohertyBoard.Mm(w)} L={DohertyBoard.Mm(Math.Abs(y1 - y0))}", $"TX{t.Pin}", x, y0, t.Up > 0 ? 90 : 270);
            var run = Area.Of(x - w / 2, y0, x + w / 2, y1);
            if (pieces.FirstOrDefault(p => p.Name != t.Piece.Name && p.Area.Near(run, 0.2e-3) && !p.Area.Near(new(t.X, t.Y, t.X, t.Y), 0)) is { } hit) problems.Add($"The supply line {t.Pin} meets {hit.Name} on its way out of the shield.");
            slots.Add(new(t.Up > 0 ? 3 : 2, x - beside(w), x + beside(w)));
        }
        double tallest = Math.Max(tall, pieces.Max(p => p.Tall));
        return new(edge, slots, lines, places, renamed, tallest, problems);
    }

    /// <summary>The pieces of one wall between its openings, from and to along it.</summary>
    internal static IEnumerable<(double From, double To)> Between(IEnumerable<Slot> slots, int wall, double from, double to)
    {
        foreach (var s in slots.Where(s => s.Wall == wall).OrderBy(s => s.From))
        {
            if (s.From > from + 1e-6) yield return (from, Math.Min(s.From, to));
            from = Math.Max(from, s.To);
        }
        if (to > from + 1e-6) yield return (from, to);
    }

    /// <summary>A wall's rectangle from <paramref name="from"/> to <paramref name="to"/> along it, <paramref name="thick"/> inwards from the edge.</summary>
    private static Area At(Area e, int wall, double from, double to, double thick) => wall switch
    {
        0 => new(e.X0, from, e.X0 + thick, to), 1 => new(e.X1 - thick, from, e.X1, to), 2 => new(from, e.Y0, to, e.Y0 + thick), _ => new(from, e.Y1 - thick, to, e.Y1),
    };

    /// <summary>The four walls' runs: those along x go from corner to corner, those along y between them.</summary>
    private static (double From, double To) Along(Area e, int wall, double thick) => wall < 2 ? (e.Y0 + thick, e.Y1 - thick) : (e.X0, e.X1);

    /// <summary>The ring's copper, and its vias' centres.</summary>
    internal static (List<Area> Copper, List<(double X, double Y)> Vias) Ring(Plan p, ShieldSpec s)
    {
        double wide = s.Wall + Lip;
        var (copper, vias) = (new List<Area>(), new List<(double, double)>());
        for (int wall = 0; wall < 4; wall++)
        {
            var (a, b) = Along(p.Edge, wall, wide);
            foreach (var (from, to) in Between(p.Slots, wall, a, b))
            {
                var land = At(p.Edge, wall, from, to, wide);
                copper.Add(land);
                double at = Math.Max(s.Wall, Pad) / 2, f = from + Pad / 2, t = to - Pad / 2;
                int n = Math.Max(0, (int)Math.Ceiling((t - f) / s.Pitch - 1e-6));
                for (int i = 0; i <= n && t >= f; i++)
                {
                    double q = n == 0 ? (f + t) / 2 : f + (t - f) * i / n;
                    vias.Add(wall switch { 0 => (p.Edge.X0 + at, q), 1 => (p.Edge.X1 - at, q), 2 => (q, p.Edge.Y0 + at), _ => (q, p.Edge.Y1 - at) });
                }
            }
        }
        return (copper, vias);
    }

    /// <summary>The board with the cover on it, and what of it cannot be; the board as it was where it has no line that leaves it.</summary>
    public static PlacedCell On(PlacedCell board, ShieldSpec s, Area package, double tall)
    {
        var lines = board.Cnl.Split('\n').ToList();
        int at = lines.FindIndex(l => l.StartsWith($"define {board.Name} (", StringComparison.Ordinal)), end = at < 0 ? -1 : lines.FindIndex(at, l => l.TrimEnd() == $"end {board.Name}");
        if (end < 0) return board;
        var derive = JsonNode.Parse(board.Derive!)!.AsObject();
        var pose = derive["place"]!.AsArray().Select(q => ((string)q!).Split('=', 2)).ToDictionary(q => q[0], q => q[1]);
        string[] pins = lines[at][(lines[at].IndexOf('(') + 1)..].TrimEnd().TrimEnd(')').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var p = Of(lines.GetRange(at + 1, end - at - 1), pose, pins, s, package, tall);
        for (int i = at + 1; i < end; i++)
            foreach (var (pin, net) in p.Renamed) lines[i] = Regex.Replace(lines[i], $@"(?<=\s){Regex.Escape(pin)}(?=\s)", net);
        lines.InsertRange(end, p.Lines);
        foreach (string q in p.Places) derive["place"]!.AsArray().Add((JsonNode)q);

        var artwork = JsonNode.Parse(board.Files[board.Name + ".clay"])!;
        static long D(double m) => (long)Math.Round(m * 1e8) * 10;
        static JsonObject Layer((int L, int T) k) => new() { ["Layer"] = k.L, ["Datatype"] = k.T };
        static JsonObject Rect(Area a, (int, int) layer) => new() { ["$type"] = "Rect", ["X1"] = D(a.X0), ["Y1"] = D(a.Y0), ["X2"] = D(a.X1), ["Y2"] = D(a.Y1), ["Layer"] = Layer(layer) };
        var edge = artwork["Shapes"]![0]!;
        double left = (long)edge["X1"]! * 1e-9 - p.Edge.X0, right = p.Edge.X1 - (long)edge["X2"]! * 1e-9;
        (edge["X1"], edge["Y1"], edge["X2"], edge["Y2"]) = (D(p.Edge.X0), D(p.Edge.Y0), D(p.Edge.X1), D(p.Edge.Y1));
        var (copper, vias) = Ring(p, s);
        foreach (var c in copper) artwork["Shapes"]!.AsArray().Add((JsonNode)Rect(c, s.Copper));
        foreach (var (x, y) in vias)
            artwork["Shapes"]!.AsArray().Add((JsonNode)new JsonObject { ["$type"] = "Via", ["X"] = D(x), ["Y"] = D(y), ["PadSize"] = D(Pad), ["DrillSize"] = D(s.Drill), ["Layer"] = Layer(s.Via) });

        derive["objects3d"] = Objects(p, s);
        derive["variables3d"] = Variables(s);
        // a solve ends just outside the walls: what is there is the openings' field and a port at each line's end. Its floor is the board's ground: the air under it
        // would be a third of the elements
        if (derive["em"]?["AirBox"] is JsonObject box)
        {
            foreach (string side in new[] { "XMin", "XMax", "YMin", "YMax" }) box[side] = new JsonObject { ["PaddingUm"] = Outside * 1e6, ["Boundary"] = "Absorbing" };
            foreach (string side in new[] { "ZMin", "ZMax" }) box[side] = new JsonObject { ["PaddingUm"] = 0, ["Boundary"] = "Pec" };
            // a resonance under the cover is 20 to 30 MHz wide: between two points 85 MHz apart its peak is lost, though the fit has it. More points cost no solve
            if (derive["em"]!["Frequency"] is JsonObject f && double.TryParse((string?)f["StepExpr"], NumberStyles.Float, CultureInfo.InvariantCulture, out double step))
                f["StepExpr"] = (step / FinerBy).ToString("0.#########", CultureInfo.InvariantCulture);
        }
        var notes = board.Notes.Concat(p.Problems).ToList();
        if (Low(p.Tallest, s.Height) is { } low) notes.Add(low);
        return board with
        {
            Cnl = string.Join('\n', lines), Derive = derive.ToJsonString(), Notes = notes, Files = new Dictionary<string, string>(board.Files) { [board.Name + ".clay"] = artwork.ToJsonString() },
            Size = board.Size is { } size ? new BoardSize(size.Input + left, size.Output + right, p.Edge.Y1 - p.Edge.Y0) : null,
        };
    }

    /// <summary>The cell of both sides of the board under the cover.</summary>
    public static string BoardsCell(string name) => name + "_emsh";

    /// <summary>The cover over the package's own solve: the top of its air box, as metal, at the cover's height.</summary>
    /// <param name="em">The setup.</param>
    /// <param name="tall">The body's top over the board's copper, m.</param>
    public static void OverPackage(JsonObject em, ShieldSpec s, double tall)
    {
        if (em["AirBox"] is JsonObject box) box["ZMax"] = new JsonObject { ["PaddingUm"] = Math.Round(Math.Max(s.Height - tall, 0) * 1e6, 3), ["Boundary"] = "Pec" };
    }

    /// <summary>
    /// Both sides of the board under the cover in one solve, the package left out: what the cover brings from the output's lines to the input's is in it, and it is as
    /// small as the board. What the package's own wires couple to the cover's space is not.
    /// </summary>
    /// <param name="sides">The input side and the output side (<see cref="EmBlocks.Sides"/>).</param>
    /// <param name="board">The board with its cover.</param>
    public static PlacedCell Boards(string name, IReadOnlyList<PlacedCell> sides, PlacedCell board)
    {
        string cell = BoardsCell(name);
        var body = sides.Select(s => s.Cnl.Split('\n')).ToList();
        string[] Pins(string line) => line[(line.IndexOf('(') + 1)..].TrimEnd().TrimEnd(')').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var pins = body.Select(l => Pins(l[0])).ToList();
        string[] own = Pins(board.Cnl.Split('\n').First(l => l.StartsWith($"define {board.Name} (", StringComparison.Ordinal)));
        string cnl = $"define {cell} ({string.Join(" ", own.Where(p => pins.Any(q => q.Contains(p))).Concat(pins.SelectMany(q => q.Where(p => !own.Contains(p)))))})\n"
            + string.Concat(body.SelectMany(l => l.Skip(1).TakeWhile(x => !x.StartsWith("end ", StringComparison.Ordinal))).Select(l => l + "\n")) + $"end {cell}\n";
        var (of, from) = (JsonNode.Parse(board.Derive!)!.AsObject(), sides.Select(s => JsonNode.Parse(s.Derive!)!.AsObject()).ToList());
        var derive = (JsonObject)from[0].DeepClone();
        derive["place"] = new JsonArray([.. from.SelectMany(d => d["place"]!.AsArray()).Select(p => p!.DeepClone())]);
        foreach (string its in new[] { "objects3d", "variables3d" }) derive[its] = of[its]!.DeepClone();
        var em = (JsonObject)derive["em"]!;
        em["ComponentPorts"] = new JsonArray([.. from.SelectMany(d => d["em"]!["ComponentPorts"] as JsonArray ?? []).Select(p => p!.DeepClone())]);
        foreach (string its in new[] { "AirBox", "Frequency" }) if (of["em"]![its] is { } mine) em[its] = mine.DeepClone();
        return new PlacedCell(cell, "em", cnl, new Dictionary<string, string>())
        {
            Derive = derive.ToJsonString(), Files = new Dictionary<string, string> { [cell + ".clay"] = Cleared(board) },
        };

        // the board's edge and the ring, without what stands on it
        static string Cleared(PlacedCell board)
        {
            var artwork = JsonNode.Parse(board.Files[board.Name + ".clay"])!;
            artwork["Instances"] = new JsonArray();
            return artwork.ToJsonString();
        }
    }

    /// <summary>
    /// A module's view with the cover over it. The board it stands on is not in the design, so there are no ring, vias or openings: the walls stand round the module on the
    /// view's floor, which is the ground the module is soldered to, and the height is from there.
    /// </summary>
    public static string OverModule(string view, ShieldSpec s, double width, double depth)
    {
        var o = JsonNode.Parse(view)!.AsObject();
        double x = width / 2 + s.Margin + s.Wall, y = depth / 2 + s.Margin + s.Wall;
        var plan = new Plan(new(-x, -y, x, y), [], [], [], new Dictionary<string, string>(), 0, []);
        var objects = o["Objects"] as JsonArray ?? [];
        o["Objects"] = objects;
        foreach (var body in Objects(plan, s with { Top = 0 }).ToList())
        {
            // no line goes through, so a wall is one piece from the floor up
            string name = (string)body!["Name"]!;
            if (name.StartsWith("ShieldVias", StringComparison.Ordinal) || char.IsAsciiDigit(name[^1])) continue;
            var had = body.DeepClone();
            if (name != "ShieldLid") { had["Min"]![2]!["Expr"] = "0"; had["Size"]![2]!["Expr"] = HeightVar; }
            objects.Add(had);
        }
        o["Variables"] = new JsonArray([.. (o["Variables"] as JsonArray ?? []).Select(v => v!.DeepClone()), .. Variables(s).Where(v => (string?)v!["Name"] != OpeningVar).Select(v => v!.DeepClone())]);
        if (o["Setups"]?[0]?["AirBox"] is JsonObject box)
            foreach (string side in new[] { "XMin", "XMax", "YMin", "YMax", "ZMax" }) box[side] = new JsonObject { ["PaddingUm"] = 0, ["Boundary"] = "Pec" };
        return o.ToJsonString();
    }

    /// <summary>How the refusal of a cover too low begins.</summary>
    public const string TooLow = "The shield is too low";

    /// <summary>Why a cover this high does not fit; null when it does.</summary>
    public static string? Low(double tallest, double height) => height >= tallest + Gap ? null
        : string.Create(CultureInfo.InvariantCulture, $"{TooLow}: {height * 1e3:0.0#} mm inside, and the tallest part with room above it takes {(tallest + Gap) * 1e3:0.0#} mm.");

    private static JsonArray Variables(ShieldSpec s) => new([.. new[] { (HeightVar, s.Height), (WallVar, s.Wall), (OpeningVar, s.Opening) }.Select(v => (JsonNode)new JsonObject { ["Name"] = v.Item1, ["Expression"] = (v.Item2 * 1e3).ToString("0.####", CultureInfo.InvariantCulture), ["Unit"] = "Mm" })]);

    /// <summary>Lid and walls as boxes of the 3D view: heights as expressions of its variables, plan sizes as laid out.</summary>
    internal static JsonArray Objects(Plan p, ShieldSpec s)
    {
        var made = new JsonArray();
        static string N(double m) => (m * 1e3).ToString("0.####", CultureInfo.InvariantCulture);
        static JsonObject E(string e) => new() { ["Expr"] = e, ["Unit"] = "Mm" };
        void Box(string name, Area a, string z, string high, int clear = 60) => made.Add((JsonNode)new JsonObject
        {
            ["$type"] = "Box", ["Name"] = name, ["Material"] = s.Metal, ["Group"] = Group, ["Transparency"] = clear,
            ["Min"] = new JsonArray(E(N(a.X0)), E(N(a.Y0)), E(z)), ["Size"] = new JsonArray(E(N(a.X1 - a.X0)), E(N(a.Y1 - a.Y0)), E(high)),
        });
        string top = N(s.Top);
        Box("ShieldLid", p.Edge, $"{top} + {HeightVar}", WallVar, 75);
        string[] side = ["Left", "Right", "Bottom", "Top"];
        for (int wall = 0; wall < 4; wall++)
        {
            var (a, b) = Along(p.Edge, wall, s.Wall);
            // above the openings, whole; between them, down to the ring, and the row of vias under it
            Box("Shield" + side[wall], At(p.Edge, wall, a, b, s.Wall), $"{top} + {OpeningVar}", $"{HeightVar} - {OpeningVar}");
            int k = 0;
            foreach (var (from, to) in Between(p.Slots, wall, a, b))
            {
                string n = $"{side[wall]}{++k}";
                Box("Shield" + n, At(p.Edge, wall, from, to, s.Wall), top, OpeningVar);
                Box("ShieldVias" + n, At(p.Edge, wall, from, to, s.Wall), "0", top, 85);
            }
        }
        return made;
    }
}
