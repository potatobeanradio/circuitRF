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
}
