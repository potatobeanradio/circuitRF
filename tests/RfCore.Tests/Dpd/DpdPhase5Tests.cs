// DPD Phase 5 (docs/design/dpd.md §11): concurrent multi-band DPD.
//
//   AT10a 2-D DPD on the dual-band Wiener-Hammerstein PA (NR 20 at ±40 MHz, one wide envelope at 491.52 MS/s):
//         in-band distortion and cross-band modulation are suppressed in BOTH bands (ACPR1 > 15 dB better, EVM lower);
//         the intermodulation bands at 2f1−f2 / 2f2−f1 are outside the 2-D DPD's reach and are reported, not asserted.
//   SUB   with the sub-band DPD on, the IM3 bands (2f1−f2, 2f2−f1) fall by > 15 dB as well.
//   MIX   three / four bands: the in-band mixing terms are the products that reach a band, and they and the equal windows correct it.
//   NN    neural DPD (R2TDNN, ILA) on the Wiener-Hammerstein PA improves ACPR1 by > 15 dB; same seed, bit-identical output.
//   NB    N-band basis: term counts for 2 and 3 bands; with one band's partner silent the 2-D basis acts as the band's MP.

using System;
using System.Linq;
using System.Numerics;
using RfCore.Dpd;
using RfCore.Signals;
using Xunit;
using Xunit.Abstractions;

namespace RfCore.Tests.Dpd;

[Trait("Category", "Benchmark")]   // the DPD runs together took about 17 min, far over the ~5 s routine budget

public class DpdPhase5Tests(ITestOutputHelper output)
{
    private const double Fs = 491.52e6;
    private static readonly CarrierSpec B1 = SignalSpec.ParseCarrier("NR;BW=20MHz;SCS=30kHz;Mod=64QAM;Off=-40MHz;P=0;Seed=1");
    private static readonly CarrierSpec B2 = SignalSpec.ParseCarrier("NR;BW=20MHz;SCS=30kHz;Mod=64QAM;Off=40MHz;P=0;Seed=2");
    private static ModulatedSignal? _sig;
    private static ModulatedSignal Sig => _sig ??= SignalComposer.Generate(new SignalSpec { Carriers = [B1, B2], RecordSeconds = 0.25e-3 });

    private static Complex[] X(double rms)
    {
        var x = Sig.Composite(Fs);
        double s = rms / Math.Sqrt(DpdMetrics.MeanPower(x));
        for (int i = 0; i < x.Length; i++) x[i] *= s;
        return x;
    }

    private static double Acpr(Complex[] y, CarrierSpec c, double f0) => SignalMeasure.Aclr(y, Fs, c, f0, 8192).WorstAcpr1;
    private static double Evm(Complex[] y, int band)
    {
        var d = SignalEvm.Demodulate(Sig.Carriers[band], Sig.RecordSeconds, y, Fs, 0, Sig.Carriers[band].OffsetHz, out _);
        return d is null ? double.NaN : SignalEvm.Evaluate(d).RmsPercent;
    }

    [Fact]
    public void NB_BasisCounts()
    {
        // K = 5 (exponent sum <= 4), M = 3: 2 bands -> 15 exponent pairs x 3 lags; 3 bands -> 35 x 3
        Assert.Equal(15 * 3, new DpdNBandBasis(2, 0, 5, 3).Count);
        Assert.Equal(35 * 3, new DpdNBandBasis(3, 1, 5, 3).Count);
        Assert.True(new DpdNBandBasis(2, 0, 5, 3).IdentityIndex >= 0);
    }

    [Fact]
    public void AT10a_TwoDDpd_SuppressesDistortionInBothBands()
    {
        var pa = WienerHammersteinPa.Default();
        var x = X(0.12);
        var bands = new[] { new DpdBand(-40e6, 20e6), new DpdBand(40e6, 20e6) };
        var r = DpdMultiBandIla.Run(u => pa.Run(u), x, new DpdMultiBandOptions { Bands = bands, SampleRateHz = Fs, K = 7, M = 4 });
        // a 1-D MP over the whole composite at the same (wide) rate, for reference
        var one = DpdIla.Run(u => pa.Run(u), x, new DpdIlaOptions { Model = DpdModelSpec.Mp(7, 4), Iterations = 6, StopDeltaNmseDb = 0.05 });
        string Row(string name, Complex[] y) =>
            $"{name,-18} band1 ACPR1 {Acpr(y, B1, -40e6),6:0.0} EVM {Evm(y, 0),5:0.00} %  band2 ACPR1 {Acpr(y, B2, 40e6),6:0.0} EVM {Evm(y, 1),5:0.00} %  " +
            $"IM3 L/U {DpdMultiBandIla.RelPowerDb(y, Fs, -120e6, -40e6, 20e6),6:0.0} / {DpdMultiBandIla.RelPowerDb(y, Fs, 120e6, 40e6, 20e6),6:0.0} dBc";
        output.WriteLine(Row("no DPD", r.Y0));
        output.WriteLine(Row("2-D DPD", r.Y) + $"  ({r.CoeffCount} coeffs, NMSE {string.Join(" ", r.NmseDb.Select(v => v.ToString("0.0")))})");
        output.WriteLine(Row("1-D MP K7 M4", one.Y));
        var sb = DpdMultiBandIla.Run(u => pa.Run(u), x, new DpdMultiBandOptions { Bands = bands, SampleRateHz = Fs, K = 7, M = 4, SubBands = true });
        output.WriteLine(Row("2-D + sub-band", sb.Y) + $"  ({sb.CoeffCount} coeffs)");
        double imNo = Math.Max(DpdMultiBandIla.RelPowerDb(r.Y0, Fs, -120e6, -40e6, 20e6), DpdMultiBandIla.RelPowerDb(r.Y0, Fs, 120e6, 40e6, 20e6));
        double imSb = Math.Max(DpdMultiBandIla.RelPowerDb(sb.Y, Fs, -120e6, -40e6, 20e6), DpdMultiBandIla.RelPowerDb(sb.Y, Fs, 120e6, 40e6, 20e6));
        Assert.True(imSb < imNo - 15, $"sub-band DPD: IM3 {imNo:0.0} -> {imSb:0.0} dBc");
        foreach (var (c, f0, b) in new[] { (B1, -40e6, 0), (B2, 40e6, 1) })
        {
            Assert.True(Acpr(r.Y0, c, f0) - Acpr(r.Y, c, f0) > 15, $"band {b + 1}: ACPR {Acpr(r.Y0, c, f0):0.0} -> {Acpr(r.Y, c, f0):0.0}");
            Assert.True(Evm(r.Y, b) < Evm(r.Y0, b) / 3, $"band {b + 1}: EVM {Evm(r.Y0, b):0.00} -> {Evm(r.Y, b):0.00}");
        }
    }

    [Theory]
    [InlineData(0.18)] [InlineData(0.47)] [InlineData(-0.4)] [InlineData(3.3)]
    public void ALN_TwoCarriersFarApart_AlignOnTheRightCorrelationPeak(double delay)
    {
        // +-290 MHz at 3932.16 MS/s: the correlation peaks every 6.8 samples at nearly the same height, and the highest whole sample is
        // often on the wrong one
        const double fs = 3932.16e6; const int n = 32768;
        var rng = new Random(5); var spec = new Complex[n];
        foreach (int f in new[] { -290, 290 })                                                  // two 20 MHz carriers of random tones
            for (int k = (int)((f - 9) * 1e6 / fs * n); k <= (int)((f + 9) * 1e6 / fs * n); k++)
                spec[(k + n) % n] = Complex.FromPolarCoordinates(1, 2 * Math.PI * rng.NextDouble());
        var x = Fft.Inverse(spec);
        double sc = 0.3 / Math.Sqrt(DpdMetrics.MeanPower(x));
        for (int i = 0; i < x.Length; i++) x[i] *= sc;
        var y = DpdAlign.Delay([.. x.Select(v => 7 * v * (1 - 0.35 * v.Magnitude * v.Magnitude))], delay, true);
        Assert.Equal(delay, DpdAlign.Align(x, y, 64, true).DelaySamples, 2);
    }

    [Fact]
    public void MIX_BasisTakesOnlyTheProductsThatReachTheBand()
    {
        DpdBand[] B(params double[] f) => [.. f.Select(v => new DpdBand(v * 1e6, 20e6))];
        // -150 / -60 / +150 MHz: 3f2 - 2f1 = 120 MHz lies 30 MHz from band 3, the only 5th-order product that reaches it
        var c3 = B(-150, -60, 150);
        var t = Assert.Single(new DpdNBandBasis(3, 2, 5, 1, 5, c3, 45e6).Terms, q => q.V is not null);
        Assert.Equal(new[] { -2, 3, 0 }, t.V); Assert.Equal(-30e6, t.ShiftHz, 3);
        // -390 / -260 / +130 / +390 MHz: three 5th-order products fall exactly on band 1
        Assert.Equal(3, new DpdNBandBasis(4, 0, 5, 1, 5, B(-390, -260, 130, 390), 65e6).MixCount);
        Assert.Equal(0, new DpdNBandBasis(2, 0, 7, 2, 7, B(-190, 190), 140e6).MixCount);                     // two bands far apart: none
        Assert.Equal(35 * 3, new DpdNBandBasis(3, 1, 5, 3).Count);                                          // off: the plain basis
        Assert.All(DpdBands.AutoHalfWidths(B(-250, -150, 250)), w => Assert.Equal(50e6, w));
        Assert.Equal(DpdBands.HalfWidths(B(-190, 190)), DpdBands.AutoHalfWidths(B(-190, 190)));
    }

    [Theory]
    [InlineData(new[] { -150.0, -60, 150 }, 5)]
    [InlineData(new[] { -250.0, -150, 250 }, 0)]
    public void MIX_ThreeBands_InBandProductsAreCorrected(double[] f, int mixK)
    {
        const double fs = 1966.08e6; const int n = 65536;
        var rng = new Random(3); var spec = new Complex[n];
        foreach (double fc in f)                                                                // 20 MHz carriers of random tones
            for (int k = (int)((fc - 9) * 1e6 / fs * n); k <= (int)((fc + 9) * 1e6 / fs * n); k++)
                spec[(k + n) % n] = Complex.FromPolarCoordinates(1, 2 * Math.PI * rng.NextDouble());
        var x = Fft.Inverse(spec);
        double sc = 0.15 / Math.Sqrt(DpdMetrics.MeanPower(x));
        for (int i = 0; i < n; i++) x[i] *= sc;
        Complex[] Pa(Complex[] u) => [.. u.Select(v => { double r = v.Magnitude; return v * Complex.FromPolarCoordinates(2 / (1 + r * r), 1.0 * r * r / (1 + r * r)); })];
        var bands = f.Select(v => new DpdBand(v * 1e6, 20e6)).ToArray();
        double Worst(Complex[] y) => f.Max(c => Math.Max(DpdMultiBandIla.RelPowerDb(y, fs, (c - 20) * 1e6, c * 1e6, 18e6), DpdMultiBandIla.RelPowerDb(y, fs, (c + 20) * 1e6, c * 1e6, 18e6)));
        var o = new DpdMultiBandOptions { Bands = bands, SampleRateHz = fs, K = 5, M = 1, BandRateHz = 245.76e6, Iterations = 4 };
        // what the model was before: no mixing terms, each band its own window width
        var was = DpdMultiBandIla.Run(Pa, x, o with { HalfWidthsHz = DpdBands.HalfWidths(bands) });
        var now = DpdMultiBandIla.Run(Pa, x, o with { MixK = mixK });
        output.WriteLine($"no DPD {Worst(was.Y0):0.0}, before {Worst(was.Y):0.0}, equal windows {Worst(DpdMultiBandIla.Run(Pa, x, o).Y):0.0}, now {Worst(now.Y):0.0} dBc ({now.MixCoeffCount} mixing terms)");
        Assert.True(Worst(now.Y) < Worst(was.Y) - 10, $"before {Worst(was.Y):0.0}, now {Worst(now.Y):0.0} dBc");
    }

    [Fact]
    public void WB400_DualBand_BeatsOneWideDpd_BandRateAsGood()
    {
        // two NR20 carriers 380 MHz apart (400 MHz IBW) on a W-H PA whose memory lasts ~10 ns (a smooth tail, as a
        // matching / bias network gives), at a composite rate of 1966.08 MS/s
        const double fs = 1966.08e6;
        var c1 = SignalSpec.ParseCarrier("NR;BW=20MHz;SCS=30kHz;Mod=64QAM;Off=-190MHz;P=0;Seed=1");
        var c2 = SignalSpec.ParseCarrier("NR;BW=20MHz;SCS=30kHz;Mod=64QAM;Off=190MHz;P=0;Seed=2");
        var sig = SignalComposer.Generate(new SignalSpec { Carriers = [c1, c2], RecordSeconds = 0.1e-3 });
        var x = sig.Composite(fs);
        double sc = 0.12 / Math.Sqrt(DpdMetrics.MeanPower(x));
        for (int i = 0; i < x.Length; i++) x[i] *= sc;
        Complex[] Tail(double a, double tauNs, double degPerNs)
        {
            var h = new Complex[24];
            h[0] = 1;
            for (int k = 1; k < h.Length; k++) { double t = k / fs * 1e9; h[k] = a * Math.Exp(-t / tauNs) * Complex.FromPolarCoordinates(1, degPerNs * t * Math.PI / 180) / fs * 1e9; }
            return h;
        }
        var pa = new WienerHammersteinPa { H1 = Tail(0.10, 3, 40), H2 = Tail(-0.06, 2, -30) };
        var bands = new[] { new DpdBand(-190e6, 20e6), new DpdBand(190e6, 20e6) };
        double A(Complex[] y, CarrierSpec c, double f0) => SignalMeasure.Aclr(y, fs, c, f0, 32768).WorstAcpr1;
        double Worst(Complex[] y) => Math.Max(A(y, c1, -190e6), A(y, c2, 190e6));
        var full = DpdMultiBandIla.Run(u => pa.Run(u), x, new DpdMultiBandOptions { Bands = bands, SampleRateHz = fs, K = 7, M = 4 });
        var br = DpdMultiBandIla.Run(u => pa.Run(u), x, new DpdMultiBandOptions { Bands = bands, SampleRateHz = fs, K = 7, M = 4, BandRateHz = 491.52e6 });
        var one = DpdIla.Run(u => pa.Run(u), x, new DpdIlaOptions { Model = DpdModelSpec.Mp(7, 4), Iterations = 6, StopDeltaNmseDb = 0.05 });
        output.WriteLine($"no DPD                          worst ACPR1 {Worst(full.Y0):0.0} dBc");
        output.WriteLine($"1-D MP K7 M4 (composite rate)   worst ACPR1 {Worst(one.Y):0.0} dBc");
        output.WriteLine($"2-D K7 M4 at 1966 MS/s          worst ACPR1 {Worst(full.Y):0.0} dBc  NMSE {string.Join(" ", full.NmseDb.Select(v => v.ToString("0.0")))}");
        output.WriteLine($"2-D K7 M4 at 491.52 MS/s        worst ACPR1 {Worst(br.Y):0.0} dBc  NMSE {string.Join(" ", br.NmseDb.Select(v => v.ToString("0.0")))}");
        Assert.True(Worst(br.Y) < Worst(one.Y) - 6, $"dual-band at band rate {Worst(br.Y):0.0} vs 1-D {Worst(one.Y):0.0} dBc");
        // the band rate is 4x lower and as accurate (the cost of a band DPD falls with it)
        Assert.True(Math.Abs(Worst(br.Y) - Worst(full.Y)) < 1.5, $"band rate {Worst(br.Y):0.0} vs composite rate {Worst(full.Y):0.0} dBc");
    }

    [Theory]
    [InlineData(491.52e6, 40e6)]
    [InlineData(1966.08e6, 190e6)]
    [InlineData(3932.16e6, 390e6)]
    public void MET_CleanSignalAcpr_IsNotTheMeter(double fs, double f0)
    {
        // a clean band-limited NR20 at f0 must read far below any DPD result, at every composite rate
        var sig = SignalComposer.Generate(new SignalSpec { Carriers = [B1], RecordSeconds = 0.25e-3 });
        var x = sig.Composite(fs, B1.OffsetHz - f0);
        x = DpdSignal.BandLimit(x, fs, 1.0075 * sig.Carriers[0].OccupiedBwHz / 2, 1.075 * 10e6, f0);
        double old = SignalMeasure.Aclr(x, fs, B1, f0, 8192).WorstAcpr1, now = SignalMeasure.Aclr(x, fs, B1, f0, DpdMetrics.SpectrumLength(fs)).WorstAcpr1;
        output.WriteLine($"{fs / 1e6:0.##} MS/s: 8192 points {old:0.0} dBc, {DpdMetrics.SpectrumLength(fs)} points {now:0.0} dBc");
        Assert.True(now < -100, $"meter floor {now:0.0} dBc at {fs / 1e6:0} MS/s");
    }

    [Fact]
    public void NN_NeuralDpd_LinearisesAndIsReproducible()
    {
        const double fs = 122.88e6;
        var sig = SignalComposer.Generate(new SignalSpec { Carriers = [DpdCoreTests.Nr20], RecordSeconds = 0.25e-3 });
        var x = sig.Composite(fs); double s = 0.15 / Math.Sqrt(DpdMetrics.MeanPower(x)); for (int i = 0; i < x.Length; i++) x[i] *= s;
        var pa = WienerHammersteinPa.Default();
        double A(Complex[] y) => SignalMeasure.Aclr(y, fs, DpdCoreTests.Nr20, 0, 4096).WorstAcpr1;
        var o = new DpdNnIlaOptions { Net = new DpdNnSpec { Kind = DpdNnKind.R2tdnn, Epochs = 100, Hidden = [24, 24] }, Iterations = 5 };
        var r = DpdNnIla.Run(u => pa.Run(u), x, o);
        output.WriteLine($"R2TDNN: ACPR1 {A(r.Y0):0.0} -> {A(r.Y):0.0} dBc, {r.Net.ParameterCount} parameters, {r.Net.FlopsPerSample} flop/sample, " +
                         $"NMSE {string.Join(" ", r.NmseDb.Select(v => v.ToString("0.0")))}");
        Assert.True(A(r.Y0) - A(r.Y) > 15);
        var small = o with { Net = o.Net with { Epochs = 3, Hidden = [8] }, Iterations = 2 };
        var a = DpdNnIla.Run(u => pa.Run(u), x, small); var b = DpdNnIla.Run(u => pa.Run(u), x, small);
        Assert.Equal(a.U, b.U);
    }

    [Fact]
    public void CMP_CompressionPoint_TwoCarrierDispersivePa()
    {
        // a PA whose linear response tilts across the ±40 MHz carriers: the instantaneous AM-AM's low bins (carriers
        // cancelling) see the uncancelled dispersion, not the small-signal gain; P4dB must not be read there
        var disp = new WienerHammersteinPa { H1 = [new(0.15, 0.1), Complex.One, new(0.35, -0.2), new(0.1, 0.05)], H2 = [Complex.One, new(0.3, 0.1)] };
        foreach (var pa in new[] { WienerHammersteinPa.Default(), disp })
        {
            var xs = X(0.25 * 2);
            var lin = ReferenceEquals(pa, disp) ? 1 : 0;
            var ys = pa.Run(xs);
            var al = DpdAlign.Align(xs, ys, 64, true);
            var ya = DpdAlign.Undo(ys, al, true, divideGain: false);
            var cp = DpdCompression.Find(xs, ya, 4);
            // reference: P4dB of the memoryless core on a CW ramp is fixed by the AM-AM law; compare with a one-carrier probe
            var x1 = DpdAlignTestsHelper.OneCarrier(xs.Length, 0.25 * 2);
            var y1 = pa.Run(x1);
            var a1 = DpdAlign.Align(x1, y1, 64, true);
            var c1 = DpdCompression.Find(x1, DpdAlign.Undo(y1, a1, true, divideGain: false), 4);
            output.WriteLine($"pa {lin}: two-carrier P4dB in {cp.PinInstDb:0.00} dB (gss {cp.SmallSignalGainDb:0.00}), one-carrier {c1.PinInstDb:0.00} dB (gss {c1.SmallSignalGainDb:0.00})");
            Assert.True(Math.Abs(cp.PinInstDb - c1.PinInstDb) < 1.5, $"pa {lin}: two-carrier P4dB {cp.PinInstDb:0.00} vs one-carrier {c1.PinInstDb:0.00}");
        }
    }
}

internal static class DpdAlignTestsHelper
{
    public static Complex[] OneCarrier(int n, double rms)
    {
        var sig = SignalComposer.Generate(new SignalSpec { Carriers = [SignalSpec.ParseCarrier("NR;BW=20MHz;SCS=30kHz;Mod=64QAM;Off=0;P=0;Seed=1")], RecordSeconds = 0.25e-3 });
        var x = sig.Composite(491.52e6);
        double s = rms / Math.Sqrt(DpdMetrics.MeanPower(x));
        for (int i = 0; i < x.Length; i++) x[i] *= s;
        return x;
    }
}
