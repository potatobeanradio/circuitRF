// PCM-7 — a via on its OUTLINE (brief-pcm-7-via-walls.md; RESOLVED.md §PCM-7).
//
// A WALL via carries its vertical current on the panels above its outline edges rather than over cells of its footprint:
// one WALL BASIS per outline edge, a uniform vertical current on the panel whose width is the edge and whose height is the
// via's length. Its divergence pulses sit on the footprint triangle touching that edge, on each level the via joins (a
// ground via: on its one meshed level, the image is the return as for every ground attachment). So the footprint is a
// small band region of its own on each joined level, triangulated with every outline edge kept whole so each belongs to
// exactly one footprint triangle (the interior refined at the local cell pitch: one fan triangle per edge left the via's
// top too coarse), and it draws NO gridline: that is what the wall buys (RESOLVED §PCM-7 §5).
//
// WHICH VIA (R-pcm7-3, measured in Part A and stated with its numbers): a footprint polygon is a wall when
//   • it is strictly convex with 3 to MaxWallVertices (16) vertices — a fan from the centroid needs convexity, and a finely
//     flattened circle would put a wall on every chord;
//   • its largest extent is at most MaxExtentOverLength (4) times the via's length — the measured cases are a backside via
//     (60 µm across, 100 µm long: 0.6) and a Metal1–Metal2 post (6 µm, 3 µm: 2.0), where the wall is as accurate as the
//     solid in L and closer to the 3D reference in R; a plate joint (a MIM via window, 11–33; a via-joined region, ≈ 200)
//     carries vertical current over its whole area, which a rim cannot;
//   • and on every level it joins it lies inside metal with clearance (else it stays solid, and the mesh says so).
// Only with PlanarBoundaryCells.Band: a wall's feet are band elements and it is filled by the band fill. Off, nothing here
// runs and every mesh is today's.
//
// THE REGION on a level is the grid positions under the footprint, grown until the footprint keeps a clearance of
// ClearanceOverFace (0.3) of a face from every face that leads to a kept cell; the union of the regions on a level is
// triangulated per connected component: grid faces (splittable — PMS-4's strip of a rectangle is a rectangle) and the
// footprint outlines (PROTECTED: an outline edge must stay whole, or its fan triangle would face two triangles), refined to
// PCM-5's quality floor at the local grid pitch. Everything is in MICROMETRES about the artwork's low corner, as the band.

namespace CircuitRF.Engine.Mom;

/// <summary>PCM-7 — one wall via: a footprint polygon of one via group, oriented counter-clockwise.</summary>
/// <param name="Ring">The footprint, counter-clockwise, metres; edge k runs from Ring[k] to Ring[k + 1], from the polygon's
/// own first vertex (R-pcm7-2's fixed start).</param>
internal sealed record PlanarWallVia(int ViaIndex, int PolygonIndex, int Lower, int Upper, bool ToGround, EmPoint[] Ring,
                                     double LengthM);

/// <summary>PCM-7 — which via footprints are walls, and the problem the grid is built from (the rest).</summary>
internal sealed class PlanarViaWallPlan
{
    /// <summary>R-pcm7-3 — the most vertices a wall footprint may have.</summary>
    public const int MaxWallVertices = 16;

    /// <summary>R-pcm7-3 — a wall's largest extent over the via's length, at most. Measured: 0.6 (60 µm backside via on
    /// 100 µm GaAs) and 2.0 (6 µm post, 3 µm long) — both as accurate as the solid model; plate joints read 11 and up.</summary>
    public const double MaxExtentOverLength = 4.0;

    public static readonly PlanarViaWallPlan None = new([], null, 0);

    public IReadOnlyList<PlanarWallVia> Walls { get; }

    /// <summary>The problem with every wall polygon taken out of its via group (an emptied group dropped) — what the grid's
    /// lines, the vertical scan, the stacked regions and the local grid read. Null when there is no wall.</summary>
    public PlanarProblem? SolidProblem { get; }

    /// <summary>Footprint polygons that qualified but were sent back to the solid model (a region that did not
    /// triangulate, or a footprint that leaves its metal).</summary>
    public int Declined { get; }

    public bool Any => Walls.Count > 0;

    private PlanarViaWallPlan(IReadOnlyList<PlanarWallVia> walls, PlanarProblem? solid, int declined)
    { Walls = walls; SolidProblem = solid; Declined = declined; }

    /// <summary>The plan for a problem; <paramref name="forceSolid"/> names (via, polygon) pairs to keep solid.</summary>
    public static PlanarViaWallPlan For(PlanarProblem problem, IReadOnlySet<(int Via, int Polygon)>? forceSolid = null)
    {
        if (problem.ViaList.Count == 0) return None;
        var levels = PlanarLevels.From(problem);
        var walls = new List<PlanarWallVia>();
        var solidVias = new List<PlanarVia>();
        bool any = false;
        for (int vi = 0; vi < problem.ViaList.Count; vi++)
        {
            var via = problem.ViaList[vi];
            double len = via.ToGround ? levels.AttachmentLengthOf(via.UpperLayerIndex)
                                      : levels.Of(via.UpperLayerIndex) - levels.Of(via.LowerLayerIndex);
            var keep = new List<PlanarPolygon>();
            for (int pi = 0; pi < via.Polygons.Count; pi++)
            {
                var poly = via.Polygons[pi];
                var ring = poly.HoleRings.Any() ? null : Eligible(poly.Outer, len);
                if (ring is null || forceSolid?.Contains((vi, pi)) == true) { keep.Add(poly); continue; }
                walls.Add(new PlanarWallVia(vi, pi, via.LowerLayerIndex, via.UpperLayerIndex, via.ToGround, ring, len));
                any = true;
            }
            if (keep.Count > 0) solidVias.Add(keep.Count == via.Polygons.Count ? via : via with { Polygons = keep });
        }
        return any ? new PlanarViaWallPlan(walls, problem with { Vias = solidVias }, forceSolid?.Count ?? 0) : None;
    }

    /// <summary>
    /// <b>The ground-via footprints an INTERNAL port stands on that would otherwise be walls</b> (§PCM review). An internal
    /// port is the gap at the foot of the via it stands on and is resolved over that footprint's grid positions
    /// (<c>PlanarPorts</c>' attachment walk); a wall footprint has none, so such a via is kept SOLID — the port then drives
    /// exactly what it drives on the staircase. Only footprints that qualify (<see cref="Eligible"/>) are named, so the
    /// mesher's "meshed solid" count stays a count of walls it declined.
    /// </summary>
    internal static HashSet<(int Via, int Polygon)> UnderInternalPorts(PlanarProblem problem, IReadOnlyList<PlanarPort>? ports)
    {
        var set = new HashSet<(int Via, int Polygon)>();
        if (ports is null || problem.ViaList.Count == 0 || !ports.Any(p => p.Kind == PlanarPortKind.Internal)) return set;
        var levels = PlanarLevels.From(problem);
        foreach (var port in ports)
        {
            if (port.Kind != PlanarPortKind.Internal) continue;
            for (int vi = 0; vi < problem.ViaList.Count; vi++)
            {
                var via = problem.ViaList[vi];
                if (!via.ToGround || (port.LayerIndex is int l && l != via.UpperLayerIndex)) continue;
                double len = levels.AttachmentLengthOf(via.UpperLayerIndex);
                for (int pi = 0; pi < via.Polygons.Count; pi++)
                {
                    var poly = via.Polygons[pi];
                    if (poly.HoleRings.Any() || !Polygon2D.ContainsOrOn(poly.Outer, port.Location, 1e-12)) continue;
                    if (Eligible(poly.Outer, len) is not null) set.Add((vi, pi));
                }
            }
        }
        return set;
    }

    /// <summary>R-pcm7-3 — the footprint's ring, counter-clockwise and without repeated or collinear vertices, when it is
    /// a wall; null when it stays solid.</summary>
    internal static EmPoint[]? Eligible(IReadOnlyList<EmPoint> outer, double lengthM)
    {
        if (!(lengthM > 0)) return null;
        var pts = new List<EmPoint>();
        double ext = 0;
        foreach (var p in outer) foreach (var q in outer) ext = Math.Max(ext, Math.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Y - q.Y) * (p.Y - q.Y)));
        if (!(ext > 0) || ext > MaxExtentOverLength * lengthM) return null;
        double tol = 1e-9 * ext;
        foreach (var p in outer)
            if (pts.Count == 0 || Math.Abs(p.X - pts[^1].X) + Math.Abs(p.Y - pts[^1].Y) > tol) pts.Add(p);
        if (pts.Count > 1 && Math.Abs(pts[0].X - pts[^1].X) + Math.Abs(pts[0].Y - pts[^1].Y) <= tol) pts.RemoveAt(pts.Count - 1);
        // drop collinear vertices
        for (bool changed = true; changed && pts.Count >= 3;)
        {
            changed = false;
            for (int i = 0; i < pts.Count; i++)
            {
                var a = pts[(i + pts.Count - 1) % pts.Count]; var b = pts[i]; var c = pts[(i + 1) % pts.Count];
                double cr = (b.X - a.X) * (c.Y - b.Y) - (b.Y - a.Y) * (c.X - b.X);
                if (Math.Abs(cr) <= 1e-9 * ext * ext) { pts.RemoveAt(i); changed = true; break; }
            }
        }
        if (pts.Count < 3 || pts.Count > MaxWallVertices) return null;
        double area = 0;
        for (int i = 0, j = pts.Count - 1; i < pts.Count; j = i++) area += pts[j].X * pts[i].Y - pts[i].X * pts[j].Y;
        if (area < 0) pts.Reverse();
        for (int i = 0; i < pts.Count; i++)
        {
            var a = pts[i]; var b = pts[(i + 1) % pts.Count]; var c = pts[(i + 2) % pts.Count];
            if ((b.X - a.X) * (c.Y - b.Y) - (b.Y - a.Y) * (c.X - b.X) <= 0) return null;   // strictly convex
        }
        return [.. pts];
    }
}

/// <summary>PCM-7 — the wall regions of one level: the grid positions they take, their elements and bases (in the band's
/// own shape, so the mesher appends them as it appends a band level's), and each wall's footprint triangle per edge.</summary>
internal sealed class PlanarWallLevel
{
    public required bool[] Removed { get; init; }
    public required List<PlanarCell> Elements { get; init; }
    public required List<PlanarBandBasisSpec> Bases { get; init; }

    /// <summary>Wall index (into the plan) → the element (index into <see cref="Elements"/>) of the footprint triangle on
    /// each outline edge.</summary>
    public required Dictionary<int, int[]> Foot { get; init; }

    /// <summary>Walls whose region could not be built on this level; the mesher meshes again with them solid.</summary>
    public required List<int> Failed { get; init; }

    /// <summary>Why each of <see cref="Failed"/> failed, by reason.</summary>
    public Dictionary<string, int> Reasons { get; init; } = [];

    public int Triangles => Elements.Count;
}

internal static class PlanarViaWalls
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PlanarMesh,
        Dictionary<PlanarBasis, (double Area, double Perimeter)>> FootprintCache = new();

    /// <summary>
    /// The footprint a WALL basis belongs to — its via's whole outline, found by chaining the via's walls edge to edge
    /// (they are emitted one per outline edge, end to start) — as area and perimeter, for the barrel and the DC resistor,
    /// which are the footprint's shared among its walls by edge length.
    ///
    /// <para>§PCM review — a footprint's walls are CONSECUTIVE bases (the mesher emits them per polygon in ring order), so
    /// the chain follows the basis order and closes on its own first edge. It used to look the next edge up by its start
    /// POINT across the whole level, and two wall footprints that touch (touching is not an overlap, so both stay walls)
    /// share vertices: the lookup jumped from one footprint to the other and both took a wrong area and perimeter.</para>
    /// </summary>
    public static (double Area, double Perimeter) FootprintOf(PlanarMesh mesh, PlanarBasis wall)
    {
        var cache = FootprintCache.GetValue(mesh, Build);
        return cache[wall];

        static Dictionary<PlanarBasis, (double, double)> Build(PlanarMesh m)
        {
            var r = new Dictionary<PlanarBasis, (double, double)>();
            int n = m.Bases.Count;
            for (int b = 0; b < n; )
            {
                if (!m.Bases[b].IsWall) { b++; continue; }
                var first = m.Bases[b];
                var ring = new List<EmPoint>();
                int cur = b;
                while (true)
                {
                    var cb = m.Bases[cur];
                    ring.Add(cb.EdgeStart!.Value);
                    cur++;
                    if (cb.EdgeEnd!.Value == first.EdgeStart!.Value || cur >= n) break;
                    var nb = m.Bases[cur];
                    if (!nb.IsWall || nb.LayerIndex != first.LayerIndex || nb.AttachesToGround != first.AttachesToGround ||
                        nb.EdgeStart!.Value != cb.EdgeEnd!.Value) break;
                }
                double area = 0, per = 0;
                for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
                {
                    area += ring[j].X * ring[i].Y - ring[i].X * ring[j].Y;
                    per += Math.Sqrt((ring[i].X - ring[j].X) * (ring[i].X - ring[j].X) + (ring[i].Y - ring[j].Y) * (ring[i].Y - ring[j].Y));
                }
                for (int k = b; k < cur; k++) r[m.Bases[k]] = (0.5 * Math.Abs(area), per);
                b = cur;
            }
            return r;
        }
    }

    /// <summary>A wall's own edge length.</summary>
    public static double EdgeLengthOf(PlanarBasis b)
    {
        var a = b.EdgeStart!.Value; var c = b.EdgeEnd!.Value;
        return Math.Sqrt((c.X - a.X) * (c.X - a.X) + (c.Y - a.Y) * (c.Y - a.Y));
    }

    /// <summary>The clearance a footprint keeps from a region face that leads to a kept cell, over that face's length.</summary>
    public const double ClearanceOverFace = 0.3;

    /// <summary>The clearance a footprint must keep from the METAL's edge on a level, over the face length; closer and the
    /// via stays solid.</summary>
    public const double MetalClearanceOverFace = 0.05;

    // The footprint's interior is triangulated at the local cell — the resolution a solid footprint had — because the
    // horizontal current crossing the via's top sets its inductance: one fan triangle per edge read 46.1 pH on Part A's
    // backside fixture where the cell-pitch interior reads 44.2 and the solid 44.4 (RESOLVED §PCM-7). The ring round it is
    // sized by the footprint's longest edge, floored at the cell; finer moved nothing measurable there.

    /// <summary>
    /// The wall regions of level <paramref name="li"/> for <paramref name="walls"/> (indices into the plan) on the
    /// tensor grid's ELEMENTARY cells. A wall whose footprint leaves the level's metal, meets a cut or merged cell, or whose
    /// region fails to triangulate is listed in <see cref="PlanarWallLevel.Failed"/>, and nothing of it is built.
    /// </summary>
    public static PlanarWallLevel BuildLevel(int li, PlanarViaWallPlan plan, IReadOnlyList<int> walls, double[] gxM, double[] gyM,
                                             int[] cellAt, IReadOnlyList<PlanarCell> cells, double ox, double oy,
                                             RunControl? control, bool[]? solidVia = null)
    {
        int nx = gxM.Length - 1, ny = gyM.Length - 1;
        double[] gx = gxM.Select(v => (v - ox) * 1e6).ToArray(), gy = gyM.Select(v => (v - oy) * 1e6).ToArray();
        var exact = new Dictionary<BandPt, EmPoint>();
        BandPt U(EmPoint p) { var q = new BandPt((p.X - ox) * 1e6, (p.Y - oy) * 1e6); exact[q] = p; return q; }
        EmPoint M(BandPt p) => exact.TryGetValue(p, out var e) ? e : new EmPoint(ox + p.X * 1e-6, oy + p.Y * 1e-6);

        var failed = new List<int>();
        var reasons = new Dictionary<string, int>();
        void Why(string r) => reasons[r] = reasons.GetValueOrDefault(r) + 1;
        var rings = new Dictionary<int, BandPt[]>();
        var region = new Dictionary<int, HashSet<int>>();
        foreach (int w in walls)
        {
            control?.ThrowIfCancellationRequested();
            var ring = plan.Walls[w].Ring.Select(U).ToArray();
            var s = Grow(ring, gx, gy, nx, ny, cellAt, cells, solidVia, out string? why);
            if (why is not null) { failed.Add(w); Why(why); continue; }
            rings[w] = ring; region[w] = s;
            foreach (int p in s)
            {
                int ix = p % nx, iy = p / nx;
                for (int dx = 0; dx <= 1; dx++)
                    for (int dy = 0; dy <= 1; dy++)
                        exact[new BandPt(gx[ix + dx], gy[iy + dy])] = new EmPoint(gxM[ix + dx], gyM[iy + dy]);
            }
        }

        // two wall footprints that overlap on this level (a post stacked on a backside via) leave nothing between them for
        // the annulus: both stay solid
        var ws0 = rings.Keys.OrderBy(w => w).ToList();
        for (int i = 0; i < ws0.Count; i++)
            for (int j = i + 1; j < ws0.Count; j++)
                if (rings.ContainsKey(ws0[i]) && rings.ContainsKey(ws0[j]) && ConvexOverlap(rings[ws0[i]], rings[ws0[j]]))
                    foreach (int w in new[] { ws0[i], ws0[j] })
                        if (rings.Remove(w)) { region.Remove(w); failed.Add(w); Why("it overlaps another wall via"); }

        // components of the union, 4-adjacent
        var owner = new Dictionary<int, int>();                     // position → wall (any one)
        foreach (var (w, s) in region) foreach (int p in s) owner[p] = w;
        var removed = new bool[nx * ny];
        var comp = new Dictionary<int, int>();
        int nComp = 0;
        foreach (int start in owner.Keys.OrderBy(p => p))
        {
            if (comp.ContainsKey(start)) continue;
            var stack = new Stack<int>(); stack.Push(start); comp[start] = nComp;
            while (stack.Count > 0)
            {
                int p = stack.Pop(); int ix = p % nx, iy = p / nx;
                foreach (int q in new[] { ix > 0 ? p - 1 : -1, ix + 1 < nx ? p + 1 : -1, iy > 0 ? p - nx : -1, iy + 1 < ny ? p + nx : -1 })
                    if (q >= 0 && owner.ContainsKey(q) && !comp.ContainsKey(q)) { comp[q] = nComp; stack.Push(q); }
            }
            nComp++;
        }
        var compWalls = new List<int>[nComp];
        for (int c = 0; c < nComp; c++) compWalls[c] = [];
        foreach (var (w, s) in region) { int c = comp[s.First()]; if (!compWalls[c].Contains(w)) compWalls[c].Add(w); }

        var elements = new List<PlanarCell>();
        var bases = new List<PlanarBandBasisSpec>();
        var foot = new Dictionary<int, int[]>();
        var compTris = new List<(BandPt A, BandPt B, BandPt C, int Elem)>[nComp];

        for (int c = 0; c < nComp; c++)
        {
            control?.ThrowIfCancellationRequested();
            var positions = comp.Where(kv => kv.Value == c).Select(kv => kv.Key).OrderBy(p => p).ToList();
            var set = positions.ToHashSet();
            var ws = compWalls[c].OrderBy(w => w).ToList();
            try
            {
                var tris = Triangulate(positions, set, ws.Select(w => rings[w]).ToList(), gx, gy, nx, ny, cellAt, control);
                var list = new List<(BandPt, BandPt, BandPt, int)>();
                foreach (var (a, b, d) in tris)
                {
                    list.Add((a, b, d, elements.Count));
                    elements.Add(Element(li, [M(a), M(b), M(d)]));
                }
                // each outline edge is protected, so exactly one triangle inside the footprint has it: the wall's foot
                foreach (int w in ws)
                {
                    var r = rings[w];
                    var feet = new int[r.Length];
                    for (int k = 0; k < r.Length; k++)
                    {
                        var a = r[k]; var b = r[(k + 1) % r.Length];
                        feet[k] = -1;
                        foreach (var (ta, tb, td, el) in list)
                        {
                            bool hasA = ta == a || tb == a || td == a, hasB = ta == b || tb == b || td == b;
                            if (hasA && hasB && InConvex(r, (1.0 / 3) * (ta + tb + td))) { feet[k] = el; break; }
                        }
                        if (feet[k] < 0) throw new InvalidOperationException("A wall's outline edge has no footprint triangle.");
                    }
                    foot[w] = feet;
                }
                compTris[c] = list;
                foreach (int p in positions) removed[p] = true;
            }
            catch (InvalidOperationException)
            {
                failed.AddRange(ws);
                Why("its region did not triangulate");
                compTris[c] = [];
            }
        }
        if (failed.Count > 0)
            return new PlanarWallLevel { Removed = new bool[nx * ny], Elements = [], Bases = [], Foot = [], Failed = failed, Reasons = reasons };

        // bases: an edge two elements share, or one element and a kept grid cell across it
        for (int c = 0; c < nComp; c++)
        {
            var byEdge = new SortedDictionary<(BandPt, BandPt), List<int>>(EdgeOrder.Instance);
            foreach (var (a, b, d, e) in compTris[c])
                foreach (var (u, v) in new[] { (a, b), (b, d), (d, a) })
                {
                    var k = Less(u, v) ? (u, v) : (v, u);
                    if (!byEdge.TryGetValue(k, out var l)) byEdge[k] = l = [];
                    l.Add(e);
                }
            foreach (var ((u, v), l) in byEdge)
            {
                if (l.Count == 2) { bases.Add(new PlanarBandBasisSpec(l[0], -1, l[1], M(u), M(v))); continue; }
                if (l.Count != 1) throw new InvalidOperationException("A wall region's triangulation has an edge three triangles share.");
                var t = compTris[c].First(x => x.Elem == l[0]);
                var third = t.A != u && t.A != v ? t.A : t.B != u && t.B != v ? t.B : t.C;
                BandPt mid = 0.5 * (u + v), nrm = (v - u).Left.Unit;
                if (nrm.Dot(third - mid) > 0) nrm = -1 * nrm;
                var q = mid + 1e-5 * nrm;
                int ix = PlanarBandMesher.Cell(gx, q.X), iy = PlanarBandMesher.Cell(gy, q.Y);
                if (ix >= 0 && iy >= 0 && ix < nx && iy < ny && !removed[iy * nx + ix] && cellAt[iy * nx + ix] >= 0)
                    bases.Add(new PlanarBandBasisSpec(-1, iy * nx + ix, l[0], M(u), M(v)));
            }
        }
        return new PlanarWallLevel { Removed = removed, Elements = elements, Bases = bases, Foot = foot, Failed = [] };
    }

    /// <summary>The positions under a footprint, grown until it keeps its clearance from every face leading to a kept
    /// cell. <paramref name="ok"/> is false when it leaves the metal or meets a cut, merged or film cell.</summary>
    private static HashSet<int> Grow(BandPt[] ring, double[] gx, double[] gy, int nx, int ny, int[] cellAt,
                                     IReadOnlyList<PlanarCell> cells, bool[]? solidVia, out string? why)
    {
        why = "it reaches past its grid";
        double minX = ring.Min(p => p.X), maxX = ring.Max(p => p.X), minY = ring.Min(p => p.Y), maxY = ring.Max(p => p.Y);
        var s = new HashSet<int>();
        for (int iy = 0; iy < ny; iy++)
        {
            if (gy[iy + 1] <= minY || gy[iy] >= maxY) continue;
            for (int ix = 0; ix < nx; ix++)
                if (gx[ix + 1] > minX && gx[ix] < maxX &&
                    ClipArea(ring, gx[ix], gy[iy], gx[ix + 1], gy[iy + 1]) > 1e-6 * (gx[ix + 1] - gx[ix]) * (gy[iy + 1] - gy[iy]))
                    s.Add(iy * nx + ix);
        }
        double minEdge = Enumerable.Range(0, ring.Length).Min(k => (ring[(k + 1) % ring.Length] - ring[k]).Len);
        if (s.Count == 0) { why = "it covers no grid cell"; return s; }
        // a local-grid block is taken whole: the region's boundary is made of whole cells' faces
        void Close()
        {
            foreach (int p in s.ToList())
            {
                if (cellAt[p] < 0) continue;
                var c = cells[cellAt[p]];
                if (!c.IsBlock) continue;
                for (int y = c.IY; y < c.IY1; y++) for (int x = c.IX; x < c.IX1; x++) s.Add(y * nx + x);
            }
        }
        Close();
        for (int round = 0; round < 12; round++)
        {
            bool grew = false;
            foreach (int p in s.ToList())
            {
                if (cellAt[p] < 0) { why = "it leaves the metal"; return s; }
                if (solidVia?[p] == true) { why = "it meets a solid via"; return s; }
                var cell = cells[cellAt[p]];
                if (cell.IsCut || cell.Film >= 0 || cell.Stack >= 0 || cell.IsBand) { why = "it meets a film, stacked or cut cell"; return s; }
                int ix = p % nx, iy = p / nx;
                foreach (var (q, a, b) in Faces(ix, iy, gx, gy, nx, ny))
                {
                    if (q >= 0 && s.Contains(q)) continue;
                    double face = Math.Min((b - a).Len, minEdge);
                    double d = PolygonSegmentDistance(ring, a, b);
                    if (q < 0 || cellAt[q] < 0)
                    {
                        if (d < MetalClearanceOverFace * face) { why = "it is too close to the metal's edge"; return s; }
                        continue;
                    }
                    if (d < ClearanceOverFace * face) { s.Add(q); grew = true; }
                }
            }
            if (grew) Close();
            if (!grew) { why = null; return s; }
        }
        return s;
    }

    private static IEnumerable<(int Q, BandPt A, BandPt B)> Faces(int ix, int iy, double[] gx, double[] gy, int nx, int ny)
    {
        int p = iy * nx + ix;
        yield return (ix > 0 ? p - 1 : -1, new BandPt(gx[ix], gy[iy]), new BandPt(gx[ix], gy[iy + 1]));
        yield return (ix + 1 < nx ? p + 1 : -1, new BandPt(gx[ix + 1], gy[iy]), new BandPt(gx[ix + 1], gy[iy + 1]));
        yield return (iy > 0 ? p - nx : -1, new BandPt(gx[ix], gy[iy]), new BandPt(gx[ix + 1], gy[iy]));
        yield return (iy + 1 < ny ? p + nx : -1, new BandPt(gx[ix], gy[iy + 1]), new BandPt(gx[ix + 1], gy[iy + 1]));
    }

    /// <summary>The annulus between the region's grid faces and the footprints, as a constrained triangulation.</summary>
    private static List<(BandPt, BandPt, BandPt)> Triangulate(List<int> positions, HashSet<int> set, List<BandPt[]> holes,
                                                              double[] gx, double[] gy, int nx, int ny, int[] cellAt,
                                                              RunControl? control)
    {
        // the region's boundary, one segment per run of elementary faces that face the same cell along one line, so a
        // coarse neighbour is met by one face rather than by every elementary line it spans
        var runs = new Dictionary<(bool Vertical, double At, int Cell), List<(double Lo, double Hi)>>();
        foreach (int p in positions)
        {
            int ix = p % nx, iy = p / nx;
            foreach (var (q, a, b) in Faces(ix, iy, gx, gy, nx, ny))
            {
                if (q >= 0 && set.Contains(q)) continue;
                bool vertical = a.X == b.X;
                int cell = q < 0 ? -1 : cellAt[q];
                var key = (vertical, vertical ? a.X : a.Y, cell);
                if (!runs.TryGetValue(key, out var l)) runs[key] = l = [];
                l.Add(vertical ? (a.Y, b.Y) : (a.X, b.X));
            }
        }
        var faces = new List<(BandPt A, BandPt B)>();
        foreach (var ((vertical, at, _), l) in runs)
        {
            l.Sort();
            double lo = l[0].Lo, hi = l[0].Hi;
            void Emit() => faces.Add(vertical ? (new BandPt(at, lo), new BandPt(at, hi)) : (new BandPt(lo, at), new BandPt(hi, at)));
            for (int i = 1; i < l.Count; i++)
            {
                if (l[i].Lo == hi) { hi = l[i].Hi; continue; }
                Emit(); lo = l[i].Lo; hi = l[i].Hi;
            }
            Emit();
        }
        var all = faces.SelectMany(f => new[] { f.A, f.B }).Concat(holes.SelectMany(h => h)).ToList();
        double minX = all.Min(p => p.X), maxX = all.Max(p => p.X), minY = all.Min(p => p.Y), maxY = all.Max(p => p.Y);
        double snap = Math.Max(1e-6, 1e-9 * Math.Max(maxX - minX, maxY - minY));
        var cdt = new BandTriangulation(minX, minY, maxX, maxY, snap, control);
        foreach (var h in holes)
            for (int k = 0; k < h.Length; k++)
            {
                int ia = cdt.Insert(h[k], input: true), ib = cdt.Insert(h[(k + 1) % h.Length], input: true);
                cdt.InsertSegment(ia, ib, isProtected: true);
            }
        var idx = faces.Select(f => (cdt.Insert(f.A, input: true), cdt.Insert(f.B, input: true))).ToList();
        foreach (var (ia, ib) in idx) cdt.InsertSegment(ia, ib);
        // a footprint's interior is seeded with a lattice at its own size: refinement alone leaves it alone, because the
        // circumcentre of a triangle on a protected outline edge falls on that edge
        foreach (var h in holes)
        {
            var (x0, x1) = (h.Min(q => q.X), h.Max(q => q.X));
            var (y0, y1) = (h.Min(q => q.Y), h.Max(q => q.Y));
            int ixc = Math.Clamp(PlanarBandMesher.Cell(gx, 0.5 * (x0 + x1)), 0, nx - 1), iyc = Math.Clamp(PlanarBandMesher.Cell(gy, 0.5 * (y0 + y1)), 0, ny - 1);
            double cellH = Math.Max(gx[ixc + 1] - gx[ixc], gy[iyc + 1] - gy[iyc]);
            double sp = cellH;
            int mx = (int)Math.Floor((x1 - x0) / sp), my = (int)Math.Floor((y1 - y0) / sp);
            for (int i = 1; i <= mx; i++)
                for (int j = 1; j <= my; j++)
                {
                    var q = new BandPt(x0 + i * (x1 - x0) / (mx + 1), y0 + j * (y1 - y0) / (my + 1));
                    if (!InConvex(h, q)) continue;
                    double d = double.PositiveInfinity;
                    for (int k = 0; k < h.Length; k++) d = Math.Min(d, PtSeg(q, h[k], h[(k + 1) % h.Length]));
                    if (d >= 0.4 * sp) cdt.Insert(q, input: true);
                }
        }

        // the footprints are not holes: their interiors are triangulated too, the outline staying whole between them
        bool InDomain(BandPt q)
        {
            int ix = PlanarBandMesher.Cell(gx, q.X), iy = PlanarBandMesher.Cell(gy, q.Y);
            return ix >= 0 && iy >= 0 && ix < nx && iy < ny && set.Contains(iy * nx + ix);
        }
        // the size field is the footprint's own scale, not the elementary grid's pitch, which on a tensor grid is set by every
        // other feature's lines and is the cost a wall exists to shed; the region's faces grade it down where they are fine
        double minEdge = holes.Min(h => Enumerable.Range(0, h.Length).Min(k => (h[(k + 1) % h.Length] - h[k]).Len));
        double maxEdge = holes.Max(h => Enumerable.Range(0, h.Length).Max(k => (h[(k + 1) % h.Length] - h[k]).Len));
        double MaxR(BandPt q)
        {
            int ix = Math.Clamp(PlanarBandMesher.Cell(gx, q.X), 0, nx - 1), iy = Math.Clamp(PlanarBandMesher.Cell(gy, q.Y), 0, ny - 1);
            double cell = Math.Max(gx[ix + 1] - gx[ix], gy[iy + 1] - gy[iy]);
            foreach (var h in holes)
                if (InConvex(h, q)) return cell / Math.Sqrt(3);
            return Math.Max(cell, maxEdge) / Math.Sqrt(3);
        }
        double Floor(BandPt q) => 0.05 * minEdge;
        cdt.Refine(InDomain, MaxR, PlanarBandMesher.MinAngleDeg, Floor, 200_000);

        var tris = new List<(BandPt, BandPt, BandPt)>();
        foreach (var (a, b, d) in cdt.LiveTriangles())
        {
            if (BandTriangulation.IsSuper(a) || BandTriangulation.IsSuper(b) || BandTriangulation.IsSuper(d)) continue;
            if (InDomain((1.0 / 3) * (cdt.V[a] + cdt.V[b] + cdt.V[d]))) tris.Add((cdt.V[a], cdt.V[b], cdt.V[d]));
        }
        if (tris.Count == 0) throw new InvalidOperationException("A wall region triangulated to nothing.");
        return tris;
    }

    /// <summary>The area of a convex counter-clockwise ring clipped to a rectangle.</summary>
    private static double ClipArea(BandPt[] ring, double x0, double y0, double x1, double y1)
    {
        var poly = ring.ToList();
        foreach (var (nxv, nyv, c) in new[] { (1.0, 0.0, x0), (-1.0, 0.0, -x1), (0.0, 1.0, y0), (0.0, -1.0, -y1) })
        {
            if (poly.Count == 0) break;
            var outp = new List<BandPt>();
            for (int i = 0; i < poly.Count; i++)
            {
                var p = poly[i]; var q = poly[(i + 1) % poly.Count];
                double dp = nxv * p.X + nyv * p.Y - c, dq = nxv * q.X + nyv * q.Y - c;
                if (dp >= 0) outp.Add(p);
                if ((dp >= 0) != (dq >= 0)) outp.Add(p + (dp / (dp - dq)) * (q - p));
            }
            poly = outp;
        }
        double a = 0;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++) a += poly[j].Cross(poly[i]);
        return 0.5 * Math.Abs(a);
    }

    /// <summary>True when two convex counter-clockwise rings share interior (separating axis test, touching = apart).</summary>
    private static bool ConvexOverlap(BandPt[] a, BandPt[] b)
    {
        foreach (var (p, q) in new[] { (a, b), (b, a) })
            for (int k = 0; k < p.Length; k++)
            {
                var e = p[(k + 1) % p.Length] - p[k];
                if (q.All(v => e.Cross(v - p[k]) <= 0)) return false;
            }
        return true;
    }

    private static BandPt Centroid(BandPt[] r)
    {
        double a = 0, cx = 0, cy = 0;
        for (int i = 0, j = r.Length - 1; i < r.Length; j = i++)
        {
            double cr = r[j].Cross(r[i]);
            a += cr; cx += (r[j].X + r[i].X) * cr; cy += (r[j].Y + r[i].Y) * cr;
        }
        return new BandPt(cx / (3 * a), cy / (3 * a));
    }

    private static bool InConvex(BandPt[] h, BandPt p)
    {
        for (int k = 0; k < h.Length; k++)
            if ((h[(k + 1) % h.Length] - h[k]).Cross(p - h[k]) < 0) return false;
        return true;
    }

    private static double PolygonSegmentDistance(BandPt[] ring, BandPt a, BandPt b)
    {
        double d = double.PositiveInfinity;
        for (int k = 0; k < ring.Length; k++) d = Math.Min(d, SegSeg(ring[k], ring[(k + 1) % ring.Length], a, b));
        if (InConvex(ring, a) || InConvex(ring, b)) return 0;
        return d;
    }

    private static double SegSeg(BandPt p, BandPt q, BandPt a, BandPt b)
    {
        static double Orient(BandPt u, BandPt v, BandPt w) => (v - u).Cross(w - u);
        if (Math.Sign(Orient(p, q, a)) * Math.Sign(Orient(p, q, b)) < 0 && Math.Sign(Orient(a, b, p)) * Math.Sign(Orient(a, b, q)) < 0)
            return 0;
        return Math.Min(Math.Min(PtSeg(p, a, b), PtSeg(q, a, b)), Math.Min(PtSeg(a, p, q), PtSeg(b, p, q)));
    }

    private static double PtSeg(BandPt p, BandPt a, BandPt b)
    {
        var ab = b - a; double l2 = ab.Dot(ab);
        double t = l2 > 0 ? Math.Clamp((p - a).Dot(ab) / l2, 0, 1) : 0;
        return (p - (a + t * ab)).Len;
    }

    private static bool Less(BandPt u, BandPt v) => u.X < v.X || (u.X == v.X && u.Y < v.Y);

    private sealed class EdgeOrder : IComparer<(BandPt, BandPt)>
    {
        public static readonly EdgeOrder Instance = new();
        public int Compare((BandPt, BandPt) x, (BandPt, BandPt) y)
        {
            int c = x.Item1.X.CompareTo(y.Item1.X); if (c != 0) return c;
            c = x.Item1.Y.CompareTo(y.Item1.Y); if (c != 0) return c;
            c = x.Item2.X.CompareTo(y.Item2.X); if (c != 0) return c;
            return x.Item2.Y.CompareTo(y.Item2.Y);
        }
    }

    private static PlanarCell Element(int layer, EmPoint[] ring)
    {
        double s = 0;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++) s += ring[j].X * ring[i].Y - ring[i].X * ring[j].Y;
        if (s < 0) Array.Reverse(ring);
        return new PlanarCell(layer, -1, -1, ring.Min(p => p.X), ring.Min(p => p.Y), ring.Max(p => p.X), ring.Max(p => p.Y))
            { Shape = new PlanarElementShape(PlanarElementKind.Triangle, ring) };
    }
}
