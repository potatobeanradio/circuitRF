// Phase 4, input (DOH-11): the inputs designed with the output solved together (D-12) on level-1 devices, the match point
// as a visible choice, the splitter fitted to the lag wanted across the band, §8.8's checks, the gate bias and threshold
// spread, §8.1's theory, and the two-drive benchmark. Every number comes from src/PaDesign; this file lays it out.
using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using CircuitRF.PaDesign;

namespace CircuitRF.PaDesign.Plugin;

internal sealed record Phase4In(
    PaProblem Matched, InputResult AsMatched, InputResult? Designed, double MatchDrive, double BreakDrive, double[] Fs,
    SplitterFit? Split, double[]? Wanted, IReadOnlyList<InputCheck> Checks, double ThetaPm, IReadOnlyList<BiasRow> Bias,
    (double Low, double High) Spread, string Key, double TurnOnDrive, InputResult Now, string Loading)
{
    /// <summary>The product's gate and drain paths when the input was designed to the packaged gate (DOH-13), else null.</summary>
    public PackagedPaths? Package { get; init; }
    /// <summary>The phase-4 network as designed (lumped), which the bare amplifier is placed from.</summary>
    public INetwork? BareNetwork { get; init; }
    /// <summary>A packaged design's input for the bare amplifier beside it, matched to the bare gate: a match made through the
    /// package's gate path is a mismatch without it. Null when there is no package.</summary>
    public (PaProblem Matched, InputResult? Designed, SplitterFit? Split)? Bare { get; init; }

    /// <summary>The input tuned on the nonlinear model, when that has been run for this design.</summary>
    public Tuned? Tuned { get; init; }

    /// <summary>True when every input this design places has been designed.</summary>
    public bool Ready => Designed is not null && Bare is not { Designed: null };
}

internal static partial class InputStep
{
    private static string F(double v, string fmt) => v.ToString(fmt, CultureInfo.InvariantCulture);
    private static double Deg(double d) => ((d % 360) + 360) % 360;
    private static readonly double[] Drives = Evaluator.Linspace(0.04, 1, 25);

    private static (InputMatch How, double Drive) Match(Inputs inp, double brk) => inp.JMatch switch
    {
        "Cgs only" => (InputMatch.CgsOnly, brk),
        "at break point" when inp.OnePath => (InputMatch.Peak, 1),
        "at peak" => (InputMatch.Peak, 1),
        "between" => (InputMatch.AtDrive, Math.Clamp(inp.JBetween, brk, 1)),
        _ => (InputMatch.BreakPoint, brk),
    };

    // with one path the input alone shapes the gain and the phase, and the compression asked for is part of the gain
    private static InputGoal Goal(Inputs inp) => inp.OnePath ? new() { AmPmDeg = inp.JHold, MaxDriveDb = inp.JMaxDrive, AmAmDb = inp.PeakCompDb } : new() { AmPmDeg = inp.JHold, MaxDriveDb = inp.JMaxDrive };

    /// <summary>What the devices look into at the centre: a Doherty's combining node, or the one device's own load.</summary>
    private static Complex Seen(OutputDesign d) => d.Paths.Count > 1 ? d.NodeLoad(d.Centre) : d.Network().At(d.Centre).Z[0, 0];

    private static string Key(Inputs inp, OutputDesign d, bool bare = false) => string.Join("|", bare ? "" : inp.Package.Trim(), F(d.Main.Mm, "R"), F(d.Paths[^1].Mm, "R"), F(d.Laws[^1].PhaseDeg, "R"),
        F(d.Laws[^1].TurnOn, "R"), Seen(d).ToString(CultureInfo.InvariantCulture), inp.PerMm.ToString(), inp.JMatch, F(inp.JBetween, "R"),
        F(inp.JHold, "R"), F(inp.JMaxDrive, "R"));

    /// <summary>What the packaged gate paths depend on: the design, the package, the dies and the wires.</summary>
    private static string PkgKey(Inputs inp, Phase4 p4, JsonNode? state) => PkgKey(inp, p4.Design) + "|" + string.Join(",", Networks.Loops(p4, state, rematched: false).Select(kv => $"{kv.Key}:{F(kv.Value, "R")}")) + "|" + string.Join(",", Networks.DrainLines(inp, p4.Design).Select(l => F(l.Width, "R")));

    internal static string TuneKey(Inputs inp, Phase4 p4, JsonNode? state) => PkgKey(inp, p4, state) + Seen(p4.Design).ToString(CultureInfo.InvariantCulture);

    private static string PkgKey(Inputs inp, OutputDesign d) => string.Join("|", inp.Package.Trim(), F(d.Main.Mm, "R"), F(d.Paths[^1].Mm, "R"),
        inp.PcbTech, F(inp.GateLineMm, "R"), inp.DieTech.Length > 0 ? inp.DieTech : F(inp.DieThick, "R"), inp.First.Dies, inp.Paths[^1].Dies, inp.Arrangement, F(inp.DieMmPerMm, "R"), F(inp.DieDepth, "R"), F(inp.CapDepth, "R"),
        string.Join(",", inp.Wires.Select(w => $"{w.Array}:{w.Count}:{F(w.Mil, "R")}")),
        inp.InPkg == "none" ? "" : inp.InPkg + inp.InPkgPads + (inp.GateLoop == 0.3e-3 ? "" : $"g{F(inp.GateLoop, "R")}") + (inp.Low.Count == 0 ? "" : "a" + string.Join(",", inp.Low.Order())) + (inp.InGap == 0.6e-3 ? "" : $"i{F(inp.InGap, "R")}") + F(inp.InPkgR, "R") + F(inp.PerMm.RinOhmMm, "R") + F(inp.PerMm.Cgs, "R") + string.Join(",", inp.InParts.Select(r => $"{r.Device}:{F(r.C, "G6")}:{r.Count}:{F(r.Mil, "R")}:{F(r.L, "R")}:{F(r.CLead, "R")}")) + string.Concat(inp.Paths.Select(q => q.Path.Id).Select(q => Networks.Trap(inp, d, q) is { } t ? $"h{q}:{F(t.C, "G6")}:{t.Count}:{F(t.Mil, "R")}:{F(t.At, "R")}" : "")), d.NodeLoad(d.Centre).ToString(CultureInfo.InvariantCulture));

    /// <summary>Whether a key is still of this design when wires, values and gate resistance are left out of it: an input made for other ones is kept until it is designed again.
    /// Changed are the fields at <paramref name="free"/> beside the wires' own, and a load by less than a VSWR of 1.15, since the wires are part of what the devices see.</summary>
    internal static bool Near(string? was, string now, params int[] free)
    {
        if (was is null) return false;
        if (was == now) return true;
        string[] a = was.Split('|'), b = now.Split('|');
        return a.Length == b.Length && a.Length > InPkgAt && Enumerable.Range(0, a.Length).All(i => a[i] == b[i] || free.Contains(i) || i switch
        {
            WiresAt => Arrays(a[i]).SequenceEqual(Arrays(b[i])),
            InPkgAt => Kind(a[i]) == Kind(b[i]),
            LoopsAt => Arrays(a[i]).Select(q => q.Name).SequenceEqual(Arrays(b[i]).Select(q => q.Name)),
            _ => LoadNear(a[i], b[i]),
        });
        // an array with no wires is another network
        static IEnumerable<(string Name, bool Any)> Arrays(string s) => s.Split(',').Select(q => q.Split(':')).Select(q => (q[0], q.Length < 2 || q[1] != "0"));
        static string Kind(string s) => new([.. s.TakeWhile(c => char.IsLetter(c) || c == ' ')]);
    }

    private const int WiresAt = 12, InPkgAt = 13, LoopsAt = 15;

    /// <summary>Two fields that end in an impedance, alike before it and with loads close to each other.</summary>
    private static bool LoadNear(string was, string now)
    {
        var (p, q) = (Load().Match(was), Load().Match(now));
        if (!p.Success || !q.Success || p.Groups[1].Value != q.Groups[1].Value) return false;
        double V(System.Text.RegularExpressions.Group g) => double.Parse(g.Value, CultureInfo.InvariantCulture);
        var (u, v) = (new Complex(V(p.Groups[2]), V(p.Groups[3])), new Complex(V(q.Groups[2]), V(q.Groups[3])));
        double r = ((v - u) / (v + Complex.Conjugate(u))).Magnitude;
        return (1 + r) / (1 - r) is > 0 and < 1.15;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^(.*)<([-\d.E+]+); ([-\d.E+]+)>$")]
    private static partial System.Text.RegularExpressions.Regex Load();

    [System.Text.RegularExpressions.GeneratedRegex(@"RinOhmMm = [^,}]+")]
    private static partial System.Text.RegularExpressions.Regex Rin();

    /// <summary>The product's paths kept in the state by Design input, when they are this design's.</summary>
    public static PackagedPaths? Paths(Inputs inp, Phase4 p4, JsonNode? state) =>
        inp.Package.Trim().Length > 0 && state?["p13pkg"] is JsonObject o && Near((string?)o["key"], PkgKey(inp, p4, state)) ? OnBoard(inp, p4, PackagedPaths.FromJson(o["paths"])) : null;

    private static PackagedPaths? OnBoard(Inputs inp, Phase4 p4, PackagedPaths? paths) =>
        paths is null || Laminate.Is(inp.Package) ? paths : paths with { OnProduct = [.. Networks.DrainLines(inp, p4.Design).Select(l => l.Degrees)] };

    public static Phase4In Compute(Inputs inp, Phase4 p4, JsonNode? state)
    {
        var d = p4.Design;
        double brk = inp.OnePath ? Drives[0] : d.PeakingDrive.TurnOn;
        var (how, at) = Match(inp, brk);
        var pkg = Paths(inp, p4, state);
        var matched = InputDesign.FromOutput(d, inp.PerMm, how, at, pkg);
        double[] fs = [p4.Spec.Low, p4.Spec.Centre, p4.Spec.High];
        var goal = Goal(inp);
        var asMatched = InputDesign.Judge(matched, new InputVars(), goal, fs, Drives);
        string key = Key(inp, d);
        var (designed, wanted, fit) = Kept(inp, p4, state?["p11"], key, matched, goal, fs);
        (PaProblem, InputResult?, SplitterFit?)? bareOf = null;
        if (inp.Package.Trim().Length > 0)
        {
            var bm = InputDesign.FromOutput(d, inp.PerMm, how, at);
            var b = Kept(inp, p4, state?["p11bare"], Key(inp, d, bare: true), bm, goal, fs);
            bareOf = (bm, b.Designed, b.Fit);
        }
        var now = designed ?? asMatched;
        if (inp.EtBias != 0) now = InputDesign.Judge(InputTheory.WithEnvelopeBias(now.Problem, inp.EtBias), new InputVars(), goal, fs, Drives) with { Vars = now.Vars };
        int fc = 1;
        var g = now.Grid;
        double on = inp.OnePath ? brk : Enumerable.Range(0, g.Nx).Select(xi => g.Drives[xi]).FirstOrDefault(x => g.Current[g.Index(fc, Array.IndexOf(g.Drives, x)) * 2 + 1].Magnitude
            > 0.02 * g.Current[g.Index(fc, g.Nx - 1) * 2 + 1].Magnitude, brk);
        var checks = InputChecks.At(g, fc, Math.Max(0.04, on - 0.04)).Concat(InputChecks.At(g, fc, 1)).ToList();
        var probe = inp.OnePath ? now.Problem : InputTheory.WithBias(now.Problem, 1, inp.BiasScale);
        var bias = inp.OnePath ? Biases(inp, d, how, at, pkg, now.Vars) : InputTheory.Bias(now.Problem, [0.7, 0.8, 0.9, 1.0, 1.1, 1.2, 1.3], inp.Distribution);
        var spread = (Avg(InputTheory.ThresholdShift(probe, inp.VtSigma), inp), Avg(InputTheory.ThresholdShift(probe, -inp.VtSigma), inp));
        string loading = "";
        if (fit is not null)
        {
            // at the band edge, where the splitter is furthest from ideal
            var (_, gm, _, _) = InputDesign.Trajectory(g, 0, 0, brk);
            var (_, gp, _, _) = InputDesign.Trajectory(g, 0, 1, brk);
            if (gm.Length > 0 && gp.Length > 0)
            {
                var (rat, lag, loop) = Splitter.Loaded(fit.Design, g.Frequencies[0], gm[^1], gp[^1]);
                loading = $"Gates load the splitter at {Designer.Fq(g.Frequencies[0])}, peak: ratio {F(rat, "+0.00;-0.00")} dB, lag {F(lag, "+0;-0")}°; loop {(loop < -80 ? "< −80" : F(loop, "0"))} dB";
            }
        }
        return new Phase4In(matched, asMatched, designed, at, brk, fs, fit, wanted, checks, inp.OnePath ? double.NaN : InputDesign.ThetaPm(g, fc, on), bias, spread, key, on, now, loading)
        {
            Tuned = TuneStep.Read(inp, p4, state), Bare = bareOf, Package = pkg, BareNetwork = pkg is null ? null : Level1.FromIdeal(d.Problem(), [.. d.Paths.Select(q => q.Mm)], inp.PerMm with { Cds = 0 }, absorbOutput: false).Network,
        };
    }

    /// <summary>One path at several quiescent currents, from class B up, with the input as it is: the scale of each row is its share of the most current.</summary>
    private static IReadOnlyList<BiasRow> Biases(Inputs inp, OutputDesign d, InputMatch how, double at, PackagedPaths? pkg, InputVars vars) =>
        [.. new[] { 0, 0.02, 0.05, 0.08, 0.12, 0.2 }.Append(inp.IdqOfMax).Distinct().Order().AsParallel().AsOrdered().Select(q =>
        {
            var law = d.Laws[0] with { Law = ConductionLaw.ClassC, TurnOn = -SinglePath.BiasFor(q) };
            var p = InputDesign.Apply(InputDesign.FromOutput(d with { Laws = [law] }, inp.PerMm, how, at, pkg), vars);
            return InputTheory.Bias(p, [1], inp.Distribution, 0)[0] with { Scale = q };
        })];

    /// <summary>The input kept in the state by Design input, when it is this design's, judged through its splitter.</summary>
    private static (InputResult? Designed, double[]? Wanted, SplitterFit? Fit) Kept(Inputs inp, Phase4 p4, JsonNode? kept, string key, PaProblem matched, InputGoal goal, double[] fs)
    {
        // another gate resistance, or a load the wires moved a little, keeps it: the splitter below is fitted again
        bool Mine(string? was) => was == key || was is not null && was.Split('|') is var a && key.Split('|') is var b && a.Length == b.Length && a.Zip(b).All(z => Rin().Replace(z.First, "") == Rin().Replace(z.Second, "") || LoadNear(z.First, z.Second));
        if (kept is not JsonObject o || !Mine((string?)o["key"]) || o["vars"] is not JsonArray va) return (null, null, null);
        var designed = InputDesign.Judge(matched, InputVars.From([.. va.Select(n => (double)n!)]), goal, fs, Drives);
        if (o["wanted"] is not JsonArray wa) return (designed, null, null);
        double[] wanted = [.. wa.Select(n => (double)n!)];
        var devs = designed.Problem.Devices.Cast<Level1Device>().ToArray();
        double ratio = devs[1].Input.AvailablePower / devs[0].Input.AvailablePower;
        var fw = Evaluator.Linspace(p4.Spec.Low, p4.Spec.High, wanted.Length);
        var fit = Splitter.Fit(inp.Splitter.StartsWith("coupler") ? SplitterKind.Coupler : inp.Splitter.StartsWith("lumped") ? SplitterKind.Lumped : SplitterKind.Wilkinson,
            p4.Design.Centre, ratio, fw, wanted, (Math.Max(devs[0].Input.SourceR, 1e-3), Math.Max(devs[1].Input.SourceR, 1e-3)));
        return (InputDesign.Judge(Splitter.Apply(designed.Problem, fit.Design), new InputVars(), goal, fs, Drives) with { Vars = designed.Vars }, wanted, fit);
    }

    /// <summary>What the designed input falls short of, or null: its peak more than 1 dB under the specified, with the
    /// package's part in it when the bare amplifier makes its power.</summary>
    public static string? Shortfall(Phase4In q)
    {
        if (q.Designed is not { } r || r.PeakW >= 0.79 * r.Problem.SpecifiedPeak) return null;
        string s = $"Peak {F(r.PeakW, "0")} W of {F(r.Problem.SpecifiedPeak, "0")} W";
        return q.Package is not null && q.Bare?.Designed is { } b && b.PeakW >= 0.79 * b.Problem.SpecifiedPeak
            ? $"{s} in the package ({F(b.PeakW, "0")} W without it): its wires do not make this network. Simulate wires in Output Assembly shows which." : s + ".";
    }

    /// <summary>The input designed when a single-input design has none yet: Place and Run never fall back to two drives in
    /// silence. Returns the design and what to keep in the state (null when it was ready, or two drives are the choice).</summary>
    public static (Phase4In Input, JsonObject? Kept) Ensure(Inputs inp, Heavy h, JsonNode? id, Phase4 p4, JsonNode? state, JsonArray messages)
    {
        var q = Compute(inp, p4, state);
        if (inp.TwoInputs || q.Ready) return (q, null);
        var kept = Act("designInput", inp, h, id, p4, state, messages)!;
        var merged = state is JsonObject old ? (JsonObject)old.DeepClone() : new JsonObject();
        foreach (var (k, v) in kept) merged[k] = v?.DeepClone();
        return (Compute(inp, p4, merged), kept);
    }

    private static double Avg(PaProblem p, Inputs inp)
    {
        var g = Evaluator.Solve(p, [p.Centre], Evaluator.Linspace(0.02, 1, 40));
        return g.AverageEfficiency(0, p.SpecifiedPeak / TwoWay.Lambda(inp.Distribution.PaprDb), inp.Distribution).Efficiency;
    }

    /// <summary>Design input: the search at the band's ends and centre, then the lag wanted at seven frequencies.</summary>
    public static JsonObject? Act(string action, Inputs inp, Heavy h, JsonNode? id, Phase4 p4, JsonNode? state, JsonArray messages)
    {
        if (action != "designInput") return null;
        var d = p4.Design;
        var (how, at) = Match(inp, inp.OnePath ? Drives[0] : d.PeakingDrive.TurnOn);
        // packaged: the product's gate and drain paths from circuitRF first, so the match is made through them
        var pkg = Paths(inp, p4, state);
        JsonObject? pkgState = null;
        if (pkg is null && inp.Package.Trim().Length > 0)
        {
            pkg = Extract(inp, h, id, p4, state, messages);
            if (pkg is not null) pkgState = new JsonObject { ["key"] = PkgKey(inp, p4, state), ["paths"] = pkg.ToJson() };
        }
        var matched = InputDesign.FromOutput(d, inp.PerMm, how, at, pkg);
        double[] fs = [p4.Spec.Low, p4.Spec.Centre, p4.Spec.High];
        Designer.Say(inp.OnePath ? "Designing the input match" : "Designing the input matches and the splitter");
        (InputResult R, double[] Wanted) Design(PaProblem m)
        {
            var best = InputDesign.Search(m, Goal(inp), fs, Drives);
            return (best, inp.OnePath ? [] : InputDesign.WantedLag(best.Problem, Evaluator.Linspace(p4.Spec.Low, p4.Spec.High, 7), Drives, Goal(inp)));
        }
        static JsonObject Keep(string key, (InputResult R, double[] Wanted) x) => new()
        {
            ["key"] = key, ["vars"] = new JsonArray([.. x.R.Vars.ToArray().Select(v => (JsonNode)JsonValue.Create(v))]),
            ["wanted"] = x.Wanted.Length == 0 ? null : new JsonArray([.. x.Wanted.Select(v => (JsonNode)JsonValue.Create(v))]),
        };
        // a packaged design's bare amplifier has an input of its own, searched beside it
        var bareTask = inp.Package.Trim().Length > 0 ? System.Threading.Tasks.Task.Run(() => Design(InputDesign.FromOutput(d, inp.PerMm, how, at))) : null;
        var main = Design(matched);
        var r = main.R;
        messages.Add(Designer.Msg("info", $"Input designed{(pkg is null ? "" : " to the packaged gate")}: worst η {F(100 * r.WorstEfficiency, "0")} %, peak {F(r.PeakW, "0")} W, AM-PM {F(r.AmPmDeg, "0")}°."));
        return new JsonObject
        {
            ["p13pkg"] = pkgState ?? state?["p13pkg"]?.DeepClone(),
            ["p11"] = Keep(Key(inp, d), main),
            ["p11bare"] = bareTask is null ? null : Keep(Key(inp, d, bare: true), bareTask.GetAwaiter().GetResult()),
        };
    }

    /// <summary>The product's S-parameters with its dies taken out (DOH-13), run by circuitRF through the simulate host
    /// call over the band ±10 %, reduced to each device's gate and drain path. Null, with a message, when it cannot run.</summary>
    private static PackagedPaths? Extract(Inputs inp, Heavy h, JsonNode? id, Phase4 p4, JsonNode? state, JsonArray messages)
    {
        if (Designer.Host is null || Designer.Staging is null) { messages.Add(Designer.Msg("warning", "Package paths need circuitRF: input designed to the bare gate.")); return null; }
        if (Networks.PackagedPlan(inp, h, id) is not { } plan) { messages.Add(Designer.Msg("warning", $"{inp.Package}: no inside to place in; input designed to the bare gate.")); return null; }
        var d = p4.Design;
        var spec = new PlaceSpec
        {
            Name = CircuitStep.Name(inp), Problem = InputDesign.FromOutput(d, inp.PerMm, InputMatch.CgsOnly, 1), Output = d,
            Dies = [.. inp.Paths.Select(q => q.Dies)], Frequencies = [d.Centre], Drives = [1],
        };
        var (cnl, ports) = PackagedPlacement.PathBench(Networks.Packaged(inp, p4, state, plan, spec), 0.9 * p4.Spec.Low, 1.1 * p4.Spec.High, PathPoints);
        string file = Path.Combine(Designer.Staging, spec.Name + "_pkg_paths.cnl");
        File.WriteAllText(file, cnl);
        Designer.Say("Simulating the package's gate and drain wires");
        var reply = Designer.Host(id, new JsonObject { ["call"] = "simulate", ["cnl"] = Path.GetFileName(file), ["analysis"] = "SP1", ["technology"] = Laminate.Is(inp.Package) ? Laminate.Ref(inp) : inp.PcbTech });
        if ((string?)reply["error"] is { } err) { messages.Add(Designer.Msg("error", $"Package paths: {err}")); return null; }
        string result = (string)reply["result"]!;
        var npy = new Npy(Path.IsPathRooted(result) ? result : Path.Combine(Designer.Staging, result));
        var (f, s) = npy.SMatrix("S", ports.Count);
        return OnBoard(inp, p4, PackagedPaths.FromS(f.Length == s.Count ? f : Evaluator.Linspace(0.9 * p4.Spec.Low, 1.1 * p4.Spec.High, s.Count), s, ports));
    }

    private const int PathPoints = 41;

    public static void Readouts(Inputs inp, Phase4 p4, Phase4In q, JsonObject r)
    {
        var d = p4.Design;
        var info = new List<string>();
        string at = inp.JMatch == "between" ? $"at drive {F(q.MatchDrive, "0.00")}" : inp.JMatch;
        info.Add($"Level 1 on the output network, matched {at}.");
        info.Add(q.Designed is null ? "Not designed yet." : q.Split is null ? "Designed." : $"Designed, through the {inp.Splitter}.");
        if (q.Split is { } sp)
            info.Add($"Line {F(Math.Abs(sp.Design.LineDeg) % 360, "0")}° in the {(sp.Design.LineDeg >= 0 ? "peaking" : "main")} input ({F(Math.Abs(sp.DelaySeconds) * 1e12, "0")} ps); worst error {F(sp.WorstErrorDeg, "0")}°");
        if (q.Loading.Length > 0) info.Add(q.Loading);
        if (inp.EtBias != 0) info.Add($"Envelope bias {F(inp.EtBias, "+0.0;-0.0")} V at peak: its bandwidth is the signal's ({inp.Signal}).");
        if (!inp.OnePath) info.Add($"θPM {F(q.ThetaPm, "0")}°: {(q.ThetaPm >= 0 ? "helps" : "hurts")} this branch.");
        if (q.Checks.FirstOrDefault(c => c.Device == "peaking" && c.Drive < 0.99) is { } pc)
            info.Add($"Peaking on at drive {F(q.TurnOnDrive, "0.00")} (break {F(q.BreakDrive, "0.00")}); drain to gate {F(pc.FeedthroughPct, "0.0")} %"
                     + (q.TurnOnDrive < q.BreakDrive - 0.05 ? " ✗ early" : " ✓"));
        info.Add("Cgd loop at peak: " + string.Join(", ", q.Checks.Where(c => c.Drive >= 0.99)
            .Select(c => $"{c.Device} {F(c.LoopGain, "0.00")}∠{F(c.LoopDeg, "0")}°{(c.LoopGain > 0.5 ? " ✗" : "")}")));
        info.Add($"Threshold ±{F(inp.VtSigma, "0.##")} V: avg η {F(100 * q.Spread.Low, "0.0")} / {F(100 * q.Spread.High, "0.0")} %");
        info.Add($"Assumed: +{F(inp.JMaxDrive, "0.#")} dB drive max; ideal 50 Ω {(inp.OnePath ? "source" : "splitter")}.");
        if (q.Tuned is { } td) r["tuneTable"] = td.Table.DeepClone();
        r["inInfo"] = string.Join("\n", info);

        string[] Row(string name, InputResult x) => inp.OnePath ?
            [name, F(x.PeakW, "0"), F(100 * PeakEfficiency(x), "0.0"), F(100 * Avg(x.Problem, inp), "0.0"), F(x.AmAmDb, "0.0"), F(x.AmPmDeg, "0"), F(x.GainDb, "0.0"), F(20 * Math.Log10(x.Vars.Drive), "0.0")] :
            [name, F(x.PeakW, "0"), F(100 * x.WorstEfficiency, "0.0"), F(x.AmAmDb, "0.0"), F(x.AmPmDeg, "0"), F(x.GainDb, "0.0"),
             F(20 * Math.Log10(x.Vars.Drive), "0.0"), F(20 * Math.Log10(x.Vars.Drive * x.Vars.Split), "0.0")];
        var rows = new List<string[]> { Row("as matched", q.AsMatched) };
        if (q.Designed is { } ds) rows.Add(Row(q.Split is null ? "designed" : "with splitter", ds));
        if (inp.EtBias != 0) rows.Add(Row("envelope bias", q.Now));
        r["inTable"] = inp.OnePath ? Designer.Table(["Input", "Peak W", "η at peak %", "Average η %", "AM-AM dB", "AM-PM °", "Gain dB", "Drive +dB"], ["", "", "", "", "", "", "", ""], [.. rows]) : Designer.Table(["Input", "Peak W", $"η@{F(inp.OboDb, "0.#")} dB %", "AM-AM dB", "AM-PM °", "Gain dB", "Main drive +dB", "Peaking +dB"],
            ["", "", "", "", "", "", "", ""], [.. rows]);

        if (q.Split is { } s)
        {
            double[]? two = inp.TwoDrives ? TwoDrives.AtBackoff(d.Problem(), s.Frequencies).LagDeg : null;
            r["splitTable"] = Designer.Table(two is null ? ["MHz", "Wanted °", "Splitter °", "Error °", "Ratio err dB", "Isolation dB"] : ["MHz", "Wanted °", "Splitter °", "Error °", "Ratio err dB", "Isolation dB", "Two drives °"],
                two is null ? ["", "", "", "", "", ""] : ["", "", "", "", "", "", ""],
                [.. s.Frequencies.Select((f, i) =>
                {
                    string[] row = [F(f / 1e6, "0"), F(Deg(s.WantedDeg[i]), "0"), F(Deg(s.GivenDeg[i]), "0"), F(s.ErrorDeg[i], "0"), F(s.RatioErrorDb[i], "0.00"), F(s.IsolationDb[i], "0")];
                    return two is null ? row : [.. row, F(two[i], "0")];
                })]);
        }
        else r["splitTable"] = Designer.Table(["MHz", "Wanted °", "Splitter °", "Error °", "Ratio err dB", "Isolation dB"], ["", "", "", "", "", ""], []);

        if (inp.OnePath)
        {
            var law = inp.Process;
            r["biasTable"] = Designer.Table(["IDQ % of Imax", "mA/mm", "Average η %", "AM-AM dB"], ["", "", "", ""],
                [.. q.Bias.Select(b => new[] { F(100 * b.Scale, "0.#") + (b.Scale == inp.IdqOfMax ? " ◂" : ""), F(1000 * SinglePath.Bias(SinglePath.BiasFor(b.Scale), law).PerMm, "0"), F(100 * b.AverageEfficiency, "0.0"), F(b.AmAmDb, "0.00") })]);
            return;
        }
        r["biasTable"] = Designer.Table(["Turn-on ×", $"η@{F(inp.OboDb, "0.#")} dB %", "Average η %", "AM-AM dB"], ["", "", "", ""],
            [.. q.Bias.Select(b => new[] { F(b.Scale, "0.0"), F(100 * b.BreakEfficiency, "0.0"), F(100 * b.AverageEfficiency, "0.0"), F(b.AmAmDb, "0.00") })]);

        double alpha = d.PeakingPeakCurrent / d.MainPeakCurrent, size = d.Peaking.Mm / d.Main.Mm;
        var th = new[] { InputTheory.Split(inp.OboDb, alpha, size, inp.SupplyRatio), InputTheory.Split(inp.OboDb, alpha, InputTheory.Split(inp.OboDb, alpha, 1, inp.SupplyRatio).CapabilityNeeded, inp.SupplyRatio) };
        r["theory"] = Designer.Table(["Peaking size ×", "βB", "Capability needed ×", "Used", "Input ratio dB", "Gain given up dB"], ["", "", "", "", "", ""],
            [.. th.Select(t => new[] { F(t.SizeRatio, "0.00"), F(t.TurnOn, "0.000"), F(t.CapabilityNeeded, "0.00"), F(t.Used, "0.00"), F(t.InputRatioDb, "0.0"), F(t.GainGivenUpDb, "0.0") })]);
    }

    /// <summary>The least efficiency over the band at the most power each frequency gives, up to the peak asked for.</summary>
    private static double PeakEfficiency(InputResult x) => Enumerable.Range(0, x.Grid.Nf).Min(fi => x.Grid.EfficiencyAtPower(fi, Math.Min(x.Problem.SpecifiedPeak, 0.999 * x.Grid.PeakPower(fi))).Efficiency);

    private static string? _ghKey;
    private static IReadOnlyList<(double Level, double PhaseDeg, double PeakDb, double Average)>? _gh;

    /// <summary>R-doh11-7: the gate's second harmonic (§8.4) — what 10 and 20 % would cost or give at their best and worst
    /// phase on the phase-4 design, and the impedance each intrinsic gate sees at 2f0 through its input as built.</summary>
    public static (JsonObject Table, string Gates) GateTable(Inputs inp, Phase4 p4, Phase4In q)
    {
        var d = p4.Design;
        string key = string.Join("|", F(d.Main.Mm, "R"), F(d.Paths[^1].Mm, "R"), F(d.Laws[^1].TurnOn, "R"), F(d.SpecifiedPeak, "R"), F(inp.Distribution.PaprDb, "R"));
        if (_ghKey != key || _gh is null) { _gh = GateHarmonics.Table(d.Problem(), [0.1, 0.2], inp.Distribution); _ghKey = key; }
        var rows = _gh.Select((r, i) => new[] { r.Level == 0 ? "none" : $"{F(100 * r.Level, "0")} %, {(i % 2 == 1 ? "best" : "worst")}",
            r.Level == 0 ? "—" : F(r.PhaseDeg, "0"), F(r.PeakDb, "+0.0;-0.0;0.0"), F(100 * r.Average, "0.0") }).ToList();
        var now = q.Designed ?? q.AsMatched;
        double f2 = 2 * d.Centre, w2 = 2 * Math.PI * f2;
        var zs = new List<string>();
        foreach (var dv in now.Problem.Devices.OfType<Level1Device>())
        {
            var c = Element.Chain(dv.Input.Elements, f2, d.Centre);
            double rs = dv.Input.SourceR;
            var z = 1 / (1 / ((c.B + rs * c.D) / (c.A + rs * c.C) + dv.Rin) + new Complex(0, w2 * (dv.Cgs + dv.Cgd)));
            zs.Add($"{dv.Name} {Designer.Z(z)} Ω");
        }
        return (Designer.Table(["2nd harmonic at gates", "Phase °", "Peak dB", "Average η %"], ["", "", "", ""], [.. rows]),
                $"Gate at 2f0: {string.Join(", ", zs)}");
    }

    public static void Views(Inputs inp, Phase4 p4, Phase4In q, JsonObject views, List<double> payload)
    {
        // the reflection each source sees from the break point to peak, at the centre; the drive it was matched at marked
        var now = q.Now;
        var data = new PlotData(payload);
        var traces = new JsonArray();
        var markers = new JsonArray();
        foreach (int k in inp.Paths.Select(q => q.Path.Index))
        {
            var (xs, gam, _, _) = InputDesign.Trajectory(now.Grid, 1, k, q.BreakDrive);
            if (xs.Length == 0) continue;
            string name = inp.Paths[k].Path.Label, ax = k == 0 ? "xm" : "xp";
            data.Axis(ax, "", xs).Cx(name, [ax], gam);
            traces.Add(new JsonObject { ["cube"] = name, ["label"] = inp.Paths[k].Path.Label });
            int j = Array.IndexOf(xs, xs.OrderBy(x => Math.Abs(x - q.MatchDrive)).First());
            markers.Add(new JsonObject { ["trace"] = name, ["x"] = xs[j] });
        }
        views["inSmith"] = data.View(new JsonObject
        {
            ["title"] = $"Input Γ, {(inp.OnePath ? "low drive" : "break point")} to peak; marked: drive {F(q.MatchDrive, "0.00")}", ["traces"] = traces, ["markers"] = markers,
        });

        var b = q.Bias;
        if (inp.OnePath)
        {
            views["inBias"] = new PlotData(payload).Axis("idq", "", [.. b.Select(r => 100 * r.Scale)]).Real("Avg", ["idq"], [.. b.Select(r => 100 * r.AverageEfficiency)]).Real("AmAm", ["idq"], [.. b.Select(r => r.AmAmDb)]).View(new JsonObject
            {
                ["title"] = "Quiescent current", ["x"] = new JsonObject { ["label"] = "IDQ (% of Imax)" }, ["y"] = new JsonObject { ["label"] = "η (%)" }, ["y2"] = new JsonObject { ["label"] = "AM-AM (dB)" },
                ["traces"] = new JsonArray(new JsonObject { ["cube"] = "Avg", ["label"] = "average η" }, new JsonObject { ["cube"] = "AmAm", ["label"] = "AM-AM", ["axis"] = "right" }),
            });
            return;
        }
        var bd = new PlotData(payload).Axis("s", "", [.. b.Select(r => r.Scale)])
            .Real("Break", ["s"], [.. b.Select(r => 100 * r.BreakEfficiency)]).Real("Avg", ["s"], [.. b.Select(r => 100 * r.AverageEfficiency)])
            .Real("AmAm", ["s"], [.. b.Select(r => r.AmAmDb)]);
        views["inBias"] = bd.View(new JsonObject
        {
            ["title"] = "Peaking turn-on × nominal", ["x"] = new JsonObject { ["label"] = "Turn-on ×" }, ["y"] = new JsonObject { ["label"] = "η (%)" },
            ["y2"] = new JsonObject { ["label"] = "AM-AM (dB)" },
            ["traces"] = new JsonArray(new JsonObject { ["cube"] = "Break", ["label"] = $"η@{F(inp.OboDb, "0.#")} dB" }, new JsonObject { ["cube"] = "Avg", ["label"] = "average η" },
                new JsonObject { ["cube"] = "AmAm", ["label"] = "AM-AM", ["axis"] = "right" }),
        });

        // R-doh11-4: two drives, a benchmark curve on η vs f, never on the scoreboard
        if (inp.TwoDrives && views["effF"] is JsonObject ef && ef["data"]?["cubes"] is JsonObject cubes && ef["plot"]?["traces"] is JsonArray tr
            && ef["data"]?["axes"]?["freq"] is JsonObject)
        {
            var axis = ef["data"]!["axes"]!["freq"]!["values"]!;
            int at = (int)axis["at"]!, count = (int)axis["count"]!;
            var freq = payload.Skip(at).Take(count).ToArray();
            var prob = p4.Design.Problem();
            var (e2, _) = TwoDrives.AtBackoff(prob, freq);
            var g1 = Evaluator.Solve(prob, freq, Evaluator.Linspace(0.02, 1, 50));
            double target = prob.SpecifiedPeak / TwoWay.Lambda(prob.OboDb);
            var extra = new PlotData(payload).Real("OneInput", ["freq"], [.. freq.Select((_, i) => 100 * g1.EfficiencyAtPower(i, target).Efficiency)])
                .Real("TwoDrives", ["freq"], [.. e2.Select(v => 100 * v)]).View(new JsonObject());
            foreach (var c in new[] { "OneInput", "TwoDrives" }) cubes[c] = extra["data"]!["cubes"]![c]!.DeepClone();
            tr.Add(new JsonObject { ["cube"] = "OneInput", ["label"] = $"one input, η@{F(prob.OboDb, "0.#")} dB" });
            tr.Add(new JsonObject { ["cube"] = "TwoDrives", ["label"] = "two drives (research)" });
        }
    }
}
