using Clipper2Lib;
using CircuitRF.Core.Devices;
using CircuitRF.Design.PCellDesigner;
using CircuitRF.Design.Schematic;

namespace CircuitRF.Design.Layout.PCells;

/// <summary>One ground pour <see cref="GroundPourPlanner"/> proposes: the copper to draw on
/// <paramref name="DrawingLayer"/>, which is <paramref name="Ground"/>'s drawing layer.</summary>
/// <param name="Shapes">The pour, with a clearance hole around every via that passes through the plane. More than one
/// shape only when clearances split the rectangle. Each carries <see cref="GroundArtwork.PourTag"/>.</param>
/// <param name="Lines">How many placed microstrip instances return through this plane.</param>
/// <param name="ViaClearances">How many vias passing through the plane were given a clearance hole — drawn vias,
/// with <see cref="GroundPourPlanner.ViaClearanceMicrons"/> round their pad, and placed VIA components, with
/// their own antipad.</param>
/// <param name="ViasJoined">How many vias the designer drew END on the plane inside the pour, and so are joined to it.
/// A layout carries no nets to tell a ground via from a signal via landing on that layer, so these are counted for the
/// designer to check rather than guessed at.</param>
/// <param name="MarginDbu">How far the pour reaches beyond the lines' own artwork (zero when a board outline bounds it).</param>
/// <param name="Replaces">The generated pour already on this layer, which this one replaces.</param>
/// <param name="GroundVias">How many of Update Layout's own ground vias (<see cref="GroundArtwork"/>), and of the VIAGND
/// components landing on this plane, the pour joins — known to be ground, so never cut and never counted in <paramref name="ViasJoined"/>.</param>
/// <param name="BoundedByOutline">The pour fills the board outline rather than a margin round the artwork.</param>
/// <param name="MarginHeights">The margin it was asked for, in substrate heights (R-dfr22-3-4).</param>
public sealed record GroundPour(
    StackupLayer Ground, LayerKey DrawingLayer, IReadOnlyList<LayoutShape> Shapes,
    int Lines, int ViaClearances, int ViasJoined, long MarginDbu,
    IReadOnlyList<LayoutShape>? Replaces = null, int GroundVias = 0, bool BoundedByOutline = false,
    double MarginHeights = GroundPourPlanner.DefaultMarginHeights)
{
    /// <summary>The lines whose <c>Cutout</c> opens this plane.</summary>
    public IReadOnlyList<string> Cutouts { get; init; } = [];
}

/// <summary>A region a ground conductor has to cover besides the microstrip lines — a ground via and the part it
/// grounds (<see cref="GroundArtwork"/>) — with the substrate height its margin is taken in.</summary>
public sealed record GroundPourRegion(StackupLayer Ground, Bbox Region, double SubstrateHeightMeters);

/// <summary>What a plan proposes, and the ground conductors it left alone because the designer has drawn on them.</summary>
public sealed record GroundPourOutcome(IReadOnlyList<GroundPour> Pours, IReadOnlyList<StackupLayer> LeftAlone)
{
    /// <summary>Each line whose <c>Cutout</c> is in a plane the designer drew, and so was not cut.</summary>
    public IReadOnlyList<(string Line, StackupLayer Ground)> NotCut { get; init; } = [];
}

/// <summary>
/// The ground plane a layout's microstrip lines return through, drawn as artwork (designer feedback round 10).
///
/// <para><b>Why a planner and not the line generator.</b> A microstrip's generated artwork is its LINE: the ground it
/// returns through is the stackup's plane, and no generator draws it. One plane per line would overlap its neighbours
/// and run straight through the via a layer change puts at a line's end, shorting it. So the plane is ONE pour per
/// ground conductor, covering every placed microstrip that returns through it, with a clearance hole cut around every
/// via that passes through the plane. It is computed from where the lines ARE, and since designer feedback round 11
/// it is GENERATED copper (<see cref="LayoutShape.Generated"/>) that every Update Layout and Draw Ground Pour redraws
/// (<see cref="GroundArtwork"/>) — Update Layout places new lines on a grid the designer then rearranges, and a
/// redrawn pour follows them where one drawn once would not.</para>
///
/// <para><b>What it does not know.</b> A via's clearance is <see cref="ViaClearanceMicrons"/> beyond its pad, a
/// default and said to be one; a via inside a placed cell is not seen (only the layout's own vias are); and a via
/// ending ON the plane is left joined to it and COUNTED, since without nets a ground via and a signal via landing on
/// that layer look the same.</para>
/// </summary>
public static class GroundPourPlanner
{
    /// <summary>The generators whose artwork is a microstrip line returning through a ground plane.</summary>
    public static readonly IReadOnlySet<string> MicrostripGenerators = new HashSet<string>(StringComparer.Ordinal)
    {
        MlinPCell.GeneratorId, CoupledLinePCells.McLinId, PassivePlanPCells.CoupledStripsId, MBendPCell.GeneratorId,
        MCurvePCell.GeneratorId,
        MMiterPCell.GeneratorId, MTeePCell.GeneratorId,
        MCrossPCell.GeneratorId, MTaperPCell.GeneratorId, MKlopfPCell.GeneratorId, MRadialPCell.GeneratorId,
        // Drawn metal is copper on the signal layer over the same plane (brief-pcd-3).
        MShapePCell.GeneratorId,
        // The planned passives (docs/design/rf-passives.md) are microstrip too: without them a ring reaching past its
        // lines, as the rat-race's half-turns do, was left off the plane.
        PassivePlanPCells.WilkinsonId, PassivePlanPCells.BranchLineId, PassivePlanPCells.RatRaceId,
        PassivePlanPCells.GyselId, PassivePlanPCells.BagleyId, PassivePlanPCells.TeeDividerId,
        PassivePlanPCells.CoupledLineCouplerId, PassivePlanPCells.LangeId, PassivePlanPCells.MarchandId,
        PassivePlanPCells.CoupledResonatorId,
        PassivePlanPCells.LadderId,
        PassivePlanPCells.SchiffmanId,
        PassivePlanPCells.DelayLineId,
        PassivePlanPCells.CoupledArrayId,
        PassivePlanPCells.ResistivePadId,
    };

    /// <summary>The clearance ring around a via's pad where it passes through the plane, µm. A default: no
    /// technology states an antipad yet.</summary>
    public const double ViaClearanceMicrons = 250;

    /// <summary>How far the pour reaches beyond the lines, in substrate heights, unless the workspace says otherwise
    /// (R-dfr22-3-4, the <c>.cws</c>'s <c>GroundPourMarginHeights</c>): a microstrip's field is confined to a few h
    /// either side of the strip, so five keeps the plane's edge out of it.</summary>
    public const double DefaultMarginHeights = 5;

    /// <summary>How far a pour bounded by the board outline is pulled back from the board's edge, µm: not at an edge the
    /// artwork reaches, such as a line run to the edge for a launch.</summary>
    public const double OutlinePullbackMicrons = 250;

    /// <summary>
    /// One pour per ground conductor that a placed microstrip returns through. <paramref name="onlyUndrawn"/> skips a
    /// conductor that carries the designer's own artwork: a plane the designer drew is theirs, and drawing another over
    /// it would fill the clearances they cut in it. Copper Update Layout generated (<see cref="LayoutShape.Generated"/>)
    /// is not the designer's, and is what a new pour replaces.
    /// </summary>
    public static IReadOnlyList<GroundPour> Plan(LayoutView view, Technology? technology, string layoutBaseDir,
                                                 bool onlyUndrawn = true, double marginHeights = DefaultMarginHeights)
        => Plan(view, technology, layoutBaseDir, view.Shapes, view.Instances, [], onlyUndrawn, marginHeights).Pours;

    /// <summary>
    /// The pours for <paramref name="shapes"/> and <paramref name="instances"/> as they WILL be — Update Layout plans
    /// before its command runs — plus the <paramref name="extra"/> regions its ground vias need covered (designer
    /// feedback round 11). A ground conductor named only by an extra region, with no line returning through it, is
    /// poured too: a ground via has to land on something. When the technology names a board outline and the layout
    /// draws one, the pour fills it, <see cref="OutlinePullbackMicrons"/> in from each edge that no artwork reaches; otherwise it reaches
    /// <paramref name="marginHeights"/> substrate heights beyond everything it covers — a workspace's choice, passed
    /// in, since a preference is an argument here.
    /// </summary>
    public static GroundPourOutcome Plan(LayoutView view, Technology? technology, string layoutBaseDir,
                                         IReadOnlyList<LayoutShape> shapes, IEnumerable<LayoutInstance> instances,
                                         IEnumerable<GroundPourRegion> extra, bool onlyUndrawn = true,
                                         double marginHeights = DefaultMarginHeights,
                                         IReadOnlyDictionary<string, PCellSnapshot>? snapshots = null)
    {
        if (technology is null) return new([], []);
        snapshots ??= view.PCellSnapshots;
        if (!(marginHeights >= 0) || !double.IsFinite(marginHeights)) marginHeights = DefaultMarginHeights;

        var byGround = new Dictionary<string, (StackupLayer Ground, Bbox Region, double MaxH, int Lines)>(StringComparer.Ordinal);
        var order = new List<string>();
        void Note(StackupLayer ground, Bbox bb, double h, int lines)
        {
            if (!byGround.TryGetValue(ground.Name, out var acc))
            {
                acc = (ground, Bbox.Empty, 0, 0);
                order.Add(ground.Name);
            }
            byGround[ground.Name] = (ground, acc.Region.Union(bb), Math.Max(acc.MaxH, h), acc.Lines + lines);
        }

        // brief-pcd-2: a cell that draws its own ground. Drawn by a part of this layout (an MSHAPE on the ground
        // conductor), that conductor gets no pour here at all; drawn inside a placed designed cell, the pour leaves the
        // cell's footprint on it to the cell's own ground (a slot stays a slot).
        var ownGround = new HashSet<string>(StringComparer.Ordinal);
        var holes = new Dictionary<string, Paths64>(StringComparer.Ordinal);
        var cutouts = new Dictionary<string, List<(string Line, Path64 Opening)>>(StringComparer.Ordinal);   // a line's own Cutout
        foreach (var inst in instances)
        {
            string cell = Path.GetFileName(inst.CellRef.TrimEnd('/', '\\'));
            if (!snapshots.TryGetValue(cell, out var snap)) continue;
            bool designed = snap.GeneratorId.StartsWith(PCellDesign.GeneratorPrefix, StringComparison.Ordinal);
            double cut = snap.Parameters.Real(LineFields.CutoutParameter, 0);
            if (!designed && !MicrostripGenerators.Contains(snap.GeneratorId) && !(cut > 0)) continue;
            var bb = CellHierarchy.InstanceBbox(inst, layoutBaseDir);
            if (bb.IsEmpty) continue;

            if (designed || snap.GeneratorId == MShapePCell.GeneratorId)
            {
                // By its contents: each conductor the cell draws on is a line's signal layer, or a ground it draws itself.
                var drawn = CopperByConductor(inst, layoutBaseDir, technology);
                var grounds = drawn.Keys.Select(c => GroundUnder(technology, c.Name, null).Ground).OfType<StackupLayer>()
                                   .Select(g => g.Name).ToHashSet(StringComparer.Ordinal);
                bool IsGround(StackupLayer c) => c.IsGroundReference || grounds.Contains(c.Name);
                foreach (var (conductor, footprint) in drawn.Where(kv => IsGround(kv.Key)))
                {
                    if (!designed) ownGround.Add(conductor.Name);
                    else (holes.TryGetValue(conductor.Name, out var h) ? h : holes[conductor.Name] = []).Add(Rect(footprint));
                }
                if (designed)
                {
                    foreach (var signal in drawn.Keys.Where(c => !IsGround(c)).OrderBy(c => c.Name, StringComparer.Ordinal))
                        if (GroundUnder(technology, signal.Name, null) is ({ } g, { } h)) Note(g, bb, h, 1);
                    continue;
                }
                if (drawn.Keys.Any(IsGround)) continue;   // drawn metal on the ground itself is no line over it
            }

            if (GroundUnder(technology, snap.SignalLayerNameOverride, snap.GroundLayerNameOverride) is not ({ } ground, { } height))
                continue;
            Note(ground, bb, height, 1);
            if (!(cut > 0) || Opening(inst, cut, layoutBaseDir, technology, view.DbuPerMicron) is not { } opening) continue;
            (cutouts.TryGetValue(ground.Name, out var cuts) ? cuts : cutouts[ground.Name] = []).Add((inst.SchematicId ?? cell, opening));
            // The pour goes round the opening, and the line returns through the plane that shows in it
            var open = Clipper.GetBounds(opening);
            var box = new Bbox(open.left, open.top, open.right, open.bottom);
            Note(ground, box, height, 0);
            if (LineFieldInjection.UnderPlane(technology, snap.SignalLayerNameOverride, snap.GroundLayerNameOverride) is { Next: { DrawingLayers.Count: > 0 } next } under)
                Note(next, box, height + under.HMeters, 1);
        }
        foreach (var r in extra)
            if (r.Ground.DrawingLayers.Count > 0 && !r.Region.IsEmpty) Note(r.Ground, r.Region, r.SubstrateHeightMeters, 0);

        // A hole in the board takes the plane with it, whatever the plane is at.
        var openings = order.Count == 0 ? []
                     : BoardShape.Grown(BoardShape.OpeningsOf(shapes, instances, layoutBaseDir, technology, view.DbuPerMicron),
                                        BoardShape.CopperClearanceMicrons * view.DbuPerMicron);
        var pours = new List<GroundPour>();
        var leftAlone = new List<StackupLayer>();
        foreach (string name in order)
        {
            if (ownGround.Contains(name)) continue;   // the layout draws this ground itself (brief-pcd-2)
            var (ground, region, maxH, lines) = byGround[name];
            if (onlyUndrawn && shapes.Any(s => s is not ViaShape && s.Generated is null && ground.DrawingLayers.Contains(s.Layer)))
            {
                leftAlone.Add(ground);
                continue;
            }

            // Round an opening the lines lead up to, not only up to it: the two sides of it are one plane.
            foreach (var o in openings)
            {
                var b = Clipper.GetBounds(o);
                var hole = new Bbox(b.left, b.top, b.right, b.bottom);
                if (hole.Intersects(byGround[name].Region)) region = region.Union(hole);
            }

            long margin = (long)Math.Ceiling(marginHeights * maxH * 1e6 * view.DbuPerMicron);
            var outline = OutlineBox(shapes, technology, view.DbuPerMicron, ground, region);
            var outer = outline ?? new Bbox(region.MinX - margin, region.MinY - margin, region.MaxX + margin, region.MaxY + margin);
            var (clearances, joined, groundVias) = Clearances(view, snapshots, shapes, instances, technology, ground, outer);
            int viaClearances = clearances.Count;
            clearances.AddRange(openings);
            if (holes.TryGetValue(name, out var cellGround)) clearances.AddRange(cellGround);
            var cutHere = cutouts.GetValueOrDefault(name) ?? [];
            clearances.AddRange(cutHere.Select(c => c.Opening));

            var layer = ground.DrawingLayers[0];
            var subject = new Paths64 { Rect(outer) };
            var tree = new PolyTree64();
            Clipper.BooleanOp(ClipType.Difference, subject, clearances, tree, FillRule.NonZero);
            var drawn = LayoutClipper.FromClipperTree(tree, layer, null);
            foreach (var shape in drawn) shape.Generated = GroundArtwork.PourTag;
            var replaces = shapes.Where(s => s.Generated == GroundArtwork.PourTag && ground.DrawingLayers.Contains(s.Layer)).ToList();
            pours.Add(new GroundPour(ground, layer, drawn, lines, viaClearances, joined, outline is null ? margin : 0,
                                     replaces, groundVias, outline is not null, marginHeights) { Cutouts = [.. cutHere.Select(c => c.Line)] });
        }
        return new(pours, leftAlone)
        {
            NotCut = [.. cutouts.Where(c => pours.All(p => p.Ground.Name != c.Key))
                                .SelectMany(c => c.Value.Select(l => (l.Line, byGround[c.Key].Ground)))],
        };
    }

    /// <summary>The ground conductor a line on <paramref name="signal"/> returns through, with the substrate height under
    /// it, or nulls — the one resolution every line here takes.</summary>
    private static (StackupLayer? Ground, double? HeightMeters) GroundUnder(Technology technology, string? signal, string? groundOverride)
    {
        var (substrate, _, _) = SubstrateResolver.ResolveElectrical(technology, new PCellLayerSelection(signal, groundOverride));
        if (substrate is null) return (null, null);
        var ground = technology.Stackup.Layers.FirstOrDefault(l =>
            l.Kind == StackupKind.Conductor && l.Name == substrate.GroundConductorName);
        return ground is null || ground.DrawingLayers.Count == 0 ? (null, null) : (ground, substrate.HeightMeters);
    }

    /// <summary>The opening a line's <c>Cutout</c> makes in the plane under it: that wide, as long as the line and centred on its copper.</summary>
    private static Path64? Opening(LayoutInstance inst, double widthMeters, string layoutBaseDir, Technology technology, int dbuPerMicron)
    {
        if (CellLayoutResolver.Resolve(inst, layoutBaseDir, technology) is not { State: CellLayoutState.Resolved, View: { } cell }) return null;
        var copper = cell.Shapes.Where(s => s is not LabelShape and not ViaShape).Aggregate(Bbox.Empty, (b, s) => b.Union(LayoutGeometry.BboxOf(s)));
        if (copper.IsEmpty) return null;
        long half = (long)Math.Round(widthMeters * 1e6 * dbuPerMicron / 2), mid = (copper.MinY + copper.MaxY) / 2;
        return [.. new[] { (copper.MinX, mid - half), (copper.MaxX, mid - half), (copper.MaxX, mid + half), (copper.MinX, mid + half) }
            .Select(p => LayoutInstanceTransform.TransformPoint(p.Item1, p.Item2, inst, 0, 0)).Select(p => new Point64(p.X, p.Y))];
    }

    /// <summary>brief-pcd-2: each conductor a placed cell's own copper is on, with that copper's extent in the parent.</summary>
    /// <remarks>ponytail: the extent is a box, so a cell's ground that is not rectangular leaves the rest of its box
    /// unpoured; a cell's nested instances and arrayed placements are not looked into.</remarks>
    private static Dictionary<StackupLayer, Bbox> CopperByConductor(LayoutInstance inst, string layoutBaseDir, Technology technology)
    {
        var result = new Dictionary<StackupLayer, Bbox>(ReferenceEqualityComparer.Instance);
        if (CellLayoutResolver.Resolve(inst, layoutBaseDir, technology) is not { State: CellLayoutState.Resolved, View: { } cell })
            return result;
        foreach (var shape in cell.Shapes)
        {
            if (shape is LabelShape or ViaShape) continue;
            var conductor = technology.Stackup.Layers.FirstOrDefault(l => l.Kind == StackupKind.Conductor && l.DrawingLayers.Contains(shape.Layer));
            if (conductor is null) continue;
            var b = LayoutGeometry.BboxOf(shape);
            var box = Bbox.Empty;
            foreach (var (x, y) in new[] { (b.MinX, b.MinY), (b.MaxX, b.MinY), (b.MaxX, b.MaxY), (b.MinX, b.MaxY) })
            {
                var (px, py) = LayoutInstanceTransform.TransformPoint(x, y, inst, 0, 0);
                box = box.Union(new Bbox(px, py, px, py));
            }
            result[conductor] = result.TryGetValue(conductor, out var had) ? had.Union(box) : box;
        }
        return result;
    }

    /// <summary>The board outline's extent, pulled back from the edge — or null when the technology names no outline
    /// layer or nothing is drawn on one. The outline layers are <see cref="Em3d.Em3dGenerator.BoardOutlineLayers"/>'s,
    /// the one place that names them.
    /// <para>Issue 118 — a side is not pulled back where copper the plane is under reaches it (<paramref name="covered"/>, or
    /// artwork drawn on another conductor): a line run to the board's edge is an edge launch, and with the plane stopping short
    /// of its end the line has no return there, so a port at that end has nothing to end on and a 3D run refuses it.</para></summary>
    private static Bbox? OutlineBox(IReadOnlyList<LayoutShape> shapes, Technology technology, int dbuPerMicron,
                                    StackupLayer ground, Bbox covered)
    {
        var layers = Em3d.Em3dGenerator.BoardOutlineLayers(technology);
        if (layers.Count == 0) return null;
        var box = Bbox.Empty;
        foreach (var s in shapes)
            if (layers.Contains(s.Layer) && !BoardShape.IsPackageOpening(s)) box = box.Union(LayoutGeometry.BboxOf(s));
        if (box.IsEmpty) return null;

        var copperLayers = technology.Stackup.Layers.Where(l => l.Kind == StackupKind.Conductor && l.Name != ground.Name)
                                     .SelectMany(l => l.DrawingLayers).ToHashSet();
        var copper = covered;
        foreach (var s in shapes)
            if (s is not LabelShape and not ViaShape && s.Generated is null && copperLayers.Contains(s.Layer))
                copper = copper.Union(LayoutGeometry.BboxOf(s));

        long pull = (long)Math.Round(OutlinePullbackMicrons * dbuPerMicron);
        bool reaches = !copper.IsEmpty;
        var inset = new Bbox(reaches && copper.MinX < box.MinX + pull ? box.MinX : box.MinX + pull,
                             reaches && copper.MinY < box.MinY + pull ? box.MinY : box.MinY + pull,
                             reaches && copper.MaxX > box.MaxX - pull ? box.MaxX : box.MaxX - pull,
                             reaches && copper.MaxY > box.MaxY - pull ? box.MaxY : box.MaxY - pull);
        return inset.IsEmpty ? box : inset;
    }

    /// <summary>A disc around every layout via whose barrel passes THROUGH <paramref name="ground"/> inside
    /// <paramref name="outer"/>. A via whose span is unstated goes through every layer, as everywhere else.</summary>
    private static (Paths64 Discs, int Joined, int GroundVias) Clearances(
        LayoutView view, IReadOnlyDictionary<string, PCellSnapshot> snapshots, IReadOnlyList<LayoutShape> shapes,
        IEnumerable<LayoutInstance> instances, Technology technology, StackupLayer ground, Bbox outer)
    {
        var layers = technology.Stackup.Layers;
        int g = IndexOf(layers, ground);
        var drill = ViaSpanResolver.DrillLayerKeys(technology);
        long ring = (long)Math.Round(ViaClearanceMicrons * view.DbuPerMicron);
        var discs = new Paths64();
        int joined = 0, groundVias = 0;
        // A placed VIA or VIAGND component (ViaPCell) is a via too, and the only one here that states
        // its own antipad: its clearance is that diameter, in every plane its drill passes and does not
        // land on — which is the same span its model was resolved against.
        foreach (var inst in instances)
        {
            string cell = Path.GetFileName(inst.CellRef.TrimEnd('/', '\\'));
            if (!snapshots.TryGetValue(cell, out var snap)) continue;
            if (string.Equals(snap.GeneratorId, TestPadPCell.GeneratorId, StringComparison.OrdinalIgnoreCase))
            {
                if (TestPadClearance(TestPadPCell.Resolve(snap.Parameters, technology), technology, ground, view.DbuPerMicron) is { } tr
                    && inst.X + tr >= outer.MinX && inst.X - tr <= outer.MaxX && inst.Y + tr >= outer.MinY && inst.Y - tr <= outer.MaxY)
                    discs.Add(Disc(inst.X, inst.Y, tr));
                continue;
            }
            bool grounded = string.Equals(snap.GeneratorId, ViaPCell.GroundGeneratorId, StringComparison.OrdinalIgnoreCase);
            if (!grounded && !string.Equals(snap.GeneratorId, ViaPCell.GeneratorId, StringComparison.OrdinalIgnoreCase)) continue;

            var r = ViaPCell.Resolve(snap.Parameters, technology, grounded);
            if (r.Span is not { } span) continue;
            // A rectangular via's clearance is the disc round its whole drill, with the antipad's margin over the drill.
            double clear = r.IsRectangular ? Math.Max(r.Antipad, Math.Sqrt(r.Slot * r.Slot + r.Drill * r.Drill) + r.Antipad - r.Drill) : r.Antipad;
            long radius = (long)Math.Round(clear / 2 * 1e6 * view.DbuPerMicron);
            if (inst.X + radius < outer.MinX || inst.X - radius > outer.MaxX ||
                inst.Y + radius < outer.MinY || inst.Y - radius > outer.MaxY) continue;

            // A VIAGND landing here is KNOWN to be ground, as Update Layout's own ground via is: counted with those,
            // not among the vias a designer has to check for a signal one.
            if (grounded && ReferenceEquals(span.To, ground)) { groundVias++; continue; }
            if (ReferenceEquals(span.From, ground) || ReferenceEquals(span.To, ground)) { joined++; continue; }
            int from = IndexOf(layers, span.From), to = IndexOf(layers, span.To);
            int top = Math.Min(from, to), bottom = Math.Max(from, to);
            if (span.ViaEntry is { } entry && ViaSpanResolver.Resolve(entry, technology) is { } drillSpan)
                (top, bottom) = (IndexOf(layers, drillSpan.Top), IndexOf(layers, drillSpan.Bottom));
            if (!(top < g && g < bottom) && !(top == g || bottom == g)) continue;   // the drill never reaches it
            discs.Add(Disc(inst.X, inst.Y, radius));
        }

        // A rectangular ground via Update Layout placed is a region on the via layer, known to be ground as its round one is.
        foreach (var drillRect in shapes.OfType<RectShape>().Where(GroundArtwork.IsGroundViaDrill))
        {
            var (cx, cy) = GroundArtwork.CentreOf(drillRect);
            if (drill.Contains(drillRect.Layer) && outer.Contains(cx, cy)) groundVias++;
        }

        foreach (var via in shapes.OfType<ViaShape>())
        {
            if (!drill.Contains(via.Layer)) continue;   // on no via entry: inert everywhere, so here too
            // Update Layout's own ground via is KNOWN to be ground: joined wherever its drill meets the plane, and
            // a through via to an inner plane is exactly that — so never cut, and not left for the designer to check.
            if (GroundArtwork.IsGroundVia(via))
            {
                if (outer.Contains(via.X, via.Y)) groundVias++;
                continue;
            }
            long radius = Math.Max(via.PadSize, via.DrillSize) / 2 + ring;
            if (via.X + radius < outer.MinX || via.X - radius > outer.MaxX ||
                via.Y + radius < outer.MinY || via.Y - radius > outer.MaxY) continue;
            if (ViaSpanResolver.Resolve(via.Layer, technology) is { } span)
            {
                int top = IndexOf(layers, span.Top), bottom = IndexOf(layers, span.Bottom);
                if (top == g || bottom == g) { joined++; continue; }   // ends on the plane: joined to it
                if (!(top < g && g < bottom)) continue;               // never reaches it
            }
            discs.Add(Disc(via.X, via.Y, radius));
        }
        return (discs, joined, groundVias);
    }

    /// <summary>
    /// brief-dfr26-7 R-dfr26-7-1 — the radius, DBU, a placed TESTPAD clears in <paramref name="ground"/>, or null for
    /// none: its declared cut-out (<c>ClearD</c>) on a plane named in its <c>ClearLayers</c>, and its via's antipad on
    /// a plane the via's drill passes, the larger where both apply. Centred on the instance's origin, which is the
    /// pad's centre and the via's axis.
    /// </summary>
    internal static long? TestPadClearance(TestPadPCell.Resolved r, Technology technology, StackupLayer ground, int dbuPerMicron)
    {
        double diameter = 0;
        if (r.ClearLayers.Any(c => string.Equals(c, ground.Name, StringComparison.OrdinalIgnoreCase))) diameter = r.ClearD;
        if (r.Stack?.Via is { } span)
        {
            var layers = technology.Stackup.Layers;
            int g = IndexOf(layers, ground);
            int from = IndexOf(layers, span.From), to = IndexOf(layers, span.To);
            int top = Math.Min(from, to), bottom = Math.Max(from, to);
            if (span.ViaEntry is { } entry && ViaSpanResolver.Resolve(entry, technology) is { } drillSpan)
                (top, bottom) = (IndexOf(layers, drillSpan.Top), IndexOf(layers, drillSpan.Bottom));
            bool joined = ReferenceEquals(span.From, ground) || ReferenceEquals(span.To, ground);
            if (!joined && top <= g && g <= bottom) diameter = Math.Max(diameter, r.ViaAntipad);
        }
        return diameter > 0 ? (long)Math.Round(diameter / 2 * 1e6 * dbuPerMicron) : null;
    }

    private static int IndexOf(IReadOnlyList<StackupLayer> layers, StackupLayer layer)
    {
        for (int i = 0; i < layers.Count; i++) if (ReferenceEquals(layers[i], layer)) return i;
        return -1;
    }

    private static Path64 Rect(Bbox b) => [new(b.MinX, b.MinY), new(b.MaxX, b.MinY), new(b.MaxX, b.MaxY), new(b.MinX, b.MaxY)];

    private static Path64 Disc(long x, long y, long r)
    {
        const int n = 48;
        var p = new Path64(n);
        for (int i = 0; i < n; i++)
        {
            double a = 2 * Math.PI * i / n;
            // Circumscribed, so the polygon's flats never come closer to the pad than the clearance says.
            double rr = r / Math.Cos(Math.PI / n);
            p.Add(new Point64(x + (long)Math.Round(rr * Math.Cos(a)), y + (long)Math.Round(rr * Math.Sin(a))));
        }
        return p;
    }
}
