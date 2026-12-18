// DPD Case 2 (docs/design/dpd.md §10): the DPD plane A inside the circuit, reached through a source → A compensator.
//
//   AT8  Interior node A: after the source → A compensation fitted on a low-drive run, v_A tracks u with a residual below
//        -30 dB (uncompensated it does not), and the DPD learned on the A → B plant linearises as well as one at the source.
//   AT8c The compensator must be identified over the DPD output band: a wideband multisine probe, not the channel only.
//   AT8b A mildly nonlinear upstream path: the memory-polynomial compensator beats the FIR one on the residual at the drive.

using System;
using System.Linq;
using System.Numerics;
using RfCore.Dpd;
using RfCore.Signals;
using Xunit;
using Xunit.Abstractions;

namespace RfCore.Tests.Dpd;

[Trait("Category", "Benchmark")]   // the DPD runs together took about 17 min, far over the ~5 s routine budget

public class DpdCase2Tests(ITestOutputHelper output)
{
    private const double Fs = DpdCoreTests.Fs;
    private static ModulatedSignal? _sig;
    private static ModulatedSignal Signal => _sig ??= SignalComposer.Generate(new SignalSpec { Carriers = [DpdCoreTests.Nr20], RecordSeconds = 0.25e-3 });

    private static Complex[] X(double rms)
    {
        var x = Signal.Composite(Fs);
        double s = rms / Math.Sqrt(DpdMetrics.MeanPower(x));
        for (int i = 0; i < x.Length; i++) x[i] *= s;
        return x;
    }

    // upstream network: dispersive (a match / driver with ripple), 2 samples of delay, gain 0.8
    private static readonly Complex[] Hup = [new(0, 0.1), new(0.15, 0), new(0.8, 0.1), new(0.45, -0.3), new(-0.2, 0.05), new(0, 0.1)];

    private static Complex[] Upstream(Complex[] s, double cubic = 0)
    {
        int n = s.Length;
        var d = s.Select(v => v * (1 - cubic * (v.Real * v.Real + v.Imaginary * v.Imaginary))).ToArray();   // mild compression
        var y = new Complex[n];
        for (int i = 0; i < n; i++)
        {
            Complex acc = Complex.Zero;
            for (int l = 0; l < Hup.Length; l++) acc += Hup[l] * d[((i - l) % n + n) % n];
            y[i] = acc;
        }
        return y;
    }

    /// <summary>A path no short FIR matches exactly: one complex pole (an RC / match corner) plus a delay of 2 samples.</summary>
    private static Complex[] Iir(Complex[] s)
    {
        int n = s.Length;
        var y = new Complex[n];
        var pole = new Complex(0.55, 0.25);
        Complex st = Complex.Zero;
        for (int pass = 0; pass < 2; pass++)            // twice round the periodic record: the state settles
            for (int i = 0; i < n; i++) { st = pole * st + (1 - pole) * s[((i - 2) % n + n) % n]; if (pass == 1) y[i] = 0.8 * st; }
        return y;
    }

    [Fact]
    public void AT8c_WidebandProbe_HoldsOverTheWideDpdOutput()
    {
        // the compensator must hold over the DPD output's band (~5x the signal), not only over the channel
        var pa = WienerHammersteinPa.Default();
        var x = X(0.15);
        var u = DpdIla.Run(v => pa.Run(v), x, new DpdIlaOptions { Model = DpdModelSpec.Mp(5, 4), Iterations = 4 }).U;   // a real, wide DPD output
        var narrow = DpdPathCompensator.Fit(X(0.015), Iir(X(0.015)), 32);
        var ms = DpdPathCompensator.Multisine(x.Length, Fs, 0.8 * Fs);
        for (int i = 0; i < ms.Length; i++) ms[i] *= 0.015;
        var wide = DpdPathCompensator.Fit(ms, Iir(ms), 32);
        double rN = DpdPathCompensator.ResidualDb(u, Iir(narrow.Apply(u))), rW = DpdPathCompensator.ResidualDb(u, Iir(wide.Apply(u)));
        output.WriteLine($"IIR path, residual on the DPD output: narrow (NR) probe {rN:0.0} dB, wideband multisine probe {rW:0.0} dB");
        Assert.True(rW < -30, $"wideband probe residual {rW:0.0} dB");
        Assert.True(rW < rN - 20, $"wideband {rW:0.0} vs narrow {rN:0.0} dB");
    }

    private static double Acpr(Complex[] y) => SignalMeasure.Aclr(y, Fs, DpdCoreTests.Nr20, 0, 4096).WorstAcpr1;

    [Fact]
    public void AT8_InteriorNode_TracksU_AndTheDpdWorksThroughIt()
    {
        var pa = WienerHammersteinPa.Default();
        double drive = 0.15;
        var x = X(drive);
        // low-drive characterisation of source -> A (20 dB below the drive)
        var sLow = X(drive / 10);
        var comp = DpdPathCompensator.Fit(sLow, Upstream(sLow), 16);
        double before = DpdPathCompensator.ResidualDb(x, Upstream(x).Select(v => v).ToArray());
        // "before" with an ideal flat gain would be -inf; it is the dispersion that leaves a residual
        double after = DpdPathCompensator.ResidualDb(x, Upstream(comp.Apply(x)));
        output.WriteLine($"FIR fit {comp.FitNmseDb:0.0} dB; residual of v_A against u: uncompensated {before:0.0} dB, compensated {after:0.0} dB");
        Assert.True(after < -30, $"compensated residual {after:0.0} dB");
        Assert.True(before > -30, $"uncompensated the network should miss -30 dB: {before:0.0} dB");

        // DPD on the A -> B plant (u is what node A sees) against a DPD at the PA's own input
        var o = new DpdIlaOptions { Model = DpdModelSpec.Mp(5, 4), Iterations = 6, StopDeltaNmseDb = 0.05 };
        double g0 = comp.H0.Magnitude;
        var viaA = DpdIla.Run(u => pa.Run(Upstream(comp.Apply(u))), x.Select(v => v / g0).ToArray(), o);   // same level at A as x at the PA
        var direct = DpdIla.Run(u => pa.Run(u), x, o);
        double a0 = Acpr(direct.Y0), aA = Acpr(viaA.Y), aD = Acpr(direct.Y);
        output.WriteLine($"ACPR1: no DPD {a0:0.0}, DPD at the PA input {aD:0.0}, DPD at node A through the compensator {aA:0.0} dBc");
        Assert.True(a0 - aA > 15, $"node-A DPD: {a0:0.0} -> {aA:0.0}");
        Assert.True(aA < aD + 3, $"node-A DPD {aA:0.0} vs direct {aD:0.0}");
    }

    [Fact]
    public void AT8b_NonlinearUpstream_MpCompensatorBeatsTheFir()
    {
        double drive = 0.3, cubic = 0.2;   // peaks |s| ~ 1.1: compression stays monotonic (fold-back at 1.29)
        var x = X(drive);
        var sLow = X(drive / 10);
        var fir = DpdPathCompensator.Fit(sLow, Upstream(sLow, cubic), 16);
        double rFir = DpdPathCompensator.ResidualDb(x, Upstream(fir.Apply(x), cubic));
        // MP option: fitted at the operating drive on the FIR-compensated run
        var mp = DpdPathCompensator.Fit(sLow, Upstream(sLow, cubic), 16);
        double fitDb = mp.FitMp(x, Upstream(mp.Apply(x), cubic), DpdModelSpec.Mp(5, 4));
        double rMp = DpdPathCompensator.ResidualDb(x, Upstream(mp.Apply(x), cubic));
        output.WriteLine($"nonlinear upstream: FIR residual {rFir:0.0} dB, MP residual {rMp:0.0} dB (MP fit {fitDb:0.0} dB)");
        // one-pass post-inverse: biased like a single ILA step (fit -52 dB, applied ~-38 dB), still clearly better than the FIR
        Assert.True(rMp < rFir - 3, $"MP {rMp:0.0} vs FIR {rFir:0.0} dB");
    }
}
