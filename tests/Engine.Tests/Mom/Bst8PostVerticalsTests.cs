// BST-8 Part B — a solid post keeps its vertical bases where current crosses between its levels
// (docs/briefs/brief-bst-8-stacked-line-unknowns.md). One test per claim. Part A's measurements on F1…F4b and F3's counts
// are tools/PcmBandSpike --bst8, recorded in src/Engine/Mom/RESOLVED.md §BST-8.

using System.Numerics;
using CircuitRF.Engine.Mom;
using NumFlat;
using RfCore;
using Xunit;

namespace CircuitRF.Engine.Tests.Mom;

public sealed class Bst8PostVerticalsTests
{
    private const double Gold = 4.1e7;
    private static EmPoint P(double x, double y) => new(x * 1e-6, y * 1e-6);
    private static PlanarPolygon Rect(double x0, double y0, double x1, double y1) => new([P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1)]);

    /// <summary>The shipped GaAs technology's two levels: Metal1 at 100 µm on 100 µm GaAs, Metal2 at 106 µm.</summary>
    private static LayerStack Stack => new(Termination.Pec,
        [new MediumLayer(100e-6, new EmMaterial(12.9, 0.002)), new MediumLayer(6e-6, EmMaterial.Air)], Termination.Air);

    private static PlanarProblem TwoLevel(IReadOnlyList<PlanarPolygon> m1, IReadOnlyList<PlanarPolygon> m2, IReadOnlyList<PlanarVia> vias) =>
        new([new PlanarConductorLayer("Metal1", m1, Gold, 3e-6, 100e-6), new PlanarConductorLayer("Metal2", m2, Gold, 3e-6, 106e-6)],
            GroundedSlab.GaAsStarter, 30e9, null, Stack, vias);

    /// <summary>BST-1's F1: a 20 µm line on both levels, the post 16 µm wide from 2 µm inside each end.</summary>
    private static PlanarProblem StackedLine(double lengthUm) => TwoLevel(
        [Rect(0, -10, lengthUm, 10)], [Rect(0, -10, lengthUm, 10)],
        [new PlanarVia(0, 1, [Rect(2, -8, lengthUm - 2, 8)], Gold)]);

    /// <summary>F4a's shape: the line stacked for its first half, then on Metal1 alone — a joint at the post's end.</summary>
    private static PlanarProblem StackedThenSingle(double lengthUm) => TwoLevel(
        [Rect(0, -10, lengthUm, 10)], [Rect(0, -10, lengthUm / 2, 10)],
        [new PlanarVia(0, 1, [Rect(2, -8, lengthUm / 2 - 2, 8)], Gold)]);

    /// <summary>The product's planar mesh (EmSetup.DefaultPlanarMesh) with the post verticals as given.</summary>
    private static PlanarMeshSettings Product(int perWavelength) =>
        new PlanarMeshSettings(Auto: false, MinCellsAcrossConductor: 4, BoundaryCells: PlanarBoundaryCells.Band,
                               RooftopMerging: true, StackedRegions: true, LocalGrid: true)
        { PostSheet = PlanarPostSheet.Lower, PostVerticalsPerWavelength = perWavelength };

    private static IReadOnlyList<PlanarPort> EndPorts(double lengthUm) =>
        [new PlanarPort(1, P(0, 0), PlanarPortSide.MinX, 50, 0), new PlanarPort(2, P(lengthUm, 0), PlanarPortSide.MaxX, 50, 0)];

    /// <summary>A mesh's cells and bases, field by field (a band cell's region and an edge basis carry reference-type
    /// parts, so two identical meshes are not Equal as records).</summary>
    private static string Text(PlanarMesh m) =>
        string.Join("\n", m.Cells.Select(c => $"{c.LayerIndex} {c.XMin:R} {c.YMin:R} {c.XMax:R} {c.YMax:R} {c.Film} {c.Stack}")) + "\n" +
        string.Join("\n", m.Bases.Select(b => $"{b.LayerIndex} {b.CellA} {b.CellB} {b.Direction} {b.AttachesToGround} {b.IsWall} " +
                                              $"{b.SegmentLo} {b.SegmentHi} {b.EdgeStart} {b.EdgeEnd}"));

    private static PlanarMeshReport Mesh(PlanarProblem p, int perWavelength, IReadOnlyList<PlanarPort>? ports = null) =>
        SurfaceMesher.Mesh(p, Product(perWavelength), PlanarEdgeReference.LocalConductorWidth, ports: ports);

    [Fact]
    public void ALayoutWithNoMetalToMetalPost_MeshesBitIdentically()
    {
        // A line on Metal1 with a backside ground via under a pad: no via joins two metal levels.
        var p = TwoLevel([Rect(0, -10, 600, 10), Rect(600, -40, 680, 40)], [],
                         [new PlanarVia(PlanarVia.GroundTerminal, 0, [Rect(620, -20, 660, 20)], Gold)]);
        var off = Mesh(p, 0);
        var on  = Mesh(p, 15);

        Assert.False(SurfaceMesher.PostThinningActsOn(p, Product(15)));
        Assert.Equal(Text(off.Mesh), Text(on.Mesh));
        Assert.Equal(0, on.PostVerticalsDropped);
    }

    [Fact]
    public void AStackedLine_KeepsItsPostsEnds_AndOneVerticalEveryLatticeStepBetween()
    {
        var p = StackedLine(1000);
        var full = Mesh(p, 0, EndPorts(1000));
        var thin = Mesh(p, 15, EndPorts(1000));
        double PostX(PlanarMesh m, PlanarBasis b) => 0.5 * (m.Cells[b.CellA].XMin + m.Cells[b.CellA].XMax);
        var allPost  = full.Mesh.Bases.Where(PlanarPostThinning.IsPostVertical).ToList();
        var keptPost = thin.Mesh.Bases.Where(PlanarPostThinning.IsPostVertical).ToList();

        Assert.True(thin.PostVerticalsDropped > 0);
        Assert.Equal(allPost.Count, thin.PostVerticalsKept + thin.PostVerticalsDropped);
        Assert.Equal(full.UnknownCount - thin.PostVerticalsDropped, thin.UnknownCount);
        Assert.Equal(full.Mesh.Cells.Count, thin.Mesh.Cells.Count);

        // Every vertical within the keep distance of either end of the post is still there.
        var kept = keptPost.Select(b => b.CellA).ToHashSet();
        foreach (var b in allPost)
        {
            var c = full.Mesh.Cells[b.CellA];
            bool nearEnd = c.XMin <= 2e-6 + PlanarPostThinning.KeepDistanceM || c.XMax >= 998e-6 - PlanarPostThinning.KeepDistanceM;
            if (nearEnd) Assert.Contains(b.CellA, kept);
        }

        // Between them, no gap along the run is longer than one lattice step and the cell that holds its point.
        double step = thin.GuidedWavelengthM / 15;
        double longest = allPost.Max(b => full.Mesh.Cells[b.CellA].XMax - full.Mesh.Cells[b.CellA].XMin);
        var xs = keptPost.Select(b => PostX(thin.Mesh, b)).Distinct().Order().ToList();
        double gap = xs.Zip(xs.Skip(1), (a, b) => b - a).Max();
        Assert.True(gap <= step + longest, $"largest kept gap {gap * 1e6:F1} µm past λ_g/15 {step * 1e6:F1} µm + {longest * 1e6:F1} µm");
    }

    [Fact]
    public void BesideAStackedRegion_NothingIsDropped()
    {
        // A 3 mm plate on both levels joined across its area (at least 18 cells each way at this mesh): a PMS-3 stacked
        // region, whose rim verticals carry the current between its merged interior and the upper level (Part A:
        // dropping them moved F2's DC by 1.5 %).
        var p = TwoLevel([Rect(0, 0, 3000, 3000)], [Rect(0, 0, 3000, 3000)], [new PlanarVia(0, 1, [Rect(2, 2, 2998, 2998)], Gold)]);
        var thin = Mesh(p, 15);

        Assert.True(thin.StackedRegionCount > 0, "the fixture must be a stacked region or this gates nothing");
        Assert.Contains(thin.Mesh.Bases, PlanarPostThinning.IsPostVertical);
        Assert.Equal(0, thin.PostVerticalsDropped);
    }

    // ── Gate (a): S at 30 GHz, the worst frequency Part A found, within VSWR 1.01 of the full post ──────────────────
    // Each solves the product mesh twice (~1–2 min together), so they are opt-in (circuitrf.benchmark.runsettings).

    [Fact, Trait("Category", "Benchmark")]
    public void GateA_AStraightStackedLine_At30GHz() => GateA(StackedLine(1000), 1000);

    [Fact, Trait("Category", "Benchmark")]
    public void GateA_AStackedLineWithAJoint_At30GHz() => GateA(StackedThenSingle(1000), 1000);

    private static void GateA(PlanarProblem p, double lengthUm)
    {
        var ports = EndPorts(lengthUm);
        var st = PlanarSolveSettings.Default with
        {
            Deembed = false,
            Fill = (PlanarSolveSettings.Default.Fill ?? PlanarFillSettings.Default) with { EdgePortReturn = PlanarEdgePortReturn.Ground },
        };
        Mat<Complex> S(int perWavelength)
        {
            var mesh = Mesh(p, perWavelength, ports).Mesh;
            return PlanarSolve.Run(p, mesh, PlanarPorts.ResolveAll(mesh, ports), [30e9], st).Points[0].S;
        }
        var full = S(0);
        var thin = S(15);
        Assert.True(RfHelpers.VswrFromGamma(full[0, 0], thin[0, 0]) <= 1.01, $"S11 VSWR {RfHelpers.VswrFromGamma(full[0, 0], thin[0, 0]):F4}");
        Assert.True(RfHelpers.VswrFromGamma(full[1, 1], thin[1, 1]) <= 1.01, $"S22 VSWR {RfHelpers.VswrFromGamma(full[1, 1], thin[1, 1]):F4}");
    }
}
