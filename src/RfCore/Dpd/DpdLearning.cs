// ================================================================
//  DpdLearning.cs  —  drive setting (Pin / target Pout) and indirect learning
//
//  Drive (design decision D10). The user gives either the input drive
//  (used as given) or a target output power, which is reached
//  APPROXIMATELY in one step, never by a matching loop:
//    1. one probe run at a guessed drive;
//    2. its time-aligned samples give the plant's instantaneous AM-AM /
//       AM-PM (DpdMetrics.AmPm, complex gain per input-power bin);
//    3. the input record is scaled through that curve (memoryless: gain
//       interpolated in dB and degrees between bins; above the top bin
//       the output magnitude is held at the top bin's, i.e. saturation)
//       and the scale whose PREDICTED mean output power equals the
//       target is found by bisection — no further circuit runs;
//    4. the real run goes ahead at that drive; the caller reports the
//       target and the actual Pout. Memory and bias effects are what the
//       one-shot estimate leaves out (a few tenths of a dB).
//
//  Indirect learning architecture (ILA) [Eun & Powers, IEEE Trans.
//  Signal Process. 45(1), 1997, doi:10.1109/78.552219]:
//    u₀ = x, y₀ = PA(u₀); D, G from y₀ against x;
//    each iteration: train the post-inverse on z = y_k(n+D)/G → u_k over
//    the training rows, copy it to the predistorter (c ← c + μ(c_fit − c),
//    μ = 1 is the classic copy), u_{k+1} = DPD(x), y_{k+1} = PA(u_{k+1});
//    stop at Iterations, when |ΔNMSE| < StopDeltaNmseDb, or when the validation NMSE is RollbackDb worse than
//    the best iteration — the best iteration is returned (ILA can drift once the PA peaks reach saturation).
//  Correction bandwidth (D14): with CorrectionBandwidthHz set, the observed y and every basis column are weighted to it
//  (DpdSignal.CorrectionFilter), and so is u: fully corrected over ±bw/2, then a wide raised-cosine taper to zero at
//  ±1.5 bw/2, so the correction fades into the PA's own skirt with no step and u adds nothing beyond the band (left
//  free, a strongly nonlinear PA's model spreads a broadband floor). ILC likewise.
//  Direct learning architecture (DLA) [Zhou & DeBrunner, IEEE Trans. Signal Process. 55(1), 2007,
//  doi:10.1109/TSP.2006.882058], here as damped Gauss-Newton on the DPD coefficients: each iteration fits a
//  memoryless forward model z = u·f(|u|) to the latest run (u → y/G), takes its Wirtinger derivatives
//  A = ∂z/∂u = f + |u| f'/2 and B = ∂z/∂u* = u² f' / (2|u|), and solves the widely linear step
//  e = x − y/G ≈ A·Φ(x)Δc + B·conj(Φ(x)Δc)   (B dropped when |B| ≪ |A|, i.e. no AM-PM to speak of)
//  in least squares with Re Δc and Im Δc as separate real unknowns (the map is not complex-linear in Δc); then c ← c + μΔc and u = Φ(x)c. The error is the true plant's, so the
//  model's mismatch only slows the convergence; it does not bias the result as ILA's post-inverse can.
//  Pruning (Prune = Omp | Lasso): before the first iteration the full basis of the post-inverse (y₀/G → x) is
//  reduced to PruneTerms terms (DpdSolve.Omp / Lasso, the identity term always kept); the loop then runs on
//  that subset.
//  Gain G (normalisation): TargetPout = the average gain at the drive
//  (|G|² = Py/Px, phase of the LS gain) — the linearised output then has
//  the no-DPD mean power, so the before/after comparison is at matched
//  Pout without re-running; SmallSignal = the LS gain of the samples
//  10 dB or more below the mean power; PeakPreserving = max|y| / max|x|.
//  For SmallSignal / PeakPreserving with a TargetOutputPower, x is
//  rescaled once by √(P_target / (|G|²·Px)) before the first DPD
//  iteration (the same one-shot rule, no loop).
// ================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using RfCore.Signals;

namespace RfCore.Dpd
{
    public enum DpdDriveMode { Pin, Pout }
    public enum DpdPrune { None, Omp, Lasso }
    public enum DpdGainMode { TargetPout, SmallSignal, PeakPreserving }

    public sealed record DpdDriveEstimate(double Scale, double PredictedMeanPower, double ProbeMeanPower);

    public static class DpdDrive
    {
        /// <summary>The scale that gives <paramref name="x"/> the mean power <paramref name="pin"/> (linear).</summary>
        public static double ScaleForPin(ReadOnlySpan<Complex> x, double pin) => Math.Sqrt(pin / DpdMetrics.MeanPower(x));

        /// <summary>
        /// One-shot drive for a target mean output power: <paramref name="probeIn"/> / <paramref name="probeOut"/> are the
        /// probe run's input and output (time-aligned, same length); <paramref name="x"/> is the record to be scaled.
        /// Returns the scale for x whose predicted mean output power is <paramref name="targetPout"/> (linear).
        /// </summary>
        public static DpdDriveEstimate ScaleForPout(ReadOnlySpan<Complex> x, ReadOnlySpan<Complex> probeIn,
                                                    ReadOnlySpan<Complex> probeOut, double targetPout)
        {
            var curve = DpdMetrics.AmPm(probeIn, probeOut, binDb: 0.25, floorDb: -50);
            if (curve.PinDb.Length < 2) throw new ArgumentException("the probe run gives no AM-AM curve");
            double[] pin = curve.PinDb, g = curve.GainDb, ph = curve.PhaseDeg;
            double topOutDb = pin[^1] + g[^1];
            var xa = x.ToArray();

            double Predict(double s)
            {
                double acc = 0;
                for (int i = 0; i < xa.Length; i++)
                {
                    double p = s * s * (xa[i].Real * xa[i].Real + xa[i].Imaginary * xa[i].Imaginary);
                    if (p <= 0) continue;
                    double pdb = 10 * Math.Log10(p), outDb;
                    if (pdb >= pin[^1]) outDb = topOutDb;                    // saturation above the probe's range
                    else if (pdb <= pin[0]) outDb = pdb + g[0];
                    else
                    {
                        int k = Array.BinarySearch(pin, pdb);
                        if (k < 0) k = ~k;
                        double t = (pdb - pin[k - 1]) / (pin[k] - pin[k - 1]);
                        outDb = pdb + g[k - 1] + t * (g[k] - g[k - 1]);
                    }
                    acc += Math.Pow(10, outDb / 10);
                }
                return acc / xa.Length;
            }

            double lo = -6, hi = 6;      // log10 of the scale
            for (int it = 0; it < 200 && hi - lo > 1e-9; it++)
            {
                double mid = 0.5 * (lo + hi);
                if (Predict(Math.Pow(10, mid)) < targetPout) lo = mid; else hi = mid;
            }
            double scale = Math.Pow(10, 0.5 * (lo + hi));
            return new DpdDriveEstimate(scale, Predict(scale), DpdMetrics.MeanPower(probeOut));
        }
    }

    /// <summary>The compression point read off a probe run's instantaneous AM-AM (powers in dB of the record's units).</summary>
    public sealed record DpdCompressionPoint(double CompressionDb, bool ReferredToPeakGain, double SmallSignalGainDb, double PeakGainDb,
                                             double PinInstDb, double PoutInstDb);

    public static class DpdCompression
    {
        /// <summary>
        /// Test drive rule (design decision D11): find the instantaneous output power at <paramref name="compressionDb"/> of
        /// gain compression on the probe run's AM-AM, then back off by the signal's PAPR: target mean Pout =
        /// P_comp − PAPR(x). Compression is referred to the small-signal gain (mean gain of the five lowest-power bins that hold
        /// 20 samples or more), or to the peak gain when <paramref name="referToPeakGain"/> (a PA with gain expansion).
        /// The probe must be driven past that compression; <paramref name="probeOut"/> is time-aligned to <paramref name="probeIn"/>
        /// and in the same power units (√W or the record's own scale).
        /// </summary>
        public static DpdCompressionPoint Find(ReadOnlySpan<Complex> probeIn, ReadOnlySpan<Complex> probeOut, double compressionDb = 4,
                                               bool referToPeakGain = false)
        {
            // the probe input through the PA's own linear response (a short FIR fitted on the low-amplitude samples): with
            // widely spaced carriers the instantaneous AM-AM's low bins (carriers cancelling) otherwise see the uncancelled
            // dispersion, not the small-signal gain, and the compression point is read tens of dB too low. A PA without linear
            // memory gives a one-tap FIR and the same curve.
            var c = DpdMetrics.AmPm(LinearEquivalent(probeIn, probeOut), probeOut, binDb: 0.25, floorDb: -50);
            double[] pin = c.PinDb, g = c.GainDb;
            if (pin.Length < 8) throw new ArgumentException("the probe run gives no AM-AM curve");
            // small-signal gain: the five lowest-power bins that hold at least 20 samples (a deep probe's bins 25 dB below its top
            // can already sit in a PA's expansion region, so the lowest populated bins are used, not a fixed distance from the top)
            double sum = 0; int n = 0;
            for (int i = 0; i < pin.Length && n < 5; i++) if (c.Count[i] >= 20) { sum += g[i]; n++; }
            if (n == 0) for (int i = 0; i < Math.Min(5, pin.Length); i++) { sum += g[i]; n++; }
            double gss = sum / n;
            int ipk = 0;
            for (int i = 0; i < g.Length; i++) if (c.Count[i] >= 5 && g[i] > g[ipk]) ipk = i;
            double gpk = g[ipk];
            double target = (referToPeakGain ? gpk : gss) - compressionDb;
            // the crossing nearest the top of the curve: a probe's low bins can scatter (widely spaced carriers cancelling), and a
            // scattered bin must not be taken for compression
            for (int i = g.Length - 1; i >= 1; i--)
            {
                if (g[i] > target || g[i - 1] <= target) continue;
                double t = (target - g[i - 1]) / (g[i] - g[i - 1]);
                double pi = pin[i - 1] + t * (pin[i] - pin[i - 1]);
                return new DpdCompressionPoint(compressionDb, referToPeakGain, gss, gpk, pi, pi + target);
            }
            throw new ArgumentException($"the probe run does not reach {compressionDb:0.#} dB of compression: drive it harder");
        }

        /// <summary><paramref name="x"/> filtered by the LS FIR (lags −8..8, periodic) that maps its low-amplitude samples
        /// (|x| below half its RMS) to <paramref name="y"/>, rescaled to the power of x.</summary>
        internal static Complex[] LinearEquivalent(ReadOnlySpan<Complex> x, ReadOnlySpan<Complex> y)
        {
            int n = x.Length;
            const int half = 8;
            double rms = Math.Sqrt(DpdMetrics.MeanPower(x));
            var rows = new List<int>();
            for (int i = 0; i < n; i++) if (x[i].Magnitude < 0.5 * rms) rows.Add(i);
            if (rows.Count < 64 * (2 * half + 1)) return x.ToArray();
            var cols = new Complex[2 * half + 1][];
            var d = new Complex[rows.Count];
            for (int r = 0; r < rows.Count; r++) d[r] = y[rows[r]];
            for (int l = -half; l <= half; l++)
            {
                var col = new Complex[rows.Count];
                for (int r = 0; r < rows.Count; r++) col[r] = x[((rows[r] - l) % n + n) % n];
                cols[l + half] = col;
            }
            var h = DpdSolve.Solve(cols, d).Coeffs;
            var xf = new Complex[n];
            for (int i = 0; i < n; i++)
            {
                Complex acc = Complex.Zero;
                for (int l = -half; l <= half; l++) acc += h[l + half] * x[((i - l) % n + n) % n];
                xf[i] = acc;
            }
            double p = DpdMetrics.MeanPower(xf);
            if (!(p > 0)) return x.ToArray();
            double s = rms / Math.Sqrt(p);
            for (int i = 0; i < n; i++) xf[i] *= s;
            return xf;
        }

        /// <summary>The D11 target mean output power (dB, record units): P_comp − PAPR of <paramref name="x"/> at <paramref name="prob"/>.</summary>
        public static double TargetPoutDb(DpdCompressionPoint cp, ReadOnlySpan<Complex> x, double prob = 1e-4)
            => cp.PoutInstDb - SignalMeasure.PaprDb(x, prob);
    }

    public sealed record DpdIlaOptions
    {
        public required DpdModelSpec Model { get; init; }
        public DpdSolveOptions Solver { get; init; } = new();
        public int Iterations { get; init; } = 5;
        public double StopDeltaNmseDb { get; init; } = 0.2;
        /// <summary>Leading fraction of the record used for training; the rest is the validation set.</summary>
        public double TrainFraction { get; init; } = 0.5;
        public bool Periodic { get; init; } = true;
        public int MaxLag { get; init; } = 32;
        public DpdGainMode GainMode { get; init; } = DpdGainMode.TargetPout;
        /// <summary>Copy step μ of the post-inverse into the predistorter (1 = classic ILA).</summary>
        public double Step { get; init; } = 1.0;
        /// <summary>Mean output power to aim for with SmallSignal / PeakPreserving gain (linear); null = keep x's scale.</summary>
        public double? TargetOutputPower { get; init; }
        /// <summary>Stop when the validation NMSE is this much worse than the best iteration so far, and return the best
        /// iteration (its coefficients, u and y). NaN = never stop on degradation, return the last iteration.</summary>
        public double RollbackDb { get; init; } = 0.5;
        /// <summary>Sample rate of the records (Hz); needed with <see cref="CorrectionBandwidthHz"/>.</summary>
        public double SampleRateHz { get; init; } = double.NaN;
        /// <summary>Correction bandwidth (D14): u, the observed y and the basis are band-limited to it; NaN = full rate.</summary>
        public double CorrectionBandwidthHz { get; init; } = double.NaN;
        /// <summary>Raised-cosine edge of the correction band, fraction of the half-width on each side of bw/2.</summary>
        public double CorrectionRolloff { get; init; } = 0.5;
        /// <summary>Also band-limit the predistorted u (a hard actuator band, as a DAC filter would): true cuts u at the band
        /// edge and leaves a step in the output spectrum; false (the default) uses the band only for the observation and
        /// the fit, so u keeps its full bandwidth and the spectrum stays smooth.</summary>
        public bool CorrectionLimitsU { get; init; } = true;
        /// <summary>The whole correction band is fully corrected and the taper lies outside it (from bw/2 to (1 + roll-off)
        /// bw/2); false puts bw/2 at the taper's -6 dB point.</summary>
        public bool CorrectionTaperOutside { get; init; } = true;
        /// <summary>Weight of the fit outside the correction band (0..1): a small value keeps the DPD from making the
        /// out-of-band spectrum worse than the PA's own while it corrects inside the band.</summary>
        public double CorrectionOutOfBandWeight { get; init; }
        /// <summary>The most |u| the predistorter may play; a sample above it keeps its phase and is held there.</summary>
        public double MaxAmplitude { get; init; } = double.PositiveInfinity;
        /// <summary>Term selection before the first iteration (see the header).</summary>
        public DpdPrune Prune { get; init; } = DpdPrune.None;
        /// <summary>Terms kept by the selection.</summary>
        public int PruneTerms { get; init; } = 16;
    }

    public sealed record DpdIterationLog(int Iteration, double NmseValDb, double NmseTrainDb, double FitNmseDb,
                                         double CondPhi, double CoeffNorm, double Lambda, double PoutDb);

    public sealed class DpdIlaResult
    {
        public required DpdModel Model { get; init; }
        public required Complex Gain { get; init; }
        public required double DelaySamples { get; init; }
        /// <summary>The drive actually used for the DPD state (x, rescaled when TargetOutputPower asked for it).</summary>
        public required Complex[] X { get; init; }
        public required Complex[] Y0 { get; init; }
        public required Complex[] U { get; init; }
        public required Complex[] Y { get; init; }
        public required IReadOnlyList<DpdIterationLog> Log { get; init; }
        public required int TrainEnd { get; init; }
        /// <summary>The iteration returned (the best validation NMSE when RollbackDb is set).</summary>
        public int BestIteration { get; init; }
    }

    public static class DpdIla
    {
        /// <summary>Runs the ILA loop around <paramref name="plant"/> (u → y, same length and time base).</summary>
        public static DpdIlaResult Run(Func<Complex[], Complex[]> plant, ReadOnlySpan<Complex> x0, DpdIlaOptions o) =>
            RunCore(plant, x0, o, direct: false);

        /// <summary>Selects <paramref name="terms"/> terms of <paramref name="spec"/> for the fit of z → d over the given rows
        /// (OMP or LASSO on the full basis; the identity term is kept). Returns the pruned spec.</summary>
        public static DpdModelSpec Prune(DpdModelSpec spec, DpdPrune how, int terms, Complex[] z, Complex[] d, int start, int count,
                                         bool periodic, Func<Complex[], Complex[]>? columnFilter = null)
        {
            if (how == DpdPrune.None) return spec;
            var full = new DpdBasis(spec with { Keep = null });
            if (terms >= full.Count) return spec with { Keep = null };
            Complex[][] cols;
            if (columnFilter is null) cols = full.Columns(z, start, count, periodic);
            else
            {
                var all = full.Columns(z, 0, z.Length, true);
                cols = [.. all.Select(c => columnFilter(c).AsSpan(start, count).ToArray())];
            }
            var target = d.AsSpan(start, count);
            var sel = how == DpdPrune.Omp ? DpdSolve.Omp(cols, target, terms, full.IdentityIndex)
                                          : DpdSolve.Lasso(cols, target, terms, full.IdentityIndex);
            return spec with { Keep = sel.Keep };
        }

        internal static DpdIlaResult RunCore(Func<Complex[], Complex[]> plant, ReadOnlySpan<Complex> x0, DpdIlaOptions o, bool direct)
        {
            o = o with { Model = o.Model.ForInput(x0) };
            int n = x0.Length;
            var x = x0.ToArray();
            var model = new DpdModel(o.Model);
            int margin = o.Periodic ? 0 : o.MaxLag + DpdAlign.SincHalfTaps + model.Basis.MaxLag + 2;
            int trainEnd = (int)Math.Round(n * Math.Clamp(o.TrainFraction, 0.05, 1.0));
            int trainStart = o.Periodic ? 0 : margin;
            int valStart = o.TrainFraction >= 1.0 ? trainStart : trainEnd, valEnd = n - margin;

            var y0 = plant(x);
            var a0 = DpdAlign.Align(x, y0, o.MaxLag, o.Periodic);
            double D = a0.DelaySamples;
            var y0a = DpdAlign.Undo(y0, a0, o.Periodic, divideGain: false);
            Complex G = GainOf(o.GainMode, x, y0a, a0.Gain);

            if (o.GainMode != DpdGainMode.TargetPout && o.TargetOutputPower is double pt)
            {
                double s = Math.Sqrt(pt / (G.Magnitude * G.Magnitude * DpdMetrics.MeanPower(x)));
                for (int i = 0; i < n; i++) x[i] *= s;
            }

            var log = new List<DpdIterationLog>();
            var u = (Complex[])x.Clone();
            var y = y0;
            if (o.GainMode != DpdGainMode.TargetPout && o.TargetOutputPower is not null) y = plant(u);
            var bl = double.IsNaN(o.CorrectionBandwidthHz) ? null
                   : DpdSignal.CorrectionFilter(o.SampleRateHz, o.CorrectionBandwidthHz, 0, o.CorrectionRolloff, o.CorrectionOutOfBandWeight,
                                                o.CorrectionTaperOutside);
            if (bl is not null && (!o.Periodic || double.IsNaN(o.SampleRateHz)))
                throw new ArgumentException("a correction bandwidth needs a periodic record and its sample rate");
            Complex[] Obs(Complex[] yk)                      // y on x's time base and scale, inside the correction band
            {
                var ya = DpdAlign.Undo(yk, new DpdAlignResult(D, G, 0), o.Periodic, divideGain: true);
                return bl is null ? ya : bl(ya);
            }
            double Nmse(Complex[] yk, int from, int to) => DpdMetrics.NmseDbAligned(x, Obs(yk), from, to);
            log.Add(new DpdIterationLog(0, Nmse(y, valStart, valEnd), Nmse(y, trainStart, trainEnd), double.NaN,
                                        double.NaN, double.NaN, double.NaN, DpdMetrics.MeanPowerDb(y)));
            double prev = log[0].NmseValDb;

            if (o.Prune != DpdPrune.None)
            {
                var z0 = Obs(y);
                int ps = Math.Max(trainStart, o.Periodic ? 0 : model.Basis.MaxLag);
                int pe = Math.Min(trainEnd, n - (o.Periodic ? 0 : model.Basis.MaxLead + margin));
                model = new DpdModel(Prune(o.Model, o.Prune, o.PruneTerms, z0, u, ps, pe - ps, o.Periodic, bl));
            }
            var spec = model.Spec;
            Complex[][]? phiX = direct ? model.Basis.Columns(x, 0, n, o.Periodic) : null;

            var c = DpdModel.Identity(model.Basis);
            var best = (k: 0, nmse: log[0].NmseValDb, c: (Complex[])c.Clone(), u: (Complex[])u.Clone(), y: y);
            for (int k = 1; k <= o.Iterations; k++)
            {
                var z = Obs(y);
                int fitStart = Math.Max(trainStart, o.Periodic ? 0 : model.Basis.MaxLag);
                int fitEnd = Math.Min(trainEnd, n - (o.Periodic ? 0 : model.Basis.MaxLead + margin));
                DpdSolveResult fit;
                if (!direct)
                {
                    var post = new DpdModel(spec);
                    fit = post.Fit(z, u, o.Solver, fitStart, fitEnd - fitStart, o.Periodic, bl);
                    for (int j = 0; j < c.Length; j++) c[j] += o.Step * (post.Coeffs[j] - c[j]);
                }
                else
                {
                    var zFull = DpdAlign.Undo(y, new DpdAlignResult(D, G, 0), o.Periodic, divideGain: true);
                    fit = DlaStep(phiX!, x, u, zFull, z, fitStart, fitEnd - fitStart, o.Solver, bl, out var dc);
                    for (int j = 0; j < c.Length; j++) c[j] += o.Step * dc[j];
                }
                model.SetCoeffs(c);
                u = model.Apply(x, o.Periodic);
                if (bl is not null && o.CorrectionLimitsU)
                    u = DpdSignal.CorrectionFilter(o.SampleRateHz, o.CorrectionBandwidthHz, 0, o.CorrectionRolloff, 0, o.CorrectionTaperOutside)!(u);
                for (int i = 0; i < u.Length; i++) if (u[i].Magnitude is var m && m > o.MaxAmplitude) u[i] *= o.MaxAmplitude / m;
                y = plant(u);
                double nv = Nmse(y, valStart, valEnd);
                log.Add(new DpdIterationLog(k, nv, Nmse(y, trainStart, trainEnd), fit.FitNmseDb, fit.CondPhi, fit.CoeffNorm,
                                            fit.Lambda, DpdMetrics.MeanPowerDb(y)));
                if (nv < best.nmse) best = (k, nv, (Complex[])c.Clone(), u, y);
                if (!double.IsNaN(o.RollbackDb) && nv > best.nmse + o.RollbackDb) break;     // getting worse: stop, keep the best
                if (Math.Abs(nv - prev) < o.StopDeltaNmseDb) break;
                prev = nv;
            }
            if (!double.IsNaN(o.RollbackDb)) { model.SetCoeffs(best.c); u = best.u; y = best.y; }
            return new DpdIlaResult
            {
                Model = model, Gain = G, DelaySamples = D, X = x, Y0 = y0, U = u, Y = y, Log = log, TrainEnd = trainEnd,
                BestIteration = double.IsNaN(o.RollbackDb) ? log.Count - 1 : best.k,
            };
        }

        /// <summary>One damped Gauss-Newton direction (DLA, see the file header): <paramref name="zFull"/> = y/G aligned (no band
        /// limit) for the forward fit, <paramref name="zObs"/> the observed error side (band-limited when a correction band is set).</summary>
        private static DpdSolveResult DlaStep(Complex[][] phiX, Complex[] x, Complex[] u, Complex[] zFull, Complex[] zObs, int start, int count,
                                              DpdSolveOptions solver, Func<Complex[], Complex[]>? bl, out Complex[] dc)
        {
            int n = x.Length, p = phiX.Length;
            // forward memoryless model z = u f(|u|), f(r) = Σ a_k r^k, k = 0..Kf-1
            const int kf = 7;
            var fc = new Complex[kf][];
            for (int k = 0; k < kf; k++)
            {
                var col = new Complex[count];
                for (int r = 0; r < count; r++) { var v = u[start + r]; col[r] = k == 0 ? v : v * Math.Pow(v.Magnitude, k); }
                fc[k] = col;
            }
            var fwd = DpdSolve.Solve(fc, zFull.AsSpan(start, count), new DpdSolveOptions { Solver = DpdSolver.Ridge, Lambda = 1e-10 });
            var A = new Complex[n]; var B = new Complex[n];
            double sa = 0, sb = 0;
            for (int i = 0; i < n; i++)
            {
                double r = u[i].Magnitude;
                Complex f = Complex.Zero, fp = Complex.Zero;
                for (int k = 0; k < kf; k++)
                {
                    f += fwd.Coeffs[k] * Math.Pow(r, k);
                    if (k > 0) fp += fwd.Coeffs[k] * k * Math.Pow(r, k - 1);
                }
                A[i] = f + 0.5 * r * fp;
                B[i] = r > 0 ? u[i] * u[i] * fp / (2 * r) : Complex.Zero;
                sa += A[i].Magnitude * A[i].Magnitude; sb += B[i].Magnitude * B[i].Magnitude;
            }
            bool wide = sb > 1e-6 * sa;
            // columns: A·φ_j (dz per unit Δc_j when B = 0); with B, the exact real problem: ∂z/∂Re Δc_j = Aφ + B conj φ,
            // ∂z/∂Im Δc_j = i(Aφ − B conj φ), solved over stacked [Re; Im] rows with real unknowns
            var cols = new Complex[wide ? 2 * p : p][];
            for (int j = 0; j < p; j++)
            {
                var cr = new Complex[n];
                var ci = wide ? new Complex[n] : null;
                for (int i = 0; i < n; i++)
                {
                    var af = A[i] * phiX[j][i];
                    if (!wide) { cr[i] = af; continue; }
                    var bf = B[i] * Complex.Conjugate(phiX[j][i]);
                    cr[i] = af + bf;
                    ci![i] = Complex.ImaginaryOne * (af - bf);
                }
                cols[j] = cr;
                if (wide) cols[p + j] = ci!;
            }
            if (bl is not null) for (int j = 0; j < cols.Length; j++) cols[j] = bl(cols[j]);
            var e = new Complex[count];
            for (int r = 0; r < count; r++) e[r] = x[start + r] - zObs[start + r];
            DpdSolveResult res;
            dc = new Complex[p];
            if (!wide)
            {
                for (int j = 0; j < cols.Length; j++) cols[j] = cols[j].AsSpan(start, count).ToArray();
                res = DpdSolve.Solve(cols, e, solver);
                for (int j = 0; j < p; j++) dc[j] = res.Coeffs[j];
            }
            else
            {
                static Complex[] Stack(ReadOnlySpan<Complex> v)
                {
                    var o = new Complex[2 * v.Length];
                    for (int i = 0; i < v.Length; i++) { o[i] = v[i].Real; o[v.Length + i] = v[i].Imaginary; }
                    return o;
                }
                for (int j = 0; j < cols.Length; j++) cols[j] = Stack(cols[j].AsSpan(start, count));
                res = DpdSolve.Solve(cols, Stack(e), solver);
                for (int j = 0; j < p; j++) dc[j] = new Complex(res.Coeffs[j].Real, res.Coeffs[p + j].Real);
            }
            return res;
        }

        /// <summary>The normalisation gain G from the no-DPD run (x, and y aligned to x in delay only).</summary>
        public static Complex GainOf(DpdGainMode mode, ReadOnlySpan<Complex> x, ReadOnlySpan<Complex> ya, Complex lsGain)
        {
            var phase = lsGain / Math.Max(lsGain.Magnitude, 1e-300);
            switch (mode)
            {
                case DpdGainMode.SmallSignal:
                {
                    double pm = DpdMetrics.MeanPower(x);
                    Complex num = Complex.Zero; double den = 0;
                    for (int i = 0; i < x.Length; i++)
                    {
                        double p = x[i].Real * x[i].Real + x[i].Imaginary * x[i].Imaginary;
                        if (p > 0.1 * pm) continue;
                        num += Complex.Conjugate(x[i]) * ya[i];
                        den += p;
                    }
                    return den > 0 ? num / den : lsGain;
                }
                case DpdGainMode.PeakPreserving:
                {
                    double mx = 0, my = 0;
                    for (int i = 0; i < x.Length; i++) { mx = Math.Max(mx, x[i].Magnitude); my = Math.Max(my, ya[i].Magnitude); }
                    return phase * (my / Math.Max(mx, 1e-300));
                }
                default:
                    return phase * Math.Sqrt(DpdMetrics.MeanPower(ya) / Math.Max(DpdMetrics.MeanPower(x), 1e-300));
            }
        }
    }

    /// <summary>Direct learning (DLA) by damped Gauss-Newton; same options and result as <see cref="DpdIla"/> (Step = μ).</summary>
    public static class DpdDla
    {
        public static DpdIlaResult Run(Func<Complex[], Complex[]> plant, ReadOnlySpan<Complex> x0, DpdIlaOptions o) =>
            DpdIla.RunCore(plant, x0, o, direct: true);
    }

    public sealed record DpdIlcOptions
    {
        /// <summary>A model fitted to x → u_opt after the ILC iterations (the deployable DPD); null = the ILC input only.</summary>
        public DpdModelSpec? FitModel { get; init; }
        public DpdSolveOptions FitSolver { get; init; } = new();
        public DpdPrune Prune { get; init; } = DpdPrune.None;
        public int PruneTerms { get; init; } = 16;
        /// <summary>Leading fraction of the record the model is fitted on.</summary>
        public double TrainFraction { get; init; } = 0.5;
        public int Iterations { get; init; } = 40;
        /// <summary>Learning step μ of u_{k+1} = u_k + μ·(x − y_k/G).</summary>
        public double Step { get; init; } = 0.7;
        public bool Periodic { get; init; } = true;
        public int MaxLag { get; init; } = 32;
        public DpdGainMode GainMode { get; init; } = DpdGainMode.TargetPout;
        /// <summary>Largest |u| allowed (the plant's saturation input); null = no limit.</summary>
        public double? MaxAmplitude { get; init; }
        public double SampleRateHz { get; init; } = double.NaN;
        /// <summary>Correction bandwidth (D14): the update μ·(x − y/G) is band-limited to it; NaN = full rate.</summary>
        public double CorrectionBandwidthHz { get; init; } = double.NaN;
        public double CorrectionRolloff { get; init; } = 0.5;
        public bool CorrectionTaperOutside { get; init; } = true;
    }

    public sealed class DpdIlcResult
    {
        public required Complex Gain { get; init; }
        public required double DelaySamples { get; init; }
        public required Complex[] Y0 { get; init; }
        public required Complex[] U { get; init; }
        public required Complex[] Y { get; init; }
        public required double[] NmseDb { get; init; }
        /// <summary>With FitModel: the model fitted to x → u_opt, its input and the plant's output for it.</summary>
        public DpdModel? Model { get; init; }
        public Complex[]? UFit { get; init; }
        public Complex[]? YFit { get; init; }
        public double FitNmseDb { get; init; } = double.NaN;
        public double NmseFitDb { get; init; } = double.NaN;
    }

    /// <summary>
    /// Iterative learning control: the best PA input found sample by sample, with no model
    /// [Chani-Cahuana, Landin, Fager & Eriksson, IEEE Trans. MTT 64(12), 2016, doi:10.1109/TMTT.2016.2618395]:
    ///   u₀ = x,  u_{k+1}(n) = u_k(n) + μ·(x(n) − y_k(n+D)/G),  |u| clipped at MaxAmplitude when given.
    /// D and G come from the no-DPD run, as in <see cref="DpdIla"/>. The result is the upper bound a parametric DPD
    /// can reach on the same plant (and the target a model can be fitted to: x → u_opt).
    /// </summary>
    public static class DpdIlc
    {
        public static DpdIlcResult Run(Func<Complex[], Complex[]> plant, ReadOnlySpan<Complex> x0, DpdIlcOptions o)
        {
            int n = x0.Length;
            var x = x0.ToArray();
            var y0 = plant(x);
            var a0 = DpdAlign.Align(x, y0, o.MaxLag, o.Periodic);
            var y0a = DpdAlign.Undo(y0, a0, o.Periodic, divideGain: false);
            var G = DpdIla.GainOf(o.GainMode, x, y0a, a0.Gain);
            var al = new DpdAlignResult(a0.DelaySamples, G, 0);
            var u = (Complex[])x.Clone();
            var y = y0;
            var nm = new double[o.Iterations + 1];
            var bl = double.IsNaN(o.CorrectionBandwidthHz) ? null
                   : DpdSignal.CorrectionFilter(o.SampleRateHz, o.CorrectionBandwidthHz, 0, o.CorrectionRolloff, 0, o.CorrectionTaperOutside);
            for (int k = 0; ; k++)
            {
                var ya = DpdAlign.Undo(y, al, o.Periodic, divideGain: true);
                if (bl is not null) ya = bl(ya);
                nm[k] = DpdMetrics.NmseDbAligned(x, ya);
                if (k == o.Iterations) break;
                var e = new Complex[n];
                for (int i = 0; i < n; i++) e[i] = x[i] - ya[i];
                if (bl is not null) e = bl(e);
                for (int i = 0; i < n; i++)
                {
                    var v = u[i] + o.Step * e[i];
                    if (o.MaxAmplitude is double mA && v.Magnitude > mA) v *= mA / v.Magnitude;
                    u[i] = v;
                }
                y = plant(u);
            }
            DpdModel? model = null; Complex[]? uf = null, yf = null; double fitDb = double.NaN, nmF = double.NaN;
            if (o.FitModel?.ForInput(x0) is { } fm)
            {
                int te = (int)Math.Round(n * Math.Clamp(o.TrainFraction, 0.05, 1.0));
                var spec = DpdIla.Prune(fm, o.Prune, o.PruneTerms, x, u, 0, te, o.Periodic);
                model = new DpdModel(spec);
                fitDb = model.Fit(x, u, o.FitSolver, o.Periodic ? 0 : -1, o.Periodic ? te : -1, o.Periodic).FitNmseDb;
                uf = model.Apply(x, o.Periodic);
                if (bl is not null) uf = bl(uf);
                yf = plant(uf);
                var ya = DpdAlign.Undo(yf, al, o.Periodic, divideGain: true);
                if (bl is not null) ya = bl(ya);
                nmF = DpdMetrics.NmseDbAligned(x, ya);
            }
            return new DpdIlcResult
            {
                Gain = G, DelaySamples = a0.DelaySamples, Y0 = y0, U = u, Y = y, NmseDb = nm,
                Model = model, UFit = uf, YFit = yf, FitNmseDb = fitDb, NmseFitDb = nmF,
            };
        }
    }
}
