// Which coefficients of a network's laws the device sizes of a fit can tell apart (docs/design/model-composer.md §4.3).
//
// All the circuit ever sees of a law is the element values it sets. At one size, Ld = Lfix + Lf*N0/N is one number, and any
// split of it between Lfix and Lf gives that number: a fit would return an arbitrary split in silence, and the model would
// be wrong at every other size. So the question is asked of the element values alone, before anything runs: does moving
// each free coefficient, at the sizes there are, move those values in a way no other coefficient can? It is the rank of one
// small numerical Jacobian, read column by column, with no solve and no data.

using System.Globalization;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Core.Expressions;

namespace CircuitRF.Design.Modeling;

internal static class CoefficientCheck
{
    /// <summary>A column is the others' combination below this, relative to its own size.</summary>
    private const double Rank = 1e-6;

    /// <summary>The groups of free coefficients the element values at <paramref name="sizes"/> cannot tell apart, each in the
    /// order drawn; a group of one is a coefficient nothing at these sizes depends on.</summary>
    public static List<string[]> Groups(SixPinNetwork network, FitVariables v, IReadOnlyList<DeviceSize?> sizes)
    {
        int[] at = [.. Enumerable.Range(0, v.Free.Length).Where(j => network.Sizing.IsCoefficient(v.Free[j].Name))];
        if (at.Length == 0) return [];
        double[] start = v.FreeStart;
        double[] Step(int j)
        {
            // A coefficient that starts at zero is moved by what the others of its kind are.
            double x = Math.Abs(start[j]);
            if (x == 0) x = at.Where(i => v.Free[i].Kind == v.Free[j].Kind).Select(i => Math.Abs(start[i])).DefaultIfEmpty(0).Max();
            if (x == 0) x = double.IsFinite(v.Free[j].Max) && v.Free[j].Max != 0 ? Math.Abs(v.Free[j].Max) : 1;
            var up = (double[])start.Clone();
            var down = (double[])start.Clone();
            up[j] += 1e-4 * x;
            down[j] -= 1e-4 * x;
            double[] a = Outputs(network, v, up, sizes), b = Outputs(network, v, down, sizes);
            return [.. a.Zip(b, (p, q) => (p - q) / 2e-4)];
        }
        var columns = at.Select(Step).ToList();
        int rows = columns[0].Length;
        double[] scale = [.. Enumerable.Range(0, rows).Select(r => columns.Max(c => Math.Abs(c[r])))];
        foreach (var c in columns)
            for (int r = 0; r < rows; r++) c[r] = scale[r] > 0 ? c[r] / scale[r] : 0;

        // Reduced row echelon form: a column that is no pivot is a combination of the pivots it has entries in.
        var m = new double[rows, at.Length];
        for (int c = 0; c < at.Length; c++)
        {
            double norm = Math.Sqrt(columns[c].Sum(x => x * x));
            for (int r = 0; r < rows; r++) m[r, c] = norm > 0 ? columns[c][r] / norm : 0;
        }
        var pivots = new List<int>();
        var groups = new List<HashSet<int>>();
        for (int c = 0; c < at.Length; c++)
        {
            int row = pivots.Count, best = -1;
            for (int r = row; r < rows; r++) if (Math.Abs(m[r, c]) > Rank && (best < 0 || Math.Abs(m[r, c]) > Math.Abs(m[best, c]))) best = r;
            if (best < 0)
            {
                groups.Add([c, .. Enumerable.Range(0, row).Where(r => Math.Abs(m[r, c]) > Rank).Select(r => pivots[r])]);
                continue;
            }
            for (int k = 0; k < at.Length; k++) (m[row, k], m[best, k]) = (m[best, k], m[row, k]);
            double p = m[row, c];
            for (int k = 0; k < at.Length; k++) m[row, k] /= p;
            for (int r = 0; r < rows; r++)
                if (r != row && m[r, c] is var f and not 0)
                    for (int k = 0; k < at.Length; k++) m[r, k] -= f * m[row, k];
            pivots.Add(c);
        }
        // Groups that share a member are one.
        for (int i = 0; i < groups.Count; i++)
            for (int j = groups.Count - 1; j > i; j--)
                if (groups[i].Overlaps(groups[j])) { groups[i].UnionWith(groups[j]); groups.RemoveAt(j); j = groups.Count; }
        return [.. groups.Select(g => g.Order().Select(c => v.Free[at[c]].Name).ToArray())];
    }

    /// <summary>Refuses a fit at <paramref name="sizes"/> that would split a law between coefficients they cannot tell apart,
    /// saying which to lock and, when there is one, what data would.</summary>
    public static void Refuse(SixPinNetwork network, FitVariables v, IReadOnlyList<DeviceSize?> sizes)
    {
        var groups = Groups(network, v, sizes);
        if (groups.Count == 0) return;
        var lines = groups.Select(g =>
        {
            string laws = string.Join(", ", g.SelectMany(c => network.Sizing.Coefficients[c]).Distinct(StringComparer.Ordinal).Select(network.LawText));
            string what = g.Length == 1
                ? $"{g[0]} changes nothing in {laws} at {Sizes(network, sizes)}. Lock it"
                : $"{Names(g)} cannot be told apart in {laws} at {Sizes(network, sizes)}. Lock {(g.Length == 2 ? "one of them" : "all but one of them")}";
            return what + (Separates(network, v, sizes, g) is { } more ? $", or add data of a device with {more}." : ".");
        });
        throw new ModelingException("Network", string.Join(" ", lines));
    }

    /// <summary>The settings that hold each group in the proportion of its starting values, for a fit of one size alone within a
    /// family: the whole law moves, and the split is the family's to find.</summary>
    public static IReadOnlyDictionary<string, NetworkVariableSettings> HeldInProportion(
        SixPinNetwork network, FitVariables v, IReadOnlyDictionary<string, NetworkVariableSettings> settings, DeviceSize size)
    {
        var groups = Groups(network, v, [size]);
        if (groups.Count == 0) return settings;
        var held = new Dictionary<string, NetworkVariableSettings>(settings, StringComparer.Ordinal);
        NetworkVariableSettings Of(string name) => held.GetValueOrDefault(name) ?? new NetworkVariableSettings();
        foreach (var g in groups)
        {
            double Start(string name) => v.Start[v.Free.First(f => f.Name == name).Index];
            string lead = g.MaxBy(c => Math.Abs(Start(c)))!;
            foreach (string c in g)
            {
                double x = Start(c), lx = Start(lead);
                if (g.Length == 1 || x == 0 || lx == 0)
                {
                    if (g.Length == 1 || c != lead) held[c] = Of(c) with { Lock = true, Value = x };
                    continue;
                }
                if (c == lead) continue;
                held[c] = Of(c) with { Tie = new VariableTie(lead, x / lx) };
                // A tie names a value that is fitted, so what was tied to this one follows the lead too.
                foreach (var (name, s) in held.ToList())
                    if (s.Tie is { } t && t.To == c) held[name] = s with { Tie = new VariableTie(lead, t.Factor * x / lx) };
            }
        }
        return held;
    }

    /// <summary>The coefficients that best give the laws the element values the sizes' own fits gave them: where a fit over
    /// every size starts, since each size alone only ever knew the whole. Null when there is nothing to start.</summary>
    public static IReadOnlyDictionary<string, double>? FromSizes(
        SixPinNetwork network, FitVariables v, IReadOnlyList<(DeviceSize Size, IReadOnlyDictionary<string, double> Values)> alone)
    {
        int[] at = [.. Enumerable.Range(0, v.Free.Length).Where(j => network.Sizing.IsCoefficient(v.Free[j].Name))];
        if (at.Length == 0 || alone.Count == 0) return null;
        var target = alone.Select(a => Seen(network, a.Values, a.Size)).ToList();
        var coords = at.Select((j, k) => v.Free[j] with { Index = k }).ToArray();
        double[] start = v.FreeStart;
        double[] All(double[] x) { var all = (double[])start.Clone(); for (int k = 0; k < at.Length; k++) all[at[k]] = x[k]; return all; }
        var lsq = new BoxLeastSquares(coords, x =>
        {
            var values = v.Named(v.Compose(All(x)));
            return [.. alone.SelectMany((a, i) => Seen(network, values, a.Size)
                .Select((y, r) => (y - target[i][r]) / Math.Max(Math.Abs(target[i][r]), 1e-18)))];
        }, new EvaluationCounter());
        try
        {
            var named = v.Named(v.Compose(All(lsq.Polish([.. at.Select(j => start[j])], lsq.All, null).Free)));
            return named.Where(kv => network.Sizing.IsCoefficient(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        }
        catch (Exception ex) when (BoxLeastSquares.Failure(ex)) { return null; }
    }

    private static double[] Outputs(SixPinNetwork network, FitVariables v, double[] free, IReadOnlyList<DeviceSize?> sizes)
    {
        var values = v.Named(v.Compose(free));
        return [.. sizes.SelectMany(z => Seen(network, values, z))];
    }

    // The element values that read a law or a coefficient, at one size, as the engine reads their fields.
    private static double[] Seen(SixPinNetwork network, IReadOnlyDictionary<string, double> values, DeviceSize? size)
    {
        var scope = new Scope("network");
        foreach (var (k, x) in network.Complete(network.Values(values), size)) scope.Bind(k, x.ToString("R", CultureInfo.InvariantCulture), network.StandInUnit(k));
        var evaluator = new Evaluator();
        return [.. network.Sizing.Seen.Select(e => evaluator.Eval(e.Expression, scope, string.IsNullOrEmpty(e.Unit) ? null : e.Unit).AsReal())];
    }

    private static string? Separates(SixPinNetwork network, FitVariables v, IReadOnlyList<DeviceSize?> sizes, string[] group)
    {
        var z = network.SizeNow;
        (string Says, DeviceSize[] More)[] tries =
        [
            ("another finger count", [new(z.Fingers * 2, z.UnitWidth)]),
            ("another unit width", [new(z.Fingers, z.UnitWidth * 2)]),
            ("another finger count and another unit width", [new(z.Fingers * 2, z.UnitWidth), new(z.Fingers, z.UnitWidth * 2)]),
            ("three or more finger counts", [new(z.Fingers * 2, z.UnitWidth), new(z.Fingers * 4, z.UnitWidth)]),
        ];
        foreach (var (says, more) in tries)
            if (!Groups(network, v, [.. sizes, .. more]).Any(g => g.Intersect(group).Any())) return says;
        return null;
    }

    private static string Names(string[] g) => string.Join(", ", g.SkipLast(1)) + " and " + g[^1];

    private static string Sizes(SixPinNetwork network, IReadOnlyList<DeviceSize?> sizes) =>
        sizes.Count == 1 ? $"one size ({sizes[0] ?? network.SizeNow})" : string.Join(", ", sizes);
}
