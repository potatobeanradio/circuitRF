// The wall block is filled in parallel over its ENTRIES, not its rows: a board has only a few wall rows, and the row loop
// runs serially below its cutoff. Each (w, j) is written once, so the parallel fill must equal the serial one bit for bit.

using System.Numerics;
using CircuitRF.Engine.Mom;
using Xunit;

namespace CircuitRF.Engine.Tests.Mom;

public class WallBlockParallelTests
{
    private static EmPoint Mm(double x, double y) => new(x * 1e-3, y * 1e-3);
    private static PlanarPolygon Rect(double x0, double y0, double x1, double y1) =>
        new([Mm(x0, y0), Mm(x1, y0), Mm(x1, y1), Mm(x0, y1)]);

    /// <summary>A ground pin's wall through 1.575 mm of εᵣ 4.4 at 5 GHz, Band: the whole matrix on the general kernel.</summary>
    private static (BlockLowerMatrix Z, int Walls) Fill(PlanarFillSettings st)
    {
        double f = 5e9, h = 1.575e-3;
        var p = new PlanarProblem([new PlanarConductorLayer("M", [Rect(0, 0, 4, 4)], 5.8e7, 1e-6, h)],
                                  new GroundedSlab(h, new EmMaterial(4.4, 0)), f,
                                  Vias: [new PlanarVia(PlanarVia.GroundTerminal, 0, [Rect(1.7, 1.7, 2.3, 2.3)], 5.8e7)]);
        var mesh = SurfaceMesher.Mesh(p, new PlanarMeshSettings(Auto: false, CellsPerWavelength: 10, MinCellsAcrossConductor: 4)
                                         { BoundaryCells = PlanarBoundaryCells.Band }, PlanarEdgeReference.LocalConductorWidth).Mesh;
        var cores = PlanarBandFill.BuildCores(mesh, st);
        var set = PlanarFrequencyKernel.Fit(p, f).Set!.For(cores.GridCores);
        var z = PlanarBandFill.FillMultiLevelLower(cores, set, PlanarLevels.From(p), 2 * Math.PI * f);
        return (z, mesh.Bases.Count(b => b.IsWall));
    }

    [Fact]
    public void TheParallelWallBlock_IsTheSerialOne_BitForBit()
    {
        var (serial, walls) = Fill(PlanarFillSettings.Default with { Parallel = false });
        var (parallel, _) = Fill(PlanarFillSettings.Default with { MaxDegreeOfParallelism = 4 });
        Assert.InRange(walls, 1, 8);                       // at or below the row loop's serial cutoff: only entries spread it
        for (int j = 0; j < serial.Size; j++)
        {
            var a = serial.Column(j); var b = parallel.Column(j);
            for (int i = 0; i < a.Length; i++)
            {
                Assert.Equal(a[i].Real, b[i].Real);
                Assert.Equal(a[i].Imaginary, b[i].Imaginary);
            }
        }
    }
}
