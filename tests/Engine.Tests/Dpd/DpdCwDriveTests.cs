using System;
using System.Linq;
using System.Numerics;
using CircuitRF.Core.Design;
using CircuitRF.Engine.Dpd;
using RfCore.Dpd;
using Xunit;

namespace CircuitRF.Engine.Tests.Dpd;

/// <summary>DriveBy=cw: the static curve of a power sweep in place of the probe run (design decision D29).</summary>
public class DpdCwDriveTests
{
    // a soft limiter: 30 dB of gain, saturating at 40 dBm, swept as the runner sweeps it
    private static DpdCwCurve Limiter()
    {
        double Gain(double p) => p + 30 - 10 * Math.Log10(1 + Math.Pow(10, (p + 30 - 40) / 10)) - p;
        double[] pin = [.. Enumerable.Range(0, 46).Select(i => -20.0 + i)];
        return new DpdCwCurve(pin, [.. pin.Select(Gain)], [.. pin.Select(p => p > 0 ? p : 0)]);
    }

    private static Complex[] Noise(int n, double meanW)
    {
        var rng = new Random(1); var x = new Complex[n];
        for (int i = 0; i < n; i++) x[i] = Complex.FromPolarCoordinates(Math.Sqrt(-meanW * Math.Log(1 - rng.NextDouble())), 2 * Math.PI * rng.NextDouble());
        return x;
    }

    [Fact]
    public void Apply_IsTheCurve_AndHoldsTheOutputAboveTheSweep()
    {
        var c = Limiter();
        foreach (double p in new[] { -10.0, 3.5, 12.0 })
        {
            var y = c.Apply([Complex.FromPolarCoordinates(Math.Pow(10, (p - 30) / 20), 0.3)])[0];
            Assert.Equal(p + 30 - 10 * Math.Log10(1 + Math.Pow(10, (p - 10) / 10)), 20 * Math.Log10(y.Magnitude) + 30, 0.06);
            Assert.Equal(0.3 + Math.Max(p, 0) * Math.PI / 180, y.Phase, 1e-6);
        }
        double top = c.PinDbm[^1] + c.GainDb[^1];
        Assert.Equal(top, 20 * Math.Log10(c.Apply([new Complex(Math.Pow(10, (c.PinDbm[^1] + 6 - 30) / 20), 0)])[0].Magnitude) + 30, 1e-9);
        Assert.Equal(Complex.Zero, c.Apply([Complex.Zero])[0]);
    }

    [Fact]
    public void PinFor_IsWhereTheOutputIsReached_AndTheTopWhenItIsNot()
    {
        var c = Limiter();
        double p = c.PinFor(36.0);
        Assert.Equal(36.0, 20 * Math.Log10(c.Apply([new Complex(Math.Pow(10, (p - 30) / 20), 0)])[0].Magnitude) + 30, 0.02);
        Assert.Equal(c.PinDbm[^1], c.PinFor(45.0));
    }

    [Fact]
    public void ScaledThroughTheCurve_TheSignalReachesTheTarget()
    {
        var c = Limiter(); var x = Noise(20000, 1e-3); var probe = Noise(20000, 0.05);
        double target = Math.Pow(10, (33.0 - 30) / 10);
        var est = DpdDrive.ScaleForPout(x, probe, c.Apply(probe), target);
        double pout = DpdMetrics.MeanPower(c.Apply([.. x.Select(v => v * est.Scale)]));
        Assert.Equal(33.0, 10 * Math.Log10(pout) + 30, 0.05);
    }

    /// <summary>Up to 0.1 dB short a DPD runs and says so; more is asked, and refused with nobody to ask (dpd --force answers yes).</summary>
    [Theory]
    [InlineData(-0.5, null, true, 0)] [InlineData(0.02, null, true, 0)] [InlineData(0.09, null, true, 0)]
    [InlineData(0.3, null, false, 0)] [InlineData(0.3, false, false, 1)] [InlineData(0.3, true, true, 1)]
    public void PeakPowerShort_RunsWhenSlight_AsksWhenNot(double over, bool? answer, bool runs, int questions)
    {
        int asked = 0; var said = new System.Collections.Generic.List<string>();
        var control = new RunControl { Confirm = answer is { } yes ? q => { asked++; Assert.Contains("0.3 dB short at 3600 MHz", q.Heading); return yes; } : null };
        double Run() => DpdPeaks.Short("DPD1", 3.6e9, 40.8, 8.2, 49.0 - over, control.Child(), said.Add);
        if (runs) { Assert.Equal(Math.Max(over, 0), Run(), 9); Assert.Equal(over > 0 ? 1 : 0, said.Count); }
        else Assert.Contains("--force", Assert.Throws<DpdRefusalException>(() => Run()).Message);
        Assert.Equal(questions, asked);
    }

    [Theory]
    [InlineData(null, 64)] [InlineData("auto", 64)] [InlineData("32", 32)] [InlineData("16", 16)] [InlineData("128", 128)]
    public void RfPoints_AutoIs64(string? value, int points)
    {
        var a = new DpdAnalysis("DPD1");
        if (value is not null) a = a.With([new("RfPoints", value)]);
        Assert.Equal(points, DpdRunner.RfPoints(a));
    }

    [Theory]
    [InlineData("8")] [InlineData("48")] [InlineData("many")]
    public void RfPoints_AnythingElseIsRefused(string value) =>
        Assert.Equal("dpd.plant.rf-points", Assert.Throws<DpdRefusalException>(() => DpdRunner.RfPoints(new DpdAnalysis("DPD1").With([new("RfPoints", value)]))).Diagnostic.Id);

    [Fact]
    public void TheSweepIsTheDefault()
    {
        var a = new DpdAnalysis("DPD1");
        Assert.Equal("cw", a.Get("DriveBy")); Assert.Equal("", a.Get("KnownGain")); Assert.Equal("0.5", a.Get("PoutTol"));
    }

    /// <summary>Baseband: voltage over current through 0.5 Ω and 2 nH is that impedance where there is current, and nothing where there is none or where
    /// the voltage is somebody else's.</summary>
    [Fact]
    public void Baseband_IsTheImpedance_WhereTheCurrentSaysSo()
    {
        const double rate = 256e6; const int n = 1 << 15;
        var rng = new Random(2); var i = new Complex[n]; var v = new Complex[n]; var other = new Complex[n];
        for (int k = 1; k < n / 8; k++)                                                            // lines from DC to 32 MHz
        {
            double f = k * rate / n, a = 2 * Math.PI * rng.NextDouble(), b = 2 * Math.PI * rng.NextDouble();
            var c = Complex.FromPolarCoordinates(1, a);
            var z = new Complex(0.5, 2 * Math.PI * f * 2e-9);
            i[k] = c; i[n - k] = Complex.Conjugate(c); v[k] = z * c; v[n - k] = Complex.Conjugate(v[k]);
            other[k] = Complex.FromPolarCoordinates(5, b); other[n - k] = Complex.Conjugate(other[k]);
        }
        RfCore.Signals.Fft.Transform(i, inverse: true); RfCore.Signals.Fft.Transform(v, inverse: true); RfCore.Signals.Fft.Transform(other, inverse: true);
        var (freq, got) = DpdBaseband.Impedance(v, i, rate);
        for (int k = 0; k < freq.Length; k++)
            if (freq[k] < 30e6) Assert.Equal(0, (got[k] - new Complex(0.5, 2 * Math.PI * freq[k] * 2e-9)).Magnitude, 0.02);
            else if (freq[k] > 40e6) Assert.True(double.IsNaN(got[k].Real));
        Assert.All(DpdBaseband.Impedance(other, i, rate).Z, z => Assert.True(double.IsNaN(z.Real)));
    }
}
