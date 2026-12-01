// The conforming rim band, standalone (PCM-2). Everything here is in MICROMETRES.
//
// 1. An edge is OBLIQUE when it is not axis-parallel to within 1e-9 of its own length. Every such edge is meshed as
//    drawn; nothing oblique is left to the staircase.
// 2. Each oblique edge is given what a Manhattan edge in its place would get, read off the shipped mesher itself:
//    an axis-aligned strip as long as the edge and as wide as the metal is across it is meshed by SurfaceMesher,
//    and its gridlines give the edge rows (c₀, the graded fan, its depth D) and the pitch along the edge.
// 3. Every grid cell within D + one bulk pitch of an oblique edge is removed. The band is the metal over the
//    removed cells; its inner boundary is grid faces, whose vertices are grid nodes.
// 4. Along each straight oblique edge long enough to hold them, rows of rectangles rotated to the edge (a STACK),
//    trimmed back at each joint. Where the metal across the edge is a parallel oblique edge within reach, one stack
//    spans wall to wall with the strip's full set of transverse lines.
// 5. The rest of the band is triangulated: a constrained Delaunay triangulation of grid faces, outline pieces and
//    stack faces, refined to a smallest angle of 20° and a size that grows from c₀ at the outline to the grid's own
//    pitch.

using CircuitRF.Engine.Mom;

internal sealed record Stack(Pt[][] Rects, int Along, int Rows, int Segment, int Opposite, Pt[] Hull);

internal sealed record BandResult(
    bool[,] Removed, List<Stack> Stacks, List<(int A, int B, int C)> Tris, List<Pt> Verts,
    double C0Min, int ObliqueEdges, int StackedEdges, int WallToWall, string? Failure, double Seconds,
    int CdtSplits, int CdtCircumcentres, int CdtUnfixable, long ExactFallbacks);

internal sealed class Band
{
    public required List<Pt[]> Rings { get; init; }           // metal on the left of each directed edge
    public required double[] Gx { get; init; }
    public required double[] Gy { get; init; }
    public required Func<double, double, (double[] Ys, double[] Xs)> CanonicalStrip { get; init; }   // (L µm, W µm) → gridlines µm
    public double Growth { get; init; } = 0.6;
    public double MinAngleDeg { get; init; } = 20.7;

    private readonly List<(Pt A, Pt B, int Ring, int Index)> _edges = [];
    private int Nx => Gx.Length - 1;
    private int Ny => Gy.Length - 1;

    public BandResult Build()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long exact0 = Predicates.ExactFallbacks;
        for (int r = 0; r < Rings.Count; r++)
            for (int i = 0; i < Rings[r].Length; i++)
                _edges.Add((Rings[r][i], Rings[r][(i + 1) % Rings[r].Length], r, i));

        var oblique = new List<int>();
        for (int e = 0; e < _edges.Count; e++) if (IsOblique(_edges[e].A, _edges[e].B)) oblique.Add(e);
        var removed = new bool[Nx, Ny];
        if (oblique.Count == 0)
            return new BandResult(removed, [], [], [], double.NaN, 0, 0, 0, null, sw.Elapsed.TotalSeconds, 0, 0, 0, 0);

        // ── per oblique edge: local width, the strip's rows, removal radius ─────────────────────────────
        var info = new Dictionary<int, (double W, int Opp, double[] Ys, double D, double Bulk, double Pitch, double C0)>();
        foreach (int e in oblique)
        {
            var (a, b, _, _) = _edges[e];
            double len = (b - a).Len;
            Pt s = (b - a).Unit, n = s.Left;
            var (w, opp) = RayWidth(0.5 * (a + b), n, e);
            var (ys, xs) = CanonicalStrip(len, w);
            var spacing = new List<double>();
            for (int k = 1; k < ys.Length; k++) spacing.Add(ys[k] - ys[k - 1]);
            double bulk = spacing.Max();
            // the fan: rows from the edge until the spacing reaches the bulk pitch
            int k0 = 0;
            while (k0 < spacing.Count && spacing[k0] < 0.99 * bulk && ys[k0 + 1] <= 0.5 * w + 1e-9) k0++;
            if (k0 == 0) k0 = 1;
            double d = ys[k0];
            var xsp = new List<double>();
            for (int k = 1; k < xs.Length; k++) xsp.Add(xs[k] - xs[k - 1]);
            double pitch = xsp.Max();
            info[e] = (w, opp, ys, d, bulk, pitch, ys[1] - ys[0]);
            if (Environment.GetEnvironmentVariable("PCM2_DEBUG") == "1")
                Console.Error.WriteLine($"edge {e}: L {len:G4} W {w:G4} c0 {ys[1] - ys[0]:G4} D {d:G4} bulk {bulk:G4} pitch {pitch:G4} rows {k0}");
        }
        double c0Min = info.Values.Min(v => v.C0);

        // ── removal ─────────────────────────────────────────────────────────────────────────────────────
        foreach (int e in oblique)
        {
            var (a, b, _, _) = _edges[e];
            double rr = info[e].D + 0.25 * info[e].Bulk;
            int ix0 = Lower(Gx, Math.Min(a.X, b.X) - rr), ix1 = Upper(Gx, Math.Max(a.X, b.X) + rr);
            int iy0 = Lower(Gy, Math.Min(a.Y, b.Y) - rr), iy1 = Upper(Gy, Math.Max(a.Y, b.Y) + rr);
            for (int ix = ix0; ix < ix1; ix++)
                for (int iy = iy0; iy < iy1; iy++)
                    if (!removed[ix, iy] && SegRectDist(a, b, Gx[ix], Gy[iy], Gx[ix + 1], Gy[iy + 1]) <= rr) removed[ix, iy] = true;
        }

        // ── stacks ──────────────────────────────────────────────────────────────────────────────────────
        var stacks = new List<Stack>();
        var used = new HashSet<int>();
        int wallToWall = 0;
        foreach (int e in oblique)
        {
            if (used.Contains(e)) continue;
            var (a, b, _, _) = _edges[e];
            var inf = info[e];
            double len = (b - a).Len;
            Pt s = (b - a).Unit;
            bool wall = false;
            double u0 = 0, u1 = len;
            double[] rows;
            if (inf.Opp >= 0 && info.ContainsKey(inf.Opp) && AntiParallel(e, inf.Opp))
            {
                // wall to wall: the overlap of the two edges' projections on this one
                var (oa, ob, _, _) = _edges[inf.Opp];
                double pa = (oa - a).Dot(s), pb = (ob - a).Dot(s);
                u0 = Math.Max(0, Math.Min(pa, pb)); u1 = Math.Min(len, Math.Max(pa, pb));
                rows = inf.Ys;
                wall = true;
            }
            else if (inf.W >= 2 * inf.D + 0.5 * inf.Bulk)
                rows = inf.Ys.Take(Array.IndexOf(inf.Ys, inf.D) + 1).ToArray();
            else continue;

            double depth = rows[^1];
            double t0 = TrimAt(e, atStart: true, depth), t1 = TrimAt(e, atStart: false, depth);
            if (wall)
            {
                t0 = Math.Max(t0, TrimAt(inf.Opp, atStart: false, depth));
                t1 = Math.Max(t1, TrimAt(inf.Opp, atStart: true, depth));
            }
            double us = Math.Max(u0, t0), ue = Math.Min(u1, len - t1);
            if (ue - us < Math.Max(depth, 0.5 * inf.Pitch)) continue;
            int along = Math.Max(1, (int)Math.Round((ue - us) / inf.Pitch));
            var pts = new Pt[along + 1, rows.Length];
            for (int i = 0; i <= along; i++)
            {
                double u = us + (ue - us) * i / along;
                for (int j = 0; j < rows.Length; j++) pts[i, j] = OnEdge(e, u / len, rows[j]);
            }
            var rects = new List<Pt[]>();
            for (int i = 0; i < along; i++)
                for (int j = 0; j + 1 < rows.Length; j++)
                    rects.Add([pts[i, j], pts[i + 1, j], pts[i + 1, j + 1], pts[i, j + 1]]);
            var hull = new[] { pts[0, 0], pts[along, 0], pts[along, rows.Length - 1], pts[0, rows.Length - 1] };
            if (StackCollides(hull, e, wall ? inf.Opp : -1, stacks)) continue;
            stacks.Add(new Stack([.. rects], along, rows.Length - 1, e, wall ? inf.Opp : -1, hull));
            used.Add(e);
            if (wall) { used.Add(inf.Opp); wallToWall++; }
        }

        // every grid cell a stack overlaps (with a quarter-pitch margin) is in the band too: a wall-to-wall stack spans
        // more than either edge's own fan depth
        foreach (var st in stacks)
        {
            double margin = 0.25 * info[st.Segment].Bulk;
            Pt c = 0.25 * (st.Hull[0] + st.Hull[1] + st.Hull[2] + st.Hull[3]);
            Pt sdir = (st.Hull[1] - st.Hull[0]).Unit, ndir = (st.Hull[3] - st.Hull[0]).Unit;
            var grown = new[]
            {
                st.Hull[0] - margin * sdir - margin * ndir, st.Hull[1] + margin * sdir - margin * ndir,
                st.Hull[2] + margin * sdir + margin * ndir, st.Hull[3] - margin * sdir + margin * ndir,
            };
            double bx0 = grown.Min(p => p.X), bx1 = grown.Max(p => p.X), by0 = grown.Min(p => p.Y), by1 = grown.Max(p => p.Y);
            for (int ix = Lower(Gx, bx0); ix < Upper(Gx, bx1); ix++)
                for (int iy = Lower(Gy, by0); iy < Upper(Gy, by1); iy++)
                {
                    if (removed[ix, iy]) continue;
                    var cell = new[] { new Pt(Gx[ix], Gy[iy]), new Pt(Gx[ix + 1], Gy[iy]), new Pt(Gx[ix + 1], Gy[iy + 1]), new Pt(Gx[ix], Gy[iy + 1]) };
                    if (ConvexOverlap(cell, grown)) removed[ix, iy] = true;
                }
            _ = c;
        }

        // ── the PSLG ────────────────────────────────────────────────────────────────────────────────────
        var segs = new List<(Pt A, Pt B)>();
        // (a) grid faces between a removed cell and a kept metal cell
        for (int ix = 0; ix < Nx; ix++)
            for (int iy = 0; iy < Ny; iy++)
            {
                if (removed[ix, iy] || !CellIsMetal(ix, iy)) continue;
                if (ix > 0 && removed[ix - 1, iy]) segs.Add((new Pt(Gx[ix], Gy[iy]), new Pt(Gx[ix], Gy[iy + 1])));
                if (ix + 1 < Nx && removed[ix + 1, iy]) segs.Add((new Pt(Gx[ix + 1], Gy[iy]), new Pt(Gx[ix + 1], Gy[iy + 1])));
                if (iy > 0 && removed[ix, iy - 1]) segs.Add((new Pt(Gx[ix], Gy[iy]), new Pt(Gx[ix + 1], Gy[iy])));
                if (iy + 1 < Ny && removed[ix, iy + 1]) segs.Add((new Pt(Gx[ix], Gy[iy + 1]), new Pt(Gx[ix + 1], Gy[iy + 1])));
            }
        // (b) outline pieces inside the removed union, less what a stack covers
        for (int e = 0; e < _edges.Count; e++)
        {
            var covered = new List<(double, double)>();
            foreach (var st in stacks)
            {
                if (st.Segment == e) covered.Add(Span(e, st.Hull[0], st.Hull[1]));
                if (st.Opposite == e) covered.Add(Span(e, st.Hull[2], st.Hull[3]));
            }
            foreach (var (pa, pb) in OutlinePieces(e, removed, covered)) segs.Add((pa, pb));
        }
        // (c) stack faces that border the triangulated region
        foreach (var st in stacks)
        {
            int nA = st.Along, nR = st.Rows;
            Pt P(int i, int j) => i < nA ? (j < nR ? st.Rects[i * nR + j][0] : st.Rects[i * nR + j - 1][3])
                                         : (j < nR ? st.Rects[(i - 1) * nR + j][1] : st.Rects[(i - 1) * nR + j - 1][2]);
            for (int j = 0; j < nR; j++) { segs.Add((P(0, j), P(0, j + 1))); segs.Add((P(nA, j), P(nA, j + 1))); }
            if (st.Opposite < 0)
                for (int i = 0; i < nA; i++) segs.Add((P(i, nR), P(i + 1, nR)));
        }

        // ── triangulate and refine ──────────────────────────────────────────────────────────────────────
        string? failure = null;
        var tris = new List<(int, int, int)>();
        Cdt? cdt = null;
        try
        {
            segs = SplitAtVertices(segs);
            double minX = segs.Min(p => Math.Min(p.A.X, p.B.X)), maxX = segs.Max(p => Math.Max(p.A.X, p.B.X));
            double minY = segs.Min(p => Math.Min(p.A.Y, p.B.Y)), maxY = segs.Max(p => Math.Max(p.A.Y, p.B.Y));
            double snap = Math.Max(1e-6, 1e-9 * Math.Max(maxX - minX, maxY - minY));   // 1 pm, or 1e-9 of the extent
            cdt = new Cdt(minX, minY, maxX, maxY, snap);
            var idx = new List<(int, int)>();
            foreach (var (pa, pb) in segs) idx.Add((cdt.Insert(pa, input: true), cdt.Insert(pb, input: true)));
            foreach (var (ia, ib) in idx) cdt.InsertSegment(ia, ib);
            var stackHulls = stacks.Select(st => st.Hull).ToList();
            bool InDomain(Pt p) => InMetal(p) && RemovedAt(p, removed) && !stackHulls.Any(h => InConvex(h, p));
            double MaxR(Pt p)
            {
                double h = Math.Min(GridSize(p), c0Min + Growth * OutlineDistance(p));
                return h / Math.Sqrt(3);
            }
            cdt.Refine(InDomain, MaxR, MinAngleDeg, 0.25 * c0Min, 400_000);
            foreach (var (a, b, c) in cdt.LiveTriangles())
            {
                if (cdt.IsSuper(a) || cdt.IsSuper(b) || cdt.IsSuper(c)) continue;
                if (InDomain((1.0 / 3) * (cdt.V[a] + cdt.V[b] + cdt.V[c]))) tris.Add((a, b, c));
            }
        }
        catch (Exception ex) { failure = ex.Message; }

        return new BandResult(removed, stacks, tris, cdt?.V ?? [], c0Min, oblique.Count, used.Count, wallToWall, failure,
                              sw.Elapsed.TotalSeconds, cdt?.Splits ?? 0, cdt?.Circumcentres ?? 0, cdt?.Unfixable ?? 0,
                              Predicates.ExactFallbacks - exact0);
    }

    // ── geometry helpers ─────────────────────────────────────────────────────────────────────────────────
    public static bool IsOblique(Pt a, Pt b)
    {
        double dx = Math.Abs(b.X - a.X), dy = Math.Abs(b.Y - a.Y), len = Math.Sqrt(dx * dx + dy * dy);
        return Math.Min(dx, dy) > 1e-9 * len;
    }

    /// <summary>The point at fraction t along edge e, offset y into the metal. Every vertex the band shares with the
    /// outline is made by this one expression, so the two agree to the bit.</summary>
    private Pt OnEdge(int e, double t, double y)
    {
        var (a, b, _, _) = _edges[e];
        Pt p = new(a.X + t * (b.X - a.X), a.Y + t * (b.Y - a.Y));
        if (y == 0) return p;
        Pt n = (b - a).Unit.Left;
        return p + y * n;
    }

    private (double, double) Span(int e, Pt p, Pt q)
    {
        var (a, b, _, _) = _edges[e];
        double len2 = (b - a).Dot(b - a);
        double tp = (p - a).Dot(b - a) / len2, tq = (q - a).Dot(b - a) / len2;
        return (Math.Min(tp, tq), Math.Max(tp, tq));
    }

    private IEnumerable<(Pt, Pt)> OutlinePieces(int e, bool[,] removed, List<(double T0, double T1)> covered)
    {
        var (a, b, _, _) = _edges[e];
        bool obl = IsOblique(a, b);
        // breakpoints: where the edge crosses into or out of the removed union (axis-parallel edges only; an oblique
        // edge is wholly inside it), and the covered spans' ends
        var ts = new List<double> { 0, 1 };
        if (!obl)
        {
            bool horiz = Math.Abs(b.Y - a.Y) <= Math.Abs(b.X - a.X);
            var g = horiz ? Gx : Gy;
            double s0 = horiz ? a.X : a.Y, s1 = horiz ? b.X : b.Y;
            foreach (double v in g) { double t = (v - s0) / (s1 - s0); if (t > 0 && t < 1) ts.Add(t); }
        }
        foreach (var (c0, c1) in covered) { ts.Add(Math.Clamp(c0, 0, 1)); ts.Add(Math.Clamp(c1, 0, 1)); }
        ts = ts.Distinct().OrderBy(t => t).ToList();
        var keep = new List<(double T0, double T1)>();
        for (int k = 0; k + 1 < ts.Count; k++)
        {
            double tm = 0.5 * (ts[k] + ts[k + 1]);
            if (covered.Any(c => tm > c.T0 && tm < c.T1)) continue;
            Pt m = OnEdge(e, tm, 0);
            // the cell on the metal side of the edge at m
            Pt probe = m + 1e-7 * (b - a).Unit.Left;
            if (!RemovedAt(probe, removed)) continue;
            if (keep.Count > 0 && keep[^1].T1 == ts[k] && !IsCoveredEnd(ts[k], covered)) keep[^1] = (keep[^1].T0, ts[k + 1]);
            else keep.Add((ts[k], ts[k + 1]));
        }
        foreach (var (t0, t1) in keep) yield return (PointAt(e, t0, obl), PointAt(e, t1, obl));
    }

    private static bool IsCoveredEnd(double t, List<(double T0, double T1)> covered) => covered.Any(c => c.T0 == t || c.T1 == t);

    /// <summary>An outline point; on an axis-parallel edge its constant coordinate is copied, not interpolated.</summary>
    private Pt PointAt(int e, double t, bool oblique)
    {
        var (a, b, _, _) = _edges[e];
        if (t == 0) return a;
        if (t == 1) return b;
        if (oblique) return OnEdge(e, t, 0);
        bool horiz = Math.Abs(b.Y - a.Y) <= Math.Abs(b.X - a.X);
        if (horiz)
        {
            double x = a.X + t * (b.X - a.X);
            int k = Array.BinarySearch(Gx, x);
            if (k < 0) { int j = ~k; if (j < Gx.Length && Math.Abs(Gx[j] - x) < 1e-9) x = Gx[j]; else if (j > 0 && Math.Abs(Gx[j - 1] - x) < 1e-9) x = Gx[j - 1]; }
            return new Pt(x, a.Y);
        }
        else
        {
            double y = a.Y + t * (b.Y - a.Y);
            int k = Array.BinarySearch(Gy, y);
            if (k < 0) { int j = ~k; if (j < Gy.Length && Math.Abs(Gy[j] - y) < 1e-9) y = Gy[j]; else if (j > 0 && Math.Abs(Gy[j - 1] - y) < 1e-9) y = Gy[j - 1]; }
            return new Pt(a.X, y);
        }
    }

    /// <summary>Trim at an end of edge e: far enough back that the joint region is at least as long as the stack is
    /// deep, and that a convex corner's neighbouring rows cannot overlap.</summary>
    /// <summary>How far a stack stops short of the joint at one end of edge e. Next to a MANHATTAN edge it runs to the
    /// corner when the wedge it leaves (interior angle − 90°) is at least 30°, which the triangulation fills at quality;
    /// otherwise, and always next to another oblique edge, it stops far enough back that the joint region is as long as
    /// the stack is deep and two convex neighbours' rows cannot overlap.</summary>
    private double TrimAt(int e, bool atStart, double depth)
    {
        var (a, b, ring, i) = _edges[e];
        var r = Rings[ring];
        Pt nb0 = atStart ? r[(i - 1 + r.Length) % r.Length] : b, nb1 = atStart ? a : r[(i + 2) % r.Length];
        bool neighbourOblique = IsOblique(nb0, nb1);
        double alpha = InteriorAngle(e, atStart);
        if (!neighbourOblique && alpha - 0.5 * Math.PI >= Math.PI / 6) return 0;
        double t = depth;
        if (alpha < Math.PI) t = Math.Max(t, depth / Math.Tan(0.5 * alpha));
        return t;
    }

    private double InteriorAngle(int e, bool atStart)
    {
        var (a, b, ring, i) = _edges[e];
        var r = Rings[ring];
        Pt prev, v, next;
        if (atStart) { prev = r[(i - 1 + r.Length) % r.Length]; v = a; next = b; }
        else { prev = a; v = b; next = r[(i + 2) % r.Length]; }
        Pt u = (prev - v).Unit, w = (next - v).Unit;
        double ang = Math.Atan2(u.Cross(w), u.Dot(w));          // from w to u, CCW, metal on the left of prev→v→next
        double interior = Math.Atan2(w.Cross(u), w.Dot(u));
        if (interior < 0) interior += 2 * Math.PI;
        _ = ang;
        return interior;
    }

    private bool AntiParallel(int e, int o)
    {
        Pt s = (_edges[e].B - _edges[e].A).Unit, t = (_edges[o].B - _edges[o].A).Unit;
        return Math.Abs(s.Cross(t)) < 1e-9 && s.Dot(t) < 0;
    }

    private (double W, int Opp) RayWidth(Pt from, Pt dir, int self)
    {
        double best = double.PositiveInfinity; int who = -1;
        for (int e = 0; e < _edges.Count; e++)
        {
            if (e == self) continue;
            var (a, b, _, _) = _edges[e];
            Pt d = b - a;
            double den = dir.Cross(d);
            if (Math.Abs(den) < 1e-15) continue;
            Pt ap = a - from;
            double t = ap.Cross(d) / den, u = ap.Cross(dir) / den;
            if (t > 1e-9 && u >= -1e-12 && u <= 1 + 1e-12 && t < best) { best = t; who = e; }
        }
        return (best, who);
    }

    private bool StackCollides(Pt[] hull, int e, int opp, List<Stack> stacks)
    {
        // shrink slightly so touching is not colliding
        Pt c = 0.25 * (hull[0] + hull[1] + hull[2] + hull[3]);
        var h = hull.Select(p => p + 1e-6 * (c - p)).ToArray();
        foreach (var st in stacks) if (ConvexOverlap(h, st.Hull)) return true;
        for (int k = 0; k < _edges.Count; k++)
        {
            if (k == e || k == opp) continue;
            if (SegmentHitsConvex(_edges[k].A, _edges[k].B, h)) return true;
        }
        return false;
    }

    private static bool ConvexOverlap(Pt[] p, Pt[] q)
    {
        foreach (var poly in new[] { p, q })
            for (int i = 0; i < poly.Length; i++)
            {
                Pt ax = (poly[(i + 1) % poly.Length] - poly[i]).Left;
                double pmin = p.Min(v => v.Dot(ax)), pmax = p.Max(v => v.Dot(ax));
                double qmin = q.Min(v => v.Dot(ax)), qmax = q.Max(v => v.Dot(ax));
                if (pmax <= qmin || qmax <= pmin) return false;
            }
        return true;
    }

    private static bool SegmentHitsConvex(Pt a, Pt b, Pt[] h)
    {
        if (InConvex(h, a) || InConvex(h, b)) return true;
        for (int i = 0; i < h.Length; i++)
            if (SegmentsCross(a, b, h[i], h[(i + 1) % h.Length])) return true;
        return false;
    }

    private static bool SegmentsCross(Pt a, Pt b, Pt c, Pt d)
    {
        double o1 = Predicates.Orient(a, b, c), o2 = Predicates.Orient(a, b, d);
        double o3 = Predicates.Orient(c, d, a), o4 = Predicates.Orient(c, d, b);
        return o1 * o2 < 0 && o3 * o4 < 0;
    }

    public static bool InConvex(Pt[] h, Pt p)
    {
        for (int i = 0; i < h.Length; i++)
            if ((h[(i + 1) % h.Length] - h[i]).Cross(p - h[i]) <= 0) return false;
        return true;
    }

    public bool InMetal(Pt p)
    {
        int wn = 0;
        foreach (var r in Rings)
            for (int i = 0; i < r.Length; i++)
            {
                Pt a = r[i], b = r[(i + 1) % r.Length];
                if (a.Y <= p.Y) { if (b.Y > p.Y && (b - a).Cross(p - a) > 0) wn++; }
                else if (b.Y <= p.Y && (b - a).Cross(p - a) < 0) wn--;
            }
        return wn != 0;
    }

    public bool RemovedAt(Pt p, bool[,] removed)
    {
        int ix = Cell(Gx, p.X), iy = Cell(Gy, p.Y);
        return ix >= 0 && iy >= 0 && removed[ix, iy];
    }

    private bool CellIsMetal(int ix, int iy) => InMetal(new Pt(0.5 * (Gx[ix] + Gx[ix + 1]), 0.5 * (Gy[iy] + Gy[iy + 1])));

    public static int Cell(double[] g, double v)
    {
        if (v < g[0] || v >= g[^1]) return -1;
        int k = Array.BinarySearch(g, v);
        return k >= 0 ? Math.Min(k, g.Length - 2) : ~k - 1;
    }

    private double GridSize(Pt p)
    {
        int ix = Math.Clamp(Cell(Gx, p.X), 0, Nx - 1), iy = Math.Clamp(Cell(Gy, p.Y), 0, Ny - 1);
        return Math.Max(Gx[ix + 1] - Gx[ix], Gy[iy + 1] - Gy[iy]);
    }

    private double OutlineDistance(Pt p)
    {
        double best = double.PositiveInfinity;
        foreach (var (a, b, _, _) in _edges) if (IsOblique(a, b)) best = Math.Min(best, SegPointDist(a, b, p));
        return best;
    }

    private static double SegPointDist(Pt a, Pt b, Pt p)
    {
        Pt d = b - a;
        double t = Math.Clamp((p - a).Dot(d) / d.Dot(d), 0, 1);
        return (p - (a + t * d)).Len;
    }

    private static double SegRectDist(Pt a, Pt b, double x0, double y0, double x1, double y1)
    {
        // zero if the segment touches the rectangle; otherwise the smallest of the endpoint and corner distances
        if (ClipHits(a, b, x0, y0, x1, y1)) return 0;
        double d = Math.Min(PointRectDist(a, x0, y0, x1, y1), PointRectDist(b, x0, y0, x1, y1));
        foreach (var c in new[] { new Pt(x0, y0), new Pt(x1, y0), new Pt(x1, y1), new Pt(x0, y1) }) d = Math.Min(d, SegPointDist(a, b, c));
        return d;
    }

    private static double PointRectDist(Pt p, double x0, double y0, double x1, double y1)
    {
        double dx = Math.Max(Math.Max(x0 - p.X, 0), p.X - x1), dy = Math.Max(Math.Max(y0 - p.Y, 0), p.Y - y1);
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static bool ClipHits(Pt a, Pt b, double x0, double y0, double x1, double y1)
    {
        double t0 = 0, t1 = 1, dx = b.X - a.X, dy = b.Y - a.Y;
        foreach (var (p, q) in new[] { (-dx, a.X - x0), (dx, x1 - a.X), (-dy, a.Y - y0), (dy, y1 - a.Y) })
        {
            if (p == 0) { if (q < 0) return false; continue; }
            double r = q / p;
            if (p < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
            else { if (r < t0) return false; if (r < t1) t1 = r; }
        }
        return true;
    }

    private static int Lower(double[] g, double v) { int k = Array.BinarySearch(g, v); k = k >= 0 ? k : ~k - 1; return Math.Clamp(k, 0, g.Length - 2); }
    private static int Upper(double[] g, double v) { int k = Array.BinarySearch(g, v); k = k >= 0 ? k + 1 : ~k + 1; return Math.Clamp(k, 1, g.Length - 1); }

    /// <summary>Split every segment at any other segment's endpoint lying in its interior, so no vertex sits on a
    /// constraint it is not an end of.</summary>
    private static List<(Pt A, Pt B)> SplitAtVertices(List<(Pt A, Pt B)> segs)
    {
        var verts = segs.SelectMany(s => new[] { s.A, s.B }).Distinct().ToList();
        var outSegs = new List<(Pt, Pt)>();
        foreach (var (a, b) in segs)
        {
            Pt d = b - a;
            double len = d.Len;
            var cuts = new List<(double T, Pt P)>();
            foreach (var v in verts)
            {
                if (v == a || v == b) continue;
                double t = (v - a).Dot(d) / (len * len);
                if (t <= 1e-12 || t >= 1 - 1e-12) continue;
                if (Math.Abs(d.Cross(v - a)) / len < 1e-7) cuts.Add((t, v));
            }
            cuts.Sort((x, y) => x.T.CompareTo(y.T));
            Pt prev = a;
            foreach (var (_, p) in cuts) { if (p != prev) outSegs.Add((prev, p)); prev = p; }
            if (b != prev) outSegs.Add((prev, b));
        }
        return outSegs.Distinct().ToList();
    }
}
