// BST-6 Part C — a solid post's own metal conducts sideways (docs/briefs/brief-bst-6-stacked-lines-in-todays-model.md).
// One test per claim. The placement measurements and the RF change are tools/PcmBandSpike --bst dc / solve, recorded in
// src/Engine/Mom/RESOLVED.md §BST-6.

using CircuitRF.Engine.Mom;
using Xunit;

namespace CircuitRF.Engine.Tests.Mom;

public sealed class Bst6PostSheetTests
{
    private const double Gold = 4.1e7;
    private static EmPoint P(double x, double y) => new(x * 1e-6, y * 1e-6);
    private static PlanarPolygon Rect(double x0, double y0, double x1, double y1) => new([P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1)]);

    /// <summary>The shipped GaAs technology's two levels as the extractor hands them over: Metal1's sheet at 100 µm on
    /// 100 µm GaAs, Metal2's at 106 µm, both 3 µm thick, so the post between them is 3 µm of gold.</summary>
    private static LayerStack Stack => new(Termination.Pec,
        [new MediumLayer(100e-6, new EmMaterial(12.9, 0.002)), new MediumLayer(6e-6, EmMaterial.Air)], Termination.Air);

    private static PlanarProblem TwoLevel(IReadOnlyList<PlanarPolygon> m1, IReadOnlyList<PlanarPolygon> m2, IReadOnlyList<PlanarVia> vias) =>
        new([new PlanarConductorLayer("Metal1", m1, Gold, 3e-6, 100e-6), new PlanarConductorLayer("Metal2", m2, Gold, 3e-6, 106e-6)],
            GroundedSlab.GaAsStarter, 30e9, null, Stack, vias);

    /// <summary>BST-1's F1: a 20 µm line on both levels, the post 16 µm wide from 2 µm inside each end.</summary>
    private static PlanarProblem StackedLine(double lengthUm) => TwoLevel(
        [Rect(0, -10, lengthUm, 10)], [Rect(0, -10, lengthUm, 10)],
        [new PlanarVia(0, 1, [Rect(2, -8, lengthUm - 2, 8)], Gold)]);

    private static PlanarMeshSettings Mesh(PlanarBoundaryCells bc, PlanarPostSheet post) =>
        new PlanarMeshSettings(Auto: false, CellsPerWavelength: 20, MinCellsAcrossConductor: 4) { BoundaryCells = bc, PostSheet = post };

    [Fact]
    public void ASolidPostsFootprintCells_CarryItsSheet_AndAGroundViasAndAWallsDoNot()
    {
        // A long solid post, a 10 µm post that the band makes a WALL, and a backside via under a Metal1 pad.
        var p = TwoLevel(
            [Rect(0, -10, 400, 10), Rect(500, -50, 630, 50), Rect(700, -20, 740, 20)],
            [Rect(0, -10, 400, 10), Rect(700, -20, 740, 20)],
            [new PlanarVia(0, 1, [Rect(2, -8, 398, 8)], Gold),
             new PlanarVia(0, 1, [Rect(715, -5, 725, 5)], Gold),
             new PlanarVia(PlanarVia.GroundTerminal, 0, [Rect(550, -30, 610, 30)], Gold)]);

        foreach (var bc in new[] { PlanarBoundaryCells.Staircase, PlanarBoundaryCells.Band })
        {
            var mesh = SurfaceMesher.Mesh(p, Mesh(bc, PlanarPostSheet.Lower), PlanarEdgeReference.LocalConductorWidth).Mesh;
            bool Carries(int cell) => mesh.Cells[cell].Stack >= 0 && mesh.Stacks[mesh.Cells[cell].Stack].HasPostSheet;

            var solid = mesh.Bases.Where(b => b.Direction == PlanarBasisDirection.Z && !b.IsWall && !b.AttachesToGround).ToList();
            Assert.NotEmpty(solid);
            Assert.All(solid, b =>
            {
                Assert.True(Carries(b.CellA), $"{bc}: the post's lower foot carries no sheet");
                var st = mesh.Stacks[mesh.Cells[b.CellA].Stack];
                Assert.Equal(Gold * 3e-6, st.PostSigmaSm * st.PostThicknessM, 1e-6);
                Assert.False(Carries(b.CellB), $"{bc}: Lower puts nothing on the upper foot");
            });

            var ground = mesh.Bases.Where(b => b.AttachesToGround && !b.IsWall).ToList();
            var walls  = mesh.Bases.Where(b => b.IsWall).ToList();
            if (bc == PlanarBoundaryCells.Staircase) Assert.NotEmpty(ground); else Assert.NotEmpty(walls);
            Assert.All(ground, b => Assert.False(Carries(b.CellA), $"{bc}: a ground via's foot carries a post sheet"));
            Assert.All(walls,  b => Assert.False(Carries(b.CellA) || Carries(b.CellB), $"{bc}: a wall's foot carries a post sheet"));
            // Nothing beyond a solid post's footprint takes it: the long post's, and the short one's only where it is
            // solid (on the staircase; on the band it is a wall).
            Assert.All(Enumerable.Range(0, mesh.Cells.Count).Where(Carries), c =>
            {
                double x = mesh.Cells[c].CentroidX * 1e6;
                Assert.True(x is > 2 and < 398 || bc == PlanarBoundaryCells.Staircase && x is > 715 and < 725,
                            $"{bc}: a cell at x = {x:F1} µm carries a post sheet");
            });
        }
    }

    [Fact]
    public void TheDcResistancePerMillimetre_OfAStackedLine_IsTheAnalyticValue()
    {
        // Two sheets of 3 µm gold, 20 µm wide, and the 16 µm × 3 µm post between them: 145.18 mΩ/mm in parallel. The
        // difference of two lengths takes out both ends. Lower is the product's placement (EmSetup.DefaultPlanarMesh).
        double analytic = 1e-3 / (Gold * 3e-6 * (20e-6 + 20e-6 + 16e-6));
        double R(double lengthUm)
        {
            var p = StackedLine(lengthUm);
            var mesh = SurfaceMesher.Mesh(p, Mesh(PlanarBoundaryCells.Staircase, PlanarPostSheet.Lower), PlanarEdgeReference.LocalConductorWidth).Mesh;
            var ports = PlanarPorts.ResolveAll(mesh,
                [new PlanarPort(1, P(0, 0), PlanarPortSide.MinX, 50, 0), new PlanarPort(2, P(lengthUm, 0), PlanarPortSide.MaxX, 50, 0)]);
            return -1 / PlanarDcSolve.Solve(p, mesh, ports).Y[0, 1].Real;
        }
        double perMm = (R(1000) - R(500)) / 0.5;
        Assert.InRange(perMm / analytic, 0.99, 1.01);
    }

    [Fact]
    public void PostSheetNone_ReturnsTheMeshItself()
    {
        var p = StackedLine(300);
        var mesh = SurfaceMesher.Mesh(p, Mesh(PlanarBoundaryCells.Staircase, PlanarPostSheet.None), PlanarEdgeReference.LocalConductorWidth).Mesh;
        var (same, n) = PlanarPostSheets.Apply(mesh, p, PlanarPostSheet.None);
        Assert.Same(mesh, same);
        Assert.Equal(0, n);
        Assert.DoesNotContain(mesh.Stacks, s => s.HasPostSheet);
    }
}
