using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Render;
using Xunit;

namespace CircuitRF.Ui.Tests.Render;

public class LineCrossSectionRendererTests
{
    [Theory]
    [InlineData(LineStructureKind.CoatedMicrostrip, false)]
    [InlineData(LineStructureKind.EdgeCoupledCoatedMicrostrip, true)]
    [InlineData(LineStructureKind.EdgeCoupledOffsetStripline, false)]
    [InlineData(LineStructureKind.CoatedCpwg, true)]
    [InlineData(LineStructureKind.BroadsideCoupledStripline, false)]
    public void RenderToPngBytes_ProducesNonEmptyValidPngHeadlessly(LineStructureKind kind, bool isDark)
    {
        var p = LineStructureCatalog.DefaultParameters(kind);
        var res = LineSolverService.Solve(new LineSolverRequest(kind, p, ExplicitFrequenciesHz: [1e9]));

        byte[] png = LineCrossSectionRenderer.RenderToPngBytes(
            kind, p, res.Problem, 640, 320,
            new LineCrossSectionRenderOptions(
                IsDark: isDark,
                ShowDimensions: true,
                ShowMesh: true,
                PreviewSegments: res.Solve.PreviewSegments,
                SolvedZOhms: res.Solve.StaticZ0,
                SolvedEeff: res.Solve.StaticEeff));

        Assert.True(png.Length > 2000, $"Expected rich PNG, got {png.Length} bytes");
        // PNG magic header
        Assert.Equal(0x89, png[0]);
        Assert.Equal((byte)'P', png[1]);
        Assert.Equal((byte)'N', png[2]);
        Assert.Equal((byte)'G', png[3]);
    }
}
