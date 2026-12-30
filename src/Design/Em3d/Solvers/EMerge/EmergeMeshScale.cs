// An EMerge mesh sized from the wavelength alone can be coarser than the part: the conductor edge size is a fraction of the
// smallest material's largest element, so on a part a few hundred µm across the elements are as wide as the part and the
// answer is meaningless. Said before the run, with the edge refinement that resolves the narrowest port line.

using System.Globalization;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Engine.Em3d;

namespace CircuitRF.Design.Em3d;

/// <summary>Whether an EMerge run's conductor elements are wider than the lines its ports feed.</summary>
public static class EmergeMeshScale
{
    /// <summary>Elements the suggested edge refinement puts across the narrowest port line.</summary>
    public const int CellsAcrossLine = 2;

    /// <summary>How much wider than the line an element may be before the warning: one element across, of second order,
    /// still carries a line (the 3D Eigenmode example's driven setups, 8 % wider, agree with Palace).</summary>
    public const double WiderThanLine = 1.5;

    /// <summary>The same where the answer is extrapolated from two meshes: 0.40 and 0.25 mm on 0.15 mm pads and 0.2 mm lines agreed with a mesh of 0.1 mm.</summary>
    public const double WiderThanLineOnTwoMeshes = 2;

    /// <summary>One warning when EMerge runs this setup with no mesh refinement of its own and its conductor elements are
    /// half as wide again as the narrowest port's line; none otherwise.</summary>
    /// <param name="components">The ports built for the setup's component ports: the gap between a part's pads is no line.</param>
    public static IReadOnlyList<string> ForRun(Em3dProblem problem, EmSetup setup, ThreeD.C3dComponentPortBuild? components = null)
    {
        if (!setup.Solver3D.Runs(EmergeSolver.Id) || setup.IsThermal || problem.Ports.Count == 0) return [];
        var settings = EmergeSettings.Resolve(setup.Emerge);
        if (settings.AdaptiveMesh > 0) return [];
        double edge = EmergeScriptWriter.EdgeSizeM(problem, settings);
        // a part's gap and a die's bond pad feed no line: the elements there are held by the pad's own outline
        var parts = (components?.Ports ?? []).Select(c => c.Port?.Number).OfType<int>().ToHashSet();
        var metal = problem.Solids.ToLookup(s => s.Name, StringComparer.Ordinal);
        bool Pad(Em3dPort p) => metal[p.PositiveObject].FirstOrDefault() is { } on && Em3dProblem.Bounds(on.Primitive) is var b && Math.Max(b.X1 - b.X0, b.Y1 - b.Y0) < WiderThanLine * edge;
        var lines = problem.Ports.Where(p => !parts.Contains(p.Number) || p.Min.Z != p.Max.Z)
                                 .Select(p => (Port: p, Width: LineWidthM(p))).Where(x => x.Width > 0 && !Pad(x.Port)).ToList();
        if (lines.Count == 0) return [];
        var (port, width) = lines.MinBy(x => x.Width);
        // two meshes take off the part of the error that is in proportion to the element
        if (edge <= (settings.MeshExtrapolation > 1 ? WiderThanLineOnTwoMeshes : WiderThanLine) * width) return [];
        double want = settings.EdgeRefinement * width / CellsAcrossLine / edge;
        return [$"EMerge's elements at the conductors are {Um(edge)} µm, wider than port {port.Number}'s {Um(width)} µm line, so " +
                "the line is not resolved across its width and the answer cannot be trusted. Set EMerge's Edge refinement to " +
                $"{want.ToString("G2", CultureInfo.InvariantCulture)} or less ({CellsAcrossLine} elements across that line). A " +
                "finer mesh takes more memory; first-order elements take less."];
    }

    /// <summary>The width of the line a port feeds: a wall port's own, an upright sheet's horizontal side, a flat sheet's
    /// smaller side. Zero where it cannot be told (a quad or a ring port).</summary>
    internal static double LineWidthM(Em3dPort p)
    {
        if (p.Wall is { } wall) return wall.WidthM;
        if (p.Kind == Em3dPortKind.Wave) return 0;
        if (p.Quad is not null || p.Annulus is not null) return 0;
        double dx = Math.Abs(p.Max.X - p.Min.X), dy = Math.Abs(p.Max.Y - p.Min.Y);
        return dx <= 0 ? dy : dy <= 0 ? dx : Math.Min(dx, dy);
    }

    private static string Um(double m) => (m * 1e6).ToString("G3", CultureInfo.InvariantCulture);
}
