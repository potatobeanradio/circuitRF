using CircuitRF.Core.Netlist;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout.Lvs;
using CircuitRF.Design.Layout.PCells;
using CircuitRF.Design.Layout.SchematicSync;
using CircuitRF.Ui.Tests.Em3d;
using Xunit;

namespace CircuitRF.Ui.Tests.Mmic;

/// <summary>The shipped GaN on SiC technologies and the generic transistor outline they give a <c>.cmodel</c>.</summary>
public sealed class GanMmicTechnologyTests : IDisposable
{
    private const string Um100 = "mmic-GaN_2LM_100um", Um50 = "mmic-GaN_2LM_50um";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crf-ganmmic-" + Guid.NewGuid().ToString("N")[..12]);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best-effort */ }
    }

    /// <summary>A transistor placed as a bare model, with no size of its own, is drawn as the technology's transistor at the
    /// model's size; LVS matches it, and finds a finger count changed afterwards.</summary>
    [Fact]
    public void ABareModel_IsDrawnAsATransistor_AtItsOwnSize_AndLvsComparesTheSize()
    {
        Directory.CreateDirectory(_root);
        WorkspaceCreate.Create(_root, "Amp", Um100);
        string ws = Path.Combine(_root, "Amp"), cell = Path.Combine(ws, "amp");
        const string model = "radar_gan_8x250.cmodel";
        File.Copy(Path.Combine(PalaceBackendTests.RepoRoot(), "examples", "Class AB Packaged", model), Path.Combine(ws, model));
        CellCreate.Create(ws, "amp");
        string csch = Path.Combine(cell, "schematic", "amp.csch");

        void Write(string size)
        {
            var (lib, tb) = new CnlReader().Read(
                "MLIN:TL1 in g W=20um L=100um SignalLayer=\"Metal1\"\n" +
                $"ComposedFET:Q1 g d 0 tj File=\"{model}\" {size}\n" +
                "MLIN:TL2 d out W=20um L=100um SignalLayer=\"Metal1\"\n", "tb", ws);
            SchematicPersistence.SaveToFile(csch, NetlistSchematic.Build(lib, tb, ws).Schematic!, "amp");
        }

        Write("");
        var laid = LayoutFromSchematic.Run(csch);
        Assert.Null(laid.Refusal);
        Assert.Contains(laid.Lines, l => l.Text.Contains("generic transistor outline", StringComparison.Ordinal));
        var view = LayoutPersistence.LoadFromFile(laid.LayoutPath);
        var fet = view.Instances.Select(i => CellLayoutResolver.Resolve(i.CellRef, Path.GetDirectoryName(laid.LayoutPath)!).View!.PCellOrigin!)
                      .Single(o => o.GeneratorId == FetPCell.GeneratorId);
        Assert.Equal((8, 250.0), (fet.Parameters.Int("N", 0), Math.Round(fet.Parameters.Real("W", 0) * 1e6, 6)));
        Assert.Equal(0, LvsRun.Run(cell).ErrorCount);

        Write("N=6");
        var resized = LvsRun.Run(cell);
        Assert.Equal(1, resized.ErrorCount);
        Assert.Contains(resized.Diagnostics, d => d.Render().Contains("Q1 N: schematic 6, layout 8", StringComparison.Ordinal));
    }

    /// <summary>The generated transistor has the technology's stated gate pitch and passes its rules, at either thickness.</summary>
    [Theory]
    [InlineData(Um100)]
    [InlineData(Um50)]
    public void TheTransistor_HasTheStatedGatePitch_AndPassesTheRules(string id)
    {
        var tech = ShippedTechnologies.Load(id);
        var gate = tech.Layers.Single(l => l.Name == "Gate").Key;
        long pitch = (long)(1000 * double.Parse(tech.Constants.Single(c => c.Name == "GatePitch").Expression, System.Globalization.CultureInfo.InvariantCulture));
        foreach (int fingers in new[] { 2, 8, 12 })
        {
            var art = FetPCell.Generate(new Dictionary<string, PCellValue> { ["N"] = PCellValue.Int(fingers), ["W"] = PCellValue.Real(50e-6) },
                                        tech, PCellLayerSelection.Default);
            Assert.Null(art.Diagnostics);
            var y = art.Shapes.OfType<RectShape>().Where(r => r.Layer == gate && r.Y2 - r.Y1 == 250).Select(r => r.Y1).Order().ToList();
            Assert.Equal(fingers, y.Count);
            Assert.All(y.Zip(y.Skip(1)), p => Assert.Equal(pitch, p.Second - p.First));
            Assert.Empty(DrcEngine.Run(art.Shapes, tech).Violations);
            // the drain pad carries the whole device: 500 A/m of gate over 6000 A/m of metal
            Assert.True(art.Pins.Single(p => p.Name == "2").WidthDbu >= fingers * 50_000 * 500 / 6000);
        }
    }

    /// <summary>Metal closer to a drawn die edge than the technology allows is an error, and at the distance it passes.</summary>
    [Fact]
    public void MetalTooNearTheDieEdge_IsAnError()
    {
        var tech = ShippedTechnologies.Load(Um100);
        LayerKey edge = tech.Layers.Single(l => l.Name == "Die Edge").Key, metal = tech.Layers.Single(l => l.Name == "Metal2").Key;
        long clear = tech.DrcRules.Single(r => r.Name == "Metal To Die Edge").ValueDbu;
        IEnumerable<string> Found(long gap) => DrcEngine.Run(
            [new RectShape { Layer = edge, X2 = 1_000_000, Y2 = 1_000_000 },
             new RectShape { Layer = metal, X1 = gap, Y1 = 400_000, X2 = 500_000, Y2 = 500_000 }], tech).Violations.Select(v => v.RuleName);
        Assert.Empty(Found(clear));
        Assert.Equal(["Metal To Die Edge"], Found(clear - 1000));
    }
}
