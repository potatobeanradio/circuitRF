namespace CircuitRF.PaDesign;

/// <summary>One target product of a die plan (§5.2).</summary>
public sealed record DieProduct(string Name, double AveragePower, double OboDb, int Priority = 1);

/// <summary>One device of one product, the die that makes it, how many in parallel, how far oversize, and the supply that
/// trims the oversize back to the power (power goes as the swing squared at a fixed load).</summary>
public sealed record DieAssignment(string Product, string Role, double NeedMm, double DieMm, int Count, double Oversize, double Supply, bool Existing);

/// <summary>A die plan: the smallest set of die sizes covering every product's devices, the grid of products against
/// dies, and what one size fewer or one more would change.</summary>
/// <param name="FewerOversize">The largest oversize one size fewer would need (NaN when one size covers everything).</param>
/// <param name="MoreOversize">The largest oversize with one size more.</param>
public sealed record DiePlan(IReadOnlyList<double> Sizes, IReadOnlyList<DieAssignment> Grid, int Dies, double WorstOversize,
    double FewerOversize, double MoreOversize, bool Feasible)
{
    /// <summary>Each product's devices from §5.1's ledger (classic two-way, the ledger's loss, roll-off and class-C step),
    /// then the smallest set of sizes such that every device is made of 1 to <paramref name="maxParallel"/> equal dies of
    /// one size, no more than <paramref name="maxOversize"/> above its need. Dies that already exist are used first, at
    /// no cost. Sizes above <paramref name="largestDie"/> are not proposed (§5.2: none above 50 mm by default).</summary>
    public static DiePlan Compute(IReadOnlyList<DieProduct> products, ProcessSpec process, double lossDb, double rollOffDb,
        bool bothCompressed, int maxParallel, double maxOversize, IReadOnlyList<double> existing, double largestDie = 50)
        => Compute(products, p =>
        {
            double alpha = TwoWay.ClassicAlpha(p.OboDb);
            double bb = (1 + alpha) / TwoWay.Lambda(p.OboDb);
            return PowerPlan.Compute(p.AveragePower * TwoWay.Lambda(p.OboDb), process, lossDb, rollOffDb, alpha, bb, bothCompressed, false, new LedgerSpread()).Ledger;
        }, AmplifierType.Doherty, process, maxParallel, maxOversize, existing, largestDie);

    /// <summary>The same for amplifiers of one type, with each product's own ledger.</summary>
    public static DiePlan Compute(IReadOnlyList<DieProduct> products, Func<DieProduct, PowerLedger> ledger, AmplifierType type, ProcessSpec process, int maxParallel, double maxOversize,
        IReadOnlyList<double> existing, double largestDie = 50)
    {
        var need = new List<(string Product, string Role, double Mm)>();
        foreach (var p in products.Take(12))
        {
            var of = ledger(p);
            foreach (var path in PaPath.Of(type)) need.Add((p.Name, path.Id, of.Mm[path.Index]));
        }
        int n = need.Count;
        maxParallel = Math.Clamp(maxParallel, 1, 8);

        // A die worth trying is one device's need over a whole count: any set of devices one die serves can be served by
        // the largest such lower end among them, so nothing better lies between.
        var cands = new List<(double Mm, bool Existing)>();
        foreach (var e in existing) if (e > 0) cands.Add((e, true));
        foreach (var d in need)
            for (int k = 1; k <= maxParallel; k++)
                if (d.Mm / k <= largestDie * (1 + 1e-9)) cands.Add((d.Mm / k, false));

        var (sizes, ok) = Cover(need.Select(x => x.Mm).ToArray(), cands, maxParallel, maxOversize);
        double fewer = double.NaN, more = double.NaN;
        if (ok)
        {
            int newSizes = sizes.Count(s => !s.Existing);
            if (newSizes > 1) fewer = SmallestOversize(need, cands, maxParallel, newSizes - 1);
            more = SmallestOversize(need, cands, maxParallel, newSizes + 1);
        }

        var grid = new List<DieAssignment>();
        double worst = 0;
        for (int i = 0; i < n; i++)
        {
            DieAssignment? best = null;
            foreach (var s in sizes)
                if (Fits(s.Mm, need[i].Mm, maxParallel, maxOversize) is { } k)
                {
                    double over = k * s.Mm / need[i].Mm - 1;
                    if (best is null || over < best.Oversize)
                        best = new DieAssignment(need[i].Product, need[i].Role, need[i].Mm, s.Mm, k, over,
                            process.Knee + process.Swing / Math.Sqrt(1 + over), s.Existing);
                }
            best ??= new DieAssignment(need[i].Product, need[i].Role, need[i].Mm, double.NaN, 0, double.NaN, double.NaN, false);
            if (!double.IsNaN(best.Oversize)) worst = Math.Max(worst, best.Oversize);
            grid.Add(best);
        }
        return new DiePlan([.. sizes.Where(s => !s.Existing).Select(s => s.Mm).OrderBy(x => x)], grid,
            grid.Sum(g => g.Count), worst, fewer, more, ok);
    }

    private static int? Fits(double die, double need, int maxParallel, double oversize)
    {
        for (int k = 1; k <= maxParallel; k++)
        {
            double m = k * die;
            if (m >= need * (1 - 1e-9) && m <= need * (1 + oversize) * (1 + 1e-9)) return k;
        }
        return null;
    }

    /// <summary>The fewest candidate sizes covering every need (existing dies free), by breadth-first search over the
    /// covered set.</summary>
    private static (List<(double Mm, bool Existing)> Sizes, bool Ok) Cover(double[] need, List<(double Mm, bool Existing)> cands,
        int maxParallel, double oversize, int maxSizes = int.MaxValue)
    {
        int n = need.Length, full = (1 << n) - 1;
        var masks = cands.Select(c =>
        {
            int m = 0;
            for (int i = 0; i < n; i++) if (Fits(c.Mm, need[i], maxParallel, oversize) is not null) m |= 1 << i;
            return m;
        }).ToArray();
        int start = 0;
        var chosen0 = new List<int>();
        for (int c = 0; c < cands.Count; c++) if (cands[c].Existing) { start |= masks[c]; chosen0.Add(c); }
        var from = new Dictionary<int, (int Prev, int Cand)> { [start] = (-1, -1) };
        var frontier = new List<int> { start };
        int depth = 0;
        while (!from.ContainsKey(full) && frontier.Count > 0 && depth < maxSizes)
        {
            var next = new List<int>();
            foreach (int m in frontier)
                for (int c = 0; c < cands.Count; c++)
                {
                    if (cands[c].Existing) continue;
                    int mm = m | masks[c];
                    if (mm == m || from.ContainsKey(mm)) continue;
                    from[mm] = (m, c);
                    next.Add(mm);
                }
            frontier = next;
            depth++;
        }
        var sizes = chosen0.Select(c => cands[c]).ToList();
        if (!from.ContainsKey(full)) return (sizes, false);
        for (int m = full; from[m].Cand >= 0; m = from[m].Prev) sizes.Add(cands[from[m].Cand]);
        return (sizes, true);
    }

    /// <summary>The smallest largest-oversize at which <paramref name="count"/> new sizes cover everything, by bisection.</summary>
    private static double SmallestOversize(List<(string, string, double Mm)> need, List<(double Mm, bool Existing)> cands, int maxParallel, int count)
    {
        var mm = need.Select(x => x.Mm).ToArray();
        double lo = 0, hi = 3;
        if (!Cover(mm, cands, maxParallel, hi, count).Ok) return double.NaN;
        for (int it = 0; it < 30; it++)
        {
            double m = 0.5 * (lo + hi);
            if (Cover(mm, cands, maxParallel, m, count).Ok) hi = m; else lo = m;
        }
        return hi;
    }
}
