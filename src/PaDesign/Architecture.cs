using System.Numerics;

namespace CircuitRF.PaDesign;

/// <summary>The peaking device's path to the node (§6.4, §6.6).</summary>
public enum PeakingPath { Direct, HalfWave }

/// <summary>The architecture family (§6.5): the two-way, the three-way tapped line (DOH-14), or one device and its load.</summary>
public enum ArchitectureFamily { TwoWay, ThreeWayTapped, SinglePath }

/// <summary>Phase 2's controls for a two-way (§6.1 to §6.4, §6.6). Every value has the classic design's default.</summary>
public sealed record ArchitectureSpec
{
    public string Name { get; init; } = "";
    public ArchitectureFamily Family { get; init; }
    /// <summary>Three-way: the three devices' peak currents, relative; null the study's 21 + 39 + 54 (§6.5).</summary>
    public IReadOnlyList<double>? Currents { get; init; }
    /// <summary>Three-way: the first peaking device's turn-on drive; null where the main saturates.</summary>
    public double? FirstTurnOn { get; init; }
    /// <summary>Three-way: the second peaking device's turn-on drive; null halfway between the first's and 1.</summary>
    public double? SecondTurnOn { get; init; }
    public double OboDb { get; init; } = 8;
    /// <summary>Peaking peak current over the main's; null takes the classic value (√Λ − 1)/ν.</summary>
    public double? Alpha { get; init; }
    /// <summary>Peaking drain swing over the main's (§6.3); the process's rating is the peaking device's.</summary>
    public double SupplyRatio { get; init; } = 1;
    /// <summary>+1 the θ &lt; 90° branch, −1 the other (§6.2), 0 the one the phase distortion helps.</summary>
    public int Branch { get; init; }
    /// <summary>θPM (§6.2), degrees: the peaking lag at turn-on over its lag at peak.</summary>
    public double PhaseDistortionDeg { get; init; }
    public ConductionLaw PeakingLaw { get; init; } = ConductionLaw.ClassC;
    public PeakingPath Path { get; init; } = PeakingPath.Direct;
    /// <summary>Node swing over the peaking drain swing (§6.6): the node resistance is this squared times the direct one.</summary>
    public double NodeSwing { get; init; } = 1;
    /// <summary>Node reactance per unit of (f/f0 − 1), over the main's Ropt (§6.6). Positive rises with frequency.</summary>
    public double NodeSlope { get; init; }
    /// <summary>Quarter-wave sections from the node to 50 Ω; none puts the load at the node.</summary>
    public int MatchSections { get; init; } = 2;
    /// <summary>Null chooses the centre that gives the best worst-in-band efficiency.</summary>
    public double? Centre { get; init; }
    /// <summary>Apply the process's knee; off is the ideal architecture.</summary>
    public bool Knee { get; init; }
    /// <summary>One path: its bias above threshold over the rated gate swing (<see cref="DriverSpec.Quiescent"/>), and its load at the generator over Ropt.</summary>
    public double Quiescent { get; init; }
    public Complex Load { get; init; } = Complex.One;

    public int BranchUsed => Branch != 0 ? Branch : PhaseDistortionDeg >= 0 ? 1 : -1;
}

/// <summary>What every architecture is judged against: the target of phase 1.</summary>
public sealed record ArchitectureContext(double AveragePower, ProcessSpec Process, IReadOnlyList<(double Low, double High)> Bands,
    SignalDistribution Signal, BandwidthRule Rule)
{
    public double Low => Bands.Count == 0 ? 2e9 : Bands.Min(b => b.Low);
    public double High => Bands.Count == 0 ? 2e9 : Bands.Max(b => b.High);

    /// <summary>The display grid: <paramref name="count"/> points from the lowest band edge to the highest, with every
    /// band edge added.</summary>
    public double[] Frequencies(int count = 41)
    {
        double lo = Low, hi = High;
        if (hi <= lo) { lo *= 0.95; hi *= 1.05; }
        var f = Evaluator.Linspace(lo, hi, count).ToList();
        foreach (var b in Bands) { f.Add(b.Low); f.Add(b.High); }
        return Dedupe(f);
    }

    /// <summary>The frequencies the centre search judges by: each band's edges and three points inside.</summary>
    public double[] InBand()
    {
        var f = new List<double>();
        foreach (var b in Bands) f.AddRange(Evaluator.Linspace(b.Low, b.High, 5));
        if (f.Count == 0) f.Add(2e9);
        return Dedupe(f);
    }

    private static double[] Dedupe(List<double> f)
    {
        f.Sort();
        var o = new List<double>();
        foreach (double x in f) if (o.Count == 0 || x - o[^1] > 1e-6 * x) o.Add(x);
        return [.. o];
    }
}

/// <summary>One evaluated architecture: the closed forms, the grid over the band, both §9.2 views, D-5's results.</summary>
public sealed record ArchitectureResult(
    ArchitectureSpec Spec, PaProblem Problem, double Centre, TwoWayDesign? TwoWay, Grid Grid,
    ViewPoint[] AtOutputPower, ViewPoint[] AtActualPeak, BandsResult InBands, BandwidthResult Contiguous,
    double DipEfficiency, double WorstAverage, double WorstAverageAt, double MainRopt, Complex NodeTarget, Complex[] NodeLoad,
    double GainSpreadDb, double PeripheryFactor, string? Refusal)
{
    /// <summary>The closed forms of a Doherty; one path has none.</summary>
    public TwoWayDesign Design => TwoWay ?? throw new InvalidOperationException("A single path has no two-way design.");
    /// <summary>The drive an input is matched at when it is not matched at the peak: where the second device turns on, or the peak where there is none.</summary>
    public double MatchDrive => TwoWay?.BreakDrive ?? 1;
    /// <summary>The roll-off phase 2 gives the power ledger: how far the worst in-band peak falls below the specified one, dB.</summary>
    public double RollOffDb => Math.Max(0, -InBands.WorstPeakDb);
}

/// <summary>Phase 2: builds a two-way from its controls, evaluates it over the target's bands, and finds the best centre,
/// the best node and the advisor's cures.</summary>
public static class Architecture
{
    public static readonly double[] Drives = Evaluator.Linspace(0.02, 1, 50);

    public static double AlphaOf(ArchitectureSpec s) => s.Alpha ?? TwoWay.ClassicAlpha(s.OboDb, s.SupplyRatio);

    /// <summary>The back-off of the design's own efficiency peak (<see cref="TwoWay.DipDb"/>).</summary>
    public static double DipDb(ArchitectureSpec s) => s.Alpha is { } a ? TwoWay.DipDb(s.OboDb, a, s.SupplyRatio) : s.OboDb;

    /// <summary>True when the design is the classic limit (θ = 90°) with a real node, which the matched network builds: the classic ratio for
    /// the back-off, or a larger peaking device, classic for a deeper one.</summary>
    public static bool IsClassic(ArchitectureSpec s) => s.Alpha is not { } a || a > TwoWay.ClassicAlpha(s.OboDb, s.SupplyRatio) - 1e-6;

    /// <summary>The evaluator's description of the design. A classic design with no node slope is the quarter-wave
    /// inverter with its peaking path and the sections to 50 Ω; anything else is built from §6.6's exact node solution,
    /// with the ideal load at the node.</summary>
    public static (PaProblem? Problem, string? Refusal) Build(ArchitectureSpec s, ArchitectureContext ctx, double centre)
    {
        double peak = ctx.AveragePower * TwoWay.Lambda(s.OboDb);
        var p = ctx.Process;
        if (s.Family == ArchitectureFamily.SinglePath) return (SinglePath.Ideal(s, p, peak, centre), null);
        double knee = s.Knee ? p.Knee : 0;
        double vdd = s.SupplyRatio == 1 ? p.Swing + knee : p.Swing / s.SupplyRatio + knee, dip = DipDb(s);
        var ts = new TwoWaySpec
        {
            Centre = centre, PeakPower = peak, OboDb = dip, Vdd = vdd, Knee = knee, Alpha = s.Alpha, SupplyRatio = s.SupplyRatio,
            PeakingLaw = s.PeakingLaw, NodeSwing = s.NodeSwing, HalfWavePeakingPath = s.Path == PeakingPath.HalfWave,
            MatchSections = s.MatchSections, Termination = 50, PhaseModulationDeg = s.PhaseDistortionDeg,
        };
        if (s.Family == ArchitectureFamily.ThreeWayTapped)
        {
            try
            {
                return (ThreeWay.TappedLine(new ThreeWaySpec
                {
                    Centre = centre, PeakPower = peak, OboDb = s.OboDb, Vdd = p.Swing + knee, Knee = knee, Currents = s.Currents ?? [21, 39, 54],
                    FirstTurnOn = s.FirstTurnOn, SecondTurnOn = s.SecondTurnOn, PeakingLaw = s.PeakingLaw, MatchSections = s.MatchSections,
                }), null);
            }
            catch (ArgumentException e) { return (null, e.Message); }
        }
        var d = TwoWay.Design(dip, AlphaOf(s), s.SupplyRatio, s.BranchUsed);
        if (!d.Exists) return (null, $"No two-way gives {s.OboDb:0.#} dB back-off with a ratio of 1:{AlphaOf(s):0.##}.");
        if (IsClassic(s) && s.NodeSlope == 0) return (TwoWay.Classic(ts) with { OboDb = s.OboDb }, null);
        var sols = TwoWay.SolveNode(dip, AlphaOf(s) * s.SupplyRatio, s.BranchUsed, s.NodeSwing * s.SupplyRatio);
        if (sols.Count == 0) return (null, $"No node at {s.NodeSwing:0.##} times the drain swing realises this design.");
        var prob = TwoWay.FromNode(ts, sols[0], s.Path == PeakingPath.HalfWave, 0, s.NodeSlope);
        prob = prob with { OboDb = s.OboDb, Drives = [prob.Drives[0], prob.Drives[1] with { PhaseModulationDeg = s.PhaseDistortionDeg }] };
        return (prob, null);
    }

    /// <summary>A three-way's turn-ons where none is given (DOH-14): the pair with the best average efficiency for the
    /// signal at the centre with full peak power, scanned on a 0.025 grid. The gain spread is not held (§6.5's study held it
    /// to 3 dB through its network, which single conduction laws on quarter-wave lines cannot: no pair reaches it). On ideal quarter-wave lines the centre's
    /// answer does not depend on where the centre is, so it is found once.</summary>
    public static ArchitectureSpec WithTurnOns(ArchitectureSpec s, ArchitectureContext ctx)
    {
        if (s.Family != ArchitectureFamily.ThreeWayTapped || s.FirstTurnOn is not null && s.SecondTurnOn is not null) return s;
        double f0 = 2e9, best = -1, peak = ctx.AveragePower * TwoWay.Lambda(s.OboDb);
        var at = (B1: s.FirstTurnOn ?? 0, B2: s.SecondTurnOn ?? 0);
        var one = ctx with { Bands = [(f0, f0)] };
        for (double b1 = s.FirstTurnOn ?? 0.3; b1 <= (s.FirstTurnOn ?? 0.9) + 1e-9; b1 += 0.025)
            for (double b2 = s.SecondTurnOn ?? b1 + 0.025; b2 <= (s.SecondTurnOn ?? 0.975) + 1e-9; b2 += 0.025)
            {
                if (b2 <= b1) continue;
                var (prob, _) = Build(s with { FirstTurnOn = b1, SecondTurnOn = b2, MatchSections = 0 }, one, f0);
                if (prob is null) continue;
                var g = Evaluator.Solve(prob, [f0], Drives);
                if (g.Pout[^1] < peak * Math.Pow(10, -ctx.Rule.PeakToleranceDb / 10)) continue;
                double e = g.AverageEfficiency(0, ctx.AveragePower, ctx.Signal).Efficiency;
                if (e > best) { best = e; at = (b1, b2); }
            }
        return best < 0 ? s : s with { FirstTurnOn = Math.Round(at.B1, 3), SecondTurnOn = Math.Round(at.B2, 3) };
    }

    /// <summary>Worst back-off efficiency inside the bands at a centre: what the centre search maximises.</summary>
    public static double Score(ArchitectureSpec s, ArchitectureContext ctx, double centre)
    {
        var (prob, _) = Build(s, ctx, centre);
        if (prob is null) return 0;
        var g = Evaluator.Solve(prob, ctx.InBand(), Drives);
        return Bandwidth.WorstInBands(g, ctx.Bands, ctx.Rule).WorstEfficiency;
    }

    /// <summary>The centre with the best worst-in-band efficiency: a scan across the bands, then a golden-section refinement.</summary>
    public static double BestCentre(ArchitectureSpec s, ArchitectureContext ctx)
    {
        double lo = ctx.Low, hi = ctx.High;
        if (hi <= lo) return lo;
        int n = 13;
        double best = lo, bestScore = double.NegativeInfinity;
        double step = (hi - lo) / (n - 1);
        for (int i = 0; i < n; i++)
        {
            double c = lo + i * step, sc = Score(s, ctx, c);
            if (sc > bestScore) { bestScore = sc; best = c; }
        }
        double a = Math.Max(lo, best - step), b = Math.Min(hi, best + step), r = (Math.Sqrt(5) - 1) / 2;
        double x1 = b - r * (b - a), x2 = a + r * (b - a), f1 = Score(s, ctx, x1), f2 = Score(s, ctx, x2);
        for (int it = 0; it < 14; it++)
        {
            if (f1 >= f2) { b = x2; x2 = x1; f2 = f1; x1 = b - r * (b - a); f1 = Score(s, ctx, x1); }
            else { a = x1; x1 = x2; f1 = f2; x2 = a + r * (b - a); f2 = Score(s, ctx, x2); }
        }
        double cm = f1 >= f2 ? x1 : x2;
        return Math.Max(f1, f2) >= bestScore ? cm : best;
    }

    /// <summary>Evaluates a design over the target's display grid.</summary>
    public static ArchitectureResult Evaluate(ArchitectureSpec s, ArchitectureContext ctx, int count = 41)
    {
        s = WithTurnOns(s, ctx);
        double centre = s.Centre ?? BestCentre(s, ctx);
        var d = s.Family == ArchitectureFamily.SinglePath ? null : TwoWay.Design(DipDb(s), AlphaOf(s), s.SupplyRatio, s.BranchUsed);
        var (prob, refusal) = Build(s, ctx, centre);
        prob ??= TwoWay.Classic(new TwoWaySpec { Centre = centre, PeakPower = ctx.AveragePower * TwoWay.Lambda(s.OboDb), OboDb = s.OboDb, Vdd = ctx.Process.Swing });
        var fs = ctx.Frequencies(count);
        var g = Evaluator.Solve(prob, fs, Drives);
        var a = EfficiencyViews.AtOutputPower(g, ctx.Signal, ctx.Rule.PeakToleranceDb);
        var b = EfficiencyViews.AtBackoffFromActualPeak(g, ctx.Signal);
        var inBands = ctx.Bands.Count > 0 ? Bandwidth.WorstInBands(g, ctx.Bands, ctx.Rule) : Bandwidth.WorstInBands(g, [(centre, centre)], ctx.Rule);

        var wide = Evaluator.Solve(prob, Evaluator.Linspace(centre * 0.6, centre * 1.4, 81), Drives);
        var contiguous = Bandwidth.Contiguous(wide, centre, ctx.Rule);
        var atCentre = Evaluator.Solve(prob, [centre], Drives);
        double dip = atCentre.EfficiencyAtPower(0, prob.SpecifiedPeak / TwoWay.Lambda(s.OboDb)).Efficiency;

        double worstAvg = double.PositiveInfinity, worstAvgAt = centre;
        for (int fi = 0; fi < g.Nf; fi++)
        {
            double f = g.Frequencies[fi];
            if (ctx.Bands.Count > 0 && !ctx.Bands.Any(x => f >= x.Low * (1 - 1e-12) && f <= x.High * (1 + 1e-12))) continue;
            if (a[fi].AverageEfficiency < worstAvg) { worstAvg = a[fi].AverageEfficiency; worstAvgAt = f; }
        }
        if (double.IsPositiveInfinity(worstAvg)) worstAvg = 0;

        var main = (IdealDevice)prob.Devices[0];
        double ropt = main.SwingLimit / main.PeakCurrent;
        var (target, node) = NodeLoads(prob, fs);

        double spread = 0;
        for (int fi = 0; fi < atCentre.Nf; fi++)
        {
            double mx = double.NegativeInfinity, mn = double.PositiveInfinity;
            for (int xi = 0; xi < atCentre.Nx; xi++)
            {
                double gd = atCentre.GainDb(fi, xi);
                if (!double.IsFinite(gd)) continue;
                mx = Math.Max(mx, gd); mn = Math.Min(mn, gd);
            }
            spread = Math.Max(spread, mx - mn);
        }
        double al = AlphaOf(s), nu = s.SupplyRatio;
        // every device of the ideal three-way reaches its full swing at peak, so its periphery is the classic two-way's
        double periphery = s.Family != ArchitectureFamily.TwoWay ? 1 : nu * (1 + al) / (1 + al * nu);
        return new ArchitectureResult(s, prob, centre, d, g, a, b, inBands, contiguous, dip, worstAvg, worstAvgAt, ropt, target, node,
            spread, periphery, refusal);
    }

    /// <summary>The load at the combining node over the grid (looking from the node into the load chain), and the load the
    /// design asks for there at the centre.</summary>
    public static (Complex Target, Complex[] Loads) NodeLoads(PaProblem prob, double[] fs)
    {
        if (prob.Network is not StarNetwork net) return (Complex.Zero, new Complex[fs.Length]);
        var loads = fs.Select(f => NodeLoad(net, f)).ToArray();
        var t = net.Termination;
        Complex target = net.LoadChain.Count == 0 ? new Complex(t.R, t.X) : NodeLoad(net, prob.Centre);
        return (target, loads);
    }

    /// <summary>The impedance from the node into the load chain and its termination at f.</summary>
    public static Complex NodeLoad(StarNetwork net, double f)
    {
        var l = Element.Chain(net.LoadChain, f, net.Centre);
        var zt = net.Termination.At(f, net.Centre);
        return (l.A * zt + l.B) / (l.C * zt + l.D);
    }

    /// <summary>One choice of node level (§6.6) and what it needs.</summary>
    /// <param name="Buildable">False when a line it needs is below 2 Ω or above 120 Ω (assumed limits).</param>
    public sealed record NodeOption(double NodeSwing, PeakingPath Path, double NodeOhms, double WorstEfficiency, double Centre,
        double MainLineOhms, double PeakingLine1Ohms, double PeakingLine2Ohms, bool Buildable);

    /// <summary>"Best for this band": the node levels of §6.6 with a 180° peaking path, and the direct node, each at its
    /// best centre, best first.</summary>
    public static IReadOnlyList<NodeOption> NodeOptions(ArchitectureSpec s, ArchitectureContext ctx)
    {
        var list = new List<NodeOption>();
        var tries = new List<(double, PeakingPath)> { (1, PeakingPath.Direct) };
        foreach (double n in new[] { 1.0, 1.25, 1.5, 1.75, 2.0, 2.25, 2.5, 3.0, 3.5 }) tries.Add((n, PeakingPath.HalfWave));
        // Each level is independent of the others: evaluated side by side.
        var found = new NodeOption?[tries.Count];
        Parallel.For(0, tries.Count, i =>
        {
            var (n, path) = tries[i];
            var t = s with { NodeSwing = n, Path = path, Centre = null };
            double c = BestCentre(t, ctx);
            double score = Score(t, ctx, c);
            var (prob, _) = Build(t, ctx, c);
            if (prob?.Network is not StarNetwork net) return;
            double zm = PathOhms(net, 0, 0), z1 = PathOhms(net, 1, 0), z2 = PathOhms(net, 1, 1);
            double rl = (prob.Devices[1].SwingLimit * n) * (prob.Devices[1].SwingLimit * n) / (2 * prob.SpecifiedPeak);
            bool ok = new[] { zm, z1, z2 }.Where(z => z > 0).All(z => z >= 2 && z <= 120);
            found[i] = new NodeOption(n, path, rl, score, c, zm, z1, z2, ok);
        });
        list.AddRange(found.OfType<NodeOption>());
        list.Sort((a, b) => b.WorstEfficiency.CompareTo(a.WorstEfficiency));
        return list;
    }

    private static double PathOhms(StarNetwork net, int path, int element)
        => net.Paths[path].Count > element && net.Paths[path][element].Kind == ElementKind.Line ? net.Paths[path][element].Z0 : 0;

    /// <summary>One computed change of the advisor (§6.4) and what it costs.</summary>
    /// <param name="Gain">Worst in-band efficiency at the back-off, change in points (fraction).</param>
    /// <param name="BandwidthGain">Contiguous bandwidth change, fraction of the centre.</param>
    /// <param name="NeedsSecondSupply">Listed apart while the design has one supply (§6.3).</param>
    public sealed record Advice(string Change, string Cause, ArchitectureSpec Spec, double Gain, double BandwidthGain, double CentreChange,
        double GainStepDb, double PeripheryFactor, bool NeedsSecondSupply, string Cost);

    /// <summary>§6.4's advisor: the present design against each cure, one at a time, ranked by what it gains in the bands.</summary>
    public static IReadOnlyList<Advice> Advise(ArchitectureSpec s, ArchitectureContext ctx, ArchitectureResult present)
    {
        var tries = new List<(string Change, string Cause, ArchitectureSpec Spec, string Cost)>();
        if (s.Path == PeakingPath.Direct)
            tries.Add(("Peaking path 180°", "peaking off-state reactance", s with { Path = PeakingPath.HalfWave, Centre = null }, "180° more line in the peaking path"));
        foreach (double n in new[] { 1.5, 2.0, 2.5 })
            if (Math.Abs(s.NodeSwing - n) > 1e-6)
                tries.Add(($"Node ×{n * n:0.##} ({n:0.#}× swing), 180° path", "load transformation", s with { NodeSwing = n, Path = PeakingPath.HalfWave, Centre = null }, "two quarter-wave lines in the peaking path"));
        if (IsClassic(s) && s.MatchSections < 3 && s.NodeSlope == 0)
            tries.Add(($"{s.MatchSections + 1} match sections", "load transformation", s with { MatchSections = s.MatchSections + 1, Centre = null }, "one more quarter-wave section"));
        if (Math.Abs(s.SupplyRatio - 1.5) > 1e-6 && IsClassic(s) && s.NodeSlope == 0)
            tries.Add(("Supplies 1.5 : 1", "inverter dispersion", s with { SupplyRatio = 1.5, Alpha = null, Centre = null }, "a second supply"));
        if (s.MatchSections == 0)
            foreach (double k in new[] { 1.0, -1.0 })
                tries.Add(($"Node reactance {(k > 0 ? "rising" : "falling")}", "inverter dispersion", s with { NodeSlope = k * Math.Max(0.5, s.NodeSwing * s.NodeSwing), Centre = null }, "a resonance at the node"));

        var found = new Advice?[tries.Count];
        Parallel.For(0, tries.Count, i =>
        {
            var (change, cause, spec, cost) = tries[i];
            var r = Evaluate(spec, ctx, 21);
            if (r.Refusal is not null) return;
            bool second = Math.Abs(spec.SupplyRatio - 1) > 1e-9 && Math.Abs(s.SupplyRatio - 1) < 1e-9;
            found[i] = new Advice(change, cause, spec, r.InBands.WorstEfficiency - present.InBands.WorstEfficiency,
                r.Contiguous.Fraction - present.Contiguous.Fraction, r.DipEfficiency - present.DipEfficiency, r.Design.GainStepDb,
                r.PeripheryFactor / Math.Max(present.PeripheryFactor, 1e-9), second, cost);
        });
        var o = found.OfType<Advice>().ToList();
        return [.. o.OrderBy(a => a.NeedsSecondSupply).ThenByDescending(a => a.Gain)];
    }

    /// <summary>Which candidates are on the Pareto front of bandwidth against back-off efficiency (both larger is better).</summary>
    public static bool[] Pareto(IReadOnlyList<(double Bandwidth, double Efficiency)> points)
    {
        var o = new bool[points.Count];
        for (int i = 0; i < points.Count; i++)
        {
            o[i] = true;
            for (int j = 0; j < points.Count && o[i]; j++)
                if (j != i && points[j].Bandwidth >= points[i].Bandwidth && points[j].Efficiency >= points[i].Efficiency
                    && (points[j].Bandwidth > points[i].Bandwidth || points[j].Efficiency > points[i].Efficiency))
                    o[i] = false;
        }
        return o;
    }
}
