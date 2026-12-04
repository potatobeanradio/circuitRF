using System.Numerics;
using CircuitRF.Core.Design;
using CircuitRF.Design.Circuit;
using CircuitRF.Design.Modeling;
using CircuitRF.Design.Modeling.Passive;
using CircuitRF.Design.Schematic;
using CircuitRF.Ui.Tests.SchematicSync;
using RfCore;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.ModelComposer.Passive;

/// <summary>
/// <c>model sweep</c>: a passive family's data built from a bench. Run as the verb on a π bench with circuit models, its
/// laws are the bench's own variables; run by real Planar MoM on a through line over its middle length and the lines'
/// width, the family's S at a point it never sampled matches a direct EM solve of that point.
/// </summary>
[Collection(CircuitRF.Ui.Tests.Lvs.LvsCliConsoleCollection.Name)]
public sealed class PassiveSweepTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("crf-mc-sweep-").FullName;

    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* best effort */ } }

    private const string PiBench = """
        l = 2 nH
        c = 0.2 pF
        Port:P1 in 0 Num=1 Z=50 Ohm
        Port:P2 out 0 Num=2 Z=50 Ohm
        C:C1 in 0 C=c
        R:R1 in mid R=1 Ohm
        L:L1 mid out L=l
        C:C2 out 0 C=c
        analysis SP1 type=sparam start=0.1 stop=5 npts=21 Unit=GHz
        """;

    private (int ExitCode, string StdOut, string StdErr) Cli(int expected, params string[] args)
    {
        var run = ModelCliFixture.Run(_root, args);
        output.WriteLine($"$ {string.Join(' ', args)}  → {run.ExitCode}\n{run.StdOut}{run.StdErr}");
        Assert.Equal(expected, run.ExitCode);
        return run;
    }

    /// <summary>The fast path, <c>--em off</c>: a 3 × 3 grid over the π's l and c, fitted with <c>pi</c>. The laws come out
    /// linear and are the variables themselves; each file carries its values, and so does each point of the set.</summary>
    [Fact]
    public void ACircuitBench_SweptAsTheVerb_GivesLawsThatAreItsVariables()
    {
        File.WriteAllText(Path.Combine(_root, "pi.cnl"), PiBench);
        Cli(0, "model", "new", "pis.cmc", "--kind", "passive");
        Cli(0, "model", "sweep", "pis.cmc", "--bench", "pi.cnl", "--vary", "l=1nH:3nH", "--vary", "c=0.1pF:0.3pF:3", "--em", "off", "--name", "pis");

        string first = Path.Combine(_root, "pis", "pis_1.s2p");
        Assert.Equal(9, Directory.GetFiles(Path.Combine(_root, "pis"), "*.s2p").Length);
        Assert.Contains(TouchstoneIO.ReadFile(first).Comments, c => c.Text.Trim() == "family: l=1E-09 c=1E-13");
        string cmc = Path.Combine(_root, "pis.cmc");
        var doc = CmcFile.Read(cmc);
        var set = new CmcCache(cmc).Open(doc).Data["pis"];
        Assert.Equal([1.0, 2, 3], set.Points.Select(p => Math.Round(p.Geometries["l"] * 1e9, 9)).Distinct().Order());
        Assert.Equal([0.1, 0.2, 0.3], set.Points.Select(p => Math.Round(p.Geometries["c"] * 1e12, 9)).Distinct().Order());
        Assert.Equal(["l", "c"], PassiveStep.Settings(doc).Family!.Parameters);

        CmcFile.Write(cmc, PassiveStep.WithSettings(doc, PassiveStep.Settings(doc) with { Topology = "pi" }));
        var family = PassiveStep.FitFile(cmc).Family!;
        foreach (var line in family.Lines) output.WriteLine(line);
        foreach (string v in new[] { "Ls", "Cp1", "Cp2" })
            Assert.Equal(FamilyForm.Linear, family.Laws.Single(l => l.Variable == v).Form);
        foreach (var (l, c) in new[] { (1.5e-9, 0.25e-12), (2.7e-9, 0.12e-12) })
        {
            var at = family.ValuesAt([l, c]);
            Assert.Equal(l, at["Ls"], l * 1e-9);
            Assert.Equal(c, at["Cp1"], c * 1e-9);
            Assert.Equal(c, at["Cp2"], c * 1e-9);
        }
    }

    /// <summary>
    /// Benchmark tier, real Planar MoM: the through line with its middle length L (2–4 mm) and every line's width W
    /// (0.8–1.4 mm) as variables, swept on a 3 × 3 grid (nine solves) and fitted with <c>tline-pads</c>. At L = 3.5 mm,
    /// W = 0.95 mm, which no point sampled, the family's S matches a direct EM solve of that point within max |ΔS| 0.02,
    /// the Model Composer acceptance test's threshold. A second sweep over the same points solves nothing. Tolerances
    /// only: the MoM engine's own changes move the numbers.
    /// Measured: max |ΔS| 5.0E-3 against the direct solve at L = 3.5 mm, W = 0.95 mm; the held-out centre (3 mm, 1.1 mm)
    /// 5.0E-3, rms 3.1E-3; the ten solves in 1 min 18 s.
    /// </summary>
    [Fact]
    [Trait("Category", "Benchmark")]
    public void AnEmBench_FamilyAtAnUnsampledPoint_MatchesADirectSolve()
    {
        var fx = EmCellFixture.Create("C1-through-line", _root, sparamModel: AnalysisModel.Em, edit: m =>
        {
            m.Components.Add(new EditableComponent
            {
                InstanceName = "VAR1", Symbol = SymbolKind.Var,
                Parameters =
                {
                    new EditableParameter { Name = "L", Expression = "3", Unit = "mm" },
                    new EditableParameter { Name = "W", Expression = "1.1", Unit = "mm" },
                },
            });
            foreach (var tl in m.Components.Where(c => c.InstanceName.StartsWith("TL", StringComparison.Ordinal)))
            {
                var w = tl.Parameters.Single(p => p.Name == "W");
                (w.Expression, w.Unit) = ("W", "");
            }
            var l = m.Components.Single(c => c.InstanceName == "TL2").Parameters.Single(p => p.Name == "L");
            (l.Expression, l.Unit) = ("L", "");
        });
        string cmc = Path.Combine(fx.Workspace, "line.cmc");
        ModelCommands.New(cmc, CmcKind.Passive);
        var settings = new PassiveSweepSettings
        {
            Bench = fx.Csch, Name = "lines", Vary = [new("L", 2, 4, "mm", 3), new("W", 0.8, 1.4, "mm", 3)],
        };

        var swept = PassiveSweep.Run(cmc, settings);
        foreach (var line in swept.Lines) output.WriteLine(line.Text);
        Assert.Equal(9, swept.Count.ToSolve);
        Assert.Equal(0, PassiveSweep.Run(cmc, settings with { Name = "again", DryRun = true }).Count.ToSolve);

        var doc = CmcFile.Read(cmc);
        CmcFile.Write(cmc, PassiveStep.WithSettings(doc, PassiveStep.Settings(doc) with { Topology = "tline-pads" }));
        var family = PassiveStep.FitFile(cmc).Family!;
        foreach (var line in family.Lines) output.WriteLine(line);

        var direct = CircuitEvaluation.Evaluate(PreparedCircuit.FromSchematic(fx.Csch), new CircuitEvaluationRequest
        {
            Tunables = new Dictionary<string, string> { ["L"] = "3.5 mm", ["W"] = "0.95 mm" }, Analyses = ["SP1"],
        });
        Assert.True(direct.Status == RunStatus.Success, direct.StatusMessage);
        var snp = RfCore.Data.DataSetBuilder.ToSnp(direct.Results.Single(r => r.Name == "SP1").Data);
        var model = PassiveTopologies.Find("tline-pads").Load().S(snp.Frequencies, 50, family.ValuesAt([3.5e-3, 0.95e-3]));
        double max = 0;
        for (int k = 0; k < snp.Frequencies.Length; k++)
            for (int i = 0; i < 2; i++)
                for (int j = 0; j < 2; j++)
                    max = Math.Max(max, (snp.Matrices[k][i, j] - model[k][i, j]).Magnitude);
        output.WriteLine($"max |ΔS| at L = 3.5 mm, W = 0.95 mm: {max:E2}");
        Assert.True(max <= 0.02, $"max |ΔS| {max:E2}");
    }
}
