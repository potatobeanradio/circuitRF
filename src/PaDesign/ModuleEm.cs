using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CircuitRF.PaDesign;

/// <summary>What of a module's laminate a 3D solve has: the metal the parts stand on, its dielectric, the first ground, what fills the opening of it, and the
/// ground below that. Thicknesses in m, conductivity in S/m.</summary>
public sealed record ModuleSlab(double Metal, double Height, double Er, double TanD, double Ground, double Fill, double FillEr, double FillTanD, double Floor, double Sigma);

/// <summary>
/// The module's metal solved in 3D, in one problem with a port at every die pad, chip part and pin: laminate, bond wires and what they have to each other.
///
/// What carries no signal is not in it. All between the first ground and the lowest is one block of copper, open only under the wide lines; nothing below
/// the lowest ground is solved, and the bias ways on the inner metal, which lie between grounds, stay circuit models. The metal under a die, the bars in it
/// and the ground they reach are one block too, and a ground via is a square post.
/// </summary>
public static partial class PaModule
{
    /// <summary>The cell that is solved, and its dies' cells.</summary>
    public static string EmCell(string name) => name + "_emmod";
    private static string EmDie(string name, string part) => $"{name}_emmod_{part}";

    /// <summary>The port on the splitter's trunk, between the stages: the final alone is driven there, and the line-up has it open.</summary>
    private const string Between = "sin";
    /// <summary>The square post with the area of the ground via's hole, half its side, mm, and half the land on it.</summary>
    private const double Post = 0.033, PostLand = 0.075;

    [GeneratedRegex(@"^  (\w+):(\S+) (.*)$")] private static partial Regex Part();
    [GeneratedRegex(@" Footprint=smt:(\w+)@\w")] private static partial Regex Foot();
    [GeneratedRegex(@"(?<= L=)(\S+)")] private static partial Regex Own();
    [GeneratedRegex(@"(?m)^  (C\w+|L\w+|R\w+)=\S+$")] private static partial Regex ChipValue();

    private static bool Metal(string type) => type is "MLIN" or "MMITER" or "MTEE" or "VIAGND" or "wBond";

    /// <summary>The inductance of the strip between a chip's pads' middles, which its port has as well as its own figure, H.</summary>
    internal static double Strip(string size, double height)
    {
        double u = size switch { "01005" => 0.18e-3, "0201" => 0.29e-3, _ => 0.51e-3 } / height;
        return (u <= 1 ? 60 * Math.Log(8 / u + u / 4) : 120 * Math.PI / (u + 1.393 + 0.667 * Math.Log(u + 1.444))) / 299792458 * 2 * Chip(size).Half;
    }

    // ── what is solved ──────────────────────────────────────────────────────────

    /// <summary>The cells of the solve: the dies as they are drawn, without what has no part in it, and the module's metal with its 3D view.</summary>
    /// <param name="slab">The laminate; <paramref name="dieEr"/> the dies' body.</param>
    /// <param name="stop">The sweep's top, Hz.</param>
    /// <param name="edge">The elements at metal, m.</param>
    public static IReadOnlyList<PlacedCell> EmCells(ModuleSpec s, ModuleSlab slab, double dieEr, double stop, double edge, string wires = "Row")
    {
        string nm = s.Place.Name, name = EmCell(nm);
        var cells = Dies(s).Concat(Traps(s)).ToList();
        Sheet a = null!;
        var product = Product(s, cells, true, [], q => a = q);
        var made = new List<PlacedCell>();
        string Renamed(string text) => cells.Aggregate(text, (t, c) => t.Replace(c.Name, EmDie(nm, c.Name[(nm.Length + 1)..]), StringComparison.Ordinal));
        foreach (var c in cells)
            made.Add(new PlacedCell(Renamed(c.Name), "emdie", Renamed(c.Cnl), c.Values) { Arrange = c.Arrange, Files = c.Files.ToDictionary(f => Renamed(f.Key), f => f.Value) });

        // the metal and the parts on it; the chips' values are no geometry, so they are left at one value
        var lines = product.Cnl.Split('\n').ToList();
        int at = lines.FindIndex(l => l.StartsWith($"define {product.Name} (", StringComparison.Ordinal));
        var parts = lines.Skip(at).Select(l => Part().Match(l)).Where(m => m.Success && m.Groups[1].Value is not ("VIA" or "VIAGND")).ToList();
        var ways = lines.Skip(at).Select(l => Part().Match(l)).Where(m => m.Success && m.Groups[1].Value == "VIA" && m.Value.Contains($"FromLayer=\"{s.Board.Top}\"", StringComparison.Ordinal)).ToList();
        var body = new StringBuilder(string.Concat(made.Select(c => c.Cnl)));
        // the cell's own ports: one where a single part ends; the 3D view has them all
        body.AppendLine($"define {name} ({string.Join(" ", ways.Select(m => m.Groups[3].Value.Split(' ')[0]).Where(n => parts.Count(q => q.Groups[3].Value.Split(' ').Contains(n)) == 1))})");
        foreach (string l in lines.Skip(at + 1).TakeWhile(l => !Part().IsMatch(l)))
            body.AppendLine(ChipValue().Replace(l, "  $1=1e-12"));
        // a line's ground is a matter of its circuit model, and here it is what is under it
        foreach (var m in parts) body.AppendLine(Renamed(Regex.Replace(m.Value.TrimEnd(), " GroundReference=\"[^\"]*\"", "")));
        body.AppendLine($"end {name}");
        var used = parts.Select(m => m.Groups[2].Value).ToHashSet(StringComparer.Ordinal);
        string[] place = [.. a.Place.Where(p => used.Contains(p[..p.IndexOf('=')]))];
        string[] chips = [.. parts.Where(m => Foot().IsMatch(m.Value)).Select(m => m.Groups[2].Value)];

        made.Add(new PlacedCell(name, "em", body.ToString(), new Dictionary<string, string>())
        {
            Derive = new JsonObject { ["frame"] = "layout", ["place"] = new JsonArray([.. place.Select(q => (JsonNode)q)]) }.ToJsonString(),
            Files = new Dictionary<string, string> { [name + ".clay"] = EmArtwork(s, a, ways), [name + ".c3d"] = EmView(s, slab, dieEr, a, ways, cells, chips, stop, edge, wires) },
        });
        return made;
    }

    private static (double X, double Y, double Turn) Pose(Sheet a, string part)
    {
        string pose = a.Place.First(p => p.StartsWith(part + "=", StringComparison.Ordinal));
        double[] v = [.. pose[(pose.IndexOf('=') + 1)..].Split(',').Select(q => double.Parse(q.Replace("mm", "", StringComparison.Ordinal), CultureInfo.InvariantCulture))];
        return (v[0], v[1], v[2]);
    }

    private static double PadOf(Match via) => Regex.Match(via.Value, @" Pad=([\d.]+) mm") is { Success: true } m ? double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0.15;

    private static bool In(double x, double y, IEnumerable<(double X0, double Y0, double X1, double Y1)> of) => of.Any(q => x > q.X0 && x < q.X1 && y > q.Y0 && y < q.Y1);

    /// <summary>The metal of the solve before its lines and parts stand on it.</summary>
    private static string EmArtwork(ModuleSpec s, Sheet a, IReadOnlyList<Match> ways)
    {
        static JsonObject L(int[] k) => new() { ["Layer"] = k[0], ["Datatype"] = k[1] };
        static JsonArray Ring((double X, double Y)[] r) => new([.. r.SelectMany(q => new[] { Nm(q.X * U), Nm(q.Y * U) }).Select(v => (JsonNode)v)]);
        int[] top = s.Board.Metals[0].Layer, wall = s.Board.Levels[1], bar = s.Board.Bars.Count > 0 ? s.Board.Bars[0] : s.Board.Levels[0];
        var shapes = new JsonArray();
        void Rect(double x0, double y0, double x1, double y1, int[] layer) =>
            shapes.Add(new JsonObject { ["$type"] = "Rect", ["X1"] = Nm(x0 * U), ["Y1"] = Nm(y0 * U), ["X2"] = Nm(x1 * U), ["Y2"] = Nm(y1 * U), ["Layer"] = L(layer) });
        double w = Width * 1e3 / 2, h = Height * 1e3 / 2;
        if (s.Board.Edge is { } edge) Rect(-w, -h, w, h, edge);
        Rect(-w, -h, w, h, s.Board.Metals[^2].Layer);
        var open = Openings(s, a);
        foreach (var piece in Plane.Of(-w, -h, w, h, open))
        {
            var shape = new JsonObject { ["$type"] = "Poly", ["Xy"] = Ring(piece.Outline), ["Layer"] = L(wall) };
            if (piece.Holes.Count > 0) shape["Holes"] = new JsonArray([.. piece.Holes.Select(q => (JsonNode)Ring(q))]);
            shapes.Add(shape);
        }
        foreach (var q in a.Metal.Where(q => q.Metal == 0)) Rect(q.X - q.W / 2, q.Y - q.H / 2, q.X + q.W / 2, q.Y + q.H / 2, top);
        foreach (var (x, y) in a.Stitches)
        {
            Rect(x - PostLand, y - PostLand, x + PostLand, y + PostLand, top);
            Rect(x - Post, y - Post, x + Post, y + Post, bar);
            if (In(x, y, open)) Rect(x - Post, y - Post, x + Post, y + Post, wall);
        }
        foreach (var via in ways)
        {
            var (x, y, _) = Pose(a, via.Groups[2].Value);
            double p = PadOf(via) / 2;
            Rect(x - p, y - p, x + p, y + p, top);
        }
        // what a die stands on: a block of the metal, its bars and the ground, and in it a strip of the top metal, which the die's face is found on. The strip
        // runs a little out of the block, or all of it would be inside another body
        for (int k = 0; k < s.Letters.Length; k++)
        {
            var (x, y, _) = Pose(a, $"X{s.Letters[k]}1");
            double dx = s.DieDepth * 1e3 / 2, dy = DieWidth(s, k) / 2, x0 = x - dx, y0 = y - dy, y1 = y + dy;
            List<double> on = [x];
            if (Trap(s, k) is { } trap)
            {
                double c = x - dx - TrapMiddle;
                on.Add(c);
                (x0, y0, y1) = (c - TrapDeep / 2, Math.Min(y0, y + trap.Y - trap.Wide / 2), Math.Max(y1, y + trap.Y + trap.Wide / 2));
            }
            Rect(x0 - 0.13, y0 - 0.08, x + dx + 0.13, y1 + 0.08, bar);
            foreach (double c in on) { double half = c == x ? 0.1 : 0.05; Rect(c - half, y0 - 0.1, c + half, y1 + 0.1, top); }
        }
        return new JsonObject { ["FormatVersion"] = 1, ["DbuPerMicron"] = 1000, ["DisplayUnit"] = "Mm", ["SnapDbu"] = 5000, ["AngleMode"] = "AnyAngle", ["Shapes"] = shapes, ["Instances"] = new JsonArray() }.ToJsonString();
    }

    /// <summary>The 3D view: the layout, a sheet at each pin and each die pad down to the metal under it, and the setup.</summary>
    private static string EmView(ModuleSpec s, ModuleSlab b, double dieEr, Sheet a, IReadOnlyList<Match> ways, IReadOnlyList<PlacedCell> cells, string[] chips, double stop, double edge, string wires)
    {
        long ground = Nm(b.Floor + b.Fill + b.Ground), under = ground + Nm(b.Height), on = under + Nm(b.Metal);
        var open = Openings(s, a);
        var ports = new JsonArray();
        void Port(string name, bool acrossY, double x, double y, double wide, long from, long to) => ports.Add(new JsonObject
        {
            ["Number"] = ports.Count + 1, ["Name"] = name, ["Kind"] = "Lumped", ["Plane"] = acrossY ? "YZ" : "XZ", ["Offset"] = Nm((acrossY ? x : y) * U),
            ["Rect"] = new JsonObject { ["Min"] = new JsonArray(Nm(((acrossY ? y : x) - wide / 2) * U), from), ["Size"] = new JsonArray(Nm(wide * U), to - from) }, ["Z0"] = "50",
        });
        var (tx, ty, turn) = Pose(a, "TI1");
        var (dx, dy) = Sheet.Way(turn);
        Port(Between, dx != 0, tx + 0.05 * dx, ty + 0.05 * dy, 0.2, ground, under);
        foreach (var via in ways)
        {
            var (x, y, _) = Pose(a, via.Groups[2].Value);
            Port(via.Groups[3].Value.Split(' ')[0], true, x, y, PadOf(via), In(x, y, open) ? Nm(b.Floor) : ground, under);
        }
        foreach (string part in a.Place.Select(p => p[..p.IndexOf('=')]).Where(p => p is "XD1" or "XM1" or "XP1" or "CTM" or "CTP"))
        {
            var (x, y, way) = Pose(a, part);
            string cell = a.Body.ToString().Split('\n').Select(l => Part().Match(l.TrimEnd('\r'))).First(m => m.Success && m.Groups[2].Value == part).Groups[1].Value;
            var made = cells.First(c => c.Name == cell);
            foreach (var pin in JsonNode.Parse(made.Files[cell + ".clay"])!["Pins"]!.AsArray())
                Port($"{part}.{(string)pin!["Name"]!}", true, x + (way > 180 ? 1 : -1) * (double)pin["Y"]! * 1e-6, y + (way > 180 ? -1 : 1) * (double)pin["X"]! * 1e-6, (double)pin["WidthDbu"]! * 1e-6, on, on + Nm(s.DieTop));
        }
        static string Ghz(double hz) => (hz / 1e9).ToString("0.######", CultureInfo.InvariantCulture);
        static JsonObject Wall(double mm, string kind) => new() { ["PaddingUm"] = mm * 1e3, ["Boundary"] = kind };
        double f0 = s.Place.Problem.Centre, step = Math.Max(0.05e9, Math.Round(f0 / 35 / 5e7) * 5e7);
        var setup = new JsonObject
        {
            ["FormatVersion"] = 1, ["Name"] = "Driven", ["Solver3D"] = "Emerge",
            ["Frequency"] = new JsonObject { ["StartExpr"] = "0", ["StopExpr"] = Ghz(Math.Ceiling(stop / step) * step), ["StepExpr"] = Ghz(step), ["Mode"] = "StepSize", ["Kind"] = "Linear", ["StartUnit"] = "GHz", ["StopUnit"] = "GHz", ["StepUnit"] = "GHz" },
            ["Port1Z0Real"] = 50, ["Port1Z0Imag"] = 0, ["Port2Z0Real"] = 50, ["Port2Z0Imag"] = 0, ["MeshFrequencyGHz"] = Math.Round(f0 / 1e9, 6),
            // as a sheet for each array they need the least memory
            ["BondWires"] = wires,
            // at 1 mm the walls took 0.4 points of the power for themselves, at 8 mm none
            ["AirBox"] = new JsonObject { ["XMin"] = Wall(8, "Absorbing"), ["XMax"] = Wall(8, "Absorbing"), ["YMin"] = Wall(8, "Absorbing"), ["YMax"] = Wall(8, "Absorbing"), ["ZMin"] = Wall(0, "Pec"), ["ZMax"] = Wall(8, "Absorbing") },
            ["ComponentPorts"] = new JsonArray([.. chips.Select(c => (JsonNode)c)]),
            // the error on so thin a laminate falls in proportion to the elements at the metal's edges, so two meshes give what neither has
            ["EMerge"] = new JsonObject { ["Quality"] = "Draft", ["EdgeRefinement"] = Math.Round(Math.Min(0.25, edge / (0.2 * 299792458 / f0 / Math.Sqrt(Math.Max(dieEr, b.Er)))), 5), ["MeshExtrapolation"] = 1.6, ["SaveFieldsGHz"] = new JsonArray() },
        };
        return new JsonObject
        {
            ["FormatVersion"] = 1, ["DbuPerMicron"] = 1000, ["DisplayUnit"] = "Mm", ["SnapDbu"] = 5000, ["Objects"] = new JsonArray(),
            ["Instances"] = new JsonArray(new JsonObject { ["Name"] = "U1", ["CellRef"] = "..", ["View"] = "Layout" }), ["Ports"] = ports, ["Setups"] = new JsonArray(setup),
        }.ToJsonString();
    }

    /// <summary>The solve's laminate as a technology: the module's own down to the lowest ground, with the block the upper grounds and the vias between them are.</summary>
    public static string EmTechnology(ModuleBoard b, ModuleSlab t)
    {
        int[] bar = b.Bars.Count > 0 ? b.Bars[0] : b.Levels[0], wall = b.Levels[1];
        string low = b.Deep, first = b.Metals[1].Name;
        // the first ground is in the block: marked a ground and not drawn, it would be a whole sheet, and close what is open under the wide lines
        return Technology("Module EM", [(b.Metals[0].Layer, b.Top), (b.Metals[1].Layer, first), (b.Metals[^2].Layer, low), (bar, "Bar"), (wall, "Ground block"), .. b.Edge is { } e ? new[] { (e, "Outline") } : []],
        [
            Conductor(b.Top, t.Metal, t.Sigma, b.Metals[0].Layer, false), Dielectric("Build-up", t.Height, t.Er, t.TanD), Conductor(first, t.Ground, t.Sigma, b.Metals[1].Layer, false),
            Dielectric("Fill", t.Fill, t.FillEr, t.FillTanD), Conductor(low, t.Floor, t.Sigma, b.Metals[^2].Layer, true), Through("Bar", b.Top, first, t.Sigma, bar), Through("Ground block", first, low, t.Sigma, wall),
        ], b.Edge);
    }

    /// <summary>The solve's dies as a technology: a body and the pads on it.</summary>
    public static string EmDieTechnology(DieLayers l, double top, double er, double tan) => Technology("Die EM", [(l.Pad, "Bond Pad"), .. l.Back is { } k ? new[] { (k, "Backside Metal") } : [], .. l.Opening is { } o ? new[] { (o, "Pad Opening") } : [], .. l.Edge is { } e ? new[] { (e, "Die Edge") } : []],
        [Conductor("Bond Pad", 3e-6, 4.1e7, l.Pad, false), Dielectric("Die", top, er, tan)], l.Edge);

    private static JsonObject Key(int[] k) => new() { ["Layer"] = k[0], ["Datatype"] = k[1] };
    private static JsonObject Entry(string kind, string name, double thick, double er, double tan, double sigma, bool ground, params int[][] drawn) => new()
    {
        ["Kind"] = kind, ["Name"] = name, ["ThicknessDbu"] = Nm(thick), ["Epsr"] = er, ["TanD"] = tan, ["Mur"] = 1, ["SigmaSm"] = sigma, ["DrawingLayers"] = new JsonArray([.. drawn.Select(k => (JsonNode)Key(k))]), ["IsGroundReference"] = ground,
    };
    private static JsonObject Conductor(string name, double thick, double sigma, int[] layer, bool ground) => Entry("Conductor", name, thick, 1, 0, sigma, ground, layer);
    private static JsonObject Dielectric(string name, double thick, double er, double tan) => Entry("Dielectric", name, thick, er, tan, 0, false);
    private static JsonObject Through(string name, string from, string to, double sigma, int[] layer)
    {
        var o = Entry("Via", name, 0, 1, 0, sigma, false, layer);
        (o["Fill"], o["SpanFromLayer"], o["SpanToLayer"]) = ("Solid", from, to);
        return o;
    }
    private static string Technology(string title, (int[] Key, string Name)[] layers, JsonNode[] stack, int[]? edge)
    {
        int z = layers.Length;
        return new JsonObject
        {
            ["FormatVersion"] = 1, ["Name"] = title, ["DefaultDisplayUnit"] = "Mm", ["DefaultSnapDbu"] = 5000, ["DefaultFlattenTolDbu"] = 100, ["DefaultLabelHeightDbu"] = 100000, ["DefaultViaPadDbu"] = 150000, ["DefaultViaDrillDbu"] = 75000,
            ["Layers"] = new JsonArray([.. layers.Select((l, i) =>
            {
                var o = new JsonObject
                {
                    ["Key"] = Key(l.Key), ["Name"] = l.Name, ["Color"] = new JsonObject { ["r"] = 90 + 60 * (i % 3), ["g"] = 180 - 50 * (i % 2), ["b"] = 60 + 45 * (i % 4), ["a"] = 255 }, ["FillOpacity"] = 0.35, ["ZOrder"] = z--, ["Purpose"] = "drawing",
                };
                if (l.Key == edge) o["Interchange"] = new JsonObject { ["GerberFileFunction"] = "Profile,NP" };
                return (JsonNode)o;
            })]),
            ["Stackup"] = new JsonObject { ["Top"] = "Open", ["Bottom"] = "Open", ["Layers"] = new JsonArray(stack) },
            ["DrcRules"] = new JsonArray(), ["MaterialLibraries"] = new JsonArray("generic-materials.cmat"),
        }.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    }

    // ── the circuit on what was solved ──────────────────────────────────────────

    /// <summary>A bench of the module, or of its final alone, with the metal in it replaced by the solve: the dies, the chips and the bias ways stay, each on its port.</summary>
    /// <param name="ports">The solve's port names in its order; <paramref name="file"/> its path as the netlist names it.</param>
    /// <param name="plates">What each die pad has to the die's back, F, by <c>cell.pin</c>: the device's model has it already, and so has the solve.</param>
    public static string OnEm(string bench, string name, string file, IReadOnlyList<string> ports, IReadOnlyDictionary<string, double> plates, double height)
    {
        var lines = bench.Split('\n').ToList();
        foreach (bool driver in new[] { true, false })
        {
            string cell = driver ? Product(name) : Final(name);
            int at = lines.FindIndex(l => l.StartsWith($"define {cell} (", StringComparison.Ordinal)), end = at < 0 ? -1 : lines.FindIndex(at, l => l.TrimEnd() == $"end {cell}");
            if (end < 0) continue;
            var parts = lines.GetRange(at, end - at).Select(l => Part().Match(l)).Where(m => m.Success).ToList();
            var made = lines.GetRange(at, end - at).TakeWhile(l => !Part().IsMatch(l)).ToList();
            var chips = new HashSet<string>(StringComparer.Ordinal);
            var nets = new HashSet<string>(StringComparer.Ordinal);
            var pads = new Dictionary<string, (string Net, double Plate)>(StringComparer.Ordinal);
            foreach (var m in parts)
            {
                string type = m.Groups[1].Value, part = m.Groups[2].Value, rest = m.Groups[3].Value;
                if (Metal(type)) continue;
                if (Foot().Match(rest) is { Success: true } foot)
                {
                    // a gap port is the metal with the part's pads open, so the part goes from its port to ground
                    chips.Add(part);
                    rest = string.Join(' ', rest.Split(' ')[2..]).Replace(foot.Value, "", StringComparison.Ordinal);
                    if (type.StartsWith("SRL", StringComparison.Ordinal)) rest = Own().Replace(rest, $"$1-{N(Strip(foot.Groups[1].Value, height))}");
                    made.Add($"  {type}:{part} at_{part.ToLowerInvariant()} 0 {rest}");
                    continue;
                }
                made.Add(m.Value);
                if (type == "VIA") { nets.Add(rest.Split(' ')[0]); continue; }
                // a cell: its pins in the order its define has them
                string[] own = lines.First(l => l.StartsWith($"define {type} (", StringComparison.Ordinal)).Split('(', ')')[1].Split(' ', StringSplitOptions.RemoveEmptyEntries), to = rest.Split(' ');
                for (int k = 0; k < own.Length; k++) pads[$"{part}.{own[k]}"] = (to[k], plates.GetValueOrDefault($"{type}.{own[k]}"));
            }
            var open = new List<string>();
            string Net(string port)
            {
                if (pads.TryGetValue(port, out var pad)) return pad.Net;
                if (chips.Contains(port)) return "at_" + port.ToLowerInvariant();
                if (port == Between && !driver) return "RF";
                if (port != Between && nets.Contains(port)) return port;
                // the driver's ports in the final alone, and the way between the stages in the line-up
                if (driver && port != Between) throw new ArgumentException($"The 3D result has a port {port} that the design has no part for. Place the design and run 3D EM again.");
                string nc = "open_" + port.Replace('.', '_').ToLowerInvariant();
                open.Add(nc);
                return nc;
            }
            string[] on = [.. ports.Select(Net)];
            if (chips.Concat(pads.Keys).FirstOrDefault(p => !ports.Contains(p)) is { } lost) throw new ArgumentException($"The 3D result has no port for {lost}. Place the design and run 3D EM again.");
            made.Add($"  SnP:EMM {string.Join(" ", on)} NumPorts={on.Length} File=\"{file}\" InterpDomain=\"RI\"");
            made.AddRange(pads.Where(p => p.Value.Plate > 0).Select(p => $"  C:EMC{p.Key.Replace(".", "", StringComparison.Ordinal)} {p.Value.Net} 0 C={N(-p.Value.Plate)}"));
            // The driver's places are bare metal in the final alone: without a load each rings at its own resonance, and an envelope run leaves for infinity there. The place of the
            // chip between the stages is on the final's input, where a load would take gain.
            made.AddRange(open.Select(n => $"  R:R{n} {n} 0 R={(driver || n == "open_cdd" ? "1e6" : "1e3")}"));
            lines.RemoveRange(at, end - at);
            lines.InsertRange(at, made);
        }
        return string.Join('\n', lines);
    }

    /// <summary>The module, its final alone and their benches on the 3D results, under names of their own.</summary>
    public static IReadOnlyList<PlacedCell> OnEmCells(string name, IReadOnlyList<PlacedCell> cells, Func<string, string> on)
    {
        var made = new List<PlacedCell>();
        foreach (string product in new[] { Product(name), Final(name) })
        {
            string Renamed(string text) => Regex.Replace(text, $@"(?m)(?<=^(define |end |  |)){Regex.Escape(product)}(?=(amp)?[ :\r\n]|(amp)?$)", product + "_em");
            foreach (var c in cells.Where(c => c.Name == product || c.Name == product + "amp" || c.Name.StartsWith(product + "_", StringComparison.Ordinal) && !c.Name.StartsWith(product + "_em", StringComparison.Ordinal)))
                made.Add(new PlacedCell(product + "_em" + c.Name[product.Length..], c.Role is "product" or "variant" ? "onem" : c.Role, Renamed(on(c.Cnl)), c.Values) { Arrange = c.Role is "product" or "variant" ? null : c.Arrange });
        }
        return made;
    }
}
