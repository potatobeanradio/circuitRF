// The metal cover over the board: its settings, the height the 3D view has, and the check for what the space under it resonates at, with the solver the
// user prefers. A resonance is where the output can couple back to the input most; whether the amplifier then oscillates is for its stability on the solve.
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CircuitRF.PaDesign.Plugin;

internal static partial class ShieldStep
{
    /// <summary>The view the resonances are solved in is called this after the board's own.</summary>
    internal const string Suffix = "_resonances";

    private const double LightSpeed = 299792458;

    private static string F(double v, string fmt) => double.IsFinite(v) ? v.ToString(fmt, CultureInfo.InvariantCulture) : "—";

    internal static bool On(Inputs inp) => inp.Shield && inp.PcbTechnology is not null;

    /// <summary>A module's solved cells with the cover over them, where there is one.</summary>
    internal static IEnumerable<PlacedCell> OverModule(Inputs inp, Phase4 p4, IReadOnlyList<PlacedCell> cells)
    {
        if (Spec(inp, p4) is not { } s) return cells;
        string view = cells[^1].Name + ".c3d";
        return [.. cells.Take(cells.Count - 1), cells[^1] with { Files = cells[^1].Files.ToDictionary(f => f.Key, f => f.Key == view ? Shield.OverModule(f.Value, s, PaModule.Width, PaModule.Height) : f.Value) }];
    }

    /// <summary>The cover the settings describe; null with none.</summary>
    public static ShieldSpec? Spec(Inputs inp, Phase4 p4)
    {
        if (!On(inp)) return null;
        var (h, er) = Laminate.Slab(inp.PcbTechnology);
        var metals = (inp.PcbTechnology!["stackup"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        int first = metals.FindIndex(l => (string?)l["kind"] == "conductor"), last = metals.FindLastIndex(l => (string?)l["kind"] == "conductor");
        double top = first < 0 ? h : metals.GetRange(first, last - first + 1).Sum(l => (double?)l["thickness"] ?? 0);
        var layers = Laminate.Read(inp.PcbTechnology);
        static (int, int) Of(int[]? l, (int, int) or) => l is null ? or : (l[0], l[1]);
        return new ShieldSpec(inp.ShieldHeight, inp.ShieldMargin, inp.ShieldWall, inp.ShieldPitch > 0 ? inp.ShieldPitch : ShieldSpec.PitchAt(EmStep.Harmonics(p4) * p4.Spec.High, er, inp.ShieldDrill), inp.ShieldDrill)
        {
            Top = top, BoardHeight = h, Copper = Of(layers.Top, (1, 0)), Via = Of(layers.Vias.FirstOrDefault(), (7, 0)),
        };
    }

    // ── the height, which the 3D view has too ───────────────────────────────────

    [GeneratedRegex("(\"Name\":\"" + Shield.HeightVar + "\",\"Expression\":\")[^\"]*")] private static partial Regex Height();

    /// <summary>A cell's derivation without the cover's height: only the view has it, and another height there is not another drawing.</summary>
    internal static string? Keyless(string? derive) => derive is null ? null : Height().Replace(derive, "$1");

    private static string? View(JsonNode? state, string name)
        => Designer.Workspace is { } root && state?["p12"] is JsonObject placed
            ? new[] { name + "_board", PaModule.EmCell(name) }.Select(c => Path.Combine(root, (string?)placed["folder"] ?? "", c, "3d", c + ".c3d")).FirstOrDefault(File.Exists) : null;

    /// <summary>The cover's height in the placed 3D view, m; null where it has none, or has it as an expression.</summary>
    internal static double? InView(JsonNode? state, string name)
        => View(state, name) is { } file ? HeightIn(file) : null;

    private static readonly Dictionary<string, (DateTime At, double? Height)> _read = [];

    private static double? HeightIn(string file)
    {
        var at = File.GetLastWriteTimeUtc(file);
        if (_read.TryGetValue(file, out var last) && last.At == at) return last.Height;
        double? had = null;
        try
        {
            var v = (JsonNode.Parse(File.ReadAllText(file))?["Variables"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(v => (string?)v["Name"] == Shield.HeightVar);
            if (v is not null && double.TryParse((string?)v["Expression"], NumberStyles.Float, CultureInfo.InvariantCulture, out double said))
                had = said * ((string?)v["Unit"] switch { "Um" => 1e-6, "Mil" => 25.4e-6, "Inch" => 25.4e-3, "Cm" => 1e-2, _ => 1e-3 });
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException) { }
        _read[file] = (at, had);
        return had;
    }

    private static bool Same(double a, double b) => Math.Abs(a - b) < 1e-6;

    /// <summary>A height changed in the 3D view becomes the setting. With both changed the setting stands, and that is said.</summary>
    public static void Follow(Inputs inp, JsonNode? state, JsonObject set, JsonArray messages)
    {
        if (!On(inp) || InView(state, CircuitStep.Name(inp)) is not { } view || Same(view, inp.ShieldHeight)) return;
        double? placed = (double?)state?["p12"]?["shield"];
        if (placed is { } was && Same(was, view)) return;      // changed here, and not placed yet
        if (placed is not { } at || Same(at, inp.ShieldHeight))
        {
            inp.ShieldHeight = view;
            set["shieldHeight"] = view;
            messages.Add(Designer.Msg("info", $"Shield height {F(view * 1e3, "0.0##")} mm, as changed in the 3D view."));
        }
        else messages.Add(Designer.Msg("warning", $"The 3D view's shield is {F(view * 1e3, "0.0##")} mm high. Place makes it {F(inp.ShieldHeight * 1e3, "0.0##")} mm.", "shieldHeight"));
    }

    /// <summary>What keeps the placed view from being the cover the settings describe; null when it is.</summary>
    public static string? NotPlaced(Inputs inp, JsonNode? state)
    {
        if (!On(inp)) return null;
        string name = CircuitStep.Name(inp);
        // the split solve's boards have a view of their own, with the height in it once more
        string? boards = inp.EmHow != "One solve" && View(state, name) is { } file ? Path.Combine(Path.GetDirectoryName(file)!, "..", "..", Shield.BoardsCell(name), "3d", Shield.BoardsCell(name) + ".c3d") : null;
        return new[] { InView(state, name), boards is not null && File.Exists(boards) ? HeightIn(boards) : null }.Any(h => h is { } view && !Same(view, inp.ShieldHeight))
            ? "Place the design again: the shield's height has changed." : null;
    }

    /// <summary>The note that refuses a cover too low, among what the placed cells say.</summary>
    internal static string? Refusal(IEnumerable<PlacedCell> cells) => cells.SelectMany(c => c.Notes).FirstOrDefault(n => n.StartsWith(Shield.TooLow, StringComparison.Ordinal));

    /// <summary>What a split solve under the cover has, and what it leaves out.</summary>
    internal const string SplitSaid = "Two solves: what the wires couple to the boards through the shield is left out.";

    /// <summary>A comparison is marked with the cover its solves had, so no reader takes it for one without.</summary>
    internal static void Mark(Inputs inp, JsonObject em)
    {
        em.Remove("shield");
        if (On(inp)) em["shield"] = new JsonObject { ["height"] = inp.ShieldHeight, ["how"] = inp.EmHow };
    }

    /// <summary>The stability of the amplifier under the cover, on its solves: said when they are done, and kept beside them. Review runs on equations, which know no cover.</summary>
    internal static void Steady(Inputs inp, JsonNode? id, string cnl, double f0, JsonObject em, JsonArray messages)
    {
        if (!On(inp) || em["shield"] is not JsonObject shield || ReportStep.Whole(inp, id, cnl, f0, messages) is not { } whole) return;
        string said = Steady([.. whole.Select((w, i) => (inp.OnePath ? inp.BiasStates[i].Short : "peaking class " + inp.BiasStates[i].Short, w.Run.F, w.Run.Both))]);
        shield["steady"] = said;
        messages.Add(Designer.Msg(said.StartsWith("Stable", StringComparison.Ordinal) ? "info" : "warning", said));
    }

    /// <summary>That in words, from μ and μ′ over frequency at each of the gate voltages it is judged at.</summary>
    internal static string Steady(IReadOnlyList<(string Bias, double[] F, (double Load, double Source)[] Mu)> runs)
    {
        string[] weak = [.. runs.Where(r => ReportStep.Below(r.F, r.Mu).Length > 0).Select(r => $"{r.Bias}: μ {F(r.Mu.Min(m => Math.Min(m.Load, m.Source)), "0.00")}, below 1 {ReportStep.Below(r.F, r.Mu)}")];
        return weak.Length == 0 ? "Stable under the shield." : $"Not stable under the shield ({string.Join("; ", weak)}). Try a higher one.";
    }

    /// <summary>The cover the 3D results are of, in words; null without one.</summary>
    internal static string? Said(JsonNode? state) => (double?)state?["em3d"]?["shield"]?["height"] is { } h ? $"Shield: height {F(h * 1e3, "0.##")} mm" : null;

    // ── resonances ──────────────────────────────────────────────────────────────

    /// <summary>What a mode is: where it lies, how sharp it is, and the share of its energy in the air under the cover, over the output side of it, and in the board.</summary>
    internal sealed record Mode(double F, double Q, double Air, double Out, double Board);

    private static JsonArray? _solvers;
    private static string? _preferred;

    private static (string Key, string Name)? Solver(JsonNode? id, bool again, out bool other)
    {
        if (again || _solvers is null)
        {
            var said = Designer.Host?.Invoke(id, new JsonObject { ["call"] = "solvers" });
            _solvers = said?["solvers"] as JsonArray ?? [];
            _preferred = (string?)said?["preferred"];
        }
        var able = _solvers.OfType<JsonObject>().Where(s => (bool?)s["installed"] == true && (bool?)s["eigenmode"] == true).Select(s => ((string)s["key"]!, (string)s["name"]!)).ToList();
        other = false;
        if (able.Count == 0) return null;
        int i = able.FindIndex(s => s.Item1 == _preferred);
        other = i < 0 && _preferred is not null;
        // EMerge first where nothing is preferred, as a new setup starts on it
        return i >= 0 ? able[i] : able.OrderBy(s => s.Item1 == "Emerge" ? 0 : 1).First();
    }

    /// <summary>From under the band to over its second harmonic: where the output feeds the input with something to amplify.</summary>
    internal static (double From, double To) Range(Phase4 p4) => (Math.Floor(0.5 * p4.Spec.Low / 1e8) * 1e8, Math.Ceiling(2.1 * p4.Spec.High / 1e8) * 1e8);

    /// <summary>The placed view as it is solved for its resonances: no ports, wires or chips, everything else as it is, and the air over the output side as a body of
    /// its own, so a mode's energy says which side it is on.</summary>
    internal static string Resonant(string view, string solver, (double From, double To) range, double top, double split, int count, double height)
    {
        var o = JsonNode.Parse(view)!.AsObject();
        if ((o["Variables"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(v => (string?)v["Name"] == Shield.HeightVar) is { } own) (own["Expression"], own["Unit"]) = (F(height * 1e3, "0.####"), "Mm");
        o["Ports"] = new JsonArray();
        var lid = (o["Objects"] as JsonArray ?? []).OfType<JsonObject>().First(b => (string?)b["Name"] == "ShieldLid");
        double Of(string key, int k) => double.Parse((string)lid[key]![k]!["Expr"]!, CultureInfo.InvariantCulture);
        double x1 = Of("Min", 0) + Of("Size", 0), y0 = Of("Min", 1), wide = Of("Size", 1), wall = 1;
        if ((o["Variables"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(v => (string?)v["Name"] == Shield.WallVar) is { } w) wall = double.Parse((string)w["Expression"]!, CultureInfo.InvariantCulture);
        static JsonObject E(string e) => new() { ["Expr"] = e, ["Unit"] = "Mm" };
        static string N(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);
        double clear = 1e3 * top + 0.1;      // over the copper
        o["Objects"]!.AsArray().Add((JsonNode)new JsonObject
        {
            ["$type"] = "Box", ["Name"] = OutputAir, ["Material"] = "Vacuum", ["Role"] = "Air", ["Group"] = Shield.Group,
            ["Min"] = new JsonArray(E(N(split * 1e3)), E(N(y0 + wall)), E(N(clear))), ["Size"] = new JsonArray(E(N(x1 - wall - split * 1e3)), E(N(wide - 2 * wall)), E($"{Shield.HeightVar} - {N(clear - 1e3 * top)}")),
        });
        var setup = (JsonObject)((o["Setups"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault()?.DeepClone() ?? new JsonObject { ["FormatVersion"] = 1 });
        foreach (string gone in new[] { "ComponentPorts", "MeshFrequencyGHz", "EMerge", "Emerge", "Palace" }) setup.Remove(gone);
        setup["Name"] = "Resonances";
        setup["Solver3D"] = solver;
        setup["Problem3D"] = "Eigenmode";
        setup["Eigenmode"] = new JsonObject { ["Count"] = count, ["TargetGHz"] = range.From / 1e9, ["StopGHz"] = range.To / 1e9 };
        setup["BondWires"] = "None";
        // a cavity's field is smooth: elements as fine at the metal's edges as a line's loss needs would be ten times as many
        setup["EMerge"] = new JsonObject { ["Quality"] = "Draft", ["EdgeRefinement"] = 1 };
        setup["Palace"] = new JsonObject { ["Quality"] = "Draft", ["EdgeRefinement"] = 1 };
        // no port stands outside, only the openings' field: less air than a driven solve needs
        if (setup["AirBox"] is JsonObject box)
            foreach (string side in new[] { "XMin", "XMax", "YMin", "YMax" })
                if ((string?)box[side]?["Boundary"] == "Absorbing") box[side]!["PaddingUm"] = 1500;
        o["Setups"] = new JsonArray(setup);
        // the field half way up, one plot a mode
        o["FieldPlots"] = new JsonArray([.. Enumerable.Range(1, count).Select(m => (JsonNode)new JsonObject
        {
            ["Name"] = "Mode " + m, ["Setup"] = "Resonances", ["Solution"] = new JsonObject { ["Mode"] = m }, ["Quantity"] = "E", ["On"] = "ClipPlane", ["Axis"] = "Z", ["Offset"] = Math.Round((top + Math.Min(1.5e-3, height / 2)) * 1e9),
        })]);
        return o.ToJsonString();
    }

    private const string OutputAir = "OutputSide";
    private const string OfModule = "The shield stands on the board the module is put on, which is not in this design. It is solved as metal round the module, on its ground, and its resonances are that board's.";

    /// <summary>The Check resonances button.</summary>
    public static JsonObject? Act(Inputs inp, Heavy h, JsonNode? id, JsonNode? state, JsonArray messages)
    {
        JsonObject? No(string why) { messages.Add(Designer.Msg("error", why)); return null; }
        if (!On(inp)) return No("There is no shield.");
        if (ModuleStep.On(inp)) return No(OfModule);
        var p4 = Networks.Compute(inp, h, state);
        string name = CircuitStep.Name(inp);
        if (View(state, name) is not { } file || Lid(file) is not { } lid) return No("Place the design first.");
        if (NotPlaced(inp, state) is { } stale) return No(stale);
        var (solver, other) = (Solver(id, true, out bool elsewhere), elsewhere);
        var range = Range(p4);
        var said = new JsonObject { ["height"] = inp.ShieldHeight, ["from"] = range.From, ["to"] = range.To, ["key"] = Key(file) };
        if (solver is not { } by)
        {
            said["estimate"] = true;
            said["modes"] = new JsonArray([.. Estimate(lid.X1 - lid.X0 - 2 * inp.ShieldWall, lid.Y1 - lid.Y0 - 2 * inp.ShieldWall, inp, range).Select(m => (JsonNode)new JsonArray(m.F, m.Q, m.Air, m.Out, m.Board))]);
            messages.Add(Designer.Msg("info", "Palace or EMerge is not installed: an empty box's resonances, not a solve."));
            return new JsonObject { ["shield"] = said };
        }
        if (other) messages.Add(Designer.Msg("info", $"Solved with {by.Name}: the preferred solver has no resonances."));
        double top = Spec(inp, p4)!.Top;
        double split = Middle(file) ?? (lid.X0 + lid.X1) / 2;
        string view = Path.Combine(Path.GetDirectoryName(file)!, name + "_board" + Suffix + ".c3d");
        Designer.Say($"Resonances under the shield, with {by.Name}", 0.1);
        if (Solve(inp, id, by.Key, file, view, inp.ShieldHeight, range, top, split, lid, out string? wrong) is not { } solved) return No($"Resonances: {wrong}");
        var modes = solved.Modes;
        said["file"] = solved.File;
        if (solved.Short) { said["short"] = true; messages.Add(Designer.Msg("warning", "Not all of the range was searched: there may be more resonances.")); }
        said["solver"] = by.Name;
        said["modes"] = new JsonArray([.. modes.Select(m => (JsonNode)new JsonArray(m.F, m.Q, m.Air, m.Out, m.Board))]);
        if (Worst(modes, p4) is >= 0 and var worst)
        {
            Designer.Say("Drawing the field", 0.95);
            var drawn = Picture(id, view, $"{name}-resonance-{Key(file)}.png", worst);
            if ((string?)drawn["picture"] is { } got) { said["picture"] = got; said["pictured"] = worst; }
            else messages.Add(Designer.Msg("info", $"No picture of the field: {(string?)drawn["error"]}"));
        }
        return new JsonObject { ["shield"] = said };
    }

    private static JsonObject Picture(JsonNode? id, string view, string name, int mode) => Designer.Host!(id, new JsonObject
    {
        ["call"] = "picture", ["path"] = Path.GetRelativePath(Designer.Workspace!, view).Replace('\\', '/'), ["name"] = name,
        ["options"] = new JsonArray("--field", $"Mode {mode + 1}", "--tight", "--size", "1000x800"),
    });

    private static readonly HashSet<string> _drawn = [];

    /// <summary>The modes of the placed view with its cover at <paramref name="height"/>; null with why.</summary>
    private static (List<Mode> Modes, bool Short, string File)? Solve(Inputs inp, JsonNode? id, string solver, string file, string view, double height, (double From, double To) range, double top, double split,
        (double X0, double Y0, double X1, double Y1) lid, out string? why)
    {
        List<Mode> modes = [];
        string at = "";
        why = null;
        // more are asked for until the solver says the range is full
        foreach (int count in new[] { 20, 40 })
        {
            File.WriteAllText(view, Resonant(File.ReadAllText(file), solver, range, top, split, count, height));
            var reply = Designer.Host!(id, new JsonObject { ["call"] = "simulate", ["cnl"] = Path.GetRelativePath(Designer.Workspace!, view).Replace('\\', '/') });
            if ((string?)reply["result"] is not { } made) { why = (string?)reply["error"] ?? "no result"; return null; }
            modes = Read(new Npy(made));
            // Palace has the metal without loss in a search over a range
            if (solver == "Palace") modes = [.. modes.Select(m => m with { Q = 1 / (1 / m.Q + 1 / Walls(m.F, height + Laminate.Slab(inp.PcbTechnology).H, lid)) })];
            at = Path.GetRelativePath(Designer.Workspace!, made).Replace('\\', '/');
            if (!(reply["messages"] as JsonArray ?? []).OfType<JsonObject>().Any(m => ((string?)m["text"])?.Contains("raise Eigenmode.Count", StringComparison.Ordinal) == true)) return (modes, false, at);
        }
        return (modes, true, at);
    }

    private static List<Mode> Stored(JsonArray list)
        => [.. list.OfType<JsonArray>().Select(m => new Mode((double)m[0]!, (double?)m[1] ?? double.NaN, (double?)m[2] ?? double.NaN, (double?)m[3] ?? double.NaN, (double?)m[4] ?? double.NaN))];

    /// <summary>How many of the lowest resonances of the space the heights are compared by.</summary>
    private const int Compared = 5;

    /// <summary>The Compare heights button: the lowest resonances with the cover at twice and three times its height, beside those there are.</summary>
    public static JsonObject? ActHeights(Inputs inp, Heavy h, JsonNode? id, JsonNode? state, JsonArray messages)
    {
        JsonObject? No(string why) { messages.Add(Designer.Msg("error", why)); return null; }
        var p4 = Networks.Compute(inp, h, state);
        string name = CircuitStep.Name(inp);
        if (!On(inp) || View(state, name) is not { } file || Lid(file) is not { } lid || state?["shield"] is not JsonObject had || (string?)had["key"] != Key(file) || had["modes"] is not JsonArray first) return No("Check resonances first.");
        var said = (JsonObject)had.DeepClone();
        var range = Range(p4);
        var rows = new JsonArray(new JsonArray([inp.ShieldHeight, .. Stored(first).Where(OfSpace).Take(Compared).Select(m => (JsonNode?)m.F)]));
        bool estimate = (bool?)had["estimate"] == true;
        string view = Path.Combine(Path.GetDirectoryName(file)!, name + "_board_heights" + Suffix + ".c3d");
        for (int k = 2; k <= 3; k++)
        {
            double height = k * inp.ShieldHeight;
            IEnumerable<Mode> modes;
            if (estimate) modes = Estimate(lid.X1 - lid.X0 - 2 * inp.ShieldWall, lid.Y1 - lid.Y0 - 2 * inp.ShieldWall, inp, range, height);
            else
            {
                if (Solver(id, false, out _) is not { } by) return No("Palace or EMerge is not installed.");
                Designer.Say($"Resonances at {F(height * 1e3, "0.##")} mm, with {by.Name}", 0.1 + 0.4 * (k - 2));
                if (Solve(inp, id, by.Key, file, view, height, range, Spec(inp, p4)!.Top, Middle(file) ?? (lid.X0 + lid.X1) / 2, lid, out string? wrong) is not { } solved) return No($"Resonances: {wrong}");
                modes = solved.Modes;
            }
            rows.Add((JsonNode)new JsonArray([height, .. modes.Where(OfSpace).Take(Compared).Select(m => (JsonNode?)m.F)]));
        }
        said["heights"] = rows;
        return new JsonObject { ["shield"] = said };
    }

    /// <summary>The Q that copper leaves a flat box <paramref name="high"/> high at <paramref name="hz"/>: its height over the skin depth, less what the side walls take.</summary>
    private static double Walls(double hz, double high, (double X0, double Y0, double X1, double Y1) lid)
        => high / Math.Sqrt(1 / (Math.PI * hz * 4e-7 * Math.PI * 5.8e7)) / (1 + high / (lid.X1 - lid.X0) + high / (lid.Y1 - lid.Y0));

    private static List<Mode> Read(Npy npy)
    {
        double[] f = npy.Reals("f").Values, q = npy.Reals("Q").Values;
        var (share, shape) = npy.Has("Participation") ? npy.Reals("Participation") : ([], [f.Length, 0]);
        string[] where = npy.Has("Participation") ? npy.Labels("Participation") : [];
        return [.. f.Select((hz, i) =>
        {
            double Of(Func<string, bool> of) => where.Select((n, k) => of(n) ? share[i * shape[1] + k] : 0).Sum();
            bool Side(string n) => n == "Vacuum" || n == OutputAir;
            bool Open(string n) => Side(n) || n is "Air" or "air" or "background" || n.StartsWith("Background", StringComparison.OrdinalIgnoreCase);
            return new Mode(hz, q[i], where.Length == 0 ? double.NaN : Of(Open), where.Length == 0 ? double.NaN : Of(Side), where.Length == 0 ? double.NaN : 1 - Of(Open));
        })];
    }

    /// <summary>The empty box's own modes, its board as a film at the bottom of it: heights near the board's move these little. E stands from floor to lid.</summary>
    internal static IEnumerable<Mode> Estimate(double a, double b, Inputs inp, (double From, double To) range, double? height = null)
    {
        var (h, er) = Laminate.Slab(inp.PcbTechnology);
        double high = height ?? inp.ShieldHeight, inside = high + h, slow = Math.Sqrt(inside / (high + h / er));
        return Enumerable.Range(1, 9).SelectMany(m => Enumerable.Range(1, 9).Select(n => LightSpeed / 2 * Math.Sqrt(m * m / (a * a) + n * n / (b * b)) / slow))
            .Where(f => f >= range.From && f <= range.To).Order().Select(f => new Mode(f, Walls(f, inside, (0, 0, a, b)), double.NaN, double.NaN, double.NaN));
    }

    private static (double X0, double Y0, double X1, double Y1)? Lid(string file)
    {
        var lid = (JsonNode.Parse(File.ReadAllText(file))?["Objects"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(b => (string?)b["Name"] == "ShieldLid");
        if (lid is null) return null;
        double Of(string key, int k) => double.Parse((string)lid[key]![k]!["Expr"]!, CultureInfo.InvariantCulture) * 1e-3;
        return (Of("Min", 0), Of("Min", 1), Of("Min", 0) + Of("Size", 0), Of("Min", 1) + Of("Size", 1));
    }

    /// <summary>Where the output side begins: the middle between the board's ports nearest either side of the package is not known here, so the product's own middle, from the board's layout.</summary>
    private static double? Middle(string view)
    {
        string clay = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(view)!)!, "layout", Path.GetFileNameWithoutExtension(view) + ".clay");
        if (!File.Exists(clay)) return null;
        var product = (JsonNode.Parse(File.ReadAllText(clay))?["Instances"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(i => (string?)i["SchematicId"] == "XP");
        return product?["X"] is JsonValue x ? (double)x * 1e-9 : null;
    }

    private static string Key(string file) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)))[..12];

    /// <summary>What a resonance is near: the band, or the video band either side of its second harmonic. Between and below them the devices still have gain, and a low cover's
    /// resonance there can make the amplifier unstable (RESOLVED).</summary>
    internal static string Near(double f, Phase4 p4)
    {
        double wide = p4.Spec.High - p4.Spec.Low;
        return f >= p4.Spec.Low && f <= p4.Spec.High ? "in the band" : f >= 2 * p4.Spec.Low - wide && f <= 2 * p4.Spec.High + wide ? "2nd harmonic"
            : f > 0.97 * p4.Spec.Low && f < 1.03 * p4.Spec.High ? "beside the band" : f < 2 * p4.Spec.Low ? Gain : "";
    }

    private const string Gain = "chips have gain";

    /// <summary>The one to look at first: in the band, then beside it, then at the second harmonic, then the lowest.</summary>
    private static int Worst(IReadOnlyList<Mode> modes, Phase4 p4)
    {
        string[] order = ["in the band", "beside the band", "2nd harmonic", Gain, ""];
        foreach (string at in order)
            for (int i = 0; i < modes.Count; i++) if (OfSpace(modes[i]) && Near(modes[i].F, p4) == at) return i;
        return -1;
    }

    /// <summary>The page's part for the cover.</summary>
    public static void Show(Inputs inp, Phase4 p4, JsonNode? id, JsonNode? state, IReadOnlyList<PlacedCell>? cells, JsonObject ro, JsonObject enabled, JsonObject views)
    {
        ro["shieldModes"] = Designer.Table([""], [""], []);
        ro["shieldInfo"] = "";
        ro["shieldHeights"] = Designer.Table([""], [""], []);
        enabled["resonanceHeights"] = false;
        foreach (string p in new[] { "shieldHeight", "shieldMargin", "shieldWall", "shieldPitch", "shieldDrill" }) enabled[p] = On(inp);
        enabled["resonances"] = false;
        if (!On(inp)) return;
        if (ModuleStep.On(inp))
        {
            foreach (string p in new[] { "shieldPitch", "shieldDrill" }) enabled[p] = false;
            ro["shieldInfo"] = OfModule;
            return;
        }
        string name = CircuitStep.Name(inp);
        string? file = View(state, name);
        bool there = file is not null && Lid(file) is not null;
        enabled["resonances"] = there && NotPlaced(inp, state) is null;
        var info = new List<string>();
        if (cells is not null && Refusal(cells) is { } low) info.Add(low);
        else if (!there) info.Add("Place the design to draw the shield, then Check resonances.");
        else if (NotPlaced(inp, state) is { } stale) info.Add(stale);
        if (inp.EmHow != "One solve") info.Add(SplitSaid);
        if (state?["em3d"]?["shield"] is JsonObject solved && Same((double?)solved["height"] ?? 0, inp.ShieldHeight) && (string?)solved["steady"] is { } steady) info.Add(steady);
        else info.Add("Run 3D EM checks its stability under the shield.");
        if (state?["shield"] is JsonObject had && had["modes"] is JsonArray list)
        {
            var modes = Stored(list);
            bool estimate = (bool?)had["estimate"] == true, now = there && Key(file!) == (string?)had["key"];
            info.Add(!now ? "The design has changed since the resonances were checked." : estimate ? "An estimate: an empty box of this size." : $"{(string?)had["solver"]}, without wires and chips: Q is unloaded.");
            ro["shieldModes"] = Designer.Table(["Resonance", "Q", "In", "Near"], ["", "", "", ""], [.. modes.OrderBy(m => OfSpace(m) ? 0 : 1).Select(m => (string[])[Designer.Fq(m.F), F(m.Q, "0"), Where(m), OfSpace(m) ? Near(m.F, p4) : ""])]);
            enabled["resonanceHeights"] = now && modes.Count > 0;
            if (had["heights"] is JsonArray heights)
            {
                var at = heights.OfType<JsonArray>().ToList();
                ro["shieldHeights"] = Designer.Table(["Height", .. at.Select(r => F((double)r[0]! * 1e3, "0.##") + " mm")], ["", .. at.Select(_ => "")],
                    [.. Enumerable.Range(1, at.Max(r => r.Count) - 1).Select(i => (string[])[$"Resonance {i}", .. at.Select(r => i < r.Count ? Designer.Fq((double)r[i]!) : "")])]);
            }
            if ((string?)had["picture"] is { } picture && now && Designer.Staging is { } staging)
            {
                // a design opened again: the picture was the last session's, its field is still beside the results
                if (!File.Exists(Path.Combine(staging, picture)) && Designer.Host is not null && (int?)had["pictured"] is { } mode && _drawn.Add(picture))
                    Picture(id, Path.Combine(Path.GetDirectoryName(file!)!, name + "_board" + Suffix + ".c3d"), picture, mode);
                if (File.Exists(Path.Combine(staging, picture))) views["resonance"] = new JsonObject { ["file"] = picture };
            }
        }
        ro["shieldInfo"] = string.Join("\n", info);
    }

    /// <summary>Whether a resonance is the space's under the cover. A line of the board has 85 % of its energy in the board; it is open here, with no wire or chip on it, so where it resonates now
    /// says nothing about the amplifier. The space's couple to such lines and are then half in the board.</summary>
    internal static bool OfSpace(Mode m) => !double.IsFinite(m.Air) || m.Air > 0.35;

    /// <summary>Which side of the package most of a mode's air is on, or that it is a line's.</summary>
    internal static string Where(Mode m)
    {
        if (!double.IsFinite(m.Air)) return "under the shield";
        if (!OfSpace(m)) return "a line on the board";
        double side = m.Out / m.Air;
        return side > 0.7 ? "under the shield, output side" : side < 0.3 ? "under the shield, input side" : "under the shield";
    }
}
