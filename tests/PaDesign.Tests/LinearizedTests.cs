namespace CircuitRF.PaDesign.Tests;

/// <summary>DOH-15 keeps one test (L2 on one small case); its gate values are in brief-doh-15's findings.</summary>
public sealed class LinearizedTests
{
    /// <summary>§9.3's L2 on the textbook two-way at its centre: at the specified 100 W average the peak is reached, the
    /// limits are met and the efficiency is L1's; asked for 2.5 dB more, the signal's peak passes P3dB by that much less the
    /// headroom, it is marked clipped with the shortfall past the clipping table's 1 dB allowance, and the highest average
    /// meeting the limits is the actual peak plus the allowance over the PAPR. It holds the clip arithmetic, the table and
    /// the verdict that the ledger, the step and the scoreboard all read.</summary>
    [Fact]
    public void L2_MarksAClippedPeak_AndFindsTheHighestPowerMeetingTheLimits()
    {
        var p = TwoWay.Classic(new TwoWaySpec { Centre = 2e9, PeakPower = 631, PeakingLaw = ConductionLaw.ClassC });
        var g = Evaluator.Solve(p, [2e9], Evaluator.Linspace(0.02, 1, 50));
        var sig = SignalDistribution.ClippedRayleigh(8);
        var lim = new LinearityLimits(-45, 3.5);

        var ok = Linearized.L2(g, sig, 100, lim)[0];
        Assert.True(ok.Met);
        Assert.Equal(Linearized.L1(g, sig, 100)[0], ok.Efficiency, 12);
        Assert.Equal(1.0, ok.AllowanceDb, 2);
        Assert.Equal(g.PeakPower(0) * Math.Pow(10, 0.1) / Math.Pow(10, 0.8), ok.MaxAverage, 6);

        var hot = Linearized.L2(g, sig, 100 * Math.Pow(10, 0.25), lim)[0];
        double clip = 10 * Math.Log10(100 * Math.Pow(10, 0.25) * sig.Ratio.Max() / g.PeakPower(0));
        Assert.False(hot.Met);
        Assert.Equal(clip, hot.ClipDb, 9);
        Assert.Equal(clip - 1.0, hot.ShortfallDb, 2);
        Assert.True(hot.AclrDbc > -45 && hot.Beyond);
        Assert.Equal(ok.MaxAverage, hot.MaxAverage, 9);
    }
}
