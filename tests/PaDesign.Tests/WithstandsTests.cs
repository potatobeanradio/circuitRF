using System.Numerics;
using CircuitRF.PaDesign.Plugin;

namespace CircuitRF.PaDesign.Tests;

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

    /// <summary>The pad found is the least one: behind it the two-port is just unconditionally stable, and behind a slightly smaller one it is not.</summary>
    [Fact]
    public void InputLoss_IsTheLeastPadThatSteadiesIt()
    {
        System.Numerics.Complex[,] M(double db) { double a = Math.Pow(10, -db / 20); return new System.Numerics.Complex[,] { { 0.8 * a * a, 0.05 * a }, { 6 * a, 0.7 } }; }
        var (need, at) = TuneStep.InputLoss([1, 2], [new System.Numerics.Complex[,] { { 0.1, 0.01 }, { 1, 0.1 } }, M(0)]);
        Assert.Equal(2, at);
        Assert.InRange(need, 0.1, 20);
        Assert.True(TuneStep.Mu(M(need + 0.01)).Load >= 1 && TuneStep.Mu(M(need - 0.05)).Load < 1);
        Assert.Equal(double.PositiveInfinity, TuneStep.InputLoss([1], [new System.Numerics.Complex[,] { { 0.1, 0.1 }, { 1, 1.02 } }]).Db);
    }
}
