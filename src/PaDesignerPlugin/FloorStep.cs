// The floor plan of a die (form factor MMIC): the arrangement, where each block was moved to, the bond pads, and the die drawn to scale from them. What was
// changed in the layout editor is read back from the placed die, and Place keeps it.
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using CircuitRF.PaDesign;

namespace CircuitRF.PaDesign.Plugin;

internal static class FloorStep
{
    private static string F(double v, string fmt) => v.ToString(fmt, CultureInfo.InvariantCulture);
    public const string Typed = "Typed", Own = "As the arrangement", TopBottom = "Supplies top and bottom", Turned = "Mirrored";
    /// <summary>The blocks that can be moved, by the middle of their parameters' names: <c>floorInX</c>, <c>floorInY</c>, <c>floorInT</c>.</summary>
    internal static readonly (string Block, string Tag)[] Tags = [
        (PaDie.Transistor2, "Q2"), (PaDie.InputMatch, "In"), (PaDie.InputMatch2, "In2"), (PaDie.Delay, "Dl"), (PaDie.MainArm, "Arm"), (PaDie.PeakingArm, "Arm2"), (PaDie.Isolation, "Iso"),
        (PaDie.Combiner, "Comb"), (PaDie.MainShunt, "Sh"), (PaDie.OutputMatch, "Out"), (PaDie.DrainFeed, "Df"), (PaDie.GateFeed, "Gf"), (PaDie.GateFeed2, "Gf2"),
    ];
    /// <summary>What a pad is for, as the table has it, and its net.</summary>
    internal static readonly (string Word, string Net)[] Functions =
        [("RF in", "RF"), ("RF out", "OUT"), ("Drain supply", "VDD"), ("Gate supply", "VG"), ("Gate", "G"), ("Drain", "D"), ("Peaking gate supply", "VGP"), ("Peaking gate", "GP"), ("Peaking drain", "DP"), ("Main input", "SM"), ("Peaking input", "SP"), ("Ground", DiePad.Ground), ("Not connected", DiePad.Unused)];

    /// <summary>The settings of the page, for a design read from its parameters.</summary>
    public static void Read(JsonObject p, Inputs o)
    {
        o.FloorHow = Inputs.S(p, "dieArr", FloorSpec.Straight);
        foreach (var (block, tag) in Tags)
        {
            double x = Inputs.Q(p, $"floor{tag}X", 0), y = Inputs.Q(p, $"floor{tag}Y", 0);
            if (x != 0 || y != 0) o.FloorMoved[block] = (x, y);
            if (double.TryParse(Inputs.S(p, $"floor{tag}T", "0°").TrimEnd('°'), NumberStyles.Float, CultureInfo.InvariantCulture, out double t) && t != 0) o.FloorTurned[block] = t;
        }
        (o.PadSet, o.PadPitch) = (Inputs.S(p, "padSet", Own), Inputs.Q(p, "padPitch", DieFloor.Pitch));
        foreach (var r in (p["diePads"] as JsonArray ?? []).OfType<JsonObject>())
            if (Functions.FirstOrDefault(f => f.Word == Inputs.S(r, "function", "")).Net is { } net)
                o.PadRows.Add(new(net, Inputs.S(r, "side", "left"), double.TryParse(Inputs.S(r, "along", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out double at) ? at * 1e-6 : null,
                    Math.Clamp(Inputs.R(r, "size", 100), 20, 500) * 1e-6, Inputs.S(r, "probe", "No") == "Yes") { In = Math.Max(0, Inputs.R(r, "in", 0)) * 1e-6 });
    }

    /// <summary>The pads of a die as the page has them.</summary>
    internal static IReadOnlyList<DiePad> Pads(Inputs inp, DieSpec s) => inp.PadSet == Typed && inp.PadRows.Count > 0 ? inp.PadRows
        : FloorSpec.Ready(inp.PadSet switch { TopBottom => FloorSpec.Straight, Turned => FloorSpec.Mirrored, _ => inp.FloorHow }, PaDie.Pins(s), s.Two, s.Output != DieMatch.Lumped);

    /// <summary>The die laid out as the page has it, or in another arrangement with nothing moved.</summary>
    internal static DieFloor Of(Inputs inp, DieSpec s, JsonNode? id, string? how = null, IReadOnlyDictionary<string, (double, double)>? moved = null)
    {
        var parts = DieStep.Drawn(inp, s, id).Parts;
        var f = how is null ? new FloorSpec(inp.FloorHow, moved ?? inp.FloorMoved, inp.FloorTurned, inp.DieW, inp.DieH)
            : new FloorSpec(how, new Dictionary<string, (double, double)>(), new Dictionary<string, double>(), inp.DieW, inp.DieH);
        if (how is not null && inp.PadSet != Typed) s = s with { Pads = FloorSpec.Ready(how, PaDie.Pins(s), s.Two, s.Output != DieMatch.Lumped) };
        return DieFloor.Of(s, f, parts.ToDictionary(p => (p.Block, p.Name)), parts.First(p => p.Block == DieStep.Via));
    }

    internal static FloorLayers Layers(Inputs inp, DieSpec s)
    {
        var t = inp.DieTechnology!;
        var keys = (t["layers"] as JsonArray ?? []).OfType<JsonObject>().GroupBy(l => (string?)l["name"] ?? "").ToDictionary(g => g.Key, g => ((int)g.First()["layer"]!, (int?)g.First()["datatype"] ?? 0));
        var metal = (t["stackup"] as JsonArray ?? []).OfType<JsonObject>().First(l => (string?)l["name"] == s.Process.Metal);
        string? on = (metal["layers"] as JsonArray ?? []).Select(n => (string?)n).FirstOrDefault(n => n is not null && keys.ContainsKey(n));
        string? edge = (t["outline"] as JsonArray ?? []).Select(n => (string?)n).FirstOrDefault(n => n is not null && keys.ContainsKey(n));
        return new(keys[on ?? throw new ArgumentException($"{s.Process.Metal} has no drawing layer.")], edge is null ? null : keys[edge]);
    }

    // ── the page ────────────────────────────────────────────────────────────────

    public static void Show(Inputs inp, DieSpec s, DieFloor floor, JsonNode? id, JsonNode? state, JsonObject ro, JsonObject set, JsonObject steps, JsonObject views, List<double> payload, JsonObject enabled, JsonArray messages)
    {
        foreach (var (block, tag) in Tags) foreach (string end in new[] { "X", "Y", "T" }) enabled[$"floor{tag}{end}"] = floor.Blocks.ContainsKey(block);
        enabled["diePads"] = inp.PadSet == Typed;
        if (inp.PadSet != Typed || inp.PadRows.Count == 0) set["diePads"] = Rows(s.Pads);
        foreach (string say in floor.Problems) messages.Add(Designer.Msg("error", say, "dieArr"));
        views["dieFloor"] = Plan(inp, s, floor, payload);
        views["dieArrs"] = Pictures(inp, s, id);
        ro["floorLvs"] = "";
        steps["floor"] = floor.Problems.Count > 0 ? "attention" : DieStep.On(inp) ? "done" : "notStarted";
        if (Clay(inp, state) is not { } clay) return;
        if (Stands(clay) is { } now && !Same(now, state?["floor"]?["placed"]) && !Same(now, state?["floor"]?["read"]))
            messages.Add(Designer.Msg("info", "Blocks were moved in the layout: Read from layout."));
        if (Lvs(clay, id) is not { } found) return;
        ro["floorLvs"] = found.Text;
        if (found.Errors == 0) return;
        steps["floor"] = "attention";
        messages.Add(Designer.Msg("warning", "Layout against schematic: " + found.Text));      // an error would stop the Place that mends it
    }

    internal static JsonArray Rows(IReadOnlyList<DiePad> pads) => new([.. pads.Select(p => (JsonNode)new JsonArray(
        Functions.First(f => f.Net == p.Net).Word, p.Side, p.Along is { } at ? F(at * 1e6, "0.#") : "", Math.Round(p.Size * 1e6, 1), p.Probe ? "Yes" : "No", Math.Round(p.In * 1e6, 1)))]);

    private static string Short(string block) => block switch { PaDie.InputMatch => "input", PaDie.GateFeed => "gate feed", PaDie.OutputMatch => "output", PaDie.DrainFeed => "drain feed", PaDie.Transistor => "Q1", PaDie.Transistor2 => "Q2", PaDie.InputMatch2 => "input 2", PaDie.GateFeed2 => "gate feed 2", _ => block };

    /// <summary>The die to scale: its edge, its metal between blocks, each block's outline with its parts, and two grips on each block.</summary>
    private static JsonObject Plan(Inputs inp, DieSpec s, DieFloor floor, List<double> payload)
    {
        var on = Layers(inp, s);
        JsonObject Span(params double[] m)
        {
            int at = payload.Count;
            foreach (double v in m) payload.Add(BitConverter.Int64BitsToDouble((long)Math.Round(v * 1e9)));       // the frame's payload is 8 bytes each, whole numbers here
            return new() { ["at"] = at, ["count"] = m.Length };
        }
        static JsonObject Layer((int L, int D) l) => new() { ["layer"] = l.L, ["datatype"] = l.D };
        JsonNode Box(Rect r, (int, int) l) => new JsonObject { ["kind"] = "rect", ["layer"] = Layer(l), ["xy"] = Span(r.X1, r.Y1, r.X2, r.Y2) };
        double line = Math.Max(floor.Die.W, floor.Die.H) / 500;
        JsonNode Outline(Rect r, (int, int) l) => new JsonObject { ["kind"] = "path", ["layer"] = Layer(l), ["xy"] = Span(r.X1, r.Y1, r.X2, r.Y1, r.X2, r.Y2, r.X1, r.Y2, r.X1, r.Y1), ["width"] = (long)Math.Round(line * 1e9) };
        var parts = DieStep.Drawn(inp, s, null).Parts.ToDictionary(p => (p.Block, p.Name));
        var edge = on.Edge ?? on.Metal;
        var shapes = new JsonArray { Outline(floor.Die, edge) };
        foreach (var r in floor.Metal) shapes.Add(Box(r.Box, on.Metal));
        foreach (var p in floor.Pads) shapes.Add(Box(p.Box, on.Metal));
        void Label(string text, double x, double y, double high) => shapes.Add(new JsonObject { ["kind"] = "label", ["layer"] = Layer(edge), ["xy"] = Span(x, y), ["text"] = text, ["height"] = (long)Math.Round(high * 1e9), ["rotation"] = "R0" });
        double tall = Math.Max(floor.Die.W, floor.Die.H) / 40;
        var handles = new JsonArray();
        foreach (var (block, (at, box, auto)) in floor.Blocks)
        {
            shapes.Add(Outline(box, edge));
            Label(Short(block), box.X1 + tall / 3, box.Y1 + tall / 3, tall);
            if (!floor.Laid.TryGetValue(block, out var laid)) { shapes.Add(Box(box.Grow(-line), on.Metal)); continue; }
            foreach (var (_, j) in laid.Joins) shapes.Add(Box(at.Of(j), on.Metal));
            foreach (var (part, where) in laid.Place) shapes.Add(Box(at.Of(where).Of(parts[(block, part)].Box), on.Metal));
            string tag = Tags.First(t => t.Block == block).Tag;
            var (mx, my) = inp.FloorMoved.GetValueOrDefault(block);
            foreach (var (end, x, y, dx, dy, deg) in new[] { ("X", box.X2, box.Cy, mx, 0.0, 0.0), ("Y", box.Cx, box.Y2, 0.0, my, 90.0) })
                handles.Add(new JsonObject { ["parameter"] = $"floor{tag}{end}", ["kind"] = "linear", ["span"] = Span(x - dx, y - dy, x, y), ["axisDeg"] = deg, ["label"] = $"{Short(block)}, {(end == "X" ? "right" : "up")}" });
        }
        foreach (var p in floor.Pins) Label(p.Name, p.X - tall / 2, p.Y - tall / 3, tall * 0.8);
        return new() { ["technology"] = inp.DieTech, ["shapes"] = shapes, ["handles"] = handles, ["ports"] = new JsonArray() };
    }

    /// <summary>The arrangements beside each other with the size each needs, the one picked marked.</summary>
    private static JsonObject? Pictures(Inputs inp, DieSpec s, JsonNode? id)
    {
        const double Side = 150, Gap = 40;
        var svg = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {3 * Side + 4 * Gap} {Side + 58}\" font-family=\"sans-serif\" font-size=\"12\">"));
        double x = Gap;
        foreach (string how in FloorSpec.Of(s))
        {
            string under;
            try
            {
                var f = Of(inp, s, id, how);
                double k = Side / Math.Max(f.Die.W, f.Die.H), ox = x + (Side - k * f.Die.W) / 2, oy = 24 + (Side - k * f.Die.H) / 2;
                void Box(Rect r, string style) => svg.Append(string.Create(CultureInfo.InvariantCulture, $"<rect x=\"{ox + k * (r.X1 - f.Die.X1):0.##}\" y=\"{oy + k * (f.Die.Y2 - r.Y2):0.##}\" width=\"{k * r.W:0.##}\" height=\"{k * r.H:0.##}\" {style}/>"));
                Box(f.Die, $"fill=\"none\" stroke=\"{(how == inp.FloorHow ? "#2f7fd6" : "#888888")}\" stroke-width=\"{(how == inp.FloorHow ? 3 : 1)}\"");
                foreach (var r in f.Metal) Box(r.Box, "fill=\"#c98a2b\"");
                foreach (var p in f.Pads) Box(p.Box, "fill=\"#c98a2b\"");
                foreach (var (block, (_, box, _)) in f.Blocks) Box(box, block switch { PaDie.Transistor or PaDie.Transistor2 => "fill=\"#b5524a\"", PaDie.InputMatch or PaDie.GateFeed or PaDie.InputMatch2 or PaDie.GateFeed2 or PaDie.MainArm or PaDie.PeakingArm or PaDie.Isolation or PaDie.Delay => "fill=\"#5b8f5a\"", _ => "fill=\"#4f7fb0\"" });
                under = $"{F(f.NeedW * 1e3, "0.00")} × {F(f.NeedH * 1e3, "0.00")} mm";
            }
            catch (ArgumentException) { under = "not with these parts"; }
            svg.Append(string.Create(CultureInfo.InvariantCulture, $"<text x=\"{x + Side / 2}\" y=\"14\" text-anchor=\"middle\" fill=\"#808080\">{how}</text><text x=\"{x + Side / 2}\" y=\"{Side + 46}\" text-anchor=\"middle\" fill=\"#808080\">{under}</text>"));
            x += Side + Gap;
        }
        if (Designer.Staging is not { } staging) return null;
        File.WriteAllText(Path.Combine(staging, "die-arrangements.svg"), svg.Append("</svg>").ToString());
        return new() { ["file"] = "die-arrangements.svg" };
    }

    // ── the placed die ──────────────────────────────────────────────────────────

    /// <summary>The placed die's layout, or null where there is none.</summary>
    internal static string? Clay(Inputs inp, JsonNode? state)
    {
        if (Designer.Workspace is not { } ws || state?["p12"] is not JsonObject placed) return null;
        string die = PaDie.Name((string?)placed["name"] ?? CircuitStep.Name(inp)), file = Path.Combine(ws, (string?)placed["folder"] ?? "", die, "layout", die + ".clay");
        return File.Exists(file) ? file : null;
    }

    /// <summary>Where each part of a layout stands: x and y, nm, and its turn.</summary>
    private static Dictionary<string, long[]>? Stands(string clay)
    {
        try
        {
            var at = new Dictionary<string, long[]>();
            foreach (var i in (JsonNode.Parse(File.ReadAllText(clay))?["Instances"] as JsonArray ?? []).OfType<JsonObject>())
                if ((string?)i["SchematicId"] is { Length: > 0 } name)
                {
                    double turn = i["RotDeg"] is JsonValue d ? (double)d : i["Rot"] is JsonValue r && double.TryParse(r.ToString().TrimStart('R'), NumberStyles.Float, CultureInfo.InvariantCulture, out double q) ? q : 0;
                    at[name] = [(long?)i["X"] ?? 0, (long?)i["Y"] ?? 0, (long)Math.Round(turn)];
                }
            return at.Count > 0 ? at : null;
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidOperationException or FormatException) { return null; }
    }

    private static JsonObject Written(Dictionary<string, long[]> at) => new(at.Select(q => KeyValuePair.Create(q.Key, (JsonNode?)new JsonArray([.. q.Value.Select(v => (JsonNode)v)]))));
    private static bool Same(Dictionary<string, long[]> now, JsonNode? was) =>
        was is JsonObject o && o.Count == now.Count && now.All(q => o[q.Key] is JsonArray w && q.Value.Zip(w).All(v => Math.Abs(v.First - (long)v.Second!) <= 2));

    /// <summary>Which of a changed layout a Place keeps, and what the design's state holds after it.</summary>
    public static (string Keep, JsonObject State) Placing(Inputs inp, DieSpec s, DieFloor floor, JsonNode? state)
    {
        var after = new Dictionary<string, long[]>();
        void At(string name, Pose p) => after[name] = [(long)Math.Round(p.X * 1e9), (long)Math.Round(p.Y * 1e9), (long)Pose.Facing(p.Turn)];
        foreach (var (block, q) in floor.Blocks) At(PaDie.Part(s, block), q.At);
        foreach (var p in floor.Pads) At(p.Name, p.At);
        foreach (var w in floor.Ways.Lines) At(w.Name, w.At);
        // moved, and the design does not know where: the layout as it is
        string keep = (bool?)state?["floor"]?["over"] == true ? "nothing"
            : Clay(inp, state) is { } clay && Stands(clay) is { } now && !Same(now, state?["floor"]?["placed"]) && !Same(now, state?["floor"]?["read"]) ? "changes" : "drawn";
        return (keep, new() { ["placed"] = Written(after) });
    }

    /// <summary>Read from layout: every block's place and turn, and the pads that were moved, taken into the design from the placed die.</summary>
    public static JsonObject? ReadBack(Inputs inp, Heavy h, JsonNode? id, JsonNode? state, JsonObject set, JsonArray messages)
    {
        if (Clay(inp, state) is not { } clay || Stands(clay) is not { } now) { messages.Add(Designer.Msg("error", "No die placed yet.")); return null; }
        var p4 = Networks.Compute(inp, h, state);
        var s = DieStep.Spec(inp, p4, CircuitStep.Spec(inp, p4, InputStep.Compute(inp, p4, state))).Spec;
        if (!now.TryGetValue("Q1", out var q1)) { messages.Add(Designer.Msg("error", "The placed die has no Q1.")); return null; }
        inp.FloorMoved.Clear();
        inp.FloorTurned.Clear();
        var plain = Of(inp, s, id);
        foreach (var (block, _) in Tags.Where(t => plain.Blocks.ContainsKey(t.Block) && now.ContainsKey(PaDie.Part(s, t.Block))))
            if (Pose.Facing(now[PaDie.Part(s, block)][2] - q1[2] - plain.Blocks[block].At.Turn) is not 0 and var by) inp.FloorTurned[block] = by;
        // each from where the arrangement has it with the ones before it where they are
        foreach (var (block, _) in Tags.Where(t => plain.Blocks.ContainsKey(t.Block)))
            if (now.TryGetValue(PaDie.Part(s, block), out var at) && Of(inp, s, id).Blocks.TryGetValue(block, out var stands))
            {
                double x = (at[0] - q1[0]) * 1e-9 - stands.At.X, y = (at[1] - q1[1]) * 1e-9 - stands.At.Y;
                if (Math.Abs(x) > 2e-7 || Math.Abs(y) > 2e-7) inp.FloorMoved[block] = (DieFloor.Fine(x), DieFloor.Fine(y));
            }
        foreach (var (block, tag) in Tags.Where(t => plain.Blocks.ContainsKey(t.Block)))
        {
            var (x, y) = inp.FloorMoved.GetValueOrDefault(block);
            (set[$"floor{tag}X"], set[$"floor{tag}Y"], set[$"floor{tag}T"]) = ($"{F(x * 1e6, "0.###")} um", $"{F(y * 1e6, "0.###")} um", $"{F(inp.FloorTurned.GetValueOrDefault(block), "0")}°");
        }
        // a pad somewhere else than it was placed is a typed one
        var floor = Of(inp, s, id);
        var were = state?["floor"]?["placed"];
        bool moved = false;
        var pads = s.Pads.Select((p, k) =>
        {
            string name = PaDie.PadParts(s, k)[0].Name;
            if (!now.TryGetValue(name, out var at) || were?[name] is not JsonArray was || Math.Abs(at[0] - (long)was[0]!) < 1000 && Math.Abs(at[1] - (long)was[1]!) < 1000) return p;
            double x = (at[0] - q1[0]) * 1e-9, y = (at[1] - q1[1]) * 1e-9;
            moved = true;
            var (side, deep) = new[] { ("left", x - floor.Die.X1), ("right", floor.Die.X2 - x), ("bottom", y - floor.Die.Y1), ("top", floor.Die.Y2 - y) }.MinBy(d => d.Item2);
            double further = deep - s.Process.Edge - p.Size / 2;
            return p with { Side = side, Along = side is "left" or "right" ? y - floor.Die.Cy : x - floor.Die.Cx, In = p.Net == DiePad.Ground && further > 10e-6 ? further : 0 };
        }).ToList();
        if (moved) { set["padSet"] = Typed; set["diePads"] = Rows(pads); inp.PadSet = Typed; inp.PadRows.Clear(); inp.PadRows.AddRange(pads); }
        int n = inp.FloorMoved.Count + inp.FloorTurned.Keys.Except(inp.FloorMoved.Keys).Count();
        messages.Add(Designer.Msg("info", $"Read from the layout: {n} block{(n == 1 ? "" : "s")} moved or turned{(moved ? ", pads too" : "")}."));
        var kept = (state?["floor"] as JsonObject)?.DeepClone() as JsonObject ?? new JsonObject();
        kept["read"] = Written(now);
        return new() { ["floor"] = kept };
    }

    /// <summary>Start the layout over: asked twice, and the next Place writes every layout of the die new.</summary>
    public static JsonObject? Over(Inputs inp, JsonNode? state, JsonArray messages)
    {
        if (Clay(inp, state) is null) { messages.Add(Designer.Msg("info", "No die placed yet.")); return null; }
        var kept = (state?["floor"] as JsonObject)?.DeepClone() as JsonObject ?? new JsonObject();
        bool asked = (bool?)kept["asked"] == true;
        kept.Remove("asked");
        kept[asked ? "over" : "asked"] = true;
        messages.Add(asked ? Designer.Msg("info", "The next Place writes the die's layouts new.")
            : Designer.Msg("warning", "This drops every change made in the die's layouts. Press Start the layout over again to do it."));
        return new() { ["floor"] = kept };
    }

    private static (string Key, string Text, int Errors)? _lvs;

    /// <summary>The placed die compared with its schematic; compared again when a file of it changed.</summary>
    private static (string Text, int Errors)? Lvs(string clay, JsonNode? id)
    {
        string die = Path.GetDirectoryName(Path.GetDirectoryName(clay))!, all = Path.GetDirectoryName(die)!, stem = Path.GetFileName(die);
        string key = string.Join("|", Directory.GetDirectories(all, stem + "*").SelectMany(d => Directory.EnumerateFiles(d, "*.c*", SearchOption.AllDirectories)).Where(f => Path.GetExtension(f) is ".clay" or ".csch").Order(StringComparer.Ordinal).Select(f => $"{f} {File.GetLastWriteTimeUtc(f).Ticks}"));
        if (_lvs is { } had && had.Key == key) return (had.Text, had.Errors);
        if (Designer.Host is null) return null;
        var said = Designer.Host(id, new JsonObject { ["call"] = "lvs", ["path"] = die });
        if (said["error"] is not null) return null;
        _lvs = (key, (int)said["errors"]! == 0 ? "Layout and schematic agree" : ReportStep.Found(said, "error"), (int)said["errors"]!);
        return (_lvs.Value.Text, _lvs.Value.Errors);
    }
}
