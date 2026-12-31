// A design's two tuned versions: the one equations gave and the one retuned on 3D EM. The page holds one of them, as a design with one version does; the other's own
// values and results wait in the state. Each is placed in a folder of its own, by its own name, and neither folder refers to the other.
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using CircuitRF.PaDesign;

namespace CircuitRF.PaDesign.Plugin;

internal static class Versions
{
    public const string Equations = EmStep.OnEquations, Em = EmStep.On3dEm;

    /// <summary>What each version has for itself: what tuning moves, the name it is placed under, and what it is simulated on. Every other setting is one for both.</summary>
    internal static readonly string[] Own =
    [
        "moduleParts", "modulePartsFinal", "mainVgs", "peakVgs", "finalVgs", "drvVgs", "wires", "alap", "inParts", "gate2f0", "gateR", "gateRPeak", "gateFeedR", "gateBlockMain", "gateBlockPeak", "outBlock", "gateDamping", "ownLines",
        "cshunt", "capOutMain", "capOutPeak", "capBackMain", "capBackPeak", "capOutFinal", "capBackFinal", "ownLinesFinal", "wiresFinal", "alapFinal", "inPartsFinal", "gate2f0Final", "gateBlockFinal", "gateDampingFinal", "partGap", "inGap", "gateLoop", "drainLoop", "shuntLoop", "placeName", "placeNameFinal", "dpdOn",
    ];

    /// <summary>Settings no tuning depends on: what is shown, how it is simulated, and the 3D EM's own, which the solves themselves go by.</summary>
    private static readonly string[] Neutral =
    [
        "version", "keepEq", "reportOn", "f", "drive", "view92", "loadRow", "tryRow", "compare", "candidates", "keepInStep", "bench", "benchFinal", "drawingUnits", "starts", "drvLoad", "tempAt",
        "dpdIter", "dpdModel", "dpdLearn", "dpdAt", "dpdCfr", "avgOver", "emission", "emissionLimit", "emissionOffset", "evm", "aclr", "pathStable", "pathLoss",
        "emHow", "emMesh", "emBond", "emWires", "emShield", "shieldHeight", "shieldMargin", "shieldWall", "shieldPitch", "shieldDrill",
        "pullOn", "pullDevice", "pullDeviceFinal", "pullPlanes", "pullBias", "pullBiasFinal", "pullVgs", "pullFreq", "pullList", "pullComp", "pullHarm", "pullH2", "pullH3", "pullSource", "pullBackoff", "pullModel",
    ];

    /// <summary>Parts of the state that are of the devices and the product, not of a tuned design.</summary>
    private static readonly string[] Common = ["form", "level2", "loadpull", "reportSet"];

    /// <summary>What was run and placed of a design: a version just made has none of it.</summary>
    private static readonly string[] Results = ["p12", "run12", "run15", "run15em", "average", "averageEm", "review", "pull"];

    internal static bool Two(JsonNode? state) => state?["versions"]?["other"] is JsonObject;

    /// <summary>The version on the page; null for a design with one.</summary>
    internal static string? Now(JsonNode? state) => Two(state) ? (string?)state!["versions"]!["now"] : null;

    /// <summary>Puts the version picked on the page into the request: its own settings and results take the place of the other's, which wait in its stead. True when the state changed.</summary>
    internal static bool Follow(JsonObject msg, JsonObject set)
    {
        if (msg["params"] is not JsonObject p) return false;
        var state = msg["state"] as JsonObject;
        string want = (string?)p["version"] ?? Equations, now = Now(state) ?? Equations;
        if (!Two(state))
        {
            // the version on 3D is made by Rematch
            if (want != now) { p["version"] = now; set["version"] = now; }
        }
        else if (want != now)
        {
            var kept = (JsonObject)state!["versions"]!;
            var other = (JsonObject)kept["other"]!;
            var next = (JsonObject)other["state"]!.DeepClone();
            foreach (string k in Common) if (state[k] is { } both) next[k] = both.DeepClone();
            next["versions"] = new JsonObject { ["now"] = want, ["other"] = Set(p, state), ["tuned"] = kept["tuned"]?.DeepClone() };
            foreach (var (k, v) in (JsonObject)other["params"]!)
            {
                if (JsonNode.DeepEquals(p[k], v)) continue;
                p[k] = v?.DeepClone();
                set[k] = AsSet(v);
            }
            msg["state"] = next;
            return true;
        }
        // a question asked once is not answered by a press made after something else
        if (state?["versions"]?["asked"] is not null && (string?)msg["type"] != "action")
        {
            state = (JsonObject)state.DeepClone();
            ((JsonObject)state["versions"]!).Remove("asked");
            msg["state"] = state;
            return true;
        }
        return false;
    }

    /// <summary>A version's own settings and state, as they wait while the other is on the page.</summary>
    private static JsonObject Set(JsonObject p, JsonObject state)
    {
        var own = new JsonObject();
        foreach (string k in Own) if (p.ContainsKey(k)) own[k] = p[k]?.DeepClone();
        var rest = new JsonObject();
        foreach (var (k, v) in state) if (k != "versions" && !Common.Contains(k)) rest[k] = v?.DeepClone();
        return new JsonObject { ["params"] = own, ["state"] = rest };
    }

    /// <summary>A setting as it was sent, in the spelling a reply sets it in.</summary>
    private static JsonNode? AsSet(JsonNode? v)
    {
        if (v is JsonObject { } q && q["text"] is { } text) return text.DeepClone();
        return v is JsonArray rows && rows.All(r => r is JsonObject) ? new JsonArray([.. rows.Select(r => (JsonNode)new JsonArray([.. r!.AsObject().Select(c => (JsonNode)Cell(c.Value))]))]) : v?.DeepClone();
        static string Cell(JsonNode? c) => c is JsonObject o ? (string?)o["text"] ?? "" : c is not JsonValue one ? "" : one.TryGetValue(out bool on) ? on ? "true" : "false" : one.TryGetValue(out string? s) ? s!
            : double.Parse(one.ToJsonString(), CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture);
    }

    /// <summary>Whether Rematch has to be pressed again first: on the equation version it makes the version on 3D EM anew, over the one there is.</summary>
    internal static bool Asks(string action, JsonNode? state, JsonArray messages)
    {
        if (action != "rematch" || Now(state) != Equations || state!["versions"]!["asked"] is not null) return false;
        messages.Add(Designer.Msg("warning", "There is a 3D EM version. Press Rematch on 3D again to make it anew from this one, or pick 3D EM in Version."));
        return true;
    }

    /// <summary>What a rematch made becomes the version on 3D EM, and the design it started from stays as it was, as the equation version.</summary>
    /// <param name="was">The state before the rematch.</param>
    /// <param name="state">The state after it.</param>
    internal static void Split(JsonObject p, JsonNode? was, JsonObject set, JsonObject state, JsonArray messages)
    {
        var before = was as JsonObject ?? new JsonObject();
        var one = Set(p, before);
        one["params"]!["dpdOn"] = Equations;
        bool single = Inputs.TypeOf(p) == AmplifierType.SinglePath;
        string key = single ? "placeNameFinal" : "placeName", name = (string?)p[key] is { } n && n.Trim().Length > 0 ? n.Trim() : single ? "Amplifier" : "Doherty";
        // made anew, it keeps the name of the one it takes the place of
        string solved = (string?)before["versions"]?["other"]?["params"]?[key] ?? name + "_3D";
        var tuned = before["versions"]?["tuned"]?.DeepClone() as JsonObject ?? new JsonObject { [Equations] = Settings(p) };
        tuned[Em] = Settings(p);
        foreach (string k in Results) state.Remove(k);
        Copy(state["em3d"] as JsonObject, name, solved);
        state["versions"] = new JsonObject { ["now"] = Em, ["other"] = one, ["tuned"] = tuned };
        (set[key], set["version"], set["dpdOn"]) = (solved, Em, Em);
        messages.Add(Designer.Msg("info", $"Two versions now: Equations in {name}, unchanged, and 3D EM, on the page, to place in {solved}."));
    }

    /// <summary>The solves a version starts with, in files of its own name: the other's next solve would write over them.</summary>
    private static void Copy(JsonObject? em, string name, string solved)
    {
        if (em is null || Designer.Workspace is not { } root) return;
        foreach (var one in new[] { em["blocks"], em["drawn"] }.OfType<JsonObject>().SelectMany(b => b).Select(b => b.Value).Append(em["held"]).OfType<JsonObject>())
        {
            if ((string?)one["file"] is not { } file || Path.GetFileName(file) is var leaf && !leaf.StartsWith(name, StringComparison.Ordinal) || !File.Exists(Path.Combine(root, file))) continue;
            string to = Path.Combine(Path.GetDirectoryName(file) ?? "", solved + leaf[name.Length..]).Replace('\\', '/');
            File.Copy(Path.Combine(root, file), Path.Combine(root, to), true);
            // and what the run left beside its result, which says how it was solved
            string stem = Path.Combine(root, Path.ChangeExtension(file, null)), its = Path.Combine(root, Path.ChangeExtension(to, null));
            if (File.Exists(stem + ".cemr")) File.Copy(stem + ".cemr", its + ".cemr", true);
            if (File.Exists(Path.Combine(stem, "problem.json"))) File.Copy(Path.Combine(stem, "problem.json"), Path.Combine(Directory.CreateDirectory(its).FullName, "problem.json"), true);
            one["file"] = to;
        }
    }

    // ── the settings both have ──────────────────────────────────────────────────

    /// <summary>Notes that the version on the page is tuned for the settings as they are.</summary>
    internal static void Tuned(string action, JsonObject p, JsonObject state)
    {
        if (Now(state) is not { } now || action is not ("board" or "tuneParts" or "tune" or "module" or "rematch")) return;
        if (state["versions"]!["tuned"] is not JsonObject tuned) state["versions"]!["tuned"] = tuned = new JsonObject();
        tuned[now] = Settings(p);
    }

    /// <summary>The versions that were tuned for other settings than there are now, and those settings.</summary>
    internal static (string[] Versions, string[] Settings) Behind(JsonObject p, JsonNode? state)
    {
        if (!Two(state) || state!["versions"]!["tuned"] is not JsonObject tuned) return ([], []);
        var now = Settings(p);
        // one there was not when a version was tuned says nothing
        var of = new[] { Equations, Em }.Select(v => (Version: v, Changed: (tuned[v] as JsonObject ?? []).Where(s => now[s.Key] is { } is1 && (string?)is1 != (string?)s.Value).Select(s => s.Key).ToArray())).Where(v => v.Changed.Length > 0).ToArray();
        return ([.. of.Select(v => v.Version)], [.. of.SelectMany(v => v.Changed).Distinct()]);
    }

    /// <summary>That in a sentence; null when both are tuned for what is set.</summary>
    internal static string? Retune(JsonObject p, JsonNode? state) => Behind(p, state) is { Versions.Length: > 0 } b
        ? $"Changed since tuned: {string.Join(", ", b.Settings.Take(4))}{(b.Settings.Length > 4 ? $" and {b.Settings.Length - 4} more" : "")}. Tune {string.Join(" and ", b.Versions)} again." : null;

    private static JsonObject Settings(JsonObject p)
    {
        bool Derived(string k) => k switch
        {
            "f0" => (string?)p["centreMode"] == "best", "rolloff" => ((string?)p["rolloffFrom"])?.StartsWith("from", StringComparison.Ordinal) == true, "dieTemp" or "dieTempPeak" or "dieTempFinal" or "dieTempDriver" => (string?)p["dieFrom"] is "Own heat" or "heat sink", _ => false,
        };
        var o = new JsonObject();
        foreach (var (k, v) in p)
            if (!Own.Contains(k) && !Neutral.Contains(k) && !Derived(k)) o[k] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(k == "dieFrom" ? Plain(v) switch { "Typed" => "typed", "Own heat" => "heat sink", var same => same } : Plain(v))))[..8];
        return o;
    }

    /// <summary>A setting without what does not change it: how a quantity is written, and where its file lies.</summary>
    private static string Plain(JsonNode? v) => v switch
    {
        JsonObject q when q["value"] is { } x && q["text"] is not null => x.ToJsonString(),
        JsonObject o => string.Join(';', o.Select(e => e.Key + Plain(e.Value))),
        JsonArray a => string.Join('|', a.Select(Plain)),
        JsonValue s when s.TryGetValue(out string? t) => Path.IsPathRooted(t) ? Path.GetFileName(t) : t,
        _ => v?.ToJsonString() ?? "",
    };

    // ── one geometry under two names ────────────────────────────────────────────

    private static (string From, string To)? _alias;

    /// <summary>Takes the names the solves of this request's design are known by: a version made from the other is, for a solve, the same drawing under another name.</summary>
    internal static void Known(JsonNode? state, string name) =>
        _alias = Now(state) == Em && (string?)state!["versions"]!["other"]?["params"]?["placeName"] is { Length: > 0 } eq && eq != name ? (name, eq) : null;

    /// <summary>A drawing's text, or its file's name, as the version it was made from has it.</summary>
    internal static string Plainly(string text) => _alias is { } a ? text.Replace(a.From, a.To, StringComparison.Ordinal) : text;
    internal static bool Renamed => _alias is not null;

    // ── both beside each other, for the report ──────────────────────────────────

    /// <summary>What a version gives on equations and on 3D EM, each worst in band: peak power, dBm, efficiency with the signal and on one tone, %, and gain, dB, at the average power; and
    /// the worst ACLR with DPD, dBc. Null for what was not run on the design as it is.</summary>
    internal sealed record Figures(double[]? OnEquations, double[]? OnEm, double? DpdOnEquations, double? DpdOnEm, JsonObject? Values, string LeftOnEquations = "", string LeftOnEm = "");

    /// <summary>The other version's design, as its page would have it.</summary>
    internal static (Inputs Inp, JsonObject State)? Other(JsonObject p, JsonNode? state)
    {
        if (!Two(state)) return null;
        var other = (JsonObject)state!["versions"]!["other"]!;
        var asked = (JsonObject)p.DeepClone();
        foreach (var (k, v) in (JsonObject)other["params"]!) asked[k] = v?.DeepClone();
        var its = (JsonObject)other["state"]!.DeepClone();
        foreach (string k in Common) if (state[k] is { } both) its[k] = both.DeepClone();
        // for the names its solves are known by, no more
        its["versions"] = new JsonObject { ["now"] = Now(state) == Em ? Equations : Em, ["other"] = new JsonObject { ["params"] = new JsonObject { ["placeName"] = p["placeName"]?.DeepClone() } } };
        return (Inputs.Read(asked), its);
    }

    /// <summary>The design's name: the one its equation version is placed under.</summary>
    internal static string Named(JsonObject p, JsonNode? state) => CircuitStep.Name(Now(state) == Em && Other(p, state) is { } o ? o.Inp : Inputs.Read(p));

    internal static Figures Read(Inputs inp, Heavy h, JsonNode? id, JsonNode? state, double? channel = null)
    {
        var values = EmStep.Values(inp, h, id, state);
        try
        {
            Known(state, CircuitStep.Name(inp));
            var p4 = Networks.Compute(inp, h, state);
            var spec = CircuitStep.Spec(inp, p4, InputStep.Compute(inp, p4, state));
            bool module = ModuleStep.On(inp);
            var cells = module ? ModuleStep.Cells(inp, spec) : Networks.PackagedPlan(inp, h, id) is { } plan ? PackagedPlacement.Cells(Networks.Packaged(inp, p4, state, plan, spec)) : null;
            if (cells is null) return new(null, null, null, null, values);
            string name = CircuitStep.Name(inp), stem = module ? PaModule.Product(name) : name + "_board";
            var (on, _) = EmStep.Ready(inp, p4, spec, module ? null : cells, state);
            bool run = on is not null && cells.FirstOrDefault(c => c.Name == stem + "_driveup") is { } bench && CircuitStep.DesignOf(bench.Cnl) == (string?)state?["em3d"]?["design"];
            string? dpd = cells.FirstOrDefault(c => c.Name == stem + "_dpd") is { } d ? CircuitStep.DesignOf(d.Cnl) : null;
            double? Aclr(EmStep.Solves? of) => dpd is null ? null : CircuitStep.DpdRuns(CircuitStep.DpdOf(state, dpd, of)).Where(r => (of is null || of.Has((string?)r["solves"])) && (channel is null || Emissions.Carrier(r).ChannelMHz == channel))
                .SelectMany(r => (JsonArray)r["runs"]!).Max(x => (double?)x?["states"]?[1]?["acpr1"]);
            return new(run ? EmStep.WorstOf(state!["em3d"], 0, inp) : null, run ? EmStep.WorstOf(state!["em3d"], 1, inp) : null, Aclr(null), on is null ? null : Aclr(on), values, run ? EmStep.Missing(state?["em3d"], 0) : "", run ? EmStep.Missing(state?["em3d"], 1) : "");
        }
        catch (ArgumentException) { return new(null, null, null, null, values); }
    }

    /// <summary>The two beside each other: a sentence, each on equations and on 3D EM, a quantity a row, and what differs.</summary>
    /// <param name="peak">The signal's peak, dBm: a design that gives less was not simulated with DPD, and that is said for a number.</param>
    /// <param name="channel">The one carrier the ACLR is of, MHz, where there are several.</param>
    internal static (string Takeaway, string[][] Rows, string[][] Differ) Compared(Figures eq, Figures em, double peak, double? channel = null)
    {
        static string V(double? v, string unit, string left = "") => v is not { } x ? "not run" : double.IsFinite(x) ? x.ToString("0.0", CultureInfo.InvariantCulture) + unit + (left.Length > 0 ? " *" : "") : "not converged";
        var rows = new List<string[]> { new[] { "Run on", EmStep.EqBased, EmStep.EmBased, EmStep.EqBased, EmStep.EmBased } };
        foreach (var (what, k, unit) in new[] { ("Peak power", 0, " dBm"), ("Efficiency, signal", 1, " %"), ("Efficiency, one tone", 2, " %"), ("Gain at average", 3, " dB") })
            rows.Add([what, V(eq.OnEquations?[k], unit, eq.LeftOnEquations), V(eq.OnEm?[k], unit, eq.LeftOnEm), V(em.OnEquations?[k], unit, em.LeftOnEquations), V(em.OnEm?[k], unit, em.LeftOnEm)]);
        string Dpd(double? aclr, double[]? on) => aclr is not null ? V(aclr, " dBc") : on is not null && on[0] < peak - 0.05 ? $"peak {V(peak - on[0], "")} dB short" : "not run";
        rows.Add([channel is { } mhz ? FormattableString.Invariant($"Worst ACLR, NR {mhz:0} MHz") : "Worst ACLR with DPD", Dpd(eq.DpdOnEquations, eq.OnEquations), Dpd(eq.DpdOnEm, eq.OnEm), Dpd(em.DpdOnEquations, em.OnEquations), Dpd(em.DpdOnEm, em.OnEm)]);
        var differ = new List<string[]>();
        if (eq.Values is { } a && em.Values is { } b)
            foreach (string k in a.Select(v => v.Key).Union(b.Select(v => v.Key)))
                if ((string?)a[k] != (string?)b[k]) differ.Add([k, (string?)a[k] ?? "-", (string?)b[k] ?? "-"]);
        string take = eq.OnEm is { } built && em.OnEm is { } tuned && built.Concat(tuned).All(double.IsFinite)
            ? $"On the 3D EM-based Model the retune moved the efficiency with the signal from {V(built[1], "")} to {V(tuned[1], " %")} {(V(built[0], "") == V(tuned[0], "") ? $"at the same peak power, {V(tuned[0], " dBm")}" : $"and the peak power from {V(built[0], "")} to {V(tuned[0], " dBm")}")}." : "One version tuned on the Equation-based Model, one retuned on the 3D EM-based Model.";
        return (take, [.. rows], [.. differ]);
    }
}
