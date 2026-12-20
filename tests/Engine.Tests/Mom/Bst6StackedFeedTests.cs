// BST-6 Parts A and B — a calibrated port on a via-stacked feed (docs/briefs/brief-bst-6-stacked-lines-in-todays-model.md).
// One test per claim. The measurements behind them (F1 de-embedded 20-30 GHz against its two-length reference, the
// grounded and pulled-back variants) are tools/PcmBandSpike --bst solve / feed, recorded in src/Engine/Mom/RESOLVED.md §BST-6.

using CircuitRF.Engine.Mom;
using Xunit;

namespace CircuitRF.Engine.Tests.Mom;

public sealed class Bst6StackedFeedTests
{
    private const double Gold = 4.1e7;
    private static EmPoint P(double x, double y) => new(x * 1e-6, y * 1e-6);
    private static PlanarPolygon Rect(double x0, double y0, double x1, double y1) => new([P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1)]);

    private static LayerStack Stack => new(Termination.Pec,
        [new MediumLayer(100e-6, new EmMaterial(12.9, 0.002)), new MediumLayer(6e-6, EmMaterial.Air)], Termination.Air);

    /// <summary>BST-1's F1 shape, short: a 20 µm line on Metal1 at 100 µm and Metal2 at 106 µm, the post from 2 µm in.
    /// <paramref name="m2HalfWidthUm"/> 12 is F1w's 2 µm Metal2 rim either side.</summary>
    private static PlanarProblem Stacked(double lengthUm, double m2HalfWidthUm = 10) =>
        new([new PlanarConductorLayer("Metal1", [Rect(0, -10, lengthUm, 10)], Gold, 3e-6, 100e-6),
             new PlanarConductorLayer("Metal2", [Rect(0, -m2HalfWidthUm, lengthUm, m2HalfWidthUm)], Gold, 3e-6, 106e-6)],
            GroundedSlab.GaAsStarter, 30e9, null, Stack, [new PlanarVia(0, 1, [Rect(2, -8, lengthUm - 2, 8)], Gold)]);

    private static (PlanarMesh Mesh, IReadOnlyList<PlanarPortResolution> Ports) Meshed(PlanarProblem p, double lengthUm)
    {
        var mesh = SurfaceMesher.Mesh(p, new PlanarMeshSettings(Auto: false, CellsPerWavelength: 10, MinCellsAcrossConductor: 2),
                                      PlanarEdgeReference.LocalConductorWidth).Mesh;
        var ports = PlanarPorts.ResolveAll(mesh,
            [new PlanarPort(1, P(0, 0), PlanarPortSide.MinX, 50, 0), new PlanarPort(2, P(lengthUm, 0), PlanarPortSide.MaxX, 50, 0)]);
        return (mesh, ports);
    }

    private static PlanarSolveSettings Product => new(Fill: PlanarFillSettings.Default with { EdgePortReturn = PlanarEdgePortReturn.Ground });

    [Fact]
    public void AStackedFeedWhoseSweepCrossesTheCrossover_IsGroundedThroughout_AndTheNoteNamesThePort()
    {
        var p = Stacked(200);
        var (mesh, ports) = Meshed(p, 200);
        double cross = PlanarCalibration.QuasiStaticCrossoverHz(p.Slab);
        var r = PlanarSolve.Run(p, mesh, ports, [0.95 * cross, 1.05 * cross], Product);

        Assert.Contains(r.Findings, f => f.Text.Contains("Ports 1, 2' feeds are a via-stacked line", StringComparison.Ordinal) &&
                                         f.Text.Contains("ground-referenced at every frequency", StringComparison.Ordinal));
        Assert.DoesNotContain(r.Findings, f => f.Text.StartsWith("Edge ports are ground-referenced below", StringComparison.Ordinal));
    }

    /// <summary>The same 2 µm overhang, when it is only the thickness correction's: Metal2 grown 2 µm per side more than
    /// Metal1 from one drawn width. That is not metal anyone drew, so the clearance scan does not see a breach.</summary>
    [Fact]
    public void AStackedFeedWiderOnlyByItsLevelsGrowth_IsNoBreach()
    {
        var p = Stacked(200, m2HalfWidthUm: 12);
        var (mesh, ports) = Meshed(p, 200);
        PlanarFeedClearance? Scan(double[]? growth) => PlanarPorts.MeasureFeedClearance(
            mesh, ports[0], ports, endRunM: 300e-6, drivenRequiredM: 500e-6, passiveRequiredM: 200e-6,
            slabHeightM: 100e-6, conductors: PlanarConductors.Of(mesh), growthPerSideM: growth);

        Assert.True(Scan(null)!.StackedFeed);
        Assert.False(Scan([1e-6, 3e-6])!.StackedFeed);
    }

    [Fact]
    public void AStackedFeedWhoseOtherLevelIsWiderThanThePort_IsRefusedWithTheStackedFeedSentence()
    {
        var p = Stacked(200, m2HalfWidthUm: 12);
        var (mesh, ports) = Meshed(p, 200);
        var ex = Assert.Throws<PlanarFeedClearanceRefusedException>(() => PlanarSolve.Run(p, mesh, ports, [20e9], Product));

        Assert.All(ex.Breaches, b => Assert.True(b.StackedFeed));
        Assert.Contains("feed is a via-stacked line, and its other level's metal lies outside the port's own width", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Move the feed away from its neighbour", ex.Message, StringComparison.Ordinal);
    }
}
