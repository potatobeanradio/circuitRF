using CircuitRF.Design.Circuit;
using CircuitRF.Design.Remote;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.Workspace;
using CircuitRF.Engine;
using CircuitRF.Ui.Tests.ModelComposer;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Remote;

/// <summary>brief-em3d-146 gate 3 — the list of what a run reads is complete.</summary>
public sealed class RunInputsTests(ITestOutputHelper o) : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("crf-inputs-").FullName;

    /// <summary>Every bench the examples ship starts in a folder holding only what would be sent, and never names the folder it came from.</summary>
    [Fact]
    [Trait("Category", "Benchmark")]
    public void EveryShippedExample_RunsFromOnlyWhatWasSent()
    {
        string examples = Path.Combine(ModelCliFixture.RepoRoot(), "examples");
        var wrong = new List<string>();
        int benches = 0, n = 0;
        foreach (string csch in Directory.GetFiles(examples, "*.csch", SearchOption.AllDirectories).Where(f => !f.Contains(".generated-cells")).Order())
        {
            if (!File.ReadAllText(csch).Contains("Analyses")) continue;
            string at = Path.GetRelativePath(examples, csch), text;
            string ws = WorkspaceRootFinder.WorkspaceDirOf(Path.GetDirectoryName(csch)) ?? Path.GetDirectoryName(csch)!;
            try { text = SchematicCircuit.CnlTextAndFilesOf(csch).Text; } catch (Exception) { continue; }
            var here = CircuitEvaluation.Plan(PreparedCircuit.FromText(text, ws, ws), new CircuitEvaluationRequest());
            if (here.Status != RunStatus.Success || here.HasEm) { here.Discard(); continue; }
            here.Discard();
            benches++;
            string top = Path.Combine(_root, (n++).ToString());
            var inputs = RunInputs.Of(Path.Combine(ws, Path.GetFileNameWithoutExtension(csch) + ".cnl"), text, [], "linux-x64");
            wrong.AddRange(inputs.Refusals.Select(r => $"{at}: {r}"));
            foreach (var f in inputs.Files(top))
            {
                string to = Path.Combine(top, f.Name);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                using var write = File.Create(to);
                using var read = f.Open();
                read.CopyTo(write);
            }
            string main = Path.Combine(top, inputs.MainName);
            if (File.ReadAllText(main).Contains(examples)) wrong.Add($"{at}: still names a file of this computer");
            var there = CircuitEvaluation.Plan(PreparedCircuit.FromFile(main, Path.GetDirectoryName(main)), new CircuitEvaluationRequest());
            if (there.Status != RunStatus.Success) { wrong.Add($"{at}: {there.StatusMessage}"); continue; }
            // Some files are opened only by the analysis itself: a source grid, a channel profile, a pattern. A several-tone solve opens
            // none, and is stopped only between its steps.
            if (inputs.Paths.Count(p => Path.GetFileName(p) != ".cws") < 2 || text.Contains("Tone[2]")) { there.Discard(); continue; }
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            var ran = CircuitEvaluation.Execute(there, new RunControl { Token = stop.Token });
            // A fixture another bench writes is not there before that bench has run, here or anywhere.
            var named = System.Text.RegularExpressions.Regex.Match(inputs.Places(top).Here(ran.StatusMessage), "'(/[^']+)'").Groups[1].Value;
            if (named.Length > 0 && !File.Exists(named)) continue;
            if (ran.Status == RunStatus.EngineError) wrong.Add($"{at}: {ran.StatusMessage}");
            o.WriteLine($"{at}: {inputs.Paths.Count} files, {ran.Status}");
            wrong.AddRange(ran.Errors.Concat(ran.Warnings).Where(w => w.Contains("not found", StringComparison.OrdinalIgnoreCase) || w.Contains("does not exist")).Select(w => $"{at}: {w}"));
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        Assert.True(benches > 100, $"{benches} benches");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
