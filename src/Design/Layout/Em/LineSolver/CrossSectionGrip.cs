namespace CircuitRF.Design.Layout.Em.LineSolver;

/// <summary>What a grip is: a side of some metal, a level across the board, a whole piece of metal, a round face, or a
/// round pin, which goes any way from the middle of the drawing.</summary>
public enum CrossSectionGripShape { Edge, Level, Body, Round, Pin }

/// <summary>
/// Something on the drawing that can be dragged, and the dimensions that follow it, named by their boxes' keys. A dimension changes by its gain
/// times the distance dragged: a strip on the middle of the drawing grows on both sides, so its edge has a gain of 2.
/// </summary>
/// <param name="Across">The dimension a drag along x changes, or along the radius for a round face; null for none.</param>
/// <param name="Up">The one a drag along y changes; null for none.</param>
/// <param name="X0">Where it lies, in metres: from here to <paramref name="X1"/>, infinite for a level across the whole board. A round face is centred on it.</param>
public sealed record CrossSectionGrip(CrossSectionGripShape Shape, string? Across, double AcrossGain, string? Up, double UpGain,
    double X0, double X1, double Y0, double Y1, double Radius = 0)
{
    /// <summary>For a whole strip, which of the section's signal conductors it is; −1 for the rest.</summary>
    public int Strip { get; init; } = -1;

    /// <summary>For the level one strip stands on, that strip, which goes up and down with it past any other; −1 for the rest.</summary>
    public int Carries { get; init; } = -1;

    /// <summary>The strip <see cref="Across"/> is measured from, which stays where it is as this one goes past it; −1 for none.</summary>
    public int Against { get; init; } = -1;

    public static CrossSectionGrip Edge(string key, double gain, double x, double y0, double y1) => new(CrossSectionGripShape.Edge, key, gain, null, 0, x, x, y0, y1);

    public static CrossSectionGrip Level(string key, double gain, double y, double x0 = double.NegativeInfinity, double x1 = double.PositiveInfinity) =>
        new(CrossSectionGripShape.Level, null, 0, key, gain, x0, x1, y, y);

    public static CrossSectionGrip Round(string key, double x, double y, double radius) => new(CrossSectionGripShape.Round, key, 2, null, 0, x, x, y, y, radius);
}
