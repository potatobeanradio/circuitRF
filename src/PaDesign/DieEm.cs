// Planar EM of a die by section (R-mm-8). A section is what is on one side of the transistor: its blocks, the lines between them and its pads, taken
// from the die's layout as it is placed, with whatever was changed in it by hand. The transistor, the capacitors and the film resistors are cut out and
// go back on ports of their own, so that they can change without another solve; a cut anywhere else than at a transistor costs as much as the mesh.
using System.Globalization;
using System.Text.Json.Nodes;

namespace CircuitRF.PaDesign;

/// <summary>One solve of a die: its key, how it is called, and the blocks whose metal is in it.</summary>
public sealed record DieSection(string Key, string Title, IReadOnlyList<string> Blocks);

/// <summary>A solved section: its Touchstone file and what each port of it is, in order.</summary>
public sealed record DieSolve(DieSection Section, string File, IReadOnlyList<string> Ports);

public static class DieEm
{
    public static readonly DieSection
        Input = new("em_in", "Input side", [PaDie.InputMatch, PaDie.GateFeed]),
        Output = new("em_out", "Output side", [PaDie.OutputMatch, PaDie.DrainFeed]),
        Whole = new("em_die", "Whole die", [PaDie.InputMatch, PaDie.GateFeed, PaDie.OutputMatch, PaDie.DrainFeed]);

    /// <summary>A die's sections: the input's side of its transistors and the output's, then the whole. A Doherty's combiner is never cut: its two drains meet in it.</summary>
    public static IReadOnlyList<DieSection> Of(DieSpec s) => !s.Two ? [Input, Output, Whole]
        : [Input with { Blocks = PaDie.Side(s, false) }, Output with { Blocks = PaDie.Side(s, true) }, Whole with { Blocks = [.. s.Blocks.Select(b => b.Block)] }];

    private static string N(double v) => v.ToString("R", CultureInfo.InvariantCulture);
    /// <summary>The nets a section's metal is on.</summary>
    private static HashSet<string> Nets(DieSpec s, DieSection e) => [.. s.Blocks.Where(b => e.Blocks.Contains(b.Block)).SelectMany(b => (string[])[b.A, b.B])];

    /// <summary>Whether a part is left out of the metal and put back in the circuit.</summary>
    public static bool Cut(DiePart p) => p.Type is "MIMCAP" or "TFR";

    /// <summary>The parts cut out of a section, each with its place in the die's layout.</summary>
    public static IReadOnlyList<(string Path, DiePart Part)> Cuts(DieSpec s, DieSection e) =>
        [.. e.Blocks.Where(s.On).SelectMany(b => PaDie.Parts(s, b).Where(Cut).Select(p => ($"X_{s.Of(b).Tail}/{p.Name}", p)))];

    /// <summary>The section's layout, from the die's own as it is now: the other side's blocks, lines and pads taken out, and a port on each pad left.
    /// What is under neither side by its name is judged by what it touches, and is in both where that does not say.</summary>
    public static JsonObject Layout(JsonObject die, DieSpec s, DieSection e)
    {
        var made = (JsonObject)die.DeepClone();
        var mine = Nets(s, e);
        string[] all = [.. s.Blocks.SelectMany(b => (string[])[b.A, b.B]).Distinct()];
        var pads = s.Pads.SelectMany((p, k) => PaDie.PadParts(s, k).Select(q => (q.Name, p.Net))).Concat((s.Ways?.Lines ?? []).Select(w => (w.Name, w.Net))).ToDictionary(q => q.Name, q => q.Net);
        bool whole = e.Key == Whole.Key;

        bool Keep(string? id) => whole || id is null || (id.StartsWith("X_", StringComparison.Ordinal) && s.Blocks.FirstOrDefault(b => "X_" + b.Tail == id)?.Block is { } block ? e.Blocks.Contains(block)
            : !pads.TryGetValue(id, out string? net) || mine.Contains(net));
        var instances = (JsonArray)made["Instances"]!;
        foreach (var i in instances.OfType<JsonObject>().Where(i => !Keep((string?)i["SchematicId"])).ToList()) instances.Remove(i);

        // a line the design drew says its net; one drawn or redrawn by hand has that of the lines it touches
        var shapes = (JsonArray)made["Shapes"]!;
        var rows = shapes.OfType<JsonObject>().Select(q => (Shape: q, Net: (string?)q["Generated"] is { } tag && tag.StartsWith("placed:", StringComparison.Ordinal) ? tag[7..].Split('.')[0] : null,
            Layer: q["Layer"]?.ToJsonString() ?? "", Box: Box(q))).ToList();
        var pins = (made["Pins"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        for (bool more = true; more;)
        {
            more = false;
            for (int k = 0; k < rows.Count; k++)
                if (rows[k].Net is null && rows[k].Box is { } b
                    && (rows.Where(o => o.Net is not null && o.Layer == rows[k].Layer && o.Box is { } a && Touch(a, b)).Select(o => o.Net).FirstOrDefault()
                        ?? pins.Where(p => p["Layer"]?.ToJsonString() == rows[k].Layer && Touch(b, (L(p, "X"), L(p, "Y"), L(p, "X"), L(p, "Y")))).Select(p => (string?)p["Name"]).FirstOrDefault()) is { } net)
                { rows[k] = rows[k] with { Net = net }; more = true; }
        }
        if (!whole) foreach (var (shape, net, _, _) in rows) if (net is not null && all.Contains(net) && !mine.Contains(net)) shapes.Remove(shape);

        foreach (var p in pins.Where(p => mine.Contains((string)p["Name"]!)))
        {
            long half = L(p, "WidthDbu") / 2;
            int turn = (int)Math.Round(((double?)p["OutwardDeg"] ?? 0) / 90) * 90 % 360;
            var (dx, dy) = turn switch { 0 => (1, 0), 90 => (0, 1), 180 => (-1, 0), _ => (0, -1) };
            shapes.Add(new JsonObject
            {
                ["$type"] = "Label", ["X"] = L(p, "X") + dx * half, ["Y"] = L(p, "Y") + dy * half, ["Text"] = (string)p["Name"]!, ["Height"] = Math.Max(1, half / 2), ["Rotation"] = "R0", ["IsPort"] = true,
                ["PortDirection"] = $"R{(turn + 180) % 360}", ["PortUseEdgeWidth"] = true, ["PortUncalibrated"] = true, ["PortLayer"] = p["Layer"]!.DeepClone(), ["Layer"] = p["Layer"]!.DeepClone(),
            });
        }
        return made;
    }

    private static long L(JsonObject o, string name) => (long)Math.Round((double?)o[name] ?? 0);
    private static bool Touch((long X1, long Y1, long X2, long Y2) a, (long X1, long Y1, long X2, long Y2) b) => a.X1 <= b.X2 && b.X1 <= a.X2 && a.Y1 <= b.Y2 && b.Y1 <= a.Y2;

    /// <summary>A shape's bounding box, from whichever way it states its corners.</summary>
    private static (long X1, long Y1, long X2, long Y2)? Box(JsonObject q)
    {
        if (q["X1"] is not null && q["X2"] is not null) return (Math.Min(L(q, "X1"), L(q, "X2")), Math.Min(L(q, "Y1"), L(q, "Y2")), Math.Max(L(q, "X1"), L(q, "X2")), Math.Max(L(q, "Y1"), L(q, "Y2")));
        List<(long X, long Y)> at = [];
        void Walk(JsonNode? n)
        {
            if (n is JsonObject o) { if (o["X"] is JsonValue && o["Y"] is JsonValue) at.Add((L(o, "X"), L(o, "Y"))); foreach (var (_, v) in o) Walk(v); }
            else if (n is JsonArray a) { if (a.Count == 2 && a[0] is JsonValue x && a[1] is JsonValue y && x.TryGetValue(out double vx) && y.TryGetValue(out double vy)) at.Add(((long)vx, (long)vy)); else foreach (var v in a) Walk(v); }
        }
        Walk(q);
        long half = L(q, "Width") / 2;
        return at.Count == 0 ? null : (at.Min(p => p.X) - half, at.Min(p => p.Y) - half, at.Max(p => p.X) + half, at.Max(p => p.Y) + half);
    }

    /// <summary>The highest frequency the ground vias are solved at, Hz: a via longer than a twentieth of a wavelength is refused.</summary>
    public static double Top(double height, double er) => 0.95 * 299792458 / (20 * height * Math.Sqrt(er));

    /// <summary>The highest harmonic, up to <paramref name="most"/>, whose whole band is under <paramref name="top"/>; the first at least.</summary>
    public static int Harmonics(double high, double top, int most = 6) => Math.Clamp((int)(top / high), 1, most);

    /// <summary>What a section is solved at: 0 Hz for the bias, the low end the stability check needs, the band, and its harmonics. The whole die goes to the third
    /// harmonic: its mesh follows the highest frequency, and to the sixth it takes more memory than most computers have.</summary>
    public static IReadOnlyList<(double Low, double High, int Points)> Sweeps(DieSection e, double low, double high, double top)
    {
        if (e.Key == Whole.Key) return [(0, 0, 1), (low / 20, low / 3, 2), (low, high, 3), .. Enumerable.Range(2, Harmonics(high, top, 3) - 1).Select(h => (h * low, h * high, 2))];
        List<(double, double, int)> at = [(0, 0, 1), (low / 20, low / 3, 2), (low, high, 5)];
        for (int h = 2; h <= Harmonics(high, top); h++) at.Add(h <= 3 ? (h * low, h * high, 5 - h) : (h * (low + high) / 2, h * (low + high) / 2, 1));
        return at;
    }

    /// <summary>The section's EM setup. <paramref name="final"/> resolves the current at the metal's edges.</summary>
    public static JsonObject Setup(string name, string layout, IEnumerable<string> cuts, IReadOnlyList<(double Low, double High, int Points)> sweeps, bool final)
    {
        static JsonObject Sweep((double Low, double High, int Points) q) => new()
        {
            ["StartExpr"] = N(Math.Round(q.Low / 1e9, 6)), ["StopExpr"] = N(Math.Round(q.High / 1e9, 6)), ["StepExpr"] = "", ["NumPoints"] = q.Points, ["Mode"] = "PointCount", ["Kind"] = "Linear",
            ["StartUnit"] = "GHz", ["StopUnit"] = "GHz", ["StepUnit"] = "Hz",
        };
        return new JsonObject
        {
            ["FormatVersion"] = 1, ["Name"] = name, ["LayoutRef"] = layout, ["Frequency"] = Sweep(sweeps[0]), ["AdditionalFrequencies"] = new JsonArray([.. sweeps.Skip(1).Select(q => (JsonNode)Sweep(q))]),
            ["Port1Z0Real"] = 50, ["Port2Z0Real"] = 50, ["DispersionCorrection"] = true, ["AdaptiveSampling"] = false, ["ConductorThicknessCorrection"] = true, ["CreateSnpSchematic"] = false,
            ["AnalysisKind"] = "Planar", ["AutoThickMetal"] = true,
            ["PlanarMesh"] = new JsonObject { ["Auto"] = true, ["CellsPerWavelength"] = 20, ["EdgeMesh"] = final, ["EdgeCells"] = final ? 1 : 3, ["MinCellsAcrossConductor"] = 2 },
            ["ComponentPorts"] = new JsonArray([.. cuts.Select(c => (JsonNode)c)]),
        };
    }

    /// <summary>The memory a solve of thick metal reaches, bytes: four matrices of 16 bytes an entry at once and more, as measured from 4,000 to 11,500 unknowns.</summary>
    public static double Peak(double unknowns) => 75 * unknowns * unknowns;

    /// <summary>What each port of a solved file is, in order, from its header.</summary>
    public static IReadOnlyList<string> Ports(IEnumerable<string> lines) =>
        [.. lines.TakeWhile(l => l.StartsWith('!')).Where(l => l.StartsWith("! Port[", StringComparison.Ordinal)).Select(l => l[(l.IndexOf('=') + 1)..].Trim())];

    /// <summary>A solved section in a circuit: the metal, and every part cut out of it at the values it has in <paramref name="s"/>. <paramref name="net"/> names the
    /// node of a port that is not a cut part's (a pad's net, <c>Q1.1</c> a gate and <c>Q1.2</c> a drain); <paramref name="tag"/> ends the names of the rest.</summary>
    internal static string Rows(DieSpec s, DieSolve e, Func<string, string> net, string tag = "")
    {
        var cuts = Cuts(s, e.Section).ToDictionary(c => c.Path, c => c.Part);
        string Node(string port) => port.LastIndexOf('.') is > 0 and var dot && cuts.ContainsKey(port[..dot]) ? "e_" + port.Replace('/', '_').Replace('.', '_') + tag : net(port);
        string rows = $"  SnP:E_{e.Section.Key}{tag} {string.Join(" ", e.Ports.Select(Node))} NumPorts={e.Ports.Count} File=\"{e.File}\" InterpDomain=\"RI\"\n";
        foreach (var (path, part) in cuts)
            rows += PaDie.Row(s, part with { Name = $"{part.Name}_{path[2..path.IndexOf('/')]}{tag}", Nets = $"{Node(path + ".1")} {Node(path + ".2")}" });
        return rows;
    }

    /// <summary>What the metal of a die is made from: every value of it that is not a cut part's, so that a solve outlives a change of a capacitor.</summary>
    public static string Metal(DieSpec s, DieSection e, FloorSpec floor) => string.Join("|",
        [.. e.Blocks.Select(b => !s.On(b) ? "off" : string.Join(";", PaDie.Parts(s, b).Where(p => !Cut(p)).Select(p => p.Name + string.Concat(p.Values.Select(v => $" {v.Key}{v.Value:0.###E0}"))))),
         floor.Arrangement, .. e.Blocks.Select(b => floor.Moved.GetValueOrDefault(b).ToString() + floor.Turned.GetValueOrDefault(b)),
         .. s.Pads.Where(p => Nets(s, e).Contains(p.Net)).Select(p => p.ToString() + (p.Probe && s.PadPitch != DieFloor.Pitch ? $" {s.PadPitch * 1e6:0.#}" : ""))]);
}
