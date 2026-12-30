// A two-band fit made from blocks of rows is the fit made from whole columns, whatever the block a sample falls in.
using System;
using System.Linq;
using System.Numerics;
using RfCore.Dpd;
using Xunit;

namespace RfCore.Tests.Dpd;

public class DpdSolveRowsTests
{
    [Fact]
    public void AFitFromBlocksOfRows_IsTheFitFromWholeColumns()
    {
        var random = new Random(5);
        Complex Noise() => new(random.NextDouble() - 0.5, random.NextDouble() - 0.5);
        const int n = 40_000;
        Complex[][] bands = [[.. Enumerable.Range(0, n).Select(_ => Noise())], [.. Enumerable.Range(0, n).Select(_ => Noise())]];
        var basis = new DpdNBandBasis(2, 0, 5, 3);
        var truth = Enumerable.Range(0, basis.Count).Select(_ => Noise()).ToArray();
        var target = basis.Apply(bands, truth).Select(v => v + 0.01 * Noise()).ToArray();

        var whole = DpdSolve.Solve(basis.Columns(bands, 0, n), target);
        var blocks = DpdSolve.SolveRows(basis.Count, (start, count) => basis.Columns(bands, start, count), target);

        Assert.InRange(whole.FitNmseDb, -60, -20);
        Assert.Equal(whole.FitNmseDb, blocks.FitNmseDb, 6);
        Assert.Equal(whole.CondPhi, blocks.CondPhi, 1e-8 * whole.CondPhi);
        Assert.Equal(whole.Lambda, blocks.Lambda, 1e-6 * whole.Lambda + 1e-15);
        Assert.All(whole.Coeffs.Zip(blocks.Coeffs), c => Assert.True((c.First - c.Second).Magnitude < 1e-8, $"{c.First} vs {c.Second}"));
    }
}
