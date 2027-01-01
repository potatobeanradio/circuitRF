// The PA Designer's answer to one request: every number comes from CircuitRF.PaDesign; this file only arranges them
// into readouts, tables, steps and messages, and keeps the slow part (centre searches, advisor, candidates) between
// requests that only move a cursor.
using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using CircuitRF.PaDesign;

namespace CircuitRF.PaDesign.Plugin;

/// <summary>What changes only when a non-cursor parameter does.</summary>
internal sealed record Heavy(
    FirstNumbers? First, ProcessSpec Process, PowerPlan Plan, double[] Heat, (double Db, string Binding) Allowance,
    DiePlan Dies, ArchitectureResult Arch, ArchitectureResult ArchIdeal, IReadOnlyList<Architecture.Advice> Advice,
    IReadOnlyList<Architecture.NodeOption> Nodes, EfficiencyLedger Ledger, List<(CandidateRow Row, ArchitectureResult Result, PowerPlan Plan)> Candidates,
    DriverBudget? Driver, IReadOnlyList<DriverBudget> DriverTable, double FinalEfficiency, Phase3 Dev)
{
    /// <summary>Each path's gate width, mm.</summary>
    public required double[] Mm { get; init; }
    /// <summary>The part of one path's gate width the power asks for: the rest is there for its heat, and every mm carries that much less current.</summary>
    public double Used { get; init; } = 1;
    /// <summary>One path's class and load, its candidates, and an ideal two-way Doherty of the same peak power at the centre.</summary>
    public LoadClass? Class { get; init; }
    public IReadOnlyList<ClassResult> Classes { get; init; } = [];
    public Grid? Beside { get; init; }
}

internal static class Designer
{
    /// <summary>Sends a host call for request <c>id</c> and returns circuitRF's hostReply (Program.cs).</summary>
    public static Func<JsonNode?, JsonObject, JsonObject>? Host;
    /// <summary>Opens a staged document in circuitRF (the <c>open</c> message): null, or why it was not opened.</summary>
    public static Func<string, string?>? Open;
    /// <summary>The staging folder circuitRF gave in hello: benches and the model copy are written there.</summary>
    public static string? Staging;
    /// <summary>The open workspace's folder, or null: where the placed cells are.</summary>
    public static string? Workspace;
    /// <summary>Whether circuitRF has given up on the request being answered; <see cref="Stage"/> stops there.</summary>
    public static Func<bool> Cancelled = () => false;
    private static void Stage() { if (Cancelled()) throw new OperationCanceledException(); }
    /// <summary>Sends a progress line for the request being answered (Program.cs).</summary>
    public static Action<string, double?>? Progress;
    /// <summary>What is being worked out now, in ten words or fewer, and how much of it is done where that is known.</summary>
    internal static void Say(string text, double? done = null) { _stage = null; Progress?.Invoke(text, done); }
    /// <summary>The stage the busy bar is in: its text, where it is, where it ends, and how many runs are left in it.</summary>
    private static (string Text, double At, double To, int Runs)? _stage;
    /// <summary>Says a stage that takes the bar from <paramref name="from"/> to <paramref name="to"/> over <paramref name="runs"/> runs of about one length.</summary>
    internal static void Stage(string text, double from, double to, int runs = 1)
    {
        (from, to) = (Span.From + from * (Span.To - Span.From), Span.From + to * (Span.To - Span.From));
        Say(text, from); _stage = (text, from, to, runs);
    }
    /// <summary>The part of the bar the stages fill: the whole of it, except where one press does its work twice.</summary>
    internal static (double From, double To) Span = (0, 1);
    /// <summary>A <c>simulate</c> or <c>report</c> call with its share of the stage's part of the bar, which circuitRF moves over as the run goes.</summary>
    internal static JsonObject OnBar(JsonObject call)
    {
        if (_stage is not { } s) return call;
        double next = s.At + (s.To - s.At) / Math.Max(1, s.Runs);
        call["progress"] = new JsonArray(s.At, next);
        call["progressText"] = s.Text;
        _stage = (s.Text, next, s.To, s.Runs - 1);
        return call;
    }

    /// <summary>The unit a frequency is written in, as circuitRF's settings have it (hello).</summary>
    public static string FrequencyUnit = "MHz";
    /// <summary>A frequency as text in that unit, always as many figures, so a title does not move as it changes.</summary>
    internal static string Fq(double hz) => FrequencyUnit switch
    {
        "GHz" => (hz / 1e9).ToString("0.000", CultureInfo.InvariantCulture) + " GHz",
        "kHz" => (hz / 1e3).ToString("0", CultureInfo.InvariantCulture) + " kHz",
        _     => (hz / 1e6).ToString("0", CultureInfo.InvariantCulture) + " MHz",
    };
    /// <summary>A device's name as a title or a legend starts with it.</summary>
    internal static string Cap(string name) => name.Length == 0 ? name : char.ToUpperInvariant(name[0]) + name[1..];
    private static string? _key;
    private static Heavy? _heavy;
    internal static Heavy? HeavyNow => _heavy;

    private static string F(double v, string fmt)
    {
        string t = v.ToString(fmt, CultureInfo.InvariantCulture);
        return t.StartsWith('-') && t.Trim('-', '0', '.').Length == 0 ? t[1..] : t;
    }

    /// <summary>What was designed, placed and simulated is of one type of amplifier: with another type picked the state starts again, but for what the form
    /// factor wrote, so that its settings for the new type are filled in. A state with no type is a Doherty's. True when it changed.</summary>
    private static bool OfType(JsonObject msg)
    {
        const string Key = "type";
        string mine = Inputs.TypeOf(msg["params"] as JsonObject ?? []) == AmplifierType.SinglePath ? "Single path" : "";
        var had = msg["state"] as JsonObject;
        if (((string?)had?[Key] ?? "") == mine) return false;
        var state = new JsonObject();
        if (mine.Length > 0) state[Key] = mine;
        if (had?["form"]?["wrote"] is { } wrote) state["form"] = new JsonObject { ["wrote"] = wrote.DeepClone() };
        msg["state"] = state;
        return true;
    }

    public static (JsonObject Reply, List<double> Payload) Answer(JsonObject msg)
    {
        var p = msg["params"] as JsonObject ?? new JsonObject();
        var reply = new JsonObject { ["type"] = "reply", ["id"] = msg["id"]?.DeepClone() };
        var payload = new List<double>();
        var messages = new JsonArray();
        var set = new JsonObject();
        if (OfType(msg)) reply["state"] = msg["state"]!.DeepClone();
        bool swapped = Versions.Follow(msg, set);       // the version picked, before anything reads the request
        if (FormFactor.Apply(msg, set, messages) || swapped) reply["state"] = msg["state"]!.DeepClone();   // a form factor newly picked fills in its settings first
        // a technology the form factor just filled in is a name until the next request brings what it holds
        if (p["dieTech"] is JsonValue named && named.TryGetValue(out string? tech) && tech.Length > 0 && Host?.Invoke(msg["id"], new JsonObject { ["call"] = "resolve", ["what"] = "technology", ["name"] = tech })["resolved"] is JsonObject found)
            p["dieTech"] = found.DeepClone();
        var inp = Inputs.Read(p);
        var enabled = new JsonObject();

        // ── what the panel shows because of a choice: presets, derived values, greyed controls ──
        Presets(inp, set, enabled, messages);
        var pickers = new JsonObject();
        FormFactor.Show(p, inp.AveragePower, enabled, pickers, messages);
        // a module is one solve, and Rematch leaves its wires as they are
        // with the wires as drawn there is nothing more to solve
        if (inp.EmBond == "As drawn") enabled["finalEm"] = false;
        if (ModuleStep.On(inp)) foreach (string unused in (string[])["emHow", "emWires"]) enabled[unused] = false;
        if (inp.Bands.Count == 0 || inp.BandRanges.Count == 0)
        {
            messages.Add(Msg("error", "Give at least one band."));
            reply["messages"] = messages; reply["set"] = set; reply["enabled"] = enabled;
            return (reply, payload);
        }

        var state = msg["state"];
        enabled["version"] = Versions.Two(state);
        if (Versions.Two(state)) enabled["keepEq"] = false;
        Versions.Known(state, CircuitStep.Name(inp));
        var (laws, stamp, _) = ModelStep.FromState(inp, state);
        string key = inp.HeavyKey() + stamp;
        if (_key != key || _heavy is null) { _heavy = Compute(inp, laws); _key = key; }
        var h = _heavy;

        Stage();
        Networks.Package(inp, h, msg["id"]);
        ShieldStep.Follow(inp, state, set, messages);

        // ── buttons ──
        string action = msg["type"]?.GetValue<string>() == "action" ? msg["name"]?.GetValue<string>() ?? "" : "";
        Actions(action, inp, h, set, messages);
        var kept = action switch
        {
            _ when Versions.Asks(action, state, messages) => Asked((JsonObject)state!["versions"]!),
            "extract" => ModelStep.Extract(inp, h, msg["id"], set, messages),
            "useModel" => ModelStep.Use(inp, h, laws, set, messages),
            "readlp"  => ModelStep.ReadLoadPull(inp, msg["id"], messages),
            "optimize" or "compareArr" => Networks.Act(action, inp, h, msg["id"], state, set, messages),
            "physical" => Networks.Physical(inp, h, msg["id"], state, set, messages),
            "board" => BoardStep.Act(inp, h, msg["id"], state, messages),
            "tuneParts" => BoardStep.Act(inp, h, msg["id"], state, messages, set: set, tune: true),
            "tune" => TuneStep.Act(inp, h, msg["id"], state, set, messages),
            "module" => ModuleStep.Act(inp, h, msg["id"], state, set, messages),
            "readFloor" => FloorStep.ReadBack(inp, h, msg["id"], state, set, messages),
            "floorOver" => FloorStep.Over(inp, state, messages),
            "dieEm" or "dieEmWhole" or "dieRematch" or "dieResize" => DieEmStep.Act(action, inp, h, msg["id"], state, set, messages),
            "mountEm" or "mountMatch" => MountStep.Act(action, inp, h, msg["id"], state, set, messages),
            "die" => DieStep.Act(inp, h, msg["id"], state, set, messages),
            "review" => ReviewStep.Act(inp, h, msg["id"], state, messages),
            "pull" => LoadPullStep.Act(inp, h, msg["id"], state, messages),
            "rematch" when ModuleStep.On(inp) => ModuleStep.Rematch(inp, h, msg["id"], state, set, messages),
            "rematch" => BoardStep.Act(inp, h, msg["id"], state, messages, onEm: true, set),
            "resonances" => ShieldStep.Act(inp, h, msg["id"], state, messages),
            "resonanceHeights" => ShieldStep.ActHeights(inp, h, msg["id"], state, messages),
            "runEm" or "finalEm" => EmStep.Act(inp, h, msg["id"], state, messages, action == "finalEm", set),
            "dieHeat" => DieHeatStep.Act(inp, h, msg["id"], state, messages),
            "designInput" => DesignInput(inp, h, msg["id"], state, set, messages),
            "updateSchematic" or "useTool" or "keepSchematic" or "readBack" or "runBench" or "runDpd" or "runAverage" => Circuit(action, msg["id"], inp, h, state, messages),
            _ => null,
        };
        static JsonObject Asked(JsonObject versions) { var v = (JsonObject)versions.DeepClone(); v["asked"] = true; return new() { ["versions"] = v }; }
        if (action == "report") ReportStep.Act(inp, h, msg["id"], state, messages, p);
        if (kept is not null)
        {
            // Each button replaces its own part of the state and keeps the rest.
            var merged = state is JsonObject old ? (JsonObject)old.DeepClone() : new JsonObject();
            foreach (var (k, v) in kept) merged[k] = v?.DeepClone();
            // what was just tuned has a heat of its own
            if (inp.OwnHeat && action is ("tune" or "board" or "tuneParts" or "module" or "rematch") && DieHeatStep.Act(inp, h, msg["id"], merged, messages, after: true) is { } warm) merged["dieHeat"] = warm["dieHeat"]!.DeepClone();
            bool asked = Versions.Now(state) == Versions.Equations && state!["versions"]!["asked"] is null && action == "rematch";
            if (!asked) EmStep.Note(action, inp, h, msg["id"], state, merged);
            // a rematch leaves the design it started from as it is, and what it made is the other version
            if (action == "rematch" && !asked && (Versions.Two(state) ? Versions.Now(state) == Versions.Equations : inp.KeepEquations)) Versions.Split(p, state, set, merged, messages);
            else if (!asked) { Versions.Tuned(action, p, merged); (merged["versions"] as JsonObject)?.Remove("asked"); }
            // a design just simulated on 3D is corrected on 3D, and reported on both
            if (action is "runEm" or "finalEm" && merged["em3d"]?["runs"] is JsonArray) { set["dpdOn"] = EmStep.On3dEm; set["pullModel"] = EmStep.On3dEm; ReportStep.Default(inp, merged, set); }
            state = kept = merged;
            reply["state"] = kept.DeepClone();
            if (action == "extract")
            {
                (laws, stamp, _) = ModelStep.FromState(inp, state);
                _heavy = h = Compute(inp, laws); _key = inp.HeavyKey() + stamp;
            }
        }

        if (inp.BandRanges.Count > 0 && FrequencySlider(inp) is var band && (inp.F < (double)band["min"]! || inp.F > (double)band["max"]!))
            set["f"] = JsonValue.Create(F((inp.F = Math.Round(h.Arch.Centre / 1e6) * 1e6) / 1e6, "0") + " MHz");      // the slider's frequency was another band's
        if (inp.CentreMode == "best") set["f0"] = JsonValue.Create(h.Arch.Centre);
        if (inp.RollOffFrom == "from architecture") set["rolloff"] = JsonValue.Create(Math.Round(h.Arch.RollOffDb, 2).ToString("0.00", CultureInfo.InvariantCulture) + " dB");
        if (h.Arch.Refusal is { } why) messages.Add(Msg("error", why));

        if (Versions.Retune(p, state) is { } both) messages.Add(Msg("warning", both));

        Stage();
        var p4 = Networks.Compute(inp, h, state);
        enabled["optimize"] = p4.RoomProblem is null;
        var worstHeat = new List<string>();
        reply["readouts"] = Readouts(inp, h, p4);
        var ro = (JsonObject)reply["readouts"]!;
        ModelStep.Readouts(inp, h, state, ro);
        Networks.Readouts(inp, p4, state, ro);
        ro["heatTable"] = Networks.Heat(inp, p4, msg["id"], worstHeat, state);
        if (Temperatures.Readout(inp, h) is { } joint) { ro["solderTable"] = joint.Table; if (joint.Problem is { } hot) messages.Add(Msg("warning", hot, "sinkTemp")); }
        int paths = inp.Paths.Count;
        foreach (var (at, name) in (inp.OnePath ? new[] { "dieTempFinal", "dieTempDriver" } : ["dieTemp", "dieTempPeak", "dieTempDriver"]).Index())
        {
            enabled[name] = !inp.OwnHeat && (at < paths || inp.Lineup);
            if (inp.DieAsMain[at] || inp.OwnHeat && (at < paths || inp.Lineup)) set[name] = Math.Min(250, inp.DieC[at]);      // the most the setting takes; the page gives the temperature itself
        }
        enabled["dieHeat"] = inp.OwnHeat;
        enabled["padTo"] = Networks.Leadless && !ModuleStep.On(inp);
        if (Temperatures.Line(inp, h, p4, state) is { } dies)
        {
            ro["dieInfo"] = dies.Said;
            if (dies.Past is { } past) messages.Add(Msg("warning", past, "dieFrom"));      // no error: that would stop Place, and the buttons that cool it
            if (dies.Warning is { } far) messages.Add(Msg("warning", far, "dieFrom"));
        }
        ro["harmTable"] = Networks.Harmonics(p4);
        ro["lineTable"] = Networks.LineTable(inp, p4);
        BoardStep.Show(ro, state);
        if (inp.PcbTechnology is not null)
        {
            var (longIn, longOut) = Networks.BoardLimits(inp);
            ro["boardLimits"] = Table(["Longest used", "mm", "From"], ["", "", ""], [["Input side", F(1e3 * longIn, "0.0"), inp.BoardIn > 0 ? "typed" : "automatic"], ["Output side", F(1e3 * longOut, "0.0"), inp.BoardOut > 0 ? "typed" : "automatic"]]);
        }
        ro["physTable"] = Networks.PhysTable(state, p4);
        ro["emissionInfo"] = $"({F(inp.EmissionOffset, "0.#")} MHz offset from the channel edge, 1 MHz bandwidth)";
        ro["formInfo"] = FormFactor.About(p) + (Networks.RolesSaid() is { Length: > 0 } pads ? $"\n{pads}." : "");
        if (Networks.RoleProblem is { } padWhy) messages.Add(Msg("error", padWhy, "pads"));
        if (Networks.WiresLeftOut is { } fewer) messages.Add(Msg("warning", fewer));
        if (BoardStep.Stopped(inp, state)) messages.Add(Msg("info", "Tune parts stopped. Press again to use the best so far."));
        ro["formTable"] = FormFactor.Table(p);
        ro["gate2Table"] = Table(["2nd harmonic", "C pF", "÷ 2f0", "Points", "Chosen"], ["", "", "", "", ""], [.. (state?["tried2f0"] as JsonArray ?? []).OfType<JsonArray>().Select(r => (string[])[.. r.Select(c => (string)c!)])]);
        ro["inPkgInfo"] = Networks.InputMatchInfo(inp, p4, state);
        ro["score"] = Score(inp, h, p4, worstHeat);
        ro["notes"] = (inp.OnePath ? ClassStep.Notes(inp, h) + Assumed(inp, h) : Notes(inp, h)) + (p4.Notes.Count > 0 ? "\n" + string.Join("\n", p4.Notes) : "");
        Stage();
        var views = Plots.Views(inp, h, payload);
        if (ModelStep.LawsViews(inp, h, laws, state, payload) is { } lv) { views["level2"] = lv.Magnitude; views["level2ph"] = lv.Phase; }
        if (inp.OnePath) ClassStep.Views(inp, h, views, payload);
        ModelStep.Overlay(inp, h, views, payload);
        Networks.Views(inp, h, p4, views, payload);
        Stage();
        var p11 = InputStep.Compute(inp, p4, state);
        InputStep.Readouts(inp, p4, p11, ro);
        var (gh, gz) = InputStep.GateTable(inp, p4, p11);
        ro["gateHarm"] = gh;
        ro["inInfo"] = (string?)ro["inInfo"] + "\n" + gz;
        InputStep.Views(inp, p4, p11, views, payload);
        Stage();
        // the driver stage (DOH-13): after the input, since its budget and lineup read the designed final stage
        var p13 = DriverStep.Compute(inp, p4, p11, inp.DriverDoc, messages);
        DriverStep.Readouts(inp, p13, ro);
        ModuleStep.Readouts(inp, ro);
        DriverStep.Views(inp, p13, views, payload);
        if (DriverStep.Changed(msg, inp) is { } changed) messages.Add(Msg("info", changed));
        if (action == "exportChain") Say("Writing the Chain Budget document");
        if (action == "exportChain") DriverStep.Export(inp, p13, messages);
        CircuitStep.Views(state, views, payload);
        // each advice and candidate by its own words, so the list and the button beside it stand on one row
        pickers["tryRow"] = Strings([.. h.Advice.Select((a, i) => $"{i + 1}  {a.Change}{(a.NeedsSecondSupply ? " (second supply)" : "")}")]);
        pickers["loadRow"] = Strings([.. (inp.OnePath ? inp.Classes.Select(c => c.Name) : inp.Candidates.Select(c => c.Spec.Name)).Select((c, i) => $"{i + 1}  {c}")]);
        reply["pickers"] = pickers;
        reply["sliders"] = new JsonObject
        {
            ["f"] = FrequencySlider(inp),
            ["drive"] = new JsonObject { ["notches"] = new JsonArray([.. Enumerable.Range(1, 4).Select(i => (JsonNode)(i / 4.0))]) },
        };
        reply["views"] = views;
        reply["steps"] = Steps(inp, h, p4);
        ((JsonObject)reply["steps"]!)["input"] = !p11.Ready ? "notStarted" : InputStep.Shortfall(p11) is null ? "done" : "attention";
        if (action == "designInput" && InputStep.Shortfall(p11) is { } less) messages.Add(Msg("warning", less));
        // Keep in step (§9.1): off by default; on, each change goes to the placed cells unless a conflict is open.
        if (inp.KeepInStep && action == "" && state?["p12"] is JsonObject kp && (kp["conflicts"] as JsonArray)?.Count is null or 0
            && CircuitStep.Act("updateSchematic", msg["id"], inp, p4, p11, state, messages) is { } synced)
        {
            var merged = state is JsonObject old ? (JsonObject)old.DeepClone() : new JsonObject();
            merged["p12"] = synced["p12"]!.DeepClone();
            state = merged; reply["state"] = merged.DeepClone();
        }
        CircuitStep.Readouts(inp, p4, p11, state, ro, (JsonObject)reply["steps"]!);
        if (!inp.OnePath) PinoutStep.Show(inp, h, set, enabled, pickers, ro, (JsonObject)reply["steps"]!, views, messages);
        LinearizedStep.Readouts(inp, p4, p13, state, ro, (JsonObject)reply["steps"]!);
        DieStep.Show(inp, p4, p11, msg["id"], state, ro, set, (JsonObject)reply["steps"]!, views, payload, enabled, messages);
        ReviewStep.Show(inp, h, p4, p11, msg["id"], state, ro, (JsonObject)reply["steps"]!, views, payload);
        if (DieStep.Can(inp)) ro["reviewInfo"] = $"{((string)ro["dieFit"]!).Split('\n')[0]}\n{(string?)ro["reviewInfo"]}";      // the area is part of what is reviewed
        LoadPullStep.Show(inp, h, p4, msg["id"], state, ro, (JsonObject)reply["steps"]!, enabled, views, payload);
        EmStep.Show(inp, h, p4, p11, msg["id"], state, ro, (JsonObject)reply["steps"]!, views, payload, enabled);
        // what there is nothing to draw for yet is said to be empty, so its tab is greyed
        foreach (string later in LaterViews.Concat(inp.OnePath ? LaterOfOne : LaterOfTwo)) if (!views.ContainsKey(later)) views[later] = null;
        BoardStep.Judge(inp, h, p4, p11, msg["id"], state, ro, (JsonObject)reply["steps"]!);
        if (PlacedBench.Touched(msg["id"], state) is { } touched && ro["score"]?["rows"] is JsonArray last)
            last.Add(new JsonArray("Placed schematic", touched.Saved ? "edited" : "edited, not saved", "", string.Join(", ", touched.Cells.Take(3)) + (touched.Cells.Length > 3 ? $" and {touched.Cells.Length - 3} more" : "")));
        if (inp.Architecture.Family == ArchitectureFamily.ThreeWayTapped)
        {
            // DOH-14: Devices to Circuit are the two-way twin's until they take three devices
            foreach (var k in new[] { "devices", "chain", "dies3", "friendly", "networks", "input", "circuit" }) ((JsonObject)reply["steps"]!)[k] = "attention";
            messages.Add(Msg("warning", "3-way: Devices to Circuit show its two-way twin."));
        }
        reply["messages"] = messages;
        if (set.Count > 0) reply["set"] = set;
        reply["enabled"] = enabled;
        return (reply, payload);
    }

    /// <summary>Design input: the gate wires drawn again first when the match in the package wants others, then the matches and the splitter.</summary>
    private static JsonObject? DesignInput(Inputs inp, Heavy h, JsonNode? id, JsonNode? state, JsonObject set, JsonArray messages)
    {
        JsonObject? drawn = null;
        if (Networks.GatesStale(inp, Networks.Compute(inp, h, state), state) && Networks.Physical(inp, h, id, state, set, messages, design: true, gatesOnly: true) is { } wires)
        {
            drawn = wires;
            var merged = state is JsonObject old ? (JsonObject)old.DeepClone() : new JsonObject();
            foreach (var (k, v) in wires) merged[k] = v?.DeepClone();
            state = merged;
        }
        var kept = InputStep.Act("designInput", inp, h, id, Networks.Compute(inp, h, state), state, messages);
        if (kept is not null && drawn is not null) foreach (var (k, v) in drawn) kept[k] = v?.DeepClone();
        return kept ?? drawn;
    }

    private static void Presets(Inputs inp, JsonObject set, JsonObject enabled, JsonArray messages)
    {
        var preset = inp.ProcessName switch { "48 V GaN" => ProcessSpec.Gan48, "28 V GaN" => ProcessSpec.Gan28, _ => null };
        foreach (var n in new[] { "vdd", "density", "roptmm", "cds" }) enabled[n] = preset is null;
        if (preset is not null)
        {
            if (Math.Abs(inp.Vdd - preset.Supply) > 1e-9) set["vdd"] = Inputs.Volts(preset.Supply);
            if (Math.Abs(inp.Density - preset.Density) > 1e-9) set["density"] = preset.Density;
            if (Math.Abs(inp.RoptMm - preset.RoptMm) > 1e-9) set["roptmm"] = preset.RoptMm;
            if (Math.Abs(inp.Cds - preset.CdsPfPerMm) > 1e-9) set["cds"] = preset.CdsPfPerMm;
        }
        else if (inp.RatedProcess.Knee < 0)
            messages.Add(Msg("error", $"{F(inp.Density, "0.##")} W/mm into {F(inp.RoptMm, "0.#")} Ω·mm needs a {F(inp.RatedProcess.Swing, "0.0")} V swing, more than the supply."));

        enabled["papr"] = inp.Signal == "Typed PAPR";
        if (inp.Signal != "Typed PAPR" && Math.Abs(inp.PaprDb - inp.SignalPapr) > 1e-9) set["papr"] = $"{F(inp.SignalPapr, "0.##")} dB";
        bool three = inp.ThreeWay;
        foreach (var (k, v) in inp.Moved) set[k] = v?.DeepClone();
        if (inp.CandidatesMoved) set["candidates"] = new JsonArray([.. inp.Candidates.Select(c => (JsonNode)c.Cells.DeepClone())]);
        if (inp.RailProblem is { } rail) messages.Add(Msg("error", rail.Text, rail.Param));
        double rated = inp.RatedProcess.Supply;
        foreach (var (name, volts) in inp.Paths.Select(q => (q.Path.Own("Vdd"), q.Vdd)))
            if (volts > rated + 1e-9 && !(three && name == "peakVdd")) messages.Add(Msg("warning", $"{Inputs.Volts(volts)} on a process rated at {Inputs.Volts(rated)}.", name));
            else if (volts < 0.6 * rated && !(three && name == "peakVdd")) messages.Add(Msg("warning", $"Only {Inputs.Volts(volts)} on a process rated at {Inputs.Volts(rated)}.", name));
        // the classic design's phase is 90° either way
        bool classic = inp.OnePath || !three && Architecture.IsClassic(inp.Architecture);
        if (!inp.OnePath) { enabled["thetaPm"] = !classic; enabled["branch"] = !classic; }
        if (inp.OnePath) { }
        else if (inp.SizesTyped)
        {
            enabled["ratio"] = false;
            set["ratio"] = Inputs.RatioOf(inp.Peaking.Mm / inp.First.Mm);
        }
        else if (inp.First.Mm > 0 || inp.Peaking.Mm > 0) messages.Add(Msg("warning", "Give both die sizes.", inp.First.Mm > 0 ? "peakMm" : "mainMm"));
        enabled["f0"] = inp.CentreMode == "typed";
        enabled["rolloff"] = inp.RollOffFrom == "estimate";
        enabled["sections"] = classic && inp.Slope == 0;
        foreach (var n in new[] { "gain", "finalEff", "interstage", "driverDensity" }) enabled[n] = inp.Stages == "with driver";
        // DOH-14: the two-way's own controls do nothing to a three-way
        if (!inp.OnePath) enabled["peakVdd"] = !three;
        if (three) foreach (var n in new[] { "branch", "thetaPm", "path", "node", "slope" }) enabled[n] = false;

        // A band picked by name takes the list's edges; the cells show them.
        if (inp.Bands.Any(b => b.Band != "typed" && inp.Raw["bands"] is JsonArray rows && Differs(rows, b)))
            set["bands"] = new JsonArray([.. inp.Bands.Select(b => (JsonNode)new JsonArray(b.Band, b.LowText, b.HighText))]);
        for (int i = 0; i < inp.Bands.Count; i++)
            if (inp.Bands[i].Problem is { } why) messages.Add(Msg("error", why, "bands", i + 1, "high"));
        if (inp.ExistingProblem is { } ep) messages.Add(Msg("warning", ep, "existing"));
        if (inp.RatioProblem is { } sp) messages.Add(Msg("error", sp, "ratio"));
        if (inp.InputMode.StartsWith("two", StringComparison.Ordinal)) messages.Add(Msg("info", "Two drives: a research setting; the results here use one input."));

        static bool Differs(JsonArray rows, BandRow b)
        {
            foreach (var r in rows.OfType<JsonObject>())
                if (Inputs.S(r, "band", "") == b.Band)
                    return Math.Abs(Inputs.Q(r, "low", 0) - b.Low) > 1 || Math.Abs(Inputs.Q(r, "high", 0) - b.High) > 1;
            return false;
        }
    }

    internal static Heavy Compute(Inputs inp, Level2Laws[]? laws = null)
    {
        if (inp.OnePath) return ClassStep.Compute(inp, laws);
        var proc = inp.Process;
        var ctx = inp.Context;
        var spec = inp.Architecture;
        Say("Finding the design's best centre frequency");
        var arch = Architecture.Evaluate(spec, ctx);
        var archIdeal = spec.Knee ? Architecture.Evaluate(spec with { Knee = false, Centre = arch.Centre }, ctx) : arch;
        var first = FirstNumbers.TwoWay(inp.AveragePower, inp.OboDb, proc, spec.Alpha, inp.SupplyRatio);
        double alpha = Architecture.AlphaOf(spec), bb = arch.Design.BreakDrive;
        double[] widths = [first.MainMm, first.PeakingMm];
        double rolloff = inp.RollOffFrom == "from architecture" ? archIdeal.RollOffDb : inp.RollOffDb;
        var spread = new LedgerSpread(inp.SdDensity / 100, inp.SdLoss, inp.SdRollOff);
        // what the power asks for, whatever the typed sizes can make
        var plan = PowerPlan.Compute(inp.AveragePower * TwoWay.Lambda(inp.AskedOboDb), proc, inp.LossDb, rolloff, alpha, spec.PeakingLaw == ConductionLaw.ClassC ? bb : 0,
            inp.Compression == "both at 3 dB", inp.DieRow, spread, inp.Confidence / 100,
            inp.RollOffFrom == "from architecture" ? LedgerSource.Calculated : LedgerSource.Estimate, inp.SupplyRatio);

        Stage();
        // Heat at average power: the devices deliver the average plus the output loss, with the process knee, at the centre.
        double atDies = inp.AveragePower * Math.Pow(10, inp.LossDb / 10);
        var hotSpec = new TwoWaySpec { Centre = arch.Centre, PeakPower = atDies * TwoWay.Lambda(inp.OboDb), OboDb = inp.OboDb, Vdd = inp.First.Vdd, Knee = proc.Knee, Alpha = spec.Alpha, SupplyRatio = inp.SupplyRatio };
        var hot = Evaluator.Solve(TwoWay.Classic(hotSpec), [arch.Centre], Architecture.Drives);
        var heat = Dissipation.Average(hot, 0, atDies, inp.Distribution);

        var allowance = PeakAllowance.Compute(Math.Max(8, inp.SignalPapr), inp.AclrDbc, inp.EvmPercent);
        var dies = DiePlan.Compute(inp.Products, proc, inp.LossDb, inp.RollOffDb, inp.Compression == "both at 3 dB", inp.MaxPar, inp.Oversize / 100, inp.Existing, inp.CapMm);

        Stage();
        // the advisor's cures and the node levels are the two-way's (§6.4, §6.6): a three-way has neither yet
        bool three = spec.Family == ArchitectureFamily.ThreeWayTapped;
        Say("Trying changes that widen the band");
        var advice = three ? [] : Architecture.Advise(spec, ctx, arch);
        var nodes = three ? [] : Architecture.NodeOptions(spec, ctx);

        Stage();
        // The efficiency ledger: the rows the library calculates, in §3.1's order, the later phases' rows still to come.
        var bandF = ctx.InBand();
        // arch.Spec carries what Evaluate chose (a three-way's turn-ons)
        var idealP = Architecture.Build(arch.Spec with { Knee = false }, ctx, arch.Centre).Problem;
        var kneeP = Architecture.Build(arch.Spec with { Knee = true }, ctx, arch.Centre).Problem;
        var ledger = idealP is not null && kneeP is not null
            ? EfficiencyLedger.Compute(idealP, kneeP, bandF, Architecture.Drives, inp.Distribution)
            : EfficiencyLedger.FromValues([]);

        var cands = new (CandidateRow, ArchitectureResult, PowerPlan)[inp.Candidates.Count];
        Parallel.For(0, cands.Length, i =>
        {
            var c = inp.Candidates[i];
            var r = Architecture.Evaluate(c.Spec, ctx);
            double ca = Architecture.AlphaOf(c.Spec);
            var cp = PowerPlan.Compute(inp.AveragePower * TwoWay.Lambda(c.Spec.OboDb), proc, inp.LossDb, Math.Max(r.RollOffDb, 0), ca,
                c.Spec.PeakingLaw == ConductionLaw.ClassC ? r.Design.BreakDrive : 0, inp.Compression == "both at 3 dB", inp.DieRow, spread,
                inp.Confidence / 100, LedgerSource.Calculated, c.Spec.SupplyRatio);
            cands[i] = (c, r, cp);
        });
        Stage();
        double finalEff = inp.FinalEff > 0 ? inp.FinalEff / 100 : ledger.Rows.Count > 0 ? ledger.Final : 0.5;
        DriverBudget? driver = inp.Stages == "with driver"
            ? DriverBudget.Compute(inp.AveragePower, inp.PeakPower, inp.GainDb, finalEff, inp.InterstageDb, density: inp.DriverDensity)
            : null;
        var table = new[] { 16.0, 14, 12, 10 }.Select(g => DriverBudget.Compute(inp.AveragePower, inp.PeakPower, g, finalEff, inp.InterstageDb, density: inp.DriverDensity)).ToList();
        // DOH-14: phases 3 to 5 are built for two devices; a three-way shows them for its two-way twin, said on screen
        Phase3 dev;
        if (three)
        {
            var twin = spec with { Family = ArchitectureFamily.TwoWay, FirstTurnOn = null, SecondTurnOn = null };
            var tArch = Architecture.Evaluate(twin, ctx);
            dev = Devices.Compute(inp, tArch, widths, Architecture.Build(twin with { Knee = false }, ctx, tArch.Centre).Problem,
                Architecture.Build(twin with { Knee = true }, ctx, tArch.Centre).Problem, bandF, laws, proc.RoptMm);
        }
        else dev = Devices.Compute(inp, arch, widths, idealP, kneeP, bandF, laws, proc.RoptMm);
        return new Heavy(first, proc, plan, heat, allowance, dies, arch, archIdeal, advice, nodes, ledger, [.. cands], driver, table, finalEff, dev) { Mm = [first.MainMm, alpha * first.MainMm] };
    }

    private static void Actions(string action, Inputs inp, Heavy h, JsonObject set, JsonArray messages)
    {
        switch (action)
        {
            case "bestNode":
            {
                var best = h.Nodes.FirstOrDefault(n => n.Buildable) ?? h.Nodes.FirstOrDefault();
                if (best is null) { messages.Add(Msg("warning", "No node level could be evaluated.")); break; }
                set["path"] = best.Path == PeakingPath.HalfWave ? "180°" : "direct";
                set["node"] = best.NodeSwing;
                set["centreMode"] = "best";
                messages.Add(Msg("info", $"Node {F(best.NodeOhms, "0.00")} Ω: {F(100 * best.WorstEfficiency, "0.0")} % worst in band. Press Keep current to compare."));
                break;
            }
            case "try":
            {
                if (inp.TryRow < 1 || inp.TryRow > h.Advice.Count) { messages.Add(Msg("warning", $"There is no advice #{inp.TryRow}.", "tryRow")); break; }
                var a = h.Advice[inp.TryRow - 1];
                set["candidates"] = AppendCandidate(inp, a.Change, a.Spec);
                break;
            }
            case "keep" when inp.OnePath: set["classes"] = ClassStep.Append(inp, $"kept {inp.Classes.Count + 1}"); break;
            case "load" when inp.OnePath: ClassStep.Load(inp, set, messages); break;
            case "keep":
                set["candidates"] = AppendCandidate(inp, $"kept {inp.Candidates.Count + 1}", inp.Architecture);
                break;
            case "load":
            {
                if (inp.LoadRow < 1 || inp.LoadRow > inp.Candidates.Count) { messages.Add(Msg("warning", $"There is no row {inp.LoadRow}.", "loadRow")); break; }
                var s = inp.Candidates[inp.LoadRow - 1].Spec;
                set["obo"] = $"{F(s.OboDb, "0.##")} dB";
                set["ratio"] = RatioText(s);
                if (Math.Abs(s.SupplyRatio - inp.SupplyRatio) > 0.005) set["mainVdd"] = Inputs.Volts(Math.Round(inp.Process.Knee + inp.Process.Swing / s.SupplyRatio, 1));
                set["path"] = s.Path == PeakingPath.HalfWave ? "180°" : "direct";
                set["node"] = s.NodeSwing;
                set["slope"] = s.NodeSlope;
                set["sections"] = s.MatchSections;
                break;
            }
        }
    }

    /// <summary>A design's sizes as a ratio is typed.</summary>
    private static string RatioText(ArchitectureSpec s) => s.Family == ArchitectureFamily.ThreeWayTapped
        ? string.Join(":", (s.Currents ?? [1, 1, 1]).Select(x => F(x, "0.##"))) : Inputs.RatioOf(Architecture.AlphaOf(s));

    private static JsonArray AppendCandidate(Inputs inp, string name, ArchitectureSpec s)
    {
        var rows = new JsonArray([.. inp.Candidates.Select(c => (JsonNode)c.Cells.DeepClone())]);
        rows.Add(new JsonArray(name, $"{F(s.OboDb, "0.##")} dB", RatioText(s), F(s.SupplyRatio, "0.###"),
            s.Path == PeakingPath.HalfWave ? "180°" : "direct", F(s.NodeSwing, "0.###"), F(s.NodeSlope, "0.###"), s.MatchSections.ToString(CultureInfo.InvariantCulture), "true"));
        return rows;
    }

    // ── readouts ───────────────────────────────────────────────────────────────

    private static JsonObject Readouts(Inputs inp, Heavy h, Phase4 p4)
    {
        var r = new JsonObject();
        var p = h.Process;
        var a = h.Arch;
        string imax = p.CurrentAssumed ? $"Imax {F(p.PeakCurrentPerMm, "0.00")} A/mm (assumed)" : $"Imax {F(p.PeakCurrentPerMm, "0.00")} A/mm";
        r["processInfo"] = $"Swing {F(p.Swing, "0.0")} V, knee {F(p.Knee, "0.0")} V\n{imax}\nω·Cds·Ropt {F(p.CdsRopt(a.Centre), "0.00")} at {F(a.Centre / 1e9, "0.###")} GHz"
                           + (p.Approximate ? "\nValues approximate, Cds/mm assumed" : "");

        if (h.First is { } n) r["first"] = Table(["Quantity", "Value", "Unit"], ["", "", ""],
        [
            ["Average power", F(n.AveragePower, "0.#"), "W"],
            ["Peak power", $"{F(n.PeakPower, "0")} ({F(n.PeakDbm, "0.0")} dBm)", "W"],
            ["Periphery at rating", F(n.PeripheryMm, "0.0"), "mm"],
            ["Main device", $"{F(n.MainMm, "0.0")}, Ropt {F(n.MainRopt, "0.00")} Ω, sees {F(n.MainBackoffLoad, "0.0")} Ω at back-off", "mm"],
            ["Peaking by power", F(n.PeakingMm, "0.0"), "mm"],
            ["Derated (ledger)", $"{F(h.Plan.Ledger.TotalMm, "0.0")} ({F(h.Plan.Ledger.MainMm, "0.0")} + {F(h.Plan.Ledger.PeakingMm, "0.0")})", "mm"],
            ["Node load", $"{F(n.NodeLoad, "0.00")} Ω, {F(n.NodeRatioTo50, "0")}:1 to 50 Ω", ""],
            ["Peak current", $"{F(p.ImpliedPeakPerMm, "0.00")} class B{(p.CurrentAssumed ? " = Imax (assumed)" : "")}", "A/mm"],
        ]);

        var lr = h.Plan.Ledger.Rows.Select(x => (JsonNode)new JsonArray(x.Step, x.AddsDb, x.PeripheryMm, x.WPerMmAtConnector,
            x.Step.StartsWith("Class-C", StringComparison.Ordinal) && h.Plan.CurrentAssumed ? "calculated (Imax assumed)" : x.Source == LedgerSource.Estimate ? "estimate" : "calculated")).ToList();
        if (h.Plan.Ledger.Mm.Count == 2) lr.Add(new JsonArray("Main + peaking", null, h.Plan.Ledger.MainMm + h.Plan.Ledger.PeakingMm, null, $"{F(h.Plan.Ledger.MainMm, "0.0")} + {F(h.Plan.Ledger.PeakingMm, "0.0")} mm"));
        r["ledger"] = new JsonObject
        {
            ["columns"] = Strings(["Step", "Adds (dB)", "Total (mm)", "W/mm at connector", "Source"]), ["units"] = Strings(["", "", "", "", ""]),
            ["rows"] = new JsonArray([.. lr]),
        };
        string heat = h.Heat.Length == 2 ? $"\nHeat at average power: main {F(h.Heat[0], "0")} W ({F(h.Heat[0] / Math.Max(h.Plan.Ledger.MainMm, 1e-9), "0.0")} W/mm), peaking {F(h.Heat[1], "0")} W."
            : $"\nHeat at average power: {F(h.Heat[0], "0")} W, {F(h.Heat[0] / h.Mm[0], "0.0")} W/mm.";
        r["range"] = $"{F(100 * h.Plan.Confidence, "0")} %: {F(h.Plan.Low, "0")} to {F(h.Plan.High, "0")} mm\nFrom: {string.Join(", ", h.Plan.Ranking.Select(x => $"{x.Row} {F(100 * x.Sigma, "0.0")} %"))}.{heat}"
                     + $"\nPeak may pass P3dB by {F(h.Allowance.Db, "0.0")} dB ({h.Allowance.Binding}); kept at P3dB.";

        var d = h.Dies;
        r["dieSummary"] = d.Feasible
            ? $"{d.Sizes.Count} sizes: {string.Join(", ", d.Sizes.Select(s => F(s, "0.0")))} mm; {d.Dies} dies\nOne fewer: {(double.IsNaN(d.FewerOversize) ? "—" : F(100 * d.FewerOversize, "0") + " % oversize")}; one more: {(double.IsNaN(d.MoreOversize) ? "—" : F(100 * d.MoreOversize, "0") + " %")}\nAssumed: oversize {F(inp.Oversize, "0")} %, no split dies"
            : $"No plan within {F(inp.Oversize, "0")} % oversize and {inp.MaxPar} in parallel.";
        r["diePlan"] = new JsonObject
        {
            ["columns"] = Strings(["Product", "Device", "Needs (mm)", "Die (mm)", "×", "Oversize (%)", "Supply (V)"]), ["units"] = Strings(["", "", "", "", "", "", ""]),
            ["rows"] = new JsonArray([.. d.Grid.Select(g => (JsonNode)new JsonArray(g.Product, g.Role, Round(g.NeedMm, 1), Round(g.DieMm, 1), g.Count, Round(100 * g.Oversize, 1), Round(g.Supply, 1)))]),
        };

        if (inp.OnePath) ClassStep.Readouts(inp, h, r); else ArchitectureReadouts(inp, h, r);
        r["driver"] = DriverTable(inp, h);
        Devices.Readouts(inp, h.Arch, h.Dev, r);
        r["perFreq"] = PerFrequency(inp, h);
        r["effLedger"] = EffLedger(inp, h, p4);
        return r;
    }

    /// <summary>A Doherty's architecture: its design, node levels and advice.</summary>
    private static void ArchitectureReadouts(Inputs inp, Heavy h, JsonObject r)
    {
        var a = h.Arch;
        var ds = a.Design;
        string theta = Architecture.IsClassic(a.Spec) ? $"{F(ds.ThetaDeg, "0.0")}° (classic: θPM has nothing to gain)" : $"{F(ds.ThetaDeg, "0.0")}°, branch {(a.Spec.BranchUsed > 0 ? "θ < 90°" : "θ > 90°")}{(a.Spec.Branch == 0 ? " (picked by θPM)" : "")}";
        if (a.Spec.Family == ArchitectureFamily.ThreeWayTapped && a.Problem.Network is TappedLineNetwork tl)
        {
            var dv = a.Problem.Devices.Cast<IdealDevice>().ToArray();
            double sum = dv.Sum(d => d.PeakCurrent);
            r["arch"] = Table(["Quantity", "Value"], ["", ""],
            [
                ["Sizes", string.Join(" : ", inp.Ratio.Select(x => F(x, "0.##")))],
                ["Turn-ons", $"{F(a.Spec.FirstTurnOn ?? 0, "0.000")}, {F(a.Spec.SecondTurnOn ?? 0, "0.000")} (best average at f0, assumed)"],
                ["Lines", $"main {F(dv[0].SwingLimit / dv[0].PeakCurrent, "0.00")} Ω, trunk {F(dv[0].SwingLimit / (dv[0].PeakCurrent + dv[1].PeakCurrent), "0.00")} Ω, tap {F(dv[0].SwingLimit / sum, "0.00")} Ω"],
                ["Gain spread (f0)", $"{F(a.GainSpreadDb, "0.00")} dB"],
                ["η at the dip (f0)", $"{F(100 * a.DipEfficiency, "0.0")} %"],
                ["Worst in band", $"{F(100 * a.InBands.WorstEfficiency, "0.0")} % at {Designer.Fq(a.InBands.WorstEfficiencyAt)}"],
                ["Worst average", $"{F(100 * a.WorstAverage, "0.0")} % at {Designer.Fq(a.WorstAverageAt)}"],
                ["Bandwidth", $"{F(100 * a.Contiguous.Fraction, "0.0")} %, limited by {a.Contiguous.LimitedBy}"],
                ["Centre", $"{Designer.Fq(a.Centre)}{(a.Spec.Centre is null ? " (best)" : "")}"],
            ]);
        }
        else
        r["arch"] = Table(["Quantity", "Value"], ["", ""],
        [
            ["Main : peaking", $"1:{F(ds.Alpha, "0.##")}{(a.Spec.Alpha is null ? " (classic)" : $"; classic at {F(inp.OboDb, "0.#")} dB is {Inputs.RatioOf(inp.ClassicRatio(inp.OboDb))}")}"],
            ["Efficiency peak at", $"{F(ds.OboDb, "0.0")} dB back-off"],
            ["Peaking turns on at", $"{F(ds.BreakDrive, "0.00")} drive"],
            ["θ", theta],
            ["Gain step", $"{F(Math.Abs(ds.GainStepDb) < 0.005 ? 0 : ds.GainStepDb, "0.00")} dB"],
            ["η at the dip (f0)", $"{F(100 * a.DipEfficiency, "0.0")} %"],
            ["Worst in band", $"{F(100 * a.InBands.WorstEfficiency, "0.0")} % at {Designer.Fq(a.InBands.WorstEfficiencyAt)}"],
            ["Worst average", $"{F(100 * a.WorstAverage, "0.0")} % at {Designer.Fq(a.WorstAverageAt)}"],
            ["Bandwidth", $"{F(100 * a.Contiguous.Fraction, "0.0")} %, limited by {a.Contiguous.LimitedBy}"],
            ["Node", $"{Z(a.NodeTarget)} Ω; main {F(a.MainRopt, "0.00")} Ω"],
            ["Centre", $"{Designer.Fq(a.Centre)}{(a.Spec.Centre is null ? " (best)" : "")}"],
        ]);
        r["nodeOptions"] = new JsonObject
        {
            ["columns"] = Strings(["Output", "Node swing", "Node (Ω)", "Worst η (%)", "Main line (Ω)", "Peaking lines (Ω)", "Buildable"]), ["units"] = Strings(["", "", "", "", "", "", ""]),
            ["rows"] = new JsonArray([.. h.Nodes.Take(6).Select(x => (JsonNode)new JsonArray(x.Path == PeakingPath.HalfWave ? "180°" : "direct", Round(x.NodeSwing, 2),
                Round(x.NodeOhms, 2), Round(100 * x.WorstEfficiency, 1), Round(x.MainLineOhms, 1),
                x.Path == PeakingPath.HalfWave ? $"{F(x.PeakingLine1Ohms, "0.0")}, {F(x.PeakingLine2Ohms, "0.0")}" : "—", x.Buildable ? "yes" : "hard (assumed 2–120 Ω)"))]),
        };
        r["advice"] = new JsonObject
        {
            ["columns"] = Strings(["#", "Change", "Cures", "Worst η (pts)", "BW (pts)", "η at f0 (pts)", "Gain step (dB)", "Periphery ×", "Costs"]),
            ["units"] = Strings(["", "", "", "", "", "", "", "", ""]),
            ["rows"] = new JsonArray([.. h.Advice.Select((x, i) => (JsonNode)new JsonArray(i + 1, x.Change + (x.NeedsSecondSupply ? " (needs a second supply)" : ""), x.Cause,
                Round(100 * x.Gain, 1), Round(100 * x.BandwidthGain, 1), Round(100 * x.CentreChange, 1), Round(x.GainStepDb, 2), Round(x.PeripheryFactor, 2), x.Cost))]),
        };

        r["compareTable"] = new JsonObject
        {
            ["columns"] = Strings(["Name", "Worst η (%)", "At", "Worst avg η (%)", "BW (%)", "Gain step (dB)", "Periphery (mm)", "Worst peak (dB)", "Supplies", "Pareto"]),
            ["units"] = Strings(["", "", "Hz", "", "", "", "", "", "", ""]),
            ["rows"] = CompareRows(inp, h),
        };

    }

    internal static List<(string Name, ArchitectureResult R, double Mm)> Entries(Inputs inp, Heavy h)
    {
        var o = new List<(string, ArchitectureResult, double)> { ("present", h.Arch, h.Plan.Ledger.TotalMm) };
        foreach (var (row, res, plan) in h.Candidates) if (row.On) o.Add((row.Name, res, plan.Ledger.TotalMm));
        return o;
    }

    private static JsonArray CompareRows(Inputs inp, Heavy h)
    {
        var e = Entries(inp, h);
        var pareto = Architecture.Pareto([.. e.Select(x => (x.R.Contiguous.Fraction, x.R.InBands.WorstEfficiency))]);
        return new JsonArray([.. e.Select((x, i) => (JsonNode)new JsonArray(x.Name, Round(100 * x.R.InBands.WorstEfficiency, 1), x.R.InBands.WorstEfficiencyAt,
            Round(100 * x.R.WorstAverage, 1), Round(100 * x.R.Contiguous.Fraction, 1),
            x.R.Spec.Family == ArchitectureFamily.ThreeWayTapped ? (JsonNode)"—" : Round(x.R.Design.GainStepDb, 2), Round(x.Mm, 1),
            Round(x.R.InBands.WorstPeakDb, 2), Math.Abs(x.R.Spec.SupplyRatio - 1) > 1e-9 ? 2 : 1, pareto[i] ? "✓" : ""))]);
    }

    private static JsonObject DriverTable(Inputs inp, Heavy h)
    {
        var rows = new JsonArray();
        foreach (var b in h.DriverTable.Append(h.Driver).OfType<DriverBudget>())
            rows.Add(new JsonArray(b == h.Driver ? $"{F(b.GainDb, "0.#")} dB (assumed)" : $"{F(b.GainDb, "0.#")} dB", Round(b.AverageW, 1), $"{F(b.PeakLowW, "0")} to {F(b.PeakHighW, "0")}",
                $"{F(b.MmLow, "0.0")} to {F(b.MmHigh, "0.0")}", $"{F(100 * b.LineupLow, "0.0")} to {F(100 * b.LineupHigh, "0.0")}"));
        return new JsonObject
        {
            ["columns"] = Strings(["Final gain", "Driver avg (W)", "Driver peak (W)", "Driver (mm)", $"Lineup η (%), final {F(100 * h.FinalEfficiency, "0.0")} %"]),
            ["units"] = Strings(["", "", "", "", ""]),
            ["rows"] = rows,
        };
    }

    private static JsonObject PerFrequency(Inputs inp, Heavy h)
    {
        bool actual = inp.View92 != "at output power";
        var g = h.Arch.Grid;
        var rows = new JsonArray();
        var display = Plots.DisplayIndices(h);
        foreach (int fi in display)
        {
            var v = actual ? h.Arch.AtActualPeak[fi] : h.Arch.AtOutputPower[fi];
            var a = h.Arch.AtOutputPower[fi];
            rows.Add(new JsonArray(g.Frequencies[fi], Round(a.PeakPower, 0), Round(a.HeadroomDb, 2), Round(100 * v.Efficiency, 1), Round(100 * v.AverageEfficiency, 1),
                Round(actual ? v.AverageDelivered : inp.AveragePower, 0), a.LacksHeadroom ? "lacks headroom" : ""));
        }
        return new JsonObject
        {
            ["columns"] = Strings(["Frequency", "Peak", "Headroom (dB)", $"η@{F(inp.OboDb, "0.#")} dB (%)", "Average η (%)", "Delivers", ""]),
            ["units"] = Strings(["Hz", "W", "", "", "", "W", ""]),
            ["rows"] = rows,
        };
    }

    /// <summary>The Frequency slider spans the bands with a margin either side, notched at each band's edges.</summary>
    private static JsonObject FrequencySlider(Inputs inp)
    {
        double low = inp.BandRanges.Min(b => b.Low), high = inp.BandRanges.Max(b => b.High);
        double margin = Math.Max(0.25 * (high - low), 0.03 * (low + high) / 2);
        return new JsonObject
        {
            ["min"] = Math.Round((low - margin) / 1e6) * 1e6, ["max"] = Math.Round((high + margin) / 1e6) * 1e6,
            ["notches"] = new JsonArray([.. inp.BandRanges.SelectMany(b => new[] { b.Low, b.High }).Distinct().Select(f => (JsonNode)f)]),
            ["bands"] = new JsonArray([.. inp.BandRanges.Select(b => (JsonNode)new JsonArray(b.Low, b.High))]),
        };
    }

    /// <summary>The views a step makes only once it has something to show.</summary>
    private static readonly string[] LaterViews = ["resonance", "level2", "level2ph", "baseband", "inSmith", "inBias", "drvSmith", "hbDrive", "rvBase", "rvPcb", "emEff", "emGain"],
        LaterOfTwo = ["hbMap", "rvPaths", "rvWhole", "rvLoad0", "rvLoad1", "rvLoad2", "rvGate0", "rvGate1", "rvPhase", "emLoad0", "emLoad1", "emLoad2"], LaterOfOne = ["hbBias", "hbIm3", "rvLoadOne0", "rvLoadOne1", "rvGateOne0", "rvWholeOne", "emLoadOne0", "emLoadOne1"];

    // ── the scoreboard: the design against its specification ───────────────────

    private static readonly string[] Grades = ["good", "fair", "poor", "bad"];

    /// <summary>How well a result meets its target: good at no shortfall, then fair and poor up to the two limits, and bad past them.</summary>
    internal static string Grade(double shortfall, double fair, double poor) => shortfall <= 1e-9 ? "good" : shortfall <= fair ? "fair" : shortfall <= poor ? "poor" : "bad";

    internal static JsonObject Judged(string text, string state) => new() { ["text"] = text, ["state"] = state };

    /// <summary>The worst grade on the board: the step's own state.</summary>
    internal static string Worst(JsonArray rows)
        => Grades[rows.OfType<JsonArray>().Select(r => r[1] is JsonObject c ? Math.Max(0, Array.IndexOf(Grades, (string?)c["state"])) : 0).DefaultIfEmpty(0).Max()];

    private static JsonObject Score(Inputs inp, Heavy h, Phase4 p4, List<string> heat)
    {
        string from = p4.Source.StartsWith("optimized", StringComparison.Ordinal) ? "Output Assembly" : "Output Assembly, not optimized";
        double spec = 10 * Math.Log10(inp.PeakPower * 1000), eff = 100 * p4.WorstEff, mhz = p4.Baseband.Min(b => b.BelowLimitUpTo);
        double need = p4.SpacingHz;
        // with no baseband network there is nothing to hold to the limit
        bool on = p4.Design.Paths.All(q => q.HasShunt && q.Decoupling.On);
        string upTo = double.IsInfinity(mhz) ? "all" : $"to {F(mhz / 1e6, "0")} MHz";
        return new JsonObject
        {
            ["columns"] = Strings(["Worst in band", "Result", "Target", "From"]), ["units"] = Strings(["", "", "", ""]),
            ["rows"] = new JsonArray(
                new JsonArray("Peak power", Judged($"{F(spec + p4.WorstPeakDb, "0.0")} dBm", Grade(-inp.TolDb - p4.WorstPeakDb, 0.5, 1.5)), $"{F(spec - inp.TolDb, "0.0")} dBm", from),
                inp.OnePath ? new JsonArray("η at the peak", $"{F(100 * ClassStep.AtPeak(p4), "0")} %", "—", from)
                    : new JsonArray($"η at {F(inp.OboDb, "0.#")} dB back-off", Judged($"{F(eff, "0")} %", Grade(inp.Floor - eff, 3, 8)), $"{F(inp.Floor, "0")} %", from),
                new JsonArray("Average η", inp.OnePath ? Judged($"{F(100 * p4.WorstAvg, "0.0")} %", Grade(inp.Floor - 100 * p4.WorstAvg, 2, 5)) : $"{F(100 * p4.WorstAvg, "0")} %", inp.OnePath ? $"{F(inp.Floor, "0")} %" : "—", from),
                new JsonArray("Baseband below 1 Ω", on ? Judged(upTo, Grade(1 - mhz / need, 0.3, 0.6)) : upTo, $"{F(need / 1e6, "0")} MHz", from),
                new JsonArray($"Wires, {(inp.TempAt == "CW peak" ? "CW peak" : "average power")}", heat.Any(x => x.EndsWith(Networks.NoHost, StringComparison.Ordinal)) ? "—" : heat.Count > 0 ? Judged("too hot: " + string.Join(", ", heat), "bad") : Judged("within limit", "good"), $"{F(inp.WireLimit, "0")} °C", from),
                new JsonArray("Gate width", $"{F(h.Plan.Ledger.TotalMm, "0")} mm", "—", "Power Ledger")),
        };
    }

    private static JsonObject EffLedger(Inputs inp, Heavy h, Phase4 p4)
    {
        var rows = new JsonArray();
        foreach (var x in h.Ledger.Rows)
            rows.Add(new JsonArray(x.Label, Round(100 * x.Value, 1), rows.Count == 0 ? null : Round(100 * x.Change, 1), inp.OnePath ? "Load and Class" : "Architecture"));
        if (double.IsFinite(h.Dev.OffStateEfficiency) && h.Ledger.Rows.Count > 0)
            rows.Add(new JsonArray("peaking off-state loading", Round(100 * h.Dev.OffStateEfficiency, 1), Round(100 * (h.Dev.OffStateEfficiency - h.Ledger.Final), 1), "Device Effects, Cds + Cgd absorbed"));
        double before = double.IsFinite(h.Dev.OffStateEfficiency) ? h.Dev.OffStateEfficiency : h.Ledger.Rows.Count > 0 ? h.Ledger.Final : double.NaN;
        rows.Add(new JsonArray("output network, wires, leads, loss", Round(100 * p4.WorstAvg, 1), double.IsFinite(before) ? Round(100 * (p4.WorstAvg - before), 1) : null,
            p4.Source.StartsWith("optimized", StringComparison.Ordinal) ? "Output Assembly" : "Output Assembly, not optimized"));
        if (p4.PhysicalAvg is { } phys)
            rows.Add(new JsonArray("wires made physical (wBond)", Round(100 * phys, 1), Round(100 * (phys - p4.WorstAvg), 1), "Output Assembly, Simulate wires"));
        foreach (var later in new[] { ("harmonics", "Circuit"), ("nonlinear models", "Circuit"), ("back-off for ACLR after DPD", "Linearized") })
            rows.Add(new JsonArray(later.Item1, null, null, later.Item2));
        if (h.Driver is { } d)
            rows.Add(new JsonArray("lineup with the driver", $"{F(100 * d.LineupLow, "0.0")} to {F(100 * d.LineupHigh, "0.0")}", Round(100 * (0.5 * (d.LineupLow + d.LineupHigh) - h.FinalEfficiency), 1), "Driver, gain assumed"));
        return new JsonObject
        {
            ["columns"] = Strings(["Average η, worst in band", "%", "Change", "From"]), ["units"] = Strings(["", "", "", ""]),
            ["rows"] = rows,
        };
    }

    private static string Notes(Inputs inp, Heavy h)
    {
        var a = h.Arch;
        var g = a.Grid;
        var o = new List<string>();
        // The main's load at the break drive against Ropt/βB, worst in the bands.
        double want = a.MainRopt / a.Design.BreakDrive;
        double worstDev = 0, worstF = 0; Complex worstZ = 0;
        var bands = inp.BandRanges;
        var bdrive = new[] { Math.Min(1, a.Design.BreakDrive) };
        var gb = Evaluator.Solve(a.Problem, g.Frequencies, bdrive);
        for (int fi = 0; fi < g.Nf; fi++)
        {
            double f = g.Frequencies[fi];
            if (!bands.Any(b => f >= b.Low * (1 - 1e-12) && f <= b.High * (1 + 1e-12))) continue;
            var z = gb.LoadAt(fi, 0, 0);
            double dev = (z - want).Magnitude / want;
            if (dev > worstDev) { worstDev = dev; worstF = f; worstZ = z; }
        }
        if (worstF > 0)
            o.Add($"At {Designer.Fq(worstF)} the main sees {Z(worstZ)} Ω instead of {F(want, "0.0")} Ω at {F(inp.OboDb, "0.#")} dB back-off.");
        foreach (var v in a.AtOutputPower.Where(v => v.LacksHeadroom).Take(3))
            o.Add($"At {Designer.Fq(v.Frequency)} the peak is {F(-v.HeadroomDb, "0.0")} dB short of {F(inp.PeakPower, "0")} W: the signal's peaks clip.");
        var first = h.First!;
        o.Add($"Node {F(first.NodeLoad, "0.00")} Ω with the peaking device on it: {F(first.NodeRatioTo50, "0")}:1 to 50 Ω.");
        if (h.Process.Supply < 40) o.Add($"{F(h.Process.Supply, "0")} V: the node is {F(first.NodeLoad, "0.00")} Ω at this power, a hard output match.");
        return string.Join("\n", o) + Assumed(inp, h);
    }

    private static string Assumed(Inputs inp, Heavy h)
    {
        var assumed = new List<string>();
        if (h.Process.CurrentAssumed) assumed.Add($"Imax {F(h.Process.PeakCurrentPerMm, "0.00")} A/mm");
        if (h.Process.Approximate) assumed.Add($"{h.Process.Name} values");
        if (inp.Stages == "with driver") assumed.Add($"final gain {F(inp.GainDb, "0.#")} dB");
        return assumed.Count > 0 ? "\nAssumed: " + string.Join("; ", assumed) + "." : "";
    }

    private static JsonObject? Circuit(string action, JsonNode? id, Inputs inp, Heavy h, JsonNode? state, JsonArray messages)
    {
        var p4 = Networks.Compute(inp, h, state);
        // a bench runs a single-input design through its splitter, designed first when it has not been
        var (q, kept) = action is "runBench" or "runDpd" or "runAverage" ? InputStep.Ensure(inp, h, id, p4, state, messages) : (InputStep.Compute(inp, p4, state), null);
        var acted = CircuitStep.Act(action, id, inp, p4, q, state, messages);
        if (kept is null) return acted;
        foreach (var (k, v) in acted ?? []) kept[k] = v?.DeepClone();
        return kept;
    }

    /// <summary><c>commit</c> (Place in workspace, §9.1): the design's cells, staged, with the state recording them.</summary>
    public static JsonObject Commit(JsonObject msg)
    {
        if (Versions.Two(msg["state"]) && (string?)msg["params"]?["version"] != Versions.Now(msg["state"])) throw new ArgumentException("The version is being changed: place it once it is shown.");
        OfType(msg);
        FormFactor.Apply(msg, [], []);
        var inp = Inputs.Read(msg["params"] as JsonObject ?? new JsonObject());
        var state = msg["state"];
        Versions.Known(state, CircuitStep.Name(inp));
        var (laws, stamp, _) = ModelStep.FromState(inp, state);
        string key = inp.HeavyKey() + stamp;
        if (_key != key || _heavy is null) { _heavy = Compute(inp, laws); _key = key; }
        Say("Writing the amplifier's cells");
        var p4 = Networks.Compute(inp, _heavy, state);
        var said = new JsonArray();
        Networks.Package(inp, _heavy, msg["id"]);
        var (q, kept) = InputStep.Ensure(inp, _heavy, msg["id"], p4, state, said);
        if (kept is not null)
        {
            var merged = state is JsonObject old ? (JsonObject)old.DeepClone() : new JsonObject();
            foreach (var (k, v) in kept) merged[k] = v?.DeepClone();
            state = merged;
        }
        var placed = CircuitStep.Commit(msg["id"], inp, _heavy, p4, q, state, Staging ?? Path.GetTempPath());
        // a die has an input of its own: the level-1 one beside it says nothing of it
        if (DieStep.Can(inp)) foreach (var m in said.OfType<JsonObject>().Where(m => ((string?)m["text"])?.StartsWith("Input designed", StringComparison.Ordinal) == true).ToList()) said.Remove(m);
        else if (InputStep.Shortfall(q) is { } less) said.Add(Msg("warning", less));
        foreach (var m in said.OfType<JsonObject>())
        {
            // a design placed part way is a start: what did not work out on the way is said, and does not stop it
            var note = (JsonObject)m.DeepClone();
            if ((string?)note["severity"] == "error") note["severity"] = "warning";
            ((JsonArray)placed["messages"]!).Add(note);
        }
        return placed;
    }

    private static JsonObject Steps(Inputs inp, Heavy h, Phase4 p4)
    {
        bool bandsOk = inp.Bands.All(b => b.Problem is null);
        return new JsonObject
        {
            ["target"] = bandsOk ? "done" : "attention",
            ["form"] = inp.Form.Length > 0 ? "done" : "notStarted",
            ["process"] = h.Process.Knee >= 0 ? "done" : "attention",
            ["ledger"] = "done",
            [inp.OnePath ? "class" : "arch"] = h.Arch.Refusal is not null || !h.Arch.InBands.Pass ? "attention" : "done",
            ["cand"] = inp.Candidates.Count + inp.Classes.Count == 0 ? "notStarted" : "done",
            ["driver"] = inp.Stages == "with driver" ? "done" : "notStarted",
            ["devices"] = Devices.Status(h.Dev), ["chain"] = h.Dev.RowProblems.Count > 0 ? "attention" : "done",
            ["dies3"] = Devices.StabilityStatus(inp, h.Dev), ["friendly"] = h.Dev.Friendly is null ? "notStarted" : "done",
            ["networks"] = p4.Source.StartsWith("optimized", StringComparison.Ordinal) ? (p4.RoomProblem is null ? "done" : "attention") : "notStarted", ["linearized"] = "notStarted",
        };
    }

    // ── helpers ────────────────────────────────────────────────────────────────

    internal static JsonObject Table(string[] cols, string[] units, string[][] rows)
        => new() { ["columns"] = Strings(cols), ["units"] = Strings(units), ["rows"] = new JsonArray([.. rows.Select(r => (JsonNode)Strings(r))]) };

    internal static JsonArray Strings(IEnumerable<string> s) => new([.. s.Select(x => (JsonNode)x)]);

    internal static JsonNode? Round(double v, int digits) => double.IsFinite(v) ? JsonValue.Create(Math.Round(v, digits) + 0.0) : null;

    internal static string Z(Complex z) => $"{F(z.Real, "0.00")}{(z.Imaginary < 0 ? " − " : " + ")}j{F(Math.Abs(z.Imaginary), "0.00")}";

    internal static JsonObject Msg(string severity, string text, string? param = null, int row = 0, string? column = null)
    {
        var m = new JsonObject { ["severity"] = severity, ["text"] = text };
        if (param is not null) m["param"] = param;
        if (row > 0) m["row"] = row;
        if (column is not null) m["column"] = column;
        return m;
    }
}
