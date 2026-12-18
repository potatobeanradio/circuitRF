// ================================================================
//  DpdPathCompensator.cs  —  source → node A compensation (DPD plane inside the circuit, "Case 2")
//
//  The characterisation must excite the whole DPD bandwidth (the predistorted u is ~5x the signal): a run with the
//  narrow reference leaves H unidentified outside the channel and the inverse then acts on noise there. Multisine
//  gives a flat, random-phase probe over a chosen band.
//  The DPD plane A is an interior node (e.g. the final stage's gate behind a driver or a match); the
//  predistorted signal must still enter at the source. Before the DPD loop, a low-drive run gives the
//  source drive s and the node voltage v_A; the source → A path is identified as a complex FIR with
//  centred lags (taps L, so a small delay either way is held):
//      v_A(n) ≈ Σ_{l} h_l s(n − l + L/4)            (least squares; lags −L/4 .. 3L/4−1)
//  and inverted on the periodic record, Tikhonov-regularised and normalised to the path's DC gain H(0):
//      C(f) = H(0) · conj H(f) / (|H(f)|² + λ |H(0)|²),   s = IFFT{ C(f) U(f) },
//  so that v_A ≈ H(0) · u: the DPD output u is what node A sees (in source units). With a mildly
//  nonlinear upstream path, a memory polynomial goes in front of the FIR inverse (Mp option): fitted on a run at
//  the operating drive as the post-inverse of what the FIR leaves, w ≈ MP(v_A(n + D)/H(0)) (D = residual delay + M/2,
//  so the window is centred); the FIR has taken the dispersion off, so a short memory suffices. Every iteration reports the residual
//      ρ = 10 log10( ‖v_A/G_A − u‖² / ‖u‖² )   (v_A aligned to u in delay and complex gain)
//  and the caller warns when ρ > −30 dB.
// ================================================================

using System;
using System.Numerics;
using RfCore.Signals;

namespace RfCore.Dpd
{
    public sealed class DpdPathCompensator
    {
        /// <summary>The fitted FIR taps (lags −L/4 .. 3L/4−1), in volts per source unit.</summary>
        public Complex[] H { get; }
        /// <summary>The path's DC gain Σh.</summary>
        public Complex H0 { get; }
        public double Lambda { get; }
        /// <summary>Fit NMSE of the FIR (dB).</summary>
        public double FitNmseDb { get; }
        /// <summary>Optional memory-polynomial inverse (replaces the FIR inverse when set).</summary>
        public DpdModel? Mp { get; private set; }
        /// <summary>Advance (samples) of the MP inverse: the path's delay plus half the MP memory, so the inverse sees v_A ahead
        /// of the drive that caused it (a causal path's inverse needs it).</summary>
        public int MpAdvance { get; private set; }

        private DpdPathCompensator(Complex[] h, double lambda, double fitDb)
        {
            H = h; Lambda = lambda; FitNmseDb = fitDb;
            Complex s = Complex.Zero; foreach (var v in h) s += v; H0 = s;
        }

        public static DpdPathCompensator Fit(Complex[] s, Complex[] vA, int taps = 32, double lambda = 1e-5)
        {
            if (s.Length != vA.Length) throw new ArgumentException("source and node records must have the same length");
            int n = s.Length, half = taps / 4;            // lags -L/4 .. 3L/4-1: a causal path's tail is longer than its lead
            var cols = new Complex[taps][];
            for (int l = 0; l < taps; l++)
            {
                int lag = l - half;
                var c = new Complex[n];
                for (int i = 0; i < n; i++) c[i] = s[((i - lag) % n + n) % n];
                cols[l] = c;
            }
            var r = DpdSolve.Solve(cols, vA);
            return new DpdPathCompensator(r.Coeffs, lambda, r.FitNmseDb);
        }

        private Complex Resp(double fNorm)
        {
            int half = H.Length / 4;
            Complex acc = Complex.Zero;
            for (int l = 0; l < H.Length; l++) acc += H[l] * Complex.FromPolarCoordinates(1, -2 * Math.PI * fNorm * (l - half));
            return acc;
        }

        /// <summary>The source drive that makes node A see H(0)·u.</summary>
        public Complex[] Apply(ReadOnlySpan<Complex> u)
        {
            var w = Mp is null ? u.ToArray() : Mp.Apply(Shift(u, MpAdvance), periodic: true);
            var U = Fft.Forward(w);
            int n = U.Length;
            double h0 = H0.Magnitude * H0.Magnitude;
            for (int k = 0; k < n; k++)
            {
                var hk = Resp((k <= n / 2 ? k : k - n) / (double)n);
                U[k] *= H0 * Complex.Conjugate(hk) / (hk.Magnitude * hk.Magnitude + Lambda * h0);
            }
            return Fft.Inverse(U);
        }

        /// <summary>The nonlinear option: a memory polynomial in front of the FIR inverse, fitted as the post-inverse of what is
        /// left after it - on a run at the operating drive where <paramref name="u"/> went into <see cref="Apply"/> (FIR only) and
        /// node A saw <paramref name="vA"/>: w ≈ MP(v_A(n + D) / H(0)). The FIR has taken the dispersion off, so the MP needs only
        /// a short memory; D (the residual delay + M/2) centres its window.</summary>
        public double FitMp(Complex[] u, Complex[] vA, DpdModelSpec spec)
        {
            if (Mp is not null) throw new InvalidOperationException("the MP inverse is already fitted");
            var al = DpdAlign.Align(u, vA, 32, periodic: true);
            MpAdvance = (int)Math.Round(al.DelaySamples) + spec.La / 2;
            var z = Shift(vA, MpAdvance);
            for (int i = 0; i < z.Length; i++) z[i] /= H0;
            var m = new DpdModel(spec);
            var r = m.Fit(z, u, null, 0, z.Length, periodic: true);
            Mp = m;
            return r.FitNmseDb;
        }

        /// <summary>A unit-power multisine of n samples: every FFT bin within ±bw/2 at the same magnitude, random phase (seeded).</summary>
        public static Complex[] Multisine(int n, double fs, double bwHz, int seed = 7)
        {
            var rng = new Random(seed);
            var X = new Complex[n];
            for (int k = 0; k < n; k++)
            {
                double f = (k <= n / 2 ? k : k - n) * fs / n;
                if (Math.Abs(f) <= bwHz / 2) X[k] = Complex.FromPolarCoordinates(1, 2 * Math.PI * rng.NextDouble());
            }
            var x = Fft.Inverse(X);
            double p = 0; foreach (var v in x) p += v.Real * v.Real + v.Imaginary * v.Imaginary;
            double sc = 1 / Math.Sqrt(p / n);
            for (int i = 0; i < n; i++) x[i] *= sc;
            return x;
        }

        /// <summary>x(n + d), periodic.</summary>
        private static Complex[] Shift(ReadOnlySpan<Complex> x, int d)
        {
            int n = x.Length;
            var y = new Complex[n];
            for (int i = 0; i < n; i++) y[i] = x[((i + d) % n + n) % n];
            return y;
        }

        /// <summary>Residual of node A against the wanted u (dB), after aligning delay and complex gain.</summary>
        public static double ResidualDb(ReadOnlySpan<Complex> u, ReadOnlySpan<Complex> vA, int maxLag = 32) =>
            DpdAlign.Align(u, vA, maxLag, periodic: true).NmseDb;
    }
}
