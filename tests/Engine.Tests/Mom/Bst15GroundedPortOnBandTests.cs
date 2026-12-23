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

    [Fact]
    public void ARoundTurnBesideItsRawPorts_ReadsOneInductanceAtHalfAnd1GHz()
    {
        // The turn on one level with 10 µm feeds, five cells across: its band is within a few cells of both grounded
        // ports, and touches the grid between them.
        var (problem, ports) = RoundStackedTurnFixture.Build(gapUm: 0.2, twoLevel: false, feedUm: 10);
        var mesh = SurfaceMesher.Mesh(problem, RoundStackedTurnFixture.Settings(band: true) with { MinCellsAcrossConductor = 5 },
                                      PlanarEdgeReference.LocalConductorWidth, ports: ports).Mesh;
        Assert.Contains(mesh.Bases, b => b.IsEdge && b.Direction != PlanarBasisDirection.Z && mesh.Cells[b.CellA].IsBand != mesh.Cells[b.CellB].IsBand);

        var run = PlanarSolve.Run(problem, mesh, PlanarPorts.ResolveAll(mesh, ports), [0.5e9, 1e9], RoundStackedTurnFixture.Raw);
        double lHalf = ApparentL(run.Points[0].S, 0.5e9), l1 = ApparentL(run.Points[1].S, 1e9);

        // A 1/f² term in L is four times larger at 0.5 GHz than at 1 GHz. With the update formed from whole cells the two
        // read 0.179 and 0.142 nH; with the band rows' own halves, 0.1286 and 0.1283 nH.
        Assert.InRange(lHalf / l1, 0.98, 1.02);
    }
}
