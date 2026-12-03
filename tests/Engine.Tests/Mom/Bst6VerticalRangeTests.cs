// BST-6 Part D — G_A^zz's validated range on a via-stacked line (docs/briefs/brief-bst-6-stacked-lines-in-todays-model.md).
// One test per claim. The measured table behind Dcim.ValidatedRhoOverLambdaShortPost is in Dcim.cs's comment and
// src/Engine/Mom/RESOLVED.md §BST-6; it is tools/PcmBandSpike --bst gzz / gzzh.

using CircuitRF.Engine.Mom;
using Xunit;

namespace CircuitRF.Engine.Tests.Mom;

public sealed class Bst6VerticalRangeTests
{
    private const double Gold = 4.1e7;
    private static EmPoint P(double x, double y) => new(x * 1e-6, y * 1e-6);
    private static PlanarPolygon Rect(double x0, double y0, double x1, double y1) => new([P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1)]);

    private static LayerStack Stack => new(Termination.Pec,
        [new MediumLayer(100e-6, new EmMaterial(12.9, 0.002)), new MediumLayer(6e-6, EmMaterial.Air)], Termination.Air);

    /// <summary>BST-1's F1_2mm: a 2 mm line on Metal1 (100 µm) and Metal2 (106 µm), the post 2 µm in from every edge;
    /// optionally a backside via under a Metal1 pad <paramref name="groundViaAtUm"/> along.</summary>
    private static PlanarProblem StackedLine(double lengthUm, double? groundViaAtUm = null)
    {
        var m1 = new List<PlanarPolygon> { Rect(0, -10, lengthUm, 10) };
        var vias = new List<PlanarVia> { new(0, 1, [Rect(2, -8, lengthUm - 2, 8)], Gold) };
        if (groundViaAtUm is { } g)
        {
            m1.Add(Rect(g - 60, 200, g + 60, 320));
            vias.Add(new PlanarVia(PlanarVia.GroundTerminal, 0, [Rect(g - 30, 230, g + 30, 290)], Gold));
        }
        return new([new PlanarConductorLayer("Metal1", m1, Gold, 3e-6, 100e-6),
                    new PlanarConductorLayer("Metal2", [Rect(0, -10, lengthUm, 10)], Gold, 3e-6, 106e-6)],
                   GroundedSlab.GaAsStarter, 30e9, null, Stack, vias);
    }

    private static PlanarMesh Mesh(PlanarProblem p) =>
        SurfaceMesher.Mesh(p, new PlanarMeshSettings(Auto: false, CellsPerWavelength: 10, MinCellsAcrossConductor: 2),
                           PlanarEdgeReference.LocalConductorWidth).Mesh;

    [Fact]
    public void ShortPostsHighAboveTheGround_TakeTheMeasuredHalfWavelength_AndATallViaKeepsATenth()
    {
        Assert.Equal(Dcim.ValidatedRhoOverLambdaShortPost, Dcim.ValidatedRhoOverLambdaForBand(100e-6, 106e-6));
        Assert.Equal(Dcim.ValidatedRhoOverLambdaAtHeights, Dcim.ValidatedRhoOverLambdaForBand(60e-6, 100e-6));
        Assert.Equal(Dcim.ValidatedRhoOverLambdaAtHeights, Dcim.ValidatedRhoOverLambdaForBand(0, 100e-6));
    }

    [Fact]
    public void A2mmStackedLineAt30GHz_IsInsideTheShortPostRange_AndTheNoteSaysWhichLimitWasAsked()
    {
        var p = StackedLine(2000);
        var mesh = Mesh(p);
        Assert.False(PlanarSolve.VerticalExtent(mesh) / (EmConstants.C0 / 30e9) <= Dcim.ValidatedRhoOverLambdaAtHeights,
                     "the fixture must be one the old limit refused");

        var (verdict, notes) = PlanarSolve.VerticalRangeVerdict(p, mesh, 30e9);
        Assert.True(verdict.Ok, verdict.Reason);
        Assert.Contains(notes, n => n.Text.Contains("checked over the post footprints", StringComparison.Ordinal) &&
                                    n.Text.Contains($"the {Dcim.ValidatedRhoOverLambdaShortPost} measured for short posts", StringComparison.Ordinal));
    }

    [Fact]
    public void AGroundViaFarFromThePosts_KeepsTheTenth_AndTheRefusalNamesTheVias()
    {
        var p = StackedLine(2000, groundViaAtUm: 1900);
        var (verdict, _) = PlanarSolve.VerticalRangeVerdict(p, Mesh(p), 30e9);
        Assert.False(verdict.Ok);
        Assert.Contains("between VIAS", verdict.Reason!, StringComparison.Ordinal);
        Assert.Contains($"validated to ρ/λ ≤ {Dcim.ValidatedRhoOverLambdaAtHeights}", verdict.Reason!, StringComparison.Ordinal);
    }

    [Fact]
    public void AStackedLinePastTheHalfWavelength_IsRefusedNamingThePostsAndTheStackedRun()
    {
        var p = StackedLine(6000);
        var (verdict, _) = PlanarSolve.VerticalRangeVerdict(p, Mesh(p), 30e9);
        Assert.False(verdict.Ok);
        Assert.Contains("These are posts joining metal levels", verdict.Reason!, StringComparison.Ordinal);
        Assert.Contains("length of the stacked run", verdict.Reason!, StringComparison.Ordinal);
        Assert.Contains($"validated to ρ/λ ≤ {Dcim.ValidatedRhoOverLambdaShortPost}", verdict.Reason!, StringComparison.Ordinal);
    }
}
