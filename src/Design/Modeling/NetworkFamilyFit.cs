// The network fit over several sizes (brief MC-FAM R-mcfam-3, R-mcfam-4).
//
// A switch measured common gate behind a large gate-bias resistor, every S point at Vds = 0, leaves each size's network
// poorly determined on its own: the feed inductances and the drain–source capacitance trade against each other wherever
// no resonance falls in the band, and the gate is invisible at RF. Fitted alone, each size matches its S with values that
// wander from size to size for no physical reason, and `model scale` finds no rule that carries one size's values to the
// others'. Taken together the sizes do determine the network — what is ambiguous at one size is fixed by the trend across
// several — so the fit here is ONE set of base values and ONE rule per variable, against every size's terms at once:
//
//   1. Each training size is fitted alone, as a one-size document is (its own starts and repeats). These are starts, and
//      they are the yardstick in 4.
//   2. The joint fit starts from the base size's values, and from the per-size values carried to the base under the stated
//      rules and averaged geometrically; each start runs the document's method over every size at once (each size's terms
//      weighted equally, whatever its point count), then chooses the rules, and the lower cost wins.
//   3. A rule is chosen per free variable: under each candidate rule the variable alone is re-polished with the others held,
//      and the candidate that lowers the joint cost most is kept, a near tie (within TieCost) going to the simpler rule —
//      fixed, then the per-finger rules, then the periphery rules, PeripheryScaling.Known's order. A pass over every
//      variable is followed by a polish of all of them together, until a pass changes no rule.
//   4. The joint fit never ends worse than the best per-size network carried to the other sizes as `model scale` carries
//      it (each variable's rule chosen by the log-RMS of the per-size values): when it would, the result says so and keeps
//      that network.
//
// The held-out size (R-mcfam-8) takes part in none of this; validation predicts it.

using System.Globalization;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Engine;

namespace CircuitRF.Design.Modeling;

internal static class NetworkFamilyFit
{
    /// <summary>Candidates within this fraction of the best cost are a tie, and the simpler rule wins.</summary>
    public const double TieCost = 1e-3;

    /// <summary>A next candidate within this fraction of the chosen one's cost is reported as hardly told apart.</summary>
    public const double CloseCost = 0.02;

    /// <summary>The most passes of rule choice.</summary>
    private const int Passes = 3;

    private sealed record Start(string Name, IReadOnlyDictionary<string, double> Values, string[] Rules);

    private sealed record Outcome(string Start, double[] Values, double[] Spreads, string[] Rules, double Cost,
                                  IReadOnlyList<(int Variable, IReadOnlyList<(string Rule, double Cost)> Candidates)> Choices);

    public static NetworkFitResult Run(string cmcPath, CmcDocument doc, IReadOnlyDictionary<string, NormalisedData> data, RunControl? rc)
    {
        var joint = NetworkFitProblem.Build(cmcPath, doc, data, family: true, only: null);
        var b = joint.BaseSize!;
        var sizes = joint.Groups.Select(g => g.Size!).ToList();
        var v = joint.Variables;
        var network = joint.Network;
        var terms = joint.FinalTerms;
        var settings = joint.Settings;
        var lines = new List<string>();
        var heldOut = DeviceSizes.HeldOut(doc, data);
        lines.Add($"sizes: {string.Join(", ", sizes.Select(z => z.Same(b) ? $"{z} (base)" : z.ToString()))}" +
                  (heldOut is null ? "; none held out." : $"; {heldOut} held out."));
        if (sizes.Count < 2)
            throw new ModelingException("Network", $"only the {sizes[0]} size trains the network; a fit over several sizes needs two or more (the held-out size trains nothing).");

        string[] stated = [.. Enumerable.Range(0, v.Vars.Count).Select(joint.Rule)];

        // 1. Each size alone (R-mcfam-4).
        var alone = new List<(DeviceSize Size, NetworkFitProblem Problem, IReadOnlyDictionary<string, double> Values, double Cost)>();
        foreach (var size in sizes)
        {
            rc?.ThrowIfCancellationRequested();
            rc?.BeginStage($"The {size} size alone", 0, "evaluation(s)");
            try
            {
                var p = NetworkFitProblem.Build(cmcPath, doc, data, family: false, only: size);
                var r = p.Fit(rc);
                alone.Add((size, p, r.Values, r.Cost));
            }
            catch (ModelingException ex)
            {
                lines.Add($"{size}: fitted alone, refused — {ex.Message}");
            }
        }

        // The variables whose rule the fit chooses: every free one, unless the rules are stated, this one's is, or it is
        // a law's coefficient, whose scaling is the law.
        var chosen = settings.Rules == RuleChoice.Stated ? []
            : Enumerable.Range(0, v.Free.Length).Where(j => !network.Sizing.IsCoefficient(v.Free[j].Name) && !settings.StatedRules.Contains(v.Free[j].Name, StringComparer.Ordinal)).ToArray();

        // 4's yardstick: each size's own fit carried to the others as model scale carries it, costed over every size.
        var carried = alone.Select(a => Carried(a.Size, a.Values, alone, stated, chosen, v, b)).ToList();
        (string Name, string[] Rules, IReadOnlyDictionary<string, double> Values, double Cost)? guard = null;
        foreach (var (name, rules, values) in carried)
        {
            for (int i = 0; i < rules.Length; i++) joint.SetRule(i, rules[i]);
            double cost = joint.CostOfAll(values, terms);
            if (guard is null || cost < guard.Value.Cost) guard = (name, rules, values, cost);
        }

        // 2. The starts: the base size's own fit and the sizes' geometric mean under the stated rules (R-mcfam-4), and the
        // best per-size network carried, under its rules — the joint fit polished from it ends no worse than it.
        var starts = new List<Start>();
        if (alone.FirstOrDefault(a => a.Size.Same(b)) is { Values: not null } at) starts.Add(new Start($"the {b} size's own fit", at.Values, stated));
        if (alone.Count > 0)
        {
            var sized = alone.Select(a => (a.Size, a.Values)).ToList();
            var mean = GeometricMean(sized, stated, v, b);
            if (CoefficientCheck.FromSizes(network, v, sized) is { } split) foreach (var (k, x) in split) mean[k] = x;
            starts.Add(new Start("the sizes' geometric mean under the stated rules", mean, stated));
        }
        if (guard is { } gs && chosen.Length > 0) starts.Add(new Start(gs.Name + " carried", gs.Values, gs.Rules));
        if (starts.Count == 0) starts.Add(new Start("the document's values", v.Named(v.Compose(v.FreeStart)), stated));

        var outcomes = new List<Outcome>();
        foreach (var start in starts)
        {
            rc?.ThrowIfCancellationRequested();
            for (int i = 0; i < stated.Length; i++) joint.SetRule(i, start.Rules[i]);
            rc?.BeginStage($"Every size at once, from {start.Name}", 0, "evaluation(s)");
            var values = joint.FreeFrom(start.Values);
            double[] spreads = new double[joint.Coordinates.Length];
            List<(int Variable, IReadOnlyList<(string Rule, double Cost)> Candidates)> choices = [];
            // The method under the rules in force, then the rules under the values it found, until the rules stand.
            for (int round = 0; round < Passes; round++)
            {
                (values, spreads, _) = joint.Solve(values, rc);
                if (chosen.Length == 0) break;
                var before = Enumerable.Range(0, stated.Length).Select(joint.Rule).ToArray();
                choices = ChooseRules(joint, ref values, chosen, terms, rc);
                if (Enumerable.Range(0, stated.Length).All(i => joint.Rule(i) == before[i])) break;
            }
            outcomes.Add(new Outcome(start.Name, values, spreads, [.. Enumerable.Range(0, stated.Length).Select(joint.Rule)],
                                     joint.CostAt(values, terms), choices));
        }
        var best = outcomes.MinBy(o => o.Cost)!;
        if (outcomes.Count > 1)
            lines.Add($"started from {string.Join("; ", outcomes.Select(o => $"{o.Start} (cost {G(o.Cost)})"))}: {best.Start} wins.");
        for (int i = 0; i < stated.Length; i++) joint.SetRule(i, best.Rules[i]);
        var finalValues = best.Values;

        // 4. Never worse than the best per-size network carried as model scale carries it.
        IReadOnlyDictionary<string, double> resultValues;
        string[] resultRules;
        if (guard is { } g && g.Cost < best.Cost)
        {
            lines.Add($"the joint fit ended at cost {G(best.Cost)}, above {g.Name} carried to the other sizes by its rules ({G(g.Cost)}); that network is kept.");
            resultRules = g.Rules;
            resultValues = g.Values;
        }
        else
        {
            if (guard is { } g2) lines.Add($"cost {G(best.Cost)}; the best per-size network carried to the other sizes ({g2.Name}) costs {G(g2.Cost)}.");
            resultRules = best.Rules;
            resultValues = v.Named(v.Compose(finalValues));
        }
        for (int i = 0; i < resultRules.Length; i++) joint.SetRule(i, resultRules[i]);

        // The rules, in model scale's words.
        foreach (var (variable, candidates) in best.Choices)
            lines.Add(RuleLine(v.Vars[variable].Name, stated[variable], resultRules[variable], candidates, sizes, b));

        // MC-SIZE: what the network computes itself, beside the rules. The coefficients' errors are the report's own.
        foreach (var law in network.Laws)
            lines.Add($"{network.LawText(law.Name)} (as drawn)" +
                      (law.Coefficients.Count == 0 ? "." : ": " + string.Join(", ", law.Coefficients.Select(c => $"{c} {G(resultValues[c])}")) + "."));

        // Which size the family fits worst: each one's own cost, at the family's network and cores.
        if (guard is not { } gw || gw.Cost >= best.Cost)
            lines.Add("each size's cost in the family: " +
                      string.Join(", ", joint.GroupCosts(finalValues, terms).Select(c => $"{c.Size} {G(c.Cost)}")) + ".");

        var result = guard is { } gk && gk.Cost < best.Cost
            ? joint.Result(joint.FreeFrom(resultValues), new double[joint.Coordinates.Length], terms)
            : joint.Result(finalValues, best.Spreads, terms);
        // The shared cold core is the fit's own coordinates, not the network's: its values are reported, never written.
        if (guard is not { } gc || gc.Cost >= best.Cost)
        {
            var core = joint.CoreValues(finalValues);
            if (core.Count > 0)
                lines.Add("the cold cores at the base: " + string.Join(", ", core.Select(c => $"{c.Name[5..]} {G(c.Value)}")) + ", each size's times its periphery ratio.");
        }
        return result with
        {
            Report = new IdentifiabilityReport([.. result.Report.Variables.Where(x => !x.Name.StartsWith("core ", StringComparison.Ordinal))],
                                               result.Report.Lines),
            Values = resultValues,
            Rules = Enumerable.Range(0, resultRules.Length).ToDictionary(i => v.Vars[i].Name, joint.Rule, StringComparer.Ordinal),
            FamilyLines = lines,
            Core = guard is { } gq && gq.Cost < best.Cost ? null
                 : joint.CoreValues(finalValues).ToDictionary(c => c.Name[5..], c => c.Value, StringComparer.Ordinal),
            Evaluations = joint.Evaluations + alone.Sum(a => a.Problem.Evaluations),
        };
    }

    private static int Index(FitVariables v, string name)
    {
        for (int i = 0; i < v.Vars.Count; i++) if (v.Vars[i].Name == name) return i;
        return -1;
    }

    /// <summary>3: each chosen variable's rule, a pass at a time, the values re-polished together after each pass.</summary>
    private static List<(int Variable, IReadOnlyList<(string Rule, double Cost)> Candidates)> ChooseRules(
        NetworkFitProblem p, ref double[] values, int[] chosen, FitTerms terms, RunControl? rc)
    {
        var v = p.Variables;
        var report = new Dictionary<int, IReadOnlyList<(string Rule, double Cost)>>();
        int[] all = [.. Enumerable.Range(0, p.Coordinates.Length)];
        for (int pass = 0; pass < Passes; pass++)
        {
            bool changed = false;
            rc?.BeginStage($"Choosing the rules, pass {pass + 1}", 0, "evaluation(s)");
            foreach (int j in chosen)
            {
                rc?.ThrowIfCancellationRequested();
                int vi = v.Free[j].Index;
                string previous = p.Rule(vi);
                var candidates = new List<(string Rule, double Cost, double[] Values)>();
                foreach (string rule in PeripheryScaling.Known)
                {
                    p.SetRule(vi, rule);
                    var s = p.PolishAt(values, [j], terms, rc);
                    candidates.Add((rule, s.Cost, s.Free));
                }
                double bestCost = candidates.Min(c => c.Cost);
                var pick = candidates.First(c => c.Cost <= bestCost * (1 + TieCost));
                p.SetRule(vi, pick.Rule);
                values = pick.Values;
                changed |= pick.Rule != previous;
                report[vi] = [.. candidates.Select(c => (c.Rule, c.Cost))];
            }
            values = p.PolishAt(values, all, terms, rc).Free;
            if (!changed) break;
        }
        return [.. report.OrderBy(kv => v.Vars[kv.Key].Name, StringComparer.Ordinal).Select(kv => (kv.Key, kv.Value))];
    }

    /// <summary>One variable's rule, as <c>model scale</c> words it: the rule, its formula, the next candidate and its cost,
    /// and the rules the sizes cannot tell from it.</summary>
    private static string RuleLine(string name, string previous, string chosen, IReadOnlyList<(string Rule, double Cost)> candidates,
                                   IReadOnlyList<DeviceSize> sizes, DeviceSize b)
    {
        double own = candidates.First(c => c.Rule == chosen).Cost;
        var tied = candidates.Where(c => c.Rule != chosen && SameFactors(c.Rule, chosen, sizes, b)).Select(c => c.Rule).ToList();
        var next = candidates.Where(c => c.Rule != chosen && !tied.Contains(c.Rule)).OrderBy(c => c.Cost).FirstOrDefault();
        string change = chosen == previous ? $"{chosen} (unchanged)" : $"{chosen} (was {previous})";
        string nextText = next.Rule is null ? "" : $"; next {next.Rule}, cost {Pct(next.Cost / own)}";
        string tie = tied.Count == 0 ? "" : $"; the sizes do not tell it from {string.Join(", ", tied)}";
        string close = next.Rule is not null && next.Cost <= own * (1 + CloseCost) ? $"; the data hardly tells it from {next.Rule}" : "";
        return $"{name}: {change}, {PeripheryScaling.Formula(chosen)}{nextText}{tie}{close}.";
    }

    private static bool SameFactors(string a, string c, IEnumerable<DeviceSize> sizes, DeviceSize b) =>
        sizes.All(z => Math.Abs(Math.Log(DeviceSizes.Factor(a, z, b)) - Math.Log(DeviceSizes.Factor(c, z, b))) < 1e-9);

    /// <summary>The per-size values each carried to the base under the stated rules, averaged geometrically (arithmetically for
    /// a variable that is not positive at every size).</summary>
    private static Dictionary<string, double> GeometricMean(List<(DeviceSize Size, IReadOnlyDictionary<string, double> Values)> alone,
                                                            string[] rules, FitVariables v, DeviceSize b)
    {
        var mean = new Dictionary<string, double>(StringComparer.Ordinal);
        for (int i = 0; i < v.Vars.Count; i++)
        {
            string name = v.Vars[i].Name;
            var xs = alone.Where(a => a.Values.ContainsKey(name))
                          .Select(a => a.Values[name] / DeviceSizes.Factor(rules[i], a.Size, b)).ToList();
            if (xs.Count == 0) continue;
            mean[name] = xs.All(x => x > 0) ? Math.Exp(xs.Average(Math.Log)) : xs.Average();
        }
        return mean;
    }

    /// <summary>
    /// 4: one size's own fit carried to the others as <c>model scale</c> carries it — each chosen variable's rule the one whose
    /// factors best explain the other sizes' values in log space (the simpler on a tie), the stated rule elsewhere — and the
    /// base values that size's values imply.
    /// </summary>
    private static (string Name, string[] Rules, IReadOnlyDictionary<string, double> Values) Carried(
        DeviceSize from, IReadOnlyDictionary<string, double> fromValues,
        List<(DeviceSize Size, NetworkFitProblem Problem, IReadOnlyDictionary<string, double> Values, double Cost)> alone,
        string[] stated, int[] chosen, FitVariables v, DeviceSize b)
    {
        var rules = (string[])stated.Clone();
        var chosenVars = chosen.Select(j => v.Free[j].Index).ToHashSet();
        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        for (int i = 0; i < v.Vars.Count; i++)
        {
            string name = v.Vars[i].Name;
            if (!fromValues.TryGetValue(name, out double x0)) continue;
            if (chosenVars.Contains(i) && x0 > 0 && alone.All(a => a.Values.TryGetValue(name, out double x) && x > 0))
            {
                double bestRms = double.PositiveInfinity;
                foreach (string rule in PeripheryScaling.Known)
                {
                    double ss = 0;
                    foreach (var a in alone)
                    {
                        double predicted = x0 * DeviceSizes.Factor(rule, a.Size, b) / DeviceSizes.Factor(rule, from, b);
                        double e = Math.Log(a.Values[name] / predicted);
                        ss += e * e;
                    }
                    if (ss < bestRms * (1 - 1e-12)) (bestRms, rules[i]) = (ss, rule);
                }
            }
            values[name] = x0 / DeviceSizes.Factor(rules[i], from, b);
        }
        return ($"the {from} size's own fit", rules, values);
    }

    private static string G(double x) => x.ToString("G4", CultureInfo.InvariantCulture);
    private static string Pct(double factor) => (factor >= 1 ? "+" : "") + ((factor - 1) * 100).ToString("0.#", CultureInfo.InvariantCulture) + " %";
}
