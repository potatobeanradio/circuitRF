// brief-em3d-74 R-em3d74-6 — how big a thermal run will be, before Gmsh runs: the elements the sizing rules ask for, the
// unknowns they make, the solver that count selects, and the memory it will take. An ESTIMATE, and it says so: each solid
// is its bounding box at its own element size; each heat source adds the graded shell its Threshold field refines
// (a hemisphere); each mesh region its box at its size. The memory figures are brief 72 Q5's measurements on S5
// (CSparse's Cholesky factor ≈ 401 MB at 89,761 unknowns, growing as n^1.44; CG + AMG's peak ≈ 2.8 kB per unknown).

using CircuitRF.Design.Em3d;
using CircuitRF.Engine.Em3d;
using CircuitRF.Thermal;

namespace CircuitRF.Design.Thermal;

/// <summary>A thermal run's size, estimated.</summary>
public sealed record ThermalSizeEstimate(long Elements, long Unknowns, ThermalSolverKind Solver, long MemoryBytes)
{
    /// <summary>The volume of a regular tetrahedron of edge 1: an element's volume at a size.</summary>
    private const double TetVolume = 0.11785113019775793;

    /// <summary>P2 nodes per tetrahedron on the graded meshes brief 72 made (1.5), and P1's (1/5.5).</summary>
    private const double P2NodesPerTet = 1.5, P1NodesPerTet = 1 / 5.5;

    public static ThermalSizeEstimate Of(GmshThermalInput input, ThermalSolveOptions? options = null)
    {
        options ??= new ThermalSolveOptions();
        var z = input.Sizing;
        double sizeMax = z.Scale * GmshGeoWriter.ThermalMaxElementM(input);
        double elements = 0, background = sizeMax;
        // an effective block outranks what it reaches into: a solid it covers in part is meshed only outside it, and counting the
        // solid's whole box at its own (fine) size put a board's laminate, cut to an edge strip, at 11 million tetrahedra
        var blocks = input.Solids.Where(s => ThermalEffectiveBlocks.IsEffectiveMaterial(s.Material)).Select(s => Em3dProblem.Bounds(s.Primitive)).ToList();
        foreach (var s in input.Solids)
        {
            var b = Em3dProblem.Bounds(s.Primitive);
            double h = z.Scale * GmshGeoWriter.ThermalSolidSizeM(input, s);
            double volume = Volume(b);
            if (!ThermalEffectiveBlocks.IsEffectiveMaterial(s.Material))
                foreach (var k in blocks) volume -= Volume((Math.Max(b.X0, k.X0), Math.Max(b.Y0, k.Y0), Math.Max(b.Z0, k.Z0),
                                                            Math.Min(b.X1, k.X1), Math.Min(b.Y1, k.Y1), Math.Min(b.Z1, k.Z1)));
            elements += Math.Max(0, volume) / (TetVolume * h * h * h);
            background = Math.Min(background, h);
        }
        foreach (var sh in input.Sheets)
        {
            double near = z.Scale * GmshGeoWriter.ThermalSourceSizeM(input, sh.Sheet);
            double far = near + (sizeMax - near) / (z.Grading - 1);
            const int steps = 200;
            for (int k = 0; k < steps; k++)
            {
                double r = far * (k + 0.5) / steps, dr = far / steps;
                double h = r <= near ? near : near + (sizeMax - near) * (r - near) / (far - near);
                if (h >= background) continue;
                double shell = 2 * Math.PI * r * r * dr;
                elements += shell / (TetVolume * h * h * h) - shell / (TetVolume * background * background * background);
            }
        }
        foreach (var region in input.MeshRegions)
        {
            double h = Math.Min(region.SizeM * z.Scale, background);
            double v = (region.Max.X - region.Min.X) * (region.Max.Y - region.Min.Y) * (region.Max.Z - region.Min.Z);
            elements += v / (TetVolume * h * h * h) - v / (TetVolume * background * background * background);
        }
        long tets = (long)Math.Ceiling(Math.Max(elements, input.Solids.Count));
        long unknowns = (long)Math.Ceiling(tets * (z.Order == 2 ? P2NodesPerTet : P1NodesPerTet));
        return Of(tets, unknowns, options);
    }

    private static double Volume((double X0, double Y0, double Z0, double X1, double Y1, double Z1) b)
        => Math.Max(0, b.X1 - b.X0) * Math.Max(0, b.Y1 - b.Y0) * Math.Max(0, b.Z1 - b.Z0);

    /// <summary>
    /// When the solve needs more memory than this machine has, the sentence that says so, with what makes it fit; null when it
    /// fits. Said before the run: a whole board's estimate was 119 GB on a 16 GB machine, and the run spent a quarter of an hour
    /// building geometry before it could fail.
    /// </summary>
    public string? MemoryWarning(long? physicalBytes = null)
    {
        long have = physicalBytes ?? GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        if (have <= 0 || MemoryBytes <= have) return null;
        return $"That is more than this machine's {have / 1073741824.0:F0} GB: the run will not fit. An effective block over a via field, " +
               "or fewer elements (Through thickness, Across a source), is what makes it smaller.";
    }

    /// <summary>brief-dfr36-1 R-dfr36-1-2 — the solver and the memory for a known count, which a mesh on disk gives exactly.</summary>
    public static ThermalSizeEstimate Of(long elements, long unknowns, ThermalSolveOptions options)
    {
        var solver = options.Solver != ThermalSolverKind.Auto ? options.Solver
                   : unknowns < options.DirectBelow ? ThermalSolverKind.Direct : ThermalSolverKind.Iterative;
        long bytes = solver == ThermalSolverKind.Direct
            ? (long)(401e6 * Math.Pow(unknowns / 89761.0, 1.44))
            : (long)(2.8e3 * unknowns);
        return new ThermalSizeEstimate(elements, unknowns, solver, bytes);
    }
}
