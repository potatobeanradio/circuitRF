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
            PinStart = -10, PinStep = 2, PinMax = 30, Compression = 1,
        };
        var report = ModelComparison.Generate(cmc, cmodel, dir, o);
        Assert.Equal(["Conditions", "S", "Class B"], report.Sections.Select(s => s.Name));
        var s = report.Sections[1].Data;
        Assert.All(s["VSWR_S11"].RealValues.Concat(s["VSWR_S22"].RealValues), v => Assert.True(v < 1 + 1e-6, $"VSWR {v}"));
        var cls = report.Sections[2];
        Assert.True(cls.Data["Pout_dBm"].RealValues.Length > 0, "no load reached the compression in both");
        foreach (var (m, _, _) in ModelComparison.DeltaMetrics)
            Assert.All(cls.Data[m].RealValues, v => Assert.True(Math.Abs(v) < 1e-6, $"Δ{m} {v}"));
        Assert.Equal(2, cls.Groups.Count);
        Assert.Contains(report.Card.Validity, v => v.Contains("is a part placed by its own netlist"));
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
