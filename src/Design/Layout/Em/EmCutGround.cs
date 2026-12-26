// Framework-free. No Avalonia, no SkiaSharp.
//
// What the metal of a cut layout is connected to, and the ground a 3D cut pin's stated Return names.
//
// A transistor's emitter leaves on Metal2 where the ground is drawn on Metal1, and that ground seldom reaches under the emitter's face. The
// face's sheet then has nothing to end on. The cut draws the few micrometres missing: a TAB on the return's layer, from under the face to
// the ground beside it, in the solved problem only (the same terms as a gap port's landing rectangle).

using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em3d;
using Clipper2Lib;

namespace CircuitRF.Design.Layout.Em;

/// <summary>The drawn metal of a cut layout on its analysis levels: the separate pieces of each level, joined through the vias.</summary>
internal sealed class EmCutNets
{
    private readonly List<StackupLayer> _levels;
    private readonly Technology? _tech;
    private readonly List<List<Paths64>> _pieces;
    private readonly int[] _first, _parent;
    private readonly HashSet<int> _driven = [];
    private readonly List<LayoutShape> _vias;

    /// <summary>The ground-reference conductors' own node.</summary>
    public int Ground { get; }

    public EmCutNets(IReadOnlyList<LayoutShape> shapes, List<StackupLayer> levels, IReadOnlyList<StackupLayer> stack, Technology? tech)
    {
        _levels = levels;
        _tech = tech;
        var metal = shapes.Where(s => s is not LabelShape and not BitmapShape).ToList();
        _pieces = levels.Select(l => EmCellCutout.Pieces(metal.Where(s => l.DrawingLayers.Contains(s.Layer)))).ToList();
        _first = new int[levels.Count + 1];
        for (int k = 0; k < levels.Count; k++) _first[k + 1] = _first[k] + _pieces[k].Count;
        Ground = _first[^1];
        _parent = [.. Enumerable.Range(0, Ground + 1)];
        _vias = [];

        // Each via joins the pieces under its middle on the two levels it spans (every level when its entry names no span, as the
        // cut's landing check reads it), and the ground when one end is a ground-reference conductor.
        foreach (var via in stack.Where(l => l.Kind == StackupKind.Via && l.DrawingLayers.Count > 0))
        {
            bool toGround = stack.Any(g => g.Kind == StackupKind.Conductor && g.IsGroundReference && (g.Name == via.SpanFromLayer || g.Name == via.SpanToLayer));
            var ends = via.SpanFromLayer is null || via.SpanToLayer is null ? [.. Enumerable.Range(0, levels.Count)]
                     : new[] { levels.FindIndex(l => l.Name == via.SpanFromLayer), levels.FindIndex(l => l.Name == via.SpanToLayer) }.Where(k => k >= 0).ToList();
            foreach (var v in metal.Where(m => via.DrawingLayers.Contains(m.Layer)))
            {
                _vias.Add(v);
                var b = LayoutGeometry.BboxOf(v);
                var hit = ends.SelectMany(k => At(k, new Point64((b.MinX + b.MaxX) / 2, (b.MinY + b.MaxY) / 2))).ToList();
                if (toGround && hit.Count > 0) hit.Add(Ground);
                for (int k = 1; k < hit.Count; k++) _parent[Find(hit[k])] = Find(hit[0]);
            }
        }
    }

    /// <summary>The conductor a piece is part of, through the vias.</summary>
    public int Find(int x) { while (_parent[x] != x) x = _parent[x] = _parent[_parent[x]]; return x; }

    private IEnumerable<int> At(int level, Point64 pt)
    {
        for (int i = 0; i < _pieces[level].Count; i++) if (EmCellCutout.Inside(_pieces[level][i], pt)) yield return _first[level] + i;
    }

    public int LevelOf(LayerKey? layer) => layer is { } lk && EmPinConductor.Of(_tech, lk) is { } on ? _levels.IndexOf(on) : -1;
    public int LevelNamed(string name) => _levels.FindIndex(l => l.Name == name);
    public string NameOf(int level) => _levels[level].Name;

    /// <summary>The piece at a point: on its layer's level, or on any when the layer is no level's.</summary>
    public int? PieceAt(LayerKey? layer, Point64 pt)
    {
        int k = LevelOf(layer);
        return (k >= 0 ? At(k, pt) : Enumerable.Range(0, _levels.Count).SelectMany(j => At(j, pt))).Select(x => (int?)x).FirstOrDefault();
    }

    /// <summary>The pieces that carry a port themselves, whatever they are joined to: never ground for another port's sheet.</summary>
    public void Drive(IEnumerable<int> pieces) => _driven.UnionWith(pieces);

    /// <summary>The nearest piece of <paramref name="level"/> to a point that carries no port: the ground a flat sheet beside the line reaches.</summary>
    public int? NearestGround(int level, Point64 pt)
        => Enumerable.Range(0, _pieces[level].Count).Where(i => !_driven.Contains(_first[level] + i))
                     .OrderBy(i => Distance2(_pieces[level][i], pt)).Select(i => (int?)(_first[level] + i)).FirstOrDefault();

    /// <summary>The piece of <paramref name="level"/> at a point, when it carries no port.</summary>
    public int? GroundUnder(int level, Point64 pt) => At(level, pt).Where(i => !_driven.Contains(i)).Select(i => (int?)i).FirstOrDefault();

    private static double Distance2(Paths64 piece, Point64 p)
    {
        if (EmCellCutout.Inside(piece, p)) return 0;
        double best = double.PositiveInfinity;
        foreach (var ring in piece)
            for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
            {
                double ax = ring[j].X, ay = ring[j].Y, dx = ring[i].X - ax, dy = ring[i].Y - ay, l2 = dx * dx + dy * dy;
                double t = l2 > 0 ? Math.Clamp(((p.X - ax) * dx + (p.Y - ay) * dy) / l2, 0, 1) : 0;
                double ex = ax + t * dx - p.X, ey = ay + t * dy - p.Y;
                best = Math.Min(best, ex * ex + ey * ey);
            }
        return best;
    }

    /// <summary>
    /// The tab that carries <paramref name="level"/>'s ground under a pin's face, and the gap it closes; null when metal is under the face
    /// already, or no ground is within <paramref name="reach"/> along one of the four directions with nothing else in the way.
    /// </summary>
    /// <param name="face">The face, DBU: flat in x or in y.</param>
    /// <param name="outward">The side its line leaves on, quarter turns.</param>
    /// <param name="own">The level the face is on: a level between the two with metal at the face takes the sheet first.</param>
    /// <param name="ground">Whether a piece may be returned through.</param>
    public (Rect64 Tab, long Gap, int Piece)? Tab((long X0, long Y0, long X1, long Y1) face, int outward, int own, int level, long reach,
                                                  Func<int, bool> ground)
    {
        (long X, long Y) o = outward switch { 0 => (1, 0), 1 => (0, 1), 2 => (-1, 0), _ => (0, -1) };
        (long X, long Y) t = (-o.Y, o.X);
        long w = Math.Max(face.X1 - face.X0, face.Y1 - face.Y0), h = w / 2, back = Math.Max(1, w / 4);
        var mid = new Point64((face.X0 + face.X1) / 2, (face.Y0 + face.Y1) / 2);
        Point64 P(long along, long across) => new(mid.X + along * o.X + across * t.X, mid.Y + along * o.Y + across * t.Y);
        long inset = Math.Max(1, w / 100);
        long[] rays = [-h + inset, 0, h - inset];
        for (int k = Math.Min(own, level); k <= Math.Max(own, level); k++)
            if (k != own && rays.Any(a => At(k, P(inset, a)).Any() || At(k, P(-inset, a)).Any())) return null;

        (Rect64, long, int)? best = null;
        for (int i = 0; i < _pieces[level].Count; i++)
        {
            int id = _first[level] + i;
            if (!ground(id)) continue;
            var piece = _pieces[level][i];
            foreach (int dir in new[] { 0, 1, 2, 3 })       // along the line, back under the part, and to each side
            {
                // From the face's own middle or side out to where the piece is whole across the tab.
                bool along = dir < 2;
                long sign = dir is 0 or 2 ? 1 : -1, from = along ? 0 : h;
                long[] at = along ? rays : [inset, w / 2, w - inset];
                Point64 Q(long s, long a) => along ? P(sign * s, a) : P(a, sign * s);
                long far = from;
                foreach (long a in at)
                    far = Entry(piece, s => Q(s, a), from, from + reach) is { } e ? Math.Max(far, e) : long.MaxValue;
                if (far == long.MaxValue || best is { } b && far - from >= b.Item2) continue;
                long end = far + back;
                if (at.Any(a => !EmCellCutout.Inside(piece, Q(end, a)))) continue;
                var (p, q) = dir switch
                {
                    0 => (P(-back, -h), P(Math.Max(end, w), h)),
                    1 => (P(w, -h), P(-end, h)),
                    2 => (P(0, -h), P(w, end)),
                    _ => (P(0, h), P(w, -end)),
                };
                var tab = new Rect64(Math.Min(p.X, q.X), Math.Min(p.Y, q.Y), Math.Max(p.X, q.X), Math.Max(p.Y, q.Y));
                if (Clear(tab, back, level, ground)) best = (tab, far - from, id);
            }
        }
        return best;
    }

    /// <summary>The first distance past <paramref name="from"/> at which a ray is inside <paramref name="piece"/>, or null within the reach.</summary>
    private static long? Entry(Paths64 piece, Func<long, Point64> ray, long from, long to)
    {
        Point64 a = ray(0), b = ray(1);
        long dx = b.X - a.X, dy = b.Y - a.Y;                 // one of the two is 0, the other +1 or -1
        var hits = new List<double>();
        foreach (var ring in piece)
            for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
            {
                double u = dx != 0 ? ring[j].Y - a.Y : ring[j].X - a.X, v = dx != 0 ? ring[i].Y - a.Y : ring[i].X - a.X;
                if (u > 0 == v > 0) continue;
                double f = u / (u - v);
                hits.Add(dx != 0 ? (ring[j].X + f * (ring[i].X - ring[j].X) - a.X) * dx : (ring[j].Y + f * (ring[i].Y - ring[j].Y) - a.Y) * dy);
            }
        foreach (double s in hits.Where(s => s >= from && s <= to).Order())
            if (EmCellCutout.Inside(piece, ray((long)Math.Ceiling(s) + 1))) return (long)Math.Ceiling(s);
        return null;
    }

    /// <summary>Whether <paramref name="tab"/> stays <paramref name="space"/> from every piece of its level that is not ground, and off every via
    /// that is not on ground there.</summary>
    private bool Clear(Rect64 tab, long space, int level, Func<int, bool> ground)
    {
        var grown = new Rect64(tab.left - space, tab.top - space, tab.right + space, tab.bottom + space);
        for (int i = 0; i < _pieces[level].Count; i++)
            if (!ground(_first[level] + i) && Clipper.RectClip(grown, _pieces[level][i]).Count > 0) return false;
        foreach (var v in _vias)
        {
            var b = LayoutGeometry.BboxOf(v);
            if (b.MaxX < grown.left || b.MinX > grown.right || b.MaxY < grown.top || b.MinY > grown.bottom) continue;
            if (!At(level, new Point64((b.MinX + b.MaxX) / 2, (b.MinY + b.MaxY) / 2)).Any(ground)) return false;
        }
        return true;
    }
}
