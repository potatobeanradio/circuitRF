// A DPD whose own sample rate is too low for the amplifier's regrowth leaves a flat floor, and only that is said to be one.
using System;
using System.Linq;
using RfCore.Dpd;
using Xunit;

namespace RfCore.Tests.Dpd;

public class DpdHeldByRateTests
{
    [Theory]
    [InlineData(-38, -48, -48, true)]     // regrowth to the edge of the band, a flat floor after
    [InlineData(-38, -48, -54, false)]    // shoulders: the model or its memory
    [InlineData(-49, -48, -48, false)]    // flat, but nothing was there before either
    [InlineData(-38, -58, -58, false)]    // flat and low enough to be of no interest
    public void OnlyAFlatFloorUnderWideRegrowth_IsTheRates(double edgeBefore, double beside, double edge, bool held)
    {
        const double rate = 122.88e6, half = 9e6;
        double[] f = [.. Enumerable.Range(0, 1024).Select(i => (i - 512) * rate / 1024)];
        double[] Psd(double near, double far) => [.. f.Select(v => Math.Abs(v) <= half ? 0 : near + (far - near) * Math.Min(1, (Math.Abs(v) - half) / (0.40 * rate - half)))];
        Assert.Equal(held, DpdMetrics.HeldByRate(f, Psd(-25, edgeBefore), Psd(beside, edge), -half, half, rate));
    }
}
