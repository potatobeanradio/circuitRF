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

    /// <summary>A host is another computer: what it says it wrote, and what it says it lacks, is taken only as far as a run here would go.
    /// A model beside the home folder's own files makes that folder the one all files share, which is the case to hold.</summary>
    [Fact]
    public void WhatAHostReturnsOrAsksFor_KeepsToTheDesignsFolders()
    {
        string home = Path.Combine(_root, "home"), ws = Path.Combine(home, "ws"), kit = Path.Combine(_root, "kit");
        void Put(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }
        Put(Path.Combine(ws, ".cws"), "{}");
        Put(Path.Combine(home, "a.lib"), "* a model");
        Put(Path.Combine(home, "taxes.pdf"), "");
        Put(Path.Combine(home, "notes.txt"), "");
        Put(Path.Combine(home, ".ssh", "id.txt"), "");
        Put(Path.Combine(home, "private", "b.lib"), "");
        Put(Path.Combine(ws, "models", "b.lib"), "");
        Put(Path.Combine(ws, ".git", "config.txt"), "");
        Put(Path.Combine(ws, "cell", "cell.csch"), "{}");
        string main = Path.Combine(ws, "main.cnl");
        var sent = RunInputs.Of(main, ".include \"../a.lib\"\n", [], "linux-x64").Places("/r");
        var places = sent with { Pairs = [.. sent.Pairs, new(Path.Combine(home, "out.npy"), "/r/.circuitrf-run/0/out.npy", RunPlaceKind.Output), new(kit, "/r/kits/k", RunPlaceKind.Kit)] };
        Assert.Equal(Path.Combine(home, "ws", "x.npy"), places.HereFrom("ws/x.npy"));        // the home folder is what they share

        string?[] kept = [.. new[] { "ws/results/main.npy", "ws/results/run/palace/mesh.geo", "ws/main.yield.npy", ".circuitrf-run/0/out.npy", "a.s2p" }.Select(places.Destination)];
        Assert.All(kept, Assert.NotNull);
        foreach (string no in new[] { ".zshrc", "Library/LaunchAgents/x.plist", "private/x.npy", "notes.txt", "a.lib", "ws/.git/hooks/pre-commit", "ws/.cws", "ws/cell/cell.csch", "ws/cell/new.py",
                                      "ws/results/../../.zshrc", "../../etc/x.npy", "kits/k/x.npy" })
            Assert.True(places.Destination(no) is null, no);

        foreach (string yes in new[] { Path.Combine(ws, "models", "b.lib"), Path.Combine(ws, "cell", "cell.csch"), Path.Combine(home, "notes.txt") }) Assert.True(places.MaySend(yes), yes);
        foreach (string no in new[] { "taxes.pdf", ".ssh/id.txt", "private/b.lib", "ws/.git/config.txt" }) Assert.False(places.MaySend(Path.Combine(home, no)), no);
        Assert.False(RemoteJob.Inside("a/../../b"));
        Assert.False(RemoteJob.Inside(@"..\b"));
        Assert.False(RemoteJob.Inside("C:/b"));
    }

    /// <summary>A design from somebody else can name any path of this computer.</summary>
    [Fact]
    public void WhatLiesInAHiddenFolder_IsNotSent_UnlessDesignsReadSuchFiles()
    {
        string ws = Path.Combine(_root, "ws"), key = Path.Combine(_root, ".ssh", "id_rsa"), model = Path.Combine(_root, ".models", "a.lib"), own = Path.Combine(ws, ".cache", "table");
        foreach (string f in new[] { key, model, own }) { Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, "x"); }
        var sent = RunInputs.Of(Path.Combine(ws, "main.cnl"), $".include \"{key}\"\n.include \"{model}\"\n.include \"{own}\"\n", [], "linux-x64");
        Assert.False(sent.Has(key));
        Assert.True(sent.Has(model));
        Assert.True(sent.Has(own));
        // With files on two drives, what the run wrote above both belongs nowhere here.
        var two = new RunPlaces("/r", [new("/c", "/r/drive-c", RunPlaceKind.Folder), new("/d", "/r/drive-d", RunPlaceKind.Folder)]);
        Assert.Null(two.HereFrom("run.npy"));
        Assert.Null(two.Destination("run.npy"));
    }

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
