namespace CircuitRF.Engine.Mom;

/// <summary>
/// <b>The arcs two levels share over one via.</b> A post joins two levels only through elements they both have, and a turn's metal is
/// wider on one level than on the other, so each on its own cuts the arc into other columns and rows. Each states what it needs here
/// and both take the finer: the same centre, the same cuts, and the same rows across the post.
/// </summary>
internal sealed class PlanarBandSharedArcs
{
    /// <summary>One arc over one post: its centre, the post's radii and the rows between them, the first and last cut with this
    /// many columns between, and how many columns the step rule wants of the whole turn.</summary>
    internal sealed record Arc(BandPt C, double[] Rows, double From, double To, int Columns, int Rule, int Level);

    private readonly List<Arc> _arcs = [];

    /// <summary>True when an arc changed after another level had taken it: that level is meshed again.</summary>
    public bool Changed { get; private set; }

    public void Restart() => Changed = false;

    /// <summary>What <paramref name="mine"/> is meshed as, or null when the levels' arcs do not fit one another.</summary>
    /// <param name="start">The drawn arc's own ends, which the shared cuts must lie between.</param>
    public Arc? Take(Arc mine, double start, double end)
    {
        const double same = 5e-3;                       // µm: a few database units' rounding
        for (int i = 0; i < _arcs.Count; i++)
        {
            var a = _arcs[i];
            if ((a.C - mine.C).Len > same || Math.Abs(a.Rows[0] - mine.Rows[0]) > same || Math.Abs(a.Rows[^1] - mine.Rows[^1]) > same) continue;
            double turn = a.From - mine.From - Math.IEEERemainder(a.From - mine.From, 2 * Math.PI);
            double from = Math.Max(a.From, mine.From + turn), to = Math.Min(a.To, mine.To + turn);
            double step = (mine.To - mine.From) / mine.Columns;
            if (Math.Abs(a.From - mine.From - turn) > step || Math.Abs(a.To - mine.To - turn) > step) continue;       // another stretch of the turn
            if (from - turn <= start || to - turn >= end) return null;
            var next = a with { From = from, To = to, Columns = Math.Max(a.Columns, mine.Columns), Rule = Math.Max(a.Rule, mine.Rule), Rows = Better(a.Rows, mine.Rows) };
            if ((from > a.From + 1e-9 || to < a.To - 1e-9 || next.Columns != a.Columns || next.Rule != a.Rule || !ReferenceEquals(next.Rows, a.Rows)))
            {
                if (a.Level != mine.Level) Changed = true;
                _arcs[i] = next;
            }
            else next = a;
            return next with { From = next.From - turn, To = next.To - turn };
        }
        _arcs.Add(mine);
        return mine;

        // more rows, and of as many the more even
        static double[] Better(double[] a, double[] b)
        {
            if (a.Length != b.Length) return a.Length > b.Length ? a : b;
            return Least(b) > Least(a) + 1e-3 ? b : a;
        }
        static double Least(double[] r) => Enumerable.Range(1, r.Length - 1).Min(j => r[j] - r[j - 1]);
    }
}
