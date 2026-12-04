using CircuitRF.Core.Design;
using CircuitRF.Core.Netlist;
using CircuitRF.Design.Circuit;
using CircuitRF.Design.Optimization;
using CircuitRF.Design.Schematic;
using CircuitRF.Engine.Optimization;
using CircuitRF.Ui.Tests.OptimizerPanel;
using CircuitRF.Ui.Tests.SchematicSync;
using Xunit.Abstractions;
using RfCore.Data;

namespace CircuitRF.Ui.Tests.Optimization;

/// <summary>
/// Multi-objective optimisation (docs/design/tuning-optimization.md §11a): NSGA-II alone on ZDT1, whose front is known in
/// closed form; a run of the L-section matched at two frequencies at once, which no one design can do, through the
/// Optimizer panel to a Push of a member; the <c>opt</c> table and <c>check</c>'s refusal as processes; and the registry,
/// the optimize line and the refusals knowing the new id.
/// </summary>
public sealed class ParetoOptimizationTests(ITestOutputHelper output)
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(60);

    /// <summary>Two match frequencies 20 % apart: each goal alone is met by one L and C, never both at once.</summary>
    private const string TwoBands = """
        Port:P1 in  0 Num=1 Z=50 Ohm
        L:L1    in  out L=5 nH
        C:C1    out 0   C=0.5 pF
        Port:P2 out 0 Num=2 Z=200 Ohm
        analysis SPL type=sparam start=0.9 stop=0.9 npts=1 Unit=GHz
        analysis SPH type=sparam start=1.1 stop=1.1 npts=1 Unit=GHz
        tune L1.L min=1 nH max=50 nH opt=1
        tune C1.C min=0.1 pF max=10 pF opt=1
        goal Lo = mag(SPL.S(1,1)) analysis=SPL le 0
        goal Hi = mag(SPH.S(1,1)) analysis=SPH le 0
        optimize algorithm=nsga2 alg.population=20 maxiter=30 seed=1
        """;

    private static bool Dominates(IReadOnlyList<double> a, IReadOnlyList<double> b)
        => a.Zip(b).All(p => p.First <= p.Second) && a.Zip(b).Any(p => p.First < p.Second);

    private static double Si(string text)
    {
        Assert.True(TunableValue.TryParse(text, out _, out _, out double si), text);
        return si;
    }

    // ZDT1 over four coordinates: f1 = x1, g = 1 + 9·Σx(2..n)/(n−1), f2 = g·(1 − √(f1/g)). The front is g = 1, that is
    // x2..n = 0, where f2 = 1 − √f1 for f1 in [0, 1].
    private static double[] Zdt1(double[] x)
    {
        double g = 1 + 9 * x.Skip(1).Sum() / (x.Length - 1);
        return [x[0], g * (1 - Math.Sqrt(x[0] / g))];
    }

    private static IReadOnlyList<double[]> Zdt1Front(ulong seed)
    {
        var alg = new Nsga2([0.5, 0.5, 0.5, 0.5], seed, new Dictionary<string, string> { ["population"] = "40" });
        for (int generation = 0; generation <= 150; generation++)
            alg.Tell([.. alg.Ask().Select(x => { var f = Zdt1(x); return new global::CircuitRF.Engine.Optimization.Evaluation(f[0] + f[1]) { Objectives = f }; })]);
        Assert.Equal(151, alg.Iterations);
        return alg.Front;
    }

    [Fact]
    public void Engine_OnZdt1_RecoversTheAnalyticFront_EveryMemberNonDominated()
    {
        var front = Zdt1Front(7);
        var f = front.Select(Zdt1).ToList();
        double worstG = front.Max(x => 9 * x.Skip(1).Sum() / (x.Length - 1));
        double worstGap = f.Max(p => Math.Abs(p[1] - (1 - Math.Sqrt(p[0]))));
        output.WriteLine($"ZDT1: {front.Count} members, max(g − 1) = {worstG:G3}, max |f2 − (1 − √f1)| = {worstGap:G3}, " +
                         $"f1 from {f.Min(p => p[0]):G3} to {f.Max(p => p[0]):G3}");

        Assert.True(front.Count >= 30, $"{front.Count} members");
        Assert.True(worstG <= 0.01, $"max(g − 1) = {worstG}");                  // on the front within 1 %
        Assert.True(worstGap <= 0.01, $"max gap {worstGap}");
        Assert.True(f.Min(p => p[0]) <= 0.01 && f.Max(p => p[0]) >= 0.99);      // and spread over all of it
        for (int i = 0; i < f.Count; i++)
            for (int j = 0; j < f.Count; j++)
                Assert.False(Dominates(f[i], f[j]), $"member {i} dominates member {j}");

        // The seed decides the run: the same seed, the same front.
        Assert.Equal(front.SelectMany(x => x), Zdt1Front(7).SelectMany(x => x));
    }

    /// <summary>The L-section matched at 0.9 and 1.1 GHz through the Optimizer panel: a front of trade-offs, each member
    /// non-dominated, the best point one of them, the front in the history for a scatter, and Push writing the member chosen.</summary>
    [Fact]
    public async Task LSection_AtTwoFrequencies_GivesAFront_AndPushWritesTheChosenMember()
    {
        var (_, tb) = new CnlReader().Read(TwoBands);
        var f = new OptimizerPanelFixture(TwoBands, tb.Tuning!,
        [
            TuningFixture.Part("L1", SymbolKind.Inductor, 0, ("L", "5", "nH")),
            TuningFixture.Part("C1", SymbolKind.Capacitor, 1000, ("C", "0.5", "pF")),
        ]);
        f.Panel.RunCommand.Execute(null);
        await f.Panel.RunTask!.WaitAsync(Wait);

        var r = f.Panel.Result!;
        Assert.Equal(OptimizationOutcome.GoalsUnmet, r.Outcome);
        Assert.Equal(30, r.Iterations);                                           // no stall stop: the limit ends it
        var front = r.Front;
        output.WriteLine($"L-section: {front.Count} members from {r.Evaluations} evaluations; " +
                         string.Join("; ", front.Select(m => $"|S11| {m.Goals[0].WorstValue:G3} / {m.Goals[1].WorstValue:G3}")));
        Assert.True(front.Count > 1, $"{front.Count} members");
        for (int i = 0; i < front.Count; i++)
        {
            Assert.Equal(front[i].GoalCosts.Sum(), front[i].Cost, 12);            // least squares: the goals' own terms add up
            for (int j = 0; j < front.Count; j++)
                Assert.False(Dominates(front[i].GoalCosts, front[j].GoalCosts), $"member {i} dominates member {j}");
        }
        // Ordered by the first goal, the second goal only gets worse: a trade-off, not one design.
        Assert.True(front[0].GoalCosts[0] < front[^1].GoalCosts[0] && front[0].GoalCosts[1] > front[^1].GoalCosts[1]);
        Assert.Contains(front, m => m.Values.OrderBy(kv => kv.Key).SequenceEqual(r.BestValues.OrderBy(kv => kv.Key)));

        // The history carries it as group pareto, over member: what a Data Display draws as a scatter of two goals.
        var history = r.History!;
        Assert.Equal(front.Count, history["pareto.goal:Lo:worst"].Axes[0].Length);
        Assert.Equal(front.Select(m => m.Goals[1].WorstValue), history["pareto.goal:Hi:worst"].RealValues);
        Assert.Equal("H", history["pareto.L1.L"].Unit);

        // The panel lists it; choosing a member that is not the best point and pushing writes THAT member's values.
        Assert.Equal(front.Count, f.Panel.FrontRows.Count);
        var pick = f.Panel.FrontRows.First(row => row.Member.Values["L1.L"] != r.BestValues["L1.L"]);
        f.Panel.SelectedFrontRow = pick;
        f.Panel.PushCommand.Execute(null);
        foreach (var (key, name, param) in new[] { ("L1.L", "L1", "L"), ("C1.C", "C1", "C") })
        {
            var p = f.Top.EditModel.Components.Single(c => c.InstanceName == name).Parameters.Single(x => x.Name == param);
            double expected = Si(pick.Member.Values[key]);
            Assert.Equal(expected, Si(p.Unit.Length > 0 ? $"{p.Expression} {p.Unit}" : p.Expression), expected * 1e-5);
        }
    }

    /// <summary>Headless: <c>opt</c> prints the front as a table, and <c>check</c> refuses a front over one goal.</summary>
    [Fact]
    public void Opt_PrintsTheFront_AndCheckRefusesOneGoal()
    {
        string dir = OptCli.Dir();
        var (exit, stdout, stderr) = OptCli.Run("opt", OptCli.Write(dir, "two.cnl", TwoBands));
        Assert.True(exit == 3, stderr);
        Assert.Contains("Optimization: nsga2", stdout);
        var head = stdout.Split('\n').SkipWhile(l => !l.StartsWith("Front (", StringComparison.Ordinal)).Skip(1).First();
        Assert.Equal(["#", "Lo", "Lo", "cost", "Hi", "Hi", "cost", "L1.L", "C1.C"], head.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        (exit, stdout, _) = OptCli.Run("check", OptCli.Write(dir, "one.cnl", OptCircuits.LSection("nsga2")), "--json");
        Assert.Equal(1, exit);
        Assert.Contains("check.opt.pareto.goals", stdout);
    }

    [Fact]
    public void TheRegistry_TheOptimizeLine_AndTheRun_KnowNsga2()
    {
        var info = OptimizerAlgorithms.Find("nsga2")!;
        Assert.True(info.MultiObjective);
        Assert.Equal("Multi-objective (NSGA-II)", info.Label);
        Assert.Contains("nsga2", OptimizationRun.Available);
        Assert.Single(OptimizerAlgorithms.All, a => a.MultiObjective);

        // The optimize line round-trips, and check's rules accept it.
        var (lib, tb) = new CnlReader().Read(TwoBands);
        Assert.Equal(("nsga2", "20"), (tb.Tuning!.Optimizer!.Algorithm, tb.Tuning.Optimizer.Options!["population"]));
        string written = CnlWriter.Write(tb, lib);
        string line = written.Split('\n').Single(l => l.TrimStart().StartsWith("optimize ", StringComparison.Ordinal));
        Assert.Contains("algorithm=nsga2", line);
        Assert.Contains("alg.population=20", line);
        var (_, back) = new CnlReader().Read(written);
        Assert.Equal(("nsga2", "20"), (back.Tuning!.Optimizer!.Algorithm, back.Tuning.Optimizer.Options!["population"]));
        Assert.Empty(TuningValidator.Validate(tb, TunableCatalog.FromNetlist(tb, lib), lib: lib));

        // One goal has nothing to trade: refused by the run's constructor, which is what check asks.
        var one = OptimizationRun.Create(OptCircuits.Prepare(OptCircuits.LSection("nsga2")));
        Assert.Equal("opt.pareto.goals", one.Refusal?.Id);
        Assert.Contains("needs at least two enabled goals", one.Refusal!.Render());
        Assert.Null(OptimizationRun.Create(OptCircuits.Prepare(TwoBands)).Refusal);
    }

    /// <summary>An analysis run by EM defaults the optimizer to em=correct, which improves one point; the validator waves
    /// it through, so the run refuses it — at construction, before anything is solved.</summary>
    [Fact]
    public void AnAnalysisRunByEm_IsRefused_BeforeAnySolve()
    {
        string scratch = Path.Combine(Path.GetTempPath(), "crf-pareto-" + Guid.NewGuid().ToString("N")[..12]);
        try
        {
            var fx = EmCellFixture.Create("C2-branch-line", scratch, AnalysisModel.Em);
            var (m, v, c) = SchematicPersistence.LoadFromFile(fx.Csch);
            m.Tuning = new TuningSetup
            {
                Variables = [new TunableEntry { Key = "L90", Opt = true, Min = "4 mm", Max = "6 mm", Scale = TuneScale.Lin }],
                Goals =
                [
                    new OptimizationGoal { Name = "Coupling", Expression = "dB(SP1.S(3,1))", Analysis = "SP1", Type = GoalType.Ge, Limit = "-4" },
                    new OptimizationGoal { Name = "Match", Expression = "dB(SP1.S(1,1))", Analysis = "SP1", Type = GoalType.Le, Limit = "-20" },
                ],
                Optimizer = new OptimizerSettings { Algorithm = "nsga2", Seed = 1 },
            };
            SchematicPersistence.SaveToFile(fx.Csch, m, c, v.PanX, v.PanY, v.Zoom);

            var run = OptimizationRun.Create(PreparedCircuit.FromSchematic(fx.Csch));
            Assert.Equal("opt.pareto.em", run.Refusal?.Id);
            Assert.Contains("em=correct", run.Refusal!.Render());
        }
        finally
        {
            try { Directory.Delete(scratch, recursive: true); } catch { /* best-effort */ }
        }
    }
}
