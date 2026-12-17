// A multi-pin package's lands, and their artwork. The counterpart of LandPattern.For + ChipLandPatternGenerator's drawing for
// SmtPackage rows: the same three density levels, layers by role, mask, silkscreen and courtyard rules.

using CircuitRF.Design.Layout.PCells;

namespace CircuitRF.Design.Layout.Footprints;

/// <summary>One lead's land: its rectangle in DBU, the pin it is, and the side it leaves the package on.</summary>
public sealed record PackageLand(string Pin, SmtSide Side, long X1, long Y1, long X2, long Y2)
{
    /// <summary>The land's own outline as x, y pairs where it is no rectangle; the rectangle is then its box.</summary>
    public long[]? Outline { get; init; }
}

/// <summary>The computed lands of one package at one density.</summary>
public sealed record PackageLandPattern(SmtPackage Package, DensityLevel Density, IReadOnlyList<PackageLand> Lands,
                                        long CourtyardHalfXDbu, long CourtyardHalfYDbu)
{
    /// <summary>
    /// The lands. The toe is measured from the largest span and the width from the widest lead. The heel is measured from the
    /// NOMINAL contact: the smallest span together with the longest contact at both ends is a part nobody makes, and a land
    /// sized for it runs under the body towards the exposed pad.
    /// </summary>
    public static PackageLandPattern For(SmtPackage p, DensityLevel density, int dbuPerMicron)
    {
        ArgumentNullException.ThrowIfNull(p);
        var goals = FilletGoals.For(p.Style, density);
        var lands = new List<PackageLand>(p.LeadCount);
        decimal courtX = (p.BodyXMm + p.SpanToleranceMm) / 2, courtY = (p.BodyYMm + p.SpanToleranceMm) / 2;

        foreach (var side in SmtPackage.PinOrder)
        {
            if (!p.Leads.ContainsKey(side)) continue;
            decimal outer = (p.SpanOn(side) + p.SpanToleranceMm) / 2 + goals.ToeMm;
            decimal inner = p.SpanOn(side) / 2 - p.ContactMm - goals.HeelMm;
            foreach (var lead in p.LeadsOn(side))
            {
                decimal half = (lead.WidthMm + p.WidthToleranceMm) / 2 + goals.SideMm;
                decimal a = lead.CentreMm - half, b = lead.CentreMm + half;
                var (x1, y1, x2, y2) = side switch
                {
                    SmtSide.Left   => (-outer, a, -inner, b),
                    SmtSide.Right  => (inner, a, outer, b),
                    SmtSide.Bottom => (a, -outer, b, -inner),
                    _              => (a, inner, b, outer),
                };
                lands.Add(new PackageLand((lands.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), side,
                                          Mm(x1), Mm(y1), Mm(x2), Mm(y2)));
                courtX = Math.Max(courtX, Math.Max(-x1, x2));
                courtY = Math.Max(courtY, Math.Max(-y1, y2));
            }
        }
        return new PackageLandPattern(p, density, lands, Mm(courtX + goals.CourtyardMm), Mm(courtY + goals.CourtyardMm));

        long Mm(decimal v) => LandPattern.Mm(v, dbuPerMicron);
    }
}

/// <summary>Draws a <see cref="PackageLandPattern"/>. Reached through <see cref="ChipLandPatternGenerator.Generate"/>, which every
/// caller of a built-in land pattern already goes through.</summary>
internal static class PackageLandPatternGenerator
{
    /// <summary>Bumped when the geometry changes for an input that already worked, as
    /// <see cref="ChipLandPatternGenerator.AlgorithmVersion"/> is.</summary>
    public const string AlgorithmVersion = "1";

    /// <summary>A silkscreen piece shorter than this is not drawn.</summary>
    private const decimal ShortestSilkMm = 0.25m;
    private const decimal Pin1DotMm = 0.30m;

    public static PCellResult Draw(SmtPackage package, DensityLevel density, LandPatternRoles roles, LayerKey copper,
                                   IReadOnlyList<string>? diagnostics, IReadOnlyList<string>? unread,
                                   IReadOnlyList<IReadOnlyList<int>>? padsByPort = null)
    {
        const int dbu = LayoutUnits.DefaultDbuPerMicron;
        var pattern = PackageLandPattern.For(package, density, dbu);
        var shapes = new List<LayoutShape>(2 * package.PadCount + 12);
        var pins = new List<PCellPin>(package.PadCount);

        // Where several pads are one port they all carry that port's number as their name, which every reader of a layout takes
        // as one terminal. A pad no port names keeps its copper and states no pin, so nothing reads it as a connection.
        string? PortOf(string pad)
        {
            if (padsByPort is null) return pad;
            for (int i = 0; i < padsByPort.Count; i++)
                if (padsByPort[i].Contains(int.Parse(pad, System.Globalization.CultureInfo.InvariantCulture)))
                    return (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return null;
        }

        void Lands(LayerKey layer, long grow)
        {
            foreach (var l in pattern.Lands)
                shapes.Add(new RectShape { Layer = layer, X1 = l.X1 - grow, Y1 = l.Y1 - grow, X2 = l.X2 + grow, Y2 = l.Y2 + grow, Pin = PortOf(l.Pin) });
        }

        Lands(copper, 0);
        foreach (var l in pattern.Lands)
            if (PortOf(l.Pin) is { } port) pins.Add(new PCellPin(port, (l.X1 + l.X2) / 2, (l.Y1 + l.Y2) / 2, copper,
                                  l.Side is SmtSide.Left or SmtSide.Right ? l.Y2 - l.Y1 : l.X2 - l.X1, Outward(l.Side)));

        // The exposed pad's land is the pad itself, one to one, and the mask opens on the same outline: the joint is an area and
        // needs no fillet, and copper grown towards the leads only takes clearance away.
        if (package.ExposedPad is { } pad)
        {
            string? name = PortOf(package.PadCount.ToString(System.Globalization.CultureInfo.InvariantCulture));
            long[] xy = [.. pad.SelectMany(p => new[] { Mm(p.X), Mm(p.Y) })];
            shapes.Add(new PolygonShape { Layer = copper, Xy = xy, Pin = name });
            if (roles.Soldermask is { } opening) shapes.Add(new PolygonShape { Layer = opening, Xy = [.. xy], Pin = name });

            // It faces an end with no leads where the package has one, which is the way a trace can leave it.
            bool alongX = !package.Leads.ContainsKey(SmtSide.Left);
            long extent = alongX ? Mm(pad.Max(p => p.Y) - pad.Min(p => p.Y)) : Mm(pad.Max(p => p.X) - pad.Min(p => p.X));
            if (name is not null) pins.Add(new PCellPin(name, 0, 0, copper, extent, alongX ? 0.0 : 90.0));
        }

        long grow = roles.Soldermask is null ? 0 : Mm(ChipLandPatternGenerator.MaskExpansionMm);
        if (roles.Soldermask is { } mask) Lands(mask, grow);
        if (roles.Silkscreen is { } silk) Silkscreen(Mm(package.BodyXMm) / 2, Mm(package.BodyYMm) / 2, pattern.Lands, silk, grow, shapes);
        if (roles.Assembly is { } assembly) shapes.Add(Courtyard(assembly, pattern.CourtyardHalfXDbu, pattern.CourtyardHalfYDbu));
        if (padsByPort is not null) pins = [.. pins.OrderBy(p => int.Parse(p.Name, System.Globalization.CultureInfo.InvariantCulture))];
        return new PCellResult(shapes, pins, diagnostics, Handles: [], UnreadParameters: unread);
    }

    /// <summary>The body's outline, broken where a land's mask opening is: each side keeps the two pieces at its ends, or its
    /// whole length where it has no lands. Then a dot beyond pin 1's toe.</summary>
    internal static void Silkscreen(long bodyHalfX, long bodyHalfY, IReadOnlyList<PackageLand> lands, LayerKey silk, long maskGrow, List<LayoutShape> shapes)
    {
        long half = Mm(ChipLandPatternGenerator.SilkLineWidthMm) / 2, clear = maskGrow + Mm(ChipLandPatternGenerator.SilkClearanceMm);
        long hx = bodyHalfX + clear, hy = bodyHalfY + clear, shortest = Mm(ShortestSilkMm);

        foreach (bool horizontal in new[] { true, false })
        foreach (int sign in new[] { -1, 1 })
        {
            long at = sign * (horizontal ? hy : hx), end = (horizontal ? hx : hy) + half;
            long lo = end, hi = -end;                       // the stretch the lands take out of this side
            foreach (var l in lands)
            {
                var (a, b, near, far) = horizontal ? (l.X1, l.X2, l.Y1, l.Y2) : (l.Y1, l.Y2, l.X1, l.X2);
                if (near - clear >= at + half || far + clear <= at - half) continue;
                lo = Math.Min(lo, a - clear);
                hi = Math.Max(hi, b + clear);
            }
            if (lo > hi) Line(-end, end);                   // no land crosses it
            else { Line(-end, lo); Line(hi, end); }

            void Line(long from, long to)
            {
                if (to - from < shortest) return;
                shapes.Add(horizontal
                    ? new RectShape { Layer = silk, X1 = from, Y1 = at - half, X2 = to, Y2 = at + half }
                    : new RectShape { Layer = silk, X1 = at - half, Y1 = from, X2 = at + half, Y2 = to });
            }
        }

        var one = lands[0];
        long r = Mm(Pin1DotMm) / 2, cx = (one.X1 + one.X2) / 2, cy = (one.Y1 + one.Y2) / 2;
        if (one.Side == SmtSide.Left) cx = one.X1 - clear - r; else cy = one.Y1 - clear - r;
        shapes.Add(new CircleShape { Layer = silk, Cx = cx, Cy = cy, R = r });
    }

    internal static PathShape Courtyard(LayerKey layer, long hx, long hy) => new()
    {
        Layer = layer, Xy = [-hx, -hy, hx, -hy, hx, hy, -hx, hy, -hx, -hy],
        Width = Mm(ChipLandPatternGenerator.CourtyardLineWidthMm), End = PathEndStyle.Flush,
    };

    internal static double Outward(SmtSide side) => side switch
    {
        SmtSide.Right => 0.0, SmtSide.Top => 90.0, SmtSide.Left => 180.0, _ => 270.0,
    };

    private static long Mm(decimal v) => LandPattern.Mm(v, LayoutUnits.DefaultDbuPerMicron);
}
