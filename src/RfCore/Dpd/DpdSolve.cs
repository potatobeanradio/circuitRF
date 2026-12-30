// ================================================================
//  DpdSolve.cs  —  least squares and Tikhonov (ridge) for Φ c ≈ d
//
//    c = argmin ‖Φc − d‖² + λ‖D c‖²,   D = diag(column norms of Φ)
//
//  The columns are scaled to unit norm first (Φs = Φ D⁻¹), so λ is a
//  fraction of the unit column energy and the same λ means the same
//  thing for every model order. Then:
//    1. complex Householder QR of Φs (N x P): Φs = Q R, b = Qᴴ d;
//    2. λ = 0 (plain LS): back substitution R z = b;
//    3. λ > 0: SVD of the small R = U S Vᴴ, z = V diag(s/(s²+λ)) Uᴴ b;
//    4. λ auto: generalized cross-validation [Golub, Heath & Wahba,
//       Technometrics 21(2), 1979, doi:10.1080/00401706.1979.10489751]
//         GCV(λ) = ‖r_λ‖² / (N − Σ s²/(s²+λ))²,
//         ‖r_λ‖² = ‖d‖² − ‖b‖² + Σ (λ/(s²+λ))² |(Uᴴb)_i|²,
//       minimised over a log grid of λ/s_max²;
//    5. c = D⁻¹ z.
//  cond(Φs) = s_max / s_min of the column-scaled matrix is logged with ‖c‖.
//
//  Adaptive solvers (sample by sample over the training rows, on the same
//  unit-norm columns) [Haykin, Adaptive Filter Theory, 5th ed., 2014]:
//    RLS : for ŷ = φᵀc, e = d − φᵀc, c += P φ* e / (β + φᵀ P φ*), P = (P − P φ* φᵀ P / (β + φᵀ P φ*)) / β,
//          P₀ = I/δ, forgetting β (1 = growing window, the LS answer as δ → 0);
//    NLMS: c += μ φ* e / (ε + ‖φ‖²), repeated over Epochs passes.
//  Term selection (pruning) on the unit-norm columns:
//    OMP  : greedy, the column most correlated with the residual joins, residual
//           re-projected on all chosen columns (orthogonal matching pursuit)
//           [Reina-Tosina et al., IEEE Trans. MTT 63(2), 2015, doi:10.1109/TMTT.2014.2387852];
//    LASSO: min ½‖d − Φc‖² + α Σ|c_j| by cyclic coordinate descent on the Gram matrix with the
//           complex soft threshold c ← ρ·max(0, 1 − α/|ρ|) [Tibshirani, J. R. Stat. Soc. B 58(1), 1996];
//           α set by bisection for the requested term count; the identity term is never penalised.
//  Both return the kept term indices; the caller refits them with LS.
// ================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using NumFlat;

namespace RfCore.Dpd
{
    public enum DpdSolver { Ls, Ridge, Rls, Lms }

    public sealed record DpdSolveOptions
    {
        public DpdSolver Solver { get; init; } = DpdSolver.Ls;
        /// <summary>Ridge λ relative to unit column energy; NaN = auto (GCV).</summary>
        public double Lambda { get; init; } = double.NaN;
        /// <summary>RLS forgetting factor β (0 &lt; β ≤ 1).</summary>
        public double Forgetting { get; init; } = 1.0;
        /// <summary>RLS initial P = I/δ (on unit-norm columns); δ acts as a ridge term, 1e-6 floors the fit near -84 dB NMSE.</summary>
        public double RlsDelta { get; init; } = 1e-12;
        /// <summary>NLMS step μ (0 &lt; μ &lt; 2).</summary>
        public double LmsStep { get; init; } = 0.5;
        /// <summary>NLMS passes over the training rows.</summary>
        public int Epochs { get; init; } = 5;
    }

    /// <summary>The kept term indices (ascending) and the fit NMSE after each term joined (OMP) or at the final α (LASSO).</summary>
    public sealed record DpdSelection(int[] Keep, int[] Order, double[] NmsePathDb);

    public sealed record DpdSolveResult(Complex[] Coeffs, double Lambda, double CondPhi, double CoeffNorm, double FitNmseDb);

    public static class DpdSolve
    {
        /// <summary>Solves Φ c ≈ d for the columns <paramref name="cols"/> (each of the length of <paramref name="d"/>).</summary>
        public static DpdSolveResult Solve(Complex[][] cols, ReadOnlySpan<Complex> d, DpdSolveOptions? options = null)
        {
            options ??= new DpdSolveOptions();
            int p = cols.Length, n = d.Length;
            if (p == 0) throw new ArgumentException("the model has no terms");
            if (n < p) throw new ArgumentException($"{n} training samples cannot fit {p} coefficients");

            // working copies, unit-norm columns
            var a = new Complex[p][];
            var scale = new double[p];
            for (int j = 0; j < p; j++)
            {
                if (cols[j].Length != n) throw new ArgumentException("every basis column must have the length of the target");
                double s = 0;
                foreach (var v in cols[j]) s += v.Real * v.Real + v.Imaginary * v.Imaginary;
                s = Math.Sqrt(s);
                scale[j] = s > 0 ? s : 1;
                var c = new Complex[n];
                for (int i = 0; i < n; i++) c[i] = cols[j][i] / scale[j];
                a[j] = c;
            }
            var b = d.ToArray();
            double dd = 0;
            foreach (var v in b) dd += v.Real * v.Real + v.Imaginary * v.Imaginary;

            if (options.Solver is DpdSolver.Rls or DpdSolver.Lms)
            {
                var za = options.Solver == DpdSolver.Rls ? Rls(a, b, options) : Lms(a, b, options);
                var ca = new Complex[p];
                for (int j = 0; j < p; j++) ca[j] = za[j] / scale[j];
                return Finish(cols, d, ca, 0, double.NaN, dd);
            }

            var r = HouseholderQr(a, b);                 // r: P x P upper triangular; b[0..P) = Qᴴ d
            var (coeffs, lambda, cond, _) = FromTriangle(r, b, scale, dd, n, options);
            return Finish(cols, d, coeffs, lambda, cond, dd);
        }

        /// <summary>
        /// The same fit from rows made a block at a time, for a basis whose columns together would take gigabytes. Each block is reduced to its
        /// own triangle, and one more QR of the triangles gives the R of the whole: the blocks run in parallel and the answer does not depend on
        /// how many at once. RLS and LMS read the samples in order and take the columns whole.
        /// </summary>
        /// <param name="rows">The P basis columns over <c>count</c> samples from <c>start</c>.</param>
        public static DpdSolveResult SolveRows(int p, Func<int, int, Complex[][]> rows, Complex[] d, DpdSolveOptions? options = null)
        {
            options ??= new DpdSolveOptions();
            int n = d.Length, block = Math.Max(8192, 8 * p);
            if (options.Solver is DpdSolver.Rls or DpdSolver.Lms || n < 2 * block) return Solve(rows(0, n), d, options);

            int blocks = n / block;
            var triangles = new Complex[blocks][,];
            var stacked = new Complex[blocks * p];
            Parallel.For(0, blocks, k =>
            {
                int start = k * block, count = k == blocks - 1 ? n - start : block;
                var b = d.AsSpan(start, count).ToArray();
                triangles[k] = HouseholderQr(rows(start, count), b, false);
                b.AsSpan(0, p).CopyTo(stacked.AsSpan(k * p));
            });
            var all = new Complex[p][];
            var scale = new double[p];
            for (int j = 0; j < p; j++)
            {
                var c = all[j] = new Complex[blocks * p];
                for (int k = 0; k < blocks; k++)
                    for (int i = 0; i <= j; i++) c[k * p + i] = triangles[k][i, j];
                double norm = Math.Sqrt(c.Sum(v => v.Real * v.Real + v.Imaginary * v.Imaginary));   // the whole column's: Q keeps it
                scale[j] = norm > 0 ? norm : 1;
                for (int i = 0; i < c.Length; i++) c[i] /= scale[j];
            }
            double dd = d.Sum(v => v.Real * v.Real + v.Imaginary * v.Imaginary);
            var (coeffs, lambda, cond, left) = FromTriangle(HouseholderQr(all, stacked), stacked, scale, dd, n, options);
            return new DpdSolveResult(coeffs, lambda, cond, Math.Sqrt(coeffs.Sum(v => v.Real * v.Real + v.Imaginary * v.Imaginary)),
                                      10 * Math.Log10(Math.Max(left, 1e-300) / Math.Max(dd, 1e-300)));
        }

        /// <summary>The coefficients from R and Qᴴd (the first P of <paramref name="b"/>), and the squared error they leave.</summary>
        private static (Complex[] Coeffs, double Lambda, double Cond, double Left) FromTriangle(Complex[,] r, Complex[] b, double[] scale, double dd,
                                                                                                 int n, DpdSolveOptions options)
        {
            int p = scale.Length;
            // SVD of R: condition number and the ridge filter
            var rm = new Mat<Complex>(p, p);
            for (int i = 0; i < p; i++)
                for (int j = i; j < p; j++) rm[i, j] = r[i, j];
            var svd = rm.Svd();
            var sv = new double[p];
            for (int i = 0; i < p; i++) sv[i] = svd.S[i];
            double smax = sv[0], smin = sv[p - 1];
            double cond = smin > 0 ? smax / smin : double.PositiveInfinity;

            var z = new Complex[p];
            double lambda = 0;
            if (options.Solver == DpdSolver.Ls)
            {
                for (int i = p - 1; i >= 0; i--)
                {
                    Complex acc = b[i];
                    for (int j = i + 1; j < p; j++) acc -= r[i, j] * z[j];
                    z[i] = r[i, i] == Complex.Zero ? Complex.Zero : acc / r[i, i];
                }
            }
            else
            {
                // β = Uᴴ b
                var beta = new Complex[p];
                for (int i = 0; i < p; i++)
                {
                    Complex acc = Complex.Zero;
                    for (int k = 0; k < p; k++) acc += Complex.Conjugate(svd.U[k, i]) * b[k];
                    beta[i] = acc;
                }
                double bb = 0;
                for (int i = 0; i < p; i++) bb += b[i].Real * b[i].Real + b[i].Imaginary * b[i].Imaginary;
                double outside = Math.Max(0, dd - bb);
                lambda = double.IsNaN(options.Lambda) ? Gcv(sv, beta, outside, n) : options.Lambda;
                // z = V diag(s/(s²+λ)) β ;  V = VTᴴ
                var w = new Complex[p];
                for (int i = 0; i < p; i++) w[i] = sv[i] > 0 ? beta[i] * (sv[i] / (sv[i] * sv[i] + lambda)) : Complex.Zero;
                for (int j = 0; j < p; j++)
                {
                    Complex acc = Complex.Zero;
                    for (int i = 0; i < p; i++) acc += Complex.Conjugate(svd.VT[i, j]) * w[i];
                    z[j] = acc;
                }
            }

            var coeffs = new Complex[p];
            for (int j = 0; j < p; j++) coeffs[j] = z[j] / scale[j];
            double left = dd;
            for (int i = 0; i < p; i++)
            {
                Complex e = b[i];
                for (int j = i; j < p; j++) e -= r[i, j] * z[j];
                left += e.Real * e.Real + e.Imaginary * e.Imaginary - b[i].Real * b[i].Real - b[i].Imaginary * b[i].Imaginary;
            }
            return (coeffs, lambda, cond, left);
        }

        private static DpdSolveResult Finish(Complex[][] cols, ReadOnlySpan<Complex> d, Complex[] coeffs, double lambda, double cond, double dd)
        {
            int p = cols.Length, n = d.Length;
            double norm = 0;
            for (int j = 0; j < p; j++) norm += coeffs[j].Real * coeffs[j].Real + coeffs[j].Imaginary * coeffs[j].Imaginary;
            // fit residual on the original columns
            double err = 0;
            for (int i = 0; i < n; i++)
            {
                Complex acc = Complex.Zero;
                for (int j = 0; j < p; j++) acc += cols[j][i] * coeffs[j];
                var e = d[i] - acc;
                err += e.Real * e.Real + e.Imaginary * e.Imaginary;
            }
            double nmse = 10 * Math.Log10(Math.Max(err, 1e-300) / Math.Max(dd, 1e-300));
            return new DpdSolveResult(coeffs, lambda, cond, Math.Sqrt(norm), nmse);
        }

        private static Complex[] Rls(Complex[][] a, Complex[] d, DpdSolveOptions o)
        {
            int p = a.Length, n = d.Length;
            double beta = Math.Clamp(o.Forgetting, 1e-6, 1.0);
            var P = new Complex[p, p];
            for (int i = 0; i < p; i++) P[i, i] = 1.0 / Math.Max(o.RlsDelta, 1e-300);
            var c = new Complex[p];
            var phi = new Complex[p];
            var g = new Complex[p];         // P φ*
            var h = new Complex[p];         // φᵀ P
            for (int r = 0; r < n; r++)
            {
                for (int j = 0; j < p; j++) phi[j] = a[j][r];
                Complex yhat = Complex.Zero;
                for (int j = 0; j < p; j++) yhat += phi[j] * c[j];
                var e = d[r] - yhat;
                Complex den = beta;
                for (int i = 0; i < p; i++)
                {
                    Complex gi = Complex.Zero, hi = Complex.Zero;
                    for (int j = 0; j < p; j++) { gi += P[i, j] * Complex.Conjugate(phi[j]); hi += phi[j] * P[j, i]; }
                    g[i] = gi; h[i] = hi;
                }
                for (int j = 0; j < p; j++) den += phi[j] * g[j];
                for (int i = 0; i < p; i++) c[i] += g[i] * e / den;
                for (int i = 0; i < p; i++)
                {
                    var gi = g[i] / den;
                    for (int j = 0; j < p; j++) P[i, j] = (P[i, j] - gi * h[j]) / beta;
                }
            }
            return c;
        }

        private static Complex[] Lms(Complex[][] a, Complex[] d, DpdSolveOptions o)
        {
            int p = a.Length, n = d.Length;
            var c = new Complex[p];
            var phi = new Complex[p];
            for (int ep = 0; ep < Math.Max(1, o.Epochs); ep++)
                for (int r = 0; r < n; r++)
                {
                    double nn = 1e-12;
                    Complex yhat = Complex.Zero;
                    for (int j = 0; j < p; j++) { phi[j] = a[j][r]; yhat += phi[j] * c[j]; nn += phi[j].Real * phi[j].Real + phi[j].Imaginary * phi[j].Imaginary; }
                    var k = o.LmsStep * (d[r] - yhat) / nn;
                    for (int j = 0; j < p; j++) c[j] += k * Complex.Conjugate(phi[j]);
                }
            return c;
        }

        /// <summary>Orthogonal matching pursuit: up to <paramref name="maxTerms"/> columns of <paramref name="cols"/>, starting
        /// with <paramref name="forced"/> (the identity term) when ≥ 0; stops early when a new term improves the fit NMSE by
        /// less than <paramref name="minGainDb"/>.</summary>
        public static DpdSelection Omp(Complex[][] cols, ReadOnlySpan<Complex> d, int maxTerms, int forced = -1, double minGainDb = 0)
        {
            int p = cols.Length, n = d.Length;
            maxTerms = Math.Clamp(maxTerms, 1, p);
            var a = Unit(cols, out _);
            var r = d.ToArray();
            double dd = 0; foreach (var v in r) dd += v.Real * v.Real + v.Imaginary * v.Imaginary;
            var q = new List<Complex[]>();
            var order = new List<int>();
            var path = new List<double>();
            var used = new bool[p];
            double prevDb = 0;
            while (order.Count < maxTerms)
            {
                int pick = -1;
                if (order.Count == 0 && forced >= 0) pick = forced;
                else
                {
                    double best = -1;
                    var corr = new double[p];
                    Parallel.For(0, p, j =>
                    {
                        if (used[j]) { corr[j] = -1; return; }
                        Complex acc = Complex.Zero; var cj = a[j];
                        for (int i = 0; i < n; i++) acc += Complex.Conjugate(cj[i]) * r[i];
                        corr[j] = acc.Magnitude;
                    });
                    for (int j = 0; j < p; j++) if (corr[j] > best) { best = corr[j]; pick = j; }
                }
                if (pick < 0) break;
                // Gram-Schmidt the new column against the chosen ones (twice, for stability)
                var w = (Complex[])a[pick].Clone();
                for (int pass = 0; pass < 2; pass++)
                    foreach (var qk in q)
                    {
                        Complex dot = Complex.Zero;
                        for (int i = 0; i < n; i++) dot += Complex.Conjugate(qk[i]) * w[i];
                        for (int i = 0; i < n; i++) w[i] -= dot * qk[i];
                    }
                double wn = 0; foreach (var v in w) wn += v.Real * v.Real + v.Imaginary * v.Imaginary;
                used[pick] = true;
                if (wn < 1e-24) continue;                       // linearly dependent: skip it
                wn = Math.Sqrt(wn);
                for (int i = 0; i < n; i++) w[i] /= wn;
                Complex pr = Complex.Zero;
                for (int i = 0; i < n; i++) pr += Complex.Conjugate(w[i]) * r[i];
                for (int i = 0; i < n; i++) r[i] -= pr * w[i];
                q.Add(w);
                double err = 0; foreach (var v in r) err += v.Real * v.Real + v.Imaginary * v.Imaginary;
                double db = 10 * Math.Log10(Math.Max(err, 1e-300) / Math.Max(dd, 1e-300));
                if (order.Count > (forced >= 0 ? 1 : 0) && prevDb - db < minGainDb) { break; }
                order.Add(pick); path.Add(db); prevDb = db;
            }
            var keep = order.ToArray(); Array.Sort(keep);
            return new DpdSelection(keep, [.. order], [.. path]);
        }

        /// <summary>LASSO term selection: the α whose solution keeps about <paramref name="targetTerms"/> non-zero coefficients
        /// (bisection on log α); <paramref name="forced"/> (≥ 0) is never penalised.</summary>
        public static DpdSelection Lasso(Complex[][] cols, ReadOnlySpan<Complex> d, int targetTerms, int forced = -1)
        {
            int p = cols.Length, n = d.Length;
            targetTerms = Math.Clamp(targetTerms, 1, p);
            var a = Unit(cols, out _);
            var gram = new Complex[p, p];
            var b = new Complex[p];
            var dl = d.ToArray();
            Parallel.For(0, p, i =>
            {
                var ci = a[i];
                Complex bi = Complex.Zero;
                for (int t = 0; t < n; t++) bi += Complex.Conjugate(ci[t]) * dl[t];
                b[i] = bi;
                for (int j = i; j < p; j++)
                {
                    Complex acc = Complex.Zero; var cj = a[j];
                    for (int t = 0; t < n; t++) acc += Complex.Conjugate(ci[t]) * cj[t];
                    gram[i, j] = acc;
                }
            });
            for (int i = 0; i < p; i++) for (int j = 0; j < i; j++) gram[i, j] = Complex.Conjugate(gram[j, i]);
            double amax = 0; for (int j = 0; j < p; j++) amax = Math.Max(amax, b[j].Magnitude);

            Complex[] Cd(double alpha, Complex[] start)
            {
                var c = (Complex[])start.Clone();
                for (int sweep = 0; sweep < 400; sweep++)
                {
                    double change = 0, size = 1e-300;
                    for (int j = 0; j < p; j++)
                    {
                        Complex rho = b[j];
                        for (int k = 0; k < p; k++) if (k != j) rho -= gram[j, k] * c[k];
                        rho /= gram[j, j].Real;
                        var nc = j == forced ? rho : rho.Magnitude <= alpha ? Complex.Zero : rho * (1 - alpha / rho.Magnitude);
                        change = Math.Max(change, (nc - c[j]).Magnitude);
                        size = Math.Max(size, nc.Magnitude);
                        c[j] = nc;
                    }
                    if (change < 1e-9 * size) break;
                }
                return c;
            }
            int Count(Complex[] c) { int k = 0; foreach (var v in c) if (v != Complex.Zero) k++; return k; }

            // bisection on log α for the smallest support of at least targetTerms non-zeros (then the largest targetTerms kept)
            double lo = Math.Log(amax * 1e-8), hi = Math.Log(amax);
            Complex[] bestC = Cd(Math.Exp(lo), new Complex[p]);
            int bestK = Count(bestC);
            var warm = bestC;
            for (int it = 0; it < 40; it++)
            {
                double mid = 0.5 * (lo + hi);
                var c = Cd(Math.Exp(mid), warm);
                int k = Count(c);
                if (k >= targetTerms) { lo = mid; warm = c; if (k <= bestK) { bestK = k; bestC = c; } }
                else hi = mid;
                if (bestK == targetTerms) break;
            }
            // order by coefficient size (largest first)
            var idx = new List<int>();
            for (int j = 0; j < p; j++) if (bestC[j] != Complex.Zero) idx.Add(j);
            if (forced >= 0 && !idx.Contains(forced)) idx.Add(forced);
            var order = idx.OrderByDescending(j => j == forced ? double.MaxValue : bestC[j].Magnitude).Take(targetTerms).ToArray();
            var keep = (int[])order.Clone(); Array.Sort(keep);
            // NMSE of the LS refit on the kept columns
            var sub = keep.Select(j => cols[j]).ToArray();
            var fit = Solve(sub, d);
            return new DpdSelection(keep, order, [fit.FitNmseDb]);
        }

        private static Complex[][] Unit(Complex[][] cols, out double[] scale)
        {
            int p = cols.Length;
            var a = new Complex[p][];
            var sc = new double[p];
            Parallel.For(0, p, j =>
            {
                double s = 0; foreach (var v in cols[j]) s += v.Real * v.Real + v.Imaginary * v.Imaginary;
                s = Math.Sqrt(s); sc[j] = s > 0 ? s : 1;
                var c = new Complex[cols[j].Length];
                for (int i = 0; i < c.Length; i++) c[i] = cols[j][i] / sc[j];
                a[j] = c;
            });
            scale = sc;
            return a;
        }

        private static double Gcv(double[] s, Complex[] beta, double outside, int n)
        {
            double smax2 = s[0] * s[0];
            double best = double.MaxValue, bestLam = 0;
            for (double e = -16; e <= 0.0001; e += 0.25)
            {
                double lam = smax2 * Math.Pow(10, e);
                double res = outside, dof = 0;
                for (int i = 0; i < s.Length; i++)
                {
                    double s2 = s[i] * s[i];
                    double f = lam / (s2 + lam);
                    res += f * f * (beta[i].Real * beta[i].Real + beta[i].Imaginary * beta[i].Imaginary);
                    dof += s2 / (s2 + lam);
                }
                double g = res / Math.Pow(n - dof, 2);
                if (g < best) { best = g; bestLam = lam; }
            }
            return bestLam;
        }

        /// <summary>In-place complex Householder QR of the columns <paramref name="a"/>; applies Qᴴ to <paramref name="b"/>.
        /// Returns R (P x P). Columns right of the pivot are updated in parallel, each by its own thread, so the result
        /// does not depend on the thread count.</summary>
        private static Complex[,] HouseholderQr(Complex[][] a, Complex[] b, bool parallel = true)
        {
            int p = a.Length, n = b.Length;
            var r = new Complex[p, p];
            var v = new Complex[n];
            for (int j = 0; j < p; j++)
            {
                var col = a[j];
                double norm = 0;
                for (int i = j; i < n; i++) norm += col[i].Real * col[i].Real + col[i].Imaginary * col[i].Imaginary;
                norm = Math.Sqrt(norm);
                if (norm == 0) { for (int k = j; k < p; k++) r[j, k] = a[k][j]; continue; }
                var x0 = col[j];
                var phase = x0.Magnitude > 0 ? x0 / x0.Magnitude : Complex.One;
                var alpha = -phase * norm;
                // v = x − α e1, normalised
                for (int i = j; i < n; i++) v[i] = col[i];
                v[j] -= alpha;
                double vn = 0;
                for (int i = j; i < n; i++) vn += v[i].Real * v[i].Real + v[i].Imaginary * v[i].Imaginary;
                vn = Math.Sqrt(vn);
                for (int i = j; i < n; i++) v[i] /= vn;
                r[j, j] = alpha;
                int jj = j;
                var vv = v;
                void Update(int k)
                {
                    var ck = a[k];
                    Complex dot = Complex.Zero;
                    for (int i = jj; i < n; i++) dot += Complex.Conjugate(vv[i]) * ck[i];
                    dot *= 2;
                    for (int i = jj; i < n; i++) ck[i] -= vv[i] * dot;
                    r[jj, k] = ck[jj];
                }
                if (parallel) Parallel.For(j + 1, p, Update);
                else for (int k = j + 1; k < p; k++) Update(k);
                Complex db = Complex.Zero;
                for (int i = j; i < n; i++) db += Complex.Conjugate(v[i]) * b[i];
                db *= 2;
                for (int i = j; i < n; i++) b[i] -= v[i] * db;
            }
            return r;
        }
    }
}
