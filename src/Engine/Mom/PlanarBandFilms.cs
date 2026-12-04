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
    private bool FilmCrosses(BandPt[] quad)
    {
        if (_filmEdges.Count == 0) return false;
        var h = OrientCcw(quad);
        foreach (var (a, b) in _filmEdges) if (SegmentHitsConvex(a, b, h)) return true;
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
        foreach (var st in stacks)
        {
            var h = OrientCcw(st.Hull);
            var crossing = _filmEdges.Where(fe => SegmentHitsConvex(fe.A, fe.B, h)).ToList();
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
                Chain = st.Chain,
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
                                    Func<BandPt, int> compAt)
    {
        foreach (var (a, b) in _filmEdges)
        {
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
            ts.Sort((u, w) => u.T.CompareTo(w.T));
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
