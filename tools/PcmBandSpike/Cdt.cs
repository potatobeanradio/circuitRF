// A constrained Delaunay triangulation with quality refinement, for the small polygons the band leaves between its
// edge rows and the grid. Incremental insertion (cavity of triangles whose circumcircle holds the new point, never
// crossing a constrained edge), constraint recovery by splitting a missing segment at its midpoint, then refinement:
// an encroached subsegment is split, and a triangle that is too skinny or too large gets its circumcentre unless
// that point would encroach a subsegment, in which case the subsegment is split instead. A subsegment next to an
// input vertex is split on a power-of-two shell around that vertex, so two segments meeting at a small input angle
// do not chase each other forever.
//
// Deterministic: no hash ordering on any path that decides geometry; ties broken by index.

internal sealed class Cdt
{
    public readonly List<Pt> V = [];
    private readonly List<bool> _input = [];
    private readonly List<int> _t = [];      // 3 per triangle, CCW
    private readonly List<int> _n = [];      // neighbour across the edge opposite vertex i
    private readonly List<bool> _dead = [];
    private readonly List<int> _vtri = [];   // vertex → some live triangle holding it
    private readonly HashSet<long> _con = [];
    private readonly Dictionary<(long, long), int> _vertexIndex = [];
    private int _last;
    private readonly double _snap;
    private int _super0;

    public int Splits, Circumcentres, Unfixable;

    public Cdt(double minX, double minY, double maxX, double maxY, double snap)
    {
        _snap = snap;
        double cx = 0.5 * (minX + maxX), cy = 0.5 * (minY + maxY);
        double r = Math.Max(maxX - minX, maxY - minY) * 50 + 1;
        _super0 = AddVertex(new Pt(cx - 2 * r, cy - r), false);
        AddVertex(new Pt(cx + 2 * r, cy - r), false);
        AddVertex(new Pt(cx, cy + 2 * r), false);
        NewTri(0, 1, 2, -1, -1, -1);
    }

    public bool IsSuper(int v) => v < 3;

    private int AddVertex(Pt p, bool input)
    {
        V.Add(p); _input.Add(input); _vtri.Add(-1);
        return V.Count - 1;
    }

    private (long, long) Key(Pt p) => ((long)Math.Round(p.X / _snap), (long)Math.Round(p.Y / _snap));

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

    public IEnumerable<(int A, int B)> Constrained()
    {
        foreach (var k in _con.OrderBy(k => k)) yield return ((int)(k >> 32), (int)(k & 0xFFFFFFFF));
    }

    public bool IsConstrained(int a, int b) => _con.Contains(EdgeKey(a, b));

    // ── point location ────────────────────────────────────────────────────────────────────────────────
    /// <summary>The triangle holding p, and the edge index p lies on (−1 when strictly inside).</summary>
    private (int T, int OnEdge) Locate(Pt p)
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
                Pt a = V[_t[3 * t + (i + 1) % 3]], b = V[_t[3 * t + (i + 2) % 3]];
                double o = Predicates.Orient(a, b, p);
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
    public int Insert(Pt p, bool input = false, long splitting = -1)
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

        // the cavity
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
                    if (Predicates.InCircle(V[x], V[y], V[z], p) > 0)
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
            if (Predicates.Orient(V[a], V[b], p) <= 0)
                throw new InvalidOperationException("cavity is not star-shaped from the new point");
            int nt = NewTri(a, b, pv, -1, -1, outT);
            made.Add(nt);
            byFirst[a] = nt;
            if (outT >= 0)
                for (int j = 0; j < 3; j++)
                {
                    int u = _t[3 * outT + (j + 1) % 3], w = _t[3 * outT + (j + 2) % 3];
                    if ((u == b && w == a)) { _n[3 * outT + j] = nt; break; }
                }
        }
        foreach (int nt in made)
        {
            int b = _t[3 * nt + 1], a = _t[3 * nt];
            int next = byFirst[b];
            _n[3 * nt] = next;          // edge (b, p)
            _n[3 * next + 1] = nt;      // edge (p, b) of the triangle that starts at b
            _ = a;
        }
        _last = made[0];
        return pv;
    }

    public bool EdgeExists(int a, int b) => TrianglesOn(a, b).Any();

    private int IndexOf(int t, int v) => _t[3 * t] == v ? 0 : _t[3 * t + 1] == v ? 1 : 2;

    private int FindTriWith(int v)
    {
        for (int t = 0; t < _dead.Count; t++)
            if (!_dead[t] && (_t[3 * t] == v || _t[3 * t + 1] == v || _t[3 * t + 2] == v)) { _vtri[v] = t; return t; }
        throw new InvalidOperationException("vertex in no triangle");
    }

    /// <summary>Insert the segment a–b as a constraint, splitting at midpoints until each piece is an edge.</summary>
    public void InsertSegment(int a, int b, int depth = 0)
    {
        if (a == b) return;
        if (EdgeExists(a, b)) { _con.Add(EdgeKey(a, b)); return; }
        if (depth > 60)
        {
            // what lies on or near the segment that keeps it from being an edge
            Pt pa = V[a], pb = V[b], d = pb - pa;
            var near = Enumerable.Range(3, V.Count - 3).Where(v => v != a && v != b)
                .Select(v => (v, t: (V[v] - pa).Dot(d) / d.Dot(d), off: d.Cross(V[v] - pa) / d.Len))
                .Where(x => x.t > -0.01 && x.t < 1.01 && Math.Abs(x.off) < 1e-3 * d.Len).Take(4)
                .Select(x => $"v{x.v} ({V[x.v].X:R},{V[x.v].Y:R}) t={x.t:G6} off={x.off:G3}");
            throw new InvalidOperationException($"segment recovery did not converge: ({pa.X:R},{pa.Y:R})–({pb.X:R},{pb.Y:R}); near: {string.Join("; ", near)}");
        }
        Pt m = 0.5 * (V[a] + V[b]);
        int mv = Insert(m);
        InsertSegment(a, mv, depth + 1);
        InsertSegment(mv, b, depth + 1);
    }

    // ── refinement ────────────────────────────────────────────────────────────────────────────────────
    public void Refine(Func<Pt, bool> inDomain, Func<Pt, double> maxCircumradius, double minAngleDeg, double minLen,
                       int maxInsertions)
    {
        double sinMin = Math.Sin(minAngleDeg * Math.PI / 180);
        int inserted = 0;
        while (inserted < maxInsertions)
        {
            // 1. encroached subsegments
            var enc = new List<(int A, int B)>();
            foreach (var (a, b) in Constrained())
                if (Encroached(a, b, inDomain) && (V[a] - V[b]).Len > 2 * minLen) enc.Add((a, b));
            if (enc.Count > 0)
            {
                foreach (var (a, b) in enc)
                    if (_con.Contains(EdgeKey(a, b))) { SplitSegment(a, b); inserted++; }
                continue;
            }

            // 2. bad triangles
            var segIndex = Constrained().ToList();
            var bad = new List<(int T, double Score)>();
            for (int t = 0; t < _dead.Count; t++)
            {
                if (_dead[t]) continue;
                int a = _t[3 * t], b = _t[3 * t + 1], c = _t[3 * t + 2];
                if (a < 3 || b < 3 || c < 3) continue;
                Pt pa = V[a], pb = V[b], pc = V[c];
                Pt cen = (1.0 / 3) * (pa + pb + pc);
                if (!inDomain(cen)) continue;
                var (cc, r) = Circumcircle(pa, pb, pc);
                double shortest = Math.Min((pa - pb).Len, Math.Min((pb - pc).Len, (pc - pa).Len));
                bool skinny = shortest / (2 * r) < sinMin;        // sin(min angle) = shortest / (2R)
                bool large = r > maxCircumradius(cen);
                if (!skinny && !large) continue;
                if (shortest < minLen && !large) { continue; }
                bad.Add((t, large ? 2 + r / maxCircumradius(cen) : (sinMin - shortest / (2 * r))));
            }
            if (bad.Count == 0) return;
            bad.Sort((x, y) => y.Score.CompareTo(x.Score) != 0 ? y.Score.CompareTo(x.Score) : x.T.CompareTo(y.T));
            bool progress = false;
            foreach (var (t, _) in bad)
            {
                if (_dead[t]) continue;
                Pt pa = V[_t[3 * t]], pb = V[_t[3 * t + 1]], pc = V[_t[3 * t + 2]];
                var (cc, _) = Circumcircle(pa, pb, pc);
                var hit = EncroachedBy(cc, segIndex);
                if (hit.Count > 0)
                {
                    foreach (var (a, b) in hit)
                        if (_con.Contains(EdgeKey(a, b)) && (V[a] - V[b]).Len > 2 * minLen) { SplitSegment(a, b); inserted++; progress = true; }
                    break;   // the segment index is stale now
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

    private bool Encroached(int a, int b, Func<Pt, bool> inDomain)
    {
        // the apexes of the triangles on either side that lie in the domain
        Pt pa = V[a], pb = V[b];
        foreach (int t in TrianglesOn(a, b))
        {
            int c = _t[3 * t] != a && _t[3 * t] != b ? _t[3 * t] : _t[3 * t + 1] != a && _t[3 * t + 1] != b ? _t[3 * t + 1] : _t[3 * t + 2];
            if (c < 3) continue;
            Pt pc = V[c];
            if (!inDomain((1.0 / 3) * (pa + pb + pc))) continue;
            if ((pa - pc).Dot(pb - pc) < 0) return true;
        }
        return false;
    }

    private IEnumerable<int> TrianglesOn(int a, int b)
    {
        int t = _vtri[a];
        if (t < 0 || _dead[t]) t = FindTriWith(a);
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
        Pt pa = V[a], pb = V[b];
        double len = (pb - pa).Len;
        double s = 0.5;
        // power-of-two shell around an input endpoint
        if (_input[a] != _input[b])
        {
            double d = Math.Pow(2, Math.Round(Math.Log2(0.5 * len)));
            double frac = d / len;
            if (frac > 0.2 && frac < 0.8) s = _input[a] ? frac : 1 - frac;
        }
        Pt m = pa + s * (pb - pa);
        Insert(m, false, EdgeKey(a, b));
        Splits++;
    }

    private List<(int A, int B)> EncroachedBy(Pt p, List<(int A, int B)> segs)
    {
        var hit = new List<(int, int)>();
        foreach (var (a, b) in segs)
        {
            Pt pa = V[a], pb = V[b];
            Pt mid = 0.5 * (pa + pb);
            double r2 = 0.25 * (pb - pa).Dot(pb - pa);
            Pt d = p - mid;
            if (d.Dot(d) < r2 * (1 - 1e-12)) hit.Add((a, b));
        }
        return hit;
    }

    public static (Pt C, double R) Circumcircle(Pt a, Pt b, Pt c)
    {
        double bx = b.X - a.X, by = b.Y - a.Y, cx = c.X - a.X, cy = c.Y - a.Y;
        double d = 2 * (bx * cy - by * cx);
        double b2 = bx * bx + by * by, c2 = cx * cx + cy * cy;
        double ux = (cy * b2 - by * c2) / d, uy = (bx * c2 - cx * b2) / d;
        return (new Pt(a.X + ux, a.Y + uy), Math.Sqrt(ux * ux + uy * uy));
    }
}
