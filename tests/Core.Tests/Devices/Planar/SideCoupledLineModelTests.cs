using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Devices.Coupled;
using CircuitRF.Core.Devices.Planar;
using CircuitRF.Core.Expressions;
using Xunit;

namespace CircuitRF.Core.Tests.Devices.Planar;

public class SideCoupledLineModelTests
{
    /// <summary>Thin strips midway between the planes have an exact answer, in complete elliptic integrals.</summary>
    [Theory]
    [InlineData(170e-6, 100e-6, 400e-6)]
    [InlineData(400e-6, 50e-6, 1000e-6)]
    [InlineData(300e-6, 600e-6, 1000e-6)]
    public void Sclin_IsTheExactThinStriplinePair_Within1p5Percent(double w, double s, double b)
    {
        double a = Math.Tanh(Math.PI * w / (2 * b)), c = Math.Tanh(Math.PI * (w + s) / (2 * b));
        double Exact(double k) => PlanarLineLoss.Eta0 / 4 / Math.Sqrt(4.4) * EllipticRatio.Of(Math.Sqrt(1 - k * k), k);
        var m = new SideCoupledLineModel(new SideCoupledGeometry(w, s, 0, b / 2, 4.4, b / 2, null), 1e-3, 5.8e7, 0, "SCLIN:X1").Modes;
        Assert.InRange(m.Ze / Exact(a * c), 0.985, 1.015);
        Assert.InRange(m.Zo / Exact(a / c), 0.985, 1.015);
        Assert.Equal(4.4, m.EeffE);
    }

    /// <summary>Thin strips between wide grounds with only air around them have an exact answer too: the square of the coordinate
    /// opens a quarter of the plane into half of it.</summary>
    [Theory]
    [InlineData(1.4e-3, 0.5e-3, 0.3e-3)]
    [InlineData(0.2e-3, 0.1e-3, 0.4e-3)]
    public void Cpwclin_IsTheExactThinPairInAir_Within2Percent(double w, double s, double g)
    {
        double a = Math.Pow(s / 2, 2), b = Math.Pow(s / 2 + w, 2), c = Math.Pow(s / 2 + w + g, 2);
        double Exact(double k2) => PlanarLineLoss.Eta0 / 2 * EllipticRatio.Of(Math.Sqrt(1 - k2), Math.Sqrt(k2));
        var m = new SideCoupledLineModel(new SideCoupledGeometry(w, s, 0, 1e-3, 1, null, g, Plane: false), 1e-3, 5.8e7, 0, "CPWCLIN:X1").Modes;
        Assert.InRange(m.Ze / Exact((b - a) / (c - a)), 0.98, 1.02);
        Assert.InRange(m.Zo / Exact((b - a) * c / ((c - a) * b)), 0.98, 1.02);
    }

    /// <summary>Copper beside a stripline lowers its Z0; moved away, it leaves the stripline, and the field solve of the two agree.</summary>
    [Fact]
    public void Gslin_IsTheStriplineWithItsCopperFar_AndLowerWithItNear()
    {
        const double w = 0.3e-3, h = 0.4e-3, t = 18e-6;
        double Z(double g) => new GroundedStriplineModel(w, g, 1e-3, h, h, t, 4.4, 5.8e7, 0, "GSLIN:X1").LineAt(1e9).Z0;
        double plain = new StriplineModel(w, 1e-3, h, h, t, 4.4, 5.8e7, 0, "SLIN:X1").LineParameters(1e9).Z0;
        Assert.Equal(plain, Z(5e-3), plain * 1e-6);
        Assert.InRange(Z(0.1e-3) / plain, 0.75, 0.95);
        Assert.Equal(w, PlanarLineSynthesis.GslinWidth(Z(0.2e-3), 0.2e-3, h, h, t, 4.4, new MicrostripValidityReporter("GSLIN")), w * 1e-6);
    }

    /// <summary>What a netlist instance that states its dimensions becomes, and what each refuses.</summary>
    [Fact]
    public void TheFactory_BuildsEachLine_AndRefusesOneThatCannotExist()
    {
        static ComponentModel Of(string type, params (string, double)[] p) =>
            ComponentModelFactory.TryCreate(type, p.ToDictionary(x => x.Item1, x => new Value(x.Item2)))!;
        Assert.Equal(50.05, Assert.IsType<CoaxialLineModel>(Of("COAX")).LineAt(1e9).Z0, 0.1);
        // 90 degrees at 1 GHz, stated or as the length it is
        var stated = Assert.IsType<CoaxialLineModel>(Of("COAX", ("E", Math.PI / 2), ("F", 1e9), ("TanD", 0), ("Sigma", 0)));
        Assert.Equal(Math.PI / 2, stated.LineAt(1e9).GammaLength.Imaginary, 9);
        Assert.IsType<UngroundedCoplanarLineModel>(Of("CPW", ("W", 1e-3), ("G", 2e-4), ("L", 1e-2)));
        Assert.NotNull(Assert.IsType<SideCoupledLineModel>(Of("CPWGCLIN")).Geometry.G);
        Assert.False(Assert.IsType<SideCoupledLineModel>(Of("CPWCLIN")).Geometry.Plane);
        Assert.NotNull(Assert.IsType<SideCoupledLineModel>(Of("SCLIN")).Geometry.Above);
        Assert.IsType<GroundedStriplineModel>(Of("GSLIN", ("W", 3e-4), ("G", 2e-4), ("L", 1e-2)));
        var tri = Assert.IsType<SideCoupledLineModel>(Of("GSCLIN")).Geometry;
        Assert.True(tri is { G: not null, Above: not null });
        Assert.Contains("FieldSolve=yes", Assert.ThrowsAny<Exception>(() => Of("MLIN", ("Cutout", 1e-3))).Message);
        foreach (var bad in new Action[] { () => Of("COAX", ("Di", 4e-3)), () => Of("CPW", ("W", 1e-3)), () => Of("SCLIN", ("S", 0)) })
            Assert.ThrowsAny<ArgumentException>(bad);
    }
}
