using CircuitRF.Core.Netlist;
using CircuitRF.Core.Packages;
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
