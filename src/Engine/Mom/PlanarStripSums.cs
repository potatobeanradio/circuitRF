// The strips of a cell and the cell itself, given one potential. See RESOLVED.md, "Strips that add up".

using System.Numerics;
using System.Runtime.CompilerServices;

namespace CircuitRF.Engine.Mom;

/// <summary>
/// <b>Makes the potentials of a cell's strips sum to the cell's.</b> Beside a refinement step a rooftop stands on a strip of the
/// larger cell, and the rooftop on that cell's far side stands on the whole of it (PlanarLocalGridFill.cs). A current crossing the
/// cell enters over the strips and leaves over the whole, and it carries no charge only if ∫ over the strips adds up to ∫ over the
/// cell. Quadrature gives each to 1e-5 to 1e-3 and the sums miss by that much; the matrix divides what is left by jω, so at a few
/// GHz the step reads as a series capacitor of attofarads and a coil's current stops there.
/// <para>
/// The correction is the same linear map on both sides of P: P′ = (I + E)·P·(I + E)ᵀ, where a strip's row gains its run's share of
/// what the run misses by. P′ is symmetric, and additive to round-off on both sides at once, a strip against a strip included.
/// </para>
/// </summary>
internal sealed class PlanarStripSums
{
    private static readonly ConditionalWeakTable<PlanarMesh, PlanarStripSums> Cache = new();

    /// <summary>The run each support belongs to, or −1.</summary>
    private readonly int[] _run;

    /// <summary>Per run, what its strips' mean potential gains: Σ weight·P(support, ·).</summary>
    private readonly (int Support, double Weight)[][] _gain;

    /// <summary>The runs of one cell, [first, last): they gain from the same few supports.</summary>
    private readonly (int First, int Last)[] _cells;

    public int Runs => _gain.Length;

    private PlanarStripSums(int[] run, (int, double)[][] gain, (int, int)[] cells) => (_run, _gain, _cells) = (run, gain, cells);

    /// <summary>The sums of <paramref name="supports"/>, a fill's mesh, or null when no cell of it is cut.</summary>
    public static PlanarStripSums? For(PlanarMesh supports)
    {
        if (supports.BlockSource is null) return null;
        var s = Cache.GetValue(supports, m => new PlanarStripSums(m));
        return s.Runs > 0 ? s : null;
    }

    private PlanarStripSums(PlanarMesh mesh)
    {
        var src = mesh.BlockSource!;
        int nx = src.GridX.Count - 1;
        _run = new int[mesh.Cells.Count];
        Array.Fill(_run, -1);
        var gain = new List<(int, double)[]>();

        // the block each support is of: grid positions are integers, so nothing here is a tolerance
        var blockAt = new Dictionary<(int Layer, int Position), int>();
        for (int c = 0; c < src.Cells.Count; c++)
        {
            var cell = src.Cells[c];
            if (cell.IsBand) continue;
            for (int iy = cell.IY; iy < cell.IY1; iy++)
                for (int ix = cell.IX; ix < cell.IX1; ix++) blockAt[(cell.LayerIndex, iy * nx + ix)] = c;
        }
        var of = new SortedDictionary<int, List<int>>();
        for (int s = 0; s < mesh.Cells.Count; s++)
        {
            var cell = mesh.Cells[s];
            if (cell.IsBand || !blockAt.TryGetValue((cell.LayerIndex, cell.IY * nx + cell.IX), out int c)) continue;
            (of.TryGetValue(c, out var l) ? l : of[c] = []).Add(s);
        }
        var cells = new List<(int, int)>();
        foreach (var (c, supports) in of)
        {
            if (supports.Count < 2) continue;
            int firstRun = gain.Count;
            var b = src.Cells[c];
            Dictionary<int, double>? whole = null;                  // the cell's integral, in the supports' own
            foreach (int s in supports)
                if (mesh.Cells[s] is var w && w.IX == b.IX && w.IX1 == b.IX1 && w.IY == b.IY && w.IY1 == b.IY1) whole = new() { [s] = 1 };
            foreach (bool alongX in new[] { true, false })
            {
                var strips = supports.Select(s => (Support: s, Cell: mesh.Cells[s]))
                    .Where(s => alongX ? s.Cell.IY == b.IY && s.Cell.IY1 == b.IY1 && s.Cell.IX1 - s.Cell.IX < b.IX1 - b.IX
                                       : s.Cell.IX == b.IX && s.Cell.IX1 == b.IX1 && s.Cell.IY1 - s.Cell.IY < b.IY1 - b.IY)
                    .Select(s => (s.Support, Lo: alongX ? s.Cell.IX : s.Cell.IY, Hi: alongX ? s.Cell.IX1 : s.Cell.IY1)).ToList();
                if (strips.Count > 1) Place(strips, alongX ? b.IX : b.IY, alongX ? b.IX1 : b.IY1, ref whole);
            }
            if (gain.Count > firstRun) cells.Add((firstRun, gain.Count));
        }
        _gain = [.. gain]; _cells = [.. cells];

        // The integral from the cell's edge to a cut, placed for both edges first and then run by run between placed cuts.
        void Place(List<(int Support, int Lo, int Hi)> strips, int lo, int hi, ref Dictionary<int, double>? whole)
        {
            var at = new Dictionary<int, Dictionary<int, double>> { [lo] = [] };
            if (whole is not null) at[hi] = whole;
            var free = strips.ToList();
            while (NextRun(free, at, hi) is { } run)
            {
                foreach (var s in run) free.Remove(s);
                int from = run[0].Lo, to = run[^1].Hi;
                double area = run.Sum(s => mesh.Cells[s.Support].Area);
                var miss = new Dictionary<int, double>();
                if (at.TryGetValue(to, out var end))
                {
                    Add(miss, end, 1); Add(miss, at[from], -1);
                    foreach (var s in run) Add(miss, new() { [s.Support] = 1 }, -1);
                    foreach (var s in run) _run[s.Support] = gain.Count;
                    // of integrals to of means: P's rows are averages over the support
                    gain.Add([.. miss.Where(t => t.Value != 0).OrderBy(t => t.Key).Select(t => (t.Key, t.Value * mesh.Cells[t.Key].Area / area))]);
                }
                var here = at[from];
                foreach (var s in run)
                {
                    here = new(here);
                    Add(here, new() { [s.Support] = 1 }, 1);
                    Add(here, miss, mesh.Cells[s.Support].Area / area);
                    at.TryAdd(s.Hi, here);
                }
            }
            whole ??= at.GetValueOrDefault(hi);
        }

        static void Add(Dictionary<int, double> to, Dictionary<int, double> what, double times)
        {
            foreach (var (k, v) in what) to[k] = to.GetValueOrDefault(k) + times * v;
        }

        // strips end to end from one placed cut to another; to the cell's far edge first, when nothing else gives its integral
        static List<(int Support, int Lo, int Hi)>? NextRun(List<(int Support, int Lo, int Hi)> free, Dictionary<int, Dictionary<int, double>> at, int hi)
        {
            foreach (var first in free)
                if (at.ContainsKey(first.Lo) && Walk([first]) is { } run) return run;
            return null;

            List<(int, int, int)>? Walk(List<(int Support, int Lo, int Hi)> run)
            {
                int end = run[^1].Hi;
                if (end == hi || at.ContainsKey(end)) return run;
                foreach (var next in free)
                    if (next.Lo == end && Walk([.. run, next]) is { } r) return r;
                return null;
            }
        }
    }

    /// <summary>
    /// The sums of a band fill's supports, or null when none of its grid cells is cut. A band element meets a grid cell over part of a
    /// side, so its half there is one more strip of the cell, at a length that is no grid line, beside the grid's own. The grid's
    /// supports keep the corrections their own block has; the band's strips are made to agree with those.
    /// </summary>
    public static PlanarStripSums? ForBand(PlanarBandCores cores)
    {
        var mesh = cores.Mesh; var sup = cores.Supports; var src = mesh.BlockSource;
        var grid = cores.GridCellCount > 0 ? For(cores.GridCores.Mesh) : null;
        int nx = mesh.GridX.Count - 1;
        var blockAt = new Dictionary<(int Layer, int Position), int>();
        if (src is not null)
            for (int c = 0; c < src.Cells.Count; c++)
            {
                var cell = src.Cells[c];
                if (cell.IsBand) continue;
                for (int iy = cell.IY; iy < cell.IY1; iy++)
                    for (int ix = cell.IX; ix < cell.IX1; ix++) blockAt[(cell.LayerIndex, iy * nx + ix)] = c;
            }
        var of = new SortedDictionary<int, List<int>>();
        for (int s = 0; s < sup.Length; s++)
        {
            var cell = mesh.Cells[sup[s].Cell];
            if (cell.IsBand || cell.IsCut) continue;
            int c = sup[s].Cell;
            if (src is not null && !blockAt.TryGetValue((cell.LayerIndex, cell.IY * nx + cell.IX), out c)) continue;
            (of.TryGetValue(c, out var l) ? l : of[c] = []).Add(s);
        }

        var run = new int[sup.Length];
        Array.Fill(run, -1);
        var gain = new List<(int, double)[]>();
        var cells = new List<(int, int)>();
        foreach (var (c, supports) in of)
        {
            if (supports.Count < 2) continue;
            int first = gain.Count;
            var b = (src ?? mesh).Cells[c];
            var x = new Axis(b.XMin, b.XMax); var y = new Axis(b.YMin, b.YMax);
            bool AcrossY(int s) => y.IsWhole(sup[s].Y0, sup[s].Y1);
            bool AcrossX(int s) => x.IsWhole(sup[s].X0, sup[s].X1);
            Dictionary<int, double>? Known(int s) => (AcrossY(s) ? x.Between(sup[s].X0, sup[s].X1) : null) ?? (AcrossX(s) ? y.Between(sup[s].Y0, sup[s].Y1) : null);
            void Place(int s, Dictionary<int, double> v)
            {
                if (AcrossY(s)) x.Link(sup[s].X0, sup[s].X1, v);
                if (AcrossX(s)) y.Link(sup[s].Y0, sup[s].Y1, v);
                if ((x.Between(b.XMin, b.XMax) ?? y.Between(b.YMin, b.YMax)) is { } whole) { x.Link(b.XMin, b.XMax, whole); y.Link(b.YMin, b.YMax, whole); }
            }

            var runOf = new Dictionary<int, int>();
            var rest = new List<int>();
            foreach (int s in supports)
            {
                int g = cores.SupportOfCell[sup[s].Cell] == s ? cores.GridCellOf[sup[s].Cell] : -1;
                if (g < 0) { rest.Add(s); continue; }
                var v = new Dictionary<int, double> { [s] = 1 };
                if (grid is not null && grid._run[g] is >= 0 and var gr)
                {
                    if (!runOf.TryGetValue(gr, out int r))
                    {
                        runOf[gr] = r = gain.Count;
                        gain.Add([.. grid._gain[gr].Select(t => (cores.SupportOfCell[cores.CellOfGrid[t.Support]], t.Weight))]);
                    }
                    run[s] = r;
                    foreach (var (k, w) in gain[r]) v[k] = v.GetValueOrDefault(k) + w * sup[s].Area / sup[k].Area;
                }
                Place(s, v);
            }
            foreach (int s in rest.OrderBy(s => sup[s].Area).ThenBy(s => s))
            {
                var own = new Dictionary<int, double> { [s] = 1 };
                if (Known(s) is not { } v) { Place(s, own); continue; }
                run[s] = gain.Count;
                v = new(v);
                v[s] = v.GetValueOrDefault(s) - 1;
                gain.Add([.. v.Where(t => Math.Abs(t.Value) > 1e-12).OrderBy(t => t.Key).Select(t => (t.Key, t.Value * sup[t.Key].Area / sup[s].Area))]);
            }
            if (gain.Count > first) cells.Add((first, gain.Count));
        }
        return gain.Count == 0 ? null : new PlanarStripSums(run, [.. gain], [.. cells]);
    }

    /// <summary>The cuts of one cell along one axis, and the integral between any two that supports join.</summary>
    private sealed class Axis(double lo, double hi)
    {
        private const double Same = 1e-11;                      // metres: a band edge's end on a cell's corner
        private readonly List<(double At, int Piece, Dictionary<int, double> From)> _cuts = [];

        public bool IsWhole(double a, double b) => Math.Abs(a - lo) < Same && Math.Abs(b - hi) < Same;

        private int Cut(double at)
        {
            int i = _cuts.FindIndex(c => Math.Abs(c.At - at) < Same);
            if (i < 0) { i = _cuts.Count; _cuts.Add((at, i, [])); }
            return i;
        }

        public Dictionary<int, double>? Between(double a, double b)
        {
            var (from, to) = (_cuts[Cut(a)], _cuts[Cut(b)]);
            return from.Piece == to.Piece ? Sum(to.From, from.From, -1) : null;
        }

        public void Link(double a, double b, Dictionary<int, double> v)
        {
            var (from, to) = (_cuts[Cut(a)], _cuts[Cut(b)]);
            if (from.Piece == to.Piece) return;
            var by = Sum(Sum(from.From, v, 1), to.From, -1);
            for (int i = 0; i < _cuts.Count; i++)
                if (_cuts[i].Piece == to.Piece) _cuts[i] = (_cuts[i].At, from.Piece, Sum(_cuts[i].From, by, 1));
        }

        private static Dictionary<int, double> Sum(Dictionary<int, double> a, Dictionary<int, double> b, double times)
        {
            var r = new Dictionary<int, double>(a);
            foreach (var (k, v) in b) r[k] = r.GetValueOrDefault(k) + times * v;
            return r;
        }
    }

    /// <summary>One P's corrections, formed once: what each run gains against every support, and against every other run.</summary>
    public sealed class Shifts
    {
        private readonly int[] _run;
        private readonly Complex[][] _support;
        private readonly Complex[][] _runs;

        internal Shifts(PlanarStripSums s, PlanarFillSettings st, Func<int, int, Complex> p)
        {
            _run = s._run;
            int m = _run.Length, n = s.Runs;
            _support = new Complex[n][]; _runs = new Complex[n][];
            PlanarFill.ForRowsOf(st, s._cells.Length, c =>
            {
                var rows = new Dictionary<int, Complex[]>();
                for (int r = s._cells[c].First; r < s._cells[c].Last; r++)
                {
                    var row = new Complex[m];
                    foreach (var (x, w) in s._gain[r])
                    {
                        if (!rows.TryGetValue(x, out var of))
                        {
                            rows[x] = of = new Complex[m];
                            for (int b = 0; b < m; b++) of[b] = p(x, b);
                        }
                        for (int b = 0; b < m; b++) row[b] += w * of[b];
                    }
                    _support[r] = row;
                }
            });
            for (int r = 0; r < n; r++) _runs[r] = new Complex[n];
            for (int r = 0; r < n; r++)
                for (int q = 0; q <= r; q++)
                {
                    Complex v = Complex.Zero;
                    foreach (var (y, w) in s._gain[q]) v += w * _support[r][y];
                    _runs[r][q] = _runs[q][r] = v;
                }
        }

        /// <summary>What P′(a, b) has over P(a, b).</summary>
        public Complex Of(int a, int b)
        {
            int ra = _run[a], rb = _run[b];
            Complex v = ra >= 0 ? _support[ra][b] : Complex.Zero;
            if (rb < 0) return v;
            v += _support[rb][a];
            return ra >= 0 ? v + _runs[ra][rb] : v;
        }
    }

    public Shifts Against(PlanarFillSettings st, Func<int, int, Complex> p) => new(this, st, p);
}
