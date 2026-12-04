// BST-10 — THE DC NETWORK TAKES ONE NODE PER ATOM OF A CELL THAT CARRIES STRIP HALVES.
//
// A band row element is long and thin, and the triangles beside it each hand it a STRIP half: a basis whose divergence
// pulse sits on the strip of the row that the triangle's edge spans (PCM-4). That is right at RF, where the charge is
// where the pulse puts it. At DC the network had ONE node per cell, so the continuity equation was tested over the whole
// row: a current entering the row through one strip and leaving through another conserved charge on the row as a whole
// and crossed no resistance on the way. The row was a lossless bus along the line, and the longer it was against the
// triangles beside it the more of the line it shorted (RESOLVED.md §BST-9 §3: 36 mΩ/mm against 406.5 at 4 across, 2 at
// 8 across).
//
// The fix is the PMS-6 move: the DC network takes finer nodes than the RF basis has cells. A cell carrying strip halves
// is cut along every half's sides into ATOMS, each a node — the refined mesh the strips imply. Every half on the cell is
// carried on the atoms next to the face it enters by, and a rooftop across each cut between two atoms carries current on
// from there, in the same mixed (Gram) form as every other band branch. A half's ±1 is paired with the atoms by the
// exact divergence pairing, the fraction of its support on each. A strip is swept along the cell's side edges, so its
// sides run along one of the cell's two side directions; the cuts are lines along both, and where both families cut,
// the cell and its atoms are parallelograms.
// No RF unknown is added and the RF matrix is untouched.

namespace CircuitRF.Engine.Mom;

/// <summary>
/// <b>BST-10 — the atoms of the cells that carry strip halves.</b> One plan per mesh; see the file header.
/// </summary>
internal sealed class PlanarDcAtoms
{
    /// <summary>A measurement seam, not a setting: false rebuilds the pre-BST-10 network (one node per cell) wherever
    /// <see cref="PlanarDcSolve.Solve"/> is not told explicitly. The answer it gives on a band is wrong, so nothing in the
    /// product reaches it; the spike harness sets it to tabulate before against after through the whole run.</summary>
    internal static bool Split = true;

    /// <summary>
    /// One split cell. Two cut families: cuts at positions <see cref="CutsU"/> along the unit normal U of the cell's side
    /// direction D2 (lines running along D2), and at <see cref="CutsV"/> along the unit normal V of D1. Atom (i, j) lies
    /// between CutsU[i..i+1] and CutsV[j..j+1]; its index is <c>j·NU + i</c>.
    /// </summary>
    internal sealed record Plan(int Cell, EmPoint U, EmPoint V, double[] CutsU, double[] CutsV, EmPoint[][] Rings)
    {
        public int NU => CutsU.Length - 1;
        public int NV => CutsV.Length - 1;
        public int Index(int i, int j) => j * NU + i;
    }

    private readonly Dictionary<int, Plan> _plans = [];

    /// <summary>Cells that carry a strip half but were not split: not a quadrilateral, a half flowing along neither
    /// side direction, or strips along both on a cell that is not a parallelogram.</summary>
    public List<int> DeclinedCells { get; } = [];

    public int Declined => DeclinedCells.Count;
    public int SplitCells => _plans.Count;
    public int AtomCount { get { int n = 0; foreach (var p in _plans.Values) n += p.Rings.Length; return n; } }

    /// <summary>The plans in cell order.</summary>
    public IEnumerable<Plan> Plans => _plans.Values;

    public bool TryGet(int cell, out Plan plan) => _plans.TryGetValue(cell, out plan!);

    public int NodesOf(int cell) => _plans.TryGetValue(cell, out var p) ? p.Rings.Length : 1;

    /// <summary>Plans every cell on which a half in <paramref name="halves"/> covers less than the whole cell.</summary>
    public static PlanarDcAtoms Build(PlanarMesh mesh, IReadOnlyList<(PlanarBasisHalf A, PlanarBasisHalf B)?> halves)
    {
        var atoms = new PlanarDcAtoms();
        var partial = new SortedSet<int>();
        var all     = new Dictionary<int, List<PlanarBasisHalf>>();
        foreach (var pair in halves)
        {
            if (pair is not { } hp) continue;
            foreach (var h in (PlanarBasisHalf[])[hp.A, hp.B])
            {
                (all.TryGetValue(h.CellIndex, out var la) ? la : all[h.CellIndex] = []).Add(h);
                if (IsPartial(mesh, h)) partial.Add(h.CellIndex);
            }
        }
        foreach (int c in partial)
        {
            if (PlanOf(mesh, c, all[c]) is { } plan) atoms._plans[c] = plan;
            else atoms.DeclinedCells.Add(c);
        }
        return atoms;
    }

    private static bool IsPartial(PlanarMesh mesh, PlanarBasisHalf h)
    {
        if (h.IsWholeCell) return false;
        var c = mesh.Cells[h.CellIndex];
        return h.Area < (1 - 1e-9) * (c.Shape?.Area ?? c.Area);
    }

    public static IReadOnlyList<EmPoint> RingOf(PlanarCell c)
        => c.Shape?.Ring ?? [new(c.XMin, c.YMin), new(c.XMax, c.YMin), new(c.XMax, c.YMax), new(c.XMin, c.YMax)];

    /// <summary>The direction a half's current flows at its centroid (unit), or null for none.</summary>
    internal static EmPoint? FlowOf(PlanarBasisHalf h)
    {
        double x = h.Current.C0x, y = h.Current.C0y, n = Math.Sqrt(x * x + y * y);
        return n > 0 ? new EmPoint(x / n, y / n) : null;
    }

    private static EmPoint Unit(EmPoint a, EmPoint b)
    {
        double x = b.X - a.X, y = b.Y - a.Y, n = Math.Sqrt(x * x + y * y);
        return new EmPoint(x / n, y / n);
    }

    private static double Dot(EmPoint a, EmPoint b) => a.X * b.X + a.Y * b.Y;
    private static double Cross(EmPoint a, EmPoint b) => a.X * b.Y - a.Y * b.X;
    private static bool Parallel(EmPoint a, EmPoint b) => Math.Abs(Cross(a, b)) <= 1e-6;

    private static (double Lo, double Hi) Range(IReadOnlyList<EmPoint> ring, EmPoint n)
    {
        double lo = double.MaxValue, hi = double.MinValue;
        foreach (var p in ring) { double u = Dot(p, n); lo = Math.Min(lo, u); hi = Math.Max(hi, u); }
        return (lo, hi);
    }

    private static Plan? PlanOf(PlanarMesh mesh, int c, List<PlanarBasisHalf> all)
    {
        var cell = mesh.Cells[c];
        if (cell.IsCut || cell.IsBlock) return null;
        var ring = RingOf(cell);
        if (ring.Count != 4) return null;
        var d1 = Unit(ring[0], ring[1]);
        var d2 = Unit(ring[1], ring[2]);
        bool parallelogram = Parallel(d1, Unit(ring[3], ring[2])) && Parallel(d2, Unit(ring[0], ring[3]));
        var u = new EmPoint(-d2.Y, d2.X);              // normal of D2: positions the cuts that run along D2
        var v = new EmPoint(-d1.Y, d1.X);
        var (uLo, uHi) = Range(ring, u);
        var (vLo, vHi) = Range(ring, v);

        var setU = new List<double> { uLo, uHi };
        var setV = new List<double> { vLo, vHi };
        foreach (var h in all)
        {
            if (FlowOf(h) is not { } f) return null;
            if (!Parallel(f, d1) && !Parallel(f, d2)) return null;
            var (a, b) = Range(h.Ring, u);
            setU.Add(a); setU.Add(b);
            (a, b) = Range(h.Ring, v);
            setV.Add(a); setV.Add(b);
        }
        var cutsU = Merge(setU, uLo, uHi);
        var cutsV = Merge(setV, vLo, vHi);
        if (cutsU.Length < 3 && cutsV.Length < 3) return null;
        if (cutsU.Length > 2 && cutsV.Length > 2 && !parallelogram) return null;

        int nu = cutsU.Length - 1, nv = cutsV.Length - 1;
        var rings = new EmPoint[nu * nv][];
        for (int j = 0; j < nv; j++)
            for (int i = 0; i < nu; i++)
            {
                var r = Slab(Slab(ring, u, cutsU[i], cutsU[i + 1]), v, cutsV[j], cutsV[j + 1]);
                if (r.Count < 3) return null;
                rings[j * nu + i] = [.. r];
            }
        return new Plan(c, u, v, cutsU, cutsV, rings);
    }

    private static double[] Merge(List<double> set, double lo, double hi)
    {
        set.Sort();
        double tol = 1e-6 * (hi - lo);
        var cuts = new List<double>();
        foreach (var x in set)
        {
            if (x < lo + tol && cuts.Count > 0) continue;
            if (cuts.Count == 0 || x - cuts[^1] > tol) cuts.Add(Math.Min(x, hi));
        }
        cuts[0] = lo;
        if (hi - cuts[^1] <= tol) cuts[^1] = hi; else cuts.Add(hi);
        return [.. cuts];
    }

    /// <summary>The part of <paramref name="ring"/> with a ≤ r·n ≤ b. A bound within round-off of the ring's own extent is
    /// not clipped at all, and a vertex within round-off of a cut is kept where it is, so a piece of a quadrilateral cut
    /// along its own sides stays a quadrilateral.</summary>
    internal static List<EmPoint> Slab(IReadOnlyList<EmPoint> ring, EmPoint n, double a, double b)
    {
        var (lo, hi) = Range(ring, n);
        double tol = 1e-9 * Math.Max(hi - lo, Span(ring));
        var r = new List<EmPoint>(ring);
        if (a > lo + tol) r = HalfPlane(r, n, a, keepAbove: true, tol);
        if (b < hi - tol) r = HalfPlane(r, n, b, keepAbove: false, tol);
        return r;
    }

    private static double Span(IReadOnlyList<EmPoint> ring)
    {
        double s = 0;
        foreach (var p in ring) s = Math.Max(s, Math.Abs(p.X - ring[0].X) + Math.Abs(p.Y - ring[0].Y));
        return s;
    }

    private static List<EmPoint> HalfPlane(List<EmPoint> ring, EmPoint n, double c, bool keepAbove, double tol)
    {
        var output = new List<EmPoint>(ring.Count + 2);
        for (int k = 0; k < ring.Count; k++)
        {
            var cur = ring[k]; var prev = ring[(k + ring.Count - 1) % ring.Count];
            double sc = (Dot(cur, n) - c) * (keepAbove ? 1 : -1);
            double sp = (Dot(prev, n) - c) * (keepAbove ? 1 : -1);
            bool inC = sc >= -tol, inP = sp >= -tol;
            if (inC)
            {
                if (!inP && sc > tol) output.Add(Lerp(prev, cur, sp, sc));
                output.Add(cur);
            }
            else if (inP && sp > tol) output.Add(Lerp(prev, cur, sp, sc));
        }
        var clean = new List<EmPoint>(output.Count);
        foreach (var p in output)
            if (clean.Count == 0 || Math.Abs(p.X - clean[^1].X) + Math.Abs(p.Y - clean[^1].Y) > tol) clean.Add(p);
        if (clean.Count > 1 && Math.Abs(clean[0].X - clean[^1].X) + Math.Abs(clean[0].Y - clean[^1].Y) <= tol)
            clean.RemoveAt(clean.Count - 1);
        return clean;
    }

    private static EmPoint Lerp(EmPoint p, EmPoint q, double sp, double sq)
    {
        double t = sp / (sp - sq);
        return new EmPoint(p.X + t * (q.X - p.X), p.Y + t * (q.Y - p.Y));
    }

    private static double AbsArea(IReadOnlyList<EmPoint> r)
        => r.Count < 3 ? 0 : Math.Abs(PolygonIntegrals.Area(r, r[0].X, r[0].Y));

    /// <summary>
    /// The divergence pairing of a half with each atom of its cell: the fraction of its support on the atom, normalised so
    /// the half's ±1 is conserved exactly. A cell with no plan is one atom of weight 1.
    /// </summary>
    public (int Atom, double W)[] Weights(PlanarBasisHalf h)
        => _plans.TryGetValue(h.CellIndex, out var p) ? Spread(p, h.Ring) : [(0, 1.0)];

    /// <summary>The area fraction of the whole cell on each atom (a vertical basis's foot).</summary>
    public (int Atom, double W)[] CellWeights(PlanarMesh mesh, int cell)
        => _plans.TryGetValue(cell, out var p) ? Spread(p, RingOf(mesh.Cells[cell])) : [(0, 1.0)];

    private static (int Atom, double W)[] Spread(Plan p, IReadOnlyList<EmPoint> support)
    {
        var w = new List<(int, double)>(p.Rings.Length);
        double total = 0;
        for (int j = 0; j < p.NV; j++)
        {
            var row = Slab(support, p.V, p.CutsV[j], p.CutsV[j + 1]);
            if (row.Count < 3) continue;
            for (int i = 0; i < p.NU; i++)
            {
                double a = AbsArea(Slab(row, p.U, p.CutsU[i], p.CutsU[i + 1]));
                if (a <= 0) continue;
                w.Add((p.Index(i, j), a));
                total += a;
            }
        }
        double cutoff = 1e-9 * total, kept = 0;
        var r = new List<(int, double)>(w.Count);
        foreach (var (k, a) in w) if (a > cutoff) { r.Add((k, a)); kept += a; }
        var arr = r.ToArray();
        for (int i = 0; i < arr.Length; i++) arr[i].Item2 /= kept;
        return arr;
    }

    private static int SlabAt(double[] cuts, double x)
    {
        for (int k = 0; k + 1 < cuts.Length; k++) if (x <= cuts[k + 1]) return k;
        return cuts.Length - 2;
    }

    /// <summary>
    /// The rooftop model: a half on a split cell, carried on the atoms beside the face it enters by — the slab of atoms
    /// along that face, over the half's own extent along it. Null when that is the half's own support already (nothing to
    /// change) or the piece is not a quadrilateral with parallel sides.
    /// </summary>
    public static PlanarBasisHalf? Restrict(PlanarMesh mesh, Plan p, PlanarBasisHalf h, EmPoint e0, EmPoint e1)
    {
        if (FlowOf(h) is not { } f) return null;
        var ring = RingOf(mesh.Cells[p.Cell]);
        var mid = new EmPoint(0.5 * (e0.X + e1.X), 0.5 * (e0.Y + e1.Y));
        IReadOnlyList<EmPoint> piece;
        // The flow is along D2 or D1. Along D2 the face is at an end of V's range: keep the V slab there over the half's U
        // extent. Along D1, the same with the roles swapped.
        bool alongD2 = Math.Abs(Dot(f, p.V)) >= Math.Abs(Dot(f, p.U));
        if (alongD2)
        {
            if (p.NV == 1) return null;
            int j = SlabAt(p.CutsV, Dot(mid, p.V));
            var (a, b) = Range(h.Ring, p.U);
            piece = Slab(Slab(ring, p.V, p.CutsV[j], p.CutsV[j + 1]), p.U, a, b);
        }
        else
        {
            if (p.NU == 1) return null;
            int i = SlabAt(p.CutsU, Dot(mid, p.U));
            var (a, b) = Range(h.Ring, p.V);
            piece = Slab(Slab(ring, p.U, p.CutsU[i], p.CutsU[i + 1]), p.V, a, b);
        }
        if (piece.Count != 4) return null;
        try { return PlanarBasisFunctions.QuadHalfOnPiece(h.CellIndex, piece, e0, e1, h.Sign); }
        catch (ArgumentException) { return null; }
    }

    /// <summary>Every internal cut between two neighbouring atoms: their indices and the shared segment.</summary>
    public static IEnumerable<(int A, int B, EmPoint P0, EmPoint P1)> Links(Plan p)
    {
        for (int j = 0; j < p.NV; j++)
            for (int i = 0; i + 1 < p.NU; i++)
                if (Shared(p.Rings[p.Index(i, j)], p.U, p.CutsU[i + 1], p.CutsU[^1] - p.CutsU[0]) is { } s)
                    yield return (p.Index(i, j), p.Index(i + 1, j), s.P0, s.P1);
        for (int j = 0; j + 1 < p.NV; j++)
            for (int i = 0; i < p.NU; i++)
                if (Shared(p.Rings[p.Index(i, j)], p.V, p.CutsV[j + 1], p.CutsV[^1] - p.CutsV[0]) is { } s)
                    yield return (p.Index(i, j), p.Index(i, j + 1), s.P0, s.P1);
    }

    private static (EmPoint P0, EmPoint P1)? Shared(EmPoint[] ring, EmPoint n, double c, double span)
    {
        double tol = 1e-9 * span;
        var on = new List<EmPoint>(2);
        foreach (var q in ring) if (Math.Abs(Dot(q, n) - c) <= tol) on.Add(q);
        return on.Count == 2 ? (on[0], on[1]) : null;
    }

    public static double Length(EmPoint a, EmPoint b) => Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));

    public static EmPoint Centroid(EmPoint[] r)
    {
        double a = PolygonIntegrals.Area(r, r[0].X, r[0].Y);
        return new EmPoint(r[0].X + PolygonIntegrals.AreaMoment(r, r[0].X, r[0].Y, alongX: true) / a,
                           r[0].Y + PolygonIntegrals.AreaMoment(r, r[0].X, r[0].Y, alongX: false) / a);
    }
}
