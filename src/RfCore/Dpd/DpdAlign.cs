// ================================================================
//  DpdAlign.cs  —  delay and complex-gain alignment of y against x
//
//  Model: y(n) ≈ g · x(n − D), D real (fractional samples), g complex.
//   1. coarse D: peak of |Σ x*(n) y(n+τ)| over |τ| ≤ maxLag (FFT
//      cross-correlation, circular for a periodic record, zero-padded
//      otherwise), refined by a parabola through the peak and its
//      neighbours. Two narrow carriers far apart make it a comb of nearly
//      equal peaks one beat apart (6.8 samples at 580 MHz spacing, 3932 MS/s),
//      and whole samples can land better on a wrong one: peaks within 10 % of
//      the highest are then compared at their own fractional maxima, read
//      exactly from the cross-spectrum;
//   2. fine D: golden-section search on the NMSE of the LS-gain fit
//      e(D) = ‖y − g(D)·x_D‖² / ‖g(D)·x_D‖², x_D = x delayed by D, over
//      the coarse D ± 1 sample, to 1e-4 sample;
//   3. g = Σ x_D* y / Σ |x_D|².
//  Fractional delay: exact spectral phase ramp for a periodic record;
//  otherwise a Kaiser-windowed sinc (64 taps, β = 8), the samples within
//  the filter half-width of either end left out of every sum.
// ================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using RfCore.Numerics;
using RfCore.Signals;

namespace RfCore.Dpd
{
    public sealed record DpdAlignResult(double DelaySamples, Complex Gain, double NmseDb);

    public static class DpdAlign
    {
        public const int SincHalfTaps = 32;
        private static readonly KaiserWindow Window = new(8.0);

        /// <summary>x delayed by <paramref name="delay"/> samples: result(n) = x(n − delay).</summary>
        public static Complex[] Delay(ReadOnlySpan<Complex> x, double delay, bool periodic)
        {
            int n = x.Length;
            if (periodic)
            {
                var X = Fft.Forward(x);
                for (int k = 0; k < n; k++)
                {
                    int kk = k <= n / 2 ? k : k - n;
                    double ph = -2 * Math.PI * kk * delay / n;
                    if (n % 2 == 0 && k == n / 2) { X[k] *= Math.Cos(Math.PI * delay); continue; }   // Nyquist bin: keep it real
                    X[k] *= new Complex(Math.Cos(ph), Math.Sin(ph));
                }
                return Fft.Inverse(X);
            }
            int di = (int)Math.Floor(delay);
            double frac = delay - di;
            var y = new Complex[n];
            if (frac == 0)
            {
                for (int i = 0; i < n; i++) { int s = i - di; if ((uint)s < (uint)n) y[i] = x[s]; }
                return y;
            }
            var h = new double[2 * SincHalfTaps];
            for (int t = 0; t < h.Length; t++)
            {
                double u = t - SincHalfTaps + 1 - frac;       // tap at sample offset (t − H + 1), shifted by frac
                h[t] = Sinc(u) * Window.At(u / SincHalfTaps);
            }
            for (int i = 0; i < n; i++)
            {
                Complex acc = Complex.Zero;
                int baseIdx = i - di;
                for (int t = 0; t < h.Length; t++)
                {
                    int s = baseIdx - (t - SincHalfTaps + 1);
                    if ((uint)s < (uint)n) acc += h[t] * x[s];
                }
                y[i] = acc;
            }
            return y;
        }

        private static double Sinc(double u) => Math.Abs(u) < 1e-12 ? 1 : Math.Sin(Math.PI * u) / (Math.PI * u);

        /// <summary>Finds D and g with y(n) ≈ g·x(n − D).</summary>
        public static DpdAlignResult Align(ReadOnlySpan<Complex> x, ReadOnlySpan<Complex> y, int maxLag = 32, bool periodic = false)
        {
            if (x.Length != y.Length) throw new ArgumentException("alignment needs two records of the same length");
            int n = x.Length;
            int margin = periodic ? 0 : maxLag + SincHalfTaps + 2;
            if (n <= 2 * margin + 8) throw new ArgumentException("the record is too short to align");

            // 1. coarse lag from the cross-correlation
            int m = periodic ? n : NextPow2(2 * n);
            var X = new Complex[m]; var Y = new Complex[m];
            for (int i = 0; i < n; i++) { X[i] = x[i]; Y[i] = y[i]; }
            Fft.Transform(X, inverse: false);
            Fft.Transform(Y, inverse: false);
            for (int k = 0; k < m; k++) X[k] = Complex.Conjugate(X[k]) * Y[k];
            var cross = (Complex[])X.Clone();
            Fft.Transform(X, inverse: true);                    // X[τ] ∝ Σ x*(n) y(n+τ)
            int best = 0; double bestMag = -1;
            for (int tau = -maxLag; tau <= maxLag; tau++)
            {
                double mag = X[((tau % m) + m) % m].Magnitude;
                if (mag > bestMag) { bestMag = mag; best = tau; }
            }
            double a0 = X[(((best - 1) % m) + m) % m].Magnitude, a2 = X[(((best + 1) % m) + m) % m].Magnitude;
            double den = a0 - 2 * bestMag + a2;
            double coarse = best + (den < 0 ? 0.5 * (a0 - a2) / den : 0);

            double Mag(int tau) => X[((tau % m) + m) % m].Magnitude;
            var lobes = new List<int>();
            for (int tau = -maxLag + 1; tau < maxLag; tau++)
                if (Mag(tau) >= 0.9 * bestMag && Mag(tau) >= Mag(tau - 1) && Mag(tau) > Mag(tau + 1)) lobes.Add(tau);
            if (lobes.Count > 1)
            {
                var at = lobes.Select(t => Peak(cross, t)).ToArray();
                var top = at.MaxBy(q => q.Mag);
                if (Math.Abs(top.Lag - coarse) > 1) coarse = top.Lag;
            }

            // 2. golden section on the NMSE
            var xs = x.ToArray(); var ys = y.ToArray();
            double Cost(double d) => Fit(xs, ys, d, periodic, margin).nmse;
            double lo = coarse - 1, hi = coarse + 1;
            double gr = (Math.Sqrt(5) - 1) / 2;
            double c1 = hi - gr * (hi - lo), c2 = lo + gr * (hi - lo);
            double f1 = Cost(c1), f2 = Cost(c2);
            while (hi - lo > 1e-4)
            {
                if (f1 < f2) { hi = c2; c2 = c1; f2 = f1; c1 = hi - gr * (hi - lo); f1 = Cost(c1); }
                else { lo = c1; c1 = c2; f1 = f2; c2 = lo + gr * (hi - lo); f2 = Cost(c2); }
            }
            double dfin = 0.5 * (lo + hi);
            var (g, e) = Fit(xs, ys, dfin, periodic, margin);
            return new DpdAlignResult(dfin, g, 10 * Math.Log10(Math.Max(e, 1e-300)));
        }

        /// <summary>The maximum of the cross-correlation within a sample of <paramref name="tau"/>, at a fractional lag, from the
        /// cross-spectrum X*(k) Y(k).</summary>
        private static (double Lag, double Mag) Peak(Complex[] cross, int tau)
        {
            int m = cross.Length;
            double R(double lag)
            {
                Complex acc = Complex.Zero, w = Complex.One, step = Complex.FromPolarCoordinates(1, 2 * Math.PI * lag / m);
                int half = m / 2;
                for (int k = 0; k < half; k++)
                {
                    if ((k & 1023) == 0) w = Complex.FromPolarCoordinates(1, 2 * Math.PI * lag * k / m);      // no drift of the running phase
                    acc += cross[k] * w;
                    if (k > 0) acc += cross[m - k] * Complex.Conjugate(w);
                    w *= step;
                }
                return acc.Magnitude;
            }
            double lo = tau - 1, hi = tau + 1, gr = (Math.Sqrt(5) - 1) / 2;
            double c1 = hi - gr * (hi - lo), c2 = lo + gr * (hi - lo), f1 = R(c1), f2 = R(c2);
            while (hi - lo > 1e-3)
            {
                if (f1 > f2) { hi = c2; c2 = c1; f2 = f1; c1 = hi - gr * (hi - lo); f1 = R(c1); }
                else { lo = c1; c1 = c2; f1 = f2; c2 = lo + gr * (hi - lo); f2 = R(c2); }
            }
            return (0.5 * (lo + hi), Math.Max(f1, f2));
        }

        private static (Complex g, double nmse) Fit(Complex[] x, Complex[] y, double d, bool periodic, int margin)
        {
            var xd = Delay(x, d, periodic);
            int n = x.Length;
            Complex num = Complex.Zero; double den = 0;
            for (int i = margin; i < n - margin; i++)
            {
                num += Complex.Conjugate(xd[i]) * y[i];
                den += xd[i].Real * xd[i].Real + xd[i].Imaginary * xd[i].Imaginary;
            }
            if (den <= 0) return (Complex.Zero, double.MaxValue);
            var g = num / den;
            double err = 0, sig = 0;
            for (int i = margin; i < n - margin; i++)
            {
                var r = g * xd[i];
                var e = y[i] - r;
                err += e.Real * e.Real + e.Imaginary * e.Imaginary;
                sig += r.Real * r.Real + r.Imaginary * r.Imaginary;
            }
            return (g, err / Math.Max(sig, 1e-300));
        }

        /// <summary>y brought onto x's time base and scale: y(n + D) / g (no gain division when <paramref name="divideGain"/> is false).</summary>
        public static Complex[] Undo(ReadOnlySpan<Complex> y, DpdAlignResult a, bool periodic, bool divideGain = true)
        {
            var z = Delay(y, -a.DelaySamples, periodic);
            if (divideGain) for (int i = 0; i < z.Length; i++) z[i] /= a.Gain;
            return z;
        }

        private static int NextPow2(int v) { int p = 1; while (p < v) p <<= 1; return p; }
    }
}
