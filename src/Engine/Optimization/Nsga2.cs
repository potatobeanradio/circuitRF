namespace CircuitRF.Engine.Optimization;

/// <summary>
/// NSGA-II, the menu's multi-objective method: a population ranked into fronts of non-dominated points, spread along
/// each front by crowding distance, bred by tournament, simulated binary crossover and polynomial mutation.
///
/// <para><b>Objectives.</b> Each point's <see cref="Evaluation.Objectives"/>, all minimized; the run gives one per goal,
/// that goal's own cost term. A point told without them has its cost as its one objective. A failed or infeasible
/// point is dominated by every evaluated one, and failed points order among themselves by their penalty cost — the
/// method's constrained domination, with the penalty as the constraint violation.</para>
///
/// <para><b>One generation is one batch and one iteration.</b> The first is the start point and a Latin hypercube.
/// Then parents are drawn by binary tournament on (front, crowding distance); each pair is crossed by simulated binary
/// crossover (η = 15, probability 0.9, each coordinate with probability ½) and each child mutated polynomially
/// (η = 20, each coordinate with probability 1/n) and clipped to the box. Parents and children together are sorted
/// into fronts, and the next population is filled front by front, the last front that does not fit by largest
/// crowding distance.</para>
///
/// <para>It never finishes on its own; the run's limits end it. <see cref="Front"/> is what it found.</para>
///
/// <para>Options and their defaults: <c>nsga2</c> in <see cref="CircuitRF.Core.Design.OptimizerAlgorithms"/>.</para>
/// </summary>
public sealed class Nsga2 : AskTellAlgorithm
{
    public const string AlgorithmId = "nsga2";

    // The usual distribution indices and crossover rate for this method.
    private const double EtaCrossover = 15, EtaMutation = 20, CrossoverRate = 0.9;

    private readonly ulong _seed;
    private readonly int   _size;

    public Nsga2(double[] start, ulong seed, IReadOnlyDictionary<string, string>? options = null)
        : base(AlgorithmId, start)
    {
        _seed = seed;
        int p = Math.Max(4, (int)Option(options, "population", Math.Max(20, 10 * start.Length)));
        _size = p + p % 2;
    }

    /// <summary>The points of the population's first front after the last generation told — every one evaluated,
    /// none dominated by another member. Empty before the first is told. Written by <see cref="Run"/> as output only;
    /// the algorithm never reads it.</summary>
    public IReadOnlyList<double[]> Front { get; private set; } = [];

    protected override IEnumerable<double[][]> Run()
    {
        int n = Dimension;
        var rng = new SplitMix64(_seed);

        var pop = new List<double[]>(_size) { (double[])Start.Clone() };
        pop.AddRange(DifferentialEvolution.LatinHypercube(rng, _size - 1, n));
        yield return [.. pop];
        var fit = Results.ToList();
        var (rank, crowd) = Sort(fit);
        Front = [.. pop.Where((_, i) => rank[i] == 0)];
        CompleteIteration();

        while (true)
        {
            var children = new double[_size][];
            for (int k = 0; k < _size; k += 2)
            {
                var (a, b) = Crossover(rng, pop[Tournament(rng, rank, crowd)], pop[Tournament(rng, rank, crowd)]);
                children[k]     = Mutate(rng, a);
                children[k + 1] = Mutate(rng, b);
            }
            yield return children;

            var all    = pop.Concat(children).ToList();
            var allFit = fit.Concat(Results).ToList();
            var (r, c) = Sort(allFit);
            // Front by front, the last by largest crowding; OrderBy is stable, so a tie keeps the earlier point.
            var keep = Enumerable.Range(0, all.Count).OrderBy(i => r[i]).ThenByDescending(i => c[i]).Take(_size).ToArray();
            pop   = [.. keep.Select(i => all[i])];
            fit   = [.. keep.Select(i => allFit[i])];
            rank  = [.. keep.Select(i => r[i])];
            crowd = [.. keep.Select(i => c[i])];
            Front = [.. pop.Where((_, i) => rank[i] == 0)];
            CompleteIteration();
        }
    }

    /// <summary>
    /// The fast non-dominated sort and the crowding distance: each point's front (0 for the points no other point
    /// dominates) and its crowding distance within that front (infinite at each objective's extremes).
    /// </summary>
    public static (int[] Rank, double[] Crowding) Sort(IReadOnlyList<Evaluation> e)
    {
        int m = e.Count;
        var f = e.Select(x => x.Objectives ?? [x.Cost]).ToArray();
        var dominates = new List<int>[m];
        var count = new int[m];
        var current = new List<int>();
        for (int p = 0; p < m; p++)
        {
            dominates[p] = [];
            for (int q = 0; q < m; q++)
            {
                if (Dominates(e[p], f[p], e[q], f[q])) dominates[p].Add(q);
                else if (Dominates(e[q], f[q], e[p], f[p])) count[p]++;
            }
            if (count[p] == 0) current.Add(p);
        }

        var rank = new int[m];
        var crowd = new double[m];
        for (int r = 0; current.Count > 0; r++)
        {
            Crowding(current, f, crowd);
            var next = new List<int>();
            foreach (int p in current)
            {
                rank[p] = r;
                foreach (int q in dominates[p]) if (--count[q] == 0) next.Add(q);
            }
            current = next;
        }
        return (rank, crowd);
    }

    /// <summary>Whether a dominates b: an evaluated point every failed one; two failed points by penalty; two
    /// evaluated points when a is no worse in every objective and better in one.</summary>
    private static bool Dominates(Evaluation a, double[] fa, Evaluation b, double[] fb)
    {
        if (a.Failed != b.Failed) return !a.Failed;
        if (a.Failed) return a.Cost < b.Cost;
        bool better = false;
        for (int i = 0; i < fa.Length; i++)
        {
            if (fa[i] > fb[i]) return false;
            if (fa[i] < fb[i]) better = true;
        }
        return better;
    }

    private static void Crowding(List<int> front, double[][] f, double[] crowd)
    {
        foreach (int i in front) crowd[i] = 0;
        for (int k = 0; k < f[front[0]].Length; k++)
        {
            var s = front.OrderBy(i => f[i][k]).ToList();
            double lo = f[s[0]][k], hi = f[s[^1]][k];
            crowd[s[0]] = crowd[s[^1]] = double.PositiveInfinity;
            if (hi <= lo) continue;
            for (int j = 1; j < s.Count - 1; j++) crowd[s[j]] += (f[s[j + 1]][k] - f[s[j - 1]][k]) / (hi - lo);
        }
    }

    private static int Tournament(SplitMix64 rng, int[] rank, double[] crowd)
    {
        int a = rng.Next(rank.Length), b = rng.Next(rank.Length);
        return rank[a] < rank[b] || (rank[a] == rank[b] && crowd[a] > crowd[b]) ? a : b;
    }

    /// <summary>Simulated binary crossover: children spread about their parents as one-point crossover spreads
    /// binary strings, closer the larger η.</summary>
    private static (double[], double[]) Crossover(SplitMix64 rng, double[] x1, double[] x2)
    {
        double[] c1 = (double[])x1.Clone(), c2 = (double[])x2.Clone();
        if (rng.NextDouble() >= CrossoverRate) return (c1, c2);
        for (int d = 0; d < c1.Length; d++)
        {
            if (rng.NextDouble() >= 0.5) continue;
            double u = rng.NextDouble();
            double beta = u <= 0.5 ? Math.Pow(2 * u, 1 / (EtaCrossover + 1))
                                   : Math.Pow(1 / (2 * (1 - u)), 1 / (EtaCrossover + 1));
            c1[d] = 0.5 * ((1 + beta) * x1[d] + (1 - beta) * x2[d]);
            c2[d] = 0.5 * ((1 - beta) * x1[d] + (1 + beta) * x2[d]);
        }
        return (c1, c2);
    }

    /// <summary>Polynomial mutation over the unit box, then the projection onto it.</summary>
    private static double[] Mutate(SplitMix64 rng, double[] x)
    {
        for (int d = 0; d < x.Length; d++)
        {
            if (rng.NextDouble() >= 1.0 / x.Length) continue;
            double u = rng.NextDouble();
            x[d] += u < 0.5 ? Math.Pow(2 * u, 1 / (EtaMutation + 1)) - 1
                            : 1 - Math.Pow(2 * (1 - u), 1 / (EtaMutation + 1));
        }
        return Project(x);
    }
}
