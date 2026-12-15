using CircuitRF.Design.Schematic;

namespace CircuitRF.Design.Interchange.Abl;

/// <summary>Between the file's plane (inches, y up) and the schematic's (400 units an inch, y down).</summary>
internal static class AblGeometry
{
    /// <summary>Schematic units per inch: a two-pin part is 1 inch long there and 400 units here (R-abl-14).</summary>
    public const double Scale = 400;

    /// <summary>Whole units, so a wire's end and the pin it meets round to one point.</summary>
    public static (double X, double Y) ToSchematic(double x, double y) => (Math.Round(x * Scale), Math.Round(-y * Scale));

    public static (double X, double Y) ToFile(double x, double y) => (x / Scale, -y / Scale);

    /// <summary>A symbol's point where the instance puts it, in the file's plane: scaled, turned, mirrored, moved.</summary>
    public static (double X, double Y) Place(AblInstance at, double x, double y)
    {
        double a = Quarter(at.Angle) * Math.PI / 2;
        int cos = (int)Math.Round(Math.Cos(a)), sin = (int)Math.Round(Math.Sin(a));
        double rx = x * cos - y * sin, ry = x * sin + y * cos;
        if (at.MirrorX) ry = -ry;
        if (at.MirrorY) rx = -rx;
        return (at.X + rx, at.Y + ry);
    }

    /// <summary>The nearest quarter turn, 0 to 3.</summary>
    public static int Quarter(double degrees) => ((int)Math.Round(degrees / 90) % 4 + 4) % 4;

    public static bool IsExact(AblInstance i) =>
        Math.Abs(i.Angle / 90 - Math.Round(i.Angle / 90)) < 1e-6 && Math.Abs(i.XScale - 1) < 1e-6 && Math.Abs(i.YScale - 1) < 1e-6;

    /// <summary>The orientation that turns a symbol here as the instance turns it there.</summary>
    public static (SymbolRotation Rotation, bool Mirror) Orientation(AblInstance at)
    {
        var (ox, oy) = (at.X, at.Y);
        var (ax, ay) = Place(at, 1, 0);
        var (bx, by) = Place(at, 0, -1);
        foreach (bool mirror in new[] { false, true })
            foreach (var rotation in Enum.GetValues<SymbolRotation>())
                if (SchematicGeometry.LocalToWorld(1, 0, 0, 0, rotation, mirror) is var a && Near(a.X, ax - ox) && Near(a.Y, oy - ay)
                    && SchematicGeometry.LocalToWorld(0, 1, 0, 0, rotation, mirror) is var b && Near(b.X, bx - ox) && Near(b.Y, oy - by))
                    return (rotation, mirror);
        throw new System.Diagnostics.UnreachableException();
    }

    /// <summary>The reverse: the angle and the mirror about the x axis that an orientation here is there.</summary>
    public static (double Angle, bool MirrorX) Transform(SymbolRotation rotation, bool mirror)
    {
        foreach (bool mx in new[] { false, true })
            for (int q = 0; q < 4; q++)
                if (Orientation(new AblInstance("", "", "", "", [], [], 0, 0, q * 90, MirrorX: mx)) == (rotation, mirror)) return (q * 90, mx);
        throw new System.Diagnostics.UnreachableException();
    }

    private static bool Near(double a, double b) => Math.Abs(a - b) < 1e-3;
}
