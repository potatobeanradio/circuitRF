// BST-11 — F2 meshed with BST-9's two-level band (V2) and PMS-3's stacked regions, mesh only, no fill
// (docs/briefs/brief-bst-11-band-triangulation-overlap.md). The validator's own unit test is in
// tests/Engine.Tests/Mom/Bst11BandRegionCheckTests.cs; the census of every shipped example and BST fixture, and the
// bit-identity of every mesh the fix does not reach, are in src/Engine/Mom/RESOLVED.md §BST-11.

using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout;
using CircuitRF.Engine.Mom;

namespace CircuitRF.Ui.Tests.Em;

/// <summary>Both seams below are process-wide statics, so nothing else may mesh while this class does.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class Bst11BandSeamCollection { public const string Name = "BST-11 band seams"; }

[Collection(Bst11BandSeamCollection.Name)]
public sealed class Bst11F2BandMeshTests
{
    private static string RepoRoot()
    {
        string dir = AppContext.BaseDirectory;
        while (dir is { Length: > 0 } && !File.Exists(Path.Combine(dir, "circuitRF.slnx")))
            dir = Path.GetDirectoryName(dir) ?? "";
        Assert.False(string.IsNullOrEmpty(dir), "could not locate the repository root");
        return dir;
    }

    /// <summary>F2 as the BST harness meshes it: two levels, the band on both (BST-12's setting), PMS-3 on, the lower post sheet, no feed.</summary>
    private static PlanarMeshReport Mesh(int across, bool fixesOff)
    {
        string ws = Path.Combine(RepoRoot(), "testdata", "bst");
        string cem = Path.Combine(ws, "F2", "em", "F2.cem");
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
        var settings = setup.PlanarMesh with
        {
            Auto = false, BoundaryCells = PlanarBoundaryCells.Band, MinCellsAcrossConductor = across,
            LocalGrid = true, StackedRegions = true, PostSheet = PlanarPostSheet.Lower, TwoLevelBand = true,
        };
        PlanarBandMesher.DomainFixesOffForTest = fixesOff;
        try { return new PlanarKernel().Mesh(grounded, settings, ports: ports); }
        finally { PlanarBandMesher.DomainFixesOffForTest = false; }
    }

    private static int Throwing(PlanarMesh m)
    {
        int bad = 0;
        foreach (var b in m.Bases)
        {
            if (b.Direction == PlanarBasisDirection.Z || !b.IsEdge) continue;
            try { PlanarBasisFunctions.HalfSupports(m, b); }
            catch (ArgumentException) { bad++; }
        }
        return bad;
    }

    private static bool Refused(PlanarMeshReport r)
        => r.AllFindings.Any(f => f.ToString()!.Contains("BST-11", StringComparison.Ordinal));

    /// <summary>
    /// Gate (a): at 4 and 6 across no edge basis throws and the region check refuses nothing. BST-11's F2 overlap was where
    /// the band met a stacked region that PMS-3 had formed first; under BST-12's rule P2 PMS-3 runs on what the band leaves,
    /// so F2 forms no stacked region and the old domain meshes identically (RESOLVED.md §BST-12). The check itself is gated
    /// by tests/Engine.Tests/Mom/Bst11BandRegionCheckTests.cs.
    /// </summary>
    [Fact]
    public void F2WithTheTwoLevelBand_HasNoThrowingBasis_AndNoStackedRegionForTheOldOverlap()
    {
        foreach (int across in new[] { 4, 6 })
        {
            var fixedMesh = Mesh(across, fixesOff: false);
            Assert.Contains(fixedMesh.Mesh.Cells, c => c.IsBand);
            Assert.Equal(0, Throwing(fixedMesh.Mesh));
            Assert.False(Refused(fixedMesh), $"{across} across: a region was refused");
            Assert.Equal(0, fixedMesh.StackedRegionCount);

            var old = Mesh(across, fixesOff: true);
            Assert.Equal(0, Throwing(old.Mesh));
            // The same but for the faces a metal corner beside a removed cell now gets (2026-12-12, behind the same switch).
            Assert.InRange(old.Mesh.Bases.Count, fixedMesh.Mesh.Bases.Count - 8, fixedMesh.Mesh.Bases.Count);
        }
    }
}
