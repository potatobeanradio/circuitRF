// PCM-5 — the triangulator the conforming band uses for the small polygons it leaves between its rows and the grid
// (brief-pcm-0-overview.md D7: written in this repository, deterministic, exact orientation tests).
//
// It is PCM-2's scratch triangulator (tools/PcmBandSpike/Cdt.cs and Predicates.cs) moved into the engine, with the three
// rules PCM-2 found by failing (RESOLVED.md §PCM-2): a split point is PLACED on its segment, never located; vertices merge
// by a distance test across neighbouring rounding bins; and (in the mesher) every grid cell under a stack leaves the grid.
// One thing is new: a PROTECTED segment, which refinement never splits. A band face whose far side is a triangle of a
// curved row's end column must stay whole, because a triangle half has no strip form (a rectangle's face may be split,
// since PMS-4's strip of a rectangle is a rectangle).
//
// Units are whatever the caller uses; the band works in micrometres about the artwork's low corner, so the absolute
// tolerances below are PCM-2's to the digit.

using System.Numerics;

namespace CircuitRF.Engine.Mom;

/// <summary>A point in the band's own frame (micrometres about the artwork's low corner).</summary>
internal readonly record struct BandPt(double X, double Y)
{
    public static BandPt operator +(BandPt a, BandPt b) => new(a.X + b.X, a.Y + b.Y);
    public static BandPt operator -(BandPt a, BandPt b) => new(a.X - b.X, a.Y - b.Y);
    public static BandPt operator *(double s, BandPt a) => new(s * a.X, s * a.Y);
    public double Dot(BandPt o) => X * o.X + Y * o.Y;
    public double Cross(BandPt o) => X * o.Y - Y * o.X;
    public double Len => Math.Sqrt(X * X + Y * Y);
    public BandPt Unit => (1.0 / Len) * this;
    public BandPt Left => new(-Y, X);
}

/// <summary>
/// Exact orientation and in-circle tests: a floating-point fast path with a forward error bound, and an exact fallback on
/// <see cref="BigInteger"/> when the sign is not certain. The fallback scales every double to an integer at one common
/// binary exponent, so differences and products are exact.
/// </summary>
internal static class BandPredicates
{
    private const double Eps = 1.1102230246251565e-16;            // 2^-53
    private static readonly double OrientBound = (3.0 + 16.0 * Eps) * Eps;
    private static readonly double InCircleBound = (10.0 + 96.0 * Eps) * Eps;

    /// <summary>&gt; 0 when a, b, c turn counter-clockwise; 0 when collinear.</summary>
    public static double Orient(BandPt a, BandPt b, BandPt c)
    {
        double l = (b.X - a.X) * (c.Y - a.Y), r = (b.Y - a.Y) * (c.X - a.X);
        double det = l - r;
        double bound = OrientBound * (Math.Abs(l) + Math.Abs(r));
        if (det > bound || -det > bound) return det;
        var (ax, ay, bx, by, cx, cy) = (Big(a.X), Big(a.Y), Big(b.X), Big(b.Y), Big(c.X), Big(c.Y));
        var e = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
        return e.Sign;
    }

    /// <summary>&gt; 0 when d lies strictly inside the circle through a, b, c (a, b, c counter-clockwise).</summary>
    public static double InCircle(BandPt a, BandPt b, BandPt c, BandPt d)
    {
        double adx = a.X - d.X, ady = a.Y - d.Y, bdx = b.X - d.X, bdy = b.Y - d.Y, cdx = c.X - d.X, cdy = c.Y - d.Y;
        double bc = bdx * cdy - cdx * bdy, ca = cdx * ady - adx * cdy, ab = adx * bdy - bdx * ady;
        double al = adx * adx + ady * ady, bl = bdx * bdx + bdy * bdy, cl = cdx * cdx + cdy * cdy;
        double det = al * bc + bl * ca + cl * ab;
        double perm = (Math.Abs(bdx * cdy) + Math.Abs(cdx * bdy)) * al
                    + (Math.Abs(cdx * ady) + Math.Abs(adx * cdy)) * bl
                    + (Math.Abs(adx * bdy) + Math.Abs(bdx * ady)) * cl;
        if (det > InCircleBound * perm || -det > InCircleBound * perm) return det;
        var (Ax, Ay, Bx, By, Cx, Cy, Dx, Dy) = (Big(a.X), Big(a.Y), Big(b.X), Big(b.Y), Big(c.X), Big(c.Y), Big(d.X), Big(d.Y));
        BigInteger aX = Ax - Dx, aY = Ay - Dy, bX = Bx - Dx, bY = By - Dy, cX = Cx - Dx, cY = Cy - Dy;
        var e = (aX * aX + aY * aY) * (bX * cY - cX * bY)
              + (bX * bX + bY * bY) * (cX * aY - aX * cY)
              + (cX * cX + cY * cY) * (aX * bY - bX * aY);
        return e.Sign;
    }

    /// <summary>The double as an exact integer at the common exponent 2^1100.</summary>
    private static BigInteger Big(double v)
    {
        if (v == 0) return BigInteger.Zero;
        long bits = BitConverter.DoubleToInt64Bits(v);
        bool neg = bits < 0;
        int exp = (int)((bits >> 52) & 0x7FF);
        long man = bits & 0xFFFFFFFFFFFFFL;
        if (exp == 0) exp = 1; else man |= 1L << 52;
        int shift = exp - 1075 + 1100;                       // value = man · 2^(exp − 1075)
        var r = shift >= 0 ? new BigInteger(man) << shift : new BigInteger(man) >> -shift;
        return neg ? -r : r;
    }
}

/// <summary>
/// PCM-5b R-pcm5b-2 — uniform bins over axis-aligned boxes, the one spatial index the band's geometric queries read. An
/// item is registered in every bin its box overlaps; a query reads only the bins its own box (or ray, or ring) touches,
/// and reports each item once. Items are visited bin by bin in row-major order and, inside a bin, in the order they were
/// added, so a query's order depends on nothing but the calls made — no hash iteration (D7, R-msh-2).
/// </summary>
internal sealed class BandBins
{
    private readonly double _x0, _y0, _sx, _sy;
    private readonly int _nx, _ny;
    private readonly List<int>?[] _bins;
    private int[] _stamp = new int[64];
    private int _query;

    /// <summary>Items read across every query, the measure of a query's locality (R-pcm5b-3).</summary>
    public long Examined;

    /// <summary>Bins over [minX, maxX] × [minY, maxY], about <paramref name="expectedItems"/> of them, shaped to the box so
    /// a long thin region gets long thin rows of square-ish bins.</summary>
    public BandBins(double minX, double minY, double maxX, double maxY, int expectedItems)
    {
        double w = Math.Max(maxX - minX, 1e-9), h = Math.Max(maxY - minY, 1e-9);
        double n = Math.Clamp(expectedItems, 1, 1 << 20);
        double side = Math.Sqrt(w * h / n);
        _nx = (int)Math.Clamp(Math.Ceiling(w / side), 1, 4096);
        _ny = (int)Math.Clamp(Math.Ceiling(h / side), 1, 4096);
        _x0 = minX; _y0 = minY;
        _sx = w / _nx; _sy = h / _ny;
        _bins = new List<int>?[_nx * _ny];
    }

    public double BinWidth => _sx;
    public double BinHeight => _sy;

    public int Col(double x) => Math.Clamp((int)Math.Floor((x - _x0) / _sx), 0, _nx - 1);
    public int Row(double y) => Math.Clamp((int)Math.Floor((y - _y0) / _sy), 0, _ny - 1);

    public void Add(int id, double minX, double minY, double maxX, double maxY)
    {
        if (id >= _stamp.Length) Array.Resize(ref _stamp, Math.Max(2 * _stamp.Length, id + 1));
        int c0 = Col(minX), c1 = Col(maxX), r0 = Row(minY), r1 = Row(maxY);
        for (int r = r0; r <= r1; r++)
            for (int c = c0; c <= c1; c++)
                (_bins[r * _nx + c] ??= []).Add(id);
    }

    /// <summary>Every item whose box may overlap the query box, each once, appended to <paramref name="into"/>.</summary>
    public void Collect(double minX, double minY, double maxX, double maxY, List<int> into)
    {
        into.Clear();
        _query++;
        int c0 = Col(minX), c1 = Col(maxX), r0 = Row(minY), r1 = Row(maxY);
        for (int r = r0; r <= r1; r++)
            for (int c = c0; c <= c1; c++)
                Take(r * _nx + c, into);
    }

    /// <summary>Every item registered in row <paramref name="row"/> from column <paramref name="col"/> to the right end.</summary>
    public void CollectRowFrom(int row, int col, List<int> into)
    {
        into.Clear();
        _query++;
        for (int c = col; c < _nx; c++) Take(row * _nx + c, into);
    }

    /// <summary>The items of one ring of bins at Chebyshev distance <paramref name="k"/> from bin (col, row), each item
    /// once across the rings of one <see cref="BeginRings"/>.</summary>
    public void CollectRing(int col, int row, int k, List<int> into)
    {
        into.Clear();
        for (int r = row - k; r <= row + k; r++)
        {
            if (r < 0 || r >= _ny) continue;
            if (r == row - k || r == row + k)
            {
                for (int c = Math.Max(0, col - k); c <= Math.Min(_nx - 1, col + k); c++) Take(r * _nx + c, into);
            }
            else
            {
                if (col - k >= 0) Take(r * _nx + col - k, into);
                if (col + k < _nx && k > 0) Take(r * _nx + col + k, into);
            }
        }
    }

    /// <summary>Starts a ring walk (or a ray walk): items are reported once across all of its rings.</summary>
    public void BeginRings() => _query++;

    /// <summary>True when the square of rings 0 … k about (col, row) already covers every bin.</summary>
    public bool CoversAll(int col, int row, int k) => col - k <= 0 && row - k <= 0 && col + k >= _nx - 1 && row + k >= _ny - 1;

    /// <summary>A lower bound on the distance from p to any bin outside the square of rings 0 … k about p's own bin.</summary>
    public double OutsideDistance(BandPt p, int k)
    {
        int col = Col(p.X), row = Row(p.Y);
        double d = double.PositiveInfinity;
        if (col - k > 0) d = Math.Min(d, p.X - (_x0 + (col - k) * _sx));
        if (col + k < _nx - 1) d = Math.Min(d, _x0 + (col + k + 1) * _sx - p.X);
        if (row - k > 0) d = Math.Min(d, p.Y - (_y0 + (row - k) * _sy));
        if (row + k < _ny - 1) d = Math.Min(d, _y0 + (row + k + 1) * _sy - p.Y);
        return Math.Max(0, d);
    }

    /// <summary>
    /// Walks the bins a ray from <paramref name="from"/> along <paramref name="dir"/> passes through, in order, handing each
    /// bin's new items to <paramref name="visit"/> with the ray parameter at which the ray leaves that bin; the walk stops
    /// when <paramref name="visit"/> returns false or the ray leaves the bins.
    /// </summary>
    public void WalkRay(BandPt from, BandPt dir, List<int> scratch, Func<List<int>, double, bool> visit)
    {
        _query++;
        int c = Col(from.X), r = Row(from.Y);
        int stepC = dir.X > 0 ? 1 : dir.X < 0 ? -1 : 0, stepR = dir.Y > 0 ? 1 : dir.Y < 0 ? -1 : 0;
        double nextX = stepC > 0 ? _x0 + (c + 1) * _sx : _x0 + c * _sx;
        double nextY = stepR > 0 ? _y0 + (r + 1) * _sy : _y0 + r * _sy;
        double tMaxX = stepC != 0 ? (nextX - from.X) / dir.X : double.PositiveInfinity;
        double tMaxY = stepR != 0 ? (nextY - from.Y) / dir.Y : double.PositiveInfinity;
        double tDx = stepC != 0 ? _sx / Math.Abs(dir.X) : double.PositiveInfinity;
        double tDy = stepR != 0 ? _sy / Math.Abs(dir.Y) : double.PositiveInfinity;
        while (true)
        {
            scratch.Clear();
            Take(r * _nx + c, scratch);
            double exit = Math.Min(tMaxX, tMaxY);
            if (!visit(scratch, exit)) return;
            if (tMaxX < tMaxY) { c += stepC; tMaxX += tDx; }
            else { r += stepR; tMaxY += tDy; }
            if (c < 0 || c >= _nx || r < 0 || r >= _ny || double.IsInfinity(exit)) return;
        }
    }

    private void Take(int bin, List<int> into)
    {
        var list = _bins[bin];
        if (list is null) return;
        foreach (int id in list)
        {
            Examined++;
            if (_stamp[id] == _query) continue;
            _stamp[id] = _query;
            into.Add(id);
        }
    }
}

/// <summary>
/// A constrained Delaunay triangulation with quality refinement. Incremental insertion (the cavity of triangles whose
/// circumcircle holds the new point, never crossing a constrained edge), constraint recovery by splitting a missing
/// segment at its midpoint, then refinement: an encroached subsegment is split, and a triangle that is too skinny or too
/// large gets its circumcentre unless that point would encroach a subsegment, in which case the subsegment is split
/// instead. A subsegment next to an input vertex is split on a power-of-two shell around that vertex, so two segments
/// meeting at a small input angle do not chase each other forever. A PROTECTED segment is never split: a triangle whose
/// circumcentre would encroach one is left as it is and counted in <see cref="Unfixable"/>.
///
/// <para><b>PCM-5b — refinement is incremental and every query is local</b> (R-pcm5b-1, R-pcm5b-2). A queue holds the
/// encroached subsegments and a priority queue the bad triangles; an insertion re-examines only the triangles it creates
/// and the subsegments on their edges. The encroachment test of a candidate circumcentre reads the subsegments of one bin
/// of a <see cref="BandBins"/> index, and a circumcentre's point location walks from the triangle that asked for it. The
/// counters <see cref="TrianglesExamined"/> and <see cref="ConstraintsExamined"/> measure the work (R-pcm5b-3).</para>
///
/// <para>Deterministic: no hash ordering on any path that decides geometry; ties broken by index.</para>
/// </summary>
internal sealed class BandTriangulation
{
    public readonly List<BandPt> V = [];
    private readonly List<bool> _input = [];
    private readonly List<int> _t = [];      // 3 per triangle, CCW
    private readonly List<int> _n = [];      // neighbour across the edge opposite vertex i
    private readonly List<bool> _dead = [];
    private readonly List<int> _vtri = [];   // vertex → some live triangle holding it
    private readonly HashSet<long> _con = [];          // membership only
    private readonly HashSet<long> _protected = [];    // membership only
    private readonly Dictionary<(long, long), int> _vertexIndex = [];
    private int _last;
    private readonly double _snap;
    private readonly RunControl? _control;
    private readonly double _minX, _minY, _maxX, _maxY;

    // the subsegment index refinement reads: built when refinement starts, kept current by every split after that
    private BandBins? _segBins;
    private readonly List<(int A, int B)> _segs = [];
    private readonly List<int> _scratch = [];
    private readonly List<int> _made = [];

    public int Splits, Circumcentres, Unfixable;

    /// <summary>R-pcm5b-9 — why a bad triangle was left: its circumcentre would encroach only a protected face; every
    /// subsegment it would encroach is at the length floor; the circumcentre falls outside the domain; and how many
    /// skinny triangles the length floor declined outright.</summary>
    public int LeftProtected, LeftShort, LeftOutside, DeclinedByFloor;

    /// <summary>R-pcm5b-9 — the finished triangulation's triangles under the quality angle, by what forces them: a
    /// protected face (the circumcentre lies in a curved-row cut's diametral circle, and the cut may not be split), a
    /// small INPUT angle (the smallest angle sits at a drawn vertex between two constraints), the length FLOOR (its shortest
    /// edge is under the floor, so refinement declined it), or none of these.</summary>
    public int SliversAtProtectedFace, SliversAtInputAngle, SliversAtFloor, SliversOther;

    /// <summary>R-pcm5b-3 — triangles visited by point location, cavity search, edge walks and quality checks.</summary>
    public long TrianglesExamined;

    /// <summary>R-pcm5b-3 — subsegments read by the encroachment tests of candidate circumcentres.</summary>
    public long ConstraintsExamined => _segBins?.Examined ?? 0;

    /// <summary>R-pcm5b-3 — how many candidate circumcentres were tested for encroachment.</summary>
    public long EncroachmentTests;

    /// <summary>R-pcm5b-3 — points refinement inserted (split points and circumcentres).</summary>
    public int RefinementInsertions;

    public BandTriangulation(double minX, double minY, double maxX, double maxY, double snap, RunControl? control = null)
    {
        _snap = snap;
        _control = control;
        (_minX, _minY, _maxX, _maxY) = (minX, minY, maxX, maxY);
        double cx = 0.5 * (minX + maxX), cy = 0.5 * (minY + maxY);
        double r = Math.Max(maxX - minX, maxY - minY) * 50 + 1;
        AddVertex(new BandPt(cx - 2 * r, cy - r), false);
        AddVertex(new BandPt(cx + 2 * r, cy - r), false);
        AddVertex(new BandPt(cx, cy + 2 * r), false);
        NewTri(0, 1, 2, -1, -1, -1);
    }

    public static bool IsSuper(int v) => v < 3;

    private int AddVertex(BandPt p, bool input)
    {
        V.Add(p); _input.Add(input); _vtri.Add(-1);
        return V.Count - 1;
    }

    private (long, long) Key(BandPt p) => ((long)Math.Round(p.X / _snap), (long)Math.Round(p.Y / _snap));

    private int NewTri(int a, int b, int c, int na, int nb, int nc)
    {
        int t = _dead.Count;
        _t.Add(a); _t.Add(b); _t.Add(c);
        _n.Add(na); _n.Add(nb); _n.Add(nc);
        _dead.Add(false);
        _vtri[a] = t; _vtri[b] = t; _vtri[c] = t;
        return t;
    }

    public static long EdgeKey(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;

    public IEnumerable<(int A, int B, int C)> LiveTriangles()
    {
        for (int t = 0; t < _dead.Count; t++)
            if (!_dead[t]) yield return (_t[3 * t], _t[3 * t + 1], _t[3 * t + 2]);
    }

    // ── constraints ───────────────────────────────────────────────────────────────────────────────────
    private void AddConstraint(int a, int b)
    {
        if (!_con.Add(EdgeKey(a, b))) return;
        if (_segBins is not null) IndexSegment(a, b);
    }

    private void IndexSegment(int a, int b)
    {
        int id = _segs.Count;
        _segs.Add((a, b));
        BandPt pa = V[a], pb = V[b], m = 0.5 * (pa + pb);
        double r = 0.5 * (pb - pa).Len;
        _segBins!.Add(id, m.X - r, m.Y - r, m.X + r, m.Y + r);
    }

    // ── point location ────────────────────────────────────────────────────────────────────────────────
    private (int T, int OnEdge) Locate(BandPt p)
    {
        int t = _last < _dead.Count && !_dead[_last] ? _last : FirstLive();
        int steps = 0, rot = 0;
        while (true)
        {
            if (++steps > 4 * _dead.Count + 100) throw new InvalidOperationException("point location did not terminate");
            TrianglesExamined++;
            int moved = -1;
            int zeroEdge = -1, zeros = 0;
            for (int k = 0; k < 3; k++)
            {
                int i = (k + rot) % 3;
                BandPt a = V[_t[3 * t + (i + 1) % 3]], b = V[_t[3 * t + (i + 2) % 3]];
                double o = BandPredicates.Orient(a, b, p);
                if (o < 0) { moved = i; break; }
                if (o == 0) { zeroEdge = i; zeros++; }
            }
            rot = (rot + 1) % 3;
            if (moved < 0) { _last = t; return (t, zeros == 1 ? zeroEdge : zeros > 1 ? -2 : -1); }
            int nt = _n[3 * t + moved];
            if (nt < 0) return (-1, -1);
            t = nt;
        }
    }

    private int FirstLive()
    {
        for (int t = _dead.Count - 1; t >= 0; t--) if (!_dead[t]) return t;
        throw new InvalidOperationException("no live triangle");
    }

    // ── insertion ─────────────────────────────────────────────────────────────────────────────────────
    /// <summary>Insert p (or return the vertex already at it). Splitting a constrained edge is allowed only when
    /// <paramref name="splitting"/> names it. The triangles the insertion creates are left in <c>_made</c>.</summary>
    public int Insert(BandPt p, bool input = false, long splitting = -1)
    {
        _made.Clear();
        var key = Key(p);
        // any vertex within the snap distance is this one, whichever rounding bin it fell in
        for (long dx = -1; dx <= 1; dx++)
            for (long dy = -1; dy <= 1; dy++)
                if (_vertexIndex.TryGetValue((key.Item1 + dx, key.Item2 + dy), out int existing) && (V[existing] - p).Len <= _snap)
                {
                    if (input) _input[existing] = true;
                    return existing;
                }
        int t0, onEdge;
        if (splitting >= 0)
        {
            // A split point lies ON its segment by construction; interpolation can leave it 1e-14 off the line, so it
            // is never located, it is placed on the edge.
            int sa = (int)(splitting >> 32), sb = (int)(splitting & 0xFFFFFFFF);
            t0 = TrianglesOn(sa, sb).First();
            int third = _t[3 * t0] != sa && _t[3 * t0] != sb ? 0 : _t[3 * t0 + 1] != sa && _t[3 * t0 + 1] != sb ? 1 : 2;
            onEdge = third;
        }
        else
        {
            (t0, onEdge) = Locate(p);
            if (t0 < 0) throw new InvalidOperationException("point outside the super triangle");
            if (onEdge == -2) throw new InvalidOperationException("point on a vertex but not snapped");
        }

        int pv = AddVertex(p, input);
        _vertexIndex[key] = pv;

        var inCavity = new HashSet<int> { t0 };
        var order = new List<int> { t0 };
        var boundary = new List<(int A, int B, int Out)>();
        if (onEdge >= 0)
        {
            int a = _t[3 * t0 + (onEdge + 1) % 3], b = _t[3 * t0 + (onEdge + 2) % 3];
            long ek = EdgeKey(a, b);
            if (_con.Contains(ek) && ek != splitting)
                throw new InvalidOperationException(
                    $"point ({p.X:F6}, {p.Y:F6}) µm lies on the edge ({V[a].X:F6}, {V[a].Y:F6})–({V[b].X:F6}, {V[b].Y:F6}), which it does not split");
            int nb = _n[3 * t0 + onEdge];
            if (nb >= 0 && inCavity.Add(nb)) order.Add(nb);
            if (_con.Remove(ek)) { AddConstraint(a, pv); AddConstraint(pv, b); }
        }
        for (int qi = 0; qi < order.Count; qi++)
        {
            int t = order[qi];
            for (int i = 0; i < 3; i++)
            {
                int a = _t[3 * t + (i + 1) % 3], b = _t[3 * t + (i + 2) % 3];
                int nb = _n[3 * t + i];
                if (nb >= 0 && inCavity.Contains(nb)) continue;
                bool blocked = nb < 0 || _con.Contains(EdgeKey(a, b));
                if (!blocked)
                {
                    TrianglesExamined++;
                    int x = _t[3 * nb], y = _t[3 * nb + 1], z = _t[3 * nb + 2];
                    if (BandPredicates.InCircle(V[x], V[y], V[z], p) > 0)
                    {
                        inCavity.Add(nb); order.Add(nb);
                        continue;
                    }
                }
                boundary.Add((a, b, nb));
            }
        }

        foreach (int t in order) _dead[t] = true;
        var byFirst = new Dictionary<int, int>();   // lookups only
        foreach (var (a, b, outT) in boundary)
        {
            if (BandPredicates.Orient(V[a], V[b], p) <= 0)
                throw new InvalidOperationException("cavity is not star-shaped from the new point");
            int nt = NewTri(a, b, pv, -1, -1, outT);
            _made.Add(nt);
            byFirst[a] = nt;
            if (outT >= 0)
                for (int j = 0; j < 3; j++)
                {
                    int u = _t[3 * outT + (j + 1) % 3], w = _t[3 * outT + (j + 2) % 3];
                    if (u == b && w == a) { _n[3 * outT + j] = nt; break; }
                }
        }
        foreach (int nt in _made)
        {
            int b = _t[3 * nt + 1];
            int next = byFirst[b];
            _n[3 * nt] = next;          // edge (b, p)
            _n[3 * next + 1] = nt;      // edge (p, b) of the triangle that starts at b
        }
        _last = _made[0];
        return pv;
    }

    private bool EdgeExists(int a, int b) => TrianglesOn(a, b).Any();

    private int FindTriWith(int v)
    {
        for (int t = 0; t < _dead.Count; t++)
            if (!_dead[t] && (_t[3 * t] == v || _t[3 * t + 1] == v || _t[3 * t + 2] == v)) { _vtri[v] = t; return t; }
        throw new InvalidOperationException("vertex in no triangle");
    }

    /// <summary>Marks an existing constrained edge a–b protected, so refinement never splits it. False when a–b is not an
    /// edge (its recovery split it).</summary>
    public bool Protect(int a, int b)
    {
        if (a == b || !EdgeExists(a, b)) return false;
        _protected.Add(EdgeKey(a, b));
        return true;
    }

    /// <summary>Insert the segment a–b as a constraint, splitting at midpoints until each piece is an edge. A protected
    /// segment must already be an edge once its end points are in; it is never split.</summary>
    public void InsertSegment(int a, int b, bool isProtected = false, int depth = 0)
    {
        if (a == b) return;
        if (EdgeExists(a, b))
        {
            AddConstraint(a, b);
            if (isProtected) _protected.Add(EdgeKey(a, b));
            return;
        }
        if (isProtected)
            throw new InvalidOperationException("a protected band face is not an edge of the triangulation");
        if (depth > 60)
        {
            BandPt pa = V[a], pb = V[b];
            throw new InvalidOperationException(
                $"segment recovery did not converge: ({pa.X:R},{pa.Y:R})–({pb.X:R},{pb.Y:R})");
        }
        BandPt m = 0.5 * (V[a] + V[b]);
        int mv = Insert(m);
        InsertSegment(a, mv, false, depth + 1);
        InsertSegment(mv, b, false, depth + 1);
    }

    // ── refinement ────────────────────────────────────────────────────────────────────────────────────
    /// <summary>
    /// Refines to the quality and size asked. <paramref name="minLen"/> is the length floor AT a point: a subsegment no
    /// longer than twice the floor at its midpoint is not split, and a skinny triangle whose shortest edge is under the
    /// floor at its centroid is left alone unless it is also too large.
    /// </summary>
    public void Refine(Func<BandPt, bool> inDomain, Func<BandPt, double> maxCircumradius, double minAngleDeg,
                       Func<BandPt, double> minLen, int maxInsertions)
    {
        double sinMin = Math.Sin(minAngleDeg * Math.PI / 180);

        // the subsegment index, over the triangulated region's own box
        var keys = new List<long>(_con);
        keys.Sort();
        _segBins = new BandBins(_minX, _minY, _maxX, _maxY, Math.Max(16, keys.Count));
        foreach (long k in keys) IndexSegment((int)(k >> 32), (int)(k & 0xFFFFFFFF));

        // encroached subsegments first (FIFO), then bad triangles, worst first, ties by triangle index
        var segQueue = new Queue<long>();
        var bad = new PriorityQueue<int, (double Score, int T)>(Comparer<(double Score, int T)>.Create(
            (x, y) => y.Score.CompareTo(x.Score) is var c && c != 0 ? c : x.T.CompareTo(y.T)));

        void ExamineTriangle(int t)
        {
            TrianglesExamined++;
            int a = _t[3 * t], b = _t[3 * t + 1], c = _t[3 * t + 2];
            if (a < 3 || b < 3 || c < 3) return;
            BandPt pa = V[a], pb = V[b], pc = V[c];
            BandPt cen = (1.0 / 3) * (pa + pb + pc);
            if (!inDomain(cen)) return;
            var (_, r) = Circumcircle(pa, pb, pc);
            double shortest = Math.Min((pa - pb).Len, Math.Min((pb - pc).Len, (pc - pa).Len));
            bool skinny = shortest / (2 * r) < sinMin;        // sin(min angle) = shortest / (2R)
            double cap = maxCircumradius(cen);
            bool large = r > cap;
            if (!skinny && !large) return;
            // the floor stops a cascade of ever-shorter splits between two segments meeting at a small input angle, which
            // is made of points refinement inserted; a short edge between two INPUT vertices (a fine grid face, a short
            // outline piece) is a drawn feature, and the triangle on it is refined like any other
            if (shortest < minLen(cen) && !large && !ShortestJoinsInputs(a, b, c, pa, pb, pc)) { DeclinedByFloor++; return; }
            bad.Enqueue(t, (large ? 2 + r / cap : sinMin - shortest / (2 * r), t));
        }

        void ExamineEdges(int t)
        {
            for (int i = 0; i < 3; i++)
            {
                int a = _t[3 * t + (i + 1) % 3], b = _t[3 * t + (i + 2) % 3];
                long k = EdgeKey(a, b);
                if (_con.Contains(k) && !_protected.Contains(k)) segQueue.Enqueue(k);
            }
        }

        bool SplittableEncroached(long k)
        {
            if (!_con.Contains(k) || _protected.Contains(k)) return false;
            int a = (int)(k >> 32), b = (int)(k & 0xFFFFFFFF);
            return (V[a] - V[b]).Len > 2 * minLen(0.5 * (V[a] + V[b])) && Encroached(a, b, inDomain);
        }

        void AfterInsertion()
        {
            // the triangles the insertion made, copied: examining them must not see a later insertion's list
            var made = _made.ToArray();
            foreach (int nt in made) if (!_dead[nt]) { ExamineEdges(nt); ExamineTriangle(nt); }
        }

        foreach (long k in keys) segQueue.Enqueue(k);
        for (int t = 0; t < _dead.Count; t++) if (!_dead[t]) ExamineTriangle(t);

        int inserted = 0, sinceCheck = 0;
        while (inserted < maxInsertions)
        {
            if (++sinceCheck >= 256) { _control?.ThrowIfCancellationRequested(); sinceCheck = 0; }
            // 1. encroached subsegments
            if (segQueue.Count > 0)
            {
                long k = segQueue.Dequeue();
                if (!SplittableEncroached(k)) continue;
                SplitSegment((int)(k >> 32), (int)(k & 0xFFFFFFFF));
                inserted++;
                AfterInsertion();
                continue;
            }

            // 2. the worst bad triangle
            if (!bad.TryDequeue(out int tb, out _)) return;
            if (_dead[tb]) continue;
            BandPt qa = V[_t[3 * tb]], qb = V[_t[3 * tb + 1]], qc = V[_t[3 * tb + 2]];
            var (cc, _) = Circumcircle(qa, qb, qc);
            EncroachedBy(cc, _scratch);
            if (_scratch.Count > 0)
            {
                bool anyUnprotected = false, split = false;
                foreach (int id in _scratch.ToArray())
                {
                    var (a, b) = _segs[id];
                    long k = EdgeKey(a, b);
                    if (_protected.Contains(k)) continue;
                    anyUnprotected = true;
                    if (_con.Contains(k) && (V[a] - V[b]).Len > 2 * minLen(0.5 * (V[a] + V[b])))
                    {
                        SplitSegment(a, b); inserted++; split = true;
                        AfterInsertion();
                    }
                }
                // only a protected face in the way, or nothing long enough to split: leave this triangle as it is
                if (!anyUnprotected) { Unfixable++; LeftProtected++; continue; }
                if (!split) { Unfixable++; LeftShort++; continue; }
                // the triangle may have survived the splits; if so it is asked again later
                if (!_dead[tb]) ExamineTriangle(tb);
                continue;
            }
            if (!inDomain(cc)) { Unfixable++; LeftOutside++; continue; }
            _last = tb;
            var (lt, _) = Locate(cc);
            if (lt < 0) { Unfixable++; continue; }
            int before = V.Count;
            Insert(cc);
            if (V.Count == before) { Unfixable++; continue; }   // snapped onto a vertex already there
            Circumcentres++; inserted++;
            AfterInsertion();
        }
    }

    /// <summary>R-pcm5b-9 — classifies every triangle of the domain under <paramref name="minAngleDeg"/> (see
    /// <see cref="SliversAtProtectedFace"/>).</summary>
    public void ClassifySlivers(Func<BandPt, bool> inDomain, double minAngleDeg, Func<BandPt, double> minLen)
    {
        double sinMin = Math.Sin(minAngleDeg * Math.PI / 180);
        var prot = new List<(BandPt A, BandPt B)>();
        var keys = new List<long>(_protected);
        keys.Sort();
        foreach (long k in keys) prot.Add((V[(int)(k >> 32)], V[(int)(k & 0xFFFFFFFF)]));
        for (int t = 0; t < _dead.Count; t++)
        {
            if (_dead[t]) continue;
            int a = _t[3 * t], b = _t[3 * t + 1], c = _t[3 * t + 2];
            if (a < 3 || b < 3 || c < 3) continue;
            BandPt pa = V[a], pb = V[b], pc = V[c];
            if (!inDomain((1.0 / 3) * (pa + pb + pc))) continue;
            var (cc, r) = Circumcircle(pa, pb, pc);
            double ab = (pa - pb).Len, bc = (pb - pc).Len, ca = (pc - pa).Len;
            if (Math.Min(ab, Math.Min(bc, ca)) / (2 * r) >= sinMin) continue;
            bool byProtected = false;
            foreach (var (u, w) in prot)
            {
                BandPt mid = 0.5 * (u + w), d = cc - mid;
                if (d.Dot(d) < 0.25 * (w - u).Dot(w - u)) { byProtected = true; break; }
            }
            if (byProtected) { SliversAtProtectedFace++; continue; }
            // the smallest angle is opposite the shortest edge
            int v = ab <= bc && ab <= ca ? c : bc <= ca ? a : b;
            int o1 = v == a ? b : a, o2 = v == c ? b : c;
            if (_input[v] && _con.Contains(EdgeKey(v, o1)) && _con.Contains(EdgeKey(v, o2))) SliversAtInputAngle++;
            else if (Math.Min(ab, Math.Min(bc, ca)) < minLen((1.0 / 3) * (pa + pb + pc))) SliversAtFloor++;
            else SliversOther++;
        }
    }

    private bool ShortestJoinsInputs(int a, int b, int c, BandPt pa, BandPt pb, BandPt pc)
    {
        double ab = (pa - pb).Len, bc = (pb - pc).Len, ca = (pc - pa).Len;
        var (u, w) = ab <= bc && ab <= ca ? (a, b) : bc <= ca ? (b, c) : (c, a);
        return _input[u] && _input[w];
    }

    private bool Encroached(int a, int b, Func<BandPt, bool> inDomain)
    {
        BandPt pa = V[a], pb = V[b];
        foreach (int t in TrianglesOn(a, b))
        {
            int c = _t[3 * t] != a && _t[3 * t] != b ? _t[3 * t] : _t[3 * t + 1] != a && _t[3 * t + 1] != b ? _t[3 * t + 1] : _t[3 * t + 2];
            if (c < 3) continue;
            BandPt pc = V[c];
            if (!inDomain((1.0 / 3) * (pa + pb + pc))) continue;
            if ((pa - pc).Dot(pb - pc) < 0) return true;
        }
        return false;
    }

    private IEnumerable<int> TrianglesOn(int a, int b)
    {
        int t = _vtri[a];
        if (t < 0 || _dead[t] || IndexOfOrMinus(t, a) < 0) t = FindTriWith(a);
        // walk the triangles around a, both ways from t, through the neighbours that share a
        int start = t, u = t;
        do
        {
            TrianglesExamined++;
            if (IndexOfOrMinus(u, b) >= 0) yield return u;
            int ia = IndexOfOrMinus(u, a);
            int next = _n[3 * u + (ia + 1) % 3];      // across the edge (a, the vertex after a) … see below
            u = next;
        } while (u >= 0 && u != start && !_dead[u]);
        if (u == start) yield break;
        // the fan around a is open (a is on the super triangle's hull); walk the other way from t
        u = _n[3 * start + (IndexOfOrMinus(start, a) + 2) % 3];
        while (u >= 0 && !_dead[u])
        {
            TrianglesExamined++;
            if (IndexOfOrMinus(u, b) >= 0) yield return u;
            int ia = IndexOfOrMinus(u, a);
            u = _n[3 * u + (ia + 2) % 3];
        }
    }

    private int IndexOfOrMinus(int t, int v) => _t[3 * t] == v ? 0 : _t[3 * t + 1] == v ? 1 : _t[3 * t + 2] == v ? 2 : -1;

    private void SplitSegment(int a, int b)
    {
        BandPt pa = V[a], pb = V[b];
        double len = (pb - pa).Len;
        double s = 0.5;
        // power-of-two shell around an input endpoint
        if (_input[a] != _input[b])
        {
            double d = Math.Pow(2, Math.Round(Math.Log2(0.5 * len)));
            double frac = d / len;
            if (frac > 0.2 && frac < 0.8) s = _input[a] ? frac : 1 - frac;
        }
        BandPt m = pa + s * (pb - pa);
        // an axis-parallel segment keeps its constant coordinate exactly
        if (pa.X == pb.X) m = new BandPt(pa.X, m.Y);
        if (pa.Y == pb.Y) m = new BandPt(m.X, pa.Y);
        Insert(m, false, EdgeKey(a, b));
        Splits++;
    }

    /// <summary>The live subsegments whose diametral circle holds p strictly inside, read from p's own bin.</summary>
    private void EncroachedBy(BandPt p, List<int> hit)
    {
        EncroachmentTests++;
        _segBins!.Collect(p.X, p.Y, p.X, p.Y, hit);
        int w = 0;
        for (int i = 0; i < hit.Count; i++)
        {
            int id = hit[i];
            var (a, b) = _segs[id];
            if (!_con.Contains(EdgeKey(a, b))) continue;
            BandPt pa = V[a], pb = V[b];
            BandPt mid = 0.5 * (pa + pb);
            double r2 = 0.25 * (pb - pa).Dot(pb - pa);
            BandPt d = p - mid;
            if (d.Dot(d) < r2 * (1 - 1e-12)) hit[w++] = id;
        }
        hit.RemoveRange(w, hit.Count - w);
    }

    public static (BandPt C, double R) Circumcircle(BandPt a, BandPt b, BandPt c)
    {
        double bx = b.X - a.X, by = b.Y - a.Y, cx = c.X - a.X, cy = c.Y - a.Y;
        double d = 2 * (bx * cy - by * cx);
        double b2 = bx * bx + by * by, c2 = cx * cx + cy * cy;
        double ux = (cy * b2 - by * c2) / d, uy = (bx * c2 - cx * b2) / d;
        return (new BandPt(a.X + ux, a.Y + uy), Math.Sqrt(ux * ux + uy * uy));
    }
}
