using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;

namespace CircuitRF.Doherty.Plugin;

// Phase 3, DOH-6: the nonlinear model (§7.3), its scaling by fingers, the level-2 extraction run on a button through the
// simulate host call, and the level-1 / level-2 overlay (D-1). The calculations are the library's (Level2.cs, Benches.cs);
// this file reads the model file, stages the benches, reads their results and lays the numbers out.
internal static class ModelStep
{
    private static string F(double v, string fmt) => v.ToString(fmt, CultureInfo.InvariantCulture);
    private static readonly string[] Names = ["main", "peaking"];

    /// <summary>The extracted laws kept in the document's state, or null; and a stamp that changes with them.</summary>
    public static (Level2Laws[]? Laws, string Stamp, JsonObject? Meta) FromState(JsonNode? state)
    {
        if (state?["level2"] is not JsonObject l2 || l2["main"] is not JsonObject m || l2["peaking"] is not JsonObject p) return (null, "", null);
        try { return ([LawsJson.Read(m), LawsJson.Read(p)], (string?)l2["stamp"] ?? "", l2); }
        catch (Exception e) when (e is FormatException or InvalidOperationException or NullReferenceException or IndexOutOfRangeException) { return (null, "", null); }
    }

    private static ModelInfo? Info(Inputs inp, out string? why)
    {
        why = null;
        if (inp.Model.Length == 0) return null;
        try { return ModelInfo.Read(inp.Model); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or InvalidDataException) { why = e.Message; return null; }
    }

    /// <summary>Fingers per die for each device (§7.3), from the level-1 widths and the dies.</summary>
    private static (int Fingers, int Dies, double Mm)[] Plan(Inputs inp, Heavy h, ModelInfo m)
    {
        var w = h.Dev.Widths;
        int[] dies = [inp.MainDies, inp.PeakDies];
        return [.. Enumerable.Range(0, 2).Select(k =>
        {
            int n = Scaling.Fingers(w[k], dies[k], m.UnitWidthUm, inp.FingerStep);
            return (n, dies[k], Scaling.Periphery(n, dies[k], m.UnitWidthUm));
        })];
    }

    public static void Readouts(Inputs inp, Heavy h, JsonNode? state, JsonObject r)
    {
        var m = Info(inp, out var why);
        var (laws, _, meta) = FromState(state);
        r["modelInfo"] = m is null
            ? (why ?? "No model: devices stay at level 1.") + "\nDevelop on the shipped synthetic 48 V GaN (assumed, §15 q2)."
            : $"{m.Name}: {m.BaseFingers} × {F(m.UnitWidthUm, "0.#")} µm\nLeads, pads {inp.Leads}\nDevelop on the shipped synthetic 48 V GaN (assumed, §15 q2)"
              + (meta is not null && (string?)meta["sha"] is { } sha && sha != m.Sha ? "\nModel changed since extraction" : "");

        var rows = new List<string[]>();
        if (m is not null)
        {
            var plan = Plan(inp, h, m);
            for (int k = 0; k < 2; k++)
            {
                var (n, dies, mm) = plan[k];
                double ropt = h.Process.RoptMm / (n * m.UnitWidthUm / 1000), w0 = 2 * Math.PI * h.Arch.Centre;
                string lead = "—";
                if (m.Rules.ContainsKey("Ld") && Values(m).TryGetValue("Ld", out double ld))
                {
                    double l = inp.Leads switch { "fixed" => ld, "leave out" => 0, _ => ld * Scaling.Factor(m.Rules["Ld"], n, m.BaseFingers) };
                    lead = $"{F(l * 1e12, "0.0")} pH, {F(100 * w0 * l / ropt, "0")} %";
                }
                string note = n > 4 * m.BaseFingers ? $"{F((double)n / m.BaseFingers, "0")}× the model" : "";
                rows.Add([Names[k], F(h.Dev.Widths[k], "0.0"), dies.ToString(CultureInfo.InvariantCulture), n.ToString(CultureInfo.InvariantCulture), F(mm, "0.0"), F(ropt, "0.00"), lead, note]);
            }
        }
        r["scaling"] = Designer.Table(["Device", "Asked", "Dies", "N/die", "Rounded", "Ropt/die", "Ld, ωL/Ropt", "Size"],
            ["", "mm", "", "", "mm", "Ω", "", ""], [.. rows]);

        var lr = new List<string[]>();
        if (laws is not null)
        {
            for (int k = 0; k < 2; k++)
            {
                var l = laws[k];
                var e = l.Effective(l.Swing[0]);
                var off = l.Driven(0.5 * l.Vdd);
                double w = 2 * Math.PI * l.Frequency;
                lr.Add([Names[k], $"{F(l.WidthMm, "0.00")} mm, Vgs {F(l.GateBias, "0.0#")} V", string.Join(" ", l.Loads.Select(z => F(z.Real, "0.#"))),
                    F(e.Cin * 1e12, "0.00"), F(e.Cgd * 1e12, "0.000"), F(e.Cds * 1e12, "0.00"), F((off.Y22 + off.Y12).Imaginary / w * 1e12, "0.00"),
                    F(1e3 * (off.Y22 + off.Y12).Real, "0.00"), F(e.Rin, "0.0")]);
            }
            if (h.Dev.Level2Note is { } note) lr.Add(["", note, "", "", "", "", "", "", ""]);
        }
        r["laws"] = Designer.Table(["Device", "Extracted at", "Loads Ω", "Cin", "Cgd", "Cds", "Cds at Vdd/2 swing", "Goff", "Rin"],
            ["", "", "", "pF/mm", "pF/mm", "pF/mm", "pF/mm", "mS/mm", "Ω·mm"], [.. lr]);
    }

    private static Dictionary<string, double> Values(ModelInfo m) => m.Values;

    /// <summary>The Extract button: stages each device's benches at its scaled size and runs them in circuitRF, then fits.
    /// Returns the state to keep, or null with a message.</summary>
    public static JsonObject? Extract(Inputs inp, Heavy h, JsonNode? id, JsonArray messages)
    {
        if (Designer.Host is null || Designer.Staging is null) { messages.Add(Designer.Msg("error", "Extraction runs inside circuitRF.")); return null; }
        var m = Info(inp, out var why);
        if (m is null) { messages.Add(Designer.Msg("error", why ?? "Choose a model first.", "model")); return null; }
        string copy = Path.Combine(Designer.Staging, "doherty-" + Path.GetFileNameWithoutExtension(m.Name) + "-" + inp.Leads.Replace(' ', '-') + ".cmodel");
        m.CopyTo(copy, inp.Leads);
        var plan = Plan(inp, h, m);
        double f0 = h.Arch.Centre, vdd = h.Process.Supply;
        double ratio = h.First.MainRopt > 0 ? h.First.MainBackoffLoad / h.First.MainRopt : 2;
        double[] vgs = [inp.MainVgs, inp.PeakVgs], hi = [inp.MainSwing, inp.PeakSwing];
        var laws = new Level2Laws[2];
        for (int k = 0; k < 2; k++)
        {
            var mr = new ModelRef { File = copy, Fingers = plan[k].Fingers, UnitWidthUm = m.UnitWidthUm };
            var p = new Extract.Plan(Names[k], mr, vgs[k], h.Process.RoptMm / mr.WidthMm, ratio, hi[k], inp.ExPoints, inp.ExLoads);
            laws[k] = Plugin.Extract.Run(p, f0, vdd, (name, text) =>
            {
                string file = Path.Combine(Designer.Staging, $"doherty-{name}.cnl");
                File.WriteAllText(file, text);
                var reply = Designer.Host(id, new JsonObject { ["call"] = "simulate", ["cnl"] = Path.GetFileName(file), ["analysis"] = "SW" });
                if (reply["error"] is JsonValue err) throw new InvalidOperationException($"{name}: {(string?)err}");
                return Plugin.Extract.Points(new Npy((string)reply["result"]!));
            });
        }
        messages.Add(Designer.Msg("info", $"Level 2 from {m.Name}: {inp.ExLoads} loads × {inp.ExPoints} drives, and the drain driven, per device."));
        return new JsonObject
        {
            ["level2"] = new JsonObject
            {
                ["stamp"] = Guid.NewGuid().ToString("N")[..12], ["model"] = m.Path, ["sha"] = m.Sha, ["leads"] = inp.Leads,
                ["main"] = LawsJson.Write(laws[0]), ["peaking"] = LawsJson.Write(laws[1]),
            },
        };
    }

    /// <summary>The Level 2 tab: each device's fundamental current, and its phase, against gate swing at each extraction
    /// load, from the laws; level 1 at the first load beside them (D-1). Two views: magnitude and phase.</summary>
    public static (JsonObject Magnitude, JsonObject Phase)? LawsViews(Heavy h, Level2Laws[]? laws, List<double> payload)
    {
        if (laws is null) return null;
        var dm = new PlotData(payload);
        var dp = new PlotData(payload);
        var tm = new JsonArray();
        var tp = new JsonArray();
        for (int k = 0; k < 2; k++)
        {
            var l = laws[k];
            var s = l.Swing;
            dm.Axis($"s{k}", "V", s); dp.Axis($"s{k}", "V", s);
            var l1 = h.Dev.Problem?.Devices[k] as Level1Device;
            var one = l1 is null ? null : Level2Laws.FromLevel1(l1, l.Frequency);
            for (int j = 0; j < l.Loads.Length; j++)
            {
                var z = l.Loads[j] * l.WidthMm;
                var i2 = s.Select(a => l.CurrentInto(z, a, l.Frequency)).ToArray();
                string lab = $"{Names[k]} {F(l.Loads[j].Real, "0.#")} Ω";
                dm.Real($"A{k}{j}", [$"s{k}"], [.. i2.Select(c => c.Magnitude)], "A/mm");
                dp.Real($"P{k}{j}", [$"s{k}"], [.. i2.Select(c => c.Magnitude > 1e-3 * l.Vdd / Math.Max(z.Magnitude, 1e-9) ? c.Phase * 180 / Math.PI : double.NaN)], "°");
                tm.Add(new JsonObject { ["cube"] = $"A{k}{j}", ["label"] = lab });
                tp.Add(new JsonObject { ["cube"] = $"P{k}{j}", ["label"] = lab });
            }
            if (one is not null)
            {
                var z = l.Loads[0] * l.WidthMm;
                var i1 = s.Select(a => one.CurrentInto(z, a, l.Frequency)).ToArray();
                dm.Real($"L1{k}", [$"s{k}"], [.. i1.Select(c => c.Magnitude)], "A/mm");
                tm.Add(new JsonObject { ["cube"] = $"L1{k}", ["label"] = $"{Names[k]} level 1" });
            }
        }
        string at = $"{F(laws[0].Frequency / 1e6, "0")} MHz, at the pins";
        return (dm.View(new JsonObject
        {
            ["title"] = $"I1 at {at}", ["x"] = new JsonObject { ["label"] = "Gate swing (V)" }, ["y"] = new JsonObject { ["label"] = "I1 (A/mm)" }, ["traces"] = tm,
        }), dp.View(new JsonObject
        {
            ["title"] = "Phase of I1 to the gate", ["x"] = new JsonObject { ["label"] = "Gate swing (V)" }, ["y"] = new JsonObject { ["label"] = "Phase (°)" }, ["traces"] = tp,
        }));
    }

    /// <summary>Lays level 1 (and level 2) over phase 2 in the AM-AM / AM-PM and η vs Pout plots, at the centre (D-1).</summary>
    public static void Overlay(Inputs inp, Heavy h, JsonObject views, List<double> payload)
    {
        if (inp.Levels == "phase 2 only") return;
        var grids = new List<(string Name, Grid G)>();
        if (h.Dev.Grid is { } g1) grids.Add(("level 1", g1));
        if (inp.Levels == "level 1 and 2" && h.Dev.Level2Grid is { } g2) grids.Add(("level 2", g2));
        foreach (var (name, g) in grids)
        {
            int fi = 0;
            for (int i = 1; i < g.Nf; i++) if (Math.Abs(g.Frequencies[i] - h.Arch.Centre) < Math.Abs(g.Frequencies[fi] - h.Arch.Centre)) fi = i;
            var p = new List<double>(); var e = new List<double>(); var gn = new List<double>(); var ph = new List<double>();
            double run = 0, ph0 = g.PhaseDeg(fi, 0), prev = ph0, unwrap = 0;
            for (int xi = 0; xi < g.Nx; xi++)
            {
                double po = g.Pout[g.Index(fi, xi)], phi = g.PhaseDeg(fi, xi);
                while (phi + unwrap - prev > 180) unwrap -= 360;
                while (phi + unwrap - prev < -180) unwrap += 360;
                prev = phi + unwrap;
                if (po <= run * (1 + 1e-9)) continue;
                run = po;
                p.Add(10 * Math.Log10(po * 1000)); e.Add(100 * g.Efficiency(fi, xi)); gn.Add(g.GainDb(fi, xi)); ph.Add(prev - ph0);
            }
            string ax = "x" + name.Replace(" ", "");
            Add(views, "am", ax, [.. p], [("G" + ax, [.. gn], $"gain, {name}", false), ("F" + ax, [.. ph], $"phase, {name}", true)], payload);
            Add(views, "effPout", ax, [.. p], [("E" + ax, [.. e], $"η, {name}", false)], payload);
        }
    }

    private static void Add(JsonObject views, string view, string axis, double[] x, (string Cube, double[] Y, string Label, bool Right)[] curves, List<double> payload)
    {
        if (views[view] is not JsonObject v || v["data"] is not JsonObject data || v["plot"]?["traces"] is not JsonArray traces) return;
        JsonObject Slot(double[] a) { var o = new JsonObject { ["at"] = payload.Count, ["count"] = a.Length }; payload.AddRange(a); return o; }
        data["axes"]!.AsObject()[axis] = new JsonObject { ["unit"] = "dBm", ["values"] = Slot(x) };
        foreach (var c in curves)
        {
            data["cubes"]!.AsObject()[c.Cube] = new JsonObject { ["axes"] = new JsonArray(axis), ["kind"] = "real", ["values"] = Slot(c.Y), ["unit"] = "" };
            var t = new JsonObject { ["cube"] = c.Cube, ["label"] = c.Label };
            if (c.Right) t["axis"] = "right";
            traces.Add(t);
        }
    }
}
