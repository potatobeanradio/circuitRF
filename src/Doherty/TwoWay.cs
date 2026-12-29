using System.Numerics;

namespace CircuitRF.Doherty;

/// <summary>§6.1's closed forms, normalized to the main device: peak fundamental current 1, swing limit 1, Ropt 1.</summary>
/// <param name="Exists">False when αν passes 1/βB − 1: no lossless two-way gives this back-off with these currents.</param>
public sealed record TwoWayDesign(
    double OboDb, double Alpha, double Nu, double BreakDrive, double ThetaDeg,
    Complex Z11, Complex Z12, Complex Z22, double GainStepDb, bool Exists)
{
    /// <summary>The impedance matrix at the two generators, load included.</summary>
    public Complex[,] Z => new[,] { { Z11, Z12 }, { Z12, Z22 } };
}

/// <summary>What a two-way architecture is built from. Every value has the classic quarter-wave design's default.</summary>
public sealed record TwoWaySpec
{
    public double Centre { get; init; } = 2e9;
    /// <summary>Specified peak output power, W.</summary>
    public double PeakPower { get; init; } = 100 * Math.Pow(10, 0.8);
    public double OboDb { get; init; } = 8;
    public double Vdd { get; init; } = 40;
    public double Knee { get; init; }
    /// <summary>Peaking peak current over the main's. Null takes the classic value (√Λ − 1)/ν.</summary>
    public double? Alpha { get; init; }
    /// <summary>Peaking drain swing over the main's (§6.3): the ratio of the supplies, each less the knee.</summary>
    public double SupplyRatio { get; init; } = 1;
    public ConductionLaw PeakingLaw { get; init; } = ConductionLaw.ClassC;
    /// <summary>Node swing over the peaking drain swing (§6.6). 1 connects the peaking device straight to the node.</summary>
    public double NodeSwing { get; init; } = 1;
    /// <summary>A 180° peaking path of two quarter-wave lines, the second transforming by <see cref="NodeSwing"/>.</summary>
    public bool HalfWavePeakingPath { get; init; }
    /// <summary>The first peaking line's impedance over the peaking device's Ropt.</summary>
    public double PeakingLineFactor { get; init; } = 1;
    /// <summary>Quarter-wave sections from the node to the termination; none puts the termination at the node.</summary>
    public int MatchSections { get; init; }
    /// <summary>Where each section sits between the node load (0) and the termination (1) on a log scale; default evenly spaced.</summary>
    public double[]? MatchPositions { get; init; }
    public double Termination { get; init; } = 50;
    /// <summary>Extra peaking lag per unit of (f/f0 − 1), degrees.</summary>
    public double PhaseSlopeDeg { get; init; }
    /// <summary>θPM, §6.2.</summary>
    public double PhaseModulationDeg { get; init; }
    /// <summary>Line Q; 0 is lossless.</summary>
    public double LineQ { get; init; }
}

/// <summary>One exact solution of a two-way with a chosen node level (§6.6): a main line, a peaking line, an optional
/// transformer, and the node load, all over the main device's Ropt.</summary>
public sealed record NodeSolution(double MainDeg, double MainZ, double PeakingDeg, double PeakingZ, double NodeSwing, Complex NodeLoad, double Residual);

/// <summary>The two-way family (§6.1 to §6.3, §6.6): closed forms, and the descriptions the evaluator runs.</summary>
public static class TwoWay
{
    public static double Lambda(double oboDb) => Math.Pow(10, oboDb / 10);

    /// <summary>The classic current ratio for a back-off and supply ratio: (√Λ − 1)/ν.</summary>
    public static double ClassicAlpha(double oboDb, double nu = 1) => (Math.Sqrt(Lambda(oboDb)) - 1) / nu;

    /// <summary>The back-off the design's efficiency peak sits at: <paramref name="oboDb"/>, or deeper for a peaking device larger than the
    /// classic ratio, whose main saturates only at 20·log10(1 + αν).</summary>
    public static double DipDb(double oboDb, double alpha, double nu = 1)
        => 20 * Math.Log10(1 + alpha * nu) is var own && own > oboDb + 1e-6 ? own : oboDb;

    /// <summary>§6.1. <paramref name="branch"/> −1 takes the other phase branch, 180° − θ (§6.2).</summary>
    public static TwoWayDesign Design(double oboDb, double alpha, double nu = 1, int branch = 1)
    {
        double lam = Lambda(oboDb), an = alpha * nu;
        double bb = (1 + an) / lam;
        double s2 = bb * (1 + an - bb) / (1 - bb * bb);
        bool exists = bb > 0 && bb < 1 && an <= 1 / bb - 1 + 1e-9;
        double th = Math.Asin(Math.Sqrt(Math.Clamp(s2, 0, 1)));
        if (branch < 0) th = Math.PI - th;
        var z11 = new Complex(1 / bb, 0);
        var z12 = (1 - 1 / bb) * Complex.FromPolarCoordinates(1, th) / alpha;
        var z22 = nu / alpha + (1 / bb - 1) * Complex.FromPolarCoordinates(1, 2 * th) / (alpha * alpha);
        return new TwoWayDesign(oboDb, alpha, nu, bb, th * 180 / Math.PI, z11, z12, z22, 10 * Math.Log10(bb * (1 + an)), exists);
    }

    /// <summary>The main and peaking devices for a spec: peak currents set so the specified peak is reached at full
    /// swing, Ropt = swing / peak current.</summary>
    public static (IdealDevice Main, IdealDevice Peaking, double Ropt) Devices(TwoWaySpec s)
    {
        double alpha = s.Alpha ?? ClassicAlpha(s.OboDb, s.SupplyRatio);
        double swing = s.Vdd - s.Knee;
        double im = 2 * s.PeakPower / ((1 + alpha * s.SupplyRatio) * swing);
        var main = new IdealDevice("main", s.Vdd, s.Knee, im);
        // ν is the ratio of the swings, the knee being the same volts on either rail
        var peak = new IdealDevice("peaking", s.SupplyRatio == 1 ? s.Vdd : swing * s.SupplyRatio + s.Knee, s.Knee, alpha * im);
        return (main, peak, swing / im);
    }

    /// <summary>The classic two-way and its variants: a quarter-wave inverter from the main device to the node, the
    /// peaking device direct or through a 180° path, a node at any level, and quarter-wave sections to the termination.
    /// The peaking drive lags by the inverter's length less the peaking path's, as delay lines at the input would.</summary>
    public static DohertyProblem Classic(TwoWaySpec s)
    {
        var (main, peak, r) = Devices(s);
        double alpha = peak.PeakCurrent / main.PeakCurrent;
        double nodeV = s.NodeSwing * peak.SwingLimit;
        double rl = nodeV * nodeV / (2 * s.PeakPower);
        var mainPath = new List<Element> { Element.Line(nodeV / main.PeakCurrent, 90, 0, s.LineQ) };
        var peakPath = new List<Element>();
        double lag = 90;
        if (s.HalfWavePeakingPath)
        {
            double z1 = s.PeakingLineFactor * peak.SwingLimit / peak.PeakCurrent;
            peakPath.Add(Element.Line(z1, 90, 0, s.LineQ));
            peakPath.Add(Element.Line(z1 * s.NodeSwing, 90, 0, s.LineQ));
            lag = 90 - 180;
        }
        else if (Math.Abs(s.NodeSwing - 1) > 1e-12)
            peakPath.Add(Element.IdealTransformer(s.NodeSwing));

        var chain = new List<Element>();
        if (s.MatchSections > 0)
        {
            double ratio = Math.Log(s.Termination / rl);
            for (int i = 0; i < s.MatchSections; i++)
            {
                double pos = s.MatchPositions is { } mp ? mp[i] : (i + 0.5) / s.MatchSections;
                chain.Add(Element.Line(rl * Math.Exp(ratio * pos), 90, 0, s.LineQ));
            }
        }
        var term = new Termination(s.MatchSections > 0 ? s.Termination : rl);
        double bb = s.PeakingLaw == ConductionLaw.ClassB ? 0 : (1 + alpha * s.SupplyRatio) / Lambda(s.OboDb);
        return new DohertyProblem
        {
            Name = "two-way",
            Centre = s.Centre,
            Devices = [main, peak],
            Drives =
            [
                DriveLaw.Main(),
                new DriveLaw
                {
                    Law = s.PeakingLaw, TurnOn = bb, PhaseDeg = lag, PhaseScales = true,
                    PhaseSlopeDeg = s.PhaseSlopeDeg, PhaseModulationDeg = s.PhaseModulationDeg,
                },
            ],
            Network = new StarNetwork([mainPath, peakPath], chain, term, s.Centre),
            SpecifiedPeak = s.PeakPower,
            OboDb = s.OboDb,
        };
    }

    /// <summary>A two-way built from an exact node solution (§6.6). The peaking path is its line and then either an ideal
    /// transformer or, with <paramref name="transformerAsLines"/>, two quarter-wave lines doing the same at the centre.
    /// The peaking lag is set so the peak works at the centre, plus a slope; the node reactance may move with frequency.
    /// The solution is for equal supplies; a peaking device at ν times the swing and α/ν the current is that one seen through an ideal
    /// 1:ν transformer, which its line takes in as ν² times the impedance.</summary>
    public static DohertyProblem FromNode(TwoWaySpec s, NodeSolution n, bool transformerAsLines, double phaseSlopeDeg, double nodeReactanceSlope)
    {
        var (main, peak, r) = Devices(s);
        double alpha = peak.PeakCurrent / main.PeakCurrent;
        var mainPath = new List<Element> { Element.Line(n.MainZ * r, n.MainDeg, 0, s.LineQ) };
        double zp = n.PeakingZ * r * s.SupplyRatio * s.SupplyRatio, up = n.NodeSwing / s.SupplyRatio;
        var peakPath = new List<Element> { Element.Line(zp, n.PeakingDeg, 0, s.LineQ) };
        if (transformerAsLines)
        {
            peakPath.Add(Element.Line(zp, 90, 0, s.LineQ));
            peakPath.Add(Element.Line(zp * up, 90, 0, s.LineQ));
        }
        else if (Math.Abs(up - 1) > 1e-12)
            peakPath.Add(Element.IdealTransformer(up));
        var zl = n.NodeLoad * r;
        var term = new Termination(zl.Real, zl.Imaginary, nodeReactanceSlope * r);
        var net = new StarNetwork([mainPath, peakPath], [], term, s.Centre);
        double lag = PeakingLag(net, s.Centre);
        double bb = (1 + alpha * s.SupplyRatio) / Lambda(s.OboDb);
        return new DohertyProblem
        {
            Name = "two-way, node",
            Centre = s.Centre,
            Devices = [main, peak],
            Drives =
            [
                DriveLaw.Main(),
                new DriveLaw { Law = s.PeakingLaw, TurnOn = bb, PhaseDeg = lag, PhaseScales = false, PhaseSlopeDeg = phaseSlopeDeg },
            ],
            Network = net,
            SpecifiedPeak = s.PeakPower,
            OboDb = s.OboDb,
        };
    }

    /// <summary>The peaking lag, degrees, that makes the peaking current's contribution at the main drain oppose the main
    /// current's own, as the full-power condition needs: arg Z12 − 180°.</summary>
    public static double PeakingLag(INetwork network, double centre)
    {
        var z12 = network.At(centre).Z[0, 1];
        return (z12.Phase - Math.PI) * 180 / Math.PI;
    }

    /// <summary>§6.6, solved exactly: the main line, the peaking line (impedance 1/α) and the node load that give
    /// §6.1's matrix for a node at <paramref name="nodeSwing"/> times the drain swing, with an ideal transformer after
    /// the peaking line. Every distinct solution the starts find is returned, best first.</summary>
    public static IReadOnlyList<NodeSolution> SolveNode(double oboDb, double alpha, int branch, double nodeSwing)
    {
        // the centre search asks for the same one at every centre
        var key = (oboDb, alpha, branch, nodeSwing);
        if (_solved.TryGetValue(key, out var known)) return known;
        if (_solved.Count > 500) _solved.Clear();
        return _solved[key] = Solve(oboDb, alpha, branch, nodeSwing);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(double, double, int, double), IReadOnlyList<NodeSolution>> _solved = new();

    private static List<NodeSolution> Solve(double oboDb, double alpha, int branch, double nodeSwing)
    {
        var d = Design(oboDb, alpha, 1, branch);
        var found = new List<NodeSolution>();
        foreach (double t0 in new[] { 40.0, 80, 110, 140 })
            foreach (double b0 in new[] { -0.5, 0.5 })
                foreach (double p0 in new[] { 20.0, 60, 110, 160 })
                {
                    double[] x = [t0, nodeSwing, 0.5 / (nodeSwing * nodeSwing), b0 / (nodeSwing * nodeSwing), p0];
                    double[] lo = [3, 0.02, 1e-4, -30, -5], hi = [177, 60, 60, 30, 185];
                    double cost = DampedLeastSquares(p => NodeResidual(p, d, alpha, nodeSwing), x, lo, hi);
                    if (cost > 1e-14) continue;
                    var sol = new NodeSolution(x[0], x[1], x[4], 1 / alpha, nodeSwing, 1 / new Complex(x[2], x[3]), Math.Sqrt(cost));
                    if (!found.Any(f => Math.Abs(f.MainDeg - sol.MainDeg) < 0.5 && Math.Abs(f.PeakingDeg - sol.PeakingDeg) < 0.5))
                        found.Add(sol);
                }
        return found;
    }

    private static double[] NodeResidual(double[] p, TwoWayDesign d, double alpha, double n)
    {
        // The node load is held as an admittance g + jb so its bounds keep it passive; a termination takes an impedance.
        var zl = 1 / new Complex(p[2], p[3]);
        var net = new StarNetwork(
            [[Element.Line(p[1], p[0])], [Element.Line(1 / alpha, p[4]), Element.IdealTransformer(n)]],
            [], new Termination(zl.Real, zl.Imaginary), 1);
        var z = net.At(1).Z;
        var dz = z[0, 1] - d.Z12;
        var sz = z[0, 1] + d.Z12;
        var zz = dz.Magnitude <= sz.Magnitude ? dz : sz;
        return [z[0, 0].Real - d.Z11.Real, z[0, 0].Imaginary, zz.Real, zz.Imaginary, z[1, 1].Real - d.Z22.Real, z[1, 1].Imaginary - d.Z22.Imaginary];
    }

    /// <summary>A bounded, damped least-squares solve with a forward-difference Jacobian; returns ½·|r|².</summary>
    internal static double DampedLeastSquares(Func<double[], double[]> f, double[] x, double[] lo, double[] hi, int iterations = 200, double step1 = 1e-7, int tries1 = 20)
    {
        int n = x.Length;
        var r = f(x);
        double cost = 0.5 * r.Sum(v => v * v), lambda = 1e-3;
        for (int it = 0; it < iterations && cost > 1e-24; it++)
        {
            int m = r.Length;
            var j = new double[m, n];
            for (int k = 0; k < n; k++)
            {
                double h = step1 * Math.Max(1, Math.Abs(x[k]));
                var xp = (double[])x.Clone();
                xp[k] += h;
                var rp = f(xp);
                for (int i = 0; i < m; i++) j[i, k] = (rp[i] - r[i]) / h;
            }
            var jtj = new double[n, n];
            var jtr = new double[n];
            for (int a = 0; a < n; a++)
            {
                for (int i = 0; i < m; i++) jtr[a] += j[i, a] * r[i];
                for (int b = 0; b < n; b++)
                    for (int i = 0; i < m; i++) jtj[a, b] += j[i, a] * j[i, b];
            }
            bool improved = false;
            for (int tries = 0; tries < tries1 && !improved; tries++)
            {
                var a2 = (double[,])jtj.Clone();
                for (int k = 0; k < n; k++) a2[k, k] += lambda * (jtj[k, k] + 1e-12);
                var step = SolveReal(a2, [.. jtr.Select(v => -v)]);
                var xn = new double[n];
                for (int k = 0; k < n; k++) xn[k] = Math.Clamp(x[k] + step[k], lo[k], hi[k]);
                var rn = f(xn);
                double cn = 0.5 * rn.Sum(v => v * v);
                if (cn < cost && !double.IsNaN(cn)) { x.AsSpan().Clear(); xn.CopyTo(x, 0); r = rn; cost = cn; lambda = Math.Max(lambda / 3, 1e-12); improved = true; }
                else lambda *= 4;
            }
            if (!improved) break;
        }
        return cost;
    }

    internal static double[] SolveReal(double[,] a, double[] b)
    {
        int n = b.Length;
        for (int k = 0; k < n; k++)
        {
            int p = k;
            for (int i = k + 1; i < n; i++) if (Math.Abs(a[i, k]) > Math.Abs(a[p, k])) p = i;
            if (p != k)
            {
                for (int c = 0; c < n; c++) (a[k, c], a[p, c]) = (a[p, c], a[k, c]);
                (b[k], b[p]) = (b[p], b[k]);
            }
            if (a[k, k] == 0) a[k, k] = 1e-300;
            for (int i = k + 1; i < n; i++)
            {
                double f = a[i, k] / a[k, k];
                for (int c = k; c < n; c++) a[i, c] -= f * a[k, c];
                b[i] -= f * b[k];
            }
        }
        var x = new double[n];
        for (int i = n - 1; i >= 0; i--)
        {
            double s = b[i];
            for (int c = i + 1; c < n; c++) s -= a[i, c] * x[c];
            x[i] = s / a[i, i];
        }
        return x;
    }

    /// <summary>§6.3: the two-port of §6.1 for unequal supplies, run through the evaluator at the break drive and at full
    /// drive. Returns each drain's swing over its limit at both, and the lossless residuals: Re Z's determinant over Re Z11² (a lossless
    /// network ending in one resistor has a rank-one Re Z) and the relative difference between the power the generators
    /// deliver and the power the load takes.</summary>
    public static (double MainAtBreak, double MainAtPeak, double PeakingAtPeak, double DetResidual, double PowerResidual) CheckUnequalSupplies(double oboDb, double nu)
    {
        double alpha = ClassicAlpha(oboDb, nu);
        var d = Design(oboDb, alpha, nu);
        double r11 = d.Z11.Real, r12 = d.Z12.Real, r22 = d.Z22.Real;
        double det = r11 * r22 - r12 * r12;
        var u = new Complex[] { Math.Sqrt(r11), Math.Sign(r12) * Math.Sqrt(Math.Max(r22, 0)) };
        var net = new TabulatedNetwork([1.0], [new NetworkPoint(d.Z, u, 1)]);
        var problem = new DohertyProblem
        {
            Centre = 1,
            Devices = [new IdealDevice("main", 1, 0, 1), new IdealDevice("peaking", nu, 0, alpha)],
            Drives = [DriveLaw.Main(), new DriveLaw { Law = ConductionLaw.Linear, TurnOn = d.BreakDrive, PhaseDeg = d.ThetaDeg, PhaseScales = false }],
            Network = net,
            SpecifiedPeak = 0.5 * (1 + alpha * nu),
            OboDb = oboDb,
        };
        var g = Evaluator.Solve(problem, [1.0], [d.BreakDrive, 1.0], new SolveOptions { SwingLimit = false });
        double pr = 0;
        for (int xi = 0; xi < 2; xi++)
        {
            double pgen = 0;
            for (int k = 0; k < 2; k++)
            {
                int i = g.Index(0, xi) * 2 + k;
                pgen += 0.5 * (g.Voltage[i] * Complex.Conjugate(g.Current[i])).Real;
            }
            pr = Math.Max(pr, Math.Abs(pgen - g.Pout[g.Index(0, xi)]) / g.Pout[g.Index(0, xi)]);
        }
        return (g.SwingRatio(0, 0, 0), g.SwingRatio(0, 1, 0), g.SwingRatio(0, 1, 1), Math.Abs(det) / (r11 * r11), pr);
    }
}
