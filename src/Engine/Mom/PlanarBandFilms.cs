// BST-4 — resistive films in the band (docs/briefs/brief-bst-4-films-in-the-band.md).
//
// A film is a conductor with a different sheet, so nothing about the band's basis changes; what changes is that no band
// element may lie partly on film and partly on metal (R-bst4-1). Three places carry the film's outline:
//
// - A STACK of rotated rectangles a film boundary crosses is split at it: the stack stops short of the boundary, starts
//   again past it, and the gap is a fanned column (a chain joint's construction) whose row lines pass through the points
//   where the boundary crosses them. The fan is pinned at those points, so between two row lines the boundary is a
//   triangle edge. A boundary the column cannot follow — one that bends inside the stack, or enters through a stack's
//   end face — leaves the stack to the triangles (a chain goes whole).
// - In a TRIANGULATED region the boundary's pieces are constraint segments, cut where they cross a gridline and where
//   they leave a film column.
// - A CURVED-ROW column a boundary crosses is cut back to the grid, as a veto would cut it.
//
// Which film an element is on is read at its centroid by the caller (SurfaceMesher), against the same polygons.

namespace CircuitRF.Engine.Mom;

internal sealed partial class PlanarBandMesher
{
    private readonly List<(BandPt A, BandPt B)> _filmEdges = [];
    private readonly List<(int Film, BandPt[][] Rings, BandPt Min, BandPt Max)> _films = [];
    private readonly List<BandPt> _filmAnchors = [];
    private readonly List<(int Edge, double T0, double T1)> _filmCover = [];

    /// <summary>A test seam, set by nothing in the product: the band ignores film outlines, as it would with R-bst4-1's
    /// split and constraints removed, so a gate can show that it is they that keep an element off a boundary.</summary>
    [ThreadStatic] internal static bool FilmOutlinesIgnoredForTest;

    /// <summary>The level's films in µm, and every edge of their outlines that has metal on both sides: the boundaries
    /// between film and metal (or two films) inside the conductor. A film side along the metal's own outline is an
    /// outline edge already.</summary>
    private void BuildFilmEdges()
    {
        if (_in.Films is not { Count: > 0 } films || FilmOutlinesIgnoredForTest) return;
        foreach (var (film, poly) in films)
        {
            var rings = new[] { poly.Outer }.Concat(poly.HoleRings).Select(r => r.Select(ToU).ToArray()).ToArray();
            var all = rings.SelectMany(r => r).ToArray();
            _films.Add((film, rings, new BandPt(all.Min(p => p.X), all.Min(p => p.Y)), new BandPt(all.Max(p => p.X), all.Max(p => p.Y))));
            foreach (var r in rings)
                for (int i = 0; i < r.Length; i++)
                {
                    BandPt a = r[i], b = r[(i + 1) % r.Length];
                    if (a == b) continue;
                    BandPt m = 0.5 * (a + b), n = (b - a).Unit.Left;
                    double d = Math.Max(1e-4, 1e-6 * (b - a).Len);
                    if (InMetal(m - d * n) && InMetal(m + d * n)) _filmEdges.Add((a, b));
                }
        }
    }

    /// <summary>Which film (the caller's index) covers a point, or −1.</summary>
    private int FilmIdU(BandPt p)
    {
        foreach (var (film, rings, min, max) in _films)
        {
            if (p.X < min.X || p.X > max.X || p.Y < min.Y || p.Y > max.Y) continue;
            bool inside = false;
            foreach (var r in rings)
                for (int i = 0, j = r.Length - 1; i < r.Length; j = i++)
                    if ((r[i].Y > p.Y) != (r[j].Y > p.Y)
                        && p.X < r[j].X + (p.Y - r[j].Y) * (r[i].X - r[j].X) / (r[i].Y - r[j].Y))
                        inside = !inside;
            if (inside) return film;
        }
        return -1;
    }

    /// <summary>Whether any film boundary meets a convex quad.</summary>
    private bool FilmCrosses(BandPt[] quad, Block? blk = null)
    {
        if (_filmEdges.Count == 0) return false;
        var h = OrientCcw(quad);
        // BST-12 — a post's concentric chord along one of the block's radii crosses nothing
        foreach (var (a, b) in _filmEdges) if (SegmentHitsConvex(a, b, h) && !(blk is not null && OnBlockRow(blk, a, b))) return true;
        return false;
    }

    /// <summary>
    /// R-bst4-1 — every stack a film boundary crosses becomes pieces joined by fanned columns through the boundary, or,
    /// where a column cannot follow it, goes to the triangles (a chain's stacks and joints all go, and its cover with them).
    /// </summary>
    private void SplitStacksAtFilms(List<Stack> stacks, Dictionary<int, (double T0, double T1)> chainCover)
    {
        if (_filmEdges.Count == 0 || stacks.Count == 0) return;
        var result = new List<Stack>(stacks.Count);
        var dropChains = new HashSet<int>();   // membership only
        foreach (var st0 in stacks)
        {
            var st = st0;
            var h = OrientCcw(st.Hull);
            // BST-12 — a post's outline along one of the stack's row lines crosses nothing
            var crossing = _filmEdges.Where(fe => SegmentHitsConvex(fe.A, fe.B, h) && !OnStackRow(st, fe.A, fe.B)).ToList();
            // BST-12 — a post outline entering through a closed end face (a post's corner where the line turns) moves the
            // end face past it, and the triangles take the corner
            if (crossing.Count > 0 && _postEdges.Count > 0 && TrimAtEnds(st, crossing, chainCover, out var trimmed, out var rest))
            {
                foreach (var jt in _joints)
                {
                    if (ReferenceEquals(jt.Before, st)) jt.Before = trimmed;
                    if (ReferenceEquals(jt.After, st)) jt.After = trimmed;
                }
                st = trimmed; crossing = rest;
                h = OrientCcw(st.Hull);
            }
            if (crossing.Count == 0) { result.Add(st); continue; }
            if (TrySplit(st, crossing, out var pieces, out var joints))
            {
                foreach (var jt in _joints)
                {
                    if (ReferenceEquals(jt.Before, st)) jt.Before = pieces[^1];
                    if (ReferenceEquals(jt.After, st)) jt.After = pieces[0];
                }
                result.AddRange(pieces);
                _joints.AddRange(joints);
                continue;
            }
            if (st.Chain >= 0) dropChains.Add(st.Chain);
        }
        if (dropChains.Count > 0)
        {
            result.RemoveAll(s => s.Chain >= 0 && dropChains.Contains(s.Chain));
            _joints.RemoveAll(j => j.Chain >= 0 && dropChains.Contains(j.Chain));
            foreach (int c in dropChains)
                if (_chainEdges.TryGetValue(c, out var edges))
                    foreach (int e in edges) chainCover.Remove(e);
        }
        stacks.Clear();
        stacks.AddRange(result);
    }

    /// <summary>BST-12 — the stack shortened past every post edge that enters through one of its CLOSED end faces (its
    /// clipped piece starts within a hundredth of a row of the face) or lies wholly within three depths of one (a post's
    /// corner entering through the inner row line), by half its thickest row beyond the piece. The edges
    /// left are returned for <see cref="TrySplit"/>. False when nothing enters an end face, or too little stack would be
    /// left.</summary>
    private bool TrimAtEnds(Stack st, List<(BandPt A, BandPt B)> crossing, Dictionary<int, (double T0, double T1)> chainCover,
                            out Stack trimmed, out List<(BandPt A, BandPt B)> rest)
    {
        trimmed = st; rest = crossing;
        int nA = st.Along, nR = st.Rows;
        BandPt R0(int j) => SP(st, 0, j);
        BandPt R1(int j) => SP(st, nA, j);
        double len = (R1(0) - R0(0)).Len;
        if (!(len > 0)) return false;
        BandPt dir = (R1(0) - R0(0)).Unit;
        double thickest = 0;
        for (int j = 0; j < nR; j++) thickest = Math.Max(thickest, Math.Abs((R0(j + 1) - R0(j)).Cross(dir)));
        double depth = Math.Abs((R0(nR) - R0(0)).Cross(dir));
        double tol = 1e-2 * thickest, gap = 0.5 * thickest, reach = Math.Min(3 * depth, 0.25 * len);
        var hull = OrientCcw(st.Hull);
        double us = 0, ue = len;
        rest = [];
        foreach (var (a, b) in crossing)
        {
            if (ClipToConvex(a, b, hull) is not var (t0, t1)) continue;
            double ua = (a + t0 * (b - a) - R0(0)).Dot(dir), ub = (a + t1 * (b - a) - R0(0)).Dot(dir);
            double lo = Math.Min(ua, ub), hi = Math.Max(ua, ub);
            if (!st.OpenStart && (lo < tol || hi < reach)) us = Math.Max(us, hi + gap);
            else if (!st.OpenEnd && (hi > len - tol || lo > len - reach)) ue = Math.Min(ue, lo - gap);
            else rest.Add((a, b));
        }
        if (us == 0 && ue == len) { rest = crossing; return false; }
        if (!(ue - us > Math.Max(0.1 * thickest, 0.5 * len / nA))) { rest = crossing; return false; }
        // the edges left must lie in what is left of the stack
        rest = rest.Where(fe => ClipToConvex(fe.A, fe.B, hull) is var (c0, c1)
                                && Math.Max((fe.A + c0 * (fe.B - fe.A) - R0(0)).Dot(dir), (fe.A + c1 * (fe.B - fe.A) - R0(0)).Dot(dir)) > us
                                && Math.Min((fe.A + c0 * (fe.B - fe.A) - R0(0)).Dot(dir), (fe.A + c1 * (fe.B - fe.A) - R0(0)).Dot(dir)) < ue).ToList();
        int along = Math.Max(1, (int)Math.Round((ue - us) / (len / nA)));
        BandPt P(int j, double u) => R0(j) + (u / len) * (R1(j) - R0(j));
        var pts = new BandPt[along + 1, nR + 1];
        for (int i = 0; i <= along; i++)
            for (int j = 0; j <= nR; j++)
                pts[i, j] = i == 0 && us == 0 ? R0(j) : i == along && ue == len ? R1(j) : P(j, us + (ue - us) * i / along);
        var rects = new List<BandPt[]>();
        for (int i = 0; i < along; i++)
            for (int j = 0; j < nR; j++)
                rects.Add([pts[i, j], pts[i + 1, j], pts[i + 1, j + 1], pts[i, j + 1]]);
        var nh = new[] { pts[0, 0], pts[along, 0], pts[along, nR], pts[0, nR] };
        trimmed = new Stack([.. rects], along, nR, st.Segment, st.Opposite, nh, st.Run)
        {
            OpenStart = st.OpenStart, OpenEnd = st.OpenEnd, Chain = st.Chain, Drift = st.Drift,
        };
        if (st.Chain >= 0 && chainCover.TryGetValue(st.Segment, out var cc))
        {
            var (s0, s1) = Span(st.Segment, nh[0], nh[1]);
            chainCover[st.Segment] = (us > 0 ? Math.Min(s0, s1) : cc.T0, ue < len ? Math.Max(s0, s1) : cc.T1);
        }
        return true;
    }

    /// <summary>The parameter range of segment a → b inside a convex polygon (counter-clockwise), or null.</summary>
    private static (double, double)? ClipToConvex(BandPt a, BandPt b, BandPt[] h)
    {
        double t0 = 0, t1 = 1;
        BandPt d = b - a;
        for (int i = 0; i < h.Length; i++)
        {
            BandPt e = h[(i + 1) % h.Length] - h[i];
            double num = e.Cross(a - h[i]), den = e.Cross(d);      // inside: e × (p − h_i) > 0
            if (Math.Abs(den) < 1e-15) { if (num < 0) return null; continue; }
            double t = -num / den;
            if (den > 0) t0 = Math.Max(t0, t); else t1 = Math.Min(t1, t);
            if (t0 > t1) return null;
        }
        return (t0, t1);
    }

    private bool TrySplit(Stack st, List<(BandPt A, BandPt B)> crossing, out List<Stack> pieces, out List<Joint> joints)
    {
        pieces = []; joints = [];
        int nA = st.Along, nR = st.Rows;
        BandPt R0(int j) => SP(st, 0, j);
        BandPt R1(int j) => SP(st, nA, j);
        double len = (R1(0) - R0(0)).Len;
        if (!(len > 0)) return false;
        BandPt dir = (R1(0) - R0(0)).Unit;

        // a boundary vertex strictly inside the stack (off its outline row) is a bend the column cannot follow
        foreach (var (a, b) in crossing)
            foreach (var v in new[] { a, b })
                if (InConvex(OrientCcw(st.Hull), v) && Math.Abs((v - R0(0)).Cross(dir)) > 1e-6
                    && Math.Abs((v - R0(nR)).Cross(dir)) > 1e-6)
                    return false;

        // where each row line crosses the boundary, as a fraction along it
        var xs = new List<(double F, BandPt P)>[nR + 1];
        for (int j = 0; j <= nR; j++)
        {
            xs[j] = [];
            BandPt p0 = R0(j), d = R1(j) - p0;
            foreach (var (a, b) in crossing)
            {
                BandPt e = b - a;
                double den = d.Cross(e);
                if (Math.Abs(den) < 1e-12 * d.Len * e.Len) continue;          // parallel to the row: never crosses it cleanly
                double f = (a - p0).Cross(e) / den, t = (a - p0).Cross(d) / den;
                if (t < -1e-9 || t > 1 + 1e-9 || f <= 1e-9 || f >= 1 - 1e-9) continue;
                var q = p0 + f * d;
                if (xs[j].Any(x => (x.P - q).Len < 1e-6)) continue;          // two boundary edges meeting on the row line
                xs[j].Add((f, q));
            }
            xs[j].Sort((u, w) => u.F.CompareTo(w.F));
        }
        int k = xs[0].Count;
        if (k == 0 || xs.Any(x => x.Count != k)) return false;               // a boundary leaving through an end face

        // the same film on each side of the m-th crossing on every row; the outer row lines lie on the outline, where a
        // film's own side may lie too, so they are read just inside the stack
        double probe = Math.Max(1e-3, 1e-4 * len);
        BandPt across = R0(nR) - R0(0);
        across = (across - across.Dot(dir) * dir).Unit;
        for (int m = 0; m < k; m++)
        {
            int before = 0, after = 0;
            for (int j = 0; j <= nR; j++)
            {
                var q = xs[j][m].P + (j == 0 ? probe : j == nR ? -probe : 0) * across;
                int b = FilmIdU(q - probe * dir), a = FilmIdU(q + probe * dir);
                if (j == 0) { (before, after) = (b, a); if (b == a) return false; }
                else if (b != before || a != after) return false;
            }
        }

        // the columns: each crossing's span along the stack, widened by half the thickest row, overlapping ones merged
        double thickest = 0;
        var thick = new double[nR];
        for (int j = 0; j < nR; j++) { thick[j] = Math.Abs((R0(j + 1) - R0(j)).Cross(dir)); thickest = Math.Max(thickest, thick[j]); }
        double gap = 0.5 * thickest;
        var groups = new List<(double Lo, double Hi, List<int> M)>();
        for (int m = 0; m < k; m++)
        {
            double lo = Enumerable.Range(0, nR + 1).Min(j => xs[j][m].F) * len - gap;
            double hi = Enumerable.Range(0, nR + 1).Max(j => xs[j][m].F) * len + gap;
            if (groups.Count > 0 && lo <= groups[^1].Hi) groups[^1] = (groups[^1].Lo, Math.Max(groups[^1].Hi, hi), [.. groups[^1].M, m]);
            else groups.Add((lo, hi, [m]));
        }
        var ends = new List<(double U0, double U1)>();
        double prev = 0;
        foreach (var g in groups) { ends.Add((prev, g.Lo)); prev = g.Hi; }
        ends.Add((prev, len));
        if (ends.Any(e => !(e.U1 - e.U0 > 0.1 * thickest))) return false;   // no room for a stack before or after a column

        BandPt P(int j, double u) => R0(j) + (u / len) * (R1(j) - R0(j));
        double pitch = len / nA;
        for (int q = 0; q < ends.Count; q++)
        {
            var (u0, u1) = ends[q];
            int along = Math.Max(1, (int)Math.Round((u1 - u0) / pitch));
            var pts = new BandPt[along + 1, nR + 1];
            for (int i = 0; i <= along; i++)
            {
                double u = i == 0 ? u0 : i == along ? u1 : u0 + (u1 - u0) * i / along;
                for (int j = 0; j <= nR; j++) pts[i, j] = i == 0 && q == 0 ? R0(j) : i == along && q == ends.Count - 1 ? R1(j) : P(j, u);
            }
            var rects = new List<BandPt[]>();
            for (int i = 0; i < along; i++)
                for (int j = 0; j < nR; j++)
                    rects.Add([pts[i, j], pts[i + 1, j], pts[i + 1, j + 1], pts[i, j + 1]]);
            var hull = new[] { pts[0, 0], pts[along, 0], pts[along, nR], pts[0, nR] };
            pieces.Add(new Stack([.. rects], along, nR, st.Segment, st.Opposite, hull, st.Run)
            {
                OpenStart = q == 0 ? st.OpenStart : true,
                OpenEnd = q == ends.Count - 1 ? st.OpenEnd : true,
                Chain = st.Chain, Drift = st.Drift,
            });
        }

        for (int g = 0; g < groups.Count; g++)
        {
            var (lo, hi, ms) = groups[g];
            var raw = new BandPt[nR + 1][];
            for (int j = 0; j <= nR; j++)
                raw[j] = [P(j, lo), .. ms.Select(m => xs[j][m].P), P(j, hi)];
            var lines = DivideLines(raw, thick);
            var sync = new int[nR + 1][];
            for (int j = 0; j <= nR; j++)
            {
                sync[j] = new int[ms.Count];
                int from = 0;
                for (int q = 0; q < ms.Count; q++)
                {
                    int at = Array.IndexOf(lines[j], raw[j][q + 1], from);
                    if (at < 0) return false;
                    sync[j][q] = at; from = at + 1;
                }
            }
            var hulls = new List<BandPt[]>();
            for (int q = 0; q + 1 < raw[0].Length; q++)
                hulls.Add(OrientCcw([raw[0][q], raw[0][q + 1], raw[nR][q + 1], raw[nR][q]]));
            joints.Add(new Joint
            {
                Lines = lines, Before = pieces[g], After = pieces[g + 1], Hulls = hulls, Chain = st.Chain,
                Sync = sync, Wall = st.Opposite >= 0,
            });
            foreach (var x in raw[nR].Skip(1).SkipLast(1)) _filmAnchors.Add(x);
            if (st.Chain < 0)
            {
                var (t0, t1) = Span(st.Segment, raw[0][0], raw[0][^1]);
                _filmCover.Add((st.Segment, t0, t1));
                if (st.Opposite >= 0)
                {
                    var (o0, o1) = Span(st.Opposite, raw[nR][0], raw[nR][^1]);
                    _filmCover.Add((st.Opposite, o0, o1));
                }
            }
        }
        return true;
    }

    /// <summary>
    /// R-bst4-1 — each film boundary's pieces that lie in a triangulated region, as that region's constraints. A boundary
    /// is cut where it leaves the region: at a gridline (placed ON the gridline, as an outline piece is, so it meets the
    /// grid face there) and at the points where it leaves a film column, so it meets the column's protected inner line at
    /// that line's own vertex.
    /// </summary>
    private void AddFilmConstraints(List<(BandPt A, BandPt B, bool Protected)>[] segs, bool[] removed, int[] comp,
                                    Func<BandPt, int> compAt, List<Stack> stacks)
    {
        // BST-12 — a post's vertex within 0.01 µm of a stack's end-face vertex is that vertex (a post edge on a row line
        // ends where the stack ends, to the precision the post was drawn to)
        var faceVerts = new List<BandPt>();
        var anyVerts = new List<BandPt>();
        if (_postEdges.Count > 0)
        {
            foreach (var st in stacks)
                for (int j = 0; j <= st.Rows; j++) { faceVerts.Add(SP(st, 0, j)); faceVerts.Add(SP(st, st.Along, j)); }
            anyVerts.AddRange(faceVerts);
            foreach (var list in segs) foreach (var (sa, sb, _) in list) { anyVerts.Add(sa); anyVerts.Add(sb); }
        }
        var postSet = _postEdges.ToHashSet();
        BandPt Snap(BandPt p)
        {
            foreach (var q in anyVerts) if ((q - p).Len < 1e-2) return q;
            return p;
        }
        foreach (var (a0, b0) in _filmEdges)
        {
            bool post = postSet.Contains((a0, b0));
            var (a, b) = post ? (Snap(a0), Snap(b0)) : (a0, b0);
            var ts = new List<(double T, BandPt P)> { (0, a), (1, b) };
            if (a.X != b.X)
                foreach (double v in Between(_gx, a.X, b.X))
                {
                    double t = (v - a.X) / (b.X - a.X);
                    if (t > 0 && t < 1) ts.Add((t, a.Y == b.Y ? new BandPt(v, a.Y) : new BandPt(v, a.Y + t * (b.Y - a.Y))));
                }
            if (a.Y != b.Y)
                foreach (double v in Between(_gy, a.Y, b.Y))
                {
                    double t = (v - a.Y) / (b.Y - a.Y);
                    if (t > 0 && t < 1) ts.Add((t, a.X == b.X ? new BandPt(a.X, v) : new BandPt(a.X + t * (b.X - a.X), v)));
                }
            BandPt d = b - a;
            double l2 = d.Dot(d);
            foreach (var x in _filmAnchors)
            {
                double t = (x - a).Dot(d) / l2;
                if (t > 1e-12 && t < 1 - 1e-12 && Math.Abs(d.Cross(x - a)) / Math.Sqrt(l2) < 1e-6) ts.Add((t, x));
            }
            // BST-12 — a post edge along a row line is cut where the stack's end face meets it, at the stack's own vertex,
            // and every post edge where it crosses a constraint already in place (a stack's face, a joint's line, a grid
            // face), so it meets it at a shared vertex
            var keep = new HashSet<BandPt>();
            if (post)
            {
                foreach (var x in faceVerts)
                {
                    double t = (x - a).Dot(d) / l2;
                    if (t > 1e-12 && t < 1 - 1e-12 && Math.Abs(d.Cross(x - a)) / Math.Sqrt(l2) < 1e-2) { ts.Add((t, x)); keep.Add(x); }
                }
                foreach (var list in segs)
                    foreach (var (sa, sb, _) in list)
                    {
                        if (!SegmentsCross(a, b, sa, sb)) continue;
                        BandPt e = sb - sa;
                        double den = d.Cross(e);
                        if (Math.Abs(den) < 1e-15) continue;
                        double u = (sa - a).Cross(e) / den, v = (sa - a).Cross(d) / den;
                        var x = sa + v * e;   // ON the existing segment, or its end within 0.01 µm
                        double snapTol = PostLevel ? PostLevelCrossingSnap : PostCrossingSnapForSpike;
                        if ((x - sa).Len < snapTol) x = sa; else if ((x - sb).Len < snapTol) x = sb;
                        ts.Add((u, x)); keep.Add(x);
                    }
            }
            ts.Sort((u, w) => u.T.CompareTo(w.T));
            // BST-12 — a post's cut points closer than 0.01 µm are one (the post is drawn to no finer precision)
            if (post)
                for (int i = ts.Count - 2; i >= 0; i--)
                {
                    if (!((ts[i + 1].P - ts[i].P).Len < 1e-2)) continue;
                    bool kNext = keep.Contains(ts[i + 1].P) || i + 1 == ts.Count - 1, kThis = keep.Contains(ts[i].P) || i == 0;
                    if (kNext && kThis && i + 1 == ts.Count - 1 && i == 0) continue;   // the edge itself is that short
                    ts.RemoveAt(kNext && !keep.Contains(ts[i].P) ? i : !kNext ? i + 1 : keep.Contains(ts[i + 1].P) ? i : i + 1);
                }
            // consecutive pieces in one region are one constraint: a gridline inside the region means nothing to the
            // triangles, and a vertex at every graded gridline would only refine the region around the boundary
            int runComp = -1;
            BandPt runA = default, runB = default;
            for (int i = 0; i + 1 < ts.Count; i++)
            {
                var (pa, pb) = (ts[i].P, ts[i + 1].P);
                if ((pb - pa).Len < 1e-6) continue;
                BandPt mid = 0.5 * (pa + pb);
                int c = compAt(mid);
                if (c >= 0 && (InAnyStack(mid) || InAnyBlock(mid) || !InMetal(mid))) c = -1;
                if (c >= 0 && c == runComp) { runB = pb; continue; }
                if (runComp >= 0) segs[runComp].Add((runA, runB, false));
                (runComp, runA, runB) = (c, pa, pb);
            }
            if (runComp >= 0) segs[runComp].Add((runA, runB, false));
        }
    }
}
