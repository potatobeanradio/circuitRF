// The land pattern of a package that sits in a board cutout: the opening its body and flange go through, and a land for each lead
// on the copper round it. The flange is grounded by the carrier beneath the board, so it has no land and no pin.

using CircuitRF.Design.Layout.Em3d;
using CircuitRF.Design.Layout.PCells;
using Clipper2Lib;

namespace CircuitRF.Design.Layout.Footprints;

/// <summary>The computed opening and lands of one package at one density, the lands in the package's lead order.</summary>
public sealed record CutoutLandPattern(PackageBody Body, DensityLevel Density, IReadOnlyList<PackageLand> Lands, long OpeningHalfXDbu, long OpeningHalfYDbu,
                                       long CourtyardHalfXDbu, long CourtyardHalfYDbu)
{
    /// <summary>The gap between the opening and the package, each side.</summary>
    public const decimal ClearMm = 0.15m;

    /// <summary>How far copper starts from the opening's edge.</summary>
    public const decimal LandSetbackMm = 0.2m;

    /// <summary>The router bit the opening's corners are relieved for: it leaves a corner round, and the package's is square.</summary>
    public const decimal RouterBitMm = 1m;

    /// <summary>The solder under a lead, when the pocket's depth is reported.</summary>
    public const decimal SolderMm = 0.05m;

    /// <summary>Half the opening's size: the larger of body and flange each way, and the clearance.</summary>
    public static (decimal X, decimal Y) OpeningHalfMm(PackageBody b)
        => (Math.Max(b.BodyXMm, b.SlugXMm) / 2 + ClearMm, Math.Max(b.BodyYMm, b.SlugYMm) / 2 + ClearMm);

    /// <summary>The opening's outline, mm in the package's frame: a rectangle, with each corner relieved by a hole of the bit's size that
    /// passes through it.</summary>
    public static IReadOnlyList<(decimal X, decimal Y)> Opening(PackageBody b)
    {
        var (hx, hy) = OpeningHalfMm(b);
        double r = (double)RouterBitMm / 2;
        decimal inset = (decimal)(r * Math.Sqrt(2)), off = (decimal)(r / Math.Sqrt(2));   // the hole's centre is in from the corner by r/√2 each way
        const int steps = 8;
        var ring = new List<(decimal, decimal)>();
        foreach (var (sx, sy, from) in new[] { (1, -1, -Math.PI * 3 / 4), (1, 1, -Math.PI / 4), (-1, 1, Math.PI / 4), (-1, -1, Math.PI * 3 / 4) })
        {
            // Half a turn, from one edge to the other round the outside of the corner; its two ends lie on the edges themselves.
            decimal cx = sx * (hx - off), cy = sy * (hy - off);
            for (int k = 0; k <= steps; k++)
            {
                double a = from + Math.PI * k / steps;
                decimal x = cx + (decimal)(r * Math.Cos(a)), y = cy + (decimal)(r * Math.Sin(a));
                bool first = k == 0, last = k == steps;
                if (first || last)
                    (x, y) = sx * sy < 0 == first ? (sx * (hx - inset), sy * hy) : (sx * hx, sy * (hy - inset));
                ring.Add((Math.Round(x, 6), Math.Round(y, 6)));
            }
        }
        return ring;
    }

    /// <summary>How far a land is shrunk and grown back to cut off a bent lead's acute tip.</summary>
    public const decimal SliverRadiusMm = 0.1m;

    public static CutoutLandPattern For(PackageBody b, DensityLevel density, int dbuPerMicron)
    {
        ArgumentNullException.ThrowIfNull(b);
        var goals = FilletGoals.For(SmtLeadStyle.GullWing, density);
        var (ox, oy) = OpeningHalfMm(b);
        long Mm(decimal v) => LandPattern.Mm(v, dbuPerMicron);
        Path64 Ring(IEnumerable<(decimal X, decimal Y)> ring) => new(ring.Select(q => new Point64(Mm(q.X), Mm(q.Y))));
        var keepOut = new Paths64 { Ring(PackageBodies.Rect(2 * (ox + LandSetbackMm), 2 * (oy + LandSetbackMm))) };
        var lands = new List<PackageLand>(b.Leads.Count);
        long courtX = Mm(ox), courtY = Mm(oy);
        foreach (var l in b.Leads)
        {
            // The lead as it lies outside the opening, wider by the side allowance and longer by the toe. A video lead's bend comes along.
            decimal end = l.Plan.Max(q => Out(l.End, q)), half = l.WidthMm / 2 + goals.SideMm, toe = end + goals.ToeMm;
            var lead = Clipper.InflatePaths(new Paths64 { Ring(l.Plan) }, Mm(goals.SideMm), JoinType.Miter, EndType.Polygon, 4.0);
            var tip = new Paths64 { Ring([At(l.End, l.CentreMm - half, end - 0.1m), At(l.End, l.CentreMm + half, end - 0.1m), At(l.End, l.CentreMm + half, toe), At(l.End, l.CentreMm - half, toe)]) };
            var land = Clipper.Difference(Clipper.Union(lead, tip, FillRule.NonZero), keepOut, FillRule.NonZero).MaxBy(p => Math.Abs(Clipper.Area(p)))!;
            // A bent lead meets the keep-out at a slant and leaves an acute tip there, narrower than any board's minimum width (DOH-7).
            // Shrinking the land and growing it back with mitred corners keeps every right angle and cuts that tip off square.
            long r = Mm(SliverRadiusMm);
            var opened = Clipper.InflatePaths(Clipper.InflatePaths(new Paths64 { land }, -r, JoinType.Miter, EndType.Polygon, 2.0),
                                              r, JoinType.Miter, EndType.Polygon, 2.0);
            if (opened.Count > 0) land = Clipper.SimplifyPath(opened.MaxBy(p => Math.Abs(Clipper.Area(p)))!, 1.0);
            var box = Clipper.GetBounds(land);
            lands.Add(new PackageLand(l.Name, l.Side, box.left, box.top, box.right, box.bottom)
                { Outline = land.Count == 4 ? null : [.. land.SelectMany(q => new[] { q.X, q.Y })] });
            (courtX, courtY) = (Math.Max(courtX, Math.Max(-box.left, box.right)), Math.Max(courtY, Math.Max(-box.top, box.bottom)));
        }
        long more = Mm(goals.CourtyardMm);
        return new CutoutLandPattern(b, density, lands, Mm(ox), Mm(oy), courtX + more, courtY + more);
    }

    /// <summary>How far out a point is on the way a side faces.</summary>
    internal static decimal Out(SmtSide side, (decimal X, decimal Y) q)
        => side switch { SmtSide.Right => q.X, SmtSide.Left => -q.X, SmtSide.Bottom => -q.Y, _ => q.Y };

    /// <summary>The point <paramref name="along"/> a side and <paramref name="far"/> out from the package's middle.</summary>
    internal static (decimal X, decimal Y) At(SmtSide side, decimal along, decimal far)
        => side switch { SmtSide.Right => (far, along), SmtSide.Left => (-far, along), SmtSide.Bottom => (along, -far), _ => (along, far) };

    /// <summary>How wide a lead's land is where its board line leaves it: the lead and the solder's allowance on each side.</summary>
    public static long LandWidthDbu(PackageLeadBody l, DensityLevel density)
        => LandPattern.Mm(l.WidthMm + 2 * FilletGoals.For(SmtLeadStyle.GullWing, density).SideMm, LayoutUnits.DefaultDbuPerMicron);

    /// <summary>How deep the carrier's pocket is for the leads to lie on the board: the lead's height less the solder, the copper and the
    /// board. Zero or less: the board is too thick for the flange to reach the carrier.</summary>
    public static decimal PocketDepthMm(PackageBody b, decimal copperMm, decimal boardMm) => b.LeadZMm - SolderMm - copperMm - boardMm;
}

/// <summary>Draws a <see cref="CutoutLandPattern"/>, reached as every built-in pattern is through
/// <see cref="ChipLandPatternGenerator.Generate"/>.</summary>
internal static class CutoutLandPatternGenerator
{
    /// <summary>Bumped when the geometry changes for an input that already worked.</summary>
    public const string AlgorithmVersion = "3";

    public static PCellResult Draw(PackageBody package, DensityLevel density, LandPatternRoles roles, LayerKey copper, Technology? technology,
                                   List<string> diagnostics, IReadOnlyList<string>? unread)
    {
        const int dbu = LayoutUnits.DefaultDbuPerMicron;
        var pattern = CutoutLandPattern.For(package, density, dbu);
        var (openX, openY) = CutoutLandPattern.OpeningHalfMm(package);
        var shapes = new List<LayoutShape>(2 * package.Leads.Count + 12);
        long grow = roles.Soldermask is null ? 0 : Mm(ChipLandPatternGenerator.MaskExpansionMm);

        foreach (var l in pattern.Lands) shapes.Add(Land(l, copper, 0));
        if (roles.Soldermask is { } mask)
            foreach (var l in pattern.Lands) shapes.Add(Land(l, mask, grow));

        LayerKey? outline = technology?.Layers.Select(l => l.Key).FirstOrDefault(Em3dGenerator.BoardOutlineLayers(technology).Contains) is { } key
                            && Em3dGenerator.BoardOutlineLayers(technology).Contains(key) ? key : null;
        if (outline is { } edge)
            shapes.Add(new PolygonShape
            {
                Layer = edge, Generated = BoardShape.GeneratedTag,
                Xy = [.. CutoutLandPattern.Opening(package).SelectMany(q => new[] { Mm(q.X), Mm(q.Y) })],
            });
        else diagnostics.Add($"This technology names no board outline layer, so the opening {package.Name} needs was not drawn.");

        if (roles.Silkscreen is { } silk)
            PackageLandPatternGenerator.Silkscreen(pattern.OpeningHalfXDbu, pattern.OpeningHalfYDbu, pattern.Lands, silk, grow, shapes);
        if (roles.Assembly is { } assembly)
            shapes.Add(PackageLandPatternGenerator.Courtyard(assembly, pattern.CourtyardHalfXDbu, pattern.CourtyardHalfYDbu));

        // A pin sits on the lead's own line, half way along the straight of it that the land carries.
        var pins = package.Leads.Zip(pattern.Lands, (l, land) =>
        {
            long near = Mm((l.End is SmtSide.Left or SmtSide.Right ? openX : openY) + CutoutLandPattern.LandSetbackMm), c = Mm(l.CentreMm);
            var (x, y) = l.End switch
            {
                SmtSide.Right  => ((near + land.X2) / 2, c),
                SmtSide.Left   => (-(near - land.X1) / 2, c),
                SmtSide.Bottom => (c, -(near - land.Y1) / 2),
                _              => (c, (near + land.Y2) / 2),
            };
            return new PCellPin(l.Name, x, y, copper, CutoutLandPattern.LandWidthDbu(l, density), PackageLandPatternGenerator.Outward(l.End));
        }).ToList();
        return new PCellResult(shapes, pins, diagnostics.Count > 0 ? diagnostics : null, Handles: [], UnreadParameters: unread);
    }

    private static LayoutShape Land(PackageLand l, LayerKey layer, long grow)
    {
        if (l.Outline is not { } xy)
            return new RectShape { Layer = layer, X1 = l.X1 - grow, Y1 = l.Y1 - grow, X2 = l.X2 + grow, Y2 = l.Y2 + grow, Pin = l.Pin };
        var ring = new Path64();
        for (int i = 0; i + 1 < xy.Length; i += 2) ring.Add(new Point64(xy[i], xy[i + 1]));
        if (grow > 0) ring = Clipper.InflatePaths(new Paths64 { ring }, grow, JoinType.Miter, EndType.Polygon, 4.0)[0];
        return new PolygonShape { Layer = layer, Xy = [.. ring.SelectMany(q => new[] { q.X, q.Y })], Pin = l.Pin };
    }

    private static long Mm(decimal v) => LandPattern.Mm(v, LayoutUnits.DefaultDbuPerMicron);
}
