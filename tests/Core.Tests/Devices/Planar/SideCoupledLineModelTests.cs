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
        Assert.NotNull(Assert.IsType<SideCoupledLineModel>(Of("SCLIN")).Geometry.Above);
        foreach (var bad in new Action[] { () => Of("COAX", ("Di", 4e-3)), () => Of("CPW", ("W", 1e-3)), () => Of("SCLIN", ("S", 0)) })
            Assert.ThrowsAny<ArgumentException>(bad);
    }
}
