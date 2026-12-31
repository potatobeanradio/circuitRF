// A two-stage design in one laminate module (LGA): Design module sizes every chip, line and bond wire of it and tunes them on the transistor's model;
// Place then writes the module those values make (DohertyModule), and the review, the report and the DPD run work on that.
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CircuitRF.Doherty;

namespace CircuitRF.Doherty.Plugin;

internal static partial class ModuleStep
{
    private static string F(double v, string fmt) => v.ToString(fmt, CultureInfo.InvariantCulture);

    /// <summary>Whether this design is a module of the kind this step makes: a laminate, a driver, and fitted models.</summary>
    public static bool Can(Inputs inp) => Laminate.Is(inp.Package) && inp.Stages.Contains("driver", StringComparison.Ordinal);

    /// <summary>Whether it has been designed, so that Place writes it whole.</summary>
    public static bool On(Inputs inp) => Can(inp) && inp.ModuleParts.Count > 0;

    /// <summary>One unit of a value as the panel's table shows it: pF, nH, Ω and mm.</summary>
    private static double Unit(string name) => DohertyModule.Values.First(v => v.Name == name).Unit switch { "F" => 1e-12, "H" => 1e-9, "m" => 1e-3, _ => 1 };

    /// <summary>The laminate the module is drawn on, as its technology says it.</summary>
    internal static ModuleBoard Board(JsonObject t)
    {
        var keys = (t["layers"] as JsonArray ?? []).OfType<JsonObject>().GroupBy(l => (string?)l["name"] ?? "").ToDictionary(g => g.Key, g => new[] { (int)g.First()["layer"]!, (int?)g.First()["datatype"] ?? 0 });
        int[]? Key(JsonNode? names) => (names as JsonArray ?? []).Select(n => (string?)n).Where(n => n is not null && keys.ContainsKey(n)).Select(n => keys[n!]).FirstOrDefault();
        var stack = (t["stackup"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        List<int> metal = [.. Enumerable.Range(0, stack.Count).Where(i => (string?)stack[i]["kind"] == "conductor")];
        if (metal.Count < 4 || (bool?)stack[metal[1]]["isGround"] != true) throw new ArgumentException("The module needs a laminate of four metals or more, the second a ground (PCB technology).");
        double Between(int a, int b) => stack.Skip(a).Take(b - a).Where(l => (string?)l["kind"] != "via").Sum(l => (double?)l["thickness"] ?? 0);
        int[][] Vias(bool bar) => [.. stack.Where(l => (string?)l["kind"] == "via" && ((string?)l["name"] ?? "").StartsWith("Bar", StringComparison.OrdinalIgnoreCase) == bar).Select(l => Key(l["layers"])).OfType<int[]>()];
        return new([.. metal.Select(i => ((string?)stack[i]["name"] ?? "", Key(stack[i]["layers"]) ?? throw new ArgumentException($"{(string?)stack[i]["name"]} has no drawing layer.")))],
            Vias(false), Vias(true), Key(t["outline"]), Between(metal[0], metal[1]), Between(metal[0], metal[^1]), Between(metal[1], metal.Last(i => (bool?)stack[i]["isGround"] == true)),
            (double?)stack[metal[metal.Count / 2]]["thickness"] ?? 18e-6, Between(metal[1] + 1, metal.Last(i => (bool?)stack[i]["isGround"] == true)));
    }

    /// <summary>The laminate from its ground pad up: how thick each layer is, m, and whether it is metal.</summary>
    internal static (double Thick, bool Metal)[] Layers(JsonObject t)
    {
        var stack = (t["stackup"] as JsonArray ?? []).OfType<JsonObject>().Where(l => (string?)l["kind"] is "conductor" or "dielectric" && (double?)l["thickness"] > 0).ToList();
        int top = stack.FindIndex(l => (string?)l["kind"] == "conductor"), last = stack.FindLastIndex(l => (string?)l["kind"] == "conductor");
        return [.. stack[top..(last + 1)].Select(l => ((double)l["thickness"]!, (string?)l["kind"] == "conductor")).Reverse()];
    }

    /// <summary>The two final devices and what the search calls their second harmonic capacitors.</summary>
    private static readonly (string Device, string Part)[] Devices = [("main", "C2m"), ("peaking", "C2p")];

    /// <summary>The module as designed; <paramref name="set"/> in place of the panel's values while one is searched for.</summary>
    public static ModuleSpec Spec(Inputs inp, PlaceSpec place, IReadOnlyDictionary<string, double>? set = null, string? staging = null)
    {
        if (place.Models is not { Count: 2 } models) throw new ArgumentException("The module needs a fitted transistor model (.cmodel) for the main and the peaking device.");
        if (inp.PcbTechnology is not { } tech) throw new ArgumentException("The module needs its laminate: pick it as the PCB technology.");
        if (PinoutStep.Refusal(inp) is { } pinWhy) throw new ArgumentException("Pinout: " + pinWhy);
        var die = DieTechnology.Of(inp, staging);
        double mm = Math.Max(0.25, Math.Round((inp.DrvMm > 0 ? inp.DrvMm : 1.25) * 4) / 4), vgs = inp.DrvVgs != 0 ? inp.DrvVgs : models[0].Vgs;
        return new ModuleSpec
        {
            Place = place, Driver = new PlacedModel(models[0].File, (int)Math.Round(mm * 4), vgs, inp.GateRMm / mm), Vdd = inp.MainVdd, Board = Board(tech), Layers = die.Layers, DieTop = die.Top,
            Drive = 1e-3 * Math.Pow(10, inp.ModuleDrive / 10), DieMmPerMm = inp.DieMmPerMm, DieDepth = inp.DieDepth, PadTempC = inp.PadTempC,
            Gate2f0 = [.. Devices.Select(q => inp.Second(q.Device) is { } r
                ? new ModuleTrap(set?.TryGetValue(q.Part, out double c) == true ? c : r.C, r.At, r.Count, inp.CapMm * 1e-6) : null)],
            Pins = inp.ModulePins, Low = inp.ModuleLow, Set = Lowest(set ?? inp.ModuleParts.ToDictionary(q => q.Part, q => q.Value * Unit(q.Part)), inp.ModuleLow),
        };
    }

    /// <summary>The loops at the lowest the module has where that is asked for, whatever height is typed.</summary>
    private static IReadOnlyDictionary<string, double> Lowest(IReadOnlyDictionary<string, double> set, bool low) =>
        !low ? set : new Dictionary<string, double>(set) { ["Hg"] = DohertyModule.Values.First(q => q.Name == "Hg").Low, ["Hd"] = DohertyModule.Values.First(q => q.Name == "Hd").Low };

    /// <summary>A die's idle current at a gate voltage, A: the main's (0) or the peaking one's (1).</summary>
    public static double Quiescent(Inputs inp, JsonNode? id, IReadOnlyList<PlacedCell> cells, int k, double vdd, double vgs, JsonArray messages)
    {
        if (cells.FirstOrDefault(c => c.Role == "die" && c.Name.EndsWith(k == 0 ? "_main" : "_peak", StringComparison.Ordinal)) is not { } die) return double.NaN;
        string N(double v) => v.ToString("R", CultureInfo.InvariantCulture);
        string cnl = new DieTemperatures(inp.DieC[0], inp.DieC[1], inp.DieC[2]).Put($"{die.Cnl}temp={N(inp.DieTempC)}\nVdc:VG g 0 Vdc={N(vgs)}\nVdc:VD sup 0 Vdc={N(vdd)}\nIProbe:IDQ sup d\n{die.Name}:XD g d\nanalysis DC1 type=dc\nmeasure Idq = DC1.I(\"IDQ\")\n");
        return TuneStep.Run(inp, id, cnl, $"doherty-module-idle-{k}", messages) is { } npy && npy.Has("Idq") ? npy.Reals("Idq").Values[0] : double.NaN;
    }

    /// <summary>The module's cells, for Place and for every bench that is run on it.</summary>
    public static IReadOnlyList<PlacedCell> Cells(Inputs inp, PlaceSpec place, string? staging = null) => DohertyModule.Cells(Spec(inp, place, null, staging));

    /// <summary>Each supply's and gate's way through the laminate: its pin's number and net, the metal, its size and what it has in series.</summary>
    internal static string[][] Ways(Inputs inp, PlaceSpec place)
    {
        var s = Spec(inp, place);
        return [.. DohertyModule.Ways(s).Select(w => (w, pin: s.Pin(w.Pin))).OrderBy(q => q.pin.Number).Select(q => (string[])[$"{q.pin.Number}", q.w.Pin, s.Board.Bias, F(q.w.Wide, "0.00"), F(q.w.Length, "0.0"), F(q.w.Ohms(s.Board) * 1e3, "0.0"), F(q.w.Henries(s.Board) * 1e9, "0.00")])];
    }

    /// <summary>The drawing layers of one metal, or of the vias and bars that leave it downward, by name, with the outline.</summary>
    internal static string LayersOf(Inputs inp, int metal, bool vias)
    {
        var s = Board(inp.PcbTechnology!);
        var name = (inp.PcbTechnology!["layers"] as JsonArray ?? []).OfType<JsonObject>().ToDictionary(l => ((int)l["layer"]!, (int?)l["datatype"] ?? 0), l => (string?)l["name"] ?? "");
        IEnumerable<int[]?> keys = vias ? [metal < s.Levels.Count ? s.Levels[metal] : null, metal < s.Bars.Count ? s.Bars[metal] : null, s.Edge] : [s.Metals[metal].Layer, s.Edge];
        return string.Join(",", keys.OfType<int[]>().Select(k => name.GetValueOrDefault((k[0], k[1]), "")).Where(n => n.Length > 0));
    }

    /// <summary>Every part of the module, what it is and its value with its unit.</summary>
    internal static string[][] Parts(Inputs inp, ModuleSpec? spec = null) => [.. DohertyModule.Values.Select(v => (string[])[v.Name, v.What,
        $"{F(inp.ModuleParts.FirstOrDefault(q => q.Part == v.Name) is { Part: not null } own ? own.Value : v.Start / Unit(v.Name), "0.###")} {v.Unit switch { "F" => "pF", "H" => "nH", "m" => "mm", _ => "Ω" }}"]),
        .. Devices.Select((q, k) => (q.Part, At: inp.Second(q.Device), q.Device, Made: spec is null ? null : DohertyModule.Trap(spec, k + 1))).Where(q => q.At is not null).Select(q => (string[])[q.Part, $"{Designer.Cap(q.Device)} gate, 2nd harmonic C",
            q.Made is { } t ? $"{F(t.C * 1e12, "0.##")} pF, {t.Wires} G3 wires, {F(t.F / (spec!.Place.Problem.Centre * 2), "0.00")} × 2f0" : q.At!.Value.C > 0 ? $"{F(q.At.Value.C * 1e12, "0.##")} pF" : $"at {F(q.At.Value.At, "0.00")} × 2f0"])];

    /// <summary>The page's table; empty where this design is no module.</summary>
    public static void Readouts(Inputs inp, JsonObject ro) => ro["moduleTable"] = !On(inp) ? Designer.Table([""], [""], []) : Designer.Table(["Part", "", "Value"], ["", "", ""], [.. Parts(inp)]);

    // ── the button ──────────────────────────────────────────────────────────────

    /// <summary>What the search moves: the final stage's parts first, then the driver's with them. Resistors, blocking capacitors and wires stay.</summary>
    private static readonly string[] Finals = ["Cin", "La", "Lb", "Cwp", "Chm", "Llp", "Clp", "Cgm", "Lgm", "Cgp", "Lgp", "Lfm", "Lfp", "Wl", "Ll", "Wo", "Lo", "Co"], Gates = ["Vgm", "Vgp"], Drivers = ["Cid", "Lid", "Lfd", "Cdd"], Lines = ["Wl", "Ll", "Wo", "Lo"];

    /// <summary>What the one-tone peak is asked to be over the signal's own, dB. DPD in three iterations does not reach the last tenths, where a decibel of drive gives
    /// a fifth of one of output: a line-up with 0.17 dB over its signal's peak corrected to −52 dBc, the same one with 0.55 dB, its signal's crest held lower, to −55.</summary>
    internal const double PeakOver = 0.5;

    /// <summary>A run's shortfall, one number to each thing asked: efficiency at the average and 3 and 6 dB above it, the peak power, the gain, how
    /// far the gain moves over drive and falls to small signal, and how flat the output gets against the drive on the way up: where it rises half a decibel a decibel DPD no longer corrects. Zero where it is met, about one where it is as far off as would be noticed.</summary>
    internal static double[] Short(double[] p, double[] dc, double[] gain, double average, double peak, double wanted)
    {
        int top = Array.IndexOf(p, p.Max());
        double Db(double w) => 10 * Math.Log10(w);
        double At(double[] v, double w) => w < p[top] ? TuneStep.AtPower(p[..(top + 1)], v[..(top + 1)], w) : v[top];
        double Eff(double db) => average * Math.Pow(10, db / 10) is var w && w < p[top] ? w / At(dc, w) : p[top] / dc[top] - 0.1 * (Db(w) - Db(p[top]));
        double at = At(gain, average);
        return [.. new[] { (0.0, 0.62, 0.02), (3.2, 0.63, 0.03), (6.2, 0.63, 0.03) }.Select(e => Math.Max(0, e.Item2 - Eff(e.Item1)) / e.Item3), Math.Max(0, Db(peak) + PeakOver - Db(p[top])) / 0.15, Math.Max(0, wanted - at) / 0.5,
            .. new[] { (-4.8, 0.7), (3.2, 0.7), (6.2, 0.8), (8.2, 1.2) }.Select(g => Math.Max(0, Math.Abs(At(gain, average * Math.Pow(10, g.Item1 / 10)) - at) - 0.7) / g.Item2),
            Math.Max(0, 0.9 - Slope(p[..(top + 1)], gain[..(top + 1)], Db(average) - 8, Db(peak) - 3)) / 0.05, Math.Max(0, gain.Max() - gain[0] - 3)];
    }

    /// <summary>The least rise of the output for each decibel of drive between two output powers in dBW; 1 where nothing lies between them.</summary>
    internal static double Slope(double[] p, double[] gain, double from, double to)
    {
        double least = 1;
        for (int i = 1; i < p.Length; i++)
        {
            double a = 10 * Math.Log10(p[i - 1]), b = 10 * Math.Log10(p[i]), drive = b - a - (gain[i] - gain[i - 1]);
            if (a > from && b < to && drive > 0) least = Math.Min(least, (b - a) / drive);
        }
        return least;
    }

    /// <summary>Design module: each value of the module moved a little at a time on the module's own drive-up at the band's edges and centre, the whole step by
    /// damped least squares; the final stage from its splitter first, then a search over its chips from there, which least squares alone leaves in the nearest valley, then the line-up. The values go to the panel, the state gets what they were tuned for.</summary>
    public static JsonObject? Act(Inputs inp, Heavy h, JsonNode? id, JsonNode? state, JsonObject set, JsonArray messages)
    {
        if (Designer.Host is null || Designer.Staging is null) { messages.Add(Designer.Msg("error", "Design module works inside circuitRF.")); return null; }
        if (!Can(inp)) { messages.Add(Designer.Msg("error", "Design module needs an LGA package and Stages: with driver.")); return null; }
        var p4 = Networks.Compute(inp, h, state);
        var place = CircuitStep.Spec(inp, p4, InputStep.Compute(inp, p4, state));
        var x = DohertyModule.Values.ToDictionary(v => v.Name, v => inp.ModuleParts.FirstOrDefault(q => q.Part == v.Name) is { Part: not null } own ? own.Value * Unit(v.Name) : v.Start);
        // the second harmonic's capacitors go along with the rest, from the ones typed or the ones the drawn wires resonate with
        ModuleValue[] all = [.. DohertyModule.Values];
        var seconds = new List<string>();
        for (int k = 0; k < 2; k++)
            if (DohertyModule.Trap(Spec(inp, place, x), k + 1) is { } trap)
            {
                x[Devices[k].Part] = trap.C;
                all = [.. all, new(Devices[k].Part, "", trap.C, 0.3 * trap.C, 3 * trap.C, "F")];
                if (inp.Gate2Free) seconds.Add(Devices[k].Part);
            }
        double average = inp.AveragePower, peak = average * Math.Pow(10, inp.Distribution.PaprDb / 10), low = p4.Spec.Low, high = p4.Spec.High, final = inp.GainGoal > 0 ? inp.GainGoal : 14;
        string name = CircuitStep.Name(inp);
        (double First, double Last) told = (double.NaN, double.NaN);
        // the gates decide how far the gain falls to small signal, which no chip does
        x["Vgm"] = inp.MainVgs;
        x["Vgp"] = inp.PeakVgs;
        all = [.. all, new("Vgm", "", inp.MainVgs, inp.MainVgs - 0.2, inp.MainVgs + 0.2, "V"), new("Vgp", "", inp.PeakVgs, inp.PeakVgs - 0.4, inp.PeakVgs + 0.4, "V")];
        // a chip moves by 5 % a step, a gate by a twentieth of its range
        double Moved(ModuleValue v, double from, double steps) => Math.Clamp(v.Unit == "V" ? from + steps * (v.High - v.Low) / 20 : from * Math.Pow(1.05, steps), v.Low, v.High);
        double Took(ModuleValue v, double from, double to) => v.Unit == "V" ? (to - from) * 20 / (v.High - v.Low) : Math.Log(to / from) / Math.Log(1.05);

        // the lines are drawn: lengths whose artwork has no room are no candidates, unless the ones typed have none either
        bool Drawn(Dictionary<string, double> at) => DohertyModule.Cells(Spec(inp, place, at)).All(c => c.Notes.Count == 0);
        bool drawn = Drawn(x);

        string Bench(Dictionary<string, double> at, bool whole)
        {
            string cell = (whole ? DohertyModule.Product(name) : DohertyModule.Final(name)) + "_driveup";
            string cnl = DohertyModule.Cells(Spec(inp, place, at)).First(c => c.Name == cell).Cnl;
            foreach (var (gate, value) in new[] { ("Vg_main", at["Vgm"]), ("Vg_peak", at["Vgp"]) }) cnl = Regex.Replace(cnl, $@"(?m)^{gate}=\S+", _ => $"{gate}={F(value, "R")}");
            return Regex.Replace(cnl, @"(?m)^analysis (\w+) .*$", m => m.Groups[1].Value switch
            {
                "HB1" => "analysis HB1 type=hb Tone=RFfreq MaxHarm=4 FFTOverSample=4 Tol=1e-6 DriveStepping=IfNecessary",
                "SWD" => "analysis SWD type=parametric_sweep Var=vn Values=\"0.004,0.15,0.275,0.4,0.525,0.65,0.775,0.9,1.025,1.15\" Inner=HB1",
                _ => $"analysis SWF type=parametric_sweep Var=RFfreq Start={F(low, "R")} Stop={F(high, "R")} Step={F((high - low) / 2, "R")} Inner=SWD",
            });
        }
        double[]? Run(Dictionary<string, double> at, bool whole) => Several(Bench(at, whole), 1, whole)[0];
        // what each of the runs in one netlist falls short by; null for one that did not solve
        double[]?[] Several(string cnl, int count, bool whole)
        {
            if (TuneStep.Run(inp, id, cnl, "doherty-module", [], "Design module", partial: true) is not { } npy) return new double[count][];
            double[] p = npy.Reals("Pout_W").Values, dc = npy.Reals("Pdc_W").Values, g = npy.Reals("Gain_dB").Values, d = npy.Has("Pdrv_W") ? npy.Reals("Pdrv_W").Values : new double[p.Length];
            int n = p.Length / 3 / count;
            return [.. Enumerable.Range(0, count).Select(t => p[(3 * n * t)..(3 * n * (t + 1))].Concat(dc[(3 * n * t)..(3 * n * (t + 1))]).Any(v => !double.IsFinite(v)) ? null
                : (double[])[.. Enumerable.Range(3 * t, 3).Select(i => (i * n)..((i + 1) * n)).SelectMany(i => Short(p[i], [.. dc[i].Zip(d[i], (a, b) => a - b)], g[i], average, peak, whole ? final + 15 : final))])];
        }
        // the final stage's chips, from where least squares left them; the lines stay, for they are drawn
        double Search(double from)
        {
            const int Count = 16, Rounds = 24;
            var chips = all.Where(v => Finals.Concat(Gates).Contains(v.Name) && !Lines.Contains(v.Name)).ToArray();
            var start = new Dictionary<string, double>(x);
            var search = new CovarianceSearch(new double[chips.Length], 1.2, Count);
            for (int round = 0; round < Rounds; round++)
            {
                Designer.Say($"Design module, final stage: search {round + 1} of {Rounds}", 0.3 + 0.5 * round / Rounds);
                double[][] ask = search.Ask();
                Dictionary<string, double>[] trials = [.. ask.Select(a => chips.Select((v, k) => (v.Name, At: Moved(v, start[v.Name], a[k]))).ToDictionary(q => q.Name, q => q.At))];
                double[] cost = [.. Several(Together(Bench(x, false), trials), Count, false).Select(q => q?.Sum(v => v * v) ?? 1e4)];
                search.Tell([.. cost.Select((c, i) => c + 0.02 * ask[i].Select((v, k) => Math.Pow(v - Took(chips[k], start[chips[k].Name], trials[i][chips[k].Name]), 2)).Sum())]);
                int best = Array.IndexOf(cost, cost.Min());
                if (cost[best] < from) { from = cost[best]; foreach (var (part, value) in trials[best]) x[part] = value; }
            }
            return from;
        }

        foreach (bool whole in new[] { false, true })
        {
            string[] keys = whole ? Drivers : [.. Finals, .. Gates, .. seconds];
            const int Steps = 5;
            if (Run(x, whole) is not { } r) { messages.Add(Designer.Msg("error", "The module did not simulate at its starting values.")); return null; }
            double cost = r.Sum(v => v * v), damp = 0.03;
            if (!whole) told.First = cost;
            for (int step = 0; step < Steps && cost > 1e-3; step++)
            {
                Designer.Say($"Design module, {(whole ? "driver" : "final stage")}: step {step + 1} of {Steps}", (whole ? 0.8 : 0) + (whole ? 0.2 : 0.3) * step / Steps);
                var j = new double[r.Length, keys.Length];
                for (int k = 0; k < keys.Length; k++)
                {
                    var v = all.First(q => q.Name == keys[k]);
                    int way = Took(v, x[v.Name], Moved(v, x[v.Name], 1)) > 0.99 ? 1 : -1;
                    if (Run(new(x) { [v.Name] = Moved(v, x[v.Name], way) }, whole) is not { } moved) continue;    // it did not solve there: it stays this step
                    for (int i = 0; i < r.Length; i++) j[i, k] = (moved[i] - r[i]) * way;
                }
                bool better = false;
                foreach (double m in new[] { 0.1, 1, 10, 100 }.Select(q => q * damp))
                {
                    double[] d = Step(j, r, m);
                    var to = new Dictionary<string, double>(x);
                    for (int k = 0; k < keys.Length; k++)
                    {
                        var v = all.First(q => q.Name == keys[k]);
                        to[v.Name] = Moved(v, x[v.Name], Math.Clamp(d[k], -8, 8));
                    }
                    // the lines go as far of the step as they can be drawn
                    for (double share = 0.5; drawn && !Drawn(to); share = share > 0.1 ? share / 2 : 0)
                        foreach (string line in Lines) to[line] = x[line] + share * (to[line] - x[line]);
                    if (Run(to, whole) is not { } tried || tried.Sum(v => v * v) is var c && c >= 0.998 * cost) continue;
                    (x, r, cost, damp, better) = (to, tried, c, m, true);
                    break;
                }
                if (!better) break;
            }
            if (!whole) told.Last = cost > 1e-3 ? Search(cost) : cost;
        }
        if (seconds.Count > 0)
        {
            var made = Spec(inp, place, x);
            for (int k = 0; k < 2; k++)
                if (seconds.Contains(Devices[k].Part) && DohertyModule.Trap(made, k + 1) is { } trap && inp.Gate2f0.FindIndex(q => q.Device == Devices[k].Device) is int row and >= 0)
                {
                    inp.Gate2f0[row] = inp.Gate2f0[row] with { C = trap.C, At = Math.Clamp(trap.F / (2 * place.Problem.Centre), 0.5, 2) };
                    messages.Add(Designer.Msg("info", $"{Designer.Cap(Devices[k].Device)} gate, 2nd harmonic: {F(trap.C * 1e12, "0.##")} pF resonant at {F(inp.Gate2f0[row].At, "0.00")} × 2f0."));
                }
            Networks.SetTraps(inp, set);
        }
        set["moduleParts"] = new JsonArray([.. x.Where(q => DohertyModule.Values.Any(v => v.Name == q.Key)).Select(q => (JsonNode)new JsonArray(q.Key, F(q.Value / Unit(q.Key), "0.####")))]);
        (set["mainVgs"], set["peakVgs"]) = ($"{F(x["Vgm"], "0.00")} V", $"{F(x["Vgp"], "0.00")} V");
        messages.Add(Designer.Msg("info", $"Gate voltages: main {F(inp.MainVgs, "0.00")} → {F(x["Vgm"], "0.00")} V, peaking {F(inp.PeakVgs, "0.00")} → {F(x["Vgp"], "0.00")} V."));
        messages.Add(Designer.Msg("info", $"The module's parts are set. What it falls short by went from {F(told.First, "0.#")} to {F(told.Last, "0.#")} in the final stage. Place, then Simulate."));
        return new JsonObject { ["module"] = new JsonObject { ["at"] = F((low + high) / 2, "R"), ["short"] = Math.Round(told.Last, 3) } };
    }

    /// <summary>The damped step (JᵀJ + m·diag) d = −Jᵀr, by elimination.</summary>
    private static double[] Step(double[,] j, double[] r, double m)
    {
        int n = j.GetLength(1);
        var a = new double[n, n + 1];
        for (int p = 0; p < n; p++)
        {
            for (int q = 0; q < n; q++) for (int i = 0; i < r.Length; i++) a[p, q] += j[i, p] * j[i, q];
            for (int i = 0; i < r.Length; i++) a[p, n] -= j[i, p] * r[i];
            a[p, p] += m * (a[p, p] + 1e-3);
        }
        for (int p = 0; p < n; p++)
            for (int q = 0; q < n; q++)
                if (q != p && a[q, p] / a[p, p] is var f) for (int k = p; k <= n; k++) a[q, k] -= f * a[p, k];
        return [.. Enumerable.Range(0, n).Select(p => a[p, n] / a[p, p])];
    }
}
