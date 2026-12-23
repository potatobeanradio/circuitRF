using CircuitRF.Core.Devices.Composed;
using CircuitRF.Design.Modeling;
using CircuitRF.Ui.ModelComposer;
using RfCore.Data;
using Xunit;

namespace CircuitRF.Ui.Tests.ModelComposer;

/// <summary>
/// The charge step's transit time, ambient temperature and trapped-Qg settings: what the fit does with them, that an export
/// carries them, and the window's controls for them.
/// </summary>
public sealed class ChargeTransitAndAmbientTests
{
    private static readonly string[] Inputs = [ComposedCoreProgram.Vgs, ComposedCoreProgram.Vds];
    private static readonly ChannelTransit Late = new(3e-12, 4);

    private static ChargeConstituentSettings Linear => new() { Method = ChargeMethod.Equation, Template = ChargeTemplates.Linear, Algorithm = "lm" };

    private static double P(Constituent c, string name) => c.Parameters.First(p => p.Key == name).Value;

    [Fact]
    public void ATransitTime_IsTakenOutOfTheMeasuredCapacitances_SoTheModelHoldsItOnce()
    {
        // Constant capacitances, and an Id = G·vgs·vds whose delay adds −τ(1 − R·gds)·gm and −τ(1 − R·gds)·gds to C21 and C22.
        const double c11 = 400e-15, c12 = -50e-15, c21 = -40e-15, c22 = 150e-15, g = 0.01;
        var x = (from vgs in new[] { 1.0, 2, 3 } from vds in new[] { 1.0, 3, 6 } select (vgs, vds)).ToList();
        double Share((double Vgs, double Vds) p) => Late.Time * (1 - Late.Resistance * g * p.Vgs);
        double[] All(Func<(double Vgs, double Vds), double> of) => [.. x.Select(p => of((p.vgs, p.vds)))];
        var data = ChargeData.Of(x, All(_ => c11), All(_ => c12), All(p => c21 - Share(p) * g * p.Vds), All(p => c22 - Share(p) * g * p.Vgs));
        var current = new CurrentFitResult(CurrentFitSettings.Default, new CurrentFitRecord
        {
            Id = Constituent.Equation("G*vgs*vds", Inputs, [("G", g)]), Ig = Constituent.GateEquations("0", "0", Inputs),
        }, new Dictionary<string, DataCube>());
        var settings = ChargeFitSettings.Default with { Qg = Linear, Qd = Linear };

        var fit = ChargeFit.Run(data, settings with { Transit = Late }, current);
        Assert.Equal(c21, P(fit.Record.Qd, "C21"), 1e-19);
        Assert.Equal(c22, P(fit.Record.Qd, "C22"), 1e-19);
        // Without it the delay is left in the charge.
        Assert.True(P(ChargeFit.Run(data, settings, current).Record.Qd, "C21") < c21 - 50e-15);

        // The model, its delay included, reads what was measured.
        var program = ComposedCoreProgram.Compile(ChargeFit.Model(fit, current), "fit");
        for (int k = 0; k < x.Count; k++)
        {
            var c = ChargeFit.Capacitances(program, x[k].vgs, x[k].vds);
            Assert.Equal(data.C21[k], c.C21, 1e-19);
            Assert.Equal(data.C22[k], c.C22, 1e-19);
        }

        Assert.Equal(Late, ChargeFitRecord.Parse(fit.Record.ToJson(), "r").Transit);
        Assert.Contains("fit the currents first", Assert.Throws<ModelingException>(() => ChargeFit.Run(data, settings with { Transit = Late })).Message);
    }

    [Fact]
    public void AFittedDocument_ExportsItsTransitTime()
    {
        string cmc = ExportFixture.Document();
        CmcFile.Write(cmc, ChargeFit.WithSettings(CmcFile.Read(cmc), ChargeFitSettings.Default with { Qg = Linear, Qd = Linear, Transit = Late }));
        ChargeFit.FitFile(cmc);
        // The export takes what the charges were fitted beside, not a setting typed since.
        var doc = CmcFile.Read(cmc);
        doc = ChargeFit.WithSettings(doc, ChargeFit.Settings(doc) with { Transit = null });
        var core = CmodelExport.Assemble(cmc, doc, Path.GetDirectoryName(cmc)!).Core;
        Assert.Equal((Late.Time, Late.Resistance), (core.TransitTime, core.TransitResistance));

        var clash = CurrentFit.WithSettings(doc, CurrentFit.Settings(doc) with { Dispersion = new DispersionFitSettings() });
        Assert.Contains("dispersion", ChargeFit.TransitRefusal(clash, ChargeFit.Settings(doc)));
    }

    [Fact]
    public void AmbientCharges_ReadTamb_AndNotTheChannelsRise()
    {
        var (cold, coldS) = SyntheticTrapData.S("cold");
        var (hot, hotS) = SyntheticTrapData.S("hot", cgdOf: _ => 80e-15);
        hot = hot with { Conditions = hot.Conditions with { AmbientC = 125 } };
        hotS = new NormalisedData
        {
            Points = [.. hotS.Points.Select(p => p with { AmbientC = 125 })], Ports = 2, FrequenciesHz = hotS.FrequenciesHz, S = hotS.S, Z0 = 50,
        };
        var (doc, data, intrinsic) = SyntheticTrapData.Document(null, (cold, coldS), (hot, hotS));
        doc = ThermalFit.WithSettings(doc, new ThermalFitSettings { SelfHeating = true, Rth = 100 });
        var ann = new ChargeConstituentSettings { Hidden = [4], MaxIterations = 300 };
        var settings = ChargeFitSettings.Default with { Qg = ann, Qd = ann, Restarts = 1 };

        Assert.True(ChargeFit.Gather(doc, data, intrinsic, settings, []).T!.Max() > 126);
        settings = settings with { Temperature = ChargeTemperature.Ambient };
        Assert.Equal([25.0, 125.0], ChargeFit.Gather(doc, data, intrinsic, settings, []).T!.Distinct().Order());

        var fit = ChargeFit.Run(doc, data, intrinsic, settings);
        Assert.Equal(["vgs", "vds", "Tamb"], fit.Record.Qg.Inputs);
        var model = ChargeFit.Model(fit, null);
        CmodelFile.Validate(model);
        var program = ComposedCoreProgram.Compile(model, "fit");
        double Cgd(double channel, double ambient)
        {
            var seeds = new double[RuntimeEvaluator.MaxInputs];
            program.DcSeeds(-0.4, 6, channel, seeds, ambient);
            return -ChargeFit.Capacitances(program, seeds).C12;
        }
        Assert.Equal(Cgd(25, 25), Cgd(120, 25));
        Assert.True(Math.Abs(Cgd(120, 120) / Cgd(120, 25) - 1) > 0.05);
    }

    [Fact]
    public async Task TheWindow_EditsEachSetting_AndSaysWhyOneDoesNotApply()
    {
        var vm = await ComposerFixture.Open(ExportFixture.Document());
        ChargeFitSettings Charge() => ChargeFit.Settings(vm.Document);

        vm.ChargePickers[0].FinishSteps = "50";
        vm.CurrentPickers[0].FinishSteps = "40";
        Assert.Equal((50, 0, 40), (Charge().Qg.FinishSteps, Charge().Qd.FinishSteps, CurrentFit.Settings(vm.Document).Id.FinishSteps));
        vm.ChargePickers[0].FinishSteps = "-1";
        Assert.Equal(50, Charge().Qg.FinishSteps);

        Assert.True(vm.TransitEnabled);
        Assert.False(vm.TransitResistanceEnabled);
        vm.TransitTime = "2.5p";
        Assert.True(vm.TransitResistanceEnabled);
        vm.TransitResistance = "4";
        vm.TransitSlope = "0.02";
        Assert.Equal("2.5 ps", vm.TransitTime);
        Assert.Equal((2.5, 4.0, 0.02), (Math.Round(Charge().Transit!.Time * 1e12, 9), Charge().Transit!.Resistance, Charge().Transit!.ResistanceSlope));
        vm.TransitTime = "soon";
        Assert.NotNull(Charge().Transit);
        vm.TransitTime = "";
        Assert.Null(Charge().Transit);
        Assert.Equal("", vm.TransitResistance);
        vm.UndoCommand.Execute(null);
        Assert.Equal(("2.5 ps", "4"), (vm.TransitTime, vm.TransitResistance));

        // S at one temperature with no traps and no self-heating: neither applies, and each says what it needs.
        Assert.False(vm.TrappedQgEnabled);
        Assert.Contains("trap model", vm.TrappedQgTip);
        Assert.False(vm.ChargeTemperatureEnabled);
        Assert.Contains("self-heating", vm.ChargeTemperatureTip);
        // One already set stays enabled, so it can be cleared.
        vm.DriftCharge = true;
        Assert.True(vm.TransitEnabled);
        Assert.Contains("drift", vm.TransitTip);
        vm.TransitTime = "";
        Assert.False(vm.TransitEnabled);
    }
}
