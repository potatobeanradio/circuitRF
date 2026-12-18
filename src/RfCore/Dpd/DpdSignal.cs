// ================================================================
//  DpdSignal.cs  —  the DPD reference record x(n), conditioned
//
//  A Signal Designer carrier comes with two spectral features that do not
//  belong in a DPD reference:
//    - the spectral-shaping floor (Shaping = -80 dBc): a flat shelf beside
//      the channel, which also sets an artificial ACPR floor;
//    - the native-rate band edge: the carrier is synthesised at its native
//      rate and band-limited-resampled, so its spectrum ends abruptly at
//      ±native/2 (a step).
//  BandLimit replaces both with one smooth roll-off: a periodic (whole
//  record) frequency-domain window
//      W(f) = 1                                          |f−fc| ≤ fp
//           = ½(1 + cos(π (|f−fc| − fp)/(fs_stop − fp)))  fp < |f−fc| < fs_stop
//           = 0                                          |f−fc| ≥ fs_stop
//  (raised cosine: continuous with a continuous slope, no step, no shelf),
//  fp at or just above the occupied half-bandwidth so the in-band symbols
//  are untouched, fs_stop inside the native band edge. The record stays
//  periodic, so the FILE carrier loops without a seam. Opt-in for the DPD
//  reference only; the Signal Designer's own records are not changed.
// ================================================================

using System;
using System.Collections.Generic;
using System.Numerics;
using RfCore.Signals;

namespace RfCore.Dpd
{
    public static class DpdSignal
    {
        /// <summary>The record <paramref name="x"/> (periodic, rate <paramref name="fs"/>) with a raised-cosine band limit:
        /// flat to <paramref name="passHalfHz"/> from <paramref name="centreHz"/>, zero from <paramref name="stopHalfHz"/>.</summary>
        public static Complex[] BandLimit(ReadOnlySpan<Complex> x, double fs, double passHalfHz, double stopHalfHz, double centreHz = 0)
        {
            if (!(stopHalfHz > passHalfHz) || passHalfHz <= 0) throw new ArgumentException("the band limit needs 0 < pass < stop");
            int n = x.Length;
            var X = Fft.Forward(x);
            for (int k = 0; k < n; k++)
            {
                int kk = k <= n / 2 ? k : k - n;
                double d = Math.Abs(kk * fs / n - centreHz);
                double wgt = d <= passHalfHz ? 1 : d >= stopHalfHz ? 0 : 0.5 * (1 + Math.Cos(Math.PI * (d - passHalfHz) / (stopHalfHz - passHalfHz)));
                X[k] *= wgt;
            }
            return Fft.Inverse(X);
        }

        /// <summary>The raised-cosine band limit of <see cref="BandLimit"/> around several carriers at once: each bin keeps
        /// the largest of the carriers' windows, so adjacent carriers' bands merge without a notch.</summary>
        public static Complex[] BandLimit(ReadOnlySpan<Complex> x, double fs, IReadOnlyList<(double CentreHz, double PassHalfHz, double StopHalfHz)> bands)
        {
            int n = x.Length;
            var X = Fft.Forward(x);
            for (int k = 0; k < n; k++)
            {
                double f = (k <= n / 2 ? k : k - n) * fs / n, wgt = 0;
                foreach (var b in bands)
                {
                    double d = Math.Abs(f - b.CentreHz);
                    double w = d <= b.PassHalfHz ? 1 : d >= b.StopHalfHz ? 0 : 0.5 * (1 + Math.Cos(Math.PI * (d - b.PassHalfHz) / (b.StopHalfHz - b.PassHalfHz)));
                    wgt = Math.Max(wgt, w);
                }
                X[k] *= wgt;
            }
            return Fft.Inverse(X);
        }

        /// <summary>
        /// The correction-bandwidth filter of a band-limited DPD (decision D14): -6 dB at ±bw/2 around
        /// <paramref name="centreHz"/>, a raised-cosine edge ±<paramref name="rolloff"/> of the half-width wide (never past
        /// the Nyquist edge), so the correction fades out instead of stopping. Applied to the predistorted u, to the observed y and to every basis column, so the model only
        /// acts inside the band [Yu, Guan, Zhu & Zhu, band-limited Volterra DPD, IEEE Trans. MTT 2012 — citation to be
        /// verified in docs/design/dpd.md references]. Null when <paramref name="bwHz"/> is not positive (full rate).
        /// </summary>
        public static Func<Complex[], Complex[]>? CorrectionFilter(double fs, double bwHz, double centreHz = 0, double rolloff = 0.1,
                                                                   double outOfBandWeight = 0, bool taperOutside = false)
        {
            if (!(bwHz > 0)) return null;
            // taperOutside: the whole band ±bw/2 is fully corrected and the raised cosine runs from bw/2 to (1 + r) bw/2;
            // otherwise bw/2 is the -6 dB point of a raised cosine from (1 - r) bw/2 to (1 + r) bw/2. Never past Nyquist.
            double half = bwHz / 2, r = Math.Clamp(rolloff, 0.01, 0.9);
            double pass = taperOutside ? half : (1 - r) * half, stop = Math.Min((1 + r) * half, fs / 2 - Math.Abs(centreHz));
            if (stop <= pass) pass = 0.5 * stop;
            double w0 = Math.Clamp(outOfBandWeight, 0, 1);
            if (w0 <= 0) return x => BandLimit(x, fs, pass, stop, centreHz);
            // weight 1 in band, falling smoothly to w0 outside: the fit still restrains the out-of-band response
            return x =>
            {
                var b = BandLimit(x, fs, pass, stop, centreHz);
                var r = new Complex[x.Length];
                for (int i = 0; i < r.Length; i++) r[i] = w0 * x[i] + (1 - w0) * b[i];
                return r;
            };
        }
    }
}
