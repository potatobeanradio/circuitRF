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
/// A constrained Delaunay triangulation with quality refinement. Incremental insertion (the cavity of triangles whose
/// circumcircle holds the new point, never crossing a constrained edge), constraint recovery by splitting a missing
/// segment at its midpoint, then refinement: an encroached subsegment is split, and a triangle that is too skinny or too
/// large gets its circumcentre unless that point would encroach a subsegment, in which case the subsegment is split
/// instead. A subsegment next to an input vertex is split on a power-of-two shell around that vertex, so two segments
/// meeting at a small input angle do not chase each other forever. A PROTECTED segment is never split: a triangle whose
/// circumcentre would encroach one is left as it is and counted in <see cref="Unfixable"/>.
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
    private readonly HashSet<long> _con = [];
    private readonly HashSet<long> _protected = [];
    private readonly Dictionary<(long, long), int> _vertexIndex = [];
    private int _last;
    private readonly double _snap;
    private readonly RunControl? _control;

    public int Splits, Circumcentres, Unfixable;

    public BandTriangulation(double minX, double minY, double maxX, double maxY, double snap, RunControl? control = null)
    {
        _snap = snap;
        _control = control;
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

    private List<(int A, int B)> Constrained()
    {
        var keys = new List<long>(_con);
        keys.Sort();
        var r = new List<(int, int)>(keys.Count);
        foreach (var k in keys) r.Add(((int)(k >> 32), (int)(k & 0xFFFFFFFF)));
        return r;
    }

    // ── point location ────────────────────────────────────────────────────────────────────────────────
    private (int T, int OnEdge) Locate(BandPt p)
    {
        int t = _last < _dead.Count && !_dead[_last] ? _last : FirstLive();
        int steps = 0, rot = 0;
        while (true)
        {
            if (++steps > 4 * _dead.Count + 100) throw new InvalidOperationException("point location did not terminate");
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
    /// <paramref name="splitting"/> names it.</summary>
    public int Insert(BandPt p, bool input = false, long splitting = -1)
    {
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
                throw new InvalidOperationException("a point landed on a constrained edge it was not splitting");
            int nb = _n[3 * t0 + onEdge];
            if (nb >= 0 && inCavity.Add(nb)) order.Add(nb);
            if (_con.Remove(ek)) { _con.Add(EdgeKey(a, pv)); _con.Add(EdgeKey(pv, b)); }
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
        var byFirst = new Dictionary<int, int>();
        var made = new List<int>();
        foreach (var (a, b, outT) in boundary)
        {
            if (BandPredicates.Orient(V[a], V[b], p) <= 0)
                throw new InvalidOperationException("cavity is not star-shaped from the new point");
            int nt = NewTri(a, b, pv, -1, -1, outT);
            made.Add(nt);
            byFirst[a] = nt;
            if (outT >= 0)
                for (int j = 0; j < 3; j++)
                {
                    int u = _t[3 * outT + (j + 1) % 3], w = _t[3 * outT + (j + 2) % 3];
                    if (u == b && w == a) { _n[3 * outT + j] = nt; break; }
                }
        }
        foreach (int nt in made)
        {
            int b = _t[3 * nt + 1];
            int next = byFirst[b];
            _n[3 * nt] = next;          // edge (b, p)
            _n[3 * next + 1] = nt;      // edge (p, b) of the triangle that starts at b
        }
        _last = made[0];
        return pv;
    }

    private bool EdgeExists(int a, int b) => TrianglesOn(a, b).Any();

    private int FindTriWith(int v)
    {
        for (int t = 0; t < _dead.Count; t++)
            if (!_dead[t] && (_t[3 * t] == v || _t[3 * t + 1] == v || _t[3 * t + 2] == v)) { _vtri[v] = t; return t; }
        throw new InvalidOperationException("vertex in no triangle");
    }

    /// <summary>Insert the segment a–b as a constraint, splitting at midpoints until each piece is an edge. A protected
    /// segment must already be an edge once its end points are in; it is never split.</summary>
    public void InsertSegment(int a, int b, bool isProtected = false, int depth = 0)
    {
        if (a == b) return;
        if (EdgeExists(a, b))
        {
            _con.Add(EdgeKey(a, b));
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
    public void Refine(Func<BandPt, bool> inDomain, Func<BandPt, double> maxCircumradius, double minAngleDeg, double minLen,
                       int maxInsertions)
    {
        double sinMin = Math.Sin(minAngleDeg * Math.PI / 180);
        int inserted = 0;
        while (inserted < maxInsertions)
        {
            _control?.ThrowIfCancellationRequested();
            // 1. encroached subsegments
            var cons = Constrained();
            var enc = new List<(int A, int B)>();
            foreach (var (a, b) in cons)
                if (!_protected.Contains(EdgeKey(a, b)) && Encroached(a, b, inDomain) && (V[a] - V[b]).Len > 2 * minLen)
                    enc.Add((a, b));
            if (enc.Count > 0)
            {
                foreach (var (a, b) in enc)
                    if (_con.Contains(EdgeKey(a, b))) { SplitSegment(a, b); inserted++; }
                continue;
            }

            // 2. bad triangles
            var bad = new List<(int T, double Score)>();
            for (int t = 0; t < _dead.Count; t++)
            {
                if (_dead[t]) continue;
                int a = _t[3 * t], b = _t[3 * t + 1], c = _t[3 * t + 2];
                if (a < 3 || b < 3 || c < 3) continue;
                BandPt pa = V[a], pb = V[b], pc = V[c];
                BandPt cen = (1.0 / 3) * (pa + pb + pc);
                if (!inDomain(cen)) continue;
                var (_, r) = Circumcircle(pa, pb, pc);
                double shortest = Math.Min((pa - pb).Len, Math.Min((pb - pc).Len, (pc - pa).Len));
                bool skinny = shortest / (2 * r) < sinMin;        // sin(min angle) = shortest / (2R)
                double cap = maxCircumradius(cen);
                bool large = r > cap;
                if (!skinny && !large) continue;
                if (shortest < minLen && !large) continue;
                bad.Add((t, large ? 2 + r / cap : sinMin - shortest / (2 * r)));
            }
            if (bad.Count == 0) return;
            bad.Sort((x, y) => y.Score.CompareTo(x.Score) != 0 ? y.Score.CompareTo(x.Score) : x.T.CompareTo(y.T));
            bool progress = false;
            foreach (var (t, _) in bad)
            {
                if (_dead[t]) continue;
                BandPt pa = V[_t[3 * t]], pb = V[_t[3 * t + 1]], pc = V[_t[3 * t + 2]];
                var (cc, _) = Circumcircle(pa, pb, pc);
                var hit = EncroachedBy(cc, cons);
                if (hit.Count > 0)
                {
                    bool anyUnprotected = false;
                    foreach (var (a, b) in hit)
                    {
                        long k = EdgeKey(a, b);
                        if (_protected.Contains(k)) continue;
                        anyUnprotected = true;
                        if (_con.Contains(k) && (V[a] - V[b]).Len > 2 * minLen) { SplitSegment(a, b); inserted++; progress = true; }
                    }
                    // only a protected face in the way: leave this triangle as it is
                    if (!anyUnprotected) { Unfixable++; continue; }
                    break;   // the segment list is stale now (PCM-2's rule, kept so its counts reproduce)
                }
                if (!inDomain(cc)) { Unfixable++; continue; }
                var (lt, _) = Locate(cc);
                if (lt < 0) { Unfixable++; continue; }
                Insert(cc); Circumcentres++; inserted++; progress = true;
                if (inserted >= maxInsertions) return;
            }
            if (!progress) return;
        }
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
        var seen = new HashSet<int>();
        var stack = new Stack<int>();
        stack.Push(t);
        while (stack.Count > 0)
        {
            int u = stack.Pop();
            if (u < 0 || _dead[u] || !seen.Add(u)) continue;
            if (IndexOfOrMinus(u, a) < 0) continue;
            if (IndexOfOrMinus(u, b) >= 0) yield return u;
            for (int k = 0; k < 3; k++) stack.Push(_n[3 * u + k]);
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

    private List<(int A, int B)> EncroachedBy(BandPt p, List<(int A, int B)> segs)
    {
        var hit = new List<(int, int)>();
        foreach (var (a, b) in segs)
        {
            BandPt pa = V[a], pb = V[b];
            BandPt mid = 0.5 * (pa + pb);
            double r2 = 0.25 * (pb - pa).Dot(pb - pa);
            BandPt d = p - mid;
            if (d.Dot(d) < r2 * (1 - 1e-12)) hit.Add((a, b));
        }
        return hit;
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
