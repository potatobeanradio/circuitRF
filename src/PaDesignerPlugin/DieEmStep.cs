// Planar EM of the placed die (R-mm-8): the metal on each side of the transistor solved by itself, or the whole die in one, with the capacitors and
// the film resistors cut out. The circuit is then simulated on the solved metal, and Rematch moves the capacitors on it with nothing solved again.
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CircuitRF.PaDesign;

namespace CircuitRF.PaDesign.Plugin;

internal static class DieEmStep
{
    private static string F(double v, string fmt) => double.IsFinite(v) ? v.ToString(fmt, CultureInfo.InvariantCulture) : "—";
    private static DieSection[] Sections(DieSpec s) => [.. DieEm.Of(s).Take(2)];
    private static DieSection Whole(DieSpec s) => DieEm.Of(s)[2];

    private static bool Final(Inputs inp) => inp.DieMesh == "Final";
    private static string Hash(IEnumerable<string> of) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", of))))[..16];
    private static FloorSpec Floor(Inputs inp) => new(inp.FloorHow, inp.FloorMoved, inp.FloorTurned, inp.DieW, inp.DieH);
    private static string Metal(Inputs inp, DieSpec s, DieSection e) => Hash([Path.GetFileName(inp.DieTech), DieEm.Metal(s, e, Floor(inp))]);

    /// <summary>What a placed die is made from: every value, and where everything stands.</summary>
    public static string Made(Inputs inp, Phase4 p4, DieSpec s) => Hash([DieStep.Key(inp, p4, s), DieEm.Metal(s, Whole(s), Floor(inp)), .. s.Pads.Where(p => p.Net is DiePad.Ground or DiePad.Unused).Select(p => p.ToString())]);

    /// <summary>The highest frequency the die's ground vias are solved at, Hz.</summary>
    private static double Top(Inputs inp)
    {
        var slab = (inp.DieTechnology!["stackup"] as JsonArray ?? []).OfType<JsonObject>().Where(l => (string?)l["kind"] == "dielectric").MaxBy(l => (double?)l["thickness"] ?? 0);
        return DieEm.Top((double?)slab?["thickness"] ?? 1e-4, (double?)slab?["er"] ?? DieTechnology.Er(inp));
    }

    /// <summary>The setup and the layout of a section as the placed die is now, and what they are of: the die's own layout, its blocks' and the mesh.</summary>
    private static (string Layout, string Setup, string Name, string Folder, string Key) Files(Inputs inp, Phase4 p4, DieSpec s, DieSection e, string clay)
    {
        string dir = Path.GetDirectoryName(clay)!, die = Path.GetDirectoryName(dir)!, name = $"{Path.GetFileName(die)}_{e.Key}", folder = Path.Combine(die, "em");
        var layout = DieEm.Layout((JsonObject)JsonNode.Parse(File.ReadAllText(clay))!, s, e);
        var written = new JsonSerializerOptions { WriteIndented = true };
        string text = layout.ToJsonString(written);
        string relative = Path.GetRelativePath(Designer.Workspace!, Path.Combine(folder, name + ".clay")).Replace('\\', '/');
        string setup = DieEm.Setup(name, relative, [.. s.Transistors.Select(t => t.Name), .. DieEm.Cuts(s, e).Select(c => c.Path)], DieEm.Sweeps(e, p4.Spec.Low, p4.Spec.High, Top(inp)), Final(inp)).ToJsonString(written);
        // a generated part's cell is named by what it is, so the blocks' own layouts are the rest of the metal
        var blocks = (layout["Instances"] as JsonArray ?? []).Select(i => (string?)i!["CellRef"]).Where(c => c is not null && !c.Contains(".generated-cells", StringComparison.Ordinal))
            .Distinct().Order(StringComparer.Ordinal).Select(c => Path.GetFullPath(Path.Combine(dir, c!))).Select(c => Path.Combine(c, "layout", Path.GetFileName(c) + ".clay")).Where(File.Exists).Select(File.ReadAllText);
        return (text, setup, name, folder, Hash([text, setup, .. blocks]));
    }

    private enum Is { None, Changed, Edited, Near, Now }

    /// <summary>Whether a section's solve is of the die as it is: of other metal, of a layout edited since, of the same lines with other capacitors between them, which it is
    /// still used for, or of this one.</summary>
    private static Is State(Inputs inp, Phase4 p4, DieSpec s, DieSection e, JsonNode? state)
    {
        if (state?["dieEm"]?["solves"]?[e.Key] is not JsonObject had || Designer.Workspace is null || !File.Exists(Path.Combine(Designer.Workspace, (string)had["file"]!))) return Is.None;
        if ((string?)had["metal"] != Metal(inp, s, e) || (string?)had["mesh"] != inp.DieMesh) return Is.Changed;
        if (FloorStep.Clay(inp, state) is not { } clay) return Is.Changed;
        if (Files(inp, p4, s, e, clay).Key == (string?)had["key"]) return Is.Now;
        return (string?)had["made"] != (string?)state["floor"]?["made"] ? Is.Near : Is.Edited;
    }

    /// <summary>The solves that are of the die as it is, both sides or none; <paramref name="path"/> says how a file is named in the circuit.</summary>
    private static IReadOnlyList<DieSolve> Solves(Inputs inp, Phase4 p4, DieSpec s, JsonNode? state, Func<string, string> path, params DieSection[] which)
    {
        if (s.Place.Models is null || which.Any(e => State(inp, p4, s, e, state) < Is.Near)) return [];
        return [.. which.Select(e =>
        {
            string file = (string)state!["dieEm"]!["solves"]![e.Key]!["file"]!;
            return new DieSolve(e, path(file), DieEm.Ports(File.ReadLines(Path.Combine(Designer.Workspace!, file))));
        })];
    }
    private static string Full(string file) => Path.GetFullPath(file, Designer.Workspace!).Replace('\\', '/');

    private static int Harmonics(Inputs inp, Phase4 p4) => Math.Max(3, DieEm.Harmonics(p4.Spec.High, Top(inp)));

    /// <summary>The die on its solved metal, for Place: nothing where it is not solved as it is.</summary>
    public static IReadOnlyList<PlacedCell> Placed(Inputs inp, Phase4 p4, DieSpec s, JsonNode? state, JsonArray notes)
    {
        if (Solves(inp, p4, s, state, f => f, Sections(s)) is not { Count: > 0 } on) return [];
        var cells = PaDie.OnEm(s with { Solves = on }, Harmonics(inp, p4));
        notes.Add(Designer.Msg("info", $"The die on its EM is {cells[0].Name}, its bench {cells[^1].Name}."));
        return cells;
    }

    /// <summary>The same for a run now: null where it is not solved as it is.</summary>
    internal static IReadOnlyList<PlacedCell>? OnEm(Inputs inp, Phase4 p4, DieSpec s, JsonNode? state) =>
        Solves(inp, p4, s, state, Full, Sections(s)) is { Count: > 0 } on ? PaDie.OnEm(s with { Solves = on }, Harmonics(inp, p4)) : null;

    // ── the buttons ─────────────────────────────────────────────────────────────

    public static JsonObject? Act(string action, Inputs inp, Heavy h, JsonNode? id, JsonNode? state, JsonObject set, JsonArray messages)
    {
        JsonObject? No(string why) { messages.Add(Designer.Msg("error", why)); return null; }
        if (Designer.Host is null || Designer.Staging is null || Designer.Workspace is null) return No("EM works inside circuitRF, in an open workspace.");
        if (!DieStep.On(inp)) return No("Press Design die first.");
        var p4 = Networks.Compute(inp, h, state);
        var place = CircuitStep.Spec(inp, p4, InputStep.Compute(inp, p4, state));
        DieSpec s;
        try { s = DieStep.Spec(inp, p4, place, id).Spec; } catch (ArgumentException e) { return No(e.Message); }
        if (s.Place.Models is null) return No("Pick a model under Device Effects: a level-1 device has no layout to solve.");
        var em = (state?["dieEm"] as JsonObject)?.DeepClone() as JsonObject ?? new JsonObject();
        var now = new JsonObject { ["dieEm"] = em, ["floor"] = state?["floor"]?.DeepClone(), ["p12"] = state?["p12"]?.DeepClone() };
        if (action == "dieResize")
        {
            if (Solves(inp, p4, s, now, Full, Sections(s)) is not { } solved || solved.Count < 2) return No("No EM of the die as it is: press Run EM.");
            return Resize(inp, p4, s, solved, id, state, em, set, messages) ? new() { ["dieEm"] = em.DeepClone() } : null;
        }
        if (action == "dieRematch")
        {
            if (Solves(inp, p4, s, now, Full, Sections(s)) is not { Count: > 0 } on) return No("No EM of the die as it is: press Run EM.");
            if (DieStep.Match(inp, id, s with { Solves = on, Around = s.Set }, fs: Band(p4), Harmonics(inp, p4), messages) is not { } matched) return null;
            s = DieStep.Keep(matched, inp, set) with { Solves = [], Around = null };
            em["rematched"] = DieStep.Key(inp, p4, s);
            messages.Add(Designer.Msg("info", "Capacitors rematched on the EM. Place writes them."));
        }
        else
        {
            if (FloorStep.Clay(inp, state) is not { } clay) return No("Place the die first: EM is of the placed layout.");
            if ((string?)state?["floor"]?["made"] != Made(inp, p4, s)) return No("The design changed since Place. Place, then Run EM.");
            if (action == "dieEmWhole" && State(inp, p4, s, Whole(s), state) != Is.Now)
            {
                string of = Files(inp, p4, s, Whole(s), clay).Key;
                if ((string?)em["asked"] != of)
                {
                    if (!Ask(inp, p4, s, clay, id, em, messages)) return null;
                    em["asked"] = of;
                    return new() { ["dieEm"] = em.DeepClone() };
                }
            }
            em.Remove("asked");
            if (!Run(inp, p4, s, action == "dieEmWhole" ? [Whole(s)] : Sections(s), clay, id, now, messages) && em["solves"] is null) return null;
        }
        if (Compare(inp, p4, s, now, id, messages) is { } tables) foreach (var (k, v) in tables) em[k] = v?.DeepClone();
        return new() { ["dieEm"] = em.DeepClone() };
    }

    /// <summary>The lines, spirals and capacitors resized so that the metal gives what the design's circuit models gave. The circuit is fitted to the metal first: how far its values
    /// move for that is how far the metal is off, and the drawn values are moved the other way.</summary>
    private const double Hold = 0.6;
    private static bool Resize(Inputs inp, Phase4 p4, DieSpec s, IReadOnlyList<DieSolve> solved, JsonNode? id, JsonNode? state, JsonObject em, JsonObject set, JsonArray messages)
    {
        double[] fs = Band(p4);
        // what Design die gave, for as long as nothing else is designed: a second time the values are already moved
        string of = Hash([state?["die"]?.ToJsonString() ?? ""]);
        if ((string?)em["aim"]?["of"] != of || em["aim"]!["set"] is not JsonObject)
            em["aim"] = new JsonObject { ["of"] = of, ["set"] = new JsonObject(s.Set.Select(q => KeyValuePair.Create(q.Key, (JsonNode?)q.Value))) };
        var aim = DieStep.Joined(inp, s with { Set = em["aim"]!["set"]!.AsObject().ToDictionary(q => q.Key, q => (double)q.Value!) }, id);
        Dictionary<string, double> set1 = new(s.Set);
        foreach (bool output in new[] { true, false })
        {
            Designer.Say(output ? "Resizing the output" : "Resizing the input", output ? 0.1 : 0.55);
            string[] blocks = PaDie.Side(s, output), ports = PaDie.Ports(s, output);
            double[] ohms = [.. ports.Select(p => p is "RF" or "OUT" ? 50.0 : output ? 25 : 10)];
            Complex[][,]? At(DieSpec d) => DieStep.Networks(inp, id, d, blocks, ports, [d.Set], fs[0], fs[^1], fs.Length, messages)?[0];
            // what the transistors see and the power and phase between them; the phase to the die's own pin is nobody's concern
            int pin = output ? ports.Length - 1 : 0;
            IEnumerable<double> Told(Complex[,] m)
            {
                var a = Across(m, ohms);
                int[] ours = [.. Enumerable.Range(0, ports.Length).Where(i => i != pin)];
                Complex turn = Complex.Conjugate(a[ours[0], pin]) / a[ours[0], pin].Magnitude;
                return [.. ours.SelectMany(i => ours.Select(j => a[i, j]).Append(a[i, pin] * turn)).SelectMany(z => (double[])[z.Real, z.Imaginary]), a[pin, pin].Magnitude];
            }
            if (At(s with { Solves = solved }) is not { } metal || At(aim) is not { } wanted) return false;
            // the circuit's values that come nearest to a network and stay near those drawn: several sets of lengths give nearly the same network
            Dictionary<string, double>? Fit(DieSpec d, Complex[][,] to)
            {
                double[] goal = [.. to.SelectMany(Told)];
                string[] names = PaDie.Tuned(s, blocks);
                return DieStep.Tune(inp, id, d with { Set = s.Set, Around = s.Set }, blocks, ports, fs, (m, at) => [.. m.SelectMany(Told).Zip(goal, (a, b) => a - b), .. names.Select(n => Hold * Math.Log(at[n] / s.Set[n]))], messages);
            }
            if (Fit(s, metal) is not { } like) return false;
            for (int pass = 0; pass < 2; pass++)
            {
                if (Fit(DieStep.Joined(inp, s with { Set = set1 }, id), wanted) is not { } goal) return false;
                foreach (string n in PaDie.Tuned(s, blocks))
                {
                    double was = s.Set[n], v = n[0] is 'L' or 'S' or 'D' ? was + goal[n] - like[n] : was * goal[n] / like[n];
                    set1[n] = Math.Clamp(v, Math.Max(0.4 * was, n[0] switch { 'D' => PaDie.LeastOpening, 'L' or 'S' => 20e-6, 'W' => 2 * s.Process.Least, _ => 0 }), 2 * was);
                }
            }
        }
        DieStep.Keep(s with { Set = set1 }, inp, set);
        messages.Add(Designer.Msg("info", "Resized to the EM. Place, then Run EM."));
        return true;
    }

    /// <summary>A scattering matrix in 50 Ω as one in <paramref name="ohms"/> at each port.</summary>
    private static Complex[,] Across(Complex[,] s, double[] ohms)
    {
        int n = ohms.Length;
        double[] g = [.. ohms.Select(r => (r - 50) / (r + 50))], a = [.. ohms.Select(r => Math.Sqrt(r) / (r + 50))];
        // (I - S G) X = S - G from the right-hand side's columns, by elimination
        Complex[,] m = new Complex[n, 2 * n];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++) { m[i, j] = (i == j ? 1 : 0) - g[i] * s[i, j]; m[i, n + j] = i == j ? 1 : 0; }
        for (int k = 0; k < n; k++)
        {
            int p = Enumerable.Range(k, n - k).MaxBy(i => m[i, k].Magnitude);
            for (int j = 0; j < 2 * n; j++) (m[k, j], m[p, j]) = (m[p, j], m[k, j]);
            Complex d = m[k, k];
            for (int j = 0; j < 2 * n; j++) m[k, j] /= d;
            for (int i = 0; i < n; i++) if (i != k && m[i, k] is var f && f != 0) for (int j = 0; j < 2 * n; j++) m[i, j] -= f * m[k, j];
        }
        var to = new Complex[n, n];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++) to[i, j] = Enumerable.Range(0, n).Aggregate(Complex.Zero, (t, k) => t + (s[i, k] - (i == k ? g[i] : 0)) * m[k, n + j]) * a[j] / a[i];
        return to;
    }

    private static double[] Band(Phase4 p4) => Evaluator.Linspace(p4.Spec.Low, p4.Spec.High, 3);

    /// <summary>Writes a section's layout and setup beside the die's own layout: the setup, as the host is told of it.</summary>
    private static string Write((string Layout, string Setup, string Name, string Folder, string Key) of)
    {
        Directory.CreateDirectory(of.Folder);
        File.WriteAllText(Path.Combine(of.Folder, of.Name + ".clay"), of.Layout);
        string cem = Path.Combine(of.Folder, of.Name + ".cem");
        File.WriteAllText(cem, of.Setup);
        return Path.GetRelativePath(Designer.Workspace!, cem).Replace('\\', '/');
    }

    /// <summary>The unknowns of a solve about to be run, and the memory it reaches, from its dry run; null where it would be refused or is more than this computer has for it.</summary>
    private static (double Unknowns, double Bytes)? Size(Inputs inp, DieSection e, string cem, JsonNode? id, JsonObject em, JsonArray messages)
    {
        string stands = e.Key == DieEm.Whole.Key && em["solves"] is not null ? " The two sides' result stands." : "";
        var reply = Designer.Host!(id, new JsonObject { ["call"] = "simulate", ["cnl"] = cem, ["dryRun"] = true });
        if ((string?)reply["error"] is { } no) { messages.Add(Designer.Msg("error", $"{e.Title}: {no}{stands}")); return null; }
        static double? Find(JsonNode? n, string name) => n switch
        {
            JsonObject o => o[name] is JsonValue v && v.TryGetValue(out double d) ? d : o.Select(q => Find(q.Value, name)).FirstOrDefault(q => q is not null),
            JsonArray a => a.Select(q => Find(q, name)).FirstOrDefault(q => q is not null),
            _ => null,
        };
        double unknowns = Find(reply["report"], "unknowns") ?? 0, peak = DieEm.Peak(unknowns), has = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        if (peak <= 0.55 * has) return (unknowns, peak);
        messages.Add(Designer.Msg("error", $"{e.Title}: {F(unknowns, "0")} unknowns take about {F(peak / 1e9, "0")} GB, too much for a computer of {F(has / 1e9, "0")} GB{(Final(inp) ? ": use the Quick mesh here" : "")}.{stands}"));
        return null;
    }

    /// <summary>Says what the whole die takes in one solve, before it is asked for; false where it cannot be solved here.</summary>
    private static bool Ask(Inputs inp, Phase4 p4, DieSpec s, string clay, JsonNode? id, JsonObject em, JsonArray messages)
    {
        Designer.Say("Meshing the whole die", 0.3);
        if (Size(inp, Whole(s), Write(Files(inp, p4, s, Whole(s), clay)), id, em, messages) is not { } size) return false;
        // the time from the larger side's, which grows between the square of the unknowns, the fill, and their cube
        double Points(DieSection e) => DieEm.Sweeps(e, p4.Spec.Low, p4.Spec.High, Top(inp)).Sum(q => q.Points);
        string time = em["solves"]?[DieEm.Output.Key] is JsonObject side && double.TryParse((string?)side["unknowns"], NumberStyles.Float, CultureInfo.InvariantCulture, out double was) && (double?)side["seconds"] is { } took
            ? $", about {F(Math.Max(1, took * Math.Pow(size.Unknowns / was, 2.5) * Points(Whole(s)) / Points(DieEm.Output) / 60), "0")} min" : "";
        messages.Add(Designer.Msg("warning", $"Whole die in one solve: {F(size.Unknowns, "0")} unknowns, up to {F(size.Bytes / 1e9, "0.0")} GB{time}. Press Whole die again to solve it."));
        return true;
    }

    /// <summary>The solve recorded beside its setup, where it is of this key and its file is still the one it wrote.</summary>
    private static JsonObject? Kept(string record, string key)
    {
        try
        {
            return File.Exists(record) && JsonNode.Parse(File.ReadAllText(record)) is JsonObject o && (string?)o["key"] == key && (string?)o["file"] is { } f && Path.Combine(Designer.Workspace!, f) is var file
                && File.Exists(file) && File.GetLastWriteTimeUtc(file) <= File.GetLastWriteTimeUtc(record) ? o : null;
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidOperationException) { return null; }
    }

    /// <summary>Solves each section that is not solved as it is. What was solved before one that fails stays.</summary>
    private static bool Run(Inputs inp, Phase4 p4, DieSpec s, DieSection[] which, string clay, JsonNode? id, JsonObject now, JsonArray messages)
    {
        var em = (JsonObject)now["dieEm"]!;
        if (em["solves"] is not JsonObject had) em["solves"] = had = new JsonObject();
        string made = (string)now["floor"]!["made"]!;
        var left = new List<(DieSection Section, string Cem, string Key, string Record)>();
        foreach (var e in which)
        {
            var files = Files(inp, p4, s, e, clay);
            string record = Path.Combine(files.Folder, files.Name + ".json");
            if (had[e.Key] is JsonObject one && (string?)one["key"] == files.Key && File.Exists(Path.Combine(Designer.Workspace!, (string)one["file"]!))) { one["made"] = made; one["metal"] = Metal(inp, s, e); }
            // solved already, by a run that was stopped or a design that was not saved
            else if (Kept(record, files.Key) is { } kept) { (kept["made"], kept["metal"]) = (made, Metal(inp, s, e)); had[e.Key] = kept; }
            else left.Add((e, Write(files), files.Key, record));
        }
        // every one is looked at before the first is solved
        foreach (var (e, cem, _, _) in left)
        {
            Designer.Say($"Meshing: {e.Title.ToLowerInvariant()}", 0);
            if (Size(inp, e, cem, id, em, messages) is null) return false;
        }
        for (int k = 0; k < left.Count; k++)
        {
            var (e, cem, key, record) = left[k];
            Designer.Say($"EM: {e.Title.ToLowerInvariant()}{(left.Count > 1 ? $", {k + 1} of {left.Count}" : "")}", 0.8 * k / left.Count);
            long began = System.Diagnostics.Stopwatch.GetTimestamp();
            var reply = Designer.Host!(id, new JsonObject { ["call"] = "simulate", ["cnl"] = cem });
            if ((string?)reply["touchstone"] is not { } file) { messages.Add(Designer.Msg("error", $"{e.Title}: {(string?)reply["error"] ?? "no result"}")); return false; }
            string head = string.Join("\n", File.ReadLines(file).TakeWhile(l => l.StartsWith('!')));
            had[e.Key] = new JsonObject
            {
                ["file"] = Path.GetRelativePath(Designer.Workspace!, file).Replace('\\', '/'), ["key"] = key, ["made"] = made, ["seconds"] = Math.Round(System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalSeconds), ["metal"] = Metal(inp, s, e), ["mesh"] = inp.DieMesh,
                ["unknowns"] = Regex.Match(head, @"mesh unknowns: (\d+)").Groups[1].Value,
            };
            File.WriteAllText(record, had[e.Key]!.ToJsonString());
        }
        return true;
    }

    /// <summary>What each pin of the transistor is shown, and what the network loses, on the parts' models, on the sections and on the whole die; and the drive-up on both.</summary>
    private static JsonObject? Compare(Inputs inp, Phase4 p4, DieSpec s, JsonObject now, JsonNode? id, JsonArray messages)
    {
        var on = Solves(inp, p4, s, now, Full, Sections(s));
        var whole = Solves(inp, p4, s, now, Full, Whole(s));
        if (on.Count == 0 && whole.Count == 0) return null;
        int harmonics = DieEm.Harmonics(p4.Spec.High, Top(inp), 3);
        (double, double, int)[] sweeps = [.. Enumerable.Range(1, harmonics).Select(h => (h * p4.Spec.Low, h * p4.Spec.High, 3))];
        double[] at = [.. sweeps.SelectMany(q => Evaluator.Linspace(q.Item1, q.Item2, q.Item3)).Distinct().Order()];
        Designer.Say("Comparing the loads", 0.82);
        var rows = new JsonArray();
        double worst = 1;
        (double Circuit, double Em) lost = (0, 0);
        foreach (bool output in new[] { true, false })
        {
            string[] ports = PaDie.Ports(s, output), pins = [.. ports.Where(n => n is not ("RF" or "OUT"))];
            int far = Array.FindIndex(ports, n => n is "RF" or "OUT");
            // each pin with the others at 50 Ω; in the band, what a Doherty's two transistors show each other: the main's load where the peaking one turns on, and both at the peak
            (string Pin, Complex Z, double Loss)[] Pair(Complex[,] x, double f)
            {
                var p = s.Place.Problem;
                var (l, w) = (PaDie.Loads(PaDie.Seen(x, f, [.. p.Devices.Select(PaDie.Inside)]), p), PaDie.Wanted(p));
                static Complex Of(Complex between, double wanted) => wanted * (1 + between) / (1 - between);
                double low = -10 * Math.Log10(l.ThroughBreak), high = -10 * Math.Log10(l.ThroughPeak);
                return [("main at turn-on", Of(l.Break, w.Break), low), ("main at peak", Of(l.Main, w.Main), high), ("peaking at peak", Of(l.Peaking, w.Peaking), high)];
            }
            (string Pin, Complex Z, double Loss)[][]? Of(IReadOnlyList<DieSolve> solves)
            {
                if (DieStep.Run(inp, id, PaDie.Alone(s with { Solves = solves }, PaDie.Side(s, output), ports, [s.Set], sweeps), "die-em-loads", messages) is not { } npy) return null;
                var (_, m) = npy.SMatrix("S", ports.Length);
                return [.. m.Select((x, k) => s.Two && output && k < 3 ? Pair(x, at[k]) : pins.Select(n => Array.IndexOf(ports, n)).Select((a, n) => ((s.Two ? n == 0 ? "main " : "peaking " : "") + (output ? "drain" : "gate"), 50 * (1 + x[a, a]) / (1 - x[a, a]), -10 * Math.Log10(Math.Pow(x[far, a].Magnitude, 2) / (1 - Math.Pow(x[a, a].Magnitude, 2))))).ToArray())];
            }
            var circuit = Of([]);
            var split = on.Count > 0 ? Of(on) : null;
            var one = whole.Count > 0 ? Of(whole) : null;
            if (circuit is null || circuit.Length != at.Length) return null;
            for (int k = 0; k < at.Length; k++)
            {
                // the band's ends and middle, and the middle of each harmonic
                if (k > 2 && k % 3 != 1) continue;
                for (int n = 0; n < circuit[k].Length; n++)
                {
                    var (drawn1, solved1) = (circuit[k][n], (split ?? one)![k][n]);
                    if (split is not null && one is not null && k < 3) worst = Math.Max(worst, Vswr(split[k][n].Z, one[k][n].Z));
                    rows.Add(new JsonArray(F(at[k] / 1e9, "0.###"), drawn1.Pin, Z(drawn1.Z), Z(solved1.Z), F(Vswr(solved1.Z, drawn1.Z), "0.00"),
                        split is null || one is null ? "" : F(Vswr(split[k][n].Z, one[k][n].Z), "0.000")));
                    if (output && n == 0 && k < 3) (lost.Circuit, lost.Em) = (Math.Max(lost.Circuit, drawn1.Loss), Math.Max(lost.Em, solved1.Loss));
                }
            }
        }
        if (on.Count > 0 && whole.Count > 0)
            messages.Add(Designer.Msg(worst > 1.05 ? "warning" : "info", $"Sections against the whole die: loads within a VSWR of {F(worst, "0.000")} in the band{(worst > 1.05 ? ". The two sides couple: judge by the whole die" : "")}."));
        var tables = new JsonObject { ["loads"] = rows };
        bool byWhole = on.Count == 0 || whole.Count > 0 && worst > 1.05;
        double[] fs = Band(p4);
        Designer.Say("Harmonic balance on the EM", 0.88);
        if (DieStep.DriveUp(inp, id, s, fs, 28, messages) is not { } drawn || DieStep.DriveUp(inp, id, s with { Solves = byWhole ? whole : on }, fs, 28, messages, byWhole ? harmonics : Harmonics(inp, p4)) is not { } solved) return tables;
        double average = inp.AveragePower;
        double Worst(Func<int, double> of) => fs.Select((_, k) => of(k)).Min();
        double[] most = [.. fs.Select((_, k) => 0.98 * Math.Min(drawn.Peak(k), solved.Peak(k)))];
        (string Of, double Circuit, double Em, string Format)[] results =
        [
            ("Saturated W", Worst(drawn.Peak), Worst(solved.Peak), "0.0"), ("W at 3 dB compression", Worst(k => drawn.Compressed(k)), Worst(k => solved.Compressed(k)), "0.0"),
            ("η near saturation %", 100 * Worst(k => drawn.EffAt(k, most[k])), 100 * Worst(k => solved.EffAt(k, most[k])), "0.0"),
            ("η at average %", 100 * Worst(k => drawn.EffAt(k, average)), 100 * Worst(k => solved.EffAt(k, average)), "0.0"),
            ("Gain dB", Worst(k => drawn.Gain[drawn.At(k, average)]), Worst(k => solved.Gain[solved.At(k, average)]), "0.0"), ("Output loss dB", lost.Circuit, lost.Em, "0.00"),
        ];
        tables["hb"] = new JsonArray([.. results.Select(q => (JsonNode)new JsonArray(q.Of, F(q.Circuit, q.Format), F(q.Em, q.Format)))]);
        tables["key"] = Made(inp, p4, s);
        messages.Add(Designer.Msg("info", $"On the EM, worst in the band: {F(results[0].Em, "0.0")} W saturated, {F(results[1].Em, "0.0")} W at 3 dB compression, {F(results[3].Em, "0.0")} % at average power. On circuit models: {F(results[0].Circuit, "0.0")} W, {F(results[1].Circuit, "0.0")} W, {F(results[3].Circuit, "0.0")} %. The metal costs {F(lost.Em - lost.Circuit, "0.00")} dB more in the output."));
        return tables;
    }

    private static string Z(Complex? z) => z is { } v ? $"{F(v.Real, "0.0")}{(v.Imaginary < 0 ? "−" : "+")}j{F(Math.Abs(v.Imaginary), "0.0")}" : "";
    private static double Vswr(Complex a, Complex b) { double m = ((b - a) / (b + Complex.Conjugate(a))).Magnitude; return m < 1 ? (1 + m) / (1 - m) : double.PositiveInfinity; }

    // ── the page ────────────────────────────────────────────────────────────────

    public static void Show(Inputs inp, Phase4 p4, DieSpec? s, JsonNode? state, JsonObject ro, JsonObject steps, JsonObject enabled, JsonArray messages)
    {
        enabled["dieMesh"] = DieStep.Can(inp);
        foreach (string table in new[] { "dieEmSolves", "dieEmLoads", "dieEmHb" }) ro[table] = Designer.Table([""], [""], []);
        steps["dieEm"] = "notStarted";
        if (s is null || !DieStep.On(inp)) return;
        double top = Top(inp);
        if (DieEm.Harmonics(p4.Spec.High, top) < 3) messages.Add(Designer.Msg("warning", $"The die's ground vias are solved up to {F(top / 1e9, "0")} GHz: {(DieEm.Harmonics(p4.Spec.High, top) == 1 ? "no harmonic" : "not the third harmonic")}. A thinner substrate goes higher."));
        var at = DieEm.Of(s).Select(e => (Section: e, Is: State(inp, p4, s, e, state))).ToList();
        ro["dieEmSolves"] = Designer.Table(["Section", "EM", "Unknowns"], ["", "", ""], [.. at.Select(q => (string[])[q.Section.Title,
            q.Is switch { Is.Now => "solved", Is.Near => "solved with other capacitors", Is.Edited => "out of date: layout edited", Is.Changed => "out of date", _ => q.Section.Key == DieEm.Whole.Key ? "optional" : "not solved" },
            q.Is == Is.None ? "" : (string?)state!["dieEm"]!["solves"]![q.Section.Key]!["unknowns"] ?? ""])]);
        bool now = at.Take(2).All(q => q.Is >= Is.Near);
        steps["dieEm"] = now ? "done" : at.Take(2).Any(q => q.Is != Is.None) ? "attention" : "notStarted";
        if (!at.Any(q => q.Is >= Is.Near) || state?["dieEm"] is not JsonObject em) return;
        if (em["loads"] is JsonArray loads) ro["dieEmLoads"] = Table(["GHz", "Pin", "Circuit Ω", "EM Ω", "VSWR", "Whole die"], loads);
        if (em["hb"] is JsonArray hb) ro["dieEmHb"] = Table(["Worst in band", "Circuit", "EM"], hb);
        if ((string?)em["key"] is { } key && key != Made(inp, p4, s)) messages.Add(Designer.Msg("info", "The design changed since these results. Place, then Run EM."));
    }

    private static JsonObject Table(string[] head, JsonArray rows) => new()
    { ["columns"] = new JsonArray([.. head.Select(c => (JsonNode)c)]), ["units"] = new JsonArray([.. head.Select(_ => (JsonNode)"")]), ["rows"] = rows.DeepClone() };
}
