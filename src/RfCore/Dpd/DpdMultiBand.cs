// ================================================================
//  DpdMultiBand.cs  —  concurrent multi-band DPD (N = 2 to 4 bands) on one wide envelope
//
//  Bands. The composite record holds N carriers at offsets f_i. Band i's baseband signal is the composite
//  down-converted by f_i and band-limited to the half-way points to its neighbours (smooth raised-cosine edge),
//  x_i = LPF_i{ x · e^{−j2π f_i n/fs} }. The predistorted composite is u = Σ u_i · e^{+j2π f_i n/fs}.
//
//  N-band basis (the 2-D DPD [Bassam, Helaoui & Ghannouchi, IEEE Trans. MTT 59(10), 2547-2553, 2011] extended
//  to N bands, shared order and memory):
//      u_i(n) = Σ_{m=0}^{M-1} Σ_{a: Σa ≤ K-1} c_{i,m,a} · x_i(n−m) · Π_{o=1}^{N} |x_o(n−m)|^{a_o}
//  so each band's correction depends on the envelopes of all bands (cross-band modulation in band); the
//  intermodulation products that fall outside the bands (2f1−f2, 2f2−f1, ...) are not corrected by it.
//  In-band mixing terms (MixK > 0; own extension, meant for 3 and 4 bands). With three or more carriers some intermodulation
//  products land on a carrier (carriers at −150, −60 and +150 MHz: 3f2−2f1 lands 30 MHz from f3) and the envelopes |x_o| cannot describe them. For every integer vector
//  v ≠ e_i with Σv = 1 and order p = Σ|v| (odd, ≤ MixK), centred at Δ = Σ v_o f_o − f_i from band i:
//      c · e^{j2πΔt} · Π_o x_o^{v_o} (conjugate for v_o < 0) · Π_o |x_o|^{a_o},   p + Σa ≤ K,
//  kept when its spectrum (half-width (p + Σa)·BW/2) reaches the band's adjacent channel, or Δ lies in the band's window. The
//  columns are then band-limited to the window, as the target is, so products half outside it do not pull the fit.
//  Sub-band DPD (2 bands, SubBands = true) [Abdelaziz, Anttila, Tarver, Li, Cavallaro & Valkama, IEEE Trans. MTT 64,
//  3501-3517, 2016, doi:10.1109/TMTT.2016.2602208]: an extra correction at each IM3 band (2f1−f2, 2f2−f1, width 3 x the
//  wider band), u_L(n) = Σ_m Σ_{a+b ≤ Ks} d_{m,a,b} x1²(n−m) x2*(n−m) |x1(n−m)|^{2a} |x2(n−m)|^{2b} (and x2² x1* for the upper
//  one); learned on the true error, which the PA passes about linearly at G: each iteration fits the IM3 band's residual of
//  y/G to the basis and subtracts it, d ← d − μ·d_fit.
//  Learning: ILA per band. One delay D and gain G from the composite (no-DPD run); every iteration splits the
//  observed y/G into bands z_i and fits the post-inverse u_i ≈ Φ_i(z) c_i over the training rows, copies it to
//  the predistorter (step μ), keeps the best iteration (validation NMSE of the composite against x).
// ================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using RfCore.Signals;

namespace RfCore.Dpd
{
    public sealed record DpdBand(double CentreHz, double BandwidthHz);

    public static class DpdBands
    {
        /// <summary>The half-width each band keeps: half the distance to the nearest other band, capped at <paramref name="cap"/> x its
        /// own bandwidth (7: a 20 MHz carrier keeps +-140 MHz, so the correction fades out only where the regrowth is already below the corrected floor).</summary>
        public static double[] HalfWidths(IReadOnlyList<DpdBand> bands, double cap = 7)
        {
            var w = new double[bands.Count];
            for (int i = 0; i < bands.Count; i++)
            {
                double near = double.PositiveInfinity;
                for (int j = 0; j < bands.Count; j++) if (j != i) near = Math.Min(near, Math.Abs(bands[j].CentreHz - bands[i].CentreHz));
                w[i] = Math.Min(near / 2, cap * bands[i].BandwidthHz);
            }
            return w;
        }

        /// <summary>The automatic windows: <see cref="HalfWidths"/> for two bands; with three or more every band takes the narrowest of
        /// them, because a wider window on one band can take in an uncorrected intermodulation product (f1 - f2 + f3 sits as far from f3
        /// as band 1 from band 2), which then disturbs that band's envelope in every term.</summary>
        public static double[] AutoHalfWidths(IReadOnlyList<DpdBand> bands, double cap = 7)
        {
            var w = HalfWidths(bands, cap);
            return bands.Count < 3 ? w : [.. w.Select(_ => w.Min())];
        }

        /// <summary>Band i's baseband signal: down-converted by its centre, smooth band limit at ±0.9·w … ±w.</summary>
        public static Complex[] Split(ReadOnlySpan<Complex> x, double fs, DpdBand band, double halfWidth)
        {
            int n = x.Length;
            var d = new Complex[n];
            for (int k = 0; k < n; k++) d[k] = x[k] * Complex.FromPolarCoordinates(1, -2 * Math.PI * band.CentreHz * k / fs);
            return DpdSignal.BandLimit(d, fs, 0.9 * halfWidth, halfWidth);
        }

        public static Complex[] Combine(IReadOnlyList<Complex[]> u, double fs, IReadOnlyList<DpdBand> bands)
        {
            int n = u[0].Length;
            var y = new Complex[n];
            for (int i = 0; i < bands.Count; i++)
                for (int k = 0; k < n; k++) y[k] += u[i][k] * Complex.FromPolarCoordinates(1, 2 * Math.PI * bands[i].CentreHz * k / fs);
            return y;
        }
    }

    /// <summary>One N-band term: lag, envelope exponents a[0..N-1], and for an in-band mixing product its carrier vector
    /// v[0..N-1] (null = the band's own signal) and centre Δ from the band (Hz).</summary>
    public readonly record struct DpdNBandTerm(int M, int[] A, int[]? V = null, double ShiftHz = 0);

    /// <summary>The N-band basis of band <see cref="Band"/> (see the file header).</summary>
    public sealed class DpdNBandBasis
    {
        public int Bands { get; }
        public int Band { get; }
        public int K { get; }
        public int M { get; }
        public IReadOnlyList<DpdNBandTerm> Terms { get; }
        /// <summary>Number of in-band mixing terms.</summary>
        public int MixCount => Terms.Count(t => t.V is not null);

        /// <param name="mixK">Highest order of the in-band mixing products (0 = none); needs <paramref name="centres"/>.</param>
        public DpdNBandBasis(int bands, int band, int k, int m, int mixK = 0, IReadOnlyList<DpdBand>? centres = null, double halfWidth = 0)
        {
            if (bands < 2 || bands > 4) throw new ArgumentException("multi-band DPD takes 2 to 4 bands");
            Bands = bands; Band = band; K = k; M = m;
            var t = new List<DpdNBandTerm>();
            for (int lag = 0; lag < m; lag++)
                foreach (var a in Exponents(bands, k - 1)) t.Add(new(lag, a));
            if (mixK >= 3 && centres is not null)
            {
                double f = centres[band].CentreHz, bw = centres.Max(b => b.BandwidthHz);
                var mix = new List<(int[] V, double D, int[] A)>();
                foreach (var v in Mixes(bands, Math.Min(mixK, k)))
                {
                    if (v.Select((q, o) => q == (o == band ? 1 : 0)).All(q => q)) continue;         // the band's own signal
                    int p = v.Sum(Math.Abs);
                    double d = v.Select((q, o) => q * centres[o].CentreHz).Sum() - f;
                    foreach (var a in Exponents(bands, k - p))
                        if (Math.Abs(d) < halfWidth || Math.Abs(d) - 0.5 * (p + a.Sum()) * bw < 1.5 * bw) mix.Add((v, d, a));
                }
                for (int lag = 0; lag < m; lag++)
                    foreach (var (v, d, a) in mix) t.Add(new(lag, a, v, d));
            }
            Terms = t;
        }

        /// <summary>Integer vectors with Σv = 1 and Σ|v| ≤ <paramref name="order"/>: the products that stay around the carrier frequency.</summary>
        private static IEnumerable<int[]> Mixes(int n, int order)
        {
            var v = new int[n];
            IEnumerable<int[]> Rec(int i, int left, int sum)
            {
                if (i == n) { if (sum == 1) yield return (int[])v.Clone(); yield break; }
                for (int q = -left; q <= left; q++) { v[i] = q; foreach (var r in Rec(i + 1, left - Math.Abs(q), sum + q)) yield return r; }
                v[i] = 0;
            }
            return Rec(0, order, 0).OrderBy(q => q.Sum(Math.Abs)).ToList();
        }

        private static IEnumerable<int[]> Exponents(int n, int maxSum)
        {
            var a = new int[n];
            IEnumerable<int[]> Rec(int i, int left)
            {
                if (i == n) { yield return (int[])a.Clone(); yield break; }
                for (int v = 0; v <= left; v++) { a[i] = v; foreach (var r in Rec(i + 1, left - v)) yield return r; }
                a[i] = 0;
            }
            return Rec(0, maxSum).OrderBy(e => e.Sum()).ToList();
        }

        public int Count => Terms.Count;
        public int IdentityIndex => Terms.ToList().FindIndex(t => t.M == 0 && t.V is null && t.A.All(v => v == 0));

        /// <param name="fs">Rate of <paramref name="xb"/> (Hz): the mixing terms' centre needs it.</param>
        /// <param name="limitHz">Band-limit every column to ± this (0 = as is).</param>
        public Complex[][] Columns(IReadOnlyList<Complex[]> xb, int start, int count, double fs = 0, double limitHz = 0)
        {
            if (limitHz > 0)
            {
                var full = Columns(xb, 0, xb[0].Length, fs);
                Parallel.For(0, full.Length, j => full[j] = DpdSignal.BandLimit(full[j], fs, 0.9 * limitHz, limitHz)[start..(start + count)]);
                return full;
            }
            int n = xb[0].Length;
            int back = Terms.Max(t => t.M);
            int At(int r) => (((start + r) % n) + n) % n;
            var mag = xb.Select(x => Enumerable.Range(-back, count + back).Select(r => x[At(r)].Magnitude).ToArray()).ToArray();
            var cols = new Complex[Count][];
            Parallel.For(0, Count, j =>
            {
                var (lag, a, v, shift) = Terms[j];
                var c = new Complex[count];
                for (int r = 0; r < count; r++)
                {
                    int i = (((start + r - lag) % n) + n) % n;
                    double env = 1;
                    for (int o = 0; o < a.Length; o++) if (a[o] > 0) env *= Math.Pow(mag[o][r - lag + back], a[o]);
                    if (v is null) { c[r] = xb[Band][i] * env; continue; }
                    var mix = Complex.FromPolarCoordinates(env, 2 * Math.PI * shift * i / fs);
                    for (int o = 0; o < v.Length; o++)
                    {
                        var xo = v[o] < 0 ? Complex.Conjugate(xb[o][i]) : xb[o][i];
                        for (int q = Math.Abs(v[o]); q > 0; q--) mix *= xo;
                    }
                    c[r] = mix;
                }
                cols[j] = c;
            });
            return cols;
        }

        public Complex[] Apply(IReadOnlyList<Complex[]> xb, Complex[] coeffs, double fs = 0)
        {
            const int block = 8192;                 // all the columns at once are gigabytes for two wide bands
            var y = new Complex[xb[0].Length];
            for (int start = 0; start < y.Length; start += block)
            {
                int count = Math.Min(block, y.Length - start);
                var cols = Columns(xb, start, count, fs);
                for (int j = 0; j < cols.Length; j++)
                {
                    var c = coeffs[j]; if (c == Complex.Zero) continue;
                    var col = cols[j];
                    for (int i = 0; i < count; i++) y[start + i] += c * col[i];
                }
            }
            return y;
        }
    }

    public sealed record DpdMultiBandOptions
    {
        public required IReadOnlyList<DpdBand> Bands { get; init; }
        public required double SampleRateHz { get; init; }
        public int K { get; init; } = 7;
        public int M { get; init; } = 4;
        public int Iterations { get; init; } = 6;
        public double Step { get; init; } = 1.0;
        public double StopDeltaNmseDb { get; init; } = 0.05;
        public double RollbackDb { get; init; } = 0.5;
        public double TrainFraction { get; init; } = 0.5;
        public DpdSolveOptions Solver { get; init; } = new();
        public int MaxLag { get; init; } = 64;
        /// <summary>Sub-band DPD on the two IM3 bands (2 bands only).</summary>
        public bool SubBands { get; init; }
        /// <summary>Sub-band basis: envelope exponent sum a + b ≤ SubBandK; memory = M.</summary>
        public int SubBandK { get; init; } = 2;
        /// <summary>Each band's DPD rate (Hz): its baseband is decimated to it, so the memory taps M count at it. 0 = the
        /// composite rate (every band at <see cref="SampleRateHz"/>).</summary>
        public double BandRateHz { get; init; }
        /// <summary>Judge iterations (best, rollback, stop) on the error inside the bands (and the IM3 bands when sub-band
        /// DPD is on), not the whole composite: what the band DPDs can change. false = the whole composite.</summary>
        public bool InBandNmse { get; init; } = true;
        /// <summary>Each band its own delay and complex gain (from the no-DPD run, at the band rate) before the post-inverse fit
        /// and the in-band error: a PA's group delay differs from band to band, and the band DPD's causal taps cannot take a
        /// band that arrives early (no gain seen on the GaN PA at 400 MHz IBW, so off by default). false = the composite's one delay and gain for every band.</summary>
        public bool PerBandAlign { get; init; }
        /// <summary>The band correction (u_i - x_i) fades out over this fraction of the band's half-width with a raised cosine:
        /// full inside (1 - BandTaper)·w, zero at w. Without it the correction stops at the window edge and the PA's own
        /// regrowth comes back there as a step in the alternate channel. 0 = none.</summary>
        public double BandTaper { get; init; } = 0.3;
        /// <summary>Each band's window half-width (Hz), as the user set it; null = <see cref="DpdBands.AutoHalfWidths"/> with <see cref="WindowCap"/>.</summary>
        public double[]? HalfWidthsHz { get; init; }
        /// <summary>In-band mixing terms up to this order (see the file header); 0 = none.</summary>
        public int MixK { get; init; }
        /// <summary>The automatic window: at most this many bandwidths each side (and half the distance to the next band).</summary>
        public double WindowCap { get; init; } = 7;
    }

    /// <summary>The IM3 sub-band basis (see the file header): lower (2f1−f2) or upper (2f2−f1) of bands 0 and 1.</summary>
    public sealed class DpdIm3Basis
    {
        public bool Upper { get; }
        public IReadOnlyList<(int M, int A, int B)> Terms { get; }
        public DpdIm3Basis(bool upper, int k, int m)
        {
            Upper = upper;
            var t = new List<(int, int, int)>();
            for (int lag = 0; lag < m; lag++)
                for (int s = 0; s <= k; s++)
                    for (int a = 0; a <= s; a++) t.Add((lag, a, s - a));
            Terms = t;
        }
        public int Count => Terms.Count;
        public Complex[][] Columns(IReadOnlyList<Complex[]> xb, int start, int count)
        {
            int n = xb[0].Length;
            var (p, q) = Upper ? (xb[1], xb[0]) : (xb[0], xb[1]);
            var cols = new Complex[Count][];
            Parallel.For(0, Count, j =>
            {
                var (lag, a, b) = Terms[j];
                var c = new Complex[count];
                for (int r = 0; r < count; r++)
                {
                    int i = (((start + r - lag) % n) + n) % n;
                    double ep = p[i].Real * p[i].Real + p[i].Imaginary * p[i].Imaginary, eq = q[i].Real * q[i].Real + q[i].Imaginary * q[i].Imaginary;
                    c[r] = p[i] * p[i] * Complex.Conjugate(q[i]) * Math.Pow(ep, a) * Math.Pow(eq, b);
                }
                cols[j] = c;
            });
            return cols;
        }
    }

    public sealed class DpdMultiBandResult
    {
        public required Complex Gain { get; init; }
        public required double DelaySamples { get; init; }
        public required Complex[] Y0 { get; init; }
        public required Complex[] U { get; init; }
        public required Complex[] Y { get; init; }
        public required double[] NmseDb { get; init; }
        public required int BestIteration { get; init; }
        public required Complex[][] Coeffs { get; init; }
        public required int CoeffCount { get; init; }
        /// <summary>How many of them are in-band mixing terms.</summary>
        public int MixCoeffCount { get; init; }
    }

    public static class DpdMultiBandIla
    {
        public static DpdMultiBandResult Run(Func<Complex[], Complex[]> plant, ReadOnlySpan<Complex> x0, DpdMultiBandOptions o)
        {
            int n = x0.Length, nb = o.Bands.Count;
            var x = x0.ToArray();
            double fs = o.SampleRateHz;
            var hw = o.HalfWidthsHz is { } uw && uw.Length == nb ? uw : DpdBands.AutoHalfWidths(o.Bands, o.WindowCap);
            // each band at its own rate: nB samples over the record (nB = n at the composite rate)
            int nB = o.BandRateHz > 0 ? (int)Math.Round(n * o.BandRateHz / fs) : n;
            Complex[] Down(Complex[] full) => nB == n ? full : Fft.ResamplePeriodic(full, nB);
            Complex[] Up(Complex[] band) => nB == n ? band : Fft.ResamplePeriodic(band, n);
            Complex[][] SplitFull(Complex[] s) => [.. Enumerable.Range(0, nb).Select(i => DpdBands.Split(s, fs, o.Bands[i], hw[i]))];
            Complex[][] Split(Complex[] s) => [.. SplitFull(s).Select(Down)];
            Complex[] CombineB(IReadOnlyList<Complex[]> ub) => DpdBands.Combine([.. ub.Select(Up)], fs, o.Bands);
            double fsB = nB == n ? fs : fs * nB / n;
            var xb = Split(x);
            Complex[] Taper(int i, Complex[] ui)
            {
                double tp = Math.Clamp(o.BandTaper, 0, 0.95);
                if (tp <= 0) return ui;
                double edge = Math.Min(hw[i], 0.5 * fsB);
                var d = new Complex[ui.Length];
                for (int k = 0; k < d.Length; k++) d[k] = ui[k] - xb[i][k];
                d = DpdSignal.BandLimit(d, fsB, (1 - tp) * edge, edge);
                for (int k = 0; k < d.Length; k++) d[k] += xb[i][k];
                return d;
            }
            var basis = Enumerable.Range(0, nb).Select(i => new DpdNBandBasis(nb, i, o.K, o.M, o.MixK, o.Bands, hw[i])).ToArray();
            double Limit(int i) => basis[i].MixCount > 0 ? Math.Min(hw[i], 0.5 * fsB) : 0;
            var c = basis.Select(b => { var v = new Complex[b.Count]; v[b.IdentityIndex] = 1; return v; }).ToArray();

            var y0 = plant(CombineB(xb));
            var a0 = DpdAlign.Align(x, y0, o.MaxLag, true);
            var al = new DpdAlignResult(a0.DelaySamples, DpdIla.GainOf(DpdGainMode.TargetPout, x, DpdAlign.Undo(y0, a0, true, false), a0.Gain), 0);
            int te = (int)Math.Round(n * Math.Clamp(o.TrainFraction, 0.05, 1.0));
            int teB = (int)Math.Round(nB * Math.Clamp(o.TrainFraction, 0.05, 1.0));
            var xs = CombineB(xb);          // the band-limited reference the composite is judged against
            bool sub = o.SubBands && nb == 2;
            DpdBand[] imb = [];
            DpdIm3Basis[] ib = [];
            Complex[][] d = [];
            double imw = 0;
            if (sub)
            {
                double f1 = o.Bands[0].CentreHz, f2 = o.Bands[1].CentreHz, bw = Math.Max(o.Bands[0].BandwidthHz, o.Bands[1].BandwidthHz);
                imb = [new DpdBand(2 * f1 - f2, 3 * bw), new DpdBand(2 * f2 - f1, 3 * bw)];
                imw = Math.Min(1.5 * bw, Math.Abs(f2 - f1) / 2);
                ib = [new DpdIm3Basis(false, o.SubBandK, o.M), new DpdIm3Basis(true, o.SubBandK, o.M)];
                d = [new Complex[ib[0].Count], new Complex[ib[1].Count]];
            }
            Complex[] Compose(Complex[] main)
            {
                if (!sub) return main;
                var comp = (Complex[])main.Clone();
                for (int s2 = 0; s2 < 2; s2++)
                {
                    var us = new Complex[nB];
                    var cols = ib[s2].Columns(xb, 0, nB);
                    for (int j = 0; j < cols.Length; j++) { var cj = d[s2][j]; if (cj == Complex.Zero) continue; for (int i = 0; i < nB; i++) us[i] += cj * cols[j][i]; }
                    var usF = Up(us);
                    for (int i = 0; i < n; i++) comp[i] += usF[i] * Complex.FromPolarCoordinates(1, 2 * Math.PI * imb[s2].CentreHz * i / fs);
                }
                return comp;
            }
            // validation error: the whole composite, or inside the bands (+ the IM3 bands) where the band DPDs act
            var xsB = SplitFull(xs);
            // per-band alignment, relative to the composite's (residual delay and gain of each band, at the band rate)
            var ab = new DpdAlignResult[nb];
            {
                var z0 = Split(DpdAlign.Undo(y0, al, true, true));
                for (int i = 0; i < nb; i++)
                    ab[i] = o.PerBandAlign ? DpdAlign.Align(xb[i], z0[i], 16, true) : new DpdAlignResult(0, Complex.One, 0);
            }
            Complex[][] Bands(Complex[] yk)
            {
                var z = Split(DpdAlign.Undo(yk, al, true, true));
                if (o.PerBandAlign) for (int i = 0; i < nb; i++) z[i] = DpdAlign.Undo(z[i], ab[i], true, true);
                return z;
            }
            double Nmse(Complex[] yk)
            {
                var ya = DpdAlign.Undo(yk, al, true, true);
                if (!o.InBandNmse) return DpdMetrics.NmseDbAligned(xs[te..], ya[te..]);
                var yb = Bands(yk);
                double e = 0, r = 0;
                for (int i = 0; i < nb; i++)
                    for (int k = teB; k < nB; k++) { var dv = yb[i][k] - xb[i][k]; e += dv.Real * dv.Real + dv.Imaginary * dv.Imaginary; r += xb[i][k].Real * xb[i][k].Real + xb[i][k].Imaginary * xb[i][k].Imaginary; }
                if (sub)
                    for (int s2 = 0; s2 < 2; s2++)
                    {
                        var res = Down(DpdBands.Split(ya, fs, imb[s2], imw));
                        for (int k = teB; k < nB; k++) e += res[k].Real * res[k].Real + res[k].Imaginary * res[k].Imaginary;
                    }
                return 10 * Math.Log10(Math.Max(e, 1e-300) / Math.Max(r, 1e-300));
            }

            var nm = new List<double> { Nmse(y0) };
            var u = CombineB(xb); var y = y0;
            var best = (k: 0, nm: nm[0], u, y, c: c.Select(v => (Complex[])v.Clone()).ToArray());
            double prev = nm[0];
            for (int k = 1; k <= o.Iterations; k++)
            {
                var zb = Bands(y);
                var ub = Split(u);
                for (int i = 0; i < nb; i++)
                {
                    var terms = basis[i];
                    var target = teB == nB ? ub[i] : ub[i][..teB];
                    var fit = Limit(i) > 0 ? DpdSolve.Solve(terms.Columns(zb, 0, teB, fsB, Limit(i)), target, o.Solver)      // filtered: whole columns
                                           : DpdSolve.SolveRows(terms.Count, (start, count) => terms.Columns(zb, start, count, fsB), target, o.Solver);
                    for (int j = 0; j < c[i].Length; j++) c[i][j] += o.Step * (fit.Coeffs[j] - c[i][j]);
                }
                if (sub)
                {
                    var ya = DpdAlign.Undo(y, al, true, true);
                    for (int s2 = 0; s2 < 2; s2++)
                    {
                        var res = Down(DpdBands.Split(ya, fs, imb[s2], imw));           // what remains at the IM3 band (x has nothing there)
                        var fit = DpdSolve.Solve(ib[s2].Columns(xb, 0, teB), res.AsSpan(0, teB), o.Solver);
                        for (int j = 0; j < d[s2].Length; j++) d[s2][j] -= o.Step * fit.Coeffs[j];
                    }
                }
                u = Compose(CombineB([.. Enumerable.Range(0, nb).Select(i => Taper(i, basis[i].Apply(xb, c[i], fsB)))]));
                y = plant(u);
                double v = Nmse(y);
                nm.Add(v);
                if (v < best.nm) best = (k, v, u, y, c.Select(q => (Complex[])q.Clone()).ToArray());
                if (!double.IsNaN(o.RollbackDb) && v > best.nm + o.RollbackDb) break;
                if (Math.Abs(v - prev) < o.StopDeltaNmseDb) break;
                prev = v;
            }
            return new DpdMultiBandResult
            {
                Gain = al.Gain, DelaySamples = al.DelaySamples, Y0 = y0, U = best.u, Y = best.y, NmseDb = [.. nm], BestIteration = best.k,
                Coeffs = best.c, CoeffCount = basis.Sum(b => b.Count) + ib.Sum(b => b.Count),
                MixCoeffCount = basis.Sum(b => b.MixCount),
            };
        }

        /// <summary>Power of the band of width <paramref name="bw"/> at <paramref name="f0"/> relative to the band at <paramref name="fRef"/> (dB).</summary>
        public static double RelPowerDb(Complex[] y, double fs, double f0, double fRef, double bw)
        {
            var Y = Fft.Forward(y); int n = Y.Length;
            double P(double fc) { double s = 0; for (int k = 0; k < n; k++) { double f = (k <= n / 2 ? k : k - n) * fs / n; if (Math.Abs(f - fc) <= bw / 2) s += Y[k].Real * Y[k].Real + Y[k].Imaginary * Y[k].Imaginary; } return s; }
            return 10 * Math.Log10(Math.Max(P(f0), 1e-300) / Math.Max(P(fRef), 1e-300));
        }
    }
}
