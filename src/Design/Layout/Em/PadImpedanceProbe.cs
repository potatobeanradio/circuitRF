// "What is this pad?" — the right-click Trace Impedance on a pad (2026-12-26). A pad has no straight run to measure, so its size comes
// from its own outline and not from the copper it is joined to; everything after that is the trace's: the same cut, the same solve.
//
// Which copper is a pad is said by what drew it: a placed part's pin standing on a shape, a Gerber pad attribute, a pin of the cell
// being edited, or an opening in the coat over it. A board drawing often says none of these, so a compact shape is a pad too, unless it is
// a piece of a line: copper as wide as itself runs on from it, or a pin stands at each end. That is looser than what a bump or a bond wire
// lands on (BondPads), and it can be: nothing is built on the answer.
//
// The capacitance is of the whole pad. One cut gives a strip's capacitance per length, plates and the fringe of two edges; the cut the
// other way gives the other two. Their sum counts the plates twice, so they are taken off once.

using Clipper2Lib;
using CircuitRF.Design.Layout.Drc;
using CircuitRF.Design.Layout.Extraction;
using CircuitRF.Design.Layout.Footprints;
using CircuitRF.Engine.Mom;

namespace CircuitRF.Design.Layout.Em;

/// <summary>A pad under a point.</summary>
/// <param name="Name">Its part and pin, <c>R1.2</c>; empty when the drawing names none.</param>
public sealed record LayoutPad(string Name, LayerKey Layer)
{
    /// <summary>Its own copper, without what is joined to it. DBU.</summary>
    internal Path64 Outline { get; init; } = [];
}

/// <summary>What is said of a pad beyond its cut. SI.</summary>
/// <param name="LengthM">Across the cut, the way the current runs.</param>
/// <param name="CapacitanceF">The whole pad's, to everything around it.</param>
/// <param name="WithEnds">It has the fringe at the pad's two ends; false where the ground there differs and it could not be added.</param>
/// <param name="Turned">The cut was turned a quarter from the way it is taken by itself.</param>
public sealed record PadReading(string Name, double LengthM, double CapacitanceF, bool WithEnds, bool Turned);

public static class PadImpedanceProbe
{
    /// <summary>The longest a shape with no pin may be, in widths, and still be taken for a pad.</summary>
    private const double MostAspect = 4;

    // ── which copper is a pad ───────────────────────────────────────────────────────────────────

    /// <summary>
    /// The pad the drawing names at a point: on <paramref name="preferred"/> where there is one, else on the highest visible conductor.
    /// </summary>
    /// <param name="near">The layout with only the placements near the point: they are flattened.</param>
    /// <param name="clayPath">Where it was read from, which its cell references are relative to.</param>
    /// <param name="around">The layout with what is in a box, for what joins a shape nothing marks; <paramref name="near"/> is all of it otherwise.</param>
    public static LayoutPad? PadAt(LayoutView near, string? clayPath, string cellDir, Technology tech,
        Func<string?, string, TechResolution>? resolveTechAt, long x, long y, LayerKey? preferred, Func<LayerKey, bool>? visible = null,
        Func<Bbox, LayoutView>? around = null)
    {
        var order = Conductors(tech);
        var flat = LayoutDesignFlatten.FlattenTagged(near, cellDir, tech, resolveTechAt, null);
        if (flat.ExceedsCeiling) return null;

        // Every pin with the placement it belongs to, "" for the cell's own
        var pins = near.Pins.Select(p => (Path: "", p.Name, p.X, p.Y, p.Layer, Named: p.Name)).ToList();
        var origins = new List<PlacedPinOrigin>();
        var placed = PlacedPins.Of(near, clayPath, tech, PinNaming.ArtworkOnly, origins: origins, scope: PlacementScope.EveryPlacement);
        for (int i = 0; i < placed.Count; i++)
        {
            var inst = near.Instances[origins[i].Instance];
            string name = string.Join(".", new[] { placed[i].Refdes, placed[i].Pin }.Where(s => s is { Length: > 0 }));
            pins.Add((LayoutDesignFlatten.PathOf(inst, origins[i].Instance), placed[i].Pin ?? "", placed[i].X, placed[i].Y, origins[i].Layer, name));
        }

        var found = new List<(LayerKey Layer, string Name, Paths64 Copper)>();
        var lines = new HashSet<LayoutShape>(ReferenceEqualityComparer.Instance);
        foreach (var (shape, path, _) in flat.Shapes)
        {
            if (shape is LabelShape or BitmapShape || !LayoutGeometry.BboxOf(shape).Contains(x, y)) continue;
            foreach (var (layer, copper) in CopperOf(shape, tech, order))
            {
                if (!Regions.Contains(copper, x, y)) continue;
                if (shape.Pin is { Length: > 0 } pin) { found.Add((layer, shape.Component is { Length: > 0 } c ? $"{c}.{pin}" : pin, copper)); continue; }
                var on = pins.Where(p => p.Path == path && (p.Layer == layer || shape is ViaShape) && Regions.Contains(copper, p.X, p.Y)).ToList();
                if (on.Count == 0) continue;
                // A line's shape carries a pin at each end, on its edge. A pad two pins share has them well inside it.
                bool Inside((string, string, long X, long Y, LayerKey, string) p)
                {
                    double reach = 0.1 * Math.Sqrt(copper.Sum(Clipper.Area));
                    return new[] { (1, 0), (-1, 0), (0, 1), (0, -1) }.All(d => Regions.Contains(copper, p.X + (long)(d.Item1 * reach), p.Y + (long)(d.Item2 * reach)));
                }
                if (on.Select(p => p.Name).Distinct().Count() == 1 || on.All(Inside)) found.Add((layer, on.MinBy(p => Math.Pow(p.X - x, 2) + Math.Pow(p.Y - y, 2)).Named, copper));
                else lines.Add(shape);
            }
        }
        if (found.Count == 0)
        {
            List<LayoutShape> shapes = [.. flat.Shapes.Select(t => t.Shape)];
            return OpenedPadAt(shapes, tech, near.DbuPerMicron, x, y, preferred, visible) ?? UnmarkedPadAt();

            LayoutPad? UnmarkedPadAt()
            {
                // On the copper the click means, and no other: a trace over an inner pad is a trace
                var here = shapes.Where(s => s is not (LabelShape or BitmapShape) && LayoutGeometry.BboxOf(s).Contains(x, y))
                                 .SelectMany(s => CopperOf(s, tech, order)).Where(c => visible?.Invoke(c.Layer) != false && Regions.Contains(c.Copper, x, y))
                                 .Select(c => c.Layer).Distinct().ToList();
                if (here.Count == 0) return null;
                var on = here.OrderBy(l => l == preferred ? 0 : 1).ThenBy(l => order[l]).First();
                if (DrawnPadAt([.. shapes.Where(s => s is not ViaShape && !lines.Contains(s))], tech, near.DbuPerMicron, x, y, on) is not { } pad) return null;
                double sliver = Sliver(BoxOf(pad.Outline), near.DbuPerMicron);
                var b = Clipper.GetBounds(pad.Outline);
                long reach = (long)Math.Ceiling(2 * sliver);
                var beside = around is null ? flat
                    : LayoutDesignFlatten.FlattenTagged(around(new Bbox(b.left - reach, b.top - reach, b.right + reach, b.bottom + reach)), cellDir, tech, resolveTechAt, null);
                if (beside.ExceedsCeiling) return null;
                var copper = Clipper.Union([.. beside.Shapes.Where(t => t.Shape is not (LabelShape or BitmapShape)).SelectMany(t => CopperOf(t.Shape, tech, order))
                                                     .Where(c => c.Layer == on).SelectMany(c => c.Copper)], LayoutClipper.Rule);
                return RunsOn(pad.Outline, copper, sliver) ? null : pad;
            }
        }

        var at = found.Select(f => f.Layer).Distinct().OrderBy(l => l == preferred && visible?.Invoke(l) != false ? 0 : visible?.Invoke(l) == false ? 2 : 1)
                      .ThenBy(l => order[l]).First();
        if (visible?.Invoke(at) == false) return null;
        var here = found.Where(f => f.Layer == at).ToList();
        // One pin may be drawn in pieces; another part's pad over the same copper is not one of them
        string named = here[0].Name;
        return Made(named, at, here.Where(f => f.Name == named).Select(f => f.Copper), x, y);
    }

    /// <summary>Whether any conductor has a coat with openings: where one is over metal, that metal is a pad.</summary>
    public static bool HasOpenings(Technology tech)
        => tech.Stackup.Layers.Any(l => l.Kind == StackupKind.Conductor && Bumps.Coats(tech, l).Any(c => InsideParts.OpeningsOf(tech, c).Count > 0));

    /// <summary>The metal under a compact opening in the coat: the shape drawn there, or what shows through where that shape is more than the pad.</summary>
    private static LayoutPad? OpenedPadAt(IReadOnlyList<LayoutShape> shapes, Technology tech, int dbuPerMicron, long x, long y, LayerKey? preferred, Func<LayerKey, bool>? visible)
    {
        var faces = new Lazy<InsideParts.BoardFaces>(() => new InsideParts.BoardFaces(tech, shapes, dbuPerMicron));
        foreach (var on in tech.Stackup.Layers.Where(l => l.Kind == StackupKind.Conductor).OrderBy(l => preferred is { } first && l.DrawingLayers.Contains(first) ? 0 : 1))
        {
            var open = Bumps.Coats(tech, on).SelectMany(c => InsideParts.OpeningsOf(tech, c)).Distinct().ToList();
            if (open.Count == 0 || !shapes.Any(s => open.Contains(s.Layer))) continue;
            var over = Clipper.Union([.. open.SelectMany(faces.Value.Each).SelectMany(p => p)], LayoutClipper.Rule);
            foreach (var layer in on.DrawingLayers.Where(l => visible?.Invoke(l) != false))
            {
                var shown = Clipper.Intersect(over, Clipper.Union([.. faces.Value.Each(layer).SelectMany(p => p)], LayoutClipper.Rule), LayoutClipper.Rule);
                if (Made("", layer, [shown], x, y) is not { } pad || BoxOf(pad.Outline) is var box && box.Long > MostAspect * box.Short) continue;
                return DrawnPadAt(shapes, tech, dbuPerMicron, x, y, layer) ?? pad;
            }
        }
        return null;
    }

    /// <summary>
    /// The compact shape drawn at a point, for artwork whose pads are not marked: no path, no hole in it, and no longer than four widths.
    /// </summary>
    public static LayoutPad? DrawnPadAt(IReadOnlyList<LayoutShape> shapes, Technology tech, int dbuPerMicron, long x, long y, LayerKey layer)
    {
        var order = Conductors(tech);
        LayoutPad? best = null;
        double least = double.MaxValue;
        foreach (var shape in shapes)
        {
            if (shape is PathShape or LabelShape or BitmapShape || !LayoutGeometry.BboxOf(shape).Contains(x, y)) continue;
            foreach (var (on, copper) in CopperOf(shape, tech, order))
            {
                if (on != layer || HasHole(shape) || !Regions.Contains(copper, x, y)) continue;
                double area = copper.Sum(Clipper.Area);
                if (area >= least || Made("", layer, [copper], x, y) is not { } pad) continue;
                var box = BoxOf(pad.Outline);
                if (box.Long > MostAspect * box.Short || box.Long > TraceImpedanceProbe.WindowHalfMicrons * dbuPerMicron) continue;
                if (Math.Abs(Clipper.Area(pad.Outline)) < 0.6 * box.Long * box.Short) continue;   // a pour, or a trace drawn as an outline
                (best, least) = (pad, area);
            }
        }
        return best;
    }

    private static bool HasHole(LayoutShape shape) => shape is PolygonShape { Holes.Count: > 0 } or CurveShape { Holes.Count: > 0 };

    private static Dictionary<LayerKey, int> Conductors(Technology tech)
    {
        var order = new Dictionary<LayerKey, int>();
        foreach (var l in tech.Stackup.Layers.Where(l => l.Kind == StackupKind.Conductor))
            foreach (var key in l.DrawingLayers) order.TryAdd(key, order.Count);
        return order;
    }

    /// <summary>What a shape draws on each conductor, a drill through it filled: its pin stands in the hole.</summary>
    private static List<(LayerKey Layer, Paths64 Copper)> CopperOf(LayoutShape shape, Technology tech, Dictionary<LayerKey, int> conductors)
    {
        var list = new List<(LayerKey, Paths64)>();
        if (shape is ViaShape || conductors.ContainsKey(shape.Layer))
            DrcRegions.Expand(shape, tech, _ => long.MaxValue, (layer, _, paths) => { if (conductors.ContainsKey(layer)) list.Add((layer, [.. paths.Where(Clipper.IsPositive)])); });
        return list;
    }

    /// <summary>The outline holding the point; a drill through the pad is no part of it.</summary>
    private static LayoutPad? Made(string name, LayerKey layer, IEnumerable<Paths64> copper, long x, long y)
    {
        var all = Clipper.Union([.. copper.SelectMany(p => p)], LayoutClipper.Rule);
        var ring = all.Where(p => Clipper.IsPositive(p) && Clipper.PointInPolygon(new Point64(x, y), p) != PointInPolygonResult.IsOutside)
                      .MaxBy(p => Clipper.Area(p));
        return ring is null ? null : new LayoutPad(name, layer) { Outline = ring };
    }

    // ── its shape ───────────────────────────────────────────────────────────────────────────────

    /// <summary>The smallest box round an outline: its middle, the way its long side runs, and its two sides.</summary>
    private readonly record struct Box(double X, double Y, double Ax, double Ay, double Long, double Short, bool Round);

    private static Box BoxOf(Path64 ring)
    {
        Box best = default;
        double least = double.MaxValue;
        void Try(double ax, double ay)
        {
            double a0 = double.MaxValue, a1 = double.MinValue, b0 = double.MaxValue, b1 = double.MinValue;
            foreach (var p in ring)
            {
                double a = p.X * ax + p.Y * ay, b = p.Y * ax - p.X * ay;
                (a0, a1, b0, b1) = (Math.Min(a0, a), Math.Max(a1, a), Math.Min(b0, b), Math.Max(b1, b));
            }
            double la = a1 - a0, lb = b1 - b0;
            if (la * lb >= 0.999 * least) return;   // square to the axes where it makes no difference
            least = la * lb;
            double ma = 0.5 * (a0 + a1), mb = 0.5 * (b0 + b1);
            var (x, y) = (ma * ax - mb * ay, ma * ay + mb * ax);
            best = la >= lb ? new(x, y, ax, ay, la, lb, false) : new(x, y, -ay, ax, lb, la, false);
        }
        Try(1, 0);
        double around = Clipper2Lib.Clipper.GetBounds(ring) is var r ? 2.0 * (r.Width + r.Height) : 0;
        for (int i = 0; i < ring.Count; i++)
        {
            var (p, q) = (ring[i], ring[(i + 1) % ring.Count]);
            double dx = q.X - p.X, dy = q.Y - p.Y, l = Math.Sqrt(dx * dx + dy * dy);
            if (l > 0.02 * around) Try(dx / l, dy / l);
        }
        bool round = best.Long < 1.02 * best.Short && Math.Abs(Math.Abs(Clipper.Area(ring)) / least - Math.PI / 4) < 0.01;
        return best with { Round = round };
    }

    /// <summary>How far outside a pad what joins it is looked for.</summary>
    private static double Sliver(Box box, int dbuPerMicron) => Math.Max(1.0 * dbuPerMicron, 0.01 * box.Short);

    /// <summary>Whether copper as wide as the shape's own side runs on from it: it is a piece of a trace, or of a pour.</summary>
    private static bool RunsOn(Path64 ring, Paths64 copper, double sliver)
    {
        var box = BoxOf(ring);
        return Necks(box, ring, copper, sliver).Any(n => n.Width >= 0.9 * (n.AtEnd ? box.Short : box.Long));
    }

    /// <summary>What joins a pad's outline: the width of each, whether it is at an end of the long side, and which way it lies.</summary>
    private static IEnumerable<(double Width, bool AtEnd, double Dx, double Dy)> Necks(Box box, Path64 ring, Paths64 copper, double sliver)
    {
        var grown = Clipper.InflatePaths([ring], sliver, JoinType.Miter, EndType.Polygon);
        var beside = Clipper.Difference(Clipper.Intersect(Clipper.RectClip(Clipper.GetBounds(grown), copper), grown, LayoutClipper.Rule), [ring], LayoutClipper.Rule);
        foreach (var neck in beside.Where(Clipper.IsPositive))
        {
            double width = Clipper.Area(neck) / sliver;
            if (width < 0.02 * box.Short) continue;
            var n = Clipper.GetBounds(neck).MidPoint();
            double dx = n.X - box.X, dy = n.Y - box.Y;
            yield return (width, Math.Abs(dx * box.Ax + dy * box.Ay) / box.Long >= Math.Abs(dy * box.Ax - dx * box.Ay) / box.Short, dx, dy);
        }
    }

    /// <summary>The way the current runs through the pad: in from the side its trace joins, or along it where none does.</summary>
    private static (double X, double Y) Along(Box box, Path64 ring, TraceCopper copper, double sliver)
    {
        double along = 0, across = 0, most = 0;
        (double X, double Y) entry = (box.Ax, box.Ay);
        foreach (var (width, atEnd, dx, dy) in Necks(box, ring, copper.Paths, sliver))
        {
            if (atEnd) along += width; else across += width;
            if (width <= most) continue;
            most = width;
            double l = Math.Sqrt(dx * dx + dy * dy);
            if (l > 0) entry = (dx / l, dy / l);
        }
        if (box.Round) return entry;
        return across > along ? (-box.Ay, box.Ax) : (box.Ax, box.Ay);
    }

    // ── the reading ─────────────────────────────────────────────────────────────────────────────

    /// <summary>The cut across <paramref name="pad"/>, its impedance and the pad's capacitance, or why there is none.</summary>
    /// <param name="shapes">The flattened artwork.</param>
    /// <param name="turned">Take the cut the other way.</param>
    public static TraceImpedanceResult Probe(IReadOnlyList<LayoutShape> shapes, Technology tech, int dbuPerMicron, LayoutPad pad,
        LayoutUnit displayUnit = LayoutUnit.Um, bool turned = false, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(pad);
        if (dbuPerMicron <= 0) dbuPerMicron = LayoutUnits.DefaultDbuPerMicron;
        string called = pad.Name.Length > 0 ? $"Pad {pad.Name}" : "This pad";
        TraceImpedanceResult Refused(string why) => TraceImpedanceResult.Refused(why) with { Pad = new(pad.Name, 0, 0, false, turned) };

        var (stack, bands, bandOf, stackRefusal) = TraceStack.StackOf(tech, shapes);
        if (stackRefusal is not null) return Refused(stackRefusal);
        if (!bandOf.TryGetValue(pad.Layer, out var signal)) return Refused($"{called} is on no conductor of the stackup.");

        var box = BoxOf(pad.Outline);
        long half = (long)Math.Max(TraceImpedanceProbe.WindowHalfMicrons * dbuPerMicron, 4 * box.Long);
        var near = TraceImpedanceProbe.Gather(shapes, tech, bandOf, (long)box.X, (long)box.Y, half);
        ct.ThrowIfCancellationRequested();
        var ctx = new TraceStack { Stack = stack, Bands = bands, BandOf = bandOf, Copper = near.Copper, Tech = tech, DbuPerMicron = dbuPerMicron };
        if (!ctx.Copper.TryGetValue(signal.Index, out var merged)) return Refused($"There is no copper at {called}.");

        var own = new TraceCopper([pad.Outline]);
        var (vx, vy) = Along(box, pad.Outline, merged, Sliver(box, dbuPerMicron));
        double limit = half - 0.5 * box.Long - 1;

        // Is it ground itself? Asked of the cut square to its trace, whichever way it is shown: copper of its own net is under it, over it
        // or on both sides of it. On one side only, that is its trace passing by.
        var pieces = CopperPieces.Build(near.Shapes, tech);
        int net = pieces.PieceAt((long)Math.Round(box.X), (long)Math.Round(box.Y), pad.Layer);
        foreach (var v in pad.Outline)   // a drill may be at its middle
            if (net < 0) net = pieces.PieceAt((long)Math.Round(box.X + 0.95 * (v.X - box.X)), (long)Math.Round(box.Y + 0.95 * (v.Y - box.Y)), pad.Layer);
        if (net >= 0 && JoinedTo(ctx, own, merged, signal, box, vx, vy, limit, (x, y, k) => pieces.PieceAt(x, y, k) == net) is { } to)
            return Refused($"{called} is joined to {to}, so it has no impedance of its own.");

        // The rest of its net is at its own potential, so none of it is a return
        if (net >= 0)
        {
            var others = new List<LayoutShape>();
            for (int i = 0; i < near.Shapes.Count; i++) if (pieces.PieceOfShape(i) != net) others.Add(near.Shapes[i]);
            ctx = new TraceStack { Stack = stack, Bands = bands, BandOf = bandOf, Tech = tech, DbuPerMicron = dbuPerMicron,
                                   Copper = TraceImpedanceProbe.Gather(others, tech, bandOf, (long)box.X, (long)box.Y, half).Copper };
        }

        if (turned) (vx, vy) = (-vy, vx);
        double ux = vy, uy = -vx;
        if (own.ChordAt(box.X, box.Y, vx, vy) is not { } through || own.ChordAt(box.X, box.Y, ux, uy) is not { } strip)
            return Refused($"{called} has no copper at its middle, so it has no single width.");
        // A round one is flattened, and a chord between two of its corners is short of its diameter
        if (box.Round) (through, strip) = (through with { T0 = -box.Long / 2, T1 = box.Long / 2 }, strip with { T0 = -box.Long / 2, T1 = box.Long / 2 });
        double length = through.T1 - through.T0, width = strip.T1 - strip.T0, mid = 0.5 * (strip.T0 + strip.T1);
        double cx = box.X, cy = box.Y;
        var cut = TraceCrossSection.Cut(ctx, signal, cx, cy, ux, uy, strip.T0, strip.T1, limit, 1);
        if (cut.Refusal is not null) return Refused($"{called} has no return conductor: no copper under it, over it or beside it.");

        var (c1, c0, unsolved) = TraceCrossSection.Solve(ctx, cut, ct);
        if (unsolved is not null) return Refused($"The cross-section of {called} could not be solved: {unsolved}");

        var flags = new List<string>();
        var warnings = new List<string>();
        void Warn(string tag, string said) { flags.Add(tag); warnings.Add(said); }
        if (cut.LowerRef is null && cut.Below.Count > 0) Warn("no ground under the pad", $"No layer below {called} covers its width.");
        if (cut.StackupBottomUsed) Warn("stackup bottom used as ground", "No copper is drawn under the pad, so the stackup's own bottom was taken as ground.");
        foreach (var (band, share) in cut.SkippedBelow.Take(1).Concat(cut.SkippedAbove.Take(1)))
            if (share > 0.005) Warn($"{band.Layer.Name} covers only {share:P0} of the width", $"'{band.Layer.Name}' covers only {share:P0} of the pad's width.");
        foreach (var reference in new[] { cut.LowerRef, cut.UpperRef })
            if (reference is not null && !ReferenceEquals(reference, cut.ImpliedBelow)
                && new[] { -0.4, 0.4 }.Any(k => TraceCrossSection.Coverage(ctx, reference, box.X + k * length * vx, box.Y + k * length * vy, ux, uy,
                                                                          -0.4 * width, 0.4 * width) < TraceCrossSection.FullCoverage))
                Warn($"{reference.Layer.Name} is not under or over all of the pad", $"'{reference.Layer.Name}' stops short of the pad's end, or has an opening there.");

        double metres = ctx.MetresPerDbu, area = Math.Abs(Clipper.Area(pad.Outline)) * metres * metres;
        var section = TraceSection.Of(ctx, cut, ux, uy);
        section.LengthM = length * metres;
        double capacitance = c1 * area / (width * metres);
        bool ends = false;
        // Copper under part of it is a plate of its own, which the two references say nothing of
        static bool Partly(TraceCut c) => c.SkippedBelow.Concat(c.SkippedAbove).Any(b => b.Cov > 0.005);
        if (!Partly(cut) && TraceCrossSection.Cut(ctx, signal, box.X, box.Y, vx, vy, through.T0, through.T1, limit, 1) is { Refusal: null } other && !Partly(other)
            && ReferenceEquals(other.LowerRef, cut.LowerRef) && ReferenceEquals(other.UpperRef, cut.UpperRef) && other.Plane == cut.Plane
            && TraceCrossSection.Solve(ctx, other, ct) is { Refusal: null } solved
            && solved.C * area / (length * metres) - Plates(section) * area is > 0 and var fringe)
            (capacitance, ends) = (capacitance + fringe, true);

        return new TraceImpedanceResult
        {
            Z0Ohms = TraceCrossSection.Z0(c1, c0),
            Eeff = c1 / c0,
            WidthM = width * metres,
            GapLeftM = cut.GapL * metres, GapRightM = cut.GapR * metres,
            HeightBelowM = cut.HBelow, HeightAboveM = cut.HAbove,
            SignalLayer = signal.Layer.Name,
            ReferenceBelow = cut.LowerRef?.Layer.Name ?? (cut.Plane ? "stackup bottom ground" : null),
            ReferenceAbove = cut.UpperRef?.Layer.Name,
            Configuration = cut.Configuration,
            AxisAngleDeg = (Math.Atan2(vy, vx) * 180 / Math.PI + 360) % 180,
            SectionLengthM = length * metres,
            CentreX = (long)Math.Round(cx + mid * ux), CentreY = (long)Math.Round(cy + mid * uy),
            GroundedConductors = cut.Grounded,
            Warnings = warnings, Flags = flags,
            DisplayUnit = displayUnit, DbuPerMicron = dbuPerMicron,
            Section = section, CutUx = ux, CutUy = uy,
            Pad = new(pad.Name, length * metres, capacitance, ends, turned),
        };
    }

    /// <summary>What of its own net a pad has for a ground, in words, or null.</summary>
    private static string? JoinedTo(TraceStack ctx, TraceCopper own, TraceCopper merged, CrossSectionExtractor.Band signal, Box box, double vx, double vy,
        double limit, Func<long, long, LayerKey, bool> ofItsNet)
    {
        double ux = vy, uy = -vx, length = own.ChordAt(box.X, box.Y, vx, vy) is { } t ? t.T1 - t.T0 : box.Long;
        // Off its middle where a spoke or a trace joins it there, so that the cut meets the gap beside it
        (double X, double Y, double A, double B)? at = null;
        double least = double.MaxValue;
        foreach (double k in new[] { 0, 0.25, -0.25, 0.35, -0.35 })
        {
            double x = box.X + k * length * vx, y = box.Y + k * length * vy;
            if (own.ChordAt(x, y, ux, uy) is not { } c) continue;
            double more = merged.ChordAt(x, y, ux, uy) is { } m ? Math.Max(0, c.T0 - m.T0) + Math.Max(0, m.T1 - c.T1) : 0;
            if (more < least - 0.01 * box.Short) (least, at) = (more, (x, y, c.T0, c.T1));
        }
        if (at is not { } p) return null;
        var cut = TraceCrossSection.Cut(ctx, signal, p.X, p.Y, ux, uy, p.A, p.B, limit, 1);
        bool On(CrossSectionExtractor.Band? band, double u) => band is not null && band.Layer.DrawingLayers.Any(
            k => ofItsNet((long)Math.Round(p.X + u * ux), (long)Math.Round(p.Y + u * uy), k));
        double mid = 0.5 * (p.A + p.B);
        return On(cut.LowerRef, mid) ? $"'{cut.LowerRef!.Layer.Name}' under it"
             : On(cut.UpperRef, mid) ? $"'{cut.UpperRef!.Layer.Name}' over it"
             : cut.GapL is { } l && On(signal, p.A - l - 1) && cut.GapR is { } r && On(signal, p.B + r + 1) ? "the copper beside it" : null;
    }

    /// <summary>The parallel plates under and over a strip, F/m²: the dielectrics between in series.</summary>
    private static double Plates(TraceSection s)
    {
        double Between(double from, double to)
        {
            double over = 0;
            foreach (var r in s.Regions) over += Math.Max(0, Math.Min(to, r.YTop) - Math.Max(from, r.YBottom)) / Math.Max(1, r.Material.EpsR);
            return over > 0 ? EmConstants.Eps0 / over : 0;
        }
        return (s.HeightBelowM is { } below ? Between(s.SignalBottomM - below, s.SignalBottomM) : 0)
             + (s.HeightAboveM is { } above ? Between(s.SignalTopM, s.SignalTopM + above) : 0);
    }
}
