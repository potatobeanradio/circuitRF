// The bumps of a layout and of the parts it holds, and what each of them ends on (docs/design/flip-chip.md §3 to §5).
//
// A bump is a shape on a bump type's layer, described by the technology of the cell it is drawn in and by nothing else. It points away from the
// conductor it is built on. What it meets is metal of another cell, so heights are compared in nanometres, outward from the layout's datum
// (InsidePart.RestsNm). InsideParts decides where a part comes to rest and with it how each bump ends; everything else reads the answer.

using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Extraction;
using Clipper2Lib;

namespace CircuitRF.Design.Layout.Footprints;

/// <summary>One bump, in the frame of the cell it is listed for.</summary>
/// <param name="Path">Its name there: <c>bump/3</c>, or <c>U1/bump/3</c> for one of a part the cell holds.</param>
/// <param name="Tech">The technology of the cell it is drawn in.</param>
/// <param name="Plan">Its outline as drawn. DBU.</param>
/// <param name="Up">It points away from the bottom of the stackup.</param>
/// <param name="BaseNm">The face of the conductor it is built on, above the bottom of the cell's stackup.</param>
/// <param name="Pad">The metal under its base, as far as it can wet it. Empty where it is drawn over none.</param>
/// <param name="Net">The name of that metal's net, when something names it.</param>
public sealed record Bump(string Path, TechBump Type, Technology Tech, Paths64 Plan, bool Up, long BaseNm, Paths64 Pad, string? Net)
{
    /// <summary>The coats it goes through with no opening in them under it, by name; null when there are none.</summary>
    public string? Coat { get; init; }

    /// <summary>How wide it is, m: the mean of its outline's width and height, which is what its diameter is stated against.
    /// A circle's outline is a polygon on the layout's grid, some nm off it: within that of the type's size, it is the type's size.</summary>
    public double AcrossM(int dbuPerMicron)
    {
        var box = Clipper.GetBounds(Plan);
        double um = (box.Width + box.Height) / 2.0 / dbuPerMicron, stated = Type.DiameterDbu / (double)LayoutUnits.DefaultDbuPerMicron;
        return (Math.Abs(um - stated) < 0.02 ? stated : um) * 1e-6;
    }

    /// <summary>The middle of its outline.</summary>
    public (long X, long Y) At { get; } = Clipper.GetBounds(Plan) is var b ? ((b.left + b.right) / 2, (b.top + b.bottom) / 2) : default;

    /// <summary>Its height between its own pad and <paramref name="land"/>; between two of its own pads when it has no land yet.</summary>
    public long HeightNm(Paths64? land, int dbuPerMicron)
    {
        if (Type.BallDiameterDbu is not { } ball) return Bumps.Nm(Type.HeightDbu);
        double d = Bumps.Nm(ball), own = PadNm(Pad, d, dbuPerMicron), other = land is null ? own : PadNm(land, d, dbuPerMicron);
        return (long)Math.Round(Bumps.BallHeight(d, own, other));
    }

    /// <summary>The diameter of a circle as large as the metal the solder can wet: no more than the ball's own.</summary>
    internal static double PadNm(Paths64 metal, double ballNm, int dbuPerMicron)
        => Clipper.Area(metal) is > 0 and var area ? Math.Min(ballNm, 2 * Math.Sqrt(area / Math.PI) * 1000.0 / dbuPerMicron) : ballNm;
}

/// <summary>Sizes stated from outside for the bumps of some types, by type name, nanometres: a 3D view's own, for a layout it places.</summary>
public sealed record BumpSizes(IReadOnlyDictionary<string, (long? HeightNm, long? DiameterNm)> ByType)
{
    /// <summary>The same sizes give the same text.</summary>
    public string Key { get; } = string.Join(";", ByType.OrderBy(t => t.Key, StringComparer.OrdinalIgnoreCase).Select(t => $"{t.Key}={t.Value.HeightNm}/{t.Value.DiameterNm}"));

    /// <summary>A type with its stated height, and what its outlines are drawn larger by for its stated diameter.</summary>
    internal (TechBump Type, Func<Paths64, int, Paths64> Plan) Of(TechBump type)
    {
        if (!ByType.TryGetValue(type.Name, out var size)) return (type, (plan, _) => plan);
        var sized = type;
        if (size.HeightNm is { } nm)
        {
            sized = type.Clone();
            sized.HeightDbu = LayoutUnits.NmToDbu(nm, LayoutUnits.DefaultDbuPerMicron);
            sized.BallDiameterDbu = null;
        }
        return (sized, (plan, dbu) =>
        {
            var box = Clipper.GetBounds(plan);
            double across = (box.Width + box.Height) / 2.0, cx = (box.left + box.right) / 2.0, cy = (box.top + box.bottom) / 2.0;
            if (size.DiameterNm is not { } wide || across <= 0) return plan;
            double k = wide * dbu / 1000.0 / across;
            return new Paths64(plan.Select(ring => new Path64(ring.Select(q => new Point64(cx + (q.X - cx) * k, cy + (q.Y - cy) * k)))));
        });
    }
}

/// <summary>How a bump ends.</summary>
public enum BumpEnd
{
    Joined,
    /// <summary>It does not reach the metal under it.</summary>
    Short,
    OverNoMetal,
    /// <summary>It is on metal of more than one net.</summary>
    TwoNets,
}

/// <summary>One bump between a part and what it is mounted on.</summary>
/// <param name="Name">Its name from the layout down: <c>U1/bump/3</c>, or <c>bump/3</c> for one drawn in the layout itself.</param>
/// <param name="OfPart">It is built on the part; otherwise on what the part stands on.</param>
/// <param name="Plan">Its outline in the layout's frame. DBU.</param>
/// <param name="GapNm">Of a short one, how far it is from the metal.</param>
/// <param name="FromNm">Its lower end, outward from the part's datum, and <paramref name="ToNm"/> its upper.</param>
/// <param name="PadNm">The diameters of its two ends, lower first; zero for a pillar.</param>
/// <param name="Contacts">A point on each separate piece of metal it touches, in the layout's frame.</param>
/// <param name="On">The layer of the metal it ends on, in the technology of whatever has it.</param>
/// <param name="Under">What it meets, or is built on when it is not the part's: a part's name, a package's, or null for the layout's own copper.</param>
public sealed record BumpJoint(string Name, Bump Bump, bool OfPart, Paths64 Plan, BumpEnd End, long GapNm, long FromNm, long ToNm, (double Lower, double Upper) PadNm,
                               IReadOnlyList<(long X, long Y)> Contacts, StackupLayer? On, string? Under)
{
    public (long X, long Y) At { get; } = Clipper.GetBounds(Plan) is var b ? ((b.left + b.right) / 2, (b.top + b.bottom) / 2) : default;

    /// <summary>The metal it ends on and what else is at that height, under any region.</summary>
    internal Func<Paths64, InsideParts.Metal?>? Around { get; init; }

    /// <summary>The coat over the metal it ends on, and whose it is, when it has no opening there; null when it has.</summary>
    public string? Coat { get; init; }

    public bool Touches => End is BumpEnd.Joined or BumpEnd.TwoNets;

    /// <summary>What is wrong with it, or null.</summary>
    public string? Problem(int dbuPerMicron)
    {
        string at = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Name} at {At.X / (double)dbuPerMicron:0.###}, {At.Y / (double)dbuPerMicron:0.###} µm");
        return Clipper.Area(Bump.Pad) == 0 ? $"{at} is drawn over none of the metal it is built on." : End switch
        {
            BumpEnd.Short => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{at} is {GapNm / 1000.0:0.###} µm short of the metal {(OfPart ? "under" : "over")} it."),
            BumpEnd.OverNoMetal => $"{at} ends over no metal.",
            BumpEnd.TwoNets => $"{at} touches two nets.",
            _ => null,
        };
    }
}

public static class Bumps
{
    internal static long Nm(long stackDbu) => LayoutUnits.DbuToNm(stackDbu, LayoutUnits.DefaultDbuPerMicron);

    /// <summary>The height of a ball's solder between two round pads: a sphere cut flat at each, of the volume it had free.</summary>
    public static double BallHeight(double ball, double pad, double land)
    {
        // V = πh(3a² + 3b² + h²)/6 with a, b the pads' radii, and V = πd³/6.
        double p = 3 * (pad * pad + land * land) / 4, d3 = ball * ball * ball, h = ball;
        for (int i = 0; i < 60; i++)
        {
            double step = (h * h * h + p * h - d3) / (3 * h * h + p);
            h -= step;
            if (Math.Abs(step) < 1e-9 * ball) break;
        }
        return h;
    }

    /// <summary>The diameter a ball has where it meets metal, when its outline is all that is known of it.</summary>
    internal static double EndOf(double across, double height) => across > height ? Math.Sqrt(across * across - height * height) : 0;

    /// <summary>The radius of the sphere a flattened ball is part of, and how far above its lower end its middle is.</summary>
    public static (double Radius, double MiddleAbove) Sphere(double lower, double upper, double height)
    {
        double c = (height * height + (upper * upper - lower * lower) / 4) / (2 * height);
        return (Math.Sqrt(lower * lower / 4 + c * c), c);
    }

    /// <summary>The bumps drawn in a cell, each on the conductor its type names.</summary>
    internal static List<Bump> DrawnIn(Technology tech, InsideParts.BoardFaces cell, int dbuPerMicron, Func<Paths64, StackupLayer, string?> netOf, BumpSizes? sizes)
    {
        var found = new List<Bump>();
        foreach (var stated in tech.Bumps)
        {
            var (type, sized) = sizes?.Of(stated) ?? (stated, (plan, _) => plan);
            var bands = InsideParts.Bands(tech).ToList();
            int on = bands.FindIndex(b => b.Layer.Kind == StackupKind.Conductor && b.Layer.Name == type.On);
            if (on < 0) continue;
            bool up = PointsUp(bands, on);
            foreach (var drawn in cell.Each(type.Layer))
            {
                var bump = new Bump($"bump/{found.Count + 1}", type, tech, sized(drawn, dbuPerMicron), up, up ? bands[on].TopNm : bands[on].BottomNm, [], null);
                var pad = cell.On(bands[on].Layer.DrawingLayers, Reach(bump, dbuPerMicron));
                found.Add(bump with { Pad = pad, Net = netOf(pad, bands[on].Layer), Coat = ClosedCoat(tech, bands[on].Layer, cell, bump.Plan) });
            }
        }
        return found;
    }

    // Built on the back: nothing solid is under that metal but a mask with openings.
    private static bool PointsUp(IReadOnlyList<(StackupLayer Layer, long BottomNm, long TopNm)> bands, int on)
        => bands.Take(on).Any(b => b.TopNm > b.BottomNm && (b.Layer.Kind == StackupKind.Conductor || b.Layer is { Epsr: > 1, OpenWithLayer: null or "" }));

    /// <summary>What coats a cell on the side a bump built on <paramref name="on"/> points to: the dielectrics outside all of its metal. Those between two
    /// metals are opened by the vias.</summary>
    internal static IReadOnlyList<StackupLayer> Coats(Technology tech, StackupLayer on)
    {
        var bands = InsideParts.Bands(tech).ToList();
        int at = bands.FindIndex(b => b.Layer.Kind == StackupKind.Conductor && b.Layer.Name == on.Name);
        if (at < 0) return [];
        var outside = PointsUp(bands, at) ? bands.Skip(bands.FindLastIndex(b => b.Layer.Kind == StackupKind.Conductor) + 1)
                                          : bands.TakeWhile(b => b.Layer.Kind != StackupKind.Conductor);
        return [.. outside.Where(b => b.TopNm > b.BottomNm && b.Layer is { Kind: StackupKind.Dielectric, Epsr: > 1, PresentWithLayer: null or "" }).Select(b => b.Layer)];
    }

    /// <summary>The coats with no opening anywhere under a bump, by name, or null. A bump wider than its opening is the usual way to make one.</summary>
    internal static string? ClosedCoat(Technology tech, StackupLayer on, InsideParts.BoardFaces cell, Paths64 plan)
        => Coats(tech, on).Where(c => InsideParts.OpeningsOf(tech, c) is var open && (open.Count == 0 || Clipper.Area(cell.On(open, plan)) == 0))
            .Select(c => c.Name).Distinct().ToList() is { Count: > 0 } closed ? string.Join(" and ", closed) : null;

    /// <summary>A sentence for each part, and for the layout itself, with bumps through a closed coat.</summary>
    private static IEnumerable<string> ThroughCoats(InsideParts parts)
        => parts.Parts.SelectMany(p => p.Joints).SelectMany(j => new[] { (j.Name, j.Bump.Coat), (j.Name, j.Coat) }).Concat(parts.OpenBumps.Select(b => (Name: b.Path, b.Coat)))
            .Where(b => b.Coat is not null).Distinct().GroupBy(b => (Part: b.Name[..Math.Max(0, b.Name.LastIndexOf("/bump/", StringComparison.Ordinal))], b.Coat))
            .Select(g =>
            {
                var names = g.Select(b => b.Name[(g.Key.Part.Length == 0 ? 0 : g.Key.Part.Length + 1)..]).ToList();
                return $"{(g.Key.Part.Length == 0 ? "" : g.Key.Part + ": ")}{(names.Count == 1 ? "1 bump goes" : $"{names.Count} bumps go")} through {g.Key.Coat}, with no opening there: "
                       + string.Join(", ", names.Take(6)) + (names.Count > 6 ? $" and {names.Count - 6} more." : ".");
            });

    /// <summary>The pin a point of a cell is joined to by its copper, the nearest where the net has several; null for metal with no pin.</summary>
    /// <remarks>Its second argument is the conductor to look on first: outermost otherwise.</remarks>
    internal static Func<(long X, long Y), string?, string?> PinsAt(LayoutView cell, string clayPath, Technology own)
    {
        var copper = Extraction.CopperPieces.Build(EmGeometry.Flatten(cell, clayPath, own).Shapes, own);
        var pins = CellPins.Resolve(cell, own).Where(p => p.Name.Length > 0).Select(p => (p.Name, p.X, p.Y, Net: copper.PieceAt(p.X, p.Y, p.Layer))).Where(p => p.Net >= 0).ToList();
        var metal = own.Stackup.Layers.Where(l => l.Kind == StackupKind.Conductor).ToList();
        return (at, first) => metal.OrderBy(l => l.Name == first ? 0 : 1).SelectMany(l => l.DrawingLayers).Select(k => copper.PieceAt(at.X, at.Y, k)).FirstOrDefault(n => n >= 0, -1) is >= 0 and var net
            ? pins.Where(p => p.Net == net).OrderBy(p => Math.Pow(p.X - at.X, 2) + Math.Pow(p.Y - at.Y, 2)).Select(p => p.Name).FirstOrDefault() : null;
    }

    /// <summary>A point of the metal a bump is built on: its middle, or where that is past the metal's edge a point of what it does touch. What else
    /// lies under its middle there, a back plane say, is not what it is on.</summary>
    internal static (long X, long Y) OnPad(Bump bump)
    {
        var at = new Point64(bump.At.X, bump.At.Y);
        var rings = bump.Pad.Select(r => Clipper.PointInPolygon(at, r)).ToList();
        bool on = rings.Contains(PointInPolygonResult.IsOn) || rings.Count(r => r == PointInPolygonResult.IsInside) % 2 == 1;
        return on || Points(bump.Pad) is not [var touched, ..] ? bump.At : touched;
    }

    /// <summary>Where a bump can touch metal at its far end: under a pillar, under the flat of a ball, and as far as loose solder can wet.</summary>
    internal static Paths64 Reach(Bump bump, int dbuPerMicron)
    {
        if (bump.Type.Shape != TechBumpShape.Ball) return bump.Plan;
        var box = Clipper.GetBounds(bump.Plan);
        double across = (box.Width + box.Height) / 2.0, end = bump.Type.BallDiameterDbu is { } ball ? Nm(ball) * dbuPerMicron / 1000.0
            : EndOf(across, bump.HeightNm(null, dbuPerMicron) * dbuPerMicron / 1000.0);
        return end <= 0 ? bump.Plan : [Clipper.Ellipse(new Point64(bump.At.X, bump.At.Y), end / 2, end / 2, 32)];
    }

    /// <summary>What is wrong with the joints of a layout's parts, and whether each is a fault of the artwork: a bump over bare board can be there
    /// to hold a die level.</summary>
    public static IEnumerable<(string Text, bool Fault)> Problems(InsideParts parts, int dbuPerMicron)
        => parts.Parts.SelectMany(p => p.Joints).Select(j => (Text: j.Problem(dbuPerMicron), Fault: j.End is BumpEnd.Short or BumpEnd.TwoNets)).Where(p => p.Text is not null).Select(p => (p.Text!, p.Fault))
            .Concat(ThroughCoats(parts).Select(t => (t, false)))
            .Concat(parts.Parts.Where(Tips).Select(p => ($"{p.Path}: its bumps are all to one side of its middle.", false)))
            .Concat(Clashes(parts.Parts).Select(c => ($"{c.A.Path} and {c.B.Path} take up the same space.", true)));

    /// <summary>Whether a part would tip off the bumps it stands on: a line through its middle has all of them on one side.</summary>
    private static bool Tips(InsidePart part)
    {
        foreach (var ring in part.Outline)
        {
            var box = Clipper.GetBounds(ring);
            double x = (box.left + box.right) / 2.0, y = (box.top + box.bottom) / 2.0;
            var under = part.Joints.Where(j => j.Touches && j.At.X >= box.left && j.At.X <= box.right && j.At.Y >= box.top && j.At.Y <= box.bottom).ToList();
            if (under.Count == 0 || under.Any(j => Clipper.GetBounds(j.Plan) is var b && x >= b.left && x <= b.right && y >= b.top && y <= b.bottom)) continue;
            var around = under.Select(j => Math.Atan2(j.At.Y - y, j.At.X - x)).Order().ToList();
            double gap = around[0] + 2 * Math.PI - around[^1];
            for (int i = 1; i < around.Count; i++) gap = Math.Max(gap, around[i] - around[i - 1]);
            if (gap > Math.PI + 1e-6) return true;
        }
        return false;
    }

    /// <summary>Parts on one side that share a plan and a height: a gap below zero, or a layer to stand on set by hand.</summary>
    private static IEnumerable<(InsidePart A, InsidePart B)> Clashes(IReadOnlyList<InsidePart> parts)
    {
        for (int i = 0; i < parts.Count; i++)
            for (int j = i + 1; j < parts.Count; j++)
                if (parts[i] is var a && parts[j] is var b && a.OnBottom == b.OnBottom && a.Package?.Path == b.Package?.Path
                    && Math.Min(a.TopNm, b.TopNm) > Math.Max(a.RestsNm, b.RestsNm)
                    && Clipper.Area(Clipper.Intersect(a.Outline, b.Outline, FillRule.NonZero)) != 0) yield return (a, b);
    }

    /// <summary>A cell's pins with one more for each net that has a name and a bump on it and no pin: what a level above it joins there.</summary>
    /// <param name="own">The technology the cell is drawn in.</param>
    public static IReadOnlyList<LayoutPin> PinsOf(LayoutView view, string? clayPath, Technology? own, IReadOnlyList<LayoutPin> pins)
    {
        if (own is not { Bumps.Count: > 0 } || string.IsNullOrEmpty(clayPath)) return pins;
        var named = pins.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<LayoutPin> more = [];
        foreach (var bump in PackageBonds.WithParts(view, clayPath, own).Parts.OpenBumps)
            if (ReferenceEquals(bump.Tech, own) && bump.Net is { Length: > 0 } net && named.Add(net) && BumpTypes.ConductorOf(own, bump.Type) is { DrawingLayers: [var layer, ..] })
                more.Add(new LayoutPin { Name = net, X = bump.At.X, Y = bump.At.Y, WidthDbu = Clipper.GetBounds(bump.Plan).Width, Layer = layer });
        return more.Count == 0 ? pins : [.. pins, .. more];
    }

    /// <summary>A point inside each separate piece of a region.</summary>
    internal static List<(long X, long Y)> Points(Paths64 region)
    {
        var points = new List<(long, long)>();
        foreach (var ring in region.Where(r => Clipper.IsPositive(r) && r.Count > 2))
        {
            var box = Clipper.GetBounds(ring);
            double y = (box.top + box.bottom) / 2.0 + 0.25;
            var cuts = new List<double>();
            foreach (var other in region)
                for (int i = 0; i < other.Count; i++)
                {
                    var (a, b) = (other[i], other[(i + 1) % other.Count]);
                    if (a.Y > y != b.Y > y) cuts.Add(a.X + (y - a.Y) * (b.X - a.X) / (double)(b.Y - a.Y));
                }
            cuts.Sort();
            double widest = -1, x = (box.left + box.right) / 2.0;
            for (int i = 0; i + 1 < cuts.Count; i += 2)
                if (cuts[i + 1] - cuts[i] > widest && Clipper.PointInPolygon(new Point64((cuts[i] + cuts[i + 1]) / 2, y), ring) != PointInPolygonResult.IsOutside)
                    (widest, x) = (cuts[i + 1] - cuts[i], (cuts[i] + cuts[i + 1]) / 2);
            points.Add(((long)Math.Round(x), (long)Math.Round(y)));
        }
        return points;
    }

    /// <summary>Whether a region is on copper of more than one net.</summary>
    internal static bool TwoNets(Paths64 region, StackupLayer on, Lazy<CopperPieces> copper)
    {
        var at = Points(region);
        if (at.Count < 2) return false;
        return at.Select(p => on.DrawingLayers.Select(k => copper.Value.PieceAt(p.X, p.Y, k)).FirstOrDefault(n => n >= 0, -1)).Distinct().Count() > 1;
    }
}
