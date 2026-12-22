// DPD core (brief DPD-1): basis, LS / ridge, alignment, indirect learning, drive setting — on synthetic plants.
//
//   AT1  GMP identification on a GMP-truth plant of the same structure recovers it: NMSE < -60 dB, coefficients to 1e-6.
//   AT2  GMP with Mb = Mc = 0 is MP of the same (K, M): identical basis, coefficients and output to machine precision.
//   AT3  K = 1, M = 1 (linear, unity) DPD on a unity plant is a no-op to machine precision.
//   AT4  The undistorted Signal Designer record reads its own ACLR (SignalMeasure) and ~0 EVM through the DPD path.
//   AT5  Alignment recovers an injected fractional delay (±0.01 sample) and complex gain, periodic and not.
//   AT6  On the Wiener-Hammerstein plant, MP and GMP DPD (ILA) improve ACPR by > 15 dB at matched Pout (TargetPout gain:
//        the DPD state lands within 0.3 dB of the no-DPD Pout with no matching loop).
//   AT11 Same inputs → bit-identical coefficients and metrics.
//   D11  Compression-point drive: P4dB read off a deep probe run matches the Saleh curve; target = P4dB - PAPR.
//   SIG  The DPD reference band limit: no shelf, no step (the spectrum falls monotonically outside the channel), symbols kept.
//   CBW  Correction bandwidth (D14): 60 MHz corrects ACPR1, 100 MHz also ACPR2; a hard u limit leaves u empty beyond its edge.
//   SMO  Default correction band (u and fit tapered outside the band): with a band of 3x the signal or more the output
//        spectrum never rises by more than 4 dB moving outward, and ACPR1 improves steadily as the band widens (40 -> 60 -> 100).
//   D10  Target-Pout drive: one probe run + the AM-AM curve sets the drive; the real run lands within 0.5 dB of the target.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using RfCore.Dpd;
using RfCore.Signals;
using Xunit;

namespace RfCore.Tests.Dpd;

[Trait("Category", "Benchmark")]   // the DPD runs together took about 17 min, far over the ~5 s routine budget

public class DpdCoreTests
{
    internal const double Fs = 122.88e6;
    internal static readonly CarrierSpec Nr20 = SignalSpec.ParseCarrier("NR;BW=20MHz;SCS=30kHz;Mod=64QAM;Off=0;P=0;Seed=1");

    private static ModulatedSignal? _sig;
    internal static ModulatedSignal Signal => _sig ??= SignalComposer.Generate(new SignalSpec { Carriers = [Nr20], RecordSeconds = 1e-3 });

    /// <summary>The NR 20 MHz record at 122.88 MS/s (6x the channel), scaled to rms amplitude <paramref name="rms"/>.</summary>
    internal static Complex[] X(double rms)
    {
        var x = Signal.Composite(Fs);
        double s = rms / Math.Sqrt(DpdMetrics.MeanPower(x));
        for (int i = 0; i < x.Length; i++) x[i] *= s;
        return x;
    }

    internal static double Acpr(Complex[] y) => SignalMeasure.Aclr(y, Fs, Nr20, 0).WorstAcpr1;

    [Fact]
    public void AT1_GmpIdentification_RecoversTheTruth()
    {
        var spec = DpdModelSpec.Gmp(5, 3, 2, 2, 2, 2, 2, 1);
        var truth = DpdTruth.Gmp(spec, seed: 7);
        var x = X(0.3);
        var y = truth.Apply(x, periodic: true);
        var m = new DpdModel(spec);
        var fit = m.Fit(x, y, new DpdSolveOptions { Solver = DpdSolver.Ls }, periodic: true);
        var yhat = m.Apply(x, periodic: true);
        Assert.True(DpdMetrics.NmseDbAligned(y, yhat) < -60, $"NMSE {DpdMetrics.NmseDbAligned(y, yhat):0.0} dB");
        Assert.True(fit.FitNmseDb < -60);
        for (int j = 0; j < m.CoeffCount; j++)
            Assert.True((m.Coeffs[j] - truth.Coeffs[j]).Magnitude < 1e-6 * Math.Max(1e-3, truth.Coeffs[j].Magnitude) + 1e-9,
                        $"coefficient {j}: {m.Coeffs[j]} vs {truth.Coeffs[j]}");
    }

    [Fact]
    public void AT2_GmpWithoutCrossMemory_IsTheMemoryPolynomial()
    {
        var mp = new DpdModel(DpdModelSpec.Mp(5, 3));
        var gmp = new DpdModel(DpdModelSpec.Gmp(5, 3, 3, 2, 0, 3, 2, 0));
        Assert.Equal(mp.Basis.Terms, gmp.Basis.Terms);
        var x = X(0.3);
        var y = WienerHammersteinPa.Default().Run(x);
        mp.Fit(x, y, periodic: true);
        gmp.Fit(x, y, periodic: true);
        for (int j = 0; j < mp.CoeffCount; j++) Assert.True((mp.Coeffs[j] - gmp.Coeffs[j]).Magnitude <= 1e-12 * (1 + mp.Coeffs[j].Magnitude));
        var a = mp.Apply(x, true); var b = gmp.Apply(x, true);
        Assert.True(DpdMetrics.NmseDbAligned(a, b) < -240);
    }

    [Fact]
    public void AT3_LinearUnityDpd_IsANoOp()
    {
        var x = X(0.3);
        var r = DpdIla.Run(u => (Complex[])u.Clone(), x, new DpdIlaOptions { Model = DpdModelSpec.Mp(1, 1), Iterations = 3 });
        Assert.Single(r.Model.Coeffs);
        Assert.True((r.Model.Coeffs[0] - Complex.One).Magnitude < 1e-13, $"c = {r.Model.Coeffs[0]}");
        Assert.True(DpdMetrics.NmseDbAligned(x, r.U) < -260);
        Assert.Equal(0.0, r.DelaySamples, 6);
    }

    [Fact]
    public void AT4_TheUndistortedRecord_ReadsItsOwnAclrAndEvm()
    {
        var x = X(1.0);
        var own = SignalMeasure.Aclr(Signal.Composite(Fs), Fs, Nr20, 0);
        var viaPath = SignalMeasure.Aclr(DpdModel_Identity(x), Fs, Nr20, 0);
        Assert.Equal(own.Acpr1L, viaPath.Acpr1L, 1);
        Assert.Equal(own.Acpr1U, viaPath.Acpr1U, 1);
        var d = SignalEvm.Demodulate(Signal.Carriers[0], Signal.RecordSeconds, DpdModel_Identity(x), Fs, 0, 0, out var why);
        Assert.NotNull(d);
        Assert.True(SignalEvm.Evaluate(d!).RmsPercent < 0.05 + SignalEvm.Measure(Nr20, Signal.Carriers[0].Native, 1e-3).RmsPercent);
    }

    private static Complex[] DpdModel_Identity(Complex[] x) => new DpdModel(DpdModelSpec.Gmp(5, 3, 2, 2, 2, 2, 2, 2)).Apply(x, true);

    [Theory]
    [InlineData(3.37, true)]
    [InlineData(-1.62, true)]
    [InlineData(5.81, false)]
    [InlineData(0.43, false)]
    public void AT5_Alignment_RecoversFractionalDelayAndGain(double delay, bool periodic)
    {
        var x = X(0.3);
        var g = Complex.FromPolarCoordinates(0.7, 40 * Math.PI / 180);
        var y = DpdAlign.Delay(x, delay, periodic);
        for (int i = 0; i < y.Length; i++) y[i] *= g;
        var a = DpdAlign.Align(x, y, 32, periodic);
        Assert.True(Math.Abs(a.DelaySamples - delay) < 0.01, $"delay {a.DelaySamples:0.0000} vs {delay}");
        Assert.True((a.Gain - g).Magnitude < 1e-3 * g.Magnitude, $"gain {a.Gain} vs {g}");
    }

    internal static (DpdIlaResult r, double acpr0, double acpr1, double dPout) RunWh(DpdModelSpec spec, double rms = 0.15)
    {
        var pa = WienerHammersteinPa.Default();
        var x = X(rms);
        var r = DpdIla.Run(u => pa.Run(u), x, new DpdIlaOptions { Model = spec, Iterations = 6, StopDeltaNmseDb = 0.05 });
        double a0 = Acpr(r.Y0), a1 = Acpr(r.Y);
        double dp = DpdMetrics.MeanPowerDb(r.Y) - DpdMetrics.MeanPowerDb(r.Y0);
        return (r, a0, a1, dp);
    }

    [Theory]
    [InlineData("MP")]
    [InlineData("GMP")]
    public void AT6_DpdOnTheWienerHammersteinPa_ImprovesAcprBy15dB(string kind)
    {
        var spec = kind == "MP" ? DpdModelSpec.Mp(5, 4) : DpdModelSpec.Gmp(5, 4, 3, 2, 2, 3, 2, 2);
        var (r, a0, a1, dp) = RunWh(spec);
        Assert.True(a0 - a1 > 15, $"{kind}: ACPR {a0:0.0} -> {a1:0.0} dBc ({a0 - a1:0.0} dB)");
        Assert.True(Math.Abs(dp) < 0.3, $"{kind}: Pout moved {dp:0.00} dB");
        Assert.True(r.Log[^1].NmseValDb < r.Log[0].NmseValDb - 15);
    }

    [Fact]
    public void AT11_SameInputs_GiveIdenticalResults()
    {
        var spec = DpdModelSpec.Gmp(5, 3, 2, 2, 1, 2, 2, 1);
        var (r1, a01, a11, _) = RunWh(spec);
        var (r2, a02, a12, _) = RunWh(spec);
        Assert.Equal(r1.Model.Coeffs, r2.Model.Coeffs);
        Assert.Equal(a01, a02);
        Assert.Equal(a11, a12);
        Assert.Equal(r1.Log.Select(l => l.NmseValDb), r2.Log.Select(l => l.NmseValDb));
        Assert.Equal(r1.Model.ToJson(), DpdModel.FromJson(r1.Model.ToJson()).ToJson());
    }

    [Fact]
    public void D10_TargetPout_IsReachedInOneStep()
    {
        var pa = WienerHammersteinPa.Default();
        var xUnit = X(1.0);
        // probe at a guessed drive, then aim 3 dB above the probe's output power
        var probeIn = X(0.10);
        var probeOut = pa.Run(probeIn);
        var a = DpdAlign.Align(probeIn, probeOut, 32, true);
        var probeOutA = DpdAlign.Undo(probeOut, a, true, divideGain: false);
        double target = DpdMetrics.MeanPower(probeOut) * Math.Pow(10, 0.3);
        var est = DpdDrive.ScaleForPout(xUnit, probeIn, probeOutA, target);
        var x = xUnit.Select(v => v * est.Scale).ToArray();
        double actualDb = DpdMetrics.MeanPowerDb(pa.Run(x));
        Assert.True(Math.Abs(actualDb - 10 * Math.Log10(target)) < 0.5, $"target {10 * Math.Log10(target):0.00}, actual {actualDb:0.00} dB");
    }

    [Fact]
    public void D11_CompressionPoint_MatchesTheSalehCurve()
    {
        // memoryless Saleh (no FIRs) so the instantaneous AM-AM is the analytic curve
        var pa = new WienerHammersteinPa { AlphaP = 0 };
        var probe = X(0.6);
        var y = pa.Run(probe);
        var cp = DpdCompression.Find(probe, y, 4.0);
        double r2 = Math.Pow(10, 0.2) - 1;   // amplitude gain 2/(1+r^2): 4 dB power compression at 20log(1+r^2) = 4
        double poutExact = 10 * Math.Log10(r2 * Math.Pow(2 / (1 + r2), 2));
        Assert.Equal(20 * Math.Log10(2), cp.SmallSignalGainDb, 1);
        Assert.Equal(10 * Math.Log10(r2), cp.PinInstDb, 1);
        Assert.Equal(poutExact, cp.PoutInstDb, 1);
        Assert.Equal(cp.PoutInstDb - SignalMeasure.PaprDb(probe), DpdCompression.TargetPoutDb(cp, probe), 9);
    }

    [Fact]
    public void SIG_BandLimitedReference_IsSmoothAndKeepsTheSymbols()
    {
        var raw = X(1.0);
        var x = DpdSignal.BandLimit(raw, Fs, 9.25e6, 10.75e6);
        // in-band EVM unchanged (the window is flat over the occupied 18.36 MHz)
        var d0 = SignalEvm.Demodulate(Signal.Carriers[0], Signal.RecordSeconds, raw, Fs, 0, 0, out _)!;
        var d1 = SignalEvm.Demodulate(Signal.Carriers[0], Signal.RecordSeconds, x, Fs, 0, 0, out _)!;
        Assert.True(Math.Abs(SignalEvm.Evaluate(d1).RmsPercent - SignalEvm.Evaluate(d0).RmsPercent) < 0.01);
        // exact spectrum: zero at and beyond the stop edge, so nothing is left at the native edge (±15.36 MHz)
        var S = Fft.Forward(x);
        int n = S.Length;
        double peak = S.Max(v => v.Magnitude), outside = 0;
        for (int k = 0; k < n; k++)
            if (Math.Abs((k <= n / 2 ? k : k - n) * Fs / n) >= 10.75e6) outside = Math.Max(outside, S[k].Magnitude);
        Assert.True(outside < 1e-13 * peak, $"largest bin beyond the stop edge {20 * Math.Log10(outside / peak):0} dB re peak");
        // the ACPR floor of the reference drops far below the shaping shelf's
        Assert.True(Acpr(x) < Acpr(raw) - 20, $"ACPR {Acpr(raw):0.0} -> {Acpr(x):0.0} dBc");
    }

    [Fact]
    public void CBW_CorrectionBandwidth_LimitsWhatTheDpdCorrects()
    {
        var pa = WienerHammersteinPa.Default();
        var x = DpdSignal.BandLimit(X(0.12), Fs, 9.25e6, 10.75e6);
        DpdIlaResult Run(double bw, bool limU = true) => DpdIla.Run(u => pa.Run(u), x, new DpdIlaOptions
        {
            Model = DpdModelSpec.Mp(7, 4), Iterations = 5, StopDeltaNmseDb = 0.05, SampleRateHz = Fs, CorrectionBandwidthHz = bw,
            CorrectionLimitsU = limU,
        });
        var r60 = Run(60e6);
        var r60cut = r60;
        var r100 = Run(100e6);
        var a0 = SignalMeasure.Aclr(r60.Y0, Fs, Nr20, 0);
        var a60 = SignalMeasure.Aclr(r60.Y, Fs, Nr20, 0);
        var a100 = SignalMeasure.Aclr(r100.Y, Fs, Nr20, 0);
        // u holds nothing beyond the taper end (60 MHz band, taper to 1.5 x 30 MHz)
        var U = Fft.Forward(r60cut.U);
        int n = U.Length; double peak = U.Max(v => v.Magnitude), outside = 0;
        for (int k = 0; k < n; k++) if (Math.Abs((k <= n / 2 ? k : k - n) * Fs / n) >= 45e6) outside = Math.Max(outside, U[k].Magnitude);
        Assert.True(outside < 1e-12 * peak, $"u beyond 45 MHz: {20 * Math.Log10(outside / peak):0.0} dB re peak, best iteration {r60cut.BestIteration}");
        Assert.True(a0.WorstAcpr1 - a60.WorstAcpr1 > 15, $"60 MHz: ACPR1 {a0.WorstAcpr1:0.0} -> {a60.WorstAcpr1:0.0}");
        Assert.True(a100.WorstAcpr2 < a60.WorstAcpr2 - 3, $"ACPR2: none {a0.WorstAcpr2:0.0}, 60 MHz {a60.WorstAcpr2:0.0}, 100 MHz {a100.WorstAcpr2:0.0}");
    }

    [Fact]
    public void SMO_DefaultCorrectionBand_GivesASmoothSpectrum()
    {
        const double fs = 245.76e6;
        var pa = WienerHammersteinPa.Default();
        var x = XAt(fs, 0.12);
        double prev = 0;
        foreach (double bw in new[] { 40e6, 60e6, 100e6 })
        {
            var r = DpdIla.Run(u => pa.Run(u), x, new DpdIlaOptions
            {
                Model = DpdModelSpec.Mp(7, 4), Iterations = 4, StopDeltaNmseDb = 0.05, SampleRateHz = fs, CorrectionBandwidthHz = bw,
            });
            var (_, _, rise) = Smooth(r.Y, fs);
            double acpr1 = SignalMeasure.Aclr(r.Y, fs, Nr20, 0).WorstAcpr1;
            if (bw >= 60e6) Assert.True(rise < 4, $"{bw / 1e6:0} MHz: the spectrum rises {rise:0.0} dB moving outward");
            Assert.True(acpr1 < prev + 1.0, $"{bw / 1e6:0} MHz: ACPR1 {acpr1:0.0} dBc, narrower band gave {prev:0.0}");
            prev = acpr1;
        }
    }

    // The test signal at a given rms, and the 1 MHz-smoothed spectrum's largest outward rise beyond the channel edge.
    private static Complex[] XAt(double fs, double rms)
    {
        var x = DpdSignal.BandLimit(Signal.Composite(fs), fs, 9.25e6, 10.75e6);
        double s = rms / Math.Sqrt(DpdMetrics.MeanPower(x));
        for (int i = 0; i < x.Length; i++) x[i] *= s;
        return x;
    }

    /// <summary>Smoothed PSD (dB) on a 0.25 MHz grid and its largest outward rise beyond <paramref name="fromHz"/>.</summary>
    private static (double[] f, double[] db, double rise) Smooth(Complex[] y, double fs, double fromHz = 11e6)
    {
        var (f, p) = SignalMeasure.Welch(y, fs, 8192);
        var idx = Enumerable.Range(0, f.Length).OrderBy(i => f[i]).ToArray();
        double[] ff = [.. idx.Select(i => f[i])], pp = [.. idx.Select(i => p[i])];
        var gf = new List<double>(); var gd = new List<double>();
        for (double c = -fs / 2 + 0.5e6; c <= fs / 2 - 0.5e6; c += 0.25e6)
        {
            double acc = 0; int n = 0;
            for (int i = 0; i < ff.Length; i++) if (Math.Abs(ff[i] - c) <= 0.5e6) { acc += pp[i]; n++; }
            gf.Add(c / 1e6); gd.Add(10 * Math.Log10(Math.Max(acc / Math.Max(n, 1), 1e-300)));
        }
        double rise = double.NegativeInfinity;
        for (int i = 0; i + 4 < gf.Count; i++)
        {
            // outward = increasing |f|: compare the point 1 MHz further out
            if (gf[i] >= fromHz / 1e6) rise = Math.Max(rise, gd[i + 4] - gd[i]);
            if (gf[i + 4] <= -fromHz / 1e6) rise = Math.Max(rise, gd[i] - gd[i + 4]);
        }
        return ([.. gf], [.. gd], rise);
    }
}
