// Update Layout opens the plane under a line whose schematic row opens it, and only where the line is solved as a field.

using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.PCells;
using CircuitRF.Design.Layout.SchematicSync;
using CircuitRF.Design.Schematic;
using CircuitRF.Ui.Layout;
using CircuitRF.Ui.Tests.Schematic;

namespace CircuitRF.Ui.Tests.Layout;

public sealed class LineCutoutLayoutTests : IDisposable
{
    private static readonly LayerKey Gnd2 = new(2, 0), Gnd4 = new(4, 0);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "crf-cutout-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string _layoutDir, _schematicDir;

    public LineCutoutLayoutTests()
    {
        Directory.CreateDirectory(_dir);
        string cell = CellFolder.CreateCellFolder(_dir, "Line");
        _schematicDir = CellFolder.SubFolderPath(cell, ViewType.Schematic);
        _layoutDir = CellFolder.SubFolderPath(cell, ViewType.Layout);
        Directory.CreateDirectory(_layoutDir);
        CellLayoutResolver.InvalidateUnder(_dir);
    }

    public void Dispose()
    {
        CellLayoutResolver.InvalidateUnder(_dir);
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private SchematicToLayoutGenerator.GenerationResult Update(LayoutView target, SymbolKind kind, bool solve)
    {
        var c = new EditableComponent { InstanceName = "TL1", Symbol = kind };
        foreach (var dp in ComponentTypeRegistry.DefaultParameters(kind, 0))
            c.Parameters.Add(new EditableParameter { Name = dp.Name, Expression = dp.Name == "L" ? "10" : dp.Expression, Unit = dp.Name == "L" ? "mm" : dp.Unit, Dimension = dp.Dimension });
        c.Parameters.Add(new EditableParameter { Name = "Cutout", Expression = "3", Unit = "mm", Dimension = UnitDimension.Length });
        if (solve) c.Parameters.Add(new EditableParameter { Name = "FieldSolve", Expression = "yes" });
        var schematic = new SchematicEditModel { SchematicDirectory = _schematicDir };
        schematic.Components.Add(c);
        return SchematicToLayoutGenerator.Run(schematic, target, _schematicDir, _dir, _layoutDir, PlanarLineInjectionTests.FourLayer(), null, null);
    }

    /// <summary>The holes in a layer's pour, µm: their sizes, and whether each is centred under the placed line.</summary>
    private static List<(long Length, long Width)> Holes(SchematicToLayoutGenerator.GenerationResult run, LayerKey layer) =>
        [.. run.GroundArtwork.Pours.Where(p => p.DrawingLayer == layer).SelectMany(p => p.Shapes).SelectMany(s => LayoutFlattener.Flatten(s, 10).Skip(1))
            .Select(r => (Xs: r.Where((_, i) => i % 2 == 0).ToList(), Ys: r.Where((_, i) => i % 2 == 1).ToList()))
            .Select(r => ((r.Xs.Max() - r.Xs.Min()) / 1000, (r.Ys.Max() - r.Ys.Min()) / 1000))];

    [Theory]
    [InlineData(SymbolKind.Mlin)]
    [InlineData(SymbolKind.MCLine)]
    [InlineData(SymbolKind.Cpwg)]
    [InlineData(SymbolKind.Cpwgclin)]
    public void TheOpeningIsInThePlaneUnderTheLine_AndTheNextPlaneIsPouredBelowIt(SymbolKind kind)
    {
        var run = Update(new LayoutView(), kind, solve: true);
        Assert.Equal([(10_000L, 3_000L)], Holes(run, Gnd2));
        Assert.Contains(run.GroundArtwork.Pours, p => p.DrawingLayer == Gnd4);
        Assert.Empty(Holes(run, Gnd4));
        Assert.Equal(["TL1"], run.GroundArtwork.Pours.SelectMany(p => p.Cutouts));

        // The formula has no opening, so neither has its artwork
        Assert.Empty(Holes(Update(new LayoutView(), kind, solve: false), Gnd2));
    }

    [Fact]
    public void APlaneTheDesignerDrew_IsNotCut_AndThatIsSaid()
    {
        var target = new LayoutView();
        target.Shapes.Add(new RectShape { Layer = Gnd2, X1 = -1000, Y1 = -1000, X2 = 1000, Y2 = 1000 });
        var run = Update(target, SymbolKind.Mlin, solve: true);
        Assert.Contains(run.GroundArtwork.Notes, n => n.Contains("TL1 runs over an opening that is not in 'Gnd2'"));
    }

    [Fact]
    public void APlanarRun_SaysThatItTakesThePlaneAsUnbroken_ForALine_AndNotForAVia()
    {
        var tech = PlanarLineInjectionTests.FourLayer();
        const long mm = 1_000_000;
        bool Warned(long lineY, bool via)
        {
            var plane = OpenedPlane(mm);
            List<LayoutShape> shapes =
            [
                plane, new RectShape { Layer = new LayerKey(1, 0), X1 = 0, X2 = 20 * mm, Y1 = lineY - mm / 5, Y2 = lineY + mm / 5 },
                new LabelShape { Layer = new LayerKey(1, 0), Text = "P1", X = 0, Y = lineY, IsPort = true },
                new LabelShape { Layer = new LayerKey(1, 0), Text = "P2", X = 20 * mm, Y = lineY, IsPort = true },
            ];
            if (via)
            {
                var drill = new LayerKey(9, 0);
                tech.Stackup.Layers.Add(new StackupLayer { Kind = StackupKind.Via, Name = "V", SpanFromLayer = "Top", SpanToLayer = "Gnd4", DrawingLayers = [drill] });
                shapes.Add(new ViaShape { Layer = drill, X = 10 * mm, Y = 0, DrillSize = mm / 5, PadSize = mm / 2 });
            }
            var r = PlanarExtractor.Extract(shapes, tech, 1000, 1e9);
            Assert.True(r.Ok, r.Refusal);
            return r.Notes.Any(n => n.Contains("takes that plane as unbroken"));
        }
        Assert.True(Warned(0, via: false));
        Assert.False(Warned(4 * mm, via: false));   // beside the opening
        Assert.False(Warned(0, via: true));         // the opening is the via's clearance
    }

    private static LayoutShape OpenedPlane(long mm) => new PolygonShape
    {
        Layer = Gnd2, Xy = [-5 * mm, -8 * mm, 25 * mm, -8 * mm, 25 * mm, 8 * mm, -5 * mm, 8 * mm],
        Holes = [[8 * mm, -mm, 12 * mm, -mm, 12 * mm, mm, 8 * mm, mm]],
    };
}
