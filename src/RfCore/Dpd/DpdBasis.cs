// ================================================================
//  DpdBasis.cs  —  linear-in-parameters behavioural basis (DPD and PA)
//
//  One basis serves the forward (PA) model and the inverse (DPD) model:
//  ŷ = Φ(x) c, Φ an N x P matrix whose columns are the terms below.
//
//  Generalized memory polynomial (GMP), indices from 0
//  [Morgan, Ma, Kim, Zierdt & Pastalan, IEEE Trans. Signal Process. 54(10), 2006,
//   doi:10.1109/TSP.2006.879264]:
//
//    y(n) = Σ_{k=0}^{Ka-1} Σ_{l=0}^{La-1}               a_kl  x(n-l)|x(n-l)|^k
//         + Σ_{k=1}^{Kb}   Σ_{l=0}^{Lb-1} Σ_{m=1}^{Mb}  b_klm x(n-l)|x(n-l-m)|^k   (lagging envelope)
//         + Σ_{k=1}^{Kc}   Σ_{l=0}^{Lc-1} Σ_{m=1}^{Mc}  c_klm x(n-l)|x(n-l+m)|^k   (leading envelope)
//
//  The memory polynomial (MP) is the aligned block alone, K = Ka, M = La
//  [Kim & Konstantinou, Electron. Lett. 37(23), 2001, doi:10.1049/el:20010940;
//   Ding et al., IEEE Trans. Commun. 52(1), 2004, doi:10.1109/TCOMM.2003.822188];
//  the memoryless polynomial is MP with M = 1.
//
//  Baseband Volterra series, odd orders 2p+1 <= K, memory lags 0..M-1
//  [Eun & Powers, IEEE Trans. Signal Process. 45(1), 1997, doi:10.1109/78.552219]:
//
//    y(n) = Σ_p Σ h(l1..l_{p+1}; m1..m_p) Π_{i=1}^{p+1} x(n-l_i) Π_{j=1}^{p} x*(n-m_j)
//
//  with l and m each non-decreasing (one column per distinct product). Dynamic deviation reduction
//  (DDR) keeps the products with at most R factors of non-zero lag (the dynamic order)
//  [Zhu, Pedro & Brazil, IEEE Trans. MTT 54(12), 2006, doi:10.1109/TMTT.2006.883243]; R >= K is the
//  full Volterra series, R = 0 the odd memoryless polynomial.
//  Modified Volterra and DDR (MVOLTERRA, MDDR) add the even orders 2p+2 <= K, which the published series leave out: each odd
//  product of order 2p+1 times one envelope factor |x(n-d)|, d = 0..M-1 (the phase of an odd product, so the term stays in band;
//  even-order terms in memoryless and MP models: Ding & Zhou, IEEE Trans. Veh. Technol. 53(1), 156-162, 2004,
//  doi:10.1109/TVT.2003.822001).
//  |x(n-d)| counts as one factor for the order and, when d > 0, for the dynamic order R.
//  Keep (pruning, OMP / LASSO) restricts any model to a subset of its term list.
//  Decomposed vector rotation (DVR), first-order terms [Zhu, IEEE Trans. MTT 63(2), 737-744, 2015; as restated in
//  Cao, Li & Zhu, "Magnitude-selective affine function based digital predistorter ...", eq. (1)]:
//    y(n) = Σ_{i<M} a_i x(n-i) + Σ_{k=1}^{K} Σ_{i<M} c_ki,1 ||x(n-i)| − β_k| e^{jθ(n-i)}
//                            + Σ_{k=1}^{K} Σ_{i<M} c_ki,21 ||x(n-i)| − β_k| e^{jθ(n-i)} |x(n)|,
//  θ = arg x, thresholds β_k = (k−½)/K · DvrMax, k = 1..K (zone mid-points: β_1 > 0, so no term repeats a linear tap, and β_K stays inside a compressed record; K zones over the input magnitude range; DvrMax is set from the
//  training input's peak the first time the model is fitted).
//  Conjugate (widely linear) block, any model kind, for IQ imbalance after the DPD:
//    + Σ_{k=0}^{Kq-1} Σ_{l=0}^{Lq-1} d_kl x*(n-l)|x(n-l)|^k
//  [Anttila, Händel & Valkama, IEEE Trans. MTT 58, 730-739, 2010, doi:10.1109/TMTT.2010.2041579 (joint PA + IQ modulator predistortion)].
//
//  OddOnly keeps the odd orders x|x|^k with k even (k = 0, 2, 4, …) in every block.
//  Samples outside the record are taken periodically (Periodic = true, a looping
//  record) or as zero; training rows start past the model's memory span so the
//  zero edge never enters a fit.
// ================================================================

using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;

namespace RfCore.Dpd
{
    public enum DpdModelKind { Memoryless, MemoryPolynomial, Gmp, Volterra, Ddr, Dvr, MVolterra, MDdr }

    /// <summary>One basis column: x(n-l)|x(n-l-m)|^k (m = 0 aligned, m &gt; 0 lagging, m &lt; 0 leading), or, with
    /// <see cref="Lags"/> set, the Volterra product Π x(n-Lags[i]) Π x*(n-ConjLags[j]), times |x(n-EnvTap+1)| when <see cref="EnvTap"/> is set.</summary>
    public readonly record struct DpdTerm(int K, int L, int M)
    {
        public int[]? Lags { get; init; }
        public int[]? ConjLags { get; init; }
        /// <summary>Even-order product: 1 + the lag of its envelope factor |x(n-d)|; 0 = none (odd order).</summary>
        public int EnvTap { get; init; }
        /// <summary>Conjugate (widely linear) term x*(n-l)|x(n-l-m)|^k.</summary>
        public bool Conj { get; init; }
        /// <summary>DVR term: 1 = ||x(n-l)| − β_K| e^{jθ(n-l)}, 2 = the same × |x(n)| (K = threshold index).</summary>
        public int Dvr { get; init; }
        public bool IsProduct => Lags is not null;
        /// <summary>The identity term x(n).</summary>
        public bool IsLinear => !Conj && Dvr == 0 && (IsProduct ? Lags!.Length == 1 && Lags[0] == 0 && ConjLags!.Length == 0 && EnvTap == 0 : K == 0 && L == 0 && M == 0);
        /// <summary>Nonlinear order (1 = linear).</summary>
        public int Order => IsProduct ? Lags!.Length + ConjLags!.Length + (EnvTap > 0 ? 1 : 0) : K + 1;
        public string Label => IsProduct
            ? "x(" + string.Join(",", Lags!) + ")" + (ConjLags!.Length > 0 ? " x*(" + string.Join(",", ConjLags) + ")" : "") + (EnvTap > 0 ? $" |x({EnvTap - 1})|" : "")
            : Conj ? $"conj k{K} l{L}" : Dvr > 0 ? $"dvr{(Dvr == 1 ? "1" : "21")} k{K} l{L}" : $"k{K} l{L} m{M}";
        public bool Equals(DpdTerm o) => K == o.K && L == o.L && M == o.M && Conj == o.Conj && Dvr == o.Dvr && EnvTap == o.EnvTap && Same(Lags, o.Lags) && Same(ConjLags, o.ConjLags);
        public override int GetHashCode() => HashCode.Combine(K, L, M, Conj, Dvr, EnvTap, Lags is null ? 0 : string.Join(",", Lags).GetHashCode(),
                                                              ConjLags is null ? 0 : string.Join(",", ConjLags).GetHashCode());
        private static bool Same(int[]? a, int[]? b) => a is null ? b is null : b is not null && a.AsSpan().SequenceEqual(b);
    }

    /// <summary>The orders of a linear-in-parameters model (see the file header for the equation).</summary>
    public sealed record DpdModelSpec
    {
        public DpdModelKind Kind { get; init; } = DpdModelKind.Gmp;
        public int Ka { get; init; } = 5;
        public int La { get; init; } = 3;
        public int Kb { get; init; }
        public int Lb { get; init; }
        public int Mb { get; init; }
        public int Kc { get; init; }
        public int Lc { get; init; }
        public int Mc { get; init; }
        public bool OddOnly { get; init; }
        /// <summary>DDR dynamic order: the most factors of non-zero lag in one product (Volterra / DDR and their modified forms).</summary>
        public int R { get; init; }
        /// <summary>Conjugate block x*(n-l)|x(n-l)|^k: orders k = 0..Kq-1 (0 = none).</summary>
        public int Kq { get; init; }
        /// <summary>Conjugate block memory depth (lags 0..Lq-1).</summary>
        public int Lq { get; init; }
        /// <summary>Indices into the full term list to keep (pruning); null = all terms.</summary>
        public int[]? Keep { get; init; }

        /// <summary>DVR threshold range: β_k = (k−½)/K · DvrMax; 0 = set from the first fit's input.</summary>
        public double DvrMax { get; init; }
        public static DpdModelSpec DvrModel(int k, int m, double max = 0) => new() { Kind = DpdModelKind.Dvr, Ka = k, La = m, DvrMax = max };
        /// <summary>A DVR spec with no threshold range gets the peak magnitude of <paramref name="x"/>; other specs unchanged.</summary>
        public DpdModelSpec ForInput(ReadOnlySpan<Complex> x)
        {
            if (Kind != DpdModelKind.Dvr || DvrMax > 0) return this;
            double m = 0;
            foreach (var v in x) m = Math.Max(m, v.Magnitude);
            return this with { DvrMax = m > 0 ? m : 1 };
        }
        public static DpdModelSpec Volterra(int k, int m) => new() { Kind = DpdModelKind.Volterra, Ka = k, La = m, R = k };
        public static DpdModelSpec Ddr(int k, int m, int r) => new() { Kind = DpdModelKind.Ddr, Ka = k, La = m, R = r };
        /// <summary>Volterra with the even orders up to <paramref name="k"/> as well.</summary>
        public static DpdModelSpec MVolterra(int k, int m) => new() { Kind = DpdModelKind.MVolterra, Ka = k, La = m, R = k };
        /// <summary>DDR with the even orders up to <paramref name="k"/> as well.</summary>
        public static DpdModelSpec MDdr(int k, int m, int r) => new() { Kind = DpdModelKind.MDdr, Ka = k, La = m, R = r };
        /// <summary>A model made of Volterra products (Volterra, DDR and their modified forms).</summary>
        public bool IsProductSeries => Kind is DpdModelKind.Volterra or DpdModelKind.Ddr or DpdModelKind.MVolterra or DpdModelKind.MDdr;

        public static DpdModelSpec Memoryless(int k, bool oddOnly = false) =>
            new() { Kind = DpdModelKind.Memoryless, Ka = k, La = 1, OddOnly = oddOnly };

        public static DpdModelSpec Mp(int k, int m, bool oddOnly = false) =>
            new() { Kind = DpdModelKind.MemoryPolynomial, Ka = k, La = m, OddOnly = oddOnly };

        public static DpdModelSpec Gmp(int ka, int la, int kb, int lb, int mb, int kc, int lc, int mc, bool oddOnly = false) =>
            new() { Kind = DpdModelKind.Gmp, Ka = ka, La = la, Kb = kb, Lb = lb, Mb = mb, Kc = kc, Lc = lc, Mc = mc, OddOnly = oddOnly };

        /// <summary>The reference shown with the model (UI tooltip, report).</summary>
        public string Citation => Kind switch
        {
            DpdModelKind.Memoryless => "memoryless polynomial (baseline)",
            DpdModelKind.MemoryPolynomial => "Kim & Konstantinou, Electron. Lett. 2001; Ding et al., IEEE Trans. Commun. 2004",
            DpdModelKind.Volterra => "Eun & Powers, IEEE Trans. Signal Process. 1997",
            DpdModelKind.Ddr => "Zhu, Pedro & Brazil, IEEE Trans. MTT 2006",
            DpdModelKind.MVolterra => "Eun & Powers, IEEE Trans. Signal Process. 1997; even orders: Ding & Zhou, IEEE Trans. Veh. Technol. 2004",
            DpdModelKind.MDdr => "Zhu, Pedro & Brazil, IEEE Trans. MTT 2006; even orders: Ding & Zhou, IEEE Trans. Veh. Technol. 2004",
            DpdModelKind.Dvr => "Zhu, IEEE Trans. MTT 2015 (decomposed vector rotation)",
            _ => "Morgan et al., IEEE Trans. Signal Process. 2006",
        };

        public void Validate()
        {
            if (Ka < 1 || La < 1) throw new ArgumentException("a DPD model needs Ka >= 1 and La >= 1");
            if (Kb < 0 || Lb < 0 || Mb < 0 || Kc < 0 || Lc < 0 || Mc < 0)
                throw new ArgumentException("DPD model orders cannot be negative");
            if (Kind == DpdModelKind.Memoryless && La != 1) throw new ArgumentException("a memoryless polynomial has La = 1");
            if (Kind != DpdModelKind.Gmp && (Kb > 0 || Kc > 0)) throw new ArgumentException("only the GMP has cross terms (Kb, Kc)");
            if (R < 0) throw new ArgumentException("the DDR dynamic order cannot be negative");
            if (Kq < 0 || Lq < 0 || (Kq > 0) != (Lq > 0)) throw new ArgumentException("the conjugate block needs both Kq and Lq, or neither");
        }
    }

    /// <summary>The term list of a <see cref="DpdModelSpec"/>, the matrix Φ and the model output Φc.</summary>
    public sealed class DpdBasis
    {
        public DpdModelSpec Spec { get; }
        public IReadOnlyList<DpdTerm> Terms { get; }
        /// <summary>Deepest past sample a term reads (n - MaxLag).</summary>
        public int MaxLag { get; }
        /// <summary>Furthest future sample a term reads (n + MaxLead).</summary>
        public int MaxLead { get; }
        private readonly int[] _powers;           // distinct envelope exponents k > 0

        /// <summary>Number of terms of the FULL model of <paramref name="spec"/> (before Keep), without building it.</summary>
        public static int FullCount(DpdModelSpec spec)
        {
            if (spec.IsProductSeries) { int n = spec.Kq * spec.Lq; foreach (var _ in Products(spec)) n++; return n; }
            return new DpdBasis(spec with { Keep = null }).Count;
        }

        private static IEnumerable<DpdTerm> Products(DpdModelSpec spec)
        {
            int r = spec.Kind is DpdModelKind.Volterra or DpdModelKind.MVolterra ? int.MaxValue : spec.R;
            bool even = spec.Kind is DpdModelKind.MVolterra or DpdModelKind.MDdr;
            for (int order = 1; order <= spec.Ka; order += even ? 1 : 2)
            {
                int p = (order - 1) / 2, taps = order % 2 == 0 ? spec.La : 0;      // an even order: an odd product times |x(n-d)|
                foreach (var a in Multisets(p + 1, spec.La))
                    foreach (var b in Multisets(p, spec.La))
                    {
                        int dyn = 0;
                        foreach (int l in a) if (l > 0) dyn++;
                        foreach (int l in b) if (l > 0) dyn++;
                        if (taps == 0) { if (dyn <= r) yield return new DpdTerm(order - 1, 0, 0) { Lags = a, ConjLags = b }; }
                        else
                            for (int d = 0; d < taps; d++)
                                if (dyn + (d > 0 ? 1 : 0) <= r) yield return new DpdTerm(order - 1, 0, 0) { Lags = a, ConjLags = b, EnvTap = d + 1 };
                    }
            }
        }

        /// <summary>All non-decreasing index tuples of length <paramref name="len"/> over 0..m-1.</summary>
        private static IEnumerable<int[]> Multisets(int len, int m)
        {
            var cur = new int[len];
            if (len == 0) { yield return []; yield break; }
            while (true)
            {
                yield return (int[])cur.Clone();
                int i = len - 1;
                while (i >= 0 && cur[i] == m - 1) i--;
                if (i < 0) yield break;
                cur[i]++;
                for (int j = i + 1; j < len; j++) cur[j] = cur[i];
            }
        }

        public DpdBasis(DpdModelSpec spec)
        {
            spec.Validate();
            Spec = spec;
            var t = new List<DpdTerm>();
            bool Keep(int k) => !spec.OddOnly || k % 2 == 0;
            if (spec.IsProductSeries) t.AddRange(Products(spec));
            else if (spec.Kind == DpdModelKind.Dvr)
            {
                for (int l = 0; l < spec.La; l++) t.Add(new DpdTerm(0, l, 0));
                for (int type = 1; type <= 2; type++)
                    for (int k = 1; k <= spec.Ka; k++)
                        for (int l = 0; l < spec.La; l++) t.Add(new DpdTerm(k, l, 0) { Dvr = type });
            }
            else
            {
                for (int k = 0; k < spec.Ka; k++)
                    if (Keep(k))
                        for (int l = 0; l < spec.La; l++) t.Add(new DpdTerm(k, l, 0));
                for (int k = 1; k <= spec.Kb; k++)
                    if (Keep(k))
                        for (int l = 0; l < spec.Lb; l++)
                            for (int m = 1; m <= spec.Mb; m++) t.Add(new DpdTerm(k, l, m));
                for (int k = 1; k <= spec.Kc; k++)
                    if (Keep(k))
                        for (int l = 0; l < spec.Lc; l++)
                            for (int m = 1; m <= spec.Mc; m++) t.Add(new DpdTerm(k, l, -m));
            }
            for (int k = 0; k < spec.Kq; k++)
                for (int l = 0; l < spec.Lq; l++) t.Add(new DpdTerm(k, l, 0) { Conj = true });
            if (spec.Keep is { } keep)
            {
                var kept = new List<DpdTerm>(keep.Length);
                foreach (int j in keep)
                {
                    if ((uint)j >= (uint)t.Count) throw new ArgumentException($"term {j} is not in a model of {t.Count} terms");
                    kept.Add(t[j]);
                }
                t = kept;
            }
            Terms = t;
            int lag = 0, lead = 0;
            var pw = new SortedSet<int>();
            int flops = 3;
            foreach (var term in t)
            {
                if (term.IsProduct)
                {
                    foreach (int l in term.Lags!) lag = Math.Max(lag, l);
                    foreach (int l in term.ConjLags!) lag = Math.Max(lag, l);
                    flops += 6 * (term.Lags.Length + term.ConjLags.Length - 1) + 8;
                    if (term.EnvTap > 0) { lag = Math.Max(lag, term.EnvTap - 1); pw.Add(1); flops += 2; }
                    continue;
                }
                flops += term.Dvr > 0 ? 12 : 8;
                lag = Math.Max(lag, Math.Max(term.L, term.L + term.M));
                lead = Math.Max(lead, -(term.L + term.M));
                if (term.K > 0 && term.Dvr == 0) pw.Add(term.K);
            }
            MaxLag = lag;
            MaxLead = Math.Max(0, lead);
            _powers = [.. pw];
            _flops = flops + _powers.Length;
            IdentityIndex = t.FindIndex(x => x.IsLinear);
        }
        private readonly int _flops;

        public int Count => Terms.Count;
        /// <summary>Index of the identity term x(n), -1 when pruned away.</summary>
        public int IdentityIndex { get; }

        /// <summary>Real multiplies and adds per output sample of Φc (envelope powers, the term product, the coefficient
        /// multiply and the sum): an estimate for the complexity readout, not a measured count.</summary>
        public int FlopsPerSample => _flops;

        private static Complex At(ReadOnlySpan<Complex> x, int i, bool periodic)
        {
            int n = x.Length;
            if ((uint)i < (uint)n) return x[i];
            if (!periodic) return Complex.Zero;
            i %= n; if (i < 0) i += n;
            return x[i];
        }

        private double[][] EnvelopePowers(ReadOnlySpan<Complex> x)
        {
            int n = x.Length;
            var mag = new double[n];
            for (int i = 0; i < n; i++) mag[i] = x[i].Magnitude;
            var maxK = _powers.Length == 0 ? 0 : _powers[^1];
            var p = new double[maxK + 1][];
            foreach (int k in _powers)
            {
                var a = new double[n];
                for (int i = 0; i < n; i++) a[i] = k == 1 ? mag[i] : Math.Pow(mag[i], k);
                p[k] = a;
            }
            return p;
        }

        private static double EnvAt(double[] a, int i, bool periodic)
        {
            int n = a.Length;
            if ((uint)i < (uint)n) return a[i];
            if (!periodic) return 0;
            i %= n; if (i < 0) i += n;
            return a[i];
        }

        private double _dvrMax;
        /// <summary>The DVR threshold range in use: Spec.DvrMax, else the first fitted input's peak magnitude.</summary>
        public double DvrMax => Spec.DvrMax > 0 ? Spec.DvrMax : _dvrMax;
        private static double DvrRange(ReadOnlySpan<Complex> x)
        {
            double m = 0;
            foreach (var v in x) m = Math.Max(m, v.Magnitude);
            return m > 0 ? m : 1;
        }

        private Complex Eval(Complex[] xa, double[][] env, DpdTerm term, int n, bool periodic)
        {
            if (term.Dvr > 0)
            {
                var xl = At(xa, n - term.L, periodic);
                double r = xl.Magnitude;
                double beta = (term.K - 0.5) / Spec.Ka * (DvrMax > 0 ? DvrMax : 1);
                var v = r > 0 ? Math.Abs(r - beta) * (xl / r) : Complex.Zero;
                return term.Dvr == 2 ? v * At(xa, n, periodic).Magnitude : v;
            }
            if (term.IsProduct)
            {
                Complex v = Complex.One;
                foreach (int l in term.Lags!) v *= At(xa, n - l, periodic);
                foreach (int l in term.ConjLags!) v *= Complex.Conjugate(At(xa, n - l, periodic));
                return term.EnvTap > 0 ? v * EnvAt(env[1], n - term.EnvTap + 1, periodic) : v;
            }
            var w = At(xa, n - term.L, periodic);
            if (term.Conj) w = Complex.Conjugate(w);
            if (term.K > 0) w *= EnvAt(env[term.K], n - term.L - term.M, periodic);
            return w;
        }

        /// <summary>Columns of Φ for rows <paramref name="start"/> .. start+count-1: result[j][r] = term j at n = start + r.</summary>
        public Complex[][] Columns(ReadOnlySpan<Complex> x, int start, int count, bool periodic)
        {
            if (Spec.Kind == DpdModelKind.Dvr && _dvrMax <= 0) _dvrMax = DvrRange(x);
            var env = EnvelopePowers(x);
            var xa = x.ToArray();
            var cols = new Complex[Count][];
            Parallel.For(0, Count, j =>
            {
                var term = Terms[j];
                var col = new Complex[count];
                for (int r = 0; r < count; r++)
                {
                    int n = start + r;
                    col[r] = Eval(xa, env, term, n, periodic);
                }
                cols[j] = col;
            });
            return cols;
        }

        /// <summary>The model output Φ(x) c over the whole record.</summary>
        public Complex[] Apply(ReadOnlySpan<Complex> x, ReadOnlySpan<Complex> coeffs, bool periodic)
        {
            if (coeffs.Length != Count) throw new ArgumentException($"the model has {Count} terms, not {coeffs.Length} coefficients");
            int n = x.Length;
            var env = EnvelopePowers(x);
            var xa = x.ToArray();
            var c = coeffs.ToArray();
            if (Spec.Kind == DpdModelKind.Dvr && _dvrMax <= 0) _dvrMax = DvrRange(x);
            var y = new Complex[n];
            Parallel.For(0, (n + 4095) / 4096, blk =>
            {
                int a = blk * 4096, b = Math.Min(n, a + 4096);
                for (int i = a; i < b; i++)
                {
                    Complex acc = Complex.Zero;
                    for (int j = 0; j < c.Length; j++)
                    {
                        acc += c[j] * Eval(xa, env, Terms[j], i, periodic);
                    }
                    y[i] = acc;
                }
            });
            return y;
        }
    }
}
