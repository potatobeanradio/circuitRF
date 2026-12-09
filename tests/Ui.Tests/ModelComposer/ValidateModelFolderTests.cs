using System.Numerics;
using CircuitRF.Design.Modeling;
using CircuitRF.Design.VendorLibraries.ModelLibrary;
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

        // A part declared (d g s) whose netlist places that model at N × W.
        string dir = Path.Combine(Path.GetDirectoryName(cmc)!, "lib", "TSTFET");
        Directory.CreateDirectory(Path.Combine(dir, ModelFolder.ModelsFolder));
        File.Copy(composed.ModelPath, Path.Combine(dir, ModelFolder.ModelsFolder, "m.cmodel"));
        File.WriteAllText(ModelNetlist.PathOf(dir),
            "define TSTFET (d g s)\n  parameters N=1 W=1 um\n  ComposedFET:X1 g d s File=\"models/m.cmodel\" N=N W=W\nend TSTFET\n");
        ModelPartManifest.Write(Path.Combine(dir, ModelFolder.PartFileName),
            new ModelPartManifest { Part = "TSTFET", Cell = "TSTFET", Pins = ["d", "g", "s"] });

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
}
