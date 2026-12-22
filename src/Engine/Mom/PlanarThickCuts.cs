using System.Numerics;

namespace CircuitRF.Engine.Mom;

/// <summary>
/// The cells of a thick level that rooftops and wall folds stand on in strips, beside a refinement step or a band's joint.
/// A current that crosses such a cell enters over the strips and leaves over the whole, and has no charge only if the
/// strips' potentials sum to the cell's to the last digit. Quadrature gives them to about 1e-5, which at 0.1 GHz is a sixth of
/// a coil's inductance, so the sums are made exact here.
/// </summary>
internal sealed partial class PlanarThickFill
{
    /// <summary>One cell cut across by the strips some rooftops stand on: the whole (−1 when no unknown has it) and each strip's
    /// interval of the cut coordinate.</summary>
    private readonly record struct Cut(int Whole, (int Support, double Lo, double Hi)[] Strips);

    private readonly Cut[] _cuts;

    /// <summary>Every cell with strips, once per direction it is cut in.</summary>
    private Cut[] Cuts()
    {
        var whole = new HashSet<int>();
        var cells = new List<(double Z, EmPoint[] Ring, int Support)>();
        foreach (var c in Mesh.Faces.Cells)
        {
            EmPoint[] ring = [.. PlanarThickMesh.RingOf(c)];
            double z = Mesh.Levels.Of(c.LayerIndex);
            int s = Find(ring, z);
            if (s >= 0) whole.Add(s);
            if (ring.Length == 4) cells.Add((z, ring, s));
        }
        var strips = Enumerable.Range(0, _supports.Count).Where(i => !_supports[i].Upright && !whole.Contains(i)).ToArray();
        var found = new Dictionary<(int Cell, bool AlongU), List<(int, double, double)>>();
        foreach (int i in strips)
        {
            var s = _supports[i];
            for (int k = 0; k < cells.Count; k++)
            {
                var (z, r, _) = cells[k];
                if (z != s.Z) continue;
                double ax = r[1].X - r[0].X, ay = r[1].Y - r[0].Y, bx = r[3].X - r[0].X, by = r[3].Y - r[0].Y, det = ax * by - ay * bx;
                (double U, double V) Of(double x, double y) => (((x - r[0].X) * by - (y - r[0].Y) * bx) / det, (ax * (y - r[0].Y) - ay * (x - r[0].X)) / det);
                var (cu, cv) = Of(s.X, s.Y);
                if (cu < 0 || cu > 1 || cv < 0 || cv > 1) continue;
                double u0 = 2, u1 = -1, v0 = 2, v1 = -1;
                foreach (var p in s.Ring) { var (u, v) = Of(p.X, p.Y); u0 = Math.Min(u0, u); u1 = Math.Max(u1, u); v0 = Math.Min(v0, v); v1 = Math.Max(v1, v); }
                bool alongU = v0 < 1e-6 && v1 > 1 - 1e-6;
                if (!alongU && !(u0 < 1e-6 && u1 > 1 - 1e-6)) continue;
                if (!found.TryGetValue((k, alongU), out var list)) found[(k, alongU)] = list = [];
                list.Add(alongU ? (i, u0, u1) : (i, v0, v1));
                break;
            }
        }
        return [.. found.OrderBy(f => f.Key).Select(f => new Cut(cells[f.Key.Cell].Support, [.. f.Value]))];
    }

    /// <summary>A run of strips between two cut coordinates whose potential is known once the runs before it are placed.</summary>
    private static List<(int From, int To, int[] Members)> Runs(Cut c, out List<double> points)
    {
        var at = new List<double> { 0, 1 };
        int Point(double t)
        {
            int k = at.FindIndex(p => Math.Abs(p - t) < 1e-6);
            if (k < 0) { k = at.Count; at.Add(t); }
            return k;
        }
        var ends = c.Strips.Select(s => (Lo: Point(s.Lo), Hi: Point(s.Hi))).ToArray();
        var placed = new HashSet<int> { 0, 1 };
        var used = new bool[ends.Length];
        var runs = new List<(int, int, int[])>();
        for (int first = 0; first < ends.Length; first++)
        {
            // depth first from every placed point through free strips to the next placed one
            if (used[first] || !placed.Contains(ends[first].Lo)) continue;
            var run = new List<int> { first };
            while (!placed.Contains(ends[run[^1]].Hi))
            {
                int next = Array.FindIndex(ends, e => e.Lo == ends[run[^1]].Hi);
                if (next < 0) break;
                run.Add(next);
            }
            if (!placed.Contains(ends[run[^1]].Hi)) continue;      // it stops short of the cell's far side: nothing to sum to
            foreach (int r in run) { used[r] = true; placed.Add(ends[r].Hi); }
            runs.Add((ends[first].Lo, ends[run[^1]].Hi, [.. run]));
            first = -1;
        }
        points = at;
        return runs;
    }

    /// <summary>One frequency's scalar potentials between a wall's supports and every other, additive over the cut cells.</summary>
    private sealed class Additive
    {
        private readonly PlanarThickFill _f;
        private readonly FaceCharge _charge;
        private readonly Dictionary<(int Wall, int Strip), Complex> _shift = [];     // upright × strip
        private readonly Dictionary<int, (int Whole, int[] Known, int[] Free, double Share)> _rest = [];
        private readonly Dictionary<int, Complex[]> _rows = [];
        private readonly Func<int, int, Complex> _raw;

        public Additive(PlanarThickFill f, NearRow[] near, Table q, FaceCharge charge)
        {
            _f = f; _charge = charge;
            var rowOf = new Dictionary<int, int>();
            for (int k = 0; k < f._wallSupports.Length; k++) rowOf[f._wallSupports[k]] = k;
            _raw = (a, b) =>
            {
                var row = near[rowOf[a]];
                int n = Array.BinarySearch(row.Support, b);
                return n >= 0 ? f.NearEntry(f._supports[a], f._supports[b], row.Touching[n], row.Moments.AsSpan(row.Start[n]), false, q, null, default)
                              : FarEntry(f._supports[a], f._supports[b], q, null, default);
            };
            if (f._cuts.Length == 0) return;

            var plans = f._cuts.Select(c => (Cut: c, Runs: Runs(c, out var points), Points: points)).ToArray();
            var walls = f._wallSupports.Where(a => f._supports[a].Upright).ToArray();
            var gate = new object();
            PlanarFill.ForRowsOf(f._st, walls.Length, k =>
            {
                int a = walls[k];
                var mine = new List<(int Strip, Complex Shift)>();
                foreach (var (cut, runs, points) in plans)
                {
                    var at = new Complex[points.Count];
                    bool whole = cut.Whole >= 0;
                    if (whole) at[1] = _raw(a, cut.Whole);
                    foreach (var (from, to, members) in runs)
                    {
                        var p = new Complex[members.Length];
                        Complex sum = Complex.Zero; double span = 0;
                        for (int m = 0; m < p.Length; m++)
                        {
                            var s = cut.Strips[members[m]];
                            sum += p[m] = _raw(a, s.Support); span += s.Hi - s.Lo;
                        }
                        if (to == 1 && !whole) { at[1] = at[from] + sum; whole = true; }
                        Complex off = at[to] - at[from] - sum, run = at[from];
                        for (int m = 0; m < p.Length; m++)
                        {
                            var s = cut.Strips[members[m]];
                            Complex d = off * ((s.Hi - s.Lo) / span);
                            mine.Add((s.Support, d));
                            run += p[m] + d;
                            int end = points.FindIndex(t => Math.Abs(t - s.Hi) < 1e-6);
                            if (end > 1) at[end] = run;
                        }
                    }
                }
                lock (gate) foreach (var (strip, d) in mine) _shift[(a, strip)] = _shift.GetValueOrDefault((a, strip)) + d;
            });

            // a fold on a strip the faces' fill has no number for: what the whole cell's leaves after its other strips'
            foreach (var (cut, runs, _) in plans)
            {
                if (cut.Whole < 0 || !f._fillCell.ContainsKey(cut.Whole)) continue;
                foreach (var (from, to, members) in runs)
                {
                    if (from != 0 || to != 1) continue;
                    int[] free = [.. members.Select(m => cut.Strips[m].Support).Where(s => !f._fillCell.ContainsKey(s))];
                    int[] known = [.. members.Select(m => cut.Strips[m].Support).Where(f._fillCell.ContainsKey)];
                    if (free.Length == 0 || free.Any(s => !rowOf.ContainsKey(s) || _rest.ContainsKey(s))) continue;
                    double area = free.Sum(s => f._supports[s].Area);
                    foreach (int s in free) _rest[s] = (cut.Whole, known, free, f._supports[s].Area / area);
                }
            }
            int nf = f.Mesh.Faces.Bases.Count;
            var strips = _rest.Keys.ToArray();
            var own = new Dictionary<int, Complex[]>();
            foreach (int s in strips) own[s] = new Complex[nf];
            PlanarFill.ForRowsOf(f._st, strips.Length, k =>
            {
                int a = strips[k];
                var r = own[a];
                for (int b = 0; b < f._supports.Count; b++)
                {
                    if (f._supports[b].Upright || !f._on[b].Exists(h => h.Unknown < nf)) continue;
                    Complex p = _raw(a, b);
                    foreach (var h in f._on[b]) if (h.Unknown < nf) r[h.Unknown] += h.Div * p;
                }
            });
            foreach (int a in strips)
            {
                var (whole, known, free, share) = _rest[a];
                var r = new Complex[nf];
                for (int j = 0; j < nf; j++)
                {
                    Complex left = f._supports[whole].Area * charge.Of(j, f._fillCell[whole]);
                    foreach (int m in known) left -= f._supports[m].Area * charge.Of(j, f._fillCell[m]);
                    foreach (int s in free) left -= own[s][j];
                    r[j] = own[a][j] + share * left;
                }
                _rows[a] = r;
            }
        }

        /// <summary>The potentials support <paramref name="a"/> sees from the faces' unknowns, when the fill has none of its own.</summary>
        public Complex[]? RowOf(int a) => _rows.GetValueOrDefault(a);

        /// <summary>The pair's scalar moment, given this fill's own number for it.</summary>
        public Complex Of(int a, int b, Complex raw)
        {
            bool ua = _f._supports[a].Upright, ub = _f._supports[b].Upright;
            if (ua && ub) return raw;
            if (ua != ub) return _shift.Count == 0 ? raw : raw + _shift.GetValueOrDefault(ua ? (a, b) : (b, a));
            bool ka = _f._fillCell.ContainsKey(a), kb = _f._fillCell.ContainsKey(b), ra = _rest.ContainsKey(a), rb = _rest.ContainsKey(b);
            if (ka && kb) return Pulse(a, b);
            if (ra && kb) return Left(a, b);
            if (ka && rb) return Left(b, a);
            if (!ra || !rb) return raw;

            var (_, _, fa, wa) = _rest[a]; var (_, _, fb, wb) = _rest[b];
            Complex da = Rest(a, s => _raw(b, s)), db = Rest(b, s => _raw(a, s)), both = Rest(a, s => Rest(b, t => Pulse(s, t)));
            foreach (int s in fa) { da -= _raw(b, s); both -= Rest(b, t => _raw(s, t)); foreach (int t in fb) both += _raw(s, t); }
            foreach (int t in fb) { db -= _raw(a, t); both -= Rest(a, s => _raw(t, s)); }
            return raw + wa * da + wb * db + wa * wb * both;
        }

        private Complex Pulse(int a, int b)
            => _f._supports[a].Area * _f._supports[b].Area * _charge.Pulse(_f._fillCell[a], _f._fillCell[b]);

        private Complex Rest(int strip, Func<int, Complex> of)
        {
            var (whole, known, _, _) = _rest[strip];
            Complex v = of(whole);
            foreach (int m in known) v -= of(m);
            return v;
        }

        private Complex Left(int strip, int cell)
        {
            var (_, _, free, share) = _rest[strip];
            Complex v = Rest(strip, s => Pulse(s, cell));
            foreach (int s in free) v -= _raw(s, cell);
            return _raw(strip, cell) + share * v;
        }
    }
}
