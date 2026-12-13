// BST-15 — the grounded edge port on a band mesh (docs/briefs/brief-bst-15-band-low-frequency.md, RESOLVED.md §BST-15).
// The port's update removes each port rooftop's outer pulse from every row. A band basis whose edge spans part of a grid
// cell's side carries its pulse on a strip of that cell, and the update read it as the whole cell: the difference stayed
// in the system as a charge I/(jω) at the port, a series reactance in 1/ω that grows as the band comes nearer the port.

using System.Numerics;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Tests.Mom.Support;
using NumFlat;
using Xunit;

namespace CircuitRF.Engine.Tests.Mom;

public sealed class Bst15GroundedPortOnBandTests
{
    /// <summary>Im(−1/Y12)/ω from S at 50 Ω, nH.</summary>
    private static double ApparentL(Mat<Complex> s, double f)
    {
        Complex d = (1 + s[0, 0]) * (1 + s[1, 1]) - s[0, 1] * s[1, 0];
        Complex y12 = -2 * s[0, 1] / d / 50;
        return (-1 / y12).Imaginary / (2 * Math.PI * f) * 1e9;
    }

    /// <summary>The band bases whose edge spans only part of a grid cell's side: the band fill puts their pulse on that
    /// strip of the cell rather than on the cell.</summary>
    private static int StripHalfBases(PlanarMesh mesh) => mesh.Bases.Count(b =>
    {
        if (!b.IsEdge || b.Direction == PlanarBasisDirection.Z) return false;
        var ca = mesh.Cells[b.CellA]; var cb = mesh.Cells[b.CellB];
        if (ca.IsBand == cb.IsBand) return false;
        var grid = ca.IsBand ? cb : ca;
        var e0 = b.EdgeStart!.Value; var e1 = b.EdgeEnd!.Value;
        double dx = Math.Abs(e1.X - e0.X), dy = Math.Abs(e1.Y - e0.Y);
        return Math.Sqrt(dx * dx + dy * dy) < (dx < dy ? grid.Height : grid.Width) * (1 - 1e-6);
    });

    [Fact]
    public void ARoundTurnBesideItsRawPorts_ReadsOneInductanceAtHalfAnd1GHz()
    {
        // The turn on one level with 10 µm feeds, five cells across: its band is within a few cells of both grounded
        // ports, and two of its bases have a half on a strip of a grid cell.
        var (problem, ports) = RoundStackedTurnFixture.Build(gapUm: 0.2, twoLevel: false, feedUm: 10);
        var mesh = SurfaceMesher.Mesh(problem, RoundStackedTurnFixture.Settings(band: true) with { MinCellsAcrossConductor = 5 },
                                      PlanarEdgeReference.LocalConductorWidth, ports: ports).Mesh;
        Assert.True(StripHalfBases(mesh) > 0, "The fixture no longer has a band basis on a strip of a grid cell, so it tests nothing.");

        var run = PlanarSolve.Run(problem, mesh, PlanarPorts.ResolveAll(mesh, ports), [0.5e9, 1e9], RoundStackedTurnFixture.Raw);
        double lHalf = ApparentL(run.Points[0].S, 0.5e9), l1 = ApparentL(run.Points[1].S, 1e9);

        // A 1/f² term in L is four times larger at 0.5 GHz than at 1 GHz. With the update formed from whole cells the two
        // read 0.179 and 0.142 nH; with the band rows' own halves, 0.1286 and 0.1283 nH.
        Assert.InRange(lHalf / l1, 0.98, 1.02);
    }
}
