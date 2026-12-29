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

    /// <summary>One warning when EMerge runs this setup with no mesh refinement of its own and its conductor elements are
    /// half as wide again as the narrowest port's line; none otherwise.</summary>
    public static IReadOnlyList<string> ForRun(Em3dProblem problem, EmSetup setup)
    {
        if (!setup.Solver3D.Runs(EmergeSolver.Id) || setup.IsThermal || problem.Ports.Count == 0) return [];
        var settings = EmergeSettings.Resolve(setup.Emerge);
        if (settings.AdaptiveMesh > 0) return [];
        double edge = EmergeScriptWriter.EdgeSizeM(problem, settings);
        // a part's gap and a die's bond pad feed no line: the elements there are held by the pad's own outline
        var parts = setup.ComponentPorts.Select(c => c.Refdes).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var metal = problem.Solids.ToLookup(s => s.Name, StringComparer.Ordinal);
        bool Pad(Em3dPort p) => metal[p.PositiveObject].FirstOrDefault() is { } on && Em3dProblem.Bounds(on.Primitive) is var b && Math.Max(b.X1 - b.X0, b.Y1 - b.Y0) < WiderThanLine * edge;
        var lines = problem.Ports.Where(p => !(parts.Contains("*") || parts.Contains(p.Name.Split('.')[0])) || p.Min.Z != p.Max.Z)
                                 .Select(p => (Port: p, Width: LineWidthM(p))).Where(x => x.Width > 0 && !Pad(x.Port)).ToList();
        if (lines.Count == 0) return [];
        var (port, width) = lines.MinBy(x => x.Width);
        if (edge <= WiderThanLine * width) return [];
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
