// The 3D EM step: the placed board, package and wires solved by the 3D solver the user prefers, and the design simulated again on what it gave,
// beside the same bench on line models. What is solved is kept until its geometry changes, so a new chip value, bias or die costs a circuit run only.
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CircuitRF.Doherty.Plugin;

internal static partial class EmStep
{
    private static string F(double v, string fmt) => double.IsFinite(v) ? v.ToString(fmt, CultureInfo.InvariantCulture) : "—";

    /// <summary>The harmonic of the band's top the sweep ends at, and harmonic balance on it.</summary>
    public const int Harmonics = 5;

    [GeneratedRegex(@"[ \t]+[CLRQ]=\S+([ \t]+[a-zA-Zµ]+(?=[ \t\r\n]|$))?")] private static partial Regex Value();
    [GeneratedRegex(@"^! circuitRF-EM 3D (?:mesh: (?<tets>\d+) tetra|run cost: wall (?<wall>.+?); .*? (?<peak>[\d.]+ GB))")] private static partial Regex Cost();
    [GeneratedRegex(@"\bMaxHarm=\d+")] private static partial Regex Harmonic();

    public static EmPlan Plan(Inputs inp, Phase4 p4)
    {
        var (h, er) = inp.PcbTechnology is null ? (0, 1) : Laminate.Slab(inp.PcbTechnology);
        return new(inp.EmHow == "One solve", Harmonics * p4.Spec.High, inp.EmMesh, h, er, inp.EmRibbon);
    }

    /// <summary>What of each solved cell is geometry, as short keys: its lines and lands and where they stand, not the chips' values.</summary>
    public static JsonObject Drawn(IReadOnlyList<PlacedCell> cells, string name)
    {
        var o = new JsonObject();
        foreach (string part in EmBlocks.Blocks(name, true).Concat(EmBlocks.Blocks(name, false)).Select(b => b.Cell))
            if (cells.FirstOrDefault(c => c.Name == part) is { } c)
                o[part] = CircuitStep.DesignOf(Value().Replace(EmBlocks.Own(c.Cnl, part), "") + c.Derive);
        return o;
    }

    private static IEnumerable<string> Drawings(string folder, EmBlock block, string product)
        => (block.Part == "whole" ? [block.Cell, product] : new[] { block.Cell }).SelectMany(cell => Directory.EnumerateFiles(Path.Combine(folder, cell), "*", SearchOption.AllDirectories)
            .Where(f => Path.GetExtension(f) is ".c3d" or ".clay" or ".wBond" or ".cbond").Order(StringComparer.Ordinal));

    /// <summary>A result of the drawings as they are that no run here has recorded, as when the run was stopped after it; null when there is none.</summary>
    private static string? Left(string folder, EmBlock block, string product)
    {
        string results = Path.Combine(Designer.Workspace!, "results");
        if (!Directory.Exists(results)) return null;
        var drawn = Drawings(folder, block, product).Max(File.GetLastWriteTimeUtc);
        return new DirectoryInfo(results).EnumerateFiles(block.Cell + " *.s*p").Where(f => f.LastWriteTimeUtc > drawn).MaxBy(f => f.LastWriteTimeUtc)?.FullName;
    }

    /// <summary>The files a block's 3D view is made of, as one key: a layout or a view edited by hand is another geometry.</summary>
    private static string Key(string folder, EmBlock block, string product)
    {
        var text = new StringBuilder();
        foreach (string f in Drawings(folder, block, product))
            text.Append(Path.GetFileName(f)).Append(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16];
    }

    private static string? Folder(JsonNode? state) => Designer.Workspace is { } root && state?["p12"] is JsonObject placed ? Path.Combine(root, (string?)placed["folder"] ?? "") : null;

    private static string ViewOf(EmBlock b) => Path.Combine(b.Cell, "3d", b.Cell + ".c3d");

    /// <summary>The solved files of the way picked, where every one is there and is of the geometry as it stands; <paramref name="path"/> writes a file for its reader.</summary>
    public static Dictionary<string, (string File, IReadOnlyList<string> Ports)>? Solved(Inputs inp, JsonNode? state, Func<string, string> path)
    {
        if (Folder(state) is not { } folder || state!["em3d"]?["blocks"] is not JsonObject had) return null;
        var files = new Dictionary<string, (string, IReadOnlyList<string>)>();
        string name = CircuitStep.Name(inp);
        foreach (var b in EmBlocks.Blocks(name, inp.EmHow == "One solve"))
        {
            if (had[b.Part] is not JsonObject one || Path.Combine(Designer.Workspace!, (string)one["file"]!) is var file && !File.Exists(file)
                || !File.Exists(Path.Combine(folder, ViewOf(b))) || Key(folder, b, name + "_pkg") != (string?)one["key"]) return null;
            files[b.Part] = (path((string)one["file"]!), EmBlocks.Ports(File.ReadLines(file)));
        }
        return files;
    }

    private static IReadOnlyList<PlacedCell>? Cells(Inputs inp, Heavy h, Phase4 p4, Phase4In q, JsonNode? id, JsonNode? state)
        => Networks.PackagedPlan(inp, h, id) is { } plan ? PackagedPlacement.Cells(Networks.Packaged(inp, p4, state, plan, CircuitStep.Spec(inp, p4, q))) : null;

    private static bool AsPlaced(IReadOnlyList<PlacedCell> cells, string name, JsonNode? state, EmBlock b)
        => (string?)state?["p12"]?["drawn"]?[b.Cell] is { } then && then == (string?)Drawn(cells, name)[b.Cell];

    /// <summary>The Run button.</summary>
    public static JsonObject? Act(Inputs inp, Heavy h, JsonNode? id, JsonNode? state, JsonArray messages)
    {
        JsonObject? No(string why) { messages.Add(Designer.Msg("error", why)); return null; }
        if (Designer.Host is null || Designer.Staging is null) return No("3D EM works inside circuitRF.");
        var p4 = Networks.Compute(inp, h, state);
        string name = CircuitStep.Name(inp), product = name + "_pkg";
        var cells = Cells(inp, h, p4, InputStep.Compute(inp, p4, state), id, state);
        if (cells?.FirstOrDefault(c => c.Name == name + "_board_driveup") is not { } bench) return No("3D EM needs a package and a designed board.");
        if (Folder(state) is not { } folder) return No("Place the design first.");
        var blocks = EmBlocks.Blocks(name, inp.EmHow == "One solve");
        foreach (var b in blocks)
            if (!File.Exists(Path.Combine(folder, ViewOf(b))) || !AsPlaced(cells, name, state, b)) return No($"Place the design again: {b.Title.ToLowerInvariant()} is not as designed.");

        var em = state?["em3d"] is JsonObject old ? (JsonObject)old.DeepClone() : new JsonObject();
        var had = em["blocks"] as JsonObject ?? new JsonObject();
        em["blocks"] = had;
        const double Solves = 0.8;
        for (int i = 0; i < blocks.Count; i++)
        {
            var b = blocks[i];
            string key = Key(folder, b, product);
            if (had[b.Part] is JsonObject one && (string?)one["key"] == key && File.Exists(Path.Combine(Designer.Workspace!, (string)one["file"]!))) continue;
            var reply = new JsonObject { ["touchstone"] = Left(folder, b, product) };
            if (reply["touchstone"] is null)
            {
                Designer.Say($"3D EM: {b.Title.ToLowerInvariant()}{(blocks.Count > 1 ? $", {i + 1} of {blocks.Count}" : "")}", Solves * i / blocks.Count);
                reply = Designer.Host(id, new JsonObject { ["call"] = "simulate", ["cnl"] = Path.GetRelativePath(Designer.Workspace!, Path.Combine(folder, ViewOf(b))).Replace('\\', '/') });
            }
            if ((string?)reply["touchstone"] is not { } made)
            {
                messages.Add(Designer.Msg("error", $"{b.Title}: {(string?)reply["error"] ?? "no result"}"));
                if (b.Part is "package" or "whole" && !inp.EmRibbon) messages.Add(Designer.Msg("info", "If the wires are too much to mesh, turn on Model bond wires as ribbon, then Place."));
                // what was solved before it stays solved
                return i > 0 ? new JsonObject { ["em3d"] = em } : null;
            }
            foreach (var m in (reply["messages"] as JsonArray ?? []).OfType<JsonObject>().Where(m => (string?)m["severity"] == "warning").Take(3))
                messages.Add(Designer.Msg("warning", $"{b.Title}: {(string?)m["text"]}"));
            var cost = File.ReadLines(made).TakeWhile(l => l.StartsWith('!')).Select(l => Cost().Match(l)).Where(m => m.Success).ToList();
            string Of(string group) => cost.Select(m => m.Groups[group].Value).FirstOrDefault(v => v.Length > 0) ?? "";
            had[b.Part] = new JsonObject
            {
                ["key"] = key, ["file"] = Path.GetRelativePath(Designer.Workspace!, made).Replace('\\', '/'), ["tets"] = Of("tets"), ["wall"] = Of("wall"), ["peak"] = Of("peak"),
            };
        }

        em.Remove("runs");      // a comparison of what was solved before
        var now = new JsonObject { ["em3d"] = em.DeepClone(), ["p12"] = state!["p12"]!.DeepClone() };
        string on;
        try { on = On(bench.Cnl, product, name + "_board", Solved(inp, now, f => Path.GetFullPath(f, Designer.Workspace!).Replace('\\', '/'))!); }
        catch (ArgumentException e) { messages.Add(Designer.Msg("error", e.Message)); return new JsonObject { ["em3d"] = em }; }
        double lo = p4.Spec.Low, hi = p4.Spec.High;
        double[] fs = [lo, (lo + hi) / 2, hi];
        var runs = new JsonArray();
        foreach (var (what, cnl, from) in new[] { ("circuit", bench.Cnl, Solves), ("em", on, (1 + Solves) / 2) })
        {
            double to = from + (1 - Solves) / 2, mid = (from + to) / 2;
            Designer.Stage(what == "em" ? "Doherty on the 3D EM result" : "Doherty on line models", from, mid);
            if (ReviewStep.Run(inp, id, Harmonic().Replace(cnl, $"MaxHarm={Harmonics}"), "doherty-em-" + what, messages, partial: true) is not { } npy) return new JsonObject { ["em3d"] = em };
            var one = new JsonObject { ["pout"] = Flat(npy.Reals("Pout_dBm").Values), ["eff"] = Flat(npy.Reals("Eff_pct").Values), ["gain"] = Flat(npy.Reals("Gain_dB").Values), ["drives"] = npy.Reals("Eff_pct").Shape[^1] };
            var (all, why) = ReviewStep.States(inp, id, cnl, fs, mid, to, messages, partial: true);
            if (why is not null) messages.Add(Designer.Msg("warning", why));
            if (all is { } states)
                one["loads"] = new JsonArray([.. states.Select(s => (JsonNode)new JsonArray([.. s.Loads.Take(3).Select(l => (JsonNode)new JsonArray([.. l.Select(z => (JsonNode)Flat([z.Real, z.Imaginary]))]))]))]);
            runs.Add(one);
        }
        em["runs"] = runs;
        em["how"] = inp.EmHow;
        em["design"] = CircuitStep.DesignOf(bench.Cnl);
        em["f"] = Flat(fs);
        em["bench"] = Flat([.. CircuitStep.Spec(inp, p4, InputStep.Compute(inp, p4, state)).Frequencies]);
        em["average"] = inp.AveragePower;
        messages.Add(Designer.Msg("info", $"Solved. Place again to get {name}_em_driveup, the schematic on these results."));
        return new JsonObject { ["em3d"] = em };
    }

    /// <summary>What a rematch simulates on: a board's bench with the solved package in it, its drain loops made longer or shorter, that bench wholly on the solves, and the loops' inductances, H. Null when the package is not solved by itself as it stands.</summary>
    public static (Func<string, double[], string> Package, string All, double[] Loops)? Trial(Inputs inp, JsonNode? id, JsonNode? state, string bench, double at, JsonArray messages)
    {
        if (inp.EmHow == "One solve" || Solved(inp, state, f => Path.GetFullPath(f, Designer.Workspace!).Replace('\\', '/')) is not { } files) return null;
        string name = CircuitStep.Name(inp), product = name + "_pkg", board = name + "_board";
        var package = new Dictionary<string, (string, IReadOnlyList<string>)> { ["package"] = files["package"] };
        var ports = package["package"].Item2;
        var pairs = inp.EmWires ? Pairs(inp, id, package["package"].Item1, ports, at, messages) : [];
        string On(string cnl, double[] by) => pairs.Count == 0 ? EmBlocks.On(cnl, product, board, package) : EmBlocks.Resized(EmBlocks.On(cnl, product, board, package), ports, pairs, by);
        return (On, EmBlocks.On(bench, product, board, files), [.. pairs.SelectMany(p => new[] { p.Series, p.Shunt })]);
    }

    /// <summary>The drains' two wire loops, lead and shunt capacitor, main then peaking, as the package's solve has them at <paramref name="at"/>, Hz. None unless both devices have both.</summary>
    private static IReadOnlyList<EmBlocks.LoopPair> Pairs(Inputs inp, JsonNode? id, string file, IReadOnlyList<string> ports, double at, JsonArray messages)
    {
        // the product's pins are IN_M IN_P OUT_M OUT_P
        var wanted = new[] { ("XM1.D", "P3", "CSM.T"), ("XP1.D", "P4", "CSP.T") };
        if (wanted.Any(w => new[] { w.Item1, w.Item2, w.Item3 }.Any(p => !ports.Contains(p)))) return [];
        int n = ports.Count;
        var cnl = new StringBuilder($"SnP:EMP {string.Join(' ', ports.Select((_, k) => $"a{k + 1}"))} NumPorts={n} File=\"{file}\"\n");
        for (int k = 0; k < n; k++) cnl.Append(CultureInfo.InvariantCulture, $"Term:T{k + 1} a{k + 1} 0 Num={k + 1} Z=50\n");
        cnl.Append(CultureInfo.InvariantCulture, $"analysis SP1 type=sparam start={at:R} stop={at * 1.001:R} npts=2\n");
        if (TuneStep.Run(inp, id, cnl.ToString(), "doherty-em-loops", messages, "Rematch on 3D") is not { } npy) return [];
        var s = npy.SMatrix("S", n).S[0];
        var z = Networks.ZFromS([.. s.Cast<Complex>()], n, 50);
        double L(int a, int b, int c) => (z[a, a] - z[a, c] - z[b, a] + z[b, c]).Imaginary / (2 * Math.PI * at);
        return [.. wanted.Select(w =>
        {
            var (a, b, c) = (ports.ToList().IndexOf(w.Item1), ports.ToList().IndexOf(w.Item2), ports.ToList().IndexOf(w.Item3));
            return new EmBlocks.LoopPair(w.Item1, w.Item2, w.Item3, L(a, b, b), L(a, c, c), L(a, b, c));
        })];
    }
    private static string On(string bench, string product, string board, IReadOnlyDictionary<string, (string, IReadOnlyList<string>)> files) => EmBlocks.On(bench, product, board, files);

    /// <summary>The cells Place adds once the design as it stands is solved: its schematic on the 3D results, with a bench.</summary>
    public static IReadOnlyList<PlacedCell> Placed(Inputs inp, IReadOnlyList<PlacedCell> cells, JsonNode? state)
    {
        string name = CircuitStep.Name(inp);
        if (EmBlocks.Blocks(name, inp.EmHow == "One solve").Any(b => !AsPlaced(cells, name, state, b)) || Solved(inp, state, f => f) is not { } files) return [];
        return [.. EmBlocks.Placed(name, cells, files).Select(c => c with { Cnl = Harmonic().Replace(c.Cnl, m => c.Role == "dpd" ? m.Value : $"MaxHarm={Harmonics}") })];
    }

    private static JsonArray Flat(IEnumerable<double> v) => new([.. v.Select(x => double.IsFinite(x) ? (JsonNode?)JsonValue.Create(double.Parse(x.ToString("G6", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)) : null)]);
    private static double[] Doubles(JsonNode? n) => [.. (n as JsonArray ?? []).Select(v => (double?)v ?? double.NaN)];

    /// <summary>A sweep's efficiency and gain at an output power, dBm, at one frequency; its last when it does not reach it.</summary>
    private static double At(double[] pout, double[] v, double dbm)
    {
        int i = Array.FindIndex(pout, p => p >= dbm);
        return i < 0 ? double.NaN : i == 0 ? v[0] : v[i - 1] + (v[i] - v[i - 1]) * (dbm - pout[i - 1]) / (pout[i] - pout[i - 1]);
    }

    /// <summary>The page: what is solved, the comparison, the plots.</summary>
    public static void Show(Inputs inp, Heavy h, Phase4 p4, Phase4In q, JsonNode? id, JsonNode? state, JsonObject ro, JsonObject steps, JsonObject views, List<double> payload)
    {
        string name = CircuitStep.Name(inp);
        ro["emTable"] = Designer.Table([""], [""], []);
        ro["emLoads"] = Designer.Table([""], [""], []);
        var had = state?["em3d"]?["blocks"] as JsonObject;
        string? folder = Folder(state);
        var cells = folder is null ? null : Cells(inp, h, p4, q, id, state);
        bool placed = false;
        ro["emBlocks"] = Designer.Table(["Solve", "Tetrahedra", "Time", "Memory", ""], ["", "", "", "", ""], [.. EmBlocks.Blocks(name, inp.EmHow == "One solve").Select(b =>
        {
            bool drawn = folder is not null && File.Exists(Path.Combine(folder, ViewOf(b))) && AsPlaced(cells!, name, state, b);
            placed |= drawn;
            string[] none = [b.Title, "", "", "", drawn ? "not solved" : "place first"];
            return had?[b.Part] is not JsonObject one || !File.Exists(Path.Combine(Designer.Workspace!, (string)one["file"]!)) ? none
                : [b.Title, (string?)one["tets"] ?? "", (string?)one["wall"] ?? "", (string?)one["peak"] ?? "", !drawn || Key(folder!, b, name + "_pkg") != (string?)one["key"] ? "changed, solve again" : "solved"];
        })]);
        if (state?["em3d"] is not JsonObject em || em["runs"] is not JsonArray { Count: 2 } runs)
        {
            ro["emInfo"] = placed ? "Solves the placed board, package and wires, then simulates the Doherty on them." : "Place the design, then run.";
            steps["em3d"] = "notStarted";
            return;
        }
        bool same = cells?.FirstOrDefault(c => c.Name == name + "_board_driveup") is { } bench && CircuitStep.DesignOf(bench.Cnl) == (string?)em["design"] && Solved(inp, state, f => f) is not null && (string?)em["how"] == inp.EmHow;
        double[] fs = Doubles(em["f"]), bf = Doubles(em["bench"]);
        double average = 10 * Math.Log10(1e3 * (double)em["average"]!);
        ro["emInfo"] = same ? $"{(string?)em["how"]}, to the {Harmonics}th harmonic. Back-off is {F(average, "0.0")} dBm." : "The design has changed. Run again.";
        steps["em3d"] = same ? "done" : "attention";
        int n = (int)runs[0]!["drives"]!;
        (double[] P, double[] E, double[] G)[] Sweeps(int k) => [.. Enumerable.Range(0, bf.Length).Select(i => (Doubles(runs[k]!["pout"])[(i * n)..((i + 1) * n)], Doubles(runs[k]!["eff"])[(i * n)..((i + 1) * n)], Doubles(runs[k]!["gain"])[(i * n)..((i + 1) * n)]))];
        var (circuit, solved) = (Sweeps(0), Sweeps(1));
        ro["emTable"] = Designer.Table(["", "", .. bf.Select(f => Designer.Fq(f))], ["", "", .. bf.Select(_ => "")], [.. new (string Name, Func<(double[] P, double[] E, double[] G), string> Of)[]
        {
            ("Peak power, dBm", s => F(s.P.Max(), "0.0")), ("Efficiency at peak, %", s => F(s.E[Array.IndexOf(s.P, s.P.Max())], "0.0")),
            ("Efficiency at back-off, %", s => F(At(s.P, s.E, average), "0.0")), ("Gain at back-off, dB", s => F(At(s.P, s.G, average), "0.0")),
        }.SelectMany(r => new[] { (string[])[r.Name, "circuit", .. circuit.Select(r.Of)], ["", "3D EM", .. solved.Select(r.Of)] })]);

        static string Z(Complex z) => $"{F(z.Real, "0.0")}{(z.Imaginary < 0 ? "−" : "+")}j{F(Math.Abs(z.Imaginary), "0.0")}".Replace('-', '−');
        static Complex Pair(JsonNode? v) => Doubles(v) is [var re, var im] ? new(re, im) : new(double.NaN, double.NaN);
        // equal impedances read 1, whatever they are
        static double Vswr(Complex a, Complex b) { double s = ((b - a) / (b + Complex.Conjugate(a))).Magnitude; return s < 1 ? (1 + s) / (1 - s) : double.PositiveInfinity; }
        string[] each = ["Main, peaking off", "Main, full power", "Peaking, full power"];
        if (runs[0]!["loads"] is JsonArray a && runs[1]!["loads"] is JsonArray b)
        {
            var rows = new List<string[]>();
            for (int k = 0; k < each.Length; k++)
                for (int m = 0; m < 2; m++)
                {
                    Complex[] za = [.. a[k]![m]!.AsArray().Select(Pair)], zb = [.. b[k]![m]!.AsArray().Select(Pair)];
                    rows.Add([m == 0 ? each[k] : "", m == 0 ? "f0" : "2f0", Z(za[1]), Z(zb[1]), .. za.Zip(zb, (x, y) => F(Vswr(x, y), "0.00"))]);
                }
            ro["emLoads"] = Designer.Table(["Load, Ω", "", "Circuit, centre", "3D EM, centre", .. fs.Select(f => $"VSWR {Designer.Fq(f)}")], ["", "", "", "", "", "", ""], [.. rows]);
        }
        if (!same) return;

        int c0 = bf.Length / 2;
        foreach (var (view2, cube, title, unit, of) in new (string, string, string, string, Func<(double[] P, double[] E, double[] G), double[]>)[] { ("emEff", "Efficiency", "Efficiency", "%", s => s.E), ("emGain", "Gain", "Gain", "dB", s => s.G) })
        {
            var d = new PlotData(payload);
            var traces = new JsonArray();
            foreach (var (who, sweep, color) in new[] { ("Circuit", circuit[c0], "blue"), ("3D EM", solved[c0], "red") })
            {
                string data = who[^2..], axis = "p" + data;     // a cube's name has no space in it
                d.Axis(axis, "dBm", sweep.P).Real(data, [axis], of(sweep), unit);
                traces.Add(new JsonObject { ["cube"] = data, ["label"] = who, ["color"] = color });
            }
            views[view2] = d.View(new JsonObject { ["title"] = $"{title}, {Designer.Fq(bf[c0])}", ["x"] = new JsonObject { ["label"] = "Output power, dBm" }, ["y"] = new JsonObject { ["label"] = $"{cube}, {unit}" }, ["traces"] = traces });
        }
        if (runs[0]!["loads"] is not JsonArray la || runs[1]!["loads"] is not JsonArray lb) return;
        Complex[][][] All(JsonArray l) => [.. l.Select(k => k!.AsArray().Select(m => m!.AsArray().Select(Pair).ToArray()).ToArray())];
        double z0 = ReviewStep.Reference([.. All(la), .. All(lb)]);
        for (int k = 0; k < each.Length; k++)
        {
            var d = new PlotData(payload).Axis("freq", "Hz", fs);
            var traces = new JsonArray();
            foreach (var (who, all, color) in new[] { ("Circuit", All(la), "blue"), ("3D EM", All(lb), "red") })
                for (int m = 0; m < 2; m++)
                {
                    string cube = $"{(who[0] == 'C' ? "C" : "E")}{m + 1}";
                    d.Cx(cube, ["freq"], [.. all[k][m].Select(z => (z - z0) / (z + z0))]);
                    traces.Add(new JsonObject { ["cube"] = cube, ["label"] = $"{who} {(m == 0 ? "f0" : "2f0")}", ["color"] = color, ["width"] = 1, ["glyph"] = m == 0 ? "circle" : "triangle", ["glyphsize"] = 4, ["glyphcolor"] = color });
                }
            views["emLoad" + k] = d.View(new JsonObject { ["title"] = $"{each[k]}; {F(z0, "0")} Ω chart", ["x"] = new JsonObject { ["label"] = " " }, ["traces"] = traces });
        }
    }
}
