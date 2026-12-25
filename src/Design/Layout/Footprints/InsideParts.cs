// The parts a layout places inside its packages, or on its board as chips of another technology, and how high each one stands.
//
// A part is assembled onto the highest solid under it that is neither mold nor a lid: the pad or flange, a lead or a ceramic frame it
// reaches over, or what a part already there has under it, its own face or a part it holds in turn. Which of two overlapping parts is the lower one is the layout's own drawing order: the
// earlier placement is underneath, as it is drawn.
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
    private List<(Bbox Box, LayoutShape Shape, long TopNm)>? _metal;

    public bool OnBottom => Placement.Side == PlacementSide.Bottom;

    /// <summary>For one on the board, the layer of the board's stackup it stands on, itself or through the parts under it.</summary>
    public StackupLayer? On { get; init; }

    /// <summary>What it stands on, by name: a layer, another part, or its package.</summary>
    public string Under { get; init; } = "";

    public bool Covers(long x, long y) => Outline.Any(r => Clipper.PointInPolygon(new Point64(x, y), r) != PointInPolygonResult.IsOutside);

    /// <summary>The top of the part, outward from its datum. What stands on it stands on <see cref="HighestUnder"/>.</summary>
    public long TopNm => RestsNm + Extent.TopNm - Extent.BottomNm;

    /// <summary>The highest solid under a region of its cell's own plan, above the bottom of its stackup, and whether that is a part it holds.</summary>
    internal Func<Paths64, (long Nm, bool Held)?>? FaceUnder { get; init; }

    /// <summary>The highest solid of the part under <paramref name="outline"/>, outward from its datum: its own metal or dielectric there, or a
    /// part it holds. Null where it has none.</summary>
    internal long? HighestUnder(Paths64 outline)
    {
        if (FaceUnder is null) return TopNm;
        long? top = null;
        for (int row = 0; row < Math.Max(1, Placement.Rows); row++)
            for (int col = 0; col < Math.Max(1, Placement.Cols); col++)
            {
                var own = Outline[row * Math.Max(1, Placement.Cols) + col];
                var over = Clipper.Intersect(outline, [own], FillRule.NonZero);
                if (Clipper.Area(over) == 0) continue;
                var local = new Paths64(over.Select(ring => new Path64(ring.Select(q =>
                {
                    var (x, y) = LayoutInstanceTransform.InverseTransformPoint(q.X, q.Y, Placement, row, col);
                    return new Point64(Math.Round(x), Math.Round(y));
                }))));
                // Its metal is built as a sheet at its foot in some 3D views, which its extent knows and its stackup does not.
                if (FaceUnder(local) is { } at && (at.Held ? at.Nm : Math.Min(at.Nm, Extent.TopNm)) is var nm && (top is null || nm > top)) top = nm;
            }
        return top is { } t ? RestsNm + t - Extent.BottomNm : null;
    }

    /// <summary>The top of its highest metal at a point, outward from its datum; its own top where there is none. Metal under its substrate
    /// is not a top: a die's back metal lies under the whole die, and a foot beside its pads stood on it, inside the die.</summary>
    public long TopAt(long x, long y)
    {
        _metal ??= Metal();
        double per = 1.0 / (DbuPerMicron * 1e6);
        long? top = null;
        foreach (var (box, shape, z) in _metal)
            if ((top is null || z > top) && z > SubstrateTopNm && box.Contains(x, y)
                && PlanarExtractor.ToPolygons(shape, Tech, per).Any(p => p.Contains(x * per, y * per))) top = z;
        return top is { } t ? RestsNm + t - Extent.BottomNm : TopNm;
    }

    // The top of the lowest solid dielectric of its stackup, in the stackup's own frame.
    private long SubstrateTopNm => InsideParts.Bands(Tech)
        .Where(b => b.Layer.Kind != StackupKind.Conductor && b.Layer.Epsr > 1 && b.TopNm > b.BottomNm && b.TopNm > Extent.BottomNm)
        .Select(b => b.TopNm).DefaultIfEmpty(long.MinValue).First();

    private List<(Bbox, LayoutShape, long)> Metal()
    {
        var tops = new Dictionary<LayerKey, long>();
        foreach (var (layer, _, top) in InsideParts.Bands(Tech))
            if (layer.Kind == StackupKind.Conductor) foreach (var key in layer.DrawingLayers) tops[key] = top;
        var upright = LayoutGeometry.Clone(Placement);
        upright.Side = PlacementSide.Top;   // which face of the board it is on does not change its own layers
        return [.. PlanarExtractor.WithViaPads(LayoutFlatten.FlattenAllLevels(upright, BaseDir, Tech).Shapes, tops.ContainsKey)
                                  .Where(s => s is not LabelShape and not BitmapShape && tops.ContainsKey(s.Layer))
                                  .Select(s => (LayoutGeometry.BboxOf(s), s, tops[s.Layer]))];
    }

    /// <summary>Each element's frame, the bottom of its stackup at z = 0, carried into the layout's, metres.</summary>
    /// <param name="datumM">The height of its datum there.</param>
    public IEnumerable<(string Path, C3dTransform ToLayout)> Frames(double datumM)
    {
        var (c, s) = LayoutAngle.CosSin(Placement.RotationDegrees);
        double mx = Placement.MirrorX ? -1 : 1, up = OnBottom ? -1 : 1;
        bool array = Placement.Rows > 1 || Placement.Cols > 1;
        for (int row = 0; row < Math.Max(1, Placement.Rows); row++)
            for (int col = 0; col < Math.Max(1, Placement.Cols); col++)
            {
                var (x, y) = LayoutInstanceTransform.ArrayCellOrigin(Placement, row, col);
                yield return (array ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Path}[{row},{col}]") : Path,
                              new C3dTransform(c * mx, -s, 0, s * mx, c, 0, 0, 0, up, C3dLowering.Metres(x, DbuPerMicron), C3dLowering.Metres(y, DbuPerMicron),
                                               datumM + up * (RestsNm - Extent.BottomNm) * 1e-9));
            }
    }
}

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
    public static readonly InsideParts None = new([], []);

    /// <summary>Every part inside a package of <paramref name="packages"/> and every chip on the board, lowest first.</summary>
    /// <param name="techAt">A technology reference and the layout file that states it, to the technology.</param>
    /// <param name="boardShapes">The layout's artwork, flattened, without the parts whose paths it is given: what a chip on the board stands on.</param>
    /// <param name="extentOf">What a part's solids span. Null reads it off the stackup and the layers its artwork uses.</param>
    public static InsideParts Of(IReadOnlyList<LayoutInstance> instances, string baseDir, Technology? tech, IReadOnlyList<PlacedPackage> packages,
                                 int dbuPerMicron, Func<string?, string, Technology?> techAt, Func<IReadOnlySet<string>, IReadOnlyList<LayoutShape>> boardShapes,
                                 Func<string, PartExtent?>? extentOf = null, Func<string, string?>? refusalOf = null)
    {
        if (instances.Count == 0) return None;
        var (parts, unseated) = (new List<InsidePart>(), new List<UnseatedPart>());
        var all = Find(instances, baseDir, tech, packages, dbuPerMicron, techAt: techAt).ToList();
        var board = new Lazy<BoardFaces?>(() => tech is null ? null
            : new BoardFaces(tech, boardShapes(all.Where(f => f.Package is null).Select(f => f.Path).ToHashSet(StringComparer.Ordinal)), dbuPerMicron));
        foreach (var f in all)
        {
            string? refusal = null;
            if (Seat(f, out string why, ref refusal) is { } part) parts.Add(part);
            else unseated.Add(new UnseatedPart(f.Path, f.Box, why, f.Package is not null) { Refusal = refusal });
        }
        return new InsideParts(parts, unseated);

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
            if ((extentOf is null ? ExtentOf(f.Cell, clay, own) : extentOf(clay)) is not { } extent)
            {
                refusal = refusalOf?.Invoke(clay);
                return null;
            }
            var outline = OutlineOf(f.Inst, baseDir);
            var face = FaceOf(f.Cell, clay, own);
            long gap = LayoutUnits.DbuToNm(f.Inst.StandoffDbu, dbuPerMicron);
            if (f.Package is null)
            {
                if (f.Inst.StandsOn is { Length: > 0 } named)
                {
                    why = $"is set to stand on '{named}', which is no layer of this stackup";
                    foreach (var (layer, bottom, top) in Bands(tech!))
                        if (string.Equals(layer.Name, named, StringComparison.OrdinalIgnoreCase))
                            return new InsidePart(f.Path, f.Inst, null, clay, own, outline, extent, (f.Inst.Side == PlacementSide.Bottom ? -bottom : top) + gap, baseDir, dbuPerMicron)
                                { On = layer, Under = layer.Name, FaceUnder = face };
                    return null;
                }
                why = "has nothing under it";
                var below = board.Value?.Under(outline, f.Inst.Side == PlacementSide.Bottom);
                string? under = below?.On.Name;
                foreach (var part in parts)
                    if (part.Package is null && part.OnBottom == (f.Inst.Side == PlacementSide.Bottom) && part.HighestUnder(outline) is { } nm && (below is null || nm > below.Value.Nm))
                        (below, under) = ((nm, part.On!), part.Path);
                // A layout that draws nothing has no board in 3D either: a stack of dies alone stands at the bottom.
                if (below is null && board.Value is { Drawn: false } && Bands(tech!).FirstOrDefault().Layer is { } lowest) (below, under) = ((0, lowest), "the bottom");
                return below is { } b ? new InsidePart(f.Path, f.Inst, null, clay, own, outline, extent, b.Nm + gap, baseDir, dbuPerMicron) { On = b.On, Under = under!, FaceUnder = face } : null;
            }
            why = $"has nothing under it: {f.Package.Path} has no pad there";
            if (Under(f.Package, outline, parts, dbuPerMicron) is not { } rests) return null;
            return new InsidePart(f.Path, f.Inst, f.Package, clay, own, outline, extent, rests + gap, baseDir, dbuPerMicron) { Under = f.Package.Path, FaceUnder = face };
        }

        // Its face as a layout: the artwork, and the parts it holds in a technology of their own, at any depth. Read only when something stands on it.
        Func<Paths64, (long Nm, bool Held)?> FaceOf(LayoutView cell, string clay, Technology own)
        {
            var read = new Lazy<(BoardFaces Faces, IReadOnlyList<InsidePart> Held)>(() =>
            {
                string dir = Path.GetDirectoryName(clay)!;
                IReadOnlyList<LayoutShape> Shapes(IReadOnlySet<string> without) => EmGeometry.Flatten(cell, clay, own, without).Shapes;
                var held = Of(cell.Instances, dir, own, PlacedPackages.Of(cell.Instances, dir, own), cell.DbuPerMicron, techAt, Shapes, extentOf, refusalOf).Parts;
                return (new BoardFaces(own, Shapes(held.Select(p => p.Path).ToHashSet(StringComparer.Ordinal)), cell.DbuPerMicron), held);
            });
            return region =>
            {
                if (_nesting >= CellHierarchy.MaxDepth) return null;   // cells that hold each other end here
                _nesting++;
                try
                {
                    (long, bool)? top = read.Value.Faces.Under(region, onBottom: false) is { } face ? (face.Nm, false) : null;
                    foreach (var part in read.Value.Held)
                        if (part.Package is null && !part.OnBottom && part.HighestUnder(region) is { } nm && (top is null || nm > top.Value.Item1)) top = (nm, true);
                    return top;
                }
                finally { _nesting--; }
            };
        }
    }

    [ThreadStatic] private static int _nesting;

    private static bool Overlap(Paths64 a, Paths64 b) => Clipper.Area(Clipper.Intersect(a, b, FillRule.NonZero)) != 0;

    /// <summary>A placement standing wholly inside a package beside it in the same cell, or, with no package, a chip on the board.</summary>
    internal sealed record Found(string Path, LayoutInstance Inst, PlacedPackage? Package, LayoutView Cell, string CellDir, Bbox Box);

    internal static IEnumerable<Found> Find(IReadOnlyList<LayoutInstance> instances, string baseDir, Technology? tech, IReadOnlyList<PlacedPackage> packages,
                                            int dbuPerMicron, string prefix = "", int depth = 0, Func<string?, string, Technology?>? techAt = null,
                                            Dictionary<string, (bool Chip, bool HoldsChips)>? cells = null)
    {
        if (depth >= CellHierarchy.MaxDepth) yield break;
        cells ??= new(StringComparer.OrdinalIgnoreCase);
        var here = packages.Where(p => p.Path.LastIndexOf('/') == prefix.Length - 1 && p.Path.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        for (int i = 0; i < instances.Count; i++)
        {
            var inst = instances[i];
            string path = prefix + LayoutDesignFlatten.PathOf(inst, i);
            if (packages.Any(p => p.Path == path || p.Path.StartsWith(path + "[", StringComparison.Ordinal) && p.Path.IndexOf('/', path.Length) < 0)) continue;
            if (CellLayoutResolver.Resolve(inst, baseDir, tech) is not { State: CellLayoutState.Resolved, View: { } cell, ResolvedCellDir: { } dir } res) continue;
            var (chip, holdsChips) = techAt is null || tech is null ? default : ChipsOf(inst, res.SourceView ?? cell, dir, tech, techAt, cells, depth);
            if (packages.Any(p => p.Path.StartsWith(path + "/", StringComparison.Ordinal)) || holdsChips)
            {
                string subDir = CellHierarchy.LayoutBaseDirOf(dir);
                var children = (res.SourceView ?? cell).Instances.Select(k =>
                {
                    var composed = LayoutInstanceTransform.ComposeInstances(inst, 0, 0, k);
                    composed.CellRef = LayoutFlatten.RebaseCellRef(k.CellRef, subDir, baseDir);
                    (composed.SchematicId, composed.RefDes) = (k.SchematicId, k.RefDes);
                    return composed;
                }).ToList();
                foreach (var f in Find(children, baseDir, tech, packages, dbuPerMicron, path + "/", depth + 1, techAt, cells)) yield return f;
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
        if (placed.StackedDie) return (true, false);   // of this placement: another of the same cell can be artwork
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
    private sealed class BoardFaces(Technology tech, IReadOnlyList<LayoutShape> shapes, int dbuPerMicron)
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

        private bool Covers(StackupLayer layer, Paths64 outline)
        {
            if (layer.PresentWithLayer is { Length: > 0 } tie)
                return KeysOf(tie) is not { } film || Overlap(outline, On(film, outline));
            return layer.OpenWithLayer is not { Length: > 0 } mask || KeysOf(mask) is not { } open
                   || Clipper.Area(Clipper.Difference(outline, On(open, outline), FillRule.NonZero)) != 0;
        }

        private IReadOnlyList<LayerKey>? KeysOf(string name)
            => tech.Stackup.Layers.FirstOrDefault(l => l.Kind == StackupKind.Conductor && l.Name == name)?.DrawingLayers
               ?? (tech.Layers.FirstOrDefault(l => l.Name == name) is { } drawing ? [drawing.Key] : null);

        private Paths64 On(IReadOnlyList<LayerKey> keys, Paths64 outline)
        {
            var near = Clipper.GetBounds(outline);
            var found = new Paths64();
            foreach (var (shape, box) in _shapes)
            {
                if (!keys.Contains(shape.Layer) || box.MaxX < near.left || box.MinX > near.right || box.MaxY < near.top || box.MinY > near.bottom) continue;
                foreach (var p in PlanarExtractor.ToPolygons(shape, tech, 1.0 / (dbuPerMicron * 1e6)))
                {
                    Paths64 outer = [Ring(p.Outer)];
                    found.AddRange(p.HoleRings.Count == 0 ? Clipper.Union(outer, FillRule.NonZero) : Clipper.Difference(outer, [.. p.HoleRings.Select(Ring)], FillRule.NonZero));
                }
            }
            return Clipper.Union(found, FillRule.NonZero);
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

    private static PartExtent? ExtentOf(LayoutView cell, string clay, Technology tech)
    {
        var drawn = CellHierarchy.OccupiedLayerKeys(cell, Path.GetDirectoryName(clay)!, tech);
        var solid = Bands(tech).Where(b => b.TopNm > b.BottomNm
            && (b.Layer.Kind == StackupKind.Conductor ? drawn is null || b.Layer.DrawingLayers.Any(drawn.Contains) : b.Layer.Epsr > 1)).ToList();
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

    /// <summary>The top of the highest solid under <paramref name="outline"/> above the package's underside, or null with only mold there.</summary>
    private static long? Under(PlacedPackage p, Paths64 outline, IReadOnlyList<InsidePart> placed, int dbuPerMicron)
    {
        var b = p.Body;
        long? top = null;
        void Solid(decimal topMm, Paths64 region) => At((long)(topMm * 1_000_000m), region);
        void At(long nm, Paths64 region)
        {
            if ((top is null || nm > top) && Clipper.Area(Clipper.Intersect(outline, region, FillRule.NonZero)) != 0) top = nm;
        }
        if (b.Pad is { } pad) Solid(b.PadTopMm, [Region(p, pad, dbuPerMicron)]);
        foreach (var lead in b.Leads) Solid(b.LeadZMm + b.LeadTMm, [Region(p, lead.Plan, dbuPerMicron)]);
        if (b.Family == PackageFamily.Ceramic)
            Solid(b.LeadZMm, Clipper.Difference([Region(p, PackageBodies.Rect(b.BodyXMm, b.BodyYMm), dbuPerMicron)],
                                                [Region(p, PackageBodies.Rect(b.WindowMm.X, b.WindowMm.Y), dbuPerMicron)], FillRule.NonZero));
        foreach (var part in placed) if (ReferenceEquals(part.Package, p) && part.HighestUnder(outline) is { } nm) At(nm, part.Outline);
        return top;
    }
}
