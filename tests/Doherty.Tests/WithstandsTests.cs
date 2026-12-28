using System.Numerics;
using CircuitRF.Doherty.Plugin;

namespace CircuitRF.Doherty.Tests;

/// <summary>How much mismatch an amplifier stands before it can oscillate.</summary>
public sealed class WithstandsTests
{
    /// <summary>With both ports matched, the loop closes through S12·S21 alone: r² of it reaches 1 at r = 1/√|S12·S21|.</summary>
    [Fact]
    public void TheLimit_IsWhereTheLoopThroughBothTerminationsCloses()
    {
        Complex[,] M(double loop) => new Complex[,] { { 0, loop / 5 }, { 5, 0 } };
        double r = 1 / Math.Sqrt(2.25), limit = (1 + r) / (1 - r);
        Assert.InRange(TuneStep.Withstands([M(0.1), M(2.25)]), limit - 0.11, limit + 0.01);
        Assert.Equal(20, TuneStep.Withstands([M(0.1)]));
    }
}
