// Geometry snap — the query engine (docs/sonnet-briefs/brief-snap-distance-and-geometry-snap.md §2.2).
// Framework-free. Bounds candidates via the L2b spatial index (R-snp-14) for instance discovery and
// for the near-shape set intersections/nearest-on-edge draw from; transforms the CURSOR into each
// nested instance's local frame rather than transforming geometry into world space (R-snp-13); and
// computes relational (intersection) candidates live over that bounded set — never indexed (R-snp-12).
//
// Scope note: intersection candidates are computed among TOP-LEVEL shapes only (never reaching inside
// a resolved instance) — a deliberate, stated simplification. The brief allows cross-instance
// projected intersections; restricting to the top level keeps the live pairwise test bounded and
// simple while still covering the common "snap a new trace to where two existing shapes cross" case.
// Nested-instance recursion has no cycle-visiting-set of its own (unlike CellHierarchy.ResolveForWalk)
// — CellHierarchy.MaxDepth alone bounds termination, which is sufficient here since a snap query never
// mutates anything and a pathological cycle merely wastes MaxDepth recursion levels once, not forever.

using CircuitRF.Design.Layout.Footprints;

namespace CircuitRF.Render;

/// <summary>Plain mutable counters — asserted directly in tests, no <c>Stopwatch</c> (R-L2a-3),
/// mirroring <c>LayoutFrameCounters</c>'s own shape.</summary>
public struct SnapQueryCounters
{
    public int FeaturesExamined;
    public int CandidatesReturned;
    public int IntersectionPairsTested;

    /// <summary>Grid buckets the near-cursor lookup walked, INCLUDING empty ones. Counted separately
    /// from <see cref="FeaturesExamined"/> because the two came apart badly once: a cell whose
    /// features are all at one point buckets at 1 DBU, so a board-scale query radius asked for ~10^12
    /// empty probes while examining a single feature — a hang that no feature-count budget could see.
    /// <see cref="LayoutSnapFeatureIndex.QueryNear"/> now clamps its sweep to the POPULATED bucket
    /// range and walks it in rings outward from the cursor, so the probe count is a property of the
    /// cell rather than of the query radius — and this is what makes that bound assertable.</summary>
    public long BucketsProbed;
}

/// <summary>One straight outline edge in world coordinates, with its unit OUTWARD normal — the side away from the
/// copper. A body drag pulls a dragged edge flush against a stationary one facing it (R-dfr22-3-1).</summary>
public readonly record struct SnapEdge(double X0, double Y0, double X1, double Y1, double Nx, double Ny, LayerKey Layer);

public static class LayoutSnapQuery
{
    /// <summary>
    /// Finds every snap candidate within <paramref name="tolDbu"/> of (<paramref name="worldX"/>,
    /// <paramref name="worldY"/>), sorted by priority (R-snp-5: Pin &gt; CornerEndpoint &gt;
    /// Intersection &gt; Midpoint &gt; Centroid &gt; Nearest) then by distance to the cursor.
    /// <paramref name="excludeShapeIndices"/>/<paramref name="excludeInstanceIndices"/> (top-level only)
    /// let a live drag skip whatever geometry it is currently moving — brief-geometry-snap-followups.md
    /// R-snpf-4/5: a SET, not a single index, because a multi-shape (or instance) selection must
    /// exclude every dragged member, not just one. Never mutates anything — safe to call on every
    /// qualifying pointer move (the caller is responsible for R-snp-16's sub-pixel skip).
    /// </summary>
    public static IReadOnlyList<SnapCandidate> FindCandidates(
        LayoutView view, Technology? tech, string baseDir,
        long worldX, long worldY, long tolDbu, bool includeIntersections,
        IReadOnlySet<int>? excludeShapeIndices, IReadOnlySet<int>? excludeInstanceIndices, ref SnapQueryCounters counters)
    {
        var result = new LayoutSnapCandidateSet(worldX, worldY);
        if (tolDbu <= 0) return [];

        var layerVisible = new LayerVisibility(tech);

        // ── Top-level intrinsic features (corner/midpoint/centroid/pin) — R-snp-12 ────────────────
        // The two filters are handed to the index rather than applied to what it returns, so its own
        // cap can only ever discard a feature that would have survived them — see QueryNear's `accept`.
        bool AcceptTop(IntrinsicSnapFeature f) =>
            (excludeShapeIndices is null || !excludeShapeIndices.Contains(f.OwnerShapeIndex))
            && layerVisible[f.Layer];   // locked IS snappable — only Visible gates

        var topIndex = LayoutSnapFeatureIndex.Get(view, tech);
        foreach (var f in topIndex.QueryNear(worldX, worldY, tolDbu, ref counters,
                                             LayoutSnapCandidateSet.Cap, AcceptTop))
            result.Add(new SnapCandidate(f.Kind, f.X, f.Y, f.Layer, false, f.OwnerShapeIndex));

        // ── L2b spatial index — bounds instance discovery AND the near-shape set below (R-snp-14) ──
        var queryRect = new Bbox(worldX - tolDbu, worldY - tolDbu, worldX + tolDbu, worldY + tolDbu);
        Bbox InstanceBboxFor(LayoutInstance inst) => CellHierarchy.InstanceBbox(inst, baseDir);
        var entries = view.SpatialIndex.QueryIntersecting(
            view.Shapes, view.Instances, InstanceBboxFor, CellLayoutResolver.Generation, queryRect);

        var nearShapeIndices = new List<int>();
        foreach (var entry in entries)
        {
            if (entry.Kind == SpatialEntryKind.Shape)
            {
                if (excludeShapeIndices is not null && excludeShapeIndices.Contains(entry.Index)) continue;
                if (entry.Index < 0 || entry.Index >= view.Shapes.Count) continue;
                // §2.5: hidden layers contribute nothing — Nearest/Intersection candidates must obey
                // the same visibility gate the intrinsic-feature loop above already applies.
                if (!layerVisible[view.Shapes[entry.Index].Layer]) continue;
                nearShapeIndices.Add(entry.Index);
            }
            else
            {
                if (entry.Index < 0 || entry.Index >= view.Instances.Count) continue;
                if (excludeInstanceIndices is not null && excludeInstanceIndices.Contains(entry.Index)) continue;
                // R-snp-13: transform the cursor into the instance's local frame, never the geometry.
                RecurseInstance(view.Instances[entry.Index], baseDir, worldX, worldY, tolDbu, tech,
                    layerVisible, ref result, entry.Index, depth: 0, ref counters);
            }
        }

        // ── Intersections — relational, computed live over the bounded near-shape set, never indexed ──
        if (includeIntersections)
            AddIntersectionCandidates(view, tech, nearShapeIndices, worldX, worldY, tolDbu, ref result, ref counters);

        // ── Nearest point on edge — lowest priority, same bounded near-shape set ──────────────────
        AddNearestOnEdgeCandidates(view, tech, nearShapeIndices, worldX, worldY, tolDbu, ref result, ref counters);

        var sorted = result.ToSortedList();
        counters.CandidatesReturned = sorted.Count;
        return sorted;
    }

    /// <summary>
    /// Recurses one instance placement (every array cell) — resolves its sub-cell, inverse-transforms
    /// the cursor (already expressed in THIS call's caller frame) into the sub-cell's own local frame,
    /// queries that sub-cell's own cached feature index, then forward-transforms any hits back into
    /// the caller's frame before adding them to <paramref name="result"/>. Recurses into the sub-cell's
    /// OWN nested instances the same way, one level at a time, so an arbitrarily (but depth-capped)
    /// deep hierarchy composes correctly without ever materializing a shape in world space.
    /// </summary>
    private static void RecurseInstance(
        LayoutInstance inst, string baseDir, double callerCursorX, double callerCursorY, long tolDbu,
        Technology? tech, LayerVisibility layerVisible, ref LayoutSnapCandidateSet result,
        int topLevelOwnerIndex, int depth, ref SnapQueryCounters counters)
    {
        if (depth >= CellHierarchy.MaxDepth) return;
        var res = CellLayoutResolver.Resolve(inst, baseDir, tech);
        if (res.State != CellLayoutState.Resolved) return;

        string subBaseDir = CellHierarchy.LayoutBaseDirOf(res.ResolvedCellDir!);
        int rows = Math.Max(1, inst.Rows), cols = Math.Max(1, inst.Cols);
        // A chip's layers are shown and hidden by its own technology, as they are drawn.
        if (ChipCells.OwnTechnologyOfChip(inst, res.SourceView!, res.ResolvedCellDir!, tech) is { } own)
        {
            if (tech is { ChipsVisible: false }) return;
            (tech, layerVisible) = (own, new LayerVisibility(own));
        }

        bool AcceptVisible(IntrinsicSnapFeature f) => layerVisible[f.Layer];

        for (int r = 0; r < rows; r++)
        for (int c = 0; c < cols; c++)
        {
            var (lx, ly) = LayoutInstanceTransform.InverseTransformPoint(callerCursorX, callerCursorY, inst, r, c);
            long localTol = (long)Math.Round(tolDbu / Math.Max(Math.Abs(inst.Mag), 1e-9));
            long lxi = (long)Math.Round(lx), lyi = (long)Math.Round(ly);

            var idx = LayoutSnapFeatureIndex.Get(res.View!, tech);
            foreach (var f in idx.QueryNear(lxi, lyi, localTol, ref counters,
                                            LayoutSnapCandidateSet.Cap, AcceptVisible))
            {
                var (wx, wy) = LayoutInstanceTransform.TransformPoint(f.X, f.Y, inst, r, c);
                result.Add(new SnapCandidate(f.Kind, wx, wy, f.Layer, true, topLevelOwnerIndex));
            }

            foreach (var nested in res.View!.Instances)
            {
                // Bounded in the NESTED frame, which orders identically to the caller's: every
                // placement transform here is a similarity, so it scales all distances by the same
                // factor and cannot reorder two candidates.
                var nestedLocal = new LayoutSnapCandidateSet((long)Math.Round(lx), (long)Math.Round(ly));
                RecurseInstance(nested, subBaseDir, lx, ly, localTol, tech, layerVisible, ref nestedLocal, topLevelOwnerIndex, depth + 1, ref counters);
                foreach (var cand in nestedLocal.ToSortedList())
                {
                    var (wx, wy) = LayoutInstanceTransform.TransformPoint(cand.X, cand.Y, inst, r, c);
                    result.Add(cand with { X = wx, Y = wy });
                }
            }
        }
    }

    // ── Outline edges, for a body drag's edge-to-edge snap (R-dfr22-3-1) ─────────────────────────

    /// <summary>
    /// The outer outline of every shape and placed instance whose box meets <paramref name="region"/>, in world
    /// coordinates, each edge with its unit OUTWARD normal — what a dragged edge can be pulled flush against.
    /// Bounded by the same L2b spatial index <see cref="FindCandidates"/> uses (no second search structure), filtered
    /// to <paramref name="layers"/> (contact is a same-layer question: a plane under a line is not an edge it meets),
    /// and capped at <paramref name="cap"/> edges. An instance contributes its own cell's shapes, one level deep.
    /// <paramref name="layers"/> null is every visible layer — what snap tracking's line meets.
    /// </summary>
    public static IReadOnlyList<SnapEdge> EdgesNear(
        LayoutView view, Technology? tech, string baseDir, Bbox region, IReadOnlySet<LayerKey>? layers,
        IReadOnlySet<int>? excludeShapeIndices, IReadOnlySet<int>? excludeInstanceIndices, int cap,
        ref SnapQueryCounters counters)
    {
        var edges = new List<SnapEdge>();
        if (region.IsEmpty || layers is { Count: 0 }) return edges;
        var layerVisible = new LayerVisibility(tech);
        Bbox InstanceBboxFor(LayoutInstance inst) => CellHierarchy.InstanceBbox(inst, baseDir);
        foreach (var entry in view.SpatialIndex.QueryIntersecting(
                     view.Shapes, view.Instances, InstanceBboxFor, CellLayoutResolver.Generation, region))
        {
            if (edges.Count >= cap) break;
            if (entry.Kind == SpatialEntryKind.Shape)
            {
                if (entry.Index < 0 || entry.Index >= view.Shapes.Count) continue;
                if (excludeShapeIndices is not null && excludeShapeIndices.Contains(entry.Index)) continue;
                var shape = view.Shapes[entry.Index];
                if ((layers is not null && !layers.Contains(shape.Layer)) || !layerVisible[shape.Layer]) continue;
                counters.FeaturesExamined++;
                AppendOutlineEdges(shape, tech, null, 0, 0, edges, cap);
            }
            else
            {
                if (entry.Index < 0 || entry.Index >= view.Instances.Count) continue;
                if (excludeInstanceIndices is not null && excludeInstanceIndices.Contains(entry.Index)) continue;
                AppendInstanceOutlineEdges(view.Instances[entry.Index], baseDir, tech, layers, edges, cap, ref counters);
            }
        }
        return edges;
    }

    /// <summary>One instance's own cell outlines, placed — every array cell, up to <paramref name="cap"/> edges in
    /// all. Shared by the dragged side and the stationary side, so both read an instance's copper the same way.</summary>
    public static void AppendInstanceOutlineEdges(
        LayoutInstance inst, string baseDir, Technology? tech, IReadOnlySet<LayerKey>? layers, List<SnapEdge> sink,
        int cap, ref SnapQueryCounters counters)
    {
        var res = CellLayoutResolver.Resolve(inst, baseDir, tech);
        if (res.State != CellLayoutState.Resolved) return;
        if (ChipCells.OwnTechnologyOfChip(inst, res.SourceView!, res.ResolvedCellDir!, tech) is { } own)
        {
            if (layers is not null || tech is { ChipsVisible: false }) return;   // no layer of a chip's is one of the board's, whatever its number
            tech = own;
        }
        var layerVisible = new LayerVisibility(tech);
        int rows = Math.Max(1, inst.Rows), cols = Math.Max(1, inst.Cols);
        for (int r = 0; r < rows; r++)
        for (int c = 0; c < cols; c++)
            foreach (var shape in res.View!.Shapes)
            {
                if (sink.Count >= cap) return;
                if ((layers is not null && !layers.Contains(shape.Layer)) || !layerVisible[shape.Layer]) continue;
                counters.FeaturesExamined++;
                AppendOutlineEdges(shape, tech, inst, r, c, sink, cap);
            }
    }

    /// <summary>A shape's OUTER ring as edges with outward normals, placed through <paramref name="inst"/>'s
    /// transform when one is given. Labels, bitmaps, vias and paths carry no closed outline and add nothing.</summary>
    public static void AppendOutlineEdges(LayoutShape shape, Technology? tech, LayoutInstance? inst, int row, int col,
                                          List<SnapEdge> sink, int cap)
    {
        if (shape is LabelShape or BitmapShape or ViaShape or PathShape) return;
        IReadOnlyList<long[]> rings;
        try { rings = LayoutFlattener.Flatten(shape, LayoutFlattener.ResolveTolDbu(shape, tech)); }
        catch (ArgumentOutOfRangeException) { return; }
        if (rings.Count == 0) return;
        var ring = rings[0];
        int n = ring.Length / 2;
        if (n < 3) return;
        var xs = new double[n];
        var ys = new double[n];
        for (int i = 0; i < n; i++)
        {
            (long x, long y) = inst is null ? (ring[2 * i], ring[2 * i + 1])
                                            : LayoutInstanceTransform.TransformPoint(ring[2 * i], ring[2 * i + 1], inst, row, col);
            xs[i] = x; ys[i] = y;
        }
        double area2 = 0;
        for (int i = 0; i < n; i++) { int j = (i + 1) % n; area2 += xs[i] * ys[j] - xs[j] * ys[i]; }
        double sign = area2 >= 0 ? 1 : -1;   // counter-clockwise: the outside is on the right of each edge
        for (int i = 0; i < n && sink.Count < cap; i++)
        {
            int j = (i + 1) % n;
            double dx = xs[j] - xs[i], dy = ys[j] - ys[i];
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len <= 0) continue;
            sink.Add(new SnapEdge(xs[i], ys[i], xs[j], ys[j], sign * dy / len, -sign * dx / len, shape.Layer));
        }
    }

    // ── Intersections (relational — live only, R-snp-12) ────────────────────────────────────────

    private static void AddIntersectionCandidates(
        LayoutView view, Technology? tech, List<int> nearShapeIndices,
        long worldX, long worldY, long tolDbu, ref LayoutSnapCandidateSet result, ref SnapQueryCounters counters)
    {
        for (int a = 0; a < nearShapeIndices.Count; a++)
        for (int b = a + 1; b < nearShapeIndices.Count; b++)
        {
            int ia = nearShapeIndices[a], ib = nearShapeIndices[b];
            var shapeA = view.Shapes[ia];
            var shapeB = view.Shapes[ib];

            foreach (var segA in EdgeSegmentsOf(shapeA, tech))
            foreach (var segB in EdgeSegmentsOf(shapeB, tech))
            {
                counters.IntersectionPairsTested++;
                if (!TrySegmentIntersect(segA, segB, out long ix, out long iy)) continue;
                double dx = ix - worldX, dy = iy - worldY;
                if (dx * dx + dy * dy > (double)tolDbu * tolDbu) continue;
                result.Add(new SnapCandidate(SnapFeatureKind.Intersection, ix, iy, shapeA.Layer, false, ia));
            }
        }
    }

    // ── Nearest point on edge (lowest priority) ─────────────────────────────────────────────────

    private static void AddNearestOnEdgeCandidates(
        LayoutView view, Technology? tech, List<int> nearShapeIndices,
        long worldX, long worldY, long tolDbu, ref LayoutSnapCandidateSet result, ref SnapQueryCounters counters)
    {
        foreach (var i in nearShapeIndices)
        {
            var shape = view.Shapes[i];
            foreach (var seg in EdgeSegmentsOf(shape, tech))
            {
                var (nx, ny, distSq) = NearestOnSegment(worldX, worldY, seg.X0, seg.Y0, seg.X1, seg.Y1);
                if (distSq > (double)tolDbu * tolDbu) continue;
                result.Add(new SnapCandidate(SnapFeatureKind.Nearest, nx, ny, shape.Layer, false, i));
            }
        }
    }

    // ── Shared geometry helpers ──────────────────────────────────────────────────────────────────

    private static IEnumerable<(long X0, long Y0, long X1, long Y1)> EdgeSegmentsOf(LayoutShape shape, Technology? tech)
    {
        switch (shape)
        {
            case PathShape path:
            {
                var ring = LayoutFlattener.FlattenOpenEdgeList(path.Xy, path.Edges, LayoutFlattener.ResolveTolDbu(shape, tech));
                int n = ring.Length / 2;
                for (int i = 0; i + 1 < n; i++)
                    yield return (ring[2 * i], ring[2 * i + 1], ring[2 * (i + 1)], ring[2 * (i + 1) + 1]);
                break;
            }
            case LabelShape:
            case BitmapShape:
            case ViaShape:
                break; // no flatten-able boundary
            default:
            {
                IReadOnlyList<long[]> rings;
                try { rings = LayoutFlattener.Flatten(shape, LayoutFlattener.ResolveTolDbu(shape, tech)); }
                catch (ArgumentOutOfRangeException) { break; }
                foreach (var ring in rings)
                {
                    int n = ring.Length / 2;
                    for (int i = 0; i < n; i++)
                    {
                        int j = (i + 1) % n;
                        yield return (ring[2 * i], ring[2 * i + 1], ring[2 * j], ring[2 * j + 1]);
                    }
                }
                break;
            }
        }
    }

    private static (long X, long Y, double DistSq) NearestOnSegment(long px, long py, long ax, long ay, long bx, long by)
    {
        double dx = bx - ax, dy = by - ay;
        double lenSq = dx * dx + dy * dy;
        if (lenSq < 1e-9)
        {
            double d0x = px - ax, d0y = py - ay;
            return (ax, ay, d0x * d0x + d0y * d0y);
        }
        double t = Math.Clamp(((px - ax) * dx + (py - ay) * dy) / lenSq, 0.0, 1.0);
        double nx = ax + t * dx, ny = ay + t * dy;
        double ddx = px - nx, ddy = py - ny;
        return ((long)Math.Round(nx), (long)Math.Round(ny), ddx * ddx + ddy * ddy);
    }

    private static bool TrySegmentIntersect(
        (long X0, long Y0, long X1, long Y1) s1, (long X0, long Y0, long X1, long Y1) s2, out long ix, out long iy)
    {
        double x1 = s1.X0, y1 = s1.Y0, x2 = s1.X1, y2 = s1.Y1;
        double x3 = s2.X0, y3 = s2.Y0, x4 = s2.X1, y4 = s2.Y1;
        double d = (x1 - x2) * (y3 - y4) - (y1 - y2) * (x3 - x4);
        ix = 0; iy = 0;
        if (Math.Abs(d) < 1e-9) return false; // parallel or degenerate

        double t = ((x1 - x3) * (y3 - y4) - (y1 - y3) * (x3 - x4)) / d;
        double u = ((x1 - x3) * (y1 - y2) - (y1 - y3) * (x1 - x2)) / d;
        if (t < 0 || t > 1 || u < 0 || u > 1) return false;

        ix = (long)Math.Round(x1 + t * (x2 - x1));
        iy = (long)Math.Round(y1 + t * (y2 - y1));
        return true;
    }

    /// <summary>
    /// Layer visibility, answered in constant time for the life of ONE query.
    ///
    /// <para>This replaced a linear scan of <c>Technology.Layers</c> per lookup, which is fine at a
    /// handful of layers and is not what a real process stack looks like: at ~380 layers, asked once
    /// per snap FEATURE, a cursor over a dense via field spent most of a pointer move walking that
    /// list. The map costs one pass over the layer list per query and is thrown away with it, so no
    /// edit to a technology can leave it stale — the reason it is not cached on the
    /// <see cref="Technology"/> itself.</para>
    ///
    /// <para>The single-entry memo in front of the dictionary is not premature: intrinsic features
    /// arrive grouped by shape and a dense cell's field is one layer, so it answers nearly every
    /// lookup without hashing at all.</para>
    /// </summary>
    private sealed class LayerVisibility
    {
        private readonly Dictionary<LayerKey, bool> _byKey;
        private LayerKey _lastKey;
        private bool _lastValue, _hasLast;

        public LayerVisibility(Technology? tech)
        {
            _byKey = new Dictionary<LayerKey, bool>(tech?.Layers.Count ?? 0);
            if (tech is { } t)
                foreach (var l in t.Layers)
                    _byKey.TryAdd(l.Key, l.Visible);   // FIRST wins — the scan this replaced returned the first match
        }

        public bool this[LayerKey key]
        {
            get
            {
                if (_hasLast && _lastKey == key) return _lastValue;
                if (!_byKey.TryGetValue(key, out bool visible)) visible = FallbackPalette.For(key).Visible;
                _lastKey = key; _lastValue = visible; _hasLast = true;
                return visible;
            }
        }
    }
}
