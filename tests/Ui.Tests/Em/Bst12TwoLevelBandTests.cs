// BST-12 Part B — the conforming band on a line drawn on two metal levels joined by a post along its length
// (docs/briefs/brief-bst-12-two-level-band-build.md). One test per claim, on BST-9's fixtures in testdata/bst. Part A's
// measurements, the rotation oracle and F2's convergence are tools/PcmBandSpike --bst9/--bst10/--bst12, recorded in
// src/Engine/Mom/RESOLVED.md §BST-12; the far-field transform's own gates are in tests/Engine.Tests/Mom/Bst12BandVerticalSpectrumTests.cs.

using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Engine.Mom;
using CircuitRF.Ui.Layout.Em;

namespace CircuitRF.Ui.Tests.Em;

/// <summary>The post-outline seam is thread-static, but the BST-11 class shares the fixtures' technology cache; keep the
/// two band classes apart.</summary>
[Collection(Bst11BandSeamCollection.Name)]
public sealed class Bst12TwoLevelBandTests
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

    /// <summary>A BST fixture as the harness loads it: its own .cem, its ports, the ground paths they grow.</summary>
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

    private static PlanarMeshSettings Settings(Fixture f, int across, bool on) => f.Drawn with
    {
        Auto = false, BoundaryCells = PlanarBoundaryCells.Band, MinCellsAcrossConductor = across,
        LocalGrid = true, StackedRegions = true, PostSheet = PlanarPostSheet.Lower,
        PostVerticalsPerWavelength = PlanarMeshSettings.DefaultPostVerticalsPerWavelength, TwoLevelBand = on,
    };

    private static PlanarMeshReport Mesh(string cell, int across = 4, bool on = true, bool outlineIgnored = false)
    {
        var f = Load(cell);
        PlanarBandMesh.PostOutlinesIgnoredForTest = outlineIgnored;
        try { return new PlanarKernel().Mesh(f.Problem, Settings(f, across, on), ports: f.Ports); }
        finally { PlanarBandMesh.PostOutlinesIgnoredForTest = false; }
    }

    /// <summary>A mesh's cells and bases, field by field (a band cell's shape and an edge basis carry reference-type parts,
    /// so two identical meshes are not Equal as records).</summary>
    private static string Text(PlanarMesh m) =>
        string.Join("\n", m.Cells.Select(c => $"{c.LayerIndex} {c.XMin:R} {c.YMin:R} {c.XMax:R} {c.YMax:R} {c.Film} {c.Stack} " +
                                              (c.Shape is { } s ? string.Join(";", s.Ring.Select(p => $"{p.X:R},{p.Y:R}")) : ""))) + "\n" +
        string.Join("\n", m.Bases.Select(b => $"{b.LayerIndex} {b.CellA} {b.CellB} {b.Direction} {b.AttachesToGround} {b.IsWall} " +
                                              $"{b.SegmentLo} {b.SegmentHi} {b.EdgeStart} {b.EdgeEnd}"));

    /// <summary>Band elements on a post's level that lie partly inside a post and partly outside, judged at points 1 % in
    /// from each vertex (BST-4's film test).</summary>
    private static int Straddlers(PlanarProblem p, PlanarMesh m)
    {
        int n = 0;
        foreach (var c in m.Cells)
        {
            if (c.Shape is not { } sh) continue;
            var posts = p.ViaList.Where(v => !v.ToGround && (v.LowerLayerIndex == c.LayerIndex || v.UpperLayerIndex == c.LayerIndex))
                                 .SelectMany(v => v.Polygons).ToList();
            if (posts.Count == 0) continue;
            double cx = sh.Ring.Average(q => q.X), cy = sh.Ring.Average(q => q.Y);
            var at = sh.Ring.Select(q => posts.Any(pp => pp.Contains(q.X + 0.01 * (cx - q.X), q.Y + 0.01 * (cy - q.Y)))).ToList();
            if (at.Any(t => t) && at.Any(t => !t)) n++;
        }
        return n;
    }

    private static double R12(string cell, int across, bool outlineIgnored = false)
    {
        var f = Load(cell);
        var m = Mesh(cell, across, on: true, outlineIgnored).Mesh;
        return -1 / PlanarDcSolve.Solve(f.Problem, m, PlanarPorts.ResolveAll(m, f.Ports), bandAtoms: true).Y[0, 1].Real;
    }

    /// <summary>A 30° line on two levels is banded on both, joined by verticals on band elements, and the mesh validates;
    /// off, the same line is staircased.</summary>
    [Fact]
    public void ALineOnTwoLevels_IsBandedOnBoth_AndJoinedByVerticalsOnBandElements()
    {
        var on = Mesh("R30");
        Assert.Contains(on.Mesh.Cells, c => c.IsBand && c.LayerIndex == 0);
        Assert.Contains(on.Mesh.Cells, c => c.IsBand && c.LayerIndex == 1);
        Assert.Contains(on.Mesh.Bases, b => PlanarBandMesh.IsBandVertical(on.Mesh, b));
        Assert.Null(PlanarBandMesh.Validate(on.Mesh));
        Assert.Contains(on.AllFindings, x => x.Text.StartsWith("Two-level band", StringComparison.Ordinal));

        var off = Mesh("R30", on: false);
        Assert.DoesNotContain(off.Mesh.Cells, c => c.IsBand);
    }

    /// <summary>R-bst12 A.3 — no band element lies partly inside a post, at 30° and at 45°; with the outline ignored, some do.</summary>
    [Fact]
    public void NoBandElement_StraddlesAPostOutline()
    {
        foreach (var cell in new[] { "R30", "R45" })
            Assert.Equal(0, Straddlers(Load(cell).Problem, Mesh(cell).Mesh));
        Assert.True(Straddlers(Load("R30").Problem, Mesh("R30", outlineIgnored: true).Mesh) > 0);
    }

    /// <summary>Gate (c) — a Manhattan stacked line, and a layout with no metal-to-metal post, mesh bit-identically with
    /// the two-level band on.</summary>
    [Fact]
    public void AManhattanStackedLine_AndALayoutWithNoMetalPost_MeshBitIdentically()
    {
        Assert.Equal(Text(Mesh("R0", on: false).Mesh), Text(Mesh("R0", on: true).Mesh));
        // R30's two levels with no post between them
        var f = Load("R30");
        var noPost = f.Problem with { Vias = f.Problem.ViaList.Where(v => v.ToGround).ToList() };
        PlanarMesh M(bool on) => new PlanarKernel().Mesh(noPost, Settings(f, 4, on), ports: f.Ports).Mesh;
        Assert.Contains(M(true).Cells, c => c.IsBand);
        Assert.Equal(Text(M(false)), Text(M(true)));
    }

    /// <summary>R-bst12 A.1, rule P2 — a stacked region forms only on what the band leaves: at 45° the band takes the line
    /// (with PMS-3 first, the run was one stacked region and staircased), and P45's Manhattan plate keeps its region.</summary>
    [Fact]
    public void AStackedRegion_FormsOnlyOnWhatTheBandLeaves()
    {
        var r45 = Mesh("R45");
        Assert.Contains(r45.Mesh.Cells, c => c.IsBand);
        Assert.Equal(0, r45.StackedRegionCount);
        Assert.Equal(0, Mesh("R45", on: false).Mesh.Cells.Count(c => c.IsBand));

        var p45 = Mesh("P45");
        Assert.Contains(p45.Mesh.Cells, c => c.IsBand);
        Assert.True(p45.StackedRegionCount > 0);
    }

    /// <summary>BST-13 A.3 — at 45° the 1 mm and the 0.5 mm line mesh the same form: stacks of rotated rectangles along the
    /// flanks. The 0.5 mm line's flanks are anti-parallel only to 1e-6 after the database grid; taking exactly anti-parallel
    /// edges alone (BST-12's rule) triangulated it.</summary>
    [Fact]
    public void At45Degrees_BothLengths_MeshInStacks()
    {
        static double Area(IReadOnlyList<EmPoint> r)
        {
            double a = 0;
            for (int i = 0; i < r.Count; i++) { var u = r[i]; var v = r[(i + 1) % r.Count]; a += u.X * v.Y - v.X * u.Y; }
            return Math.Abs(a) / 2;
        }
        // the share of the band's area in rotated rectangles (stacks) rather than triangles
        static double Stacked(PlanarMesh m)
        {
            var band = m.Cells.Where(c => c.IsBand).ToList();
            return band.Where(c => c.Shape!.Ring.Count == 4).Sum(c => Area(c.Shape!.Ring)) / band.Sum(c => Area(c.Shape!.Ring));
        }
        double r45 = Stacked(Mesh("R45").Mesh), r45s = Stacked(Mesh("R45_05").Mesh);
        Assert.True(r45 > 0.5 && r45s > 0.5, $"band area in stacks: R45 {r45:P1}, R45_05 {r45s:P1}");
    }

    /// <summary>Gate (c) — the two-level DC at 45° within 1 % of the same line at 0° (each the 1 mm line less the 0.5 mm
    /// one); with the post outline ignored it misses by more, the straddling elements' post sheet.</summary>
    [Fact]
    public void TheTwoLevelDc_At45Degrees_IsWithinOnePercentOfTheLineAt0()
    {
        double r0 = R12("R0", 4) - R12("R0_05", 4);
        double r45 = R12("R45", 4) - R12("R45_05", 4);
        Assert.True(Math.Abs(r45 / r0 - 1) < 0.01, $"{100 * (r45 / r0 - 1):F2} %");
        double loose = R12("R45", 4, outlineIgnored: true) - R12("R45_05", 4, outlineIgnored: true);
        Assert.True(Math.Abs(loose / r0 - 1) > 0.01, $"{100 * (loose / r0 - 1):F2} % with the outline ignored");
    }

    /// <summary>Gate (c) — F2's and F4a's DC at 4 across within 1 % of their own 6-across meshes.</summary>
    [Fact]
    public void F2AndF4aDc_AtFourAcross_IsWithinOnePercentOfSixAcross()
    {
        foreach (var cell in new[] { "F2", "F4a" })
        {
            double r4 = R12(cell, 4), r6 = R12(cell, 6);
            Assert.True(Math.Abs(r4 / r6 - 1) < 0.01, $"{cell}: {100 * (r4 / r6 - 1):F2} %");
        }
    }

    /// <summary>Gate (d) — N on F2 at most 1.5× the staircase's, which was 5,415 before PM-4 joined the feeds' rows.</summary>
    [Fact]
    public void F2_CostsAtMostOneAndAHalfTimesTheStaircase()
    {
        int today = Mesh("F2", on: false).Mesh.Bases.Count;
        int band = Mesh("F2").Mesh.Bases.Count;
        Assert.True(today < 0.7 * 5415, $"the staircase has {today}");
        Assert.True(band <= 1.5 * today, $"N {band} against {today}");
    }

    // ── the .cem key and the provenance hash ──────────────────────────────────────────────────────────────────────

    private static EmSetup Setup(bool on) => new()
    {
        Name = "planar", LayoutRef = "a.clay", AnalysisKind = EmAnalysisKind.Planar,
        PlanarMesh = EmSetup.DefaultPlanarMesh with { TwoLevelBand = on },
    };

    /// <summary>D4 — the .cem omits the key at the product default and writes the other value.</summary>
    [Fact]
    public void TheKey_IsOmittedAtTheProductDefault_AndTheOtherValueIsWritten()
    {
        Assert.False(PlanarMeshSettings.Default.TwoLevelBand);
        bool product = EmSetup.DefaultPlanarMesh.TwoLevelBand;
        Assert.DoesNotContain("TwoLevelBand", EmSetupPersistence.Serialize(Setup(product)), StringComparison.Ordinal);
        string j = EmSetupPersistence.Serialize(Setup(!product));
        Assert.Contains($"\"TwoLevelBand\": {(!product ? "true" : "false")}", j, StringComparison.Ordinal);
        Assert.Equal(!product, EmSetupPersistence.Deserialize(j).PlanarMesh.TwoLevelBand);
    }

    /// <summary>D4 — the mesh hash carries a term only where a metal-to-metal post meets a level with an oblique edge.</summary>
    [Fact]
    public void TheMeshHash_CarriesTheTerm_OnlyWhereAPostMeetsAnObliqueEdge()
    {
        var off = Setup(false).PlanarMesh;
        var on = Setup(true).PlanarMesh;
        var r30 = Load("R30");
        var noPost = r30.Problem with { Vias = r30.Problem.ViaList.Where(v => v.ToGround).ToList() };
        Assert.Equal(EmSnpProvenance.MeshHash(off, Load("R0").Problem, Load("R0").Ports),
                     EmSnpProvenance.MeshHash(on, Load("R0").Problem, Load("R0").Ports));
        Assert.Equal(EmSnpProvenance.MeshHash(off, noPost, r30.Ports), EmSnpProvenance.MeshHash(on, noPost, r30.Ports));
        Assert.NotEqual(EmSnpProvenance.MeshHash(off, Load("R30").Problem, Load("R30").Ports),
                        EmSnpProvenance.MeshHash(on, Load("R30").Problem, Load("R30").Ports));
    }
}
