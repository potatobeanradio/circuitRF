// ================================================================
//  HoverSampleTests.cs  —  a hovered point reads the frequency it was drawn from
// ================================================================

using System.Numerics;
using CircuitRF.Ui.DataDisplay;
using RfCore;
using Xunit;

namespace CircuitRF.Ui.Tests.DataDisplay;

public class HoverSampleTests
{
    /// <summary>A sample that cannot be drawn is skipped, so after it a point's index is not its frequency's. The hover
    /// on a Smith chart reads the frequency through <see cref="Trace.SampleOfPoint"/>.</summary>
    [Fact]
    public void APointAfterASkippedSample_ReadsItsOwnFrequency()
    {
        var snp = new SNP(new[] { 1e9, 2e9, 3e9 }, 1, MatrixType.S, MatrixFormat.MA, new Complex(50, 0));
        snp.Matrices[0][0, 0] = new Complex(0.1, 0.1);
        snp.Matrices[1][0, 0] = new Complex(double.NaN, double.NaN);
        snp.Matrices[2][0, 0] = new Complex(0.3, 0.3);
        var trace = new Trace(snp, MatrixType.S, 0, 0, DependentVarFormat.Complex);
        trace.BuildPath(PlotType.Smith, FreqUnit.GHz);

        Assert.Equal(2, trace.Points.Count);
        Assert.Equal(0, trace.SampleOfPoint(0));
        Assert.Equal(2, trace.SampleOfPoint(1));
    }
}
