using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;

namespace CircuitRF.PaDesign.Plugin;

// Phase 3, DOH-6: the nonlinear model (§7.3), its scaling by fingers, the level-2 extraction run on a button through the
// simulate host call, and the level-1 / level-2 overlay (D-1). The calculations are the library's (Level2.cs, Benches.cs);
// this file reads the model file, stages the benches, reads their results and lays the numbers out.
internal static class ModelStep
{
    private static string F(double v, string fmt) => v.ToString(fmt, CultureInfo.InvariantCulture);

    /// <summary>The extracted laws kept in the document's state, or null; and a stamp that changes with them.</summary>
    public static (Level2Laws[]? Laws, string Stamp, JsonObject? Meta) FromState(Inputs inp, JsonNode? state)
    {
        if (state?["level2"] is not JsonObject l2) return (null, "", null);
        JsonObject[] each = [.. inp.Paths.Select(q => l2[q.Path.Id]).OfType<JsonObject>()];
        if (each.Length != inp.Paths.Count) return (null, "", null);
        try { return ([.. each.Select(LawsJson.Read)], (string?)l2["stamp"] ?? "", l2); }
        catch (Exception e) when (e is FormatException or InvalidOperationException or NullReferenceException or IndexOutOfRangeException) { return (null, "", null); }
    }

    private static ModelInfo? Info(Inputs inp, out string? why)
    {
        why = null;
        if (inp.Model.Length == 0) return null;
        try { return inp.FingerW > 0 ? ModelInfo.Read(inp.Model) with { UnitWidthUm = inp.FingerW * 1e6 } : ModelInfo.Read(inp.Model); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or InvalidDataException) { why = e.Message; return null; }
    }

    /// <summary>Fingers per die for each device (§7.3), from the level-1 widths and the dies.</summary>
    private static (int Fingers, int Dies, double Mm)[] Plan(Inputs inp, Heavy h, ModelInfo m)
    {
        var w = h.Dev.Widths;
        int[] dies = [.. inp.Paths.Select(q => q.Dies)];
        return [.. Enumerable.Range(0, inp.Paths.Count).Select(k =>
        {
            int n = Scaling.Fingers(w[k], dies[k], m.UnitWidthUm, inp.FingerStep);
            return (n, dies[k], Scaling.Periphery(n, dies[k], m.UnitWidthUm));
        })];
    }

    /// <summary>The picked model's unit gate width, µm; null when none is picked.</summary>
    public static double? UnitWidth(Inputs inp) => Info(inp, out _)?.UnitWidthUm;

    /// <summary>The picked model as Place writes it in each die, a path each; null when none is picked.</summary>
    public static IReadOnlyList<PlacedModel>? Placed(Inputs inp, params double[] mm)
    {
        if (Info(inp, out _) is not { } m) return null;
        string file = Path.GetFullPath(m.Path);   // whole: the cells are simulated from the staging folder, and Place names it from the cell
        return [.. inp.Paths.Select((w, k) => (Mm: mm[k], w.Dies, w.Vgs, R: k > 0 && inp.GateRPeakMm > 0 ? inp.GateRPeakMm : inp.GateRMm)).Select(q =>
        {
            int dies = Math.Max(1, q.Dies), n = Scaling.Fingers(q.Mm, dies, m.UnitWidthUm, inp.FingerStep);
            return new PlacedModel(file.Replace('\\', '/'), n, q.Vgs, q.R / Math.Max(q.Mm / dies, 1e-9)) { FingerW = inp.FingerW };
        })];
    }

    /// <summary>The main device's idle current as a part of its peak current, and how far from that a gate voltage may be: outside, it is no class AB bias of this device.</summary>
    private const double Idle = 0.015, Far = 6;
    /// <summary>With one path the quiescent current is chosen, and the gate voltage is to give it.</summary>
    private const double FarOfOne = 1.1;

    /// <summary>A new design's gate voltages set from the model's own transfer curve: another device's leave the main device deep in class A, or off, and no match
    /// or network can answer for it. A voltage that was typed is kept, and what it gives is said.</summary>
    public static void Bias(Inputs inp, Heavy h, JsonNode? id, JsonObject set, JsonArray messages)
    {
        if (Info(inp, out _) is not { } m || Designer.Staging is null) return;
        string copy = Path.Combine(Designer.Staging, "pa-" + Path.GetFileNameWithoutExtension(m.Name) + "-" + inp.Leads.Replace(' ', '-') + ".cmodel");
        m.CopyTo(copy, inp.Leads);
        var mr = new ModelRef { File = copy, Fingers = Plan(inp, h, m)[0].Fingers, UnitWidthUm = m.UnitWidthUm, OwnWidth = inp.FingerW > 0 };
        const double From = -10, To = 8, By = 0.1;
        if (TuneStep.Run(inp, id, Benches.Transfer(mr, inp.First.Vdd, From, To, By, inp.DieTempC), "pa-transfer", [], partial: true) is not { } npy || !npy.Has("Idq")) return;
        var amps = npy.Reals("Idq").Values;
        var at = Enumerable.Range(0, amps.Length).Where(k => double.IsFinite(amps[k])).ToArray();
        double peak = 1000 * h.Process.PeakCurrentPerMm, idle = (inp.OnePath ? Math.Max(inp.IdqOfMax * h.Used, 0.002) : Idle) * peak, far = inp.OnePath ? FarOfOne : Far;
        if (at.Length < 3 || Benches.GateVoltages([.. at.Select(k => From + By * k)], [.. at.Select(k => amps[k])], mr.WidthMm, inp.First.Vgs, idle, 0.8 * peak, inp.OnePath ? 0.1 : Math.Clamp(h.Arch.Design.BreakDrive, 0.1, 0.8)) is not { } v
            || v.MainMaPerMm >= idle / far && v.MainMaPerMm <= idle * far) return;
        var fresh = new Inputs(inp.Type);
        var first = inp.First.Path;
        string now = $"{F(inp.First.Vgs, "0.0#")} V gives {F(v.MainMaPerMm, "0.#")} mA/mm on this model, {F(v.Main, "0.00")} V gives {F(idle, "0.#")}";
        if (inp.First.Vgs != fresh.First.Vgs) { messages.Add(Designer.Msg("warning", $"{first.Label} Vgs {now}.", first.Own("Vgs"))); return; }
        bool peaking = !inp.OnePath && inp.Peaking!.Vgs == fresh.Peaking!.Vgs;
        messages.Add(Designer.Msg("info", $"Gate voltage{(inp.OnePath ? "" : "s")} from the model: {first.Id} {F(v.Main, "0.00")} V{(peaking ? $", peaking {F(v.Peaking, "0.00")} V" : "")}. {now}."));
        set[first.Own("Vgs")] = $"{F(inp.First.Vgs = Math.Round(v.Main, 2), "0.##")} V";
        if (peaking) set["peakVgs"] = $"{F(inp.Peaking!.Vgs = Math.Round(v.Peaking, 2), "0.##")} V";
    }

    /// <summary>Takes the extracted model's per-mm values into the design: the process's Cds, and the device's gm, Cgs, Cgd and input resistance.</summary>
    public static JsonObject? Use(Inputs inp, Heavy h, Level2Laws[]? laws, JsonObject set, JsonArray messages)
    {
        if (laws is null) { messages.Add(Designer.Msg("error", "Press Extract first.")); return null; }
        var l = laws[0];
        var e = l.Effective(l.Swing[0]);
        // gm of a class-B generator that gives the rated current at the gate swing the model needs for it
        double want = h.Process.FundamentalPerMm, swing = l.Swing[^1];
        for (int i = 1; i < 200; i++)
        {
            double s = l.Swing[^1] * i / 199;
            if (l.CurrentInto(h.Process.RoptMm, s, l.Frequency).Magnitude >= want) { swing = s; break; }
        }
        double gm = 2 * want / swing;
        void Set(string name, double v, string fmt) => set[name] = double.Parse(F(v, fmt), CultureInfo.InvariantCulture);
        if (inp.ProcessName != "Typed") set["process"] = "Typed";
        Set("cds", e.Cds * 1e12, "0.###");
        Set("cgsMm", (e.Cin - e.Cgd) * 1e12, "0.###"); Set("cgdMm", e.Cgd * 1e12, "0.####"); Set("rinMm", e.Rin, "0.##"); Set("gmMm", gm, "0.###");
        messages.Add(Designer.Msg("info", $"From the model: Cds {F(e.Cds * 1e12, "0.00")}, Cgs {F((e.Cin - e.Cgd) * 1e12, "0.00")}, Cgd {F(e.Cgd * 1e12, "0.000")} pF/mm, Rin {F(e.Rin, "0.0")} Ω·mm, gm {F(gm, "0.00")} S/mm."));
        return null;
    }

    public static void Readouts(Inputs inp, Heavy h, JsonNode? state, JsonObject r)
    {
        var m = Info(inp, out var why);
        var (laws, _, meta) = FromState(inp, state);
        r["modelInfo"] = m is null
            ? (why ?? "No model: devices stay at level 1.") + "\nDevelop on the shipped synthetic 48 V GaN (assumed, §15 q2)."
            : $"{m.Name}: {m.BaseFingers} × {F(m.UnitWidthUm, "0.#")} µm{(inp.Device.Length > 0 ? "\n" + inp.Device : "")}\nLeads, pads {inp.Leads}\nDevelop on the shipped synthetic 48 V GaN (assumed, §15 q2)"
              + (meta is not null && (string?)meta["sha"] is { } sha && sha != m.Sha ? "\nModel changed since extraction" : "");

        var rows = new List<string[]>();
        if (m is not null)
        {
            var plan = Plan(inp, h, m);
            for (int k = 0; k < inp.Paths.Count; k++)
            {
                var (n, dies, mm) = plan[k];
                double ropt = h.Process.RoptMm / (n * m.UnitWidthUm / 1000), w0 = 2 * Math.PI * h.Arch.Centre;
                string lead = "—";
                if (m.Rules.ContainsKey("Ld") && Values(m).TryGetValue("Ld", out double ld))
                {
                    double l = inp.Leads switch { "fixed" => ld, "leave out" => 0, _ => ld * Scaling.Factor(m.Rules["Ld"], n, m.BaseFingers) };
                    lead = $"{F(l * 1e12, "0.0")} pH, {F(100 * w0 * l / ropt, "0")} %";
                }
                string note = inp.DeviceMaxFingers is { } mx && n > mx ? $"above the kit's {F(mx, "0")} fingers"
                            : n > 4 * m.BaseFingers ? $"{F((double)n / m.BaseFingers, "0")}× the model" : "";
                rows.Add([inp.Paths[k].Path.Id, F(h.Dev.Widths[k], "0.0"), dies.ToString(CultureInfo.InvariantCulture), n.ToString(CultureInfo.InvariantCulture), F(mm, "0.0"), F(ropt, "0.00"), lead, note]);
            }
        }
        r["scaling"] = Designer.Table(["Device", "Asked", "Dies", "N/die", "Rounded", "Ropt/die", "Ld, ωL/Ropt", "Size"],
            ["", "mm", "", "", "mm", "Ω", "", ""], [.. rows]);

        var lr = new List<string[]>();
        if (laws is not null)
        {
            for (int k = 0; k < inp.Paths.Count; k++)
            {
                var l = laws[k];
                var e = l.Effective(l.Swing[0]);
                var off = l.Driven(0.5 * l.Vdd);
                double w = 2 * Math.PI * l.Frequency;
                lr.Add([inp.Paths[k].Path.Id, $"{F(l.WidthMm, "0.00")} mm, Vgs {F(l.GateBias, "0.0#")} V", string.Join(" ", l.Loads.Select(z => F(z.Real, "0.#"))),
                    F(e.Cin * 1e12, "0.00"), F(e.Cgd * 1e12, "0.000"), F(e.Cds * 1e12, "0.00"), F((off.Y22 + off.Y12).Imaginary / w * 1e12, "0.00"),
                    F(1e3 * (off.Y22 + off.Y12).Real, "0.00"), F(e.Rin, "0.0")]);
            }
            if (h.Dev.Level2Note is { } note) lr.Add(["", note, "", "", "", "", "", "", ""]);
        }
        r["lpInfo"] = LoadPullText(state);
        r["laws"] = Designer.Table(["Device", "Extracted at", "Loads Ω", "Cin", "Cgd", "Cds", "Cds at Vdd/2 swing", "Goff", "Rin"],
            ["", "", "", "pF/mm", "pF/mm", "pF/mm", "pF/mm", "mS/mm", "Ω·mm"], [.. lr]);
    }

    private static Dictionary<string, double> Values(ModelInfo m) => m.Values;

    /// <summary>The Extract button: stages each device's benches at its scaled size and runs them in circuitRF, then fits.
    /// Returns the state to keep, or null with a message.</summary>
    public static JsonObject? Extract(Inputs inp, Heavy h, JsonNode? id, JsonObject set, JsonArray messages)
    {
        if (Designer.Host is null || Designer.Staging is null) { messages.Add(Designer.Msg("error", "Extraction runs inside circuitRF.")); return null; }
        var m = Info(inp, out var why);
        if (m is null) { messages.Add(Designer.Msg("error", why ?? "Choose a model first.", "model")); return null; }
        string copy = Path.Combine(Designer.Staging, "pa-" + Path.GetFileNameWithoutExtension(m.Name) + "-" + inp.Leads.Replace(' ', '-') + ".cmodel");
        m.CopyTo(copy, inp.Leads);
        Bias(inp, h, id, set, messages);
        var plan = Plan(inp, h, m);
        double f0 = h.Arch.Centre;
        double ratio = h.First is { MainRopt: > 0 } n ? n.MainBackoffLoad / n.MainRopt : 2;
        double[] vgs = [.. inp.Paths.Select(q => q.Vgs)], hi = [.. inp.Paths.Select(q => q.Swing)];
        var laws = new Level2Laws[inp.Paths.Count];
        for (int k = 0; k < inp.Paths.Count; k++)
        {
            var mr = new ModelRef { File = copy, Fingers = plan[k].Fingers, UnitWidthUm = m.UnitWidthUm, OwnWidth = inp.FingerW > 0 };
            Designer.Say($"Simulating the {inp.Paths[k].Path.Id} device over load and drive ({k + 1} of {inp.Paths.Count})");
            var p = new Extract.Plan(inp.Paths[k].Path.Id, mr, vgs[k], (k == 0 ? inp.MainProcess : h.Process).RoptMm / mr.WidthMm, ratio, hi[k], inp.ExPoints, inp.ExLoads);
            laws[k] = Plugin.Extract.Run(p, f0, k == 0 ? inp.First.Vdd : h.Process.Supply, (name, text) =>
            {
                string file = Path.Combine(Designer.Staging, $"pa-{name}.cnl");
                File.WriteAllText(file, text);
                var reply = Designer.Host(id, new JsonObject { ["call"] = "simulate", ["cnl"] = Path.GetFileName(file), ["analysis"] = "SW" });
                if (reply["error"] is JsonValue err) throw new InvalidOperationException($"{name}: {(string?)err}");
                return Plugin.Extract.Points(new Npy((string)reply["result"]!));
            });
        }
        messages.Add(Designer.Msg("info", $"Level 2 from {m.Name}: {inp.ExLoads} loads × {inp.ExPoints} drives, and the drain driven, per device."));
        var kept = new JsonObject { ["stamp"] = Guid.NewGuid().ToString("N")[..12], ["model"] = m.Path, ["sha"] = m.Sha, ["leads"] = inp.Leads };
        for (int k = 0; k < laws.Length; k++) kept[inp.Paths[k].Path.Id] = LawsJson.Write(laws[k]);
        return new JsonObject { ["level2"] = kept };
    }

    /// <summary>The Read button (R-doh6-3 from measured data): the load-pull file read by circuitRF through the read host
    /// call, each load's drive sweep turned into gate swing, |I1| and DC per mm, AM-PM. Returns the state to keep.</summary>
    public static JsonObject? ReadLoadPull(Inputs inp, JsonNode? id, JsonArray messages)
    {
        if (Designer.Host is null) { messages.Add(Designer.Msg("error", "Reading runs inside circuitRF.")); return null; }
        if (inp.LoadPullFile.Length == 0) { messages.Add(Designer.Msg("error", "Choose a load-pull file.", "lp")); return null; }
        Designer.Say("Reading the load-pull file");
        var reply = Designer.Host(id, new JsonObject { ["call"] = "read", ["path"] = inp.LoadPullFile });
        if (reply["error"] is JsonValue err) { messages.Add(Designer.Msg("error", (string?)err ?? "Not read.", "lp")); return null; }
        var r = new Npy((string)reply["result"]!);
        var m = Info(inp, out _);
        double mm = inp.LoadPullMm > 0 ? inp.LoadPullMm : m is not null ? m.BaseFingers * m.UnitWidthUm / 1000 : 1;
        var (can, cannot) = LoadPull.Holds(r.Names);
        var loads = new JsonArray();
        double vgs = double.NaN;
        if (r.Has("ZLoad") && r.Has("Pout_W") && r.Has("PavlDbm"))
        {
            var zl = r.Complexes("ZLoad");
            var (pout, shape) = r.Reals("Pout_W");
            int ng = zl.Length, np = pout.Length / Math.Max(1, ng);
            double[] Or(string c, double v) => r.Has(c) ? r.Reals(c).Values : [.. Enumerable.Repeat(v, pout.Length)];
            var pavl = Or("PavlDbm", double.NaN); var gp = Or("Gp_dB", double.NaN); var zr = Or("Zin_real", double.NaN); var zi = Or("Zin_imag", double.NaN);
            var idc = Or("BiasILoad", double.NaN); var ampm = Or("AMPM_deg", double.NaN);
            var gt = Or("Gt_dB", double.NaN); var de = Or("Efficiency", double.NaN); vgs = Or("BiasVSrc", double.NaN).FirstOrDefault(double.IsFinite, double.NaN);
            for (int g = 0; g < ng; g++)
            {
                var pts = Enumerable.Range(0, np).Select(j => g * np + j)
                    .Where(i => double.IsFinite(pout[i]) && pout[i] > 0)
                    .Select(i => LoadPull.Point(zl[g], Math.Pow(10, (pavl[i] - 30) / 10), pout[i], gp[i], new Complex(zr[i], zi[i]), idc[i], ampm[i], mm))
                    .Where(q => double.IsFinite(q.GateSwing)).OrderBy(q => q.GateSwing).ToList();
                if (pts.Count < 2) continue;
                // the load as it was pulled, for the Load-pull step to draw over
                int[] own = [.. Enumerable.Range(g * np, np).Where(i => double.IsFinite(pavl[i]) && double.IsFinite(pout[i]) && pout[i] > 0).OrderBy(i => pavl[i])];
                static JsonArray A(IEnumerable<double> v) => new([.. v.Select(x => (JsonNode?)(double.IsFinite(x) ? JsonValue.Create(x) : null))]);
                loads.Add(new JsonObject
                {
                    ["z"] = new JsonArray(zl[g].Real, zl[g].Imaginary), ["vg"] = A(pts.Select(q => q.GateSwing)), ["vd"] = A(pts.Select(q => q.DrainSwing)),
                    ["i"] = A(pts.Select(q => q.Current)), ["dc"] = A(pts.Select(q => q.Dc)), ["ampm"] = A(pts.Select(q => q.AmPmDeg)),
                    ["w"] = A(own.Select(i => Math.Round(pout[i], 5))), ["gt"] = A(own.Select(i => Math.Round(double.IsFinite(gt[i]) ? gt[i] : 10 * Math.Log10(pout[i] * 1000) - pavl[i], 3))), ["de"] = A(own.Select(i => Math.Round(de[i], 2))),
                });
            }
        }
        messages.Add(Designer.Msg("info", $"Load-pull: {loads.Count} loads read from {Path.GetFileName(inp.LoadPullFile)}."));
        return new JsonObject
        {
            ["loadpull"] = new JsonObject
            {
                ["file"] = inp.LoadPullFile, ["plane"] = (string?)reply["plane"], ["mm"] = mm, ["f"] = r.Frequency("Pout_W") is { } fl ? fl : null, ["vgs"] = double.IsFinite(vgs) ? vgs : null,
                ["can"] = Designer.Strings(can), ["cannot"] = Designer.Strings(cannot), ["loads"] = loads,
            },
        };
    }

    /// <summary>The Load-pull readout: what the file gave and what it could not.</summary>
    public static string LoadPullText(JsonNode? state)
    {
        if (state?["loadpull"] is not JsonObject lp) return "None read.";
        string L(string k) => string.Join(", ", (lp[k] as JsonArray ?? []).Select(n => (string?)n));
        return $"{Path.GetFileName((string?)lp["file"] ?? "")}: {(lp["loads"] as JsonArray)?.Count ?? 0} loads, {F((double?)lp["mm"] ?? 0, "0.###")} mm"
               + ((string?)lp["plane"] is { } pl ? $", plane {pl}" : "")
               + $"\nHas: {L("can")}\nNot in it: {L("cannot")} (kept from the model)";
    }

    /// <summary>The Level 2 tab: each device's fundamental current, and its phase, against gate swing at each extraction
    /// load, from the laws; level 1 at the first load beside them (D-1). Two views: magnitude and phase.</summary>
    public static (JsonObject Magnitude, JsonObject Phase)? LawsViews(Inputs inp, Heavy h, Level2Laws[]? laws, JsonNode? state, List<double> payload)
    {
        var lp = state?["loadpull"]?["loads"] as JsonArray;
        if (laws is null && lp is not { Count: > 0 }) return null;
        var dm = new PlotData(payload);
        var dp = new PlotData(payload);
        var tm = new JsonArray();
        var tp = new JsonArray();
        for (int k = 0; k < (laws?.Length ?? 0); k++)
        {
            var l = laws![k];
            var s = l.Swing;
            dm.Axis($"s{k}", "V", s); dp.Axis($"s{k}", "V", s);
            var l1 = h.Dev.Problem?.Devices[k] as Level1Device;
            var one = l1 is null ? null : Level2Laws.FromLevel1(l1, l.Frequency);
            for (int j = 0; j < l.Loads.Length; j++)
            {
                var z = l.Loads[j] * l.WidthMm;
                var i2 = s.Select(a => l.CurrentInto(l.AtPins(z, l.Frequency), a, l.Frequency)).ToArray();
                string lab = $"{inp.Paths[k].Path.Label} {F(l.Loads[j].Real, "0.#")} Ω";
                dm.Real($"A{k}{j}", [$"s{k}"], [.. i2.Select(c => c.Magnitude)], "A/mm");
                dp.Real($"P{k}{j}", [$"s{k}"], [.. i2.Select(c => c.Magnitude > 1e-3 * l.Vdd / Math.Max(z.Magnitude, 1e-9) ? c.Phase * 180 / Math.PI : double.NaN)], "°");
                tm.Add(new JsonObject { ["cube"] = $"A{k}{j}", ["label"] = lab });
                tp.Add(new JsonObject { ["cube"] = $"P{k}{j}", ["label"] = lab });
            }
            if (one is not null)
            {
                var z = l.Loads[0] * l.WidthMm;
                var i1 = s.Select(a => one.CurrentInto(one.AtPins(z, l.Frequency), a, l.Frequency)).ToArray();
                dm.Real($"L1{k}", [$"s{k}"], [.. i1.Select(c => c.Magnitude)], "A/mm");
                tm.Add(new JsonObject { ["cube"] = $"L1{k}", ["label"] = $"{inp.Paths[k].Path.Label} level 1" });
            }
        }
        // Measured load-pull (R-doh6-3): |I1| against gate swing at up to four of its loads, with the main's laws read at
        // the same load and swings beside it; its AM-PM, which has no absolute phase, placed at the laws' phase at its
        // first drive (or at 0 with no laws).
        if (lp is { Count: > 0 })
        {
            double mm = (double?)state!["loadpull"]!["mm"] ?? 1;
            int step = Math.Max(1, (lp.Count + 3) / 4);
            for (int g = 0; g < lp.Count; g += step)
            {
                var o = lp[g]!;
                double[] D(string key) => [.. (o[key] as JsonArray ?? []).Select(n => (double?)n ?? double.NaN)];
                var vg = D("vg"); var cur = D("i"); var ampm = D("ampm");
                var z = new Complex((double)o["z"]![0]!, (double)o["z"]![1]!);
                string lab = $"load-pull {Designer.Z(z)} Ω";
                dm.Axis($"m{g}", "V", vg); dp.Axis($"m{g}", "V", vg);
                dm.Real($"M{g}", [$"m{g}"], cur, "A/mm");
                tm.Add(new JsonObject { ["cube"] = $"M{g}", ["label"] = lab });
                double ref0 = 0;
                if (laws is not null)
                {
                    var l = laws[0];
                    var pred = vg.Select(a => l.CurrentInto(z * mm, a, l.Frequency)).ToArray();
                    dm.Real($"N{g}", [$"m{g}"], [.. pred.Select(c => c.Magnitude)], "A/mm");
                    tm.Add(new JsonObject { ["cube"] = $"N{g}", ["label"] = $"{inp.First.Path.Label} laws at {Designer.Z(z)} Ω" });
                    ref0 = pred.Length > 0 ? pred[0].Phase * 180 / Math.PI : 0;
                }
                if (ampm.Any(double.IsFinite))
                {
                    dp.Real($"Q{g}", [$"m{g}"], [.. ampm.Select(a => a + ref0)], "°");
                    tp.Add(new JsonObject { ["cube"] = $"Q{g}", ["label"] = $"AM-PM {Designer.Z(z)} Ω" });
                }
            }
        }
        string at = laws is null ? "measured" : $"{Designer.Fq(laws[0].Frequency)}, at the pins";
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
        if (inp.Levels == "ideal only") return;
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
