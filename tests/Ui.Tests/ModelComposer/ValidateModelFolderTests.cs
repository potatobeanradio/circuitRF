using System.Numerics;
using CircuitRF.Design.Modeling;
using CircuitRF.Design.VendorLibraries.ModelLibrary;
using CircuitRF.Harmonica;
using Xunit;

namespace CircuitRF.Ui.Tests.ModelComposer;

/// <summary>
/// A model FOLDER validates in place of a .cmodel: the part is placed by its own netlist at the data's size, by its pins'
/// names, in the same benches — so a part whose netlist holds the very model a .cmodel run validates reads the same S,
/// whatever order it declares its pins in — and what needs a composed model's own equations is said, not failed.
/// </summary>
[Collection(CircuitRF.Ui.Tests.Lvs.LvsCliConsoleCollection.Name)]
public sealed class ValidateModelFolderTests
{
    [Fact]
    public void AModelFolder_IsPlacedByItsNetlist_AndReadsWhatTheModelItHoldsReads()
    {
        string cmc = ExportFixture.Document();
        var composed = ModelValidation.RunFile(cmc);
        var expected = Assert.Single(composed.Items);
        string dir = Part(cmc, composed.ModelPath);

        var part = ModelValidation.RunFile(cmc, dir);
        var item = Assert.Single(part.Items);
        Assert.Equal(expected.Kind, item.Kind);
        Assert.Contains("TSTFET:X1 d g 0 N=4 W=0.000125", item.Testbench);
        var a = expected.Data["S.model"].ComplexValues;
        var b = item.Data["S.model"].ComplexValues;
        Assert.Equal(a.Length, b.Length);
        Assert.All(Enumerable.Range(0, a.Length), k => Assert.True(Complex.Abs(a[k] - b[k]) < 1e-9, $"S.model[{k}]: {a[k]} vs {b[k]}"));
        Assert.Contains(part.Notes, n => n.Contains("TSTFET") && n.Contains("intrinsic plane"));
    }

    /// <summary>A report on a model folder compares it with measurement only: it names the part, says which sections need a
    /// composed model's equations, and keeps the part's own note out of the scorecard.</summary>
    [Fact]
    public void AModelFolder_IsReportedAgainstMeasurement_AndSaysWhatItLeavesOut()
    {
        string cmc = ExportFixture.Document();
        string dir = Part(cmc, ModelValidation.RunFile(cmc).ModelPath);

        var report = ModelValidationReport.Generate(cmc, dir);
        Assert.Equal("the part TSTFET", report.Card.Model);
        Assert.DoesNotContain(report.Sections, s => s.Name is "Thermal" or "Charge" or "C-V");
        Assert.Contains(report.Sections, s => s.Name == "Not reported" && s.Lines.Single().Contains("need a composed model's equations"));
        Assert.DoesNotContain(report.Card.Scores, r => r.Test.Contains("TSTFET"));
        Assert.Contains(report.Card.Methods, m => m.Contains("Nothing in it was fitted"));
    }

    /// <summary>A model compared with a part that places that same model: the same loads for both, and no difference
    /// anywhere — in S or in the class's loadpull — with the comparison that needs both models' intrinsic access left out.</summary>
    [Fact]
    public void AModel_ComparedWithAPartHoldingIt_DiffersNowhere()
    {
        string cmc = ExportFixture.Document();
        string cmodel = ModelValidation.RunFile(cmc).ModelPath;
        string dir = Part(cmc, cmodel);
        var o = ReportOptions.Default with
        {
            Modes = [PaClass.B], FrequencyHz = 2e9, Vgs = -0.6, Vds = 6, RoptOhms = 50, GammaRadius = 0.3, Rings = 1, Spokes = 6,
            PinStart = -10, PinStep = 2, PinMax = 30, Compression = 1, DcivGrid = (-1, 0, 0.5, 6),
        };
        var report = ModelComparison.Generate(cmc, cmodel, dir, o);
        Assert.Equal(["Conditions", "DC-IV", "S", "Noise", "Class B"], report.Sections.Select(s => s.Name));
        Assert.All(report.Sections[1].Data["dId"].RealValues, v => Assert.True(Math.Abs(v) < 1e-12, $"ΔId {v}"));
        var s = report.Sections[2].Data;
        Assert.All(s["VSWR_S11"].RealValues.Concat(s["VSWR_S22"].RealValues), v => Assert.True(v < 1 + 1e-6, $"VSWR {v}"));
        var cls = report.Sections.Single(x => x.Name == "Class B");
        Assert.True(cls.Data["Pout_dBm"].RealValues.Length > 0, "no load reached the compression in both");
        foreach (var (m, _, _) in ModelComparison.DeltaMetrics)
            Assert.All(cls.Data[m].RealValues, v => Assert.True(Math.Abs(v) < 1e-6, $"Δ{m} {v}"));
        Assert.Equal(3, cls.Groups.Count);
        // The power sweep at the class load: the same model on the same impedance gives the same curve, step for step.
        var sweep = cls.Groups[ModelComparison.SweepGroup("Class_B")];
        foreach (var (q, _) in ModelComparison.SweepCubes)
        {
            double[] sa = sweep[$"{q}.A"].RealValues, sb = sweep[$"{q}.B"].RealValues;
            Assert.True(sa.Length > 1, $"{q}: the sweep has no steps");
            Assert.Equal(sa.Length, sb.Length);
            Assert.All(sa.Zip(sb), p => Assert.True(Math.Abs(p.First - p.Second) < 1e-6, $"{q} A {p.First} B {p.Second}"));
        }
        Assert.True(Math.Abs(report.Sections[2].Data["dS11"].RealValues.Max()) < 1e-9);
        Assert.All(sweep["ZinVSWR.AB"].RealValues, v => Assert.True(v < 1 + 1e-9, $"Zin VSWR {v}"));
        Assert.Contains(report.Card.Validity, v => v.Contains("is a part placed by its own netlist"));
    }

    [Fact]
    public void TwoModels_ComparedWithNoDocument_TakeTheStatedConditions()
    {
        // With no .cmc nothing measured sets the conditions: the frequency, a quiescent current and Vds are stated, and each
        // model is biased at the Vgs that draws that current.
        string cmc = ExportFixture.Document();
        string cmodel = ModelValidation.RunFile(cmc).ModelPath;
        string dir = Part(cmc, cmodel);
        var o = ReportOptions.Default with
        {
            PaModes = false, FrequencyHz = 2e9, Vds = 6, Idq = 0.01,
        };
        var report = ModelComparison.Generate(null, cmodel, dir, o);
        Assert.Equal(["Conditions", "DC-IV", "S", "Noise"], report.Sections.Select(s => s.Name));
        Assert.Equal("none", report.Card.Document);
        Assert.Contains(report.Sections[0].Lines, l => l.StartsWith("Bias: Vds 6 V, Idq 10 mA as stated"));
        Assert.Contains(report.Sections[0].Lines, l => l.StartsWith("Quiescent drain current: A 10 mA"));
        Assert.Contains(report.Sections[0].Lines, l => l.Contains("model A's largest drain current on the DC-IV grid"));
        Assert.Contains(report.Sections[1].Conditions, l => l.Contains("around the bias"));
    }

    [Fact]
    public void TwoParts_ComparedWithNoDocument_RunAtTheStatedSize()
    {
        // Any pair compares with no .cmc: two parts have no intrinsic access, so the class loads sit at the device plane and the
        // source matches A's input; the stated size places both.
        string cmc = ExportFixture.Document();
        string cmodel = ModelValidation.RunFile(cmc).ModelPath;
        string dir = Part(cmc, cmodel);
        var o = ReportOptions.Default with
        {
            Modes = [PaClass.B], FrequencyHz = 2e9, Vgs = -0.6, Vds = 6, RoptOhms = 50, GammaRadius = 0.3, Rings = 1, Spokes = 6,
            PinStart = -10, PinStep = 2, PinMax = 30, Compression = 1, DcivGrid = (-1, 0, 0.5, 6),
        };
        var report = ModelComparison.Generate(null, dir, dir, o, DeviceSizes.Parse("2x50um"));
        Assert.Equal(["Conditions", "DC-IV", "S", "Noise", "Class B"], report.Sections.Select(s => s.Name));
        Assert.Contains(report.Sections[0].Lines, l => l == "Size: 2 × 50 µm, as stated");
        Assert.Contains(report.Sections[0].Lines, l => l.StartsWith("Source:") && l.Contains("the conjugate of TSTFET (A)'s input"));
        Assert.Contains(report.Card.Validity, v => v.StartsWith("Neither model has intrinsic access"));
        foreach (var (m, _, _) in ModelComparison.DeltaMetrics)
            Assert.All(report.Sections.Single(x => x.Name == "Class B").Data[m].RealValues, v => Assert.True(Math.Abs(v) < 1e-9, $"Δ{m} {v}"));
    }

    /// <summary>A part declared (d g s) whose netlist places <paramref name="cmodel"/> at N × W.</summary>
    private static string Part(string cmc, string cmodel)
    {
        string dir = Path.Combine(Path.GetDirectoryName(cmc)!, "lib", "TSTFET");
        Directory.CreateDirectory(Path.Combine(dir, ModelFolder.ModelsFolder));
        File.Copy(cmodel, Path.Combine(dir, ModelFolder.ModelsFolder, "m.cmodel"), overwrite: true);
        File.WriteAllText(ModelNetlist.PathOf(dir),
            "define TSTFET (d g s)\n  parameters N=1 W=1 um\n  ComposedFET:X1 g d s File=\"models/m.cmodel\" N=N W=W\nend TSTFET\n");
        ModelPartManifest.Write(Path.Combine(dir, ModelFolder.PartFileName),
            new ModelPartManifest { Part = "TSTFET", Cell = "TSTFET", Pins = ["d", "g", "s"] });
        return dir;
    }
}
