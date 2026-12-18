// DPD Phase 4 (brief DPD-4): transmitter / observation impairments and IQ-imbalance-aware DPD.
//
//   IMP  Impairment blocks against their equations: image level = −IRR, Butterworth −3 dB at BW/2, ZOH droop sinc(f/fs),
//        quantisation noise falls 6 dB per bit, phase-noise rms = the integrated profile, all switches off = identity.
//   AT9  With TX IQ imbalance ON, the conjugate-term DPD beats the plain DPD on image and EVM; the separate IQ corrector too.
//   SEN  Sensitivity table on the Wiener-Hammerstein PA: each impairment alone, ΔACPR1 / ΔEVM against the ideal DPD (shared LO).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using RfCore.Dpd;
using RfCore.Signals;
using Xunit;
using Xunit.Abstractions;

namespace RfCore.Tests.Dpd;

[Trait("Category", "Benchmark")]   // the DPD runs together took about 17 min, far over the ~5 s routine budget

public class DpdPhase4Tests(ITestOutputHelper output)
{
    private const double Fs = 245.76e6;
    private static readonly CarrierSpec Off30 = SignalSpec.ParseCarrier("NR;BW=20MHz;SCS=30kHz;Mod=64QAM;Off=30MHz;P=0;Seed=1");
    private static readonly CarrierSpec Cen = DpdCoreTests.Nr20;
    private static readonly Dictionary<string, ModulatedSignal> Sigs = [];

    private static ModulatedSignal Sig(CarrierSpec c, string key)
    {
        lock (Sigs)
            return Sigs.TryGetValue(key, out var s) ? s : Sigs[key] = SignalComposer.Generate(new SignalSpec { Carriers = [c], RecordSeconds = 0.25e-3 });
    }

    private static Complex[] X(CarrierSpec c, string key, double rms)
    {
        var x = Sig(c, key).Composite(Fs);
        double s = rms / Math.Sqrt(DpdMetrics.MeanPower(x));
        for (int i = 0; i < x.Length; i++) x[i] *= s;
        return x;
    }

    private static double Pch(Complex[] y, double f0) => SignalMeasure.Aclr(y, Fs, Off30, f0, 4096).ChannelPower;
    private static double ImageDbc(Complex[] y) => 10 * Math.Log10(Pch(y, -30e6) / Pch(y, 30e6));

    private static double Evm(ModulatedSignal s, Complex[] y, double off)
    {
        var d = SignalEvm.Demodulate(s.Carriers[0], s.RecordSeconds, y, Fs, 0, off, out _);
        return d is null ? double.NaN : SignalEvm.Evaluate(d).RmsPercent;
    }

    [Fact]
    public void IMP_BlocksFollowTheirEquations()
    {
        var x = X(Off30, "off", 0.3);
        // all switches off: identity
        Assert.Equal(x, DpdImpairments.ApplyTx(x, Fs, new DpdTxImpairments()));
        Assert.Equal(x, DpdImpairments.ApplyOrx(x, Fs, new DpdOrxImpairments()));
        // IQ imbalance: the image at -30 MHz sits at -IRR
        foreach (var (g, p) in new[] { (0.5, 3.0), (1.0, 5.0), (0.2, 1.0) })
        {
            var y = DpdImpairments.ApplyTx(x, Fs, new DpdTxImpairments { IqGainDb = g, IqPhaseDeg = p });
            double irr = DpdImpairments.ImageRejectionDb(g, p), img = ImageDbc(y);
            output.WriteLine($"IQ {g} dB / {p} deg: IRR {irr:0.00} dB, image {img:0.00} dBc");
            Assert.True(Math.Abs(img + irr) < 0.3, $"image {img:0.00} vs -IRR {-irr:0.00}");
        }
        // Butterworth: -3.01 dB at the cut-off BW/2, order n -> 6n dB/octave beyond
        var tone = Enumerable.Range(0, 4096).Select(i => Complex.FromPolarCoordinates(1, 2 * Math.PI * 256 * i / 4096.0)).ToArray(); // fs/16
        double fTone = Fs * 256 / 4096;
        double G(Complex[] a) => 10 * Math.Log10(DpdMetrics.MeanPower(a));
        Assert.Equal(-3.0103, G(DpdImpairments.Butterworth(tone, Fs, 2 * fTone, 5)), 2);
        Assert.Equal(-10 * Math.Log10(1 + Math.Pow(2, 10)), G(DpdImpairments.Butterworth(tone, Fs, fTone, 5)), 2);
        // ZOH droop at fs/16
        double sinc = Math.Sin(Math.PI / 16) / (Math.PI / 16);
        Assert.Equal(20 * Math.Log10(sinc), G(DpdImpairments.ApplyTx(tone, Fs, new DpdTxImpairments { DacZoh = true })), 3);
        // quantisation: noise falls ~6 dB per bit
        double Q(int b) { var q = DpdImpairments.Quantize(x, b, 0.3 * 4); return DpdMetrics.NmseDbAligned(x, q); }
        double q8 = Q(8), q12 = Q(12);
        output.WriteLine($"quantisation NMSE 8 bit {q8:0.0}, 12 bit {q12:0.0} dB");
        Assert.InRange(q8 - q12, 22, 26);
        // phase noise: rms of the record = the integrated profile over (df, fs/2)
        var prof = DpdImpairments.ParseProfile("1e4:-85,1e5:-95,1e6:-120,1e7:-140");
        var phi = DpdImpairments.PhaseNoise(1 << 18, Fs, prof, 3);
        double rmsRec = Math.Sqrt(phi.Select(v => v * v).Average()) * 180 / Math.PI;
        double rmsInt = DpdImpairments.RmsPhaseDeg(prof, Fs / (1 << 18), Fs / 2);
        output.WriteLine($"phase noise rms: record {rmsRec:0.000} deg, profile {rmsInt:0.000} deg");
        Assert.True(Math.Abs(rmsRec / rmsInt - 1) < 0.15);
    }

    [Fact]
    public void AT9_ConjugateDpdAndIqCorrector_BeatThePlainDpdUnderIqImbalance()
    {
        var pa = WienerHammersteinPa.Default();
        var tx = new DpdTxImpairments { IqGainDb = 1.0, IqPhaseDeg = 5.0 };
        Complex[] Plant(Complex[] u) => pa.Run(DpdImpairments.ApplyTx(u, Fs, tx));
        var sig = Sig(Off30, "off");
        var x = X(Off30, "off", 0.12);
        var o = new DpdIlaOptions { Model = DpdModelSpec.Mp(5, 3), Iterations = 6, StopDeltaNmseDb = 0.05 };
        var plain = DpdIla.Run(Plant, x, o);
        var conj = DpdIla.Run(Plant, x, o with { Model = DpdModelSpec.Mp(5, 3) with { Kq = 5, Lq = 3 } });
        // separate corrector: fitted on the no-DPD run, then the plain DPD learns through it
        var y0 = Plant(x);
        var al = DpdAlign.Align(x, y0, 32, true);
        var corr = DpdIqCorrector.Fit(x, DpdAlign.Undo(y0, al, true, divideGain: true), 3);
        var withCorr = DpdIla.Run(u => Plant(corr.Apply(u)), x, o);
        var ideal = DpdIla.Run(u => pa.Run(u), x, o);

        double off = 30e6;
        var rows = new[] { ("no DPD", plain.Y0), ("ideal modulator, plain DPD", ideal.Y), ("plain DPD", plain.Y), ("conjugate DPD", conj.Y),
                           ("IQ corrector + plain DPD", withCorr.Y) };
        foreach (var (name, y) in rows)
            output.WriteLine($"{name,-28} image {ImageDbc(y),7:0.0} dBc  EVM {Evm(sig, y, off),6:0.00} %  ACPR1 " +
                             $"{SignalMeasure.Aclr(y, Fs, Off30, off, 4096).WorstAcpr1,7:0.0} dBc");
        output.WriteLine($"IRR set {DpdImpairments.ImageRejectionDb(1, 5):0.0} dB, corrector fitted {corr.ImageRejectionDb:0.0} dB");
        Assert.True(ImageDbc(conj.Y) < ImageDbc(plain.Y) - 15, $"image: conj {ImageDbc(conj.Y):0.0} vs plain {ImageDbc(plain.Y):0.0}");
        Assert.True(Evm(sig, conj.Y, off) < Evm(sig, plain.Y, off), "EVM: conj not better than plain");
        Assert.True(ImageDbc(withCorr.Y) < ImageDbc(plain.Y) - 15, $"image: corrector {ImageDbc(withCorr.Y):0.0} vs plain {ImageDbc(plain.Y):0.0}");
        Assert.True(Math.Abs(corr.ImageRejectionDb - DpdImpairments.ImageRejectionDb(1, 5)) < 1.5);
    }

    [Fact]
    public void SEN_SensitivityTable_EachImpairmentAlone()
    {
        var pa = WienerHammersteinPa.Default();
        var sig = Sig(Cen, "cen");
        var x = X(Cen, "cen", 0.12);
        const string pn = "1e3:-80,1e4:-90,1e5:-100,1e6:-130,1e7:-150";
        var cases = new (string, DpdTxImpairments, DpdOrxImpairments)[]
        {
            ("ideal", new(), new()),
            ("TX DAC 10 bit, FS 12 dB", new() { DacBits = 10 }, new()),
            ("TX DAC ZOH droop", new() { DacZoh = true }, new()),
            ("TX recon. filter 150 MHz n5", new() { DacFilterBwHz = 150e6 }, new()),
            ("TX IQ 0.5 dB / 3 deg", new() { IqGainDb = 0.5, IqPhaseDeg = 3 }, new()),
            ("TX IQ skew 20 ps", new() { IqSkewSeconds = 20e-12 }, new()),
            ("TX LO leakage -40 dBc", new() { LoLeakageDbc = -40 }, new()),
            ("TX phase noise", new() { PhaseNoise = pn }, new()),
            ("TX CFO 1 kHz", new() { CfoHz = 1e3 }, new()),
            ("TX BB filter 100 MHz n5", new() { BbFilterBwHz = 100e6 }, new()),
            ("ORx BW 100 MHz n5", new(), new() { BwHz = 100e6 }),
            ("ORx ADC 10 bit", new(), new() { AdcBits = 10 }),
            ("ORx IQ 0.5 dB / 3 deg", new(), new() { IqGainDb = 0.5, IqPhaseDeg = 3 }),
            ("ORx DC -40 dBc", new(), new() { DcDbc = -40 }),
            ("ORx phase noise", new(), new() { PhaseNoise = pn }),
            ("ORx SNR 50 dB", new(), new() { SnrDb = 50 }),
            ("ORx gain error 0.5 dB", new(), new() { GainErrorDb = 0.5 }),
        };
        double a0 = 0, e0 = 0;
        foreach (var (name, tx, orx) in cases)
        {
            int call = 0;
            var truth = new List<Complex[]>();
            Complex[] Plant(Complex[] u)
            {
                var y = pa.Run(DpdImpairments.ApplyTx(u, Fs, tx, call));
                truth.Add(y);
                var lo = DpdImpairments.LoRotation(y.Length, Fs, tx, call);     // shared LO: the ORx takes the TX LO off
                return DpdImpairments.ApplyOrx(y, Fs, orx, call++, lo);
            }
            var r = DpdIla.Run(Plant, x, new DpdIlaOptions { Model = DpdModelSpec.Mp(7, 4), Iterations = 6, StopDeltaNmseDb = 0.05 });
            var y1 = truth[Math.Min(r.BestIteration, truth.Count - 1)];
            if (tx.CfoHz != 0)    // EVM with carrier-frequency tracking, as a signal analyser measures it
                y1 = [.. y1.Select((v, i) => v * Complex.FromPolarCoordinates(1, -2 * Math.PI * tx.CfoHz * i / Fs))];
            double ac = SignalMeasure.Aclr(y1, Fs, Cen, 0, 4096).WorstAcpr1, ev = Evm(sig, y1, 0);
            if (name == "ideal") { a0 = ac; e0 = ev; }
            output.WriteLine($"{name,-30} ACPR1 {ac,7:0.0} dBc (d {ac - a0,6:+0.0;-0.0;0.0})  EVM {ev,5:0.00} % (d {ev - e0,5:+0.00;-0.00;0.00})");
            Assert.False(double.IsNaN(ac));
            if (name != "ideal") Assert.True(ac > a0 - 3, $"{name} should not linearise better than ideal by 3 dB: {ac:0.0} vs {a0:0.0}");
        }
    }
}
