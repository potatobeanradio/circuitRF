using CircuitRF.Core;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Core.Tests.Composed;
using static CircuitRF.Engine.Tests.Composed.ComposedFetEquivalenceTests;

namespace CircuitRF.Engine.Tests.Composed;

/// <summary>
/// brief-modelcomposer-9 R-mc9-2: the thermal node. Pin 4 of a four-pin instance IS the node whose voltage is ΔT — the
/// compact-model convention for an exposed thermal terminal ([P1] Fig. 6.32's Rth ∥ Cth from Tj to the ambient; [R11]
/// ch. 7's "fourth terminal, loaded by the thermal impedance") — so a network attached there sits in parallel with the
/// model's own Rth. Rth scales by N0/N and Cth by N/N0 (D9).
/// </summary>
public sealed class ThermalPinTests
{
    private const double Rth = 50, Cth = 1e-9;

    private static readonly string ModelPath = ComposedTestModels.WriteTemp(SelfHeating());

    /// <summary>The shared test device over 0–200 °C, its drain current falling 0.2 %/K, with one thermal pole.</summary>
    private static ComposedModel SelfHeating()
    {
        var m = ComposedTestModels.Model(ModelTemperature.Range(0, 200), n0: 4);
        return m with
        {
            Thermal = ModelThermal.Single(Rth, Cth),
            Core = m.Core with
            {
                Id = Constituent.Equation(ComposedTestModels.IdEq + "*(1-0.002*(T-25))", ["vgs", "vds", "T"], ComposedTestModels.IdParams),
            },
        };
    }

    /// <summary>The intrinsic power, from the currents in rg and rd (unscaled at N0) and the intrinsic voltages.</summary>
    private static double Power(Dictionary<string, double> v)
    {
        double ig = (v["X1.n1"] - v["X1.gi"]) / 5.2, id = (v["X1.n3"] - v["X1.di"]) / 9.2;
        return ig * (v["X1.gi"] - v["X1.si"]) + id * (v["X1.di"] - v["X1.si"]);
    }

    [Fact]
    public void PinFour_IsDeltaT_AndAnExternalNetworkSitsInParallelWithRth()
    {
        // Nothing else on t: the model's own Rth closes eq. 6.67, ΔT = Rth·P.
        var alone = Dc(Bench(0, 6) + $"ComposedFET:X1 g d 0 t File=\"{ModelPath}\"\n");
        double p = Power(alone);
        Assert.True(p > 0.1, $"P = {p}");
        Assert.Equal(Rth * p, alone["t"], 1e-6 * Rth * p);

        // A heatsink network on pin 4 — R and C to the thermal ground — joins the model's Rth ∥ Cth: at DC, Rth ∥ Rext.
        const double rExt = 30;
        var sunk = Dc(Bench(0, 6) + $"ComposedFET:X1 g d 0 t File=\"{ModelPath}\"\nR:REXT t 0 R={rExt}\nC:CEXT t 0 C=1e-6\n");
        double ps = Power(sunk);
        Assert.Equal(Rth * rExt / (Rth + rExt) * ps, sunk["t"], 1e-6 * Rth * ps);
        Assert.True(sunk["t"] < alone["t"]);

        // Three nets: the same node, inside the cell.
        var inside = Dc(Bench(0, 6) + $"ComposedFET:X1 g d 0 File=\"{ModelPath}\"\n");
        Assert.Equal(alone["t"], inside["X1.t"], 1e-9 * alone["t"]);
    }

    /// <summary>A constituent reading <c>Tamb</c> follows the device's temperature and not its rise; one reading <c>T</c>, and
    /// the current a transit time delays, follow both.</summary>
    [Fact]
    public void TheAmbientInput_DoesNotFollowTheRise()
    {
        const double tau = 5e-12;
        ComposedModel With(string t, double transit = 0)
        {
            var m = SelfHeating();
            return m with { Core = m.Core with { Qg = Constituent.Equation($"1e-13*(1+0.003*({t}-25))*vgs", ["vgs", "vds", t]), TransitTime = transit } };
        }
        ComposedCoreModel At(ComposedModel model, double ambient)
        {
            var l = ComposedModelCache.Load(ComposedTestModels.WriteTemp(model));
            return new ComposedCoreModel(l, l.N0, ambient);
        }
        PortVoltages cold = new([-0.5, 5.0, 0.0]), hot = new([-0.5, 5.0, 60.0]);
        ComposedModel junction = With("T"), ambient = With("Tamb");

        var (j, a) = (At(junction, 25).Evaluate(hot), At(ambient, 25).Evaluate(hot));
        Assert.Equal(At(junction, 25).Evaluate(cold).Q[0], a.Q[0]);
        Assert.Equal(At(junction, 85).Evaluate(cold).Q[0], At(ambient, 85).Evaluate(hot).Q[0]);
        Assert.NotEqual(j.Q[0], a.Q[0]);
        Assert.Equal(j.I[1], a.I[1]);
        Assert.Equal(0.0, a.Dc[0, 2]);
        Assert.NotEqual(0.0, j.Dc[0, 2]);
        // Ports: the two voltages, the delay node, the thermal node.
        var late = At(With("Tamb", tau), 25).Evaluate(new PortVoltages([-0.5, 5.0, 0.0, 60.0]));
        Assert.Equal((a.I[1], a.Q[1], a.Dg[1, 2]), (late.I[1], late.Q[1], late.Dg[1, 3]));
        Assert.Equal(tau * a.Dg[1, 2], late.Dc[2, 3], 1e-21);

        var one = ComposedTestModels.Model(ModelTemperature.Single(25));
        Assert.Equal("Core.Constituents.Qg.Inputs", Assert.Throws<CmodelFormatException>(
            () => CmodelFile.Validate(one with { Core = one.Core with { Qg = ambient.Core.Qg } })).Field);
    }

    /// <summary>With the delay node away from zero, the late channel's Jacobian is the derivative of its currents and charges
    /// by every port, on either side of an exchanged drain and source.</summary>
    [Theory]
    [InlineData(-0.5, 5.0)]
    [InlineData(-3.5, -3.0)]
    [InlineData(-0.5, -0.05)]   // the late point is on the other side of zero
    public void ALateChannelsJacobian_IsItsDerivative(double vgs, double vds)
    {
        var m = SelfHeating();
        var l = ComposedModelCache.Load(ComposedTestModels.WriteTemp(m with { Core = m.Core with
            { Symmetry = DrainSourceSymmetry.Exchange, TransitTime = 5e-12, TransitResistance = 30, TransitResistanceSlope = 0.2 } }));
        var core = new ComposedCoreModel(l, 2 * l.N0, 25);
        double[] at = [vgs, vds, -0.004, 40.0];
        var r = core.Evaluate(new PortVoltages(at));
        for (int col = 0; col < 4; col++)
        {
            double h = col == 2 ? 1e-7 : 1e-4;
            double[] up = [.. at], down = [.. at];
            up[col] += h; down[col] -= h;
            var (a, b) = (core.Evaluate(new PortVoltages(up)), core.Evaluate(new PortVoltages(down)));
            for (int row = 0; row < 4; row++)
            {
                double dg = (a.I[row] - b.I[row]) / (2 * h), dc = (a.Q[row] - b.Q[row]) / (2 * h);
                Assert.True(Math.Abs(dg - r.Dg[row, col]) < 1e-5 * Math.Abs(dg) + 1e-9, $"dI{row}/dv{col}: {r.Dg[row, col]} against {dg}");
                Assert.True(Math.Abs(dc - r.Dc[row, col]) < 1e-5 * Math.Abs(dc) + 1e-20, $"dQ{row}/dv{col}: {r.Dc[row, col]} against {dc}");
            }
        }
    }

    [Fact]
    public void TwiceTheBaseFingers_HalvesRth_AndDoublesCth()
    {
        var nl = Elaborate(Bench(0, 6) + $"ComposedFET:X1 g d 0 t File=\"{ModelPath}\" N=8\n");
        double Value(string path, string p) => nl.Components.Single(c => c.InstancePath == path).Parameters[p].AsReal();
        Assert.Equal(Rth / 2, Value("X1.Rth", "R"), 1e-12);
        Assert.Equal(2 * Cth, Value("X1.Cth", "C"), 1e-21);
    }

    /// <summary>An instance's Rth and Cth are that device's own, at its finger count: they replace the scaled values, and
    /// the multiplier still applies on top. A model that does not self-heat refuses them.</summary>
    [Fact]
    public void AnInstancesRthAndCth_ReplaceTheScaledValues()
    {
        var nl = Elaborate(Bench(0, 6) + $"ComposedFET:X1 g d 0 File=\"{ModelPath}\" N=8 Rth=40 Cth=3e-9\n");
        double Value(string path, string p) => nl.Components.Single(c => c.InstancePath == path).Parameters[p].AsReal();
        Assert.Equal(40, Value("X1.Rth", "R"), 1e-12);
        Assert.Equal(3e-9, Value("X1.Cth", "C"), 1e-21);

        var cold = ComposedTestModels.WriteTemp(ComposedTestModels.Model(ModelTemperature.Range(0, 200), n0: 4));
        var ex = Assert.ThrowsAny<Exception>(() => Elaborate(Bench(0, 6) + $"ComposedFET:X1 g d 0 File=\"{cold}\" Rth=40\n"));
        Assert.Contains("does not self-heat", ex.Message);
    }
}
