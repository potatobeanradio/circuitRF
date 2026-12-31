using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CircuitRF.PaDesign;

/// <summary>What a 3D EM run of the packaged design solves.</summary>
/// <param name="Whole">Board, package and wires in one solve; otherwise the package and the two sides of the board, joined at the edge of the board's opening.</param>
/// <param name="Stop">The sweep's top, Hz.</param>
/// <param name="MeshAt">The frequency the elements are sized at, Hz.</param>
/// <param name="BoardHeight">The board's dielectric, m, and <paramref name="BoardEr"/>; 0 when not known, and then its lines' edges are not meshed finer.</param>
/// <param name="Wires">Bond wires solved as a sheet for each row, as ribbons or as the round wires they are: a setup's BondWires.</param>
public sealed record EmPlan(bool Whole, double Stop, double MeshAt, double BoardHeight = 0, double BoardEr = 1, string Wires = "Row");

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
    /// <param name="shield">A cover over the board: what it couples from the output lines to the input lines needs both in one solve.</param>
    public static IReadOnlyList<EmBlock> Blocks(string name, bool whole, bool shield = false) => whole
        ? [new("whole", $"{name}_board", "Board, package and wires")]
        : shield ? [new("package", $"{name}_pkg", "Package and wires"), new("boards", Shield.BoardsCell(name), "Both boards under the shield")]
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
        double step = Math.Round(centre / (parts.Length > 0 || walls.Contains("XMin") ? 40 : 8) / 5e6) * 5e6, top = Math.Ceiling(plan.Stop / step) * step;
        var o = new JsonObject
        {
            ["Frequency"] = new JsonObject
            {
                ["StartExpr"] = "0", ["StopExpr"] = Ghz(top), ["StepExpr"] = Ghz(step), ["Mode"] = "StepSize", ["Kind"] = "Linear", ["StartUnit"] = "GHz", ["StopUnit"] = "GHz", ["StepUnit"] = "GHz",
            },
            ["BondWires"] = plan.Wires,
            // a die's passivation: a sixth of a package's elements, and nothing at its ports
            ["LeaveOutFilmsUm"] = 5,
        };
        if (plan.MeshAt < top) o["MeshFrequencyGHz"] = Math.Round(plan.MeshAt / 1e9, 6);
        // not a part of a wavelength at the lowest frequency away, and no nearer than this: at 4 mm the walls take 1 to 2 % of the power from a wide line's own field, and
        // the elements between are large ones
        o["AirBox"] = new JsonObject([.. walls.Select(w => KeyValuePair.Create(w, (JsonNode?)new JsonObject { ["PaddingUm"] = 10000, ["Boundary"] = "Absorbing" }))]);
        if (parts.Length > 0) o["ComponentPorts"] = new JsonArray([.. parts.Select(p => (JsonNode)p)]);
        return o;
    }

    /// <summary>
    /// A side of the board, with its lines' edges meshed at 1.6 of its dielectric's height: 0.8 mm on 20 mil. A part of the wavelength at a few GHz is wider than the
    /// lines: 2.6 mm there moved S-parameters by 0.07 to 0.11 at the band's centre and made 3 % of power. Board and package in one have the same.
    /// </summary>
    private static JsonObject SideSetup(EmPlan plan, double centre, IEnumerable<string> chips)
    {
        var o = Setup(plan, centre, chips, "XMin", "XMax", "YMin", "YMax", "ZMax");
        o.Remove("BondWires");      // it has neither, and stays solved when they change
        o.Remove("LeaveOutFilmsUm");
        return Edges(o, plan);
    }

    /// <summary>A setup with its elements at metal as a side of the board has them (<see cref="SideSetup"/>). A leadless package needs them as well: at 2.6 mm its wires' loops
    /// were 4 to 13 % short and its amplifier 0.3 dB of peak power and 3 points of efficiency off, at 0.8 mm its loads are within 1.06 VSWR of a finer solve's.</summary>
    public static JsonObject Edges(JsonObject o, EmPlan plan)
    {
        if (!(plan.BoardHeight > 0)) return o;
        double wave = 299792458 / (Math.Min(plan.MeshAt, plan.Stop) * Math.Sqrt(plan.BoardEr));
        // each solver states it as a part of its largest element, which is by default this part of a wavelength
        foreach (var (solver, largest, most) in new[] { ("EMerge", 0.2, 0.25), ("Palace", 0.1, 0.2) })
            o[solver] = new JsonObject { ["EdgeRefinement"] = Math.Round(Math.Min(1.6 * plan.BoardHeight / (largest * wave), most), 3) };
        // the mesh's error is of first order in the element at an edge, so a second, coarser solve takes it out: on lines 7 mm wide 0.8 mm alone was 1.13 VSWR and 5 points of
        // efficiency off, and three pairs of meshes from 0.5 to 1.6 mm gave the same limit within 1.02 and 0.3 points
        o["EMerge"]!["MeshExtrapolation"] = 1.6;
        return o;
    }

    /// <summary>A setup solved on two meshes, 1.6 times apart at metal, and taken to elements of no size: a flanged package's loads at its dies within 1.07 VSWR of a mesh twice
    /// as fine at its edges, and 1.10 from what the finer of the two gives alone. No finer: a machine of 16 GB has 9 for it, and for wires as drawn only one mesh.</summary>
    public static JsonObject Twice(JsonObject o)
    {
        o["EMerge"] = new JsonObject { ["Quality"] = "Draft", ["EdgeRefinement"] = Finer, ["MeshExtrapolation"] = 1.6 };
        if ((string?)o["BondWires"] == "Round") Drawn(o);
        return o;
    }

    private const double Finer = 0.3;

    /// <summary>A setup with its wires as drawn. A flanged package's then has the coarser of its two meshes alone (<see cref="Twice"/>): the wires set most of the mesh
    /// themselves, 58,000 tetrahedra at the coarser and 64,000 at the finer, which 9.4 GB does not hold.</summary>
    public static void Drawn(JsonObject o)
    {
        o.Remove("BondWires");
        if (o["EMerge"] is not JsonObject e || (double?)e["EdgeRefinement"] != Finer) return;
        e["EdgeRefinement"] = 1.6 * Finer;
        e.Remove("MeshExtrapolation");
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
            // its edge and the copper its own lines are joined by, not what else is drawn on the board
            artwork["Shapes"] = new JsonArray([artwork["Shapes"]![0]!.DeepClone(), .. artwork["Shapes"]!.AsArray().Skip(1)
                .Where(q => (int?)q!["Layer"]?["Layer"] == 1 && (string?)q["$type"] == "Rect" && (input ? (double)q["X2"]! * 1e-9 <= run : (double)q["X1"]! * 1e-9 >= far)).Select(q => q!.DeepClone())]);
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
    /// <param name="plates">What each pad has to the back of its die, F, by <c>cell.pin</c> (<see cref="Plates"/>). A die's model and a capacitor's value have it
    /// already, and so has the solve, so it is taken off once.</param>
    /// <param name="plan">The board solved on, for what a chip part's figure and its port both hold: the inductance of the strip its lands and its gap make
    /// (<see cref="PaBoard.Strip"/>). Null: the parts stay as they are.</param>
    /// <param name="sheets">Whether the package is fed by sheets at its lines' ends, a leadless one's, and not by ports with their reference planes at the
    /// board's opening. Its solve and the half boards' then both hold the line at each lead, and each open end's fringe: a line of negative length takes them off.</param>
    /// <param name="modelled">The half boards on their line models, by part: the cell <see cref="Modelled"/> made, its name first, and the file of what its solve had
    /// beside it. The two in parallel are the solve where the lines are as they were solved, and follow the models where they are moved.</param>
    public static string On(string bench, string product, string? board, IReadOnlyDictionary<string, (string File, IReadOnlyList<string> Ports)> files, IReadOnlyDictionary<string, double>? plates = null, EmPlan? plan = null, bool sheets = false,
        IReadOnlyDictionary<string, (string Name, string Cell, string Beside)>? modelled = null)
    {
        var lines = bench.Split('\n').ToList();
        var defined = lines.Select(l => Define().Match(l)).Where(m => m.Success).GroupBy(m => m.Groups[1].Value).ToDictionary(g => g.Key, g => g.First().Groups[2].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        bool whole = files.ContainsKey("whole");
        var (pat, pcount) = Find(lines, product);
        var inner = lines.GetRange(pat, pcount);
        string[] pins = Pins(inner[0]);
        // the dies and the capacitors: every part of the product that is a cell. One that is a line and nothing else is metal, so the solve has it already
        var parts = inner.Select(Read).OfType<Item>().Where(i => defined.ContainsKey(i.Type)).ToList();
        var solid = parts.Select(p => p.Type).Distinct().Where(t => Find(lines, t) is var (a0, c0) && lines.GetRange(a0, c0).Select(Read).OfType<Item>().ToList() is { Count: > 0 } own && own.All(i => i.Type == "MLIN")).ToHashSet(StringComparer.Ordinal);
        string Pad(string port)
        {
            var at = port.Split('.');
            var part = parts.FirstOrDefault(p => p.Name == at[0]);
            int k = part.Name is null || at.Length != 2 ? -1 : System.Array.IndexOf(defined[part.Type], at[1]);
            return k < 0 ? throw new ArgumentException($"The 3D result has a port {port} that the design has no pad for. Place the design and run 3D EM again.") : part.Nets[k];
        }

        IEnumerable<string> Parts() => parts.Where(p => !solid.Contains(p.Type)).SelectMany(p => defined[p.Type].Zip(p.Nets).Where(_ => plates is not null)
            .Where(q => plates!.ContainsKey($"{p.Type}.{q.First}")).Select(q => FormattableString.Invariant($"  C:EMC{p.Name}{q.First} {q.Second} 0 C={-plates![$"{p.Type}.{q.First}"]:G5}")).Prepend(p.ToString()));

        if (whole)
        {
            // the board's copper reaches the pads: the product is its parts alone, its pads its pins
            var pads = parts.SelectMany(p => p.Nets).Where(x => x != "0").Distinct().ToList();
            var cell = new List<string> { $"define {product} ({string.Join(" ", pads)})" };
            cell.AddRange(inner.Skip(1).Where(l => l.TrimStart().StartsWith("parameters ", StringComparison.Ordinal)));
            cell.AddRange(Parts());
            cell.Add($"end {product}");
            Swap(product, cell);
            var solved = files["whole"];
            Board(solved.Ports.Select(p => p.StartsWith("XP/", StringComparison.Ordinal) ? "xp_" + Pad(p[3..]) : null), [("EMB", solved)], x => x with { Nets = [.. pads.Select(p => "xp_" + p)] });
            return string.Join('\n', lines);
        }

        var (file, names) = files["package"];
        var made = inner.TakeWhile(l => l.StartsWith("define ", StringComparison.Ordinal) || l.TrimStart().StartsWith("parameters ", StringComparison.Ordinal)).ToList();
        // with the board's lines as models, the product keeps its own under the leads: the block ends at the board's opening
        bool sides = files.ContainsKey("input") || files.ContainsKey("boards");
        var leads = sides && !sheets ? [] : inner.Select(Read).OfType<Item>().Where(i => i.Type == "MLIN" && pins.Contains(i.Nets[^1])).ToDictionary(i => i.Nets[^1]);
        made.Add(Block("EMP", names.Select(p => Numbered(p) is { } k ? leads.TryGetValue(pins[k - 1], out var lead) ? lead.Nets[0] : pins[k - 1] : Pad(p)), file));
        made.AddRange(leads.Values.SelectMany(i => !sheets || plan is null ? [i.ToString()] : Joint(i, plan, sides)));
        made.AddRange(Parts());
        made.Add($"end {product}");
        Swap(product, made);
        if (board is not null && !sides && plan is { BoardHeight: > 0 }) Lands();
        if (board is not null && files.TryGetValue("boards", out var both)) Board(null, [("EMS", both)], x => x);
        else if (board is not null && sides) Board(null, [("EMI", files["input"]), ("EMO", files["output"])], x => x);
        return string.Join('\n', lines);

        void Swap(string cell, List<string> with) { var (a, c) = Find(lines, cell); lines.RemoveRange(a, c); lines.InsertRange(a, with); }

        // a board on its line models beside a solved package: its chips as a solve has them, no better than the strip they stand on, their lands on the ground's side
        void Lands()
        {
            var (a, c) = Find(lines, board!);
            var old = lines.GetRange(a, c);
            var grounded = old.Select(Read).OfType<Item>().Where(i => i.Type == "VIAGND").Select(i => i.Nets[0]).ToHashSet(StringComparer.Ordinal);
            Swap(board!, [.. old.SelectMany(l =>
            {
                if (Read(l) is not { Type: "SRLC" } i || Regex.Match(i.Rest, @"Footprint=smt:(\d+)") is not { Success: true } size) return new[] { l };
                double least = PaBoard.Strip(size.Groups[1].Value, plan!.BoardHeight) + (grounded.Contains(i.Nets[1]) ? PaBoard.FarLand : 0);
                string rest = Regex.Replace(i.Rest, @"(?<= L=)[\d.Ee+-]+(?=\s|$)", v => Math.Max(least, double.Parse(v.Value, CultureInfo.InvariantCulture)).ToString("G6", CultureInfo.InvariantCulture));
                return [(i with { Rest = rest }).ToString(), .. i.Nets.Where(n => !grounded.Contains(n)).Select((n, k) => FormattableString.Invariant($"  C:CL{i.Name}{k + 1} {n} 0 C={PaBoard.Land(size.Groups[1].Value):G4}"))];
            })]);
        }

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
            var beside = new List<string>();
            foreach (var (name, (path, ports)) in blocks)
            {
                // a side's own ports are its cell's pins, in their order: the board's it has, then the leads'
                string[] mine = to is not null ? own : name == "EMS" ? BothPins() : [.. SidePins(items, own, xp, pins, input: name == "EMI")];
                string[] nets = [.. ports.Select((p, i) => to?[i] ?? (Numbered(p) is { } k ? mine[k - 1] : chips.ContainsKey(p) ? "at_" + p.ToLowerInvariant()
                    : throw new ArgumentException($"The 3D result has a port {p} that the board has no part for. Place the design and run 3D EM again.")))];
                if (modelled is null) { cell.Add(Block(name, nets, path)); continue; }
                var line = modelled[name switch { "EMI" => "input", "EMO" => "output", _ => "whole" }];
                beside.Add(line.Cell);
                cell.Add($"  {line.Name}:{name}L {string.Join(" ", nets)}");
                cell.Add(Block(name, nets, line.Beside));
            }
            // the two sides in one: the board's own pins, then the leads of the input and those of the output
            string[] BothPins()
            {
                string[] fed = [.. SidePins(items, own, xp, pins, true)], rest = [.. SidePins(items, own, xp, pins, false)];
                int leadsIn = pins.Count(p => p.StartsWith("IN", StringComparison.Ordinal)), n1 = fed.Length - leadsIn, n2 = rest.Length - (pins.Length - leadsIn);
                return [.. own.Where(p => fed.Take(n1).Contains(p) || rest.Take(n2).Contains(p)), .. fed.Skip(n1), .. rest.Skip(n2)];
            }
            cell.Add(on(xp).ToString());
            // a gap port is the board with the part's pads open, so the part goes from its port to ground
            cell.AddRange(chips.Values.Select(i => (i with { Nets = ["at_" + i.Name.ToLowerInvariant(), "0"], Rest = Bare(i.Rest, items.Any(v => v.Type == "VIAGND" && v.Nets[0] == i.Nets[1])) }).ToString()));
            cell.Add($"end {board}");
            Swap(board!, cell);
            lines.InsertRange(Find(lines, board!).At, beside.SelectMany(b => b.TrimEnd().Split('\n')));
        }

        // a chip's own inductance, beside the strip its port is: none is left of a typical mounted figure
        string Bare(string rest, bool grounded)
        {
            string bare = Regex.Replace(rest, @"\s+Footprint=\S+", "");
            double strip = plan is { BoardHeight: > 0 } && Regex.Match(rest, @"Footprint=smt:(\d+)") is { Success: true } m ? PaBoard.Strip(m.Groups[1].Value, plan.BoardHeight) + (grounded ? PaBoard.FarLand : 0) : 0;
            return strip == 0 ? bare : Regex.Replace(bare, @"(?<= L=)[\d.Ee+-]+(?=\s|$)", l => Math.Max(0, double.Parse(l.Value, CultureInfo.InvariantCulture) - strip).ToString("G6", CultureInfo.InvariantCulture));
        }

        // by real and imaginary part: between 0 Hz and the first point a spline through magnitude and phase gives out power, 1.006 at 10 MHz, and the baseband impedance is wrong
        static string Block(string name, IEnumerable<string> nets, string file) { string[] n = [.. nets]; return $"  SnP:{name} {string.Join(" ", n)} NumPorts={n.Length} File=\"{file}\" InterpDomain=\"RI\""; }
    }

    private static int? Numbered(string port) => port.Length > 1 && port[0] == 'P' && int.TryParse(port[1..], out int k) ? k : null;

    /// <summary>A half board on its line models as a cell with the ports its solve has, <paramref name="ports"/>: each chip part is out, and across its gap is a port to
    /// ground behind the strip and the lands it stands on.</summary>
    /// <param name="side">The half's own cell, as <see cref="Sides"/> makes it.</param>
    public static string Modelled(PlacedCell side, IReadOnlyList<string> ports, EmPlan plan, string name)
    {
        var lines = side.Cnl.Split('\n').ToList();
        var (at, count) = Find(lines, side.Name);
        string[] own = Pins(lines[at]);
        var grounded = lines.GetRange(at, count).Select(Read).OfType<Item>().Where(i => i.Type == "VIAGND").Select(i => i.Nets[0]).ToHashSet(StringComparer.Ordinal);
        var cell = new StringBuilder($"define {name} ({string.Join(" ", ports.Select(p => Numbered(p) is { } k ? own[k - 1] : "at_" + p.ToLowerInvariant()))})\n");
        Strips(cell, lines.GetRange(at + 1, count - 2), grounded, plan);
        return cell.Append($"end {name}\n").ToString();
    }

    /// <summary>A package's metal on its models, leads, lines and bond wires, as a cell of its own: its dies and capacitors are out, and each of their pads is a port, named as a solve
    /// names it (<c>XM1.D</c>), after the pins (<c>P1</c>). Null where two parts stand on one net, which a cell cannot have as two ports.</summary>
    public static (string Cell, IReadOnlyList<string> Ports, IReadOnlyList<string> Nets)? Metal(string bench, string product, string name)
    {
        var lines = bench.Split('\n').ToList();
        var defined = lines.Select(l => Define().Match(l)).Where(m => m.Success).GroupBy(m => m.Groups[1].Value).ToDictionary(g => g.Key, g => g.First().Groups[2].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        var (at, count) = Find(lines, product);
        var inner = lines.GetRange(at, count);
        string[] pins = Pins(inner[0]);
        bool Part(string l) => Read(l) is { } i && defined.ContainsKey(i.Type) && !(Find(lines, i.Type) is var (a, c) && lines.GetRange(a, c).Select(Read).OfType<Item>().ToList() is { Count: > 0 } own && own.All(o => o.Type == "MLIN"));
        // the line between the dies stays, as metal, and has its two pads as ports too: that is where the wires to it end
        var pads = inner.Select(Read).OfType<Item>().Where(p => defined.ContainsKey(p.Type)).SelectMany(p => defined[p.Type].Zip(p.Nets).Where(q => q.Second != "0").Select(q => (Port: $"{p.Name}.{q.First}", Net: q.Second))).ToList();
        string[] nets = [.. pins, .. pads.Select(p => p.Net)];
        if (nets.Distinct(StringComparer.Ordinal).Count() != nets.Length) return null;
        return ($"define {name} ({string.Join(" ", nets)})\n{string.Join('\n', inner.Skip(1).Take(count - 2).Where(l => !Part(l)))}\nend {name}\n", [.. pins.Select((_, k) => $"P{k + 1}"), .. pads.Select(p => p.Port)], nets);
    }

    /// <summary>The definitions in <paramref name="bench"/> of the cells <paramref name="cell"/> uses and does not define, as the line between two dies is one: before it, the text runs without the bench.</summary>
    public static string Uses(string bench, string cell)
    {
        var lines = bench.Split('\n').ToList();
        var here = cell.Split('\n').Select(l => Define().Match(l)).Where(m => m.Success).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        var there = lines.Select(l => Define().Match(l)).Where(m => m.Success).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        var text = new StringBuilder();
        foreach (string type in cell.Split('\n').Select(Read).OfType<Item>().Select(i => i.Type).Distinct())
            if (there.Contains(type) && here.Add(type) && Find(lines, type) is var (at, count)) text.Append(string.Join('\n', lines.GetRange(at, count))).Append('\n');
        return text.ToString();
    }

    /// <summary>The bench with the package's metal, its models as they are, taken into a cell of its own (<see cref="Metal"/>) as the instance <c>EMP</c>, so that its loops can be <see cref="Resized"/>:
    /// the same circuit. With the cell's ports; null where the metal is no cell.</summary>
    public static (string Bench, string Cell, IReadOnlyList<string> Ports)? Apart(string bench, string product, string name)
    {
        if (Metal(bench, product, name) is not { } metal) return null;
        var lines = bench.Split('\n').ToList();
        var (at, count) = Find(lines, product);
        var inside = metal.Cell.Split('\n').ToHashSet(StringComparer.Ordinal);
        string[] parts = [.. lines.GetRange(at + 1, count - 2).Where(l => !inside.Contains(l))];
        // a parameter is read on both sides
        string[] own = [.. lines.GetRange(at + 1, count - 2).Where(l => l.TrimStart().StartsWith("parameters ", StringComparison.Ordinal))];
        lines.RemoveRange(at + 1, count - 2);
        lines.InsertRange(at + 1, [.. own, .. parts, $"  {name}:EMP {string.Join(" ", metal.Nets)}"]);
        lines.Insert(at, metal.Cell);
        return (string.Join('\n', lines), metal.Cell, metal.Ports);
    }

    /// <summary>The ports a view of the package, or with <paramref name="board"/> of both in one, has to have for the bench and does not: the pins, the chips on the board, every pad of a part.</summary>
    public static IReadOnlyList<string> Missing(string bench, string product, string? board, IReadOnlyCollection<string> ports)
    {
        var lines = bench.Split('\n').ToList();
        var defined = lines.Select(l => Define().Match(l)).Where(m => m.Success).GroupBy(m => m.Groups[1].Value).ToDictionary(g => g.Key, g => g.First().Groups[2].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        bool Line(string type) => Find(lines, type) is var (a, c) && lines.GetRange(a, c).Select(Read).OfType<Item>().ToList() is { Count: > 0 } own && own.All(o => o.Type == "MLIN");
        var (at, count) = Find(lines, product);
        var pads = lines.GetRange(at, count).Select(Read).OfType<Item>().Where(p => defined.ContainsKey(p.Type) && !Line(p.Type))
            .SelectMany(p => defined[p.Type].Zip(p.Nets).Where(q => q.Second != "0").Select(q => $"{(board is null ? "" : "XP/")}{p.Name}.{q.First}"));
        var pins = Pins(lines[Find(lines, board ?? product).At]).Select((_, k) => $"P{k + 1}");
        return [.. pins.Concat(board is null ? [] : Chips(bench, board)).Concat(pads).Where(p => !ports.Contains(p))];
    }

    /// <summary>Board, package and wires on their models as one cell with the ports a whole solve has, <paramref name="ports"/>: a half board's way (<see cref="Modelled"/>) for the board,
    /// the package's metal (<see cref="Metal"/>) under the instance name <c>EMP</c>. Null where the package's metal is no cell.</summary>
    public static string? ModelledWhole(string bench, string product, string board, IReadOnlyList<string> ports, EmPlan plan, string name)
    {
        if (Metal(bench, product, name + "_metal") is not { } metal) return null;
        var lines = bench.Split('\n').ToList();
        var (at, count) = Find(lines, board);
        var items = lines.GetRange(at, count).Select(Read).OfType<Item>().ToList();
        string[] own = Pins(lines[at]);
        var xp = items.First(i => i.Name == "XP");
        var grounded = items.Where(i => i.Type == "VIAGND").Select(i => i.Nets[0]).ToHashSet(StringComparer.Ordinal);
        string[] nets = [.. metal.Nets.Select((n, k) => k < xp.Nets.Length ? xp.Nets[k] : "xp_" + n)];
        string Net(string port) => Numbered(port) is { } k ? own[k - 1] : !port.StartsWith("XP/", StringComparison.Ordinal) ? "at_" + port.ToLowerInvariant()
            : metal.Ports.ToList().IndexOf(port[3..]) is >= 0 and var i ? nets[i] : throw new ArgumentException($"The 3D result has a port {port} that the design has no pad for. Place the design and run 3D EM again.");
        // a pad the solve has no port at hangs open, as it does there
        var cell = new StringBuilder(metal.Cell).Append($"define {name} ({string.Join(" ", ports.Select(Net))})\n");
        Strips(cell, lines.GetRange(at + 1, count - 2).Where(l => Read(l)?.Name != "XP"), grounded, plan);
        return cell.Append($"  {name}_metal:EMP {string.Join(" ", nets)}\nend {name}\n").ToString();
    }

    /// <summary>A board's lines with each chip part out: across its gap is a port to ground behind the strip and the lands it stands on.</summary>
    private static void Strips(StringBuilder cell, IEnumerable<string> lines, HashSet<string> grounded, EmPlan plan)
    {
        foreach (string l in lines)
        {
            if (Read(l) is not { Chip: true } i) { cell.AppendLine(l); continue; }
            string size = Regex.Match(i.Rest, @"Footprint=smt:(\d+)").Groups[1].Value, n = i.Name.ToLowerInvariant();
            double strip = PaBoard.Strip(size, plan.BoardHeight) + (grounded.Contains(i.Nets[1]) ? PaBoard.FarLand : 0);
            cell.AppendLine(FormattableString.Invariant($"  L:EMS{i.Name} {i.Nets[0]} ems_{n} L={strip:G6}"));
            cell.AppendLine($"  Transformer:EMT{i.Name} ems_{n} {i.Nets[1]} at_{n} 0 N=1");
            foreach (var (net, k) in i.Nets.Select((x, k) => (x, k)).Where(q => !grounded.Contains(q.x)))
                cell.AppendLine(FormattableString.Invariant($"  C:EMC{i.Name}{k + 1} {net} 0 C={PaBoard.Land(size):G4}"));
        }
    }

    /// <summary>What a solve has beside its line models: the network that in parallel with the models, <paramref name="model"/>, is the solve, both S on 50 ohm. At 0 Hz it is
    /// nothing, since there both are close to a short.</summary>
    public static Complex[,] Beside(Complex[,] solve, Complex[,] model)
    {
        static Complex[,] Turn(Complex[,] a, Complex[,]? b)      // (I + a)⁻¹(I − a), S to Y on 1 ohm and back
        {
            int n = a.GetLength(0);
            var (plus, minus) = (new Complex[n, n], new Complex[n, n]);
            for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) { var v = a[i, j] - (b?[i, j] ?? 0); (plus[i, j], minus[i, j]) = ((i == j ? 1 : 0) + v, (i == j ? 1 : 0) - v); }
            return InputSource.Multiply(InputSource.Inverse(plus), minus);
        }
        return Turn(Turn(solve, null), Turn(model, null));
    }

    /// <summary>One solve less another of the same ports and frequencies, both Touchstone in real and imaginary parts on 50 ohm: the network that in parallel with
    /// <paramref name="model"/> is <paramref name="solve"/>. Of two solves it is what one has beside the other, and a third less that has it taken off; at 0 Hz, where metal is a
    /// short, it is <paramref name="solve"/> itself when that is less a difference, and nothing when it is one. Null where ports or frequencies are not the same.</summary>
    public static string? Less(IEnumerable<string> solve, IEnumerable<string> model)
    {
        var (a, b) = (Matrices(solve), Matrices(model));
        if (a is null || b is null || a.Value.F.Length != b.Value.F.Length || a.Value.S[0].Length != b.Value.S[0].Length) return null;
        int n = a.Value.S[0].GetLength(0);
        var text = new StringBuilder("# Hz S RI R 50\n");
        for (int k = 0; k < a.Value.F.Length; k++)
        {
            double f = a.Value.F[k];
            if (Math.Abs(f - b.Value.F[k]) > 1e-6 * f + 1) return null;
            var (x, y) = (a.Value.S[k], b.Value.S[k]);
            Complex[,] s;
            if (f > 0) s = Beside(x, y);
            else if (Open(y)) s = x;
            else { s = new Complex[n, n]; for (int i = 0; i < n; i++) s[i, i] = 1; }
            text.Append(CultureInfo.InvariantCulture, $"{f:R}");
            for (int i = 0; i < n; i++)
            {
                for (int j = 0; j < n; j++) { var v = n == 2 ? s[j, i] : s[i, j]; text.Append(CultureInfo.InvariantCulture, $" {v.Real:G15} {v.Imaginary:G15}"); }
                if (n != 2) text.Append('\n');
            }
            if (n == 2) text.Append('\n');
        }
        return text.ToString();

        static bool Open(Complex[,] s)
        {
            for (int i = 0; i < s.GetLength(0); i++) for (int j = 0; j < s.GetLength(1); j++) if ((s[i, j] - (i == j ? 1 : 0)).Magnitude > 1e-9) return false;
            return true;
        }
    }

    /// <summary>A Touchstone file's frequencies, Hz, and matrices; null unless it is S in real and imaginary parts on 50 ohm.</summary>
    private static (double[] F, Complex[][,] S)? Matrices(IEnumerable<string> lines)
    {
        double unit = 0;
        var rows = new List<List<double>>();
        foreach (string l in lines)
        {
            string t = l.Split('!')[0].Trim();
            if (t.Length == 0) continue;
            string[] w = t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (t[0] == '#')
            {
                string[] o = [.. w.Select(x => x.ToUpperInvariant())];
                if (!o.Contains("RI") || !o.Contains("S") || o[^1] != "50") return null;
                unit = o.Contains("GHZ") ? 1e9 : o.Contains("MHZ") ? 1e6 : o.Contains("KHZ") ? 1e3 : 1;
                continue;
            }
            // a frequency makes a line's count odd
            if (w.Length % 2 == 1) rows.Add([]);
            if (rows.Count == 0) return null;
            rows[^1].AddRange(w.Select(x => double.Parse(x, CultureInfo.InvariantCulture)));
        }
        if (unit == 0 || rows.Count == 0) return null;
        int least = rows[0].Count;
        int n = (int)Math.Round(Math.Sqrt((least - 1) / 2.0));
        if (1 + 2 * n * n != least || rows.Any(r => r.Count != least)) return null;
        return ([.. rows.Select(r => r[0] * unit)], [.. rows.Select(r =>
        {
            var s = new Complex[n, n];
            for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) { int at = 1 + 2 * (i * n + j); var v = new Complex(r[at], r[at + 1]); if (n == 2) s[j, i] = v; else s[i, j] = v; }
            return s;
        })]);
    }

    /// <summary>What a joint of two open line ends, or of one and a line model, has twice, taken off: <paramref name="lead"/>, the product's own piece, as a negative inductor with
    /// half of its negative capacitance either side, and at the board's end what an open end has more of capacitance than of inductance. Not a line of negative length: an envelope
    /// run steps a line as its delay, and there is none below zero. A pi is the line to 0.01 dB here, the piece being 1 to 3 mm.</summary>
    private static IEnumerable<string> Joint(Item lead, EmPlan plan, bool both)
    {
        double Of(string key) => double.Parse(Regex.Match(lead.Rest, $@"\b{key}=(\S+) mm").Groups[1].Value, CultureInfo.InvariantCulture) * 1e-3;
        double w = Of("W");
        var (c, l) = plan.BoardHeight > 0 ? End(w, plan.BoardHeight) : (0, 0);
        int ends = both ? 2 : 1;
        double length = (both ? Of("L") + ToOpening : 0) + ends * l;
        if (!(plan.BoardHeight > 0)) { yield return (lead with { Rest = string.Create(CultureInfo.InvariantCulture, $" W={w * 1e3:0.####} mm L={-1e3 * length:0.####} mm") }).ToString(); yield break; }
        double farads = Farads(w, plan.BoardHeight, plan.BoardEr), henries = 1 / (299792458.0 * 299792458 * Farads(w, plan.BoardHeight, 1));
        yield return FormattableString.Invariant($"  L:EML{lead.Name} {lead.Nets[0]} {lead.Nets[^1]} L={-length * henries:G5}");
        yield return FormattableString.Invariant($"  C:EMC{lead.Name} {lead.Nets[0]} 0 C={-length / 2 * farads:G5}");
        yield return FormattableString.Invariant($"  C:EME{lead.Name} {lead.Nets[^1]} 0 C={-(length / 2 + ends * Math.Max(0, c - l)) * farads:G5}");
    }

    /// <summary>What a sheet port at a microstrip's open end adds to the line, as the length of line that has as much capacitance, and as much inductance, m. Read
    /// off solves of a line whole and as two halves joined, 1 to 14 heights wide on a permittivity of 3.66, within 0.03 of the height.</summary>
    internal static (double C, double L) End(double w, double h) => (h * (0.8 - 0.16 * Math.Sqrt(h / w)), h * 0.6 / (1 + w / h / 11));

    /// <summary>What each pad of the parts in the package has to the back of its die, F, by <c>cell.pin</c>: a piece of line of the pad's shape, with its open
    /// ends' share. Within a tenth of what a solve shows on pads of 0.2 to 1.6 mm on 0.1 mm.</summary>
    /// <param name="height">The die's thickness, m, and <paramref name="er"/> its permittivity.</param>
    public static IReadOnlyDictionary<string, double> Plates(IReadOnlyList<PlacedCell> cells, double height, double er)
    {
        var o = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var c in cells)
        {
            if (!c.Files.TryGetValue(c.Name + ".clay", out var text) || JsonNode.Parse(text) is not JsonObject { } clay || clay["Pins"] is not JsonArray pins) continue;
            foreach (var pin in pins.OfType<JsonObject>())
            {
                double x = (double)pin["X"]!, y = (double)pin["Y"]!;
                string layer = pin["Layer"]!.ToJsonString();
                var pad = ((JsonArray)clay["Shapes"]!).OfType<JsonObject>().FirstOrDefault(s => (string?)s["$type"] == "Rect" && s["Layer"]!.ToJsonString() == layer
                    && x >= (double)s["X1"]! && x <= (double)s["X2"]! && y >= (double)s["Y1"]! && y <= (double)s["Y2"]!);
                if (pad is null) continue;
                double w = ((double)pad["X2"]! - (double)pad["X1"]!) * 1e-9, l = ((double)pad["Y2"]! - (double)pad["Y1"]!) * 1e-9;
                o[$"{c.Name}.{(string)pin["Name"]!}"] = Farads(w, height, er) * l + Farads(l, height, er) * w - 8.8541878e-12 * er * w * l / height;
            }
        }
        return o;
    }

    /// <summary>A line's capacitance by length, F/m.</summary>
    private static double Farads(double w, double h, double er)
    {
        double u = w / h, e = (er + 1) / 2 + (er - 1) / 2 / Math.Sqrt(1 + 12 / u);
        return Math.Sqrt(e) / 299792458 / (u <= 1 ? 60 / Math.Sqrt(e) * Math.Log(8 / u + u / 4) : 120 * Math.PI / Math.Sqrt(e) / (u + 1.393 + 0.667 * Math.Log(u + 1.444)));
    }

    /// <summary>Two wire loops from one pad as a solve has them: the block's ports they run between, their inductances and what they share, H.</summary>
    public sealed record LoopPair(string Pad, string Lead, string? Chip, double Series, double Shunt, double Mutual);

    /// <summary>The bench with the solved package's, or the package models' (<see cref="Metal"/>), loop pairs <paramref name="by"/> times as long (series and shunt of each pair in turn), their coupling
    /// in proportion; a loop with no chip beside it takes one number. The change of a pair's inverse inductance matrix is three plain inductors between its three ports, any of them negative; the block itself stays as solved.</summary>
    public static string Resized(string bench, IReadOnlyList<string> ports, IReadOnlyList<LoopPair> pairs, IReadOnlyList<double> by)
    {
        var lines = bench.Split('\n').ToList();
        int at = lines.FindIndex(l => l.TrimStart().Split(' ')[0].EndsWith(":EMP", StringComparison.Ordinal));      // the solved package, or its models in a whole one
        string[] nets = lines[at].Split(' ', StringSplitOptions.RemoveEmptyEntries)[1..(ports.Count + 1)];
        string Net(string port) => nets[ports.ToList().IndexOf(port)];
        var add = new List<string>();
        // an unchanged loop is an open; the resistance keeps its loop with the block's own wires defined at DC
        void Beside(string name, string a, string b, double y) => add.Add(FormattableString.Invariant($"  L:EML{name} {Net(a)} em{name} L={(Math.Abs(y) < 1e3 ? 1e-3 : 1 / y):R}\n  R:EMR{name} em{name} {Net(b)} R=0.01"));
        for (int k = 0, j = 0; k < pairs.Count; k++)
        {
            var p = pairs[k];
            double series = by[j++];
            if (p.Chip is null) { Beside($"{k}S", p.Pad, p.Lead, (1 / series - 1) / p.Series); continue; }
            double shunt = by[j++];
            var (one, two, both) = Inverse(p.Series, p.Shunt, p.Mutual);
            var (one2, two2, both2) = Inverse(p.Series * series, p.Shunt * shunt, p.Mutual * Math.Sqrt(series * shunt));
            (one, two, both) = (one2 - one, two2 - two, both2 - both);
            Beside($"{k}S", p.Pad, p.Lead, one + both);
            Beside($"{k}P", p.Pad, p.Chip, two + both);
            Beside($"{k}X", p.Lead, p.Chip, -both);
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
    public static IReadOnlyList<PlacedCell> Placed(string name, IReadOnlyList<PlacedCell> cells, IReadOnlyDictionary<string, (string File, IReadOnlyList<string> Ports)> files,
        IReadOnlyDictionary<string, double>? plates = null, EmPlan? plan = null, bool sheets = false)
    {
        string product = cells.First(c => c.Role == "product").Name, board = name + "_board", amp = board + "amp";
        string Renamed(string text) => new[] { (product, product + "_em"), (amp, name + "_emamp"), (board, name + "_em") }
            .Aggregate(text, (t, r) => Regex.Replace(t, $@"(?m)^(define |end |  |)({Regex.Escape(r.Item1)})(?=[ :\r\n]|$)", $"$1{r.Item2}"));
        string As(string cell) => cell == amp ? name + "_emamp" : name + "_em" + cell[board.Length..];
        var made = new List<PlacedCell>();
        foreach (var c in cells.Where(c => c.Name == board || c.Name == amp || c.Name.StartsWith(board + "_", StringComparison.Ordinal)))
        {
            string cnl = Renamed(On(c.Cnl, product, board, files, plates, plan, sheets));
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
