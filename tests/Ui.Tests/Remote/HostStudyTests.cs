using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CircuitRF.Core.Design;
using CircuitRF.Design.Circuit;
using CircuitRF.Design.Optimization;
using CircuitRF.Design.Remote;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.Statistics;
using CircuitRF.Engine;
using CircuitRF.Ui.Tests.ModelComposer;
using RfCore.Data;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Remote;

/// <summary>brief-em3d-146 M3, gate 10 — the Optimizer's and the Yield view's runs on a host, through the fake one.</summary>
[Collection("RemoteHost")]
public sealed class HostStudyTests(ITestOutputHelper o) : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("crf-here-").FullName;
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private sealed record Bench(string Workspace, string Csch, string Text)
    {
        public PreparedCircuit Circuit()
        {
            var c = PreparedCircuit.FromText(Text, Workspace, Workspace);
            c.SourcePath = Csch;
            return c;
        }
        public HostCircuit What(string verb) => new(Path.Combine(Workspace, "netlist.cnl"), null, Csch) { Verb = verb, Title = Path.GetFileNameWithoutExtension(Csch) };
    }

    private Bench Example(string example, string cell)
    {
        string from = Path.Combine(ModelCliFixture.RepoRoot(), "examples", example), to = Path.Combine(_root, example);
        if (!Directory.Exists(to))
            foreach (string f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            {
                string dest = Path.Combine(to, Path.GetRelativePath(from, f));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(f, dest);
            }
        string csch = Path.Combine(to, cell, "schematic", cell + ".csch");
        return new(to, csch, SchematicCircuit.CnlTextAndFilesOf(csch).Text);
    }

    private static HostStudy Study(FakeHost fake, Bench b, string verb, List<string>? said = null)
        => new(new(fake.Host) { Work = RemoteWork.Circuit }, b.What(verb), new RunControl { MinReportIntervalMs = 0 })
           { Say = (_, text) => { if (said is not null) lock (said) said.Add(text); } };

    /// <summary>A result as text: everything in it but how long it took, and its data sets' own bytes.</summary>
    private string All<T>(string name, T result)
    {
        string dir = Directory.CreateDirectory(Path.Combine(_root, "all-" + name)).FullName;
        string text = Regex.Replace(new RunWire(dir).Node(result)!.ToJsonString(RunWire.Plain), "\"(\\w*Elapsed|\\w*Seconds|WrittenPath)\":(\"[^\"]*\"|[-0-9.eE+]+)", "\"$1\":0");
        return text + string.Join("\n", Directory.GetFiles(dir).Order().Select(f => Path.GetFileName(f) + " " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))));
    }

    /// <summary>The same best point, trials and figures here and from the host, and its results file where a run here writes it.</summary>
    [RemoteFact]
    [Trait("Category", "Benchmark")]
    public void EveryRun_IsTheSame_HereAndFromTheHost()
    {
        using var fake = new FakeHost();
        HostCircuitTests.Install(fake);
        var filter = Example("Optimization", "BandpassFilter");
        var yield = Example("Yield", "BandpassYield");
        var divider = Example("Yield", "DividerCentering");
        string before = Tree();

        Same<OptimizationResult, OptimizationProgress, OptimizationOptions>("optimize", filter, p => new OptimizationOptions { Progress = p }, (c, x, _) => OptimizationRun.Create(c, x).Run());
        Same<StatisticalResult, StatisticalProgress, StatisticalOptions>("trials", yield, p => new StatisticalOptions { Progress = new Inline<StatisticalProgress>(p) }, (c, x, w) => StatisticalRun.Create(c, x with { ResultPath = w }).Run());
        // The other kinds go the same way, and what is their own is the result: each is whole after the journey.
        Wire("center", CenteringRun.Create(divider.Circuit(), new CenteringOptions()).Run());
        Wire("sensitivity", SensitivityRun.Create(yield.Circuit(), new SensitivityOptions()).Run());
        Wire("doe", DoeRun.Create(divider.Circuit(), new DoeOptions()).Run());

        Assert.Equal(before, Tree());                                           // no file of the design was changed
        Assert.Empty(RemoteRunRecord.All());
        Assert.Empty(Directory.GetDirectories(Path.Combine(fake.Home, ".circuitrf", "runs")));

        string Tree() => string.Join("\n", Directory.GetFiles(_root, "*", SearchOption.AllDirectories).Where(f => f.Contains("/Optimization/") || f.Contains("/Yield/")).Order().Select(f => f + File.GetLastWriteTimeUtc(f).Ticks));

        void Wire<T>(string kind, T result) where T : class
        {
            string dir = Directory.CreateDirectory(Path.Combine(_root, "wire-" + kind)).FullName;
            var node = JsonNode.Parse(new RunWire(dir).Node(result)!.ToJsonString(RunWire.Plain));
            Assert.Equal(All(kind + "1", result), All(kind + "2", new RunWire(dir).Read<T>(node)!));
        }

        void Same<T, P, O>(string kind, Bench b, Func<Action<P>, O> options, Func<PreparedCircuit, O, string?, T> run) where T : class where O : class
        {
            string out1 = Path.Combine(_root, "out1", kind + ".npy"), out2 = Path.Combine(_root, "out2", kind + ".npy");
            Directory.CreateDirectory(Path.GetDirectoryName(out1)!); Directory.CreateDirectory(Path.GetDirectoryName(out2)!);
            bool file = kind != "optimize";
            List<P> mine = [], its = [];
            var here = run(b.Circuit(), options(mine.Add), out1);
            var said = new List<string>();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var there = Study(fake, b, kind == "optimize" ? "optimize" : "yield", said).Run<T, P>(b.Circuit(), options(_ => { }), file ? out2 : null, null, its.Add, null).Result!;
            o.WriteLine($"{kind}: {clock.Elapsed.TotalSeconds:F1} s, {mine.Count} reports here, {its.Count} from the host; {string.Join(" | ", said)}");
            Assert.Equal(All(kind + "1", here), All(kind + "2", there));
            Assert.NotEmpty(its);
            if (file) Assert.Equal(File.ReadAllBytes(out1), File.ReadAllBytes(out2));
        }
    }

    /// <summary>Pause holds it there, Resume goes on, a lost connection loses no report, and Stop keeps the best point.</summary>
    [RemoteFact]
    [Trait("Category", "Benchmark")]
    public void PauseResumeStop_AndALostConnection()
    {
        using var fake = new FakeHost();
        HostCircuitTests.Install(fake);
        var b = Example("Optimization", "BandpassFilter");
        var setup = b.Circuit().Tb!.Tuning!.Clone();
        setup.Optimizer!.Algorithm = "de";
        setup.Optimizer.MaxIterations = setup.Optimizer.MaxEvaluations = 10_000_000;   // neither limit ends it first
        foreach (var g in setup.Goals) { g.Limit = "40"; g.UpperLimit = "41"; }   // never met: it goes on until it is stopped
        var options = new OptimizationOptions { Setup = setup };

        var its = new List<OptimizationProgress>();
        int Count() { lock (its) return its.Count; }
        var hold = new RunHold();
        OptimizationResult? result = null;
        var run = new Thread(() => result = Study(fake, b, "optimize").Run<OptimizationResult, OptimizationProgress>(b.Circuit(), options, null, hold, p => { lock (its) its.Add(p); }, null).Result);
        run.Start();
        Assert.True(FakeHost.Until(() => Count() > 5, 60));
        hold.Pause();
        Assert.True(hold.Held.WaitOne(10_000));
        int held = Count();
        Thread.Sleep(1500);
        Assert.Equal(held, Count());
        hold.Resume();
        Assert.True(FakeHost.Until(() => Count() > held + 5));
        fake.Set("down", "");
        fake.Cut();
        Thread.Sleep(1500);
        int lost = Count();
        fake.Set("down", null);
        Assert.True(FakeHost.Until(() => Count() > lost + 5, 60));
        hold.Stop();
        Assert.True(run.Join(60_000));

        Assert.Equal(OptimizationOutcome.GoalsUnmet, result!.Outcome);
        Assert.NotEmpty(result.BestValues);
        Assert.Equal(its[^1].BestCost, result.BestCost);
        // Every report of the run arrived, once and in order: the plot is an unbroken run's.
        int n = Count();
        var mine = new List<OptimizationProgress>();
        OptimizationRun? here = null;
        here = OptimizationRun.Create(b.Circuit(), options with { Progress = p => { mine.Add(p); if (mine.Count == n) here!.Hold.Stop(); } });
        here.Run();
        Assert.Equal(mine.Take(n - 1).Select(p => (p.Iteration, p.BestCost)), its.Take(n - 1).Select(p => (p.Iteration, p.BestCost)));
        o.WriteLine($"{n} reports; best cost {result.BestCost}; {result.FinishReason}");
    }

    private sealed class Inline<T>(Action<T> report) : IProgress<T> { public void Report(T value) => report(value); }
}
