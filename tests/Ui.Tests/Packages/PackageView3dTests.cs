using CircuitRF.Core.Netlist;
using CircuitRF.Core.Packages;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Footprints;
using CircuitRF.Design.Plugins;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.ThreeD;
using CircuitRF.Design.Workspace;
using CircuitRF.Engine.Em3d;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Packages;

/// <summary>A package on its board as a plugin's placement leaves it (<see cref="PackageView3d"/>): the ports the 3D view is fed by, with the
/// bias leads bent beside the drain leads and left straight.</summary>
public sealed class PackageView3dTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("crf-pkg3d-").FullName;
    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* best effort */ } }

    /// <summary>Every line's port is on the air box where the board ends, is read by the solvers' port rules, and has its reference plane at the
    /// opening; a straight bias lead's is on the package's end and a bent one's on the drain side.</summary>
    [Theory]
    [InlineData(PackageBiasLeads.Bent, Em3dPortKind.Wave)]
    [InlineData(PackageBiasLeads.Straight, Em3dPortKind.Wave)]
    [InlineData(PackageBiasLeads.Straight, Em3dPortKind.Wall)]
    public void EveryLineIsFedAtTheBoardsEdge(string bias, Em3dPortKind kind)
    {
        TechPersistence.SaveToFile(Path.Combine(_root, "t.ctech"), ShippedTechnologies.Load("pcb-2layer_RO4350B_20mil_1oz"));
        WorkspacePersistence.SaveToFile(Path.Combine(_root, ".cws"), new CwsFile { DefaultTechRef = "t.ctech" });
        var type = PackageTypes.Find("TO-248-4-2")!;
        string[] leads = [.. type.Leads.Select(l => l.Name)];
        string netlist = $"Package:PKG1 {string.Join(" ", leads.Select(n => "o" + n))} 0 {string.Join(" ", leads.Select(n => "i" + n))} 0 Package={type.Name} BiasLeads={bias}\n"
            + string.Concat(leads.Select((n, k) => $"MLIN:TL{k + 1} o{n} p{n} W=3 mm L=2.5 mm\nPort:P{k + 1} p{n} 0 Num={k + 1} Z=50 Ohm\nR:R{k + 1} i{n} 0 R=50 Ohm\n"));
        var (lib, tb) = new CnlReader().Read(netlist);
        var drawn = Assert.IsType<SchematicEditModel>(NetlistSchematic.Build(lib, tb).Schematic);
        string cell = CellFolder.CreateCellFolder(_root, "Amp"), csch = Path.Combine(CellFolder.SubFolderPath(cell, ViewType.Schematic), "Amp.csch");
        SchematicPersistence.SaveToFile(csch, drawn);

        var written = new List<string>();
        foreach (var n in PlacedDerivation.Run(cell, csch, new PlacedDerive([], "PKG1", true, kind), written)) output.WriteLine(n);
        string view = written.Single(w => w.EndsWith(C3dPersistence.Extension, StringComparison.Ordinal));
        var doc = C3dPersistence.LoadFromFile(view);
        var ports = doc.Ports.OrderBy(p => p.Number).ToList();
        foreach (var p in ports) output.WriteLine($"{p.Number} {p.Kind} {p.Plane} {p.Offset} {p.DeembedUm}");

        Assert.Equal(leads.Length, ports.Count);
        Assert.All(ports, p => Assert.Equal(kind, p.Kind));
        Assert.All(ports, p => Assert.True(p.DeembedUm > 2500, $"P{p.Number}: {p.DeembedUm}"));
        var gate = ports[Array.IndexOf(leads, "G1")];
        foreach (string v in new[] { "V1", "V2" })
            Assert.Equal(bias == PackageBiasLeads.Bent, ports[Array.IndexOf(leads, v)].Plane == gate.Plane);
        var solids = C3dElaborator.ElaborateOnce(doc, view, null, new C3dElaborationOptions { RobustMeshing = true });
        Assert.All(C3dPortReports.For(doc, solids, _ => solids), r => Assert.False(r.Refused, r.Text));

        // the flange (in the solve, as it is once wires land on the package) stands on whole metal, as wide as the board: the carrier alone has the pocket's hole through it
        doc.Instances[0].PackageBodies = C3dPackageBodies.InSolve;
        Assert.Null(PackageView3d.Seat(doc, Path.Combine(CellFolder.SubFolderPath(cell, ViewType.Layout), "Amp.clay"), view));
        var carrier = doc.Objects.OfType<C3dPrism>().Single(o => o.Name == "Carrier");
        var sink = doc.Objects.OfType<C3dPrism>().Single(o => o.Name == "Heat sink");
        Assert.Empty(sink.Holes);
        Assert.Equal(carrier.Outline, sink.Outline);
        Assert.Equal(carrier.Offset, sink.Offset + sink.Height);
    }

    /// <summary>A die moved in the layout takes the ports on its pads with it when the ports are updated, and no others; its bond wires are the layout's
    /// own, so they need nothing. The ports of a view placed before the link existed are found by their names.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADieMovedInTheLayout_TakesItsPadPortsWithIt(bool linked)
    {
        string from = Path.Combine(RepoRoot(), "examples", "Doherty Packaged");
        foreach (string f in Directory.GetFiles(from, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".npy", StringComparison.Ordinal)))
        {
            string to = Path.Combine(_root, Path.GetRelativePath(from, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to);
        }
        string cell = Path.Combine(_root, "Doherty", "Doherty_pkg"), view = Path.Combine(cell, "3d", "Doherty_pkg.c3d"), clay = Path.Combine(cell, "layout", "Doherty_pkg.clay");
        string? cws = WorkspaceRootFinder.FindAncestorCws(cell);
        using var generated = CircuitRF.Design.Layout.PCells.GeneratedCellsRun.Prepare(clay);   // the package's footprint: a cache, not in the repository
        var doc = C3dPersistence.LoadFromFile(view);
        string[] pads = ["XM1.G", "XM1.D", "XP1.D"];
        doc.Ports.Clear();   // the example's own, one on every pad
        foreach (string pad in pads)
            doc.Ports.Add(new C3dPort { Number = 90 + Array.IndexOf(pads, pad), Name = pad, Kind = Em3dPortKind.Lumped, Plane = C3dPlane.YZ, Rect = new C3dRect { Size = new C3dPoint2(1000, 100_000) } });
        C3dHierarchy.UpdatePorts(doc, C3dHierarchy.PortsFromLayouts(doc, view, cws));
        Assert.Equal(pads, doc.Ports.Select(p => p.FromLayout?.Pin).OfType<string>());
        if (!linked) foreach (var p in doc.Ports.Where(p => pads.Contains(p.Name))) p.FromLayout = null;
        var before = doc.Ports.ToDictionary(p => p.Name, p => p.Offset);

        var layout = LayoutPersistence.LoadFromFile(clay);
        layout.Instances.Single(i => i.SchematicId == "XM1").X += 76_200;
        LayoutPersistence.SaveToFile(clay, layout);
        var now = C3dHierarchy.PortsFromLayouts(doc, view, cws);
        Assert.Contains(C3dHierarchy.StalePorts(doc, now), s => s.Translated.Pin == "XM1.D");
        C3dHierarchy.UpdatePorts(doc, now);

        Assert.All(doc.Ports, p => Assert.Equal(p.Name.StartsWith("XM1.", StringComparison.Ordinal) ? 76_200 : 0, p.Offset - before[p.Name]));
        Assert.DoesNotContain(C3dHierarchy.StalePorts(doc, now), s => s.Translated.Pin is not null);
    }

    /// <summary>A board with a leadless package on it has no pocket to make, and a port on each pad of the die inside all the same.</summary>
    [Fact]
    public void ADieInALeadlessPackage_HasItsPadPorts()
    {
        string from = Path.Combine(RepoRoot(), "examples", "3D Package");
        foreach (string f in Directory.GetFiles(from, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".npy", StringComparison.Ordinal)))
        {
            string to = Path.Combine(_root, Path.GetRelativePath(from, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to);
        }
        string cell = CellFolder.CreateCellFolder(_root, "Top"), clay = Path.Combine(CellFolder.SubFolderPath(cell, ViewType.Layout), "Top.clay"), view = Path.Combine(cell, "3d", "Top.c3d");
        var board = new LayoutView();
        board.Instances.Add(new LayoutInstance { SchematicId = "XP", CellRef = "../../DFN Thru" });
        LayoutPersistence.SaveToFile(clay, board);
        var made = C3dHierarchy.NewFromLayout(cell, view, WorkspaceRootFinder.FindAncestorCws(cell));
        Assert.True(made.Document is not null, made.Refusal);
        var notes = new List<string>();
        Assert.Null(PackageView3d.Seat(made.Document!, clay, view, pads: true, notes));
        Assert.Empty(notes);
        Assert.Contains(made.Document!.Ports, p => p.Name.StartsWith("XP/U1.", StringComparison.Ordinal) && p.Kind == Em3dPortKind.Lumped);
    }

    private static string RepoRoot()
    {
        string dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "circuitRF.slnx"))) dir = Path.GetDirectoryName(dir)!;
        return dir;
    }

    /// <summary>The footprint's spelling carries the choice, the land leaves that way, and a package with no bias leads refuses it.</summary>
    [Fact]
    public void AStraightBiasLeadHasItsLandOnThePackagesEnd()
    {
        Assert.True(FootprintRef.TryParse("smt:TO-248-4-2+straight@N", out var straight, out _));
        Assert.Equal("smt:TO-248-4-2+straight@N", straight!.ToString());
        var land = CutoutLandPattern.For(straight.Body!, DensityLevel.Nominal, 1000).Lands.Single(l => l.Pin == "V2");
        Assert.Equal(CutoutLandPattern.LandWidthDbu(straight.Body!.Leads.Single(l => l.Name == "V2"), DensityLevel.Nominal), land.Y2 - land.Y1);
        Assert.True(land.X1 > CutoutLandPattern.For(straight.Body!, DensityLevel.Nominal, 1000).OpeningHalfXDbu);
        Assert.False(FootprintRef.TryParse("smt:TO-248-4+straight@N", out _, out string? why));
        Assert.Contains("no bias leads", why);
    }
}
