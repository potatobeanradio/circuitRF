// A round turn drawn as a stacked line: the same faceted ring on two levels with a faceted via ring between them, every
// ring a regular polygon about one centre and cut off at angles that are not facet vertices. The band meshes it
// as curved rows on both levels with the post's chords as row lines; before, the block's columns ignored the drawn facets,
// the via ring's chords crossed their faces part-way along, and the solve failed on a triangle with no area.

using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Tests.Mom.Support;
using Xunit;

namespace CircuitRF.Engine.Tests.Mom;

public sealed class RoundStackedTurnBandTests
{
    private const int Sides = 24;
    private static readonly double Facet = 2 * Math.PI / Sides;

    /// <summary>The point at <paramref name="deg"/> on the regular polygon of circumradius <paramref name="r"/> µm whose
    /// vertices are at multiples of the facet angle, on the 1 nm grid.</summary>
    private static Pt OnPolygon(double r, double deg)
    {
        double th = deg * Math.PI / 180;
        double mid = (Math.Floor(th / Facet) + 0.5) * Facet;
        double rho = r * Math.Cos(Facet / 2) / Math.Cos(th - mid);
        return new Pt(Math.Round(rho * Math.Cos(th), 3), Math.Round(rho * Math.Sin(th), 3));
    }

    /// <summary>The ring between <paramref name="ri"/> and <paramref name="ro"/>, from the cut at <paramref name="from"/>
    /// degrees to the cut at <paramref name="to"/>, with every facet vertex between, counter-clockwise.</summary>
    private static PlanarPolygon Ring(double ri, double ro, double from, double to)
    {
        var pts = new List<Pt> { OnPolygon(ro, from) };
        for (int k = 1; k * 360.0 / Sides < to; k++) if (k * 360.0 / Sides > from) pts.Add(OnPolygon(ro, k * 360.0 / Sides));
        pts.Add(OnPolygon(ro, to));
        pts.Add(OnPolygon(ri, to));
        for (int k = Sides; k >= 1; k--) if (k * 360.0 / Sides > from && k * 360.0 / Sides < to) pts.Add(OnPolygon(ri, k * 360.0 / Sides));
        pts.Add(OnPolygon(ri, from));
        return new PlanarPolygon(PcmBandMeshes.Ccw([.. pts]).Select(p => new EmPoint(p.X * 1e-6, p.Y * 1e-6)).ToList());
    }

    private static PlanarMeshReport MeshOfTurn()
    {
        var stack = new LayerStack(Termination.Pec,
            [new MediumLayer(100e-6, new EmMaterial(12.9, 0.0006)), new MediumLayer(1e-6, new EmMaterial(6.8, 0.001))],
            Termination.Air);
        var metal = Ring(55, 69, 8.5, 171.5);
        var m1 = new PlanarConductorLayer("Metal1", [metal], 4.1e7, 1e-6, 100e-6);
        var m2 = new PlanarConductorLayer("Metal2", [metal], 4.1e7, 2e-6, 101e-6);
        var post = new PlanarVia(0, 1, [Ring(56, 68, 10.5, 169.5)], 4.1e7);
        var problem = new PlanarProblem([m1, m2], GroundedSlab.GaAsStarter, 20e9, null, stack, Vias: [post]);
        return SurfaceMesher.Mesh(problem,
            // the product's planar defaults (EmSetup.DefaultPlanarMesh): the band on both levels over the post (BST-13)
            new PlanarMeshSettings { BoundaryCells = PlanarBoundaryCells.Band, LocalGrid = true, Auto = false, EdgeMesh = false,
                                     MinCellsAcrossConductor = 2, RooftopMerging = true, StackedRegions = true,
                                     PostSheet = PlanarPostSheet.Lower,
                                     PostVerticalsPerWavelength = PlanarMeshSettings.DefaultPostVerticalsPerWavelength,
                                     TwoLevelBand = true },
            PlanarEdgeReference.LocalConductorWidth);
    }

    [Fact]
    public void ARoundStackedTurn_IsCurvedRowsOnBothLevels_AndNoRegionFallsBack()
    {
        var rep = MeshOfTurn();

        Assert.Null(PlanarBandMesh.Validate(rep.Mesh));
        Assert.Equal(2, rep.BandLevels.Count(l => l.CurvedRowCells > 0));
        Assert.DoesNotContain(rep.AllFindings, f => f.Text.Contains("could not be triangulated", StringComparison.Ordinal));
    }
}
