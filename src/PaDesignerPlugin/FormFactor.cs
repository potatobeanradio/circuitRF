// The form factor, chosen after the targets: what kind of product the amplifier is. Picking one fills in what usually goes with it — supply,
// package, stages, matches, baseband terminations — in every setting still at a default; what the designer set stays. What it wrote is kept
// in the document's state, so picking another moves the same settings again.
using System.Globalization;
using System.Text.Json.Nodes;
using CircuitRF.PaDesign;

namespace CircuitRF.PaDesign.Plugin;

internal static class FormFactor
{
    public const string Discrete = "High-power discrete", Dfn = "DFN", Module = "Laminate module", Mmic = "MMIC";

    /// <summary>A setting a form factor fills in: its name and label, what a new design has, and what each form factor gives it, in the order
    /// discrete, DFN, module, MMIC. A null leaves it at the new design's.</summary>
    private sealed record Setting(string Name, string Label, JsonNode New, JsonNode?[] By);

    private static readonly string[] Forms = [Discrete, Dfn, Module, Mmic];

    /// <summary>A table with a row for each path, which says whose it is where there is more than one.</summary>
    private static JsonArray Each(IReadOnlyList<PaPath> paths, string column, Func<PaPath, JsonObject> row) => [.. paths.Select(q =>
    {
        var o = new JsonObject();
        if (paths.Count > 1) o[column] = q.Id;
        foreach (var (key, v) in row(q)) o[key] = v?.DeepClone();
        return (JsonNode)o;
    })];
    private static JsonArray Chain(IReadOnlyList<PaPath> paths, string wires, string lead, double leadNh)
    {
        JsonObject Row(string path, string segment, string state, string kind, double value, bool access) => new()
        { ["path"] = path, ["segment"] = segment, ["state"] = state, ["is"] = kind, ["value"] = value, ["deg"] = 0.0, ["extra"] = "", ["access"] = access };
        return [.. paths.SelectMany(q => { string side = paths.Count > 1 ? q.Id : "output"; return new JsonNode[] { Row(side, "Wires", wires, "wire array", 0.05, true), Row(side, "Lead", lead, "series L", leadNh, false) }; })];
    }
    /// <summary>Bond wire in a plastic package or a module, and in a flanged one, mil.</summary>
    private const double Thin = 1, Thick = 2;
    /// <summary>In place of a frequency, how far above the band's centre it is: it follows the band while it is not typed over.</summary>
    private const string Above = "1.03 f0";
    /// <summary>As many wires as fit on the die.</summary>
    private const double Fill = 0;
    /// <summary>Series then shunt wires of each path, <paramref name="counts"/> in that order.</summary>
    private static JsonArray Wires(IReadOnlyList<PaPath> paths, double mil, params double[] counts) =>
        [.. paths.SelectMany(q => new[] { ("series", 2.0), ("shunt", 2.5) }.Select((a, i) =>
            (JsonNode)new JsonObject { ["array"] = paths.Count > 1 ? $"{q.Id} {a.Item1}" : a.Item1, ["count"] = counts[2 * q.Index + i], ["dia"] = mil, ["len"] = a.Item2 }))];
    // the first path carries the signal at every drive, so it is the one with a 2nd harmonic capacitor and damping
    private static JsonArray Second(IReadOnlyList<PaPath> paths, bool first, double mil, double count = 8) =>
        Each(paths, "device", q => new() { ["on"] = first && q.Index == 0, ["c"] = 0.0, ["count"] = count, ["dia"] = mil, ["at"] = 1.1 });
    private static JsonArray Damping(IReadOnlyList<PaPath> paths, double first) =>
        Each(paths, "device", q => new() { ["deg"] = 90.0, ["rf"] = 0.0, ["r"] = q.Index == 0 ? first : 0.0, ["l"] = 0.0, ["c"] = 0.0 });
    private static JsonArray InParts(IReadOnlyList<PaPath> paths, double mil, double count = 8) =>
        Each(paths, "device", q => new() { ["c"] = 0.0, ["count"] = count, ["dia"] = mil, ["l"] = 0.0, ["cl"] = 0.0 });
    private static JsonArray Dies(params double[] watts) =>
        [.. watts.Select(w => (JsonNode)new JsonObject { ["name"] = $"{w.ToString("0.#", CultureInfo.InvariantCulture)} W", ["power"] = w, ["obo"] = 8.0, ["priority"] = 1.0 })];

    /// <summary>The usual starting values. The powers and packages are assumed: typical of each kind of product, not a limit.</summary>
    private static readonly Dictionary<AmplifierType, Setting[]> Usually = new() { [AmplifierType.Doherty] = Build(AmplifierType.Doherty), [AmplifierType.SinglePath] = Build(AmplifierType.SinglePath) };

    private static Setting[] Build(AmplifierType type)
    {
        var paths = PaPath.Of(type);
        bool one = paths.Count == 1;
        string T(string table) => Inputs.TableOf(type, table);
        Setting[] both =
    [
        new("power", "Average power", 100.0, one ? [30.0, 4.0, 3.0, 1.5] : [80.0, 10.0, 8.0, 5.0]),
        new("process", "Process", "48 V GaN", [null, null, null, "28 V GaN"]),
        new("dieTech", "Die technology", "", [null, null, null, "mmic-GaN_2LM_100um"]),
        new("package", "Package", "none", [one ? "CER-780S-2" : "TO-248-4-2", one ? "DFN-7x6.5-6" : "DFN-7x10-10", "LGA-10x6-26", null]),
        new("stages", "Stages", "final only", [null, null, "with driver", "with driver"]),
        new("inPkg", "Input match in package", "none", ["T match", null, null, null]),
        new(T("inParts"), "Input wires in package", InParts(paths, Thick), [InParts(paths, Thick, Fill), InParts(paths, Thin), InParts(paths, Thin), null]),
        new(T("gate2f0"), "2nd harmonic at the gate", Second(paths, false, Thick), [Second(paths, !one, Thick), Second(paths, false, Thin, 3), Second(paths, false, Thin, 3), null]),
        .. paths.Select(q => new Setting(q.Own("Dies"), paths.Count > 1 ? $"{q.Label} dies" : "Dies", 2.0, [one ? 2.0 : 1.0, 1.0, 1.0, 1.0])),
        new(T("wires"), "Wire arrays", Wires(paths, Thick, 12, 8, 16, 8), [Wires(paths, Thick, Fill, 8, Fill, 8), Wires(paths, Thin, 4, 2, 4, 2), Wires(paths, Thin, 4, 2, 4, 2), null]),
        new("arrangement", "Output wires", "shunt L", [null, "series wires", "series wires", null]),
        .. paths.Select(q => new Setting(q.With("bb"), paths.Count > 1 ? $"{q.Label} baseband net" : "Baseband net", "by package", ["on", "off", "off", "off"])),
        new(T("chain"), "Wires and leads", Chain(paths, "free", "locked", 0.1), [null, null, null, Chain(paths, "absent", "absent", 0.1)]),
        new("dieFrom", "Die temperature from", "Typed", ["Own heat", "Own heat", "Own heat", null]),
        new("splitter", "Splitter", "Wilkinson + line", [null, null, "lumped Wilkinson", "lumped Wilkinson"]),
        // a high-power GaN device has gain to spare and is unstable round its band without this: resistance at its gates, low gate wires, and a resistor the signal goes past
        new("gateR", "Added gate resistance", 0.0, [20.0, null, null, null]),
        // a match in the package resonant just above the band: from where Tune's own choice starts, a large device's harmonic balance did not converge
        new("inRes", "Input resonance", 0.0, [Above, null, null, null]),
        new("inPkgR", "Raise gate R to", 5.0, [45.0, null, null, null]),
        new("gateLoop", "Gate wire loop", 0.3e-3, [0.17e-3, null, null, null]),
        new(T("gateDamping"), "Gate damping", Damping(paths, 0), [Damping(paths, 62), null, null, null]),
        // the peaking device starts late and is the larger
        new("tuneRatio", "Input split", 1.0, [1.3, null, null, null]),
        // a device matched partly in its package and partly on the board is judged at the board; a module or an MMIC is matched inside
        new("pathStable", "Each path must be unconditionally stable", true, [null, null, false, false]),
        new("smt", "Chip parts", "none", [null, null, "01005", null]),
        new("boardChips", "Board capacitors", "ideal", ["real", "real", null, null]),
        // a laminate module's few short wires cost no more memory as they are drawn
        new("emBond", "Wire bonds in 3D EM", "Ribbon per array", [null, null, "As drawn", null]),
        new("products", "Die plan", Dies(40, 60, 80, 100), one ? [Dies(30), Dies(4), Dies(3), Dies(1.5)] : [null, Dies(10), Dies(8), Dies(5)]),
    ];
        return [.. both.Where(s => !one || s.Name is not ("splitter" or "tuneRatio"))];
    }

    /// <summary>Average output each kind usually delivers, W (assumed).</summary>
    private static (double Low, double High)[] Usual(AmplifierType type) => type == AmplifierType.SinglePath ? [(5, 60), (0.5, 10), (0.5, 8), (0.1, 5)] : [(20, 200), (3, 25), (2, 15), (0.5, 12)];

    /// <summary>What a form factor has no use for: greyed while it is at the form factor's own value.</summary>
    private static readonly (string Name, string? Value)[][] Unused =
    [
        [("smt", null)],
        [("biasLeads", null), ("smt", null)],
        [("pads", null), ("biasLeads", null), ("bbMain", "off"), ("bbPeak", "off"), ("bbFinal", "off"), ("portKind", null)],
        [("package", "none"), ("biasLeads", null), ("gate2f0", null), ("gate2Free", null), ("inPkg", "none"), ("inPads", null), ("inPkgR", null), ("inParts", null), ("bbMain", "off"), ("bbPeak", "off"), ("bbFinal", "off"), ("portKind", null), ("smt", null)],
    ];

    /// <summary>The device package types a form factor is built in.</summary>
    private static string[][] Families(AmplifierType type) => [type == AmplifierType.SinglePath ? OneEach : ["none", "TO-*", "OM-*", "CER-*"], ["none", "DFN*", "QFN*"], ["none", "LGA*"], ["none"]];
    /// <summary>The flanged packages with one gate lead and one drain lead.</summary>
    private static readonly string[] OneEach = ["none", "CER-360S-2", "CER-360B-2", "CER-780S-2"];

    private static string Text(JsonObject p, string name) => p[name] is JsonValue v && v.TryGetValue(out string? s) ? s : "";
    private static int Of(JsonObject p) => Array.IndexOf(Forms, Text(p, "form"));
    private static Setting[] SettingsOf(JsonObject p) => Usually[Inputs.TypeOf(p)];

    /// <summary>A number, or a quantity's (<c>{value, unit, text}</c>).</summary>
    private static double? Num(JsonNode? n) => n is JsonObject o ? o["unit"] is not null && o["value"] is JsonValue q ? Num(q) : null
        : n is JsonValue v ? v.TryGetValue(out double d) ? d : v.TryGetValue(out int i) ? i : null : null;

    private static bool Same(JsonNode? a, JsonNode? b)
    {
        // a technology that is picked is delivered as what it holds, and compared by the name it was picked as
        static string? Ref(JsonNode? n) => n is JsonObject o && o["ref"] is JsonValue r && r.TryGetValue(out string? s) ? s : null;
        if ((Ref(a) ?? Ref(b)) is not null) return (Ref(a) ?? (string?)a ?? "") == (Ref(b) ?? (string?)b ?? "");
        if (Num(a) is { } x && Num(b) is { } y) return Math.Abs(x - y) <= 1e-9 * Math.Max(1, Math.Abs(x));
        if (a is JsonArray p && b is JsonArray q) return p.Count == q.Count && p.Zip(q).All(z => Same(z.First, z.Second));
        if (a is JsonObject o && b is JsonObject r) return r.All(kv => Same(o[kv.Key], kv.Value));
        return JsonNode.DeepEquals(a, b);
    }

    /// <summary>A value as a reply's <c>set</c> takes it: a table's rows as lists of text.</summary>
    private static JsonNode AsSet(string name, JsonNode v)
    {
        if (v is not JsonArray rows) return v.DeepClone();
        string Cell(string key, JsonNode? c) => c is JsonValue b && b.TryGetValue(out bool on) ? (on ? "true" : "false")
            : Num(c) is { } d ? N(d) + (name == "products" ? key switch { "power" => " W", "obo" => " dB", _ => "" } : "")
            : (string?)c ?? "";
        return new JsonArray([.. rows.OfType<JsonObject>().Select(r => (JsonNode)new JsonArray([.. r.Select(c => (JsonNode)Cell(c.Key, c.Value))]))]);
    }

    /// <summary>
    /// Fills in the form factor's values when it is newly picked: into the request's own values, so the answer is already the new design's,
    /// and into <paramref name="set"/>, so the panel shows them. Says what it set and what it left. The state gets the form factor and what it
    /// wrote; true when it changed.
    /// </summary>
    public static bool Apply(JsonObject msg, JsonObject set, JsonArray messages)
    {
        var p = msg["params"] as JsonObject ?? [];
        var was = msg["state"]?["form"] as JsonObject;
        string form = Text(p, "form");
        int k = Of(p);
        if (k < 0) return false;
        var wrote = was?["wrote"] as JsonObject ?? [];
        JsonNode At(JsonNode want) => !JsonNode.DeepEquals(want, Above) ? want : Inputs.Read(p).BandRanges is { Count: > 0 } b ? Math.Round(1.03 * (b.Min(r => r.Low) + b.Max(r => r.High)) / 2 / 1e7) * 1e7 : 0.0;
        if ((string?)was?["name"] == form)
        {
            // the band moved: what follows it does, where it still is as written
            bool moved = false;
            foreach (var s in SettingsOf(p).Where(s => s.By[k] is { } by && JsonNode.DeepEquals(by, Above) && wrote[s.Name] is not null))
            {
                var to = At(s.By[k]!);
                if (Same(to, wrote[s.Name]) || !Same(p[s.Name], wrote[s.Name])) continue;
                (p[s.Name], wrote[s.Name], set[s.Name], moved) = (to.DeepClone(), to.DeepClone(), to.DeepClone(), true);
            }
            return moved;
        }
        var now = new JsonObject();
        List<string> did = [], kept = [];
        foreach (var s in SettingsOf(p))
        {
            var want = At(s.By[k] ?? s.New);
            bool mine = p[s.Name] is null || Same(p[s.Name], s.New) || wrote[s.Name] is { } w && Same(p[s.Name], w);
            if (Same(p[s.Name], want)) { now[s.Name] = want.DeepClone(); continue; }
            if (!mine) { kept.Add(s.Label); continue; }
            p[s.Name] = want.DeepClone();
            set[s.Name] = AsSet(s.Name, want);
            now[s.Name] = want.DeepClone();
            did.Add(s.Label);
        }
        var state = msg["state"] is JsonObject old ? (JsonObject)old.DeepClone() : [];
        state["form"] = new JsonObject { ["name"] = form, ["wrote"] = now };
        msg["state"] = state;
        static string List(List<string> names) => string.Join(", ", names.Select((n, i) => i == 0 ? n : char.ToLowerInvariant(n[0]) + n[1..]));
        messages.Add(Designer.Msg("info", (did.Count > 0 ? $"{form}: set {List(did)}." : $"{form}: nothing to change.") + (kept.Count > 0 ? $" Kept yours: {List(kept)}." : "")));
        return true;
    }

    /// <summary>What the panel shows because of the form factor: the packages it is built in, what it has no use for greyed, and a power it
    /// does not usually deliver said once, never changed.</summary>
    public static void Show(JsonObject p, double averageW, JsonObject enabled, JsonObject pickers, JsonArray messages)
    {
        int k = Of(p);
        pickers["package"] = Designer.Strings(k < 0 ? ["*"] : Families(Inputs.TypeOf(p))[k]);
        if (k < 0) return;
        foreach (var (name, value) in Unused[k])
            if (value is null || Text(p, name) == value) enabled[name] = false;
        if (k == 0 && Inputs.TypeOf(p) == AmplifierType.SinglePath && Text(p, "package") is { Length: > 0 } package && !OneEach.Contains(package))
            messages.Add(Designer.Msg("warning", $"{package}: one path uses one gate lead and one drain lead. Pick {string.Join(" or ", OneEach[1..])}.", "package"));
        var (low, high) = Usual(Inputs.TypeOf(p))[k];
        if (averageW > high * 1.001 || averageW < low * 0.999)
            messages.Add(Designer.Msg("warning", $"{N(averageW)} W average is unusual for {(k == 3 ? "an" : "a")} {(k is 1 or 3 ? Forms[k] : Forms[k].ToLowerInvariant())}: about {N(low)} to {N(high)} W.", "power"));
    }

    private static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>The form factor's values beside the design's own.</summary>
    public static JsonObject Table(JsonObject p)
    {
        int k = Of(p);
        static string Shown(string name, JsonNode? v) => Inputs.TableName(name) switch
        {
            "chain" => v is JsonArray rows ? rows.OfType<JsonObject>().All(r => (string?)r["state"] == "absent") ? "none"
                : string.Join(", ", rows.OfType<JsonObject>().Where(r => (string?)r["path"] is "main" or "output" && (string?)r["state"] != "absent").Select(r => ((string?)r["segment"] ?? "").ToLowerInvariant())) : "",
            "products" => v is JsonArray dies ? string.Join(", ", dies.OfType<JsonObject>().Select(r => N(Num(r["power"]) ?? 0))) + " W" : "",
            "wires" => v is JsonArray w ? $"{string.Join(", ", w.OfType<JsonObject>().Select(r => Num(r["count"]) is > 0 and var n ? N(n) : "all that fit"))} × {Mils(w)}" : "",
            "inParts" => v is JsonArray g ? Mils(g) : "",
            "gate2f0" => v is JsonArray at ? string.Join(", ", at.OfType<JsonObject>().Where(r => r["on"] is JsonValue on && on.TryGetValue(out bool yes) && yes).Select(r => (string?)r["device"])) is { Length: > 0 } with ? with : "none" : "",
            "gateDamping" => v is JsonArray t ? string.Join(", ", t.OfType<JsonObject>().Select(r => N(Num(r["r"]) ?? 0))) + " Ω" : "",
            "inPkgR" => $"{N(Num(v) ?? 0)} Ω",
            "inRes" => Num(v) is > 0 and var hz ? $"{N(hz / 1e9)} GHz" : v is JsonValue t && t.TryGetValue(out string? above) ? above : "Tune picks",
            "gateLoop" => $"{N(1e3 * (Num(v) ?? 0))} mm",
            "power" => $"{N(Num(v) ?? 0)} W",
            "dieTech" => (string?)((v as JsonObject)?["id"] ?? v) is { Length: > 0 } id ? id : "plain die",
            "pathStable" => v is JsonValue b && b.TryGetValue(out bool on) && on ? "yes" : "no",
            _ => Num(v) is { } d ? N(d) : (string?)v ?? "",
        };
        static string Mils(JsonArray of) => string.Join(", ", of.OfType<JsonObject>().Select(r => N(Num(r["dia"]) ?? 0)).Distinct()) + " mil";
        return Designer.Table(["Setting", "Usual", "Now"], ["", "", ""],
            [.. SettingsOf(p).Select(s => (string[])[s.Label, k < 0 ? "" : Shown(s.Name, s.By[k] ?? s.New), Shown(s.Name, p[s.Name] ?? s.New)])]);
    }

    /// <summary>What each kind of product is, in a line.</summary>
    public static string About(JsonObject p) => Of(p) switch
    {
        0 => "Flange package, matched in the package and on the PCB. Place: dies, capacitors and wires in the package.",
        1 => "Leadless plastic package, matched on the PCB. Place: dies wired to the pads.",
        2 => "Dies on a laminate, matched on it. The Module page designs it all in chip parts and laminate lines and Place draws it.",
        3 => "All on one die. The Die page designs it in the process's own parts and says whether it fits.",
        _ => "Pick one to fill in the settings that usually go with it. Yours are never overwritten.",
    };

    /// <summary>The settings and new-design values, for the test that holds them to the manifest.</summary>
    internal static IEnumerable<(string Name, JsonNode New, IEnumerable<JsonNode> Values)> All => Usually.Values.SelectMany(s => s).DistinctBy(s => s.Name).Select(s => (s.Name, s.New, s.By.OfType<JsonNode>()));
}
