// A wave or wall port's de-embedding distance, drawn while the port is selected: an arrow from the port's face to the plane its
// S-parameters are referred to, to scale, with the port's outline on that plane and the distance as text. This is the one
// geometry and the one set of sizes; the 3D view's overlay and the vector picture both draw from it.

using CircuitRF.Engine.Em3d;

namespace CircuitRF.Render.Scene3D;

/// <summary>A port's de-embedding arrow, world metres.</summary>
/// <param name="From">The centre of the port's face; a wall port's is the centre of its line's end.</param>
/// <param name="To">The same point on the moved reference plane.</param>
/// <param name="Outline">The port's outline on the moved plane, as segments.</param>
/// <param name="Label">The distance, in the view's unit; negative out of the structure.</param>
public sealed record Em3dDeembedArrow(Point3 From, Point3 To, IReadOnlyList<(Point3 A, Point3 B)> Outline, string Label)
{
    // ── the look, in view pixels (DIPs) ──────────────────────────────────────────────────────
    /// <summary>The colour, the overlay's port colour.</summary>
    public static readonly (byte R, byte G, byte B) Colour = (255, 92, 48);
    public const float ShaftWidth = 3f, OutlineWidth = 1.5f;
    /// <summary>The dashes, in units of the line's own width: on, off.</summary>
    public const float ShaftDash = 2.5f, ShaftGap = 1.5f, OutlineDash = 4f, OutlineGap = 3f;
    /// <summary>The head's length on a long arrow, and the most of a short arrow's drawn length it takes.</summary>
    public const float HeadLength = 16f, HeadFraction = 0.5f;
    /// <summary>The head's half width, as a fraction of its length.</summary>
    public const float HeadHalfWidth = 0.4f;
    /// <summary>How far a plain halo (white, or black in the dark theme) shows round the shaft and the head: the arrow starts on the
    /// port's own sheet, which is filled in the same colour.</summary>
    public const float Halo = 1.25f;
    public const float LabelSize = 11f;

    /// <summary>
    /// <paramref name="port"/>'s arrow, along its reference plane's own normal by its shift; null for a port that is neither a wave
    /// nor a wall port, a Floquet port, and one whose plane is on its face. <paramref name="length"/> writes the distance.
    /// </summary>
    public static Em3dDeembedArrow? Of(Em3dPort port, Func<double, string> length)
    {
        double d = port.ReferencePlane.ShiftM;
        if (d == 0 || !double.IsFinite(d) || port.Floquet is not null) return null;
        if (port.Kind != Em3dPortKind.Wave && port.Wall is null) return null;
        var (o, n) = (port.ReferencePlane.Origin, port.ReferencePlane.Normal);
        Point3 Moved(Point3 p) => new(p.X + n.X * d, p.Y + n.Y * d, p.Z + n.Z * d);
        List<Point3> pairs;
        if (port.Wall is { } w)
        {
            // the solved port is a gap lying in the line's plane: what is seen on the moved plane is the line's end, down to its return
            Point3 At(double across, double z) => w.Axis == 0 ? new Point3(w.FaceAtM, across, z) : new Point3(across, w.FaceAtM, z);
            Point3 a = At(w.LineLoM, w.ZM - w.HeightM), b = At(w.LineHiM, w.ZM - w.HeightM), c = At(w.LineHiM, w.ZM), e = At(w.LineLoM, w.ZM);
            pairs = [a, b, b, c, c, e, e, a];
        }
        else pairs = Scene3DBuilder.FaceOutline(port);
        var outline = new List<(Point3, Point3)>(pairs.Count / 2);
        for (int k = 0; k + 1 < pairs.Count; k += 2) outline.Add((Moved(pairs[k]), Moved(pairs[k + 1])));
        return new Em3dDeembedArrow(o, Moved(o), outline, length(d));
    }

    /// <summary>This arrow with every point put through <paramref name="move"/>.</summary>
    public Em3dDeembedArrow Through(Func<Point3, Point3> move)
        => this with { From = move(From), To = move(To), Outline = [.. Outline.Select(s => (move(s.A), move(s.B)))] };

    /// <summary>
    /// The arrow once projected: where its shaft ends and its head's two back corners, the tip at (<paramref name="x1"/>,
    /// <paramref name="y1"/>). <paramref name="unit"/> is the page length of a view pixel. Null when it is seen end on.
    /// </summary>
    public static (double NeckX, double NeckY, double LeftX, double LeftY, double RightX, double RightY)? Head(
        double x0, double y0, double x1, double y1, double unit)
    {
        double dx = x1 - x0, dy = y1 - y0, len = Math.Sqrt(dx * dx + dy * dy);
        if (!(len > 1e-6 * unit)) return null;
        double head = Math.Min(HeadLength * unit, HeadFraction * len), half = head * HeadHalfWidth;
        dx /= len; dy /= len;
        double nx = x1 - dx * head, ny = y1 - dy * head;
        return (nx, ny, nx - dy * half, ny + dx * half, nx + dy * half, ny - dx * half);
    }

    /// <summary>The shaft's width and the halo's: thinner on an arrow too short for its full head, in the head's proportion.</summary>
    public static (double Shaft, double Halo) Widths(double drawnLength, double unit)
    {
        double k = unit * Math.Clamp(HeadFraction * drawnLength / (HeadLength * unit), 0.3, 1);
        return (ShaftWidth * k, Halo * k);
    }
}
