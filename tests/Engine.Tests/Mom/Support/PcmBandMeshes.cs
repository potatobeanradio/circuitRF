// PCM-4 — the test-side band producer (brief-pcm-4-edge-basis-and-fill.md R-pcm4-8).
//
// Until brief PCM-5 builds the conforming band into SurfaceMesher, a band mesh is made here: the shipped mesher's tensor
// grid, PCM-2's scratch band mesher on top of it (tools/PcmBandSpike/Band.cs, Cdt.cs and Predicates.cs, compiled into
// this project unchanged), and a conversion to the production types — kept grid cells, then band elements (stack
// rectangles as RotatedRectangle, triangles), then grid bases, then band bases in the spike's own generation order.
// Plus one self-built fixture the spike's mesher does not produce: a curved-row arc with a triangle layer at each end.

using CircuitRF.Engine.Mom;

namespace CircuitRF.Engine.Tests.Mom.Support;

internal static class PcmBandMeshes
{
    public const double Sigma = 5.8e7;

    /// <summary>A band mesh and, for the rotation oracle, each stack's along-cuts: the cut's midpoint (metres) and the
    /// along bases that cross it.</summary>
    public sealed record BandMesh(PlanarMesh Mesh, PlanarMesh Grid, BandResult Result,
                                  List<(EmPoint Mid, List<int> Bases)> StackCuts);

    // ── fixtures (µm, as the spike draws them) ─────────────────────────────────────────────────────────────

    /// <summary>Feed along +x, an oblique section at θ, feed along +x: the centre line offset by w/2, mitred.</summary>
    public static Pt[] ZLine(double w, double deg, double feed, double len)
    {
        double th = deg * Math.PI / 180;
        Pt c0 = new(0, 0), c1 = new(feed, 0), c2 = c1 + len * new Pt(Math.Cos(th), Math.Sin(th)), c3 = c2 + new Pt(feed, 0);
        var c = new[] { c0, c1, c2, c3 };
        var left = new List<Pt>(); var right = new List<Pt>();
        for (int i = 0; i < c.Length; i++)
        {
            Pt dIn = i > 0 ? (c[i] - c[i - 1]).Unit : (c[1] - c[0]).Unit;
            Pt dOut = i < c.Length - 1 ? (c[i + 1] - c[i]).Unit : dIn;
            Pt bis = (dIn.Left + dOut.Left).Unit;
            double k = 0.5 * w / bis.Dot(dIn.Left);
            left.Add(c[i] + k * bis); right.Add(c[i] - k * bis);
        }
        right.Reverse();
        return Ccw([.. right, .. left]);
    }

    /// <summary>A pad with one chamfered corner.</summary>
    public static Pt[] ChamferedPad(double side, double chamfer) =>
        Ccw([new(0, 0), new(side, 0), new(side, side - chamfer), new(side - chamfer, side), new(0, side)]);

    public static Pt[] Ccw(Pt[] r)
    {
        double s = 0;
        for (int i = 0, j = r.Length - 1; i < r.Length; j = i++) s += r[j].Cross(r[i]);
        if (s < 0) Array.Reverse(r);
        return r;
    }

    // ── grid + band ───────────────────────────────────────────────────────────────────────────────────────

    public static PlanarProblem Problem(IReadOnlyList<Pt[]> ringsUm, GroundedSlab slab, double fHz, double thickM = 4e-6)
    {
        var polys = ringsUm.Select(r => new PlanarPolygon(r.Select(p => new EmPoint(p.X * 1e-6, p.Y * 1e-6)).ToList())).ToList();
        return new PlanarProblem([new PlanarConductorLayer("Metal", polys, Sigma, thickM)], slab, fHz);
    }

    public static PlanarMesh Grid(PlanarProblem p, PlanarMeshSettings st)
    {
        try { return SurfaceMesher.Mesh(p, st with { BoundaryCells = PlanarBoundaryCells.Staircase },
                                        PlanarEdgeReference.LocalConductorWidth).Mesh; }
        catch (PlanarMeshRefusedException ex) { return ex.Report.Mesh; }
    }

    /// <summary>The band of <paramref name="ringsUm"/> on its own shipped grid, as a production mesh.</summary>
    public static BandMesh Build(IReadOnlyList<Pt[]> ringsUm, GroundedSlab slab, double fHz, PlanarMeshSettings? settings = null)
    {
        var st = settings ?? new PlanarMeshSettings();
        var grid = Grid(Problem(ringsUm, slab, fHz), st);
        var cache = new Dictionary<(long, long), (double[], double[])>();
        var band = new Band
        {
            Rings = [.. ringsUm],
            Gx = grid.GridX.Select(v => v * 1e6).ToArray(),
            Gy = grid.GridY.Select(v => v * 1e6).ToArray(),
            CanonicalStrip = (len, w) =>
            {
                var key = ((long)Math.Round(len * 1e3), (long)Math.Round(w * 1e3));
                if (cache.TryGetValue(key, out var hit)) return hit;
                var prob = new PlanarProblem([new PlanarConductorLayer("Metal",
                    [new PlanarPolygon([new EmPoint(0, 0), new EmPoint(len * 1e-6, 0), new EmPoint(len * 1e-6, w * 1e-6), new EmPoint(0, w * 1e-6)])],
                    Sigma, 4e-6)], slab, fHz);
                var m = Grid(prob, st);
                double y0 = m.GridY[0], x0 = m.GridX[0];
                var ys = m.GridY.Select(v => (v - y0) * 1e6).Where(v => v <= w + 1e-6).ToList();
                ys[^1] = w;
                var xs = m.GridX.Select(v => (v - x0) * 1e6).ToArray();
                return cache[key] = ([.. ys], xs);
            },
        };
        var res = band.Build();
        if (res.Failure is not null) throw new InvalidOperationException("the scratch band mesher failed: " + res.Failure);
        return ToProduction(grid, res);
    }

    private static EmPoint M(Pt p) => new(p.X * 1e-6, p.Y * 1e-6);

    public static BandMesh ToProduction(PlanarMesh grid, BandResult res)
    {
        var cells = new List<PlanarCell>();
        var newOf = new int[grid.Cells.Count];
        for (int i = 0; i < grid.Cells.Count; i++)
        {
            var c = grid.Cells[i];
            if (res.Removed[c.IX, c.IY]) { newOf[i] = -1; continue; }
            newOf[i] = cells.Count;
            cells.Add(c);
        }
        var bases = new List<PlanarBasis>();
        foreach (var b in grid.Bases)
            if (newOf[b.CellA] >= 0 && newOf[b.CellB] >= 0)
                bases.Add(b with { CellA = newOf[b.CellA], CellB = newOf[b.CellB] });

        // band elements: stack rectangles, then triangles
        var rectIndex = new List<int[]>();
        var rectRings = new List<EmPoint[]>();
        for (int run = 0; run < res.Stacks.Count; run++)
        {
            var st = res.Stacks[run];
            var ids = new int[st.Rects.Length];
            for (int k = 0; k < st.Rects.Length; k++)
            {
                var ring = st.Rects[k].Select(M).ToArray();
                ids[k] = cells.Count;
                var shape = new PlanarElementShape(PlanarElementKind.RotatedRectangle, ring)
                    { Run = run, Along = k / st.Rows, Row = k % st.Rows };
                cells.Add(new PlanarCell(0, -1, -1, ring.Min(p => p.X), ring.Min(p => p.Y), ring.Max(p => p.X), ring.Max(p => p.Y))
                    { Shape = shape });
                rectRings.Add(ring);
            }
            rectIndex.Add(ids);
        }
        var V = res.Verts;
        var triCell = new int[res.Tris.Count];
        for (int t = 0; t < res.Tris.Count; t++)
        {
            var (a, b, c) = res.Tris[t];
            var ring = Ccw([V[a], V[b], V[c]]).Select(M).ToArray();
            triCell[t] = cells.Count;
            cells.Add(Element(PlanarElementKind.Triangle, ring));
        }

        // band bases: stacks (along, across) …
        var cuts = new List<(EmPoint Mid, List<int> Bases)>();
        for (int si = 0; si < res.Stacks.Count; si++)
        {
            var st = res.Stacks[si];
            int nR = st.Rows;
            for (int i = 0; i < st.Along; i++)
                for (int j = 0; j < nR; j++)
                {
                    int id = rectIndex[si][i * nR + j];
                    var r = cells[id].Shape!.Ring;
                    if (i + 1 < st.Along)
                    {
                        bases.Add(new PlanarBasis(0, id, rectIndex[si][(i + 1) * nR + j], PlanarBasisDirection.Edge)
                            { EdgeStart = r[1], EdgeEnd = r[2] });
                        if (j == 0)
                        {
                            var top = cells[rectIndex[si][i * nR + nR - 1]].Shape!.Ring[2];
                            cuts.Add((new EmPoint(0.5 * (r[1].X + top.X), 0.5 * (r[1].Y + top.Y)), []));
                        }
                        cuts[^1].Bases.Add(bases.Count - 1);
                    }
                    if (j + 1 < nR)
                        bases.Add(new PlanarBasis(0, id, rectIndex[si][i * nR + j + 1], PlanarBasisDirection.Edge)
                            { EdgeStart = r[3], EdgeEnd = r[2] });
                }
        }

        // … then every triangle edge, in edge-key order
        var byEdge = new Dictionary<long, List<int>>();
        for (int t = 0; t < res.Tris.Count; t++)
        {
            var (a, b, c) = res.Tris[t];
            foreach (var (u, w) in new[] { (a, b), (b, c), (c, a) })
            {
                long k = Cdt.EdgeKey(u, w);
                if (!byEdge.TryGetValue(k, out var l)) byEdge[k] = l = [];
                l.Add(t);
            }
        }
        double[] gx = grid.GridX.Select(v => v * 1e6).ToArray(), gy = grid.GridY.Select(v => v * 1e6).ToArray();
        var cellAt = new Dictionary<(int, int), int>();
        for (int i = 0; i < grid.Cells.Count; i++) cellAt[(grid.Cells[i].IX, grid.Cells[i].IY)] = i;
        int Free(int t, int u, int w) { var (a, b, c) = res.Tris[t]; return a != u && a != w ? a : b != u && b != w ? b : c; }
        foreach (var (k, l) in byEdge.OrderBy(kv => kv.Key))
        {
            int u = (int)(k >> 32), w = (int)(k & 0xFFFFFFFF);
            var e0 = M(V[u]); var e1 = M(V[w]);
            if (l.Count == 2)
            {
                bases.Add(new PlanarBasis(0, triCell[l[0]], triCell[l[1]], PlanarBasisDirection.Edge) { EdgeStart = e0, EdgeEnd = e1 });
                continue;
            }
            Pt pu = V[u], pw = V[w], mid = 0.5 * (pu + pw);
            Pt third = V[Free(l[0], u, w)];
            Pt nrm = (pw - pu).Left.Unit;
            if (nrm.Dot(third - mid) > 0) nrm = -1 * nrm;
            Pt q = mid + 1e-5 * nrm;
            int coarse = -1;
            int ix = Band.Cell(gx, q.X), iy = Band.Cell(gy, q.Y);
            if (ix >= 0 && iy >= 0 && !res.Removed[ix, iy] && cellAt.TryGetValue((ix, iy), out int ci)) coarse = newOf[ci];
            else
            {
                var qm = M(q);
                for (int r = 0; r < rectRings.Count && coarse < 0; r++)
                    if (InConvex(rectRings[r], qm)) coarse = FlatRect(rectIndex, r);
            }
            if (coarse < 0) continue;   // the outline
            bases.Add(new PlanarBasis(0, coarse, triCell[l[0]], PlanarBasisDirection.Edge) { EdgeStart = e0, EdgeEnd = e1 });
        }

        var mesh = new PlanarMesh(cells, bases, grid.LayerNames, grid.GridX, grid.GridY);
        return new BandMesh(mesh, grid, res, cuts);
    }

    private static int FlatRect(List<int[]> rectIndex, int r)
    {
        foreach (var ids in rectIndex)
        {
            if (r < ids.Length) return ids[r];
            r -= ids.Length;
        }
        return -1;
    }

    private static bool InConvex(EmPoint[] h, EmPoint p)
    {
        for (int i = 0; i < h.Length; i++)
        {
            var a = h[i]; var b = h[(i + 1) % h.Length];
            if ((b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X) < 0) return false;
        }
        return true;
    }

    /// <summary>A band element with its bounding box.</summary>
    public static PlanarCell Element(PlanarElementKind kind, EmPoint[] ring, EmPoint? centre = null, int layer = 0)
    {
        var shape = new PlanarElementShape(kind, ring, centre);
        return new PlanarCell(layer, -1, -1, ring.Min(p => p.X), ring.Min(p => p.Y), ring.Max(p => p.X), ring.Max(p => p.Y))
        { Shape = shape };
    }

    // ── a curved-row arc with a triangle layer at each end ────────────────────────────────────────────────

    /// <summary>
    /// A straight feed of rotated-rectangle rows along +x, a curved-row arc of <paramref name="steps"/> angular steps
    /// turning left through <paramref name="degrees"/>, and a second straight feed leaving it. The first and last
    /// trapezoid columns are split along a diagonal into a triangle layer (R-pcm4-2b), so every edge a trapezoid shares
    /// faces a trapezoid or a triangle. All band, no grid; metres.
    /// </summary>
    public static PlanarMesh CurvedRowArc(double radiusM, double widthM, int rows, double degrees, int steps,
                                          double feedM, int feedCells)
    {
        var cells = new List<PlanarCell>();
        var bases = new List<PlanarBasis>();
        double r0 = radiusM - 0.5 * widthM;
        var radii = Enumerable.Range(0, rows + 1).Select(j => r0 + widthM * j / rows).ToArray();
        // the arc's centre at (0, radius): the arc starts at the origin heading +x and turns left
        var C = new EmPoint(0, radiusM);
        EmPoint P(double th, double r) => new(C.X + r * Math.Sin(th), C.Y - r * Math.Cos(th));
        double dth = degrees * Math.PI / 180 / steps;

        // feed 1: x from −feed to 0, rows across y
        var feed1 = new int[feedCells, rows];
        for (int i = 0; i < feedCells; i++)
            for (int j = 0; j < rows; j++)
            {
                double xa = -feedM + feedM * i / feedCells, xb = -feedM + feedM * (i + 1) / feedCells;
                double ya = C.Y - radii[j + 1], yb = C.Y - radii[j];
                feed1[i, j] = cells.Count;
                cells.Add(Element(PlanarElementKind.RotatedRectangle, [new(xa, ya), new(xb, ya), new(xb, yb), new(xa, yb)]));
            }

        // the arc's columns k = 0..steps−1: triangles in the first and last, trapezoids between
        var lo = new int[steps, rows]; var hi = new int[steps, rows];   // the cell touching the low cut / the high cut
        for (int k = 0; k < steps; k++)
            for (int j = 0; j < rows; j++)
            {
                double ta = k * dth, tb = (k + 1) * dth;
                var a0 = P(ta, radii[j]); var a1 = P(ta, radii[j + 1]); var b1 = P(tb, radii[j + 1]); var b0 = P(tb, radii[j]);
                if (k == 0 || k == steps - 1)
                {
                    // diagonal a0 → b1: the triangle on the low cut and the one on the high cut
                    lo[k, j] = cells.Count; cells.Add(Element(PlanarElementKind.Triangle, Tri(a0, a1, b1)));
                    hi[k, j] = cells.Count; cells.Add(Element(PlanarElementKind.Triangle, Tri(a0, b1, b0)));
                }
                else
                {
                    lo[k, j] = hi[k, j] = cells.Count;
                    // ring: cut a0→a1 at ta (outward), chord a1→b1, cut b1→b0, chord b0→a0 — clockwise for a left turn
                    cells.Add(Element(PlanarElementKind.CurvedRowTrapezoid, Tri4(a0, a1, b1, b0), C));
                }
            }

        // feed 2 leaves the arc's end tangentially
        double te = steps * dth;
        var dir = new EmPoint(Math.Cos(te), Math.Sin(te));
        var feed2 = new int[feedCells, rows];
        for (int i = 0; i < feedCells; i++)
            for (int j = 0; j < rows; j++)
            {
                double sa = feedM * i / feedCells, sb = feedM * (i + 1) / feedCells;
                var q0 = P(te, radii[j]); var q1 = P(te, radii[j + 1]);
                EmPoint Off(EmPoint q, double s) => new(q.X + s * dir.X, q.Y + s * dir.Y);
                feed2[i, j] = cells.Count;
                cells.Add(Element(PlanarElementKind.RotatedRectangle, Tri4(Off(q0, sa), Off(q1, sa), Off(q1, sb), Off(q0, sb))));
            }

        void Basis(int a, int b, EmPoint e0, EmPoint e1)
            => bases.Add(new PlanarBasis(0, Math.Min(a, b), Math.Max(a, b), PlanarBasisDirection.Edge) { EdgeStart = e0, EdgeEnd = e1 });

        for (int j = 0; j < rows; j++)
        {
            for (int i = 0; i + 1 < feedCells; i++)
            {
                double x = -feedM + feedM * (i + 1) / feedCells;
                Basis(feed1[i, j], feed1[i + 1, j], new(x, C.Y - radii[j + 1]), new(x, C.Y - radii[j]));
            }
            Basis(feed1[feedCells - 1, j], lo[0, j], P(0, radii[j]), P(0, radii[j + 1]));
            for (int k = 0; k < steps; k++)
            {
                double ta = k * dth, tb = (k + 1) * dth;
                if (lo[k, j] != hi[k, j]) Basis(lo[k, j], hi[k, j], P(ta, radii[j]), P(tb, radii[j + 1]));
                if (k + 1 < steps) Basis(hi[k, j], lo[k + 1, j], P(tb, radii[j]), P(tb, radii[j + 1]));
            }
            Basis(hi[steps - 1, j], feed2[0, j], P(te, radii[j]), P(te, radii[j + 1]));
            for (int i = 0; i + 1 < feedCells; i++)
            {
                double s = feedM * (i + 1) / feedCells;
                var q0 = P(te, radii[j]); var q1 = P(te, radii[j + 1]);
                Basis(feed2[i, j], feed2[i + 1, j], new(q0.X + s * dir.X, q0.Y + s * dir.Y), new(q1.X + s * dir.X, q1.Y + s * dir.Y));
            }
        }
        // transverse bases in the straight feeds and across the triangle layers' rows (current may cross rows there)
        for (int j = 0; j + 1 < rows; j++)
        {
            for (int i = 0; i < feedCells; i++)
            {
                // row j + 1 lies below row j: they share row j's bottom edge, at radius radii[j + 1]
                var r = cells[feed1[i, j]].Shape!.Ring;
                Basis(feed1[i, j], feed1[i, j + 1], r[0], r[1]);
                // feed 2's row j and row j + 1 share the line at radius radii[j + 1], swept along the feed
                double sa = feedM * i / feedCells, sb = feedM * (i + 1) / feedCells;
                var q1 = P(te, radii[j + 1]);
                Basis(feed2[i, j], feed2[i, j + 1], new(q1.X + sa * dir.X, q1.Y + sa * dir.Y), new(q1.X + sb * dir.X, q1.Y + sb * dir.Y));
            }
        }

        // order: the bases as generated (no grid, so the contract is generation order)
        return new PlanarMesh(cells, bases, ["Metal"], [], []);
    }

    private static EmPoint[] Tri(EmPoint a, EmPoint b, EmPoint c) => CcwM([a, b, c]);
    private static EmPoint[] Tri4(EmPoint a, EmPoint b, EmPoint c, EmPoint d) => CcwM([a, b, c, d]);

    private static EmPoint[] CcwM(EmPoint[] r)
    {
        double s = 0;
        for (int i = 0, j = r.Length - 1; i < r.Length; j = i++) s += r[j].X * r[i].Y - r[i].X * r[j].Y;
        if (s < 0) Array.Reverse(r);
        return r;
    }
}
