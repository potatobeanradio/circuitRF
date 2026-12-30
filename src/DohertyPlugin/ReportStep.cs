// The design review (Report): the placed design's pictures and its simulations on slides, written as one vector PDF by circuitRF's report call.
// Every number on a slide comes from a run made here or from the state another button left; what has not been run is said, never guessed.
using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using CircuitRF.Doherty;

namespace CircuitRF.Doherty.Plugin;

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
        ("PG1", "gate lead"), ("PG2", "input capacitor to die"), ("PG3", "die to 2nd harmonic capacitor"), ("PD1", "drain to lead"), ("PD2", "shunt"), ("PD3", "T match to lead"), ("PB1", "baseband"), ("PB2", "bias lead"),
    ];

    /// <summary>What a mean over the signal is made of: a run's points at one frequency, the drive rising.</summary>
    private sealed record Sweep(double F, double[] Pout, double[] Pdc, double[] Gain, double[] Phase);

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

    public static void Act(Inputs inp, Heavy h, JsonNode? id, JsonNode? state, JsonArray messages)
    {
        void Error(string s) => messages.Add(Designer.Msg("error", s));
        if (Designer.Host is null || Designer.Staging is null) { Error("A report is written inside circuitRF."); return; }
        if (state?["p12"] is not JsonObject placed || Designer.Workspace is not { } workspace) { Error("Place the design first: the report shows its placed cells."); return; }
        bool module = ModuleStep.On(inp);
        var plan = module ? null : Networks.PackagedPlan(inp, h, id);
        if (plan is null && !module) { Error("The report needs a package."); return; }
        var p4 = Networks.Compute(inp, h, state);
        var q = InputStep.Compute(inp, p4, state);
        var spec = CircuitStep.Spec(inp, p4, q);
        PackagedSpec s = null!;      // a module has none: what reads it is for a package on a board
        IReadOnlyList<PlacedCell> cells;
        try { if (module) cells = ModuleStep.Cells(inp, spec); else { s = Networks.Packaged(inp, p4, state, plan!.Value, spec); cells = PackagedPlacement.Cells(s); } }
        catch (ArgumentException e) { Error(e.Message); return; }

        string name = CircuitStep.Name(inp), root = Path.Combine(workspace, (string?)placed["folder"] ?? "");
        string? File(string cell, string view, string ext) => Path.Combine(root, cell, view, cell + ext) is var f && System.IO.File.Exists(f) ? f : null;
        string product = cells.First(c => c.Role == "product").Name, board = name + "_board";
        string final = DohertyModule.Final(name);
        bool onBoard = !module && File(board, "layout", ".clay") is not null && cells.Any(c => c.Name == board + "_driveup"), models = spec.Models is not null;
        double lo = p4.Spec.Low, hi = p4.Spec.High, f0 = p4.Design.Centre, average = inp.AveragePower, peak = average * Math.Pow(10, inp.Distribution.PaprDb / 10);
        double[] fs = [lo, (lo + hi) / 2, hi];
        var slides = new JsonArray();
        var open = new List<string>();
        // a DPD run of another design says nothing of this one
        bool otherDesign = state["run15"]?["runs"] is JsonArray { Count: > 0 } && cells.FirstOrDefault(c => c.Name == (module ? product : board) + "_dpd") is { } dpdBench && (string?)state["run15"]!["design"] != CircuitStep.DesignOf(dpdBench.Cnl);
        if (otherDesign) { state = state.DeepClone(); ((JsonObject)state).Remove("run15"); }
        var averages = AverageStep.Sets(state, name, module, cells);      // of this design alone
        var dpds = CircuitStep.DpdRuns(state["run15"]);                    // one for each carrier it was run with
        void Slide(string title, string? takeaway, double[] columns, params JsonObject?[] items) => slides.Add(Page(title, takeaway, columns, items));
        static JsonObject Page(string title, string? takeaway, double[] columns, params JsonObject?[] items) => new()
        {
            ["title"] = title, ["takeaway"] = takeaway, ["columns"] = new JsonArray([.. columns.Select(c => (JsonNode)c)]), ["items"] = new JsonArray([.. items.Where(i => i is not null).Select(i => (JsonNode)i!)]),
        };

        // ── the drive-up: the board's bench, or the packaged amplifier's where there is no board ──
        string bench = cells.First(c => c.Name == (onBoard ? board : product) + "_driveup").Cnl;
        if (Drives(inp, id, bench, models ? product : null, fs, messages) is not { } run) return;
        var (sweeps, npy) = run;
        // a module has a driver in it: what the final stage does alone is its own run, and stands first; the line-up has a slide of its own
        var lineup = sweeps;
        if (module)
        {
            if (Drives(inp, id, cells.First(c => c.Name == final + "_driveup").Cnl, final, fs, messages) is not { } alone) return;
            sweeps = alone.Sweeps;
        }
        double[] cw = [.. sweeps.Select(w => 100 * average / At(w.Pout, w.Pdc, average))], over = [.. sweeps.Select(w => 100 * TuneStep.Averaged(w.Pout, w.Pdc, average, inp.Distribution))],
                 top = [.. sweeps.Select(w => Dbm(w.Pout.Max()))], gain = [.. sweeps.Select(w => At(w.Pout, w.Gain, average))],
                 full = [.. sweeps.Select(w => At(w.Pout, w.Gain, Math.Min(peak, 0.995 * w.Pout.Max())))];
        var drive = Rows(fs, ["Drain efficiency, one tone", "Drain efficiency, signal", "Peak power", "Gain at average power", "Gain at peak power"],
            [[.. cw.Select(v => F(v, "0.0") + " %")], [.. over.Select(v => F(v, "0.0") + " %")], [.. top.Select(v => F(v, "0.0") + " dBm")], [.. gain.Select(v => F(v, "0.0") + " dB")], [.. full.Select(v => F(v, "0.0") + " dB")]]);
        // DPD's own rows, a dash at a frequency it was not run at; none where the averages were run in its place
        if (dpds.Length == 0 && averages.Length == 0) foreach (string[] row in DpdRows(null, fs, inp.Emission ? inp.EmissionOffset : null)) ((JsonArray)drive["rows"]!).Add(Designer.Strings(row));
        string[][] Dpd(JsonObject d) => DpdRows((JsonArray)d["runs"]!, fs, inp.Emission ? inp.EmissionOffset : null);
        if (dpds.Length == 1) foreach (string[] row in Dpd(dpds[0])) ((JsonArray)drive["rows"]!).Add(Designer.Strings(row));
        string units = inp.DrawingUnits is "mil" or "um" or "mm" ? inp.DrawingUnits : (string?)inp.PcbTechnology?["displayUnit"] switch { "mil" or "inch" => "mil", "um" => "um", _ => "mm" };
        string Length(double m) => units switch { "mil" => F(m / 25.4e-6, "0") + " mil", "um" => F(m * 1e6, "0") + " µm", _ => F(m * 1e3, "0.0") + " mm" };
        JsonObject Side(string side, double is_, double most) => Figure(Length(is_), $"Board {side}, from pkg centre", $"at most {Length(most)}", is_ <= most + 5e-5);
        Slide("Requirements and result", $"{F(over.Min(), "0.0")} % with the signal and {F(cw.Min(), "0.0")} % on one tone at {F(Dbm(average), "0.0")} dBm, worst in band; {F(top.Min(), "0.0")} dBm peak.", [1, 1],
            Figures(0,
                [Against(top.Min(), Dbm(peak), 0.5, "dBm", "Peak power, worst in band"), Against(over.Min(), inp.Floor, 1, "%", "Drain efficiency, signal"), Against(cw.Min(), inp.Floor, 1, "%", "Drain efficiency, one tone"),
                 Against(gain.Min(), inp.GainGoal, 1, "dB", "Gain at average, worst in band"), .. onBoard && cells.FirstOrDefault(c => c.Name == board)?.Size is { } size
                    ? new[] { Side("input", size.Input, s.Board!.MostInput), Side("output", size.Output, s.Board.MostOutput) } : []]),
            Level(Picture(0, "Drain efficiency", Over(inp, sweeps, "eff", w => [.. w.Pout.Zip(w.Pdc, (p, d) => 100 * p / d)], "Drain efficiency, %"))),
            Item(1, "Over the band", drive),
            Text(1, null, $"Signal: a clipped Rayleigh envelope of {F(inp.Distribution.PaprDb, "0.0")} dB, quasi-static, from the one-tone sweep. " + (averages.Length > 0 ? "" : "DPD: circuit envelope with a modulated signal. ")
                + (module ? "The final stage alone, from 50 Ω at the splitter; laminate lines, chip parts with loss, wires and transistor models included." : onBoard ? "Board, package, wires and transistor models included." : "Package, wires and output network included; no board.")),
            Level(Picture(1, "AM-AM", Over(inp, sweeps, "gain", w => w.Gain, "Gain, dB"))));
        // each path's stability is worked out further on, and stands with these
        var results = (JsonArray)slides[^1]!["items"]![0]!["figures"]!;
        // several carriers would leave the pictures above no room: their rows have a slide, side by side
        if (dpds.Length > 1)
            Slide("Result with digital predistortion", string.Join("; ", dpds.Select(d => $"NR {F(Emissions.Carrier(d).ChannelMHz, "0")} MHz: worst ACLR {F(((JsonArray)d["runs"]!).Max(x => (double?)x!["states"]![1]!["acpr1"] ?? double.NaN), "0.0")} dBc")) + ".",
                [1, 1], [.. dpds.Select((d, i) => Item(i % 2, $"NR {F(Emissions.Carrier(d).ChannelMHz, "0")} MHz", Rows(fs, [.. Dpd(d).Select(x => x[0])], [.. Dpd(d).Select(x => x[1..])]))),
                    Text(0, null, $"Circuit envelope at {F(Dbm(average), "0.0")} dBm average with the modulated signal{(module ? ", driver included" : "")}. ACLR is the worse side.")]);
        if (over.Min() < inp.Floor) open.Add($"Drain efficiency over the signal is {F(inp.Floor - over.Min(), "0.0")} points below the goal at its worst.");
        if (Math.Round(top.Min(), 1) < Math.Round(Dbm(peak), 1)) open.Add($"Peak power is {F(Dbm(peak) - top.Min(), "0.0")} dB short at its worst.");

        if (Shelf(module ? lineup : sweeps, average, peak) is { } shelf)
            open.Add($"Near {F(shelf.Dbm, "0.0")} dBm the output rises only {F(shelf.Slope, "0.0")} dB for each dB of drive ({Mhz(shelf.F)} MHz): the main saturates before the peaking device takes over. DPD corrects less there; turn the peaking device on earlier.");
        if (gain.Max() - full.Min() > 3) open.Add($"Gain falls to {F(full.Min(), "0.0")} dB at peak power, from {F(gain.Zip(full).MinBy(g => g.Second).First, "0.0")} dB at the average: the driver has to supply it.");

        if (module) LineupSlide(inp, lineup, npy, average, peak, fs, Slide);

        // ── what it is ──
        // each device at its own bias, then both at the main's: the peaking one's S-parameters are taken there
        double[] width = [p4.Design.Main.Mm, p4.Design.Peaking.Mm], vdd = [inp.MainVdd, inp.PeakVdd], own = [double.NaN, double.NaN], taken = [double.NaN, double.NaN];
        if (models && !module)
        {
            own[0] = taken[0] = TuneStep.Quiescent(inp, id, s, 0, inp.MainVgs, messages);
            own[1] = TuneStep.Quiescent(inp, id, s, 1, inp.PeakVgs, messages);
            taken[1] = TuneStep.Quiescent(inp, id, s, 1, inp.MainVgs, messages);
        }
        else if (models)
        {
            own[0] = taken[0] = ModuleStep.Quiescent(inp, id, cells, 0, inp.MainVdd, inp.MainVgs, messages);
            own[1] = ModuleStep.Quiescent(inp, id, cells, 1, inp.PeakVdd, inp.PeakVgs, messages);
            taken[1] = ModuleStep.Quiescent(inp, id, cells, 1, inp.PeakVdd, inp.MainVgs, messages);
        }
        string Idq(double a, int k) => $"{F(1000 * a / width[k], "0.0")} mA/mm";
        string Own(int k) => double.IsFinite(own[k]) ? $", IDQ {Idq(own[k], k)}" : "";
        var made = new List<string[]>
        {
            new[] { "Main", $"{F(p4.Design.Main.Mm, "0.#")} mm gate width", $"{F(inp.MainVdd, "0")} V, VGS {F(inp.MainVgs, "0.00")} V{Own(0)}" }, new[] { "Peaking", $"{F(p4.Design.Peaking.Mm, "0.#")} mm gate width", $"{F(inp.PeakVdd, "0")} V, VGS {F(inp.PeakVgs, "0.00")} V{Own(1)}" },
            new[] { "Package", inp.Package, "" }, new[] { "Shunt blocking capacitor", $"{F(inp.Cshunt * 1e12, "0")} pF", Networks.Combiner(inp) is not null ? "one for both" : inp.Shunts("main") && inp.Shunts("peaking") ? "each device" : inp.Shunts("main") ? "main only" : "peaking only" },
            new[] { "Baseband", $"{F(inp.DecC * 1e9, "0.#")} nF", $"{F(inp.DecR, "0.##")} Ω in series" },
        };
        for (int k = 0; onBoard && k < 2; k++)
        {
            var d = s.Board!.Damper(k);
            string t = k == 0 ? "Main" : "Peaking";
            made.Add([$"{t} gate feed", $"{F(90 * d.Feed, "0")}° line", $"{F(d.FeedR, "0.#")} Ω, then {F(inp.BiasC * 1e12, "0.#")} pF"]);
            if (d.R > 0) made.Add([$"{t} gate damping", $"{F(d.R, "0.#")} Ω in the line", $"{F(d.L * 1e9, "0.#")} nH + {F(d.C * 1e12, "0.##")} pF past it"]);
        }
        var traps = new[] { "main", "peaking" }.Select(d => (Name: Designer.Cap(d), Trap: Networks.Trap(inp, p4.Design, d))).Where(t => t.Trap is not null).Select(t => (t.Name, At: t.Trap!.Value)).ToArray();
        if (module) ModuleSlide(inp, ModuleStep.Spec(inp, spec), Slide);
        else Slide("What it is", $"{F(p4.Design.Main.Mm, "0.##")} + {F(p4.Design.Peaking.Mm, "0.##")} mm of gate width in {inp.Package}" + (onBoard ? ", on a board with its splitter and combiner." : "."), [1, 1],
            Item(0, "Parts", Table(["", "Value", ""], made)),
            Item(1, "Bond wires", Table(["Array", "Wires", "Diameter", "Loop, mm"], [.. inp.Wires.Where(w => w.Count > 0 && (!inp.Joined || w.Array != "main shunt")).SelectMany(w => inp.Joined && w.Array == "main series" && inp.Wires.All(o => o.Array != "main onward") ? new[] { w, w with { Array = "main onward" } } : [w]).Select(w => new[] { $"{PackagedPlacement.WireGroup(w.Array.Split(' ')[0], w.Array.EndsWith("onward") ? "D3" : w.Array.EndsWith("shunt") ? "D2" : "D1")}, {w.Array}", $"{w.Count}", $"{F(w.Mil, "0.#")} mil", F((s.Low.Contains(w.Array) ? s.LowLoop : s.Loops.GetValueOrDefault(w.Array, s.Loop)) * 1e3, "0.00") + (s.Low.Contains(w.Array) ? " ALAP" : "") })])),
            Item(1, "Input match", Table(["Device", "Capacitor", "Wires"], [.. inp.InParts.Select(w => new[] { Designer.Cap(w.Device), $"{F(w.C * 1e12, "0.#")} pF", $"{w.Count} × {F(w.Mil, "0.#")} mil" })])),
            traps.Length == 0 ? null : Item(1, "2nd harmonic at the gate, in the package", Table(["Device", "Capacitor", "Wires (G3)", "Resonance"], [.. traps.Select(t => new[]
                { t.Name, $"{F(t.At.C * 1e12, "0.#")} pF", $"{t.At.Count} × {F(t.At.Mil, "0.#")} mil, {F((Networks.WireL(p4, state, $"{t.Name.ToLowerInvariant()} 2f0") ?? t.At.L) * 1e9, "0.00#")} nH", $"{F(t.At.At, "0.00")} × 2f0" })])));

        // ── the models under every number ──
        ReportModels.Transistor? fet = null;
        if (models && inp.Model is { Length: > 0 } modelFile)
            try { fet = ReportModels.Transistor.Read(Path.IsPathRooted(modelFile) ? modelFile : Path.Combine(workspace, modelFile)); }
            catch (Exception e) when (e is IOException or FormatException or System.Text.Json.JsonException or InvalidDataException or UnauthorizedAccessException) { open.Add($"The transistor model's own description was not read: {e.Message}"); }
        bool lagOn = fet is { HasTraps: true } && ReportModels.On(cells, "DrainLag") && ReportModels.On(cells, "GateLag"), corrected = dpds.Length > 0;
        string dies = $"Off: dies held at {F(inp.DieTempC, "0")} °C";
        Slide("Models", fet is null ? "Level 1 transistors: no model was given." : $"{fet.Name}; trapping {(fet.HasTraps ? lagOn ? "on" : "off" : "is not in the model")}, self-heating off.", [1],
            Item(0, "What each part is calculated from", Table(["Part", "Model", "Type"],
            [
                ["Transistors", fet?.Name ?? "level 1", fet is null ? "Piecewise-linear current with a knee, constant capacitances" : fet.Kind + $"; scaled to {F(p4.Design.Main.Mm, "0.##")} and {F(p4.Design.Peaking.Mm, "0.##")} mm by fingers"],
                ["Bond wires", "wBond", "Partial inductances from each wire's shape, with every mutual; no EM solve"],
                .. onBoard ? new[] { new[] { "Board lines", "microstrip lines, steps, bends, tees", "Closed-form equations with loss and dispersion; no EM solve" } } : [],
                .. module ? new[] { new[] { "Laminate lines, vias", "microstrip lines, steps, bends, tees; vias", "Closed-form equations with loss and dispersion; no EM solve" } } : [],
                ["Capacitors, resistors", "lumped", "Ideal value with the series resistance and inductance the design states"],
                Networks.Leadless || module ? ["Die temperature", "assumed", $"{F(inp.DieTempC, "0")} °C; no model yet of the {(module ? "copper bars under the dies" : "thermal pad, its vias or coin")}"] : ["Solder and die temperature", "equations", "Heat flow through the flange's layers; no 3D FEM solve of this design"],
                ["Wire and trace temperature", "equations", "One-dimensional conduction, from harmonic-balance currents; no 3D FEM solve"],
            ])),
            fet is null ? null : Item(0, "Memory effects in the transistor model", Table(["Effect", "In the model", "Power, efficiency and gain slides", corrected ? "DPD slide" : averages.Length > 0 ? "Average performance slide" : "DPD slide (not run)"],
            [
                ["Trapping", fet.Traps, !fet.HasTraps ? "—" : lagOn ? "On, settled at each drive level" : "Off", !fet.HasTraps ? "—" : lagOn ? "On, followed in time" : "Off"],
                ["Self-heating", fet.HasHeat ? "thermal network" : "none in the model", dies, dies],
            ])));

        // ── pictures ──
        string unseen = module ? "airbox,ports" : "Mould compound,airbox,ports";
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
            Slide("Pins", "From above, through the module." + (lam.Pins.Any(q => q.Name == "NC") ? " The NC pins are not connected, on purpose." : ""), [1], Picture(0, null, ["render", Draw("doherty-report-pins.clay", ModulePictures.Pins(lam))]));
            Slide("Supply and gate routes", $"On {lam.Board.Bias}, from the via at each part to the via at its pin; widths in mm. No bond wire goes to a pin.", [1.6, 1],
                Picture(0, null, ["render", Draw("doherty-report-routes.clay", ModulePictures.Routes(lam))]),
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
                foreach (var (what, mark) in new[] { ("driver", "XD1"), ("main, final stage", "XM1"), ("peaking, final stage", "XP1") })
                    Slide($"Cross-section: {what}", "The laminate and the copper bar vias that carry the die's heat and source current to the ground pad.", [1], Picture(0, null, [.. Sheet(laminate, "die-section"), "--part", mark]));
            Slide("Wires and the bonding tool", "The chips are soldered first, then the dies attached, then the wires bonded. The tool: 150 µm wide at its tip, opening 30°.", [1],
                Picture(0, null, ["render", Draw("doherty-report-side.clay", ModulePictures.Side(lam, 2))]));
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
            foreach (var (device, mark) in new[] { ("main", "M"), ("peaking", "P") })
                Slide($"Assembly drawing 2: {device} wires from the side", "Numbered in the order they are bonded; the dashed cones are the bonding tool at the feet.", [1], Picture(0, null, [.. Assembly(built, "package-side"), "--wires", mark]));
            Slide("In-package parts and wire bonds", "Span is foot to foot in plan; loop is the crest above the lower foot.", [1],
                Picture(0, "Parts", Assembly(built, "package-bom"), 0.45), Picture(0, "Wire bonds", Assembly(built, "wire-table"), 0.55));
            Slide("Assembly drawing 2: every wire", "Both feet of each wire, from the package's centre.", [1], Picture(0, null, Assembly(built, "wire-list")));
        }
        if (onBoard)
        {
            Slide("Board", $"{Path.GetFileNameWithoutExtension(inp.PcbTech)}: splitter and input match at the left, {(Networks.Combiner(inp) is null ? "combiner" : "output match")} at the right.", [1],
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
        if (models && !module)
            for (int k = 0; k < 2; k++)
            {
                string which = k == 0 ? "Main" : "Peaking";
                if (TuneStep.Device(inp, id, s, k, inp.MainVgs, 0.6 * f0, 1.7 * f0, 331, messages) is not { } d) return;
                string z = Path.Combine(Designer.Staging, $"doherty-report-z{k}.npy");
                static double Db(Complex v) => 20 * Math.Log10(v.Magnitude);
                Npy.Write(z, "freq", "Hz", d.F, ("Rin", [.. d.Zin.Select(v => v.Real)]), ("Xin", [.. d.Zin.Select(v => v.Imaginary)]), ("Rout", [.. d.Zout.Select(v => v.Real)]), ("Xout", [.. d.Zout.Select(v => v.Imaginary)]),
                    ("S11", [.. d.S.Select(m => Db(m[0, 0]))]), ("S22", [.. d.S.Select(m => Db(m[1, 1]))]));
                double zi = TuneStep.Resonance(d.F, d.Zin), zo = TuneStep.Resonance(d.F, d.Zout);
                string G(double f) => double.IsFinite(f) && f > 0 ? F(f / 1e9, "0.00") + " GHz" : "outside the sweep";
                int[] at = [.. fs.Select(f => Enumerable.Range(0, d.F.Length).MinBy(i => Math.Abs(d.F[i] - f)))];
                string Zs(Complex v) => $"{F(v.Real, "0.0")}{(v.Imaginary < 0 ? "−" : "+")}j{F(Math.Abs(v.Imaginary), "0.0")} Ω";
                string bias = $"VDD {F(vdd[k], "0")} V, IDQ {Idq(taken[k], k)} ({F(1000 * taken[k], "0")} mA), VGS {F(inp.MainVgs, "0.00")} V. ";
                Slide($"{which} device at the package leads", bias + $"Input resonance {G(zi)}{(zi > hi ? ", above the band" : "")}; output resonance {G(zo)}{(zo < lo ? ", below the band" : "")}.", [1, 1, 1],
                    Picture(0, "S11 and S22", ["plot", d.Path, "--type", "smith", "--trace", "cube=S,i=1,j=1,label=S11", "--trace", "cube=S,i=2,j=2,label=S22"]),
                    Item(0, null, Rows(fs, ["Zin", "Zout", "μ", "μ′", "MAG or MSG"], [[.. at.Select(i => Zs(d.Zin[i]))], [.. at.Select(i => Zs(d.Zout[i]))], [.. at.Select(i => F(TuneStep.Mu(d.S[i]).Load, "0.00"))], [.. at.Select(i => F(TuneStep.Mu(d.S[i]).Source, "0.00"))], [.. at.Select(i => F(d.Gain[i], "0.0") + " dB")]])),
                    Picture(1, "Zin, Ω", ["plot", z, "--freq-unit", "GHz", "--trace", "cube=Rin,label=R", "--trace", "cube=Xin,label=X", "--ylabel", "Zin, Ω", "--legend", "below"]),
                    Picture(2, "Zout, Ω", ["plot", z, "--freq-unit", "GHz", "--trace", "cube=Rout,label=R", "--trace", "cube=Xout,label=X", "--ylabel", "Zout, Ω", "--legend", "below"]),
                    Text(1, null, $"This device alone, the other pinched off; 50 Ω on the other port; {(k == 1 ? $"at the main's gate voltage, since at its own ({F(inp.PeakVgs, "0.00")} V{Own(1)}) it has no small-signal gain; " : "")}dies at {F(inp.DieTempC, "0")} °C."));

                // the same device from near DC: where it is stable is asked over all of it, and its dips against 50 Ω are read off a level
                if (TuneStep.Device(inp, id, s, k, inp.MainVgs, 1e7, 2 * f0, 801, messages, "doherty-device-wide") is not { } wide) return;
                var mu = wide.S.Select(TuneStep.Mu).ToArray();
                string m = Path.Combine(Designer.Staging, $"doherty-report-mu{k}.npy");
                Npy.Write(m, "freq", "Hz", wide.F, ("mu", [.. mu.Select(v => v.Load)]), ("mup", [.. mu.Select(v => v.Source)]));
                var weak = Below(wide.F, mu);
                double inBand = at.Min(i => Math.Min(TuneStep.Mu(d.S[i]).Load, TuneStep.Mu(d.S[i]).Source));
                string Dip(int i, int j) => $"{F(d.F[Enumerable.Range(0, d.F.Length).MinBy(q => d.S[q][i, j].Magnitude)] / 1e9, "0.00")} GHz";
                Slide($"{which} path: resonances and stability", bias + (weak.Length == 0 ? "μ and μ′ above 1 from 10 MHz to twice the band" : $"μ and μ′ below 1 {weak}") + $"; at least {F(inBand, "0.00")} in band.", [1, 1],
                    Picture(0, "S11 and S22, dB", ["plot", z, "--freq-unit", "GHz", "--trace", "cube=S11,label=S11,color=red", "--trace", "cube=S22,label=S22,color=blue", "--ylabel", "dB", "--legend", "below"]),
                    Picture(1, "μ and μ′", ["plot", m, "--freq-unit", "GHz", "--trace", "cube=mu,label=μ (load),color=red", "--trace", "cube=mup,label=μ′ (source),color=blue", "--ylabel", "μ", "--axis", "y:range=-1:1.5,step=0.5", "--legend", "below"]),
                    Text(0, null, $"Against 50 Ω, S11 is lowest at {Dip(0, 0)} and S22 at {Dip(1, 1)}. The resistance peaks at {G(zi)} at the input and {G(zo)} at the output."),
                    Text(1, null, "At the package leads. Above 1 is unconditionally stable. The other device is pinched off; the board's gate feed resistor is not in this."));
                if (weak.Length > 0) open.Add($"The {which.ToLowerInvariant()} path alone has μ below 1 {weak} at the package leads.");
                if (!(zi > hi)) open.Add($"The {which.ToLowerInvariant()} input does not resonate above the band.");
                if (!(zo < lo)) open.Add($"The {which.ToLowerInvariant()} output does not resonate below the band.");
            }

        // ── the amplifier over drive ──
        Slide("Drain efficiency and gain over drive", $"{F(cw.Min(), "0.0")} to {F(cw.Max(), "0.0")} % at {F(Dbm(average), "0.0")} dBm across the band.", [1, 1, 1],
            Picture(0, "Drain efficiency", Over(inp, sweeps, "eff", w => [.. w.Pout.Zip(w.Pdc, (p, d) => 100 * p / d)], "Drain efficiency, %")),
            Picture(1, "AM-AM", Over(inp, sweeps, "gain", w => w.Gain, "Gain, dB")),
            Picture(2, "AM-PM", Over(inp, sweeps, "pm", w => w.Phase, "Phase, °")));

        if (models) LoadlineSlide(inp, id, bench, fs, Slide, open, messages);
        bool whole50 = onBoard || module;       // between 50 Ω connectors, or a module's pads
        if (models && whole50) GateSlide(inp, id, bench, product, fs, Slide, messages);

        // ── each path by itself, between the board's 50 Ω lines ──
        double? paths = models && whole50 ? PathSlide(inp, id, bench, f0, lo, hi, k => $"IDQ {Idq(taken[k], k)}", File(board, "layout", ".clay") is { } clay ? Sheet(clay, "board-planes") : null, Slide, open, messages) : null;

        Designer.Stage("Report: stability on the board", 0.38, 0.41, 3);
        if (whole50 && Small(inp, id, bench, f0, messages) is { } small)
        {
            var (low, weak) = (small.F.Zip(small.Mu).Where(m => m.First < 0.5 * f0).Min(m => m.Second), small.F.Zip(small.Mu).Where(m => m.Second < 1).Select(m => m.First).ToArray());
            // μ below 1 alone does not oscillate: the other port's termination has to reflect enough to close the loop
            const double Most = 20;
            string hold = small.Vswr >= Most ? $"No oscillation with both ports at {F(Most, "0")}:1 VSWR at once, at any phase." : $"No oscillation with both ports at up to {F(small.Vswr, "0.0")}:1 VSWR at once, at any phase and frequency.";
            if (small.Vswr < 3) open.Add($"The board can oscillate with both ports above {F(small.Vswr, "0.0")}:1 VSWR.");
            Slide("Stability of the board", weak.Length == 0 ? "Unconditionally stable from 10 MHz to twice the band." : $"μ below 1 from {F(weak.Min() / 1e9, "0.00")} to {F(weak.Max() / 1e9, "0.00")} GHz; {(low >= 1 ? "stable" : "not stable")} below half the band.", [1, 1],
                Picture(0, "S-parameters, dB", ["plot", small.File, "--freq-unit", "GHz", "--trace", "cube=S21", "--trace", "cube=S11", "--trace", "cube=S22", "--y", "-30:20"]),
                Picture(1, "μ and μ′ at the board's connectors", ["plot", small.File, "--freq-unit", "GHz", "--trace", "cube=mu,label=μ (load),color=red", "--trace", "cube=mup,label=μ′ (source),color=blue", "--ylabel", "μ", "--axis", "y:range=0:3,step=0.5", "--legend", "below"]),
                Text(0, null, "Small signal, both devices at their own bias, dies cool."), Text(1, null, hold));
            if (weak.Length > 0) open.Add($"μ is below 1 from {F(weak.Min() / 1e9, "0.00")} to {F(weak.Max() / 1e9, "0.00")} GHz at the board's connectors.");
        }
        bool? whole = models && whole50 ? WholeSlide(inp, id, bench, f0, Slide, open, messages) : null;
        if (paths is { } needs && inp.PathStable && !PathMet(needs, whole, inp.PathLoss)) open.Add(PathOpen(needs, whole, inp.PathLoss));
        results.Add((JsonNode)PathFigure(inp.PathStable, paths, whole, inp.PathLoss));

        // ── what the transistors see round DC ──
        if (models && whole50 && Baseband(inp, id, bench, product, f0, average, At(lineup[1].Pout, lineup[1].Gain, average), state, messages) is { } bb)
        {
            string tones = $"Equal, {F(Dbm(average), "0.0")} dBm average together, round {Mhz(f0)} MHz, {F(bb.Spacings[0] / 1e6, "0")} to {F(bb.Spacings[^1] / 1e6, "0")} MHz apart; voltage over current at the difference frequency.";
            string carrier = bb.Envelope is { } e ? $" The same ratio from the circuit envelope run of the DPD at {Mhz(e)} MHz." : "";
            string Low(Curve c) => c.Below1 is { } b ? $"below 1 Ω to {Mhz(b)} MHz" : "below 1 Ω throughout";
            // the figure a designer looks for first, and nothing else
            string First(Curve main, Curve peaking) => $"{(main.First is { } m ? Mhz(m.F) : "none")} / {(peaking.First is { } p ? Mhz(p.F) : "none")} MHz";
            string Head(string name, Curve c) => c.First is { } p ? $"{name}: {F(p.Ohms, p.Ohms < 10 ? "0.0" : "0")} Ω at {Mhz(p.F)} MHz" : name;
            var page = Page("Baseband impedance", $"First resonance, main / peaking: drain {First(bb.Out[0], bb.Out[1])}, gate {First(bb.Out[2], bb.Out[3])}", [1, 1],
                Picture(0, Head("Main drain", bb.Out[0]), bb.Plot(0)), Picture(1, Head("Main gate", bb.Out[2]), bb.Plot(2)),
                Picture(0, Head("Peaking drain", bb.Out[1]), bb.Plot(1)), Picture(1, Head("Peaking gate", bb.Out[3]), bb.Plot(3)));
            page["large"] = true;
            slides.Add(page);
            bool probe = bb.Lead.Any(c => c.Ohms.Any(double.IsFinite));
            Slide("Baseband impedance: values and conditions", $"Main drain {Low(bb.Out[0])}, peaking drain {Low(bb.Out[1])}.", [1, 1],
                Item(0, "At the dies, transistors out", bb.Table(bb.Out)), probe ? Item(1, "At the package leads, coaxial probe", bb.Table(bb.Lead)) : null,
                Text(0, "Transistors out", "Looking from the die's pads into the wires, package and board, both dies removed, small signal. The first resonance is read here: the lowest peak that stands a quarter above the dip after it."),
                Text(0, "Transistors in", "The same place with both dies there at their own bias."),
                !probe ? null : Text(1, "Coaxial probe", "At one lead at a time, between package and board, with the supplies on and no RF. The bond wires stand between it and the die, so its peaks are not the die's."),
                Text(0, "Two tones", tones + " It includes what the other die's current adds, and is left out where the die's own current makes under half of the voltage. Drains only."),
                carrier.Length > 0 ? Text(1, "Modulated signal", carrier.Trim() + " Drains only.") : null);
        }

        // ── heat ──
        bool solder = false;
        if (models && !module && SolderSlide(inp, h, sweeps, npy, results, open) is { } joint) { slides.Add(joint); solder = true; }
        if (models && Heat(inp, lineup, npy) is { } heat)
        {
            double hottest = heat.Wires.Max(w => w.Over.Max());
            bool cool = hottest <= inp.WireLimit;
            double[][] powers = [.. lineup.Select(w => w.Pout)];
            double[] swept = [.. sweeps.Select(w => w.F)];
            string wireModel = $"Equations, not FEM: heat flow in one dimension along each wire. The heat is each wire's own current from harmonic balance, DC and harmonics, with resistance rising with temperature. Feet held at {F(inp.PadTempC, "0")} °C{(cells.Any(c => c.Cnl.Contains(" MouldK=", StringComparison.Ordinal)) ? "; the mould compound cools them too" : "")}.",
                   traceModel = $"Equations, not FEM: at each place on a line, its conductor and dielectric loss from harmonic balance against conduction through the laminate to the board's base at {F(inp.BoardTempC, "0")} °C (heat sink {F(inp.SinkC, "0")} °C). Heat does not spread between lines.",
                   signalText = $"{F(Dbm(average), "0.0")} dBm average modulated signal, {F(inp.Distribution.PaprDb, "0.0")} dB peak to average; ";
            if (ReportModels.Profiles(npy, ReportModels.Wires, swept, powers, inp.PadTempC, average, inp.Distribution, l => l[(l.LastIndexOf(':') + 1)..]) is { } wiresAlong && File(product, "3d", ".c3d") is { } inside)
            {
                bool Output(string w) => w.StartsWith("MD", StringComparison.Ordinal) || w.StartsWith("PD", StringComparison.Ordinal);
                string temps = ReportModels.Write("doherty-report-wires.json", "Wire temperature, °C", "wires", wiresAlong);
                string[] Zoom(char k) => [.. Solid(inside), "--margin", "0.01", "--heat", temps, "--focus", string.Join(',', wiresAlong.Names.Where(Output).Select(w => w[..w.IndexOf('/')]).Distinct().Where(a => a[0] == k))];
                Slide("Bond wire temperature", $"Hottest: {wiresAlong.Names[wiresAlong.Hottest][..wiresAlong.Names[wiresAlong.Hottest].IndexOf('/')]}, {F(wiresAlong.Max, "0")} °C; limit {F(inp.WireLimit, "0")} °C.", [1, 1],
                    Picture(0, "Main, output wires", Zoom('M')), Picture(1, "Peaking, output wires", Zoom('P')),
                    Text(0, "Temperature model", wireModel), Text(1, "Signal", signalText + $"{Mhz(wiresAlong.F)} MHz, the hottest of {fs.Length}."));
            }
            if (onBoard && File(board, "3d", ".c3d") is { } outside
                && ReportModels.Profiles(npy, ReportModels.Traces, swept, powers, inp.BoardTempC, average, inp.Distribution, l => l[(l.IndexOf(".XB.", StringComparison.Ordinal) is var i and >= 0 ? i + 4 : 0)..]) is { } tracesAlong)
            {
                Slide("Board trace temperature", $"Hottest: {Trace(tracesAlong.Names[tracesAlong.Hottest][(tracesAlong.Names[tracesAlong.Hottest].LastIndexOf('.') + 1)..])}, {F(tracesAlong.Max, "0")} °C, {F(tracesAlong.Max - inp.BoardTempC, "0")} °C above the board's base at {F(inp.BoardTempC, "0")} °C.", [1],
                    Picture(0, null, [.. Solid(outside, "--view-dir", "top"), "--margin", "0.01", "--heat", ReportModels.Write("doherty-report-traces.json", "Trace temperature, °C", "traces", tracesAlong)]),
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
                Text(1, "Temperature model", "Wires and traces: one-dimensional conduction equations at each harmonic-balance drive level, then averaged over the signal's envelope. No 3D FEM thermal solve, no circuit envelope, and the heat does not change the circuit."),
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
            var by = which == "Line-up" ? lineup : sweeps;
            double[] fr = [.. runs1.Select(r => (double)r["f"]!)], de = [.. runs1.Select(r => (double)r["de"]!)];
            // the same amplifier with DPD, where it was run: each frequency's column beside the one without
            var with = which == "Final stage alone" ? [] : dpds.Where(d => Emissions.Carrier(d).ChannelMHz == (double)state!["average"]!["channel"]!).SelectMany(d => (JsonArray)d["runs"]!).OfType<JsonObject>().Where(r => r["states"]?[1]?["aclrLower"] is not null)
                .Select(r => { var a = (JsonObject)r["states"]![1]!.DeepClone(); a["f"] = (double)r["f"]!; a["pout"] = (double)a["poutDbm"]!; return a; }).ToArray();
            bool all = fr.All(f => with.Any(r => Math.Abs((double)r["f"]! - f) < 1e6));
            var shownRuns = runs1.SelectMany(r => new[] { r }.Concat(with.Where(a => Math.Abs((double)a["f"]! - (double)r["f"]!) < 1e6))).ToArray();
            // the same power sweep the other slides use, over this run's own output
            double[] quasi = [.. shownRuns.Select(r => { if (r["ratio"] is null) return double.NaN; var w = by.MinBy(x => Math.Abs(x.F - (double)r["f"]!))!; return Math.Abs(w.F - (double)r["f"]!) < 2e6 ? 100 * TuneStep.Averaged(w.Pout, w.Pdc, Math.Pow(10, (double)r["pout"]! / 10 - 3), AverageStep.Signal(r)) : double.NaN; })];
            string[] Row(string what, Func<JsonObject, int, string> of) => [what, .. shownRuns.Select((r, i) => of(r, i))];
            string N(JsonObject r, string key, string f) => r[key] is { } v ? F((double)v, f) : "—";
            var lines = new List<string[]>
            {
                Row("Average output power, dBm", (r, _) => N(r, "pout", "0.0")), Row("Gain at the average, dB", (r, _) => N(r, "gain", "0.0")),
                Row(which == "Line-up" ? "Efficiency of the line-up, %" : "Drain efficiency, %", (r, _) => N(r, "de", "0.0")), Row("From the one-tone sweep over the same signal, %", (_, i) => double.IsNaN(quasi[i]) ? "-" : F(quasi[i], "0.0")),
                Row("Peak to average, drive / output, dB", (r, _) => $"{N(r, "paprIn", "0.0")} / {N(r, "paprOut", "0.0")}"), Row("Peak output power reached, dBm", (r, _) => N(r, "peak", "0.0")),
                Row("Supply current, main / peaking, A", (r, _) => $"{N(r, "main", "0.000")} / {N(r, "peaking", "0.000")}"),
            };
            if (runs1[0]["driver"] is not null) lines.Add(Row("Supply current, driver, A", (r, _) => N(r, "driver", "0.000")));
            lines.Add(Row("EVM, %", (r, _) => N(r, "evm", "0.0")));
            lines.Add(Row("ACLR lower / upper, dBc", (r, _) => $"{N(r, "aclrLower", "0.0")} / {N(r, "aclrUpper", "0.0")}"));
            string[] shown = ["red", "blue", "green"];
            var argv = new List<string>();
            for (int i = 0; i < runs1.Length; i++)
            {
                string file = Path.Combine(Designer.Staging, $"doherty-report-average{which.Length}-{i}.npy");
                Npy.Write(file, "freq", "Hz", [.. ((JsonArray)runs1[i]["offset"]!).Select(v => 1e6 * (double)v!)], ("Out", [.. ((JsonArray)runs1[i]["spectrum"]!).Select(v => (double)v!)]));
                argv.AddRange(i == 0 ? ["plot", file, "--freq-unit", "MHz", "--trace", $"cube=Out,label={Mhz(fr[i])} MHz,color={shown[i % 3]}"] : ["--trace", $"file={file},cube=Out,label={Mhz(fr[i])} MHz,color={shown[i % 3]}"]);
            }
            double channel = (double)state!["average"]!["channel"]!;
            Slide($"Average performance, NR {F(channel, "0")} MHz" + (which.Length > 0 ? $": {which.ToLowerInvariant()}" : ""), $"{F(de.Min(), "0.0")} % at {F((double)state["average"]!["pout"]!, "0.0")} dBm" + (fr.Length > 1 ? ", worst in band" : $", {Mhz(fr[0])} MHz") + (with.Length == 0 ? "; no DPD." : all ? $" without DPD; {F(with.Min(r => (double)r["de"]!), "0.0")} % with it." : $" without DPD; DPD was run at {string.Join(" and ", with.Select(r => Mhz((double)r["f"]!)))} MHz only."), [with.Length > 0 ? 2.1 : 1.15, 1],
                Item(0, null, Table(["MHz", .. shownRuns.Select(r => Mhz((double)r["f"]!) + (with.Contains(r) ? ", DPD" : ""))], lines)),
                Text(0, null, $"Circuit envelope of the whole amplifier: one NR {F(channel, "0")} MHz carrier, 30 kHz, 64QAM, crest reduced to {F((double)state["average"]!["crest"]!, "0.0")} dB, {F((double)state["average"]!["ms"]!, "0.###")} ms{((double)state["average"]!["ms"]! < 0.05 ? " (one OFDM symbol, not a whole slot)" : "")}, set to the average power. "
                    + "Supply power and currents are the run's own averages; traps are followed in time where the model has them."),
                Picture(1, "Output spectrum, no DPD", [.. argv, "--xlabel", "Offset, MHz", "--ylabel", "Spectrum, dB", "--y", "-80:5", "--legend", "below"]));
            if (which != "Line-up" && with.Length > 0 && all) results.Add((JsonNode)Figure($"{F(with.Min(r => (double)r["de"]!), "0.0")} %", $"Efficiency with DPD{(fr.Length > 1 ? ", worst" : $", {Mhz(fr[0])} MHz")}", $"goal {F(inp.Floor, "0")} %", with.Min(r => (double)r["de"]!) >= inp.Floor));
            else if (which != "Line-up") results.Add((JsonNode)Figure($"{F(de.Min(), "0.0")} %", $"Efficiency, envelope{(fr.Length > 1 ? ", worst" : $", {Mhz(fr[0])} MHz")}", $"goal {F(inp.Floor, "0")} %", de.Min() >= inp.Floor));
            double[] off = [.. shownRuns.Zip(quasi, (a, b) => (double)a["de"]! - b).Where(double.IsFinite)];
            if (off.Length > 0 && off.Max(Math.Abs) > 1) open.Add($"{(which.Length > 0 ? which + ": e" : "E")}nvelope and one-tone averages differ by {F(off.MaxBy(Math.Abs), "+0.0;-0.0")} points of efficiency.");
        }

        // ── DPD, from its own button ──
        foreach (var dpd in dpds)
        {
            var runs = (JsonArray)dpd["runs"]!;
            string wide = F(Emissions.Carrier(dpd).ChannelMHz, "0"), nr = $"NR {wide} MHz", tell = dpds.Length > 1 ? $", {nr}" : "";
            var pictures = new List<JsonObject?>();
            var rows = new List<string[]>();
            var estimates = new List<string>();
            double worst = double.NegativeInfinity;
            int n = 0;
            foreach (var r in runs.OfType<JsonObject>())
            {
                double[] D(string key) => [.. ((JsonArray)r[key]!).Select(v => (double)v!)];
                string at = Mhz((double)r["f"]!), file = Path.Combine(Designer.Staging, $"doherty-report-dpd{wide}-{n}.npy");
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
                if (Math.Abs(fs[near] - (double)r["f"]!) < 1e6) estimates.Add($"{F(over[near], "0.0")} % at {at} MHz");
                n++;
            }
            string goal = worst <= inp.AclrDbc ? "meets" : "misses", ran = string.Join(" and ", rows.Select(r => r[0]));
            // a frequency of the band without its run is said, never filled in
            string[] without = [.. fs.Where(f => runs.OfType<JsonObject>().All(r => Math.Abs((double)r["f"]! - f) >= 1e6)).Select(Mhz)];
            if (without.Length > 0) open.Add($"DPD{(dpds.Length > 1 ? $" with {nr}" : "")} was not run at {string.Join(" and ", without)} MHz.");
            var out1 = inp.Emission ? runs.OfType<JsonObject>().Select(r => (At: Mhz((double)r["f"]!), Before: Emissions.Of(r, 0, inp.EmissionOffset), After: Emissions.Of(r, 1, inp.EmissionOffset))).ToArray() : [];
            string past = F(inp.EmissionOffset, "0.#");
            var carrier = Emissions.Carrier(runs.OfType<JsonObject>().First());
            static string PerMhz(double v) => $"{F(v, "0.0")} dBm/MHz";
            if (out1.Length > 0 && out1.Max(e => Math.Max(e.After.At, e.After.Worst)) is var over1 && over1 > inp.EmissionLimit)
                open.Add($"Emission outside the channel{(dpds.Length > 1 ? $", {nr}," : "")} is {F(over1, "0.0")} dBm/MHz with DPD, {F(over1 - inp.EmissionLimit, "0.0")} dB over the {F(inp.EmissionLimit, "0.#")} dBm/MHz limit, before any filter after the amplifier.");
            results.Add((JsonNode)Figure($"{F(worst, "0.0")} dBc", n > 1 ? without.Length > 0 ? $"ACLR with DPD, worst of {ran} MHz{tell}" : $"ACLR with DPD{(tell.Length > 0 ? tell : ", worst")}" : $"ACLR with DPD, {rows[0][0]} MHz{tell}", $"goal {F(inp.AclrDbc, "0")} dBc", worst <= inp.AclrDbc));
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
                Text(0, null, (n > 1 ? $"{ran} MHz, " + ((string?)dpd["conditions"] ?? "").Split(" MHz, ", 2)[^1] : (string?)dpd["conditions"] ?? "").Replace("\n", "; ")),
                learning.Length > 0 ? Item(0, "Iterations", Table(["Iteration", .. learnt.SelectMany(l => new[] { $"{l.At} MHz: ACLR lower / upper, dBc", "EVM %", "Pout dBm" })], learning)) : null,
                papr.Length > 0 ? Text(0, null, papr) : null,
                out1.Length > 0 ? Item(0, "Emission outside the channel, dBm/MHz", Table(["MHz", $"{past} MHz offset, before DPD", $"{past} MHz offset, after DPD", "Highest, before DPD", "Highest, after DPD", "Limit"],
                    [.. out1.Select(e => (string[])[e.At, PerMhz(e.Before.At), PerMhz(e.After.At), PerMhz(e.Before.Worst), PerMhz(e.After.Worst), PerMhz(inp.EmissionLimit)])])) : null,
                Text(0, null, $"ACLR: {F(carrier.ChannelMHz, "0")} MHz offset, channel and adjacent channel each over {F(carrier.OccupiedMHz, "0.00")} MHz (NR {F(carrier.ChannelMHz, "0")} MHz, 30 kHz)."
                    + (out1.Length > 0 ? $" Emission: measured in a 1 MHz bandwidth. {past} MHz offset is from the channel edge, {F(carrier.ChannelMHz / 2 + inp.EmissionOffset, "0.#")} MHz from the carrier, the worse side; highest is anywhere beyond the first 1 MHz from the edge.{(fs[^1] < 2.2e9 ? " Limit: FCC, 47 CFR 27.53(h)." : "")} At the amplifier's connector, with no filter after it." : "")),
                    estimates.Count > 0 ? Text(0, null, $"Drain efficiency here is the envelope run's. The result slide's ({string.Join(", ", estimates)}) is an estimate from the one-tone sweep.") : null]);
            if (goal == "misses") open.Add($"ACLR after DPD{(dpds.Length > 1 ? $" with {nr}" : "")} is {F(worst - inp.AclrDbc, "0.0")} dB short of {F(inp.AclrDbc, "0")} dBc.");
        }
        if (dpds.Length == 0 && averages.Length == 0)
        {
            results.Add((JsonNode)new JsonObject { ["value"] = "-", ["label"] = "ACLR with DPD", ["goal"] = "not run" });
            open.Add(otherDesign ? "The design changed since DPD was run: run it again for spectra." : "DPD has not been run (Run DPD on the Linearized step), so there are no spectra here.");
        }

        Slide("Assumptions and open items", null, [1, 1],
            Bullets(0, "Open", open.Count > 0 ? open : ["None."]),
            Bullets(1, "Assumed", [
                "Bond wires are calculated from their shape (wBond); no EM solve on the wires or the board yet.",
                models ? $"Transistors: {Path.GetFileName(inp.Model)}, scaled by fingers." : "Transistors are level 1: no model was given.",
                $"Dies at {F(inp.DieTempC, "0")} °C; the drain supply and the gate supplies are ideal behind their feeds.",
                .. solder ? new[] { SolderJoint(inp) } : []]));

        Designer.Stage("Report: drawing the slides", 0.72, 1);
        string band = string.Join(", ", inp.BandRanges.Select(b => $"{Mhz(b.Low)}–{Mhz(b.High)} MHz"));
        var deck = new JsonObject
        {
            ["title"] = name.Contains("Doherty", StringComparison.OrdinalIgnoreCase) ? $"{name} design review" : $"{name}: Doherty design review", ["subtitle"] = $"{band}, {F(Dbm(peak), "0.0")} dBm peak, {F(Dbm(average), "0.0")} dBm average\n{Housed(inp, module)}", ["footer"] = band, ["note"] = $"Dimensions in {units switch { "mil" => "mils (0.001 inch)", "um" => "µm", _ => "mm" }} unless marked", ["slides"] = slides,
        };
        var reply = Designer.Host(id, Designer.OnBar(new JsonObject { ["call"] = "report", ["name"] = $"{name} design review", ["deck"] = deck }));
        if ((string?)reply["error"] is { } err) { Error($"Report: {err}"); return; }
        messages.Add(Designer.Msg("info", $"Report written: {(string?)reply["report"]}"));
    }

    // ── runs ────────────────────────────────────────────────────────────────────

    private static (Sweep[] Sweeps, Npy Npy)? Drives(Inputs inp, JsonNode? id, string cnl, string? product, double[] fs, JsonArray messages)
    {
        Designer.Stage("Report: power, efficiency and heating over drive", 0.01, 0.13);
        string text = string.Join('\n', cnl.Split('\n').Select(l =>
            l.StartsWith("analysis SWF", StringComparison.Ordinal) ? $"analysis SWF type=parametric_sweep Var=RFfreq Start={F(fs[0], "R")} Stop={F(fs[^1], "R")} Step={F((fs[^1] - fs[0]) / (fs.Length - 1), "R")} Inner=SWD"
            : l.StartsWith("analysis SWD", StringComparison.Ordinal) ? "analysis SWD type=parametric_sweep Var=vn Start=0.05 Stop=1.6 Step=0.05 Inner=HB1"
            : l.StartsWith("analysis HB1", StringComparison.Ordinal) ? "analysis HB1 type=hb Tone=RFfreq MaxHarm=4 FFTOverSample=4 Tol=1e-6 DriveStepping=IfNecessary" : l));
        // the traces' heating stands on the board, not on the dies; and what each device turns into heat is measured
        if (product is not null) text = BasebandBench.Heated(PackagedPlacement.OnBoardAt(text, inp.BoardTempC), product, 4);
        // a drive that finds no solution costs the whole sweep: the next steps begin from other points
        Npy? npy = null;
        var said = new JsonArray();
        foreach (string step in new[] { "0.05", "0.04", "0.032" })
        {
            said.Clear();
            if ((npy = TuneStep.Run(inp, id, text.Replace("Start=0.05 Stop=1.6 Step=0.05", $"Start={step} Stop=1.6 Step={step}", StringComparison.Ordinal), "doherty-report-drive", said, "Report")) is not null) break;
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

    /// <summary>What the module is made of: its dies and every part's value.</summary>
    private static void ModuleSlide(Inputs inp, ModuleSpec spec, Action<string, string, double[], JsonObject[]> slide)
    {
        var all = ModuleStep.Parts(inp, spec);
        int half = (all.Length + 1) / 2;
        slide("What it is", $"Driver, splitter, both final devices, combiner and output match in one {F(DohertyModule.Width * 1e3, "0")} × {F(DohertyModule.Height * 1e3, "0")} mm laminate of {spec.Board.Metals.Count} metals.", [1, 1],
        [
            Item(0, "Transistors", Table(["", "Gate width", "Bias"], [.. new[] { ("Driver", spec.Driver), ("Main", spec.Place.Models![0]), ("Peaking", spec.Place.Models[1]) }.Select(d => (string[])[d.Item1, $"{F(d.Item2.Fingers * 0.25, "0.##")} mm", $"{F(spec.Vdd, "0")} V, VGS {F(d.Item2.Vgs, "0.00")} V"])])),
            Item(0, "Parts and lines", Table(["Part", "", "Value"], [.. all[..half]])), Item(1, "Parts and lines", Table(["Part", "", "Value"], [.. all[half..]])),
        ]);
    }

    /// <summary>One quantity against output power, a curve to a frequency, up to the most power there is.</summary>
    private static string[] Over(Inputs inp, Sweep[] sweeps, string what, Func<Sweep, double[]> of, string label)
    {
        string[] colors = ["blue", "red", "green"];
        var argv = new List<string>();
        for (int i = 0; i < sweeps.Length; i++)
        {
            string file = Path.Combine(Designer.Staging!, $"doherty-report-{what}{i}.npy");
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
        double volts = all[0].GridV[^1], amps = Math.Ceiling(10 * all.Max(q => Math.Max(q.A.Max(), q.Curves.Max(c => c.Max()))) + 0.5) / 10;
        double[] refs = [.. new[] { all.Take(3), all.Skip(3) }.Where(q => q.Any()).Select(q => ReviewStep.Reference([.. q.Select(v => v.Loads)]))];
        string Zs(Complex v) => $"{F(v.Real, "0.0")}{(v.Imaginary < 0 ? "−" : "+")}j{F(Math.Abs(v.Imaginary), "0.0")}";
        (string Name, string Glyph, string Color)[] harmonics = [("f0", "circle", "blue"), ("2f0", "triangle", "red"), ("3f0", "square", "green")];
        JsonObject[] Items(int k, string head, string color, int column = -1)
        {
            var q = all[k];
            double z0 = refs[k / 3];
            if (column < 0) column = k;
            string line = Path.Combine(Designer.Staging!, $"doherty-report-ll{k}.npy"), iv = Path.Combine(Designer.Staging!, $"doherty-report-iv{k}.npy");
            Npy.Write(line, "Vds", "V", [.. q.V, q.V[0]], ("ll", [.. q.A, q.A[0]]));
            // every curve in one trace, there and back: they meet at 0 V, where none conducts, and past the plot's right edge
            double[] beyond = [.. q.GridV, 2 * volts];
            Npy.Write(iv, "Vds", "V", [.. q.Curves.SelectMany((_, n) => n % 2 == 0 ? beyond : beyond.Reverse())], ("iv", [.. q.Curves.SelectMany((c, n) => (double[])[.. c, c[^1]] is var a && n % 2 == 0 ? a : a.Reverse())]));
            var smith = new List<string>();
            for (int n = 0; n < 3; n++)
            {
                string file = Path.Combine(Designer.Staging!, $"doherty-report-z{k}{n}.npy");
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
        slide("Loadlines and loads at the intrinsic drain", $"Reference plane: the intrinsic drain to source, without Cds. One tone at {Mhz(fs[fs.Length / 2])} MHz, dies at {F(Loadlines.DieC(cnl), "0")} °C. Smith charts: {F(refs[0], "0")} Ω.", [1, 1, 1],
            [.. Items(0, "Main, peaking off (Zmod)", "blue"), .. Items(1, "Main, near full power (Zopt)", "blue"), .. Items(2, "Peaking, near full power (Zopt)", "red")]);
        // the driver's own scale: it is a small device, but A/mm and volts are the same axes
        if (all.Length > 4)
            slide("Driver: loadlines while the final stage's load is modulated", $"The driver's load is the final stage's input, which changes as the peaking device turns on. Driver {F(all[3].Mm, "0.##")} mm, one tone at {Mhz(fs[fs.Length / 2])} MHz. Smith charts: {F(refs[1], "0")} Ω.", [1, 1],
                [.. Items(3, $"Final backed off, {F(all[3].Dbm, "0.0")} dBm out", "orange", 0), .. Items(4, $"Final at full power, {F(all[4].Dbm, "0.0")} dBm out", "red", 1)]);
        if (all[1].Phasors.Node is not null) PhaseSlide(inp, id, cnl, fs[fs.Length / 2], all, slide, open, messages);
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
                string file = Path.Combine(Designer.Staging!, $"doherty-report-gate{k}{name}.npy");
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
        slide("Source impedance at the gates, to the second harmonic", $"From each gate pad back into the wires, package and board, transistors out. {string.Concat(low)}Smith charts: {F(z0, "0")} Ω.", [1, 1], [.. Items(0), .. Items(1)]);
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
        string file = Path.Combine(Designer.Staging!, "doherty-report-phase.npy");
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
    private static string Below(double[] f, (double Load, double Source)[] mu)
    {
        var runs = new List<(double A, double B)>();
        for (int i = 0; i < f.Length; i++)
        {
            if (Math.Min(mu[i].Load, mu[i].Source) >= 1) continue;
            if (runs.Count > 0 && i > 0 && runs[^1].B == f[i - 1]) runs[^1] = (runs[^1].A, f[i]); else runs.Add((f[i], f[i]));
        }
        return runs.Count == 0 ? "" : $"over {string.Join(", ", runs.Select(r => $"{F(r.A / 1e9, "0.00")}–{F(r.B / 1e9, "0.00")}"))} GHz";
    }

    /// <summary>μ and μ′ of each path between the board's own 50 Ω lines: the main with the peaking path cut from the node and with it there and off, and the
    /// peaking path with the main cut. The device looked at is at the main's class AB gate voltage.</summary>
    /// <returns>The input loss that would make every path unconditionally stable, dB, 0 when they are; null when it was not worked out.</returns>
    private static double? PathSlide(Inputs inp, JsonNode? id, string cnl, double f0, double lo, double hi, Func<int, string> idq, string[]? board, Action<string, string, double[], JsonObject[]> slide, List<string> open, JsonArray messages)
    {
        if (ReviewStep.Paths(inp, id, cnl, f0, lo, hi, 0.35, 0.38, messages) is not { } runs) return null;
        var parts = new List<JsonObject>();
        var weak = new List<string>();
        double needs = 0;
        foreach (var (i, (name, path, other, f, mu, least, at, gain, stands, loss)) in runs.Index())
        {
            string file = Path.Combine(Designer.Staging!, $"doherty-report-pathmu{i}.npy");
            Npy.Write(file, "freq", "Hz", f, ("mu", [.. mu.Select(v => v.Load)]), ("mup", [.. mu.Select(v => v.Source)]));
            string below = Below(f, mu);
            needs = Math.Max(needs, loss.Db);
            if (below.Length > 0) weak.Add(name.ToLowerInvariant());
            parts.Add(Picture(i, name, ["plot", file, "--freq-unit", "GHz", "--trace", "cube=mu,label=μ (load),color=red", "--trace", "cube=mup,label=μ′ (source),color=blue", "--ylabel", "μ", "--axis", "y:range=-1:2,step=0.5", "--legend", "below"]));
            parts.Add(Text(i, "Input loss needed: " + Loss(loss.Db) + (loss.Db > 0 ? $", at {F(loss.At / 1e9, "0.00")} GHz" : ""), (below.Length == 0 ? "Unconditionally stable." : $"Below 1 {below}; lowest {F(least, "0.00")} at {F(at / 1e9, "0.00")} GHz.")
                + $" {idq(path)}, VGS {F(inp.MainVgs, "0.00")} V{(other ? $"; peaking VGS {F(inp.PeakVgs, "0.00")} V" : "")}. At least {F(gain, "0.0")} dB in band. No oscillation with both ports at up to {F(stands, "0.0")}:1 VSWR at once."));
        }
        parts.Add(Text(0, "Reference planes", "Inputs, where the first 50 Ω line begins past the match and its DC block. Main output, where the 50 Ω line begins past the combiner. Peaking output, where it joins the main. The gate and drain feeds are in it."));
        parts.Add(Text(1, "Other path", "Connected and off, it loads the node as it does at low power. Disconnected, it is cut at the tee, with its device pinched off."));
        if (board is not null) parts.Add(Picture(2, "Where the planes are", [.. board, .. PathStability.Planes(cnl).SelectMany(p => new[] { "--plane", $"{p.At}={p.Label}" })], 0.4));
        slide("Stability of each path on the board", (!inp.PathStable ? "Not a requirement. " : inp.PathLoss > 0 ? $"Required, with at most {F(inp.PathLoss, "0.#")} dB of input loss. " : "Required. ") + (weak.Count == 0 ? "Each path is unconditionally stable from 10 MHz to twice the band." : double.IsFinite(needs) ? $"Input loss that would make every path unconditionally stable: {Loss(needs)}." : "No input loss makes every path unconditionally stable."), [1, 1, 1], [.. parts]);
        return needs;
    }

    // a path that needs less input loss than this to be unconditionally stable is a near miss, when the whole amplifier is unconditionally stable
    private const double NearLoss = 3;

    private static string Loss(double db) => double.IsInfinity(db) ? "none is enough" : db <= 0 ? "none" : db < 0.05 ? "< 0.1 dB" : F(db, "0.0") + " dB";

    /// <summary>Whether the paths meet the requirement: unconditionally stable as they are, or with no more than the <paramref name="allowed"/> dB of input loss
    /// and the whole amplifier unconditionally stable without it.</summary>
    internal static bool PathMet(double needs, bool? whole, double allowed) => needs == 0 || (needs <= allowed + 0.05 && whole == true);

    private static string PathOpen(double needs, bool? whole, double allowed) =>
        $"Required: each path unconditionally stable on the board{(allowed > 0 ? $" with at most {F(allowed, "0.#")} dB of input loss" : "")}. {(double.IsFinite(needs) ? $"It would take {Loss(needs)} of loss at the input" : "No loss at the input is enough")}{(whole == false ? ", and the full Doherty is not unconditionally stable in both bias cases" : "")}.";

    /// <summary>The whole board between its connectors, small signal, with the peaking device in class AB as the main is, and in its own class C.</summary>
    internal static (string Name, double Vgs, SmallRun Run)[]? Whole(Inputs inp, JsonNode? id, string cnl, double f0, JsonArray messages)
    {
        var runs = new List<(string, double, SmallRun)>();
        foreach (var (name, vgs) in new[] { ("Peaking in class AB, as the main", inp.MainVgs), ("Peaking in class C, as it runs", inp.PeakVgs) })
        {
            if (Small(inp, id, System.Text.RegularExpressions.Regex.Replace(cnl, @"(?m)^Vg_peak\s*=.*$", $"Vg_peak={F(vgs, "R")}"), f0, messages, $"doherty-report-whole{runs.Count}") is not { } one) return null;
            runs.Add((name, vgs, one));
        }
        return [.. runs];
    }

    /// <summary>Those two on a slide.</summary>
    /// <returns>Whether it is unconditionally stable in both; null when that was not worked out.</returns>
    private static bool? WholeSlide(Inputs inp, JsonNode? id, string cnl, double f0, Action<string, string, double[], JsonObject[]> slide, List<string> open, JsonArray messages)
    {
        var parts = new List<JsonObject>();
        var weak = new List<string>();
        if (Whole(inp, id, cnl, f0, messages) is not { } runs) return null;
        foreach (var (i, (name, vgs, one)) in runs.Index())
        {
            string below = Below(one.F, one.Both);
            if (below.Length > 0) weak.Add($"in class {(i == 0 ? "AB" : "C")}");
            var loss = one.Loss;
            parts.Add(Picture(i, name, ["plot", one.File, "--freq-unit", "GHz", "--trace", "cube=mu,label=μ (load),color=red", "--trace", "cube=mup,label=μ′ (source),color=blue", "--ylabel", "μ", "--axis", "y:range=0:3,step=0.5", "--legend", "below"]));
            parts.Add(Text(i, "Input loss needed: " + Loss(loss.Db) + (loss.Db > 0 ? $", at {F(loss.At / 1e9, "0.00")} GHz" : ""), (below.Length == 0 ? "Unconditionally stable." : $"Below 1 {below}; lowest {F(one.Mu.Min(), "0.00")}.")
                + $" Main VGS {F(inp.MainVgs, "0.00")} V, peaking VGS {F(vgs, "0.00")} V. No oscillation with both ports at up to {F(one.Vswr, "0.0")}:1 VSWR at once."));
        }
        parts.Add(Text(0, null, "Between the board's connectors, small signal, dies cool."));
        slide("Stability of the full Doherty", weak.Count == 0 ? "Unconditionally stable from 10 MHz to twice the band, with the peaking amplifier in class AB and in class C." : $"Not unconditionally stable with the peaking amplifier {string.Join(" or ", weak)}.", [1, 1], [.. parts]);
        return weak.Count == 0;
    }

    /// <summary>Its place among the results: met when no path needs input loss to be unconditionally stable, near when each needs less than
    /// <see cref="NearLoss"/> and the whole amplifier is unconditionally stable in both bias cases, and otherwise missed.</summary>
    internal static JsonObject PathFigure(bool required, double? needs, bool? whole, double allowed = 0)
    {
        bool met = needs is { } n && PathMet(n, whole, allowed), near = !met && needs < NearLoss && whole == true, within = met && needs > 0;
        return new()
        {
            ["value"] = !required ? "Not required" : needs is null ? "Not checked" : within ? Loss(needs.Value) : met ? "PASS" : near ? Loss(needs.Value) : "FAIL",
            ["label"] = (near || within) && required ? "Path input loss to be stable" : "Each path's stability",
            ["goal"] = !required ? "see the stability slides" : needs is null ? "required; needs a model and a board" : within ? $"at most {F(allowed, "0.#")} dB" : met ? "required: μ, μ′ ≥ 1"
                : near ? $"near: under {F(NearLoss, "0")} dB" : needs < NearLoss ? "full Doherty not stable" : double.IsFinite(needs.Value) ? $"needs {Loss(needs.Value)} input loss" : "no input loss is enough",
            ["met"] = required ? met : null,
            ["near"] = required && near,
        };
    }

    internal sealed record SmallRun(double[] F, double[] Mu, double Vswr, string File, (double Load, double Source)[] Both, (double Db, double At) Loss);

    /// <summary>The board between its connectors, small signal, from its drive-up bench; its S in dB and μ, written for the plots.</summary>
    private static SmallRun? Small(Inputs inp, JsonNode? id, string cnl, double f0, JsonArray messages, string stem = "doherty-report-small")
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
        public double? Below1 => Array.FindIndex(Ohms, z => z > 1) is var i && i > 0 ? F[i - 1] : null;
        public double Value(double f) => Ohms[Enumerable.Range(0, F.Length).MinBy(i => Math.Abs(F[i] - f))];
    }

    private sealed record BasebandRuns(Curve[] Out, Curve[] In, Curve[] Lead, Curve[] Tones, double[] Spacings, Curve[]? Signal, double? Envelope)
    {
        private static string[] Argv(IEnumerable<(string Label, string Color, Curve C)> traces)
        {
            var argv = new List<string>();
            foreach (var (label, color, c) in traces)
            {
                if (c.Ohms.Count(double.IsFinite) < 2) continue;
                string file = Path.Combine(Designer.Staging!, $"doherty-report-bb-{c.Name}.npy");
                Npy.Write(file, "freq", "Hz", c.F, ("Z", c.Ohms));   // a point left out breaks the line there
                if (argv.Count == 0) argv.AddRange(["plot", file]);
                argv.AddRange(["--trace", $"file={file},cube=Z,label={label},color={color}"]);
            }
            // from zero, to the round number over the highest
            double most = traces.Max(q => q.C.Ohms.Where(double.IsFinite).DefaultIfEmpty(1).Max()), step = new[] { 1.0, 2, 5, 10, 20, 50, 100 }.FirstOrDefault(s => most / s <= 6, 200);
            return [.. argv, "--freq-unit", "MHz", "--xlabel", "Frequency, MHz", "--ylabel", "|Z|, Ω", "--axis", "x:range=1:1000,scale=log", "--axis", $"y:range=0:{F(Math.Ceiling(most / step) * step, "0")},step={F(step, "0")}", "--legend", "below", "--text-scale", "1.6"];
        }
        public string[] Plot(int pad) => Argv([("Transistors out", "blue", Out[pad]), ("Transistors in", "gray", In[pad]), ("Coax probe", "orange", Lead[pad]), .. pad < Tones.Length ? new[] { ("Two tones", "red", Tones[pad]) } : [], .. pad < Tones.Length && Signal is { } s ? new[] { ("Modulated signal", "green", s[pad]) } : []]);
        public JsonObject Table(Curve[] at) => ReportStep.Table(["|Z|, Ω", "20 MHz", "60 MHz", "100 MHz", "200 MHz", "Highest"], [.. new[] { "Main drain", "Peaking drain", "Main gate", "Peaking gate" }.Select((n, i) =>
            (string[])[n, .. new[] { 2e7, 6e7, 1e8, 2e8 }.Select(f => F(at[i].Value(f), at[i].Value(f) < 10 ? "0.0" : "0")), $"{F(at[i].Peak.Ohms, at[i].Peak.Ohms < 10 ? "0.0" : "0")} at {Mhz(at[i].Peak.F)} MHz"])]);
    }

    /// <summary>|Z| at places on the board from 1 MHz to 1 GHz, small signal, with the transistors there or out.</summary>
    private static Curve[]? Network(Inputs inp, JsonNode? id, string bench, string package, bool devices, int ports, JsonArray messages, string[] names)
    {
        const double From = 1e6, To = 1e9;
        const int N = 601;
        double[] f = [.. Enumerable.Range(0, N).Select(i => From * Math.Pow(To / From, i / (N - 1.0)))];
        if (ReviewStep.Run(inp, id, BasebandBench.Network(bench, package, devices, From, To, N), $"doherty-report-bb{(devices ? "in" : "out")}", messages) is not { } npy) return null;
        var z = npy.SMatrix("S", ports).S.Select(BasebandBench.Open).ToArray();
        // a probe on no lead (a module has none) sees an open, which is no curve
        return [.. names.Select((n, i) => new Curve(n, f, z.All(v => v[i] > 1e6) ? [.. f.Select(_ => double.NaN)] : [.. z.Select(v => v[i])]))];
    }

    /// <summary>What the board and the package are to each die at its pads, the transistors out: main drain, peaking drain, main gate, peaking gate.</summary>
    internal static Curve[]? TransistorsOut(Inputs inp, JsonNode? id, string bench, string package, JsonArray messages) =>
        Network(inp, id, bench, package, false, 4, messages, [.. BasebandBench.Pads.Select(p => "out" + p)]);

    /// <summary>The board's baseband at the dies and at the package's leads; the envelope's only where a DPD run has left it.</summary>
    private static BasebandRuns? Baseband(Inputs inp, JsonNode? id, string bench, string package, double f0, double average, double gainDb, JsonNode? state, JsonArray messages)
    {
        Designer.Stage("Report: baseband impedance", 0.41, 0.42);
        if (TransistorsOut(inp, id, bench, package, messages) is not { } outer) return null;
        Designer.Stage("Report: baseband impedance", 0.42, 0.54);
        if (Network(inp, id, bench, package, true, 8, messages, [.. BasebandBench.Pads.Select(p => "in" + p), .. BasebandBench.Pads.Select(p => "lead" + p)]) is not { } inner) return null;

        double[] spacings = [1e6, 2e6, 5e6, 1e7, 2e7, 3e7, 4e7, 5e7, 6e7, 8e7, 1e8, 1.2e8, 1.4e8, 1.6e8, 1.8e8, 2e8, 2.2e8, 2.4e8, 2.6e8, 2.8e8, 3e8, 3.5e8, 4e8, 4.5e8, 5e8, 5.5e8, 6e8, 6.5e8, 7e8, 7.5e8, 8e8, 8.8e8, 1e9];
        // each tone at half the input the average needs, from 50 Ω
        double emf = Math.Sqrt(8 * 50 * average / Math.Pow(10, gainDb / 10) / 2);
        Designer.Stage("Report: baseband impedance", 0.54, 0.72);
        if (TuneStep.Run(inp, id, BasebandBench.TwoTone(bench, package, emf, spacings), "doherty-report-bbtones", messages, "Report", partial: true) is not { } two) return null;
        var tones = BasebandBench.Drains.Select((p, i) =>
        {
            var (v, c) = (two.Complexes($"Vb_{p}"), two.Complexes($"Ib_{p}"));
            return new Curve("tones" + p, spacings, [.. spacings.Select((s, k) => outer[i].Value(s) * c[k].Magnitude >= 0.5 * v[k].Magnitude ? (v[k] / c[k]).Magnitude : double.NaN)]);
        }).ToArray();

        var run = CircuitStep.DpdRuns(state?["run15"]).SelectMany(d => (JsonArray)d["runs"]!).OfType<JsonObject>().Where(r => r["baseband"] is JsonObject).MinBy(r => Math.Abs((double)r["f"]! - f0));
        Curve[]? signal = run?["baseband"] is JsonObject b
            ? [.. BasebandBench.Drains.Select(p => new Curve("signal" + p, [.. ((JsonArray)b["mhz"]!).Select(x => 1e6 * (double)x!)], [.. ((JsonArray)b[p]!).Select(x => (double?)x ?? double.NaN)]))] : null;
        return new BasebandRuns(outer, inner[..4], inner[4..], tones, spacings, signal, signal is null ? null : (double)run!["f"]!);
    }

    /// <summary>The solder between the flange and the heat sink against its limit, from each device's own heat; null for a package with no flange.</summary>
    private static string SolderJoint(Inputs inp) => $"Solder between flange and heat sink: {F(inp.SolderUm, "0")} µm thick, {F(inp.SolderK, "0")} W/(m·K), no voids.";

    private static JsonObject? SolderSlide(Inputs inp, Heavy h, Sweep[] sweeps, Npy npy, JsonArray results, List<string> open)
    {
        if (!npy.Has("Heat_main") || !npy.Has("Heat_peak")) return null;
        int n = sweeps[0].Pout.Length;
        double[][] all = [.. new[] { "Heat_main", "Heat_peak" }.Select(c => npy.Reals(c).Item1)];
        // over the signal it follows the output amplitude, as the DC power does, down to what the bias alone makes
        double Over(int k, int fi)
        {
            double[] p = sweeps[fi].Pout, q = all[k][(fi * n)..((fi + 1) * n)];
            double a0 = Math.Sqrt(p[0]), a1 = Math.Sqrt(p[1]);
            return TuneStep.OverSignal(p, q, Math.Max(0, q[0] - (q[1] - q[0]) / (a1 - a0) * a0), inp.AveragePower, inp.Distribution);
        }
        var cases = sweeps.Select((w, fi) => ($"{Mhz(w.F)} MHz", Main: Over(0, fi), Peaking: Over(1, fi))).ToList();
        int tone = Enumerable.Range(0, sweeps.Length).MaxBy(fi => At(sweeps[fi].Pout, all[0][(fi * n)..((fi + 1) * n)], inp.AveragePower));
        double Tone(int k) => At(sweeps[tone].Pout, all[k][(tone * n)..((tone + 1) * n)], inp.AveragePower);
        cases.Add(($"CW {F(Dbm(inp.AveragePower), "0.0")} dBm", Tone(0), Tone(1)));
        if (cases.Any(c => !double.IsFinite(c.Main + c.Peaking))) return null;
        var hot = new List<double>();
        foreach (var c in cases) { if (Temperatures.Of(inp, h, c.Main, c.Peaking) is not { } one) return null; hot.Add(one.At(inp.SinkC).SolderC); }
        int worst = hot.IndexOf(hot.Max());
        var m = Temperatures.Of(inp, h, cases[worst].Main, cases[worst].Peaking)!;
        var now = m.At(inp.SinkC);
        double most = m.MostSink(inp.SolderLimitC);
        bool ok = now.SolderC <= inp.SolderLimitC;
        results.Add((JsonNode)Figure($"{F(now.SolderC, "0")} °C", $"Max solder temp, sink {F(inp.SinkC, "0")} °C", $"at most {F(inp.SolderLimitC, "0")} °C", ok));
        string file = Path.Combine(Designer.Staging!, "doherty-report-solder.npy");
        Npy.Write(file, "x", "mm", [.. now.Along.Select(q => 1e3 * q.X)], ("Solder", [.. now.Along.Select(q => q.C)]), ("Limit", [.. now.Along.Select(_ => inp.SolderLimitC)]));
        if (!ok) open.Add($"The flange's solder reaches {F(now.SolderC, "0")} °C with the heat sink at {F(inp.SinkC, "0")} °C, over its {F(inp.SolderLimitC, "0")} °C limit: hold the heat sink to {F(Math.Floor(most), "0")} °C.");
        if (Math.Abs(now.DieC.Max() - inp.DieTempC) > 15)
            open.Add($"The dies were simulated at {F(inp.DieTempC, "0")} °C; with the heat sink at {F(inp.SinkC, "0")} °C they reach {F(now.DieC[0], "0")} °C (main) and {F(now.DieC[1], "0")} °C (peaking).");
        double low = Math.Floor(Math.Min(now.Along.Min(q => q.C), inp.SolderLimitC) / 5) * 5, high = Math.Ceiling((Math.Max(now.SolderC, inp.SolderLimitC) + 1) / 5) * 5;
        return new JsonObject
        {
            ["title"] = "Solder joint temperature",
            ["takeaway"] = $"{F(now.SolderC, "0")} °C at most with the heat sink at {F(inp.SinkC, "0")} °C, {(ok ? "within" : "over")} the {F(inp.SolderLimitC, "0")} °C limit; the heat sink may reach {F(Math.Floor(most), "0")} °C.",
            ["columns"] = new JsonArray(1, 1),
            ["items"] = new JsonArray(
                Item(0, "Temperatures, °C", Table(["", "Room", "Hot", "At the limit"], [.. Temperatures.Table(inp, m),
                    [$"Solder within {F(inp.SolderLimitC, "0")} °C", Pass(m.At(Temperatures.RoomC).SolderC), Pass(now.SolderC), "at it"]])),
                Item(0, "Heat in the dies, W", Table(["", .. cases.Select(c => c.Item1)], [["Main", .. cases.Select(c => F(c.Main, "0.0"))], ["Peaking", .. cases.Select(c => F(c.Peaking, "0.0"))], ["Solder at hot, °C", .. hot.Select(c => F(c, "0"))]])),
                Picture(1, $"Solder along the flange, heat sink at {F(inp.SinkC, "0")} °C", ["plot", file, "--trace", "cube=Solder,label=Solder,color=red", "--trace", "cube=Limit,label=Limit,color=blue",
                    "--xlabel", "Along the flange, mm", "--ylabel", "°C", "--y", $"{F(low, "0")}:{F(high, "0")}", "--legend", "below"]),
                Text(1, "Heat sink temperature", $"Of a flat plane {F(inp.SinkMm, "0.#")} mm below the solder, in {inp.SinkMetal}. The solder's is its hottest point, against the flange."),
                Text(1, "Signal", $"The temperatures are for the worst case, {cases[worst].Item1}: each die's DC and RF in less its RF out, from harmonic balance{(worst < sweeps.Length ? $", averaged over a clipped Rayleigh envelope of {F(inp.Distribution.PaprDb, "0.0")} dB" : "")}. Losses outside the dies are left out."),
                Text(1, "Temperature model", "Equations: steady heat flow through die, flange, solder and heat sink. " + Checked + " Not a 3D solve of this design."),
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
        string Known(string label) => Arrays.FirstOrDefault(a => label.EndsWith(":" + a.Array, StringComparison.Ordinal)) is { What: { } what } known ? $"{known.Array}, {(!inp.Joined ? what : known.Array switch { "MD1" => "drain to line", "MD3" => "line to peaking drain", _ => what })}" : label;
        List<(string, double[], double)> traces = npy.Has("TraceTemp") ? [.. Of("TraceTemp", inp.BoardTempC).Select(t => (Name: Trace(t.Label[(t.Label.LastIndexOf('.') + 1)..]), t.Over, t.Tone))
            .GroupBy(t => t.Name).Select(g => (g.Key, g.MaxBy(t => t.Over.Max()).Over, g.Max(t => t.Tone))).OrderByDescending(t => t.Over.Max())] : [];
        return ([.. wires.Select(w => (Known(w.Label), w.Over, w.Tone))], traces, [.. wires.Where(w => w.Runs).Select(w => $"the {Known(w.Label)} wires")]);
    }

    /// <summary>What a line of the board or the product is, from the name its cell gives it.</summary>
    private static string Trace(string name)
    {
        string k = name.EndsWith('M') || name.StartsWith("TSM") || name.StartsWith("PDAM") ? "main" : "peaking";
        (string Start, string What)[] known =
        [
            ("TLO", "Output, 50 Ω"), ("TLC", "Combiner, after the node"), ("TPN", "Peaking to the node"), ("TLGM", "Main gate lead"), ("TLGP", "Peaking gate lead"), ("TLDM", "Main drain lead"), ("TLDP", "Peaking drain lead"),
            ("TLS", $"Drain supply, {k}"), ("TLV", $"Bias, {k}"), ("TLB", "Gate bias quarter wave"), ("TLQ", $"Input quarter wave, {k}"), ("TLR", $"Input, {k}"), ("TLI", "Input, 50 Ω"),
            ("TS", $"Splitter to {k}"), ("PD", "Splitter"), ("TLM", "Main output"), ("TLP", "Peaking output"),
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
    private static double At(double[] p, double[] v, double at)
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
    internal static string[][] DpdRows(JsonArray? runs, double[] fs, double? emissionFrom = null)
    {
        JsonObject? Run(double f) => runs?.OfType<JsonObject>().FirstOrDefault(r => Math.Abs((double)r["f"]! - f) < 1e6);
        string V(JsonObject? run, int state, string key) => (double?)(run?["states"] as JsonArray)?.ElementAtOrDefault(state)?[key] is { } v && double.IsFinite(v) ? F(v, "0.0") : "-";
        string[] Row(string name, string unit, Func<JsonObject?, string> of) => [name, .. fs.Select(f => of(Run(f)) is var s && s.Any(char.IsDigit) ? $"{s} {unit}" : "-")];
        return
        [
            Row("Drain efficiency with DPD", "%", r => V(r, 1, "de")), Row("Gain with DPD", "dB", r => V(r, 1, "gain")),
            Row("ACLR, DPD off → on", "dBc", r => $"{V(r, 0, "acpr1")} → {V(r, 1, "acpr1")}"), Row("EVM, DPD off → on", "%", r => $"{V(r, 0, "evm")} → {V(r, 1, "evm")}"),
            .. emissionFrom is { } from ? new[] { Row($"Emission, {F(from, "0.#")} MHz off, DPD on", "dBm/MHz", r => r is null ? "-" : F(Emissions.Of(r, 1, from).At, "0.0")) } : [],
        ];
    }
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
