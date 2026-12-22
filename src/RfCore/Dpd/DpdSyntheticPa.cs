// ================================================================
//  DpdSyntheticPa.cs  —  known plants for testing DPD without a circuit
//
//  Wiener-Hammerstein: FIR h1 → memoryless Saleh AM-AM / AM-PM → FIR h2
//    A(r) = αa r / (1 + βa r²),   Φ(r) = αp r² / (1 + βp r²)
//    [Saleh, IEEE Trans. Commun. 29(11), 1981, doi:10.1109/TCOM.1981.1094911]
//    (W-H structure: survey [Pedro & Maas, IEEE Trans. MTT 53(4), 2005,
//     doi:10.1109/TMTT.2005.845723]).
//  GMP truth: a DpdModel with known coefficients — the plant the GMP
//    identification must recover exactly.
//  Both are deterministic (no noise unless a seeded AWGN is asked for).
// ================================================================

using System;
using System.Numerics;

namespace RfCore.Dpd
{
    public sealed class WienerHammersteinPa
    {
        public Complex[] H1 { get; init; } = [Complex.One];
        public Complex[] H2 { get; init; } = [Complex.One];
        public double AlphaA { get; init; } = 2.0;
        public double BetaA { get; init; } = 1.0;
        public double AlphaP { get; init; } = Math.PI / 3;
        public double BetaP { get; init; } = 1.0;
        public bool Periodic { get; init; } = true;

        /// <summary>The default test plant: short complex FIRs on both sides of a Saleh nonlinearity.</summary>
        public static WienerHammersteinPa Default() => new()
        {
            H1 = [new(1, 0), new(0.12, -0.05), new(-0.03, 0.02)],
            H2 = [new(1, 0), new(-0.08, 0.03), new(0.02, 0)],
        };

        /// <summary>Small-signal complex gain: αa · Σh1 · Σh2.</summary>
        public Complex SmallSignalGain
        {
            get
            {
                Complex s1 = Complex.Zero, s2 = Complex.Zero;
                foreach (var h in H1) s1 += h;
                foreach (var h in H2) s2 += h;
                return AlphaA * s1 * s2;
            }
        }

        public Complex[] Run(ReadOnlySpan<Complex> u)
        {
            var a = Fir(u, H1, Periodic);
            for (int i = 0; i < a.Length; i++)
            {
                double r = a[i].Magnitude;
                if (r == 0) continue;
                double amp = AlphaA * r / (1 + BetaA * r * r);
                double ph = AlphaP * r * r / (1 + BetaP * r * r);
                a[i] = Complex.FromPolarCoordinates(amp, a[i].Phase + ph);
            }
            return Fir(a, H2, Periodic);
        }

        private static Complex[] Fir(ReadOnlySpan<Complex> x, Complex[] h, bool periodic)
        {
            int n = x.Length;
            var y = new Complex[n];
            for (int i = 0; i < n; i++)
            {
                Complex acc = Complex.Zero;
                for (int k = 0; k < h.Length; k++)
                {
                    int s = i - k;
                    if (s < 0) { if (!periodic) continue; s += n; }
                    acc += h[k] * x[s];
                }
                y[i] = acc;
            }
            return y;
        }
    }

    public static class DpdTruth
    {
        /// <summary>A GMP plant with seeded coefficients: 1 on the linear term, the others drawn uniformly in phase with
        /// magnitude <paramref name="scale"/>·0.5^(k + l + |m|) so higher orders and deeper memory weigh less.</summary>
        public static DpdModel Gmp(DpdModelSpec spec, int seed, double scale = 0.1)
        {
            var m = new DpdModel(spec);
            var rng = new Random(seed);
            var c = new Complex[m.CoeffCount];
            for (int j = 0; j < c.Length; j++)
            {
                var t = m.Basis.Terms[j];
                if (t.IsLinear) { c[j] = Complex.One; continue; }
                double mag = scale * Math.Pow(0.5, t.K + t.L + Math.Abs(t.M)) * (0.5 + rng.NextDouble());
                double ph = 2 * Math.PI * rng.NextDouble();
                c[j] = Complex.FromPolarCoordinates(mag, ph);
            }
            m.SetCoeffs(c);
            return m;
        }
    }
}
