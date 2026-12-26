// The vertical current of an Uncalibrated Port (PlanarPortPost). Without it two ports driven together on a substrate past a
// quarter wavelength read a negative resistance, and a passive line gained.

using System.Numerics;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Tests.Mom.Support;
using Xunit;

namespace CircuitRF.Engine.Tests.Mom;

public sealed class PortPostTests
{
    private const double U = 1e-6;

    private static (double SigmaMax, double CommonOhms, double Picohenries) Solve(double fHz, bool thick)
    {
        var stack = new LayerStack(Termination.Pec,
            [new MediumLayer(750e-6, new EmMaterial(11.9)), new MediumLayer(6e-6, new EmMaterial(4.1))], Termination.Air);
        var p = new PlanarProblem([new PlanarConductorLayer("Top", [PlanarLineFixtures.Rect(-70 * U, -4 * U, 70 * U, 4 * U)],
                                                            3e7, 3e-6, stack.TopZ) { Faces = thick ? new PlanarThickFaces(0, 3e-6) : null }],
                                  new GroundedSlab(750e-6, new EmMaterial(11.9)), 40e9, MediumStack: stack);
        PlanarPort[] ports =
        [
            new(1, new EmPoint(-70 * U, 0), PlanarPortSide.MinX, 50) { Uncalibrated = true },
            new(2, new EmPoint(70 * U, 0), PlanarPortSide.MaxX, 50) { Uncalibrated = true },
        ];
        // the edge mesh is what puts more than one rooftop between the two ports: sharing one, they have no charge to ground
        var mesh = SurfaceMesher.Mesh(p, PlanarMeshSettings.Default with { EdgeCells = 1, MinCellsAcrossConductor = 2 }, ports: ports).Mesh;
        var st = PlanarFillSettings.Default with { ConductorLoss = PlanarConductorLoss.For(p), EdgePortReturn = PlanarEdgePortReturn.Ground };
        Assert.Equal(thick, p.HasThickMetal);
        var context = new PlanarSolveContext(mesh, [.. ports.Select(q => PlanarPorts.Resolve(mesh, q))], st, PlanarLevels.From(p),
                                             p.Slab.HeightM, thick ? PlanarThickProblem.For(p) : null);
        var y = context.SolveAt(PlanarFrequencyKernel.Fit(p, fHz), fHz).Y;
        var s = PlanarExcitation.RawScattering(y, [new Complex(50, 0), new Complex(50, 0)]);
        return (RfCore.RFNetwork.Passivity(s), (1 / (y[0, 0] + y[0, 1] + y[1, 0] + y[1, 1])).Real,
                (-1 / y[1, 0]).Imaginary / (2 * Math.PI * fHz) * 1e12);
    }

    /// <summary>The reference is the full fill of a drawn via under each end with an internal port at its foot: 10.80 ohm at
    /// 32 GHz and 25.28 at 40, both ports together. Without the vertical current they read -20 and -22.</summary>
    [Theory]
    [InlineData(32e9, false, 10.80)]
    [InlineData(40e9, false, 25.28)]
    [InlineData(40e9, true, 25.28)]
    public void PortsOnATallSubstrate_RadiateAsADrawnViaWould_AndTheLineStaysPassive(double fHz, bool thick, double viaOhms)
    {
        var (sigma, common, l) = Solve(fHz, thick);
        Assert.True(sigma <= 1.0, $"sigma_max {sigma:F5}");
        Assert.InRange(common, 0.96 * viaOhms, 1.04 * viaOhms);
        Assert.InRange(l, 60, 130);             // the line's own; with a post's in it, about 1,000
    }
}
