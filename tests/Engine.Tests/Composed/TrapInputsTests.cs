using CircuitRF.Core;
using CircuitRF.Core.Devices.Composed;
using RfCore.Data;
using static CircuitRF.Engine.Tests.Composed.TrapTestModels;

namespace CircuitRF.Engine.Tests.Composed;

/// <summary>
/// brief-modelcomposer-10 R-mc10-1 (D10, [X10] eq. 1.5): the trap states are inputs of <c>Id</c> and <c>Qd</c>, and of the
/// gate current where a gate trap holds back forward conduction, and of the gate charge where trapped charge sets it. With
/// MC-8's drift charge the gate charge depends on them through the channel current alone,
/// <c>∂Qg/∂phi2 = ∂Qdrift/∂Id · ∂Id/∂phi2</c>.
/// </summary>
public sealed class TrapInputsTests
{
    private static readonly string[] Trapped = ["vgs", "vds", "phi2"];

    [Fact]
    public void TheGateCurrentAndBothChargesMayTakeATrapInput()
    {
        var m = DrainLag();
        var ig = m with { Core = m.Core with { Ig = Constituent.GateEquations("1e-3*phi2", "0", Trapped) } };
        CmodelFile.Validate(ig);
        // The core carries the gate current's state derivative into the state port's column of the gate row.
        var loaded = ComposedModelCache.Load(Core.Tests.Composed.ComposedTestModels.WriteTemp(ig));
        var r = new ComposedCoreModel(loaded, loaded.N0, 25).Evaluate(new PortVoltages([-0.5, 5.0, 8.0]));
        Assert.Equal(1e-3, r.Dg[0, 2], 1e-12);

        // The same for a gate charge whose Cgd the state sets.
        var qg = m with { Core = m.Core with { Qg = Constituent.Equation("1e-12*vgs-1e-13*vds/(1+phi2)", Trapped) } };
        CmodelFile.Validate(qg);
        loaded = ComposedModelCache.Load(Core.Tests.Composed.ComposedTestModels.WriteTemp(qg));
        r = new ComposedCoreModel(loaded, loaded.N0, 25).Evaluate(new PortVoltages([-0.5, 5.0, 8.0]));
        Assert.Equal(-1e-13 / 9, r.Dc[0, 1], 1e-25);
        Assert.Equal(1e-13 * 5 / 81, r.Dc[0, 2], 1e-25);

        // Qd may take one.
        CmodelFile.Validate(m with { Core = m.Core with { Qd = Constituent.Equation("1e-13*vds+1e-15*phi2", Trapped) } });
    }

    [Fact]
    public void ATransitTime_DelaysTheChannelCurrent_BehindItsResistance_AndRoundTrips()
    {
        const double tau = 5e-12, R = 40;
        var plain = DrainLag();
        var late = plain with { Core = plain.Core with { TransitTime = tau, TransitResistance = R } };
        var a = ComposedModelCache.Load(Core.Tests.Composed.ComposedTestModels.WriteTemp(plain));
        var b = ComposedModelCache.Load(Core.Tests.Composed.ComposedTestModels.WriteTemp(late));
        Assert.Equal((tau, R), (b.Model.Core.TransitTime, b.Model.Core.TransitResistance));

        var at = new PortVoltages([-0.5, 5.0, 8.0]);
        var (p, l) = (new ComposedCoreModel(a, 2 * a.N0, 25).Evaluate(at),
                      new ComposedCoreModel(b, 2 * b.N0, 25).Evaluate(new PortVoltages([-0.5, 5.0, 8.0, 0.0])));
        // The delay node w is the last port and zero at DC: every current, charge and conductance is the plain model's.
        Assert.Equal((p.I[1], p.Q[0], p.Q[1], 0.0), (l.I[1], l.Q[0], l.Q[1], l.I[3]));
        // Eliminated at a frequency where the phase is far from first order: the source G of a channel G/(1 + R·G) is late by
        // the all-pass and the resistance R is not, whichever voltage or state drives it.
        var jw = new System.Numerics.Complex(0, 2 * Math.PI * 40e9);
        var allPass = (1 - jw * tau / 2) / (1 + jw * tau / 2);
        double r = R / 2, gds = p.Dg[1, 1], inner = gds / (1 - r * gds);   // twice the base periphery
        for (int k = 0; k < 3; k++)
        {
            Assert.Equal(p.Dg[1, k], l.Dg[1, k]);
            var y = l.Dg[1, k] - l.Dg[1, 3] * (l.Dg[3, k] + jw * l.Dc[3, k]) / (l.Dg[3, 3] + jw * l.Dc[3, 3]);
            var expected = p.Dg[1, k] / (1 - r * gds) * allPass / (1 + r * inner * allPass);
            Assert.True((y - expected).Magnitude < 1e-6 * Math.Abs(p.Dg[1, k]) + 1e-11, $"input {k}: {y} against {expected}");
        }
        Assert.NotEqual(0.0, p.Dg[1, 2]);

        Assert.Equal("Core.TransitTime", Assert.Throws<CmodelFormatException>(
            () => CmodelFile.Validate(plain with { Core = plain.Core with { TransitTime = -tau } })).Field);
    }

    // One-input pieces, increasing, and a drift network over (vgd, Id) that depends on Id.
    private static readonly TestNet Piece1 = new([0.0], [0.5], [new double[,] { { 1.0 }, { 0.6 } }, new double[,] { { 0.7, 0.4 } }],
                                                 [[0.2, -0.3], [0.0]], 0.0, 1e-13);
    private static readonly TestNet DriftNet = new([-3.0, 0.02], [0.4, 40.0],
                                                   [new double[,] { { 0.5, 1.0 }, { -0.3, 0.8 } }, new double[,] { { 0.9, 0.6 } }],
                                                   [[0.1, 0.2], [0.0]], 0.0, 2e-13);

    [Fact]
    public void WithTheDriftCharge_TheGateChargeSeesTheTrapStateThroughTheChannelCurrentOnly()
    {
        var arrays = new SortedDictionary<string, DataCube>(StringComparer.Ordinal);
        foreach (string key in (string[])["QGS", "QGD", "QDS"]) foreach (var kv in Piece1.Arrays(key)) arrays[kv.Key] = kv.Value;
        foreach (var kv in DriftNet.Arrays("Qdrift")) arrays[kv.Key] = kv.Value;
        var domain = TrainingDomain.Rectangle(-3, 1, 0, 30) with
        {
            Box = [new("QGS", (-3, 1)), new("QGD", (-31, 1)), new("QDS", (0, 30)), new("Qdrift.vgd", (-31, 1)), new("Qdrift.Id", (0, 0.2))],
        };
        var m = DrainLag();
        m = m with
        {
            Core = m.Core with { Qg = Constituent.Drift(true, domain), Qd = Constituent.Drift(false, domain, 0.3) },
            Arrays = arrays,
        };
        CmodelFile.Validate(m);
        var program = ComposedCoreProgram.Compile(m, "test");
        Assert.Equal(["vgs", "vds", "phi2"], program.Seeds);

        foreach (var (vgs, vds, phi2) in new[] { (-0.5, 5.0, 8.0), (0.0, 2.0, 12.0) })
        {
            Span<double> s = [vgs, vds, phi2];
            double[] gId = new double[3], gQg = new double[3], gQd = new double[3], gP = new double[2];
            double id = program.Channel(s, gId);
            program.Charges(s, gQg, gQd);
            program.Drift!.Piece("Qdrift", [vgs - vds, id], gP);
            double chain = gP[1] * gId[2];
            Assert.True(Math.Abs(gId[2]) > 1e-4, "not vacuous: the drain current depends on the state");
            Assert.True(Math.Abs(gQg[2] - chain) <= 1e-12 * Math.Abs(chain), $"∂Qg/∂phi2 {gQg[2]:R} vs {chain:R}");

            // The core carries it into the state port's column of the gate charge's row.
            var loaded = ComposedModelCache.Load(Core.Tests.Composed.ComposedTestModels.WriteTemp(m));
            var core = new ComposedCoreModel(loaded, loaded.N0, 25);
            var r = core.Evaluate(new PortVoltages([vgs, vds, phi2]));
            Assert.Equal(gQg[2], r.Dc[0, 2], 1e-12 * Math.Abs(chain));
        }
    }

    /// <summary>A state with a size exponent: the node keeps its volts, the drain current and its gradient read it times the
    /// periphery ratio to that power, and the block round-trips. A state the model does not enable is refused.</summary>
    [Fact]
    public void ASizeExponent_ScalesWhatTheCurrentReads_AndNotTheState()
    {
        var m = DrainLag();
        var sized = m with { Traps = m.Traps! with { SizeExponents = [new("phi2", 0.5)] } };
        var loaded = ComposedModelCache.Load(Core.Tests.Composed.ComposedTestModels.WriteTemp(sized));
        Assert.Equal(0.5, loaded.Model.Traps!.SizeExponentOf("phi2"));
        var plain = ComposedModelCache.Load(Core.Tests.Composed.ComposedTestModels.WriteTemp(m));

        var four = new ComposedCoreModel(loaded, 4 * loaded.N0, 25).Evaluate(new PortVoltages([-0.5, 5.0, 4.0]));
        var want = new ComposedCoreModel(plain, 4 * plain.N0, 25).Evaluate(new PortVoltages([-0.5, 5.0, 8.0]));
        Assert.Equal(want.I[1], four.I[1], 1e-14);
        Assert.Equal(2 * want.Dg[1, 2], four.Dg[1, 2], 1e-14);
        Assert.NotEqual(0, want.Dg[1, 2]);
        // The state's own node is at 4 V: its rate is the unscaled model's there.
        Assert.Equal(new ComposedCoreModel(plain, 4 * plain.N0, 25).Evaluate(new PortVoltages([-0.5, 5.0, 4.0])).I[2], four.I[2], 1e-14);

        var e = Assert.Throws<CmodelFormatException>(() => CmodelFile.Validate(m with { Traps = m.Traps! with { SizeExponents = [new("phi1", 0.5)] } }));
        Assert.Equal("Traps.SizeExponents.phi1", e.Field);
    }
}
