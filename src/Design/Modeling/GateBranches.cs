namespace CircuitRF.Design.Modeling;

/// <summary>
/// How a measured gate current is shared between the gate–source and gate–drain branches (<see cref="GateSplit"/>).
///
/// <para><b>Junction.</b> A forward gate feeds both junctions, and which one takes the current changes over tens of
/// millivolts of vds near zero. The gate–drain share is taken as <c>r / (r + exp(vds / V0))</c>: with equal ideality the
/// ratio of two exponential junctions sharing one gate voltage, <c>r</c> being their size ratio. <c>r</c> and <c>V0</c> are
/// fitted at each ambient temperature, from what must be true of the channel: near vds = 0 its current is proportional to
/// vds times a smooth function of vgs, which the drain terminal's current plus the gate–drain branch must follow in every
/// data set. The points need not lie on lines of one gate voltage. <see cref="GateSplit.Sign"/> is the limit V0 → 0, which leaves the junction's current in the channel's targets
/// at small positive vds.</para>
/// </summary>
internal sealed class GateBranches
{
    /// <summary>One I–V point: its data set, its intrinsic voltages, the terminal currents and the ambient.</summary>
    internal readonly record struct Point(string Set, double Vgs, double Vds, double Ig, double Id, double Ambient);

    /// <summary>The channel is taken as ohmic below this fraction of the largest drain current.</summary>
    private const double Ohmic = 0.25;
    /// <summary>A point tells the junctions apart above this fraction of the largest gate current.</summary>
    private const double Forward = 1e-3;
    /// <summary>The knots of the channel's conductance over vgs: at most this many, none nearer to the last than this share of the range.</summary>
    private const int MaxKnots = 10;
    private const double KnotSpacing = 0.05;
    private const double ThermalVoltagePerKelvin = 8.617333e-5;

    private readonly GateSplit _split;
    private readonly (double Ambient, double Ratio, double V0)[] _shares;

    private GateBranches(GateSplit split, (double, double, double)[] shares) => (_split, _shares) = (split, shares);

    /// <summary>The rule for <paramref name="points"/>. <paramref name="symmetric"/>: a drain–source symmetric device, whose
    /// two junctions are equal.</summary>
    public static GateBranches Of(GateSplit split, IReadOnlyList<Point> points, bool symmetric = false, List<string>? report = null)
    {
        if (split != GateSplit.Junction) return new(split, []);
        var shares = new List<(double, double, double)>();
        foreach (var group in points.GroupBy(p => p.Ambient).OrderBy(g => g.Key))
        {
            double v00 = 2 * ThermalVoltagePerKelvin * (group.Key + 273.15);
            var (ratio, v0, count) = Fit([.. group], v00, symmetric);
            shares.Add((group.Key, ratio, v0));
            report?.Add(count == 0
                ? $"Gate split at {group.Key:G4} °C: no forward gate current near vds = 0; equal junctions with V0 {1e3 * v0:G3} mV assumed."
                : $"Gate split at {group.Key:G4} °C: gate–drain to gate–source ratio {ratio:G3}, V0 {1e3 * v0:G3} mV, from {count} point(s) near vds = 0.");
        }
        return new(split, [.. shares]);
    }

    /// <summary>The part of <paramref name="ig"/> the gate–drain branch carries.</summary>
    public double Drain(double ig, double vds, double ambient)
    {
        if (_split != GateSplit.Junction || !(ig > 0) || _shares.Length == 0)
            return CurrentFit.GateDrainBranch(ig, vds, _split);
        var s = _shares.MinBy(x => Math.Abs(x.Ambient - ambient));
        return ig * Share(vds, s.Ratio, s.V0);
    }

    private static double Share(double vds, double ratio, double v0) => ratio / (ratio + Math.Exp(Math.Clamp(vds / v0, -60, 60)));

    private static (double Ratio, double V0, int Count) Fit(Point[] points, double v00, bool symmetric)
    {
        double idMax = points.Max(p => Math.Abs(p.Id)), igMax = points.Max(p => p.Ig);
        if (!(idMax > 0) || !(igMax > 0)) return (1, v00, 0);
        double window = points.Where(p => p.Vds > 0 && p.Id >= Ohmic * idMax).Select(p => p.Vds).DefaultIfEmpty(0).Min();
        var sets = points.Where(p => Math.Abs(p.Vds) <= window && p.Ig > Forward * igMax).GroupBy(p => p.Set, StringComparer.Ordinal)
                         .Select(g => g.ToArray()).Where(q => q.Length >= 4 && q.Max(p => p.Ig) > 0.01 * igMax).Select(q => new Channel(q)).ToArray();
        if (sets.Length == 0) return (1, v00, 0);

        double scale = 0.01 * idMax;
        int count = sets.Sum(c => c.Points.Length);
        double Cost(double lnRatio, double lnV0)
        {
            double ratio = Math.Exp(lnRatio), v0 = Math.Exp(lnV0), sum = 0;
            foreach (var set in sets) sum += set.Misfit(p => p.Id + p.Ig * Share(p.Vds, ratio, v0), scale);
            // A hair toward equal junctions at twice the thermal voltage, so data that cannot tell gives those.
            double dv = lnV0 - Math.Log(v00);
            return sum / count + 1e-4 * (lnRatio * lnRatio + dv * dv);
        }

        // A coarse search over both, then a shrinking one.
        double a = 0, v = Math.Log(v00), best = Cost(a, v);
        double lo = Math.Log(0.005), hi = Math.Log(0.5);
        for (int i = symmetric ? 0 : -8; i <= (symmetric ? 0 : 8); i++)
            for (int j = 0; j <= 16; j++)
            {
                double ta = 0.5 * i, tv = lo + (hi - lo) * j / 16, c = Cost(ta, tv);
                if (c < best) (best, a, v) = (c, ta, tv);
            }
        for (double step = 0.25; step > 1e-3; step *= 0.5)
            for (bool moved = true; moved;)
            {
                moved = false;
                foreach (var (da, dv) in new[] { (step, 0.0), (-step, 0.0), (0.0, step), (0.0, -step) })
                {
                    if (symmetric && da != 0) continue;
                    double ta = Math.Clamp(a + da, -6, 6), tv = Math.Clamp(v + dv, lo, hi), c = Cost(ta, tv);
                    if (c < best) { (best, a, v) = (c, ta, tv); moved = true; }
                }
            }
        return (Math.Exp(a), Math.Exp(v), count);
    }

    /// <summary>One data set's channel near vds = 0: <c>i = vds · G(vgs)</c>, G linear between knots.</summary>
    private sealed class Channel
    {
        public Point[] Points { get; }
        private readonly int[] _knot;        // each point's interval
        private readonly double[] _frac;     // and how far along it
        private readonly double[] _diag, _off, _target, _g;

        public Channel(Point[] points)
        {
            Points = points;
            double[] vgs = [.. points.Select(p => p.Vgs).Order()];
            double range = vgs[^1] - vgs[0];
            var knots = new List<double> { vgs[0] };
            int most = Math.Clamp(points.Length / 3, 2, MaxKnots);
            for (int k = 1; k < most; k++)
                if (vgs[(int)((long)k * (vgs.Length - 1) / (most - 1))] is var at && at - knots[^1] > KnotSpacing * range) knots.Add(at);
            (_knot, _frac) = (new int[points.Length], new double[points.Length]);
            (_diag, _off, _target, _g) = (new double[knots.Count], new double[knots.Count], new double[knots.Count], new double[knots.Count]);
            for (int p = 0; p < points.Length; p++)
            {
                int k = 0;
                while (k < knots.Count - 2 && points[p].Vgs > knots[k + 1]) k++;
                _knot[p] = k;
                _frac[p] = knots.Count == 1 ? 0 : Math.Clamp((points[p].Vgs - knots[k]) / (knots[k + 1] - knots[k]), 0, 1);
                double v2 = points[p].Vds * points[p].Vds, f = _frac[p];
                _diag[k] += (1 - f) * (1 - f) * v2;
                if (knots.Count == 1) continue;
                _off[k] += f * (1 - f) * v2;
                _diag[k + 1] += f * f * v2;
            }
            double floor = 1e-9 * _diag.Max() + double.Epsilon;   // a knot no point reaches
            for (int k = 0; k < _diag.Length; k++) _diag[k] += floor;
        }

        /// <summary>The robust misfit of <paramref name="current"/> about its best <c>vds · G(vgs)</c>.</summary>
        public double Misfit(Func<Point, double> current, double scale)
        {
            int n = _diag.Length;
            Array.Clear(_target);
            var i = new double[Points.Length];
            for (int p = 0; p < i.Length; p++)
            {
                i[p] = current(Points[p]);
                _target[_knot[p]] += (1 - _frac[p]) * Points[p].Vds * i[p];
                if (n > 1) _target[_knot[p] + 1] += _frac[p] * Points[p].Vds * i[p];
            }
            Span<double> d = stackalloc double[n];               // the tridiagonal normal equations
            for (int k = 0; k < n; k++)
            {
                double m = k == 0 ? 0 : _off[k - 1] / d[k - 1];
                d[k] = _diag[k] - (k == 0 ? 0 : m * _off[k - 1]);
                _g[k] = _target[k] - (k == 0 ? 0 : m * _g[k - 1]);
            }
            for (int k = n - 1; k >= 0; k--) _g[k] = (_g[k] - (k == n - 1 ? 0 : _off[k] * _g[k + 1])) / d[k];
            double sum = 0;
            for (int p = 0; p < i.Length; p++)
            {
                double g = _g[_knot[p]] * (1 - _frac[p]) + (n > 1 ? _g[_knot[p] + 1] * _frac[p] : 0);
                double r = (i[p] - g * Points[p].Vds) / scale;
                sum += Math.Sqrt(1 + r * r) - 1;
            }
            return sum;
        }
    }
}
