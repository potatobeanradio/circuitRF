// L9e / M1 — adaptive frequency sampling: the criterion, the interpolants, and the seeding.
//
// L9d measured 71.9 s per de-embedded point and ~73 minutes for a 101-point sweep, which is what
// makes this no longer optional. The saving is entirely in POINT COUNT: solve a subset, model the
// rest. Nothing here makes a single point cheaper.
//
// THE CRITERION IS ON S, NEVER ON A FIT RESIDUAL (D2), and this codebase has now found the reason
// twice by measurement. L7b-b's ModeCouplingResidual is *anti-correlated* with the terminal error in
// frequency and at 20 GHz exceeds it, so it is not even a bound; L8a's FitResidual picks the
// configuration whose far-field error is one of the worst. A criterion built on "how well does the
// interpolant fit the points it was built from" would be that mistake a third time — it is
// identically zero at every node by construction. What is measured instead is an ERROR: solve a
// frequency neither estimate was given, and compare the SOLVED S against what the interpolant
// PREDICTED there.
//
// This file is pure: no solve, no calibrator, no kernel. The refinement loop lives in
// PlanarSolve.Run because it owns the machinery; everything it needs to DECIDE lives here, so the
// decisions are testable without a 72-second solve.
//
// ── ANT-9 (2026-09-10): THE NEVER-ADD PROPERTY IS NOW NARROWED, IN EXACTLY ONE PLACE ────────────
//
// Everything below still bisects INDICES of the requested grid, so this file cannot produce a
// frequency off it — the property is structural here and stays that way. What changed is that
// `PlanarAdaptiveSettings.Search` (null by default) turns on `PlanarResonanceSearch`, which MAY add
// frequencies, and every one it adds is flagged on its own published point.
//
// The narrowed statement, in full: **adaptive refinement never adds a frequency you did not ask
// for; the resonance search, when you switch it on, may — and says which.** With `Search` null the
// old statement holds word for word and the sweep is bit-identical, which is the gate that made the
// mode safe to add. The reason it had to be narrowed at all is that the old property, on a high-Q
// response, is precisely what makes the answer unreachable: refinement can solve 86 % of a 51-point
// grid, still miss its tolerance by twenty times, and never once look where the resonance is,
// because every point it is allowed to look at is already solved.

using System.Numerics;
using NumFlat;

namespace CircuitRF.Engine.Mom;

/// <summary>Which model of S(f) the unsolved points are produced from (D3).</summary>
public enum PlanarInterpolant
{
    /// <summary>
    /// <b>The free one</b> — <c>RFNetwork.Interpolate</c>'s complex cubic spline, already in the
    /// repository and already tested. D3's instruction is to try it first and let the measurement
    /// decide; see <c>AdaptiveSweepTests.T4_2</c> for what it decided.
    /// </summary>
    CubicSpline,

    /// <summary>
    /// <b>Floater-Hormann barycentric rational</b>, which is what §10.7 names when it says
    /// "rational". <b>It needs no pole extraction to EVALUATE</b> — the barycentric form is a ratio
    /// of two sums over the nodes — so it does not require the general complex eigensolver D9
    /// declines. Only INTERPRETING it as poles would, and nothing here does. Vector fitting, which
    /// genuinely does need one, is out.
    /// </summary>
    Rational,

    /// <summary>
    /// <b>Vector-valued AAA</b> (<see cref="PlanarAaa"/>) — one barycentric rational of adaptive
    /// degree shared by every entry, weights from an SVD, no pole extraction. Unlike the two above it
    /// is a least-squares fit at the nodes that are not support points, so a node's own value comes
    /// back exactly only through <see cref="PlanarAdaptiveSweep.Model"/>'s short-circuit.
    /// </summary>
    Aaa,
}

/// <summary>Which algorithm picks the grid points an adaptive sweep solves.</summary>
public enum PlanarFrequencySampler
{
    /// <summary>
    /// <b>The default.</b> Seed, then solve the midpoint of every interval and compare it with the
    /// interpolant's prediction; split where they disagree. Every final interval costs one confirming
    /// solve.
    /// </summary>
    Bisection,

    /// <summary>
    /// <see cref="PlanarRationalSampler"/>: one vector-valued AAA model of every solved point, a cubic
    /// spline beside it, and the next solve where the two disagree most. It stops when the latest two
    /// solves each agreed with the AAA prediction made without them and the two models agree everywhere
    /// unsolved. The unsolved points are published from the AAA model.
    /// </summary>
    Rational,
}

/// <param name="Tolerance">
/// The stopping threshold, in absolute |ΔS|. Refinement stops in an interval once the solved
/// midpoint agrees with the interpolant's prediction there to better than this. <b>It is an error,
/// not a residual</b> — see this file's header.
/// </param>
/// <param name="Interpolant">D3's measurement, exposed as a setting rather than hard-wired.</param>
/// <param name="InitialPoints">
/// How many of the requested grid's points to solve before any refinement. Always includes both
/// endpoints; the interior seeds are evenly spaced by INDEX so the seed set is a deterministic
/// function of the requested grid alone.
/// </param>
/// <param name="MaxSolves">
/// A hard ceiling on solved points, so a pathological structure degrades to "the whole grid" rather
/// than to an unbounded run. Defaults to the grid itself, at which point adaptive sampling has cost
/// nothing but the comparisons.
/// </param>
/// <param name="Search">
/// <b>ANT-9 — the resonance search, and it is OFF (null) by default.</b> This is the ONE setting
/// under which the never-add property below is narrowed: with it set, the sampler may publish
/// frequencies that were not requested, and every one of them is flagged
/// (<c>PlanarFrequencyPoint.AddedBySearch</c>).
///
/// <para><b>Null is bit-identical to L9e.</b> Not a line of <see cref="PlanarResonanceSearch"/> runs,
/// the published grid is the requested grid, and every frequency and every matrix is what it was —
/// which is the gate that makes the mode safe to have at all. It is nested INSIDE the adaptive
/// settings rather than beside them because the search seeds itself from the interpolant this
/// refinement already built (§3: detecting the crossing costs no solve), so "search on, adaptive
/// off" would be a mode with nothing to seed from.</para>
/// </param>
/// <param name="Sampler">
/// Which points are solved. <see cref="PlanarFrequencySampler.Bisection"/> (the default) is the
/// refinement above, untouched. <see cref="PlanarFrequencySampler.Rational"/> hands every decision to
/// <see cref="PlanarRationalSampler"/> at its own defaults (<see cref="PlanarRationalSettings"/>: 3
/// seeds), so <paramref name="InitialPoints"/> and <paramref name="Interpolant"/> are not read; the
/// tolerance, the budget and the search are.
/// </param>
public sealed record PlanarAdaptiveSettings(
    double                   Tolerance     = 1e-3,
    PlanarInterpolant        Interpolant   = PlanarInterpolant.CubicSpline,
    int                      InitialPoints = 5,
    int                      MaxSolves     = int.MaxValue,
    PlanarResonanceSettings? Search        = null,
    PlanarFrequencySampler   Sampler       = PlanarFrequencySampler.Bisection)
{
    public static readonly PlanarAdaptiveSettings Default = new();
}

/// <summary>
/// The pure half of M1: which points to solve first, how to model the rest, and how big the
/// disagreement is.
/// </summary>
public static class PlanarAdaptiveSweep
{
    /// <summary>
    /// <b>R-adf-3 — the seed set is a deterministic function of the requested grid.</b> Both
    /// endpoints, then interior indices evenly spaced by INDEX (never by frequency, which would make
    /// a log-spaced grid seed differently from a linear one carrying the same points). Two runs of
    /// the same problem start from the same set, which is the first half of "two runs are identical".
    /// </summary>
    public static int[] SeedIndices(int count, int initial)
    {
        if (count <= 0) return [];
        if (count <= 2 || initial >= count) return Enumerable.Range(0, count).ToArray();

        int want = Math.Max(2, initial);
        var set = new SortedSet<int> { 0, count - 1 };
        for (int i = 1; i < want - 1; i++)
            set.Add((int)Math.Round((double)i * (count - 1) / (want - 1)));
        return set.ToArray();
    }

    /// <summary>
    /// The largest absolute difference between two s-parameter matrices, entry by entry. <b>Absolute,
    /// not relative</b>: an s-parameter is already dimensionless and bounded, and a relative measure
    /// would make a deep notch (where |S| → 0 and the interpolant is doing its hardest work) demand
    /// unreachable precision while a flat pass-band demanded none.
    /// </summary>
    public static double WorstAbsDiff(Mat<Complex> a, Mat<Complex> b)
    {
        double worst = 0;
        for (int i = 0; i < a.RowCount; i++)
        for (int j = 0; j < a.ColCount; j++)
            worst = Math.Max(worst, (a[i, j] - b[i, j]).Magnitude);
        return worst;
    }

    /// <summary>
    /// Model S at <paramref name="targets"/> from the solved <paramref name="nodes"/>.
    ///
    /// <para><b>A target that coincides with a node returns that node's own matrix, bit for bit</b>
    /// — not the interpolant's value there. Both interpolants pass through their nodes, but "passes
    /// through" is a mathematical statement about exact arithmetic and this is a promise about
    /// bytes: R-adf-2 says every point of the published grid is the user's own, and a user must be
    /// able to tell a solved point from a modelled one by the fact that the solved one is exactly
    /// what the solver produced.</para>
    ///
    /// <para><b>ANT-9 leaves that untouched.</b> The resonance search adds points to the published
    /// sweep, never to this call's <paramref name="targets"/>: a found frequency is always also a
    /// NODE, so it comes back through the bit-for-bit branch above like any other solved point, and
    /// the user's own grid is modelled from exactly the nodes it always was.</para>
    ///
    /// <para><see cref="PlanarInterpolant.Aaa"/> is one global fit, made once here at
    /// <paramref name="aaaRelTol"/> and evaluated at every target; no other interpolant reads it.</para>
    /// </summary>
    public static Mat<Complex>[] Model(
        IReadOnlyList<double> nodes, IReadOnlyList<Mat<Complex>> values,
        IReadOnlyList<double> targets, PlanarInterpolant interpolant,
        double aaaRelTol = PlanarAaa.DefaultRelTol)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(targets);
        if (nodes.Count != values.Count)
            throw new ArgumentException("one value per node", nameof(values));
        if (nodes.Count == 0) throw new ArgumentException("at least one node", nameof(nodes));

        var aaa = interpolant == PlanarInterpolant.Aaa && nodes.Count > 1
            ? PlanarAaa.FitMatrices(nodes, values, aaaRelTol) : null;
        var outp = new Mat<Complex>[targets.Count];
        for (int t = 0; t < targets.Count; t++)
        {
            int exact = IndexOfNode(nodes, targets[t]);
            outp[t] = exact >= 0 ? values[exact]
                    : aaa is not null ? aaa.EvaluateMatrix(targets[t], values)
                    : PredictAt(nodes, values, targets[t], interpolant);
        }
        return outp;
    }

    /// <summary>The interpolant's own value at one frequency, node coincidence NOT short-circuited —
    /// this is what a refinement round compares a fresh solve against.</summary>
    public static Mat<Complex> PredictAt(
        IReadOnlyList<double> nodes, IReadOnlyList<Mat<Complex>> values, double at,
        PlanarInterpolant interpolant)
    {
        if (nodes.Count == 1) return values[0];
        if (interpolant == PlanarInterpolant.Aaa)
            return PlanarAaa.FitMatrices(nodes, values).EvaluateMatrix(at, values);

        int rows = values[0].RowCount, cols = values[0].ColCount;
        var result = new Mat<Complex>(rows, cols);

        // Both interpolants are per-entry over the complex plane, so the entry loop is outside.
        for (int i = 0; i < rows; i++)
        for (int j = 0; j < cols; j++)
        {
            var series = new Complex[nodes.Count];
            for (int k = 0; k < nodes.Count; k++) series[k] = values[k][i, j];
            result[i, j] = interpolant == PlanarInterpolant.Rational
                ? Barycentric(nodes, series, at)
                : Spline(nodes, series, at);
        }
        return result;
    }

    /// <summary>
    /// The interpolant's value for ONE matrix entry's series, which is all a scalar question needs.
    ///
    /// <para>ANT-9's crossing detection asks about S_pp alone, densely — a few hundred evaluations
    /// per refinement round — and going through <see cref="PredictAt"/> would build and discard the
    /// whole N x N matrix each time to read one number out of it. <b>It is the same arithmetic</b>,
    /// reached one level lower down: the search must never own a second interpolant, or the point it
    /// probes and the curve it is judged against stop being the same curve.</para>
    /// </summary>
    public static Complex PredictSeriesAt(
        IReadOnlyList<double> nodes, Complex[] series, double at, PlanarInterpolant interpolant)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(series);
        if (nodes.Count != series.Length)
            throw new ArgumentException("one value per node", nameof(series));
        if (nodes.Count == 0) throw new ArgumentException("at least one node", nameof(nodes));
        if (nodes.Count == 1) return series[0];
        if (interpolant == PlanarInterpolant.Aaa) return PlanarAaa.Fit(nodes, [series]).Evaluate(0, at);

        return interpolant == PlanarInterpolant.Rational
            ? Barycentric(nodes, series, at)
            : Spline(nodes, series, at);
    }

    /// <summary>
    /// A node's index when <paramref name="f"/> IS one of the nodes. Exact <c>==</c> on purpose:
    /// every frequency here came from the same <c>double[]</c> the caller supplied, so a node and a
    /// target that mean the same point are the same bits. A tolerance would silently declare two
    /// genuinely distinct closely-spaced sweep points identical.
    /// </summary>
    private static int IndexOfNode(IReadOnlyList<double> nodes, double f)
    {
        for (int i = 0; i < nodes.Count; i++)
            if (nodes[i] == f) return i;
        return -1;
    }

    // ── Cubic spline over the complex plane, per component ────────────────────────────────────
    //
    // NOT-A-KNOT at both ends: the first two intervals share one cubic, and so do the last two. Solved by the standard
    // tridiagonal sweep, on the real and imaginary parts independently.
    //
    // P13 — it was NATURAL (second derivative zero at both ends) until 2026-12. An S-parameter's curvature is not zero
    // where a sweep happens to stop, so the end intervals were wrong by O(h²) however smooth the answer was, and the
    // refinement loop went on halving them: a coil's 20–32 GHz sweep in 1 GHz steps solved 11 of 13 and still
    // stopped at 1.7e-3 against a tolerance of 1e-3. With this end condition it solves 9 and stops at 2.4e-4.
    // RFNetwork.Interpolate's RealImag mode is natural still; it takes and returns an SNP, which is why the arithmetic is here.

    private static Complex Spline(IReadOnlyList<double> x, Complex[] y, double at)
    {
        int n = x.Count;
        if (n == 2) return Linear(x, y, at);

        return new Complex(Spline1(x, y, at, im: false), Spline1(x, y, at, im: true));
    }

    private static double Spline1(IReadOnlyList<double> x, Complex[] y, double at, bool im)
    {
        int n = x.Count;
        var a = new double[n];
        for (int i = 0; i < n; i++) a[i] = im ? y[i].Imaginary : y[i].Real;

        var h = new double[n - 1];
        for (int i = 0; i < n - 1; i++) h[i] = x[i + 1] - x[i];

        // c[i] is half the second derivative at x[i]. Three points have one cubic condition too few, so they get the parabola.
        var c = new double[n];
        double Rhs(int i) => 3 * ((a[i + 1] - a[i]) / h[i] - (a[i] - a[i - 1]) / h[i - 1]);
        if (n == 3)
        {
            c[0] = c[1] = c[2] = Rhs(1) / (3 * (h[0] + h[1]));
        }
        else
        {
            // Not-a-knot gives c[0] = (1 + r)·c[1] − r·c[2] with r = h[0]/h[1], and its mirror at the far end; put into the
            // first and last interior rows, the system stays tridiagonal and diagonally dominant.
            double rLo = h[0] / h[1], rHi = h[n - 2] / h[n - 3];
            var mu = new double[n];
            for (int i = 1; i < n - 1; i++)
            {
                double below = h[i - 1], diagonal = 2 * (h[i - 1] + h[i]), above = h[i];
                if (i == 1)     { diagonal += h[0] * (1 + rLo);     above -= h[0] * rLo;     below = 0; }
                if (i == n - 2) { diagonal += h[n - 2] * (1 + rHi); below -= h[n - 2] * rHi; above = 0; }
                double pivot = diagonal - below * mu[i - 1];
                mu[i] = above / pivot;
                c[i]  = (Rhs(i) - below * c[i - 1]) / pivot;
            }
            for (int i = n - 3; i >= 1; i--) c[i] -= mu[i] * c[i + 1];
            c[0]     = (1 + rLo) * c[1] - rLo * c[2];
            c[n - 1] = (1 + rHi) * c[n - 2] - rHi * c[n - 3];
        }

        int seg = Segment(x, at);
        double dx = at - x[seg];
        double b = (a[seg + 1] - a[seg]) / h[seg] - h[seg] * (c[seg + 1] + 2 * c[seg]) / 3;
        double d = (c[seg + 1] - c[seg]) / (3 * h[seg]);
        return a[seg] + b * dx + c[seg] * dx * dx + d * dx * dx * dx;
    }

    private static Complex Linear(IReadOnlyList<double> x, Complex[] y, double at)
    {
        int s = Segment(x, at);
        double t = (at - x[s]) / (x[s + 1] - x[s]);
        return y[s] + t * (y[s + 1] - y[s]);
    }

    private static int Segment(IReadOnlyList<double> x, double at)
    {
        int n = x.Count;
        if (at <= x[0]) return 0;
        if (at >= x[n - 1]) return n - 2;
        int lo = 0, hi = n - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) / 2;
            if (x[mid] <= at) lo = mid; else hi = mid;
        }
        return lo;
    }

    // ── Floater-Hormann barycentric rational ──────────────────────────────────────────────────
    //
    // Rational interpolation without solving for poles: the weights depend only on the NODE
    // POSITIONS, so the interpolant is a ratio of two sums over the data. Blending degree d = 3
    // (clamped to n-1) is the usual choice — it is pole-free on the real line for any node
    // distribution, which an ordinary Padé-style rational fit is not, and that guarantee is why
    // this shape is safe to evaluate blind inside a refinement loop.

    private static Complex Barycentric(IReadOnlyList<double> x, Complex[] y, double at)
    {
        int n = x.Count;
        int d = Math.Min(3, n - 1);

        var w = new double[n];
        for (int k = 0; k < n; k++)
        {
            double sum = 0;
            for (int i = Math.Max(0, k - d); i <= Math.Min(k, n - 1 - d); i++)
            {
                double prod = 1;
                for (int j = i; j <= i + d; j++)
                    if (j != k) prod /= x[k] - x[j];
                sum += Math.Abs(prod);
            }
            w[k] = ((k & 1) == 0 ? 1 : -1) * sum;
        }

        Complex num = Complex.Zero;
        double den = 0;
        for (int k = 0; k < n; k++)
        {
            double dx = at - x[k];
            if (dx == 0) return y[k];
            double t = w[k] / dx;
            num += t * y[k];
            den += t;
        }
        return num / den;
    }
}
