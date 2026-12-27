// Add Bumps…: one bump on each pad of a die (docs/design/flip-chip.md §4.1). What a pad is, in the order asked: an opening in the passivation
// over the metal, a placed pad (BondPads), a pin on the metal. A pad the bump does not fit on is named and left alone.

using CircuitRF.Design.Layout.Em;
using Clipper2Lib;

namespace CircuitRF.Design.Layout.Footprints;

public static class BumpPlacer
{
    /// <summary>A pad: its name, its middle, and whether a bump of the type fits on it.</summary>
    /// <param name="Coat">What covers it with no opening for the bump, or null.</param>
    public readonly record struct Pad(string Name, long X, long Y, bool Fits, string? Coat = null);

    /// <summary>The conductors a cell's pads can be on, from the top down: those its pins and placed pads are on, else those it draws.</summary>
    public static IReadOnlyList<StackupLayer> MetalsOf(LayoutView cell, string clayPath, Technology tech)
    {
        var metal = tech.Stackup.Layers.Where(l => l.Kind == StackupKind.Conductor && l.DrawingLayers.Count > 0).ToList();
        var pins = CellPins.Resolve(cell, tech).Select(p => EmPinConductor.Of(tech, p.Layer)?.Name)
            .Concat(BondPads.Of(cell.Instances, Path.GetDirectoryName(Path.GetFullPath(clayPath))!, tech).Where(p => !p.InDie).Select(p => p.On?.Name)).ToHashSet();
        if (metal.Where(l => pins.Contains(l.Name)).ToList() is { Count: > 0 } pinned) return pinned;
        var drawn = EmGeometry.Flatten(cell, clayPath, tech).Shapes.Select(s => s.Layer).ToHashSet();
        return [.. metal.Where(l => l.DrawingLayers.Any(drawn.Contains))];
    }

    /// <summary>The outermost of them.</summary>
    /// <param name="side">The cell's own top, or its underside: where a package has its balls.</param>
    public static StackupLayer? MetalOf(LayoutView cell, string clayPath, Technology tech, PlacementSide side = PlacementSide.Top)
        => MetalsOf(cell, clayPath, tech) is var metals && side == PlacementSide.Bottom ? metals.LastOrDefault() : metals.FirstOrDefault();

    /// <summary>The pads of a cell that have no bump yet, on one conductor.</summary>
    /// <param name="tech">The technology the cell is drawn in.</param>
    /// <param name="on">Its conductor; <see cref="MetalOf"/> when the bump's own type does not name one of this technology.</param>
    /// <param name="diameterDbu">How wide a bump is to fit, in the technology's DBU.</param>
    public static IReadOnlyList<Pad> PadsOf(LayoutView cell, string clayPath, Technology tech, StackupLayer? on, long diameterDbu)
    {
        if (on is null) return [];
        string baseDir = Path.GetDirectoryName(Path.GetFullPath(clayPath))!;
        var faces = new InsideParts.BoardFaces(tech, EmGeometry.Flatten(cell, clayPath, tech).Shapes, cell.DbuPerMicron);
        Paths64 On(IEnumerable<LayerKey> layers) => Clipper.Union([.. layers.SelectMany(faces.Each).SelectMany(p => p)], FillRule.NonZero);
        var metal = On(on.DrawingLayers);
        var bumped = On(tech.Bumps.Where(b => b.On == on.Name).Select(b => b.Layer).Distinct());
        double radius = diameterDbu / (double)LayoutUnits.DefaultDbuPerMicron * cell.DbuPerMicron / 2;
        var pins = CellPins.Resolve(cell, tech).Where(p => EmPinConductor.Of(tech, p.Layer)?.Name == on.Name).ToList();

        var pads = new List<Pad>();
        var taken = new List<(Rect64 Box, Path64 Region)>();
        foreach (var opening in Bumps.Coats(tech, on).SelectMany(c => InsideParts.OpeningsOf(tech, c)).Distinct().ToList() is { Count: > 0 } keys ? Rings(Clipper.Intersect(On(keys), metal, FillRule.NonZero)) : [])
        {
            var box = Clipper.GetBounds(opening);
            Take((box.left + box.right) / 2, (box.top + box.bottom) / 2, opening, null);
        }
        foreach (var pad in BondPads.Of(cell.Instances, baseDir, tech).Where(p => !p.InDie && (p.On is null || p.On.Name == on.Name)))
        {
            var (x0, y0) = pad.ToLayout(pad.Pad.MinX, pad.Pad.MinY);
            var (x1, y1) = pad.ToLayout(pad.Pad.MaxX, pad.Pad.MaxY);
            var plan = new Rect64(Math.Min(x0, x1), Math.Min(y0, y1), Math.Max(x0, x1), Math.Max(y0, y1));
            Take((x0 + x1) / 2, (y0 + y1) / 2, plan.AsPath(), pad.Path);
        }
        foreach (var pin in pins)
        {
            // The middle of the shape the pin is on, when that is a pad and not the end of a line.
            var at = (pin.X, pin.Y);
            var under = on.DrawingLayers.SelectMany(faces.Each).Select(p => (Box: Clipper.GetBounds(p), Region: p))
                .Where(p => Contains(p.Box, pin.X, pin.Y) && p.Region.Any(r => Clipper.PointInPolygon(new Point64(pin.X, pin.Y), r) != PointInPolygonResult.IsOutside))
                .OrderBy(p => (double)p.Box.Width * p.Box.Height).ToList();
            var region = new Rect64(pin.X - 1, pin.Y - 1, pin.X + 1, pin.Y + 1);
            // Where a bump does not fit there but does on the pin, as on a pad its line runs on from, it goes on the pin.
            if (under is [var (box, _), ..] && Math.Max(box.Width, box.Height) <= 2 * Math.Min(box.Width, box.Height)
                && (Fits((box.left + box.right) / 2, (box.top + box.bottom) / 2) || !Fits(pin.X, pin.Y)))
                (at, region) = (((box.left + box.right) / 2, (box.top + box.bottom) / 2), box);
            Take(at.Item1, at.Item2, region.AsPath(), pin.Name);
        }
        return pads;

        void Take(long x, long y, Path64 region, string? name)
        {
            var box = Clipper.GetBounds(region);
            var middle = new Point64(x, y);
            if (taken.Any(t => Contains(t.Box, x, y) && Clipper.PointInPolygon(middle, t.Region) != PointInPolygonResult.IsOutside)) return;
            taken.Add((box, region));
            if (bumped.Any(r => Clipper.PointInPolygon(middle, r) == PointInPolygonResult.IsInside)) return;
            name ??= pins.FirstOrDefault(p => Contains(box, p.X, p.Y))?.Name;
            var plan = new Path64(Clipper.Ellipse(middle, radius, radius, 64));
            pads.Add(new Pad(string.IsNullOrEmpty(name) ? $"{x / (double)cell.DbuPerMicron:0.###}, {y / (double)cell.DbuPerMicron:0.###} µm" : name, x, y,
                             Fits(x, y), Bumps.ClosedCoat(tech, on, faces, [plan])));
        }

        bool Fits(long x, long y)
            => Math.Abs(Clipper.Area(Clipper.Difference([new Path64(Clipper.Ellipse(new Point64(x, y), radius, radius, 64))], metal, FillRule.NonZero))) <= 0.001 * Math.PI * radius * radius;

        static bool Contains(Rect64 box, long x, long y) => x >= box.left && x <= box.right && y >= box.top && y <= box.bottom;
        static IEnumerable<Path64> Rings(Paths64 paths) => paths.Where(p => p.Count > 2 && Clipper.IsPositive(p));
    }

    /// <summary>A bump on each pad that fits it, in the cell's own frame.</summary>
    public static IReadOnlyList<LayoutShape> Shapes(IReadOnlyList<Pad> pads, TechBump type, int dbuPerMicron)
        => [.. pads.Where(p => p.Fits).Select(p => new CircleShape { Layer = type.Layer, Cx = p.X, Cy = p.Y, R = Radius(type.DiameterDbu, dbuPerMicron) })];

    /// <summary>The same bumps drawn in the layout that places the cell, each on a land of its own, for a cell that is not to be changed.</summary>
    /// <param name="type">Of the layout's technology, built on the copper under the part.</param>
    public static IReadOnlyList<LayoutShape> ShapesUnder(IReadOnlyList<Pad> pads, TechBump type, LayoutInstance placed, Technology host, int dbuPerMicron)
    {
        var shapes = new List<LayoutShape>();
        var roles = placed.Side == PlacementSide.Bottom ? SurfaceRoles.For(host).Bottom : SurfaceRoles.For(host).Top;
        var on = BumpTypes.ConductorOf(host, type);
        bool outer = ReferenceEquals(on, BumpTypes.OuterConductor(host, placed.Side));   // no mask is over the floor of a cavity
        for (int r = 0; r < Math.Max(1, placed.Rows); r++)
            for (int c = 0; c < Math.Max(1, placed.Cols); c++)
                foreach (var pad in pads.Where(p => p.Fits))
                {
                    var (x, y) = LayoutInstanceTransform.TransformPoint(pad.X, pad.Y, placed, r, c);
                    shapes.Add(new CircleShape { Layer = type.Layer, Cx = x, Cy = y, R = Radius(type.DiameterDbu, dbuPerMicron) });
                    long land = Radius(type.LandDbu ?? type.DiameterDbu, dbuPerMicron);
                    if (on is { DrawingLayers: [var metal, ..] }) shapes.Add(new CircleShape { Layer = metal, Cx = x, Cy = y, R = land });
                    if (outer && roles.Soldermask is { } mask) shapes.Add(new CircleShape { Layer = mask, Cx = x, Cy = y, R = land });
                }
        return shapes;
    }

    /// <summary>Whether a bump drawn in the layout that places the cell is on this pad, as <see cref="ShapesUnder"/> draws them.</summary>
    public static bool IsBumpedUnder(Pad pad, LayoutInstance placed, LayoutView host, Technology tech)
    {
        var on = ChipCells.ConductorUnder(tech, placed)?.Name;
        var layers = tech.Bumps.Where(b => b.On == on).Select(b => b.Layer).ToHashSet();
        var (x, y) = LayoutInstanceTransform.TransformPoint(pad.X, pad.Y, placed, 0, 0);
        return host.Shapes.Any(s => layers.Contains(s.Layer) && LayoutGeometry.BboxOf(s) is var b && x >= b.MinX && x <= b.MaxX && y >= b.MinY && y <= b.MaxY);
    }

    private static long Radius(long stackDbu, int dbuPerMicron) => (long)Math.Round(stackDbu * (double)dbuPerMicron / LayoutUnits.DefaultDbuPerMicron / 2);
}
