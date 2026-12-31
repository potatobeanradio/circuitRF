using System.Numerics;

namespace CircuitRF.PaDesign;

/// <summary>A device path's setting in a phase-4 template: what is locked, what is free, and the ranges.</summary>
public sealed record PathTemplate
{
    public Arrangement Arrangement { get; init; } = Arrangement.SeriesWires;
    /// <summary>Series wires, H·mm (divided by the path's periphery). 3 nH·mm: 0.12 nH on 25 mm.</summary>
    public double SeriesLmm { get; init; } = 3e-9;
    /// <summary>The series and shunt wires at a known inductance, H (bond wires already drawn); NaN leaves them to the rule and the search.</summary>
    public double SeriesHeld { get; init; } = double.NaN;
    public double ShuntHeld { get; init; } = double.NaN;
    /// <summary>The mutual inductance of those wires, H.</summary>
    public double MutualHeld { get; init; }
    /// <summary>Where Cds may resonate with the shunt wires, Hz: the search keeps them between the two. NaN uses <see cref="ShuntRatio"/>.</summary>
    public (double Low, double High) Resonance { get; init; } = (double.NaN, double.NaN);
    public double LeadL { get; init; } = 0.05e-9;
    public double LeadC { get; init; }
    public double Cshunt { get; init; } = 100e-12;
    /// <summary>Cshunt free between 50 and 200 pF (the slider's range) rather than locked.</summary>
    public bool CshuntFree { get; init; }
    public Decoupling Decoupling { get; init; } = new() { On = false };
    /// <summary>Shunt wires as a multiple of <see cref="ShuntReference"/>; NaN leaves them free from 0.7 to 14 times.</summary>
    public double ShuntRatio { get; init; } = double.NaN;
    /// <summary>What the shunt ratio multiplies: Cds alone resonated at the centre (false), or Cds with Cshunt and the
    /// baseband network in series (true, the value shown on screen).</summary>
    public bool ShuntReferenceWithBlock { get; init; } = true;
    /// <summary>A free shunt capacitance at the lead, up to this many times Cds; 0 for none.</summary>
    public double LeadShuntCMaxOfCds { get; init; }
    public BiasFeed Bias { get; init; } = new() { On = false };
    /// <summary>The bias line's length is a free variable of the optimizer, from 15° to 90°.</summary>
    public bool BiasFree { get; init; }
    /// <summary>Lines from the lead to the combining node.</summary>
    public int Lines { get; init; } = 1;
}

/// <summary>What the one path of an amplifier has to see at its generator: at the fundamental, Ω, and at the second harmonic as the phase of its reflection
/// (<see cref="SinglePath.SecondHarmonic"/>); its bias (<see cref="DriverSpec.Quiescent"/>) and the signal its efficiency is averaged over.</summary>
public sealed record LoadTarget(Complex Load, double Ropt, double SecondDeg, double Quiescent, double PeakCurrent, double SpecifiedPeak, SignalDistribution Signal);

/// <summary>How a network's load compares with its target at one frequency: as the VSWR between the two, and what the second harmonic's termination costs in points.</summary>
public readonly record struct LoadMiss(double Frequency, Complex Load, double Vswr, Complex Second, double SecondVswr, double SecondCost);

/// <summary>Phase 4's output problem (§8.2 steps 2 to 5, §8.7): the target, both paths' templates and the common network,
/// and the score's limits.</summary>
public sealed record OutputSpec
{
    /// <summary>The paths join inside the package (<see cref="PackageCombiner"/>).</summary>
    public bool Joined { get; init; }
    public required double Low { get; init; }
    public required double High { get; init; }
    /// <summary>Frequencies the score is taken at; empty spreads <see cref="ScorePoints"/> from low to high.</summary>
    public IReadOnlyList<double> Frequencies { get; init; } = [];
    public int ScorePoints { get; init; } = 7;
    public int FinalPoints { get; init; } = 13;
    public double OboDb { get; init; } = 8;
    public double Vdd { get; init; } = 40;
    public double Knee { get; init; }
    /// <summary>The peaking device's supply; null for the main's.</summary>
    public double? PeakingVdd { get; init; }
    /// <summary>Peaking swing over the main's.</summary>
    public double SupplyRatio => PeakingVdd is { } v ? (v - Knee) / (Vdd - Knee) : 1;
    /// <summary>Main periphery, mm. The peaking device is α times it.</summary>
    public required double MainMm { get; init; }
    public double AmpsPerMm { get; init; } = 0.5;
    public double CdsPerMm { get; init; } = 0.35e-12;
    public double Alpha { get; init; } = double.NaN;
    public PathTemplate Main { get; init; } = new();
    public PathTemplate Peaking { get; init; } = new();
    /// <summary>An amplifier with one path, whose template is <see cref="Main"/>: what it has to be loaded with. Null for a Doherty.</summary>
    public LoadTarget? One { get; init; }
    public IReadOnlyList<(string Name, PathTemplate Template)> Paths => One is null ? [(PaPath.DohertyPaths[0].Id, Main), (PaPath.DohertyPaths[1].Id, Peaking)] : [(PaPath.SinglePath[0].Id, Main)];
    /// <summary>The common network from the node: 'L' a line, 'C' a shunt capacitor up to <see cref="CommonCMax"/>.</summary>
    public string Common { get; init; } = "LL";
    public double CommonCMax { get; init; } = 8e-12;
    public double Zmin { get; init; } = 5;
    public double Zmax { get; init; } = 90;
    /// <summary>The lowest line impedance beside the leads: two devices' lines stand side by side there. NaN for <see cref="Zmin"/>.</summary>
    public double ZminAtLead { get; init; } = double.NaN;
    /// <summary>The lowest impedance of the line that comes across to the node, clear of the leads. NaN for <see cref="ZminAtLead"/>.</summary>
    public double ZminAcross { get; init; } = double.NaN;
    /// <summary>The highest line impedance from a lead to the node, which carry a device's whole power. NaN for <see cref="Zmax"/>.</summary>
    public double ZmaxAtLead { get; init; } = double.NaN;
    /// <summary>With the drain leads this far apart on a board, m, the peaking device's second line is as long as its way to the node: across to the
    /// main device's axis, and up or down to where the main's line ends. 0 leaves its length free.</summary>
    public double LeadPitch { get; init; }
    /// <summary>On a routed board, the least length of each device's first line, m (the lead is soldered on it and the bias lines leave from it), and its
    /// highest impedance, Ω: it is at least as wide as the lead.</summary>
    public double LandLength { get; init; }
    public double LandZmax { get; init; } = 45;
    /// <summary>A board line's electrical length, degrees at the centre per metre, by its impedance.</summary>
    public Func<double, double>? DegreesPerMetre { get; init; }
    /// <summary>The lines meet on the peaking device's axis and the main's come across to it, instead of the other way round: the peaking path can then be
    /// short, which its switched-off device loads the main least through.</summary>
    public bool NodeAtPeaking { get; init; }
    internal bool Routed => LeadPitch > 0 && DegreesPerMetre is not null && (NodeAtPeaking ? Peaking : Main).Lines == 1 && (NodeAtPeaking ? Main : Peaking).Lines == 2;
    internal string Across => NodeAtPeaking ? "main" : "peaking";
    public double LineQ { get; init; } = 150;
    public double InductorQ { get; init; } = 100;
    /// <summary>Peak power more than this far below the target is penalised, dB.</summary>
    public double PeakToleranceDb { get; init; } = 0.7;
    /// <summary>AM-AM: the largest gain spread over drive allowed at any frequency, dB; 0 for no limit.</summary>
    public double GainSpreadDb { get; init; }
    /// <summary>AM-PM: the largest phase spread over drive allowed, degrees; 0 for no limit.</summary>
    public double AmPmDeg { get; init; }
    /// <summary>Production spread: each start is also scored at Cds ×(1 ± this), and the worst of the three counts.</summary>
    public double CdsSpread { get; init; }
    /// <summary>The baseband impedance must stay below 1 Ω up to this frequency at each generator, Hz; 0 for no bound.</summary>
    public double MinBasebandHz { get; init; }
    /// <summary>The designer's limit on the RF current in the decoupling branch, as a share of the shunt-wire current.</summary>
    public double MaxRfShare { get; init; }

    public double AlphaValue => double.IsNaN(Alpha) ? TwoWay.ClassicAlpha(OboDb, SupplyRatio) : Alpha;
    public double Centre => Math.Sqrt(Low * High);
    public double MainPeakCurrent => MainMm * AmpsPerMm;
    public double SpecifiedPeak => One is { } one ? one.SpecifiedPeak : 0.5 * (Vdd - Knee) * MainPeakCurrent * (1 + AlphaValue * SupplyRatio);
}

/// <summary>One start of the search, and what it reached on the final grid.</summary>
public sealed record OutputStart(int Seed, double[] X, double Merit, double WorstEfficiency, double WorstPeakDb, double AverageEfficiency)
{
    /// <summary>How the starts are ranked: efficiency, less 20 points per dB that peak falls beyond 0.8 dB short.</summary>
    public double Rank => 100 * WorstEfficiency + 20 * Math.Min(0, 0.8 + WorstPeakDb);
}

/// <summary>A search of several starts: the best, and the spread.</summary>
public sealed record OutputSearch(OutputSpec Spec, IReadOnlyList<OutputStart> Starts)
{
    public OutputStart Best => Starts.OrderByDescending(s => s.Rank).First();
    /// <summary>Starts within one point of the best: how often the search succeeded.</summary>
    public int Succeeded => Starts.Count(s => s.WorstEfficiency >= Best.WorstEfficiency - 0.01);
    public string Spread => string.Join(", ", Starts.OrderByDescending(s => s.Rank).Select(s => $"{100 * s.WorstEfficiency:0}"));
    public OutputDesign Design => OutputOptimizer.Build(Spec, Best.X);
}

/// <summary>The phase-4 output search (§8.2 step 4): the free segments of both paths and the common network together, over
/// the band and over drive, on the instant evaluator. The score is efficiency at the back-off and peak power, not
/// impedance match; several starts show how much the answers differ.</summary>
public static class OutputOptimizer
{
    private static readonly double[] SearchDrives = Evaluator.Linspace(0.02, 1, 26);
    private static readonly double[] FinalDrives = Evaluator.Linspace(0.02, 1, 80);
    private static readonly SolveOptions SearchSolve = new() { MaxIterations = 16, Tolerance = 1e-9 };
    private static readonly SolveOptions FinalSolve = new() { MaxIterations = 40, Tolerance = 1e-12 };

    /// <summary>The number of free variables the spec has.</summary>
    public static int Count(OutputSpec s) => Layout(s).Count;

    /// <summary>The names of the free variables, in order.</summary>
    public static IReadOnlyList<string> Names(OutputSpec s) => Layout(s);

    private static List<string> Layout(OutputSpec s)
    {
        var v = new List<string>();
        foreach (var (name, t) in s.NodeAtPeaking ? s.Paths.Reverse() : s.Paths)
        {
            if (t.Arrangement != Arrangement.SeriesWires && double.IsNaN(t.ShuntRatio) && double.IsNaN(t.ShuntHeld)) v.Add($"{name} shunt wires");
            if (t.Arrangement != Arrangement.SeriesWires && t.CshuntFree) v.Add($"{name} Cshunt");
            if (t.LeadShuntCMaxOfCds > 0) v.Add($"{name} C at lead");
            if (t.Arrangement == Arrangement.ShuntWiresAndCmatch) { v.Add($"{name} Cmatch wires"); v.Add($"{name} Cmatch"); }
            if (t.Bias.On && t.BiasFree) v.Add($"{name} bias line");
            for (int i = 0; i < t.Lines; i++) { v.Add($"{name} line {i + 1} Z"); if (!(s.Routed && name == s.Across && i == 1)) v.Add($"{name} line {i + 1} length"); }
        }
        int line = 0;
        foreach (char c in s.Common)
            if (c == 'C') v.Add("node C"); else { line++; v.Add($"common line {line} Z"); v.Add($"common line {line} length"); }
        if (s.One is null) { v.Add("peaking phase"); v.Add("phase slope"); v.Add("turn-on"); }
        return v;
    }

    /// <summary>The design a point of the search space stands for. Every coordinate runs 0 to 1.</summary>
    public static OutputDesign Build(OutputSpec s, double[] x, double cdsScale = 1)
    {
        int i = 0;
        double Next() => x[i++];
        double fc = s.Centre, wc = 2 * Math.PI * fc;
        double atLead = double.IsNaN(s.ZminAtLead) ? s.Zmin : s.ZminAtLead;
        double topAtLead = double.IsNaN(s.ZmaxAtLead) ? s.Zmax : s.ZmaxAtLead;
        Element Ln(double low, double top) { double z = low * Math.Pow(top / low, Next()); return Element.Line(z, 108 * Next() + 2, fc, s.LineQ); }

        var reach = new Dictionary<string, double>();   // how far up the board each device's first line goes, m
        OutputPath PathOf(string name, PathTemplate t, double mm)
        {
            var p = new OutputPath
            {
                Name = name, Mm = mm, CdsPerMm = s.CdsPerMm * cdsScale, Arrangement = t.Arrangement, SeriesL = double.IsNaN(t.SeriesHeld) ? t.SeriesLmm / mm : t.SeriesHeld, WireM = t.MutualHeld,
                LeadL = t.LeadL, LeadC = t.LeadC, Cshunt = t.Cshunt, Decoupling = t.Decoupling, Bias = t.Bias, QL = s.InductorQ,
            };
            if (t.Arrangement != Arrangement.SeriesWires)
            {
                double at = double.IsNaN(t.ShuntRatio) && double.IsNaN(t.ShuntHeld) ? Next() : double.NaN;
                if (t.CshuntFree) p = p with { Cshunt = 50e-12 + 150e-12 * Next() };
                var nominal = p with { CdsPerMm = s.CdsPerMm };
                double reference = t.ShuntReferenceWithBlock ? nominal.ResonantShuntL(fc) : 1 / (wc * wc * nominal.Cds);
                double ratio = double.IsNaN(at) ? t.ShuntRatio : Math.Pow(10, at * 1.3 - 0.15);
                p = p with
                {
                    ShuntL = !double.IsNaN(t.ShuntHeld) ? t.ShuntHeld
                        : !double.IsNaN(at) && !double.IsNaN(t.Resonance.Low) ? Math.Max(1e-12, nominal.ResonantShuntL(t.Resonance.Low + at * (t.Resonance.High - t.Resonance.Low)))
                        : ratio * reference,
                };
            }
            if (t.LeadShuntCMaxOfCds > 0) p = p with { LeadShuntC = Next() * t.LeadShuntCMaxOfCds * s.CdsPerMm * mm };
            if (t.Arrangement == Arrangement.ShuntWiresAndCmatch) p = p with { CmatchL = (1e-9 + 5e-9 * Next()) / mm, Cmatch = 5e-12 * Next() };
            if (t.Bias.On && t.BiasFree) p = p with { Bias = t.Bias with { Degrees = 15 + 75 * Next() } };
            var lines = new List<Element>();
            for (int k = 0; k < t.Lines; k++)
            {
                if (s.Routed && name == s.Across && k == 1)
                {
                    double low = double.IsNaN(s.ZminAcross) ? atLead : s.ZminAcross, z = low * Math.Pow(topAtLead / low, Next());
                    double up = Math.Abs(reach["main"] - reach["peaking"]);
                    lines.Add(Element.Line(z, (s.LeadPitch + up) * s.DegreesPerMetre!(z), fc, s.LineQ));
                }
                else if (s.One is not null && k > 0) lines.Add(Ln(s.Zmin, s.Zmax));       // past the line the lead is soldered to
                else
                {
                    bool land = s.Routed || s.One is not null && s.DegreesPerMetre is not null;
                    var line = Ln(atLead, land ? s.LandZmax : topAtLead);
                    if (land && s.LandLength * s.DegreesPerMetre!(line.Z0) is var least) line = line with { Degrees = least + (line.Degrees - 2) / 108 * (110 - least) };
                    lines.Add(line);
                    if (land) reach[name] = line.Degrees / s.DegreesPerMetre!(line.Z0);
                }
            }
            return p with { Lines = lines };
        }
        List<Element> Shared()
        {
            var common = new List<Element>();
            foreach (char c in s.Common)
                common.Add(c == 'C' ? Element.ShuntBranch(c: Math.Max(Next() * s.CommonCMax, 1e-18)) : Ln(s.Zmin, s.Zmax));
            return common;
        }

        if (s.One is { } one)
        {
            var path = PathOf(s.Paths[0].Name, s.Main, s.MainMm);
            return new OutputDesign
            {
                Centre = fc, Paths = [path], Common = Shared(), Vdd = s.Vdd, Knee = s.Knee, PeakCurrents = [one.PeakCurrent],
                Laws = [new DriveLaw { Law = ConductionLaw.ClassC, TurnOn = -one.Quiescent }], SpecifiedPeak = one.SpecifiedPeak, OboDb = s.OboDb,
            };
        }
        double alpha = s.AlphaValue;
        // the path that comes across is as long as the other one leaves it to be, so it is made second
        OutputPath main, peak;
        if (s.NodeAtPeaking) { peak = PathOf("peaking", s.Peaking, alpha * s.MainMm); main = PathOf("main", s.Main, s.MainMm); }
        else { main = PathOf("main", s.Main, s.MainMm); peak = PathOf("peaking", s.Peaking, alpha * s.MainMm); }
        var common = Shared();
        double phase = 360 * Next(), slope = (Next() - 0.5) * 720, brk = 1 / (1 + alpha * s.SupplyRatio);
        // the break is inside the range for any ratio from 1:1 to 1:2; the range follows it beyond those
        double lo = Math.Min(0.30, 0.9 * brk), turnOn = lo + (Math.Max(0.50, 1.1 * brk) - lo) * Next();
        return new OutputDesign
        {
            Centre = fc, Main = main, Peaking = peak, Common = common, Vdd = s.Vdd, PeakingVdd = s.PeakingVdd, Knee = s.Knee,
            MainPeakCurrent = s.MainPeakCurrent, PeakingPeakCurrent = alpha * s.MainPeakCurrent,
            PeakingDrive = new DriveLaw { Law = ConductionLaw.Linear, TurnOn = turnOn, PhaseDeg = phase, PhaseScales = false, PhaseSlopeDeg = slope },
            SpecifiedPeak = s.SpecifiedPeak, OboDb = s.OboDb,
        };
    }

    /// <summary>One path's loads over a band against what it was to see.</summary>
    public static LoadMiss[] Loads(OutputDesign d, LoadTarget t, IEnumerable<double> fs)
    {
        var net = d.Network();
        return [.. fs.Select(f =>
        {
            Complex z = net.At(f).Z[0, 0], z2 = net.At(2 * f).Z[0, 0], want2 = SinglePath.SecondHarmonic(t.SecondDeg, t.Ropt, f, d.Centre);
            // a reactance has no VSWR to another one: both are read in series with Ropt, as the generator's own resistance
            return new LoadMiss(f, z, Vswr(z, t.Load), z2, Vswr(z2 + t.Ropt, want2 + t.Ropt), DrainHarmonics.Cost(z2, t.Ropt));
        })];
    }

    /// <summary>The VSWR between two impedances: 1 when they are equal.</summary>
    public static double Vswr(Complex a, Complex b)
    {
        double r = ((b - a) / (b + Complex.Conjugate(a))).Magnitude;
        return r < 1 ? (1 + r) / (1 - r) : double.PositiveInfinity;
    }

    public static double[] FrequenciesOf(OutputSpec s, int points)
        => s.Frequencies.Count > 0 ? [.. s.Frequencies] : Evaluator.Linspace(s.Low, s.High, points);

    /// <summary>Worst efficiency at the back-off, worst peak in dB from the specified peak, mean efficiency, and the
    /// grid, over <paramref name="fs"/>.</summary>
    public static (double Worst, double WorstPeakDb, double Mean, Grid Grid) Judge(OutputDesign d, double[] fs, bool final)
    {
        var g = Evaluator.Solve(d.Problem(), fs, final ? FinalDrives : SearchDrives, final ? FinalSolve : SearchSolve);
        double target = d.SpecifiedPeak / TwoWay.Lambda(d.OboDb), worst = double.PositiveInfinity, pk = double.PositiveInfinity, sum = 0;
        for (int fi = 0; fi < fs.Length; fi++)
        {
            double e = g.EfficiencyAtPower(fi, target).Efficiency;
            worst = Math.Min(worst, e); sum += e;
            pk = Math.Min(pk, 10 * Math.Log10(Math.Max(g.PeakPower(fi), 1e-3) / d.SpecifiedPeak));
        }
        return (worst, pk, sum / fs.Length, g);
    }

    /// <summary>The merit a start is searched on: worst efficiency, less 25 points per dB of peak beyond the tolerance,
    /// plus 0.15 of the mean; less the limits it breaks.</summary>
    public static double Merit(OutputSpec s, double[] x, double[] fs)
    {
        double m = double.PositiveInfinity;
        foreach (double scale in s.CdsSpread > 0 ? new[] { 1.0, 1 - s.CdsSpread, 1 + s.CdsSpread } : [1.0])
        {
            var d = Build(s, x, scale);
            var (worst, pk, mean, g) = Judge(d, fs, false);
            double v = 100 * worst - 25 * Math.Max(0, -s.PeakToleranceDb - pk) + 0.15 * 100 * mean;
            if (s.GainSpreadDb > 0 || s.AmPmDeg > 0) v -= LimitPenalty(s, g);
            if (s.One is { } one)
            {
                // the peak's efficiency with the average's, then the load and its second harmonic against their targets
                double atPeak = double.PositiveInfinity;
                for (int fi = 0; fi < fs.Length; fi++) atPeak = Math.Min(atPeak, g.EfficiencyAtPower(fi, Math.Min(d.SpecifiedPeak, g.PeakPower(fi))).Efficiency);
                var loads = Loads(d, one, fs);
                v += 50 * atPeak - 40 * Math.Min(20, loads.Max(l => l.Vswr) - 1) - loads.Max(l => l.SecondCost);
            }
            if (scale == 1 && (s.MinBasebandHz > 0 || s.MaxRfShare > 0)) v -= BasebandPenalty(s, d);
            m = Math.Min(m, v);
        }
        return m;
    }

    private static double LimitPenalty(OutputSpec s, Grid g)
    {
        double pen = 0;
        for (int fi = 0; fi < g.Nf; fi++)
        {
            double gMin = double.PositiveInfinity, gMax = double.NegativeInfinity, pMin = double.PositiveInfinity, pMax = double.NegativeInfinity;
            for (int xi = g.Nx / 5; xi < g.Nx; xi++)
            {
                double gd = g.GainDb(fi, xi), ph = g.PhaseDeg(fi, xi) - g.PhaseDeg(fi, g.Nx - 1);
                ph = Math.IEEERemainder(ph, 360);
                if (double.IsFinite(gd)) { gMin = Math.Min(gMin, gd); gMax = Math.Max(gMax, gd); }
                pMin = Math.Min(pMin, ph); pMax = Math.Max(pMax, ph);
            }
            if (s.GainSpreadDb > 0) pen += 10 * Math.Max(0, gMax - gMin - s.GainSpreadDb);
            if (s.AmPmDeg > 0) pen += 0.5 * Math.Max(0, pMax - pMin - s.AmPmDeg);
        }
        return pen;
    }

    private static double BasebandPenalty(OutputSpec s, OutputDesign d)
    {
        double pen = 0;
        foreach (var p in d.Paths)
        {
            if (s.MinBasebandHz > 0)
            {
                var r = Baseband.Report(p, d.Centre, 1e6, s.MinBasebandHz, 400);
                if (r.BelowLimitUpTo < s.MinBasebandHz) pen += 20 * (1 - r.BelowLimitUpTo / s.MinBasebandHz);
            }
            if (s.MaxRfShare > 0 && p.HasShunt && p.Decoupling.On)
            {
                double w = 2 * Math.PI * d.Centre;
                var yb = 1 / p.Decoupling.Z(w);
                double share = yb.Magnitude / (new Complex(0, w * p.Cshunt) + yb).Magnitude;
                pen += 50 * Math.Max(0, share - s.MaxRfShare);
            }
        }
        return pen;
    }

    /// <summary>Several starts of the search, each a differential evolution of <paramref name="population"/> members over
    /// <paramref name="generations"/>, scored on the final grid at <see cref="OutputSpec.FinalPoints"/> frequencies.</summary>
    public static OutputSearch Search(OutputSpec s, int starts = 6, int population = 90, int generations = 700, int firstSeed = 0,
        CancellationToken cancel = default, Action<double>? progress = null)
    {
        var results = new OutputStart[starts];
        int done = 0, of = Math.Max(1, starts * generations);
        // every start's generations together, said each time another hundredth of them is done
        Action? step = progress is null ? null : () => { int n = Interlocked.Increment(ref done); if (n * 100L / of != (n - 1) * 100L / of) progress((double)n / of); };
        Parallel.For(0, starts, new ParallelOptions { CancellationToken = cancel }, k =>
        {
            var x = Evolve(s, population, generations, firstSeed + k, cancel, step);
            results[k] = Finish(s, x, firstSeed + k);
        });
        return new OutputSearch(s, results);
    }

    public static OutputStart Finish(OutputSpec s, double[] x, int seed)
    {
        var fs = FrequenciesOf(s, s.FinalPoints);
        var d = Build(s, x);
        var (worst, pk, _, g) = Judge(d, fs, true);
        var signal = s.One?.Signal ?? SignalDistribution.ClippedRayleigh(s.OboDb);
        double avg = double.PositiveInfinity;
        for (int fi = 0; fi < fs.Length; fi++) avg = Math.Min(avg, g.AverageEfficiency(fi, d.SpecifiedPeak / TwoWay.Lambda(s.OboDb), signal).Efficiency);
        return new OutputStart(seed, x, Merit(s, x, FrequenciesOf(s, s.ScorePoints)), worst, pk, avg);
    }

    /// <summary>One start: differential evolution towards the best sixth of the population, with bounce-back at the edges.</summary>
    public static double[] Evolve(OutputSpec s, int pop, int gen, int seed, CancellationToken cancel = default, Action? generation = null)
    {
        var rg = new Random(seed);
        int n = Count(s);
        var fs = FrequenciesOf(s, s.ScorePoints);
        var X = new double[pop][];
        var cost = new double[pop];
        for (int i = 0; i < pop; i++) { X[i] = new double[n]; for (int j = 0; j < n; j++) X[i][j] = rg.NextDouble(); cost[i] = -Merit(s, X[i], fs); }
        var u = new double[n];
        for (int k = 0; k < gen; k++)
        {
            cancel.ThrowIfCancellationRequested();
            generation?.Invoke();
            var order = Enumerable.Range(0, pop).OrderBy(i => cost[i]).ToArray();
            int top = Math.Max(2, pop / 6);
            double lowBounce = rg.NextDouble(), highBounce = rg.NextDouble();
            for (int i = 0; i < pop; i++)
            {
                var pb = X[order[rg.Next(top)]];
                var r1 = X[rg.Next(pop)]; var r2 = X[rg.Next(pop)];
                double f = 0.3 + 0.6 * rg.NextDouble(), cr = 0.3 + 0.65 * rg.NextDouble();
                var xi = X[i];
                for (int j = 0; j < n; j++)
                {
                    double v = rg.NextDouble() < cr ? xi[j] + f * (pb[j] - xi[j]) + f * (r1[j] - r2[j]) : xi[j];
                    if (v < 0) v = xi[j] * lowBounce;
                    if (v > 1) v = 1 - (1 - xi[j]) * highBounce;
                    u[j] = v;
                }
                double c = -Merit(s, u, fs);
                if (c < cost[i]) { cost[i] = c; X[i] = (double[])u.Clone(); }
            }
        }
        int best = 0;
        for (int i = 1; i < pop; i++) if (cost[i] < cost[best]) best = i;
        return X[best];
    }
}
