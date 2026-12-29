// The inside of a package (docs/design/package-library.md §4, DOH-8 R-doh8-3): where a die or a capacitor can stand, where the leads'
// inner ends are, and the outline that holds them, all from the type's one row of dimensions (PackageBody). It answers the question a
// designer asks before drawing anything: does this arrangement fit, and how much room is left.

namespace CircuitRF.Core.Packages;

/// <summary>One part placed inside a package, as a rectangle in the package's frame, millimetres: pin 1's land pattern orientation,
/// the origin at the package's centre.</summary>
/// <param name="Name">How a report names it: <c>U1</c>, <c>Cshunt main</c>.</param>
/// <param name="XMm">Its centre along x.</param>
/// <param name="YMm">Its centre along y.</param>
/// <param name="WidthMm">Its size along x.</param>
/// <param name="HeightMm">Its size along y.</param>
public sealed record InsideRect(string Name, double XMm, double YMm, double WidthMm, double HeightMm)
{
    public double X0 => XMm - WidthMm / 2;
    public double X1 => XMm + WidthMm / 2;
    public double Y0 => YMm - HeightMm / 2;
    public double Y1 => YMm + HeightMm / 2;
    public double Area => WidthMm * HeightMm;
}

/// <summary>A part that does not fit, and why, in a few words.</summary>
public sealed record InsideMisfit(string Part, string Why);

/// <summary>What is left inside once the parts are placed.</summary>
/// <param name="AttachMm2">The area a part can stand on.</param>
/// <param name="UsedMm2">The parts' own area, each counted once and only where it lies on the attach area.</param>
/// <param name="FreeMm2">What is left.</param>
/// <param name="Misfits">Every part that does not fit; empty when the arrangement does.</param>
public sealed record InsideRoom(double AttachMm2, double UsedMm2, double FreeMm2, IReadOnlyList<InsideMisfit> Misfits)
{
    public bool Fits => Misfits.Count == 0;
}

/// <summary>The inside of one package type.</summary>
/// <param name="Body">Its dimensions.</param>
/// <param name="Outline">What holds the parts, x by y: a ceramic package's cavity under its lid, a molded body's outline.</param>
/// <param name="Attach">Where a part can stand, x by y, centred: a ceramic package's window onto the flange, a molded package's slug,
/// a leadless package's exposed pad. Zero where the package has none.</param>
/// <param name="InnerEnds">Each lead's inner end, where its wires land, as the rectangle of its bond spot.</param>
public sealed record PackageInside(PackageBody Body, (double X, double Y) Outline, (double X, double Y) Attach,
                                   IReadOnlyList<InsideRect> InnerEnds)
{
    /// <summary>The gap kept between two parts, and between a part and the attach area's edge or a lead's inner end, unless stated:
    /// room for the die-attach fillet and a wire's foot.</summary>
    public const double DefaultClearanceMm = 0.1;

    public double AttachMm2 => Attach.X * Attach.Y;

    /// <summary>The attach area's own outline, mm: <see cref="Attach"/>'s rectangle, but for a pad with tabs or a step.</summary>
    public IReadOnlyList<(double X, double Y)> Shape => Attach.X <= 0 || Attach.Y <= 0 ? []
        : [.. (Body.Family != PackageFamily.Ceramic && Body.Pad is { Count: > 0 } pad ? pad : PackageBodies.Rect((decimal)Attach.X, (decimal)Attach.Y)).Select(q => ((double)q.X, (double)q.Y))];

    /// <summary>Whether a rectangle lies on the attach area's outline: no corner off it, and no edge of it inside.</summary>
    private bool OnShape(InsideRect p, double gap)
    {
        var ring = Shape;
        double x0 = p.X0 - gap + 1e-9, x1 = p.X1 + gap - 1e-9, y0 = p.Y0 - gap + 1e-9, y1 = p.Y1 + gap - 1e-9;
        bool In(double x, double y)
        {
            bool inside = false;
            for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
                if (ring[i].Y > y != ring[j].Y > y && x < (ring[j].X - ring[i].X) * (y - ring[i].Y) / (ring[j].Y - ring[i].Y) + ring[i].X) inside = !inside;
            return inside;
        }
        return In(x0, y0) && In(x1, y0) && In(x1, y1) && In(x0, y1) && !ring.Any(q => q.X > x0 && q.X < x1 && q.Y > y0 && q.Y < y1);
    }

    /// <summary>The inside of <paramref name="b"/>.</summary>
    public static PackageInside Of(PackageBody b)
    {
        ArgumentNullException.ThrowIfNull(b);
        (double X, double Y) attach = b.Family switch
        {
            PackageFamily.Ceramic => ((double)b.WindowMm.X, (double)b.WindowMm.Y),
            _ when b.Pad is { Count: > 0 } pad => (Span(pad, q => q.X), Span(pad, q => q.Y)),
            _ => (0.0, 0.0),
        };
        (double X, double Y) outline = b.Family == PackageFamily.Ceramic
            ? ((double)b.CavityMm.X, (double)b.CavityMm.Y)
            : ((double)b.BodyXMm, (double)b.BodyYMm);
        var ends = b.Leads.Select(l => new InsideRect(l.Name,
            (Span(l.Bond, q => q.X, min: true) + Span(l.Bond, q => q.X, max: true)) / 2,
            (Span(l.Bond, q => q.Y, min: true) + Span(l.Bond, q => q.Y, max: true)) / 2,
            Span(l.Bond, q => q.X), Span(l.Bond, q => q.Y))).ToList();
        return new PackageInside(b, outline, attach, ends);
    }

    /// <summary>The inside of the package type named <paramref name="name"/>, or null for a name that is no package.</summary>
    public static PackageInside? Of(string name) => PackageBodies.Find(name) is { } b ? Of(b) : null;

    /// <summary>Whether <paramref name="parts"/> fit and the room left. A part fits when it lies on the attach area with
    /// <paramref name="clearanceMm"/> to its edge, and is that far from every other part and from every lead's inner end.</summary>
    public InsideRoom Room(IReadOnlyList<InsideRect> parts, double clearanceMm = DefaultClearanceMm)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var misfits = new List<InsideMisfit>();
        double ax = Attach.X / 2 - clearanceMm, ay = Attach.Y / 2 - clearanceMm;
        for (int i = 0; i < parts.Count; i++)
        {
            var p = parts[i];
            if (Attach.X <= 0 || Attach.Y <= 0) { misfits.Add(new(p.Name, "no pad or flange to stand on")); continue; }
            double over = Math.Max(Math.Max(p.X1 - ax, -ax - p.X0), Math.Max(p.Y1 - ay, -ay - p.Y0));
            if (over >= 0.005) { misfits.Add(new(p.Name, Words($"{over:0.##} mm past the edge of the {AttachWord}"))); continue; }
            if (Shape.Count > 4 && !OnShape(p, clearanceMm - 0.005)) { misfits.Add(new(p.Name, Words($"past the edge of the {AttachWord}, which is stepped"))); continue; }
            if (InnerEnds.FirstOrDefault(e => Overlaps(p, e, clearanceMm)) is { } lead) { misfits.Add(new(p.Name, $"on lead {lead.Name}'s inner end")); continue; }
            if (parts.Take(i).FirstOrDefault(q => Overlaps(p, q, clearanceMm)) is { } other) misfits.Add(new(p.Name, $"overlaps {other.Name}"));
        }
        double used = Union(parts.Select(Clip).Where(r => r is not null).Select(r => r!.Value).ToList());
        return new InsideRoom(AttachMm2, used, Math.Max(0.0, AttachMm2 - used), misfits);
    }

    private string AttachWord => Body.Family switch
    {
        PackageFamily.Ceramic => "window",
        PackageFamily.Overmold => "slug",
        _ => "pad",
    };

    private static string Words(FormattableString s) => s.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static bool Overlaps(InsideRect a, InsideRect b, double gap)
        => a.X0 < b.X1 + gap && b.X0 < a.X1 + gap && a.Y0 < b.Y1 + gap && b.Y0 < a.Y1 + gap;

    /// <summary>The part of a rectangle that lies on the attach area.</summary>
    private (double X0, double Y0, double X1, double Y1)? Clip(InsideRect p)
    {
        double x0 = Math.Max(p.X0, -Attach.X / 2), x1 = Math.Min(p.X1, Attach.X / 2);
        double y0 = Math.Max(p.Y0, -Attach.Y / 2), y1 = Math.Min(p.Y1, Attach.Y / 2);
        return x1 > x0 && y1 > y0 ? (x0, y0, x1, y1) : null;
    }

    /// <summary>The area of a union of rectangles, overlaps counted once: by the cells of their edges' grid.</summary>
    private static double Union(IReadOnlyList<(double X0, double Y0, double X1, double Y1)> rects)
    {
        if (rects.Count == 0) return 0.0;
        double[] xs = [.. rects.SelectMany(r => new[] { r.X0, r.X1 }).Distinct().Order()];
        double[] ys = [.. rects.SelectMany(r => new[] { r.Y0, r.Y1 }).Distinct().Order()];
        double area = 0;
        for (int i = 0; i + 1 < xs.Length; i++)
            for (int j = 0; j + 1 < ys.Length; j++)
            {
                double cx = (xs[i] + xs[i + 1]) / 2, cy = (ys[j] + ys[j + 1]) / 2;
                if (rects.Any(r => r.X0 <= cx && cx <= r.X1 && r.Y0 <= cy && cy <= r.Y1)) area += (xs[i + 1] - xs[i]) * (ys[j + 1] - ys[j]);
            }
        return area;
    }

    private static double Span(IReadOnlyList<(decimal X, decimal Y)> ring, Func<(decimal X, decimal Y), decimal> axis, bool min = false, bool max = false)
    {
        decimal lo = ring.Min(axis), hi = ring.Max(axis);
        return (double)(min ? lo : max ? hi : hi - lo);
    }
}
