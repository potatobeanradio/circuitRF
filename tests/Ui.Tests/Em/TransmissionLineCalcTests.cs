using System.Globalization;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Devices.Planar;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Ui.LineCalc;
using Xunit;

namespace CircuitRF.Ui.Tests.Em;

/// <summary>Tools ▸ Line Calculator: the arithmetic (<see cref="TransmissionLineCalc"/>) and the window's view model.</summary>
public class TransmissionLineCalcTests
{
    private const double F = 2.4e9;

    private static TransmissionLineSpec Fr4(TransmissionLineKind kind, double w = 1.5e-3, double g = 0.3e-3) =>
        new(kind, w, g, 10e-3, 1.6e-3, 35e-6, 4.4, 0.02, 5.8e7);

    /// <summary>The coplanar line against a quasi-static 2-D finite-difference solve of the cross-section (graded grid, two
    /// levels extrapolated, grounds 40 mm wide), written outside circuitRF. W, G, H, T in mm.</summary>
    [Theory]
    [InlineData(3.0, 0.3, 1.6, 0.035, 4.4, 47.55, 2.397)]
    [InlineData(1.0, 0.2, 1.6, 0.035, 4.4, 53.39, 2.502)]
    [InlineData(0.6, 0.3, 0.5, 0.035, 10.0, 52.17, 4.436)]
    [InlineData(2.0, 1.0, 1.6, 0.035, 4.4, 75.48, 2.375)]
    public void Coplanar_AgreesWithTheFieldSolve(double w, double g, double h, double t, double er, double z0, double eeff)
    {
        var line = CoplanarWaveguide.At(0, w * 1e-3, g * 1e-3, h * 1e-3, t * 1e-3, er, 5.8e7, 0);
        Assert.InRange(line.Z0 / z0, 0.985, 1.015);
        Assert.InRange(line.Eeff / eeff, 0.98, 1.02);
    }

    [Fact]
    public void Coplanar_IsCpwgOnceTheBackingPlaneIsFar()
    {
        var far = Fr4(TransmissionLineKind.Coplanar, 1e-3, 0.2e-3) with { H = 20e-3 };
        var cpw = TransmissionLineCalc.Analyze(far, F);
        var cpwg = TransmissionLineCalc.Analyze(far with { Kind = TransmissionLineKind.GroundedCoplanar }, F);
        Assert.Equal(cpwg.Z0, cpw.Z0, 0.05);
        Assert.Equal(cpwg.LossDbPerM, cpw.LossDbPerM, 0.05);
    }

    [Fact]
    public void Coaxial_IsTheTextbookLine()
    {
        var r = TransmissionLineCalc.Analyze(Fr4(TransmissionLineKind.Coaxial, 0.9e-3) with { D = 2.95e-3, Er = 2.25 }, 1e9);
        Assert.Equal(59.9584916 / 1.5 * Math.Log(2.95 / 0.9), r.Z0, 1e-4);
        Assert.Equal(360 * 0.1 * 1e9 * 1.5 / 299792458.0, r.PhaseDeg(0.1), 1e-6);
    }

    [Fact]
    public void Microstrip_IsTheMlinARunStamps()
    {
        var quiet = new MicrostripValidityReporter("test");
        var (z0, eeff) = HammerstadJensen.Compute(3e-3, 1.6e-3, 35e-6, 4.4, quiet);
        (z0, eeff) = KirschningJansen.Compute(F, 3e-3 / 1.6e-3, 4.4, 1.6e-3, z0, eeff, quiet);
        var r = TransmissionLineCalc.Analyze(Fr4(TransmissionLineKind.Microstrip, 3e-3), F);
        Assert.Equal(z0, r.Z0, 1e-9);
        Assert.Equal(eeff, r.Eeff, 1e-9);
    }

    [Fact]
    public void Synthesis_InvertsAnalysis_ForEveryKindAndDimension()
    {
        foreach (var kind in Enum.GetValues<TransmissionLineKind>())
            foreach (var adjust in TransmissionLineCalc.Adjustable(kind))
                foreach (double z0 in new[] { 45.0, 50.0, 70.0 })
                {
                    var found = TransmissionLineCalc.Synthesize(Fr4(kind), F, z0, adjust);
                    Assert.Equal(z0, TransmissionLineCalc.Analyze(found, F).Z0, 1e-6);
                }
    }

    [Fact]
    public void AnImpedanceNoWidthReaches_IsRefusedWithTheRange()
    {
        var e = Assert.Throws<TransmissionLineException>(
            () => TransmissionLineCalc.Synthesize(Fr4(TransmissionLineKind.Microstrip), F, 900, LineDimension.Width));
        Assert.Contains("this line reaches about", e.Message);
    }

    [Fact]
    public async Task Window_GoesBothWays_AndKeepsTheUnitTyped()
    {
        var vm = new LineCalcViewModel();
        vm["W"].Unit = vm["W"].Units.Single(u => u.Name == "mil");
        Assert.Equal(118.11, vm["W"].Value!.Value / 2.54e-5, 0.01);

        await vm.SynthesizeCommand.ExecuteAsync(null);
        Assert.False(vm.IsError, vm.Status);
        Assert.Equal(119.0, double.Parse(vm["W"].Text, CultureInfo.InvariantCulture), 0.1);
        Assert.Equal("50.00 Ω", vm.Results.Single(r => r.Label == "Z0").Value);
        Assert.Equal("90.00°", vm.Results.Single(r => r.Label == "Phase").Value);

        vm["W"].Text = "2,5";   // a decimal comma
        vm["W"].Unit = vm["W"].Units.Single(u => u.Name == "mm");
        vm["W"].Text = "2,5";
        await vm.AnalyzeCommand.ExecuteAsync(null);
        Assert.InRange(vm["Z0"].Value!.Value, 54, 57);
        Assert.Equal(2.5e-3, vm["W"].Value!.Value, 1e-12);
    }

    [Fact]
    public async Task Window_SaysWhichBoxIsWrong_AndSynthesisNeedsNoStartingWidth()
    {
        var vm = new LineCalcViewModel();
        vm["W"].Text = "";
        Assert.True(vm.IsError);
        Assert.Contains("W, width", vm.Status);
        await vm.SynthesizeCommand.ExecuteAsync(null);
        Assert.False(vm.IsError, vm.Status);
        Assert.InRange(vm["W"].Value!.Value, 3.0e-3, 3.05e-3);
    }

    /// <summary>Every part, both ways: what synthesis finds analyses back to what was asked, from a window whose
    /// dimensions were never typed.</summary>
    [Fact]
    public async Task EveryElement_SynthesizesWhatItAnalyzes()
    {
        foreach (var element in LineCalcElements.All)
        {
            var vm = new LineCalcViewModel { Element = element };
            Assert.False(vm.IsError, $"{element.Label}: {vm.Status}");
            var asked = vm.Electrical.ToDictionary(f => f.Key, f => f.Value!.Value);
            foreach (string key in element.Solved(vm.Adjust?.Key)) vm[key].Text = "";
            Assert.True(vm.IsError);

            await vm.SynthesizeCommand.ExecuteAsync(null);
            Assert.False(vm.IsError, $"{element.Label}: {vm.Status}");
            await vm.AnalyzeCommand.ExecuteAsync(null);
            foreach (var (key, value) in asked)
                Assert.True(Math.Abs(vm[key].Value!.Value - value) <= 2e-3 * Math.Abs(value) + 0.01, $"{element.Label}: {key} {value} came back {vm[key].Text}");
        }
    }

    [Fact]
    public void TwoStripsOfTheArray_AreMclinsModes()
    {
        // The array is solved quasi-statically, so MCLIN is asked at a frequency with no dispersion to speak of
        var board = new Dictionary<string, double>
            { ["W"] = 2e-3, ["S"] = 0.5e-3, ["L"] = 10e-3, ["N"] = 2, ["F"] = 1e7, ["Er"] = 4.4, ["TanD"] = 0.02, ["H"] = 1.6e-3, ["T"] = 35e-6, ["Sigma"] = 5.8e7 };
        var array = LineCalcElements.Of(LineCalcPart.CoupledArray).Analyze(new(board)).Electrical;
        var pair = LineCalcElements.Of(LineCalcPart.CoupledMicrostrip).Analyze(new(board)).Electrical;
        Assert.InRange(array["Ze"] / pair["Ze"], 0.98, 1.02);
        Assert.InRange(array["Zo"] / pair["Zo"], 0.97, 1.03);
    }

    [Fact]
    public async Task TheModesAndTheCoupling_RestateEachOther()
    {
        var vm = new LineCalcViewModel { Element = LineCalcElements.Of(LineCalcPart.CoupledMicrostrip) };
        vm["C"].Text = "20";
        Assert.Equal(50 * Math.Sqrt(1.1 / 0.9), vm["Ze"].Value!.Value, 1e-3);
        vm["Ze"].Text = "80";
        vm["Zo"].Text = "31.25";
        Assert.Equal(50, vm["Z0"].Value!.Value, 1e-3);
        Assert.Equal(-20 * Math.Log10(48.75 / 111.25), vm["C"].Value!.Value, 1e-3);
        vm["Zo"].Text = "90";
        Assert.Null(vm["C"].Value);
        await vm.SynthesizeCommand.ExecuteAsync(null);
        Assert.True(vm.IsError);
    }

    [Fact]
    public void TheBoardTyped_IsKeptFromOnePartToTheNext()
    {
        var vm = new LineCalcViewModel();
        vm["H"].Text = "0.8";
        vm["Er"].Text = "3.5";
        vm.Element = LineCalcElements.Of(LineCalcPart.Stripline);   // names H for itself
        Assert.Equal(("H, between planes", "0.8"), (vm["H"].Label, vm["H"].Text));
        vm.Element = LineCalcElements.Of(LineCalcPart.BroadsideMicrostrip);
        Assert.Equal("3.5", vm["Er"].Text);
        Assert.DoesNotContain(vm.Board, f => f.Key == "H");
    }

    [Fact]
    public void OneUnit_PutsEveryLengthInIt_AndTheLineStays()
    {
        var vm = new LineCalcViewModel(frequency: "MHz");
        Assert.Equal(("2400", "MHz"), (vm["F"].Text, vm["F"].Unit.Name));
        string z0 = vm.Results.Single(r => r.Label == "Z0").Value;

        vm.LengthUnit = vm.LengthUnits.Single(u => u.Name == "mil");
        Assert.Equal("118.11", vm["W"].Text);
        vm.LengthUnit = vm.LengthUnits.Single(u => u.Name == "mm");
        Assert.Equal(("3", "1.6", "0.035"), (vm["W"].Text, vm["H"].Text, vm["T"].Text));
        Assert.EndsWith(" mm", vm.Results.Single(r => r.Label == "Quarter wave").Value);
        Assert.Equal(z0, vm.Results.Single(r => r.Label == "Z0").Value);

        vm["T"].Unit = vm["T"].Units.Single(u => u.Name == "µm");
        Assert.Null(vm.LengthUnit);
        Assert.Equal(("35", "mm"), (vm["T"].Text, vm["W"].Unit.Name));
        vm.Element = LineCalcElements.Of(LineCalcPart.Coaxial);   // has no T, and opens in the unit chosen
        Assert.Equal("mm", vm.LengthUnit?.Name);
    }

    [Fact]
    public async Task AFieldSolvedPart_IsSolvedOffTheCaller_AndEndsOnTheNewestDimensions()
    {
        var vm = new LineCalcViewModel { Element = LineCalcElements.Of(LineCalcPart.CoupledArray) };
        foreach (string w in new[] { "1.1", "1.2", "1.3" }) vm["W"].Text = w;
        Assert.True(vm.IsSolving);
        await vm.Settled;
        Assert.False(vm.IsSolving);

        var typed = vm.Physical.Concat(vm.Board).ToDictionary(f => f.Key, f => f.Value!.Value);
        double ze = vm.Element.Analyze(new(typed)).Electrical["Ze"];
        Assert.Equal(ze.ToString("F2", CultureInfo.InvariantCulture) + " Ω", vm.Results.Single(r => r.Label == "Ze").Value);
    }

    [Fact]
    public async Task ARefusedSynthesis_LeavesTheResults_WhichStillDescribeTheDimensions()
    {
        var vm = new LineCalcViewModel { Element = LineCalcElements.Of(LineCalcPart.CoupledMicrostrip) };
        var before = vm.Results;
        vm["C"].Text = "6";
        await vm.SynthesizeCommand.ExecuteAsync(null);
        Assert.True(vm.IsError);
        Assert.Equal(before, vm.Results);
        Assert.Contains("6 dB coupling needs a gap under 160 µm", vm.Status);
    }

    [Fact]
    public void ATechnology_GivesTheBoardAndTheUnit_AheadOfThePreferredOne()
    {
        var tech = TechPersistence.LoadFromFile(Path.Combine(SchematicSync.SdlChecker.DesignsRoot, "microstrip-0508.ctech"));
        var vm = new LineCalcViewModel(tech, tech.DefaultDisplayUnit == LayoutUnit.Mil ? LayoutUnit.Um : LayoutUnit.Mil);
        Assert.Equal(LayoutUnits.Suffix(tech.DefaultDisplayUnit), vm.LengthUnit!.Name);
        Assert.Equal(0.508e-3, vm["H"].Value!.Value, 1e-9);
        Assert.False(vm.IsError, vm.Status);
        Assert.InRange(vm["W"].Value!.Value / vm["H"].Value!.Value, 1.8, 1.95);   // 3 mm on 1.6 mm, on this board

        Assert.Equal("118", new LineCalcViewModel(length: LayoutUnit.Mil)["W"].Text);
    }
}
