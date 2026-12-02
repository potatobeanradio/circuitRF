// PCM-8 Part A — the hierarchical model the spike refines, and its fill.
//
// THE SPACE. The production default mesh's own bases, unchanged (grid rooftops, rooftops across a refinement step,
// band edge bases), read through the production half-support functions, plus — for every element that is REFINED — the
// bases on the faces BETWEEN its children: a rectangle's 2 × 2 (four rooftops), a triangle's four (three RWG pairs
// about the middle child), a rotated rectangle's two along its long side and a curved-row trapezoid's two along the
// curve (one basis each). A coarse basis stays the function it was, so refining an element ENRICHES the space: it is
// exactly the space of the element split into its children with the flux through each of its outer faces held uniform
// along the face (its neighbours untouched). That makes "refine this element alone" a space containing the coarse one,
// so its change in S is the Schur complement of the new bases against the coarse system: exact, and a few back
// substitutions per element rather than a re-mesh and a re-fill.
//
// THE FILL. The production formulation (PCM-3's prototype, which agreed with PlanarFill to 5e-6 of max |Z|):
//   Z_mn = jωµ₀ ∫∫ f_m·f_n G_A + (1/jωε₀) ∫∫ q_m q_n G_q + Z_s ∫ f_m·f_n
// over a TILING of the metal: every production cell split by the edges of every half-support on it (strips) and by its
// children's boundaries, so no two tiles overlap and every half and every charge is a union of whole tiles. A half's
// current is affine; its charge sits where production puts it: its own support, except a band half on a STRIP, whose
// charge is spread over the whole cell (PCM-7b). Moments are taken about each tile's own centroid.

using System.Numerics;
using CircuitRF.Engine.Mom;
using NumFlat;

internal enum P8Kind { Rect, RotRect, Tri, Trap }

/// <summary>An affine current over (1, x, y) in GLOBAL metres, row x then row y.</summary>
internal readonly record struct Aff(double X0, double X1, double X2, double Y0, double Y1, double Y2)
{
    public static Aff operator *(double s, Aff a) => new(s * a.X0, s * a.X1, s * a.X2, s * a.Y0, s * a.Y1, s * a.Y2);
    public (double X, double Y) At(Pt p) => (X0 + X1 * p.X + X2 * p.Y, Y0 + Y1 * p.X + Y2 * p.Y);
    public double Div => X1 + Y2;
}

/// <summary>One half of a basis: the current on <see cref="Support"/> (in cell <see cref="Cell"/>) and its charge, uniform
/// density <see cref="Rho"/> over <see cref="ChargeRing"/>.</summary>
internal sealed record P8Half(int Cell, Pt[] Support, Aff Current, Pt[] ChargeRing, double Rho);

internal sealed record P8Basis(P8Half H0, P8Half H1, int Node /* −1 coarse; else the node whose children it joins */)
{
    /// <summary>The shared face segment the current crosses, H0 → H1.</summary>
    public Pt Seg0 { get; init; }
    public Pt Seg1 { get; init; }
    public bool FaceSplit { get; init; }
}

internal sealed class P8Tile
{
    public required Pt[] Ring;
    public int Cell;
    public double Area, Diam, MinEdge;
    public Pt C;
    public EmPoint[] Em = [];
    public double Ixx, Ixy, Iyy;        // central second moments

    public void Init()
    {
        double s = 0, cx = 0, cy = 0;
        for (int i = 0, j = Ring.Length - 1; i < Ring.Length; j = i++)
        {
            double cr = Ring[j].Cross(Ring[i]);
            s += cr; cx += (Ring[j].X + Ring[i].X) * cr; cy += (Ring[j].Y + Ring[i].Y) * cr;
        }
        Area = 0.5 * s; C = new Pt(cx / (3 * s), cy / (3 * s));
        Diam = 0; MinEdge = double.PositiveInfinity;
        for (int i = 0; i < Ring.Length; i++)
        {
            MinEdge = Math.Min(MinEdge, (Ring[(i + 1) % Ring.Length] - Ring[i]).Len);
            foreach (var q in Ring) Diam = Math.Max(Diam, (Ring[i] - q).Len);
        }
        Em = Ring.Select(p => new EmPoint(p.X, p.Y)).ToArray();
        (Ixx, Ixy, Iyy) = PolygonIntegrals.AreaSecondMoments(Em, C.X, C.Y);
    }
}

/// <summary>A node of the refinement tree: a production cell at depth 0, a child below.</summary>
internal sealed class P8Node
{
    public required int Cell;
    public required Pt[] Ring;
    public required P8Kind Kind;
    public Pt Centre;                   // a trapezoid's
    public int Depth;
    public P8Node? Parent;
    public bool Refinable = true;
    public bool Refined;                // its internal bases are in the space
    public List<P8Node>? Children;      // generated (candidates) or refined
    public List<P8Tile> Tiles = [];
    public List<int> Internal = [];     // basis indices joining its children
    public int Id;
    public double Diam;
    public Pt Centroid;
}

internal sealed class P8Model
{
    public readonly List<P8Node> Nodes = [];          // every node ever made
    public readonly List<P8Node> Roots = [];          // per production cell
    public readonly List<P8Basis> Bases = [];         // coarse first (production order), then internal ones as made
    public int CoarseCount;
    public PlanarMesh Mesh = null!;

    // ── geometry helpers ─────────────────────────────────────────────────────────────────────────────
    public static Pt P(EmPoint e) => new(e.X, e.Y);
    public static Pt[] RectRing(double x0, double y0, double x1, double y1) => [new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1)];

    public static double Area(Pt[] r)
    {
        double s = 0;
        for (int i = 0, j = r.Length - 1; i < r.Length; j = i++) s += r[j].Cross(r[i]);
        return 0.5 * s;
    }

    public static Pt Centroid(Pt[] r)
    {
        double s = 0, cx = 0, cy = 0;
        for (int i = 0, j = r.Length - 1; i < r.Length; j = i++)
        {
            double cr = r[j].Cross(r[i]);
            s += cr; cx += (r[j].X + r[i].X) * cr; cy += (r[j].Y + r[i].Y) * cr;
        }
        return new Pt(cx / (3 * s), cy / (3 * s));
    }

    public static double Diameter(Pt[] r)
    {
        double d = 0;
        foreach (var p in r) foreach (var q in r) d = Math.Max(d, (p - q).Len);
        return d;
    }

    /// <summary>Inside a CCW convex ring, with a tolerance relative to its size.</summary>
    public static bool Inside(Pt[] ring, Pt p, double rel = 1e-9)
    {
        double d = Diameter(ring);
        for (int i = 0; i < ring.Length; i++)
        {
            Pt a = ring[i], b = ring[(i + 1) % ring.Length];
            if ((b - a).Cross(p - a) < -rel * d * (b - a).Len) return false;
        }
        return true;
    }

    /// <summary>Splits a convex polygon by the line through <paramref name="a"/> along <paramref name="dir"/>.</summary>
    public static (Pt[]? L, Pt[]? R) Split(Pt[] poly, Pt a, Pt dir)
    {
        double scale = Diameter(poly);
        var side = poly.Select(p => dir.Cross(p - a) / dir.Len).ToArray();
        double tol = 1e-10 * scale;
        if (side.All(s => s >= -tol)) return (poly, null);
        if (side.All(s => s <= tol)) return (null, poly);
        var l = new List<Pt>(); var r = new List<Pt>();
        for (int i = 0; i < poly.Length; i++)
        {
            int j = (i + 1) % poly.Length;
            Pt p = poly[i], q = poly[j];
            double sp = side[i], sq = side[j];
            if (sp >= -tol) l.Add(p);
            if (sp <= tol) r.Add(p);
            if ((sp > tol && sq < -tol) || (sp < -tol && sq > tol))
            {
                double t = sp / (sp - sq);
                Pt x = p + t * (q - p);
                l.Add(x); r.Add(x);
            }
        }
        Pt[]? Clean(List<Pt> v)
        {
            var o = new List<Pt>();
            foreach (var p in v) if (o.Count == 0 || (p - o[^1]).Len > 1e-12 * scale) o.Add(p);
            if (o.Count > 1 && (o[0] - o[^1]).Len <= 1e-12 * scale) o.RemoveAt(o.Count - 1);
            return o.Count >= 3 && Area(o.ToArray()) > 1e-14 * scale * scale ? o.ToArray() : null;
        }
        return (Clean(l), Clean(r));
    }

    // ── from the production mesh ─────────────────────────────────────────────────────────────────────
    public static P8Model From(PlanarMesh mesh, Func<int, bool> refinable)
    {
        var m = new P8Model { Mesh = mesh };
        for (int c = 0; c < mesh.Cells.Count; c++)
        {
            var cell = mesh.Cells[c];
            var node = new P8Node
            {
                Cell = c,
                Ring = cell.Shape is { } sh ? sh.Ring.Select(P).ToArray() : RectRing(cell.XMin, cell.YMin, cell.XMax, cell.YMax),
                Kind = cell.Shape?.Kind switch
                {
                    PlanarElementKind.Triangle => P8Kind.Tri,
                    PlanarElementKind.RotatedRectangle => P8Kind.RotRect,
                    PlanarElementKind.CurvedRowTrapezoid => P8Kind.Trap,
                    _ => P8Kind.Rect,
                },
                Centre = cell.Shape?.Centre is { } ce ? P(ce) : default,
                Refinable = refinable(c),
            };
            m.Add(node);
            m.Roots.Add(node);
        }
        for (int i = 0; i < mesh.Bases.Count; i++)
        {
            var b = mesh.Bases[i];
            if (b.Direction == PlanarBasisDirection.Z) throw new NotSupportedException("the spike's fixtures carry no via");
            if (b.IsEdge)
            {
                var (ha, hb) = PlanarBasisFunctions.HalfSupports(mesh, b);
                m.Bases.Add(new P8Basis(Edge(m, mesh, ha), Edge(m, mesh, hb), -1) { Seg0 = P(b.EdgeStart!.Value), Seg1 = P(b.EdgeEnd!.Value) });
            }
            else
            {
                var (sa, sb) = PlanarLocalGrid.Supports(mesh, b);
                bool x = b.Direction == PlanarBasisDirection.X;
                m.Bases.Add(new P8Basis(Grid(sa, x, +1), Grid(sb, x, -1), -1)
                {
                    Seg0 = x ? new Pt(sa.XMax, sa.YMin) : new Pt(sa.XMin, sa.YMax),
                    Seg1 = x ? new Pt(sa.XMax, sa.YMax) : new Pt(sa.XMax, sa.YMax),
                });
            }
        }
        m.CoarseCount = m.Bases.Count;

        // tile each cell by its halves' strips
        var cuts = new List<(Pt A, Pt D)>[mesh.Cells.Count];
        for (int c = 0; c < cuts.Length; c++) cuts[c] = [];
        foreach (var b in m.Bases)
            foreach (var h in new[] { b.H0, b.H1 })
            {
                foreach (var ring in new[] { h.Support, h.ChargeRing })
                    for (int k = 0; k < ring.Length; k++)
                        cuts[h.Cell].Add((ring[k], ring[(k + 1) % ring.Length] - ring[k]));
            }
        foreach (var root in m.Roots)
        {
            var tiles = new List<Pt[]> { root.Ring };
            foreach (var (a, d) in cuts[root.Cell])
            {
                var next = new List<Pt[]>();
                foreach (var t in tiles)
                {
                    var (l, r) = Split(t, a, d);
                    if (l is not null) next.Add(l);
                    if (r is not null) next.Add(r);
                }
                tiles = next;
            }
            root.Tiles = tiles.Select(t => Tile(t, root.Cell)).ToList();
        }
        return m;

        static P8Half Grid(PlanarStepSupport s, bool alongX, double sign)
        {
            double a = s.Area;
            var ring = RectRing(s.XMin, s.YMin, s.XMax, s.YMax);
            // +1: current flows OUT through the high face (x = XMax), f = (x − XMin)/A; −1: IN through the low face, f = (XMax − x)/A
            Aff f = alongX
                ? (sign > 0 ? new Aff(-s.XMin / a, 1 / a, 0, 0, 0, 0) : new Aff(s.XMax / a, -1 / a, 0, 0, 0, 0))
                : (sign > 0 ? new Aff(0, 0, 0, -s.YMin / a, 0, 1 / a) : new Aff(0, 0, 0, s.YMax / a, 0, -1 / a));
            return new P8Half(s.CellIndex, ring, f, ring, sign / a);
        }

        static P8Half Edge(P8Model m, PlanarMesh mesh, PlanarBasisHalf h)
        {
            var c = h.Current;
            var f = new Aff(c.C0x - c.Mxx * c.OriginX - c.Mxy * c.OriginY, c.Mxx, c.Mxy,
                            c.C0y - c.Myx * c.OriginX - c.Myy * c.OriginY, c.Myx, c.Myy);
            var ring = h.Ring.Select(P).ToArray();
            if (h.IsWholeCell) return new P8Half(h.CellIndex, ring, f, ring, h.Sign / h.Area);
            var cell = m.Roots[h.CellIndex].Ring;
            return new P8Half(h.CellIndex, ring, f, cell, h.Sign / Area(cell));
        }
    }

    private void Add(P8Node n)
    {
        n.Id = Nodes.Count;
        n.Diam = Diameter(n.Ring);
        n.Centroid = Centroid(n.Ring);
        Nodes.Add(n);
    }

    private static P8Tile Tile(Pt[] ring, int cell)
    {
        var t = new P8Tile { Ring = ring, Cell = cell };
        t.Init();
        return t;
    }

    // ── children ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Makes a node's children (and the bases joining them) if it has none yet; splits its tiles.</summary>
    public void Generate(P8Node n)
    {
        if (n.Children is not null) return;
        var r = n.Ring;
        var kids = new List<Pt[]>();
        var lines = new List<(Pt A, Pt D)>();
        var joins = new List<(int A, int B, Pt S0, Pt S1)>();      // child pairs and their shared face
        switch (n.Kind)
        {
            case P8Kind.Rect:
            {
                double x0 = r.Min(p => p.X), x1 = r.Max(p => p.X), y0 = r.Min(p => p.Y), y1 = r.Max(p => p.Y);
                double xm = 0.5 * (x0 + x1), ym = 0.5 * (y0 + y1);
                kids.Add(RectRing(x0, y0, xm, ym)); kids.Add(RectRing(xm, y0, x1, ym));
                kids.Add(RectRing(x0, ym, xm, y1)); kids.Add(RectRing(xm, ym, x1, y1));
                lines.Add((new Pt(xm, y0), new Pt(0, 1))); lines.Add((new Pt(x0, ym), new Pt(1, 0)));
                joins.Add((0, 1, new Pt(xm, y0), new Pt(xm, ym)));
                joins.Add((2, 3, new Pt(xm, ym), new Pt(xm, y1)));
                joins.Add((0, 2, new Pt(x0, ym), new Pt(xm, ym)));
                joins.Add((1, 3, new Pt(xm, ym), new Pt(x1, ym)));
                break;
            }
            case P8Kind.Tri:
            {
                Pt v0 = r[0], v1 = r[1], v2 = r[2];
                Pt m01 = 0.5 * (v0 + v1), m12 = 0.5 * (v1 + v2), m20 = 0.5 * (v2 + v0);
                kids.Add([v0, m01, m20]); kids.Add([m01, v1, m12]); kids.Add([m20, m12, v2]); kids.Add([m01, m12, m20]);
                lines.Add((m01, m20 - m01)); lines.Add((m01, m12 - m01)); lines.Add((m12, m20 - m12));
                joins.Add((0, 3, m01, m20)); joins.Add((1, 3, m01, m12)); joins.Add((2, 3, m12, m20));
                break;
            }
            case P8Kind.RotRect:
            {
                // split the longer side in half
                int k = (r[1] - r[0]).Len >= (r[2] - r[1]).Len ? 0 : 1;
                Pt a0 = r[k], a1 = r[k + 1], a2 = r[(k + 2) % 4], a3 = r[(k + 3) % 4];
                Pt mA = 0.5 * (a0 + a1), mB = 0.5 * (a2 + a3);
                kids.Add([a0, mA, mB, a3]); kids.Add([mA, a1, a2, mB]);
                lines.Add((mA, mB - mA));
                joins.Add((0, 1, mA, mB));
                break;
            }
            case P8Kind.Trap:
            {
                // edges 0→1 and 2→3 are the cuts (through Centre), 1→2 and 3→0 the chords
                Pt m12 = 0.5 * (r[1] + r[2]), m30 = 0.5 * (r[3] + r[0]);
                kids.Add([r[0], r[1], m12, m30]); kids.Add([m30, m12, r[2], r[3]]);
                lines.Add((m30, m12 - m30));
                joins.Add((0, 1, m12, m30));
                break;
            }
        }
        n.Children = [];
        foreach (var k in kids)
        {
            var c = new P8Node { Cell = n.Cell, Ring = k, Kind = n.Kind, Centre = n.Centre, Depth = n.Depth + 1, Parent = n, Refinable = n.Refinable };
            Add(c);
            n.Children.Add(c);
        }
        // tiles
        var tiles = n.Tiles.Select(t => t.Ring).ToList();
        foreach (var (a, d) in lines)
        {
            var next = new List<Pt[]>();
            foreach (var t in tiles)
            {
                var (l, rr) = Split(t, a, d);
                if (l is not null) next.Add(l);
                if (rr is not null) next.Add(rr);
            }
            tiles = next;
        }
        foreach (var t in tiles)
        {
            var c = Centroid(t);
            var owner = n.Children.FirstOrDefault(ch => Inside(ch.Ring, c)) ?? throw new InvalidOperationException("a tile lies in no child");
            owner.Tiles.Add(Tile(t, n.Cell));
        }
        // the bases joining the children
        foreach (var (ia, ib, s0, s1) in joins)
        {
            var ca = n.Children[ia]; var cb = n.Children[ib];
            n.Internal.Add(Bases.Count);
            Bases.Add(new P8Basis(HalfOn(ca, s0, s1, +1), HalfOn(cb, s0, s1, -1), n.Id) { Seg0 = s0, Seg1 = s1 });
        }
        if (FaceSplits && n.Kind != P8Kind.Trap) AddFaceSplits(n);
    }

    /// <summary>Whether refining an element also splits the flux through its outer faces (true h-refinement), not only adds
    /// the bases between its children (enrichment with each outer face's flux held uniform).</summary>
    /// <summary>Drops a face split whose point another face split in the list already splits (the same degree of freedom
    /// held from the other side), keeping the first.</summary>
    public List<int> Dedupe(IEnumerable<int> ids)
    {
        var seen = new HashSet<(long, long, long, long)>();
        var list = new List<int>();
        foreach (int i in ids)
        {
            var b = Bases[i];
            if (b.FaceSplit)
            {
                // the split point (Seg1) and the line's direction, rounded to 1e-12 m / 1e-9
                Pt d = (b.Seg1 - b.Seg0).Unit;
                if (d.X < -1e-12 || (Math.Abs(d.X) <= 1e-12 && d.Y < 0)) d = -1 * d;
                var key = ((long)Math.Round(b.Seg1.X * 1e12), (long)Math.Round(b.Seg1.Y * 1e12),
                           (long)Math.Round(d.X * 1e9), (long)Math.Round(d.Y * 1e9));
                if (!seen.Add(key)) continue;
            }
            list.Add(i);
        }
        return list;
    }

    public static bool FaceSplits = Environment.GetEnvironmentVariable("PCM8_NOFACES") is null;
    public int FaceSplitsAdded, FaceSplitsSkipped;

    /// <summary>
    /// For each point where the node's children meet its outer boundary, one new basis that lets the flux through the face
    /// differ on the two sides of the point: the finest basis straddling the point, restricted to one side — a strip of the
    /// child (or the child itself) on this side, a strip of that basis's other half on the far side, charge on each strip.
    /// Skipped where the far half is not a parallelogram (a triangle or a curved-row cell) or the point is already a
    /// breakpoint of the face.
    /// </summary>
    private void AddFaceSplits(P8Node n)
    {
        var r = n.Ring;
        var pts = new List<(Pt P, Pt E0, Pt E1)>();
        switch (n.Kind)
        {
            case P8Kind.Rect: case P8Kind.Tri:
                for (int i = 0; i < r.Length; i++) pts.Add((0.5 * (r[i] + r[(i + 1) % r.Length]), r[i], r[(i + 1) % r.Length]));
                break;
            case P8Kind.RotRect:
            {
                int k = (r[1] - r[0]).Len >= (r[2] - r[1]).Len ? 0 : 1;
                Pt a0 = r[k], a1 = r[k + 1], a2 = r[(k + 2) % 4], a3 = r[(k + 3) % 4];
                pts.Add((0.5 * (a0 + a1), a0, a1)); pts.Add((0.5 * (a2 + a3), a2, a3));
                break;
            }
        }
        double scale = n.Diam;
        foreach (var (p, e0, e1) in pts)
        {
            Pt dir = (e1 - e0).Unit;
            bool OnLine(Pt x) => Math.Abs(dir.Cross(x - e0)) <= 1e-9 * scale;
            double T(Pt x) => dir.Dot(x - e0);
            double tp = T(p), tol = 1e-9 * scale;
            P8Basis? best = null; int bestId = -1; bool breakpoint = false;
            for (int bi = 0; bi < Bases.Count; bi++)
            {
                var b = Bases[bi];
                // a face split another node holds as a CANDIDATE is not part of the space this node refines
                if (b.FaceSplit && !Nodes[b.Node].Refined) continue;
                if (!OnLine(b.Seg0) || !OnLine(b.Seg1)) continue;
                double t0 = Math.Min(T(b.Seg0), T(b.Seg1)), t1 = Math.Max(T(b.Seg0), T(b.Seg1));
                if (Math.Abs(t0 - tp) <= tol || Math.Abs(t1 - tp) <= tol) { breakpoint = true; break; }
                if (t0 < tp - tol && t1 > tp + tol && (best is null || t1 - t0 < (best.Seg1 - best.Seg0).Len)) { best = b; bestId = bi; }
            }
            if (breakpoint || best is null) { FaceSplitsSkipped++; continue; }
            Pt nIn = dir.Left;
            if (nIn.Dot(n.Centroid - p) < 0) nIn = -1 * nIn;
            Pt q = p + 1e-6 * scale * nIn;
            var (hA, hB) = Inside(best.H0.Support, q) ? (best.H0, best.H1) : Inside(best.H1.Support, q) ? (best.H1, best.H0) : (null, null);
            if (hA is null || hB is null || !IsParallelogram(hB.Support)) { FaceSplitsSkipped++; continue; }
            // the sub-segment [e, p]: toward whichever end keeps it on one child's face
            bool made = false;
            foreach (var e in new[] { best.Seg0, best.Seg1 })
            {
                Pt mid = 0.5 * (e + p) + 1e-6 * scale * nIn;
                var c = n.Children!.FirstOrDefault(ch => Inside(ch.Ring, mid));
                if (c is null || !OnBoundary(c.Ring, e) || !OnBoundary(c.Ring, p)) continue;
                Pt[]? aRing = c.Ring.Length == 3 ? (IsEdgeOf(c.Ring, e, p) ? c.Ring : null) : StripOf(c.Ring, e, p);
                Pt[]? bRing = StripOf(hB.Support, e, p);
                if (aRing is null || bRing is null) continue;
                var ha = HalfOn(aRing, c.Cell, e, p, +1);
                var hb = HalfOn(bRing, hB.Cell, e, p, -1);
                if (aRing != c.Ring) SplitTilesBy(c.Cell, c.Ring, aRing);
                SplitTilesBy(hB.Cell, hB.Support, bRing);
                n.Internal.Add(Bases.Count);
                Bases.Add(new P8Basis(ha, hb, n.Id) { Seg0 = e, Seg1 = p, FaceSplit = true });
                FaceSplitsAdded++;
                made = true;
                break;
            }
            if (!made) FaceSplitsSkipped++;
        }
    }

    private static bool IsParallelogram(Pt[] r)
        => r.Length == 4 && Math.Abs((r[1] - r[0]).Cross(r[2] - r[3])) <= 1e-9 * Diameter(r) * Diameter(r)
                         && Math.Abs((r[2] - r[1]).Cross(r[3] - r[0])) <= 1e-9 * Diameter(r) * Diameter(r);

    private static bool OnBoundary(Pt[] ring, Pt x)
    {
        double d = Diameter(ring);
        for (int i = 0; i < ring.Length; i++)
        {
            Pt a = ring[i], b = ring[(i + 1) % ring.Length], e = b - a;
            double t = e.Dot(x - a) / e.Dot(e);
            if (t >= -1e-9 && t <= 1 + 1e-9 && Math.Abs(e.Cross(x - a)) <= 1e-9 * d * e.Len) return true;
        }
        return false;
    }

    private static bool IsEdgeOf(Pt[] ring, Pt a, Pt b)
    {
        double d = 1e-9 * Diameter(ring);
        for (int i = 0; i < ring.Length; i++)
        {
            Pt u = ring[i], v = ring[(i + 1) % ring.Length];
            if (((u - a).Len < d && (v - b).Len < d) || ((u - b).Len < d && (v - a).Len < d)) return true;
        }
        return false;
    }

    /// <summary>The strip of a parallelogram the face segment [a, b] spans, swept to the opposite face; null when [a, b] is
    /// not on one of its edges.</summary>
    private static Pt[]? StripOf(Pt[] ring, Pt a, Pt b)
    {
        if (!IsParallelogram(ring)) return null;
        double d = Diameter(ring);
        for (int i = 0; i < 4; i++)
        {
            Pt u = ring[i], v = ring[(i + 1) % 4], e = v - u;
            if (Math.Abs(e.Cross(a - u)) > 1e-9 * d * e.Len || Math.Abs(e.Cross(b - u)) > 1e-9 * d * e.Len) continue;
            double ta = e.Dot(a - u) / e.Dot(e), tb = e.Dot(b - u) / e.Dot(e);
            if (ta < -1e-9 || ta > 1 + 1e-9 || tb < -1e-9 || tb > 1 + 1e-9) continue;
            Pt depth = ring[(i + 2) % 4] - v;
            var s = new[] { a, b, b + depth, a + depth };
            if (Area(s) < 0) Array.Reverse(s);
            return s;
        }
        return null;
    }

    /// <summary>Splits every current tile of <paramref name="cell"/> inside <paramref name="region"/> by the edges of
    /// <paramref name="strip"/>.</summary>
    private void SplitTilesBy(int cell, Pt[] region, Pt[] strip)
    {
        foreach (var owner in Nodes.Where(nd => nd.Cell == cell && nd.Children is null))
        {
            var list = new List<P8Tile>();
            foreach (var t in owner.Tiles)
            {
                if (!Inside(region, t.C)) { list.Add(t); continue; }
                var pieces = new List<Pt[]> { t.Ring };
                for (int k = 0; k < strip.Length; k++)
                {
                    var next = new List<Pt[]>();
                    foreach (var pc in pieces)
                    {
                        var (l, rr) = Split(pc, strip[k], strip[(k + 1) % strip.Length] - strip[k]);
                        if (l is not null) next.Add(l);
                        if (rr is not null) next.Add(rr);
                    }
                    pieces = next;
                }
                if (pieces.Count == 1) list.Add(t);
                else list.AddRange(pieces.Select(pc => Tile(pc, cell)));
            }
            owner.Tiles = list;
        }
    }

    /// <summary>The half on a whole child carrying unit current OUT (+1) or IN (−1) through its face s0–s1.</summary>
    private static P8Half HalfOn(P8Node c, Pt s0, Pt s1, double sign) => HalfOn(c.Ring, c.Cell, s0, s1, sign);

    private static P8Half HalfOn(Pt[] r, int cell, Pt s0, Pt s1, double sign)
    {
        double area = Area(r);
        Aff f;
        if (r.Length == 3)
        {
            // RWG: ±(r − p)/(2A), p the vertex off the shared edge
            Pt p = r.OrderByDescending(v => Math.Min((v - s0).Len, (v - s1).Len)).First();
            double k = sign / (2 * area);
            f = new Aff(-k * p.X, k, 0, -k * p.Y, 0, k);
        }
        else
        {
            // a quad: f = κ ŝ d(r, F), F the face opposite the shared one, ŝ along the two side edges
            int si = -1;
            for (int i = 0; i < 4; i++)
            {
                Pt a = r[i], b = r[(i + 1) % 4];
                if (((a - s0).Len < 1e-9 * Diameter(r) && (b - s1).Len < 1e-9 * Diameter(r)) ||
                    ((a - s1).Len < 1e-9 * Diameter(r) && (b - s0).Len < 1e-9 * Diameter(r))) { si = i; break; }
            }
            if (si < 0) throw new InvalidOperationException("shared face is not a face of the child");
            Pt f0 = r[(si + 2) % 4], f1 = r[(si + 3) % 4];             // the opposite face
            Pt side = r[(si + 1) % 4] - r[(si + 2) % 4];                // a side edge, from F to the shared face
            Pt s = side.Unit;
            Pt nF = (f1 - f0).Left.Unit;
            Pt cen = Centroid(r);
            if (nF.Dot(cen - f0) < 0) nF = -1 * nF;                     // d > 0 inside
            // flux out through the shared face for κ = 1: (ŝ·n_out)·d(mid)·L
            Pt t = s1 - s0, nOut = t.Left.Unit;
            if (nOut.Dot(cen - s0) > 0) nOut = -1 * nOut;
            Pt mid = 0.5 * (s0 + s1);
            double flux = s.Dot(nOut) * nF.Dot(mid - f0) * t.Len;
            double kappa = sign / flux;
            double np = nF.Dot(f0);
            // f = κ ŝ (nF·r − nF·f0)
            f = new Aff(-kappa * s.X * np, kappa * s.X * nF.X, kappa * s.X * nF.Y,
                        -kappa * s.Y * np, kappa * s.Y * nF.X, kappa * s.Y * nF.Y);
            if (Math.Abs(f.Div * area - sign) > 1e-8) throw new InvalidOperationException($"quad half carries {f.Div * area:G6}");
        }
        return new P8Half(cell, r, f, r, sign / area);
    }

    // ── the leaves, adjacency, balance ───────────────────────────────────────────────────────────────

    public IEnumerable<P8Node> Leaves()
    {
        foreach (var root in Roots)
            foreach (var l in LeavesOf(root)) yield return l;
        static IEnumerable<P8Node> LeavesOf(P8Node n)
        {
            if (!n.Refined) { yield return n; yield break; }
            foreach (var c in n.Children!) foreach (var l in LeavesOf(c)) yield return l;
        }
    }

    /// <summary>Pairs of leaves sharing a boundary of positive length.</summary>
    public static List<int>[] Adjacency(IReadOnlyList<P8Node> leaves)
    {
        var adj = new List<int>[leaves.Count];
        var box = leaves.Select(l => (l.Ring.Min(p => p.X), l.Ring.Min(p => p.Y), l.Ring.Max(p => p.X), l.Ring.Max(p => p.Y))).ToArray();
        for (int i = 0; i < leaves.Count; i++) adj[i] = [];
        // bin by a coarse grid over centroids
        var order = Enumerable.Range(0, leaves.Count).OrderBy(i => box[i].Item1).ToArray();
        for (int oi = 0; oi < order.Length; oi++)
        {
            int i = order[oi];
            for (int oj = oi + 1; oj < order.Length; oj++)
            {
                int j = order[oj];
                if (box[j].Item1 > box[i].Item3 + 1e-12) break;
                if (box[j].Item2 > box[i].Item4 + 1e-12 || box[j].Item4 < box[i].Item2 - 1e-12) continue;
                if (Touch(leaves[i].Ring, leaves[j].Ring)) { adj[i].Add(j); adj[j].Add(i); }
            }
        }
        return adj;
    }

    private static bool Touch(Pt[] a, Pt[] b)
    {
        double scale = Math.Max(Diameter(a), Diameter(b));
        for (int i = 0; i < a.Length; i++)
        {
            Pt p = a[i], q = a[(i + 1) % a.Length], d = q - p;
            double L = d.Len;
            for (int j = 0; j < b.Length; j++)
            {
                Pt u = b[j], v = b[(j + 1) % b.Length];
                if (Math.Abs(d.Cross(u - p)) > 1e-9 * L * scale || Math.Abs(d.Cross(v - p)) > 1e-9 * L * scale) continue;
                double tu = d.Dot(u - p) / L, tv = d.Dot(v - p) / L;
                double lo = Math.Max(0, Math.Min(tu, tv)), hi = Math.Min(L, Math.Max(tu, tv));
                if (hi - lo > 1e-6 * scale) return true;
            }
        }
        return false;
    }

    // ── the fill ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The current tiles: those of every generated leaf child, or of the leaf itself.</summary>
    public List<P8Tile> CurrentTiles()
    {
        var list = new List<P8Tile>();
        foreach (var root in Roots) Collect(root);
        return list;
        void Collect(P8Node n)
        {
            if (n.Children is null) { list.AddRange(n.Tiles); return; }
            foreach (var c in n.Children) Collect(c);
        }
    }

    /// <summary>Fills Z over the listed bases (any order) on the current tiling.</summary>
    public Mat<Complex> Fill(IReadOnlyList<int> basisIds, PlanarKernelPair pair, double f, Complex zs, out P8FillStats stats)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var tiles = CurrentTiles();
        int T = tiles.Count, nb = basisIds.Count;
        // tiles of each production cell, for the support → tile map
        var byCell = new Dictionary<int, List<int>>();
        for (int t = 0; t < T; t++)
        {
            if (!byCell.TryGetValue(tiles[t].Cell, out var l)) byCell[tiles[t].Cell] = l = [];
            l.Add(t);
        }
        var cur = new List<(int B, double[] A)>[T];
        var chg = new List<(int B, double Rho)>[T];
        for (int t = 0; t < T; t++) { cur[t] = []; chg[t] = []; }
        for (int k = 0; k < nb; k++)
        {
            var b = Bases[basisIds[k]];
            foreach (var h in new[] { b.H0, b.H1 })
            {
                foreach (int t in byCell[h.Cell])
                {
                    var tile = tiles[t];
                    if (Inside(h.Support, tile.C))
                    {
                        var a = h.Current; double cx = tile.C.X, cy = tile.C.Y;
                        // local: f = c + M (r − C)
                        cur[t].Add((k, [a.X0 + a.X1 * cx + a.X2 * cy, a.X1, a.X2, a.Y0 + a.Y1 * cx + a.Y2 * cy, a.Y1, a.Y2]));
                    }
                    if (Inside(h.ChargeRing, tile.C)) chg[t].Add((k, h.Rho));
                }
            }
        }

        double w = 2 * Math.PI * f;
        double minEdge = tiles.Min(t => t.MinEdge);
        var tA = pair.VectorPotential.With(PlanarExtractionOrder.Constant, 1e-8 * minEdge);
        var tQ = pair.Scalar.With(PlanarExtractionOrder.Constant, 1e-8 * minEdge);
        double x0 = tiles.Min(t => t.Ring.Min(p => p.X)), x1 = tiles.Max(t => t.Ring.Max(p => p.X));
        double y0 = tiles.Min(t => t.Ring.Min(p => p.Y)), y1 = tiles.Max(t => t.Ring.Max(p => p.Y));
        double rhoMax = 1.5 * Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0)) + minEdge;
        var remA = RadialRemainderTable.Build(tA, rhoMax, 0.02 * minEdge, 1 << 16);
        var remQ = RadialRemainderTable.Build(tQ, rhoMax, 0.02 * minEdge, 1 << 16);
        Complex sv = Complex.ImaginaryOne * w * Proto.Mu0, ss = 1.0 / (Complex.ImaginaryOne * w * Proto.Eps0);

        var Z = new Mat<Complex>(nb, nb);
        long pairs = 0, near = 0;
        const int Chunk = 64;
        for (int a0 = 0; a0 < T; a0 += Chunk)
        {
            int a1 = Math.Min(T, a0 + Chunk);
            var KA = new Complex[a1 - a0][];
            var KQ = new Complex[a1 - a0][];
            var nearCount = new int[a1 - a0];
            Parallel.For(a0, a1, a =>
            {
                var ka = new Complex[(T - a) * 9];
                var kq = new Complex[T - a];
                for (int c = a; c < T; c++)
                {
                    if (cur[a].Count == 0 && chg[a].Count == 0) break;
                    if (cur[c].Count == 0 && chg[c].Count == 0) continue;
                    var (r9, q) = PairKernel(tiles[a], tiles[c], tA, tQ, remA, remQ, out bool isNear);
                    if (isNear) nearCount[a - a0]++;
                    Array.Copy(r9, 0, ka, (c - a) * 9, 9);
                    kq[c - a] = q;
                }
                KA[a - a0] = ka; KQ[a - a0] = kq;
            });
            for (int a = a0; a < a1; a++)
            {
                near += nearCount[a - a0];
                var ka = KA[a - a0]; var kq = KQ[a - a0];
                if (cur[a].Count == 0 && chg[a].Count == 0) continue;
                for (int c = a; c < T; c++)
                {
                    if (cur[c].Count == 0 && chg[c].Count == 0) continue;
                    pairs++;
                    int o = (c - a) * 9;
                    // vector part: Σ_d Σ_ij A_p[d,i] A_q[d,j] K[i,j]
                    foreach (var (bm, Am) in cur[a])
                    {
                        Complex wx0 = Am[0] * ka[o] + Am[1] * ka[o + 3] + Am[2] * ka[o + 6];
                        Complex wx1 = Am[0] * ka[o + 1] + Am[1] * ka[o + 4] + Am[2] * ka[o + 7];
                        Complex wx2 = Am[0] * ka[o + 2] + Am[1] * ka[o + 5] + Am[2] * ka[o + 8];
                        Complex wy0 = Am[3] * ka[o] + Am[4] * ka[o + 3] + Am[5] * ka[o + 6];
                        Complex wy1 = Am[3] * ka[o + 1] + Am[4] * ka[o + 4] + Am[5] * ka[o + 7];
                        Complex wy2 = Am[3] * ka[o + 2] + Am[4] * ka[o + 5] + Am[5] * ka[o + 8];
                        foreach (var (bn, An) in cur[c])
                        {
                            Complex v = sv * (wx0 * An[0] + wx1 * An[1] + wx2 * An[2] + wy0 * An[3] + wy1 * An[4] + wy2 * An[5]);
                            Add(Z, bm, bn, v, a == c);
                        }
                    }
                    foreach (var (bm, rm) in chg[a])
                        foreach (var (bn, rn) in chg[c])
                            Add(Z, bm, bn, ss * (rm * rn) * kq[c - a], a == c);
                }
                // conductor loss on the tile itself
                if (zs != Complex.Zero)
                {
                    var t = tiles[a];
                    foreach (var (bm, Am) in cur[a])
                        foreach (var (bn, An) in cur[a])
                        {
                            double g = t.Area * (Am[0] * An[0] + Am[3] * An[3])
                                       + t.Ixx * (Am[1] * An[1] + Am[4] * An[4]) + t.Iyy * (Am[2] * An[2] + Am[5] * An[5])
                                       + t.Ixy * (Am[1] * An[2] + Am[2] * An[1] + Am[4] * An[5] + Am[5] * An[4]);
                            Z[bm, bn] += zs * g;
                        }
                }
            }
        }
        stats = new P8FillStats(T, nb, pairs, near, sw.Elapsed.TotalSeconds);
        return Z;

        static void Add(Mat<Complex> Z, int m, int n, Complex v, bool same)
        {
            Z[m, n] += v;
            if (!same) Z[n, m] += v;     // the tile pair (c, a): the same value with the roles swapped
        }
    }

    /// <summary>Tile-pair kernels about each tile's centroid: K_A[i,j] = ∫_a∫_c φ_i φ_j′ G_A (9) and ∫∫ G_q.</summary>
    private static (Complex[] KA, Complex KQ) PairKernel(P8Tile ta, P8Tile tc, PlanarKernelTerms tA, PlanarKernelTerms tQ,
                                                         RadialRemainderTable remA, RadialRemainderTable remQ, out bool isNear)
    {
        double d = (ta.C - tc.C).Len, tau = d / Math.Max(ta.Diam, tc.Diam);
        int rule = ReferenceEquals(ta, tc) ? 0 : tau < 1.6 ? 1 : tau < 4 ? 2 : 3;
        isNear = rule <= 1;
        // singular parts: outer over a, inner closed form over c
        var (edges, nn) = rule <= 1 ? (GeoEdges2, 6) : rule == 2 ? (Unit, 5) : (Unit, 3);
        var outer = MapNodes(ta.Ring, edges, nn, tc.C);
        Span<double> qi = stackalloc double[9];
        Span<double> ql = stackalloc double[9];
        foreach (var (x, y, wt) in outer)
        {
            var k = PolygonIntegrals.CoresXY(tc.Em, x, y, wantRadius: false);
            double ux = x - ta.C.X, uy = y - ta.C.Y, vx = x - tc.C.X, vy = y - tc.C.Y;
            double g0 = k.Inverse, g1 = vx * k.Inverse + k.InverseU, g2 = vy * k.Inverse + k.InverseV;
            double l0 = k.Log, l1 = vx * k.Log + k.LogU, l2 = vy * k.Log + k.LogV;
            double p0 = wt, p1 = wt * ux, p2 = wt * uy;
            qi[0] += p0 * g0; qi[1] += p0 * g1; qi[2] += p0 * g2; qi[3] += p1 * g0; qi[4] += p1 * g1; qi[5] += p1 * g2; qi[6] += p2 * g0; qi[7] += p2 * g1; qi[8] += p2 * g2;
            ql[0] += p0 * l0; ql[1] += p0 * l1; ql[2] += p0 * l2; ql[3] += p1 * l0; ql[4] += p1 * l1; ql[5] += p1 * l2; ql[6] += p2 * l0; ql[7] += p2 * l1; ql[8] += p2 * l2;
        }
        // remainder: product rule
        int rn = rule <= 1 ? 8 : rule == 2 ? 4 : 2;
        var oa = MapNodes(ta.Ring, Unit, rn, tc.C);
        var oc = MapNodes(tc.Ring, Unit, rn, ta.C);
        var ra = new Complex[9]; Complex rq = 0;
        foreach (var (x, y, wa) in oa)
        {
            double ux = x - ta.C.X, uy = y - ta.C.Y;
            foreach (var (xp, yp, wc) in oc)
            {
                double rho = Math.Sqrt((x - xp) * (x - xp) + (y - yp) * (y - yp));
                double ww = wa * wc;
                Complex ga = remA.Evaluate(rho) * ww;
                double vx = xp - tc.C.X, vy = yp - tc.C.Y;
                ra[0] += ga; ra[1] += ga * vx; ra[2] += ga * vy;
                ra[3] += ga * ux; ra[4] += ga * ux * vx; ra[5] += ga * ux * vy;
                ra[6] += ga * uy; ra[7] += ga * uy * vx; ra[8] += ga * uy * vy;
                rq += remQ.Evaluate(rho) * ww;
            }
        }
        var KA = new Complex[9];
        for (int i = 0; i < 9; i++) KA[i] = tA.Inverse * qi[i] + tA.Log * ql[i] + ra[i];
        KA[0] += tA.Constant * (ta.Area * tc.Area);    // φ moments about the centroids: only (0,0) survives
        Complex KQ = tQ.Inverse * qi[0] + tQ.Log * ql[0] + tQ.Constant * (ta.Area * tc.Area) + rq;
        return (KA, KQ);
    }

    private static readonly double[] Unit = [0.0, 1.0];
    private static readonly double[] GeoEdges2 = GeoEdges(2);

    private static double[] GeoEdges(int levels)
    {
        var e = new List<double> { 0.0 };
        for (int k = levels; k >= 1; k--) e.Add(0.5 * Math.Pow(0.25, k));
        e.Add(0.5);
        for (int k = 1; k <= levels; k++) e.Add(1.0 - 0.5 * Math.Pow(0.25, k));
        e.Add(1.0);
        return [.. e];
    }

    private static List<(double X, double Y, double W)> MapNodes(Pt[] ring, double[] t, int nn, Pt away)
    {
        Pt[] q;
        if (ring.Length == 3)
        {
            int far = 0; double best = -1;
            for (int i = 0; i < 3; i++) { double d = (ring[i] - away).Len; if (d > best) { best = d; far = i; } }
            q = [ring[(far + 1) % 3], ring[(far + 2) % 3], ring[far], ring[far]];
        }
        else if (ring.Length == 4) q = ring;
        else return FanNodes(ring, t, nn, away);
        return QuadNodes(q, t, nn);
    }

    /// <summary>A polygon of more than four vertices (a tile cut from a cell): a fan of triangles from its centroid.</summary>
    private static List<(double X, double Y, double W)> FanNodes(Pt[] ring, double[] t, int nn, Pt away)
    {
        var c = Centroid(ring);
        var list = new List<(double, double, double)>();
        for (int i = 0; i < ring.Length; i++)
            list.AddRange(QuadNodes([ring[i], ring[(i + 1) % ring.Length], c, c], t, nn));
        return list;
    }

    private static List<(double X, double Y, double W)> QuadNodes(Pt[] q, double[] t, int nn)
    {
        var (gx, gw) = Proto.Gauss(nn);
        var list = new List<(double, double, double)>(nn * nn * (t.Length - 1) * (t.Length - 1));
        for (int px = 0; px + 1 < t.Length; px++)
            for (int py = 0; py + 1 < t.Length; py++)
                for (int i = 0; i < nn; i++)
                    for (int j = 0; j < nn; j++)
                    {
                        double xi = t[px] + 0.5 * (t[px + 1] - t[px]) * (1 + gx[i]);
                        double et = t[py] + 0.5 * (t[py + 1] - t[py]) * (1 + gx[j]);
                        double jw = 0.25 * (t[px + 1] - t[px]) * (t[py + 1] - t[py]) * gw[i] * gw[j];
                        double n0 = (1 - xi) * (1 - et), n1 = xi * (1 - et), n2 = xi * et, n3 = (1 - xi) * et;
                        double x = n0 * q[0].X + n1 * q[1].X + n2 * q[2].X + n3 * q[3].X;
                        double y = n0 * q[0].Y + n1 * q[1].Y + n2 * q[2].Y + n3 * q[3].Y;
                        double dxu = (1 - et) * (q[1].X - q[0].X) + et * (q[2].X - q[3].X);
                        double dyu = (1 - et) * (q[1].Y - q[0].Y) + et * (q[2].Y - q[3].Y);
                        double dxv = (1 - xi) * (q[3].X - q[0].X) + xi * (q[2].X - q[1].X);
                        double dyv = (1 - xi) * (q[3].Y - q[0].Y) + xi * (q[2].Y - q[1].Y);
                        double jac = Math.Abs(dxu * dyv - dyu * dxv);
                        if (jac > 0) list.Add((x, y, jw * jac));
                    }
        return list;
    }
}

internal readonly record struct P8FillStats(int Tiles, int Bases, long TilePairs, long NearPairs, double Seconds);
