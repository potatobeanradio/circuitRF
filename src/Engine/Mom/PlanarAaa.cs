// Vector-valued AAA: ONE barycentric rational shared by every S entry.
//
// The method is the adaptive Antoulas–Anderson algorithm (Nakatsukasa, Sète, Trefethen 2018,
// https://doi.org/10.1137/16M1106122) in its set-valued form (Lietaert et al. 2021,
// https://doi.org/10.1093/imanum/draa098): one set of support points and one set of weights for all
// entries, so a pole every entry shares is paid for once.
//
//   r_e(x) = Σ_j w_j f_ej / (x − z_j)  /  Σ_j w_j / (x − z_j)
//
// The weights are the smallest right singular vector of the stacked Loewner matrix (NumFlat's
// complex SVD, no new package). EVALUATION needs no pole extraction, which keeps faith with the reason
// vector fitting was declined: there is no general complex eigensolver anywhere in this file.
//
// This file is pure: no solve, no kernel, no clock.

using System.Numerics;
using NumFlat;

namespace CircuitRF.Engine.Mom;

/// <summary>
/// A fitted vector-valued AAA model of a set of complex series over frequency.
///
/// <para><b>Stopping.</b> Support points are added greedily at the node of largest residual (max over
/// entries) until every residual is ≤ <c>relTol</c>·max|F|, or the degree reaches the cap
/// ⌊(nodes − 1)/2⌋, which keeps at least as many least-squares rows per entry as there are free
/// weights.</para>
///
/// <para><b>Froissart cleanup.</b> A support point whose weight is tiny carries a pole–zero pair right
/// beside it. Its residue is estimated from the weights alone (first order in w_j, see
/// <see cref="DoubletResidue"/>); a support point whose residue is below <see cref="DoubletTol"/>·max|F|
/// is removed and the weights are refitted by the same SVD with that node as a least-squares row
/// instead. Both halves are used: the weights LOCATE the doublet, the refit REMOVES it.</para>
///
/// <para><b>Behaviour.</b> Deterministic (the same nodes in the same order give the same bits). A
/// support point returns its own value exactly; any other node is interpolated only to the fit
/// tolerance, which is why <see cref="PlanarAdaptiveSweep.Model"/> short-circuits node coincidence.</para>
/// </summary>
public sealed class PlanarAaa
{
    /// <summary>Default relative fit tolerance when the caller has no error target of its own.</summary>
    public const double DefaultRelTol = 1e-12;

    /// <summary>Relative residue below which a support point's pole–zero pair is a Froissart doublet.</summary>
    public const double DoubletTol = 1e-12;

    private readonly double _c, _h;          // f → x = (f − c)/h maps the node span onto [−1, 1]
    private readonly double[] _zHz;          // support points, Hz (exact-coincidence test)
    private readonly double[] _z;            // support points, mapped
    private readonly Complex[] _w;           // barycentric weights
    private readonly Complex[][] _f;         // [entry][support]

    private PlanarAaa(double c, double h, double[] zHz, Complex[] w, Complex[][] f, double maxResidual,
                      double[] removed)
    {
        _c = c; _h = h; _zHz = zHz; _w = w; _f = f;
        _z = zHz.Select(v => (v - c) / h).ToArray();
        MaxResidual = maxResidual;
        RemovedDoublets = removed;
    }

    /// <summary>Degree of the rational (support points − 1).</summary>
    public int Degree => _zHz.Length - 1;

    /// <summary>The support points, Hz, in the order they were chosen.</summary>
    public IReadOnlyList<double> Support => _zHz;

    /// <summary>The weights, in <see cref="Support"/> order.</summary>
    public IReadOnlyList<Complex> Weights => _w;

    /// <summary>Number of fitted series.</summary>
    public int EntryCount => _f.Length;

    /// <summary>Largest |residual| at the fitted nodes after the final weights (absolute).</summary>
    public double MaxResidual { get; }

    /// <summary>Support points (Hz) the Froissart cleanup removed.</summary>
    public IReadOnlyList<double> RemovedDoublets { get; }

    /// <summary>
    /// Fit <paramref name="series"/>[entry][node] over <paramref name="nodes"/> (any order, distinct).
    /// </summary>
    public static PlanarAaa Fit(
        IReadOnlyList<double> nodes, IReadOnlyList<Complex[]> series,
        double relTol = DefaultRelTol, int maxDegree = int.MaxValue, bool cleanup = true)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(series);
        int n = nodes.Count, E = series.Count;
        if (n == 0) throw new ArgumentException("at least one node", nameof(nodes));
        if (E == 0) throw new ArgumentException("at least one series", nameof(series));
        foreach (var s in series)
            if (s.Length != n) throw new ArgumentException("one value per node", nameof(series));

        double lo = nodes.Min(), hi = nodes.Max();
        double c = 0.5 * (lo + hi), h = hi > lo ? 0.5 * (hi - lo) : 1.0;
        var x = nodes.Select(v => (v - c) / h).ToArray();

        double scale = 0;
        foreach (var s in series) foreach (var v in s) scale = Math.Max(scale, v.Magnitude);
        double tol = relTol * scale;
        int mMax = Math.Max(1, Math.Min(maxDegree, (n - 1) / 2) + 1);

        // Residual model before any support point: the mean of each series.
        var r = new Complex[E][];
        for (int e = 0; e < E; e++)
        {
            Complex mean = Complex.Zero;
            for (int k = 0; k < n; k++) mean += series[e][k];
            mean /= n;
            r[e] = Enumerable.Repeat(mean, n).ToArray();
        }

        var support = new List<int>();
        var isSupport = new bool[n];
        Complex[] w = [];
        while (true)
        {
            int worstK = -1;
            double worst = -1;
            for (int k = 0; k < n; k++)
            {
                if (isSupport[k]) continue;
                double err = 0;
                for (int e = 0; e < E; e++) err = Math.Max(err, (series[e][k] - r[e][k]).Magnitude);
                if (err > worst) { worst = err; worstK = k; }
            }
            if (worstK < 0) break;                                    // every node is a support point
            if (support.Count > 0 && (worst <= tol || support.Count >= mMax)) break;

            support.Add(worstK);
            isSupport[worstK] = true;
            w = SolveWeights(x, series, support, isSupport);
            Evaluate(x, series, support, w, isSupport, r);
        }

        var removed = new List<double>();
        if (cleanup) w = RemoveDoublets(nodes, x, series, support, isSupport, w, scale, removed);
        Evaluate(x, series, support, w, isSupport, r);

        double maxRes = 0;
        for (int k = 0; k < n; k++)
        {
            if (isSupport[k]) continue;
            for (int e = 0; e < E; e++) maxRes = Math.Max(maxRes, (series[e][k] - r[e][k]).Magnitude);
        }

        var zHz = support.Select(k => nodes[k]).ToArray();
        var f = new Complex[E][];
        for (int e = 0; e < E; e++) f[e] = support.Select(k => series[e][k]).ToArray();
        return new PlanarAaa(c, h, zHz, w, f, maxRes, removed.ToArray());
    }

    /// <summary>
    /// The cleanup pass alone, from given support points and weights: the hook the Froissart test
    /// injects a doublet through. <see cref="Fit"/> runs the same <see cref="RemoveDoublets"/> after
    /// its greedy loop.
    /// </summary>
    internal static PlanarAaa Cleanup(
        IReadOnlyList<double> nodes, IReadOnlyList<Complex[]> series, IReadOnlyList<int> support0,
        Complex[] w0)
    {
        int n = nodes.Count;
        double lo = nodes.Min(), hi = nodes.Max();
        double c = 0.5 * (lo + hi), h = hi > lo ? 0.5 * (hi - lo) : 1.0;
        var x = nodes.Select(v => (v - c) / h).ToArray();
        double scale = 0;
        foreach (var s in series) foreach (var v in s) scale = Math.Max(scale, v.Magnitude);

        var support = support0.ToList();
        var isSupport = new bool[n];
        foreach (int k in support) isSupport[k] = true;
        var removed = new List<double>();
        var w = RemoveDoublets(nodes, x, series, support, isSupport, w0, scale, removed);
        var zHz = support.Select(k => nodes[k]).ToArray();
        var f = series.Select(s => support.Select(k => s[k]).ToArray()).ToArray();
        return new PlanarAaa(c, h, zHz, w, f, double.NaN, removed.ToArray());
    }

    /// <summary>The model's value for one entry at <paramref name="fHz"/>.</summary>
    public Complex Evaluate(int entry, double fHz)
    {
        for (int j = 0; j < _zHz.Length; j++)
            if (_zHz[j] == fHz) return _f[entry][j];
        double x = (fHz - _c) / _h;
        Complex num = Complex.Zero, den = Complex.Zero;
        for (int j = 0; j < _z.Length; j++)
        {
            var t = _w[j] / (x - _z[j]);
            num += t * _f[entry][j];
            den += t;
        }
        return num / den;
    }

    /// <summary>Every entry at <paramref name="fHz"/>, sharing the denominator.</summary>
    public Complex[] Evaluate(double fHz)
    {
        var outp = new Complex[_f.Length];
        for (int j = 0; j < _zHz.Length; j++)
            if (_zHz[j] == fHz)
            {
                for (int e = 0; e < outp.Length; e++) outp[e] = _f[e][j];
                return outp;
            }
        double x = (fHz - _c) / _h;
        Complex den = Complex.Zero;
        var t = new Complex[_z.Length];
        for (int j = 0; j < _z.Length; j++) { t[j] = _w[j] / (x - _z[j]); den += t[j]; }
        for (int e = 0; e < outp.Length; e++)
        {
            Complex num = Complex.Zero;
            for (int j = 0; j < _z.Length; j++) num += t[j] * _f[e][j];
            outp[e] = num / den;
        }
        return outp;
    }

    // ── S matrices ↔ series ──────────────────────────────────────────────────────────────────────
    //
    // By reciprocity only the entries j ≥ i are fitted. That is only TRUE when the data say so, so
    // it is checked: a set that is not exactly symmetric at every node is fitted entry by entry.

    /// <summary>Fit a set of S matrices: the upper triangle when every matrix is symmetric, else all.</summary>
    public static PlanarAaa FitMatrices(
        IReadOnlyList<double> nodes, IReadOnlyList<Mat<Complex>> values,
        double relTol = DefaultRelTol, int maxDegree = int.MaxValue, bool cleanup = true)
        => Fit(nodes, Series(values), relTol, maxDegree, cleanup);

    /// <summary>The fitted series of a matrix set, in the order <see cref="ToMatrix"/> reads them.</summary>
    public static Complex[][] Series(IReadOnlyList<Mat<Complex>> values)
    {
        var map = EntryMap(values);
        var outp = new Complex[map.Count][];
        for (int e = 0; e < map.Count; e++)
        {
            var (i, j) = map[e];
            outp[e] = values.Select(m => m[i, j]).ToArray();
        }
        return outp;
    }

    /// <summary>The model at <paramref name="fHz"/> as a matrix shaped like <paramref name="like"/>.</summary>
    public Mat<Complex> EvaluateMatrix(double fHz, IReadOnlyList<Mat<Complex>> like)
        => ToMatrix(Evaluate(fHz), like);

    /// <summary>Series values back to a matrix, mirroring the lower triangle when only j ≥ i was fitted.</summary>
    public static Mat<Complex> ToMatrix(Complex[] entries, IReadOnlyList<Mat<Complex>> like)
    {
        var map = EntryMap(like);
        int rows = like[0].RowCount, cols = like[0].ColCount;
        var m = new Mat<Complex>(rows, cols);
        for (int e = 0; e < map.Count; e++)
        {
            var (i, j) = map[e];
            m[i, j] = entries[e];
            if (i != j && map.Count < rows * cols) m[j, i] = entries[e];
        }
        return m;
    }

    private static List<(int I, int J)> EntryMap(IReadOnlyList<Mat<Complex>> values)
    {
        int rows = values[0].RowCount, cols = values[0].ColCount;
        bool symmetric = rows == cols;
        foreach (var m in values)
        {
            if (!symmetric) break;
            for (int i = 0; i < rows && symmetric; i++)
            for (int j = i + 1; j < cols; j++)
                if (m[i, j] != m[j, i]) { symmetric = false; break; }
        }
        var map = new List<(int, int)>();
        for (int i = 0; i < rows; i++)
        for (int j = symmetric ? i : 0; j < cols; j++)
            map.Add((i, j));
        return map;
    }

    /// <summary>Locate doublets from the weights, drop each one's support point, refit; until none is left.</summary>
    private static Complex[] RemoveDoublets(IReadOnlyList<double> nodes, double[] x, IReadOnlyList<Complex[]> F,
        List<int> support, bool[] isSupport, Complex[] w, double scale, List<double> removed)
    {
        while (support.Count > 1)
        {
            int bad = -1;
            for (int j = 0; j < support.Count && bad < 0; j++)
                if (DoubletResidue(x, F, support, w, j) < DoubletTol * scale) bad = j;
            if (bad < 0) break;
            removed.Add(nodes[support[bad]]);
            isSupport[support[bad]] = false;
            support.RemoveAt(bad);
            w = SolveWeights(x, F, support, isSupport);
        }
        return w;
    }

    // ── the arithmetic ─────────────────────────────────────────────────────────────────────────

    /// <summary>Smallest right singular vector of the stacked Loewner matrix over the non-support nodes.</summary>
    private static Complex[] SolveWeights(double[] x, IReadOnlyList<Complex[]> F, List<int> support, bool[] isSupport)
    {
        int m = support.Count;
        if (m == 1) return [Complex.One];
        int n = x.Length, E = F.Count;
        int rest = n - m;
        int rows = Math.Max(rest * E, m);                 // zero rows pad a short system to square
        var L = new Mat<Complex>(rows, m);
        int row = 0;
        for (int e = 0; e < E; e++)
        for (int k = 0; k < n; k++)
        {
            if (isSupport[k]) continue;
            for (int j = 0; j < m; j++)
            {
                int s = support[j];
                L[row, j] = (F[e][k] - F[e][s]) / (x[k] - x[s]);
            }
            row++;
        }
        var svd = L.Svd();
        var w = new Complex[m];
        for (int j = 0; j < m; j++) w[j] = Complex.Conjugate(svd.VT[m - 1, j]);
        return w;
    }

    /// <summary>The rational at every non-support node, into <paramref name="r"/>.</summary>
    private static void Evaluate(double[] x, IReadOnlyList<Complex[]> F, List<int> support, Complex[] w,
                                 bool[] isSupport, Complex[][] r)
    {
        int n = x.Length;
        var t = new Complex[support.Count];
        for (int k = 0; k < n; k++)
        {
            if (isSupport[k])
            {
                for (int e = 0; e < F.Count; e++) r[e][k] = F[e][k];
                continue;
            }
            Complex den = Complex.Zero;
            for (int j = 0; j < support.Count; j++) { t[j] = w[j] / (x[k] - x[support[j]]); den += t[j]; }
            for (int e = 0; e < F.Count; e++)
            {
                Complex num = Complex.Zero;
                for (int j = 0; j < support.Count; j++) num += t[j] * F[e][support[j]];
                r[e][k] = num / den;
            }
        }
    }

    /// <summary>
    /// The residue of the pole beside support point <paramref name="j"/>, to first order in w_j.
    ///
    /// <para>Near z_j the denominator is w_j/(x − z_j) + D_r(z_j), with D_r the sum over the other
    /// support points, so it vanishes at p ≈ z_j − w_j/D_r. The residue there is
    /// w_j·(f_j − N_r/D_r)/D_r per entry. A genuine resonance has a residue of the order of its
    /// bandwidth; a Froissart doublet has one at round-off. Max over entries: a pole that matters to
    /// ANY entry is kept.</para>
    /// </summary>
    private static double DoubletResidue(double[] x, IReadOnlyList<Complex[]> F, List<int> support, Complex[] w, int j)
    {
        double zj = x[support[j]];
        Complex dr = Complex.Zero;
        for (int k = 0; k < support.Count; k++)
            if (k != j) dr += w[k] / (zj - x[support[k]]);
        if (dr == Complex.Zero) return double.PositiveInfinity;
        double worst = 0;
        for (int e = 0; e < F.Count; e++)
        {
            Complex nr = Complex.Zero;
            for (int k = 0; k < support.Count; k++)
                if (k != j) nr += w[k] * F[e][support[k]] / (zj - x[support[k]]);
            worst = Math.Max(worst, (w[j] * (F[e][support[j]] - nr / dr) / dr).Magnitude);
        }
        return worst;
    }
}
