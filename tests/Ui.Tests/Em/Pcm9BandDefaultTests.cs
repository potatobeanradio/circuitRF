// PCM-9 — Band is the product's boundary-cell model (EmSetup.DefaultPlanarMesh); the engine keeps Staircase. One test per
// claim: the .cem omits the key at the product default and writes the others; a pre-PCM-9 key reads as it did; the
// provenance hash marks a staircase-stamped result stale only where the band changes the mesh; the panel offers it first;
// and check's JSON and the dry run's estimate line carry the band and wall counts.

using CircuitRF.Engine.Mom;
using CircuitRF.Ui.Layout.Em;
using RfCore.Export;

namespace CircuitRF.Ui.Tests.Em;

public class Pcm9BandDefaultTests
{
    private static EmSetup Setup(PlanarBoundaryCells bc) => new()
    {
        Name = "planar", LayoutRef = "a.clay", AnalysisKind = EmAnalysisKind.Planar,
        PlanarMesh = EmSetup.DefaultPlanarMesh with { BoundaryCells = bc },
    };

    private static EmPoint P(double x, double y) => new(x * 1e-6, y * 1e-6);

    private static PlanarProblem Problem(PlanarPolygon line, params PlanarVia[] vias) => new(
        [new PlanarConductorLayer("Metal1", [line], 4.1e7, 3e-6, 100e-6)], GroundedSlab.GaAsStarter, 10e9, Vias: vias);

    private static readonly PlanarPolygon Straight = new([P(0, 0), P(1000, 0), P(1000, 72), P(0, 72)]);

    [Fact]
    public void BandIsTheProductDefault_OmittedFromTheCem_AndTheEngineKeepsStaircase()
    {
        Assert.Equal(PlanarBoundaryCells.Band, EmSetup.DefaultPlanarMesh.BoundaryCells);
        Assert.Equal(PlanarBoundaryCells.Staircase, PlanarMeshSettings.DefaultBoundaryCells);
        string json = EmSetupPersistence.Serialize(Setup(PlanarBoundaryCells.Band));
        Assert.DoesNotContain("BoundaryCells", json, StringComparison.Ordinal);
        Assert.Equal(PlanarBoundaryCells.Band, EmSetupPersistence.Deserialize(json).PlanarMesh.BoundaryCells);
    }

    [Theory]
    [InlineData(PlanarBoundaryCells.Staircase)]
    [InlineData(PlanarBoundaryCells.Conformal)]
    public void AnExplicitNonDefault_IsWritten_AndReadsBackAsItWas(PlanarBoundaryCells bc)
    {
        string json = EmSetupPersistence.Serialize(Setup(bc));
        Assert.Contains($"\"BoundaryCells\": \"{bc}\"", json, StringComparison.Ordinal);
        Assert.Equal(bc, EmSetupPersistence.Deserialize(json).PlanarMesh.BoundaryCells);
        Assert.Equal(json, EmSetupPersistence.Serialize(EmSetupPersistence.Deserialize(json)));
    }

    /// <summary>A Manhattan line with no via: the band builds nothing, the mesh is the staircase's, and a result stamped
    /// on the staircase before the default moved keeps its hash.</summary>
    [Fact]
    public void WhereTheBandBuildsNothing_TheHashIsTheStaircases()
    {
        var p = Problem(Straight);
        Assert.False(SurfaceMesher.BandActsOn(p, Setup(PlanarBoundaryCells.Band).PlanarMesh));
        Assert.Equal(EmSnpProvenance.MeshHash(Setup(PlanarBoundaryCells.Staircase).PlanarMesh, p),
                     EmSnpProvenance.MeshHash(Setup(PlanarBoundaryCells.Band).PlanarMesh, p));
    }

    /// <summary>An oblique edge, or a via that qualifies as a wall: the band changes the mesh, so a staircase-stamped
    /// result reads stale; an explicit Staircase keeps the hash it had.</summary>
    [Fact]
    public void WhereTheBandActs_AStaircaseStampReadsStale()
    {
        var oblique = Problem(new PlanarPolygon([P(0, 0), P(1000, 0), P(1072, 72), P(0, 72)]));
        var wall = Problem(Straight, new PlanarVia(PlanarVia.GroundTerminal, 0,
                                                   [new PlanarPolygon([P(500, 10), P(550, 10), P(550, 60), P(500, 60)])], 4.1e7));
        foreach (var p in new[] { oblique, wall })
        {
            Assert.True(SurfaceMesher.BandActsOn(p, Setup(PlanarBoundaryCells.Band).PlanarMesh));
            Assert.NotEqual(EmSnpProvenance.MeshHash(Setup(PlanarBoundaryCells.Staircase).PlanarMesh, p),
                            EmSnpProvenance.MeshHash(Setup(PlanarBoundaryCells.Band).PlanarMesh, p));
        }
    }

    [Fact]
    public void ThePanel_OffersBandFirst_AndANewSetupShowsIt()
    {
        Assert.Equal([PlanarBoundaryCells.Band, PlanarBoundaryCells.Staircase, PlanarBoundaryCells.Conformal],
                     EmSetupEditorViewModel.BoundaryCellsChoices);
        Assert.Equal(PlanarBoundaryCells.Band, new EmSetup().PlanarMesh.BoundaryCells);
    }

    [Fact]
    public void TheDryRunEstimate_SaysWhatOfNTheBandAndTheWallsAre()
    {
        var em = new CheckedEmJson("Full-wave planar", 2_814, 46_226, "dense", "ok")
        { BandElements = 400, BandBases = 541, WallVias = 2, WallBases = 8 };
        var check = new CheckReportJson(".", "error", 1, 0, 0, 0,
            [new CheckedDocumentJson("a.cem", "em-setup", 0, 0, em)]);
        string? line = CircuitRF.Cli.EmDryRun.Line(check, null);
        Assert.NotNull(line);
        Assert.Contains("2,814 unknowns (of them 541 on 400 band elements, 8 on 2 wall vias)", line, StringComparison.Ordinal);
    }
}
