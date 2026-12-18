// ================================================================
//  DpdImpairments.cs  —  transmitter and observation-receiver impairments
//
//  All switches default OFF (ideal). Records are periodic complex envelopes at the DPD rate fs;
//  every frequency-domain block acts on the whole record (FFT, multiply, inverse FFT).
//
//  TX path (DPD output u → PA input), in this order:
//    DAC       : I and Q clipped at ±FS and quantised to 2^bits levels (mid-rise), FS = rms(u)·10^(FullScaleDb/20);
//                zero-order hold droop H(f) = sinc(f/fs); reconstruction filter (analog Butterworth, order n,
//                cut-off BW/2, evaluated at s = j2πf, so I and Q see the same real filter).
//    IQ mod.   : I/Q skew τ (Q delayed by τ), then gain / phase imbalance
//                y = μ·u + ν·u*,  μ = (1 + g e^{-jφ})/2,  ν = (1 − g e^{jφ})/2,  g = 10^(GainDb/20)
//                (image rejection |μ|²/|ν|²); LO leakage: a constant c = rms(u)·10^(LoDbc/20)·e^{jπ/4}.
//    LO        : phase noise φ(t) from a single-sided L(f) profile (dBc/Hz at offsets, log-log interpolated,
//                held flat outside the given points; two-sided phase PSD S_φ(f) ≈ 10^(L(|f|)/10)), white Gaussian
//                noise shaped in frequency; carrier frequency offset: e^{j2π·Δf·t}. Applied as u·e^{j(φ + 2πΔf t)}.
//    BB filter : TX baseband Butterworth (BW, order).
//  ORx path (PA output y → identification): BW filter, IQ gain / phase imbalance, DC offset (dBc of rms),
//  phase noise, AWGN at SnrDb below the signal power, ADC clip + quantisation, coupler gain error (dB).
//  Shared LO (the usual DPD transmitter: the ORx down-converts with the TX LO): the TX LO rotation (phase noise + CFO,
//  LoRotation) is passed to ApplyOrx, which takes it off the observation again; the PA output itself keeps it.
//  The noise draws are seeded by Seed and the call index, so the same run sequence gives the same result,
//  while successive envelope runs see different noise (as successive captures would).
// ================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using RfCore.Signals;

namespace RfCore.Dpd
{
    public sealed record DpdTxImpairments
    {
        /// <summary>DAC resolution (bits); 0 = ideal (no clip, no quantisation).</summary>
        public int DacBits { get; init; }
        /// <summary>DAC full scale above the signal rms (dB).</summary>
        public double DacFullScaleDb { get; init; } = 12;
        public bool DacZoh { get; init; }
        /// <summary>Reconstruction filter bandwidth (Hz, two-sided); NaN = none.</summary>
        public double DacFilterBwHz { get; init; } = double.NaN;
        public int DacFilterOrder { get; init; } = 5;
        public double IqGainDb { get; init; }
        public double IqPhaseDeg { get; init; }
        public double IqSkewSeconds { get; init; }
        /// <summary>LO leakage (dBc of the signal rms); NaN = none.</summary>
        public double LoLeakageDbc { get; init; } = double.NaN;
        /// <summary>LO phase noise profile "f1:L1,f2:L2,..." (Hz : dBc/Hz); null = none.</summary>
        public string? PhaseNoise { get; init; }
        public double CfoHz { get; init; }
        public double BbFilterBwHz { get; init; } = double.NaN;
        public int BbFilterOrder { get; init; } = 5;
        public int Seed { get; init; } = 1;

        public bool Any => DacBits > 0 || DacZoh || !double.IsNaN(DacFilterBwHz) || IqGainDb != 0 || IqPhaseDeg != 0 || IqSkewSeconds != 0
                           || !double.IsNaN(LoLeakageDbc) || !string.IsNullOrWhiteSpace(PhaseNoise) || CfoHz != 0 || !double.IsNaN(BbFilterBwHz);
    }

    public sealed record DpdOrxImpairments
    {
        public double BwHz { get; init; } = double.NaN;
        public int Order { get; init; } = 5;
        public int AdcBits { get; init; }
        public double AdcFullScaleDb { get; init; } = 12;
        public double IqGainDb { get; init; }
        public double IqPhaseDeg { get; init; }
        public double DcDbc { get; init; } = double.NaN;
        public string? PhaseNoise { get; init; }
        /// <summary>AWGN: signal-to-noise ratio (dB) over the whole rate; NaN = none.</summary>
        public double SnrDb { get; init; } = double.NaN;
        public double GainErrorDb { get; init; }
        public int Seed { get; init; } = 2;

        public bool Any => !double.IsNaN(BwHz) || AdcBits > 0 || IqGainDb != 0 || IqPhaseDeg != 0 || !double.IsNaN(DcDbc)
                           || !string.IsNullOrWhiteSpace(PhaseNoise) || !double.IsNaN(SnrDb) || GainErrorDb != 0;
    }

    public static class DpdImpairments
    {
        public static Complex[] ApplyTx(ReadOnlySpan<Complex> u0, double fs, DpdTxImpairments t, int call = 0)
        {
            var u = u0.ToArray();
            if (!t.Any) return u;
            double rms = Rms(u);
            if (t.DacBits > 0) u = Quantize(u, t.DacBits, rms * Math.Pow(10, t.DacFullScaleDb / 20));
            if (t.DacZoh) u = Filter(u, fs, f => Sinc(f / fs));
            if (!double.IsNaN(t.DacFilterBwHz)) u = Butterworth(u, fs, t.DacFilterBwHz, t.DacFilterOrder);
            if (t.IqSkewSeconds != 0 || t.IqGainDb != 0 || t.IqPhaseDeg != 0) u = IqImbalance(u, fs, t.IqGainDb, t.IqPhaseDeg, t.IqSkewSeconds);
            if (!double.IsNaN(t.LoLeakageDbc))
            {
                var c = Complex.FromPolarCoordinates(rms * Math.Pow(10, t.LoLeakageDbc / 20), Math.PI / 4);
                for (int i = 0; i < u.Length; i++) u[i] += c;
            }
            if (LoRotation(u.Length, fs, t, call) is { } rot)
                for (int i = 0; i < u.Length; i++) u[i] *= rot[i];
            if (!double.IsNaN(t.BbFilterBwHz)) u = Butterworth(u, fs, t.BbFilterBwHz, t.BbFilterOrder);
            return u;
        }

        /// <summary>The TX LO's rotation e^{j(φ(n) + 2πΔf n/fs)} for this call; null when the LO is ideal.</summary>
        public static Complex[]? LoRotation(int n, double fs, DpdTxImpairments t, int call = 0)
        {
            if (string.IsNullOrWhiteSpace(t.PhaseNoise) && t.CfoHz == 0) return null;
            var phi = string.IsNullOrWhiteSpace(t.PhaseNoise) ? new double[n] : PhaseNoise(n, fs, ParseProfile(t.PhaseNoise!), t.Seed * 7919 + call);
            var r = new Complex[n];
            for (int i = 0; i < n; i++) r[i] = Complex.FromPolarCoordinates(1, phi[i] + 2 * Math.PI * t.CfoHz * i / fs);
            return r;
        }

        /// <summary>The observation of <paramref name="y0"/>; <paramref name="sharedLo"/> (the TX LoRotation) is taken off first
        /// when the ORx shares the TX LO.</summary>
        public static Complex[] ApplyOrx(ReadOnlySpan<Complex> y0, double fs, DpdOrxImpairments o, int call = 0, Complex[]? sharedLo = null)
        {
            var y = y0.ToArray();
            if (sharedLo is not null) for (int i = 0; i < y.Length; i++) y[i] *= Complex.Conjugate(sharedLo[i]);
            if (!o.Any) return y;
            if (!double.IsNaN(o.BwHz)) y = Butterworth(y, fs, o.BwHz, o.Order);
            if (o.IqGainDb != 0 || o.IqPhaseDeg != 0) y = IqImbalance(y, fs, o.IqGainDb, o.IqPhaseDeg, 0);
            double rms = Rms(y);
            if (!double.IsNaN(o.DcDbc))
            {
                var c = Complex.FromPolarCoordinates(rms * Math.Pow(10, o.DcDbc / 20), -Math.PI / 3);
                for (int i = 0; i < y.Length; i++) y[i] += c;
            }
            if (!string.IsNullOrWhiteSpace(o.PhaseNoise))
            {
                var phi = PhaseNoise(y.Length, fs, ParseProfile(o.PhaseNoise!), o.Seed * 7919 + call);
                for (int i = 0; i < y.Length; i++) y[i] *= Complex.FromPolarCoordinates(1, phi[i]);
            }
            if (!double.IsNaN(o.SnrDb))
            {
                var rng = new Random(o.Seed * 104729 + call);
                double sigma = rms * Math.Pow(10, -o.SnrDb / 20) / Math.Sqrt(2);
                for (int i = 0; i < y.Length; i++) y[i] += new Complex(sigma * Gauss(rng), sigma * Gauss(rng));
            }
            if (o.AdcBits > 0) y = Quantize(y, o.AdcBits, rms * Math.Pow(10, o.AdcFullScaleDb / 20));
            if (o.GainErrorDb != 0)
            {
                double g = Math.Pow(10, o.GainErrorDb / 20);
                for (int i = 0; i < y.Length; i++) y[i] *= g;
            }
            return y;
        }

        /// <summary>Image rejection ratio (dB) of a gain / phase imbalance: 10 log10(|μ|²/|ν|²).</summary>
        public static double ImageRejectionDb(double gainDb, double phaseDeg)
        {
            var (mu, nu) = MuNu(gainDb, phaseDeg);
            return 10 * Math.Log10(mu.Magnitude * mu.Magnitude / Math.Max(nu.Magnitude * nu.Magnitude, 1e-300));
        }

        public static (Complex Mu, Complex Nu) MuNu(double gainDb, double phaseDeg)
        {
            double g = Math.Pow(10, gainDb / 20), p = phaseDeg * Math.PI / 180;
            return ((1 + g * Complex.FromPolarCoordinates(1, -p)) / 2, (1 - g * Complex.FromPolarCoordinates(1, p)) / 2);
        }

        public static Complex[] IqImbalance(ReadOnlySpan<Complex> u, double fs, double gainDb, double phaseDeg, double skewSeconds)
        {
            var x = u.ToArray();
            if (skewSeconds != 0)
            {
                var q = new Complex[x.Length];
                for (int i = 0; i < x.Length; i++) q[i] = x[i].Imaginary;
                var qd = DpdAlign.Delay(q, skewSeconds * fs, periodic: true);
                for (int i = 0; i < x.Length; i++) x[i] = new Complex(x[i].Real, qd[i].Real);
            }
            var (mu, nu) = MuNu(gainDb, phaseDeg);
            for (int i = 0; i < x.Length; i++) x[i] = mu * x[i] + nu * Complex.Conjugate(x[i]);
            return x;
        }

        public static Complex[] Quantize(ReadOnlySpan<Complex> x, int bits, double fullScale)
        {
            double step = 2 * fullScale / Math.Pow(2, bits);
            double Q(double v)
            {
                v = Math.Clamp(v, -fullScale, fullScale - 1e-15 * fullScale);
                return (Math.Floor(v / step) + 0.5) * step;
            }
            var y = new Complex[x.Length];
            for (int i = 0; i < x.Length; i++) y[i] = new Complex(Q(x[i].Real), Q(x[i].Imaginary));
            return y;
        }

        /// <summary>Analog Butterworth low-pass (order n, cut-off bw/2) applied at s = j2πf over the periodic record.</summary>
        public static Complex[] Butterworth(ReadOnlySpan<Complex> x, double fs, double bwHz, int order)
        {
            int n = Math.Clamp(order, 1, 20);
            var poles = new Complex[n];
            for (int k = 0; k < n; k++) poles[k] = Complex.FromPolarCoordinates(1, Math.PI * (2 * k + n + 1) / (2.0 * n));
            double wc = Math.PI * bwHz;   // 2π·(bw/2)
            return Filter(x, fs, f =>
            {
                var s = new Complex(0, 2 * Math.PI * f / wc);
                Complex h = Complex.One;
                foreach (var p in poles) h *= -p / (s - p);
                return h;
            });
        }

        /// <summary>Multiplies the record's spectrum by h(f) (f in Hz, signed).</summary>
        public static Complex[] Filter(ReadOnlySpan<Complex> x, double fs, Func<double, Complex> h)
        {
            var X = Fft.Forward(x);
            int n = X.Length;
            for (int k = 0; k < n; k++) X[k] *= h((k <= n / 2 ? k : k - n) * fs / n);
            return Fft.Inverse(X);
        }

        /// <summary>A phase-noise record φ(n) (rad) with the given single-sided L(f) profile.</summary>
        public static double[] PhaseNoise(int n, double fs, IReadOnlyList<(double F, double L)> profile, int seed)
        {
            var rng = new Random(seed);
            var w = new Complex[n];
            for (int i = 0; i < n; i++) w[i] = Gauss(rng);
            var W = Fft.Forward(w);
            for (int k = 0; k < n; k++)
            {
                double f = Math.Abs((k <= n / 2 ? k : k - n) * fs / n);
                W[k] *= k == 0 ? 0 : Math.Sqrt(Math.Pow(10, LogInterp(profile, f) / 10) * fs);
            }
            var p = Fft.Inverse(W);
            var phi = new double[n];
            for (int i = 0; i < n; i++) phi[i] = p[i].Real;
            return phi;
        }

        /// <summary>Integrated phase noise (rms, degrees) of a profile between f1 and f2 (two-sided phase PSD ≈ L).</summary>
        public static double RmsPhaseDeg(IReadOnlyList<(double F, double L)> profile, double f1, double f2)
        {
            double acc = 0; int steps = 2000;
            double a = Math.Log10(f1), b = Math.Log10(f2);
            for (int i = 0; i < steps; i++)
            {
                double fa = Math.Pow(10, a + (b - a) * i / steps), fb = Math.Pow(10, a + (b - a) * (i + 1) / steps);
                acc += 2 * Math.Pow(10, LogInterp(profile, Math.Sqrt(fa * fb)) / 10) * (fb - fa);
            }
            return Math.Sqrt(acc) * 180 / Math.PI;
        }

        public static IReadOnlyList<(double F, double L)> ParseProfile(string text)
        {
            var pts = new List<(double, double)>();
            foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var kv = part.Split(':');
                if (kv.Length != 2 || !double.TryParse(kv[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double f)
                    || !double.TryParse(kv[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double l) || f <= 0)
                    throw new FormatException($"phase-noise point '{part}' is not offset_Hz:dBc_per_Hz");
                pts.Add((f, l));
            }
            if (pts.Count == 0) throw new FormatException("an empty phase-noise profile");
            pts.Sort((p, q) => p.Item1.CompareTo(q.Item1));
            return pts;
        }

        private static double LogInterp(IReadOnlyList<(double F, double L)> p, double f)
        {
            if (f <= p[0].F) return p[0].L;
            if (f >= p[^1].F) return p[^1].L;
            for (int i = 1; i < p.Count; i++)
                if (f <= p[i].F)
                {
                    double t = Math.Log10(f / p[i - 1].F) / Math.Log10(p[i].F / p[i - 1].F);
                    return p[i - 1].L + t * (p[i].L - p[i - 1].L);
                }
            return p[^1].L;
        }

        private static double Sinc(double v) => v == 0 ? 1 : Math.Sin(Math.PI * v) / (Math.PI * v);
        private static double Rms(Complex[] x) { double s = 0; foreach (var v in x) s += v.Real * v.Real + v.Imaginary * v.Imaginary; return Math.Sqrt(s / Math.Max(1, x.Length)); }
        private static double Gauss(Random r) { double u1 = 1 - r.NextDouble(), u2 = r.NextDouble(); return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2); }
    }

    /// <summary>
    /// Widely linear IQ corrector (the separate stage, between the DPD and the modulator): the observed z ≈ Σ a_l u(n−l) +
    /// b_l u*(n−l) is fitted by LS (L taps; a circular signal's nonlinear distortion is uncorrelated with u*, so b sees the image
    /// only), A(f), B(f) normalised by A(0), and the corrector solves, per bin pair (f, −f),
    ///   U_c(f) = (A*(−f) U(f) − B(f) U*(−f)) / (A(f) A*(−f) − B(f) B*(−f)),
    /// so that the modelled imbalance applied to u_c gives back u.
    /// </summary>
    public sealed class DpdIqCorrector
    {
        public Complex[] A { get; }
        public Complex[] B { get; }
        /// <summary>Image rejection of the fitted imbalance at f = 0 (dB), before correction.</summary>
        public double ImageRejectionDb { get; }

        private DpdIqCorrector(Complex[] a, Complex[] b)
        {
            A = a; B = b;
            ImageRejectionDb = 10 * Math.Log10(Sum(a).Magnitude * Sum(a).Magnitude / Math.Max(Sum(b).Magnitude * Sum(b).Magnitude, 1e-300));
        }

        private static Complex Sum(Complex[] v) { Complex s = Complex.Zero; foreach (var c in v) s += c; return s; }

        /// <summary>Fits the corrector on u → z (periodic, same length; z = y/G aligned to u), taps 0..taps-1 (centred lags
        /// −taps/2 .. taps/2 so a skew either way is caught).</summary>
        public static DpdIqCorrector Fit(Complex[] u, Complex[] z, int taps = 3)
        {
            int n = u.Length, half = taps / 2;
            var cols = new Complex[2 * taps][];
            for (int l = 0; l < taps; l++)
            {
                int lag = l - half;
                var ca = new Complex[n]; var cb = new Complex[n];
                for (int i = 0; i < n; i++)
                {
                    int j = ((i - lag) % n + n) % n;
                    ca[i] = u[j]; cb[i] = Complex.Conjugate(u[j]);
                }
                cols[l] = ca; cols[taps + l] = cb;
            }
            var r = DpdSolve.Solve(cols, z);
            var a = new Complex[taps]; var b = new Complex[taps];
            for (int l = 0; l < taps; l++) { a[l] = r.Coeffs[l]; b[l] = r.Coeffs[taps + l]; }
            // normalise by the linear gain at f = 0
            var a0 = Sum(a);
            for (int l = 0; l < taps; l++) { a[l] /= a0; b[l] /= a0; }
            return new DpdIqCorrector(a, b);
        }

        private Complex Resp(Complex[] h, double fNorm)
        {
            int half = h.Length / 2;
            Complex s = Complex.Zero;
            for (int l = 0; l < h.Length; l++) s += h[l] * Complex.FromPolarCoordinates(1, -2 * Math.PI * fNorm * (l - half));
            return s;
        }

        public Complex[] Apply(ReadOnlySpan<Complex> u)
        {
            var U = Fft.Forward(u);
            int n = U.Length;
            var C = new Complex[n];
            for (int k = 0; k < n; k++)
            {
                int km = (n - k) % n;
                double f = (k <= n / 2 ? k : k - n) / (double)n, fm = -f;
                Complex ak = Resp(A, f), bk = Resp(B, f), am = Resp(A, fm), bm = Resp(B, fm);
                var det = ak * Complex.Conjugate(am) - bk * Complex.Conjugate(bm);
                C[k] = (Complex.Conjugate(am) * U[k] - bk * Complex.Conjugate(U[km])) / det;
            }
            return Fft.Inverse(C);
        }
    }
}
