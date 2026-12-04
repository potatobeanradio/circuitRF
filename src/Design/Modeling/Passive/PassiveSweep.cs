// A passive family built from a bench (the `model sweep` noun): the bench is evaluated at a set of points over up to four
// of its tunable values — by EM when its S-parameter analysis runs by EM — each point's S written as a Touchstone beside
// the .cmc with its values in a header comment, and the folder imported as a passive set whose pattern reads them back.
//
//   · The points are a full grid over each key's levels, a face-centred design with its centre, or a Latin hypercube
//     (McKay, Beckman and Conover 1979) with the box's corners added; every design holds the corners, so the box a
//     family cell checks is the hull of its points.
//   · The EM solves are counted over every point before any is solved, and refused above the limit, as the run verbs do.
//   · Points are evaluated one at a time: one EM solve already uses every core and its own mesh's memory, the reason the
//     optimizer gives for running EM points in series. Each solve lands in the EM cache, so a rerun pays only for the rest.
//
// Nothing here is EM code: every evaluation is CircuitEvaluation's, the same call Simulate and the optimizer make.

using System.Globalization;
using CircuitRF.Core.Design;
using CircuitRF.Core.Expressions;
using CircuitRF.Design.Circuit;
using CircuitRF.Design.Layout.Em.ParametricEm;
using CircuitRF.Engine;
using CircuitRF.Engine.Statistics;
using RfCore;
using RfCore.Data;

namespace CircuitRF.Design.Modeling.Passive;

/// <summary>One swept value: a tunable key (<c>w</c>, <c>X1.Lpad</c>), its range in <paramref name="Unit"/>, and its levels
/// on a grid.</summary>
public sealed record SweepRange(string Key, double Lo, double Hi, string Unit, int Levels = 3);

/// <summary>How the points of a sweep are placed.</summary>
public enum SweepDesign { Grid, Ccf, Lhs }

/// <summary>What <see cref="PassiveSweep.Run"/> is asked to do.</summary>
public sealed record PassiveSweepSettings
{
    /// <summary>The bench: a <c>.csch</c> or a <c>.cnl</c>.</summary>
    public required string Bench { get; init; }
    public required IReadOnlyList<SweepRange> Vary { get; init; }
    public SweepDesign Design { get; init; } = SweepDesign.Grid;
    /// <summary>The Latin hypercube's points, before the corners are added.</summary>
    public int Points { get; init; }
    public ulong Seed { get; init; } = 1;
    /// <summary>The S-parameter analysis; null is the bench's only one.</summary>
    public string? Analysis { get; init; }
    /// <summary>The data set's name, and its folder's; null is <c>sweep</c>.</summary>
    public string? Name { get; init; }
    /// <summary>True runs by EM, false by circuit models, null as the analysis says.</summary>
    public bool? Em { get; init; }
    public int MaxSolves { get; init; } = 20;
    public bool DryRun { get; init; }
}

/// <summary>A sweep's lines and files; <see cref="TooManySolves"/> or <see cref="EmRefused"/> is set, and nothing was
/// solved or written, when the count refused it.</summary>
public sealed record PassiveSweepResult(IReadOnlyList<ModelLine> Lines, IReadOnlyList<string> Written)
{
    /// <summary>The S-parameter analysis that ran.</summary>
    public string Analysis { get; init; } = "";
    /// <summary>The EM count's sentence when it is above the limit.</summary>
    public string? TooManySolves { get; init; }
    /// <summary>Why the analysis cannot run by EM.</summary>
    public string? EmRefused { get; init; }
    /// <summary>The count over every point: what was solved, or would be.</summary>
    public EmSolveCountResult Count { get; init; } = EmSolveCountResult.None;
}

public static class PassiveSweep
{
    /// <summary>The comment line each file carries its values in, and the pattern that reads it back.</summary>
    public const string CommentLead = "family:";

    /// <summary>A key as a pattern field and family parameter: <c>X1.Lpad</c> is <c>X1_Lpad</c>.</summary>
    public static string ParameterName(string key)
    {
        var chars = key.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray();
        string name = new(chars);
        return char.IsDigit(name[0]) ? "_" + name : name;
    }

    /// <summary>The points of the design in the normalised box [−1, 1]^d, without repeats.</summary>
    public static IReadOnlyList<double[]> Design(PassiveSweepSettings s)
    {
        int d = s.Vary.Count;
        var points = new List<double[]>();
        switch (s.Design)
        {
            case SweepDesign.Grid:
                points.Add([]);
                foreach (var r in s.Vary)
                    points = [.. points.SelectMany(p => Enumerable.Range(0, r.Levels).Select(k => (double[])[.. p, -1 + 2.0 * k / (r.Levels - 1)]))];
                break;
            case SweepDesign.Ccf:
                points.AddRange(DoeDesigns.FaceCentred(d));
                points.Add(new double[d]);
                break;
            case SweepDesign.Lhs:
                var plan = SamplingPlan.Create(SamplingMethod.LatinHypercube, s.Seed, [.. Enumerable.Range(1, d).Select(i => (ulong)i)], s.Points);
                for (int t = 1; t <= s.Points; t++)
                    points.Add([.. plan.Normals(t).Select(z => 2 * SpecialFunctions.NormalCdf(z) - 1)]);
                points.AddRange(DoeDesigns.FullFactorial(d));
                break;
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return [.. points.Where(p => seen.Add(string.Join(",", p.Select(x => x.ToString("R", CultureInfo.InvariantCulture)))))];
    }

    /// <summary>
    /// Builds the family's data: counts the solves, refuses above the limit, evaluates every point, writes
    /// <c>&lt;name&gt;/&lt;name&gt;_&lt;k&gt;.s&lt;N&gt;p</c> beside the <c>.cmc</c> and imports the folder, setting the
    /// family's parameters when the document has none. A dry run lists the points and the count and does neither.
    /// Throws <see cref="ModelingException"/> for a refusal and <see cref="OperationCanceledException"/> when cancelled.
    /// </summary>
    public static PassiveSweepResult Run(string cmcPath, PassiveSweepSettings s, RunControl? rc = null)
    {
        string name = s.Name ?? "sweep";
        string cmcDir = Path.GetDirectoryName(Path.GetFullPath(cmcPath))!;
        var names = s.Vary.Select(v => ParameterName(v.Key)).ToList();
        if (names.Distinct(StringComparer.Ordinal).Count() != names.Count)
            throw new ModelingException("--vary", "two keys name the same parameter; vary each value once.");
        var start = CmcFile.Read(cmcPath);
        if (start.Kind != CmcKind.Passive) throw new ModelingException("Kind", "an Active document has no passive model.");
        if (!s.DryRun && start.DataSets.Any(d => d.Name == name))
            throw new ModelingException(name, "the document already has a data set of that name; name the sweep's with --name.");

        // The bench and its one S-parameter analysis, which no sweep may wrap: the family's points are its sweep.
        string bench = Path.GetFullPath(s.Bench);
        if (!File.Exists(bench)) throw new ModelingException("--bench", $"{bench} does not exist.");
        var circuit = bench.EndsWith(".csch", StringComparison.OrdinalIgnoreCase)
            ? PreparedCircuit.FromSchematic(bench)
            : PreparedCircuit.FromFile(bench, Path.GetDirectoryName(bench));
        if (circuit.ReadError is { } readError) throw new ModelingException("--bench", readError);
        var sps = circuit.Tb!.Analyses.OfType<SParameterAnalysis>().Where(a => a.Enabled).ToList();
        var sp = s.Analysis is { } an
            ? sps.FirstOrDefault(a => a.Name == an) ?? throw new ModelingException("--analysis", $"the bench has no S-parameter analysis '{an}'.")
            : sps.Count == 1 ? sps[0]
            : throw new ModelingException("--analysis", sps.Count == 0
                  ? "the bench has no S-parameter analysis; a family is built from one."
                  : $"the bench has {sps.Count} S-parameter analyses ({string.Join(", ", sps.Select(a => a.Name))}); name one.");
        if (AnalysisChain.PromoteToRunnableTop(sp, circuit.Tb) is var top && top != sp)
            throw new ModelingException("--analysis", $"'{sp.Name}' runs inside the sweep '{top.Name}'; the family's points are its sweep, so name an analysis no sweep wraps.");

        // The points, as the values each key takes.
        var design = Design(s);
        var points = design.Select(u => s.Vary.Select((v, i) => v.Lo + (v.Hi - v.Lo) * (u[i] + 1) / 2).ToArray()).ToList();
        string Text(SweepRange v, double x) => v.Unit.Length == 0 ? R(x) : $"{R(x)} {v.Unit}";
        string Id(int k) => $"{name}_{k + 1}";
        string At(int k) => string.Join(", ", s.Vary.Select((v, i) => $"{v.Key} = {Text(v, points[k][i])}"));
        CircuitEvaluationRequest Request(int k) => new()
        {
            Tunables = s.Vary.Select((v, i) => (v.Key, Text(v, points[k][i]))).ToDictionary(p => p.Key, p => p.Item2, StringComparer.Ordinal),
            Em = s.Em, Analyses = [sp.Name], Measurements = false, Control = rc,
        };

        // Every point planned first: a key that resolves to nothing, one that does not reach the copper, two points of the
        // same copper, and the count of what is left to solve — all before anything is solved.
        var records = new List<EmEvaluationRecord>();
        var copper = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int k = 0; k < points.Count; k++)
        {
            rc?.ThrowIfCancellationRequested();
            var plan = CircuitEvaluation.Plan(circuit, Request(k));
            try
            {
                if (plan.Status != RunStatus.Success) throw new ModelingException(Id(k), $"{At(k)}: {plan.StatusMessage}");
                foreach (var v in s.Vary)
                    if (plan.Notes.FirstOrDefault(n => n.StartsWith($"'{v.Key}'", StringComparison.Ordinal)) is { } skipped)
                        throw new ModelingException("--vary", skipped);
                if (s.Em == false || !plan.HasEm) continue;
                var count = CircuitEvaluation.CountEmSolves(plan, rc, estimate: k == 0);
                foreach (var v in s.Vary)
                {
                    string leaf = v.Key[(v.Key.LastIndexOf('.') + 1)..];
                    if (count.Unreached.FirstOrDefault(u => u.StartsWith(leaf + " ", StringComparison.Ordinal)
                                                         || u.StartsWith(v.Key + " ", StringComparison.Ordinal)) is { } unreached)
                        throw new ModelingException("--vary", unreached);
                }
                var keys = count.Records.Where(r => r.Key is not null).Select(r => r.Key!).Order(StringComparer.Ordinal).ToList();
                if (keys.Count > 0 && !copper.TryAdd(string.Join("|", keys), k))
                {
                    int other = copper[string.Join("|", keys)];
                    throw new ModelingException(Id(k), $"{At(k)} is the same copper as {Id(other)}, {At(other)}, at the layout's " +
                                                                   "database unit; widen the range or use fewer levels.");
                }
                records.AddRange(count.Records);
            }
            finally { plan.Nl?.Dispose(); }
        }
        var total = EmSolveCount.Summarise(records);
        var lines = new List<ModelLine>();
        for (int k = 0; k < points.Count; k++) lines.Add(new ModelLine("point", Id(k), $"{Id(k)}: {At(k)}"));
        if (total.Any) lines.Add(new ModelLine("em", sp.Name, total.Sentence));
        if (total.Refusals.Count > 0)
            return new PassiveSweepResult(lines, []) { Analysis = sp.Name, EmRefused = string.Join(" ", total.Refusals), Count = total };
        if (CircuitEvaluation.EmLimitRefusal(total, s.MaxSolves) is { } over)
            return new PassiveSweepResult(lines, []) { Analysis = sp.Name, TooManySolves = over, Count = total };
        if (s.DryRun) return new PassiveSweepResult(lines, []) { Analysis = sp.Name, Count = total };

        // One point at a time, each written as it is solved.
        string folder = Path.Combine(cmcDir, name);
        Directory.CreateDirectory(folder);
        var written = new List<string>();
        rc?.BeginStage($"{points.Count} points", points.Count, "point(s)");
        for (int k = 0; k < points.Count; k++)
        {
            rc?.ThrowIfCancellationRequested();
            var rr = CircuitEvaluation.Evaluate(circuit, Request(k));
            if (rr.Status == RunStatus.Cancelled) throw new OperationCanceledException();
            if (rr.Status != RunStatus.Success || rr.Results.FirstOrDefault(r => r.Name == sp.Name) is not { } result)
                throw new ModelingException(Id(k), $"{At(k)} did not run ({rr.StatusMessage}); the sweep stops here, " +
                                                               "and the points solved before it stay in the EM cache.");
            var snp = DataSetBuilder.ToSnp(result.Data);
            snp.Comments.Add(new CommentEntry(-1, $"{CommentLead} " + string.Join(" ", names.Select((n, i) =>
                $"{n}={R(points[k][i] * Scale(s.Vary[i].Unit))}"))));
            foreach (string line in EmResultStamp.Read(result.Data)) snp.Comments.Add(new CommentEntry(-1, line));
            string file = Path.Combine(folder, $"{Id(k)}.s{snp.Ports.ToString(CultureInfo.InvariantCulture)}p");
            TouchstoneIO.WriteFile(snp, file, precision: "R");
            written.Add(file);
            rc?.TickStage();
        }

        // The folder as a passive set whose pattern reads the values back, and the family's parameters when none are set.
        string pattern = $"{CommentLead} " + string.Join(" ", names.Select(n => $"{n}={{{n}}}"));
        lines.AddRange(ModelCommands.Import(cmcPath, new CmcDataSet
        {
            Name = name, Kind = DataSetKind.PassiveSParams, Sources = ModelCommands.Sources(cmcPath, written),
            Import = new ImportSettings { Format = ImportSettings.Touchstone, Pattern = pattern, PatternSource = "comment" },
            Conditions = new DataConditions { Note = $"{(total.Any ? "EM" : "Circuit")} sweep of {Path.GetFileName(bench)} {sp.Name} over {string.Join(", ", s.Vary.Select(v => v.Key))}." },
        }, rc));
        var doc = CmcFile.Read(cmcPath);
        var settings = PassiveStep.Settings(doc);
        if (settings.Family is null)
        {
            int passiveSets = doc.DataSets.Count(d => d.Kind == DataSetKind.PassiveSParams);
            CmcFile.Write(cmcPath, PassiveStep.WithSettings(doc, settings with
            {
                Family = new FamilySettings { Parameters = names },
                Set = settings.Set ?? (passiveSets > 1 ? name : null),
            }));
            lines.Add(new ModelLine("family", name, $"Family over {string.Join(", ", names)}"));
        }
        return new PassiveSweepResult(lines, [cmcPath, .. written]) { Analysis = sp.Name, Count = total };
    }

    private static double Scale(string unit) => unit.Length == 0 ? 1 : Units.Scale(unit) ?? 1;
    private static string R(double v) => v.ToString("R", CultureInfo.InvariantCulture);
}
