// The walls of thick metal — PlanarThickMetal.cs says where they come from; this fills, loads and excites them.
//
// WHAT IS INTEGRATED. Every support is a flat polygon, level or upright. The kernel between two of them is split into
//
//   • its static direct term and the static images in the dielectric interfaces near it, each c/(4π|r − r′|) with r mirrored
//     in one interface: closed form over the inner polygon, clustered Gauss over the outer one, once per mesh;
//   • the rest, a smooth function of the lateral distance, tabulated per pair of heights each frequency. A wall is a metal
//     thickness high, so its remainder is the mean of the remainders at its bottom and top edge.
//
// The coefficients are the k → ∞ limits of the layered kernel, so the two parts add to it exactly. Pairs further apart than a
// few supports take the whole kernel on a handful of points.
//
// WHAT IS LEFT OUT. The current running up a wall enters through its charge and its loss, not through the vector potential:
// a metal thickness is k·t ≈ 1e-3 of a wave. The current along a wall and a via's vertical current do meet: PlanarThickVias.cs.
//
// THE METAL. The faces couple through it: Z11 = η·coth(γt), Z12 = η·csch(γt), which is 1/(σt) for the pair at DC. A wall
// carries only what that slab leaves out. With k_n = (2n+1)π/t and one tangential field on all three sides of its end,
//     a = (8σ/t)·Σ 1/(k_n²·√(k_n²+γ²))   the wall's own current        b = (8σ/t)·Σ 1/(k_n²+γ²)^(3/2)   what the faces lose
// the wall's admittance is a − b/2, and b/4 comes off each face beside it. RESOLVED.md, "Thick metal", has the measurement.

using System.Numerics;
using NumFlat;

namespace CircuitRF.Engine.Mom;

/// <summary>Where a thick solve's conductor loss went, W.</summary>
public sealed record PlanarThickPower(double FacesW, double WallsW);

/// <summary>One thick mesh's geometry integrals, its rows of the matrix, its metal and its static charge.</summary>
internal sealed partial class PlanarThickFill
{
    private const double Inv4Pi = 1.0 / (4.0 * Math.PI);

    /// <summary>Centre distance over the larger diameter below which a pair is integrated on clustered panels, then in closed
    /// form on plain Gauss points; past the second it is a point rule on the whole kernel.</summary>
    private const double TouchingRatio = 1.3;
    internal const double NearRatio = 3.0;

    public PlanarThickMesh Mesh { get; }
    private readonly PlanarFillSettings _st;

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // Supports, and the halves of every unknown on them
    // ══════════════════════════════════════════════════════════════════════════════════════════

    private sealed class Support
    {
        public bool Upright;
        public required EmPoint[] Ring;          // (x, y), or (s, z) on a wall whose s runs along T from O
        public double Z, Ox, Oy, Tx, Ty;
        public double Cu, Cv, Area, Diam, ExtU, ExtV;
        public double X, Y, Zc;
        public int Class, Index;
        public Rule[] Rules = new Rule[4];

        public void At(double u, double v, out double x, out double y, out double z)
        {
            if (Upright) { x = Ox + Tx * u; y = Oy + Ty * u; z = v; }
            else { x = u; y = v; z = Z; }
        }
    }

    private readonly record struct Rule(double[] U, double[] V, double[] W);

    /// <summary>One half of one unknown on one support: ∇·f there, and f over φ = (1, u − cu, v − cv).</summary>
    private readonly record struct Half(int Unknown, int Support, double Div, double X0, double X1, double X2,
                                        double Y0, double Y1, double Y2)
    {
        public bool Carries => X0 != 0 || X1 != 0 || X2 != 0 || Y0 != 0 || Y1 != 0 || Y2 != 0;
    }

    private readonly List<Support> _supports = [];
    private readonly Dictionary<(double, long, long, long, long), int> _bySheet = [];
    private readonly List<Half>[] _on;                       // per support, every unknown's halves
    private readonly List<Half>[] _of;                       // per unknown
    private readonly int[] _wallSupports;                    // the supports a wall unknown stands on
    private readonly List<int>[] _panelSupports;
    private readonly LayerStack _stack;

    // one class per (upright, bottom, top)
    private readonly List<(bool Upright, double Lo, double Hi)> _classes = [];

    public PlanarThickFill(PlanarThickMesh mesh, LayerStack stack, PlanarFillSettings settings)
    {
        Mesh = mesh; _stack = stack; _st = settings;
        var fm = PlanarLocalGridFill.ForFill(mesh.Faces);
        int nf = fm.Bases.Count, n = mesh.UnknownCount;
        _of = new List<Half>[n];
        for (int i = 0; i < n; i++) _of[i] = [];

        for (int i = 0; i < nf; i++)
        {
            var b = fm.Bases[i];
            if (b.Direction != PlanarBasisDirection.Z)
            {
                var (p, q) = PlanarBasisFunctions.HalfSupports(fm, b);
                AddFace(i, p, fm.Cells[p.CellIndex].LayerIndex);
                AddFace(i, q, fm.Cells[q.CellIndex].LayerIndex);
            }
            else if (b.IsWall)
                foreach (var foot in PlanarBasisFunctions.WallFeet(fm, b)) AddFace(i, foot, fm.Cells[foot.CellIndex].LayerIndex);
            else
            {
                var (p, q) = PlanarBasisFunctions.Halves(fm, b);
                foreach (var h in new[] { p, q })
                {
                    if (h.Sign == 0) continue;
                    var c = fm.Cells[h.CellIndex];
                    int s = Level(PlanarThickMesh.RingOf(c), mesh.Levels.Of(c.LayerIndex));
                    _of[i].Add(new Half(i, s, h.Sign / _supports[s].Area, 0, 0, 0, 0, 0, 0));
                }
            }
        }

        _panelSupports = new List<int>[mesh.Panels.Count];
        for (int k = 0; k < mesh.Panels.Count; k++) _panelSupports[k] = Upright(mesh.Panels[k]);

        for (int k = 0; k < mesh.WallUnknowns.Count; k++)
        {
            var w = mesh.WallUnknowns[k];
            var a = mesh.Panels[w.PanelA]; var b = mesh.Panels[w.PanelB];
            if (w.Kind == PlanarWallUnknownKind.Along)
            {
                var (atEndA, atEndB) = Joint(a, b);
                AddAlong(nf + k, w.PanelA, atEndA, +1);
                AddAlong(nf + k, w.PanelB, atEndB, -1);
                continue;
            }
            var cell = mesh.Sheet.Cells[a.Cell];
            double z = w.Kind == PlanarWallUnknownKind.FoldBottom ? a.ZLo : a.ZHi;
            AddFace(nf + k, PlanarBasisFunctions.BandHalf(a.Cell, cell, a.Start, a.End, +1.0, null), z);
            foreach (int s in _panelSupports[w.PanelA]) _of[nf + k].Add(new Half(nf + k, s, -1.0 / a.Area, 0, 0, 0, 0, 0, 0));
        }

        StaticSurfaces();
        for (int i = 0; i < _supports.Count; i++) _supports[i].Index = i;
        _on = new List<Half>[_supports.Count];
        for (int s = 0; s < _on.Length; s++) _on[s] = [];
        foreach (var list in _of) foreach (var h in list) _on[h.Support].Add(h);
        var wall = new SortedSet<int>();
        for (int i = nf; i < n; i++) foreach (var h in _of[i]) wall.Add(h.Support);
        _wallSupports = [.. wall];
        _pairs = BuildClassPairs();
        _cuts = Cuts();
        _metal = BuildMetal(fm);
    }

    private void AddFace(int unknown, PlanarBasisHalf h, int level) => AddFace(unknown, h, Mesh.Levels.Of(level));

    private void AddFace(int unknown, PlanarBasisHalf h, double z)
    {
        int s = Level(h.Ring, z);
        var p = _supports[s];
        var (x, y) = h.Current.At(p.Cu, p.Cv);
        _of[unknown].Add(new Half(unknown, s, h.Divergence, x, h.Current.Mxx, h.Current.Mxy, y, h.Current.Myx, h.Current.Myy));
    }

    /// <summary>Current along panel <paramref name="k"/> to (+1) or from (−1) its joint, as a ramp that is 1 A there.</summary>
    private void AddAlong(int unknown, int k, bool jointAtEnd, int sign)
    {
        var p = Mesh.Panels[k];
        double len = p.Length, high = p.ZHi - p.ZLo, dir = jointAtEnd ? sign : -sign, slope = (jointAtEnd ? 1 : -1) / len;
        foreach (int s in _panelSupports[k])
        {
            var q = _supports[s];
            double c = dir * (jointAtEnd ? q.Cu / len : 1 - q.Cu / len) / high, g = dir * slope / high;
            _of[unknown].Add(new Half(unknown, s, sign / p.Area, c * q.Tx, g * q.Tx, 0, c * q.Ty, g * q.Ty, 0));
        }
    }

    private static (bool AtEndA, bool AtEndB) Joint(PlanarWallPanel a, PlanarWallPanel b)
    {
        static double D(EmPoint p, EmPoint q) => (p.X - q.X) * (p.X - q.X) + (p.Y - q.Y) * (p.Y - q.Y);
        double best = double.PositiveInfinity; var r = (false, false);
        foreach (bool ea in new[] { true, false })
            foreach (bool eb in new[] { false, true })
            {
                double d = D(ea ? a.End : a.Start, eb ? b.End : b.Start);
                if (d < best) { best = d; r = (ea, eb); }
            }
        return r;
    }

    private static (double, long, long, long, long) KeyOf(Support s, double z)
    {
        static long Q(double v) => (long)Math.Round(v * 1e12);
        return (z, Q(s.Cu), Q(s.Cv), Q(s.ExtU), Q(s.ExtV));
    }

    private int Find(EmPoint[] ring, double z) => _bySheet.GetValueOrDefault(KeyOf(Make(ring, false, z), z), -1);

    private int Level(IReadOnlyList<EmPoint> ring, double z)
    {
        var s = Make([.. ring], false, z);
        var key = KeyOf(s, z);
        if (_bySheet.TryGetValue(key, out int k)) return k;
        s.Z = z; s.X = s.Cu; s.Y = s.Cv; s.Zc = z;
        s.Class = ClassOf(false, z, z);
        _supports.Add(s);
        return _bySheet[key] = _supports.Count - 1;
    }

    /// <summary>A panel, cut where a dielectric interface crosses it so that each piece lies in one layer.</summary>
    private List<int> Upright(PlanarWallPanel p)
    {
        var cuts = new List<double> { p.ZLo, p.ZHi };
        foreach (double zi in _stack.InterfaceZ) if (zi > p.ZLo + 1e-12 && zi < p.ZHi - 1e-12) cuts.Add(zi);
        cuts.Sort();
        var r = new List<int>();
        for (int i = 0; i + 1 < cuts.Count; i++)
        {
            double lo = cuts[i], hi = cuts[i + 1], len = p.Length;
            var s = Make([new(0, lo), new(len, lo), new(len, hi), new(0, hi)], true, 0);
            s.Upright = true; s.Ox = p.Start.X; s.Oy = p.Start.Y;
            s.Tx = (p.End.X - p.Start.X) / len; s.Ty = (p.End.Y - p.Start.Y) / len;
            s.At(s.Cu, s.Cv, out s.X, out s.Y, out s.Zc);
            s.Class = ClassOf(true, lo, hi);
            _supports.Add(s);
            r.Add(_supports.Count - 1);
        }
        return r;
    }

    private static Support Make(EmPoint[] ring, bool upright, double z)
    {
        double a = 0, cx = 0, cy = 0, ox = ring[0].X, oy = ring[0].Y;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
        {
            double c = (ring[j].X - ox) * (ring[i].Y - oy) - (ring[i].X - ox) * (ring[j].Y - oy);
            a += c; cx += c * (ring[j].X + ring[i].X - 2 * ox); cy += c * (ring[j].Y + ring[i].Y - 2 * oy);
        }
        if (a < 0) Array.Reverse(ring);
        double d = 0;
        foreach (var p in ring) foreach (var q in ring) d = Math.Max(d, Math.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Y - q.Y) * (p.Y - q.Y)));
        return new Support
        {
            Ring = ring, Upright = upright, Z = z, Area = Math.Abs(a) / 2, Cu = ox + cx / (3 * a), Cv = oy + cy / (3 * a), Diam = d,
            ExtU = ring.Max(p => p.X) - ring.Min(p => p.X), ExtV = ring.Max(p => p.Y) - ring.Min(p => p.Y),
        };
    }

    private int ClassOf(bool upright, double lo, double hi)
    {
        int k = _classes.IndexOf((upright, lo, hi));
        if (k >= 0) return k;
        _classes.Add((upright, lo, hi));
        return _classes.Count - 1;
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // The static terms of a pair of heights
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>One closed-form term: |r − r′| with r mirrored in <see cref="Plane"/> (NaN: not mirrored).
    /// <see cref="Vector"/> says whether the vector kernel has it as well as the scalar one.</summary>
    private readonly record struct Term(double Plane, int Interface, bool Vector);

    /// <summary>Between two classes: the layer both touch (or the two nearest, when they share none) and the static terms.</summary>
    private sealed record ClassPair(int RegionA, int RegionB, Term[] Terms);

    private readonly ClassPair[,] _pairs;

    private (int Lo, int Hi) RegionsOf(int cls)
    {
        var (upright, lo, hi) = _classes[cls];
        if (upright) { int r = _stack.RegionOf(0.5 * (lo + hi)); return (r, r); }
        int up = _stack.RegionOf(lo);
        return (up > 0 && lo == _stack.InterfaceZ[up - 1] && !_stack.IsWall(up - 1) ? up - 1 : up, up);
    }

    private ClassPair[,] BuildClassPairs()
    {
        double reach = 0;
        foreach (var s in _supports) reach = Math.Max(reach, s.Diam);
        bool magnetic = false;
        for (int r = 0; r < _stack.RegionCount; r++) magnetic |= _stack.MaterialOfRegion(r).MuR != 1.0;

        int n = _classes.Count;
        var t = new ClassPair[n, n];
        for (int a = 0; a < n; a++)
            for (int b = 0; b < n; b++)
            {
                var (al, ah) = RegionsOf(a); var (bl, bh) = RegionsOf(b);
                int ra = Math.Min(ah, bh), rb = ra;
                if (ra < Math.Max(al, bl)) (ra, rb) = al > bh ? (al, bh) : (ah, bl);
                var terms = new List<Term> { new(double.NaN, -1, true) };
                if (ra == rb)
                    for (int i = 0; i < _stack.InterfaceZ.Count; i++)
                    {
                        double zi = _stack.InterfaceZ[i];
                        double depth = Math.Abs(_classes[a].Lo + _classes[a].Hi - 2 * zi) / 2 + Math.Abs(_classes[b].Lo + _classes[b].Hi - 2 * zi) / 2;
                        if (depth > reach) continue;
                        bool wall = (i == 0 && _stack.IsWall(0)) || (i == _stack.LayerCount && _stack.IsWall(_stack.RegionCount - 1));
                        terms.Add(new Term(zi, i, wall || magnetic));
                    }
                t[a, b] = new ClassPair(ra, rb, [.. terms]);
            }
        return t;
    }

    /// <summary>The k → ∞ coefficients of a class pair's terms in one medium.</summary>
    private static Complex[] Coefficients(LayerStack st, bool scalar, ClassPair cp)
    {
        Complex P(int r) => InteriorStaticGreens.Weight(st, scalar, r);
        Complex Through(int from, int to) => 2.0 * P(from) / (P(from) + P(to));
        var c = new Complex[cp.Terms.Length];
        int r = cp.RegionA;
        for (int k = 0; k < c.Length; k++)
        {
            int i = cp.Terms[k].Interface;
            if (i < 0)
            {
                Complex v = 1.0 / P(cp.RegionB);
                for (int q = cp.RegionB; q < cp.RegionA; q++) v *= Through(q, q + 1);
                for (int q = cp.RegionB; q > cp.RegionA; q--) v *= Through(q, q - 1);
                c[k] = v;
                continue;
            }
            Complex w = 1.0 / P(r);
            if (i < r)
            {
                for (int q = r; q > i + 1; q--) w *= Through(q, q - 1) * Through(q - 1, q);
                w *= i == 0 && st.IsWall(0) ? (st.Bottom.Kind == TerminationKind.Pmc ? 1.0 : -1.0)
                                            : InteriorStaticGreens.InterfaceCoefficient(st, scalar, i);
            }
            else
            {
                for (int q = r; q < i; q++) w *= Through(q, q + 1) * Through(q + 1, q);
                w *= i == st.LayerCount && st.IsWall(st.RegionCount - 1) ? (st.Top.Kind == TerminationKind.Pmc ? 1.0 : -1.0)
                                                                         : -InteriorStaticGreens.InterfaceCoefficient(st, scalar, i);
            }
            c[k] = w;
        }
        return c;
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // Moments of 1/|r − r′| over a near pair
    // ══════════════════════════════════════════════════════════════════════════════════════════

    private static readonly double[] Clustered = [0, 0.03, 0.15, 0.5, 0.85, 0.97, 1];
    private static readonly double[] Plain = [0, 1];

    private static Rule RuleOf(Support s, int kind)
    {
        lock (s.Rules)
        {
            if (s.Rules[kind].U is not null) return s.Rules[kind];
            int nu = kind == 2 ? 2 : 3;
            var edges = kind == 0 ? Clustered : Plain;
            var (gx, gw) = Legendre.Nodes(nu);
            var p = new List<(double X, double W)>();
            for (int i = 0; i + 1 < edges.Length; i++)
                for (int k = 0; k < nu; k++)
                    p.Add((0.5 * (edges[i] + edges[i + 1]) + 0.5 * (edges[i + 1] - edges[i]) * gx[k], 0.5 * (edges[i + 1] - edges[i]) * gw[k]));
            var u = new List<double>(); var v = new List<double>(); var w = new List<double>();
            var r = s.Ring;
            int quads = r.Length == 4 ? 1 : r.Length - 2;
            for (int q = 0; q < quads; q++)
            {
                var (a, b, c, d) = r.Length == 4 ? (r[0], r[1], r[2], r[3]) : (r[0], r[q + 1], r[q + 2], r[q + 2]);
                foreach (var (x, wx) in p)
                    foreach (var (y, wy) in p)
                    {
                        double n0 = (1 - x) * (1 - y), n1 = x * (1 - y), n2 = x * y, n3 = (1 - x) * y;
                        double xu = (1 - y) * (b.X - a.X) + y * (c.X - d.X), xv = (1 - y) * (b.Y - a.Y) + y * (c.Y - d.Y);
                        double yu = (1 - x) * (d.X - a.X) + x * (c.X - b.X), yv = (1 - x) * (d.Y - a.Y) + x * (c.Y - b.Y);
                        double jac = Math.Abs(xu * yv - xv * yu);
                        if (jac == 0) continue;
                        u.Add(n0 * a.X + n1 * b.X + n2 * c.X + n3 * d.X);
                        v.Add(n0 * a.Y + n1 * b.Y + n2 * c.Y + n3 * d.Y);
                        w.Add(wx * wy * jac);
                    }
            }
            return s.Rules[kind] = new Rule([.. u], [.. v], [.. w]);
        }
    }

    /// <summary>∫∫ φ_p(r) φ_q(r′)/|r − r′| over a × b, r mirrored in <paramref name="plane"/> when that is a height. One value
    /// (φ = 1), or the nine row-major ones.</summary>
    private static void Moments(Support a, Support b, double plane, bool touching, Span<double> m)
    {
        // the smaller one is the outer: the larger one's edges are what the integrand varies with
        bool swap = a.Diam > b.Diam || a.Diam == b.Diam && a.Index > b.Index;     // one number per pair, in either order
        var o = swap ? b : a; var i = swap ? a : b;
        var rule = RuleOf(o, touching ? 0 : 1);
        bool full = m.Length > 1, mirrored = !double.IsNaN(plane);
        m.Clear();
        for (int k = 0; k < rule.W.Length; k++)
        {
            double u = rule.U[k], v = rule.V[k], w = rule.W[k];
            o.At(u, v, out double x, out double y, out double z);
            if (mirrored) z = 2 * plane - z;
            double lu, lv, off;
            if (i.Upright)
            {
                double dx = x - i.Ox, dy = y - i.Oy;
                lu = dx * i.Tx + dy * i.Ty; lv = z; off = Math.Abs(dx * i.Ty - dy * i.Tx);
            }
            else { lu = x; lv = y; off = Math.Abs(z - i.Z); }
            var (i0, iu, iv) = PolygonIntegrals.InverseMomentsAtOffset(i.Ring, lu, lv, off);
            if (!full) { m[0] += w * i0; continue; }
            iu += (lu - i.Cu) * i0; iv = i.Upright ? 0 : iv + (lv - i.Cv) * i0;
            double p1 = w * (u - o.Cu), p2 = o.Upright ? 0 : w * (v - o.Cv);
            if (!swap)
            {
                m[0] += w * i0; m[1] += w * iu; m[2] += w * iv;
                m[3] += p1 * i0; m[4] += p1 * iu; m[5] += p1 * iv;
                m[6] += p2 * i0; m[7] += p2 * iu; m[8] += p2 * iv;
            }
            else
            {
                m[0] += w * i0; m[3] += w * iu; m[6] += w * iv;
                m[1] += p1 * i0; m[4] += p1 * iu; m[7] += p1 * iv;
                m[2] += p2 * i0; m[5] += p2 * iu; m[8] += p2 * iv;
            }
        }
    }

    /// <summary>The depths of a film's reflections that the cells here do not resolve, shallowest first; none where the stack has no layer
    /// thinner than a cell. A plate's edge wall stands on such a film, and a few points on a cell cannot see a peak as narrow as it.</summary>
    private double[] Film => _film ??= FilmDepths();
    private double[]? _film;

    private double[] FilmDepths()
    {
        double widest = _supports.Max(s => s.Diam);
        return _stack.Layers.Count == 0 || _stack.Layers.Min(l => l.ThicknessM) >= 0.5 * widest ? []
             : [.. PlanarKernelSet.StaticDepths(_stack).TakeWhile(d => d < widest)];
    }

    /// <summary>∫∫ dS dS′/√(ρ² + depth²) over a near pair, ρ in the plane: a wall counts as its line times its height, because the images of a
    /// wall's heights share their depths and differ only in how strong they are.</summary>
    private static double FilmMoment(Support a, Support b, double depth, bool touching)
    {
        bool swap = a.Diam > b.Diam || a.Diam == b.Diam && a.Index > b.Index;
        var o = swap ? b : a; var i = swap ? a : b;
        int few = ShallowImageCore.SmoothNodes(depth, o.Diam);
        double sum = 0;
        void At(double x, double y, double w)
        {
            if (!i.Upright) { sum += w * PolygonIntegrals.InverseAtOffset(i.Ring, x, y, depth); return; }
            double dx = x - i.Ox, dy = y - i.Oy, s = dx * i.Tx + dy * i.Ty, off = dx * i.Ty - dy * i.Tx, e = Math.Sqrt(off * off + depth * depth);
            sum += w * i.ExtV * (Math.Asinh((i.ExtU - s) / e) + Math.Asinh(s / e));
        }
        if (o.Upright)
        {
            var (g, gw) = Legendre.Nodes(few > 0 ? few : 4);
            var edges = touching && few == 0 ? Clustered : Plain;
            for (int k = 0; k + 1 < edges.Length; k++)
                for (int q = 0; q < g.Length; q++)
                {
                    double half = 0.5 * (edges[k + 1] - edges[k]) * o.ExtU, u = edges[k] * o.ExtU + half * (1 + g[q]);
                    At(o.Ox + o.Tx * u, o.Oy + o.Ty * u, half * gw[q] * o.ExtV);
                }
            return sum;
        }
        var rule = RuleOf(o, touching && few == 0 ? 0 : 1);
        for (int k = 0; k < rule.W.Length; k++) At(rule.U[k], rule.V[k], rule.W[k]);
        return sum;
    }

    private static double Separation(Support a, Support b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Zc - b.Zc;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    /// <summary>The near pairs of one support, with their moments: term after term, nine values where the vector kernel has
    /// the term and one where only the scalar has.</summary>
    private sealed record NearRow(int[] Support, bool[] Touching, int[] Start, double[] Moments);

    private NearRow BuildNear(int a, int count, bool vector)
    {
        var sa = _supports[a];
        var idx = new List<int>(); var touch = new List<bool>(); var start = new List<int>(); var data = new List<double>();
        Span<double> m = stackalloc double[9];
        for (int b = 0; b < count; b++)
        {
            var sb = _supports[b];
            double ratio = Separation(sa, sb) / Math.Max(sa.Diam, sb.Diam);
            if (ratio > NearRatio) continue;
            idx.Add(b); touch.Add(ratio < TouchingRatio); start.Add(data.Count);
            foreach (var t in _pairs[sa.Class, sb.Class].Terms)
            {
                var part = m[..(vector && t.Vector ? 9 : 1)];
                Moments(sa, sb, t.Plane, ratio < TouchingRatio, part);
                foreach (double v in part) data.Add(v);
            }
            foreach (double d in Film) data.Add(FilmMoment(sa, sb, d, ratio < TouchingRatio));
        }
        return new NearRow([.. idx], [.. touch], [.. start], [.. data]);
    }

    private NearRow[]? _near;

    /// <summary>The near pairs of every support a wall unknown stands on, built once.</summary>
    private NearRow[] Near()
    {
        if (_near is not null) return _near;
        var r = new NearRow[_wallSupports.Length];
        PlanarFill.ForRowsOf(_st, r.Length, k => r[k] = BuildNear(_wallSupports[k], _supports.Count, vector: true));
        return _near = r;
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // The rest of the kernel, tabulated against lateral distance
    // ══════════════════════════════════════════════════════════════════════════════════════════

    private const int Knots = 480;

    /// <summary>A kernel per class pair: the static coefficients, the smooth remainder, and the whole for far pairs.</summary>
    private sealed class Table(double scale, double step, Complex[,][] coefficient, Complex[,][] remainder, Complex[,][] whole, Complex[,][]? film)
    {
        /// <summary>The amplitude at each of <see cref="PlanarThickFill.Film"/>'s depths, which the remainder leaves out.</summary>
        public Complex[,][]? Film => film;
        public Complex[,][] Coefficient => coefficient;
        public Complex Remainder(int a, int b, double rho) => At(remainder[a, b], rho);
        public Complex Whole(int a, int b, double rho) => At(whole[a, b], rho);

        private Complex At(Complex[] v, double rho) => Interpolated(v, rho, scale, step);
    }

    /// <summary>A function tabulated on <see cref="RadialGrid"/>, by the cubic through its four nearest knots.</summary>
    private static Complex Interpolated(Complex[] v, double rho, double scale, double step)
    {
        double x = Math.Asinh(rho / scale) / step;
        int i = Math.Clamp((int)x - 1, 0, v.Length - 4);
        double t = x - i;
        double t0 = t, t1 = t - 1, t2 = t - 2, t3 = t - 3;
        return v[i] * (-t1 * t2 * t3 / 6) + v[i + 1] * (t0 * t2 * t3 / 2) + v[i + 2] * (-t0 * t1 * t3 / 2) + v[i + 3] * (t0 * t1 * t2 / 6);
    }

    /// <summary>The lateral distances the tables are on: even steps up to a fraction of a wall's height, even ratios past it.</summary>
    private (double Scale, double Step, double[] Rho) RadialGrid()
    {
        double high = double.PositiveInfinity, x0 = double.PositiveInfinity, x1 = double.NegativeInfinity, y0 = x0, y1 = x1;
        foreach (var p in Mesh.Panels) high = Math.Min(high, p.ZHi - p.ZLo);
        foreach (var s in _supports)
        {
            x0 = Math.Min(x0, s.X - s.Diam); x1 = Math.Max(x1, s.X + s.Diam);
            y0 = Math.Min(y0, s.Y - s.Diam); y1 = Math.Max(y1, s.Y + s.Diam);
        }
        double scale = 0.25 * high, far = Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));
        double step = Math.Asinh(far / scale) / (Knots - 3);
        var rho = new double[Knots];
        for (int i = 0; i < Knots; i++) rho[i] = Math.Max(scale * Math.Sinh(i * step), 1e-3 * scale);
        return (scale, step, rho);
    }

    /// <summary>Where up a wall the rest of the kernel is averaged. Its two ends are enough where that rest is smooth over the wall's height.
    /// Beside a film much thinner than the wall it is not: the film's own reflections peak at the end that touches it, which would then
    /// count for half the wall, and a plate's edge would hold a good part of the plate's charge.</summary>
    private static (double Z, double W)[] UpTheWall(LayerStack medium, bool scalar, double lo, double hi)
    {
        if (!(hi > lo)) return [(lo, 1.0)];
        if (!scalar || !medium.Layers.Any(l => l.ThicknessM < 0.5 * (hi - lo))) return [(lo, 0.5), (hi, 0.5)];
        double[] cuts = [0, 0.04, 0.2, 0.8, 0.96, 1];
        var (x, w) = Legendre.Nodes(2);
        return [.. Enumerable.Range(0, cuts.Length - 1).SelectMany(i => x.Select((u, k) =>
            (lo + (hi - lo) * (cuts[i] + 0.5 * (1 + u) * (cuts[i + 1] - cuts[i])), 0.5 * w[k] * (cuts[i + 1] - cuts[i]))))];
    }

    /// <param name="peaked">The part of the kernel that varies quickly up a wall, cheap at any two heights. The rest is then taken at the walls'
    /// ends and is linear between them.</param>
    private Table BuildTable(LayerStack medium, bool scalar, Func<double, double, Func<double, Complex>> kernel,
                             Func<double, double, Func<double, Complex>?>? peaked = null, bool film = false)
    {
        var (scale, step, rho) = RadialGrid();
        int n = _classes.Count;
        var up = _classes.Select(c => UpTheWall(medium, scalar, c.Lo, c.Hi)).ToArray();
        var heights = up.SelectMany(c => c.Select(q => q.Z)).Distinct().OrderBy(z => z).ToArray();
        Complex[,][] AtHeights(double[] z, Func<double, double, Func<double, Complex>> f)
        {
            var wanted = new List<(int I, int J)>();
            for (int i = 0; i < z.Length; i++) for (int j = i; j < z.Length; j++) wanted.Add((i, j));
            var made = new Complex[z.Length, z.Length][];
            PlanarFill.ForRowsOf(_st, wanted.Count, w =>
            {
                var (i, j) = wanted[w];
                var g = f(z[i], z[j]);
                var v = new Complex[Knots];
                for (int k = 0; k < Knots; k++) v[k] = g(rho[k]);
                made[i, j] = made[j, i] = v;
            }, serialAtOrBelow: 1);
            return made;
        }

        var ends = _classes.SelectMany(c => new[] { c.Lo, c.Hi }).Distinct().OrderBy(z => z).ToArray();
        Complex[,][] raw;
        if (heights.Length > ends.Length && peaked?.Invoke(ends[0], ends[0]) is not null)
        {
            var rest = AtHeights(ends, (a, b) => { var (all, quick) = (kernel(a, b), peaked(a, b)!); return r => all(r) - quick(r); });
            (int Lo, int Hi, double T) Between(double z)
            {
                int hi = Array.FindIndex(ends, e => e >= z);
                return ends[hi] == z ? (hi, hi, 0) : (hi - 1, hi, (z - ends[hi - 1]) / (ends[hi] - ends[hi - 1]));
            }
            raw = AtHeights(heights, (a, b) => peaked(a, b)!);
            for (int i = 0; i < heights.Length; i++)
                for (int j = i; j < heights.Length; j++)
                {
                    var (p, q) = (Between(heights[i]), Between(heights[j]));
                    foreach (var (u, wu) in new[] { (p.Lo, 1 - p.T), (p.Hi, p.T) })
                        foreach (var (w, ww) in new[] { (q.Lo, 1 - q.T), (q.Hi, q.T) })
                            if (wu * ww != 0)
                                for (int k = 0; k < Knots; k++) raw[i, j][k] += wu * ww * rest[u, w][k];
                }
        }
        else raw = AtHeights(heights, kernel);

        var images = film && Film.Length > 0 ? new Complex[n, n][] : null;
        var coef = new Complex[n, n][]; var rem = new Complex[n, n][]; var whole = new Complex[n, n][];
        for (int a = 0; a < n; a++)
            for (int b = 0; b < n; b++)
            {
                var cp = _pairs[a, b];
                var c = coef[a, b] = Coefficients(medium, scalar, cp);
                var r = rem[a, b] = new Complex[Knots]; var full = whole[a, b] = new Complex[Knots];
                foreach (var (za, wa) in up[a])
                    foreach (var (zb, wb) in up[b])
                    {
                        double weight = wa * wb;
                        var v = raw[Array.IndexOf(heights, za), Array.IndexOf(heights, zb)];
                        for (int k = 0; k < Knots; k++)
                        {
                            Complex s = v[k];
                            full[k] += weight * s;
                            for (int t = 0; t < c.Length; t++)
                            {
                                double d = double.IsNaN(cp.Terms[t].Plane) ? za - zb : za + zb - 2 * cp.Terms[t].Plane;
                                s -= c[t] * (Inv4Pi / Math.Sqrt(rho[k] * rho[k] + d * d));
                            }
                            r[k] += weight * s;
                        }
                    }
            }
        if (images is not null)
        {
            // what is left of the static kernel once this pair's own terms are out of it, at each height, then averaged like the rest
            var pairs = Enumerable.Range(0, n * n).Where(k => k / n <= k % n).ToArray();
            var depths = PlanarKernelSet.StaticDepths(medium);
            PlanarFill.ForRowsOf(_st, pairs.Length, k =>
            {
                int a = pairs[k] / n, b = pairs[k] % n;
                var cp = _pairs[a, b]; var c = coef[a, b];
                var f = new Complex[Film.Length];
                foreach (var (za, wa) in up[a])
                    foreach (var (zb, wb) in up[b])
                    {
                        var known = new List<StaticImage>();
                        for (int t = 0; t < c.Length; t++)
                        {
                            double d = Math.Abs(double.IsNaN(cp.Terms[t].Plane) ? za - zb : za + zb - 2 * cp.Terms[t].Plane);
                            if (d > 1e-15) known.Add(new StaticImage(c[t], d));
                        }
                        var got = InteriorStaticImages.FitScalarAt(medium, Math.Max(za, zb), Math.Min(za, zb), depths, known);
                        for (int d = 0; d < f.Length && d < got.Count; d++) f[d] += wa * wb * got[d].Amplitude;
                    }
                foreach (var r in a == b ? new[] { rem[a, b] } : [rem[a, b], rem[b, a]])
                    for (int q = 0; q < Knots; q++)
                        for (int d = 0; d < f.Length; d++) r[q] -= f[d] * (Inv4Pi / Math.Sqrt(rho[q] * rho[q] + Film[d] * Film[d]));
                images[a, b] = images[b, a] = f;
            }, serialAtOrBelow: 1);
        }
        return new Table(scale, step, coef, rem, whole, images);
    }

    /// <summary>∫∫ G_q over a near pair, and ∫∫ φφ G_A when <paramref name="v"/> has room for it.</summary>
    private Complex NearEntry(Support a, Support b, bool touching, ReadOnlySpan<double> moments, bool stored, Table q, Table? va, Span<Complex> v)
    {
        var terms = _pairs[a.Class, b.Class].Terms;
        var cq = q.Coefficient[a.Class, b.Class]; var ca = va?.Coefficient[a.Class, b.Class];
        Complex p = Complex.Zero;
        int at = 0;
        for (int t = 0; t < terms.Length; t++)
        {
            p += cq[t] * (Inv4Pi * moments[at]);
            bool nine = stored && terms[t].Vector;
            if (nine && ca is not null) for (int k = 0; k < 9; k++) v[k] += ca[t] * (Inv4Pi * moments[at + k]);
            at += nine ? 9 : 1;
        }
        if (q.Film?[a.Class, b.Class] is { } film)
            for (int k = 0; k < film.Length; k++) p += film[k] * (Inv4Pi * moments[at + k]);
        return p + Points(a, b, RuleOf(a, touching ? 1 : 2), RuleOf(b, touching ? 1 : 2), q, va, v, whole: false);
    }

    private static Complex Points(Support a, Support b, in Rule ra, in Rule rb, Table q, Table? va, Span<Complex> v, bool whole)
    {
        Complex p = Complex.Zero;
        for (int i = 0; i < ra.W.Length; i++)
        {
            a.At(ra.U[i], ra.V[i], out double x, out double y, out _);
            double a1 = ra.U[i] - a.Cu, a2 = a.Upright ? 0 : ra.V[i] - a.Cv;
            for (int j = 0; j < rb.W.Length; j++)
            {
                b.At(rb.U[j], rb.V[j], out double u, out double w, out _);
                double rho = Math.Sqrt((x - u) * (x - u) + (y - w) * (y - w)), wt = ra.W[i] * rb.W[j];
                p += wt * (whole ? q.Whole(a.Class, b.Class, rho) : q.Remainder(a.Class, b.Class, rho));
                if (va is null) continue;
                Complex g = wt * (whole ? va.Whole(a.Class, b.Class, rho) : va.Remainder(a.Class, b.Class, rho));
                double b1 = rb.U[j] - b.Cu, b2 = b.Upright ? 0 : rb.V[j] - b.Cv;
                v[0] += g; v[1] += b1 * g; v[2] += b2 * g;
                v[3] += a1 * g; v[4] += a1 * b1 * g; v[5] += a1 * b2 * g;
                v[6] += a2 * g; v[7] += a2 * b1 * g; v[8] += a2 * b2 * g;
            }
        }
        return p;
    }

    private static Complex FarEntry(Support a, Support b, Table q, Table? va, Span<Complex> v)
    {
        double d = Separation(a, b);
        if (Math.Max(a.Diam, b.Diam) > 0.04 * d) return Points(a, b, RuleOf(a, 2), RuleOf(b, 2), q, va, v, whole: true);
        double dx = a.X - b.X, dy = a.Y - b.Y, rho = Math.Sqrt(dx * dx + dy * dy), w = a.Area * b.Area;
        if (va is not null) v[0] += w * va.Whole(a.Class, b.Class, rho);
        return w * q.Whole(a.Class, b.Class, rho);
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // The rows
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>The faces' own scalar block, on demand: a cell's mean potential from another cell's unit charge, and from one
    /// of the faces' unknowns.</summary>
    internal sealed class FaceCharge(PlanarMesh mesh, Func<int, int, Complex> pulse, Func<int, int, Complex?>? ownRow)
    {
        private readonly (RooftopHalf A, RooftopHalf B)[] _halves = [.. mesh.Bases.Select(b => PlanarBasisFunctions.Halves(mesh, b))];
        public Complex Pulse(int cell, int other) => pulse(cell, other);
        public (RooftopHalf A, RooftopHalf B) HalvesOf(int basis) => _halves[basis];
        public Complex Of(int basis, int cell)
        {
            var (a, b) = _halves[basis];
            return ownRow?.Invoke(basis, cell) ?? a.Sign * pulse(cell, a.CellIndex) + b.Sign * pulse(cell, b.CellIndex);
        }
    }

    /// <summary>One frequency's two kernels as the walls read them.</summary>
    internal sealed class Kernels
    {
        internal required object A { get; init; }
        internal required object Q { get; init; }
        internal object? Via { get; init; }
    }

    public Kernels KernelsAt(PlanarKernelSet set)
    {
        // the kernels the faces take beside a film too thin for a plain fit: a wall ends on the face it joins
        double cell = Mesh.Faces.Cells.Max(c => Math.Max(c.Width, c.Height)) * _st.ShallowImageCells;
        Func<double, Complex> Of(GreensKernel k, double za, double zb) => set.GetWhole(k, za, zb, cell).Evaluate;
        return new Kernels
        {
            A = BuildTable(set.Stack.AtFrequency(set.FrequencyHz), false, (a, b) => Of(GreensKernel.VectorPotential, a, b)),
            Q = BuildTable(set.Stack.AtFrequency(set.FrequencyHz), true, (a, b) => Of(GreensKernel.ScalarPotential, a, b), set.StaticScalar,
                           set.HoldsAFilm(Mesh.Levels.Of(0))),
            Via = BuildViaTable(set),
        };
    }

    /// <summary>The faces' own matrix with the walls' rows below it, and the thick metal's impedance on both.</summary>
    /// <param name="faces">The faces' matrix, given up: it is empty afterwards.</param>
    /// <param name="charge">The faces' own scalar potentials. Every pair of face cells takes its number from there, whichever
    /// unknowns put the charge on them: a closed current has no charge, and at low frequency the matrix sees that only when
    /// each pair of surfaces has one potential everywhere it is used.</param>
    public BlockLowerMatrix Append(BlockLowerMatrix faces, Kernels kernels, FaceCharge charge, double omega)
    {
        int nf = Mesh.Faces.Bases.Count, n = Mesh.UnknownCount;
        var z = new BlockLowerMatrix(n);
        for (int p = 0; p < faces.PanelCount; p++)          // released as they are copied: two whole matrices are not held at once
        {
            for (int j = faces.PanelStart(p); j < faces.PanelStart(p) + faces.PanelWidth(p); j++) faces.Column(j).CopyTo(z.Column(j));
            faces.Release(p);
        }

        var near = Near();
        var q = (Table)kernels.Q; var va = (Table)kernels.A;
        Complex sv = Complex.ImaginaryOne * omega * EmConstants.Mu0, ss = 1.0 / (Complex.ImaginaryOne * omega * EmConstants.Eps0);
        var gate = new object[n - nf];
        for (int i = 0; i < gate.Length; i++) gate[i] = new object();

        var exact = new Additive(this, near, q, charge);
        PlanarFill.ForRowsOf(_st, _wallSupports.Length, k =>
        {
            int a = _wallSupports[k];
            var sa = _supports[a];
            var mine = _on[a].Where(h => h.Unknown >= nf).ToArray();
            var rows = new Complex[mine.Length][];
            for (int i = 0; i < rows.Length; i++) rows[i] = new Complex[mine[i].Unknown + 1];
            var row = near[k];
            int next = 0, cell = sa.Upright ? -1 : _fillCell.GetValueOrDefault(a, -1);     // −1 too on a strip of a cell, that no rooftop uses
            var own = exact.RowOf(a);
            Span<Complex> v = stackalloc Complex[9];
            Span<Complex> g = stackalloc Complex[6];
            for (int b = 0; b < _supports.Count; b++)
            {
                var sb = _supports[b];
                v.Clear();
                Complex p;
                if (next < row.Support.Length && row.Support[next] == b)
                {
                    p = NearEntry(sa, sb, row.Touching[next], row.Moments.AsSpan(row.Start[next]), true, q, va, v);
                    next++;
                }
                else p = FarEntry(sa, sb, q, va, v);

                // two faces: their unknowns' charge is added below, and the folds' own is that fill's number too
                bool held = (cell >= 0 || own is not null) && !sb.Upright;
                p = exact.Of(a, b, p);

                var there = _on[b];
                for (int i = 0; i < mine.Length; i++)
                {
                    var m = mine[i];
                    Complex sp = ss * m.Div * p;
                    bool carries = m.Carries;
                    if (carries)
                        for (int c = 0; c < 3; c++)
                        {
                            g[c]     = sv * (m.X0 * v[c] + m.X1 * v[3 + c] + m.X2 * v[6 + c]);
                            g[3 + c] = sv * (m.Y0 * v[c] + m.Y1 * v[3 + c] + m.Y2 * v[6 + c]);
                        }
                    var r = rows[i];
                    foreach (var h in there)
                    {
                        if (h.Unknown > m.Unknown) continue;
                        Complex e = held && h.Unknown < nf ? Complex.Zero : h.Div * sp;
                        if (carries) e += h.X0 * g[0] + h.X1 * g[1] + h.X2 * g[2] + h.Y0 * g[3] + h.Y1 * g[4] + h.Y2 * g[5];
                        r[h.Unknown] += e;
                    }
                }
            }
            if (cell >= 0 || own is not null)
                for (int j = 0; j < nf; j++)
                {
                    Complex w = ss * (own is null ? sa.Area * charge.Of(j, cell) : own[j]);
                    for (int i = 0; i < mine.Length; i++) rows[i][j] += mine[i].Div * w;
                }
            for (int i = 0; i < mine.Length; i++)
            {
                int u = mine[i].Unknown;
                lock (gate[u - nf]) for (int j = 0; j <= u; j++) z.Lower(u, j) += rows[i][j];
            }
        });

        if (kernels.Via is ViaTable vias) WallsToVias(z, vias, sv, gate);
        FaceToFace(z, kernels, charge, omega);
        foreach (var (i, j, value, _) in MetalAt(omega)) z.Lower(Math.Max(i, j), Math.Min(i, j)) += value;
        // in perfect metal nothing says how a level and the via on it share a current, and nothing depends on it: none of it is the level's
        for (int u = nf + Mesh.WallUnknowns.Count; u < n; u++) if (z.Lower(u, u) == Complex.Zero) z.Lower(u, u) = Complex.One;
        return z;
    }

    private Dictionary<int, double[]>[]? _facing;

    /// <summary>
    /// Rewrites the entries between two surfaces closer together than their cells are long: a thick level's two faces, or
    /// the facing sides of two levels. The multi-level fill integrates the vector kernel's direct term between them by a
    /// rule that cannot see it (5 % of an entry at a tenth of a cell); here it is closed form.
    /// </summary>
    private void FaceToFace(BlockLowerMatrix z, Kernels kernels, FaceCharge charge, double omega)
    {
        var fm = Mesh.Faces;
        int nf = fm.Bases.Count;
        _facing ??= Facing();
        var none = new HashSet<int>();
        bool OnGrid(PlanarBasis b) => b.Direction != PlanarBasisDirection.Z && !fm.Cells[b.CellA].IsBand && !fm.Cells[b.CellB].IsBand;
        Complex ss = 1.0 / (Complex.ImaginaryOne * omega * EmConstants.Eps0);
        PlanarFill.ForRowsOf(_st, nf, i =>
        {
            if (!OnGrid(fm.Bases[i])) return;            // the band fill takes its own pairs in closed form
            var reach = none;
            foreach (var h in _of[i])
                foreach (int s in _facing[h.Support].Keys)
                    foreach (var o in _on[s])
                        if (o.Unknown <= i && fm.Bases[o.Unknown] is var b && OnGrid(b) && b.Direction == fm.Bases[i].Direction)
                            (reach = ReferenceEquals(reach, none) ? [] : reach).Add(o.Unknown);
            foreach (int j in reach)
            {
                var (p, q) = charge.HalvesOf(j);
                z.Lower(i, j) = EntryOf(i, j, kernels, omega).Vector
                                + ss * (p.Sign * charge.Of(i, p.CellIndex) + q.Sign * charge.Of(i, q.CellIndex));
            }
        });
    }

    /// <summary>Per face support, the supports on another level that it is near and closer to than it is long, with the pair's
    /// static moments.</summary>
    private Dictionary<int, double[]>[] Facing()
    {
        int n = _supports.Count;
        var r = new Dictionary<int, double[]>[_supports.Count];
        for (int i = 0; i < r.Length; i++) r[i] = [];
        PlanarFill.ForRowsOf(_st, n, i =>
        {
            var a = _supports[i];
            if (a.Upright) return;
            for (int k = 0; k < n; k++)
            {
                var b = _supports[k];
                if (b.Upright) continue;
                double diam = Math.Max(a.Diam, b.Diam), apart = Math.Abs(a.Z - b.Z);
                if (!(apart > 0) || apart > diam || Separation(a, b) > NearRatio * diam) continue;
                r[i][k] = StaticMoments(a, b, Separation(a, b) / diam);
            }
        });
        return r;
    }

    private double[] StaticMoments(Support a, Support b, double ratio)
    {
        Span<double> all = stackalloc double[90 + Film.Length];
        int at = 0;
        foreach (var t in _pairs[a.Class, b.Class].Terms)
        {
            int k = t.Vector ? 9 : 1;
            Moments(a, b, t.Plane, ratio < TouchingRatio, all.Slice(at, k));
            at += k;
        }
        foreach (double d in Film) all[at++] = FilmMoment(a, b, d, ratio < TouchingRatio);
        return all[..at].ToArray();
    }

    /// <summary>One entry without the metal, for any two unknowns: what the rows hold for a wall, and an independent reading of
    /// the multi-level fill's own entry for two faces.</summary>
    internal (Complex Vector, Complex Scalar) EntryOf(int i, int j, Kernels kernels, double omega)
    {
        var q = (Table)kernels.Q; var va = (Table)kernels.A;
        Complex vector = Complex.Zero, scalar = Complex.Zero;
        Span<Complex> v = stackalloc Complex[9];
        foreach (var m in _of[i])
            foreach (var h in _of[j])
            {
                var a = _supports[m.Support]; var b = _supports[h.Support];
                double ratio = Separation(a, b) / Math.Max(a.Diam, b.Diam);
                v.Clear();
                Complex p;
                if (ratio > NearRatio) p = FarEntry(a, b, q, va, v);
                else
                {
                    var held = _facing is not null && _facing[m.Support].TryGetValue(h.Support, out var f) ? f : StaticMoments(a, b, ratio);
                    p = NearEntry(a, b, ratio < TouchingRatio, held, true, q, va, v);
                }
                scalar += m.Div * h.Div * p;
                vector += m.X0 * (h.X0 * v[0] + h.X1 * v[1] + h.X2 * v[2]) + m.X1 * (h.X0 * v[3] + h.X1 * v[4] + h.X2 * v[5])
                        + m.X2 * (h.X0 * v[6] + h.X1 * v[7] + h.X2 * v[8]) + m.Y0 * (h.Y0 * v[0] + h.Y1 * v[1] + h.Y2 * v[2])
                        + m.Y1 * (h.Y0 * v[3] + h.Y1 * v[4] + h.Y2 * v[5]) + m.Y2 * (h.Y0 * v[6] + h.Y1 * v[7] + h.Y2 * v[8]);
            }
        return (Complex.ImaginaryOne * omega * EmConstants.Mu0 * vector, scalar / (Complex.ImaginaryOne * omega * EmConstants.Eps0));
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // The grounded edge port
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>One cut unknown of a grounded port and the supports its outer half's charge is on.</summary>
    public readonly record struct Outer(int Unknown, double Sign, IReadOnlyList<int> Supports, int FaceCell);

    /// <summary>The outer half of an unknown: the one whose centre is nearer the metal's end.</summary>
    /// <param name="faceCell">The two-face mesh's fill cell that half stands on, or −1 for a wall.</param>
    public Outer OuterHalf(int unknown, bool alongX, double outerEdge)
    {
        int nf = Mesh.Faces.Bases.Count;
        var halves = _of[unknown];
        double sign = 0, best = double.PositiveInfinity;
        foreach (var h in halves)
        {
            double d = Math.Abs((alongX ? _supports[h.Support].X : _supports[h.Support].Y) - outerEdge);
            if (d < best) { best = d; sign = Math.Sign(h.Div); }
        }
        var supports = halves.Where(h => Math.Sign(h.Div) == sign).Select(h => h.Support).ToList();
        int cell = -1;
        if (unknown < nf)
        {
            var fm = PlanarLocalGridFill.ForFill(Mesh.Faces);
            var (a, b) = PlanarBasisFunctions.Halves(fm, fm.Bases[unknown]);
            cell = a.Sign == sign ? a.CellIndex : b.CellIndex;
        }
        return new Outer(unknown, sign, supports, cell);
    }

    /// <summary>Where the outer half's charge is, by area.</summary>
    public (double X, double Y) CentreOf(Outer o)
    {
        double a = 0, x = 0, y = 0;
        foreach (int s in o.Supports) { var p = _supports[s]; a += p.Area; x += p.Area * p.X; y += p.Area * p.Y; }
        return (x / a, y / a);
    }

    /// <summary>Every unknown's current as a port's vertical current sees it: the faces' from their own mesh, a wall's from its
    /// supports, at the height it flows.</summary>
    public List<PlanarPortPost.Moment> MomentsOf()
    {
        var list = PlanarPortPost.MomentsOf(PlanarLocalGridFill.ForFill(Mesh.Faces), Mesh.Levels);
        for (int i = list.Count; i < _of.Length; i++)
        {
            double mx = 0, my = 0, x = 0, y = 0, z = 0, weight = 0;
            foreach (var h in _of[i])
            {
                var s = _supports[h.Support];
                double jx = h.X0 * s.Area, jy = h.Y0 * s.Area, j = Math.Sqrt(jx * jx + jy * jy);
                mx += jx; my += jy; x += j * s.X; y += j * s.Y; z += j * s.Zc; weight += j;
            }
            list.Add(weight > 0 ? new(x / weight, y / weight, HeightOf(z / weight), mx, my, 0) : new(0, 0, Mesh.Levels.Of(0), 0, 0, 0));
        }
        return list;
    }

    /// <summary>The face nearest a height: the metal is a thousandth of a wave thick, and a table per wall height is not worth having.</summary>
    private double HeightOf(double z) => Mesh.Levels.Z.MinBy(l => Math.Abs(l - z));

    /// <summary>The mean potential of unit charge between two supports.</summary>
    private Complex MeanPotential(int a, int b, Table q)
    {
        var sa = _supports[a]; var sb = _supports[b];
        double ratio = Separation(sa, sb) / Math.Max(sa.Diam, sb.Diam);
        Complex p;
        if (ratio > NearRatio) p = FarEntry(sa, sb, q, null, default);
        else
        {
            var terms = _pairs[sa.Class, sb.Class].Terms;
            Span<double> m = stackalloc double[terms.Length + Film.Length];
            for (int t = 0; t < terms.Length; t++) Moments(sa, sb, terms[t].Plane, ratio < TouchingRatio, m.Slice(t, 1));
            for (int t = 0; t < Film.Length; t++) m[terms.Length + t] = FilmMoment(sa, sb, Film[t], ratio < TouchingRatio);
            p = NearEntry(sa, sb, ratio < TouchingRatio, m, false, q, null, default);
        }
        return p / (sa.Area * sb.Area);
    }

    /// <summary>The potential an outer half's pulse sees from unknown <paramref name="i"/>'s charge, as this fill's rows hold it.</summary>
    public Complex PulseOf(Outer t, int i, Kernels kernels, FaceCharge charge)
    {
        var q = (Table)kernels.Q;
        double total = 0;
        foreach (int s in t.Supports) total += _supports[s].Area;
        Complex w = Complex.Zero;
        foreach (int s in t.Supports)
            foreach (var h in _of[i])
                w += _supports[s].Area / total * h.Div * _supports[h.Support].Area
                     * (t.FaceCell >= 0 && _fillCell.TryGetValue(h.Support, out int c) ? charge.Pulse(t.FaceCell, c)
                                                                                        : MeanPotential(s, h.Support, q));
        return w;
    }

    public Complex PulseBetween(Outer t, Outer u, Kernels kernels)
    {
        var q = (Table)kernels.Q;
        double ta = 0, ua = 0;
        foreach (int s in t.Supports) ta += _supports[s].Area;
        foreach (int s in u.Supports) ua += _supports[s].Area;
        Complex w = Complex.Zero;
        foreach (int s in t.Supports)
            foreach (int r in u.Supports)
                w += _supports[s].Area / ta * (_supports[r].Area / ua) * MeanPotential(s, r, q);
        return w;
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // The metal
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>∫ f_m·Z·f_n over one cell, by component, on one face or between the two.</summary>
    private readonly record struct FacePair(int M, int N, bool Across, double Xx, double Xy, double Yy);

    /// <summary>One thick cell: its level, the walls on it as Σ (length/area)·τ·τᵀ, and its pairs.</summary>
    private sealed record MetalCell(int Level, double Xx, double Xy, double Yy, List<FacePair> Pairs);

    private sealed record Metal(List<MetalCell> Cells, List<(int M, int N, int Level, double Along, double Up)> Walls,
                                List<(int M, int N, double SigmaSm, double ThicknessM, double Share)> Posts);

    private readonly Metal _metal;

    private Metal BuildMetal(PlanarMesh fm)
    {
        var sheet = Mesh.Sheet;
        int nf = Mesh.Faces.Bases.Count;
        var walls = new List<PlanarWallPanel>?[sheet.Cells.Count];
        foreach (var p in Mesh.Panels) (walls[p.Cell] ??= []).Add(p);

        // every horizontal half on every thick cell, bottom and top
        var on = new List<(int Unknown, PlanarBasisHalf Half)>?[sheet.Cells.Count, 2];
        var inPost = new List<(int Unknown, double Sign, PlanarBasisHalf Half)>?[sheet.Cells.Count];
        var buried = new Dictionary<int, int>();
        for (int k = 0; k < Mesh.Buried.Count; k++) buried[Mesh.Buried[k]] = nf + Mesh.WallUnknowns.Count + k;
        void Put(int c, int face, int unknown, PlanarBasisHalf h) => (on[c, face] ??= []).Add((unknown, h));
        for (int i = 0; i < sheet.Bases.Count; i++)
        {
            var b = sheet.Bases[i];
            if (b.Direction == PlanarBasisDirection.Z)
            {
                if (!b.IsWall) continue;
                int e = Mesh.BottomBasis[i];
                foreach (var foot in PlanarBasisFunctions.WallFeet(fm, fm.Bases[e]))
                    for (int c = 0; c < sheet.Cells.Count; c++)
                    {
                        if (Mesh.Thick[sheet.Cells[c].LayerIndex] is null) continue;
                        if (Mesh.BottomCell[c] == Mesh.Faces.Bases[e].CellB && foot.Sign < 0) Put(c, 0, e, foot);
                        else if (Mesh.TopCell[c] >= 0 && Mesh.TopCell[c] == Mesh.Faces.Bases[e].CellB && foot.Sign < 0) Put(c, 1, e, foot);
                        else if (Mesh.TopCell[c] >= 0 && Mesh.TopCell[c] == Mesh.Faces.Bases[e].CellA && foot.Sign > 0) Put(c, 1, e, foot);
                    }
                continue;
            }
            if (Mesh.Thick[b.LayerIndex] is null) continue;
            int bot = Mesh.BottomBasis[i];
            var (p, q) = PlanarBasisFunctions.HalfSupports(fm, fm.Bases[bot]);
            foreach (var (c, h) in new[] { (b.CellA, p), (b.CellB, q) })
            {
                if (sheet.Cells[c].Film >= 0) continue;
                Put(c, 0, bot, h);
                if (Mesh.TopBasis[i] is not (var top and >= 0)) continue;
                if (!buried.TryGetValue(i, out int own)) { Put(c, 1, top, h); continue; }
                Put(c, 1, own, h);                                                                 // the level's share
                (inPost[c] ??= []).Add((top, 1, h)); inPost[c]!.Add((own, -1, h));                 // the via has the rest
            }
        }
        for (int k = 0; k < Mesh.WallUnknowns.Count; k++)
        {
            var w = Mesh.WallUnknowns[k];
            if (w.Kind == PlanarWallUnknownKind.Along) continue;
            var a = Mesh.Panels[w.PanelA];
            Put(a.Cell, w.Kind == PlanarWallUnknownKind.FoldBottom ? 0 : 1, nf + k,
                PlanarBasisFunctions.BandHalf(a.Cell, sheet.Cells[a.Cell], a.Start, a.End, +1.0, null));
        }

        var cells = new List<MetalCell>();
        for (int c = 0; c < sheet.Cells.Count; c++)
        {
            if (on[c, 0] is null && on[c, 1] is null) continue;
            double xx = 0, xy = 0, yy = 0;
            foreach (var w in walls[c] ?? [])
            {
                double tx = (w.End.X - w.Start.X) / w.Length, ty = (w.End.Y - w.Start.Y) / w.Length, k = w.Length / sheet.Cells[c].Area;
                xx += k * tx * tx; xy += k * tx * ty; yy += k * ty * ty;
            }
            var pairs = new List<FacePair>();
            for (int face = 0; face < 2; face++)
            {
                var l = on[c, face] ?? [];
                for (int i = 0; i < l.Count; i++) for (int j = i; j < l.Count; j++) Pair(l[i], l[j], false);
            }
            foreach (var m in on[c, 0] ?? []) foreach (var n in on[c, 1] ?? []) Pair(m, n, true);
            cells.Add(new MetalCell(sheet.Cells[c].LayerIndex, xx, xy, yy, pairs));

            void Pair((int Unknown, PlanarBasisHalf Half) m, (int Unknown, PlanarBasisHalf Half) n, bool across)
            {
                var (ixx, ixy, iyy) = Overlap(m.Half, n.Half);
                double both = m.Unknown == n.Unknown && !ReferenceEquals(m.Half, n.Half) ? 2 : 1;
                if (ixx != 0 || ixy != 0 || iyy != 0) pairs.Add(new FacePair(m.Unknown, n.Unknown, across, both * ixx, both * ixy, both * iyy));
            }
        }

        // the walls: current along one as ramps from its two ends, current up it as ramps from its two edges
        var up = new List<(int, int, int, double, double)>();
        var along = new List<(int Unknown, double Start, double End)>[Mesh.Panels.Count];      // surface current at the two ends, along +T
        for (int k = 0; k < along.Length; k++) along[k] = [];
        for (int k = 0; k < Mesh.WallUnknowns.Count; k++)
        {
            var w = Mesh.WallUnknowns[k];
            if (w.Kind != PlanarWallUnknownKind.Along) continue;
            var (ea, eb) = Joint(Mesh.Panels[w.PanelA], Mesh.Panels[w.PanelB]);
            along[w.PanelA].Add((nf + k, ea ? 0 : -1, ea ? 1 : 0));
            along[w.PanelB].Add((nf + k, eb ? 0 : 1, eb ? -1 : 0));
        }
        for (int p = 0; p < along.Length; p++)
        {
            var panel = Mesh.Panels[p];
            var l = along[p];
            for (int i = 0; i < l.Count; i++)
                for (int j = i; j < l.Count; j++)
                {
                    var (m, a0, a1) = l[i]; var (n, b0, b1) = l[j];
                    double v = panel.Length / 6 * (2 * a0 * b0 + a0 * b1 + a1 * b0 + 2 * a1 * b1);
                    if (v != 0) up.Add((m, n, panel.Level, v, 0));
                }
        }
        var folds = new int[Mesh.Panels.Count, 2];
        for (int k = 0; k < Mesh.WallUnknowns.Count; k++)
            if (Mesh.WallUnknowns[k] is { Kind: not PlanarWallUnknownKind.Along } f)
                folds[f.PanelA, f.Kind == PlanarWallUnknownKind.FoldBottom ? 0 : 1] = nf + k;
        for (int p = 0; p < Mesh.Panels.Count; p++)
        {
            var panel = Mesh.Panels[p];
            if (folds[p, 0] == 0) continue;                      // a curved row's chord has none
            double r = (panel.ZHi - panel.ZLo) / panel.Length;
            up.Add((folds[p, 0], folds[p, 0], panel.Level, 0, r / 3));
            up.Add((folds[p, 1], folds[p, 1], panel.Level, 0, r / 3));
            up.Add((folds[p, 0], folds[p, 1], panel.Level, 0, -r / 6));
        }

        var posts = new List<(int, int, double, double, double)>();
        for (int c = 0; c < sheet.Cells.Count; c++)
        {
            if (inPost[c] is not { } l || Mesh.PostOn(c) is not { } post) continue;
            for (int i = 0; i < l.Count; i++)
                for (int j = i; j < l.Count; j++)
                {
                    var (ixx, _, iyy) = Overlap(l[i].Half, l[j].Half);
                    double both = l[i].Unknown == l[j].Unknown && i != j ? 2 : 1, v = both * l[i].Sign * l[j].Sign * (ixx + iyy);
                    if (v != 0) posts.Add((l[i].Unknown, l[j].Unknown, post.SigmaSm, post.ThicknessM, v));
                }
        }
        return new Metal(cells, up, posts);
    }

    /// <summary>∫ f_m f_nᵀ over the overlap of two halves of one cell: (xx, xy + yx, yy). Quadratic, so three points a
    /// triangle are exact.</summary>
    private static (double Xx, double Xy, double Yy) Overlap(PlanarBasisHalf m, PlanarBasisHalf n)
    {
        IReadOnlyList<EmPoint> ring = ReferenceEquals(m.Ring, n.Ring) || Same(m.Ring, n.Ring) ? m.Ring : Clip(m.Ring, n.Ring);
        double xx = 0, xy = 0, yy = 0;
        for (int i = 1; i + 1 < ring.Count; i++)
        {
            var a = ring[0]; var b = ring[i]; var c = ring[i + 1];
            double w = Math.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) / 6;
            Add((a.X + b.X) / 2, (a.Y + b.Y) / 2); Add((b.X + c.X) / 2, (b.Y + c.Y) / 2); Add((c.X + a.X) / 2, (c.Y + a.Y) / 2);

            void Add(double x, double y)
            {
                var (mx, my) = m.Current.At(x, y); var (nx, ny) = n.Current.At(x, y);
                xx += w * mx * nx; xy += w * (mx * ny + my * nx); yy += w * my * ny;
            }
        }
        return (xx, xy, yy);

        static bool Same(IReadOnlyList<EmPoint> p, IReadOnlyList<EmPoint> q)
        {
            if (p.Count != q.Count) return false;
            for (int i = 0; i < p.Count; i++) if (p[i] != q[i]) return false;
            return true;
        }
    }

    private static List<EmPoint> Clip(IReadOnlyList<EmPoint> subject, IReadOnlyList<EmPoint> window)
    {
        double turn = 0;
        for (int i = 0, j = window.Count - 1; i < window.Count; j = i++) turn += window[j].X * window[i].Y - window[i].X * window[j].Y;
        var r = subject.ToList();
        for (int i = 0; i < window.Count && r.Count > 0; i++)
        {
            var a = window[i]; var b = window[(i + 1) % window.Count];
            double Side(EmPoint p) => Math.Sign(turn) * ((b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X));
            var next = new List<EmPoint>();
            for (int k = 0; k < r.Count; k++)
            {
                var p = r[k]; var q = r[(k + 1) % r.Count];
                double sp = Side(p), sq = Side(q);
                if (sp >= 0) next.Add(p);
                if ((sp > 0 && sq < 0) || (sp < 0 && sq > 0))
                    next.Add(new EmPoint(p.X + (q.X - p.X) * sp / (sp - sq), p.Y + (q.Y - p.Y) * sp / (sp - sq)));
            }
            r = next;
        }
        return r;
    }

    /// <summary>One level's metal at one frequency: per face, even and odd; what a wall takes off a face; a wall along and up.</summary>
    private readonly record struct MetalValues(Complex Even, Complex Odd, Complex Beside, Complex Along, Complex Up, double Thickness);

    /// <summary>True when no thick level loses anything.</summary>
    public bool IsPerfect => Enumerable.Range(0, Mesh.Thick.Length).All(l => ValuesOf(l, 1.0) is null);

    private MetalValues? ValuesOf(int level, double omega)
    {
        if (_st.ConductorLoss is null || Mesh.Thick[level] is not { Faces: { } f } l) return null;
        double t = f.ThicknessM, sigma = l.SigmaSm;
        if (PlanarSurfaceImpedance.IsPerfect(sigma, t)) return null;
        Complex g2 = Complex.ImaginaryOne * omega * EmConstants.Mu0 * sigma, g = Complex.Sqrt(g2), eta = g / sigma;
        // coth + csch = coth(x/2) and coth − csch = tanh(x/2)
        Complex half = PlanarSurfaceImpedance.Coth(0.5 * g * t);
        Complex a = Complex.Zero, b = Complex.Zero;
        for (int n = 0; n < 2000; n++)
        {
            double k = (2 * n + 1) * Math.PI / t;
            Complex q2 = k * k + g2, q = Complex.Sqrt(q2);
            a += 1.0 / (k * k * q); b += 1.0 / (q2 * q);
        }
        a *= 8 * sigma / t; b *= 8 * sigma / t;
        Complex scale = l.RoughnessRmsM > 0 ? ConductorRoughness.Factor(l.RoughnessRmsM, sigma, omega) : 1.0;
        return new MetalValues(scale * eta * half, scale * eta / half, b / 4 / scale, scale / (a - b / 2), scale * eta, t);
    }

    /// <summary>The thick metal's entries (one per unordered pair) and whether each is a wall's.</summary>
    private IEnumerable<(int I, int J, Complex Value, bool Wall)> MetalAt(double omega)
    {
        var level = new MetalValues?[Mesh.Thick.Length];
        for (int l = 0; l < level.Length; l++) level[l] = ValuesOf(l, omega);

        foreach (var c in _metal.Cells)
        {
            if (level[c.Level] is not { } m) continue;
            var (exx, exy, eyy) = EvenImpedance(c, m);
            foreach (var p in c.Pairs)
            {
                double s = p.Across ? -0.5 : 0.5;
                Complex zxx = 0.5 * exx + s * m.Odd, zyy = 0.5 * eyy + s * m.Odd, zxy = 0.5 * exy;
                yield return (p.M, p.N, zxx * p.Xx + zxy * p.Xy + zyy * p.Yy, false);
            }
        }
        foreach (var (i, j, l, along, up) in _metal.Walls)
            if (level[l] is { } m) yield return (i, j, along * m.Along + up * m.Up, true);

        if (_st.ConductorLoss is null) yield break;
        // the via's metal, driven from the face it stands on: η·coth(γh), which is 1/(σh) at DC
        var seen = new Dictionary<(double, double), Complex>();
        foreach (var (i, j, sigma, h, share) in _metal.Posts)
        {
            if (!seen.TryGetValue((sigma, h), out var z))
            {
                Complex g = Complex.Sqrt(Complex.ImaginaryOne * omega * EmConstants.Mu0 * sigma);
                seen[(sigma, h)] = z = g / sigma * PlanarSurfaceImpedance.Coth(g * h);
            }
            yield return (i, j, z * share, false);
        }
    }

    /// <summary>The faces' even impedance on one cell, less the wall's share: the inverse of ye·I − b/4·Σ(L/A)·τ·τᵀ.</summary>
    private static (Complex Xx, Complex Xy, Complex Yy) EvenImpedance(MetalCell c, in MetalValues m)
    {
        double most = Math.Max(c.Xx, c.Yy), hold = most * m.Thickness > 4 ? 4 / (most * m.Thickness) : 1;     // a cell under half a thickness wide
        Complex y = 1.0 / m.Even, xx = y - hold * c.Xx * m.Beside, yy = y - hold * c.Yy * m.Beside, xy = -hold * c.Xy * m.Beside;
        Complex det = xx * yy - xy * xy;
        return (yy / det, -xy / det, xx / det);
    }

    /// <summary>½·xᴴ·Re(Z)·x over the thick metal.</summary>
    public PlanarThickPower PowerOf(Vec<Complex> x, double omega)
    {
        double faces = 0, walls = 0;
        foreach (var (i, j, value, wall) in MetalAt(omega))
        {
            double re = x[i].Real * x[j].Real + x[i].Imaginary * x[j].Imaginary;
            double w = (i == j ? 0.5 : 1.0) * re * value.Real;
            if (wall) walls += w; else faces += w;
        }
        return new PlanarThickPower(faces, walls);
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // Electrostatics: the calibration's line
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>The charge at given cell potentials: per sheet cell, and split over the surfaces.</summary>
    public sealed record StaticCharge(Complex[] PerCell, Complex[] Surfaces);

    /// <summary>One electrostatic problem on this mesh, factored: a medium, and charge on both faces and the walls.</summary>
    public sealed class Statics
    {
        private readonly PlanarThickFill _f;
        private readonly SymmetricFactorization _factor;
        private readonly int[] _cellOf;

        internal Statics(PlanarThickFill f, SymmetricFactorization factor, int[] cellOf) { _f = f; _factor = factor; _cellOf = cellOf; }

        public StaticCharge Charge(IReadOnlyList<double>? potential, IReadOnlyList<double>? floating)
        {
            var q = Solve(potential);
            if (floating is not null)
            {
                // the floating conductor's own potential leaves its net charge at zero
                var qf = Solve(floating);
                Complex a = Complex.Zero, b = Complex.Zero;
                for (int i = 0; i < q.Length; i++) { a += floating[_cellOf[i]] * q[i]; b += floating[_cellOf[i]] * qf[i]; }
                if (b != Complex.Zero) for (int i = 0; i < q.Length; i++) q[i] -= a / b * qf[i];
            }
            var cells = new Complex[_f.Mesh.Sheet.Cells.Count];
            for (int i = 0; i < q.Length; i++) cells[_cellOf[i]] += q[i];
            return new StaticCharge(cells, q);
        }

        private Complex[] Solve(IReadOnlyList<double>? potential)
        {
            var rhs = new Vec<Complex>(_cellOf.Length);
            for (int i = 0; i < _cellOf.Length; i++) rhs[i] = EmConstants.Eps0 * (potential is null ? 1.0 : potential[_cellOf[i]]);
            var x = _factor.Solve(rhs);
            var r = new Complex[_cellOf.Length];
            for (int i = 0; i < r.Length; i++) r[i] = x[i];
            return r;
        }
    }

    private int[] _staticSupport = [], _staticCell = [];
    private readonly Dictionary<int, int> _fillCell = [];       // support → the cell the faces' fill knows it as

    /// <summary>The static surfaces, in order: every sheet cell's bottom face, its top face where it has one, then the walls.</summary>
    private void StaticSurfaces()
    {
        var s = new List<int>(); var c = new List<int>();
        for (int i = 0; i < Mesh.Sheet.Cells.Count; i++)
        {
            var cell = Mesh.Sheet.Cells[i];
            var ring = PlanarThickMesh.RingOf(cell);
            s.Add(Level(ring, Mesh.Levels.Of(Mesh.Faces.Cells[Mesh.BottomCell[i]].LayerIndex))); c.Add(i);
            if (Mesh.TopCell[i] >= 0) { s.Add(Level(ring, Mesh.Levels.Of(Mesh.Faces.Cells[Mesh.TopCell[i]].LayerIndex))); c.Add(i); }
        }
        // in the numbering of the mesh the faces' fill reads, where a strip of a cell beside a refinement step is a cell too
        var fm = PlanarLocalGridFill.ForFill(Mesh.Faces);
        for (int i = 0; i < fm.Cells.Count; i++)
            _fillCell[Level(PlanarThickMesh.RingOf(fm.Cells[i]), Mesh.Levels.Of(fm.Cells[i].LayerIndex))] = i;
        for (int p = 0; p < Mesh.Panels.Count; p++) foreach (int k in _panelSupports[p]) { s.Add(k); c.Add(Mesh.Panels[p].Cell); }
        _staticSupport = [.. s]; _staticCell = [.. c];
    }

    private double[][]? _staticMoments;

    public Statics StaticsIn(LayerStack medium)
        => new(this, SymmetricFactorization.Factor(StaticMatrix(medium), _st), _staticCell);

    /// <summary>The mean potential on every surface from unit charge on every other, over 1/ε₀.</summary>
    public Mat<Complex> StaticMatrix(LayerStack medium)
    {
        var sup = _staticSupport;
        int m = sup.Length;
        PlanarSystem.GuardCeiling(m, limit: _st.MemoryLimitBytes);
        var q = BuildTable(medium, true, (a, b) =>
        {
            var model = InteriorStaticImages.FitScalar(medium, a, b);
            return model.Evaluate;
        }, film: true);
        var kept = _staticMoments;
        var fresh = kept is null ? new double[m][] : null;
        var z = new Mat<Complex>(m, m);
        PlanarFill.ForRowsOf(_st, m, i =>
        {
            var a = _supports[sup[i]];
            var made = new List<double>();
            int at = 0;
            Span<double> t9 = stackalloc double[1];
            for (int j = i; j < m; j++)
            {
                var b = _supports[sup[j]];
                double ratio = Separation(a, b) / Math.Max(a.Diam, b.Diam);
                Complex p;
                if (ratio > NearRatio) p = FarEntry(a, b, q, null, default);
                else
                {
                    var terms = _pairs[a.Class, b.Class].Terms;
                    int held = terms.Length + Film.Length;
                    if (kept is null)
                    {
                        foreach (var t in terms) { Moments(a, b, t.Plane, ratio < TouchingRatio, t9); made.Add(t9[0]); }
                        foreach (double d in Film) made.Add(FilmMoment(a, b, d, ratio < TouchingRatio));
                    }
                    ReadOnlySpan<double> mm = kept is null
                        ? System.Runtime.InteropServices.CollectionsMarshal.AsSpan(made)[^held..]
                        : kept[i].AsSpan(at, held);
                    at += held;
                    p = NearEntry(a, b, ratio < TouchingRatio, mm, false, q, null, default);
                }
                z[j, i] = p / (a.Area * b.Area);
            }
            if (fresh is not null) fresh[i] = [.. made];
        });
        _staticMoments ??= fresh;
        PlanarFill.MirrorLowerToUpper(_st, z);
        return z;
    }

    /// <summary>
    /// The same surfaces carrying current along <paramref name="axis"/>: the vector potential of a TEM line is the air-filled
    /// electrostatic one, so (jωμ₀·P_air + Z_metal)·I = E is solved where <see cref="Statics"/> solves P·q = ε₀φ, and
    /// <see cref="Statics.Charge"/> at ε₀E gives I for a field E. Exact down to DC, where current is no longer spread as the charge.
    /// </summary>
    public Statics CurrentsIn(Mat<Complex> air, PlanarBasisDirection axis, double omega)
    {
        int m = air.RowCount;
        var z = new Mat<Complex>(m, m);
        Complex jwm = Complex.ImaginaryOne * omega * EmConstants.Mu0;
        for (int j = 0; j < m; j++) for (int i = 0; i < m; i++) z[i, j] = jwm * air[i, j];

        var level = Enumerable.Range(0, Mesh.Thick.Length).Select(l => ValuesOf(l, omega)).ToArray();
        int cells = Mesh.Sheet.Cells.Count;
        var wallsOf = new List<PlanarWallPanel>?[cells];
        foreach (var p in Mesh.Panels) (wallsOf[p.Cell] ??= []).Add(p);
        bool x = axis == PlanarBasisDirection.X;
        int at = 0;
        for (int c = 0; c < cells; c++)
        {
            var cell = Mesh.Sheet.Cells[c];
            int bottom = at++, top = Mesh.TopCell[c] >= 0 ? at++ : -1;
            if (top < 0 || level[cell.LayerIndex] is not { } v) continue;
            double xx = 0, xy = 0, yy = 0;
            foreach (var w in wallsOf[c] ?? [])
            {
                double tx = (w.End.X - w.Start.X) / w.Length, ty = (w.End.Y - w.Start.Y) / w.Length, k = w.Length / cell.Area;
                xx += k * tx * tx; xy += k * tx * ty; yy += k * ty * ty;
            }
            var (exx, _, eyy) = EvenImpedance(new MetalCell(cell.LayerIndex, xx, xy, yy, []), v);
            Complex even = x ? exx : eyy, same = 0.5 * (even + v.Odd) / cell.Area, across = 0.5 * (even - v.Odd) / cell.Area;
            z[bottom, bottom] += same; z[top, top] += same; z[bottom, top] += across; z[top, bottom] += across;
        }
        for (int p = 0; p < Mesh.Panels.Count; p++)
            foreach (int k in _panelSupports[p])
            {
                if (level[Mesh.Panels[p].Level] is { } v) z[at, at] += v.Along * v.Thickness / _supports[k].Area;
                at++;
            }
        return new Statics(this, SymmetricFactorization.Factor(z, _st), _staticCell);
    }
}
