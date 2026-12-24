using System.Globalization;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Devices.Planar;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Mom.LineSolver;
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
                    // Between two planes the gap alone reaches these only beside a narrow strip
                    var line = kind == TransmissionLineKind.GroundedStripline ? Fr4(kind, 0.15e-3) : Fr4(kind);
                    var found = TransmissionLineCalc.Synthesize(line, F, z0, adjust);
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

    /// <summary>The window going by the formula, where the part has one.</summary>
    private static LineCalcViewModel Formula(LineCalcPart part = LineCalcPart.Microstrip)
    {
        var vm = new LineCalcViewModel();
        vm.Method = vm.Methods.Single(m => !m.Field);
        vm.Element = LineCalcElements.Of(part);
        return vm;
    }

    [Fact]
    public async Task Window_GoesBothWays_AndKeepsTheUnitTyped()
    {
        var vm = Formula();
        vm["W"].Unit = vm["W"].Units.Single(u => u.Name == "mil");
        Assert.Equal(118.11, vm["W"].Value!.Value / 2.54e-5, 0.01);

        await vm.SynthesizeCommand.ExecuteAsync(null);
        Assert.False(vm.IsError, vm.Status);
        Assert.Equal(119.0, double.Parse(vm["W"].Text, CultureInfo.InvariantCulture), 0.1);
        Assert.Equal("50.00 Ω", vm.Results.Single(r => r.Label == "Z0").Formula);
        Assert.Equal("90.00°", vm.Results.Single(r => r.Label == "Phase").Formula);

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
        var vm = Formula();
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
            var vm = Formula(element.Part);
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
        var vm = Formula(LineCalcPart.CoupledMicrostrip);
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
        var vm = Formula();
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
        string z0 = vm.Results.Single(r => r.Label == "Z0").Formula;

        vm.LengthUnit = vm.LengthUnits.Single(u => u.Name == "mil");
        Assert.Equal("118.11", vm["W"].Text);
        vm.LengthUnit = vm.LengthUnits.Single(u => u.Name == "mm");
        Assert.Equal(("3", "1.6", "0.035"), (vm["W"].Text, vm["H"].Text, vm["T"].Text));
        Assert.EndsWith(" mm", vm.Results.Single(r => r.Label == "Quarter wave").Formula);
        Assert.Equal(z0, vm.Results.Single(r => r.Label == "Z0").Formula);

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
        Assert.Equal(ze.ToString("F2", CultureInfo.InvariantCulture) + " Ω", vm.Results.Single(r => r.Label == "Ze").Formula);
    }

    [Fact]
    public async Task ARefusedSynthesis_LeavesTheResults_WhichStillDescribeTheDimensions()
    {
        var vm = Formula(LineCalcPart.CoupledMicrostrip);
        var before = vm.Results;
        vm["C"].Text = "6";
        await vm.SynthesizeCommand.ExecuteAsync(null);
        Assert.True(vm.IsError);
        Assert.Equal(before.Select(r => r.Formula), vm.Results.Select(r => r.Formula));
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

    /// <summary>An imported technology fills the board's boxes for the layer chosen, line by line, and leaves the dimensions and what was typed
    /// since. A part placed where the schematic has the same board names a layer that is not its usual one.</summary>
    [Fact]
    public void AnImportedTechnology_FillsTheBoard_ForTheLineAndTheLayer()
    {
        var vm = new LineCalcViewModel();
        string w = vm["W"].Text;
        var four = ShippedTechnologies.Load("pcb-4layer_FR-4_62mil_1oz");
        vm.Import(four);
        Assert.False(vm.IsError, vm.Status);
        Assert.Equal((w, "0.2032", "0.035"), (vm["W"].Text, vm["H"].Text, vm["T"].Text));
        Assert.Equal(["Top Copper (1 oz)"], vm.Layers);   // the inner one is between two planes

        vm["Er"].Text = "4.1";
        vm.Element = LineCalcElements.Of(LineCalcPart.OffsetStripline);
        Assert.Equal(("Inner 2", "1.0668", "0.2032", "0.0175"), (vm.Layer, vm["Ha"].Text, vm["Hb"].Text, vm["T"].Text));
        Assert.Equal("4.1", vm["Er"].Text);
        vm.Element = LineCalcElements.Of(LineCalcPart.Microstrip);
        Assert.Equal(("0.2032", "0.035"), (vm["H"].Text, vm["T"].Text));

        var six = ShippedTechnologies.Load("pcb-6layer_FR-4_1.6mm_1oz");
        vm.Import(six);
        Assert.Equal("4.4", vm["Er"].Text);
        Assert.Contains("Inner 1", vm.Layers);
        vm.Layer = "Inner 1";
        Assert.Equal(("0.4", "0.018"), (vm["H"].Text, vm["T"].Text));

        var part = vm.PartToPlace()!;
        Assert.False(vm.OnSameBoard(part, four));
        Assert.DoesNotContain(part.Parameters, p => p.Name == "SignalLayer" && p.Expression.Length > 0);
        Assert.True(vm.OnSameBoard(part, six));
        Assert.Equal("Inner 1", part.Parameters.Single(p => p.Name == "SignalLayer").Expression);
    }

    private static LineCalcValues Opening(LineCalcElement e) =>
        new(e.Physical.Concat(e.Substrate).ToDictionary(b => b.Key, b => b.Default));

    /// <summary>The field solve of the coplanar line with nothing under its board, against the same outside solve as the formula's.
    /// The board ends in air there: taken to go on downwards, its εeff came out a third too high.</summary>
    [Fact]
    public void TheFieldSolve_SeesTheUndersideOfABoardWithNoGround()
    {
        var e = LineCalcElements.Of(LineCalcPart.Coplanar);
        var v = new LineCalcValues(new Dictionary<string, double>
            { ["W"] = 1e-3, ["G"] = 0.2e-3, ["L"] = 10e-3, ["F"] = 1e9, ["Er"] = 4.4, ["TanD"] = 0, ["H"] = 1.6e-3, ["T"] = 35e-6, ["Sigma"] = 5.8e7 });
        var p = e.Sweep(v, LineBoardDetails.Bare, [1e9], 50).Points[0];
        Assert.InRange(p.ZMag / 53.39, 0.985, 1.015);
        Assert.InRange(p.Eeff / 2.502, 0.985, 1.015);
    }

    /// <summary>On the board the formulas describe, the field solve is the part's own model to a few percent, pairs' modes included.</summary>
    [Fact]
    public void TheFieldSolve_AgreesWithEveryPartsModel()
    {
        foreach (var e in LineCalcElements.All.Where(e => e.HasField))
        {
            var (field, model) = (e.AnalyzeField(Opening(e), LineBoardDetails.Bare).Electrical, e.Analyze(Opening(e)).Electrical);
            foreach (string key in new[] { "Z0", "Ze", "Zo", "Phase" }.Where(model.ContainsKey))
                Assert.True(Math.Abs(field[key] / model[key] - 1) < 0.03, $"{e.Label}: {key} {field[key]} against {model[key]}");
        }
    }

    /// <summary>Synthesis on the field meets what was asked, for one dimension and for two, on a board no formula describes.</summary>
    [Theory]
    [InlineData(LineCalcPart.Microstrip, "Z0", 50)]
    [InlineData(LineCalcPart.CoupledMicrostrip, "Zd", 100)]
    [InlineData(LineCalcPart.CoupledStripline, "Zd", 100)]
    public void FieldSynthesis_MeetsTheImpedanceAsked(LineCalcPart part, string key, double ohms)
    {
        var e = LineCalcElements.Of(part);
        var details = LineBoardDetails.Bare with { Etch = 20e-6, Roughness = 1e-6, Cover = e.Details.HasFlag(LineDetailUse.Cover) ? LineCover.SolderMask : LineCover.Air };
        var given = Opening(e);
        var asked = given.Keys.ToDictionary(k => k, k => given[k]);
        (asked[key], asked["Phase"]) = (ohms, 90);
        foreach (var (k, x) in e.SynthesizeField(new(asked), details, "W")) asked[k] = x;
        var got = e.AnalyzeField(new(asked), details).Electrical;
        Assert.Equal(ohms, got[key], 0.1);
        Assert.Equal(90, got["Phase"], 0.1);
        Assert.True(Math.Abs(e.AnalyzeField(new(asked), LineBoardDetails.Bare).Electrical[key] / ohms - 1) > 0.002);   // the details count
    }

    /// <summary>The two answers side by side: the formula at once, the field solve after it, and Analyze goes by the one chosen.</summary>
    [Fact]
    public async Task Window_ShowsBothAnswers_AndGoesByTheOneChosen()
    {
        var vm = new LineCalcViewModel();
        Assert.Equal("50.22 Ω", vm.Results.Single(r => r.Label == "Z0").Formula);
        await vm.Settled;
        Assert.EndsWith(" Ω", vm.Results.Single(r => r.Label == "Z0").Field);

        vm.Cover = vm.CoverChoices.Single(c => c.Cover == LineCover.SolderMask);
        Assert.Equal("Formula, bare line", vm.FormulaHeader);
        await vm.AnalyzeCommand.ExecuteAsync(null);
        double field = vm["Z0"].Value!.Value;
        vm.Method = vm.Methods.Single(m => !m.Field);
        await vm.AnalyzeCommand.ExecuteAsync(null);
        Assert.Equal(50.22, vm["Z0"].Value!.Value, 0.01);
        Assert.InRange(field, 48, 50.1);

        // A line with one answer names it, and the choice is there again afterwards
        vm.Method = vm.Methods.Single(m => m.Field);
        vm.Element = LineCalcElements.Of(LineCalcPart.CoupledArray);
        Assert.False(vm.Method.Field);
        Assert.False(vm.CanChooseMethod);
        vm.Element = LineCalcElements.Of(LineCalcPart.Microstrip);
        Assert.True(vm.CanChooseMethod);
    }

    [Fact]
    public async Task ThePartPlaced_HasTheDimensionsShown_AndTheSweepExports()
    {
        var vm = new LineCalcViewModel(length: LayoutUnit.Mil) { Element = LineCalcElements.Of(LineCalcPart.CoupledMicrostrip) };
        vm["S"].Text = "12";
        var part = vm.PartToPlace()!;
        Assert.Equal(CircuitRF.Design.Schematic.SymbolKind.MCLine, part.Symbol);
        var s = part.Parameters.Single(p => p.Name == "S");
        Assert.Equal(("12", "mil"), (s.Expression, s.Unit));
        var coax = new LineCalcViewModel { Element = LineCalcElements.Of(LineCalcPart.Coaxial) };
        Assert.Equal(("2.1", "0.0003"), (coax["Er"].Text, coax["TanD"].Text));   // not the board's
        coax["D"].Text = "7";
        coax["Er"].Text = "1.5";
        coax["TanD"].Text = "0.0007";
        Assert.Equal(["0.91", "7", "1.5", "0.0007"], new[] { "Di", "Do", "Er", "TanD" }.Select(n => coax.PartToPlace()!.Parameters.Single(p => p.Name == n).Expression));
        Assert.All(LineCalcElements.All, e => Assert.True(new LineCalcViewModel { Element = e }.CanPlace, e.Label));

        vm.StopFrequency.Text = "1";
        var s4p = RfCore.TouchstoneIO.Read(new StringReader((await vm.Export(touchstone: true))!), 4);
        Assert.Equal((0, 102), (s4p.Frequencies[0], s4p.FrequencyCount));
        // At 0 Hz: the strip's own resistance, and up to half as much again for the ground's return
        double r = vm["L"].Value!.Value / (vm["Sigma"].Value!.Value * vm["W"].Value!.Value * vm["T"].Value!.Value);
        Assert.InRange(s4p[0][0, 0].Real, 0.99 * r / 100, 1.5 * r / 100);
        Assert.Equal(1, (s4p[0][0, 0] + s4p[0][1, 0]).Real, 9);
        Assert.True(s4p[0][2, 0].Magnitude < 1e-3);
        Assert.True(s4p[1][1, 0].Magnitude > 0.9 && s4p[1][3, 2].Magnitude > 0.9 && s4p[1][2, 0].Magnitude < 0.3);   // one line is ports 1 and 2, the other 3 and 4
        var block = vm.SnpToPlace("Pair.s4p");
        string Of(string name) => block.Parameters.Single(p => p.Name == name).Expression;
        Assert.Equal(("Pair.s4p", "4", "DualRow"), (Of("File"), Of("NumPorts"), Of("PinConfig")));
        Assert.Equal(102, (await vm.Export(touchstone: false))!.TrimEnd().Split('\n').Length);
    }

    /// <summary>A sweep may start at 0 Hz: loss and S-parameters begin there, impedance and εeff, which have no limit there, at the next step.</summary>
    [Theory]
    [InlineData(LineCalcPart.Microstrip)]
    [InlineData(LineCalcPart.CoupledMicrostrip)]
    public async Task ASweepFromZero_DrawsEveryCurve(LineCalcPart part)
    {
        var vm = new LineCalcViewModel { Element = LineCalcElements.Of(part), Tab = 1 };
        vm.StartFrequency.Text = "0";
        await vm.Studied;
        foreach (string curve in vm.Curves)
        {
            vm.Curve = curve;
            await vm.Studied;   // the next line's crosstalk is solved when it is asked for
            Assert.NotEmpty(vm.Plot.Traces);
            Assert.All(vm.Plot.Traces, t => Assert.Equal(curve is "Loss" or "S-parameters" ? 0 : 0.1e9, t.CubeXValues![0]));
        }
        var file = RfCore.TouchstoneIO.Read(new StringReader((await vm.Export(touchstone: true))!), vm.PortCount);
        Assert.Equal([0, 0.1e9], file.Frequencies.Take(2));
    }

    /// <summary>A coax has an exact answer with its pin anywhere, so the field is held to that: Z0 within 0.3 %, and the metal's loss.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(0.535)]   // half of the space round the pin
    public void ACoaxsField_HasTheExactImpedance_AndBothSynthesesReturnIt(double offsetMm)
    {
        var e = LineCalcElements.Of(LineCalcPart.Coaxial);
        var v = new LineCalcValues(new Dictionary<string, double>
            { ["W"] = 0.91e-3, ["D"] = 3.05e-3, ["Offset"] = offsetMm * 1e-3, ["L"] = 0.1, ["F"] = 2.4e9, ["Er"] = 2.1, ["TanD"] = 0, ["Sigma"] = 5.8e7 });
        var (exact, field) = (e.Analyze(v), e.AnalyzeField(v, LineBoardDetails.Bare));
        double z = exact.Electrical["Z0"], c = 2 * offsetMm / 3.05, a = 0.91 / 3.05;
        Assert.Equal(376.730313668 / (2 * Math.PI * Math.Sqrt(2.1)) * Math.Acosh((a * a + 1 - c * c) / (2 * a)), z, 1e-6);
        Assert.InRange(RfCore.RfHelpers.VswrFromZ(field.Electrical["Z0"], z), 1, 1.003);
        double Loss(LineCalcAnswer x) => x.Readings.Single(r => r.Label.StartsWith("Loss", StringComparison.Ordinal)).Value;
        Assert.InRange(Loss(field) / Loss(exact), 0.98, 1.02);

        foreach (string key in e.Adjustable)
        {
            var asked = new LineCalcValues(v.Keys.ToDictionary(k => k, k => v[k]).Concat(exact.Electrical).ToDictionary(p => p.Key, p => p.Value));
            Assert.Equal(v[key], e.Synthesize(asked, key)[key], 1e-9);
        }
    }

    [Fact]
    public void ACrossSectionWhoseMetalTouches_IsRefused_AndSoIsAPinInTheShell()
    {
        var coax = LineCalcElements.Of(LineCalcPart.Coaxial);
        LineCalcValues At(double offset) => new(new Dictionary<string, double>
            { ["W"] = 0.91e-3, ["D"] = 3.05e-3, ["Offset"] = offset, ["L"] = 0.1, ["F"] = 1e9, ["Er"] = 2.1, ["TanD"] = 0, ["Sigma"] = 5.8e7 });
        Assert.Contains("touches", Assert.Throws<TransmissionLineException>(() => coax.Analyze(At(1.2e-3))).Message);
        Assert.Contains("touches", Assert.Throws<TransmissionLineException>(() => coax.AnalyzeField(At(1.2e-3), LineBoardDetails.Bare)).Message);

        // Two halves of a shell on one face, 48 sides: singular
        double area = Math.Sqrt(2 * Math.PI / 48 / Math.Sin(2 * Math.PI / 48)), bore = 1.525e-3 * area;
        List<EmPoint> Arc(double r, double from, int n) =>
            [.. Enumerable.Range(0, n + 1).Select(i => from + 2 * Math.PI * i / 48).Select(t => new EmPoint(r * Math.Cos(t), r * Math.Sin(t)))];
        List<EmPoint> Half(double from) => [.. Arc(bore + 0.3e-3, from, 24), .. Arc(bore, from, 24).AsEnumerable().Reverse()];
        var shared = coax.Section(At(0), LineBoardDetails.Bare).Problem with
        {
            SignalConductors = [new("pin", Arc(0.455e-3 * area, 0, 47), 5.8e7)],
            GroundConductors = [new("a", Half(0), 5.8e7), new("b", Half(Math.PI), 5.8e7)],
        };
        var e = Assert.Throws<CircuitRF.Core.Devices.ParameterRefusalException>(() => CrossSectionBemSolver.Solve(shared, [1e9]));
        Assert.Contains("two conductors touch", e.Message);
    }
}
