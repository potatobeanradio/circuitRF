// The design review (Report): the placed design's pictures and its simulations on slides, written as one vector PDF by circuitRF's report call.
// Every number on a slide comes from a run made here or from the state another button left; what has not been run is said, never guessed.
// The amplifier is simulated on its equations or on its 3D EM solves, as the user picks; each slide's mark says which, and what a report on 3D still takes
// from equations is marked so where it stands.
using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CircuitRF.PaDesign;

namespace CircuitRF.PaDesign.Plugin;

internal static class ReportStep
{
    private static string F(double v, string fmt) => double.IsFinite(v) ? v.ToString(fmt, CultureInfo.InvariantCulture) : "—";
    private static string Mhz(double f) => F(f / 1e6, "0");
    private static double Dbm(double w) => 10 * Math.Log10(w * 1000);

    /// <summary>The bond wire arrays of the packaged product, as its bench names them, and what each is.</summary>
    private static readonly (string Array, string What)[] Arrays =
    [
        ("MG1", "gate lead"), ("MG2", "input capacitor to die"), ("MG3", "die to 2nd harmonic capacitor"), ("MD1", "drain to lead"), ("MD2", "shunt"), ("MD3", "T match to lead"), ("MB1", "baseband"), ("MB2", "bias lead"),
        ("DG1", "driver, gate"), ("DD1", "driver, drain"),
        ("FG1", "gate lead"), ("FG2", "input capacitor to die"), ("FG3", "die to 2nd harmonic capacitor"), ("FD1", "drain to lead"), ("FD2", "shunt"), ("FD3", "T match to lead"), ("FB1", "baseband"), ("FB2", "bias lead"),
        ("PG1", "gate lead"), ("PG2", "input capacitor to die"), ("PG3", "die to 2nd harmonic capacitor"), ("PD1", "drain to lead"), ("PD2", "shunt"), ("PD3", "T match to lead"), ("PB1", "baseband"), ("PB2", "bias lead"),
    ];

    /// <summary>What a mean over the signal is made of: a run's points at one frequency, the drive rising.</summary>
    internal sealed record Sweep(double F, double[] Pout, double[] Pdc, double[] Gain, double[] Phase);

    /// <summary>Where the output rises least with the drive, from 8 dB under the average to 3 dB under the peak, if that is under half a decibel a decibel.
    /// A predistorter's drive rises by the inverse, and with it whatever the amplifier remembers.</summary>
    private static (double F, double Dbm, double Slope)? Shelf(Sweep[] sweeps, double average, double peak)
    {
        var least = (0.0, 0.0, 1.0);
        foreach (var s in sweeps)
            for (int i = 1; i < s.Pout.Length; i++)
                if (ModuleStep.Slope(s.Pout[(i - 1)..(i + 1)], s.Gain[(i - 1)..(i + 1)], Dbm(average) - 38, Dbm(peak) - 33) is var slope && slope < least.Item3)
                    least = (s.F, (Dbm(s.Pout[i]) + Dbm(s.Pout[i - 1])) / 2, slope);
        return least.Item3 < 0.5 ? least : null;
    }

    /// <summary>The Report button: the equation version on equations, the one tuned on 3D EM on its solves, or both side by side. A design with one version is both.</summary>
    public static void Act(Inputs inp, Heavy h, JsonNode? id, JsonNode? state, JsonArray messages, JsonObject asked)
    {
        void Error(string s) => messages.Add(Designer.Msg("error", s));
        if (Designer.Host is null || Designer.Staging is null) { Error("A report is written inside circuitRF."); return; }
        bool both = inp.ReportShows == Both, two = Versions.Two(state);
        (Inputs Inp, JsonNode? State, Heavy H) Side(string version)
        {
            if (Versions.Now(state) is not { } now || now == version || Versions.Other(asked, state) is not { } o) return (inp, state, h);
            return (o.Inp, o.State, o.Inp.HeavyKey() == inp.HeavyKey() ? h : Designer.Compute(o.Inp, ModelStep.FromState(o.Inp, state).Laws));
        }
        var parts = new Dictionary<bool, Part>();
        // each carrier a side's DPD was run with; with several in either, both are said by carrier
        double[] Channels(bool em) => [.. CircuitStep.DpdRuns(Side(em ? Versions.Em : Versions.Equations).State?[em ? "run15em" : "run15"]).Select(d => Emissions.Carrier(d).ChannelMHz).Distinct()];
        bool carriers = both && (Channels(true).Length > 1 || Channels(false).Length > 1);
        bool[] sides = both ? [true, false] : [inp.ReportShows == EmStep.EmModel];
        try
        {
            // what stops either is said before anything is run
            foreach (bool look in both ? new[] { true, false } : [false])
                foreach (bool em in sides)
                {
                    var (its, stands, heavy) = Side(em ? Versions.Em : Versions.Equations);
                    Versions.Known(stands, CircuitStep.Name(its));
                    Designer.Span = both ? em ? (0, 0.36) : (0.36, 0.72) : (0, 1);
                    var said = look ? [] : messages;
                    int before = said.Count;
                    if (Build(its, heavy, id, stands, said, em, both, look, carriers) is not { } part)
                    {
                        // and is said to be that version's
                        if (two) foreach (var m in said.Skip(before).OfType<JsonObject>().Where(m => (string?)m["severity"] == "error")) m["text"] = $"{(em ? Versions.Em : Versions.Equations)} version: {(string?)m["text"]}";
                        if (look) foreach (var m in said) messages.Add(m?.DeepClone());
                        return;
                    }
                    if (!look) parts[em] = both ? ReportBoth.Kept(part, em ? "em" : "eq") : part;
                }
        }
        finally { Designer.Span = (0, 1); Versions.Known(state, CircuitStep.Name(inp)); }
        var deck = parts.Values.First().Deck;
        string name = two ? Versions.Named(asked, state) : parts.Values.Last().Name;
        if (both)
        {
            JsonObject? beside = null;
            if (two)
            {
                var (e0, e1) = (Side(Versions.Equations), Side(Versions.Em));
                // the ACLR of one carrier in both, where both have one
                double? channel = carriers && Channels(false).Intersect(Channels(true)).ToArray() is { Length: > 0 } common ? common.Min() : null;
                var (on0, on1) = (Versions.Read(e0.Inp, e0.H, id, e0.State, channel), Versions.Read(e1.Inp, e1.H, id, e1.State, channel));
                // what this report ran itself stands
                beside = Beside(on0 with { OnEquations = parts[false].Figures }, on1 with { OnEm = parts[true].Figures }, Dbm(inp.AveragePower * Math.Pow(10, inp.Distribution.PaprDb / 10)), ModuleStep.On(inp), channel);
                Versions.Known(state, CircuitStep.Name(inp));
            }
            deck = ReportBoth.Deck(parts[false], parts[true], beside, two);
        }
        if (Versions.Retune(asked, state) is { } again && (deck["slides"] as JsonArray)?.OfType<JsonObject>().LastOrDefault(s => (string?)s["title"] is ReportBoth.OpenItems or "Assumptions and open items")?["items"]?[0]?["bullets"] is JsonArray opened) opened.Add((JsonNode)again);
        Spread(deck);
        Designer.Stage("Report: drawing the slides", 0.72, 1);
        var reply = Designer.Host(id, Designer.OnBar(new JsonObject { ["call"] = "report", ["name"] = $"{name} design review, {(both ? "both models" : inp.ReportShows)}", ["deck"] = deck }));
        if ((string?)reply["error"] is { } err) { Error($"Report: {err}"); return; }
        messages.Add(Designer.Msg("info", $"Report written: {(string?)reply["report"]}"));
    }

    private const string OverDrive = "Drain efficiency and gain over drive";

    /// <summary>Many key figures or rows leave the pictures under them no room: those then have the slide after it.</summary>
    internal static void Spread(JsonObject deck)
    {
        var slides = (JsonArray)deck["slides"]!;
        for (int n = 0; n < slides.Count; n++)
        {
            if (slides[n] is not JsonObject { } s || s["columns"] is not JsonArray { Count: 2 } || s["items"] is not JsonArray items || !items.OfType<JsonObject>().Any(i => i["figures"] is JsonArray { Count: > 3 })) continue;
            static int Lines(JsonNode? of, string? key = null) => (of as JsonArray ?? []).Select(v => ((string?)(key is null ? v : v?[key]))?.Split('\n').Length ?? 1).DefaultIfEmpty(1).Max();
            double High(int column) => items.OfType<JsonObject>().Where(i => ((int?)i["column"] ?? 0) == column && i["picture"] is null).Sum(i =>
                i["figures"] is JsonArray f ? (f.Count + 1) / 2 * (55 + 11 * Lines(f, "goal")) : i["table"] is JsonObject t ? 40 + 12 * Lines(t["columns"]) + 18 * ((JsonArray)t["rows"]!).Count : 12 + ((string?)i["text"] ?? "").Length / 6.0);
            var pictures = items.OfType<JsonObject>().Where(i => i["picture"] is not null).ToArray();
            if (pictures.Length != 2 || Math.Max(High(0), High(1)) <= 285) continue;
            foreach (var p in pictures) items.Remove(p);
            // the deck has the same curves further on, larger
            if (slides.OfType<JsonObject>().Any(o => (string?)o["title"] == OverDrive)) continue;
            var next = new JsonObject { ["title"] = "Efficiency and gain over the output power", ["columns"] = new JsonArray(1, 1), ["items"] = new JsonArray([.. pictures.Select(p => (JsonNode)p)]) };
            if (s["mark"] is { } mark) next["mark"] = mark.DeepClone();
            slides.Insert(++n, (JsonNode)next);
        }
    }

    /// <summary>What <c>Report shows</c> says for both.</summary>
    internal const string Both = "Both";

    /// <summary>With a first 3D EM result a report shows both, until one is picked.</summary>
    internal static void Default(Inputs inp, JsonObject state, JsonObject set)
    {
        if (inp.ReportShows != ((string?)state["reportSet"] ?? EmStep.EqModel)) return;
        set["reportOn"] = Both;
        state["reportSet"] = Both;
    }

    /// <summary>One side of a report: its deck, what it gives worst in band as <see cref="Versions.Figures"/> has it, and the name it is placed under.</summary>
    internal sealed record Part(JsonObject Deck, double[] Figures, string Name, string On, string Bench);

    /// <summary>The slide that sets the two versions beside each other, each on equations and on 3D EM.</summary>
    private static JsonObject Beside(Versions.Figures eq, Versions.Figures em, double peak, bool module, double? channel)
    {
        var (take, rows, differ) = Versions.Compared(eq, em, peak, channel);
        const int Shown = 20;
        return new JsonObject
        {
            ["title"] = "Two versions of the design", ["takeaway"] = take, ["columns"] = new JsonArray(1.4, 1),
            ["items"] = new JsonArray([Item(0, "Worst in band", Table(["", "Tuned on the\nEquation-based Model", "", "Tuned on the\n3D EM-based Model", ""], rows)),
                Text(0, null, "Within a version, what the Equation-based Model misses; from one version to the other, what the retune did." + " Peak power is the highest of the drive sweep, the same sweep for all four." + (module ? " Final stage; ACLR with the driver." : "") + string.Concat(new[] { eq.LeftOnEquations, eq.LeftOnEm, em.LeftOnEquations, em.LeftOnEm }.Where(v => v.Length > 0).Distinct().Select(v => $" * {v}."))),
                .. eq.OnEm is { } a && em.OnEm is { } b && a.Concat(b).All(double.IsFinite) ? new JsonNode[] { Text(0, "Which to build", $"{(b[1] < a[1] && b[0] < a[0] ? "" : "The version tuned on the 3D EM-based Model. ")}Run on the 3D EM-based Model, the version tuned on the Equation-based Model gives {F(a[1], "0.0")} % with the signal and {F(a[0], "0.0")} dBm peak, the other {F(b[1], "0.0")} % and {F(b[0], "0.0")} dBm.") } : [],
                .. differ.Length == 0 ? new JsonNode[] { Text(1, "What differs", "Not read.") } : [Item(1, "What differs", Table(["", EmStep.EqBased, EmStep.EmBased], [.. differ.Take(Shown), .. differ.Length > Shown ? new[] { new[] { $"and {differ.Length - Shown} more", "", "" } } : []]))]]),
        };
    }

    /// <summary>A report's slides of one design, on equations or on its 3D EM solves; null when it cannot be made, which is said. The one says nothing of the other.</summary>
    /// <param name="both">The other side stands beside it.</param>
    /// <param name="look">Only whether it can be made: nothing is run.</param>
    /// <param name="carriers">DPD is said by its carrier, though this side has one alone.</param>
    private static Part? Build(Inputs inp, Heavy h, JsonNode? id, JsonNode? state, JsonArray messages, bool em, bool both, bool look, bool carriers = false)
    {
        void Error(string s) => messages.Add(Designer.Msg("error", s));
        if (state?["p12"] is not JsonObject placed || Designer.Workspace is not { } workspace) { Error("Place the design first: the report shows its placed cells."); return null; }
        bool module = ModuleStep.On(inp);
        var plan = module ? null : Networks.PackagedPlan(inp, h, id);
        if (plan is null && !module) { Error("The report needs a package."); return null; }
        var p4 = Networks.Compute(inp, h, state);
        var q = InputStep.Compute(inp, p4, state);
        var spec = CircuitStep.Spec(inp, p4, q);
        PackagedSpec s = null!;      // a module has none: what reads it is for a package on a board
        IReadOnlyList<PlacedCell> cells;
        try { if (module) cells = ModuleStep.Cells(inp, spec); else { s = Networks.Packaged(inp, p4, state, plan!.Value, spec); cells = PackagedPlacement.Cells(s); } }
        catch (ArgumentException e) { Error(e.Message); return null; }

        string name = CircuitStep.Name(inp), root = Path.Combine(workspace, (string?)placed["folder"] ?? "");
        string? File(string cell, string view, string ext) => Path.Combine(root, cell, view, cell + ext) is var f && System.IO.File.Exists(f) ? f : null;
        string product = cells.First(c => c.Role == "product").Name, board = name + "_board";
        string final = PaModule.Final(name);
        bool onBoard = !module && File(board, "layout", ".clay") is not null && cells.Any(c => c.Name == board + "_driveup"), models = spec.Models is not null;
        double lo = p4.Spec.Low, hi = p4.Spec.High, f0 = p4.Design.Centre, average = inp.AveragePower, peak = average * Math.Pow(10, inp.Distribution.PaprDb / 10);
        double[] fs = [lo, (lo + hi) / 2, hi];
        var slides = new JsonArray();
        var open = new List<string>();
        // ── what it is simulated on ──
        EmStep.Solves? solved;
        // every bench is the placed one, the user's edits in it: what is reported is what anyone reads who runs that schematic
        string On3(string cell, string kind) => (module ? cell : name) + "_em_" + kind;
        PlacedBench? Stand(string cell, EmStep.Solves? of = null)
        {
            var (it, missing) = PlacedBench.Read(id, state, of is null ? cell + "_driveup" : On3(cell, "driveup"), cells.First(c => c.Name == cell + "_driveup").Cnl, of);
            if (it is null) Error(missing!);
            return it;
        }
        string stem0 = onBoard ? board : product;
        PlacedBench circuitOn, benchOn, finalOn, finalOn3;
        try
        {
            (solved, string? why) = em ? EmStep.Ready(inp, p4, spec, module ? null : cells, state) : (null, null);
            if (em && !(onBoard || module)) why = "The 3D EM-based Model needs the design on its board.";
            if (em && why is not null) { Error(why); return null; }
            if (Stand(stem0) is not { } c0 || (em ? Stand(stem0, solved) : c0) is not { } b0) return null;
            if ((module ? Stand(final) : c0) is not { } a0 || (module && em ? Stand(final, solved) : module ? a0 : b0) is not { } a1) return null;
            (circuitOn, benchOn, finalOn, finalOn3) = (c0, b0, a0, a1);
        }
        catch (ArgumentException e) { Error(e.Message); return null; }
        if (look) return new([], [], "", "", "");
        string circuit = circuitOn.Cnl, bench = benchOn.Cnl, alone = finalOn.Cnl, aloneOn = finalOn3.Cnl;
        string on = em ? solved!.Named : EmStep.EqModel;
        bool retuned = EmStep.Retuned(state);
        // a DPD run of another design, of other solves, or on the other of the two says nothing of this one
        var dpdBench = cells.FirstOrDefault(c => c.Name == (module ? product : board) + "_dpd");
        JsonObject[] Runs(EmStep.Solves? of) => [.. CircuitStep.DpdRuns(dpdBench is null ? of is null ? state["run15"] : null : CircuitStep.DpdOf(state, CircuitStep.DesignOf(dpdBench.Cnl), of)).Where(d => of is null || of.Has((string?)d["solves"])).Where(d => AsPlaced(dpdBench?.Name, d, d["solves"], of))];
        // nor does one of the schematic as it was before it was edited; on quick solves that stand no more it cannot be told
        var stand1 = new Dictionary<string, string?>();
        bool AsPlaced(string? cell, JsonObject run, JsonNode? solves, EmStep.Solves? of)
        {
            if (cell is null || of is not null && (string?)solves != of.Key) return true;
            string key = CircuitStep.PlacedDpd(inp, cell, of);
            if (!stand1.TryGetValue(key, out string? is1))
                stand1[key] = is1 = PlacedBench.Read(id, state, key, cells.First(c => c.Name == cell).Cnl, of).Bench is { } it ? (it.Edited.Length > 0 ? "edited " : "") + CircuitStep.DesignOf(it.Cnl) : null;
            // one from before the schematic was what is run belongs to a schematic nobody edited
            return is1 is not null && ((string?)run["placed"] is { } then ? is1.EndsWith(then, StringComparison.Ordinal) : !is1.StartsWith("edited", StringComparison.Ordinal));
        }
        static string OnOf(JsonNode? run) => EmStep.RanOn(run);
        JsonObject[] dpds = Runs(em ? solved : null);                      // one for each carrier it was run with
        bool several = dpds.Length > 1 || carriers && dpds.Length > 0;
        bool otherDesign = dpds.Length == 0 && state[em ? "run15em" : "run15"]?["runs"] is JsonArray { Count: > 0 };
        JsonObject[] Averages(EmStep.Solves? of) => [.. AverageStep.Sets(state, name, module, cells, of)
            .Where(x => AsPlaced(AverageStep.Benches(name, module, cells).First(b => b.Label == (string)x["label"]!).Bench.Name, x, state[of is null ? "average" : "averageEm"]?["solves"], of))];
        var averages = Averages(em ? solved : null);      // of this design alone
        var average1 = state[em ? "averageEm" : "average"];
        // what the next slides' numbers were simulated on; none for drawings and lists
        string? stands = null;
        string unsteady = em ? solved!.Unsteady : "";
        // beside the equation version, what the 3D EM version has on equations alone is not taken for it
        bool apart = both && em && Versions.Two(state);
        void Put(JsonObject page) { if (stands is not null) page["mark"] = apart && stands == EmStep.EqModel ? ReportBoth.OnOther : stands; slides.Add(page); }
        void Slide(string title, string? takeaway, double[] columns, params JsonObject?[] items) =>
            Put(Page(title, unsteady.Length > 0 && stands is not null and not EmStep.EqModel && title.Contains("tability", StringComparison.Ordinal) ? $"{unsteady}. {takeaway}" : takeaway, columns, items));
        static JsonObject Page(string title, string? takeaway, double[] columns, params JsonObject?[] items) => new()
        {
            ["title"] = title, ["takeaway"] = takeaway, ["columns"] = new JsonArray([.. columns.Select(c => (JsonNode)c)]), ["items"] = new JsonArray([.. items.Where(i => i is not null).Select(i => (JsonNode)i!)]),
        };

        // ── the drive-up: the board's bench, or the packaged amplifier's where there is no board ──
        // each bench as it is placed: its numbers come again when it is run
        int harmonics = EmStep.Harmonics(p4), drives = (em ? 2 : 1) * (module ? 2 : 1), driven = 0;
        (Sweep[] Sweeps, Npy Npy)? Drive(string cnl, string? package, bool on3d)
        {
            Designer.Stage($"Report: power, efficiency and heating over drive, on {(on3d ? EmStep.EmModel : EmStep.EqModel)}", 0.01 + 0.12 * driven / drives, 0.01 + 0.12 * (driven + 1) / drives);
            driven++;
            return Drives(inp, id, cnl, package, fs, messages);
        }
        if (Drive(bench, models ? product : null, em) is not { } run) return null;
        var (sweeps, npy) = run;
        // a module has a driver in it: what the final stage does alone is its own run, and stands first; the line-up has a slide of its own
        var lineup = sweeps;
        if (module)
        {
            if (Drive(aloneOn, final, em) is not { } own1) return null;
            sweeps = own1.Sweeps;
        }
        // the same on equations: beside the results on 3D, and for the heating of wires and lines, which a solved block has none of
        var (eqSweeps, eqLineup, eqNpy) = (sweeps, lineup, npy);
        if (em)
        {
            if (Drive(circuit, models ? product : null, false) is not { } eq) return null;
            (eqSweeps, eqLineup, eqNpy) = (eq.Sweeps, eq.Sweeps, eq.Npy);
            if (module) { if (Drive(alone, final, false) is not { } own2) return null; eqSweeps = own2.Sweeps; }
        }
        stands = on;
        double[] cw = [.. sweeps.Select(w => 100 * average / At(w.Pout, w.Pdc, average))], over = [.. sweeps.Select(w => 100 * TuneStep.Averaged(w.Pout, w.Pdc, average, inp.Distribution))],
                 top = [.. sweeps.Select(w => Dbm(w.Pout.Max()))], gain = [.. sweeps.Select(w => At(w.Pout, w.Gain, average))],
                 full = [.. sweeps.Select(w => At(w.Pout, w.Gain, Math.Min(peak, 0.995 * w.Pout.Max())))];
        var drive = Rows(fs, ["Drain efficiency, one tone", "Drain efficiency, signal", "Peak power", "Gain at average power", "Gain at peak power"],
            [[.. cw.Select(v => F(v, "0.0") + " %")], [.. over.Select(v => F(v, "0.0") + " %")], [.. top.Select(v => F(v, "0.0") + " dBm")], [.. gain.Select(v => F(v, "0.0") + " dB")], [.. full.Select(v => F(v, "0.0") + " dB")]]);
        // DPD's own rows, a dash at a frequency it was not run at
        string[][] Dpd(JsonObject d) => DpdRows((JsonArray)d["runs"]!, fs, inp.Emission ? inp.EmissionOffset : null, d["missed"] as JsonArray);
        if (dpds.Length == 1 && !several) foreach (string[] row in Dpd(dpds[0])) ((JsonArray)drive["rows"]!).Add(Designer.Strings(row));
        string units = inp.DrawingUnits is "mil" or "um" or "mm" ? inp.DrawingUnits : (string?)inp.PcbTechnology?["displayUnit"] switch { "mil" or "inch" => "mil", "um" => "um", _ => "mm" };
        string Length(double m) => units switch { "mil" => F(m / 25.4e-6, "0") + " mil", "um" => F(m * 1e6, "0") + " µm", _ => F(m * 1e3, "0.0") + " mm" };
        JsonObject Side(string side, double is_, double most) => Figure(Length(is_), $"Board {side}, from pkg centre", $"at most {Length(most)}", is_ <= most + 5e-5);
        Slide("Requirements and result", $"{F(over.Min(), "0.0")} % with the signal and {F(cw.Min(), "0.0")} % on one tone at {F(Dbm(average), "0.0")} dBm, worst in band; {F(top.Min(), "0.0")} dBm peak.", [1, 1],
            Figures(0,
                [Against(top.Min(), Dbm(peak), 0.5, "dBm", "Peak power, worst in band"), Against(over.Min(), inp.Floor, 1, "%", "Drain efficiency, signal"), Against(cw.Min(), inp.Floor, 1, "%", "Drain efficiency, one tone"),
                 Against(gain.Min(), inp.GainGoal, 1, "dB", "Gain at average, worst"), .. onBoard && cells.FirstOrDefault(c => c.Name == board)?.Size is { } size
                    ? new[] { Side("input", size.Input, s.Board!.MostInput), Side("output", size.Output, s.Board.MostOutput) } : []]),
            Level(Picture(0, "Drain efficiency", Over(inp, sweeps, "eff", w => [.. w.Pout.Zip(w.Pdc, (p, d) => 100 * p / d)], "Drain efficiency, %"))),
            Item(1, "Over the band", drive),
            Text(1, null, $"Dies: {inp.DiesSaid}, {(inp.OwnHeat ? $"from their own heat; {Temperatures.SinkAt(inp)} at {F(inp.SinkC, "0")} °C" : "as typed, not from their own heat")}. Signal: a clipped Rayleigh envelope of {F(inp.Distribution.PaprDb, "0.0")} dB, quasi-static, from the one-tone sweep. Peak power: the highest of that sweep. " + (averages.Length > 0 ? "" : dpds.Length > 0 ? "DPD: circuit envelope with a modulated signal. " : "DPD not run. ")
                + (module ? "The final stage alone, from 50 Ω at the splitter; laminate lines, chip parts with loss, wires and transistor models included." : onBoard ? "Board, package, wires and transistor models included." : "Package, wires and output network included; no board.")
                + (em && solved!.Unconfirmed.Length > 0 ? $" {EmStep.EmModel}: {solved.Unconfirmed}." : "")),
            Level(Picture(1, "AM-AM", Over(inp, sweeps, "gain", w => w.Gain, "Gain, dB"))));
        // each path's stability is worked out further on, and stands with these
        var results = (JsonArray)slides[^1]!["items"]![0]!["figures"]!;
        // several carriers would leave the pictures above no room: their rows have a slide, side by side
        if (several)
        {
            stands = dpds.Select(OnOf).Distinct().Count() == 1 ? OnOf(dpds[0]) : null;      // else each table says its own
            Slide("Result with digital predistortion", string.Join("; ", dpds.Select(d => $"NR {F(Emissions.Carrier(d).ChannelMHz, "0")} MHz: worst ACLR {F(((JsonArray)d["runs"]!).Max(x => (double?)x!["states"]![1]!["acpr1"] ?? double.NaN), "0.0")} dBc")) + ".",
                [1, 1], [.. dpds.Select((d, i) => Item(i % 2, $"NR {F(Emissions.Carrier(d).ChannelMHz, "0")} MHz", Rows(fs, [.. Dpd(d).Select(x => x[0])], [.. Dpd(d).Select(x => x[1..])]))),
                    Text(0, null, $"Circuit envelope at {F(Dbm(average), "0.0")} dBm average with the modulated signal{(module ? ", driver included" : "")}. ACLR is the worse side.")]);
            stands = on;
        }
        if (over.Min() < inp.Floor) open.Add($"Drain efficiency over the signal is {F(inp.Floor - over.Min(), "0.0")} points below the goal at its worst.");
        if (Math.Round(cw.Min(), 1) < inp.Floor) open.Add($"Drain efficiency on one tone is {F(inp.Floor - cw.Min(), "0.0")} points below the goal at its worst.");
        if (Math.Round(gain.Min(), 1) < inp.GainGoal) open.Add($"Gain at the average is {F(inp.GainGoal - gain.Min(), "0.0")} dB below the goal at its worst.");
        if (Dbm(peak) - top.Min() is >= 0.005 and var under) open.Add($"Peak power is {F(under, under < 0.1 ? "0.00" : "0.0")} dB short at its worst.");

        if (Shelf(module ? lineup : sweeps, average, peak) is { } shelf)
            open.Add($"Near {F(shelf.Dbm, "0.0")} dBm the output rises only {F(shelf.Slope, "0.0")} dB for each dB of drive ({Mhz(shelf.F)} MHz): {(inp.OnePath ? "the device saturates there. DPD corrects less" : "the main saturates before the peaking device takes over. DPD corrects less there; turn the peaking device on earlier")}.");
        if (gain.Max() - full.Min() > 3) open.Add($"Gain falls to {F(full.Min(), "0.0")} dB at peak power, from {F(gain.Zip(full).MinBy(g => g.Second).First, "0.0")} dB at the average: the driver has to supply it.");

        if (module) LineupSlide(inp, lineup, npy, average, peak, fs, Slide);
        stands = null;
        if (inp.OnePath) ClassSlide(inp, h, Slide);
        EmSolves[] solves = [], others = [];
        if (em)
        {
            solves = [.. solved!.Files.Select(f => One(f, solved.Quick is null ? "" : ", final"))];
            others = [.. (solved.Quick?.Files ?? []).Select(f => One(f, ", quick"))];
            EmSolves One((EmBlock Block, string File) f, string which) => EmSolves.Read(f.Block.Title + (EmStep.OnlyMesh(root, f.Block, name + "_pkg", state) ? ", mesh set by hand" : ""), f.File) is var is1 && EmStep.HasWires(f.Block) ? is1 with { Title = is1.Title + which } : is1 with { Wires = "" };
            string[] drawn = [.. solved.Files.Where(f => !EmStep.OnlyMesh(root, f.Block, name + "_pkg", state)).SelectMany(f => EmStep.Edited(root, f.Block, name + "_pkg")).Distinct()];
            if (drawn.Length > 0) open.Add($"The 3D view was edited after Place: {string.Join(", ", drawn)}. The 3D EM-based Model is of it as edited.");
            SolvedSlide(inp, h, id, state, solved, solves, harmonics, Slide, both && Versions.Two(state));
        }

        // ── what it is ──
        // each device at its own bias, then both at the main's: the peaking one's S-parameters are taken there
        double[] width = [.. p4.Design.Paths.Select(d => d.Mm)], vdd = [.. inp.Paths.Select(q => q.Vdd)], own = [.. width.Select(_ => double.NaN)], taken = [.. own];
        if (models && !module)
        {
            own[0] = taken[0] = TuneStep.Quiescent(inp, id, s, 0, inp.First.Vgs, messages);
            for (int k = 1; k < own.Length; k++) (own[k], taken[k]) = (TuneStep.Quiescent(inp, id, s, k, inp.Paths[k].Vgs, messages), TuneStep.Quiescent(inp, id, s, k, inp.First.Vgs, messages));
        }
        else if (models)
        {
            own[0] = taken[0] = ModuleStep.Quiescent(inp, id, cells, 0, inp.First.Vdd, inp.First.Vgs, messages);
            for (int k = 1; k < own.Length; k++) (own[k], taken[k]) = (ModuleStep.Quiescent(inp, id, cells, k, inp.Paths[k].Vdd, inp.Paths[k].Vgs, messages), ModuleStep.Quiescent(inp, id, cells, k, inp.Paths[k].Vdd, inp.First.Vgs, messages));
        }
        string Widths = string.Join(" + ", width.Select(mm => F(mm, "0.##")));
        string Idq(double a, int k) => $"{F(1000 * a / width[k], "0.0")} mA/mm";
        string Own(int k) => double.IsFinite(own[k]) ? $", IDQ {Idq(own[k], k)}" : "";
        string[][] parts0 =
        [
            .. inp.Paths.Select((q, k) => new[] { q.Path.Label, $"{F(width[k], "0.#")} mm gate width", $"{F(q.Vdd, "0")} V, VGS {F(q.Vgs, "0.00")} V{Own(k)}" }),
            new[] { "Package", inp.Package, "" }, new[] { "Shunt blocking capacitor", $"{F(inp.Cshunt * 1e12, "0")} pF", inp.OnePath ? inp.Shunts("final") ? "" : "none" : Networks.Combiner(inp) is not null ? "one for both" : inp.Shunts("main") && inp.Shunts("peaking") ? "each device" : inp.Shunts("main") ? "main only" : "peaking only" },
            new[] { "Baseband", $"{F(inp.DecC * 1e9, "0.#")} nF", $"{F(inp.DecR, "0.##")} Ω in series" },
        ];
        var made = parts0.ToList();
        for (int k = 0; onBoard && k < inp.Paths.Count; k++)
        {
            var d = s.Board!.Damper(k);
            string t = inp.Paths[k].Path.Label;
            made.Add([$"{t} gate feed", $"{F(90 * d.Feed, "0")}° line", $"{F(d.FeedR, "0.#")} Ω, then {F(inp.BiasC * 1e12, "0.#")} pF"]);
            if (d.R > 0) made.Add([$"{t} gate damping", $"{F(d.R, "0.#")} Ω in the line", $"{F(d.L * 1e9, "0.#")} nH + {F(d.C * 1e12, "0.##")} pF past it"]);
        }
        var traps = inp.Paths.Select(q => q.Path.Id).Select(d => (Name: Designer.Cap(d), Trap: Networks.Trap(inp, p4.Design, d))).Where(t => t.Trap is not null).Select(t => (t.Name, At: t.Trap!.Value)).ToArray();
        var compared = Layouts(id, root, module ? [("Module", product), ("Final stage", final)] : onBoard ? [("Package", product), ("Board", board)] : [("Package", product)], open);
        if (module) ModuleSlide(inp, ModuleStep.Spec(inp, spec), compared, Slide);
        else Slide("What it is", $"{Widths} mm of gate width in {inp.Package}" + (!onBoard ? "." : inp.OnePath ? ", on a board with its input and output match." : ", on a board with its splitter and combiner."), [1, 1],
            Item(0, "Parts", Table(["", "Value", ""], made)),
            compared,
            Item(1, "Bond wires", Table(["Array", "Wires", "Diameter", "Loop, mm"], [.. inp.Wires.Where(w => w.Count > 0 && (!inp.Joined || w.Array != "main shunt")).SelectMany(w => inp.Joined && w.Array == "main series" && inp.Wires.All(o => o.Array != "main onward") ? new[] { w, w with { Array = "main onward" } } : [w]).Select(w => new[] { $"{PackagedPlacement.WireGroup(w.Array.Split(' ')[0], w.Array.EndsWith("onward") ? "D3" : w.Array.EndsWith("shunt") ? "D2" : "D1")}, {w.Array}", $"{w.Count}", $"{F(w.Mil, "0.#")} mil", F((s.Low.Contains(w.Array) ? s.LowLoop : s.Loops.GetValueOrDefault(w.Array, s.Loop)) * 1e3, "0.00") + (s.Low.Contains(w.Array) ? " ALAP" : "") })])),
            Item(1, "Input match", Table(["Device", "Capacitor", "Wires"], [.. inp.InParts.Select(w => new[] { Designer.Cap(w.Device), $"{F(1e12 * EmStep.InputC(cells, name, w.Device, w.C), "0.#")} pF", $"{w.Count} × {F(w.Mil, "0.#")} mil" })])),
            traps.Length == 0 ? null : Item(1, "2nd harmonic at the gate, in the package", Table(["Device", "Capacitor", "Wires (G3)", "Resonance"], [.. traps.Select(t => new[]
                { t.Name, $"{F(t.At.C * 1e12, "0.#")} pF", $"{t.At.Count} × {F(t.At.Mil, "0.#")} mil, {F((Networks.WireL(p4, state, $"{t.Name.ToLowerInvariant()} 2f0") ?? t.At.L) * 1e9, "0.00#")} nH", $"{F(t.At.At, "0.00")} × 2f0" })])));

        // ── the models under every number ──
        ReportModels.Transistor? fet = null;
        if (models && inp.Model is { Length: > 0 } modelFile)
            try { fet = ReportModels.Transistor.Read(Path.IsPathRooted(modelFile) ? modelFile : Path.Combine(workspace, modelFile)); }
            catch (Exception e) when (e is IOException or FormatException or System.Text.Json.JsonException or InvalidDataException or UnauthorizedAccessException) { open.Add($"The transistor model's own description was not read: {e.Message}"); }
        bool lagOn = fet is { HasTraps: true } && ReportModels.On(cells, "DrainLag") && ReportModels.On(cells, "GateLag"), corrected = dpds.Length > 0;
        string dies = $"Off: dies held at {inp.DiesSaid}";
        Slide("Models", fet is null ? "Level 1 transistors: no model was given." : $"{fet.Name}; trapping {(fet.HasTraps ? lagOn ? "on" : "off" : "is not in the model")}, self-heating off.", [1],
            Item(0, "What each part is calculated from", Table(["Part", "Model", "Type"],
            [
                ["Transistors", fet?.Name ?? "level 1", fet is null ? "Piecewise-linear current with a knee, constant capacitances" : fet.Kind + $"; scaled to {string.Join(" and ", width.Select(mm => F(mm, "0.##")))} mm by fingers{(double.IsFinite(Temperatures.Limit(inp)) ? $"; its law ends at {F(Temperatures.Limit(inp), "0")} °C" : "")}; representative values"],
                .. em ? new[] { new[] { module ? "Bond wires, laminate" : "Bond wires, package, board", solves[0].Solver, "3D EM, S-parameters: see How it was solved; chip parts and dies are joined to its ports" } }
                    : new[] { new[] { "Bond wires", "wBond component", "Partial inductances from each wire's shape, with every mutual" } },
                .. !em && onBoard ? new[] { new[] { "Board lines", "microstrip lines, steps, bends, tees", "Closed-form equations with loss and dispersion" } } : [],
                .. em && module ? new[] { new[] { "Routes to the pins", "lines and vias", "Equation-based Model: under the first ground, outside the solve" } } : [],
                .. !em && module ? new[] { new[] { "Laminate lines, vias", "microstrip lines, steps, bends, tees; vias", "Closed-form equations with loss and dispersion" } } : [],
                ["Capacitors, resistors", "lumped", "Ideal value with the series resistance and inductance the design states"],
                ["Die temperature", inp.OwnHeat ? "formulas" : "typed", $"{Capital(inp.DiesSaid)}{(inp.OwnHeat ? $": each die's own heat at the {inp.TempAt}, down through {(module ? "die, attach and the laminate's copper bars" : Networks.Leadless ? $"die, attach, lead frame and the board's {(inp.Coin ? "copper coin" : "plated holes")}" : "die, attach, flange and solder")}; no 3D FEM solve" : "")}"],
                ["Wire and trace temperature", "formulas", $"One-dimensional conduction, from harmonic-balance currents{(em ? " on the Equation-based Model" : "")}; no 3D FEM solve"],
            ])),
            fet is null ? null : Item(0, "Memory effects in the transistor model", Table(["Effect", "In the model", "Power, efficiency and gain slides", corrected ? "DPD slide" : averages.Length > 0 ? "Average performance slide" : "DPD slide (not run)"],
            [
                ["Trapping", fet.Traps, !fet.HasTraps ? "—" : lagOn ? "On, settled at each drive level" : "Off", !fet.HasTraps ? "—" : lagOn ? "On, followed in time" : "Off"],
                ["Self-heating", fet.HasHeat ? "thermal network" : "none in the model", dies, dies],
            ])));

        // ── pictures ──
        string unseen = module ? "airbox,ports" : $"{Networks.Cover},airbox,ports";
        string[] Solid(string c3d, params string[] from) => ["render", c3d, "--filled", .. from.Length > 0 ? from : ["--iso"], "--hide", unseen, .. Dielectrics(inp).SelectMany(m => new[] { "--layer-colors", $"{m}={BoardColor}" })];
        string[] Sheet(string clay, string sheet) => ["render", clay, "--drawing", sheet, "--units", units];
        // gates at the bottom and drains at the top, as a package with named leads is drawn; a leadless one is laid out with its gates at the left
        string[] Assembly(string clay, string sheet) => Networks.LeadlessPads() is null ? Sheet(clay, sheet) : [.. Sheet(clay, sheet), "--turn", "90"];
        if (module && File(product, "layout", ".clay") is { } laminate)
        {
            // the places of the parts and the lines, and no package or assembly sheet: the module is the package
            Slide("Module", "Every die, part and line on the laminate; its dimensions are to each part's centre, from the lower left corner.", [1], Picture(0, null, Sheet(laminate, "board")));
            if (File(product, "3d", ".c3d") is { } solid) Slide("Module in 3D", "The dies stand on copper-filled bars down to the ground pad.", [1], Picture(0, null, Solid(solid)));
            var lam = ModuleStep.Spec(inp, spec);
            string Draw(string file, string json) { string path = Path.Combine(Designer.Staging!, file); System.IO.File.WriteAllText(path, json); return path; }
            Slide("Pins", "From above, through the module." + (lam.Pins.Any(q => q.Name == "NC") ? " The NC pins are not connected, on purpose." : ""), [1], Picture(0, null, ["render", Draw("pa-report-pins.clay", ModulePictures.Pins(lam))]));
            Slide("Supply and gate routes", $"On {lam.Board.Bias}, from the via at each part to the via at its pin; widths in mm. No bond wire goes to a pin.", [1.6, 1],
                Picture(0, null, ["render", Draw("pa-report-routes.clay", ModulePictures.Routes(lam))]),
                Item(1, "From each pin to the part it feeds", Table(["Pin", "Net", "On metal", "Width, mm", "Length, mm", "mΩ", "nH"], ModuleStep.Ways(inp, spec))));
            // one after another at one place and one scale, so that paging through them flips the layers
            string[] Level(int n, bool vias) => ["render", laminate, "--merged", "--layers", ModuleStep.LayersOf(inp, n, vias), "--window", ModulePictures.Frame];
            for (int n = 0; n < lam.Board.Metals.Count; n++)
            {
                Slide(lam.Board.Metals[n].Name, "Layers from above, all at one place and scale: page up and down to flip through them.", [1], Picture(0, null, Level(n, false)));
                if (n < lam.Board.Metals.Count - 1) Slide($"Vias, metal {n + 1} to {n + 2}", "Layers from above, all at one place and scale: page up and down to flip through them.", [1], Picture(0, null, Level(n, true)));
            }
            Slide("Metal density", "Copper of each metal over the module, and the least and most of it in a window moved over the module. The limits are assumed: ask the laminate's supplier.", [1], Picture(0, null, Sheet(laminate, "metal-density")));
            if (File(product, "3d", ".c3d") is not null)
                foreach (var (what, mark) in inp.Paths.Select(q => (inp.OnePath ? "final stage" : $"{q.Path.Id}, final stage", $"X{q.Path.Upper}1")).Prepend(("driver", "XD1")))
                    Slide($"Cross-section: {what}", "The laminate and the copper bar vias that carry the die's heat and source current to the ground pad.", [1], Picture(0, null, [.. Sheet(laminate, "die-section"), "--part", mark]));
            Slide("Wires and the bonding tool", "The chips are soldered first, then the dies attached, then the wires bonded. The tool: 150 µm wide at its tip, opening 30°.", [1],
                Picture(0, null, ["render", Draw("pa-report-side.clay", ModulePictures.Side(lam, 2))]));
            Slide("Module lines", "Width × length of the wide lines; the rest are in the list on the next slide.", [1], Picture(0, null, Sheet(laminate, "board-lines")));
            Slide("Module line list", "Every line, and where its centre is.", [1], Picture(0, null, Sheet(laminate, "line-list")));
        }
        else if (File(product, "layout", ".clay") is { } flat)
            Slide("Package", Networks.Leadless ? "The dies and capacitors stand on the thermal pad." : "The flange runs under the whole package; the dies and capacitors stand on it.", [1, 1],
                Picture(0, "From above", Assembly(flat, "package")),
                File(product, "3d", ".c3d") is { } solid ? Picture(1, "In 3D, on its heat sink", Solid(solid)) : null);
        if (!module && File(product, "layout", ".clay") is { } built)
        {
            Slide("Assembly drawing 1: die attach", "Where every die and capacitor goes, before any wire.", [1], Picture(0, null, Assembly(built, "die-attach")));
            Slide("Assembly drawing 2: wire bonding", "Where every row of feet stands, and the pitch of each group.", [1], Picture(0, null, Assembly(built, "wire-bond")));
            Slide("Assembly drawing 2: wire loops", "Span, loop height, and how far each foot is from the pad and die edges.", [1], Picture(0, null, Assembly(built, "wire-loops")));
            foreach (var (device, mark) in inp.Paths.Select(q => (q.Path.Id, q.Path.Upper)))
                Slide($"Assembly drawing 2: {device} wires from the side", "Numbered in the order they are bonded; the dashed cones are the bonding tool at the feet.", [1], Picture(0, null, [.. Assembly(built, "package-side"), "--wires", mark]));
            Slide("In-package parts and wire bonds", "Span is foot to foot in plan; loop is the crest above the lower foot.", [1],
                Picture(0, "Parts", Assembly(built, "package-bom"), 0.45), Picture(0, "Wire bonds", Assembly(built, "wire-table"), 0.55));
            Slide("Assembly drawing 2: every wire", "Both feet of each wire, from the package's centre.", [1], Picture(0, null, Assembly(built, "wire-list")));
        }
        if (onBoard)
        {
            Slide("Board", $"{Path.GetFileNameWithoutExtension(inp.PcbTech)}: {(inp.OnePath ? "input" : "splitter and input")} match at the left, {(Networks.Combiner(inp) is null && !inp.OnePath ? "combiner" : "output match")} at the right.", [1],
                Picture(0, null, Sheet(File(board, "layout", ".clay")!, "package-on-board")));
            if (File(board, "3d", ".c3d") is { } solid) Slide("Board in 3D", Networks.Leadless ? "The package is soldered to the board; its thermal pad needs vias or a coin through to the heat sink." : "The flange stands in a pocket of one heat sink that runs under the whole board.", [1], Picture(0, null, Solid(solid)));
            string art = File(board, "layout", ".clay")!;
            Slide("Board dimensions", "Outline, package opening and the place of every fitted part.", [1], Picture(0, null, Sheet(art, "board")));
            Slide("Board lines", "Width × length of the wide lines; the rest are in the list on the next slide.", [1], Picture(0, null, Sheet(art, "board-lines")));
            Slide("Board parts and lines", "Everything fitted to the board. Connectors, the heat sink and its screws are not in the design yet.", [1.35, 1],
                Picture(0, "Board parts", Sheet(art, "board-bom")), Picture(1, "Lines, and where each one's centre is", Sheet(art, "line-list")));
        }

        // ── each device at the package's leads ──
        if (models && !module) Designer.Stage("Report: each device at the package", 0.13, 0.15, 4);
        // the package's solve alone where there is one; a board solved with it leaves this to equations
        Func<string, string>? leads = em && solved!.Package is { } alone1 ? cnl => alone1(cnl, false) : null;
        stands = !em ? on : leads is null ? EmStep.EqModel : $"Package: {on}";
        if (models && !module)
            for (int k = 0; k < inp.Paths.Count; k++)
            {
                string which = inp.Paths[k].Path.Label;
                if (TuneStep.Device(inp, id, s, k, inp.First.Vgs, 0.6 * f0, 1.7 * f0, 331, messages, on: leads) is not { } d) return null;
                string z = Path.Combine(Designer.Staging!, $"pa-report-z{k}.npy");
                static double Db(Complex v) => 20 * Math.Log10(v.Magnitude);
                Npy.Write(z, "freq", "Hz", d.F, ("Rin", [.. d.Zin.Select(v => v.Real)]), ("Xin", [.. d.Zin.Select(v => v.Imaginary)]), ("Rout", [.. d.Zout.Select(v => v.Real)]), ("Xout", [.. d.Zout.Select(v => v.Imaginary)]),
                    ("S11", [.. d.S.Select(m => Db(m[0, 0]))]), ("S22", [.. d.S.Select(m => Db(m[1, 1]))]));
                double zi = TuneStep.Resonance(d.F, d.Zin), zo = TuneStep.Resonance(d.F, d.Zout);
                string G(double f) => double.IsFinite(f) && f > 0 ? F(f / 1e9, "0.00") + " GHz" : "outside the sweep";
                int[] at = [.. fs.Select(f => Enumerable.Range(0, d.F.Length).MinBy(i => Math.Abs(d.F[i] - f)))];
                string Zs(Complex v) => $"{F(v.Real, "0.0")}{(v.Imaginary < 0 ? "−" : "+")}j{F(Math.Abs(v.Imaginary), "0.0")} Ω";
                string bias = $"VDD {F(vdd[k], "0")} V, IDQ {Idq(taken[k], k)} ({F(1000 * taken[k], "0")} mA), VGS {F(inp.First.Vgs, "0.00")} V. ";
                Slide($"{which} device at the package leads", bias + $"Input resonance {G(zi)}{(zi > hi ? ", above the band" : "")}; output resonance {G(zo)}{(zo < lo ? ", below the band" : "")}.", [1, 1, 1],
                    Picture(0, "S11 and S22", ["plot", d.Path, "--type", "smith", "--trace", "cube=S,i=1,j=1,label=S11", "--trace", "cube=S,i=2,j=2,label=S22"]),
                    Item(0, null, Rows(fs, ["Zin", "Zout", "μ", "μ′", "MAG or MSG"], [[.. at.Select(i => Zs(d.Zin[i]))], [.. at.Select(i => Zs(d.Zout[i]))], [.. at.Select(i => F(TuneStep.Mu(d.S[i]).Load, "0.00"))], [.. at.Select(i => F(TuneStep.Mu(d.S[i]).Source, "0.00"))], [.. at.Select(i => F(d.Gain[i], "0.0") + " dB")]])),
                    Picture(1, "Zin, Ω", ["plot", z, "--freq-unit", "GHz", "--trace", "cube=Rin,label=R", "--trace", "cube=Xin,label=X", "--ylabel", "Zin, Ω", "--legend", "below"]),
                    Picture(2, "Zout, Ω", ["plot", z, "--freq-unit", "GHz", "--trace", "cube=Rout,label=R", "--trace", "cube=Xout,label=X", "--ylabel", "Zout, Ω", "--legend", "below"]),
                    Text(1, null, $"{(inp.OnePath ? "The device in its package" : "This device alone, the other pinched off")}; 50 Ω on the other port; {(k == 1 ? $"at the main's gate voltage, since at its own ({F(inp.Peaking.Vgs, "0.00")} V{Own(1)}) it has no small-signal gain; " : "")}dies at {inp.DiesSaid}."));

                // the same device from near DC: where it is stable is asked over all of it, and its dips against 50 Ω are read off a level
                if (TuneStep.Device(inp, id, s, k, inp.First.Vgs, 1e7, 2 * f0, 801, messages, "pa-device-wide", leads) is not { } wide) return null;
                var mu = wide.S.Select(TuneStep.Mu).ToArray();
                string m = Path.Combine(Designer.Staging!, $"pa-report-mu{k}.npy");
                Npy.Write(m, "freq", "Hz", wide.F, ("mu", [.. mu.Select(v => v.Load)]), ("mup", [.. mu.Select(v => v.Source)]));
                var weak = Below(wide.F, mu);
                double inBand = at.Min(i => Math.Min(TuneStep.Mu(d.S[i]).Load, TuneStep.Mu(d.S[i]).Source));
                string Dip(int i, int j) => $"{F(d.F[Enumerable.Range(0, d.F.Length).MinBy(q => d.S[q][i, j].Magnitude)] / 1e9, "0.00")} GHz";
                Slide(inp.OnePath ? "In its package: resonances and stability" : $"{which} path: resonances and stability", bias + (weak.Length == 0 ? "μ and μ′ above 1 from 10 MHz to twice the band" : $"μ and μ′ below 1 {weak}") + $"; at least {F(inBand, "0.00")} in band.", [1, 1],
                    Picture(0, "S11 and S22, dB", ["plot", z, "--freq-unit", "GHz", "--trace", "cube=S11,label=S11,color=red", "--trace", "cube=S22,label=S22,color=blue", "--ylabel", "dB", "--legend", "below"]),
                    Picture(1, "μ and μ′", ["plot", m, "--freq-unit", "GHz", "--trace", "cube=mu,label=μ (load),color=red", "--trace", "cube=mup,label=μ′ (source),color=blue", "--ylabel", "μ", "--axis", "y:range=-1:1.5,step=0.5", "--legend", "below"]),
                    Text(0, null, $"Against 50 Ω, S11 is lowest at {Dip(0, 0)} and S22 at {Dip(1, 1)}. The resistance peaks at {G(zi)} at the input and {G(zo)} at the output."),
                    Text(1, null, $"At the package leads. Above 1 is unconditionally stable. {(inp.OnePath ? "T" : "The other device is pinched off; t")}he board's gate feed resistor is not in this."));
                if (weak.Length > 0) open.Add($"The {which.ToLowerInvariant()} {(inp.OnePath ? "device" : "path alone")} has μ below 1 {weak} at the package leads.");
                if (!(zi > hi)) open.Add($"The {which.ToLowerInvariant()} input does not resonate above the band.");
                if (!(zo < lo)) open.Add($"The {which.ToLowerInvariant()} output does not resonate below the band.");
            }

        // ── the amplifier over drive ──
        stands = on;
        Slide(OverDrive, $"{F(cw.Min(), "0.0")} to {F(cw.Max(), "0.0")} % at {F(Dbm(average), "0.0")} dBm across the band.", [1, 1, 1],
            Picture(0, "Drain efficiency", Over(inp, sweeps, "eff", w => [.. w.Pout.Zip(w.Pdc, (p, d) => 100 * p / d)], "Drain efficiency, %")),
            Picture(1, "AM-AM", Over(inp, sweeps, "gain", w => w.Gain, "Gain, dB")),
            Picture(2, "AM-PM", Over(inp, sweeps, "pm", w => w.Phase, "Phase, °")));

        if (models) LoadlineSlide(inp, id, bench, fs, Slide, open, messages);
        bool whole50 = onBoard || module;       // between 50 Ω connectors, or a module's pads
        if (models && whole50) GateSlide(inp, id, bench, product, fs, Slide, messages);

        // ── the load-pull, where one was run of the design as it is ──
        var pulls = LoadPullStep.Slides(inp, h, p4, id, state);
        foreach (var pull in pulls)
        {
            stands = pull.On == EmStep.On3dEm ? EmStep.EmModel : EmStep.EqModel;
            Slide(pull.Title, pull.Line, [1, 1], Picture(0, "Power and efficiency", [.. pull.Power]), Picture(1, "Gain", [.. pull.Gain]), Item(0, null, Table(pull.Columns, pull.Rows)));
        }
        stands = on;

        // ── each path by itself, between the board's 50 Ω lines ──
        // a cut path needs the board's lines: they stay on equations round the package's solve, and a module or a board solved with its package is cut on equations
        string cut = em && solved!.Package is { } within ? within(circuit, true) : circuit;
        if (em) stands = solved!.Package is null ? EmStep.EqModel : $"Package: {on}; board: {EmStep.EqModel}";
        double? paths = models && whole50 && !inp.OnePath ? PathSlide(inp, id, cut, circuit, f0, lo, hi, k => $"IDQ {Idq(taken[k], k)}", File(board, "layout", ".clay") is { } clay ? Sheet(clay, "board-planes") : null, Slide, open, messages) : null;

        stands = on;
        Designer.Stage("Report: stability on the board", 0.38, 0.41, 3);
        if (whole50 && Small(inp, id, bench, f0, messages) is { } small)
        {
            var (low, weak) = (small.F.Zip(small.Mu).Where(m => m.First < 0.5 * f0).Min(m => m.Second), small.F.Zip(small.Mu).Where(m => m.Second < 1).Select(m => m.First).ToArray());
            // μ below 1 alone does not oscillate: the other port's termination has to reflect enough to close the loop
            const double Most = 20;
            var cold = models ? Small(inp, id, DieTemperatures.All(bench, 25), f0, messages, "pa-report-cold") : null;
            string hold = small.Vswr >= Most ? $"No oscillation with both ports at {F(Most, "0")}:1 VSWR at once, at any phase." : $"No oscillation with both ports at up to {F(small.Vswr, "0.0")}:1 VSWR at once, at any phase and frequency.";
            if (small.Vswr < 3) open.Add($"The board can oscillate with both ports above {F(small.Vswr, "0.0")}:1 VSWR.");
            Slide("Stability of the board", weak.Length == 0 ? "Unconditionally stable from 10 MHz to twice the band." : $"μ below 1 from {F(weak.Min() / 1e9, "0.00")} to {F(weak.Max() / 1e9, "0.00")} GHz; {(low >= 1 ? "stable" : "not stable")} below half the band.", [1, 1],
                Picture(0, "S-parameters, dB", ["plot", small.File, "--freq-unit", "GHz", "--trace", "cube=S21", "--trace", "cube=S11", "--trace", "cube=S22", "--y", "-30:20"]),
                Picture(1, "μ and μ′ at the board's connectors", ["plot", small.File, "--freq-unit", "GHz", "--trace", "cube=mu,label=μ (load),color=red", "--trace", "cube=mup,label=μ′ (source),color=blue", "--ylabel", "μ", "--axis", "y:range=0:3,step=0.5", "--legend", "below"]),
                Text(0, null, $"Small signal, {(inp.OnePath ? "the device at its" : "both devices at their")} own bias, dies at {inp.DiesSaid}.{(cold is null ? "" : $" With the dies at 25 °C μ is at least {F(cold.Mu.Min(), "0.00")}.")}"), Text(1, null, hold));
            if (cold is not null && cold.Mu.Min() < 1 && low >= 1) open.Add($"With the dies at 25 °C μ falls to {F(cold.Mu.Min(), "0.00")} at the board's connectors.");
            if (weak.Length > 0) open.Add($"μ is below 1 from {F(weak.Min() / 1e9, "0.00")} to {F(weak.Max() / 1e9, "0.00")} GHz at the board's connectors.");
        }
        if (unsteady.Length > 0 && models && whole50) open.Add($"{unsteady}: press Final 3D EM.");
        var states = models && whole50 ? WholeSlide(inp, id, bench, f0, Slide, open, messages) : null;
        bool? whole = states?.Steady;
        if (inp.OnePath) paths = states?.Needs;       // with one path the whole amplifier is it
        if (paths is { } needs && inp.PathStable && !PathMet(needs, whole, inp.PathLoss)) open.Add(PathOpen(needs, whole, inp.PathLoss, inp.OnePath));
        var path = PathFigure(inp.PathStable, paths, whole, inp.PathLoss, unsteady, inp.OnePath);
        // among 3D's results: what the paths were cut out of
        if (em && paths is not null && !inp.OnePath) path["goal"] = $"{path["goal"]}\n{(solved!.Package is null ? EmStep.EqModel : "Package alone " + EmStep.EmBased)}";
        results.Add((JsonNode)path);

        // ── what the transistors see round DC ──
        if (models && whole50 && Baseband(inp, id, bench, product, f0, average, At(lineup[1].Pout, lineup[1].Gain, average), [.. dpds.Where(d => OnOf(d) == on)], messages) is { } bb)
        {
            string tones = $"Equal, {F(Dbm(average), "0.0")} dBm average together, round {Mhz(f0)} MHz, {F(bb.Spacings[0] / 1e6, "0")} to {F(bb.Spacings[^1] / 1e6, "0")} MHz apart; voltage over current at the difference frequency.";
            string carrier = bb.Envelope is { } e ? $" The same ratio from the circuit envelope run of the DPD at {Mhz(e)} MHz." : "";
            string Low(Curve c) => c.Below1 switch { double.PositiveInfinity => "below 1 Ω throughout", { } b => $"below 1 Ω to {Mhz(b)} MHz", _ => c.Ohms.Zip(c.F).Where(z => double.IsFinite(z.First)).MaxBy(z => z.First) is var z ? $"at most {F(z.First, "0.0")} Ω, at {Mhz(z.Second)} MHz" : "" };
            // a package's solve that has no point at or near DC leaves the curves under its first one to what the block does there
            if (em && solves.Max(x => x.Sweep?.Low ?? 0) is > 10e6 and var from) open.Add($"The 3D EM solve starts at {Mhz(from)} MHz: results under that are not solved.");
            // the figure a designer looks for first, and nothing else
            int each = inp.Paths.Count;          // the drains first, then the gates
            string First(int from) => string.Join(" / ", bb.Out[from..(from + each)].Select(c => c.First is { } m ? Mhz(m.F) : "none")) + " MHz";
            string Head(string name, Curve c) => c.First is { } p ? $"{name}: {F(p.Ohms, p.Ohms < 10 ? "0.0" : "0")} Ω at {Mhz(p.F)} MHz" : name;
            var page = Page("Baseband impedance", $"First resonance{(each > 1 ? ", " + string.Join(" / ", inp.Paths.Select(q => q.Path.Id)) : "")}: drain {First(0)}, gate {First(each)}", [1, 1],
                [.. inp.Paths.SelectMany((q, k) => new[] { Picture(0, Head(q.Path.Label + " drain", bb.Out[k]), bb.Plot(k)), Picture(1, Head(q.Path.Label + " gate", bb.Out[each + k]), bb.Plot(each + k)) })]);
            page["large"] = true;
            Put(page);
            bool probe = bb.Lead.Any(c => c.Ohms.Any(double.IsFinite));
            Slide("Baseband impedance: values and conditions", Capital(string.Join(", ", inp.Paths.Select((q, k) => $"{q.Path.Id} drain {Low(bb.Out[k])}"))) + ".", [1, 1],
                Item(0, "At the dies, transistors out", bb.Table(bb.Out)), probe ? Item(1, "At the package leads, coaxial probe", bb.Table(bb.Lead)) : null,
                Text(0, "Transistors out", $"Looking from the die's pads into the wires, package and board, {(inp.OnePath ? "the die" : "both dies")} removed, small signal. The first resonance is read here: the lowest peak that stands a quarter above the dip after it."),
                Text(0, "Transistors in", inp.OnePath ? "The same place with the die there at its own bias." : "The same place with both dies there at their own bias."),
                !probe ? null : Text(1, "Coaxial probe", "At one lead at a time, between package and board, with the supplies on and no RF. The bond wires stand between it and the die, so its peaks are not the die's."),
                Text(0, "Two tones", tones + $" It {(inp.OnePath ? "is" : "includes what the other die's current adds, and is")} left out where the die's own current makes under half of the voltage. Drains only."),
                carrier.Length > 0 ? Text(1, "Modulated signal", carrier.Trim() + " Drains only.") : null);
        }

        // ── heat ──
        bool solder = false;
        if (models && !module && SolderSlide(inp, h, sweeps, npy, results, open) is { } joint) { stands = em ? $"Heat: {on}; temperatures: formulas" : on; Put(joint); solder = true; }
        DieLines(inp, h, p4, module ? lineup : sweeps, npy, results, open, solder);
        stands = EmStep.EqModel;
        if (models && Heat(inp, eqLineup, eqNpy) is { } heat)
        {
            double hottest = heat.Wires.Max(w => w.Over.Max());
            bool cool = hottest <= inp.WireLimit;
            double[][] powers = [.. eqLineup.Select(w => w.Pout)];
            double[] swept = [.. sweeps.Select(w => w.F)];
            string wireModel = $"Formulas, not FEM: heat flow in one dimension along each wire. The heat is each wire's own current from harmonic balance, DC and harmonics, with resistance rising with temperature{(em ? "; on the Equation-based Model, as a solved block has no wire of its own" : "")}. Feet held at {F(inp.PadTempC, "0")} °C{(cells.Any(c => c.Cnl.Contains(" MouldK=", StringComparison.Ordinal)) ? "; the mould compound cools them too" : "")}.",
                   traceModel = $"Formulas, not FEM: at each place on a line, its conductor and dielectric loss from harmonic balance against conduction through the laminate to the board's base at {F(inp.BoardTempC, "0")} °C (heat sink {F(inp.SinkC, "0")} °C). Heat does not spread between lines.",
                   signalText = $"{F(Dbm(average), "0.0")} dBm average modulated signal, {F(inp.Distribution.PaprDb, "0.0")} dB peak to average; ";
            if (ReportModels.Profiles(eqNpy, ReportModels.Wires, swept, powers, inp.PadTempC, average, inp.Distribution, l => l[(l.LastIndexOf(':') + 1)..]) is { } wiresAlong && File(product, "3d", ".c3d") is { } inside)
            {
                bool Output(string w) => inp.Paths.Any(q => w.StartsWith(q.Path.Upper + "D", StringComparison.Ordinal));
                string temps = ReportModels.Write("pa-report-wires.json", "Wire temperature, °C", "wires", wiresAlong);
                string[] Zoom(char k) => [.. Solid(inside), "--margin", "0.01", "--heat", temps, "--focus", string.Join(',', wiresAlong.Names.Where(Output).Select(w => w[..w.IndexOf('/')]).Distinct().Where(a => a[0] == k))];
                Slide("Bond wire temperature", $"Hottest: {wiresAlong.Names[wiresAlong.Hottest][..wiresAlong.Names[wiresAlong.Hottest].IndexOf('/')]}, {F(hottest, "0")} °C; limit {F(inp.WireLimit, "0")} °C.", [1, 1],
                    [.. inp.Paths.Select((q, k) => Picture(k, $"{q.Path.Label}, output wires", Zoom(q.Path.Upper[0]))),
                    Text(0, "Temperature model", wireModel), Text(1, "Signal", signalText + $"{Mhz(wiresAlong.F)} MHz, the hottest of {fs.Length}.")]);
            }
            if (onBoard && File(board, "3d", ".c3d") is { } outside
                && ReportModels.Profiles(eqNpy, ReportModels.Traces, swept, powers, inp.BoardTempC, average, inp.Distribution, l => l[(l.IndexOf(".XB.", StringComparison.Ordinal) is var i and >= 0 ? i + 4 : 0)..]) is { } tracesAlong)
            {
                Slide("Board trace temperature", $"Hottest: {Trace(tracesAlong.Names[tracesAlong.Hottest][(tracesAlong.Names[tracesAlong.Hottest].LastIndexOf('.') + 1)..], inp.OnePath)}, {F(tracesAlong.Max, "0")} °C, {F(tracesAlong.Max - inp.BoardTempC, "0")} °C above the board's base at {F(inp.BoardTempC, "0")} °C.", [1],
                    Picture(0, null, [.. Solid(outside, "--view-dir", "top"), "--margin", "0.01", "--heat", ReportModels.Write("pa-report-traces.json", "Trace temperature, °C", "traces", tracesAlong)]),
                    Text(0, "Temperature model", traceModel + " A bend adds the extra heat of its inside corner, spread by the copper. Tees take their neighbours' temperature. Part pads are drawn plain."), Text(0, "Signal", signalText + $"{Mhz(tracesAlong.F)} MHz, the hottest of {fs.Length}."));
            }
            JsonObject Heated(IEnumerable<(string Name, double[] Over, double Tone)> all) => Table(["", .. fs.Select(f => $"{Mhz(f)} MHz"), $"CW {F(Dbm(average), "0.0")} dBm"], [.. all.Select(w => (string[])[w.Name, .. w.Over.Select(v => F(v, "0")), F(w.Tone, "0")])]);
            if (heat.Traces.Count > 0 && heat.Traces.MaxBy(w => w.Over.Max()) is var hot && hot.Over.Max() > 150)
                open.Add($"{hot.Name}: {F(hot.Over.Max(), "0")} °C over the signal, the base at {F(inp.BoardTempC, "0")} °C. A laminate seldom stands that for long: a wider line, or a 3D thermal run.");
            Slide("Bond wire and trace heating", $"Hottest wire {F(hottest, "0")} °C under the modulated signal, {F(Dbm(average), "0.0")} dBm average; limit {F(inp.WireLimit, "0")} °C" + (heat.Traces.Count > 0 ? $"; hottest trace {F(heat.Traces.Max(w => w.Over.Max()) - inp.BoardTempC, "0")} °C above the board." : "."), [1, 1],
                Item(0, "Bond wires, hottest point, °C", Heated(heat.Wires)),
                heat.Traces.Count > 0 ? Item(1, "Warmest traces, °C", Heated(heat.Traces.Take(6))) : null,
                Text(1, "Under what signal", $"The MHz columns are for the modulated signal: {F(Dbm(average), "0.0")} dBm average, {F(inp.Distribution.PaprDb, "0.0")} dB peak to average, {F(Dbm(average) + inp.Distribution.PaprDb, "0.0")} dBm peak, a clipped Rayleigh envelope. "
                    + $"The CW column is one unmodulated tone held at {F(Dbm(average), "0.0")} dBm, the hottest of the {fs.Length} frequencies."),
                Text(1, "Temperature model", "Wires and traces: one-dimensional conduction formulas at each harmonic-balance drive level, then averaged over the signal's envelope. No 3D FEM thermal solve, no circuit envelope, and the heat does not change the circuit."),
                Text(1, "Held at", $"Wire feet {F(inp.PadTempC, "0")} °C, the board's base {F(inp.BoardTempC, "0")} °C. Wires cool through their feet and the mould compound where there is some."
                    + (heat.Runaway.Length > 0 ? $" At full power on one tone {string.Join(" and ", heat.Runaway)} would run away; the signal is there too briefly." : "")));
            if (!cool) open.Add($"A bond wire reaches {F(hottest, "0")} °C, over the {F(inp.WireLimit, "0")} °C limit.");
            if (heat.Runaway.Length > 0) open.Add($"On one tone at full power {string.Join(" and ", heat.Runaway)} would overheat: more wires there before any CW test.");
        }

        // ── the modulated signal as the amplifier plays it, from its own button ──
        foreach (var set in averages)
        {
            string which = (string)set["label"]!;
            var runs1 = ((JsonArray)set["runs"]!).OfType<JsonObject>().ToArray();
            stands = OnOf(average1);
            // one on the quick solves has no power sweep of its own here
            Sweep[]? by = stands == on ? which == "Line-up" ? lineup : sweeps : stands == EmStep.EqModel ? which == "Line-up" ? eqLineup : eqSweeps : null;
            double[] fr = [.. runs1.Select(r => (double)r["f"]!)], de = [.. runs1.Select(r => (double)r["de"]!)];
            // the same amplifier with DPD, where it was run: each frequency's column beside the one without
            var with = which == "Final stage alone" ? [] : dpds.Where(d => OnOf(d) == OnOf(average1) && Emissions.Carrier(d).ChannelMHz == (double)average1!["channel"]!).SelectMany(d => (JsonArray)d["runs"]!).OfType<JsonObject>().Where(r => r["states"]?[1]?["aclrLower"] is not null)
                .Select(r => { var a = (JsonObject)r["states"]![1]!.DeepClone(); a["f"] = (double)r["f"]!; a["pout"] = (double)a["poutDbm"]!; return a; }).ToArray();
            bool all = fr.All(f => with.Any(r => Math.Abs((double)r["f"]! - f) < 1e6));
            var shownRuns = runs1.SelectMany(r => new[] { r }.Concat(with.Where(a => Math.Abs((double)a["f"]! - (double)r["f"]!) < 1e6))).ToArray();
            // the same power sweep the other slides use, over this run's own output
            double[] quasi = [.. shownRuns.Select(r => { if (r["ratio"] is null || by is null) return double.NaN; var w = by.MinBy(x => Math.Abs(x.F - (double)r["f"]!))!; return Math.Abs(w.F - (double)r["f"]!) < 2e6 ? 100 * TuneStep.Averaged(w.Pout, w.Pdc, Math.Pow(10, (double)r["pout"]! / 10 - 3), AverageStep.Signal(r)) : double.NaN; })];
            string[] Row(string what, Func<JsonObject, int, string> of) => [what, .. shownRuns.Select((r, i) => of(r, i))];
            string N(JsonObject r, string key, string f) => r[key] is { } v ? F((double)v, f) : "—";
            var lines = new List<string[]>
            {
                Row("Average output power, dBm", (r, _) => N(r, "pout", "0.0")), Row("Gain at the average, dB", (r, _) => N(r, "gain", "0.0")),
                Row(which == "Line-up" ? "Efficiency of the line-up, %" : "Drain efficiency, %", (r, _) => N(r, "de", "0.0")), Row("From the one-tone sweep over the same signal, %", (_, i) => double.IsNaN(quasi[i]) ? "-" : F(quasi[i], "0.0")),
                Row("Peak to average, drive / output, dB", (r, _) => $"{N(r, "paprIn", "0.0")} / {N(r, "paprOut", "0.0")}"), Row("Peak output power reached, dBm", (r, _) => N(r, "peak", "0.0")),
                inp.OnePath ? Row("Supply current, A", (r, _) => N(r, "final", "0.000")) : Row("Supply current, main / peaking, A", (r, _) => $"{N(r, "main", "0.000")} / {N(r, "peaking", "0.000")}"),
            };
            if (runs1[0]["driver"] is not null) lines.Add(Row("Supply current, driver, A", (r, _) => N(r, "driver", "0.000")));
            lines.Add(Row("EVM, %", (r, _) => N(r, "evm", "0.0")));
            lines.Add(Row("ACLR lower / upper, dBc", (r, _) => $"{N(r, "aclrLower", "0.0")} / {N(r, "aclrUpper", "0.0")}"));
            string[] shown = ["red", "blue", "green"];
            var argv = new List<string>();
            for (int i = 0; i < runs1.Length; i++)
            {
                string file = Path.Combine(Designer.Staging!, $"pa-report-average{which.Length}-{i}.npy");
                Npy.Write(file, "freq", "Hz", [.. ((JsonArray)runs1[i]["offset"]!).Select(v => 1e6 * (double)v!)], ("Out", [.. ((JsonArray)runs1[i]["spectrum"]!).Select(v => (double)v!)]));
                argv.AddRange(i == 0 ? ["plot", file, "--freq-unit", "MHz", "--trace", $"cube=Out,label={Mhz(fr[i])} MHz,color={shown[i % 3]}"] : ["--trace", $"file={file},cube=Out,label={Mhz(fr[i])} MHz,color={shown[i % 3]}"]);
            }
            double channel = (double)average1!["channel"]!;
            Slide($"Average performance, NR {F(channel, "0")} MHz" + (which.Length > 0 ? $": {which.ToLowerInvariant()}" : ""), $"{F(de.Min(), "0.0")} % at {F((double)average1["pout"]!, "0.0")} dBm" + (fr.Length > 1 ? ", worst in band" : $", {Mhz(fr[0])} MHz") + (with.Length == 0 ? "; no DPD." : all ? $" without DPD; {F(with.Min(r => (double)r["de"]!), "0.0")} % with it." : $" without DPD; DPD was run at {string.Join(" and ", with.Select(r => Mhz((double)r["f"]!)))} MHz only."), [with.Length > 0 ? 2.1 : 1.15, 1],
                Item(0, null, Table(["MHz", .. shownRuns.Select(r => Mhz((double)r["f"]!) + (with.Contains(r) ? ", DPD" : ""))], lines)),
                Text(0, null, $"Circuit envelope of the whole amplifier: one NR {F(channel, "0")} MHz carrier, 30 kHz, 64QAM, crest reduced to {F((double)average1["crest"]!, "0.0")} dB, {F((double)average1["ms"]!, "0.###")} ms{((double)average1["ms"]! < 0.05 ? " (one OFDM symbol, not a whole slot)" : "")}, set to the average power. "
                    + "Supply power and currents are the run's own averages; traps are followed in time where the model has them."),
                Picture(1, "Output spectrum, no DPD", [.. argv, "--xlabel", "Offset, MHz", "--ylabel", "Spectrum, dB", "--y", "-80:5", "--legend", "below"]));
            if (which != "Line-up" && with.Length > 0 && all) results.Add((JsonNode)Figure($"{F(with.Min(r => (double)r["de"]!), "0.0")} %", $"Efficiency with DPD{(fr.Length > 1 ? ", worst" : $", {Mhz(fr[0])} MHz")}", $"goal {F(inp.Floor, "0")} %{Said(average1)}", with.Min(r => (double)r["de"]!) >= inp.Floor));
            else if (which != "Line-up") results.Add((JsonNode)Figure($"{F(de.Min(), "0.0")} %", $"Efficiency, envelope{(fr.Length > 1 ? ", worst" : $", {Mhz(fr[0])} MHz")}", $"goal {F(inp.Floor, "0")} %{Said(average1)}", de.Min() >= inp.Floor));
            double[] off = [.. shownRuns.Zip(quasi, (a, b) => (double)a["de"]! - b).Where(double.IsFinite)];
            if (off.Length > 0 && off.Max(Math.Abs) > 1) open.Add($"{(which.Length > 0 ? which + ": e" : "E")}nvelope and one-tone averages differ by {F(off.MaxBy(Math.Abs), "+0.0;-0.0")} points of efficiency.");
        }

        // ── DPD, from its own button ──
        // among a 3D report's results, where there is little room
        // a run made before the models had these names says it in the words of then
        static string Said1(JsonNode run) => ((string?)run["conditions"] ?? "").Replace("on equations", "on the " + EmStep.EqModel, StringComparison.Ordinal).Replace("on 3D EM,", $"on the {EmStep.EmModel},", StringComparison.Ordinal);
        string Said(JsonNode? run) => OnOf(run) == on ? "" : OnOf(run) == EmStep.EqModel ? "\n" + EmStep.EqModel : "\nquick solve";
        foreach (var dpd in dpds)
        {
            stands = OnOf(dpd);
            var runs = (JsonArray)dpd["runs"]!;
            string wide = F(Emissions.Carrier(dpd).ChannelMHz, "0"), nr = $"NR {wide} MHz", tell = several ? $", {nr}" : "";
            var pictures = new List<JsonObject?>();
            var rows = new List<string[]>();
            var estimates = new List<string>();
            double worst = double.NegativeInfinity;
            int n = 0;
            foreach (var r in runs.OfType<JsonObject>())
            {
                double[] D(string key) => [.. ((JsonArray)r[key]!).Select(v => (double)v!)];
                string at = Mhz((double)r["f"]!), file = Path.Combine(Designer.Staging!, $"pa-report-dpd{wide}-{n}.npy");
                Npy.Write(file, "freq", "Hz", [.. D("offset").Select(o => 1e6 * o)], ("Before", D("before")), ("After", D("after")));
                pictures.Add(Picture(n, $"{at} MHz", ["plot", file, "--freq-unit", "MHz", "--trace", "cube=Before,label=Before DPD,color=red", "--trace", "cube=After,label=After DPD,color=blue", "--xlabel", "Offset, MHz", "--ylabel", "Spectrum, dB", "--y", "-80:5", "--legend", "below"]));
                int here = n;
                var st = ((JsonArray)r["states"]!).OfType<JsonObject>().ToArray();
                double V(int i, string key) => (double?)st[i][key] ?? double.NaN;
                string G(int i) => st[i]["gain"] is { } g ? F((double)g, "0.0") : "—";
                rows.Add([at, F(V(1, "poutDbm"), "0.0"), G(0), G(1), F(V(1, "de"), "0.0"), F(V(0, "acpr1"), "0.0"), F(V(1, "acpr1"), "0.0"), F(V(0, "evm"), "0.0"), F(V(1, "evm"), "0.0")]);
                pictures.Add(Text(here, null, $"ACLR {F(V(0, "acpr1"), "0.0")} → {F(V(1, "acpr1"), "0.0")} dBc, EVM {F(V(0, "evm"), "0.0")} → {F(V(1, "evm"), "0.0")} %\n{F(V(1, "poutDbm"), "0.0")} dBm, drain efficiency {F(V(1, "de"), "0.0")} %, gain {G(1)} dB"));
                worst = Math.Max(worst, V(1, "acpr1"));
                int near = Array.IndexOf(fs, fs.MinBy(x => Math.Abs(x - (double)r["f"]!)));
                if (Math.Abs(fs[near] - (double)r["f"]!) < 1e6 && OnOf(dpd) == on) estimates.Add($"{F(over[near], "0.0")} % at {at} MHz");
                n++;
            }
            string goal = worst <= inp.AclrDbc ? "meets" : "misses", ran = string.Join(" and ", rows.Select(r => r[0]));
            // a frequency of the band without its run is said, never filled in
            string[] without = [.. fs.Where(f => runs.OfType<JsonObject>().All(r => Math.Abs((double)r["f"]! - f) >= 1e6)).Select(Mhz)];
            if (without.Length > 0) open.Add($"DPD{(several ? $" with {nr}" : "")} was not run at {string.Join(" and ", without)} MHz{(fs.Select(f => Missed(dpd["missed"] as JsonArray, f)).OfType<string>().Select(TooLow).FirstOrDefault(w => w is not null) is { } low ? $": {low}" : "")}.");
            var out1 = inp.Emission ? runs.OfType<JsonObject>().Select(r => (At: Mhz((double)r["f"]!), Before: Emissions.Of(r, 0, inp.EmissionOffset), After: Emissions.Of(r, 1, inp.EmissionOffset))).ToArray() : [];
            string past = F(inp.EmissionOffset, "0.#");
            var carrier = Emissions.Carrier(runs.OfType<JsonObject>().First());
            static string PerMhz(double v) => $"{F(v, "0.0")} dBm/MHz";
            if (out1.Length > 0 && out1.Max(e => Math.Max(e.After.At, e.After.Worst)) is var over1 && over1 > inp.EmissionLimit)
                open.Add($"Emission outside the channel{(several ? $", {nr}," : "")} is {F(over1, "0.0")} dBm/MHz with DPD, {F(over1 - inp.EmissionLimit, "0.0")} dB over the {F(inp.EmissionLimit, "0.#")} dBm/MHz limit, before any filter after the amplifier.");
            results.Add((JsonNode)Figure($"{F(worst, "0.0")} dBc", n > 1 ? without.Length > 0 ? $"ACLR with DPD, worst{tell}" : $"ACLR with DPD{(tell.Length > 0 ? tell : ", worst")}" : $"ACLR with DPD, {rows[0][0]} MHz{tell}", $"goal {F(inp.AclrDbc, "0")} dBc{(n > 1 && without.Length > 0 ? $"\nat {ran} MHz" : "")}{Said(dpd)}", worst <= inp.AclrDbc));
            // each run of the learning, both sides; a run made before these were kept has none
            string Cell(JsonNode? v, string f) => v is null ? "-" : F((double)v, f);
            var learnt = runs.OfType<JsonObject>().Where(r => r["iterations"] is JsonArray).Select(r => (At: Mhz((double)r["f"]!), Of: ((JsonArray)r["iterations"]!).OfType<JsonArray>().ToArray())).ToArray();
            string[][] learning = learnt.Length == 0 ? [] : [.. Enumerable.Range(0, learnt.Max(l => l.Of.Length)).Select(i => (string[])[i == 0 ? "No DPD" : $"{i}",
                .. learnt.SelectMany(l => l.Of.ElementAtOrDefault(i) is { } k ? new[] { $"{Cell(k[0], "0.0")} / {Cell(k[1], "0.0")}", Cell(k[2], "0.0"), Cell(k[3], "0.0") } : ["-", "-", "-"])])];
            string papr = string.Join(" ", runs.OfType<JsonObject>().Where(r => r["papr"] is JsonArray).Select(r => $"Peak to average, {Mhz((double)r["f"]!)} MHz: drive {Cell(r["papr"]![0], "0.0")} dB, predistorted drive {Cell(r["papr"]![1], "0.0")} dB, output {Cell(r["papr"]![2], "0.0")} dB before and {Cell(r["papr"]![3], "0.0")} dB after."));
            Slide($"Digital predistortion{tell}", $"Worst ACLR {F(worst, "0.0")} dBc after correction, which {goal} {F(inp.AclrDbc, "0")} dBc.{(without.Length > 0 ? $" Run at {ran} MHz; not run at {string.Join(" and ", without)} MHz." : "")}", [.. Enumerable.Repeat(1.0, n)],
                [.. pictures]);
            Slide($"Digital predistortion{tell}, run by run", null, [1],
                [Item(0, null, Table(["MHz", "Pout dBm", "Gain before dB", "Gain after dB", "Drain eff. %", "ACLR before", "ACLR after", "EVM before %", "EVM after %"], rows)),
                Text(0, null, (n > 1 ? $"{ran} MHz, " + Said1(dpd).Split(" MHz, ", 2)[^1] : Said1(dpd)).Replace("\n", "; ")),
                learning.Length > 0 ? Item(0, "Iterations", Table(["Iteration", .. learnt.SelectMany(l => new[] { $"{l.At} MHz: ACLR lower / upper, dBc", "EVM %", "Pout dBm" })], learning)) : null,
                papr.Length > 0 ? Text(0, null, papr) : null,
                out1.Length > 0 ? Item(0, "Emission outside the channel, dBm/MHz", Table(["MHz", $"{past} MHz offset, before DPD", $"{past} MHz offset, after DPD", "Highest, before DPD", "Highest, after DPD", "Limit"],
                    [.. out1.Select(e => (string[])[e.At, PerMhz(e.Before.At), PerMhz(e.After.At), PerMhz(e.Before.Worst), PerMhz(e.After.Worst), PerMhz(inp.EmissionLimit)])])) : null,
                Text(0, null, $"ACLR: {F(carrier.ChannelMHz, "0")} MHz offset, channel and adjacent channel each over {F(carrier.OccupiedMHz, "0.00")} MHz (NR {F(carrier.ChannelMHz, "0")} MHz, 30 kHz)."
                    + (out1.Length > 0 ? $" Emission: measured in a 1 MHz bandwidth. {past} MHz offset is from the channel edge, {F(carrier.ChannelMHz / 2 + inp.EmissionOffset, "0.#")} MHz from the carrier, the worse side; highest is anywhere beyond the first 1 MHz from the edge.{(fs[^1] < 2.2e9 ? " Limit: FCC, 47 CFR 27.53(h)." : "")} At the amplifier's connector, with no filter after it." : "")),
                    estimates.Count > 0 ? Text(0, null, $"Drain efficiency here is the envelope run's. The result slide's ({string.Join(", ", estimates)}) is an estimate from the one-tone sweep.") : null]);
            if (goal == "misses") open.Add($"ACLR after DPD{(several ? $" with {nr}" : "")} is {F(worst - inp.AclrDbc, "0.0")} dB short of {F(inp.AclrDbc, "0")} dBc.");
        }
        if (dpds.Length == 0 && averages.Length == 0)
        {
            results.Add((JsonNode)new JsonObject { ["value"] = "-", ["label"] = "ACLR with DPD", ["goal"] = "not run" });
            open.Add(otherDesign ? "The design changed since DPD was run: run it again for spectra." 
                : Dbm(average) + inp.Distribution.PaprDb - top.Min() > 0.1 ? "DPD was not run: the peak power is less than the signal's peaks need."
                : "DPD has not been run (Run DPD on the Linearized step), so there are no spectra here.");
        }
        stands = null;
        if (em)
        {
            if (solved!.Unconfirmed is { Length: > 0 } unsure) open.Add($"{EmStep.EmModel}: {unsure}{(solved.Wires.Length > 0 ? ": press Final 3D EM" : "")}.");
            if (dpds.FirstOrDefault(d => OnOf(d) != on) is { } elsewhere) open.Add($"DPD was run on {OnOf(elsewhere)}, the rest of this report on {on}: Run DPD again.");
            if (averages.Length > 0 && OnOf(average1) != on) open.Add($"The average performance is from {OnOf(average1)}: Run average again.");
            string[][] each = [.. solves.Concat(others).Select(x => x.Row())];
            Slide("3D EM solves", null, [1],
                Item(0, null, Table(EmSolves.Columns, each)),
                Text(0, null, "At metal / wires: the smallest elements at metal edges and round the bond wires. Meshes: 2 is S from two meshes, taken to an element size of zero. Solved at: the frequencies solved, the sweep is fitted through them. "
                    + "Time and memory are of the whole run. Largest σ: the largest singular value of S over the sweep, as used here; a block that makes no power has at most 1. " + (each.Any(r => r.Contains("")) ? "An empty cell was not recorded. " : "")
                    + (others.Length > 0 ? $"This report's results are on the final solve; the quick one was for tuning." : solved.Unconfirmed is { Length: > 0 } u ? char.ToUpperInvariant(u[0]) + u[1..] + "." : "")));
        }

        // ── where the numbers come from ──
        var benches = new List<ReportAgain.Bench>();
        void Ran(PlacedBench of, string what) => benches.Add(new(what, of.Cell, "SWF", Edited: of.Changed));
        if (module)
        {
            Ran(finalOn3, "Final stage: power, efficiency, gain, AM-PM" + (em ? ", 3D EM-based" : ""));
            Ran(benchOn, "Line-up with its driver" + (em ? ", 3D EM-based" : ""));
            if (em) Ran(circuitOn, "Heating of wires and lines, Equation-based");
        }
        else
        {
            Ran(benchOn, "Power, efficiency, gain, AM-PM" + (em ? ", 3D EM-based" : ""));
            if (em) Ran(circuitOn, "Heating of wires and lines, Equation-based");
        }
        if (models) benches.Add(new(inp.OnePath ? "Loads, loadlines" : "Loads, loadlines, phase", benchOn.Cell, "SWF", $"Harmonic {Loadlines.Harmonics}; probes at each die; the average and the peak drive", Edited: benchOn.Changed));
        if (models && whole50)
        {
            benches.Add(new((inp.OnePath ? "S21, μ, impedance at the die" : "S21, μ, impedance at each die") + (em || inp.OnePath ? "" : ", path stability"), benchOn.Cell, "S-parameters", $"Ports for source and load; for {(em || inp.OnePath ? "" : "a path or ")}a die, ports where it is cut", Edited: benchOn.Changed));
            if (em && !inp.OnePath) benches.Add(new("Path stability", circuitOn.Cell, "S-parameters", "Ports where a path is cut" + (solved!.Package is null ? "" : "; the package's 3D EM block in it"), Edited: circuitOn.Changed));
        }
        if (pulls.Count > 0)
            foreach (var pulled in state["pull"]!["runs"]!.AsArray().OfType<JsonObject>())
                benches.Add(new("Load-pull" + (inp.OnePath && (string)pulled["plane"]! != "Connector" ? $", {((string)pulled["plane"]!).ToLowerInvariant()}" : $", {(string)pulled["what"]!}"), (string)pulled["cell"]!, "SWF, SWP", "The grid; the search for the best loads"));
        foreach (var d in dpdBench is null ? [] : dpds)
        {
            bool on3 = OnOf(d) != EmStep.EqModel;
            var fc = Emissions.Carrier(d);
            benches.Add(new($"DPD, NR {F(fc.ChannelMHz, "0")} MHz{(on3 ? ", 3D EM-based" : "")}", (string?)d["cell"] ?? CircuitStep.PlacedDpd(inp, dpdBench!.Name, on3 ? solved : null), "DPD1",
                $"RFfreq {string.Join(", ", ((JsonArray)d["runs"]!).Select(x => Mhz((double)x!["f"]!)))} MHz{((bool?)d["signal"] == true ? "; this carrier and correction" : "")}; the drains' DC currents",
                on3 && OnOf(d) != on ? "quick solve" : null, (string?)d["edited"]));
        }
        bool avg3 = OnOf(average1) != EmStep.EqModel && solved is not null;
        foreach (var a in averages)
            benches.Add(new($"Average performance{(module ? ", " + ((string)a["label"]!).ToLowerInvariant() : "")}{(avg3 ? ", 3D EM-based" : "")}",
                CircuitStep.PlacedDpd(inp, AverageStep.Benches(name, module, cells).First(b => b.Label == (string)a["label"]!).Bench.Name, avg3 ? solved : null), "DPD1",
                $"RFfreq as in its table; Iterations=0{(inp.AverageOverSymbol ? "; one symbol" : "")}", avg3 && OnOf(average1) != on ? "quick solve" : null, (string?)a["edited"]));
        string[] byHand = [.. benches.Select(b => b.Edited).OfType<string>().Distinct()];
        if (byHand.Length > 0) open.Add($"{string.Join("; ", byHand)}: the results are of it as it is now; the lists of parts and wires are of the design in the Designer.");
        Slide("Run it again", $"The benches are in {Path.GetFileName(root)}. Run in circuitRF or with its CLI, each gives this report's numbers.", [1],
            Item(0, null, Table(ReportAgain.Columns, [.. benches.Select(ReportAgain.Row)])),
            Item(0, "Beyond the shipped components", Table(["Result", "Holds"], ReportAgain.Beyond(em, solves, state["em3d"]?["held"] is JsonObject))),
            Text(0, null, ReportAgain.Own(inp.Distribution.PaprDb, Dbm(average), models)));

        Slide("Assumptions and open items", null, [1, 1],
            Bullets(0, "Open", open.Count > 0 ? open : ["None."]),
            Bullets(1, "Assumed", [
                em ? "On the Equation-based Model also in this report: the heating of wires and lines" + (solved!.Package is null ? ", and each path or device by itself." : ", and the board's lines where a path is cut out of it.") + (module ? " The routes to the module's pins are on it too." : "")
                    : "Bond wires are the wBond component, calculated from their shape; lines are formulas for microstrip.",
                .. em ? new[] { $"Loadlines are run to harmonic {Loadlines.Harmonics}. Above {F(solves.Max(x => x.Sweep?.High ?? 0) / 1e9, "0.0")} GHz, the solves' highest, S stays as it is there." } : [],
                models ? $"Transistors: {Path.GetFileName(inp.Model)}, scaled by fingers." : "Transistors are level 1: no model was given.",
                $"Dies at {inp.DiesSaid}{(inp.OwnHeat ? ", from their own heat" : ", typed")}; the drain supply and the gate supplies are ideal behind their feeds.",
                .. solder ? new[] { SolderJoint(inp) } : []]));

        string band = string.Join(", ", inp.BandRanges.Select(b => $"{Mhz(b.Low)}–{Mhz(b.High)} MHz"));
        var deck = new JsonObject
        {
            ["title"] = inp.OnePath ? $"{name}: {h.Class!.Bias.Class} design review" : name.Contains("Doherty", StringComparison.OrdinalIgnoreCase) ? $"{name} design review" : $"{name}: Doherty design review", ["subtitle"] = $"{band}, {F(Dbm(peak), "0.0")} dBm peak, {F(Dbm(average), "0.0")} dBm average\n{Housed(inp, module)}\nSimulated on: {(em ? $"{on}{(solved!.Unconfirmed.Length > 0 && solved.Wires.Length > 0 ? $", {solved.Unconfirmed}" : "")}{(retuned ? "; retuned on it" : "")}" : EmStep.EqModel)}. Bench: {benches[0].Cell}{(byHand.Length > 0 ? ", schematic edited after Place" + (byHand.Any(x => x.EndsWith("not saved", StringComparison.Ordinal)) ? ", not saved" : "") : "")}", ["footer"] = band, ["note"] = $"Dimensions in {units switch { "mil" => "mils (0.001 inch)", "um" => "µm", _ => "mm" }} unless marked", ["slides"] = slides,
        };
        return new(deck, [top.Min(), over.Min(), cw.Min(), gain.Min()], name, on, benches[0].Cell);
    }

    // ── runs ────────────────────────────────────────────────────────────────────

    internal static int HarmonicsOf(string cnl) => int.Parse(Regex.Match(cnl, @"\bMaxHarm=(\d+)").Groups[1].Value, CultureInfo.InvariantCulture);

    /// <summary>A placed bench run as it is placed, its band's edges and centre alone, with what heats the devices measured beside it.</summary>
    internal static (Sweep[] Sweeps, Npy Npy)? Drives(Inputs inp, JsonNode? id, string cnl, string? product, double[] fs, JsonArray messages)
    {
        string text = string.Join('\n', cnl.Split('\n').Select(l =>
            l.StartsWith("analysis SWF", StringComparison.Ordinal) ? $"analysis SWF type=parametric_sweep Var=RFfreq Start={F(fs[0], "R")} Stop={F(fs[^1], "R")} Step={F((fs[^1] - fs[0]) / (fs.Length - 1), "R")} Inner=SWD" : l));
        // the traces' heating stands on the board, not on the dies; and what each device turns into heat is measured
        if (product is not null) text = BasebandBench.Heated(PackagedPlacement.OnBoardAt(text, inp.BoardTempC), product, HarmonicsOf(cnl));
        // a drive that finds no solution costs the whole sweep: the next steps begin from other points
        Npy? npy = null;
        var said = new JsonArray();
        foreach (string step in new[] { "0.05", "0.04", "0.032" })
        {
            said.Clear();
            if ((npy = TuneStep.Run(inp, id, step == "0.05" ? text : Regex.Replace(text, @"(?m)^(analysis SWD .*)Start=\S+ (Stop=\S+) Step=\S+", $"$1Start={step} $2 Step={step}"), "pa-report-drive", said, "Report")) is not null) break;
        }
        foreach (var m in said) messages.Add(m?.DeepClone());
        if (npy is null) return null;
        var (p, shape) = npy.Reals("Pout_W");
        var (dc, _) = npy.Reals("Pdc_W");
        var (g, _) = npy.Reals("Gain_dB");
        var (ph, _) = npy.Reals("AMPM_deg");
        int n = shape[^1];
        return ([.. fs.Select((f, i) => new Sweep(f, p[(i * n)..((i + 1) * n)], dc[(i * n)..((i + 1) * n)], g[(i * n)..((i + 1) * n)], ph[(i * n)..((i + 1) * n)]))], npy);
    }

    /// <summary>How the 3D EM result was made, and what the design has been through on it.</summary>
    /// <param name="beside">What differs from the other version has a slide of its own.</param>
    private static void SolvedSlide(Inputs inp, Heavy h, JsonNode? id, JsonNode? state, EmStep.Solves on, EmSolves[] solves, int harmonics, Action<string, string, double[], JsonObject?[]> slide, bool beside)
    {
        string kind = on.Files[0].Block.Part;      // whole, module, or package first of three
        bool retuned = EmStep.Retuned(state), leadless = Networks.Leadless;
        var log = state?["emlog"] as JsonObject;
        JsonObject[] rounds = [.. (log?["rounds"] as JsonArray ?? []).OfType<JsonObject>()], simulated = [.. rounds.Where(r => (string?)r["what"] == "solve")], solvedAt = [.. simulated.DistinctBy(r => (string?)r["key"])];
        int tuned = rounds.Length - simulated.Length;
        string wires = WiresSaid(on.Wires);
        // what the wires as drawn moved, on this design itself
        if (on.Quick is not null && state?["em3d"] is JsonObject em && em["quick"] is JsonObject quick)
        {
            var asQuick = (JsonObject)em.DeepClone();
            foreach (var (k, v) in quick) asQuick[k] = new JsonArray(null, v?.DeepClone());
            string Worst(double[] v) => $"{F(v[0], "0.0")} dBm, {F(v[1], "0.0")} %, {F(v[2], "0.0")} dB";
            if (EmStep.Worst(asQuick, 1) is { } was && EmStep.Worst(em, 1) is { } is1)
                wires += $" One tone, worst in band: {Worst(is1)} gain; on the quick solve with {EmSolves.WiresUsed(on.Quick.Value.Files[0].File)}, {Worst(was)}.";
        }
        string past = !retuned ? "Not retuned on the 3D EM-based Model."
            : $"Retuned on the 3D EM-based Model with Rematch{(tuned > 0 ? $", {tuned} time{(tuned == 1 ? "" : "s")}" : "")}.";
        past += log is null ? " How often it was solved is not recorded." : $" Solved {solvedAt.Length} time{(solvedAt.Length == 1 ? "" : "s")}{((bool?)log["began"] == true ? "" : " since this is recorded")}.";

        // every solve, as Run 3D EM simulated it
        static string P(JsonNode? r, string which, int i) => (r?[which] as JsonArray)?[i] is { } v ? F((double)v, "0.0") : "";
        // a rematch that moved no metal is simulated on the solve that is there
        string Solve(JsonObject r)
        {
            int k = Array.FindIndex(solvedAt, s => (string?)s["key"] == (string?)r["key"]);
            return solvedAt[k] == r ? $"{k + 1}, {(string?)r["on"]}" : $"Retuned, solve {k + 1}";
        }
        string Bonds(JsonObject r) => simulated.Where(s => (string?)s["key"] == (string?)r["key"]).Select(s => (string?)s["wires"]).FirstOrDefault(w => w is { Length: > 0 }) ?? "";
        // the last one as the rest of the report reads it, where nothing was simulated since
        var last = simulated.LastOrDefault() is { } r1 && EmStep.Worst(state?["em3d"], 1) is { } w1 && Math.Abs(w1[0] - ((double?)(r1["em"] as JsonArray)?[0] ?? double.NaN)) < 0.02 ? w1 : null;
        var history = simulated.TakeLast(6).Select(r => (string[])[Solve(r), Bonds(r), .. new[] { 0, 1, 2 }.Select(k => last is not null && r == simulated[^1] ? F(last[k], "0.0") : P(r, "em", k))]).ToList();
        // and the values that are no longer what they were before the first
        var changed = new List<string[]>();
        if (!beside && log?["before"] is JsonObject before && EmStep.Values(inp, h, id, state) is { } values)
            foreach (var (k, v) in values)
                if ((string?)before[k] != (string?)v) changed.Add([k, (string?)before[k] ?? "-", (string?)v ?? ""]);
        const int Most = 12;
        slide("How it was solved", $"{(on.Files.Count == 1 ? "One solve" : $"{on.Files.Count} solves")} by {solves[0].Solver}; {(retuned ? "retuned on it" : "not retuned on it")}.", [1, 1],
        [
            Text(0, "Divided", Divided(kind, leadless) + (ShieldStep.Said(state) is { } cover ? $" {cover}{(on.Files.Count > 1 ? ". Package and boards solved apart under the shield: what couples between them under it is left out" : "")}." : "")), Text(0, "Bond wires", wires), Text(0, "Mesh", MeshSaid(kind, leadless, solves)),
            Text(0, "Simulated on it", $"Dies and chip parts are circuit models at the solves' ports. Harmonic balance to harmonic {harmonics}, as far as the solves' sweep goes."),
            Text(1, "Refined on the 3D EM-based Model", past),
            history.Count == 0 ? null : Item(1, "Each solve: peak power, efficiency and gain, one tone, worst in band", Table(["Solve", "Wires", "dBm", "%", "dB"], history)),
            changed.Count == 0 ? null : Item(1, "Changed since the Equation-based Model", Table(["", "Before", "Now"], [.. changed.Take(Most), .. changed.Count > Most ? new[] { new[] { $"and {changed.Count - Most} more", "", "" } } : []])),
        ]);
    }

    /// <summary>What was solved for the bond wires, and what was measured of it on one device of a flanged package, 56 wires, against the wires as drawn on the same mesh.</summary>
    internal static string WiresSaid(string wires) => wires switch
    {
        "As drawn" => "As drawn: each bond wire has its own shape and section. A six-sided section reads 7 to 9 % more resistance than a round wire, the inductance within 1 %.",
        "Ribbon per wire" => "Ribbon per wire: each bond wire is a ribbon along its loop. On one device this was within 2 % of the wires as drawn in inductance and in coupling, gate to drain too, and within 10 % in resistance.",
        "Ribbon per array" => "Ribbon per array: each row of bond wires is one ribbon along its loop, a quick solve for tuning. On one device this was within 5 % of the wires as drawn in inductance and in coupling, gate to drain too, but a row's resistance read up to 38 % high, and the efficiency reads low with it. From 4 GHz up the coupling from gate to drain can read a fifth low, and a path then looks steadier than it is: stability is not confirmed.",
        _ when wires.Split(", ") is [var ribbon, var rest] => $"{WiresSaid(ribbon)} {rest[..rest.IndexOf(' ')]} of the wires stayed as drawn: their loops are no ribbon's.",
        _ => "How the bond wires were solved is not recorded.",
    };

    /// <summary>What was solved together, and where it is cut.</summary>
    internal static string Divided(string part, bool leadless) => part switch
    {
        "module" => "One solve: the laminate from the first ground up, with its lines, vias, pads and bond wires. The routes to the pins under that ground are on the Equation-based Model.",
        "whole" => "One solve: board, package and bond wires together, nothing cut.",
        _ => $"Split in three: the package with its {(leadless ? "lands" : "leads")} and bond wires, the input board, the output board. Cut {(leadless ? "under the lands, where each board line ends" : "at the edge of the board's opening, where each lead meets its line")}. Coupling across a cut is left out"
            + (leadless ? "." : ": on one flanged design, against one solve, 0.2 dB of peak power, 1.9 points of efficiency and up to 1.08 VSWR of load at f0."),
    };

    /// <summary>One mesh or two, and the error that was seen to leave: measured on one design of the kind, and said to be that.</summary>
    internal static string MeshSaid(string part, bool leadless, IReadOnlyList<EmSolves> solves)
    {
        if (solves.Any(s => s.Tets.Length == 0)) return "Not recorded.";
        bool two = solves.All(s => s.Coarser is not null);
        string seen = (part, leadless, two) switch
        {
            ("module", _, true) => "On one module this agreed with finer meshes to 0.02 dB of peak power, 0.3 points of efficiency and 0.4 dB of gain",
            ("module", _, false) => "On one module this left 0.2 dB of peak power and 2 points of efficiency",
            (_, true, true) => "On one leadless design a second mesh moved the peak power by up to 0.2 dB and the efficiency by up to 0.7 points, and two solves of one design differed by up to 1.4 points",
            (_, true, false) => "On one leadless design a second mesh moved the peak power by up to 0.2 dB and the efficiency by up to 0.7 points",
            (_, false, true) => "On one flanged package this agreed with a mesh half the size to 0.05 dB of peak power and 1.2 points of efficiency",
            (_, false, false) => "On one flanged design this left loads up to 1.10 VSWR off, and the boards' part of it about 5 points of efficiency",
        };
        return (two ? "Refined: each solved on two meshes, S taken to an element size of zero. " : solves.Any(s => s.Coarser is not null) ? "Refined in part: two meshes for some, one for others. " : "Not refined: one mesh. ") + seen + ". That is no bound for this design.";
    }

    /// <summary>The line-up between the module's pads: its efficiency with the driver counted, its gain, and what the driver takes.</summary>
    private static void LineupSlide(Inputs inp, Sweep[] all, Npy npy, double average, double peak, double[] fs, Action<string, string, double[], JsonObject[]> slide)
    {
        double[] driver = npy.Reals("Pdrv_W").Values;
        int n = driver.Length / fs.Length;
        double[][] own = [.. fs.Select((_, i) => driver[(i * n)..((i + 1) * n)])];
        double Pin(Sweep w, double at) => at / Math.Pow(10, At(w.Pout, w.Gain, at) / 10);
        double[] one = [.. all.Select(w => 100 * average / At(w.Pout, w.Pdc, average))], signal = [.. all.Select(w => 100 * TuneStep.Averaged(w.Pout, w.Pdc, average, inp.Distribution))];
        double Top(Sweep w) => Math.Min(peak, 0.995 * w.Pout.Max());
        var rows = Rows(fs, ["Total drain efficiency, one tone", "Total drain efficiency, signal", "Power added efficiency, one tone", "Gain at average power", "Gain at peak power", "Peak power", "Driver DC at average", "Driver DC at peak"],
        [
            [.. one.Select(v => F(v, "0.0") + " %")], [.. signal.Select(v => F(v, "0.0") + " %")], [.. all.Select(w => F(100 * (average - Pin(w, average)) / At(w.Pout, w.Pdc, average), "0.0") + " %")],
            [.. all.Select(w => F(At(w.Pout, w.Gain, average), "0.0") + " dB")], [.. all.Select(w => F(At(w.Pout, w.Gain, Top(w)), "0.0") + " dB")], [.. all.Select(w => F(Dbm(w.Pout.Max()), "0.0") + " dBm")],
            [.. all.Select((w, i) => F(At(w.Pout, own[i], average), "0.0") + " W")], [.. all.Select((w, i) => F(At(w.Pout, own[i], Top(w)), "0.0") + " W")],
        ]);
        slide("Line-up: driver and final stage", $"{F(signal.Min(), "0.0")} % total with the signal at {F(Dbm(average), "0.0")} dBm, worst in band, the driver counted.", [1, 1],
        [
            Item(0, "Over the band", rows), Picture(1, "Total drain efficiency", Over(inp, all, "leff", w => [.. w.Pout.Zip(w.Pdc, (p, d) => 100 * p / d)], "Total drain efficiency, %")),
            Picture(0, "AM-AM", Over(inp, all, "lgain", w => w.Gain, "Gain, dB")), Picture(1, "AM-PM", Over(inp, all, "lpm", w => w.Phase, "Phase, °")),
        ]);
    }

    /// <summary>The class and the load chosen, on the level-1 contours they were chosen on.</summary>
    private static void ClassSlide(Inputs inp, Heavy h, Action<string, string, double[], JsonObject[]> slide)
    {
        var r = new JsonObject();
        ClassStep.Readouts(inp, h, r);
        var c = h.Class!;
        var argv = new List<string>();
        foreach (var (name, label, color, at) in ClassStep.Loads(h))
        {
            string file = Path.Combine(Designer.Staging!, $"pa-report-class{name}.npy");
            Npy.WriteComplex(file, "i", "", [.. Enumerable.Range(0, at.Length).Select(i => (double)i)], "g", at);
            if (argv.Count == 0) argv.AddRange(["plot", file, "--type", "smith"]);
            argv.AddRange(["--trace", $"file={file},cube=g,label=\"{label}\",color={color}"]);
        }
        string[][] rows = [.. ((JsonArray)r["classTable"]!["rows"]!).Select(x => ((JsonArray)x!).Select(v => (string)v!).ToArray())];
        slide("Load and class", $"{char.ToUpperInvariant(c.Bias.Class[0])}{c.Bias.Class[1..]}, {F(c.Load.Magnitude, "0.00")} × Ropt: between most power and most efficiency. Level-1 device; the results are of the simulated design.", [1, 1],
        [
            Item(0, null, Table(["", ""], rows)),
            Picture(1, $"Loads ÷ Ropt at {F(inp.PeakCompDb, "0.#")} dB compression", [.. argv, "--xlabel", " ", "--ylabel", " ", "--legend", "below"]),
        ]);
    }

    /// <summary>What the module is made of: its dies and every part's value.</summary>
    private static void ModuleSlide(Inputs inp, ModuleSpec spec, JsonObject? compared, Action<string, string, double[], JsonObject[]> slide)
    {
        var all = ModuleStep.Parts(inp, spec);
        int half = (all.Length + 1) / 2;
        slide("What it is", $"{(inp.OnePath ? "Driver, final device" : "Driver, splitter, both final devices, combiner")} and output match in one {F(PaModule.Width * 1e3, "0")} × {F(PaModule.Height * 1e3, "0")} mm laminate of {spec.Board.Metals.Count} metals.", [1, 1],
        [
            Item(0, "Transistors", Table(["", "Gate width", "Bias"], [.. new[] { ("Driver", spec.Driver) }.Concat(inp.Paths.Select((q, k) => (q.Path.Label, spec.Place.Models![k]))).Select(d => (string[])[d.Item1, $"{F(d.Item2.Fingers * 0.25, "0.##")} mm", $"{F(spec.Vdd, "0")} V, VGS {F(d.Item2.Vgs, "0.00")} V"])])),
            Item(0, "Parts and lines", Table(["Part", "", "Value"], [.. all[..half]])), Item(1, "Parts and lines", Table(["Part", "", "Value"], [.. all[half..]])),
            .. compared is null ? [] : new[] { Beside(compared) },
        ]);
        // the second column is the shorter one by the transistors
        static JsonObject Beside(JsonObject item) { item["column"] = 1; return item; }
    }

    /// <summary>Each placed layout compared with its schematic, as circuitRF's own LVS has it: the errors and warnings by kind, and what is wrong among the open
    /// items. Null where no layout could be compared.</summary>
    private static JsonObject? Layouts(JsonNode? id, string root, (string Name, string Cell)[] cells, List<string> open)
    {
        var rows = new List<string[]>();
        foreach (var (what, cell) in cells)
        {
            var said = Designer.Host!(id, new JsonObject { ["call"] = "lvs", ["path"] = Path.Combine(root, cell) });
            if (said["error"] is not null) continue;
            rows.Add([what, Found(said, "error"), Found(said, "warning")]);
            if ((int)said["errors"]! > 0) open.Add($"The {what.ToLowerInvariant()}'s layout does not match its schematic everywhere: {Found(said, "error")}.");
        }
        return rows.Count == 0 ? null : Item(0, "Layout against schematic (LVS)", Table(["", "Errors", "Warnings"], [.. rows]));
    }
    /// <summary>"0", or how many of each kind: "11 net open".</summary>
    internal static string Found(JsonObject lvs, string severity) => (int)lvs[severity + "s"]! == 0 ? "0"
        : string.Join(", ", ((JsonObject)lvs[severity + "Kinds"]!).Select(k => $"{(int)k.Value!} {k.Key.Replace("lvs.", "").Replace('.', ' ').Replace('-', ' ')}"));

    /// <summary>One quantity against output power, a curve to a frequency, up to the most power there is.</summary>
    private static string[] Over(Inputs inp, Sweep[] sweeps, string what, Func<Sweep, double[]> of, string label)
    {
        string[] colors = ["blue", "red", "green"];
        var argv = new List<string>();
        for (int i = 0; i < sweeps.Length; i++)
        {
            string file = Path.Combine(Designer.Staging!, $"pa-report-{what}{i}.npy");
            int top = Array.IndexOf(sweeps[i].Pout, sweeps[i].Pout.Max()) + 1;
            Npy.Write(file, "Pout", "dBm", [.. sweeps[i].Pout[..top].Select(Dbm)], (what, of(sweeps[i])[..top]));
            if (i == 0) argv.AddRange(["plot", file]);
            argv.AddRange(["--trace", $"file={file},cube={what},label={Mhz(sweeps[i].F)} MHz,color={colors[i % 3]}"]);
        }
        double from = Math.Round(Dbm(inp.AveragePower) - 9), to = Math.Ceiling(Dbm(sweeps.Max(s => s.Pout.Max())));
        var (low, high) = Padded(sweeps.Select(s => (s.Pout[..(Array.IndexOf(s.Pout, s.Pout.Max()) + 1)], of(s))), 1e-3 * Math.Pow(10, from / 10));
        return [.. argv, "--xlabel", "Pout, dBm", "--ylabel", label, "--x", $"{F(from, "0")}:{F(to, "0")}", "--y", $"{F(low, "0.###")}:{F(high, "0.###")}", "--legend", "below"];
    }

    /// <summary>Round axis limits that leave at least an eighth of the curves' own height clear above and below them, from <paramref name="from"/> watts up;
    /// where a curve enters at that power counts, though no point of the sweep stands there.</summary>
    internal static (double Low, double High) Padded(IEnumerable<(double[] Pout, double[] V)> curves, double from)
    {
        double[] v = [.. curves.SelectMany(q => q.Pout.Zip(q.V).Where(z => z.First >= from).Select(z => z.Second).Concat(q.Pout[0] < from && q.Pout[^1] > from ? [At(q.Pout, q.V, from)] : [])).Where(double.IsFinite)];
        if (v.Length == 0) return (0, 1);
        double span = Math.Max(v.Max() - v.Min(), 1), raw = span / 8, ten = Math.Pow(10, Math.Floor(Math.Log10(raw))), step = ten * (raw / ten <= 1 ? 1 : raw / ten <= 2 ? 2 : raw / ten <= 5 ? 5 : 10);
        return (step * Math.Floor((v.Min() - span / 8) / step), step * Math.Ceiling((v.Max() + span / 8) / step));
    }

    /// <summary>The main device's loadline with the peaking device off and near full power, and the peaking device's near full power, each on its IV curves and
    /// over the loads its channel drives at f0, 2f0 and 3f0 across the band.</summary>
    private static void LoadlineSlide(Inputs inp, JsonNode? id, string cnl, double[] fs, Action<string, string, double[], JsonObject[]> slide, List<string> open, JsonArray messages)
    {
        var (all, why) = ReviewStep.States(inp, id, cnl, fs, 0.15, 0.33, messages, partial: true);
        if (all is null) { if (why is not null) open.Add(why); return; }
        double volts = all[0].GridV[^1], amps = Math.Ceiling(10 * all.Max(q => Loadlines.Ceiling(q.V, q.A, q.GridV, q.Curves)) + 0.5) / 10;
        int finals = Loadlines.Reads(inp.OnePath, false).Length;       // the driver's after them
        double[] refs = [.. new[] { all.Take(finals), all.Skip(finals) }.Where(q => q.Any()).Select(q => ReviewStep.Reference([.. q.Select(v => v.Loads)]))];
        string Zs(Complex v) => $"{F(v.Real, "0.0")}{(v.Imaginary < 0 ? "−" : "+")}j{F(Math.Abs(v.Imaginary), "0.0")}";
        (string Name, string Glyph, string Color)[] harmonics = [("f0", "circle", "blue"), ("2f0", "triangle", "red"), ("3f0", "square", "green")];
        JsonObject[] Items(int k, string head, string color, int column = -1)
        {
            var q = all[k];
            double z0 = refs[k < finals ? 0 : 1];
            if (column < 0) column = k;
            string line = Path.Combine(Designer.Staging!, $"pa-report-ll{k}.npy"), iv = Path.Combine(Designer.Staging!, $"pa-report-iv{k}.npy");
            Npy.Write(line, "Vds", "V", [.. q.V, q.V[0]], ("ll", [.. q.A, q.A[0]]));
            // every curve in one trace, there and back: they meet at 0 V, where none conducts, and past the plot's right edge
            double[] beyond = [.. q.GridV, 2 * volts];
            Npy.Write(iv, "Vds", "V", [.. q.Curves.SelectMany((_, n) => n % 2 == 0 ? beyond : beyond.Reverse())], ("iv", [.. q.Curves.SelectMany((c, n) => (double[])[.. c, c[^1]] is var a && n % 2 == 0 ? a : a.Reverse())]));
            var smith = new List<string>();
            for (int n = 0; n < 3; n++)
            {
                string file = Path.Combine(Designer.Staging!, $"pa-report-z{k}{n}.npy");
                Npy.WriteComplex(file, "freq", "Hz", fs, "g", [.. q.Loads[n].Select(z => (z - z0) / (z + z0))]);
                if (n == 0) smith.AddRange(["plot", file, "--type", "smith"]);
                smith.AddRange(["--trace", $"file={file},cube=g,label={harmonics[n].Name},color=black,width=1,glyph={harmonics[n].Glyph},glyphsize=4,glyphcolor={harmonics[n].Color}"]);
            }
            return
            [
                Picture(column, head, ["plot", iv, "--trace", $"file={iv},cube=iv,label=\"IV, Vgs {F(q.Lowest, "0.0")} to {F(q.Top, "0.0")} V\",color=gray,width=0.8",
                    "--trace", $"file={line},cube=ll,label=\"Loadline, {F(q.Dbm, "0.0")} dBm out\",color={color},width=2", "--xlabel", "Vds, V", "--ylabel", "Id, A/mm", "--x", $"0:{F(volts, "0")}", "--y", $"{F(-0.1, "0.0")}:{F(amps, "0.0")}", "--legend", "below"]),
                Picture(column, null, [.. smith, "--xlabel", " ", "--ylabel", " ", "--legend", "below"], 1.1),
                Item(column, null, Table([$"Load, Ω", .. fs.Select(f => $"{Mhz(f)} MHz")], [.. harmonics.Select((h, n) => (string[])[h.Name, .. q.Loads[n].Select(Zs)])])),
            ];
        }
        slide("Loadlines and loads at the intrinsic drain", $"Reference plane: the intrinsic drain to source, without Cds. One tone at {Mhz(fs[fs.Length / 2])} MHz, dies at {Loadlines.DiesSaid(cnl)}. Smith charts: {F(refs[0], "0")} Ω.", inp.OnePath ? [1, 1] : [1, 1, 1],
            inp.OnePath ? [.. Items(0, "At the average power", "blue"), .. Items(1, "Near full power", "red")]
                : [.. Items(0, "Main, peaking off (Zmod)", "blue"), .. Items(1, "Main, near full power (Zopt)", "blue"), .. Items(2, "Peaking, near full power (Zopt)", "red")]);
        // the driver's own scale: it is a small device, but A/mm and volts are the same axes
        if (all.Length > finals + 1)
            slide(inp.OnePath ? "Driver: loadlines" : "Driver: loadlines while the final stage's load is modulated", $"The driver's load is the final stage's input{(inp.OnePath ? "" : ", which changes as the peaking device turns on")}. Driver {F(all[finals].Mm, "0.##")} mm, one tone at {Mhz(fs[fs.Length / 2])} MHz. Smith charts: {F(refs[1], "0")} Ω.", [1, 1],
                [.. Items(finals, $"Final backed off, {F(all[finals].Dbm, "0.0")} dBm out", "orange", 0), .. Items(finals + 1, $"Final at full power, {F(all[finals + 1].Dbm, "0.0")} dBm out", "red", 1)]);
        if (!inp.OnePath && all[1].Phasors.Node is not null) PhaseSlide(inp, id, cnl, fs[fs.Length / 2], all, slide, open, messages);
    }

    /// <summary>What each gate pad looks back into at the fundamental and the second harmonic, on a Smith chart.</summary>
    private static void GateSlide(Inputs inp, JsonNode? id, string cnl, string product, double[] fs, Action<string, string, double[], JsonObject[]> slide, JsonArray messages)
    {
        if (ReviewStep.GateSources(inp, id, cnl, product, fs[0], fs[^1], messages) is not { } gates) return;
        double z0 = ReviewStep.GateReference(gates.SelectMany(g => fs.Select(g.At))), f0 = fs[fs.Length / 2];
        static string Zs(Complex v) => $"{F(v.Real, "0.0#")}{(v.Imaginary < 0 ? "−" : "+")}j{F(Math.Abs(v.Imaginary), "0.0#")}";
        JsonObject[] Items(int k)
        {
            var g = gates[k];
            var argv = new List<string>();
            void Trace(string name, double[] f, IEnumerable<Complex> z, string look)
            {
                string file = Path.Combine(Designer.Staging!, $"pa-report-gate{k}{name}.npy");
                Npy.WriteComplex(file, "freq", "Hz", f, "g", [.. z.Select(v => (v - z0) / (v + z0))]);
                if (argv.Count == 0) argv.AddRange(["plot", file, "--type", "smith"]);
                argv.AddRange(["--trace", $"file={file},cube=g,{look}"]);
            }
            var (fa, za) = g.Between(fs[0], 2 * fs[^1]);
            Trace("s", fa, za, "label=f0 to 2f0,color=gray,width=0.8");
            foreach (var (n, glyph, color) in new[] { (1, "circle", "blue"), (2, "triangle", "red") })
            {
                double[] at = [.. fs.Select(f => n * f)];
                Trace("h" + n, at, at.Select(g.At), $"label={(n == 1 ? "f0" : "2f0")},color=black,width=1,glyph={glyph},glyphsize=4,glyphcolor={color}");
            }
            return
            [
                Picture(k, $"{g.Name} gate" + (inp.Second(g.Name.ToLowerInvariant()) is null ? ", no 2nd harmonic capacitor" : ", with its 2nd harmonic capacitor"), [.. argv, "--xlabel", " ", "--ylabel", " ", "--legend", "below"]),
                Item(k, null, Table(["Source, Ω", .. fs.Select(f => $"{Mhz(f)} MHz")], [["f0", .. fs.Select(f => Zs(g.At(f)))], ["2f0", .. fs.Select(f => Zs(g.At(2 * f)))]])),
            ];
        }
        // without its capacitor a gate has only ripples there, coupled across from the other path
        string[] low = [.. gates.Where(g => inp.Second(g.Name.ToLowerInvariant()) is not null).Select(g => (g.Name, Dip: g.Lowest(f0))).Where(q => q.Dip is not null)
            .Select(q => $"{q.Name} lowest at {F(q.Dip!.Value / (2 * f0), "0.00")} × 2f0. ")];
        slide(inp.OnePath ? "Source impedance at the gate, to the second harmonic" : "Source impedance at the gates, to the second harmonic", $"From {(inp.OnePath ? "the" : "each")} gate pad back into the wires, package and board, {(inp.OnePath ? "transistor" : "transistors")} out. {string.Concat(low)}Smith {(inp.OnePath ? "chart" : "charts")}: {F(z0, "0")} Ω.", [1, 1], [.. gates.SelectMany((_, k) => Items(k))]);
    }

    /// <summary>The output side's phase from each channel to the combining node, by S-parameters and by harmonic balance, and what kind of combiner that is.</summary>
    private static void PhaseSlide(Inputs inp, JsonNode? id, string cnl, double f0, Loadlines.State[] all, Action<string, string, double[], JsonObject[]> slide, List<string> open, JsonArray messages)
    {
        var (paths, why) = ReviewStep.Phases(inp, id, cnl, f0, all, 0.33, 0.35, messages);
        if (paths is null) { if (why is not null) open.Add(why); return; }
        var (m, p) = (paths[0], paths[1]);
        var kind = Phasing.Classify(m.At, p.At);
        static string Long(double over) => Math.Abs(over) < 0.5 ? "exact" : $"{F(Math.Abs(over), "0")}° {(over > 0 ? "long" : "short")}";
        foreach (var (path, turns, over) in new[] { ("main", kind.Main, kind.MainOver), ("peaking", kind.Peaking, kind.PeakingOver) })
            if (Math.Abs(over) > 25) open.Add($"The {path} output path, intrinsic drain to combining node, is {Long(over)} of the {turns}° its combiner needs.");
        string file = Path.Combine(Designer.Staging!, "pa-report-phase.npy");
        Npy.Write(file, "freq", "Hz", m.F, ("main", m.S), ("peak", p.S));
        static double Turn(double a) => a - 360 * Math.Round(a / 360);
        static string Deg(double a) => $"{F(a, "0")}°".Replace('-', '−');
        // delays read the same way everywhere: the S-parameters' turn, or the one nearest it
        static string Near(double a, double at) => Deg(a - 360 * Math.Round((a - at) / 360));
        static string Z(Complex z) => $"{F(z.Real, "0.0")}{(z.Imaginary < 0 ? "−" : "+")}j{F(Math.Abs(z.Imaginary), "0.0")} Ω";
        double drains = Phasing.Degrees(all[1].Phasors.I / all[2].Phasors.I), apart = Phasing.Degrees(all[1].Phasors.Into / all[2].Phasors.Into);
        double alone = Phasing.Degrees(all[0].Phasors.Node!.Value / all[0].Phasors.V);
        slide("Phase from the intrinsic drains to the combining node", $"{kind.Name} type. At {Mhz(f0)} MHz: main {Deg(m.At)}, {Long(kind.MainOver)}; peaking {Deg(p.At)}, {Long(kind.PeakingOver)}.", [1, 1],
        [
            Picture(0, "S21 phase, intrinsic drain to combining node", ["plot", file, "--freq-unit", "GHz", "--trace", "cube=main,label=Main,color=blue,width=2", "--trace", "cube=peak,label=Peaking,color=red,width=2",
                "--xlabel", "Frequency, GHz", "--ylabel", "Phase, deg", "--axis", $"y:range={F(90 * Math.Floor(Math.Min(m.S.Min(), p.S.Min()) / 90), "0")}:{F(90 * Math.Ceiling(Math.Max(m.S.Max(), p.S.Max()) / 90), "0")},step=45", "--legend", "below"]),
            Item(1, $"At {Mhz(f0)} MHz", Table(["", "Main", "Peaking", "Main − peaking"],
            [
                ["Combiner type", Deg(-kind.Main), Deg(-kind.Peaking), Deg(Turn(kind.Peaking - kind.Main))],
                ["S21 phase", Deg(m.At), Deg(p.At), Deg(Turn(m.At - p.At))],
                ["Voltage phase, near full power", Near(m.Volts, m.At), Near(p.Volts, p.At), Deg(Turn(m.Volts - p.Volts))],
                ["Current phase, near full power", Near(m.Amps, m.At), Near(p.Amps, p.At), Deg(Turn(m.Amps - p.Amps))],
                ["Voltage phase, peaking off", Near(alone, m.At), "-", "-"],
                ["Intrinsic drain currents, near full power", "", "", Deg(drains)],
                ["Currents into the node, near full power", "", "", Deg(apart)],
            ])),
            Text(1, "What it does to the main", $"Its intrinsic load goes from {Z(all[0].Loads[0][all[0].Loads[0].Length / 2])} with the peaking off to {Z(all[1].Loads[0][all[1].Loads[0].Length / 2])} near full power."),
            Text(1, "Reference planes", $"Intrinsic drain, with Cds, pads, wires, package and board after it, to the output of the combining tee. S21 is between {F(m.R.Channel, "0.0")} and {F(m.R.Node, "0.0")} Ω for the main, {F(p.R.Channel, "0.0")} and {F(p.R.Node, "0.0")} Ω for the peaking: the resistive loads there near full power, "
                + "the other path cut at the tee. Voltage and current phases are from harmonic balance, with both paths connected."),
        ]);
    }

    /// <summary>The stretches where a two-port is not unconditionally stable, in words; empty when there are none.</summary>
    internal static string Below(double[] f, (double Load, double Source)[] mu)
    {
        var runs = new List<(double A, double B)>();
        for (int i = 0; i < f.Length; i++)
        {
            if (Math.Min(mu[i].Load, mu[i].Source) >= 1) continue;
            if (runs.Count > 0 && i > 0 && runs[^1].B == f[i - 1]) runs[^1] = (runs[^1].A, f[i]); else runs.Add((f[i], f[i]));
        }
        return runs.Count == 0 ? "" : $"over {string.Join(", ", runs.Select(r => F(r.A / 1e9, "0.00") is var a && F(r.B / 1e9, "0.00") is var b && a == b ? a : $"{a}–{b}"))} GHz";
    }

    /// <summary>μ and μ′ of each path between the board's own 50 Ω lines: the main with the peaking path cut from the node and with it there and off, and the
    /// peaking path with the main cut. The device looked at is at the main's class AB gate voltage.</summary>
    /// <returns>The input loss that would make every path unconditionally stable, dB, 0 when they are; null when it was not worked out.</returns>
    private static double? PathSlide(Inputs inp, JsonNode? id, string cnl, string lines, double f0, double lo, double hi, Func<int, string> idq, string[]? board, Action<string, string, double[], JsonObject[]> slide, List<string> open, JsonArray messages)
    {
        if (ReviewStep.Paths(inp, id, cnl, f0, lo, hi, 0.35, 0.38, messages) is not { } runs) return null;
        var parts = new List<JsonObject>();
        var weak = new List<string>();
        double needs = 0;
        foreach (var (i, (name, path, other, f, mu, least, at, gain, stands, loss)) in runs.Index())
        {
            string file = Path.Combine(Designer.Staging!, $"pa-report-pathmu{i}.npy");
            Npy.Write(file, "freq", "Hz", f, ("mu", [.. mu.Select(v => v.Load)]), ("mup", [.. mu.Select(v => v.Source)]));
            string below = Below(f, mu);
            needs = Math.Max(needs, loss.Db);
            if (below.Length > 0) weak.Add(name.ToLowerInvariant());
            parts.Add(Picture(i, name, ["plot", file, "--freq-unit", "GHz", "--trace", "cube=mu,label=μ (load),color=red", "--trace", "cube=mup,label=μ′ (source),color=blue", "--ylabel", "μ", "--axis", "y:range=-1:2,step=0.5", "--legend", "below"]));
            parts.Add(Text(i, "Input loss needed: " + Loss(loss.Db), (loss.Db > 0 ? $"Needed at {F(loss.At / 1e9, "0.00")} GHz. " : "") + (below.Length == 0 ? "Unconditionally stable." : $"Below 1 {below}; lowest {F(least, "0.00")} at {F(at / 1e9, "0.00")} GHz.")
                + $" {idq(path)}, VGS {F(inp.First.Vgs, "0.00")} V{(other ? $"; peaking VGS {F(inp.Peaking.Vgs, "0.00")} V" : "")}. At least {F(gain, "0.0")} dB in band. No oscillation with both ports at up to {F(stands, "0.0")}:1 VSWR at once."));
        }
        parts.Add(Text(0, "Reference planes", "Inputs, where the first 50 Ω line begins past the match and its DC block. Main output, where the 50 Ω line begins past the combiner. Peaking output, where it joins the main. The gate and drain feeds are in it."));
        parts.Add(Text(1, "Other path", "Connected and off, it loads the node as it does at low power. Disconnected, it is cut at the tee, with its device pinched off."));
        if (board is not null) parts.Add(Picture(2, "Where the planes are", [.. board, .. PathStability.Planes(lines).SelectMany(p => new[] { "--plane", $"{p.At}={p.Label}" })], 0.4));
        slide("Stability of each path on the board", (!inp.PathStable ? "Not a requirement. " : inp.PathLoss > 0 ? $"Required, with at most {F(inp.PathLoss, "0.#")} dB of input loss. " : "Required. ") + (weak.Count == 0 ? "Each path is unconditionally stable from 10 MHz to twice the band." : double.IsFinite(needs) ? $"Input loss that would make every path unconditionally stable: {Loss(needs)}." : "No input loss makes every path unconditionally stable."), [1, 1, 1], [.. parts]);
        return needs;
    }

    // a path that needs less input loss than this to be unconditionally stable is a near miss, when the whole amplifier is unconditionally stable
    private const double NearLoss = 3;

    private static string Loss(double db) => double.IsInfinity(db) ? "none is enough" : db <= 0 ? "none" : db < 0.05 ? "< 0.1 dB" : F(db, "0.0") + " dB";

    /// <summary>Whether the paths meet the requirement: unconditionally stable as they are, or with no more than the <paramref name="allowed"/> dB of input loss
    /// and the whole amplifier unconditionally stable without it.</summary>
    internal static bool PathMet(double needs, bool? whole, double allowed) => needs == 0 || (needs <= allowed + 0.05 && whole == true);

    private static string PathOpen(double needs, bool? whole, double allowed, bool one = false) =>
        $"Required: {(one ? "" : "each path ")}unconditionally stable on the board{(one ? " in each bias state" : "")}{(allowed > 0 ? $" with at most {F(allowed, "0.#")} dB of input loss" : "")}. {(double.IsFinite(needs) ? $"It would take {Loss(needs)} of loss at the input" : "No loss at the input is enough")}{(whole == false && !one ? ", and the full Doherty is not unconditionally stable in both bias cases" : "")}.";

    /// <summary>The whole board between its connectors, small signal, at each of <see cref="Inputs.BiasStates"/>.</summary>
    internal static (string Name, double Vgs, SmallRun Run)[]? Whole(Inputs inp, JsonNode? id, string cnl, double f0, JsonArray messages, double? classC = null)
    {
        var runs = new List<(string, double, SmallRun)>();
        foreach (var (name, vgs) in inp.BiasStates.Select((q, i) => (q.Name, !inp.OnePath && i == 1 ? classC ?? q.Vgs : q.Vgs)))
        {
            if (Small(inp, id, System.Text.RegularExpressions.Regex.Replace(cnl, $@"(?m)^{inp.BiasParam}\s*=.*$", $"{inp.BiasParam}={F(vgs, "R")}"), f0, messages, $"pa-report-whole{runs.Count}") is not { } one) return null;
            runs.Add((name, vgs, one));
        }
        return [.. runs];
    }

    /// <summary>Those two on a slide.</summary>
    /// <returns>Whether it is unconditionally stable in both; null when that was not worked out.</returns>
    private static (bool Steady, double Needs)? WholeSlide(Inputs inp, JsonNode? id, string cnl, double f0, Action<string, string, double[], JsonObject[]> slide, List<string> open, JsonArray messages)
    {
        var parts = new List<JsonObject>();
        var weak = new List<string>();
        if (Whole(inp, id, cnl, f0, messages) is not { } runs) return null;
        foreach (var (i, (name, vgs, one)) in runs.Index())
        {
            string below = Below(one.F, one.Both);
            if (below.Length > 0) weak.Add(inp.OnePath ? inp.BiasStates[i].Short : $"in class {(i == 0 ? "AB" : "C")}");
            var loss = one.Loss;
            parts.Add(Picture(i, name, ["plot", one.File, "--freq-unit", "GHz", "--trace", "cube=mu,label=μ (load),color=red", "--trace", "cube=mup,label=μ′ (source),color=blue", "--ylabel", "μ", "--axis", "y:range=0:3,step=0.5", "--legend", "below"]));
            parts.Add(Text(i, "Input loss needed: " + Loss(loss.Db), (loss.Db > 0 ? $"Needed at {F(loss.At / 1e9, "0.00")} GHz. " : "") + (below.Length == 0 ? "Unconditionally stable." : $"Below 1 {below}; lowest {F(one.Mu.Min(), "0.00")}.")
                + $" {(inp.OnePath ? "" : $"Main VGS {F(inp.First.Vgs, "0.00")} V, peaking ")}VGS {F(vgs, "0.00")} V. No oscillation with both ports at up to {F(one.Vswr, "0.0")}:1 VSWR at once."));
        }
        parts.Add(Text(0, null, $"Between the board's connectors, small signal, dies at {inp.DiesSaid}."));
        if (inp.OnePath) slide("Stability in three bias states", weak.Count == 0 ? "Unconditionally stable from 10 MHz to twice the band in each." : $"Not unconditionally stable: {string.Join(", ", weak)}.", [1, 1, 1], [.. parts]);
        else slide("Stability of the full Doherty", weak.Count == 0 ? "Unconditionally stable from 10 MHz to twice the band, with the peaking amplifier in class AB and in class C." : $"Not unconditionally stable with the peaking amplifier {string.Join(" or ", weak)}.", [1, 1], [.. parts]);
        return (weak.Count == 0, runs.Max(r => r.Run.Loss.Db));
    }

    /// <summary>Its place among the results: met when no path needs input loss to be unconditionally stable, near when each needs less than
    /// <see cref="NearLoss"/> and the whole amplifier is unconditionally stable in both bias cases, and otherwise missed.</summary>
    /// <summary>One figure under two names, by what there is to say of it.</summary>
    internal const string PathLossLabel = "Path input loss to be stable", PathLabel = "Each path's stability", OneLossLabel = "Input loss to be stable", OneLabel = "Stability";
    internal static JsonObject PathFigure(bool required, double? needs, bool? whole, double allowed = 0, string unsteady = "", bool one = false)
    {
        bool sure = unsteady.Length == 0, met = needs is { } n && PathMet(n, whole, allowed), near = !met && needs < NearLoss && whole == true, within = met && needs > 0;
        return new()
        {
            ["value"] = !required ? "Not required" : needs is null ? "Not checked" : within ? Loss(needs.Value) : met ? sure ? "PASS" : "Open" : near ? Loss(needs.Value) : "FAIL",
            ["label"] = (near || within) && required ? one ? OneLossLabel : PathLossLabel : one ? OneLabel : PathLabel,
            ["goal"] = !required ? "see the stability slides" : needs is null ? "required; needs a model and a board" : !sure ? unsteady.StartsWith("Quick", StringComparison.Ordinal) ? "quick solve: not confirmed" : "ribbons: not confirmed" : within ? $"at most {F(allowed, "0.#")} dB" : met ? "required: μ, μ′ ≥ 1"
                : near ? $"near: under {F(NearLoss, "0")} dB" : needs < NearLoss ? one ? "not in every bias state" : "full Doherty not stable" : double.IsFinite(needs.Value) ? $"needs {Loss(needs.Value)} input loss" : "no input loss is enough",
            // a miss on ribbons is a miss; meeting it on them is no proof
            ["met"] = required && (sure || !met) ? met : null,
            ["near"] = required && near,
        };
    }

    internal sealed record SmallRun(double[] F, double[] Mu, double Vswr, string File, (double Load, double Source)[] Both, (double Db, double At) Loss);

    /// <summary>The board between its connectors, small signal, from its drive-up bench; its S in dB and μ, written for the plots.</summary>
    private static SmallRun? Small(Inputs inp, JsonNode? id, string cnl, double f0, JsonArray messages, string stem = "pa-report-small")
    {
        var (lines, amp) = (new List<string>(), "");
        foreach (string l in cnl.Split('\n'))
            if (System.Text.RegularExpressions.Regex.IsMatch(l, @"^\w+amp:\w+ ")) amp = l;
            else if (!System.Text.RegularExpressions.Regex.IsMatch(l, @"^(analysis|measure|V_1Tone:SRC|R:RSRC|IProbe:IOUT|R:RL)\b")) lines.Add(l);
        if (amp.Length == 0) return null;
        string[] w = amp.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        const int N = 800;
        lines.AddRange([System.Text.RegularExpressions.Regex.Replace(amp, @" Heat=\S+", "") + " Heat=0", $"Port:P1 {w[1]} 0 Num=1 Z=50 Ohm", $"Port:P2 {w[2]} 0 Num=2 Z=50 Ohm", $"analysis SP1 type=sparam start=1e7 stop={F(2 * f0, "R")} npts={N}"]);
        if (ReviewStep.Run(inp, id, string.Join('\n', lines), stem, messages) is not { } npy) return null;
        var (f, s) = npy.SMatrix("S", 2);
        if (f.Length != s.Count) f = Evaluator.Linspace(1e7, 2 * f0, s.Count);
        double[] mu = [.. s.Select(m => TuneStep.Mu(m).Load)], mup = [.. s.Select(m => TuneStep.Mu(m).Source)];
        string file = Path.Combine(Designer.Staging!, stem + "-mu.npy");
        double[] Db(int i, int j) => [.. s.Select(m => 20 * Math.Log10(m[i, j].Magnitude))];
        Npy.Write(file, "freq", "Hz", f, ("S11", Db(0, 0)), ("S21", Db(1, 0)), ("S22", Db(1, 1)), ("mu", mu), ("mup", mup));
        return new(f, mu, TuneStep.Withstands(s), file, [.. s.Select(TuneStep.Mu)], TuneStep.InputLoss(f, s));
    }

    /// <summary>|Z| over frequency at one place.</summary>
    internal sealed record Curve(string Name, double[] F, double[] Ohms)
    {
        public (double F, double Ohms) Peak
        {
            get
            {
                // a peak is higher than both ends of the sweep's rise to it; a plain rise with frequency has none, and its top is said
                int at = Enumerable.Range(1, F.Length - 2).Where(i => Ohms[i] > Ohms[i - 1] && Ohms[i] >= Ohms[i + 1]).OrderByDescending(i => Ohms[i]).FirstOrDefault(F.Length - 1);
                return (F[at], Ohms[at]);
            }
        }
        /// <summary>The first resonance: the lowest peak that stands a quarter above the dip that follows it, so that a shoulder is not one.</summary>
        public (double F, double Ohms)? First
        {
            get
            {
                int top = 0;
                double dip = double.PositiveInfinity;
                for (int i = 1; i < F.Length; i++)
                {
                    if (Ohms[i] > Ohms[top]) (top, dip) = (i, double.PositiveInfinity);
                    else dip = Math.Min(dip, Ohms[i]);
                    if (top > 0 && Ohms[top] >= 1.25 * dip) return (F[top], Ohms[top]);
                }
                return null;
            }
        }
        /// <summary>How far the curve stays under 1 Ω from its first point on: infinity where it always does, null where it does not begin under it.</summary>
        public double? Below1 => Array.FindIndex(Ohms, z => z > 1) switch { < 0 => double.PositiveInfinity, 0 => null, var i => F[i - 1] };
        public double Value(double f) => Ohms[Enumerable.Range(0, F.Length).MinBy(i => Math.Abs(F[i] - f))];
    }

    private sealed record BasebandRuns(string[] Names, Curve[] Out, Curve[] In, Curve[] Lead, Curve[] Tones, double[] Spacings, Curve[]? Signal, double? Envelope)
    {
        private static string[] Argv(IEnumerable<(string Label, string Color, Curve C)> traces)
        {
            var argv = new List<string>();
            foreach (var (label, color, c) in traces)
            {
                if (c.Ohms.Count(double.IsFinite) < 2) continue;
                string file = Path.Combine(Designer.Staging!, $"pa-report-bb-{c.Name}.npy");
                Npy.Write(file, "freq", "Hz", c.F, ("Z", c.Ohms));   // a point left out breaks the line there
                if (argv.Count == 0) argv.AddRange(["plot", file]);
                argv.AddRange(["--trace", $"file={file},cube=Z,label={label},color={color}"]);
            }
            // from zero, to the round number over the highest
            double most = traces.Max(q => q.C.Ohms.Where(double.IsFinite).DefaultIfEmpty(1).Max()), step = new[] { 1.0, 2, 5, 10, 20, 50, 100 }.FirstOrDefault(s => most / s <= 6, 200);
            return [.. argv, "--freq-unit", "MHz", "--xlabel", "Frequency, MHz", "--ylabel", "|Z|, Ω", "--axis", "x:range=1:1000,scale=log", "--axis", $"y:range=0:{F(Math.Ceiling(most / step) * step, "0")},step={F(step, "0")}", "--legend", "below", "--text-scale", "1.6"];
        }
        public string[] Plot(int pad) => Argv([("Transistors out", "blue", Out[pad]), ("Transistors in", "gray", In[pad]), ("Coax probe", "orange", Lead[pad]), .. pad < Tones.Length ? new[] { ("Two tones", "red", Tones[pad]) } : [], .. pad < Tones.Length && Signal is { } s ? new[] { ("Modulated signal", "green", s[pad]) } : []]);
        // a place that is not on a lead has no curve there: no row
        public JsonObject Table(Curve[] at) => ReportStep.Table(["|Z|, Ω", "20 MHz", "60 MHz", "100 MHz", "200 MHz", "Highest"], [.. Names.Zip(at)
            .Where(x => x.Second.Ohms.Any(double.IsFinite)).Select(x => (string[])[x.First, .. new[] { 2e7, 6e7, 1e8, 2e8 }.Select(f => F(x.Second.Value(f), x.Second.Value(f) < 10 ? "0.0" : "0")),
                $"{F(x.Second.Peak.Ohms, x.Second.Peak.Ohms < 10 ? "0.0" : "0")} at {Mhz(x.Second.Peak.F)} MHz"])]);
    }

    /// <summary>|Z| at places on the board from 1 MHz to 1 GHz, small signal, with the transistors there or out.</summary>
    private static Curve[]? Network(Inputs inp, JsonNode? id, string bench, string package, bool devices, int ports, JsonArray messages, string[] names)
    {
        const double From = 1e6, To = 1e9;
        const int N = 601;
        double[] f = [.. Enumerable.Range(0, N).Select(i => From * Math.Pow(To / From, i / (N - 1.0)))];
        if (ReviewStep.Run(inp, id, BasebandBench.Network(bench, package, devices, From, To, N), $"pa-report-bb{(devices ? "in" : "out")}", messages) is not { } npy) return null;
        var z = npy.SMatrix("S", ports).S.Select(BasebandBench.Open).ToArray();
        // a probe on no lead (a module has none) sees an open, which is no curve
        return [.. names.Select((n, i) => new Curve(n, f, z.All(v => v[i] > 1e6) ? [.. f.Select(_ => double.NaN)] : [.. z.Select(v => v[i])]))];
    }

    /// <summary>What the board and the package are to each die at its pads, the transistors out: main drain, peaking drain, main gate, peaking gate.</summary>
    internal static Curve[]? TransistorsOut(Inputs inp, JsonNode? id, string bench, string package, JsonArray messages) =>
        BasebandBench.Pads(inp.Paths.Select(q => q.Path)) is var pads ? Network(inp, id, bench, package, false, pads.Length, messages, [.. pads.Select(p => "out" + p)]) : null;

    /// <summary>The board's baseband at the dies and at the package's leads; the envelope's only where a DPD run has left it.</summary>
    private static BasebandRuns? Baseband(Inputs inp, JsonNode? id, string bench, string package, double f0, double average, double gainDb, JsonObject[] dpds, JsonArray messages)
    {
        Designer.Stage("Report: baseband impedance", 0.41, 0.42);
        if (TransistorsOut(inp, id, bench, package, messages) is not { } outer) return null;
        Designer.Stage("Report: baseband impedance", 0.42, 0.54);
        string[] pads = BasebandBench.Pads(inp.Paths.Select(q => q.Path)), drains = BasebandBench.Drains(inp.Paths.Select(q => q.Path));
        if (Network(inp, id, bench, package, true, 2 * pads.Length, messages, [.. pads.Select(p => "in" + p), .. pads.Select(p => "lead" + p)]) is not { } inner) return null;

        double[] spacings = [1e6, 2e6, 5e6, 1e7, 2e7, 3e7, 4e7, 5e7, 6e7, 8e7, 1e8, 1.2e8, 1.4e8, 1.6e8, 1.8e8, 2e8, 2.2e8, 2.4e8, 2.6e8, 2.8e8, 3e8, 3.5e8, 4e8, 4.5e8, 5e8, 5.5e8, 6e8, 6.5e8, 7e8, 7.5e8, 8e8, 8.8e8, 1e9];
        // each tone at half the input the average needs, from 50 Ω
        double emf = Math.Sqrt(8 * 50 * average / Math.Pow(10, gainDb / 10) / 2);
        Designer.Stage("Report: baseband impedance", 0.54, 0.72);
        if (TuneStep.Run(inp, id, BasebandBench.TwoTone(bench, package, emf, spacings), "pa-report-bbtones", messages, "Report", partial: true) is not { } two) return null;
        var tones = drains.Select((p, i) =>
        {
            var (v, c) = (two.Complexes($"Vb_{p}"), two.Complexes($"Ib_{p}"));
            return new Curve("tones" + p, spacings, [.. spacings.Select((s, k) => outer[i].Value(s) * c[k].Magnitude >= 0.5 * v[k].Magnitude ? (v[k] / c[k]).Magnitude : double.NaN)]);
        }).ToArray();

        var run = dpds.SelectMany(d => (JsonArray)d["runs"]!).OfType<JsonObject>().Where(r => r["baseband"] is JsonObject).MinBy(r => Math.Abs((double)r["f"]! - f0));
        Curve[]? signal = run?["baseband"] is JsonObject b
            ? [.. drains.Select(p => new Curve("signal" + p, [.. ((JsonArray)b["mhz"]!).Select(x => 1e6 * (double)x!)], [.. ((JsonArray)b[p]!).Select(x => (double?)x ?? double.NaN)]))] : null;
        return new BasebandRuns([.. inp.Paths.Select(q => q.Path.Label + " drain"), .. inp.Paths.Select(q => q.Path.Label + " gate")], outer, inner[..pads.Length], inner[pads.Length..], tones, spacings, signal, signal is null ? null : (double)run!["f"]!);
    }

    /// <summary>The solder between the flange and the heat sink against its limit, from each device's own heat; null for a package with no flange.</summary>
    private static string SolderJoint(Inputs inp) => $"Solder between flange and heat sink: {F(inp.SolderUm, "0")} µm thick, {F(inp.SolderK, "0")} W/(m·K), no voids.";

    /// <summary>What the design's heat in this report makes of its dies, against what they were simulated at and what the model has a law for.</summary>
    /// <param name="flange">The flange's slide has said the first.</param>
    private static void DieLines(Inputs inp, Heavy h, Phase4 p4, Sweep[] sweeps, Npy npy, JsonArray results, List<string> open, bool flange)
    {
        if (DieHeatStep.Worst(inp, h, p4, sweeps, npy) is not { } worst) return;
        string[] names = [.. inp.Paths.Select(q => q.Path.Id), "driver"];
        int n = inp.Paths.Count + (inp.Lineup ? 1 : 0), off = Enumerable.Range(0, n).MaxBy(k => Math.Abs(worst.Die[k] - inp.DieC[k])), hot = Enumerable.Range(0, n).MaxBy(k => Math.Max(worst.Die[k], inp.DieC[k]));
        double far = Math.Abs(worst.Die[off] - inp.DieC[off]), limit = Temperatures.Limit(inp), most = Math.Max(worst.Die[hot], inp.DieC[hot]);
        string reach = $"with the {Temperatures.SinkAt(inp)} at {F(inp.SinkC, "0")} °C their heat makes them {string.Join(", ", names.Take(n).Select((q, k) => $"{q} {F(worst.Die[k], "0")} °C"))}";
        if (!flange && far > 25) results.Add((JsonNode)Figure($"{F(worst.Die[off], "0")} °C", $"{Capital(names[off])} die, simulated at {F(inp.DieC[off], "0")} °C", $"at most {F(inp.DieLimitC, "0")} °C", worst.Die[off] <= inp.DieLimitC));
        if (inp.OwnHeat ? far > 5 : !flange && far > 25) open.Add($"The dies were simulated at {inp.DiesSaid}; {reach}{(inp.OwnHeat ? ". Press Find temperatures, then Place" : "")}.");
        if (most > limit + 0.5) open.Add($"The {names[hot]} die reaches {F(most, "0")} °C, past the {F(limit, "0")} °C its model has a law for.");
    }

    private static string Capital(string s) => char.ToUpperInvariant(s[0]) + s[1..];

    private static JsonObject? SolderSlide(Inputs inp, Heavy h, Sweep[] sweeps, Npy npy, JsonArray results, List<string> open)
    {
        string[] cubes = [.. inp.Paths.Select(q => $"Heat_{q.Path.Tag}")];
        if (!cubes.All(npy.Has)) return null;
        int n = sweeps[0].Pout.Length;
        double[][] all = [.. cubes.Select(c => npy.Reals(c).Item1)];
        // over the signal it follows the output amplitude, as the DC power does, down to what the bias alone makes
        double Over(int k, int fi)
        {
            double[] p = sweeps[fi].Pout, q = all[k][(fi * n)..((fi + 1) * n)];
            double a0 = Math.Sqrt(p[0]), a1 = Math.Sqrt(p[1]);
            return TuneStep.OverSignal(p, q, Math.Max(0, q[0] - (q[1] - q[0]) / (a1 - a0) * a0), inp.AveragePower, inp.Distribution);
        }
        var cases = sweeps.Select((w, fi) => ($"{Mhz(w.F)} MHz", Watts: (double[])[.. cubes.Select((_, k) => Over(k, fi))])).ToList();
        int tone = Enumerable.Range(0, sweeps.Length).MaxBy(fi => At(sweeps[fi].Pout, all[0][(fi * n)..((fi + 1) * n)], inp.AveragePower));
        double Tone(int k) => At(sweeps[tone].Pout, all[k][(tone * n)..((tone + 1) * n)], inp.AveragePower);
        cases.Add(($"CW {F(Dbm(inp.AveragePower), "0.0")} dBm", [.. cubes.Select((_, k) => Tone(k))]));
        if (cases.Any(c => !double.IsFinite(c.Watts.Sum()))) return null;
        var hot = new List<double>();
        foreach (var c in cases) { if (Temperatures.Of(inp, h, c.Watts) is not { } one) return null; hot.Add(one.At(inp.SinkC).SolderC); }
        int worst = hot.IndexOf(hot.Max());
        var m = Temperatures.Of(inp, h, cases[worst].Watts)!;
        var now = m.At(inp.SinkC);
        double most = m.MostSink(inp.SolderLimitC);
        bool ok = now.SolderC <= inp.SolderLimitC;
        results.Add((JsonNode)Figure($"{F(now.SolderC, "0")} °C", $"Max solder temp, sink {F(inp.SinkC, "0")} °C", $"at most {F(inp.SolderLimitC, "0")} °C", ok));
        string file = Path.Combine(Designer.Staging!, "pa-report-solder.npy");
        Npy.Write(file, "x", "mm", [.. now.Along.Select(q => 1e3 * q.X)], ("Solder", [.. now.Along.Select(q => q.C)]), ("Limit", [.. now.Along.Select(_ => inp.SolderLimitC)]));
        if (!ok) open.Add($"The flange's solder reaches {F(now.SolderC, "0")} °C with the heat sink at {F(inp.SinkC, "0")} °C, over its {F(inp.SolderLimitC, "0")} °C limit: hold the heat sink to {F(Math.Floor(most), "0")} °C.");
        int off = Enumerable.Range(0, now.DieC.Length).MaxBy(k => Math.Abs(now.DieC[k] - inp.DieC[k]));   // the die furthest from what it was simulated at
        if (Math.Abs(now.DieC[off] - inp.DieC[off]) > 25)
            results.Add((JsonNode)Figure($"{F(now.DieC[off], "0")} °C", $"{inp.Paths[off].Path.Label} die, simulated at {F(inp.DieC[off], "0")} °C", $"at most {F(inp.DieLimitC, "0")} °C", now.DieC[off] <= inp.DieLimitC));
        if (now.DieC.Max() > inp.DieLimitC)
            open.Add($"The {inp.Paths[Array.IndexOf(now.DieC, now.DieC.Max())].Path.Id} die reaches {F(now.DieC.Max(), "0")} °C in {cases[worst].Item1}, over its {F(inp.DieLimitC, "0")} °C limit.");
        if (Math.Abs(now.DieC[off] - inp.DieC[off]) > 25)
            open.Add($"The dies were simulated at {inp.DiesSaid}; with the heat sink at {F(inp.SinkC, "0")} °C they reach {string.Join(" and ", inp.Paths.Select((q, k) => $"{F(now.DieC[k], "0")} °C ({q.Path.Id})"))}.");
        double low = Math.Floor(Math.Min(now.Along.Min(q => q.C), inp.SolderLimitC) / 5) * 5, high = Math.Ceiling((Math.Max(now.SolderC, inp.SolderLimitC) + 1) / 5) * 5;
        return new JsonObject
        {
            ["title"] = "Solder joint temperature",
            ["takeaway"] = $"{F(now.SolderC, "0")} °C at most with the heat sink at {F(inp.SinkC, "0")} °C, {(ok ? "within" : "over")} the {F(inp.SolderLimitC, "0")} °C limit; the heat sink may reach {F(Math.Floor(most), "0")} °C.",
            ["columns"] = new JsonArray(1, 1),
            ["items"] = new JsonArray(
                Item(0, "Temperatures, °C", Table(["", "Room", "Hot", "At the limit"], [.. Temperatures.Table(inp, m),
                    [$"Solder within {F(inp.SolderLimitC, "0")} °C", Pass(m.At(Temperatures.RoomC).SolderC), Pass(now.SolderC), "at it"]])),
                Item(0, "Heat in the dies, W", Table(["", .. cases.Select(c => c.Item1)], [.. inp.Paths.Select((q, k) => (string[])[q.Path.Label, .. cases.Select(c => F(c.Watts[k], "0.0"))]), ["Solder at hot, °C", .. hot.Select(c => F(c, "0"))]])),
                Picture(1, $"Solder along the flange, heat sink at {F(inp.SinkC, "0")} °C", ["plot", file, "--trace", "cube=Solder,label=Solder,color=red", "--trace", "cube=Limit,label=Limit,color=blue",
                    "--xlabel", "Along the flange, mm", "--ylabel", "°C", "--y", $"{F(low, "0")}:{F(high, "0")}", "--legend", "below"]),
                Text(1, "Heat sink temperature", $"Of a flat plane {F(inp.SinkMm, "0.#")} mm below the solder, in {inp.SinkMetal}. The solder's is its hottest point, against the flange."),
                Text(1, "Signal", $"The temperatures are for the worst case, {cases[worst].Item1}: each die's DC and RF in less its RF out, from harmonic balance{(worst < sweeps.Length ? $", averaged over a clipped Rayleigh envelope of {F(inp.Distribution.PaprDb, "0.0")} dB" : "")}. Losses outside the dies are left out."),
                Text(1, "Temperature model", "Formulas: steady heat flow through die, flange, solder and heat sink. " + Checked + " Not a 3D solve of this design."),
                Text(0, "Assumed solder joint", SolderJoint(inp) + " Thicker solder or voids run hotter."),
                Text(1, "Also assumed", $"Heat spread evenly over each die, so a gate finger's own peak is higher; no heat into the board or the air.")),
        };
        string Pass(double c) => c <= inp.SolderLimitC ? "yes" : "NO";
    }
    private const string Checked = "On one package its rises were within 4 % of circuitRF's 3D FEM.";

    /// <summary>Each array's and each trace's temperature over the signal, °C, one per frequency; the warmest traces first, and the arrays with no
    /// steady temperature at the top of the sweep.</summary>
    private static (List<(string Name, double[] Over, double Tone)> Wires, List<(string Name, double[] Over, double Tone)> Traces, string[] Runaway)? Heat(Inputs inp, Sweep[] sweeps, Npy npy)
    {
        if (!npy.Has("WireTemp")) return null;
        List<(string Label, double[] Over, double Tone, bool Runs)> Of(string cube, double cold)
        {
            var (v, shape) = npy.Reals(cube);
            var labels = npy.Labels(cube);
            int nd = shape[^2], n = shape[^1];
            return [.. Enumerable.Range(0, n).Select(i =>
            {
                var per = sweeps.Select((w, fi) => (w.Pout, T: Enumerable.Range(0, nd).Select(d => v[(fi * nd + d) * n + i]).ToArray())).ToArray();
                return (labels[i], per.Select(q => TuneStep.OverSignal(q.Pout, q.T, cold, inp.AveragePower, inp.Distribution)).ToArray(), per.Max(q => At(q.Pout, q.T, inp.AveragePower)), per.Any(q => q.T.Any(double.IsNaN)));
            })];
        }
        var wires = Of("WireTemp", inp.PadTempC);
        // an array in two banks is named for each: FG2_1
        string Known(string label) => Regex.Match(label, @"^(.*)_(\d+)$") is { Success: true } bank && Array(bank.Groups[1].Value) is { } both ? $"{both}, {(bank.Groups[2].Value == "1" ? "1st" : "2nd")} bank" : Array(label) ?? label;
        string? Array(string label) => Arrays.FirstOrDefault(a => label.EndsWith(":" + a.Array, StringComparison.Ordinal)) is { What: { } what } known ? $"{known.Array}, {(!inp.Joined ? what : known.Array switch { "MD1" => "drain to line", "MD3" => "line to peaking drain", _ => what })}" : null;
        List<(string, double[], double)> traces = npy.Has("TraceTemp") ? [.. Of("TraceTemp", inp.BoardTempC).Select(t => (Name: Trace(t.Label[(t.Label.LastIndexOf('.') + 1)..], inp.OnePath), t.Over, t.Tone))
            .GroupBy(t => t.Name).Select(g => (g.Key, g.MaxBy(t => t.Over.Max()).Over, g.Max(t => t.Tone))).OrderByDescending(t => t.Over.Max())] : [];
        return ([.. wires.Select(w => (Known(w.Label), w.Over, w.Tone))], traces, [.. wires.Where(w => w.Runs).Select(w => $"the {Known(w.Label)} wires")]);
    }

    /// <summary>What a line of the board or the product is, from the name its cell gives it.</summary>
    private static string Trace(string name, bool one)
    {
        // the path's letter stands after the kind of line: TLSM2 is the main's drain supply
        string k = one ? "final" : System.Text.RegularExpressions.Regex.IsMatch(name, "^(TL[A-Z]|TS|PDA)M") ? "main" : "peaking";
        if (System.Text.RegularExpressions.Regex.IsMatch(name, @"^TLD[MPF]\d")) return $"Gate damping, {k}";
        (string Start, string What)[] known =
        [
            ("TLO", "Output, 50 Ω"), ("TLC", k == "final" ? "Output match, after the drain feed" : "Combiner, after the node"), ("TPN", "Peaking to the node"), ("TLGM", "Main gate lead"), ("TLGP", "Peaking gate lead"), ("TLDM", "Main drain lead"), ("TLDP", "Peaking drain lead"),
            ("TLS", $"Drain supply, {k}"), ("TLV", $"Bias, {k}"), ("TLB", "Gate bias quarter wave"), ("TLQ", $"Input quarter wave, {k}"), ("TLR", $"Input, {k}"), ("TLI", "Input, 50 Ω"),
            ("TS", k == "final" ? "Input match" : $"Splitter to {k}"), ("PD", "Splitter"), ("TLGF", "Gate lead"), ("TLDF", "Drain lead"), ("TLFF", "Drain supply"), ("TLF", "Output match"), ("TLM", "Main output"), ("TLP", "Peaking output"),
        ];
        string? what = known.FirstOrDefault(q => name.StartsWith(q.Start, StringComparison.Ordinal)).What;
        return what is null ? name : System.Text.RegularExpressions.Regex.IsMatch(name, @"B\d*$") ? $"{what}, bend" : what;
    }

    /// <summary>What the amplifier is built in, for the title page.</summary>
    internal static string Housed(Inputs inp, bool module)
    {
        string type = inp.Package.Trim();
        if (type is "" or "none") return inp.Form == FormFactor.Mmic ? "Package: none, MMIC" : "Package: none";
        string what = module ? "laminate module" : Laminate.Is(type) ? "laminate package" : Networks.Leadless ? "leadless package" : "flanged package";
        return $"Package: {type}, {what}" + (inp.Joined && !module ? ", combiner inside" : "");
    }

    /// <summary>A quantity where the output reaches a power, drive rising.</summary>
    internal static double At(double[] p, double[] v, double at)
    {
        for (int i = 1; i < p.Length; i++)
            if (p[i] >= at && p[i - 1] < at) { double t = (Math.Sqrt(at) - Math.Sqrt(p[i - 1])) / (Math.Sqrt(p[i]) - Math.Sqrt(p[i - 1])); return v[i - 1] + t * (v[i] - v[i - 1]); }
        return double.NaN;
    }

    // ── a slide's parts ─────────────────────────────────────────────────────────

    private static JsonObject Table(string[] columns, IReadOnlyList<string[]> rows) =>
        new() { ["columns"] = Designer.Strings(columns), ["rows"] = new JsonArray([.. rows.Select(r => (JsonNode)Designer.Strings(r))]) };
    /// <summary>A quantity to a row, a frequency to a column.</summary>
    private static JsonObject Rows(double[] fs, string[] names, string[][] values) => Table(["", .. fs.Select(f => $"{Mhz(f)} MHz")], [.. names.Select((n, i) => (string[])[n, .. values[i]])]);
    private static JsonObject Item(int column, string? heading, JsonObject table) => new() { ["column"] = column, ["heading"] = heading, ["table"] = table };
    private static JsonObject Text(int column, string? heading, string text) => new() { ["column"] = column, ["heading"] = heading, ["text"] = text };
    private static JsonObject Bullets(int column, string heading, IEnumerable<string> lines) => new() { ["column"] = column, ["heading"] = heading, ["bullets"] = Designer.Strings(lines) };
    /// <summary>A bare laminate's off-white.</summary>
    private const string BoardColor = "#f4f0e4";
    private static IEnumerable<string> Dielectrics(Inputs inp) => (inp.PcbTechnology?["stackup"] as JsonArray ?? []).OfType<JsonObject>()
        .Select(l => (string?)l["material"]).OfType<string>().Where(m => !m.Contains(',')).Distinct();      // --layer-colors is a list with commas

    private static JsonObject Picture(int column, string? heading, string[] argv, double height = 1) => new() { ["column"] = column, ["heading"] = heading, ["height"] = height, ["picture"] = Designer.Strings(argv) };
    /// <summary>What DPD gave, a column to each of <paramref name="fs"/>; "-" where it was not run, or did not give that number.</summary>
    internal static string[][] DpdRows(JsonArray? runs, double[] fs, double? emissionFrom = null, JsonArray? missed = null)
    {
        // a frequency that was refused says so once, in the row of what the correction is for
        string None(double f, bool aclr) => aclr && Missed(missed, f) is { } why ? TooLow(why) is null ? "failed" : "peak too low" : "-";
        JsonObject? Run(double f) => runs?.OfType<JsonObject>().FirstOrDefault(r => Math.Abs((double)r["f"]! - f) < 1e6);
        string V(JsonObject? run, int state, string key) => (double?)(run?["states"] as JsonArray)?.ElementAtOrDefault(state)?[key] is { } v && double.IsFinite(v) ? F(v, "0.0") : "-";
        string[] Row(string name, string unit, Func<JsonObject?, string> of) => [name, .. fs.Select(f => of(Run(f)) is var s && s.Any(char.IsDigit) ? $"{s} {unit}" : None(f, name.StartsWith("ACLR", StringComparison.Ordinal)))];
        // run although its peaks are over the amplifier's: they were held, and how far is said
        string Short(JsonObject? run) => (double?)run?["short"] is { } v ? $"{F(v, v < 0.095 ? "0.00" : "0.0")} dB short" : "-";
        return
        [
            .. runs?.OfType<JsonObject>().Any(r => r["short"] is not null) == true ? new[] { (string[])["Peak power with DPD", .. fs.Select(f => Short(Run(f)))] } : [],
            Row("Drain efficiency with DPD", "%", r => V(r, 1, "de")), Row("Gain with DPD", "dB", r => V(r, 1, "gain")),
            Row("ACLR, DPD off → on", "dBc", r => $"{V(r, 0, "acpr1")} → {V(r, 1, "acpr1")}"), Row("EVM, DPD off → on", "%", r => $"{V(r, 0, "evm")} → {V(r, 1, "evm")}"),
            .. emissionFrom is { } from ? new[] { Row($"Emission, {F(from, "0.#")} MHz off, DPD on", "dBm/MHz", r => r is null ? "-" : F(Emissions.Of(r, 1, from).At, "0.0")) } : [],
        ];
    }
    private static string? Missed(JsonArray? missed, double f) => (string?)missed?.OfType<JsonObject>().FirstOrDefault(m => Math.Abs((double)m["f"]! - f) < 1e6)?["why"];
    /// <summary>The signal's peak against the amplifier's, from what the analysis says when it refuses one that is too high; null for any other reason.</summary>
    private static string? TooLow(string why) => System.Text.RegularExpressions.Regex.Match(why, @"signal peaks at ([\d.]+) dBm.*?gives is ([\d.]+) dBm") is { Success: true } m ? $"the signal's peak, {m.Groups[1].Value} dBm, is {F(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) - double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), "0.0#")} dB over the amplifier's" : null;

    /// <summary>The picture, its top level with the others so marked on the slide.</summary>
    private static JsonObject Level(JsonObject picture) { picture["level"] = true; return picture; }
    /// <summary>A figure against its goal, as both are read: met, or within <paramref name="near"/> of it, or not.</summary>
    internal static JsonObject Against(double value, double goal, double near, string unit, string label)
    {
        double short_ = Math.Round(Math.Round(goal, 1) - Math.Round(value, 1), 1);
        var f = Figure($"{F(value, "0.0")} {unit}", label, $"goal {F(goal, "0.#")} {unit}", short_ <= 0);
        if (short_ > 0 && short_ <= near) f["near"] = true;
        return f;
    }
    private static JsonObject Figure(string value, string label, string goal, bool met) => new() { ["value"] = value, ["label"] = label, ["goal"] = goal, ["met"] = met };
    private static JsonObject Figures(int column, params JsonObject[] figures) => new() { ["column"] = column, ["figures"] = new JsonArray([.. figures.Select(f => (JsonNode)f)]) };
}
