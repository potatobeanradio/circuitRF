namespace CircuitRF.PaDesign;

/// <summary>A search without gradients: each generation is drawn from a normal distribution whose centre, size and shape follow the better half of the one before. It finds
/// its way through the narrow, curved valley that a matching network's parts make, where a step along the gradient stops early. The random numbers come from a seed, so a
/// run repeats.</summary>
public sealed class CovarianceSearch
{
    private readonly int _n, _half;
    private readonly double[] _weight, _path, _size;
    private readonly double _effective, _cc, _cs, _c1, _cm, _damp, _expected;
    private readonly double[,] _c;
    private double[,] _root;
    private readonly Random _random;
    private readonly double[] _mean;
    private double[][] _steps = [];
    private int _generation;

    public int Count { get; }
    public double Sigma { get; private set; }

    /// <param name="start">Where the first generation is centred.</param>
    /// <param name="sigma">Its spread, in the units of the variables.</param>
    /// <param name="count">Trials in a generation.</param>
    public CovarianceSearch(IReadOnlyList<double> start, double sigma, int count, int seed = 1)
    {
        (_mean, _n, Sigma, Count, _half, _random) = ([.. start], start.Count, sigma, count, count / 2, new Random(seed));
        double[] w = [.. Enumerable.Range(1, _half).Select(i => Math.Log(_half + 0.5) - Math.Log(i))];
        _weight = [.. w.Select(v => v / w.Sum())];
        _effective = 1 / _weight.Sum(v => v * v);
        double n = _n, me = _effective;
        _cc = (4 + me / n) / (n + 4 + 2 * me / n);
        _cs = (me + 2) / (n + me + 5);
        _c1 = 2 / ((n + 1.3) * (n + 1.3) + me);
        _cm = Math.Min(1 - _c1, 2 * (me - 2 + 1 / me) / ((n + 2) * (n + 2) + me));
        _damp = 1 + 2 * Math.Max(0, Math.Sqrt((me - 1) / (n + 1)) - 1) + _cs;
        _expected = Math.Sqrt(n) * (1 - 1 / (4 * n) + 1 / (21 * n * n));
        (_path, _size, _c, _root) = (new double[_n], new double[_n], new double[_n, _n], new double[_n, _n]);
        for (int i = 0; i < _n; i++) _c[i, i] = _root[i, i] = 1;
    }

    /// <summary>The next generation's trials.</summary>
    public double[][] Ask()
    {
        double Normal() => Math.Sqrt(-2 * Math.Log(1 - _random.NextDouble())) * Math.Cos(2 * Math.PI * _random.NextDouble());
        _steps = [.. Enumerable.Range(0, Count).Select(_ =>
        {
            double[] z = [.. Enumerable.Range(0, _n).Select(_ => Normal())];
            return (double[])[.. Enumerable.Range(0, _n).Select(i => Enumerable.Range(0, i + 1).Sum(j => _root[i, j] * z[j]))];
        })];
        return [.. _steps.Select(y => (double[])[.. y.Select((v, i) => _mean[i] + Sigma * v)])];
    }

    /// <summary>What the trials of the last <see cref="Ask"/> cost, in their order.</summary>
    public void Tell(IReadOnlyList<double> cost)
    {
        _generation++;
        int[] best = [.. Enumerable.Range(0, Count).OrderBy(i => double.IsNaN(cost[i]) ? double.PositiveInfinity : cost[i]).Take(_half)];
        double[] y = [.. Enumerable.Range(0, _n).Select(i => best.Select((b, k) => _weight[k] * _steps[b][i]).Sum())], white = new double[_n];
        for (int i = 0; i < _n; i++)
        {
            _mean[i] += Sigma * y[i];
            double s = y[i];
            for (int j = 0; j < i; j++) s -= _root[i, j] * white[j];
            white[i] = s / _root[i, i];
        }
        for (int i = 0; i < _n; i++) _size[i] = (1 - _cs) * _size[i] + Math.Sqrt(_cs * (2 - _cs) * _effective) * white[i];
        double length = Math.Sqrt(_size.Sum(v => v * v));
        bool steady = length / Math.Sqrt(1 - Math.Pow(1 - _cs, 2 * _generation)) < (1.4 + 2.0 / (_n + 1)) * _expected;
        for (int i = 0; i < _n; i++) _path[i] = (1 - _cc) * _path[i] + (steady ? Math.Sqrt(_cc * (2 - _cc) * _effective) * y[i] : 0);
        for (int i = 0; i < _n; i++)
            for (int j = 0; j < _n; j++)
                _c[i, j] = (1 - _c1 - _cm) * _c[i, j] + _c1 * _path[i] * _path[j] + _cm * best.Select((b, k) => _weight[k] * _steps[b][i] * _steps[b][j]).Sum();
        Sigma *= Math.Exp(_cs / _damp * (length / _expected - 1));
        _root = Root(_c) ?? _root;
    }

    /// <summary>L of C = L·Lᵀ; null where rounding has left C without one.</summary>
    private static double[,]? Root(double[,] c)
    {
        int n = c.GetLength(0);
        var l = new double[n, n];
        for (int i = 0; i < n; i++)
            for (int j = 0; j <= i; j++)
            {
                double s = c[i, j];
                for (int k = 0; k < j; k++) s -= l[i, k] * l[j, k];
                if (i == j && !(s > 1e-20)) return null;
                l[i, j] = i == j ? Math.Sqrt(s) : s / l[j, j];
            }
        return l;
    }
}
