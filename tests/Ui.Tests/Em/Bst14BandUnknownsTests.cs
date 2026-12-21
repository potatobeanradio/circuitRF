// BST-14 — the two-level band's unknowns (docs/briefs/brief-bst-14-stacked-band-unknowns.md). One test per claim, on
// BST-9's fixtures in testdata/bst. The attribution, the lever table and the solves behind each reduction are
// tools/PcmBandSpike --bst14, recorded in src/Engine/Mom/RESOLVED.md §BST-14. A level with no post outline is untouched:
// Bst12TwoLevelBandTests.AManhattanStackedLine_AndALayoutWithNoMetalPost_MeshBitIdentically holds that.

using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Engine.Mom;
using CircuitRF.Ui.Layout.Em;

namespace CircuitRF.Ui.Tests.Em;

/// <summary>PlanarBandMesher.Bst14OffForTest is process-wide; keep this class with the other band-seam classes.</summary>
[Collection(Bst11BandSeamCollection.Name)]
public sealed class Bst14BandUnknownsTests
{
    private static string RepoRoot()
    {
        string dir = AppContext.BaseDirectory;
        while (dir is { Length: > 0 } && !File.Exists(Path.Combine(dir, "circuitRF.slnx")))
            dir = Path.GetDirectoryName(dir) ?? "";
        Assert.False(string.IsNullOrEmpty(dir), "could not locate the repository root");
        return dir;
    }

    private sealed record Fixture(PlanarProblem Problem, IReadOnlyList<PlanarPort> Ports, PlanarMeshSettings Drawn);

    private static readonly Dictionary<string, Fixture> Loaded = [];

    private static Fixture Load(string cell)
    {
        lock (Loaded)
        {
            if (Loaded.TryGetValue(cell, out var hit)) return hit;
            string ws = Path.Combine(RepoRoot(), "testdata", "bst");
            string cem = Path.Combine(ws, cell, "em", cell + ".cem");
            var setup = EmSetupPersistence.LoadFromFile(cem);
            var source = EmSetupResolver.Resolve(cem, setup.LayoutRef, Path.Combine(ws, ".cws"), new TechnologyCache()).Source!;
            var geometry = EmGeometry.ForSetup(setup, source);
            var planar = PlanarExtractor.Extract(geometry.Shapes, source.Technology!, source.DbuPerMicron, setup.ExpandFrequencies().Max(),
                                                 setup.ToExtractionSettings(setup.LayoutRef), geometry.GeneratorIds);
            var labels = EmComponentPorts.Collect(source, setup);
            var ports = EmPortExtraction.Extract(labels.Shapes, planar.Problem!, source.DbuPerMicron, labels.Z0For(setup),
                                                 source.View.DisplayUnit, EmPortExtraction.DefaultGroundPathWidthM(source.Technology),
                                                 source.Technology).Ports;
            var (grounded, _, _) = PlanarGroundPath.Extend(planar.Problem!, ports);
            return Loaded[cell] = new Fixture(grounded, ports, setup.PlanarMesh);
        }
    }

    private static PlanarMeshReport Mesh(string cell, bool band = true, bool bst14 = true)
    {
        var f = Load(cell);
        var s = f.Drawn with
        {
            Auto = false, BoundaryCells = band ? PlanarBoundaryCells.Band : PlanarBoundaryCells.Staircase, MinCellsAcrossConductor = 4,
            LocalGrid = true, StackedRegions = true, PostSheet = PlanarPostSheet.Lower,
            PostVerticalsPerWavelength = PlanarMeshSettings.DefaultPostVerticalsPerWavelength, TwoLevelBand = band,
        };
        PlanarBandMesher.Bst14OffForTest = !bst14;
        try { return new PlanarKernel().Mesh(f.Problem, s, ports: f.Ports); }
        finally { PlanarBandMesher.Bst14OffForTest = false; }
    }

    private static void Sound(string cell, PlanarMesh m)
    {
        Assert.Null(PlanarBandMesh.Validate(m));
        var f = Load(cell);
        Assert.Empty(PlanarConductors.FindSeveredConductors(f.Problem, m, PlanarPorts.ResolveAll(m, f.Ports)));
    }

    /// <summary>Gate (a) on F3 and the snap — the stacked Wilkinson meshes at about the staircase's unknowns, with every
    /// band region triangulated: at BST-13's 0.01 µm snap a post edge crossed a curved row's end face 0.011 µm from its
    /// vertex, four regions failed and their arcs went back to the grid.</summary>
    [Fact]
    public void F3_MeshesAtOrBelowTheStaircase_WithEveryBandRegionTriangulated()
    {
        var band = Mesh("F3");
        int staircase = Mesh("F3", band: false).Mesh.Bases.Count;
        // Within 3 %: where the post's outline has a facet longer than half a column, that column is dropped rather than crossed
        // (the round-turn fix, 2026-12-12), and BST-14's 20,556 had counted three such columns on each long arc as meshed.
        Assert.True(band.Mesh.Bases.Count <= 1.03 * staircase, $"N {band.Mesh.Bases.Count} against the staircase's {staircase}");
        Assert.DoesNotContain(band.AllFindings, x => x.Text.Contains("could not be triangulated", StringComparison.Ordinal));
        Assert.Contains(Mesh("F3", bst14: false).AllFindings, x => x.Text.Contains("could not be triangulated", StringComparison.Ordinal));
        Sound("F3", band.Mesh);
    }

    /// <summary>The reductions — coarser fanned-column pieces on the curved F2, no graded fan on the 45° line's stacks — each
    /// take unknowns off BST-13's mesh, and the meshes validate and conduct.</summary>
    [Fact]
    public void TheReductions_TakeUnknownsOffBst13sMesh_OnACurvedAndAStraightLine()
    {
        foreach (var cell in new[] { "F2", "R45" })
        {
            var now = Mesh(cell);
            int before = Mesh(cell, bst14: false).Mesh.Bases.Count;
            Assert.True(now.Mesh.Bases.Count < 0.92 * before, $"{cell}: N {now.Mesh.Bases.Count} against BST-13's {before}");
            Sound(cell, now.Mesh);
        }
    }
}
