// BST-12 — a metal-to-metal post's outline in the band (docs/briefs/brief-bst-12-two-level-band-build.md, RESOLVED.md
// §BST-12 §3).
//
// On a via-stacked line the post is the line's outline inset by the enclosure, so most of its outline runs PARALLEL to an
// oblique edge a fixed distance inside the metal, through every stack of rotated rectangles that edge carries; a curved
// line's post is concentric with it. No element may lie partly inside the post and partly outside: the post's lateral
// sheet and its vertical basis go to whole elements. Three places carry the outline:
//
// - A STACK's rows: the post's offset from the stack's edge is a row line (inserted, or a row within a quarter of its
//   thickness moved onto it); a CURVED ROW's radii: the post's radius about the arc's centre likewise. An outline edge on
//   a row line lies along element sides and crosses nothing.
// - Every other outline edge is a FILM boundary to BST-4's machinery (PlanarBandFilms.cs), under a film id of its own below
//   −1 that no element is given: a stack it crosses is split by a fanned column through it, and in a triangulated region
//   its pieces are constraints.
// - A curved-row column an outline edge crosses (other than along a row) is cut back, as a film's is.

namespace CircuitRF.Engine.Mom;

internal sealed partial class PlanarBandMesher
{
    private readonly List<BandPt[]> _postRings = [];
    private readonly List<(BandPt A, BandPt B)> _postEdges = [];

    /// <summary>The level's post outlines in µm, before any ring is re-flattened (the curved rows read them).</summary>
    private void ReadPosts()
    {
        if (_in.Posts is not { Count: > 0 } posts) return;
        foreach (var poly in posts)
            foreach (var ring in new[] { poly.Outer }.Concat(poly.HoleRings))
            {
                var pts = ring.Select(ToU).ToList();
                // BST-14 spike lever — a post vertex within 0.01 µm of the one before it is that vertex (the post is drawn
                // to no finer precision); off in every product run
                if (MergeShortPostEdgesForSpike)
                    for (int i = pts.Count - 1; i >= 0 && pts.Count > 3; i--)
                        if ((pts[i] - pts[(i + pts.Count - 1) % pts.Count]).Len < 1e-2) pts.RemoveAt(i);
                if (DiagnosticForSpike is { } diag)
                    for (int i = 0; i < pts.Count; i++)
                        if ((pts[(i + 1) % pts.Count] - pts[i]).Len < 1e-2)
                            diag($"post edge {(pts[(i + 1) % pts.Count] - pts[i]).Len:G3} µm long at ({pts[i].X:F4}, {pts[i].Y:F4})");
                _postRings.Add([.. pts]);
            }
    }

    /// <summary>Every post edge with metal on both sides, added to the film boundaries under an id of its own.</summary>
    private void BuildPostEdges()
    {
        for (int k = 0; k < _postRings.Count; k++)
        {
            var r = _postRings[k];
            var all = r;
            _films.Add((-2 - k, [r], new BandPt(all.Min(p => p.X), all.Min(p => p.Y)), new BandPt(all.Max(p => p.X), all.Max(p => p.Y))));
            for (int i = 0; i < r.Length; i++)
            {
                BandPt a = r[i], b = r[(i + 1) % r.Length];
                if (a == b) continue;
                BandPt m = 0.5 * (a + b), n = (b - a).Unit.Left;
                double d = Math.Max(1e-4, 1e-6 * (b - a).Len);
                if (InMetal(m - d * n) && InMetal(m + d * n)) { _filmEdges.Add((a, b)); _postEdges.Add((a, b)); }
            }
        }
    }

    /// <summary>The post outline's offsets from edge <paramref name="e"/> (along its inward normal, µm) of every post edge
    /// parallel to it, at a constant offset strictly between <paramref name="lo"/> and <paramref name="hi"/>, and overlapping
    /// it along its length.</summary>
    private List<double> PostOffsets(int e, double lo, double hi, double slack = 0)
    {
        var list = new List<double>();
        if (_postEdges.Count == 0) return list;
        var (a, b, _, _) = _edges[e];
        BandPt s = (b - a).Unit, n = s.Left;
        double len = (b - a).Len;
        foreach (var (p, q) in _postEdges)
        {
            BandPt d = q - p;
            double dl = d.Len;
            // BST-13 — on a near wall (slack > 0) a post edge drawn parallel to the opposite edge is off parallel to this
            // one by as much as the two edges are
            if (!(dl > 0) || Math.Abs(s.Cross(d)) > (1e-5 + slack / len) * dl) continue;
            double o0 = (p - a).Dot(n), o1 = (q - a).Dot(n);
            if (Math.Abs(o0 - o1) > 1e-2 + slack) continue;
            double o = 0.5 * (o0 + o1);
            if (o <= lo + 1e-6 || o >= hi - 1e-6) continue;
            double t0 = (p - a).Dot(s), t1 = (q - a).Dot(s);
            if (Math.Min(Math.Max(t0, t1), len) - Math.Max(Math.Min(t0, t1), 0) <= 1e-6 * len) continue;
            if (!list.Any(x => Math.Abs(x - o) < 1e-3)) list.Add(o);
        }
        return list;
    }

    /// <summary>Rows (offsets from an edge, ascending) with each offset in <paramref name="offsets"/> made a row line: a row
    /// line within a quarter of the thinner row beside it moves onto it, otherwise it is inserted. The two outer lines never
    /// move.</summary>
    private static double[] WithRows(double[] rows, IEnumerable<double> offsets)
    {
        var r = rows.ToList();
        foreach (double o in offsets)
        {
            if (o <= r[0] || o >= r[^1]) continue;
            int j = 0;
            for (int k = 1; k < r.Count; k++) if (Math.Abs(r[k] - o) < Math.Abs(r[j] - o)) j = k;
            if (Math.Abs(r[j] - o) < 1e-6) continue;
            if (j > 0 && j < r.Count - 1)
            {
                double t = Math.Min(r[j] - r[j - 1], r[j + 1] - r[j]);
                if (Math.Abs(r[j] - o) < 0.25 * t || PostRowAlwaysMovesForSpike) { r[j] = o; continue; }
            }
            int at = r.FindIndex(x => x > o);
            r.Insert(at, o);
        }
        return [.. r];
    }

    /// <summary>A stack's rows along edge <paramref name="e"/>, with the post's parallel offsets made row lines.</summary>
    private double[] WithPostRows(int e, double[] rows, double slack = 0) =>
        _postEdges.Count == 0 ? rows : WithRows(rows, PostOffsets(e, rows[0], rows[^1], slack));

    /// <summary>A curved row's offsets from its inner radius <paramref name="ri"/>, with every post vertex radius about
    /// <paramref name="c"/> strictly between ri and ro, within the arc's angle, made a row line (vertices within 1e-3 µm of
    /// one radius are one).</summary>
    /// <param name="post">The least and the greatest of those radii; NaN with fewer than two.</param>
    private double[] WithPostRadii(BandPt c, double ri, double ro, double a0, double phi, double[] ys, out (double Lo, double Hi) post)
    {
        post = (double.NaN, double.NaN);
        if (_postRings.Count == 0) return ys;
        var radii = new List<double>();
        foreach (var ring in _postRings)
            foreach (var p in ring)
            {
                double r = (p - c).Len;
                if (r <= ri + 1e-6 || r >= ro - 1e-6) continue;
                double a = Math.IEEERemainder(Math.Atan2(p.Y - c.Y, p.X - c.X) - a0, 2 * Math.PI);
                if (a < 0) a += 2 * Math.PI;
                if (a > phi) continue;
                int at = radii.FindIndex(x => Math.Abs(x - r) < 1e-3);
                if (at < 0) radii.Add(r);
            }
        // a radius only a few vertices sit on (a mitre, a corner) is not a concentric outline
        var counted = radii.Select(r => (R: r, N: _postRings.Sum(g => g.Count(p => Math.Abs((p - c).Len - r) < 1e-3)))).Where(t => t.N >= 3);
        if (DiagnosticForSpike is { } diag)
            diag($"curved row about ({c.X:F1}, {c.Y:F1}) µm, ri {ri:F3} ro {ro:F3}: post vertex radii between them " +
                 $"{radii.Count} distinct (1e-3 µm), spread {(radii.Count > 0 ? radii.Max() - radii.Min() : 0):G3} µm, " +
                 $"{counted.Count()} with 3 or more vertices");
        var found = counted.Select(t => t.R).ToList();
        if (found.Count > 1) post = (found.Min(), found.Max());
        return WithRows(ys, found.Select(r => r - ri));
    }

    /// <summary>
    /// The angles, strictly inside the arc (a0, a0 + phi) and clear of its two end columns' skew, of the post vertices that
    /// sit on one of the block's row radii, sorted; null when there are none. A round post drawn with its own facets has
    /// its chords between these angles, so only a block cut at them has the post's outline as row lines.
    /// </summary>
    private const double AngleSame = 1e-4;   // radians: 7 nm at 70 µm, several database units' rounding

    private double[]? PostCutAngles(BandPt c, double a0, double phi, double from, double to, double[] radii)
    {
        if (_postRings.Count == 0) return null;
        var found = new List<double>();
        foreach (var ring in _postRings)
            foreach (var p in ring)
            {
                double r = (p - c).Len;
                if (!radii.Any(x => Math.Abs(x - r) < 1e-3)) continue;
                double a = Math.IEEERemainder(Math.Atan2(p.Y - c.Y, p.X - c.X) - a0, 2 * Math.PI);
                if (a < 0) a += 2 * Math.PI;
                if (a <= from + AngleSame || a >= to - AngleSame) continue;
                found.Add(a);
            }
        if (found.Count == 0) return null;
        // one vertex angle drawn on several rings differs by the database grid's rounding: one cut, at their mean
        found.Sort();
        var cuts = new List<double>();
        for (int i = 0; i < found.Count;)
        {
            int e = i;
            while (e + 1 < found.Count && found[e + 1] - found[i] < AngleSame) e++;
            cuts.Add(a0 + found.Skip(i).Take(e - i + 1).Average());
            i = e + 1;
        }
        return [.. cuts];
    }

    /// <summary>The post outline's one offset along a chain of chords: every post vertex whose foot lies on a chord at an
    /// offset strictly between <paramref name="lo"/> and <paramref name="hi"/>, when there are at least two and they
    /// agree to a tenth of the depth (a re-flattened chord's sag against the post's own finer chords) (their mean), else null.</summary>
    private double? ChainPostOffset(List<int> run, double lo, double hi)
    {
        if (_postRings.Count == 0) return null;
        var all = new List<double>();
        foreach (int e in run)
        {
            var (a, b, _, _) = _edges[e];
            BandPt s = (b - a).Unit, n = s.Left;
            double len = (b - a).Len;
            foreach (var ring in _postRings)
                foreach (var p in ring)
                {
                    double t = (p - a).Dot(s), o = (p - a).Dot(n);
                    if (t < 0 || t > len || o <= lo + 1e-6 || o >= hi - 1e-6) continue;
                    all.Add(o);
                }
        }
        if (all.Count < 2) return null;
        double mean = all.Average();
        return all.All(o => Math.Abs(o - mean) < 0.1 * (hi - lo)) ? mean : null;
    }

    /// <summary>True when the segment lies along one of the stack's row lines.</summary>
    private static bool OnStackRow(Stack st, BandPt a, BandPt b)
    {
        for (int j = 0; j <= st.Rows; j++)
        {
            BandPt p = SP(st, 0, j), q = SP(st, st.Along, j);
            BandPt d = q - p;
            double l = d.Len;
            if (!(l > 0)) continue;
            double tol = Math.Max(1e-4, (st.Chain >= 0 ? 0.25 : 1e-2) * RowThickness(st, j));
            tol += st.Drift;   // BST-13 — on a near wall an outline drawn parallel to the far edge leaves a row by its drift
            if (Math.Abs(d.Cross(a - p)) / l < tol && Math.Abs(d.Cross(b - p)) / l < tol) return true;
        }
        return false;
    }

    private static double RowThickness(Stack st, int j)
    {
        BandPt dir = (SP(st, st.Along, 0) - SP(st, 0, 0)).Unit;
        double t = double.PositiveInfinity;
        if (j > 0) t = Math.Min(t, Math.Abs((SP(st, 0, j) - SP(st, 0, j - 1)).Cross(dir)));
        if (j < st.Rows) t = Math.Min(t, Math.Abs((SP(st, 0, j + 1) - SP(st, 0, j)).Cross(dir)));
        return t;
    }

    /// <summary>True when the segment's ends both lie on one of the block's radii (a concentric outline chord: its sag
    /// against the block's own chord is far under a row).</summary>
    private static bool OnBlockRow(Block blk, BandPt a, BandPt b)
    {
        double ra = (a - blk.C).Len, rb = (b - blk.C).Len;
        for (int j = 0; j < blk.Radii.Length; j++)
        {
            double t = j == 0 ? blk.Radii[1] - blk.Radii[0] : j == blk.Radii.Length - 1 ? blk.Radii[j] - blk.Radii[j - 1]
                     : Math.Min(blk.Radii[j] - blk.Radii[j - 1], blk.Radii[j + 1] - blk.Radii[j]);
            double tol = Math.Max(1e-4, 2e-2 * t);
            if (Math.Abs(ra - blk.Radii[j]) < tol && Math.Abs(rb - blk.Radii[j]) < tol && AlongRowLine(blk, j, a, b, tol)) return true;
        }
        return false;
    }

    /// <summary>
    /// Whether the chord a–b, both ends at row j's radius, IS that row's line: the row is re-flattened at the block's own
    /// cuts, so a chord of a polygon with other vertices (a round post drawn with its own facets) has both ends on the
    /// radius and still cuts inside the row line between them, across the columns' faces part-way along them. Every cut of
    /// row j inside the chord's angular span must lie on the chord, and each end must lie on the row's line — unless the
    /// chord is under half a column, when the row line is that outline re-flattened, as it is the drawn metal's.
    /// </summary>
    private static bool AlongRowLine(Block blk, int j, BandPt a, BandPt b, double tol)
    {
        double span = blk.Cut[blk.N] - blk.Cut[0];
        double Rel(BandPt p)
        {
            double u = Math.Atan2(p.Y - blk.C.Y, p.X - blk.C.X) - blk.Cut[0];
            u %= 2 * Math.PI;
            return u < 0 ? u + 2 * Math.PI : u;
        }
        double ua = Rel(a), ub = Rel(b);
        if (ua > ub) (ua, ub, a, b) = (ub, ua, b, a);
        // a chord the long way round is not a row's: a block spans less than a turn
        if (ub - ua > Math.PI) return false;
        if (ub - ua <= 0.5 * span / blk.N) return true;
        double angTol = 1e-9;
        for (int k = 0; k <= blk.N; k++)
        {
            double uk = blk.Cut[k] - blk.Cut[0];
            if (uk > ua + angTol && uk < ub - angTol && DistanceToSegment(blk.P(k, j), a, b) >= tol) return false;
        }
        foreach (var (p, u) in new[] { (a, ua), (b, ub) })
        {
            if (u < -angTol || u > span + angTol) continue;            // beyond the block: no row there to be on
            int k = 0;
            while (k < blk.N - 1 && blk.Cut[k + 1] - blk.Cut[0] < u) k++;
            if (DistanceToSegment(p, blk.P(k, j), blk.P(k + 1, j)) >= tol) return false;
        }
        return true;
    }

    private static double DistanceToSegment(BandPt p, BandPt a, BandPt b)
    {
        BandPt d = b - a;
        double len2 = d.Dot(d);
        double t = len2 > 0 ? Math.Clamp((p - a).Dot(d) / len2, 0, 1) : 0;
        return (p - (a + t * d)).Len;
    }
}
