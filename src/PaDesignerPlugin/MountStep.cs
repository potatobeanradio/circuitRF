// A die mounted for test (R-mm-9): on probes as it is, in a leadless package on a board, wired straight to a board, or face down on it. The wires or bumps, the package and the start of each
// board line are solved in 3D around a blank die; the board's match and the drive-up then stand on that solve.
using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CircuitRF.PaDesign;

namespace CircuitRF.PaDesign.Plugin;

internal static class MountStep
{
    public const string Probes = "Bare die on probes", Packaged = "Leadless package on a board", Board = "Die on a board", Flip = "Flip chip on a board", Shortest = "Shortest RF wires";
    /// <summary>The packages tried, by body area.</summary>
    private static readonly string[] Types = ["QFN-3x3-16", "QFN-4x4-20", "QFN-4x4-24", "QFN-5x5-20", "DFN-6x5-8", "QFN-6x6-20", "DFN-7x6.5-6", "QFN-8x8-20", "DFN-7x10-10"];

    /// <summary>How much warmer than its board a die may be before the page says so, K.</summary>
    private const double Hot = 60;
    private static string F(double v, string fmt) => double.IsFinite(v) ? v.ToString(fmt, CultureInfo.InvariantCulture) : "—";
    public static bool On(Inputs inp) => DieStep.On(inp) && inp.Mount != Probes;

    public static void Read(JsonObject p, Inputs o)
    {
        o.Mount = Inputs.S(p, "mount", Probes); o.MountType = Inputs.S(p, "mountType", Shortest);
        o.MountWire = Inputs.Q(p, "mountWire", 25.4e-6); o.MountLoop = Inputs.Q(p, "mountLoop", 0.1e-3);
        o.MountBump = MountBump.All.FirstOrDefault(b => b.Name == Inputs.S(p, "mountBump", "")) ?? MountBump.All[0];
        o.MountIn = new(Inputs.Q(p, "mountInL", 0), Inputs.Q(p, "mountInS", 0)); o.MountOut = new(Inputs.Q(p, "mountOutL", 0), Inputs.Q(p, "mountOutS", 0));
    }

    private static readonly Dictionary<string, JsonObject> Asked = [];
    private static JsonObject Package(string type, JsonNode? id)
    {
        if (Asked.TryGetValue(type, out var had)) return had;
        var reply = Designer.Host!(id, new JsonObject { ["call"] = "package", ["name"] = type });
        return reply["inside"] is JsonObject ? Asked[type] = reply : throw new ArgumentException((string?)reply["error"] ?? $"{type} has no room for a die.");
    }

    private static MountBody Body(string type, JsonNode? id)
    {
        var r = Package(type, id);
        var inside = (JsonObject)r["inside"]!;
        var sides = r["leads"]!.AsArray().ToDictionary(l => (string)l!["name"]!, l => (string)l!["side"]!);
        var lands = r["padLands"]!.AsArray().ToDictionary(l => (string)l!["name"]!, l => ((double)l!["x"]!, (double)l!["y"]!));
        var ring = (inside["attachShape"] as JsonArray ?? []).Select(q => (X: (double)q![0]!, Y: (double)q![1]!)).ToList();
        // the widest rectangle of a pad with shoulders is the one its long sides have
        double top = ring.Max(q => q.Y), wide = 2 * ring.Where(q => q.Y > top - 1e-6).Max(q => Math.Abs(q.X));
        return new MountBody
        {
            Type = type, Pad = (string)r["pad"]!, PadW = wide, PadH = 2 * top, LeadTop = (double)inside["leadTop"]!, MouldK = (double?)r["mouldK"] ?? 0, MouldEr = (double?)r["mouldEr"] ?? 1,
            Leads = [.. inside["innerEnds"]!.AsArray().Select(e => (Name: (string)e!["name"]!, E: e)).Where(e => sides.ContainsKey(e.Name) && lands.ContainsKey(e.Name))
                .Select(e => new MountLead(e.Name, sides[e.Name], (double)e.E["x"]!, (double)e.E["y"]!, (double)e.E["width"]!, (double)e.E["height"]!, lands[e.Name]))],
        };
    }

    /// <summary>The mounted die as the page has it, and its floor plan.</summary>
    public static MountSpec Spec(Inputs inp, Phase4 p4, DieSpec s, JsonNode? id)
    {
        if (inp.PcbTechnology is null) throw new ArgumentException("Pick a PCB technology (Process): the board the die is tested on.");
        var floor = FloorStep.Of(inp, s, id);
        s = s with { Ways = floor.Ways };
        MountBody body;
        if (inp.Mount == Board) body = new();
        else if (inp.Mount == Flip) body = new() { FaceDown = true };
        else if (inp.MountType != Shortest) body = Body(inp.MountType, id);
        else body = Types.Select(t => Body(t, id)).Where(b => PaMount.Misfit(b, floor.Die) is null).MinBy(b => PaMount.Reach(s, floor, b))
                ?? throw new ArgumentException($"No leadless package takes a die of {F(floor.Die.W * 1e3, "0.00")} x {F(floor.Die.H * 1e3, "0.00")} mm: put it on a board.");
        var (h, er) = Laminate.Slab(inp.PcbTechnology);
        double hw = floor.Die.W / 2 + 0.1e-3, hh = floor.Die.H / 2 + 0.1e-3;
        (double X, double Y)[] ring = body.OnBoard ? [(-hw, -hh), (hw, -hh), (hw, hh), (-hw, hh)]
            : [.. Package(body.Type, id)["inside"]!["attachShape"]!.AsArray().Select(q => ((double)q![0]!, (double)q![1]!))];
        double high = p4.Spec.High;
        double Rule(string kind) => (inp.PcbTechnology["rules"] as JsonArray ?? []).OfType<JsonObject>().Where(r => ((string?)r["kind"] ?? "").Equals(kind, StringComparison.OrdinalIgnoreCase)).Select(r => (double?)r["value"]).FirstOrDefault() ?? 0.15e-3;
        var made = new MountSpec
        {
            Die = s, Floor = floor, Body = body, WireDiameter = inp.MountWire, Loop = inp.MountLoop, DieTop = DieTechnology.Of(inp, null).Top, BoardH = h, BoardEr = er, BoardT = Copper(inp.PcbTechnology),
            Line50 = Laminate.Width(inp.PcbTechnology, 50), Layers = DieTechnology.Of(inp, null).Layers,
            Bump = inp.MountBump, CopperGap = Rule("MinSpacing"), CopperLeast = Rule("MinWidth"), PadLayers = body.FaceDown ? FloorStep.Layers(inp, s) : null, Artwork = body.FaceDown ? null : PadVias.Artwork(inp.PcbTechnology, ring, 0, body.OnBoard),
            Input = inp.MountIn, Output = inp.MountOut,
            // to the third harmonic where a package is still small there, else what the board's match works on
            Stop = 3 * high <= 12e9 ? 3 * high : 1.2 * high,
        };
        if (!body.FaceDown) return made;
        var (copper, vias, _) = PaMount.Ground(made);
        return made with { Artwork = PadVias.Artwork(inp.PcbTechnology, copper, vias, PaMount.Via, PaMount.Drill) };
    }

    private static double Copper(JsonObject board) => (board["stackup"] as JsonArray ?? []).OfType<JsonObject>().Where(l => (string?)l["kind"] == "conductor").Select(l => (double?)l["thickness"] ?? 0).FirstOrDefault(t => t > 0, 35e-6);

    private static EmBlock Block(MountSpec m) => new("mount_" + PaMount.Tail(m.Body), PaMount.EmName(m), m.Body.FaceDown ? "Bumps and board" : m.Body.OnBoard ? "Wires and board" : "Package and wires");
    private static (string File, IReadOnlyList<string> Ports)? Solved(MountSpec m, JsonNode? state, Func<string, string> path) => EmStep.SolvedOne(state, Block(m), state?["mount"]?["solves"] as JsonObject, path);
    private static string Full(string file) => Path.GetFullPath(file, Designer.Workspace!).Replace('\\', '/');

    /// <summary>What Place writes for the mount, from the die's own cells.</summary>
    public static IReadOnlyList<PlacedCell> Placed(Inputs inp, Phase4 p4, PlaceSpec place, IReadOnlyList<PlacedCell> die, JsonNode? id, JsonNode? state, JsonArray notes)
    {
        if (!On(inp) || Designer.Host is null) return [];
        try
        {
            if (place.Models is null) throw new ArgumentException("A level-1 device has no die layout to mount. Pick a model under Device Effects.");
            var m = Spec(inp, p4, DieStep.Spec(inp, p4, place, id).Spec, id);
            if (PaMount.Misfit(m.Body, m.Floor.Die) is { } no) notes.Add(Designer.Msg("warning", no));
            string own = PaDie.Name(place.Name);
            List<PlacedCell> cells = [.. PaMount.Cells(m, die.First(c => c.Name == own).Cnl)];
            notes.Add(Designer.Msg("info", $"The die {(m.Body.FaceDown ? "face down on a board" : m.Body.OnBoard ? "on a board" : "in " + m.Body.Type)} is {PaMount.Name(m)}, its board {PaMount.Name(m)}_eval."));
            if (Solved(m, state, f => f) is { } solve)
            {
                cells.AddRange(PaMount.OnEm(m with { Solved = solve }, (die.FirstOrDefault(c => c.Name == own + "_em") ?? die.First(c => c.Name == own)).Cnl, die.Any(c => c.Name == own + "_em") ? own + "_em" : own));
                notes.Add(Designer.Msg("info", $"On its 3D EM the bench is {cells[^1].Name}."));
            }
            return cells;
        }
        catch (ArgumentException e) { notes.Add(Designer.Msg("warning", $"Not mounted. {e.Message}")); return []; }
    }

    // ── the buttons ─────────────────────────────────────────────────────────────

    public static JsonObject? Act(string action, Inputs inp, Heavy h, JsonNode? id, JsonNode? state, JsonObject set, JsonArray messages)
    {
        JsonObject? No(string why) { messages.Add(Designer.Msg("error", why)); return null; }
        if (Designer.Host is null || Designer.Staging is null || Designer.Workspace is null) return No("This works inside circuitRF, in an open workspace.");
        if (!DieStep.On(inp)) return No("Press Design die first.");
        if (!On(inp)) return No("On probes there is nothing to mount: pick a package or a board.");
        var p4 = Networks.Compute(inp, h, state);
        var mount = (state?["mount"] as JsonObject)?.DeepClone() as JsonObject ?? new JsonObject();
        try
        {
            var place = CircuitStep.Spec(inp, p4, InputStep.Compute(inp, p4, state));
            if (place.Models is null) return No("Pick a model under Device Effects: a level-1 device has no layout to mount.");
            var s = DieStep.Spec(inp, p4, place, id).Spec;
            var m = Spec(inp, p4, s, id);
            if (action == "mountEm")
            {
                if (mount["solves"] is not JsonObject had) mount["solves"] = had = new JsonObject();
                if ((string?)state?["p12"]?["mount"] != Made(m)) return No("The design changed since Place. Place, then Run 3D EM.");
                if (!EmStep.SolveOne(inp, id, state, Block(m), had, messages)) return null;
                messages.Add(Designer.Msg("info", "Solved. Match board fits the board to it; Place writes the bench on it."));
            }
            m = m with { Solved = EmStep.SolvedOne(state, Block(m), mount["solves"] as JsonObject, Full) };
            if (action == "mountMatch")
            {
                if (Sweep(inp, m, p4, id, 5, messages) is not { } at) return null;
                double eeff = Laminate.Microstrip(m.Line50 / m.BoardH, m.BoardEr).Eeff;
                m = m with { Input = PaMount.Match(at, 0, 1, eeff), Output = PaMount.Match(at, 2, 3, eeff) };
                foreach (var (name, v) in new[] { ("mountInL", m.Input.Line), ("mountInS", m.Input.Stub), ("mountOutL", m.Output.Line), ("mountOutS", m.Output.Stub) }) set[name] = F(v * 1e3, "0.##") + " mm";
            }
            if (Compare(inp, p4, m, id, state, messages) is { } tables) foreach (var (k, v) in tables) mount[k] = v?.DeepClone();
        }
        catch (ArgumentException e) { return No(e.Message); }
        return new() { ["mount"] = mount };
    }

    /// <summary>What of the mount is geometry: the cell that is solved.</summary>
    internal static string Made(MountSpec m)
    {
        var cells = PaMount.Cells(m with { Input = default, Output = default }, "");
        int at = cells.ToList().FindIndex(c => c.Name == PaMount.EmName(m));
        // face down the board's ground copper and the die's own ground pads are part of what was solved
        return CircuitStep.DesignOf(cells[at].Cnl + cells[at].Derive + (m.Body.FaceDown ? cells[at - 1].Derive + m.Artwork : ""));
    }
    /// <summary>The same of the page as it is, for Place to record; null where there is no mount.</summary>
    internal static string? Made(Inputs inp, Phase4 p4, PlaceSpec place, JsonNode? id)
    {
        try { return On(inp) && Designer.Host is not null && place.Models is not null ? Made(Spec(inp, p4, DieStep.Spec(inp, p4, place, id).Spec, id)) : null; } catch (ArgumentException) { return null; }
    }

    private static List<(double F, Complex[,] S)>? Sweep(Inputs inp, MountSpec m, Phase4 p4, JsonNode? id, int points, JsonArray messages)
    {
        if (DieStep.Run(inp, id, OnItsBoard(PaMount.Alone(m, p4.Spec.Low, p4.Spec.High, points), inp, m), "mount-alone", messages) is not { } npy) return null;
        var (_, s) = npy.SMatrix("S", 4);
        return [.. Evaluator.Linspace(p4.Spec.Low, p4.Spec.High, points).Zip(s)];
    }

    /// <summary>A netlist run by itself is read in one technology, the die's: the board's lines and vias state their own. A placed cell has the board's, and states nothing.</summary>
    private static string OnItsBoard(string cnl, Inputs inp, MountSpec m)
    {
        var slab = (inp.PcbTechnology!["stackup"] as JsonArray ?? []).OfType<JsonObject>().First(l => (string?)l["kind"] == "dielectric" && (double?)l["thickness"] > 0);
        string on = string.Create(CultureInfo.InvariantCulture, $" H={m.BoardH:R} T={m.BoardT:R} Er={m.BoardEr:R} Sigma=5.8E+07 TanD={(double?)slab["tanD"] ?? 0:R}"), via = (2e-7 * m.BoardH * (Math.Log(4 * m.BoardH / 0.3e-3) + 1)).ToString("R", CultureInfo.InvariantCulture);
        cnl = Regex.Replace(cnl, @"(?m)^(  MLIN:T(?:[LMSF](?:RF|OUT|VDD|VG|VGP)|[ABC](?:VDD|VG|VGP)) .*)$", "$1" + on);
        return Regex.Replace(cnl, @"(?m)^  VIAGND:(VC[AB](?:VDD|VG|VGP)) (\S+) 0$", $"  L:$1 $2 0 L={via}");
    }

    private sealed record Result(double Peak, double Compressed, double Near, double Average, double Gain);

    private static JsonObject? Compare(Inputs inp, Phase4 p4, MountSpec m, JsonNode? id, JsonNode? state, JsonArray messages)
    {
        double[] fs = Evaluator.Linspace(p4.Spec.Low, p4.Spec.High, 3);
        Designer.Say("The mount over the band", 0.82);
        var tables = new JsonObject { ["of"] = Made(m), ["tail"] = PaMount.Tail(m.Body) };
        var at = Sweep(inp, m, p4, id, 3, messages);
        if (at is not null)
        {
            double eeff = Laminate.Microstrip(m.Line50 / m.BoardH, m.BoardEr).Eeff;
            static double Vswr(double g) => g < 1 ? (1 + g) / (1 - g) : double.PositiveInfinity;
            double Seen(int pad, MountMatch with) => Vswr(at.Max(q => PaMount.Seen(q.S, pad, pad + 1, with, q.F, eeff).Magnitude));
            tables["match"] = new JsonArray(new JsonArray("RF in", F(Seen(0, default), "0.00"), F(Seen(0, m.Input), "0.00")), new JsonArray("RF out", F(Seen(2, default), "0.00"), F(Seen(2, m.Output), "0.00")));
        }
        var place = m.Die.Place with { Frequencies = fs, Drives = Evaluator.Linspace(0.1, 1, 28) };
        var die = m.Die with { Place = place };
        string own = PaDie.Name(place.Name);
        var cells = PaDie.Cells(die, m.Floor);
        // the same die on both sides: on its EM only where the mount is solved too
        var solved = m.Solved is null ? null : DieEmStep.OnEm(inp, p4, die, state);
        var onDie = solved ?? cells;
        string name = solved is null ? own : own + "_em";
        DieStep.Drive? Of(string cnl, string stem) => DieStep.Read(DieStep.Run(inp, id, cnl, stem, messages, partial: true), place, fs, messages);
        Designer.Say("Harmonic balance: the bare die", 0.86);
        var bare = Of(onDie[^1].Cnl, "mount-bare");
        Designer.Say("Harmonic balance: the die mounted", 0.93);
        string text = onDie.First(c => c.Name == name).Cnl;
        var mounted = Of(OnItsBoard((m.Solved is null ? PaMount.Cells(m with { Die = die }, cells.First(c => c.Name == own).Cnl) : PaMount.OnEm(m with { Die = die }, text, name))[^1].Cnl, inp, m), "mount-eval");
        if (bare is null || mounted is null) return tables;
        double average = inp.AveragePower;
        double Worst(Func<int, double> of) => fs.Select((_, k) => of(k)).Min();
        double[] most = [.. fs.Select((_, k) => 0.98 * Math.Min(bare.Peak(k), mounted.Peak(k)))];
        Result Sum(DieStep.Drive d) => new(Worst(d.Peak), Worst(k => d.Compressed(k)), 100 * Worst(k => d.EffAt(k, most[k])), 100 * Worst(k => d.EffAt(k, average)), Worst(k => d.Gain[d.At(k, average)]));
        var (a, b) = (Sum(bare), Sum(mounted));
        tables["hb"] = new JsonArray(new JsonArray("Saturated W", F(a.Peak, "0.0"), F(b.Peak, "0.0")), new JsonArray("W at 3 dB compression", F(a.Compressed, "0.0"), F(b.Compressed, "0.0")), new JsonArray("η near saturation %", F(a.Near, "0.0"), F(b.Near, "0.0")),
            new JsonArray("η at average %", F(a.Average, "0.0"), F(b.Average, "0.0")), new JsonArray("Gain dB", F(a.Gain, "0.0"), F(b.Gain, "0.0")));
        tables["on"] = m.Solved is null ? "circuit models" : (solved is null ? "die on circuit models" : "die on its EM") + ", mount on 3D EM";
        messages.Add(Designer.Msg("info", $"Mounted, worst in the band: {F(b.Peak, "0.0")} W saturated, {F(b.Compressed, "0.0")} W at 3 dB compression, {F(b.Average, "0.0")} % at average power. On probes: {F(a.Peak, "0.0")} W, {F(a.Compressed, "0.0")} W, {F(a.Average, "0.0")} % ({(string)tables["on"]!})."));
        return tables;
    }

    // ── the page ────────────────────────────────────────────────────────────────

    public static void Show(Inputs inp, Phase4 p4, DieSpec? s, JsonNode? id, JsonNode? state, JsonObject ro, JsonObject steps, JsonObject enabled, JsonArray messages)
    {
        foreach (string table in new[] { "mountPins", "mountMatch", "mountHb" }) ro[table] = Designer.Table([""], [""], []);
        ro["mountInfo"] = "";
        steps["mount"] = "notStarted";
        enabled["mount"] = DieStep.Can(inp);
        enabled["mountType"] = DieStep.Can(inp) && inp.Mount == Packaged;
        foreach (string n in new[] { "mountInL", "mountInS", "mountOutL", "mountOutS" }) enabled[n] = DieStep.Can(inp) && inp.Mount != Probes;
        foreach (string n in new[] { "mountWire", "mountLoop" }) enabled[n] = DieStep.Can(inp) && inp.Mount is Packaged or Board;
        enabled["mountBump"] = DieStep.Can(inp) && inp.Mount == Flip;
        if (s is null || Designer.Host is null) return;
        if (inp.Mount == Probes) { ro["mountInfo"] = $"Ground pads each side of RF in and out, {F(inp.PadPitch * 1e6, "0")} µm pitch. The bench is the die's own."; if (DieStep.On(inp)) steps["mount"] = "done"; return; }
        try
        {
            var m = Spec(inp, p4, s, id);
            if (PaMount.Misfit(m.Body, m.Floor.Die) is { } no) messages.Add(Designer.Msg("warning", no, "mountType"));
            var joins = PaMount.Joins(m);
            if (m.Body.FaceDown) foreach (string say in PaMount.Ground(m).Problems) messages.Add(Designer.Msg("warning", say, "padPitch"));
            ro["mountInfo"] = m.Body.FaceDown ? $"{m.Bump.Name} on every pad, {PaMount.Grounds(m)} of them on ground. {F(m.BoardH * 1e3, "0.###")} mm laminate, 50 Ω is {F(m.Line50 * 1e3, "0.00")} mm wide.\nThe board's ground is {F((m.BoardH + m.Bump.Height) * 1e3, "0.00")} mm from the die's lines, and is not in the die's own EM."
                : m.Body.OnBoard ? $"On the board's ground, {F(m.BoardH * 1e3, "0.###")} mm laminate. 50 Ω is {F(m.Line50 * 1e3, "0.00")} mm wide."
                : $"{m.Body.Type}, pad {F(m.Body.PadW * 1e3, "0.0#")} x {F(m.Body.PadH * 1e3, "0.0#")} mm, die {F(m.Floor.Die.W * 1e3, "0.00")} x {F(m.Floor.Die.H * 1e3, "0.00")} mm.\nThe mould over the die is not in the die's own EM.";
            // what the supply gives at average power, by Design die's own harmonic balance
            double eff = (state?["die"]?["rows"] as JsonArray ?? []).Select(r => double.TryParse(((string?)r![3] ?? "").Split('/')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v / 100 : double.NaN).Where(double.IsFinite).DefaultIfEmpty(0.3).Min();
            double supply = inp.AveragePower / Math.Max(eff, 0.05) / ((Level1Device)s.Place.Problem.Devices[0]).Vdd;
            if (m.Body.FaceDown)
            {
                // at average power a Doherty's heat is nearly all its main transistor's
                double heat = inp.AveragePower * (1 / Math.Max(eff, 0.05) - 1), rise = PaMount.Warmer(m, m.Floor.Blocks[PaDie.Transistor].Box, heat, DieTechnology.Conducts(inp) * s.Process.Height);
                ro["mountInfo"] += double.IsFinite(rise) ? $"\nHeat leaves by the ground bumps: {F(heat, "0.0")} W at average power makes the die {F(rise, "0")} °C warmer than the board at the {(s.Two ? "main " : "")}transistor." : "";
                if (double.IsInfinity(rise)) messages.Add(Designer.Msg("error", "The die has no ground pad, so face down it has no ground and no way out for heat. Add Ground pads (Floor plan).", "diePads"));
                else if (rise > Hot) messages.Add(Designer.Msg("warning", $"{F(rise, "0")} °C over the board at average power. Ground pads nearer the transistors help{(m.Bump.Kelvin > 50 ? ", and so do gold studs" : "")}.", "diePads"));
            }
            bool down = m.Body.FaceDown;
            double limit = down ? PaMount.BumpAmps : PaMount.WireAmps * Math.Pow(inp.MountWire / 25.4e-6, 1.5);
            var rows = joins.Select(j =>
            {
                double amps = j.Net == "VDD" ? supply / joins.Count(q => q.Net == "VDD") : 0;
                if (amps / j.Wires.Count > limit) messages.Add(Designer.Msg("warning", $"{F(amps, "0.0")} A on {j.Wires.Count} drain supply {(down ? "bump" : "wire")}{(j.Wires.Count > 1 ? "s" : "")}: {(int)Math.Ceiling(amps / limit)} are needed. Add pads, or make them larger.", "diePads"));
                return (string[])[FloorStep.Functions.First(f => f.Net == j.Net).Word, down ? F(PaMount.Width(m, j) * 1e3, "0.00") : m.Body.OnBoard ? "line" : j.Lead.Name, j.Wires.Count.ToString(CultureInfo.InvariantCulture), .. down ? Array.Empty<string>() : [F(j.Span * 1e3, "0.00")], amps > 0 ? F(amps, "0.00") : ""];
            });
            ro["mountPins"] = down ? Designer.Table(["Pad", "Line mm", "Bumps", "Average A"], ["", "", "", ""], [.. rows]) : Designer.Table(["Pad", "Lead", "Wires", "Span mm", "Average A"], ["", "", "", "", ""], [.. rows]);
            bool solved = Solved(m, state, Full) is not null;
            steps["mount"] = solved ? "done" : "notStarted";
            if (state?["mount"] is not JsonObject had || (string?)had["tail"] != PaMount.Tail(m.Body)) return;
            if (had["match"] is JsonArray match) ro["mountMatch"] = Rows(["VSWR at the die", "No match", "Matched"], match);
            if (had["hb"] is JsonArray hb) { ro["mountHb"] = Rows(["Worst in band", "On probes", "Mounted"], hb); ro["mountInfo"] += $"\nResults: {(string?)had["on"]}."; }
            if ((string?)had["of"] != Made(m)) { messages.Add(Designer.Msg("info", "The mount changed since these results.")); steps["mount"] = "attention"; }
        }
        catch (ArgumentException e) { ro["mountInfo"] = e.Message; messages.Add(Designer.Msg("warning", e.Message)); steps["mount"] = "attention"; }
    }

    private static JsonObject Rows(string[] head, JsonArray rows) => new()
    { ["columns"] = new JsonArray([.. head.Select(c => (JsonNode)c)]), ["units"] = new JsonArray([.. head.Select(_ => (JsonNode)"")]), ["rows"] = rows.DeepClone() };
}
