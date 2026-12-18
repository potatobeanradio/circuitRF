// Phase 4, output (DOH-10): the chain's segments in the evaluated network, the arrangement, Cshunt and the baseband network,
// bias lines, baseband impedance, the search with its spread, the combining node it gives, and wire and feed temperature
// through the temperature host call (X9). Every number comes from src/Doherty; this file lays it out.
using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using CircuitRF.Doherty;

namespace CircuitRF.Doherty.Plugin;

internal sealed record Phase4(
    OutputSpec Spec, OutputDesign Design, Grid Grid, string Source, double WorstEff, double WorstPeakDb, double WorstAvg,
    BasebandReport[] Baseband, (double Total, double Resonant)[] ShuntL, IReadOnlyList<ArrayCurrent> Currents, double SpacingHz,
    List<string> Notes, string? RoomProblem, string LeadSource);

internal static class Networks
{
    private static string F(double v, string fmt) => v.ToString(fmt, CultureInfo.InvariantCulture);
    private static readonly string[] ArrNames = ["series wires only", "series and shunt wires", "shunt wires and Cmatch"];
    private static Arrangement ArrOf(string s) => s switch
    {
        "series wires only" => Arrangement.SeriesWires,
        "shunt wires and Cmatch" => Arrangement.ShuntWiresAndCmatch,
        _ => Arrangement.ShuntWires,
    };

    // §8.10's leads: the estimate of each type, and for the two types solved in 3D the estimate corrected by the factors
    // package-library.md states (L read 15 % / 49 % low, C 17 % / 28 % low).
    private static readonly Dictionary<string, (double L, double C, bool Corrected)> Leads = new(StringComparer.OrdinalIgnoreCase)
    {
        ["CER-780S-4"] = (0.289e-9 / 0.85, 2.248e-12 / 0.83, true), ["CER-780S-4-2"] = (0.289e-9 / 0.85, 2.248e-12 / 0.83, true),
        ["TO-248-4"] = (0.167e-9 / 0.51, 0.507e-12 / 0.72, true), ["TO-248-4-2"] = (0.167e-9 / 0.51, 0.507e-12 / 0.72, true),
        ["OM-1230-4"] = (0.093e-9, 0.996e-12, false), ["CER-1230S-4"] = (0.129e-9, 5.235e-12, false),
    };

    /// <summary>The cache: the quick start's point, by the spec's shape.</summary>
    private static string? _quickKey;
    private static double[]? _quickX;
    private static string? _heatKey;
    private static JsonObject? _heatReply;

    public static double Spacing(Inputs inp) => inp.BandRanges.Max(b => b.High) - inp.BandRanges.Min(b => b.Low);

    public static (OutputSpec Spec, string? Room, string Lead) Spec(Inputs inp, Heavy h, string? arrangement = null)
    {
        var proc = h.Process;
        var arr = ArrOf(arrangement ?? inp.Arrangement);
        string? room = arr switch
        {
            Arrangement.ShuntWires or Arrangement.ShuntWiresAndCmatch when inp.Room == "none" => "no room for Cshunt between die and lead",
            Arrangement.ShuntWiresAndCmatch when inp.Room == "Cshunt only" => "no room for Cmatch between die and lead",
            _ => null,
        };
        double mainMm = h.First.MainMm, alpha = Architecture.AlphaOf(inp.Architecture);
        double Row(string path, string segment, double fallback)
            => inp.Chain.FirstOrDefault(r => r.Path == path && r.Segment.Equals(segment, StringComparison.OrdinalIgnoreCase) && r.State != "absent") is { } r ? r.Value * 1e-9 : fallback;
        double leadL, leadC = 0; string leadSource;
        if (Leads.TryGetValue(inp.Package.Trim(), out var pk))
        {
            leadL = pk.L; leadC = pk.C;
            leadSource = $"{inp.Package.Trim()} lead {F(pk.L * 1e9, "0.00")} nH, {F(pk.C * 1e12, "0.00")} pF" + (pk.Corrected ? ", 3D-corrected" : ", estimate, reads low");
        }
        else
        {
            leadL = Row("main", "Lead", 0.05e-9);
            leadSource = $"lead {F(leadL * 1e9, "0.00")} nH from the chain" + (inp.Package.Trim().Length > 0 ? $"; {inp.Package.Trim()}: no lead values here" : "");
        }
        var bias = new BiasFeed
        {
            On = inp.BiasLines > 0, Lines = Math.Max(1, inp.BiasLines), Z0 = inp.BiasZ, RfC = inp.BiasC, RfL = inp.BiasCL > 0 ? inp.BiasCL : double.NaN,
            Baseband = inp.BbCaps,
        };
        PathTemplate T(string path, double mm, bool bb, double deg) => new()
        {
            Arrangement = arr, SeriesLmm = Row(path, "Wires", 3e-9 / mm) * mm, LeadL = leadL, LeadC = leadC,
            Cshunt = inp.Cshunt, CshuntFree = inp.CshuntFree,
            Decoupling = new Decoupling { On = bb, C = inp.DecC, SelfL = inp.DecSelf, OwnR = inp.DecOwnR, AddedR = inp.DecR, AddedL = inp.DecL },
            Bias = bias with { Degrees = deg }, BiasFree = inp.BiasFree, Lines = path == "main" ? 1 : 2,
        };
        var fs = inp.BandRanges.SelectMany(b => new[] { b.Low, 0.5 * (b.Low + b.High), b.High }).Distinct().OrderBy(f => f).ToArray();
        var spec = new OutputSpec
        {
            Low = inp.BandRanges.Min(b => b.Low), High = inp.BandRanges.Max(b => b.High), Frequencies = fs,
            OboDb = inp.OboDb, Vdd = proc.Supply, Knee = proc.Knee, MainMm = mainMm, AmpsPerMm = proc.FundamentalPerMm,
            CdsPerMm = proc.CdsPfPerMm * 1e-12, Alpha = alpha,
            Main = T("main", mainMm, inp.BbMain, inp.BiasMain), Peaking = T("peaking", alpha * mainMm, inp.BbPeak, inp.BiasPeak),
            Common = new string('L', Math.Max(1, inp.Sections)), GainSpreadDb = inp.LimGain, AmPmDeg = inp.LimPm, CdsSpread = inp.SpreadCds / 100,
            MaxRfShare = inp.RfLimit / 100,
        };
        return (spec, room, leadSource);
    }

    private static string Shape(OutputSpec s) => string.Join("|", OutputOptimizer.Names(s));

    public static Phase4 Compute(Inputs inp, Heavy h, JsonNode? state)
    {
        var (spec, room, lead) = Spec(inp, h);
        string shape = Shape(spec), source;
        double[] x;
        if (state?["p4"] is JsonObject p4 && (string?)p4["shape"] == shape && p4["x"] is JsonArray xa)
        {
            x = [.. xa.Select(n => (double)n!)];
            source = $"optimized, {(string?)p4["arr"]}: starts {(string?)p4["spread"]}";
        }
        else
        {
            // a quick start until Optimize is pressed; locked values (Cshunt, bias lengths) apply without a new search
            if (_quickKey != shape + inp.HeavyKey() || _quickX is null)
            {
                _quickX = OutputOptimizer.Evolve(spec with { MaxRfShare = 0, GainSpreadDb = 0, AmPmDeg = 0, CdsSpread = 0 }, 30, 100, 0);
                _quickKey = shape + inp.HeavyKey();
            }
            x = _quickX;
            source = state?["p4"] is JsonObject ? "quick start: the setup changed, Optimize again" : "quick start, not optimized";
        }
        var d = OutputOptimizer.Build(spec, x);
        var fs = inp.BandRanges.SelectMany(b => Evaluator.Linspace(b.Low, b.High, 5)).ToArray();
        var (worst, pk, _, g) = OutputOptimizer.Judge(d, fs, true);
        double target = d.SpecifiedPeak / TwoWay.Lambda(inp.OboDb), avg = double.PositiveInfinity;
        var signal = inp.Distribution;
        for (int fi = 0; fi < g.Nf; fi++) avg = Math.Min(avg, g.AverageEfficiency(fi, target, signal).Efficiency);
        var currents = WireHeat.Currents(d, g, signal, target);
        var bb = new[] { d.Main, d.Peaking }.Select(p =>
        {
            double ish = currents.FirstOrDefault(c => c.Array == $"{p.Name} shunt")?.AverageRf ?? 0;
            return Baseband.Report(p, d.Centre, 1e6, Math.Max(1.3e9, 2.5 * Spacing(inp)), 6000, 1.0, 0, ish, target, avg);
        }).ToArray();
        var sl = new[] { d.Main, d.Peaking }.Select(p => p.ShuntInductance(d.Centre, d.Centre)).ToArray();
        var notes = new List<string>();
        if (d.Main.Bias.RfCapWarning(d.Centre, spec.Low, spec.High) is { } w) notes.Add(w);
        return new Phase4(spec, d, g, source, worst, pk, avg, bb, sl, currents, Spacing(inp), notes, room, lead);
    }

    /// <summary>The buttons: Optimize the picked arrangement; Compare runs every arrangement the room allows.</summary>
    public static JsonObject? Act(string action, Inputs inp, Heavy h, JsonArray messages)
    {
        if (action is not ("optimize" or "compareArr")) return null;
        var kept = new JsonObject();
        var picked = Spec(inp, h);
        if (action == "optimize")
        {
            var r = OutputOptimizer.Search(picked.Spec, inp.Starts, 60, 300);
            kept["p4"] = new JsonObject
            {
                ["shape"] = Shape(picked.Spec), ["x"] = new JsonArray([.. r.Best.X.Select(v => (JsonNode)JsonValue.Create(v))]),
                ["spread"] = r.Spread, ["arr"] = inp.Arrangement,
            };
            messages.Add(Designer.Msg("info", $"Searched {inp.Starts} starts: worst η {F(100 * r.Best.WorstEfficiency, "0")} %, {r.Succeeded} within a point."));
            return kept;
        }
        var rows = new JsonArray();
        double mine = double.NaN, bestOther = double.NegativeInfinity; string bestName = "";
        foreach (var name in ArrNames)
        {
            var (spec, room, _) = Spec(inp, h, name);
            if (room is not null) { rows.Add(new JsonArray(name, "—", "—", "—", "—", room)); continue; }
            var r = OutputOptimizer.Search(spec, inp.Starts, 60, 300);
            var b = r.Best;
            rows.Add(new JsonArray(name, F(100 * b.WorstEfficiency, "0"), F(b.WorstPeakDb, "0.0"), F(100 * b.AverageEfficiency, "0"),
                $"{r.Succeeded} of {r.Starts.Count}", r.Spread));
            if (name == inp.Arrangement) mine = b.WorstEfficiency;
            else if (b.WorstEfficiency > bestOther) { bestOther = b.WorstEfficiency; bestName = name; }
        }
        kept["p4arr"] = rows;
        if (double.IsFinite(mine) && bestOther > mine + 0.02)
            kept["p4arrNote"] = $"{bestName} would give {F(100 * (bestOther - mine), "0")} points more at {F(inp.OboDb, "0.#")} dB.";
        else kept["p4arrNote"] = "";
        return kept;
    }

    public static void Readouts(Inputs inp, Phase4 p, JsonNode? state, JsonObject r)
    {
        var d = p.Design;
        var paths = new[] { d.Main, d.Peaking };
        var off = paths.Where(q => q.HasShunt && !q.Decoupling.On).Select(q => q.Name).ToList();
        if (off.Count > 0)
        {
            var b = p.Baseband[paths[0].Decoupling.On ? 1 : 0];
            if (b.Peaks.FirstOrDefault() is { } first)
                p.Notes.Add($"{string.Join(", ", off)}: with shunt wires and no baseband network, Cshunt and the bias lines resonate at {F(first.Frequency / 1e6, "0")} MHz.");
        }
        if (state?["p4arrNote"] is JsonValue an && ((string?)an ?? "").Length > 0) p.Notes.Add((string)an!);
        var info = new List<string> { p.Source, p.LeadSource };
        if (p.RoomProblem is { } room) info.Add($"{inp.Arrangement}: {room}.");
        foreach (var (path, (tot, res)) in new[] { ("Main", p.ShuntL[0]), ("Peaking", p.ShuntL[1]) })
            info.Add(double.IsFinite(tot) ? $"{path}: shunt L {F(tot * 1e9, "0.00")} nH, resonant {F(res * 1e9, "0.00")} nH (×{F(tot / res, "0.00")})" : $"{path}: no shunt L");
        var n = d.NodeLoad(d.Centre);
        info.Add($"Node {Designer.Z(n)} Ω at {F(d.Centre / 1e6, "0")} MHz");
        if (inp.BiasCL <= 0 && inp.BiasLines > 0) info.Add($"RF cap {F(inp.BiasC * 1e12, "0.#")} pF needs {F(Decoupling.SelfLFromResonance(inp.BiasC, d.Centre) * 1e9, "0.000")} nH");
        info.AddRange(p.Notes);
        r["netInfo"] = string.Join("\n", info);

        if (state?["p4arr"] is JsonArray rows)
            r["arrTable"] = new JsonObject
            {
                ["columns"] = Designer.Strings(["Arrangement", $"η@{F(inp.OboDb, "0.#")} dB %", "Peak dB", "Avg η %", "Succeeded", "Starts"]),
                ["units"] = Designer.Strings(["", "", "", "", "", ""]), ["rows"] = rows.DeepClone(),
            };
        else r["arrTable"] = Designer.Table(["Arrangement", "η %", "Peak dB", "Avg η %", "Succeeded", "Starts"], ["", "", "", "", "", ""], []);

        var bbRows = new List<string[]>();
        for (int k = 0; k < 2; k++)
        {
            var b = p.Baseband[k]; var path = paths[k];
            bool on = path.HasShunt && path.Decoupling.On;
            string upTo = double.IsInfinity(b.BelowLimitUpTo) ? "all" : F(b.BelowLimitUpTo / 1e6, "0");
            bool short_ = b.BelowLimitUpTo < p.SpacingHz;
            bbRows.Add([path.Name, upTo + (short_ ? (on ? " ✗" : " (note)") : " ✓"), b.FirstAboveLimit is { } f ? $"{F(f.Frequency / 1e6, "0")} MHz, {F(f.Ohms, "0.#")} Ω" : "none",
                on ? F(100 * b.RfShare, "0") + (100 * b.RfShare > inp.RfLimit ? " ✗" : "") : "—", on ? F(b.CostPoints, "0.0") : "—"]);
        }
        r["bbTable"] = Designer.Table(["Device", $"< 1 Ω to (MHz), need {F(p.SpacingHz / 1e6, "0")}", "First peak", "RF in 10 nF branch %", "Costs (points)"], ["", "", "", "", ""], [.. bbRows]);
    }

    /// <summary>Wire arrays and the drain feed at average power (or CW at peak), through the temperature host call.</summary>
    public static JsonObject Heat(Inputs inp, Phase4 p, JsonNode? id, List<string> worst)
    {
        bool cw = inp.TempAt == "CW peak";
        var wires = new JsonArray();
        var rows = new List<(string Name, int Count, double Mil, double Mm, ArrayCurrent C, bool Shunt)>();
        foreach (var (array, count, mil, mm) in inp.Wires)
        {
            var c = p.Currents.FirstOrDefault(q => q.Array == array);
            if (c is null) continue;
            bool shunt = array.EndsWith("shunt", StringComparison.Ordinal);
            rows.Add((array, count, mil, mm, c, shunt));
            foreach (int n in new[] { count, (int)Math.Ceiling(count * 1.5), 2 * count })
                wires.Add(new JsonObject
                {
                    ["name"] = $"{array}#{n}", ["diameter"] = mil * 25.4e-6, ["length"] = mm * 1e-3, ["count"] = (double)n, ["material"] = "Gold",
                    ["startC"] = 150.0, ["endC"] = 110.0, ["dc"] = cw ? c.PeakDc : c.AverageDc,
                    ["rf"] = new JsonArray(new JsonObject { ["freq"] = c.Frequency, ["peak"] = cw ? c.PeakRf : c.AverageRf }),
                });
        }
        // the drain feed: its DC, and the RF where the shorted line carries most, V/(Z0 sin θ), per line
        var traces = new JsonArray();
        int lines = Math.Max(1, inp.BiasLines);
        foreach (var (path, k, deg) in new[] { ("main", 0, inp.BiasMain), ("peaking", 1, inp.BiasPeak) })
        {
            var series = p.Currents.FirstOrDefault(q => q.Array == $"{path} series");
            if (series is null || inp.BiasLines == 0) continue;
            double v = p.Grid.Voltage[p.Grid.Index(p.Grid.Nf / 2, p.Grid.Nx - 1) * p.Grid.Nd + k].Magnitude;
            double rf = v / (inp.BiasZ * Math.Max(Math.Sin(deg * Math.PI / 180), 0.2)) * (cw ? 1 : series.AverageRf / Math.Max(series.PeakRf, 1e-12));
            traces.Add(new JsonObject
            {
                ["name"] = $"{path} feed", ["width"] = inp.FeedW, ["k"] = 0.6, ["baseC"] = 85.0,
                ["substrate"] = new JsonObject { ["h"] = 0.5e-3, ["t"] = 35e-6, ["er"] = 3.5, ["sigma"] = 5.8e7 },
                ["dc"] = (cw ? series.PeakDc : series.AverageDc) / lines,
                ["rf"] = new JsonArray(new JsonObject { ["freq"] = p.Design.Centre, ["peak"] = rf }),
            });
        }
        string key = wires.ToJsonString() + traces.ToJsonString();
        JsonObject? reply = _heatKey == key ? _heatReply : null;
        if (reply is null)
        try { reply = Designer.Host?.Invoke(id, new JsonObject { ["call"] = "temperature", ["wires"] = wires, ["traces"] = traces }); }
        catch (InvalidOperationException) { }
        if (reply is not null) { _heatKey = key; _heatReply = reply; }
        double? T(string name, string list) => reply?[list] is JsonArray a
            ? a.OfType<JsonObject>().FirstOrDefault(o => (string?)o["name"] == name)?["tempC"] is JsonValue t && t.TryGetValue<double>(out double v) ? v : null
            : null;
        string Cell(double? t, double limit) => t is { } v ? F(v, "0") + (v > limit ? " ✗" : "") : reply is null ? "no host" : "runaway ✗";
        var outRows = new List<string[]>();
        foreach (var w in rows)
        {
            double? t = T($"{w.Name}#{w.Count}", "wires");
            string cure = "";
            if (t is null or > 0 && (t ?? double.PositiveInfinity) > inp.WireLimit)
            {
                int? ok = new[] { (int)Math.Ceiling(w.Count * 1.5), 2 * w.Count }.Cast<int?>().FirstOrDefault(n => T($"{w.Name}#{n}", "wires") is { } v && v <= inp.WireLimit);
                cure = ok is { } m ? $"{m} wires" : w.Shunt ? "thicker or more wires" : "more, thicker or shorter wires";
                worst.Add($"{w.Name} {Cell(t, inp.WireLimit)} °C");
            }
            outRows.Add([w.Name, $"{w.Count} × {F(w.Mil, "0.#")} mil × {F(w.Mm, "0.#")} mm", F(cw ? w.C.PeakRf : w.C.AverageRf, "0.0"), F(cw ? w.C.PeakDc : w.C.AverageDc, "0.0"), Cell(t, inp.WireLimit), cure]);
        }
        foreach (var tr in traces.OfType<JsonObject>())
        {
            string name = (string)tr["name"]!;
            double? t = T(name, "traces");
            double limit = 85 + inp.TraceRise;
            if ((t ?? double.PositiveInfinity) > limit) worst.Add($"{name} {Cell(t, limit)} °C");
            outRows.Add([name, $"{lines} × {F(inp.FeedW * 1e3, "0.##")} mm", F((double)tr["rf"]![0]!["peak"]!, "0.0"), F((double)tr["dc"]!, "0.0"), Cell(t, limit),
                (t ?? double.PositiveInfinity) > limit ? "wider trace, or a feed in parallel" : ""]);
        }
        return Designer.Table(["Array", "Is", cw ? "RF A, CW peak" : "RF A, average", "DC A", "°C", "Cure"], ["", "", "", "", "", ""], [.. outRows]);
    }

    /// <summary>Second and third harmonic impedance at each current generator, from the network alone, at the band's edges
    /// and centre (§8.4, phase 4). Their cost needs HB (phase 5).</summary>
    public static JsonObject Harmonics(Phase4 p)
    {
        var net = p.Design.Network();
        var rows = new List<string[]>();
        foreach (double f in new[] { p.Spec.Low, p.Design.Centre, p.Spec.High })
            foreach (int n in new[] { 2, 3 })
            {
                var pt = net.At(n * f);
                rows.Add([$"{F(f / 1e6, "0")} MHz × {n}", Designer.Z(pt.Z[0, 0]), Designer.Z(pt.Z[1, 1])]);
            }
        return Designer.Table(["At", "Main Ω", "Peaking Ω"], ["", "", ""], [.. rows]);
    }

    public static void Views(Inputs inp, Heavy h, Phase4 p, JsonObject views, List<double> payload)
    {
        var fs = p.Baseband[0].Frequencies;
        var d = new PlotData(payload).Axis("freq", "Hz", fs)
            .Real("Main", ["freq"], p.Baseband[0].Ohms, "Ω").Real("Peaking", ["freq"], p.Baseband[1].Ohms, "Ω");
        var markers = new JsonArray();
        foreach (var (name, b) in new[] { ("Main", p.Baseband[0]), ("Peaking", p.Baseband[1]) })
            foreach (var pk in b.Peaks.Where(q => q.Ohms > 1).Take(3)) markers.Add(new JsonObject { ["trace"] = name, ["x"] = pk.Frequency });
        views["baseband"] = d.View(new JsonObject
        {
            ["title"] = "|Z| at the generators; marked: resonances", ["x"] = new JsonObject { ["label"] = "Frequency" }, ["freqUnit"] = "MHz",
            ["y"] = new JsonObject { ["label"] = "|Z| (dB re 1 Ω)", ["min"] = -40, ["max"] = 60 },
            ["traces"] = new JsonArray(new JsonObject { ["cube"] = "Main", ["label"] = "main", ["y"] = "db20" }, new JsonObject { ["cube"] = "Peaking", ["label"] = "peaking", ["y"] = "db20" }),
            ["markers"] = markers,
            ["lines"] = new JsonArray(new JsonObject { ["y"] = 0.0, ["side"] = "above", ["xStart"] = fs[0], ["xEnd"] = p.SpacingHz }),
        });
        // R-doh10-5: the node the network gives, over the band, beside phase 2's
        if (views["node"] is JsonObject node && node["data"]?["cubes"] is JsonObject cubes && node["plot"]?["traces"] is JsonArray traces)
        {
            var g = h.Arch.Grid;
            double rt = Math.Max(h.Arch.NodeTarget.Real, 1e-9);
            var extra = new PlotData(payload).Cx("Phase4", ["freq"], [.. g.Frequencies.Select(f => { var z = p.Design.NodeLoad(f); return (z - rt) / (z + rt); })]);
            var ev = extra.View(new JsonObject());
            cubes["Phase4"] = ev["data"]!["cubes"]!["Phase4"]!.DeepClone();
            traces.Add(new JsonObject { ["cube"] = "Phase4", ["label"] = "phase 4" });
        }
    }
}
