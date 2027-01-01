// The parts a layout places inside its packages, or on its board as chips of another technology, and how high each one stands.
//
// A part is assembled onto the highest solid under it that is neither mold nor a lid: the pad or flange, a lead or a ceramic frame it
// reaches over, or what a part already there has under it, its own face or a part it holds in turn. Which of two overlapping parts is the lower one is the layout's own drawing order: the
// earlier placement is underneath, as it is drawn. A part can be mounted face down: it then stands on its top metal, and its back is its top.
//
// A placement can say otherwise: LayoutInstance.StandsOn names a layer of the board's stackup instead, and StandoffDbu is a gap above
// whatever it stands on.
//
// A cell is a chip on the board when the layers its artwork is on mean something else in its own technology. Its shapes are then no
// copper of this board, whatever numbers they share with it, and it has a stackup of its own to stand there with.

using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.ThreeD;
using CircuitRF.Engine.Mom;
using Clipper2Lib;

namespace CircuitRF.Design.Layout.Footprints;

/// <summary>The lowest and the highest solid of a part, nanometres above the bottom of its stackup.</summary>
public readonly record struct PartExtent(long BottomNm, long TopNm);

/// <summary>One part standing inside a package, or on the board.</summary>
/// <param name="Path">Its name from the layout down: <c>U1</c>, <c>X1/U1</c>.</param>
/// <param name="Placement">Its placement in the layout's own frame, every level above it composed in.</param>
/// <param name="Package">The package it is inside; null for one standing on the board.</param>
/// <param name="Clay">Its layout file.</param>
/// <param name="Tech">Its own technology.</param>
/// <param name="Outline">The box round its artwork, turned with it; one ring per element of an array. DBU.</param>
/// <param name="RestsNm">Where its lowest solid stands, outward from its datum: its package's underside, or the bottom of the board's stackup
/// (so below zero for one on the bottom of the board).</param>
public sealed record InsidePart(string Path, LayoutInstance Placement, PlacedPackage? Package, string Clay, Technology Tech, Paths64 Outline,
                                PartExtent Extent, long RestsNm, string BaseDir, int DbuPerMicron)
{
    private List<(Bbox Box, LayoutShape Shape, long BottomNm, long TopNm)>? _metal;

    public bool OnBottom => Placement.Side == PlacementSide.Bottom;

    /// <summary>For one on the board, the layer of the board's stackup it stands on, itself or through the parts under it.</summary>
    public StackupLayer? On { get; init; }

    /// <summary>What it stands on, by name: a layer, another part, or its package.</summary>
    public string Under { get; init; } = "";

    public bool Covers(long x, long y) => Outline.Any(r => Clipper.PointInPolygon(new Point64(x, y), r) != PointInPolygonResult.IsOutside);

    /// <summary>Its top metal is towards what it stands on.</summary>
    public bool FaceDown => Placement.FaceDown;

    /// <summary>Its own solids and those of the parts it holds, on either face: what it takes up between what it stands on and its top.</summary>
    public PartExtent Whole { get; init; } = Extent;

    /// <summary>A height in the part's own stackup, outward from the layout's datum.</summary>
    public long Outward(long ownNm) => FaceDown ? RestsNm + Whole.TopNm - ownNm : RestsNm + ownNm - Whole.BottomNm;

    /// <summary>The top of the part, outward from its datum. What stands on it stands on <see cref="HighestUnder"/>.</summary>
    public long TopNm => RestsNm + Whole.TopNm - Whole.BottomNm;

    /// <summary>What is on each face of its cell.</summary>
    internal InsideParts.Faces? Face { get; init; }

    /// <summary>The highest solid of the part under <paramref name="outline"/>, outward from its datum: its own metal or dielectric there, or a
    /// part it holds; of a face-down one, its back. Null where it has none.</summary>
    internal long? HighestUnder(Paths64 outline)
    {
        if (Face is null) return TopNm;
        long? top = null;
        foreach (var (local, _, _) in Local(outline))
            // Its metal is built as a sheet at its foot in some 3D views, which its extent knows and its stackup does not.
            if (Face.At(local, below: FaceDown) is { } at
                && Outward(at.Held ? at.Nm : FaceDown ? Math.Max(at.Nm, Extent.BottomNm) : Math.Min(at.Nm, Extent.TopNm)) is var nm && (top is null || nm > top)) top = nm;
        return top;
    }

    /// <summary>The solids of the part that show from above under <paramref name="outline"/>, each region in the layout's frame.</summary>
    internal IEnumerable<(Paths64 Region, long Nm)> TopPieces(Paths64 outline)
        => Face is null ? [(Clipper.Intersect(outline, Outline, FillRule.NonZero), TopNm)]
         : Local(outline).SelectMany(l => Face.Pieces(l.Region, below: FaceDown).Select(p => (Placed(p.Region, l.Row, l.Col), Outward(p.Nm))));

    /// <summary>The outermost of the solids that face what it stands on: for a face-down part the surface between its pads, not the pads.</summary>
    internal long FacingNm => Face is null || !FaceDown ? RestsNm
        : Local(Outline).Take(1).SelectMany(l => Face.Pieces(l.Region, below: false)).Select(p => Outward(p.Nm)).DefaultIfEmpty(RestsNm).Max();

    // A region of the layout's plan in the cell's own, for each element of an array it touches.
    private IEnumerable<(Paths64 Region, int Row, int Col)> Local(Paths64 outline)
    {
        for (int row = 0; row < Math.Max(1, Placement.Rows); row++)
            for (int col = 0; col < Math.Max(1, Placement.Cols); col++)
            {
                var over = Clipper.Intersect(outline, [Outline[row * Math.Max(1, Placement.Cols) + col]], FillRule.NonZero);
                if (Clipper.Area(over) == 0) continue;
                yield return (Turned(over.Select(ring => new Path64(ring.Select(q =>
                {
                    var (x, y) = LayoutInstanceTransform.InverseTransformPoint(q.X, q.Y, Placement, row, col);
                    return new Point64(Math.Round(x), Math.Round(y));
                })))), row, col);
            }
    }

    // A mirror turns every ring round, which would make an outline a hole.
    private Paths64 Turned(IEnumerable<Path64> rings) => Placement.MirrorX ? Clipper.ReversePaths(new Paths64(rings)) : new Paths64(rings);

    private Paths64 Placed(Paths64 local, int row, int col) => Turned(local.Select(ring => new Path64(ring.Select(q =>
    {
        var (x, y) = LayoutInstanceTransform.TransformPoint(q.X, q.Y, Placement, row, col);
        return new Point64(x, y);
    }))));

    /// <summary>The metal on one of its faces under <paramref name="outline"/>, in the layout's frame: that which shows, or with
    /// <paramref name="facing"/> that which meets what the part stands on. The outermost only.</summary>
    internal InsideParts.Metal? MetalAt(Paths64 outline, bool facing)
    {
        if (Face is null) return null;
        InsideParts.Metal? best = null;
        foreach (var (local, row, col) in Local(outline))
            if (Face.MetalAt(local, below: FaceDown != facing) is { } m && Outward(m.Nm) is var nm && (best is null || (facing ? nm < best.Nm : nm > best.Nm)))
                best = m with { Region = Placed(m.Region, row, col), Nm = nm, Part = this };
        return best;
    }

    /// <summary>The bumps on one of its faces, each with its outline in the layout's frame.</summary>
    internal IEnumerable<(string Name, Bump Bump, Paths64 Plan, Func<Paths64, Paths64> ToLayout)> BumpsOn(bool facing)
    {
        if (Face is null) yield break;
        bool array = Placement.Rows > 1 || Placement.Cols > 1;
        for (int row = 0; row < Math.Max(1, Placement.Rows); row++)
            for (int col = 0; col < Math.Max(1, Placement.Cols); col++)
            {
                var (r, c) = (row, col);
                foreach (var bump in Face.Bumps)
                    if (bump.Up == (FaceDown == facing))
                        yield return (array ? $"{Path}[{r},{c}]/{bump.Path}" : $"{Path}/{bump.Path}", bump, Placed(bump.Plan, r, c), region => Placed(region, r, c));
            }
    }

    /// <summary>The bumps between it and what it stands on, its own and those that stand up to it.</summary>
    public IReadOnlyList<BumpJoint> Joints { get; init; } = [];

    internal Lazy<PartFill?>? Filled { get; init; }

    /// <summary>What <see cref="LayoutInstance.GapFill"/> fills: nothing without a gap, or where the part touches what it stands on.</summary>
    public PartFill? Fill => Filled?.Value;

    /// <summary>The top of its highest metal at a point, outward from its datum; its own top where there is none. Metal under its substrate
    /// is not a top: a die's back metal lies under the whole die, and a foot beside its pads stood on it, inside the die.</summary>
    public long TopAt(long x, long y)
    {
        _metal ??= Metal();
        double per = 1.0 / (DbuPerMicron * 1e6);
        long? top = null;
        var (from, to) = Substrate;
        foreach (var (box, shape, bottom, face) in _metal)
            if ((FaceDown ? face <= from : face > to) && Outward(FaceDown ? bottom : face) is var z && (top is null || z > top) && box.Contains(x, y)
                && PlanarExtractor.ToPolygons(shape, Tech, per).Any(p => p.Contains(x * per, y * per))) top = z;
        return top ?? TopNm;
    }

    // The lowest solid dielectric of its stackup, in the stackup's own frame.
    private (long BottomNm, long TopNm) Substrate => InsideParts.Bands(Tech)
        .Where(b => b.Layer.Kind != StackupKind.Conductor && b.Layer.Epsr > 1 && b.TopNm > b.BottomNm && b.TopNm > Extent.BottomNm)
        .Select(b => (b.BottomNm, b.TopNm)).DefaultIfEmpty((long.MaxValue, long.MinValue)).First();

    private List<(Bbox, LayoutShape, long, long)> Metal()
    {
        var tops = new Dictionary<LayerKey, (long Bottom, long Top)>();
        foreach (var (layer, bottom, top) in InsideParts.Bands(Tech))
            if (layer.Kind == StackupKind.Conductor) foreach (var key in layer.DrawingLayers) tops[key] = (bottom, top);
        var upright = LayoutGeometry.Clone(Placement);
        upright.Side = PlacementSide.Top;   // which face of the board it is on does not change its own layers
        return [.. PlanarExtractor.WithViaPads(LayoutFlatten.FlattenAllLevels(upright, BaseDir, Tech).Shapes, tops.ContainsKey)
                                  .Where(s => s is not LabelShape and not BitmapShape && tops.ContainsKey(s.Layer))
                                  .Select(s => (LayoutGeometry.BboxOf(s), s, tops[s.Layer].Bottom, tops[s.Layer].Top))];
    }

    /// <summary>Each element's frame, the bottom of its stackup at z = 0, carried into the layout's, metres.</summary>
    /// <param name="datumM">The height of its datum there.</param>
    public IEnumerable<(string Path, C3dTransform ToLayout)> Frames(double datumM)
    {
        var (c, s) = LayoutAngle.CosSin(Placement.RotationDegrees);
        double mx = Placement.MirrorX ? -1 : 1, outward = OnBottom ? -1 : 1, up = Placement.UpsideDown ? -1 : 1;
        bool array = Placement.Rows > 1 || Placement.Cols > 1;
        for (int row = 0; row < Math.Max(1, Placement.Rows); row++)
            for (int col = 0; col < Math.Max(1, Placement.Cols); col++)
            {
                var (x, y) = LayoutInstanceTransform.ArrayCellOrigin(Placement, row, col);
                yield return (array ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Path}[{row},{col}]") : Path,
                              new C3dTransform(c * mx, -s, 0, s * mx, c, 0, 0, 0, up, C3dLowering.Metres(x, DbuPerMicron), C3dLowering.Metres(y, DbuPerMicron),
                                               datumM + outward * Outward(0) * 1e-9));
            }
    }
}

/// <summary>The material between a part and what it stands on.</summary>
/// <param name="Region">Under the part, over what it stands on. DBU.</param>
/// <param name="FromNm">Outward from the part's datum, as <see cref="InsidePart.RestsNm"/>. Anything solid between the two is in the gap already, and stays.</param>
public sealed record PartFill(string Material, Paths64 Region, long FromNm, long ToNm);

/// <summary>A part whose height cannot be told, and why. Inside a package it stays where the layout draws it, on the board's layers;
/// a chip of another technology is left out.</summary>
public sealed record UnseatedPart(string Path, Bbox Box, string Why, bool InPackage = true)
{
    /// <summary>Why its own layout makes no solids; null when it is not the layout that is wrong.</summary>
    public string? Refusal { get; init; }
}

/// <summary>The parts inside the packages a layout places, and the chips of another technology on its board.</summary>
public sealed record InsideParts(IReadOnlyList<InsidePart> Parts, IReadOnlyList<UnseatedPart> Unseated)
{
    /// <summary>The bumps of the layout and of its parts that no part of it meets, in the layout's own frame: what a level above it joins.</summary>
    public IReadOnlyList<Bump> OpenBumps { get; init; } = [];

    /// <summary>Metal a bump can end on.</summary>
    /// <param name="On">The layer, in the technology of whatever has it; null for a package's.</param>
    /// <param name="TwoNets">Whether a region of it is on more than one net.</param>
    internal sealed record Metal(Paths64 Region, long Nm, StackupLayer? On, InsidePart? Part, string? Name, Func<bool> TwoNets)
    {
        /// <summary>The metal at the same height under another region, asked of whatever has this.</summary>
        public Func<Paths64, Metal?>? Around { get; init; }

        /// <summary>The coat over it that has no opening there, which a bump goes through; null when it shows.</summary>
        public string? Coat { get; init; }

        public static Metal? With(Metal? found, Func<Paths64, Metal?> at) => found is null ? null : found with { Around = r => at(r) is { } more && more.Nm == found.Nm ? more : null };
    }

    public static readonly InsideParts None = new([], []);

    /// <summary>Every part inside a package of <paramref name="packages"/> and every chip on the board, lowest first.</summary>
    /// <param name="techAt">A technology reference and the layout file that states it, to the technology.</param>
    /// <param name="boardShapes">The layout's artwork, flattened, without the parts whose paths it is given: what a chip on the board stands on.</param>
    /// <param name="extentOf">What a part's solids span, face down or not. Null reads it off the stackup and the layers its artwork uses.</param>
    public static InsideParts Of(IReadOnlyList<LayoutInstance> instances, string baseDir, Technology? tech, IReadOnlyList<PlacedPackage> packages,
                                 int dbuPerMicron, Func<string?, string, Technology?> techAt, Func<IReadOnlySet<string>, IReadOnlyList<LayoutShape>> boardShapes,
                                 Func<string, bool, PartExtent?>? extentOf = null, Func<string, string?>? refusalOf = null, BumpSizes? sizes = null)
    {
        if (instances.Count == 0 && tech is not { Bumps.Count: > 0 }) return None;
        var (parts, unseated) = (new List<InsidePart>(), new List<UnseatedPart>());
        var all = Find(instances, baseDir, tech, packages, dbuPerMicron, techAt: techAt).ToList();
        var board = new Lazy<BoardFaces?>(() => tech is null ? null
            : new BoardFaces(tech, boardShapes(all.Where(f => f.Package is null).Select(f => f.Path).ToHashSet(StringComparer.Ordinal)), dbuPerMicron, sizes));
        var own = new Lazy<IReadOnlyList<Bump>>(() => tech is { Bumps.Count: > 0 } && board.Value is { } b ? b.Bumps : []);
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in all)
        {
            string? refusal = null;
            if (Seat(f, out string why, ref refusal) is { } part) parts.Add(part);
            else unseated.Add(new UnseatedPart(f.Path, f.Box, why, f.Package is not null) { Refusal = refusal });
        }
        return new InsideParts(parts, unseated) { OpenBumps = Open() };

        // What is left of them, for the level above: a part's own frame is this layout's from here on.
        List<Bump> Open()
        {
            var open = own.Value.Where(b => !used.Contains(b.Path)).ToList();
            foreach (var part in parts.Where(p => p.Package is null))
                foreach (var (name, bump, plan, toLayout) in part.BumpsOn(facing: false))
                    if (!used.Contains(name))
                        open.Add(bump with { Path = name, Plan = plan, Up = !part.OnBottom, BaseNm = (part.OnBottom ? -1 : 1) * part.Outward(bump.BaseNm), Pad = toLayout(bump.Pad) });
            return open;
        }

        // The metal under a region: that of the part on top there, else of the board or the package.
        Metal? MetalUnder(Found f, Paths64 region, StackupLayer? from)
        {
            bool onBottom = f.Inst.Side == PlacementSide.Bottom;
            var box = Clipper.GetBounds(region);
            var (x, y) = ((box.left + box.right) / 2, (box.top + box.bottom) / 2);
            if (from is null)
                foreach (var part in parts.AsEnumerable().Reverse())
                    if (ReferenceEquals(part.Package, f.Package) && (f.Package is not null || part.OnBottom == onBottom) && part.Covers(x, y))
                        return Metal.With(part.MetalAt(region, facing: false), r => part.MetalAt(r, facing: false));
            if (f.Package is null) return board.Value?.MetalAt(region, onBottom, from, throughCoat: true) is { } at ? Metal.With(at, r => board.Value.MetalAt(r, onBottom, at.On)) : null;
            return Metal.With(OfPackage(region), OfPackage);

            Metal? OfPackage(Paths64 region)
            {
                if (Under(f.Package, region, [], dbuPerMicron) is not { Count: > 0 } solids) return null;
                long top = solids.Max(q => q.Nm);
                var there = solids.Where(q => q.Nm == top).ToList();
                return new Metal(new Paths64(there.SelectMany(q => q.Region)), top, null, null, f.Package.Path, () => there.Count > 1);
            }
        }

        // Every bump between a part and what is under it, with the height the part would rest at were that bump the first to touch.
        List<(string Name, Bump Bump, bool OfPart, Paths64 Plan, Metal? Meets, long HeightNm, long TouchNm, long BaseNm, string? Under)> Meeting(Found f, InsidePart part, StackupLayer? from)
        {
            var found = new List<(string, Bump, bool, Paths64, Metal?, long, long, long, string?)>();
            foreach (var (name, bump, plan, toLayout) in part.BumpsOn(facing: true))
            {
                var metal = MetalUnder(f, toLayout(Bumps.Reach(bump, dbuPerMicron)), from);
                long high = bump.HeightNm(metal?.Region, dbuPerMicron), at = part.Outward(bump.BaseNm);
                found.Add((name, bump, true, plan, metal, high, metal is null ? long.MinValue : part.RestsNm + metal.Nm + high - at, at, metal?.Part?.Path ?? metal?.Name));
            }
            if (f.Package is null)
                foreach (var bump in own.Value.Where(b => b.Up != part.OnBottom)) Rising(bump.Path, bump, bump.Plan, part.OnBottom ? -bump.BaseNm : bump.BaseNm, null);
            foreach (var lower in parts.Where(p => ReferenceEquals(p.Package, f.Package) && (f.Package is not null || p.OnBottom == part.OnBottom)))
                foreach (var (name, bump, plan, _) in lower.BumpsOn(facing: false)) Rising(name, bump, plan, lower.Outward(bump.BaseNm), lower.Path);
            return found;

            void Rising(string name, Bump bump, Paths64 plan, long at, string? under)
            {
                var box = Clipper.GetBounds(plan);
                if (used.Contains(name) || !part.Covers((box.left + box.right) / 2, (box.top + box.bottom) / 2)) return;
                var metal = Metal.With(part.MetalAt(Bumps.Reach(bump with { Plan = plan }, dbuPerMicron), facing: true), r => part.MetalAt(r, facing: true));
                long high = bump.HeightNm(metal?.Region, dbuPerMicron);
                found.Add((name, bump, false, plan, metal, high, metal is null ? long.MinValue : part.RestsNm + at + high - metal.Nm, at, under));
            }
        }

        // A part comes down until its first bump touches metal, or it touches something itself. A gap that is set is where it stands instead.
        InsidePart Bumped(Found f, InsidePart part, StackupLayer? from, bool gapSet)
        {
            if (own.Value.Count == 0 && part.Face?.Bumps.Count is not > 0 && !parts.Any(p => p.Face?.Bumps.Count > 0)) return part;
            var meeting = Meeting(f, part, from);
            if (meeting.Count == 0) return part;
            long rests = gapSet ? part.RestsNm : Math.Max(part.RestsNm, meeting.Max(m => m.TouchNm));
            if (!gapSet && meeting.All(m => m.Meets is null)) rests += meeting.Max(m => m.HeightNm);   // over nothing: held off by their height all the same
            long lift = rests - part.RestsNm;
            var joints = new List<BumpJoint>();
            foreach (var m in meeting)
            {
                used.Add(m.Name);
                long gap = m.Meets is null ? 0 : rests - m.TouchNm;
                long a = m.OfPart ? m.BaseNm + lift : m.BaseNm, b = m.OfPart ? a - m.HeightNm : a + m.HeightNm;
                if (m.Meets is not null && gap <= 0) b = m.OfPart ? m.Meets.Nm : m.Meets.Nm + lift;
                var end = m.Meets is null ? BumpEnd.OverNoMetal : gap > 0 ? BumpEnd.Short : m.Meets.TwoNets() ? BumpEnd.TwoNets : BumpEnd.Joined;
                double own = 0, other = 0;
                if (m.Bump.Type.Shape == TechBumpShape.Ball)
                {
                    double ball = Bumps.Nm(m.Bump.Type.BallDiameterDbu ?? 0), box = Clipper.GetBounds(m.Plan) is var r ? (r.Width + r.Height) / 2.0 * 1000 / dbuPerMicron : 0;
                    own = ball > 0 ? Bump.PadNm(m.Bump.Pad, ball, dbuPerMicron) : Bumps.EndOf(box, m.HeightNm);
                    other = ball > 0 && m.Meets is { } on ? Bump.PadNm(on.Region, ball, dbuPerMicron) : own;
                }
                joints.Add(new BumpJoint(m.Name, m.Bump, m.OfPart, m.Plan, end, Math.Max(0, gap), Math.Min(a, b), Math.Max(a, b), m.OfPart ? (other, own) : (own, other),
                                         m.Meets is null || gap > 0 ? [] : Bumps.Points(m.Meets.Region), m.Meets?.On, m.Under)
                    { Around = m.Meets?.Around, Coat = m.Meets?.Coat is { } coat ? (m.OfPart ? m.Meets.Part?.Path : part.Path) is { } whose ? $"{coat} of {whose}" : coat : null });
            }
            var first = gapSet ? default : meeting.FirstOrDefault(m => m.OfPart && m.TouchNm == rests);
            return part with { RestsNm = rests, Joints = joints, On = first.Meets is { Part: null, On: { } layer } ? layer : part.On };
        }

        InsidePart? Seat(Found f, out string why, ref string? refusal)
        {
            why = "is a land pattern, which has no height of its own";
            if (f.Cell.PCellOrigin is { } origin && FootprintRef.IsBuiltInReference(origin.GeneratorId)) return null;
            why = "is placed at a scale, which no real part is";
            if (f.Inst.Mag != 1.0 || f.Package is { Placement.Mag: not 1.0 }) return null;
            why = "has no layout file";
            if (CellFolder.ResolvePrimary(f.CellDir, ViewType.Layout).ResolvedName is not { } file) return null;
            string clay = Path.GetFullPath(Path.Combine(CellFolder.SubFolderPath(f.CellDir, ViewType.Layout), file));
            if (!File.Exists(clay)) return null;
            why = "has no technology, so its thickness is not known";
            if (techAt(f.Cell.TechRef, clay) is not { } own) return null;
            why = "cannot be drawn in 3D";
            if ((extentOf is null ? ExtentOf(f.Cell, clay, own) : extentOf(clay, f.Inst.FaceDown)) is not { } extent)
            {
                refusal = refusalOf?.Invoke(clay);
                return null;
            }
            var outline = OutlineOf(f.Inst, baseDir);
            var face = FaceOf(f.Cell, clay, own);
            var whole = face.Whole(extent);
            long gap = LayoutUnits.DbuToNm(f.Inst.StandoffDbu, dbuPerMicron);
            bool onBottom = f.Inst.Side == PlacementSide.Bottom;
            // What shows from above of what it stands on, by height. A back is attached to the board's highest layer under it, and no fill runs down
            // beside that; a face is over all of the board there.
            Func<IEnumerable<(Paths64 Region, long Nm)>> stoodOn = () => Highest(board.Value?.Pieces(outline, onBottom) ?? []);
            IEnumerable<(Paths64 Region, long Nm)> Highest(IReadOnlyList<(Paths64 Region, long Nm)> pieces)
                => f.Inst.FaceDown ? pieces : pieces.Where(p => p.Nm == pieces.Max(q => q.Nm));
            InsidePart Standing(long onNm, StackupLayer? on = null)
            {
                InsidePart? made = null;
                made = Bumped(f, new InsidePart(f.Path, f.Inst, f.Package, clay, own, outline, extent, onNm + gap, baseDir, dbuPerMicron) { Whole = whole, Face = face, On = on },
                              f.Inst.StandsOn is { Length: > 0 } ? on : null, gapSet: gap > 0);
                return made = made with
                {
                    Filled = f.Inst.GapFill is { Length: > 0 } material && made.RestsNm > onNm ? new Lazy<PartFill?>(() => FillOf(made!, material, stoodOn())) : null,
                };
            }
            if (f.Package is null)
            {
                if (f.Inst.StandsOn is { Length: > 0 } named)
                {
                    why = $"is set to stand on '{named}', which is no layer of this stackup";
                    foreach (var (layer, bottom, top) in Bands(tech!))
                        if (string.Equals(layer.Name, named, StringComparison.OrdinalIgnoreCase))
                        {
                            stoodOn = () => [(outline, onBottom ? -bottom : top)];
                            return Standing(onBottom ? -bottom : top, layer) with { Under = layer.Name };
                        }
                    return null;
                }
                why = "has nothing under it";
                var below = board.Value?.Under(outline, onBottom);
                string? under = below?.On.Name;
                foreach (var part in parts)
                    if (part.Package is null && part.OnBottom == onBottom && part.HighestUnder(outline) is { } nm && (below is null || nm > below.Value.Nm))
                        (below, under, stoodOn) = ((nm, part.On!), part.Path, () => part.TopPieces(outline));
                // A layout that draws nothing has no board in 3D either: a stack of dies alone stands at the bottom.
                if (below is null && board.Value is { Drawn: false } && Bands(tech!).FirstOrDefault().Layer is { } lowest)
                    (below, under, stoodOn) = ((0, lowest), "the bottom", () => [(outline, 0)]);
                return below is { } b ? Standing(b.Nm, b.On) with { Under = under! } : null;
            }
            why = $"has nothing under it: {f.Package.Path} has no pad there";
            if (Under(f.Package, outline, parts, dbuPerMicron) is not { Count: > 0 } solids) return null;
            stoodOn = () => Highest(solids);
            return Standing(solids.Max(q => q.Nm)) with { Under = f.Package.Path };
        }

        Faces FaceOf(LayoutView cell, string clay, Technology own) => new(own, cell.DbuPerMicron, () =>
        {
            string dir = Path.GetDirectoryName(clay)!;
            IReadOnlyList<LayoutShape> Shapes(IReadOnlySet<string> without) => EmGeometry.Flatten(cell, clay, own, without).Shapes;
            var held = cell.Instances.Count == 0 && own.Bumps.Count == 0 ? None
                : Of(cell.Instances, dir, own, PlacedPackages.Of(cell.Instances, dir, own), cell.DbuPerMicron, techAt, Shapes, extentOf, refusalOf, sizes);
            return (Shapes(held.Parts.Select(p => p.Path).ToHashSet(StringComparer.Ordinal)), held);
        }, holds: cell.Instances.Count > 0, sizes);
    }

    /// <summary>The fill under <paramref name="part"/>: all of the space between it and the part, layer or pad it stands on.</summary>
    private static PartFill? FillOf(InsidePart part, string material, IEnumerable<(Paths64 Region, long Nm)> stoodOn)
    {
        var pieces = stoodOn.ToList();
        var region = Clipper.Intersect(part.Outline, new Paths64(pieces.SelectMany(p => p.Region)), FillRule.NonZero);
        return Clipper.Area(region) == 0 ? null : new PartFill(material, region, pieces.Min(p => p.Nm), part.FacingNm);
    }

    /// <summary>Both faces of a cell as a layout: its artwork, and the parts it holds in a technology of their own, at any depth. Read when first
    /// asked for.</summary>
    /// <param name="holds">Whether it places anything: one that does not is as high as its own solids, without being read.</param>
    internal sealed class Faces(Technology own, int dbuPerMicron, Func<(IReadOnlyList<LayoutShape> Shapes, InsideParts Held)> read, bool holds, BumpSizes? sizes)
    {
        private readonly Lazy<(BoardFaces Own, IReadOnlyList<InsidePart> Held, IReadOnlyList<Bump> Bumps)> _read = new(() =>
        {
            var (shapes, held) = read();
            return (new BoardFaces(own, shapes, dbuPerMicron, sizes), held.Parts, held.OpenBumps);
        });

        /// <summary>The outermost solid under a region of the cell's plan, seen from above or <paramref name="below"/>, above the bottom of its
        /// stackup, and whether that is a part it holds.</summary>
        public (long Nm, bool Held)? At(Paths64 region, bool below) => Nested(() =>
        {
            (long Nm, bool Held)? top = _read.Value.Own.Under(region, below) is { } face ? (face.Nm, false) : null;
            foreach (var part in _read.Value.Held)
                if (part.Package is null && part.OnBottom == below && part.HighestUnder(region) is { } nm && (top is null || nm > top.Value.Nm)) top = (nm, true);
            return top is { } t ? (below ? -t.Nm : t.Nm, t.Held) : ((long, bool)?)null;
        });

        /// <summary>The solids that show from that side, by region: a part it holds, then the cell's own beside them.</summary>
        public IReadOnlyList<(Paths64 Region, long Nm)> Pieces(Paths64 region, bool below) => Nested<IReadOnlyList<(Paths64, long)>>(() =>
        {
            var pieces = new List<(Paths64 Region, long Nm)>();
            var left = region;
            foreach (var part in _read.Value.Held.Where(p => p.Package is null && p.OnBottom == below).Reverse())
            {
                pieces.AddRange(part.TopPieces(left));
                left = Clipper.Difference(left, part.Outline, FillRule.NonZero);
            }
            pieces.AddRange(_read.Value.Own.Pieces(left, below));
            return [.. pieces.Select(p => (p.Region, below ? -p.Nm : p.Nm))];
        }) ?? [];

        /// <summary>The outermost metal that shows on a face under a region: of a part it holds there, else its own.</summary>
        public Metal? MetalAt(Paths64 region, bool below) => Nested(() =>
        {
            var box = Clipper.GetBounds(region);
            foreach (var part in _read.Value.Held.Reverse())
                if (part.Package is null && part.OnBottom == below && part.Covers((box.left + box.right) / 2, (box.top + box.bottom) / 2))
                    return part.MetalAt(region, facing: false) is { } m ? m with { Nm = below ? -m.Nm : m.Nm } : null;
            return _read.Value.Own.MetalAt(region, below, null, throughCoat: true) is { } own ? own with { Nm = below ? -own.Nm : own.Nm } : null;
        });

        /// <summary>The bumps of the cell, and of what it holds, that meet nothing in it.</summary>
        public IReadOnlyList<Bump> Bumps => own.Bumps.Count == 0 && !holds ? [] : Nested(() => _read.Value.Bumps) ?? [];

        /// <summary>The cell's own solids and those of what it holds.</summary>
        public PartExtent Whole(PartExtent alone) => !holds ? alone : Nested<PartExtent?>(() =>
        {
            var (lo, hi) = (alone.BottomNm, alone.TopNm);
            foreach (var part in _read.Value.Held.Where(p => p.Package is null))
                if (part.OnBottom) lo = Math.Min(lo, -part.TopNm);
                else hi = Math.Max(hi, part.TopNm);
            return new PartExtent(lo, hi);
        }) ?? alone;

        private static T? Nested<T>(Func<T> ask)
        {
            if (_nesting >= CellHierarchy.MaxDepth) return default;   // cells that hold each other end here
            _nesting++;
            try { return ask(); }
            finally { _nesting--; }
        }
    }

    [ThreadStatic] private static int _nesting;

    private static bool Overlap(Paths64 a, Paths64 b) => Clipper.Area(Clipper.Intersect(a, b, FillRule.NonZero)) != 0;

    /// <summary>A placement standing wholly inside a package beside it in the same cell, or, with no package, a chip on the board.</summary>
    internal sealed record Found(string Path, LayoutInstance Inst, PlacedPackage? Package, LayoutView Cell, string CellDir, Bbox Box);

    internal static IEnumerable<Found> Find(IReadOnlyList<LayoutInstance> instances, string baseDir, Technology? tech, IReadOnlyList<PlacedPackage> packages,
                                            int dbuPerMicron, string prefix = "", int depth = 0, Func<string?, string, Technology?>? techAt = null,
                                            Dictionary<string, (bool Chip, bool HoldsChips)>? cells = null, IReadOnlyList<string>? pathNames = null)
    {
        if (depth >= CellHierarchy.MaxDepth) yield break;
        cells ??= new(StringComparer.OrdinalIgnoreCase);
        var here = packages.Where(p => p.Path.LastIndexOf('/') == prefix.Length - 1 && p.Path.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        for (int i = 0; i < instances.Count; i++)
        {
            var inst = instances[i];
            string path = prefix + (pathNames?[i] ?? LayoutDesignFlatten.PathOf(inst, i));
            if (packages.Any(p => p.Path == path || p.Path.StartsWith(path + "[", StringComparison.Ordinal) && p.Path.IndexOf('/', path.Length) < 0)) continue;
            if (CellLayoutResolver.Resolve(inst, baseDir, tech) is not { State: CellLayoutState.Resolved, View: { } cell, ResolvedCellDir: { } dir } res) continue;
            var (chip, holdsChips) = techAt is null || tech is null ? default : ChipsOf(inst, res.SourceView ?? cell, dir, tech, techAt, cells, depth);
            if (holdsChips || packages.Any(p => p.Path.StartsWith(path + "/", StringComparison.Ordinal) || p.Path.StartsWith(path + "[", StringComparison.Ordinal)))
            {
                string subDir = CellHierarchy.LayoutBaseDirOf(dir);
                bool array = inst.Rows > 1 || inst.Cols > 1, turned = inst.MirrorX || inst.RotationDegrees != 0;
                var held = (res.SourceView ?? cell).Instances;
                for (int row = 0; row < Math.Max(1, inst.Rows); row++)
                    for (int col = 0; col < Math.Max(1, inst.Cols); col++)
                    {
                        string at = array ? path + LayoutInstanceTransform.ElementName(row, col) : path;
                        if (!holdsChips && !packages.Any(p => p.Path.StartsWith(at + "/", StringComparison.Ordinal))) continue;
                        List<LayoutInstance> children = [];
                        List<string> names = [];
                        for (int k = 0; k < held.Count; k++)
                            foreach (var (composed, element) in LayoutInstanceTransform.ComposeEach(inst, row, col, held[k], elements: turned))
                            {
                                composed.CellRef = LayoutFlatten.RebaseCellRef(held[k].CellRef, subDir, baseDir);
                                (composed.SchematicId, composed.RefDes) = (held[k].SchematicId, held[k].RefDes);
                                children.Add(composed);
                                names.Add(LayoutDesignFlatten.PathOf(held[k], k) + element);
                            }
                        foreach (var f in Find(children, baseDir, tech, packages, dbuPerMicron, at + "/", depth + 1, techAt, cells, names)) yield return f;
                    }
                continue;
            }
            if (here.Count == 0 && !chip || CellHierarchy.InstanceBbox(inst, baseDir) is not { IsEmpty: false } box) continue;
            bool inside = false;
            foreach (var p in here)
            {
                if (p.Placement.Side != inst.Side) continue;
                var body = Region(p, PackageBodies.Rect(p.Body.BodyXMm, p.Body.BodyYMm), dbuPerMicron);
                if (!OutlineOf(inst, baseDir).SelectMany(r => r).All(c => Clipper.PointInPolygon(c, body) != PointInPolygonResult.IsOutside)) continue;
                inside = true;
                if (chip || CellPins.Resolve(cell, tech).Count > 0 && !Lvs.LayoutReadBodies.IsGroundVia(cell, tech)) yield return new Found(path, inst, p, cell, dir, box);
                break;
            }
            if (chip && !inside) yield return new Found(path, inst, null, cell, dir, box);
        }
    }

    /// <summary>Whether a cell is a chip on a board of <paramref name="tech"/>, and whether it places one at any depth. A generated cell is drawn in
    /// the technology of the layout it is placed in, so it is neither.</summary>
    private static (bool Chip, bool HoldsChips) ChipsOf(LayoutInstance placed, LayoutView cell, string dir, Technology tech, Func<string?, string, Technology?> techAt,
                                                        Dictionary<string, (bool, bool)> cells, int depth)
    {
        if (cell.PCellOrigin is not null || depth >= CellHierarchy.MaxDepth) return default;
        if (placed.IsOwnDie) return (true, false);   // of this placement: another of the same cell can be artwork
        if (cells.TryGetValue(dir, out var known)) return known;
        cells[dir] = default;   // a cell that places itself ends here
        if (IsChip(cell, dir, tech, techAt)) return cells[dir] = (true, false);
        string sub = CellHierarchy.LayoutBaseDirOf(dir);
        bool holds = false;
        foreach (var k in cell.Instances)
            if (CellLayoutResolver.Resolve(k, sub, tech) is { State: CellLayoutState.Resolved, View: { } view, ResolvedCellDir: { } at } r
                && ChipsOf(k, r.SourceView ?? view, at, tech, techAt, cells, depth + 1) is { } c && (c.Chip || c.HoldsChips)) { holds = true; break; }
        return cells[dir] = (false, holds);
    }

    private static bool IsChip(LayoutView cell, string dir, Technology tech, Func<string?, string, Technology?> techAt)
    {
        if (CellFolder.ResolvePrimary(dir, ViewType.Layout).ResolvedName is not { } file) return false;
        string folder = CellFolder.SubFolderPath(dir, ViewType.Layout);
        return techAt(cell.TechRef, Path.GetFullPath(Path.Combine(folder, file))) is { } own && ChipCells.IsChip(cell, dir, tech, own);
    }

    /// <summary>The board a chip stands on: its stackup, and the artwork on each layer.</summary>
    internal sealed class BoardFaces(Technology tech, IReadOnlyList<LayoutShape> shapes, int dbuPerMicron, BumpSizes? sizes = null)
    {
        private readonly List<(LayoutShape Shape, Bbox Box)> _shapes =
            [.. PlanarExtractor.WithViaPads(shapes, _ => true).Where(s => s is not LabelShape and not BitmapShape).Select(s => (s, LayoutGeometry.BboxOf(s)))];

        public bool Drawn => _shapes.Count > 0;

        /// <summary>The outermost solid under <paramref name="outline"/>, outward from the bottom of the stackup, and its layer. Copper is
        /// what is drawn, an undrawn ground plane included: a placed layout has no more in 3D.</summary>
        public (long Nm, StackupLayer On)? Under(Paths64 outline, bool onBottom)
        {
            if (!Drawn) return null;
            var bands = Bands(tech).Where(b => b.TopNm > b.BottomNm);
            foreach (var (layer, bottom, top) in onBottom ? bands : bands.Reverse())
                if (layer.Kind == StackupKind.Conductor ? Overlap(outline, On(layer.DrawingLayers, outline)) : layer.Epsr > 1 && Covers(layer, outline))
                    return (onBottom ? -bottom : top, layer);
            return null;
        }

        /// <summary>The solids that show from outside under <paramref name="outline"/>, each where nothing outward of it covers it.</summary>
        public IReadOnlyList<(Paths64 Region, long Nm)> Pieces(Paths64 outline, bool onBottom) => [.. Showing(outline, onBottom, null).Select(p => (p.Region, p.Nm))];

        /// <summary>The outermost metal that shows from outside under a region, down from layer <paramref name="from"/>.</summary>
        /// <param name="throughCoat">Where none shows, that under a coat with no opening there.</param>
        public Metal? MetalAt(Paths64 region, bool onBottom, StackupLayer? from, bool throughCoat = false)
        {
            if (Outermost(false) is { } shows) return shows;
            return throughCoat && Outermost(true) is { On: { } under } covered && Footprints.Bumps.ClosedCoat(tech, under, this, covered.Region) is { } coat ? covered with { Coat = coat } : null;

            Metal? Outermost(bool bare)
                => Showing(region, onBottom, from, bare).Where(p => p.Layer.Kind == StackupKind.Conductor).OrderByDescending(p => p.Nm).FirstOrDefault() is { Layer: { } on } m
                    ? new Metal(m.Region, m.Nm, on, null, null, () => Footprints.Bumps.TwoNets(m.Region, on, _copper)) : null;
        }

        private readonly Lazy<Extraction.CopperPieces> _copper = new(() => Extraction.CopperPieces.Build(shapes, tech));

        /// <summary>The bumps drawn on it.</summary>
        public IReadOnlyList<Bump> Bumps => _bumps ??= Footprints.Bumps.DrawnIn(tech, this, dbuPerMicron, (pad, on) => Footprints.Bumps.Points(pad) is [var (x, y), ..]
            ? on.DrawingLayers.Select(k => _copper.Value.NameAt(x, y, k)).FirstOrDefault(n => n is not null) : null, sizes);
        private IReadOnlyList<Bump>? _bumps;

        /// <summary>The outline of each shape on a layer.</summary>
        public IEnumerable<Paths64> Each(LayerKey key)
            => _shapes.Where(s => s.Shape.Layer == key).Select(s => Outlines(s.Shape)).Where(p => p.Count > 0);

        /// <param name="bare">Without what coats the outermost metal.</param>
        private List<(Paths64 Region, long Nm, StackupLayer Layer)> Showing(Paths64 outline, bool onBottom, StackupLayer? from, bool bare = false)
        {
            var pieces = new List<(Paths64, long, StackupLayer)>();
            if (!Drawn) return pieces;
            var bands = Bands(tech).Where(b => b.TopNm > b.BottomNm);
            var left = outline;
            foreach (var (layer, bottom, top) in (onBottom ? bands : bands.Reverse()).SkipWhile(b => from is not null && !ReferenceEquals(b.Layer, from)))
            {
                if (Clipper.Area(left) == 0) break;
                if (layer.Kind == StackupKind.Conductor) bare = false;
                else if (bare || !(layer.Epsr > 1)) continue;
                var solid = layer.Kind == StackupKind.Conductor ? On(layer.DrawingLayers, left)
                          : layer.PresentWithLayer is { Length: > 0 } tie ? KeysOf(tech, tie) is { } film ? On(film, left) : left
                          : layer.OpenWithLayer is { Length: > 0 } mask && KeysOf(tech, mask) is { } open ? Clipper.Difference(left, On(open, left), FillRule.NonZero)
                          : left;
                var here = Clipper.Intersect(left, solid, FillRule.NonZero);
                if (Clipper.Area(here) == 0) continue;
                pieces.Add((here, onBottom ? -bottom : top, layer));
                left = Clipper.Difference(left, solid, FillRule.NonZero);
            }
            return pieces;
        }

        private bool Covers(StackupLayer layer, Paths64 outline)
        {
            if (layer.PresentWithLayer is { Length: > 0 } tie)
                return KeysOf(tech, tie) is not { } film || Overlap(outline, On(film, outline));
            return layer.OpenWithLayer is not { Length: > 0 } mask || KeysOf(tech, mask) is not { } open
                   || Clipper.Area(Clipper.Difference(outline, On(open, outline), FillRule.NonZero)) != 0;
        }

        /// <summary>What is drawn on some layers near a region, cut to it.</summary>
        public Paths64 On(IReadOnlyList<LayerKey> keys, Paths64 outline) => Clipper.Intersect(outline, Near(keys, outline), FillRule.NonZero);

        private Paths64 Near(IReadOnlyList<LayerKey> keys, Paths64 outline)
        {
            var near = Clipper.GetBounds(outline);
            var found = new Paths64();
            foreach (var (shape, box) in _shapes)
            {
                if (!keys.Contains(shape.Layer) || box.MaxX < near.left || box.MinX > near.right || box.MaxY < near.top || box.MinY > near.bottom) continue;
                found.AddRange(Outlines(shape));
            }
            return Clipper.Union(found, FillRule.NonZero);
        }

        private Paths64 Outlines(LayoutShape shape)
        {
            var found = new Paths64();
            foreach (var p in PlanarExtractor.ToPolygons(shape, tech, 1.0 / (dbuPerMicron * 1e6)))
            {
                Paths64 outer = [Ring(p.Outer)];
                found.AddRange(p.HoleRings.Count == 0 ? Clipper.Union(outer, FillRule.NonZero) : Clipper.Difference(outer, [.. p.HoleRings.Select(Ring)], FillRule.NonZero));
            }
            return found;
        }

        private Path64 Ring(IReadOnlyList<EmPoint> r) => [.. r.Select(q => new Point64(Math.Round(q.X * dbuPerMicron * 1e6), Math.Round(q.Y * dbuPerMicron * 1e6)))];
    }

    /// <summary>The stackup's layers and where each lies above its bottom, lowest first. A via has no band of its own.</summary>
    internal static IEnumerable<(StackupLayer Layer, long BottomNm, long TopNm)> Bands(Technology tech)
    {
        long z = 0;
        foreach (var l in tech.Stackup.Layers.Reverse<StackupLayer>())
        {
            if (l.Kind == StackupKind.Via) continue;
            long top = z + LayoutUnits.DbuToNm(Math.Max(0, l.ThicknessDbu), LayoutUnits.DefaultDbuPerMicron);
            yield return (l, z, top);
            z = top;
        }
    }

    /// <summary>The layers a stackup row's opening or film is drawn on, named by the row they belong to or by the layer.</summary>
    private static IReadOnlyList<LayerKey>? KeysOf(Technology tech, string name)
        => tech.Stackup.Layers.FirstOrDefault(l => l.Kind == StackupKind.Conductor && l.Name == name)?.DrawingLayers
           ?? (tech.Layers.FirstOrDefault(l => l.Name == name) is { } drawing ? [drawing.Key] : null);

    /// <summary>The layers a coat's openings are drawn on; none for one that nothing opens.</summary>
    internal static IReadOnlyList<LayerKey> OpeningsOf(Technology tech, StackupLayer coat)
        => coat.OpenWithLayer is { Length: > 0 } mask ? KeysOf(tech, mask) ?? [] : [];

    private static PartExtent? ExtentOf(LayoutView cell, string clay, Technology tech)
    {
        var drawn = CellHierarchy.OccupiedLayerKeys(cell, Path.GetDirectoryName(clay)!, tech);
        var solid = Bands(tech).Where(b => b.TopNm > b.BottomNm
            && (b.Layer.Kind == StackupKind.Conductor ? drawn is null || b.Layer.DrawingLayers.Any(drawn.Contains)
                : b.Layer.Epsr > 1 && (drawn is null || b.Layer.PresentWithLayer is not { Length: > 0 } tie || KeysOf(tech, tie) is not { } film || film.Any(drawn.Contains)))).ToList();
        return solid.Count == 0 ? null : new PartExtent(solid[0].BottomNm, solid[^1].TopNm);
    }

    private static Paths64 OutlineOf(LayoutInstance inst, string baseDir)
    {
        var box = CellHierarchy.BasePlacementBbox(new LayoutInstance { CellRef = inst.CellRef }, baseDir);
        var rings = new Paths64();
        for (int row = 0; row < Math.Max(1, inst.Rows); row++)
            for (int col = 0; col < Math.Max(1, inst.Cols); col++)
                rings.Add([.. new[] { (box.MinX, box.MinY), (box.MaxX, box.MinY), (box.MaxX, box.MaxY), (box.MinX, box.MaxY) }.Select(q =>
                {
                    var (x, y) = LayoutInstanceTransform.TransformPoint(q.Item1, q.Item2, inst, row, col);
                    return new Point64(x, y);
                })]);
        return rings;
    }

    private static Path64 Region(PlacedPackage p, IReadOnlyList<(decimal X, decimal Y)> plan, int dbuPerMicron) => [.. plan.Select(q =>
    {
        var (x, y) = p.At(q.X, q.Y, dbuPerMicron);
        return new Point64((long)Math.Round(x), (long)Math.Round(y));
    })];

    /// <summary>The solids under <paramref name="outline"/> and their tops above the package's underside. None with only mold there.</summary>
    private static List<(Paths64 Region, long Nm)> Under(PlacedPackage p, Paths64 outline, IReadOnlyList<InsidePart> placed, int dbuPerMicron)
    {
        var b = p.Body;
        var found = new List<(Paths64, long)>();
        void Solid(decimal topMm, Paths64 region) => At((long)(topMm * 1_000_000m), region);
        void At(long nm, Paths64 region)
        {
            var over = Clipper.Intersect(outline, region, FillRule.NonZero);
            if (Clipper.Area(over) != 0) found.Add((over, nm));
        }
        if (b.Pad is { } pad) Solid(b.PadTopMm, [Region(p, pad, dbuPerMicron)]);
        foreach (var lead in b.Leads) Solid(b.LeadZMm + b.LeadTMm, [Region(p, lead.Plan, dbuPerMicron)]);
        if (b.Family == PackageFamily.Ceramic)
            Solid(b.LeadZMm, Clipper.Difference([Region(p, PackageBodies.Rect(b.BodyXMm, b.BodyYMm), dbuPerMicron)],
                                                [Region(p, PackageBodies.Rect(b.WindowMm.X, b.WindowMm.Y), dbuPerMicron)], FillRule.NonZero));
        foreach (var part in placed) if (ReferenceEquals(part.Package, p) && part.HighestUnder(outline) is { } nm) At(nm, part.Outline);
        return found;
    }
}
