// Choosing the periphery scaling rules from fitted devices of several sizes (PK-6 R-pk6-1).
//
// A process declares a device family scalable in finger count N and unit width W, and measures it at a few sizes. Each
// size is fitted as its own .cmc — the network step at least — so every network variable has a value at every measured
// periphery. Here each variable takes the rule (PeripheryScaling) that carries the base document's value to the other
// sizes' values with the smallest error in log space, so a rule is something the data chose rather than a default
// somebody assumed. Two rules whose factors coincide at every measured size cannot be told apart by the data; the
// variable keeps its current rule when that is one of them, and the result says which rules tied.
//
// The core needs no choice: its currents and charges scale with the total periphery N·W by construction. Whether that
// holds for a family is a validation question, answered by validating the base model against another size's document
// (`model validate <size.cmc> --model <family.cmodel>` places the device at that document's N × W).

using System.Globalization;
using CircuitRF.Core.Devices.Composed;

namespace CircuitRF.Design.Modeling;

/// <summary>One measured size: its document, finger count and unit width (metres).</summary>
public sealed record ScalingSize(string Document, int Fingers, double UnitWidth)
{
    /// <summary>The base document's width offset ΔW, metres, which the effective-periphery rules read; 0 for none.</summary>
    public double WidthOffset { get; init; }
}

/// <summary>One rule's fit to one variable: the RMS of <c>ln(measured / predicted)</c> over the other sizes.</summary>
public sealed record ScalingCandidate(string Rule, double RmsLog);

/// <summary>What the data chose for one network variable.</summary>
/// <param name="Variable">The network variable.</param>
/// <param name="Previous">Its rule before.</param>
/// <param name="Chosen">The rule chosen, or <see cref="Previous"/> when <see cref="Skipped"/> says why none was.</param>
/// <param name="Values">Its value at each size, base first, base SI.</param>
/// <param name="Candidates">Every rule, best first.</param>
/// <param name="Tied">The rules the sizes cannot tell from the chosen one.</param>
/// <param name="Skipped">Why the variable was not chosen for, or null.</param>
public sealed record ScalingChoice(string Variable, string Previous, string Chosen, IReadOnlyList<double> Values,
                                   IReadOnlyList<ScalingCandidate> Candidates, IReadOnlyList<string> Tied, string? Skipped)
{
    /// <summary>The chosen rule's error as a factor: 1.10 is 10 % RMS.</summary>
    public double Spread => Candidates.Count == 0 ? double.NaN : Math.Exp(Candidates[0].RmsLog);
}

/// <summary>The choice for every variable, and the sizes it was made from.</summary>
public sealed record ScalingFitResult(IReadOnlyList<ScalingSize> Sizes, IReadOnlyList<ScalingChoice> Choices, IReadOnlyList<string> Notes);

public static class PeripheryScalingFit
{
    /// <summary>A chosen rule whose RMS error exceeds this factor is reported as not explaining the variable.</summary>
    public const double PoorSpread = 1.25;

    /// <summary>Factors closer than this in log space at every size are the same rule as far as the data can tell.</summary>
    private const double TieLog = 1e-9;

    /// <summary>
    /// Chooses each network variable's rule of <paramref name="baseCmc"/> from it and <paramref name="others"/>, documents of
    /// the same family at other sizes, each with its base periphery set and the same network variables. Writes nothing.
    /// </summary>
    public static ScalingFitResult Run(string baseCmc, IReadOnlyList<string> others)
    {
        if (others.Count == 0)
            throw new ModelingException("sizes", "the rules are chosen from two or more sizes; name the other sizes' documents.");
        var docs = new List<(string Path, CmcDocument Doc, ScalingSize Size)>();
        foreach (string path in others.Prepend(baseCmc).Select(Path.GetFullPath))
        {
            if (!File.Exists(path)) throw new ModelingException(Path.GetFileName(path), "it does not exist.");
            var doc = CmcFile.Read(path);
            string name = Path.GetFileName(path);
            if (doc.Kind != CmcKind.Active) throw new ModelingException(name, $"a {doc.Kind} document has no periphery to scale.");
            if (doc.BasePeriphery is not { } bp || CmodelFile.UnitWidthMetres(bp.UnitWidth) is not { } w)
                throw new ModelingException(name, "its base periphery is not set; give its fingers and unit width (model fit --fingers --unit-width).");
            if (CmcExtrinsic.Network(doc).Schematic is null)
                throw new ModelingException(name, "it has no extrinsic network, so there is nothing to scale.");
            docs.Add((path, doc, new ScalingSize(name, bp.Fingers, w)
            {
                WidthOffset = bp.WidthOffset is null || !double.IsFinite(bp.WidthOffsetMetres) ? 0.0 : bp.WidthOffsetMetres,
            }));
        }
        foreach (var g in docs.GroupBy(d => (d.Size.Fingers, Math.Round(d.Size.UnitWidth * 1e12))).Where(g => g.Count() > 1))
            throw new ModelingException(g.First().Size.Document,
                $"it and {g.Skip(1).First().Size.Document} are the same size ({g.Key.Fingers} × {Um(g.First().Size.UnitWidth)}); each size is named once.");

        var notes = new List<string>();
        var values = docs.Select(d => NetworkValues(d.Path, d.Doc)).ToList();
        foreach (var (d, v) in docs.Zip(values).Skip(1))
            if (CmcExtrinsic.Network(d.Doc).Result is null)
                notes.Add($"{d.Size.Document}: its network was never fitted, so its values are the schematic's or typed ones.");

        var baseSize = docs[0].Size;
        var baseNetwork = CmcExtrinsic.Network(docs[0].Doc);
        var drawn = SixPinNetwork.Of(Path.GetDirectoryName(docs[0].Path)!, docs[0].Doc)!;
        foreach (var law in drawn.Laws)
            notes.Add($"{drawn.LawText(law.Name)} is drawn in the network: no rule is chosen for it" +
                      (law.Coefficients.Count == 0 ? "." : $" or for {string.Join(", ", law.Coefficients)}."));
        var choices = new List<ScalingChoice>();
        foreach (var (name, settings) in baseNetwork.Variables.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (drawn.Laws.Any(l => l.Name == name) || drawn.Sizing.IsCoefficient(name)) continue;
            string previous = settings.Scaling ?? PeripheryScaling.Fixed;
            var vs = values.Select(v => v.TryGetValue(name, out double x) ? x : double.NaN).ToList();
            string? skip = null;
            if (vs.Skip(1).Any(double.IsNaN))
                skip = $"{docs[vs.Skip(1).ToList().FindIndex(double.IsNaN) + 1].Size.Document} has no variable '{name}'";
            else if (vs.Any(x => !(x > 0) || !double.IsFinite(x)))
                skip = $"its value is {G(vs.First(x => !(x > 0) || !double.IsFinite(x)))} at one size, and a rule is a ratio of positive values";
            else if (settings.Tie is not null)
                skip = $"it is tied to {settings.Tie.To}, and follows it";
            if (skip is not null)
            {
                choices.Add(new ScalingChoice(name, previous, previous, vs, [], [], skip));
                continue;
            }

            var candidates = PeripheryScaling.Known
                .Select(rule => new ScalingCandidate(rule, RmsLog(rule, vs, docs.Select(d => d.Size).ToList(), baseSize)))
                .OrderBy(c => c.RmsLog).ThenBy(c => Order(c.Rule)).ToList();
            var best = candidates[0];
            var tied = candidates.Where(c => c.Rule != best.Rule && SameFactors(c.Rule, best.Rule, docs.Select(d => d.Size), baseSize))
                                 .Select(c => c.Rule).ToList();
            string chosen = best.Rule;
            if (tied.Contains(previous)) { tied.Remove(previous); tied.Add(chosen); chosen = previous; }
            choices.Add(new ScalingChoice(name, previous, chosen, vs, candidates, tied, null));
        }
        return new ScalingFitResult([.. docs.Select(d => d.Size)], choices, notes);
    }

    /// <summary>
    /// Runs <see cref="Run"/> and, unless <paramref name="dryRun"/>, writes each chosen rule into the base document's network
    /// variables. Returns the report, one line per variable.
    /// </summary>
    public static IReadOnlyList<ModelLine> Scale(string baseCmc, IReadOnlyList<string> others, bool dryRun)
    {
        baseCmc = Path.GetFullPath(baseCmc);
        var result = Run(baseCmc, others);
        var lines = new List<ModelLine>
        {
            new("sizes", "", "sizes: " + string.Join(", ", result.Sizes.Select((s, k) =>
                $"{s.Fingers} × {Um(s.UnitWidth)} ({s.Document}{(k == 0 ? ", base" : "")})")) + "."),
        };
        foreach (var c in result.Choices) lines.Add(new ModelLine("variable", c.Variable, Line(c)));
        lines.AddRange(result.Notes.Select(n => new ModelLine("note", "", n)));

        var changed = result.Choices.Where(c => c.Skipped is null && c.Chosen != c.Previous).ToList();
        if (dryRun || changed.Count == 0)
        {
            lines.Add(new ModelLine("result", "", changed.Count == 0 ? "no rule changed; nothing was written."
                                                                     : $"{changed.Count} rule(s) would change; nothing was written (dry run)."));
            return lines;
        }
        var doc = CmcFile.Read(baseCmc);
        var network = CmcExtrinsic.Network(doc);
        var variables = network.Variables.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        foreach (var c in changed) variables[c.Variable] = variables[c.Variable] with { Scaling = c.Chosen };
        CmcFile.Write(baseCmc, CmcExtrinsic.With(doc, network with { Variables = variables }));
        lines.Add(new ModelLine("result", "", $"{changed.Count} rule(s) written to {Path.GetFileName(baseCmc)}; export the model again to use them."));
        return lines;
    }

    private static string Line(ScalingChoice c)
    {
        string values = string.Join(", ", c.Values.Select(G));
        if (c.Skipped is not null) return $"{c.Variable}: kept {c.Previous} — {c.Skipped} ({values}).";
        string change = c.Chosen == c.Previous ? $"{c.Chosen} (unchanged)" : $"{c.Chosen} (was {c.Previous})";
        string fit = $"RMS {Pct(c.Spread)}";
        string next = c.Candidates.FirstOrDefault(k => k.Rule != c.Chosen && !c.Tied.Contains(k.Rule)) is { } n
            ? $"; next {n.Rule} {Pct(Math.Exp(n.RmsLog))}" : "";
        string tie = c.Tied.Count == 0 ? "" : $"; the sizes do not tell it from {string.Join(", ", c.Tied)}";
        string poor = c.Spread > PoorSpread ? $"; no rule explains it within {Pct(PoorSpread)}" : "";
        return $"{c.Variable}: {change}, {PeripheryScaling.Formula(c.Chosen)}, {fit}{next}{tie}{poor} ({values}).";
    }

    /// <summary>Every network variable's value in use: typed or fitted, else the schematic's.</summary>
    private static IReadOnlyDictionary<string, double> NetworkValues(string cmcPath, CmcDocument doc)
    {
        var n = CmcExtrinsic.Network(doc);
        return SixPinNetwork.Load(Path.Combine(Path.GetDirectoryName(cmcPath)!, n.Schematic!), DeviceSizes.Base(doc)).Values(n.Values);
    }

    private static double RmsLog(string rule, IReadOnlyList<double> values, IReadOnlyList<ScalingSize> sizes, ScalingSize b)
    {
        double ss = 0;
        for (int k = 1; k < values.Count; k++)
        {
            double predicted = values[0] * PeripheryScaling.Factor(rule, sizes[k].Fingers, b.Fingers, sizes[k].UnitWidth / b.UnitWidth, b.WidthOffset / b.UnitWidth);
            double e = Math.Log(values[k] / predicted);
            ss += e * e;
        }
        return Math.Sqrt(ss / (values.Count - 1));
    }

    private static bool SameFactors(string a, string b, IEnumerable<ScalingSize> sizes, ScalingSize @base) =>
        sizes.All(s => Math.Abs(Math.Log(PeripheryScaling.Factor(a, s.Fingers, @base.Fingers, s.UnitWidth / @base.UnitWidth, @base.WidthOffset / @base.UnitWidth))
                              - Math.Log(PeripheryScaling.Factor(b, s.Fingers, @base.Fingers, s.UnitWidth / @base.UnitWidth, @base.WidthOffset / @base.UnitWidth))) < TieLog);

    private static int Order(string rule) => PeripheryScaling.Known.ToList().IndexOf(rule);

    private static string G(double x) => x.ToString("G4", CultureInfo.InvariantCulture);
    private static string Pct(double factor) => ((factor - 1) * 100).ToString("0.#", CultureInfo.InvariantCulture) + " %";
    private static string Um(double metres) => (metres * 1e6).ToString("G6", CultureInfo.InvariantCulture) + " µm";
}
