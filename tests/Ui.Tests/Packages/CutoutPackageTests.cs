using CircuitRF.Core.Packages;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Drc;
using CircuitRF.Design.Layout.Em3d;
using CircuitRF.Design.Layout.Footprints;
using CircuitRF.Design.Layout.Interchange;
using CircuitRF.Design.Layout.Lvs;
using CircuitRF.Design.Layout.PCells;
using CircuitRF.Design.Workspace;
using CircuitRF.Ui.Layout;
using CircuitRF.Ui.Schematic;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Packages;

/// <summary>A package in a board cutout, from the schematic to the board and out to the fabricator.</summary>
public sealed class CutoutPackageTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("crf-cutout-").FullName;
    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* best effort */ } }

    /// <summary>Gate and drain lines reach their lands, no via goes under the flange, the pour stops at the opening, and DRC and LVS are clean.</summary>
    [Fact]
    public void UpdateLayoutPutsItOnTheBoard()
    {
        var tech = ShippedTechnologies.Load("pcb-4layer_FR-4_62mil_1oz");
        TechPersistence.SaveToFile(Path.Combine(_root, "t.ctech"), tech);
        WorkspacePersistence.SaveToFile(Path.Combine(_root, ".cws"), new CwsFile { DefaultTechRef = "t.ctech" });
        string cellDir = CellFolder.CreateCellFolder(_root, "Amp");
        string schematicDir = CellFolder.SubFolderPath(cellDir, ViewType.Schematic), layoutDir = CellFolder.SubFolderPath(cellDir, ViewType.Layout);

        var m = new SchematicEditModel { SchematicDirectory = schematicDir };
        var pkg = Place(m, SymbolKind.Package, "PKG1", ("Package", "TO-248-4"));
        var type = pkg.PackageType()!;
        var pins = m.PortDefsOf(pkg).Select(d => m.PortWorldOf(pkg, d)).ToList();
        for (int k = 0; k < type.Leads.Count; k++)
        {
            var line = Place(m, SymbolKind.Mlin, $"ML{k + 1}");
            var ends = m.PortDefsOf(line).Select(d => m.PortWorldOf(line, d)).OrderBy(p => p.X).ToList();
            var on = pins[k].X < 0 ? ends[^1] : ends[0];
            (line.X, line.Y) = (pins[k].X - on.X, pins[k].Y - on.Y);
        }
        Place(m, SymbolKind.Ground, "GND1", pins[type.Leads.Count].X, pins[type.Leads.Count].Y);

        var view = new LayoutView();
        var run = SchematicToLayoutGenerator.Run(m, view, schematicDir, _root, layoutDir, tech, "t.ctech", null);
        run.Command!.Execute();
        foreach (var l in run.Lines) output.WriteLine($"{l.Severity} {l.Text}");
        Assert.Empty(run.NoLayoutWarnings);
        Assert.DoesNotContain(run.Lines, l => l.Text.Contains("pin S"));
        Assert.Empty(view.Shapes.OfType<ViaShape>());

        var placed = view.Instances.Single(i => i.SchematicId == "PKG1");
        var opening = Assert.Single(BoardShape.OpeningsOf(view.Shapes, view.Instances, layoutDir, tech, 1000));
        var (x0, y0, x1, y1) = opening.Bounds();
        var pour = Assert.Single(run.GroundArtwork.Pours);
        var poured = Clipper2Lib.Clipper.Union([.. pour.Shapes.SelectMany(s => LayoutClipper.ToClipperPaths(s, 100))], Clipper2Lib.FillRule.NonZero);
        // Its corner reliefs reach past its straight edges, so the keep-out is taken from those.
        var (a, b) = CutoutLandPattern.OpeningHalfMm(PackageBodies.Find("TO-248-4")!);
        var (hx, hy) = x1 - x0 > y1 - y0 ? ((long)(a * 1_000_000), (long)(b * 1_000_000)) : ((long)(b * 1_000_000), (long)(a * 1_000_000));
        (long cx, long cy) = ((long)(x0 + x1) / 2, (long)(y0 + y1) / 2);
        Clipper2Lib.Path64 Box(long kx, long ky) => [new(cx - kx, cy - ky), new(cx + kx, cy - ky), new(cx + kx, cy + ky), new(cx - kx, cy + ky)];
        var keepOut = new Clipper2Lib.Paths64 { Box(hx + 240_000, hy - 600_000), Box(hx - 600_000, hy + 240_000) };
        Assert.Empty(Clipper2Lib.Clipper.Intersect(poured, keepOut, Clipper2Lib.FillRule.NonZero));
        var cover = Clipper2Lib.Clipper.GetBounds(poured);
        Assert.True(cover.left < x0 && cover.right > x1 && cover.top < y0 && cover.bottom > y1 && pour.Shapes.Count == 1);   // and goes round it

        string clay = CellCreate.WriteLayoutView(cellDir, "Amp", view);
        var flat = LayoutDesignFlatten.Flatten(view, cellDir, tech, null, null);
        var drc = DrcEngine.Run(flat.Shapes, tech);
        foreach (var v in drc.Violations) output.WriteLine($"{v.RuleName} {v.Layer} {v.Marker}");
        Assert.Empty(drc.Violations);
        // Copper drawn across the hole is reported, with or without a rule for it.
        tech.DrcRules.Clear();
        var across = new RectShape { Layer = tech.Stackup.Layers.First(l => l.Kind == StackupKind.Conductor).DrawingLayers[0], X1 = placed.X - 500_000, Y1 = placed.Y - 500_000, X2 = placed.X + 500_000, Y2 = placed.Y + 500_000 };
        Assert.Equal(DrcEngine.CopperInOpeningRule, Assert.Single(DrcEngine.Run([.. flat.Shapes, across], tech).Violations).RuleName);

        var lvs = LvsRun.Run(view, clay, cellDir, tech, m, Path.Combine(schematicDir, "Amp.csch"));
        foreach (var d in lvs.Diagnostics) output.WriteLine(d.ToString());
        Assert.DoesNotContain(lvs.Diagnostics, d => d.Severity >= CircuitRF.Diagnostics.DiagnosticSeverity.Warning && !d.ToString().Contains("no pin at all"));   // no part here is grounded, so nothing stitches the pour
    }

    /// <summary>The opening leaves on the profile layer and comes back as the same hole in the board.</summary>
    [Fact]
    public void TheOpeningGoesToGerberAndBack()
    {
        var tech = ShippedTechnologies.Load("pcb-4layer_FR-4_62mil_1oz");
        var edge = tech.Layers.First(l => Em3dGenerator.BoardOutlineLayers(tech).Contains(l.Key)).Key;
        tech.Layers.Single(l => l.Key == edge).Interchange = new(null, null, null, null, "Profile,NP");   // else the file says nothing of what it is
        TechPersistence.SaveToFile(Path.Combine(_root, "t.ctech"), tech);
        WorkspacePersistence.SaveToFile(Path.Combine(_root, ".cws"), new CwsFile { DefaultTechRef = "t.ctech" });
        string cellDir = CellFolder.CreateCellFolder(_root, "Board"), layoutDir = CellFolder.SubFolderPath(cellDir, ViewType.Layout);
        string land = GeneratedCellStore.GetOrCreate(_root, "smt:TO-248-4@N", new Dictionary<string, PCellValue>(), tech, null, PCellLayerSelection.Default, out _);
        var view = new LayoutView { DbuPerMicron = 1000 };
        view.Shapes.Add(new RectShape { Layer = edge, X1 = -20_000_000, Y1 = -15_000_000, X2 = 20_000_000, Y2 = 15_000_000 });
        view.Instances.Add(new LayoutInstance { CellRef = ExternalCellRef.MakeCellRef(layoutDir, land), X = 2_000_000, RefDes = "PKG1" });
        CellCreate.WriteLayoutView(cellDir, "Board", view);
        var before = Assert.Single(BoardShape.OpeningsOf(view.Shapes, view.Instances, layoutDir, tech, 1000));

        string gerber = Path.Combine(_root, "gerber"), back = Path.Combine(_root, "back");
        Directory.CreateDirectory(gerber); Directory.CreateDirectory(back);
        GerberExport.Write(gerber, "Board", GerberExport.Analyze(cellDir, tech, 1000, view, null));
        string profile = File.ReadAllText(Path.Combine(gerber, $"Board.G{edge.Layer}_{edge.Datatype}"));
        Assert.Equal(2, profile.Split("G36").Length - 1);   // two closed contours: the board's and the opening's

        var read = GerberImportEntry.RunFolder(gerber, back, tech, 1000);
        var cell = LayoutPersistence.LoadFromFile(Assert.Single(Directory.GetFiles(CellFolder.SubFolderPath(read.CellDir!, ViewType.Layout), "*.clay")));
        var keys = Em3dGenerator.BoardOutlineLayers(read.Technology ?? tech);
        var board = BoardShape.Read([.. cell.Shapes.Where(s => keys.Contains(s.Layer))], read.Technology ?? tech, 1.0);
        var after = Assert.Single(board.Openings);
        Assert.Single(Assert.Single(board.Regions).HoleRings);
        Assert.Equal(before.Bounds(), after.Bounds());
        Assert.Equal(before.Area(), after.Area(), 1e6);
    }

    private static EditableComponent Place(SchematicEditModel m, SymbolKind kind, string name, double x = 0, double y = 0)
    {
        var c = new EditableComponent { InstanceName = name, Symbol = kind, X = x, Y = y };
        foreach (var dp in ComponentTypeRegistry.DefaultParameters(kind, 0))
            c.Parameters.Add(new EditableParameter { Name = dp.Name, Expression = dp.Expression, Unit = dp.Unit, Dimension = dp.Dimension });
        m.Components.Add(c);
        return c;
    }

    private static EditableComponent Place(SchematicEditModel m, SymbolKind kind, string name, (string Name, string Value) set)
    {
        var c = Place(m, kind, name);
        c.Parameters.Single(p => p.Name == set.Name).Expression = set.Value;
        return c;
    }
}
