// ================================================================
//  DpdMetrics.cs  —  the DPD figures of merit not already in SignalMeasure
//
//  NMSE (dB) = 10 log10( Σ|y_a(n) − x(n)|² / Σ|x(n)|² ), y_a = y aligned
//    to x in delay (fractional) and complex gain (DpdAlign), the record
//    ends (filter half-width + maxLag) left out when not periodic.
//    This is the PA output against the ORIGINAL x, not against its own
//    drive (SignalMeasure.Align does the latter, integer lag only).
//  AM-AM / AM-PM: instantaneous gain |y/u| (dB) and phase ∠(y/u) (deg)
//    of time-aligned samples, binned on input power (dB, 0.5 dB bins
//    by default), mean of the complex ratio per bin.
//  Mean power: 10 log10 mean|x|² (dB, the record's own scale); the
//    caller adds the impedance / unit (SignalMeasure.MeanPowerDbm).
//  PSD, ACLR, PAPR, CCDF: SignalMeasure, unchanged, so the no-DPD numbers
//    equal the envelope's own.
// ================================================================

using System;
using System.Collections.Generic;
using System.Numerics;

namespace RfCore.Dpd
{
    public sealed record DpdAmPm(double[] PinDb, double[] GainDb, double[] PhaseDeg, int[] Count);

    public static class DpdMetrics
    {
        public static double MeanPower(ReadOnlySpan<Complex> x)
        {
            double p = 0;
            foreach (var v in x) p += v.Real * v.Real + v.Imaginary * v.Imaginary;
            return p / Math.Max(1, x.Length);
        }

        public static double MeanPowerDb(ReadOnlySpan<Complex> x) => 10 * Math.Log10(Math.Max(MeanPower(x), 1e-300));

        /// <summary>Whether what a DPD left is held by its own sample rate: flat from beside the carriers out to the edge of the band it runs at, with far more there before it. The amplifier's
        /// regrowth is then wider than that band, cannot be taken off and folds back as a floor, which no more memory, zones or iterations lower.</summary>
        /// <param name="psdBefore">The output without DPD, dB on any scale; <paramref name="psdAfter"/> with it, on the same.</param>
        /// <param name="low">Where the carriers begin and <paramref name="high"/> where they end, Hz, as <paramref name="freq"/>.</param>
        public static bool HeldByRate(double[] freq, double[] psdBefore, double[] psdAfter, double low, double high, double rate)
        {
            double wide = high - low;
            double Mean(double[] psd, Func<double, bool> where)
            {
                double sum = 0; int n = 0;
                for (int i = 0; i < freq.Length; i++) if (where(freq[i])) { sum += Math.Pow(10, psd[i] / 10); n++; }
                return n == 0 ? double.NaN : 10 * Math.Log10(sum / n);
            }
            bool Beside(double f) => f < low - 0.05 * wide && f > low - 0.5 * wide || f > high + 0.05 * wide && f < high + 0.5 * wide;
            bool Edge(double f) => Math.Abs(f) > 0.40 * rate && Math.Abs(f) < 0.47 * rate && (f < low - 0.5 * wide || f > high + 0.5 * wide);
            double floor = Mean(psdAfter, Edge), beside = Mean(psdAfter, Beside);
            return beside - Mean(psdAfter, f => f > low && f < high) > -55 && floor > beside - 1.5 && Mean(psdBefore, Edge) > floor + 3;
        }

        /// <summary>NMSE (dB) of <paramref name="y"/> against the reference <paramref name="x"/> after delay and gain alignment.</summary>
        public static double NmseDb(ReadOnlySpan<Complex> x, ReadOnlySpan<Complex> y, int maxLag = 32, bool periodic = false)
            => DpdAlign.Align(x, y, maxLag, periodic).NmseDb;

        /// <summary>The Welch segment a DPD record's spectrum and ACLR are read with: bins of 30 kHz or finer at any rate, 8192 at
        /// least. A fixed 8192 gave 480 kHz bins at 3.93 GS/s, whose window leakage across a 20 MHz carrier's guard band read a
        /// clean signal's ACPR as -65 dBc.</summary>
        public static int SpectrumLength(double rateHz)
        {
            int n = 8192;
            while (rateHz / n > 30.001e3 && n < 1 << 20) n *= 2;
            return n;
        }

        /// <summary>NMSE (dB) of two records already on the same time base and scale.</summary>
        public static double NmseDbAligned(ReadOnlySpan<Complex> x, ReadOnlySpan<Complex> y, int from = 0, int to = -1)
        {
            if (to < 0) to = Math.Min(x.Length, y.Length);
            double e = 0, s = 0;
            for (int i = from; i < to; i++)
            {
                var d = y[i] - x[i];
                e += d.Real * d.Real + d.Imaginary * d.Imaginary;
                s += x[i].Real * x[i].Real + x[i].Imaginary * x[i].Imaginary;
            }
            return 10 * Math.Log10(Math.Max(e, 1e-300) / Math.Max(s, 1e-300));
        }

        /// <summary>Binned AM-AM / AM-PM of time-aligned input <paramref name="u"/> and output <paramref name="y"/>.</summary>
        public static DpdAmPm AmPm(ReadOnlySpan<Complex> u, ReadOnlySpan<Complex> y, double binDb = 0.5, double floorDb = -40)
        {
            double pmax = 0;
            for (int i = 0; i < u.Length; i++) pmax = Math.Max(pmax, u[i].Real * u[i].Real + u[i].Imaginary * u[i].Imaginary);
            double top = 10 * Math.Log10(Math.Max(pmax, 1e-300));
            double bottom = top + floorDb;
            int nb = (int)Math.Ceiling((top - bottom) / binDb) + 1;
            var sum = new Complex[nb]; var cnt = new int[nb];
            for (int i = 0; i < u.Length; i++)
            {
                double p = u[i].Real * u[i].Real + u[i].Imaginary * u[i].Imaginary;
                if (p <= 0) continue;
                double pdb = 10 * Math.Log10(p);
                if (pdb < bottom) continue;
                int b = Math.Min(nb - 1, (int)((pdb - bottom) / binDb));
                sum[b] += y[i] / u[i];
                cnt[b]++;
            }
            var pin = new List<double>(); var g = new List<double>(); var ph = new List<double>(); var c = new List<int>();
            for (int b = 0; b < nb; b++)
            {
                if (cnt[b] == 0) continue;
                var r = sum[b] / cnt[b];
                pin.Add(bottom + (b + 0.5) * binDb);
                g.Add(20 * Math.Log10(Math.Max(r.Magnitude, 1e-300)));
                ph.Add(r.Phase * 180 / Math.PI);
                c.Add(cnt[b]);
            }
            return new DpdAmPm([.. pin], [.. g], [.. ph], [.. c]);
        }
    }
}
