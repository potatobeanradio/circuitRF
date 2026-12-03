// A per-frequency table for a wall's EXACT z-averaged mixed derivative.
//
// A wall half that TOUCHES its segment evaluates ViaZIntegral.AveragedMixedDerivative directly, at every Duffy node — many
// millions of times per frequency point on a board with wall vias, about a microsecond or more each. That function depends
// on the frequency only through this frequency's fits, so one radial table per (span, level) per frequency replaces the
// evaluations.
//
// WHAT IS TABULATED, AND WHAT STAYS ANALYTIC. The direct code is a sum of two kinds of term:
//   • the extracted log asymptote's z-average, in closed form from its p-antiderivative −ρ/(p + √(p² + ρ²)). With the level
//     on the via's own lower end (p = 0) it is the −ln ρ of the un-averaged kernel; it stays ANALYTIC here, the same four
//     endpoint evaluations, recomputed from the same fit (LogPart below repeats ViaZIntegral's lines; the table-against-
//     direct test fails if the two ever drift apart);
//   • per z node, the bounded rest: the fitted images, poles and the log pair's dynamic part, continued below the anchor
//     NearAxisAnchor·d as a·ρ/(R(R + d)) + b·ρ. That sum is bounded, odd in ρ and smooth on the scales d of the nodes;
//     it is C¹ but not C² at each anchor, so every anchor is a piece boundary. THIS is what the table holds.
//
// THE RULE. Pieces graded geometrically in ρ (PiecesPerDecade), cut at every anchor, from LowerReach·d_min to the mesh's
// extent; on each a Chebyshev interpolant at Nodes first-kind points, halved while its last two coefficients exceed
// Tolerance of the piece's largest |dG|. Outside [RhoMin, RhoMax] the direct function is called (below RhoMin every node is
// on its closed-form continuation, so that is cheap). The error is measured, not assumed: TailBound is the largest
// remaining tail, and WallDerivativeTableTests checks the table against direct evaluation on a sweep of ρ and heights.
//
// THE SWITCH. PlanarFillSettings.TabulateWallDerivative, default OFF: with it off the wall rows read the direct function
// exactly as before (bit-identical). The EM setup's WallDerivativeTable turns it on.

using System.Numerics;

namespace CircuitRF.Engine.Mom;

internal sealed class PlanarWallDerivativeTable
{
    /// <summary>Chebyshev points per piece.</summary>
    internal const int Nodes = 16;
    /// <summary>Starting pieces per decade of ρ, before the anchors cut them and the tail test halves them.</summary>
    internal const int PiecesPerDecade = 4;
    /// <summary>A piece is accepted when |c_{n−1}| + |c_{n−2}| is at most this fraction of its largest |dG|.</summary>
    internal const double Tolerance = 1e-12;
    /// <summary>The table starts at this fraction of the smallest node height from the level.</summary>
    internal const double LowerReach = 1e-4;
    private const int MaxHalvings = 8;

    private readonly double[] _lo, _hi;
    private readonly Complex[] _c;                // Nodes coefficients per piece
    private readonly Func<double, Complex> _exact;
    private readonly (Complex Coef, double PLo, double PHi, double Reg)[] _log;

    public double RhoMin { get; }
    public double RhoMax { get; }
    /// <summary>The largest accepted tail, relative to its piece's largest |dG|: the table's estimated relative error.</summary>
    public double TailBound { get; }
    public int Pieces => _lo.Length;
    /// <summary>Direct evaluations the build cost.</summary>
    public int Samples { get; }

    private PlanarWallDerivativeTable(double[] lo, double[] hi, Complex[] c, Func<double, Complex> exact,
                                      (Complex, double, double, double)[] log, double rhoMin, double rhoMax, double tail, int samples)
    {
        _lo = lo; _hi = hi; _c = c; _exact = exact; _log = log;
        RhoMin = rhoMin; RhoMax = rhoMax; TailBound = tail; Samples = samples;
    }

    /// <summary>The table of <paramref name="exact"/> — <see cref="ViaZIntegral.AveragedMixedDerivative"/> (or its split
    /// form) for span <paramref name="sv"/> against level <paramref name="zh"/> — out to <paramref name="rhoMax"/>.</summary>
    public static PlanarWallDerivativeTable Build(PlanarKernelSet set, ViaZIntegral.Span sv, double zh, int nz,
                                                  Func<double, Complex> exact, double rhoMax, double floor)
    {
        var subs = ViaZIntegral.SubSpans(sv, set.Stack);
        var log = new List<(Complex, double, double, double)>();
        var anchors = new List<double>();
        double dMin = double.PositiveInfinity;
        foreach (var s in subs)
        {
            var (z, _) = ViaZIntegral.Nodes(s, nz);
            foreach (double zi in z)
            {
                double d = Math.Abs(zi - zh);
                if (d > 0) { dMin = Math.Min(dMin, d); anchors.Add(ViaZIntegral.NearAxisAnchor * d); }
            }
            if (LogPart(set, s, zh, nz, s.Length / sv.Length) is { } lp) log.Add(lp);
        }
        var logArr = log.ToArray();
        double rhoMin = Math.Max(floor, LowerReach * (double.IsFinite(dMin) ? dMin : rhoMax * 1e-6));

        // the starting cuts: geometric, plus every anchor inside the range
        int nDec = Math.Max(1, (int)Math.Ceiling(PiecesPerDecade * Math.Log10(rhoMax / rhoMin)));
        var cuts = Enumerable.Range(0, nDec + 1).Select(k => rhoMin * Math.Pow(rhoMax / rhoMin, (double)k / nDec)).ToList();
        cuts.AddRange(anchors.Where(a => a > rhoMin && a < rhoMax));
        cuts = cuts.Distinct().OrderBy(x => x).ToList();

        var lo = new List<double>(); var hi = new List<double>(); var coef = new List<Complex>();
        double tail = 0;
        int samples = 0;
        var fx = new Complex[Nodes];
        void Fit(double a, double b, int depth)
        {
            double scale = 0;
            for (int k = 0; k < Nodes; k++)
            {
                double rho = 0.5 * (a + b) + 0.5 * (b - a) * Math.Cos(Math.PI * (k + 0.5) / Nodes);
                Complex e = exact(rho);
                fx[k] = e - Log(logArr, rho);
                scale = Math.Max(scale, e.Magnitude);
            }
            samples += Nodes;
            var c = new Complex[Nodes];
            for (int j = 0; j < Nodes; j++)
            {
                Complex s = Complex.Zero;
                for (int k = 0; k < Nodes; k++) s += fx[k] * Math.Cos(Math.PI * j * (k + 0.5) / Nodes);
                c[j] = (j == 0 ? 1.0 : 2.0) / Nodes * s;
            }
            double t = (c[Nodes - 1].Magnitude + c[Nodes - 2].Magnitude) / Math.Max(scale, double.Epsilon);
            if (t > Tolerance && depth < MaxHalvings)
            {
                double m = Math.Sqrt(a * b);
                Fit(a, m, depth + 1);
                Fit(m, b, depth + 1);
                return;
            }
            tail = Math.Max(tail, t);
            lo.Add(a); hi.Add(b); coef.AddRange(c);
        }
        for (int p = 0; p + 1 < cuts.Count; p++) Fit(cuts[p], cuts[p + 1], 0);
        return new PlanarWallDerivativeTable([.. lo], [.. hi], [.. coef], exact, logArr, rhoMin, rhoMax, tail, samples);
    }

    public Complex Evaluate(double rho)
    {
        if (!(rho >= RhoMin && rho <= RhoMax)) return _exact(rho);
        int p = Array.BinarySearch(_lo, rho);
        if (p < 0) p = ~p - 1;
        double a = _lo[p], b = _hi[p], x = (2 * rho - a - b) / (b - a), x2 = 2 * x;
        int o = p * Nodes;
        // Clenshaw
        Complex b1 = Complex.Zero, b2 = Complex.Zero;
        for (int j = Nodes - 1; j >= 1; j--)
        {
            Complex t = _c[o + j] + x2 * b1 - b2;
            b2 = b1; b1 = t;
        }
        return _c[o] + x * b1 - b2 + Log(_log, rho);
    }

    /// <summary>One (sub)span's z-averaged log asymptote, as <see cref="ViaZIntegral.AveragedMixedDerivative"/> forms it,
    /// weighted by its share of the whole span: the coefficient and the depths, or null where the pair takes none.</summary>
    private static (Complex, double, double, double)? LogPart(PlanarKernelSet set, ViaZIntegral.Span s, double zh, int nz, double weight)
    {
        var probe = set.Asymptote(GreensKernel.MixedVectorPotential, s.Mid, zh);
        Complex lc = probe.IsMixedForm ? probe.ImageCoefficient : Complex.Zero;
        if (lc == Complex.Zero) return null;
        var (z, _) = ViaZIntegral.Nodes(s, nz);
        var m0 = set.Model(GreensKernel.MixedVectorPotential, z[0], zh);
        double reg = m0.MixedLogFarDepth - m0.MixedLogNearDepth;
        double pLo = Math.Max(0.0, m0.MixedLogNearDepth - (z[0] - s.Lo));
        return (weight * lc / (4.0 * Math.PI * Complex.ImaginaryOne) / s.Length, pLo, pLo + s.Length, reg);
    }

    private static Complex Log((Complex Coef, double PLo, double PHi, double Reg)[] parts, double rho)
    {
        Complex v = Complex.Zero;
        foreach (var (c, pLo, pHi, reg) in parts)
            v += c * (A(pHi + reg, rho) - A(pLo + reg, rho) - A(pHi, rho) + A(pLo, rho));
        return v;

        static double A(double p, double rho) => -rho / (p + Math.Sqrt(p * p + rho * rho));
    }
}
