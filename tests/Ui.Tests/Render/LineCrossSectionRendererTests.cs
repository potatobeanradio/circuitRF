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

    [Fact]
    public void EveryCatalogStructure_DimensionsMatchTheGeometryTheyMeasure()
    {
        foreach (var info in LineStructureCatalog.All)
        {
            var p = LineStructureCatalog.DefaultParameters(info.Kind);
            if (info.HasBroadsideOffset)
                p = p with { O1 = 40e-6 };
            var problem = LineStructureCatalog.BuildProblem(info.Kind, p);
            var calls = LineCrossSectionRenderer.PlanDimensionCallouts(info.Kind, p, problem);
            var byName = calls.GroupBy(c => c.Name).ToDictionary(g => g.Key, g => g.First().Metres);

            Assert.True(byName.ContainsKey("W1"), info.Name);
            Assert.True(byName.ContainsKey("W2"), info.Name);
            Assert.True(byName.ContainsKey("T1"), info.Name);
            Assert.True(byName.ContainsKey("H1"), info.Name);
            Assert.Equal(p.T, byName["T1"], 9);
            Assert.Equal(p.H1, byName["H1"], 9);
            Assert.False(byName.ContainsKey("H"), info.Name);

            foreach (string key in info.GeometryKeys.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                if (key is "Er1" or "Er2" or "Er3" or "Er4" or "CEr" or "CSEr" or "REr") continue;
                if (key == "O1" && Math.Abs(p.O1) <= 1e-12) continue;
                Assert.True(byName.ContainsKey(key), $"{info.Name} is missing {key}");
            }

            if (info.HasH2) Assert.Equal(p.H2, byName["H2"], 9);
            if (info.HasH3) Assert.Equal(p.H3, byName["H3"], 9);
            if (info.HasH4) Assert.Equal(p.H4, byName["H4"], 9);
            if (info.Kind == LineStructureKind.CentredStripline)
                Assert.Equal(p.H2, byName["H2"], 9);
            if (info.IsDifferential && !info.HasBroadsideOffset && info.Kind != LineStructureKind.BroadsideCoupledStripline)
                Assert.Equal(p.S, byName["S1"], 9);
            if (info.HasCoplanarGround)
                Assert.Equal(p.D1, byName["D1"], 9);
            if (info.HasGroundStrips)
            {
                Assert.Equal(p.G1, byName["G1"], 9);
                Assert.Equal(p.G2, byName["G2"], 9);
            }
            if (info.HasCutout)
            {
                Assert.Equal(p.Cgs1, byName["CGS1"], 9);
                Assert.Equal(p.T2, byName["T2"], 9);
            }
            bool sidewall = problem.DielectricPolygons.Any(poly => poly.Name == "SolderMask")
                && info.Kind is LineStructureKind.CoatedMicrostrip or LineStructureKind.EdgeCoupledCoatedMicrostrip;
            if (sidewall && p.C3 > 1e-9) Assert.Equal(p.C3, byName["C3"], 9);
            if (!sidewall) Assert.False(byName.ContainsKey("C3"), info.Name);
            if (!sidewall) Assert.False(byName.ContainsKey("CS3"), info.Name);

            // The solver window coats the uncoated microstrip kinds in place, and the canvas
            // keeps the uncoated kind. That drawing still has to name C3.
            if (info.Kind is LineStructureKind.SurfaceMicrostrip or LineStructureKind.EdgeCoupledSurfaceMicrostrip)
            {
                var coatedKind = info.Kind == LineStructureKind.SurfaceMicrostrip
                    ? LineStructureKind.CoatedMicrostrip
                    : LineStructureKind.EdgeCoupledCoatedMicrostrip;
                var coated = LineStructureCatalog.DefaultParameters(coatedKind);
                var coatedProblem = LineStructureCatalog.BuildProblem(coatedKind, coated);
                var coatedCalls = LineCrossSectionRenderer.PlanDimensionCallouts(info.Kind, coated, coatedProblem);
                Assert.Contains(coatedCalls, c => c.Name == "C3" && Math.Abs(c.Metres - coated.C3) < 1e-12);
            }
            if (!info.HasCoatC4) Assert.False(byName.ContainsKey("C4"), info.Name);

            foreach (var call in calls)
            {
                string text = LineCrossSectionRenderer.Fmt(call.Metres, CrossSectionUnit.Microns);
                Assert.EndsWith(" µm", text);
                double shown = double.Parse(text[..^3], System.Globalization.CultureInfo.InvariantCulture);
                Assert.Equal(call.Metres * 1e6, shown, 3);
            }
        }
    }

    [Fact]
    public void CalloutText_KeepsTheGeometryFieldValue()
    {
        Assert.Equal("107.95 µm", LineCrossSectionRenderer.Fmt(107.95e-6, CrossSectionUnit.Microns));
        Assert.Equal("30.48 µm", LineCrossSectionRenderer.Fmt(30.48e-6, CrossSectionUnit.Microns));
        Assert.Equal("35 µm", LineCrossSectionRenderer.Fmt(35e-6, CrossSectionUnit.Microns));
        Assert.Equal("1.2 mil", LineCrossSectionRenderer.Fmt(30.48e-6, CrossSectionUnit.Mils));
        Assert.Equal("0.108 mm", LineCrossSectionRenderer.Fmt(107.95e-6, CrossSectionUnit.Millimeters));
    }
}
