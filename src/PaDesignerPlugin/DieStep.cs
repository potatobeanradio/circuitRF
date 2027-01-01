// A single path on one die (form factor MMIC): Design die sizes every spiral, capacitor, line and resistor in the die's own process, tunes the output
// to the load the design asks for on circuitRF's models of those parts, and the input to the gate's impedance in harmonic balance. The page says at
// every change whether the die that is typed holds it, on the outlines the part generators draw.
using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CircuitRF.PaDesign;

namespace CircuitRF.PaDesign.Plugin;

internal static partial class DieStep
{
    private static string F(double v, string fmt) => v.ToString(fmt, CultureInfo.InvariantCulture);
    private const string Automatic = "Automatic";

    /// <summary>Every value of a die: its name, what it is, its unit on the page and what one of that is in base SI.</summary>
    internal static readonly (string Name, string What, string Unit, double One)[] Values =
    [
        ("No", "Output spiral, turns", "", 1), ("Do", "Output spiral, opening", "µm", 1e-6), ("Lo", "Output line", "µm", 1e-6), ("Hs", "Output inductor off the die", "nH", 1e-9),
        ("Co", "Output capacitor", "pF", 1e-12), ("So", "Output stub", "µm", 1e-6), ("Cbo", "Output blocking capacitor", "pF", 1e-12),
        ("Nf", "Feed spiral, turns", "", 1), ("Df", "Feed spiral, opening", "µm", 1e-6), ("Lf", "Feed line", "µm", 1e-6), ("Hf", "Feed inductor off the die", "nH", 1e-9),
        ("Cby", "Drain supply capacitor", "pF", 1e-12),
        ("Ni", "Input spiral, turns", "", 1), ("Di", "Input spiral, opening", "µm", 1e-6), ("Li", "Input line", "µm", 1e-6), ("Hi", "Input inductor off the die", "nH", 1e-9),
        ("Ci", "Input capacitor", "pF", 1e-12), ("Si", "Input stub", "µm", 1e-6), ("Cbi", "Input blocking capacitor", "pF", 1e-12),
        ("Nc", "Combiner spiral, turns", "", 1), ("Dc", "Combiner spiral, opening", "µm", 1e-6), ("Lc", "Combiner line", "µm", 1e-6), ("Wc", "Combiner line, width", "µm", 1e-6), ("Hc", "Combiner inductor off the die", "nH", 1e-9),
        ("Cm", "Capacitor at the main drain", "pF", 1e-12), ("Nm", "Main drain's shunt spiral, turns", "", 1), ("Dm", "Main drain's shunt spiral, opening", "µm", 1e-6), ("Lm", "Main drain's shunt line", "µm", 1e-6),
        ("Hm", "Main drain's shunt inductor off the die", "nH", 1e-9), ("Cmb", "Its blocking capacitor", "pF", 1e-12),
        ("Ni2", "Peaking input spiral, turns", "", 1), ("Di2", "Peaking input spiral, opening", "µm", 1e-6), ("Li2", "Peaking input line", "µm", 1e-6), ("Hi2", "Peaking input inductor off the die", "nH", 1e-9),
        ("Ci2", "Peaking input capacitor", "pF", 1e-12), ("Si2", "Peaking input stub", "µm", 1e-6), ("Cbi2", "Peaking input blocking capacitor", "pF", 1e-12), ("Rg2", "Peaking gate resistor", "Ω", 1),
        ("Na", "Splitter's main spiral, turns", "", 1), ("Da", "Splitter's main spiral, opening", "µm", 1e-6), ("La", "Splitter's main line", "µm", 1e-6), ("Wa", "Splitter's main line, width", "µm", 1e-6), ("Ha", "Splitter's main inductor off the die", "nH", 1e-9),
        ("Nb", "Splitter's peaking spiral, turns", "", 1), ("Db", "Splitter's peaking spiral, opening", "µm", 1e-6), ("Lb", "Splitter's peaking line", "µm", 1e-6), ("Wb", "Splitter's peaking line, width", "µm", 1e-6), ("Hb", "Splitter's peaking inductor off the die", "nH", 1e-9),
        ("Nd", "Delay spiral, turns", "", 1), ("Dd", "Delay spiral, opening", "µm", 1e-6), ("Ld", "Delay line", "µm", 1e-6), ("Wd", "Delay line, width", "µm", 1e-6), ("Hd", "Delay inductor off the die", "nH", 1e-9),
        ("Csi", "Splitter capacitor, input", "pF", 1e-12), ("Csm", "Splitter capacitor, main", "pF", 1e-12), ("Csp", "Splitter capacitor, peaking", "pF", 1e-12), ("Csd", "Delay capacitor", "pF", 1e-12), ("Ri", "Splitter resistor", "Ω", 1),
        ("Rg", "Gate resistor", "Ω", 1), ("Rb", "Gate supply resistor", "Ω", 1), ("Cgb", "Gate supply capacitor", "pF", 1e-12),
    ];
    internal static double One(string name) => Values.First(v => v.Name == name).One;

    public static bool Can(Inputs inp) => !inp.ThreeWay && inp.Form == FormFactor.Mmic;
    /// <summary>Whether the die has been designed, so that Place writes it.</summary>
    public static bool On(Inputs inp) => Can(inp) && inp.DieParts.Count > 0 && inp.DieTechnology is not null;

    /// <summary>The die's process, as its technology states it.</summary>
    internal static DieProcess Process(Inputs inp)
    {
        if (inp.DieTechnology is not { } t) throw new ArgumentException("Pick the Die technology: an MMIC process.");
        double? Constant(string name) => t["constants"]?[name] is JsonValue v ? (double)v : null;
        double? Rule(string name) => (t["rules"] as JsonArray ?? []).OfType<JsonObject>().Where(r => ((string?)r["name"] ?? "").Contains(name, StringComparison.OrdinalIgnoreCase)).Select(r => (double?)r["value"]).FirstOrDefault();
        string id = (string?)t["id"] ?? inp.DieTech;
        // the lines are on the metal the transistor's pads are on: the lowest above the substrate
        if ((t["stackup"] as JsonArray ?? []).OfType<JsonObject>().LastOrDefault(l => (string?)l["kind"] == "conductor" && (bool?)l["isGround"] != true) is not { } metal
            || Constant("MimCapDensity") is not { } density || Constant("TfrSheetResistance") is null)
            throw new ArgumentException($"{id} has no capacitor or no resistor film. Pick an MMIC process as the Die technology.");
        string name = (string)metal["name"]!;
        double? volts = Constant("MimVoltageLimit"), amps = Constant(name + "CurrentLimit"), edge = Rule("Die Edge");
        return new()
        {
            Ref = inp.DieTech, Density = density, Volts = volts, Metal = name, Current = amps, Least = Rule(name + " Min Width") ?? 5e-6, Edge = edge ?? 50e-6,
            Er = DieTechnology.Er(inp), Height = (t["stackup"] as JsonArray ?? []).OfType<JsonObject>().Where(l => (string?)l["kind"] == "dielectric").Max(l => (double?)l["thickness"]) ?? 100e-6,
            Missing = [.. new[] { (volts, "the capacitor's voltage limit"), (amps, $"{name}'s current limit"), (edge, "a distance from the die's edge") }.Where(q => q.Item1 is null).Select(q => q.Item2)],
        };
    }

    /// <summary>A quarter wave on the die, m.</summary>
    private static double Quarter(double er, double f) => 299792458 / (4 * f * Math.Sqrt(0.62 * er + 0.38));

    /// <summary>What the matches are made of where the choice is Automatic: lines where a quarter wave is less than a third of the die's longer side (of
    /// 3 mm where none is typed, 4.5 mm for two paths), spirals where the one in the signal's way resonates well above twice the frequency, else a line loaded by capacitors. The
    /// drain feed is not asked: it is there to resonate the transistor's capacitance, and its own only adds to that.</summary>
    internal static (DieMatch How, string Why) Choose(double quarter, double longer, double resonance, double f0, bool two = false)
    {
        double side = longer > 0 ? longer : two ? 4.5e-3 : 3e-3;
        string wave = $"a quarter wave is {F(quarter * 1e3, "0.0")} mm";
        if (quarter < side / 3) return (DieMatch.Distributed, wave);
        return resonance > 2.5 * f0 ? (DieMatch.Lumped, $"{wave}, the output spiral resonates near {F(resonance / 1e9, "0")} GHz")
            : (DieMatch.Loaded, $"{wave}, and an output spiral would resonate near {F(resonance / 1e9, "0")} GHz");
    }

    /// <summary>The die with the lines between its blocks, where they are part of a match made of lines: they follow the floor plan, and that the values.</summary>
    internal static DieSpec Joined(Inputs inp, DieSpec s, JsonNode? id) =>
        Designer.Host is null || s.Output == DieMatch.Lumped && s.Input == DieMatch.Lumped ? s : s with { Ways = FloorStep.Of(inp, s, id).Ways };

    /// <summary>The die as its settings and the first formulas make it; the values typed or tuned in their place.</summary>
    internal static (DieSpec Spec, string Why) Spec(Inputs inp, Phase4 p4, PlaceSpec place, JsonNode? id = null) => Unjoined(inp, p4, place) is var (s, why) ? (Joined(inp, s, id), why) : default;

    private static (DieSpec Spec, string Why) Unjoined(Inputs inp, Phase4 p4, PlaceSpec place)
    {
        var process = Process(inp);
        if (inp.Paths.Any(q => q.Dies > 1)) throw new ArgumentException("On one die each path is one transistor: set its dies to 1.");
        place = place with { Problem = PaDie.Whole(place.Problem, [.. p4.Design.Paths.Select(q => q.Cds)]) };
        if (!inp.OnePath) return SpecOfTwo(inp, p4, place, process);
        var p = place.Problem;
        var dev = (Level1Device)p.Devices[0];
        double w0 = 2 * Math.PI * p.Centre, er = DieTechnology.Er(inp), quarter = Quarter(er, p.Centre);
        double r = 1 / (1 / p.Network.At(p.Centre).Z[0, 0]).Real, vdd = dev.Vdd;
        // the currents of the power the heat check is made at
        double power = inp.TempAt == "CW peak" ? inp.PeakPower : inp.AveragePower;
        double eff = Math.Max(0.1, p4.Grid.EfficiencyAtPower(p4.Grid.Nf / 2, Math.Min(power, 0.999 * p4.Grid.PeakPower(p4.Grid.Nf / 2))).Efficiency);
        double dc = power / eff / vdd, swing = Math.Sqrt(2 * power * r);
        // a load above 50 Ω takes some of the device's capacitance as its match's own; the feed resonates the rest
        double own = r > 50 ? Math.Sqrt(r / 50 - 1) / (w0 * r) : 0, feed = 1 / (w0 * w0 * Math.Max(PaDie.Inside(dev) - own, 0.2 * PaDie.Inside(dev)));
        double q = Math.Sqrt(Math.Max(r, 50) / Math.Min(r, 50) - 1), series = q * Math.Min(r, 50) / w0;
        double wf = PaDie.Width(process, dc, swing / (w0 * feed)), ws = PaDie.Width(process, 0, Math.Sqrt(2 * power / r));
        feed = Math.Min(feed, 6e-9);
        double rg = place.Models is { } models && models[0].GateOhm > 0.01 ? models[0].GateOhm : Math.Max(0.5, inp.GateRMm / dev.WidthMm);
        double rin = dev.Rin + rg, qi = Math.Sqrt(Math.Max(50 / rin - 1, 0.1)), gate = (qi * rin + 1 / (w0 * dev.Cgs)) / w0;
        var (nf, df) = PaDie.SpiralFor(feed, wf, er);
        var (no, dO) = PaDie.SpiralFor(series, ws, er);
        var (ni, di) = PaDie.SpiralFor(gate, 10e-6, er);
        double worst = PaDie.Spiral(no, dO, ws, er).Resonance;
        var auto = Choose(quarter, Math.Max(inp.DieW, inp.DieH), worst, p.Centre);
        DieMatch How(string choice) => choice switch { "Lumped" => DieMatch.Lumped, "Loaded line" => DieMatch.Loaded, "Distributed" => DieMatch.Distributed, _ => auto.How };
        var set = new Dictionary<string, double>
        {
            ["No"] = no, ["Do"] = dO, ["Hs"] = series, ["Lo"] = Math.Min(series * w0 / 55 * quarter * 2 / Math.PI, quarter), ["Co"] = r < 50 ? q / 50 / w0 : 0.05e-12, ["So"] = 0.4 * quarter,
            ["Cbo"] = 1 / (w0 * 5), ["Nf"] = nf, ["Df"] = df, ["Hf"] = feed, ["Lf"] = quarter * 2 / Math.PI * Math.Atan(w0 * feed / 50), ["Cby"] = 1 / (w0 * 3),
            ["Ni"] = ni, ["Di"] = di, ["Hi"] = gate, ["Li"] = Math.Min(gate * w0 / 80 * quarter * 2 / Math.PI, quarter), ["Ci"] = qi / 50 / w0, ["Si"] = 0.6 * quarter, ["Cbi"] = 1 / (w0 * 5),
            ["Rg"] = rg, ["Rb"] = 50, ["Cgb"] = 1 / (w0 * 5), [PaDie.Sheet] = (double)inp.DieTechnology!["constants"]!["TfrSheetResistance"]!,
        };
        foreach (var (part, value) in inp.DieParts) set[part] = value * One(part);
        var s = new DieSpec
        {
            Place = Driven(inp, place), Process = process, Output = How(inp.DieOut), Input = How(inp.DieIn), Off = inp.DieOff,
            FeedW = wf, SeriesW = ws, OutVolts = vdd + Math.Sqrt(2 * inp.PeakPower * 50), Set = set,
        };
        return (s with { Pads = FloorStep.Pads(inp, s), PadPitch = inp.PadPitch }, auto.Why);
    }

    private static PlaceSpec Driven(Inputs inp, PlaceSpec place) => inp.DieDrive > 0 ? place with { DrivePower = 1e-3 * Math.Pow(10, inp.DieDrive / 10) } : place;

    /// <summary>The die's cells for Place, with their layouts, and what the design's state holds of them after it.</summary>
    public static (IReadOnlyList<PlacedCell> Cells, JsonObject? Floor) Cells(Inputs inp, Phase4 p4, PlaceSpec place, JsonNode? id, JsonNode? state, JsonArray notes)
    {
        var s = Spec(inp, p4, place, id).Spec;
        if (Designer.Host is null) return (PaDie.Cells(s), null);
        var floor = FloorStep.Of(inp, s, id);
        foreach (string say in floor.Problems) notes.Add(Designer.Msg("warning", say));
        if (place.Models is null) notes.Add(Designer.Msg("warning", "The die has no layout: a level-1 device has none. Pick a model under Device Effects."));
        var (keep, after) = FloorStep.Placing(inp, s, floor, state);
        after["made"] = DieEmStep.Made(inp, p4, s);
        IReadOnlyList<PlacedCell> die = [.. PaDie.Cells(s, floor, FloorStep.Layers(inp, s), keep), .. DieEmStep.Placed(inp, p4, s, state, notes)];
        return ([.. die, .. MountStep.Placed(inp, p4, place, die, id, state, notes)], after);
    }

    // ── does it fit ─────────────────────────────────────────────────────────────

    private static readonly Dictionary<string, (IReadOnlyList<FloorPart> Parts, IReadOnlyList<string> Notes)> Outlines = [];
    /// <summary>The block a ground via of the pads is drawn under.</summary>
    internal const string Via = "pads";

    /// <summary>Each part's drawn box and pins, from circuitRF's own generators; the transistor's and a ground via's with them.</summary>
    internal static (IReadOnlyList<FloorPart> Parts, IReadOnlyList<string> Notes) Drawn(Inputs inp, DieSpec s, JsonNode? id)
    {
        var parts = s.Blocks.Where(b => s.On(b.Block)).SelectMany(b => PaDie.Parts(s, b.Block)).ToList();
        foreach (var (t, k) in s.Transistors.Select((t, k) => (t, k)))
        {
            double mm = ((Level1Device)s.Place.Problem.Devices[k]).WidthMm, unit = ModelStep.UnitWidth(inp) is { } um ? um * 1e-6 : 75e-6;
            int fingers = s.Place.Models?[k].Fingers ?? Math.Max(2, 2 * (int)Math.Round(mm * 1e-3 / unit / 2));
            parts.Add(new(t.Block, t.Name, "ComposedFET", new Dictionary<string, double> { ["N"] = fingers, ["W"] = unit }, ""));
        }
        parts.Add(new(Via, "V", "VIAGND", new Dictionary<string, double>(), ""));
        var call = new JsonObject
        {
            ["call"] = "outline", ["technology"] = inp.DieTech, ["parts"] = new JsonArray([.. parts.Select(q =>
            {
                var o = new JsonObject { ["part"] = q.Type, ["params"] = new JsonObject(q.Values.Select(v => KeyValuePair.Create(v.Key, (JsonNode?)v.Value))) };
                if (q.Line) o["layer"] = s.Process.Metal;
                return (JsonNode)o;
            })]),
        };
        string key = call.ToJsonString();
        if (Outlines.TryGetValue(key, out var had)) return had;
        var reply = Designer.Host!(id, call);
        if (reply["parts"] is not JsonArray drawn) throw new ArgumentException((string?)reply["error"] ?? "No outlines.");
        double D(JsonNode? o, string k) => (double)o![k]!;
        if (Outlines.Count > 200) Outlines.Clear();
        return Outlines[key] = ([.. parts.Select((q, k) => new FloorPart(q.Block, q.Name, new(D(drawn[k], "x1"), D(drawn[k], "y1"), D(drawn[k], "x2"), D(drawn[k], "y2")),
                [.. (drawn[k]!["pins"] as JsonArray ?? []).Select(n => new FloorPin((string)n!["name"]!, D(n, "x"), D(n, "y"), D(n, "width"), Pose.Facing(D(n, "direction"))))]))],
            [.. parts.SelectMany((q, k) => (drawn[k]!["notes"] as JsonArray ?? []).Select(n => $"{q.Block}, {q.Name}: {n}"))]);
    }

    private static string Size(double w, double h) => $"{F(w * 1e3, "0.00")} × {F(h * 1e3, "0.00")} mm";

    /// <summary>The area the die needs as it is arranged, in one line; and what would help where it does not fit, with what each costs.</summary>
    internal static (DieFloor Floor, bool Fits, string Line, IReadOnlyList<string> Help) Fit(Inputs inp, DieSpec s, JsonNode? id)
    {
        bool In(DieFloor f) => (inp.DieW <= 0 || f.NeedW <= inp.DieW + 1e-9) && (inp.DieH <= 0 || f.NeedH <= inp.DieH + 1e-9);
        var floor = FloorStep.Of(inp, s, id);
        bool fits = In(floor);
        string line = $"Needs {Size(floor.NeedW, floor.NeedH)}{(inp.DieW > 0 && inp.DieH > 0 ? $", die is {Size(inp.DieW, inp.DieH)}{(fits ? "" : ": does not fit")}" : "")}. Largest: {floor.Blocks.MaxBy(b => b.Value.Box.W * b.Value.Box.H).Key}.";
        var help = new List<string>();
        if (!fits)
        {
            void Try(string what, DieSpec d, string cost, string? how = null)
            {
                d = d with { Pads = FloorStep.Pads(inp, d), PadPitch = inp.PadPitch };
                DieFloor f;
                try { f = FloorStep.Of(inp, d, id, how); } catch (ArgumentException) { return; }
                help.Add($"{what}: {Size(f.NeedW, f.NeedH)}{(In(f) ? ", fits" : "")}.{cost}");
            }
            foreach (string how in FloorSpec.Of(s).Where(a => a != inp.FloorHow)) Try(how, s, "", how);
            if (s.On(PaDie.DrainFeed)) Try("Drain feed off the die", s with { Off = [.. s.Off, PaDie.DrainFeed] }, " Its wire is then part of the match.");
            if (s.On(PaDie.OutputMatch)) Try("Output match and drain feed off the die", s with { Off = [.. s.Off, PaDie.OutputMatch, PaDie.DrainFeed] }, " The drain's wires carry the RF, at the load's low impedance.");
            if (s.Two && s.On(PaDie.Splitter)) Try("Splitter off the die", s with { Off = [.. s.Off, PaDie.Splitter] }, " Two RF inputs.");
            Try("A capacitor of twice the density", s with { Process = s.Process with { Density = 2 * s.Process.Density } }, " Half the voltage it may hold.");
            if (s.FeedW > 2.5 * s.Process.Least && s.Output == DieMatch.Lumped && inp.TempAt == "CW peak") help.Add("Heat check at average power (Target): narrower inductors. No continuous wave at the peak.");
        }
        return (floor, fits, line, help);
    }

    // ── the page ────────────────────────────────────────────────────────────────

    public static void Show(Inputs inp, Phase4 p4, Phase4In q, JsonNode? id, JsonNode? state, JsonObject ro, JsonObject set, JsonObject steps, JsonObject views, List<double> payload, JsonObject enabled, JsonArray messages)
    {
        ro["dieFit"] = "";
        ro["floorLvs"] = "";
        views["dieFloor"] = views["dieArrs"] = null;
        steps["floor"] = "notStarted";
        DieEmStep.Show(inp, p4, null, state, ro, steps, enabled, messages);
        MountStep.Show(inp, p4, null, id, state, ro, steps, enabled, messages);
        foreach (string name in FloorStep.Tags.SelectMany(q => (string[])[$"floor{q.Tag}X", $"floor{q.Tag}Y", $"floor{q.Tag}T"]).Concat(["dieArr", "padSet", "diePads"])) enabled[name] = Can(inp);
        foreach (string table in new[] { "dieArea", "dieValues", "dieResult" }) ro[table] = Designer.Table([""], [""], []);
        foreach (string name in new[] { "dieW", "dieH", "dieOut", "dieIn", "dieWhere", "dieParts", "dieDrive" }) enabled[name] = Can(inp);
        steps["die"] = "notStarted";
        if (!Can(inp)) { ro["dieFit"] = inp.ThreeWay ? "For a single path or a two-way Doherty." : "For the form factor MMIC."; return; }
        try
        {
            var (s, why) = Spec(inp, p4, CircuitStep.Spec(inp, p4, q), id);
            string text = Kind(s.Output) + (inp.DieOut == Automatic ? $" ({why})" : "");
            if (Designer.Host is not null)
            {
                foreach (string note in Drawn(inp, s, id).Notes) messages.Add(Designer.Msg("warning", note));
                var (floor, fits, line, help) = Fit(inp, s, id);
                text = string.Join("\n", [line, .. help, text]);
                if (!fits) messages.Add(Designer.Msg("warning", line, "dieW"));
                ro["dieArea"] = Designer.Table(["Block", "Width mm", "Height mm", "Area mm²"], ["", "", "", ""],
                    [.. floor.Blocks.Select(b => (string[])[b.Key, F(b.Value.Box.W * 1e3, "0.00"), F(b.Value.Box.H * 1e3, "0.00"), F(b.Value.Box.W * b.Value.Box.H * 1e6, "0.00")])]);
                FloorStep.Show(inp, s, floor, id, state, ro, set, steps, views, payload, enabled, messages);
                steps["die"] = !fits ? "attention" : On(inp) ? "done" : "notStarted";
            }
            if (s.Process.Missing.Count > 0) messages.Add(Designer.Msg("info", $"The Die technology does not state {string.Join(", ", s.Process.Missing)}."));
            if (PaDie.InTwo(s.Process, s.OutVolts)) messages.Add(Designer.Msg("info", $"Output capacitors are two in series: {F(s.OutVolts, "0")} V, and one holds {F(s.Process.Volts!.Value, "0")}."));
            if (s.On(PaDie.InputMatch) && !PaDie.GateFilm(s)) messages.Add(Designer.Msg("info", $"No gate resistor on the die: {F(s.Set["Rg"], "0.##")} Ω is too little for a film."));
            if (inp.Stages == "with driver") messages.Add(Designer.Msg("info", "The die has the final stage. The driver is not on it yet."));
            ro["dieFit"] = text;
            DieEmStep.Show(inp, p4, s, state, ro, steps, enabled, messages);
            MountStep.Show(inp, p4, s, id, state, ro, steps, enabled, messages);
            ro["dieValues"] = Designer.Table(["Part", "", "Value"], ["", "", ""], [.. Used(s).Select(n => Values.First(v => v.Name == n)).Select(v => (string[])[v.Name, v.What, $"{F(s.Set[v.Name] / v.One, "0.##")} {v.Unit}".Trim()]),
                ["", s.Two ? "Feed, output and combiner width" : "Feed and output width", string.Join(", ", new[] { s.FeedW, s.SeriesW, s.CombinerW }.Take(s.Two ? 3 : 2).Select(w => F(w * 1e6, "0"))) + " µm"]]);
            if (state?["die"]?["rows"] is JsonArray rows)
            {
                bool stale = (string?)state["die"]!["key"] != Key(inp, p4, s);
                ro["dieResult"] = new JsonObject { ["columns"] = state["die"]!["head"]!.DeepClone(), ["units"] = new JsonArray([.. state["die"]!["head"]!.AsArray().Select(_ => (JsonNode)"")]), ["rows"] = rows.DeepClone() };
                if (stale && (string?)state["dieEm"]?["rematched"] == Key(inp, p4, s)) messages.Add(Designer.Msg("info", "The capacitors were rematched on EM since: see Die EM."));
                else if (stale) { messages.Add(Designer.Msg("warning", "The design changed since Design die.")); if (On(inp)) steps["die"] = "attention"; }
            }
        }
        catch (ArgumentException e) { ro["dieFit"] = e.Message; messages.Add(Designer.Msg("error", e.Message, "dieTech")); steps["die"] = "attention"; }
    }

    private static string Kind(DieMatch how) => how switch { DieMatch.Lumped => "Matches: spirals and capacitors", DieMatch.Loaded => "Matches: lines loaded by capacitors", _ => "Matches: lines and stubs" };

    /// <summary>The values the die is made of as it is set, not those of the other kinds.</summary>
    internal static IEnumerable<string> Used(DieSpec s)
    {
        s = s with { Solves = [] };       // on solved metal only the capacitors move, and the lines are still what it is made of
        string[] moved = PaDie.Tuned(s, [.. s.Blocks.Select(b => b.Block)]);
        string[] all = [.. moved, .. moved.Where(n => n[0] == 'D').Select(n => "N" + n[1..]), "Cbo", "Cby", "Cbi", "Rg", "Rb", "Cgb", .. s.Two ? new[] { "Cbi2", "Rg2", "Ri" } : [], .. moved.Intersect(["Dm", "Lm", "Hm"]).Any() ? new[] { "Cmb" } : []];
        return Values.Select(v => v.Name).Where(all.Contains);
    }

    /// <summary>What a result is of: every value of the die, the device and the band.</summary>
    internal static string Key(Inputs inp, Phase4 p4, DieSpec s) => string.Join("|",
        // the process by what it states: a design saved in a workspace names the workspace's copy of the technology it was made in
        [(string?)inp.DieTechnology?["id"] ?? "", F(s.Process.Density, "R"), F(s.Process.Volts ?? 0, "R"), F(s.Process.Current ?? 0, "R"), F(s.Set[PaDie.Sheet], "R"), Path.GetFileName(inp.Model), F(p4.Spec.Low, "R"), F(p4.Spec.High, "R"), .. s.Place.Problem.Devices.Select(d => F(((Level1Device)d).WidthMm, "R")), F(inp.First.Vdd, "R"), F(inp.First.Vgs, "R"), .. s.Two ? new[] { F(Gate(s), "R"), F(s.CombinerW, "R") } : [],
         F(s.FeedW, "R"), F(s.SeriesW, "R"), string.Join(",", s.Off.Order()), .. Used(s).Select(n => F(s.Set[n], "0.###E0"))]);

    // ── the button ──────────────────────────────────────────────────────────────

    internal static Npy? Run(Inputs inp, JsonNode? id, string cnl, string stem, JsonArray messages, bool partial = false)
    {
        File.WriteAllText(Path.Combine(Designer.Staging!, stem + ".cnl"), cnl);
        var call = new JsonObject { ["call"] = "simulate", ["cnl"] = stem + ".cnl", ["technology"] = inp.DieTech };
        if (partial) call["partial"] = true;
        var reply = Designer.Host!(id, Designer.OnBar(call));
        if ((string?)reply["result"] is not { } result) { messages.Add(Designer.Msg("error", $"{(string?)reply["error"] ?? "No result"}")); return null; }
        return new Npy(Path.IsPathRooted(result) ? result : Path.Combine(Designer.Staging!, result));
    }

    /// <summary>Several copies of some blocks at once: each one's scattering parameters at 50 Ω from the nets named, at each frequency.</summary>
    internal static Complex[][][,]? Networks(Inputs inp, JsonNode? id, DieSpec s, string[] blocks, string[] ports, IReadOnlyList<IReadOnlyDictionary<string, double>> sets, double low, double high, int points, JsonArray messages)
    {
        int n = ports.Length;
        if (Run(inp, id, PaDie.Alone(s, blocks, ports, sets, (low, high, points)), ports.Contains("OUT") ? "die-output" : "die-input", messages) is not { } npy) return null;
        var (_, m) = npy.SMatrix("S", n * sets.Count);
        return [.. sets.Select((_, k) => m.Select(x => { var own = new Complex[n, n]; for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) own[i, j] = x[n * k + i, n * k + j]; return own; }).ToArray())];
    }
    private static double Db(double through) => -10 * Math.Log10(Math.Max(through, 1e-6));
    private static Abcd Chain(Complex[,] s) => PaDie.Chain(s[0, 0], s[0, 1], s[1, 0], s[1, 1]);

    /// <summary>The network's values moved until it shows what is wanted at the band's edges and centre, by damped least squares; every trial and its
    /// neighbours are one simulation of circuitRF's own parts.</summary>
    internal static Dictionary<string, double>? Tune(Inputs inp, JsonNode? id, DieSpec s, string[] blocks, string[] ports, double[] fs, Func<Complex[][,], double[]> miss, JsonArray messages) => Tune(inp, id, s, blocks, ports, fs, (m, _) => miss(m), messages);
    /// <summary>The same where what is missed is the values' too.</summary>
    internal static Dictionary<string, double>? Tune(Inputs inp, JsonNode? id, DieSpec s, string[] blocks, string[] ports, double[] fs, Func<Complex[][,], IReadOnlyDictionary<string, double>, double[]> miss, JsonArray messages)
    {
        const double Step = 0.03;
        string[] names = PaDie.Tuned(s, blocks);
        double quarter = Quarter(DieTechnology.Er(inp), (fs[0] + fs[^1]) / 2);
        double Held(string n, double v) => n[0] switch { 'D' => Math.Clamp(v, PaDie.LeastOpening, 1e-3), 'C' => Math.Clamp(v, 0.02e-12, 80e-12), 'H' => Math.Clamp(v, 0.02e-9, 50e-9), 'W' => Math.Clamp(v, 2 * s.Process.Least, 0.3e-3), _ => Math.Clamp(v, 20e-6, 1.3 * quarter) };
        // on solved metal a part keeps near the size it was solved around
        double Near(string n, double v) => s.Around is { } drawn && drawn.TryGetValue(n, out double was) ? Math.Clamp(v, 0.4 * was, 2 * was) : v;
        Dictionary<string, double> best = new(s.Set);
        double damp = 0.01, least = double.PositiveInfinity;
        double[,] jj = new double[names.Length, names.Length];
        double[] jr = new double[names.Length];
        var next = best;
        for (int round = 0; round < 14; round++)
        {
            List<IReadOnlyDictionary<string, double>> sets = [next, .. names.Select(n => new Dictionary<string, double>(next) { [n] = next[n] * (1 + Step) })];
            if (Networks(inp, id, s, blocks, ports, sets, fs[0], fs[^1], fs.Length, messages) is not { } got) return null;
            var at = got.Select((m, k) => miss(m, sets[k])).ToArray();
            double sum = at[0].Sum(v => v * v);
            bool better = sum < least;
            if (better)
            {
                bool done = least - sum < 1e-4 * least;
                (best, least, damp) = (next, sum, damp / 4);
                for (int a = 0; a < names.Length; a++)
                {
                    jr[a] = Enumerable.Range(0, at[0].Length).Sum(i => (at[a + 1][i] - at[0][i]) / Math.Log(1 + Step) * at[0][i]);
                    for (int b = 0; b < names.Length; b++)
                        jj[a, b] = Enumerable.Range(0, at[0].Length).Sum(i => (at[a + 1][i] - at[0][i]) * (at[b + 1][i] - at[0][i])) / Math.Pow(Math.Log(1 + Step), 2);
                }
                if (done) break;
            }
            else if ((damp *= 8) > 1e4) break;
            double[,] m = (double[,])jj.Clone();
            for (int a = 0; a < names.Length; a++) m[a, a] = m[a, a] * (1 + damp) + 1e-9;
            var move = Solve(m, jr);
            next = new(best);
            for (int a = 0; a < names.Length; a++) next[names[a]] = Near(names[a], Held(names[a], best[names[a]] * Math.Exp(Math.Clamp(-move[a], -0.5, 0.5))));
        }
        return best;
    }

    /// <summary>The solution of a small symmetric system, by elimination; its diagonal is damped, so no pivot is needed.</summary>
    private static double[] Solve(double[,] m, double[] r)
    {
        int n = r.Length;
        double[] x = [.. r];
        for (int k = 0; k < n; k++)
            for (int i = k + 1; i < n; i++)
            {
                double f = m[i, k] / m[k, k];
                for (int j = k; j < n; j++) m[i, j] -= f * m[k, j];
                x[i] -= f * x[k];
            }
        for (int i = n - 1; i >= 0; i--)
        {
            for (int j = i + 1; j < n; j++) x[i] -= m[i, j] * x[j];
            x[i] /= m[i, i];
        }
        return x;
    }

    /// <summary>The die's drive-up at three frequencies with the transistor's own pins probed: each frequency's output, supply power, gain and gate impedance over drive.</summary>
    internal sealed record Drive(int Nf, int Nx, double[] Pout, double[] Eff, double[] Gain, Complex[] Gate, Complex[] Load, Complex[] Gate2, Complex[] Load2)
    {
        public int At(int f, double power) { int x = Enumerable.Range(0, Nx).FirstOrDefault(x => Pout[f * Nx + x] >= power, -1); return f * Nx + (x < 0 ? Array.IndexOf(Pout, Peak(f), f * Nx, Nx) - f * Nx : x); }
        public double Peak(int f) => Pout.Skip(f * Nx).Take(Nx).Max();
        public double EffAt(int f, double power)
        {
            for (int x = 1; x < Nx; x++)
                if (Pout[f * Nx + x] >= power && Pout[f * Nx + x - 1] is var a && a < power) return Eff[f * Nx + x - 1] + (power - a) / (Pout[f * Nx + x] - a) * (Eff[f * Nx + x] - Eff[f * Nx + x - 1]);
            return double.NaN;
        }
        /// <summary>The highest power at which the gain is still within <paramref name="db"/> of its value at the lowest drive. The saturated power is far beyond it: a Doherty's gain falls all the way.</summary>
        public double Compressed(int f, double db = 3)
        {
            double least = Gain[f * Nx] - db;
            for (int i = (f + 1) * Nx - 1; i >= f * Nx; i--)
                if (Gain[i] >= least) return i == (f + 1) * Nx - 1 ? Pout[i] : Pout[i] + (Gain[i] - least) / (Gain[i] - Gain[i + 1]) * (Pout[i + 1] - Pout[i]);
            return double.NaN;
        }
    }

    internal static Drive? DriveUp(Inputs inp, JsonNode? id, DieSpec s, double[] fs, int drives, JsonArray messages, int harmonics = 6) => DriveUps(inp, id, s, fs, drives, messages, harmonics, null)?[0];

    /// <summary>The drive-up at each of several evenly spaced values of one thing: a Doherty's peaking gate voltage (<c>Vg_peak</c>), or a line of so many degrees more in front
    /// of its peaking input match (<c>turn</c>).</summary>
    private static Drive[]? DriveUps(Inputs inp, JsonNode? id, DieSpec s, double[] fs, int drives, JsonArray messages, int harmonics, (string Var, double[] At)? over)
    {
        var place = s.Place with { Frequencies = fs, Drives = Evaluator.Linspace(0.1, 1, drives) };
        string cnl = (s.Solves.Count > 0 ? PaDie.OnEm(s with { Place = place }, harmonics) : PaDie.Cells(s with { Place = place }))[^1].Cnl;
        foreach (var ((_, q, g, d), k) in s.Transistors.Select((t, k) => (t, k + 1)))
            cnl = Regex.Replace(cnl, $@"(?m)^  (\S+):{q} {g} {d}\b", $"  IProbe:IG{k} {g} pin_g{k}\n  IProbe:ID{k} pin_d{k} {d}\n  $1:{q} pin_g{k} pin_d{k}") + $"\nmeasure Zg{k} = HB1.V(\"X1.X1.pin_g{k}\",1)/HB1.I(\"X1.X1.IG{k}\",1)\nmeasure Zl{k} = HB1.V(\"X1.X1.pin_d{k}\",1)/HB1.I(\"X1.X1.ID{k}\",1)\n";
        int n = over?.At.Length ?? 1;
        if (over is { } o)
        {
            if (o.Var == "turn") cnl = "turn=0\n" + Regex.Replace(cnl, @"(?m)^  (\S+:X_in2|MIMCAP:Cs_in2) (\S+) ", $"  TLIN:TURN $2 turned Z=50 E=turn deg F={place.Problem.Centre.ToString("R", CultureInfo.InvariantCulture)}\n  $1 turned ");
            cnl += string.Create(CultureInfo.InvariantCulture, $"analysis SWO type=parametric_sweep Var={o.Var} Start={o.At[0]:R} Stop={o.At[^1]:R} Step={(o.At[^1] - o.At[0]) / (n - 1):R} Inner=SWF\n");
        }
        if (Run(inp, id, cnl, "die-driveup", messages, partial: true) is not { } npy) return null;
        if (!npy.Has("Pout_W")) { messages.Add(Designer.Msg("error", "Harmonic balance did not converge anywhere.")); return null; }
        int each = fs.Length * drives;
        T[] Part<T>(T[] all, int k) => [.. all.Skip(k * each).Take(each)];
        double[] pout = [.. npy.Reals("Pout_W").Values.Select(v => double.IsFinite(v) ? v : 0)], eff = npy.Reals("Eff").Values;
        if (pout.Length != n * each) { messages.Add(Designer.Msg("error", "Harmonic balance gave only a part of its sweep.")); return null; }
        double pin = place.DrivePower > 0 ? place.DrivePower : ((Level1Device)place.Problem.Devices[0]).Input.AvailablePower;
        Complex[] g1 = npy.Complexes("Zg1"), l1 = npy.Complexes("Zl1"), g2 = s.Two ? npy.Complexes("Zg2") : g1, l2 = s.Two ? npy.Complexes("Zl2") : l1;
        return [.. Enumerable.Range(0, n).Select(k =>
        {
            double[] p = Part(pout, k);
            return new Drive(fs.Length, drives, p, Part(eff, k), [.. p.Select((v, i) => 10 * Math.Log10(v / (pin * Math.Pow(place.Drives[i % drives], 2))))], Part(g1, k), Part(l1, k), Part(g2, k), Part(l2, k));
        })];
    }

    /// <summary>A drive-up bench's output power, efficiency and gain.</summary>
    internal static Drive? Read(Npy? npy, PlaceSpec place, double[] fs, JsonArray messages)
    {
        if (npy is null) return null;
        int nx = place.Drives.Count;
        if (!npy.Has("Pout_W") || npy.Reals("Pout_W").Values is var all && all.Length != fs.Length * nx) { messages.Add(Designer.Msg("error", "Harmonic balance did not converge over the whole sweep.")); return null; }
        double[] p = [.. all.Select(v => double.IsFinite(v) ? v : 0)];
        double pin = place.DrivePower > 0 ? place.DrivePower : ((Level1Device)place.Problem.Devices[0]).Input.AvailablePower;
        return new Drive(fs.Length, nx, p, npy.Reals("Eff").Values, [.. p.Select((v, i) => 10 * Math.Log10(v / (pin * Math.Pow(place.Drives[i % nx], 2))))], [], [], [], []);
    }

    private static bool Matchable(Complex gate, double film) => double.IsFinite(gate.Real) && gate.Real + film > 0.05 * gate.Magnitude;
    /// <summary>What to do about gates of no resistance: the Ω·mm that leaves each of them some, in a film that can be drawn.</summary>
    private static JsonObject NoGate(DieSpec s, Complex[][] gates)
    {
        double least = gates.Select((g, d) => ((Level1Device)s.Place.Problem.Devices[d]).WidthMm * g.Where(z => double.IsFinite(z.Real)).Select(z => 0.1 * z.Magnitude - z.Real).Append(PaDie.SmallestFilm(s)).Max()).Max();
        return Designer.Msg("error", $"The gate has no resistance to match. Raise Added gate R to {F(Math.Ceiling(2 * least - 1e-6) / 2, "0.#")} Ω·mm (Device Effects).");
    }

    /// <summary>How often a side is tuned: a tuned line moves what stands beside it, and with that the lines between the blocks.</summary>
    private static int Passes(DieSpec s, DieMatch how) => how == DieMatch.Lumped || s.Solves.Count > 0 ? 1 : 3;

    /// <summary>The output tuned to the load the design asks for, then the input to the gate's impedance on that output, twice, with the drive set so that the
    /// bench reaches the peak. On solved metal it is the capacitors that move.</summary>
    internal static DieSpec? Match(Inputs inp, JsonNode? id, DieSpec s, double[] fs, int harmonics, JsonArray messages)
    {
        if (s.Two) return MatchTwo(inp, id, s, fs, harmonics, messages);
        var p = s.Place.Problem;
        double peak = inp.PeakPower;
        double[] Miss(Complex[] between, double[] loss) => [.. between.SelectMany(b => (double[])[b.Real, b.Imaginary]), .. loss.Select(l => 0.03 * l)];

        Designer.Say("Tuning the output on the process's parts", 0.05);
        for (int pass = 0; pass < Passes(s, s.Output); pass++)
        {
        if (Tune(inp, id, s, PaDie.Side(s, true), PaDie.Ports(s, true), fs, m =>
            {
                var at = m.Select(q => PaDie.Into(Chain(q), 50)).ToArray();
                return Miss([.. at.Select((a, k) => PaDie.Between(a.Z, PaDie.Wanted(p, fs[k])))], [.. at.Select(a => Db(a.Through))]);
            }, messages) is not { } tuned) return null;
        s = Joined(inp, s with { Set = tuned }, id);
        }

        double drive = s.Place.DrivePower;
        var place = s.Place;
        Drive? ran = null;
        for (int round = 0; round < 2; round++)
        {
            s = s with { Place = place with { DrivePower = drive } };
            Designer.Say("Harmonic balance: the gate's impedance", 0.25 + 0.3 * round);
            if ((ran = DriveUp(inp, id, s, fs, 13, messages, harmonics)) is null) return null;
            // half the peak power is where the match matters most between the average and the peak
            Complex[] gates = [.. fs.Select((_, f) => ran.Gate[ran.At(f, Math.Min(peak, ran.Peak(f)) / 2)])];
            double film = PaDie.GateFilm(s) ? s.Set["Rg"] : 0;       // in the match, and outside the pin
            if (gates.Any(z => !Matchable(z, film))) { messages.Add(NoGate(s, [gates])); return null; }
            Designer.Say("Tuning the input", 0.4 + 0.3 * round);
            if (Tune(inp, id, s, PaDie.Side(s, false), PaDie.Ports(s, false), fs, m => Miss([.. m.Select((q, k) => PaDie.Between(PaDie.Into(Chain(q), gates[k]).Z, 50))], [.. m.Select((q, k) => gates[k].Real > 0 ? Db(PaDie.Into(Chain(q), gates[k]).Through) : 0)]), messages) is not { } matched) return null;
            s = Joined(inp, s with { Set = matched }, id);
            // the bench's full drive a little past the peak, from the gain near it
            int c = ran.At(1, Math.Min(peak, ran.Peak(1)));
            double reached = drive * Math.Pow(Evaluator.Linspace(0.1, 1, 13)[c % 13], 2) * Math.Max(1, peak / ran.Pout[c]);
            drive = Math.Clamp(2 * reached, drive / 4, 4 * drive);
        }
        return s with { Place = place with { DrivePower = drive } };
    }

    /// <summary>The values as the page keeps them, which are the ones a result is of.</summary>
    internal static DieSpec Keep(DieSpec s, Inputs inp, JsonObject set)
    {
        double dbm = Math.Round(10 * Math.Log10(s.Place.DrivePower * 1000), 1);
        s = s with { Place = s.Place with { DrivePower = 1e-3 * Math.Pow(10, dbm / 10) } };

        // the values as the page keeps them are the ones the result is of
        var rows = Used(s).Select(n => (Name: n, Value: double.Parse(F(s.Set[n] / One(n), "0.####"), CultureInfo.InvariantCulture))).ToList();
        var kept = new Dictionary<string, double>(s.Set);
        foreach (var (n, v) in rows) kept[n] = v * One(n);
        set["dieParts"] = new JsonArray([.. rows.Select(r => (JsonNode)new JsonArray(r.Name, r.Value))]);
        set["dieDrive"] = dbm;
        if (s.Two) { set["dieGate"] = inp.DieGate = Math.Round(Gate(s), 2); s = s with { Place = Gated(s.Place, inp.DieGate) }; }
        inp.DieParts.Clear();
        inp.DieParts.AddRange(rows); inp.DieDrive = dbm;
        return s with { Set = kept };
    }

    /// <summary>Design die: the output tuned to the load the design asks for, then the input to the gate's impedance on that output, twice, and the drive
    /// set so that the bench reaches the peak; the result beside the evaluator's on the same output network.</summary>
    public static JsonObject? Act(Inputs inp, Heavy h, JsonNode? id, JsonNode? state, JsonObject set, JsonArray messages)
    {
        if (Designer.Host is null || Designer.Staging is null) { messages.Add(Designer.Msg("error", "Design die works inside circuitRF.")); return null; }
        if (!Can(inp)) { messages.Add(Designer.Msg("error", "Design die needs the form factor MMIC, and a single path or a two-way Doherty.")); return null; }
        var p4 = CircuitRF.PaDesign.Plugin.Networks.Compute(inp, h, state);
        var place = CircuitStep.Spec(inp, p4, InputStep.Compute(inp, p4, state));
        inp.DieParts.Clear();           // from the first formulas, whatever was tuned before
        inp.DieDrive = inp.DieGate = 0;
        DieSpec s;
        try { s = Spec(inp, p4, place, id).Spec; } catch (ArgumentException e) { messages.Add(Designer.Msg("error", e.Message, "dieTech")); return null; }
        place = s.Place;
        var p = place.Problem;
        double low = p4.Spec.Low, high = p4.Spec.High, peak = inp.PeakPower, average = inp.AveragePower;
        double[] fs = Evaluator.Linspace(low, high, 3);
        if (Match(inp, id, s with { Place = place with { DrivePower = 2 * peak / Math.Pow(10, 1.4) } }, fs, 6, messages) is not { } matched) return null;
        s = Keep(matched, inp, set);
        var kept = s.Set;

        Designer.Say("Harmonic balance: the die over the band", 0.9);
        if (DriveUp(inp, id, s, fs, 28, messages) is not { } ran) return null;
        if (Networks(inp, id, s, PaDie.Side(s, true), PaDie.Ports(s, true), [kept], low, high, 3, messages) is not { } output) return null;
        var grid = Evaluator.Solve(PaDie.On(p, low, high, f => output[0][Math.Clamp((int)Math.Round((f - low) / (high - low) * 2), 0, 2)]), fs, Evaluator.Linspace(0.02, s.Two ? 2 : 1.2, s.Two ? 100 : 60));      // two paths need more than the design's drive once the gates have their resistors
        static double Vswr(Complex between) => (1 + between.Magnitude) / (1 - between.Magnitude);
        var table = new JsonArray([.. fs.Select((f, k) =>
        {
            double through, vswr;
            if (s.Two)
            {
                var l = PaDie.Loads(PaDie.Seen(output[0][k], f, [.. p.Devices.Select(PaDie.Inside)]), p);
                (through, vswr) = (l.ThroughBreak, new[] { l.Break, l.Main, l.Peaking }.Max(Vswr));
            }
            else
            {
                var (z, t) = PaDie.Into(Chain(output[0][k]), 50);
                (through, vswr) = (t, Vswr(PaDie.Between(z, PaDie.Wanted(p, f))));
            }
            int back = ran.At(k, average);
            string Two(double hb, double ev) => $"{F(100 * hb, "0.0")} / {F(100 * ev, "0.0")}";
            double most = Math.Min(ran.Peak(k), grid.PeakPower(k)) * 0.98;
            return (JsonNode)new JsonArray(F(f / 1e9, "0.###"), $"{F(ran.Peak(k), "0.0")} / {F(grid.PeakPower(k), "0.0")}", Two(ran.EffAt(k, most), grid.EfficiencyAtPower(k, most).Efficiency),
                Two(ran.EffAt(k, average), grid.EfficiencyAtPower(k, average).Efficiency), F(ran.Gain[back], "0.0"), F(Db(through), "0.00"), F(vswr, "0.00"));
        })]);
        double worst = fs.Select((_, k) => ran.Peak(k)).Min();
        if (worst < peak * Math.Pow(10, -inp.TolDb / 10)) messages.Add(Designer.Msg("warning", $"Saturated power {F(worst, "0.0")} W at the worst frequency, {F(peak, "0.0")} W asked for."));
        messages.Add(Designer.Msg("info", $"Die designed in {(string?)inp.DieTechnology!["id"]}. Place writes it as {PaDie.Name(CircuitStep.Name(inp))}."));
        return new JsonObject { ["die"] = new JsonObject
        {
            ["key"] = Key(inp, p4, s), ["head"] = new JsonArray("GHz", "Saturated W", "η near it %", "η average %", "Gain dB, average", s.Two ? "Output loss dB, average" : "Output loss dB", s.Two ? "Worst load VSWR" : "Load VSWR"), ["rows"] = table,
        } };
    }
}
