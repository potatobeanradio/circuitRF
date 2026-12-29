using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CircuitRF.Doherty;

/// <summary>What a 3D EM run of the packaged design solves.</summary>
/// <param name="Whole">Board, package and wires in one solve; otherwise the package and the two sides of the board, joined at the edge of the board's opening.</param>
/// <param name="Stop">The sweep's top, Hz.</param>
/// <param name="MeshAt">The frequency the elements are sized at, Hz.</param>
/// <param name="BoardHeight">The board's dielectric, m, and <paramref name="BoardEr"/>; 0 when not known, and then its lines' edges are not meshed finer.</param>
/// <param name="Ribbon">Bond wires solved as flat ribbons, or as the round wires they are.</param>
public sealed record EmPlan(bool Whole, double Stop, double MeshAt, double BoardHeight = 0, double BoardEr = 1, bool Ribbon = false);

/// <summary>One 3D problem of the design: its cell, and the Touchstone it gave.</summary>
/// <param name="Part"><c>package</c>, <c>input</c>, <c>output</c> or <c>whole</c>.</param>
public sealed record EmBlock(string Part, string Cell, string Title);

/// <summary>
/// The packaged design with its metal solved in 3D: the package with its leads and bond wires, and the board, become S-parameter blocks with a port at every
/// chip part, die and capacitor pad and connector; the parts stay as they are in the circuit, each on its port.
///
/// The board is cut into its input and its output side because the package is the only metal between them. Each side is a cell of its own: the board's
/// parts on that side, and each lead's line run on to the edge of the board's opening, which is where the package's own ports have their reference planes.
/// </summary>
public static partial class EmBlocks
{
    // the board's cut-out stands this far from the lines (Networks.FromCutout)
    private const double ToOpening = 50e-6;

    [GeneratedRegex(@"^\s*(\S+?):(\S+)((?:\s+[^\s=]+)*)((?:\s+\S+=.*)?)$")] private static partial Regex Line();
    [GeneratedRegex(@"^define (\S+) \(([^)]*)\)")] private static partial Regex Define();
    [GeneratedRegex(@"^!\s*Port\[(\d+)\]\s*=\s*(\S+)")] private static partial Regex PortLine();

    /// <summary>One part of a cell: its type, its name, its nets, and the rest of its line.</summary>
    private readonly record struct Item(string Type, string Name, string[] Nets, string Rest)
    {
        public override string ToString() => $"  {Type}:{Name} {string.Join(" ", Nets)}{Rest}";
        /// <summary>A chip part: it has a land pattern, so a port of its own in 3D.</summary>
        public bool Chip => Rest.Contains(" Footprint=", StringComparison.Ordinal);
    }

    private static Item? Read(string line)
        => !line.Contains(':') || Line().Match(line) is not { Success: true } m ? null
         : new(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), m.Groups[4].Value.TrimEnd());

    /// <summary>A cell's lines in a netlist, its <c>define</c> and its <c>end</c> included: where they start, and how many.</summary>
    private static (int At, int Count) Find(List<string> lines, string cell)
    {
        int at = lines.FindIndex(l => l.StartsWith($"define {cell} (", StringComparison.Ordinal)), end = at < 0 ? -1 : lines.FindIndex(at, l => l.TrimEnd() == $"end {cell}");
        return end < 0 ? throw new ArgumentException($"The netlist has no cell {cell}.") : (at, end - at + 1);
    }

    /// <summary>A cell's own lines in a netlist.</summary>
    public static string Own(string cnl, string cell)
    {
        var lines = cnl.Split('\n').ToList();
        var (at, count) = Find(lines, cell);
        return string.Join('\n', lines.GetRange(at, count));
    }

    private static string[] Pins(string define) => Define().Match(define).Groups[2].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    // ── what is solved ──────────────────────────────────────────────────────────

    /// <summary>The solves of a design.</summary>
    public static IReadOnlyList<EmBlock> Blocks(string name, bool whole) => whole
        ? [new("whole", $"{name}_board", "Board, package and wires")]
        : [new("package", $"{name}_pkg", "Package and wires"), new("input", $"{name}_emin", "Input board"), new("output", $"{name}_emout", "Output board")];

    /// <summary>What a view's setup says for a design up to its fifth harmonic, in a <c>.cem</c>'s fields.</summary>
    /// <param name="chips">The board's chip parts, each a port across its pads; empty for a package.</param>
    /// <param name="walls">The sides that end on open air, not at fed edges.</param>
    public static JsonObject Setup(EmPlan plan, double centre, IEnumerable<string> chips, params string[] walls)
    {
        string[] parts = [.. chips];
        static string Ghz(double hz) => (hz / 1e9).ToString("0.######", CultureInfo.InvariantCulture);
        // each step a twentieth of a GHz near 2 GHz: the sweep is fitted from a few solves, so more points cost nothing. A package's wave ports have no
        // mode the solver can find at such a step above 0 Hz, so its first is an eighth of the band
        double step = Math.Round(centre / (parts.Length > 0 ? 40 : 8) / 5e6) * 5e6, top = Math.Ceiling(plan.Stop / step) * step;
        var o = new JsonObject
        {
            ["Frequency"] = new JsonObject
            {
                ["StartExpr"] = "0", ["StopExpr"] = Ghz(top), ["StepExpr"] = Ghz(step), ["Mode"] = "StepSize", ["Kind"] = "Linear", ["StartUnit"] = "GHz", ["StopUnit"] = "GHz", ["StepUnit"] = "GHz",
            },
            ["BondWires"] = plan.Ribbon ? "Ribbon" : "Round",
        };
        if (plan.MeshAt < top) o["MeshFrequencyGHz"] = Math.Round(plan.MeshAt / 1e9, 6);
        // near the metal, not a part of a wavelength at the lowest frequency away
        o["AirBox"] = new JsonObject([.. walls.Select(w => KeyValuePair.Create(w, (JsonNode?)new JsonObject { ["PaddingUm"] = w == "ZMax" ? 6000 : 4000, ["Boundary"] = "Absorbing" }))]);
        if (parts.Length > 0) o["ComponentPorts"] = new JsonArray([.. parts.Select(p => (JsonNode)p)]);
        return o;
    }

    /// <summary>
    /// A side of the board, with its lines' edges meshed at 1.6 of its dielectric's height: 0.8 mm on 20 mil. A part of the wavelength at a few GHz is wider than the
    /// lines: 2.6 mm there moved S-parameters by 0.07 to 0.11 at the band's centre and made 3 % of power. A side alone has the memory for it; the board and the package in one do not.
    /// </summary>
    private static JsonObject SideSetup(EmPlan plan, double centre, IEnumerable<string> chips)
    {
        var o = Setup(plan, centre, chips, "XMin", "XMax", "YMin", "YMax", "ZMax");
        o.Remove("BondWires");      // it has none, and stays solved when they change
        if (!(plan.BoardHeight > 0)) return o;
        double wave = 299792458 / (Math.Min(plan.MeshAt, plan.Stop) * Math.Sqrt(plan.BoardEr));
        // each solver states it as a part of its largest element, which is by default this part of a wavelength
        foreach (var (solver, largest, most) in new[] { ("EMerge", 0.2, 0.25), ("Palace", 0.1, 0.2) })
            o[solver] = new JsonObject { ["EdgeRefinement"] = Math.Round(Math.Min(1.6 * plan.BoardHeight / (largest * wave), most), 3) };
        return o;
    }

    /// <summary>The names of a cell's chip parts.</summary>
    public static IReadOnlyList<string> Chips(string cnl, string cell)
    {
        var lines = cnl.Split('\n').ToList();
        var (at, count) = Find(lines, cell);
        return [.. lines.GetRange(at, count).Select(Read).OfType<Item>().Where(i => i.Chip).Select(i => i.Name)];
    }

    /// <summary>The board's two sides, each a cell with its own layout and 3D view.</summary>
    /// <param name="board">The board's cell, the product in it as <c>XP</c>.</param>
    /// <param name="stub">How far the product's lines run from the board's edge under its leads, m.</param>
    public static IReadOnlyList<PlacedCell> Sides(string name, PlacedCell board, string product, double stub, EmPlan plan, double centre)
    {
        var lines = board.Cnl.Split('\n').ToList();
        var (at, count) = Find(lines, board.Name);
        var items = lines.GetRange(at, count).Select(Read).OfType<Item>().ToList();
        string[] own = Pins(lines[at]);
        var (pat, pcount) = Find(lines, product);
        string[] pins = Pins(lines[pat]);
        var inside = items.FirstOrDefault(i => i.Name == "XP" && i.Type == product) is { Nets: { } n } && n.Length == pins.Length ? n : throw new ArgumentException($"The board does not hold {product}.");
        // each lead's line on the product
        var leads = lines.GetRange(pat, pcount).Select(Read).OfType<Item>().Where(i => i.Type == "MLIN" && pins.Contains(i.Nets[^1])).ToDictionary(i => i.Nets[^1], i => i.Rest);
        var pose = JsonNode.Parse(board.Derive!)!["place"]!.AsArray().Select(p => ((string)p!).Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
        (double X, double Y) Where(string part) { var v = pose[part].Split(','); return (Mm(v[0]), Mm(v[1])); }
        var outline = JsonNode.Parse(board.Files[board.Name + ".clay"])!;

        // what is joined through metal or a part, ground left out
        var joined = new Dictionary<string, string>(StringComparer.Ordinal);
        string Root(string net) { while (joined.TryGetValue(net, out var up) && up != net) net = up; return net; }
        foreach (var i in items.Where(i => i.Name != "XP"))
        {
            string[] nets = [.. i.Nets.Where(x => x != "0")];
            foreach (string x in nets) joined.TryAdd(x, x);
            foreach (string x in nets.Skip(1)) joined[Root(x)] = Root(nets[0]);
        }
        var fed = inside.Where((_, k) => pins[k].StartsWith("IN", StringComparison.Ordinal)).Select(Root).ToHashSet(StringComparer.Ordinal);
        // where the output lines start: the product's far edge
        double far = items.Where(i => i.Name != "XP" && i.Nets.Any(x => inside.Where((_, k) => !pins[k].StartsWith("IN", StringComparison.Ordinal)).Contains(x)) && i.Type == "MLIN").Min(i => Where(i.Name).X);

        var cells = new List<PlacedCell>();
        foreach (bool input in new[] { true, false })
        {
            string cell = $"{name}_{(input ? "emin" : "emout")}";
            var mine = items.Where(i => i.Name != "XP" && i.Nets.Any(x => x != "0" && fed.Contains(Root(x)) == input)).ToList();
            var used = mine.SelectMany(i => i.Nets).ToHashSet(StringComparer.Ordinal);
            var body = new StringBuilder();
            var place = new List<string>();
            var ends = new List<string>();
            double run = stub + ToOpening;
            for (int k = 0; k < pins.Length; k++)
            {
                if (pins[k].StartsWith("IN", StringComparison.Ordinal) != input) continue;
                string end = "J" + pins[k];
                ends.Add(end);
                // on the line the pin's own parts stand on
                double y = mine.Where(i => i.Nets.Contains(inside[k]) && (i.Type == "MLIN" || i.Chip) && Turn(pose[i.Name]) is 0 or 180).Select(i => Where(i.Name).Y).First();
                string width = Regex.Match(leads[pins[k]], @"\bW=\S+ mm").Value;
                var strip = string.Create(CultureInfo.InvariantCulture, $"{width} L={run * 1e3:0.####} mm");
                body.AppendLine($"  MLIN:TJ{pins[k].Replace("_", "", StringComparison.Ordinal)} {(input ? $"{inside[k]} {end}" : $"{end} {inside[k]}")} {strip}");
                place.Add(string.Create(CultureInfo.InvariantCulture, $"TJ{pins[k].Replace("_", "", StringComparison.Ordinal)}={(input ? 0 : (far - run) * 1e3):0.####}mm,{y * 1e3:0.####}mm,0"));
            }
            foreach (var i in mine) { body.AppendLine(i.ToString()); place.Add($"{i.Name}={pose[i.Name]}"); }
            string cnl = $"define {cell} ({string.Join(" ", own.Where(used.Contains).Concat(ends))})\n{body}end {cell}\n";
            var artwork = outline.DeepClone();
            if (input) artwork["Shapes"]![0]!["X2"] = (long)Math.Round(run * 1e9); else artwork["Shapes"]![0]!["X1"] = (long)Math.Round((far - run) * 1e9);
            cells.Add(new PlacedCell(cell, "em", cnl, new Dictionary<string, string>())
            {
                Derive = new JsonObject
                {
                    ["frame"] = "layout", ["place"] = new JsonArray([.. place.Select(p => (JsonNode)p)]), ["view3d"] = true,
                    ["em"] = SideSetup(plan, centre, mine.Where(i => i.Chip).Select(i => i.Name)),
                }.ToJsonString(),
                Files = new Dictionary<string, string> { [cell + ".clay"] = artwork.ToJsonString() },
            });
        }
        return cells;

        static double Mm(string v) => double.Parse(v.Replace("mm", "", StringComparison.Ordinal), CultureInfo.InvariantCulture) * 1e-3;
        static double Turn(string pose) => double.Parse(pose.Split(',')[2], CultureInfo.InvariantCulture);
    }

    // ── the circuit on what was solved ──────────────────────────────────────────

    /// <summary>A Touchstone's port names, in its order (<c>! Port[1] = P1</c>).</summary>
    public static IReadOnlyList<string> Ports(IEnumerable<string> touchstone)
        => [.. touchstone.TakeWhile(l => l.StartsWith('!') || l.Length == 0).Select(l => PortLine().Match(l)).Where(m => m.Success).OrderBy(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).Select(m => m.Groups[2].Value)];

    /// <summary>
    /// A bench with its board and its package replaced by what was solved: the dies, the capacitors inside the package and the chip parts stay, each on its
    /// port, so whatever is read from the bench is read the same way. Every other line is unchanged.
    /// </summary>
    /// <param name="files">Each block's Touchstone by <see cref="EmBlock.Part"/>: its path as the netlist names it, and its port names. The package alone
    /// leaves the board on its line models.</param>
    public static string On(string bench, string product, string? board, IReadOnlyDictionary<string, (string File, IReadOnlyList<string> Ports)> files)
    {
        var lines = bench.Split('\n').ToList();
        var defined = lines.Select(l => Define().Match(l)).Where(m => m.Success).GroupBy(m => m.Groups[1].Value).ToDictionary(g => g.Key, g => g.First().Groups[2].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        bool whole = files.ContainsKey("whole");
        var (pat, pcount) = Find(lines, product);
        var inner = lines.GetRange(pat, pcount);
        string[] pins = Pins(inner[0]);
        // the dies and the capacitors: every part of the product that is a cell
        var parts = inner.Select(Read).OfType<Item>().Where(i => defined.ContainsKey(i.Type)).ToList();
        string Pad(string port)
        {
            var at = port.Split('.');
            var part = parts.FirstOrDefault(p => p.Name == at[0]);
            int k = part.Name is null || at.Length != 2 ? -1 : System.Array.IndexOf(defined[part.Type], at[1]);
            return k < 0 ? throw new ArgumentException($"The 3D result has a port {port} that the design has no pad for. Place the design and run 3D EM again.") : part.Nets[k];
        }

        if (whole)
        {
            // the board's copper reaches the pads: the product is its parts alone, its pads its pins
            var pads = parts.SelectMany(p => p.Nets).Where(x => x != "0").Distinct().ToList();
            var cell = new List<string> { $"define {product} ({string.Join(" ", pads)})" };
            cell.AddRange(inner.Skip(1).Where(l => l.TrimStart().StartsWith("parameters ", StringComparison.Ordinal)));
            cell.AddRange(parts.Select(p => p.ToString()));
            cell.Add($"end {product}");
            Swap(product, cell);
            var solved = files["whole"];
            Board(solved.Ports.Select(p => p.StartsWith("XP/", StringComparison.Ordinal) ? "xp_" + Pad(p[3..]) : null), [("EMB", solved)], x => x with { Nets = [.. pads.Select(p => "xp_" + p)] });
            return string.Join('\n', lines);
        }

        var (file, names) = files["package"];
        var made = inner.TakeWhile(l => l.StartsWith("define ", StringComparison.Ordinal) || l.TrimStart().StartsWith("parameters ", StringComparison.Ordinal)).ToList();
        // with the board's lines as models, the product keeps its own under the leads: the block ends at the board's opening
        var leads = files.ContainsKey("input") ? [] : inner.Select(Read).OfType<Item>().Where(i => i.Type == "MLIN" && pins.Contains(i.Nets[^1])).ToDictionary(i => i.Nets[^1]);
        made.Add(Block("EMP", names.Select(p => Numbered(p) is { } k ? leads.TryGetValue(pins[k - 1], out var lead) ? lead.Nets[0] : pins[k - 1] : Pad(p)), file));
        made.AddRange(leads.Values.Select(i => i.ToString()));
        made.AddRange(parts.Select(p => p.ToString()));
        made.Add($"end {product}");
        Swap(product, made);
        if (board is not null && files.ContainsKey("input")) Board(null, [("EMI", files["input"]), ("EMO", files["output"])], x => x);
        return string.Join('\n', lines);

        void Swap(string cell, List<string> with) { var (a, c) = Find(lines, cell); lines.RemoveRange(a, c); lines.InsertRange(a, with); }

        void Board(IEnumerable<string?>? reached, (string Name, (string File, IReadOnlyList<string> Ports) Of)[] blocks, Func<Item, Item> on)
        {
            var (a, c) = Find(lines, board!);
            var old = lines.GetRange(a, c);
            var items = old.Select(Read).OfType<Item>().ToList();
            string[] own = Pins(old[0]);
            var xp = items.First(i => i.Name == "XP");
            var cell = old.TakeWhile(l => l.StartsWith("define ", StringComparison.Ordinal) || l.TrimStart().StartsWith("parameters ", StringComparison.Ordinal)).ToList();
            var chips = items.Where(i => i.Chip).ToDictionary(i => i.Name);
            string?[]? to = reached?.ToArray();
            foreach (var (name, (path, ports)) in blocks)
            {
                // a side's own ports are its cell's pins, in their order: the board's it has, then the leads'
                string[] mine = to is not null ? own : [.. SidePins(items, own, xp, pins, input: name == "EMI")];
                cell.Add(Block(name, ports.Select((p, i) => to?[i] ?? (Numbered(p) is { } k ? mine[k - 1] : chips.ContainsKey(p) ? "at_" + p.ToLowerInvariant()
                    : throw new ArgumentException($"The 3D result has a port {p} that the board has no part for. Place the design and run 3D EM again."))), path));
            }
            cell.Add(on(xp).ToString());
            // a gap port is the board with the part's pads open, so the part goes from its port to ground
            cell.AddRange(chips.Values.Select(i => (i with { Nets = ["at_" + i.Name.ToLowerInvariant(), "0"], Rest = Regex.Replace(i.Rest, @"\s+Footprint=\S+", "") }).ToString()));
            cell.Add($"end {board}");
            Swap(board!, cell);
        }

        static string Block(string name, IEnumerable<string> nets, string file) { string[] n = [.. nets]; return $"  SnP:{name} {string.Join(" ", n)} NumPorts={n.Length} File=\"{file}\""; }
        static int? Numbered(string port) => port.Length > 1 && port[0] == 'P' && int.TryParse(port[1..], out int k) ? k : null;
    }

    /// <summary>Two wire loops from one pad as a solve has them: the block's ports they run between, their inductances and what they share, H.</summary>
    public sealed record LoopPair(string Pad, string Lead, string Chip, double Series, double Shunt, double Mutual);

    /// <summary>The bench with the solved package's loop pairs <paramref name="by"/> times as long (series and shunt of each pair in turn), their coupling
    /// in proportion. The change of a pair's inverse inductance matrix is three plain inductors between its three ports, any of them negative; the block itself stays as solved.</summary>
    public static string Resized(string bench, IReadOnlyList<string> ports, IReadOnlyList<LoopPair> pairs, IReadOnlyList<double> by)
    {
        var lines = bench.Split('\n').ToList();
        int at = lines.FindIndex(l => l.TrimStart().StartsWith("SnP:EMP ", StringComparison.Ordinal));
        string[] nets = lines[at].Split(' ', StringSplitOptions.RemoveEmptyEntries)[1..(ports.Count + 1)];
        string Net(string port) => nets[ports.ToList().IndexOf(port)];
        var add = new List<string>();
        for (int k = 0; k < pairs.Count; k++)
        {
            var p = pairs[k];
            var (one, two, both) = Inverse(p.Series, p.Shunt, p.Mutual);
            var (one2, two2, both2) = Inverse(p.Series * by[2 * k], p.Shunt * by[2 * k + 1], p.Mutual * Math.Sqrt(by[2 * k] * by[2 * k + 1]));
            (one, two, both) = (one2 - one, two2 - two, both2 - both);
            foreach (var (name, a, b, y) in new[] { ("S", p.Pad, p.Lead, one + both), ("P", p.Pad, p.Chip, two + both), ("X", p.Lead, p.Chip, -both) })
                // an unchanged pair is an open; the resistance keeps its loop with the block's own wires defined at DC
                add.Add(FormattableString.Invariant($"  L:EML{k}{name} {Net(a)} em{k}{name} L={(Math.Abs(y) < 1e3 ? 1e-3 : 1 / y):R}\n  R:EMR{k}{name} em{k}{name} {Net(b)} R=0.01"));
        }
        lines.InsertRange(at + 1, add);
        return string.Join('\n', lines);

        static (double, double, double) Inverse(double a, double b, double m) => (b / (a * b - m * m), a / (a * b - m * m), -m / (a * b - m * m));
    }

    /// <summary>A side's pins in its cell's order (<see cref="Sides"/>), by the board's nets.</summary>
    private static IEnumerable<string> SidePins(List<Item> items, string[] own, Item xp, string[] pins, bool input)
    {
        var reach = xp.Nets.Where((_, k) => pins[k].StartsWith("IN", StringComparison.Ordinal) == input).ToHashSet(StringComparer.Ordinal);
        for (bool more = true; more;)
        {
            more = false;
            foreach (var i in items.Where(i => i.Name != "XP" && i.Nets.Any(reach.Contains)))
                foreach (string n in i.Nets.Where(n => n != "0")) more |= reach.Add(n);
        }
        return own.Where(reach.Contains).Concat(xp.Nets.Where((_, k) => pins[k].StartsWith("IN", StringComparison.Ordinal) == input));
    }

    /// <summary>The placed cells of the design on its 3D results: the board and the product under names of their own, the amplifier round them and its benches.</summary>
    /// <param name="cells">The packaged design's cells as Place writes them.</param>
    public static IReadOnlyList<PlacedCell> Placed(string name, IReadOnlyList<PlacedCell> cells, IReadOnlyDictionary<string, (string File, IReadOnlyList<string> Ports)> files)
    {
        string product = cells.First(c => c.Role == "product").Name, board = name + "_board", amp = board + "amp";
        string Renamed(string text) => new[] { (product, product + "_em"), (amp, name + "_emamp"), (board, name + "_em") }
            .Aggregate(text, (t, r) => Regex.Replace(t, $@"(?m)^(define |end |  |)({Regex.Escape(r.Item1)})(?=[ :\r\n]|$)", $"$1{r.Item2}"));
        string As(string cell) => cell == amp ? name + "_emamp" : name + "_em" + cell[board.Length..];
        var made = new List<PlacedCell>();
        foreach (var c in cells.Where(c => c.Name == board || c.Name == amp || c.Name.StartsWith(board + "_", StringComparison.Ordinal)))
        {
            string cnl = Renamed(On(c.Cnl, product, board, files));
            if (c.Name == board)
            {
                var lines = cnl.Split('\n').ToList();
                var (at, count) = Find(lines, product + "_em");
                // a netlist of the cell alone, with the cells it is made of
                made.Add(new PlacedCell(product + "_em", "em", string.Join('\n', lines.Take(at + count)) + "\n", new Dictionary<string, string>()));
            }
            made.Add(new PlacedCell(As(c.Name), c.Role == "board" ? "em" : c.Role, cnl, c.Values) { Notes = [], Arrange = c.Role == "board" ? null : c.Arrange });
        }
        return made;
    }
}
