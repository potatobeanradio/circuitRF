using CircuitRF.Core.Devices.Composed;
using CircuitRF.Design.Modeling;
using Xunit;
using static CircuitRF.Ui.Tests.ModelComposer.SyntheticTrapData;

namespace CircuitRF.Ui.Tests.ModelComposer;

/// <summary>
/// TrappedQg: a gate–drain capacitance the trapped charge sets, not the instantaneous drain voltage. CW S alone cannot tell
/// the two apart, since there the state is the drain voltage; pulsed S can, and Qg follows it with the trap state as an input.
/// </summary>
public sealed class TrappedChargeTests
{
    private static double Cgd(double phi2) => 20e-15 + 200e-15 / (1 + phi2 / 3);

    [Fact]
    public void TrappedQg_FollowsTheTrapState_NotTheInstantaneousDrainVoltage()
    {
        var (doc, data, intrinsic) = Document(DrainLag(), S(cgdOf: Cgd), S("ps1", 1, Cgd), S("ps4", 4, Cgd), S("ps10", 10, Cgd));
        var ann = new ChargeConstituentSettings { MaxIterations = 1500 };
        var settings = ChargeFitSettings.Default with { Qg = ann, Qd = ann, Restarts = 1 };

        // Held bias (−0.4 V, 8 V), the traps set at 2 V and at 8 V.
        double[] At(ChargeFitSettings s)
        {
            var fit = ChargeFit.Run(doc, data, intrinsic, s);
            var program = ComposedCoreProgram.Compile(ChargeFit.Model(fit, null), "fit");
            return [.. new[] { 2.0, 8.0 }.Select(phi =>
            {
                var seeds = new double[RuntimeEvaluator.MaxInputs];
                program.DcSeeds(-0.4, 8, 25, seeds);
                seeds[program.TrapLane] = phi;
                return -ChargeFit.Capacitances(program, seeds).C12;
            })];
        }

        var trapped = At(settings with { TrappedQg = true });
        Assert.InRange(trapped[0] / Cgd(2), 0.95, 1.05);
        Assert.InRange(trapped[1] / Cgd(8), 0.95, 1.05);
        var untrapped = At(settings);
        Assert.Equal(untrapped[0], untrapped[1]);
    }

    [Fact]
    public void TrappedQg_WithoutPulsedS_IsRefused()
    {
        var (doc, data, intrinsic) = Document(DrainLag(), S());
        var e = Assert.Throws<ModelingException>(() => ChargeFit.Run(doc, data, intrinsic, ChargeFitSettings.Default with { TrappedQg = true }));
        Assert.Contains("pulsed S-parameters", e.Message);
    }
}
