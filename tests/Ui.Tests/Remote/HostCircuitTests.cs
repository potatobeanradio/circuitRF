using CircuitRF.Design.Circuit;
using CircuitRF.Design.Em3d;
using CircuitRF.Design.Remote;
using CircuitRF.Design.Results;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.Workspace;
using CircuitRF.Engine;
using CircuitRF.Ui.Tests.ModelComposer;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Remote;

/// <summary>brief-em3d-146 M1 — a circuit run on a host, through the fake one: that host's circuitRF is this build's.</summary>
[Collection("RemoteHost")]
public sealed class HostCircuitTests(ITestOutputHelper o) : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("crf-here-").FullName;

    /// <summary>Puts this build on the fake host, as its package would. <paramref name="says"/> is a filter over what it answers when it is
    /// asked what it knows: an older or a newer circuitRF.</summary>
    /// <param name="first">Shell lines it runs before anything else.</param>
    internal static string Install(FakeHost fake, string version = "", string says = "cat", string first = "")
    {
        string run = $"dotnet '{typeof(CircuitRF.Cli.CliEntry).Assembly.Location.Replace(".Verbs.dll", ".dll")}' \"$@\"";
        return fake.WriteProgram(".local/bin/circuitrf",
            $"#!/bin/sh\n{first}[ \"$1\" = --version ] && [ -n '{version}' ] && {{ echo '{version}'; exit 0; }}\ncase \"$*\" in *'--root .') {run} | {says} ;; *) exec {run} ;; esac\n");
    }

    private string Example(string name)
    {
        string from = Path.Combine(ModelCliFixture.RepoRoot(), "examples", name), to = Path.Combine(_root, name);
        foreach (string f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            string dest = Path.Combine(to, Path.GetRelativePath(from, f));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(f, dest);
        }
        return to;
    }

    private static (RunPlan Plan, HostCircuit What) Bench(string ws, string csch)
    {
        string text = SchematicCircuit.CnlTextAndFilesOf(csch).Text, cnl = Path.Combine(ws, "netlist.cnl");
        File.WriteAllText(cnl, text);
        return (CircuitEvaluation.Prepare(cnl, ws, null, csch), new HostCircuit(cnl, text, csch) { Title = Path.GetFileNameWithoutExtension(csch) });
    }

    /// <summary>Gate 1, circuits: the results file is the same, byte for byte, here and from the host; gate 7: nothing is left there.</summary>
    [RemoteTheory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "Benchmark")]
    public void ACircuitRun_GivesTheSameResultsFile_HereAndFromTheHost(bool windows)
    {
        using var fake = new FakeHost(windows: windows);
        Install(fake);
        const string cell = "PowerAmplifier";
        string ws = Example("Harmonic Balance"), csch = Path.Combine(ws, cell, "schematic", cell + ".csch");
        var (plan, what) = Bench(ws, csch);
        var here = CircuitEvaluation.Execute(plan);
        var seen = new List<RunProgress>();
        var there = HostCircuitRun.Execute(new(fake.Host) { Work = RemoteWork.Circuit }, what, Bench(ws, csch).Plan,
                                           new RunControl { Progress = new Seen(seen), MinReportIntervalMs = 0 })!;
        Assert.True(there.Status == RunStatus.Success, there.StatusMessage);
        byte[] One(string at, RunResult r) => File.ReadAllBytes(ResultsWriter.WriteRun(Path.Combine(_root, at), cell, r.GroupedResults).Written.Single());
        Assert.Equal(One("a", here), One("b", there));
        Assert.Equal(here.Results.Select(r => r.Name), there.Results.Select(r => r.Name));
        Assert.Equal(here.Warnings, there.Warnings);
        Assert.Equal(here.Notes, there.Notes);
        Assert.Equal(here.Summary, there.Summary);
        Assert.Contains(seen, p => p.Completed > 0 && p.Completed == p.Total);
        o.WriteLine($"{cell}: {there.Summary}; {seen.Count} steps of progress");
        Assert.Empty(Directory.GetDirectories(Path.Combine(fake.Home, ".circuitrf", "runs")));
        Assert.Empty(RemoteRunRecord.All());
    }

    /// <summary>Issue 132: a solver named in the account's profile there is found by the host's circuitRF too, which a run starts without a login.</summary>
    [RemoteFact]
    public void TheHostsCircuitRF_HasTheSolversItsProfileNames()
    {
        using var fake = new FakeHost();
        const string palace = "/opt/palace gpu/bin/palace";
        // The run and its estimate: `serve` with the run's folder. Asking what it knows reads no solver.
        Install(fake, first: "case \"$*\" in *'serve --root /'*) printf '%s\\n' \"$CIRCUITRF_PALACE\" >> \"$HOME/seen\" ;; esac\n");
        fake.LoginProfile("CIRCUITRF_PALACE", palace);
        var (plan, what) = Amplifier();
        var there = HostCircuitRun.Execute(new(fake.Host) { Work = RemoteWork.Circuit }, what, plan, null)!;
        Assert.True(there.Status == RunStatus.Success, there.StatusMessage);
        string[] seen = File.ReadAllLines(Path.Combine(fake.Home, "seen"));
        Assert.NotEmpty(seen);
        Assert.All(seen, s => Assert.Equal(palace, s));
    }

    private (RunPlan Plan, HostCircuit What) Amplifier()
    {
        string ws = Directory.Exists(Path.Combine(_root, "Harmonic Balance")) ? Path.Combine(_root, "Harmonic Balance") : Example("Harmonic Balance");
        return Bench(ws, Path.Combine(ws, "PowerAmplifier", "schematic", "PowerAmplifier.csch"));
    }

    /// <summary>A full disk here, or a copy that fails, loses no run: it stays on the host until it has been brought back.</summary>
    [RemoteFact]
    public void ResultsThatCouldNotBeCopied_AreKeptThere_AndCollected()
    {
        using var fake = new FakeHost();
        Install(fake);
        fake.Set("truncate", "100");
        var request = new RemoteRunRequest(fake.Host) { Work = RemoteWork.Circuit };
        var (plan, what) = Amplifier();
        var failed = HostCircuitRun.Execute(request, what, plan, null)!;
        Assert.Contains("kept on lab-box", failed.StatusMessage);
        Assert.False(request.NotRun);
        var record = Assert.Single(RemoteRunRecord.All());
        Assert.Equal(RemoteDebt.None, record.Debt);

        fake.Set("truncate", null);
        var collected = HostCircuitRun.Collect(new(fake.Host) { Work = RemoteWork.Circuit, Collect = record }, null);
        Assert.True(collected.Status == RunStatus.Success, collected.StatusMessage);
        Assert.Contains(collected.Notes, n => n.Contains("nothing is solved twice"));
        Assert.Empty(RemoteRunRecord.All());
        Assert.Empty(Directory.GetDirectories(Path.Combine(fake.Home, ".circuitrf", "runs")));
    }

    private static RunResult? Send(FakeHost fake, (RunPlan Plan, HostCircuit What) bench, Func<RemoteLacks, RemoteAnswer>? lacks = null, RunControl? control = null)
        => HostCircuitRun.Execute(new(fake.Host) { Work = RemoteWork.Circuit, Lacks = lacks }, bench.What, bench.Plan, control);

    /// <summary>Gates 4 and 5: what the design leaves at its default is dropped in silence; what it sets is asked about, once; what cannot be
    /// left out refuses the run. The version itself changes nothing but a note.</summary>
    [RemoteFact]
    [Trait("Category", "Benchmark")]
    public void AnOlderHost_IsJudgedByTheDesign_NotByItsVersion()
    {
        using var fake = new FakeHost();
        var asked = new List<string>();
        RemoteAnswer Ask(RemoteLacks l) { asked.Add(string.Join("; ", l.What)); return RemoteAnswer.Send; }

        Install(fake, "1.2.0", "sed 's/GuardHarmonic/Unheard/g'");            // at its default in this design
        var older = Send(fake, Amplifier(), Ask)!;
        Assert.True(older.Status == RunStatus.Success, older.StatusMessage);
        Assert.Empty(asked);
        Assert.Empty(older.Warnings);
        Assert.Single(older.Notes, n => n.Contains("1.2.0") && n.Contains("lab-box"));

        Install(fake, "1.3.0", "sed 's/MaxHarm/Unheard/g'");                  // set to something else
        Assert.Contains("--host-ignore-unknown", Send(fake, Amplifier())!.StatusMessage);
        Assert.Null(Send(fake, Amplifier(), _ => RemoteAnswer.RunHere));
        Assert.Empty(asked);
        var without = Send(fake, Amplifier(), Ask)!;
        Assert.Contains("MaxHarm", Assert.Single(asked));
        Assert.Contains(without.Warnings, w => w.Contains("MaxHarm"));
        Send(fake, Amplifier(), Ask);
        Assert.Single(asked);                                                 // the answer is remembered

        Install(fake, "1.4.0", "sed 's/P1Tone/Unheard/g'");
        int runs = fake.Log.Count(l => l.Contains("tar -xzf"));
        var lacking = Send(fake, Amplifier(), Ask)!;
        Assert.Equal(RunStatus.EngineError, lacking.Status);
        Assert.Contains("P1Tone", lacking.StatusMessage);
        Assert.Equal(runs, fake.Log.Count(l => l.Contains("tar -xzf")));      // nothing was sent
    }

    /// <summary>Gate 8: a compiled model with no build for the host is refused first; a build or a source beside it goes instead; a kit waits
    /// for the answer.</summary>
    [RemoteFact]
    [Trait("Category", "Benchmark")]
    public void CompiledModelsAndKits_GoOnlyWhenTheyCan()
    {
        string ws = Path.Combine(_root, "ws"), kit = Path.Combine(_root, "Kit One");
        Directory.CreateDirectory(Path.Combine(ws, "models")); Directory.CreateDirectory(kit);
        File.WriteAllText(Path.Combine(kit, "deck.lib"), ".include 'more.lib'\n"); File.WriteAllText(Path.Combine(kit, "more.lib"), "* more\n");
        File.WriteAllText(Path.Combine(ws, ".cws"), $$"""{"FormatVersion":2,"PdkRefs":[{"Path":"{{kit}}","Provider":"KitOne"}]}""");
        File.WriteAllText(Path.Combine(ws, "models", "fet.osdi"), "not for that computer");
        string cnl = $"VerilogA:M1 d g 0 File=\"models/fet.osdi\"\nSpiceModel:X1 a b File=\"{kit}/deck.lib\"\n", at = Path.Combine(ws, "netlist.cnl");
        RunInputs Of() => RunInputs.Of(at, cnl, [], "linux-x64");

        Assert.Contains("fet.osdi", Assert.Single(Of().Refusals));
        File.WriteAllText(Path.Combine(ws, "models", "fet.va"), "module fet(d,g,s); endmodule");
        var source = Of();
        Assert.Empty(source.Refusals);
        Assert.Contains("File=\"/top/models/fet.va\"", Text(source.Files("/top"), "netlist.cnl"));
        Directory.CreateDirectory(Path.Combine(ws, "models", "linux-x64"));
        File.WriteAllText(Path.Combine(ws, "models", "linux-x64", "fet.osdi"), "a build");
        Assert.Contains(Of().Files("/top"), f => f.Name == "models/linux-x64/fet.osdi");

        var named = Assert.Single(source.Kits);
        Assert.Equal(("KitOne", false), (named.Name, named.Whole));
        Assert.Contains("\"/top/kits/KitOne/deck.lib\"", Text(source.Files("/top"), "netlist.cnl"));
        Assert.Contains(source.Files("/top"), f => f.Name == "kits/KitOne/more.lib");
        source.KitIsThere(named, "/opt/kits/Kit One");
        Assert.DoesNotContain(source.Files("/top"), f => f.Name.StartsWith("kits/"));
        Assert.Contains("\"/opt/kits/Kit One/deck.lib\"", Text(source.Files("/top"), "netlist.cnl"));
        Assert.Equal($"in {kit}/deck.lib, line 3", source.Places("/top").Here("in /opt/kits/Kit One/deck.lib, line 3"));

        using var fake = new FakeHost();
        Install(fake);
        var bench = Amplifier();
        string own = Path.GetDirectoryName(bench.What.NetlistPath)!;
        File.WriteAllText(Path.Combine(own, ".cws"), File.ReadAllText(Path.Combine(ws, ".cws")));
        bench = (bench.Plan, bench.What with { NetlistText = bench.What.NetlistText + $"; \"{kit}/deck.lib\"\n" });
        var refused = Send(fake, bench)!;
        Assert.Contains("--send-kit \"KitOne\"", refused.StatusMessage);
        fake.Set("home/kits/Kit One/deck.lib", File.ReadAllText(Path.Combine(kit, "deck.lib"))); fake.Set("home/kits/Kit One/more.lib", "* more\n");
        fake.Set("home/.config/circuitrf/host.conf", "kits_folder = ~/kits\n");
        Assert.Equal(RunStatus.Success, Send(fake, bench)!.Status);           // the host has the same one
    }

    /// <summary>R-em3d146-19: the same command with <c>--host</c> prints the same, writes the same file where it was asked for, and ends with the same
    /// code; a host that lacks a setting is a refusal until the flag says otherwise.</summary>
    [RemoteFact]
    [Trait("Category", "Benchmark")]
    public void ACommandWithAHost_IsTheSameCommand()
    {
        using var fake = new FakeHost();
        Install(fake);
        string ws = Example("Harmonic Balance"), csch = Path.Combine(ws, "PowerAmplifier", "schematic", "PowerAmplifier.csch");
        var here = Cli("hb", csch, "--set", "Pin=3", "-o", Path.Combine(_root, "a", "hb.txt"));
        var there = Cli("hb", csch, "--set", "Pin=3", "-o", Path.Combine(_root, "b", "hb.txt"), "--host", "lab-box");
        Assert.True(there.Exit == 0, there.Err);
        Assert.Equal(here.Out.Replace(Path.Combine(_root, "a"), Path.Combine(_root, "b")), there.Out);
        Assert.Equal(File.ReadAllText(Path.Combine(_root, "a", "hb.txt")), File.ReadAllText(Path.Combine(_root, "b", "hb.txt")));
        Assert.Contains("lab-box", there.Err);

        string there2 = Cli("simulate", csch, "--json", "--result", "summary", "--host", "lab-box").Out;
        var json = System.Text.Json.Nodes.JsonNode.Parse(there2)!;
        Assert.Equal(Path.Combine(ws, "results", "PowerAmplifier.npy"), (string?)json["outputs"]![0]!["path"]);
        Assert.True(File.Exists(Path.Combine(ws, "results", "PowerAmplifier.npy")));
        Assert.DoesNotContain(fake.Root, there2);

        // A Monte Carlo: where -o says, in a folder that is not there yet, and with none beside the schematic.
        string yield = Path.Combine(Example("Yield"), "BandpassYield", "schematic", "BandpassYield.csch"), beside = Path.ChangeExtension(yield, ".yield.npy");
        string[] mc = ["yield", "mc", yield, "--trials", "12"];
        Assert.Equal(0, Cli([.. mc, "-o", Path.Combine(_root, "c", "mc.npy"), "--host", "local"]).Exit);
        Assert.Equal(0, Cli([.. mc, "-o", Path.Combine(_root, "d", "mc.npy"), "--host", "lab-box"]).Exit);
        Assert.Contains(beside, Cli([.. mc, "--host", "lab-box"]).Out);
        byte[] trials = File.ReadAllBytes(Path.Combine(_root, "c", "mc.npy"));
        Assert.Equal(trials, File.ReadAllBytes(Path.Combine(_root, "d", "mc.npy")));
        Assert.Equal(trials, File.ReadAllBytes(beside));

        Install(fake, "1.3.0", "sed 's/MaxHarm/Unheard/g'");
        Assert.Contains("--host-ignore-unknown", Cli("hb", csch, "--host", "lab-box").Err);
        Assert.Equal(0, Cli("hb", csch, "--host", "lab-box", "--host-ignore-unknown").Exit);
    }

    private (int Exit, string Out, string Err) Cli(params string[] args)
    {
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("dotnet", [typeof(CircuitRF.Cli.CliEntry).Assembly.Location.Replace(".Verbs.dll", ".dll"), .. args])
            { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var error = p.StandardError.ReadToEndAsync();
        string text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        o.WriteLine($"$ circuitrf {string.Join(' ', args)}\n{error.Result}");
        return (p.ExitCode, text, error.Result);
    }

    private static string Text(IReadOnlyList<RemoteFile> files, string name)
    {
        using var r = new StreamReader(files.Single(f => f.Name == name).Open());
        return r.ReadToEnd();
    }

    /// <summary>Gates 7 and 9: Stop leaves nothing there and publishes nothing; a connection cut in the middle changes nothing.</summary>
    [RemoteTheory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "Benchmark")]
    public void ARunThatIsCutOff_GoesOn_AndOneThatIsStopped_IsGone(bool windows)
    {
        using var fake = new FakeHost(windows: windows);
        Install(fake);
        string ws = Example("Pulsed Radar"), csch = Path.Combine(ws, "PulsedPA", "schematic", "PulsedPA.csch");
        var here = CircuitEvaluation.Execute(Bench(ws, csch).Plan);
        int cuts = 0;
        long last = 0;
        var first = Bench(ws, csch);
        var cut = Send(fake, first, control: new RunControl { MinReportIntervalMs = 0, Progress = new Each(p => { if (p.Completed > last && cuts < 3) { last = p.Completed; cuts++; fake.Cut(); } }) })!;
        Assert.True(cut.Status == RunStatus.Success, cut.StatusMessage);
        Assert.True(cuts > 1, $"{cuts} cuts");
        byte[] One(string at, RunResult r) => File.ReadAllBytes(ResultsWriter.WriteRun(Path.Combine(_root, at), "p", r.GroupedResults).Written.Single());
        Assert.Equal(One("a", here), One("b", cut));

        using var stop = new CancellationTokenSource();
        string[] before = Directory.GetFiles(ws, "*", SearchOption.AllDirectories);
        var stopped = Send(fake, Bench(ws, csch), control: new RunControl { Token = stop.Token, MinReportIntervalMs = 0, Progress = new Each(p => { if (p.Completed > 10) stop.Cancel(); }) })!;
        Assert.Equal(RunStatus.Cancelled, stopped.Status);
        Assert.True(FakeHost.Until(() => fake.Processes("circuitrf").Count == 0 && fake.Processes("serve").Count == 0), string.Join("\n", fake.Processes()));
        Assert.Empty(Directory.GetDirectories(Path.Combine(fake.Home, ".circuitrf", "runs")));
        Assert.Equal(before, Directory.GetFiles(ws, "*", SearchOption.AllDirectories));
    }

    /// <summary>Gate 9, with circuitRF closed: the run goes on, and is collected with the result it would have had; a design changed since is said.</summary>
    [RemoteTheory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Category", "Benchmark")]
    public void ARunLeftGoing_IsCollectedLater(bool windows)
    {
        using var fake = new FakeHost(windows: windows);
        Install(fake);
        string ws = Example("Pulsed Radar"), csch = Path.Combine(ws, "PulsedPA", "schematic", "PulsedPA.csch");
        var here = CircuitEvaluation.Execute(Bench(ws, csch).Plan);
        var (plan, what) = Bench(ws, csch);
        using var close = new CancellationTokenSource();
        var request = new RemoteRunRequest(fake.Host) { Work = RemoteWork.Circuit };
        var left = HostCircuitRun.Execute(request, what with { ResultsKey = "p" }, plan,
            new RunControl { Token = close.Token, MinReportIntervalMs = 0, Progress = new Each(p => { if (p.Completed > 5) { request.LeaveRunning(); close.Cancel(); } }) })!;
        Assert.True(left.Status == RunStatus.Cancelled, left.StatusMessage);
        var record = Assert.Single(RemoteRunRecord.All());
        Assert.Equal((csch, "p"), (record.DocumentPath, record.Options["results"]));

        File.WriteAllText(csch, File.ReadAllText(csch).Replace("\"Name\": \"Pin\"", "\"Name\": \"PinX\""));
        var later = HostCircuitRun.Collect(new(fake.Host) { Collect = record, Work = record.Work }, null);
        Assert.True(later.Status == RunStatus.Success, later.StatusMessage);
        byte[] One(string at, RunResult r) => File.ReadAllBytes(ResultsWriter.WriteRun(Path.Combine(_root, at), "p", r.GroupedResults).Written.Single());
        Assert.Equal(One("a", here), One("b", later));
        Assert.Empty(RemoteRunRecord.All());
        Assert.Empty(Directory.GetDirectories(Path.Combine(fake.Home, ".circuitrf", "runs")));
    }

    /// <summary>Gate 6: a host whose circuitRF answers wrongly, or whose result cannot be read here, is found by the one-resistor circuit, and once
    /// for each version; R-em3d146-3: a file nobody listed is sent when the run asks for it.</summary>
    [RemoteFact]
    [Trait("Category", "Benchmark")]
    public void AHostIsTriedBeforeItIsTrusted()
    {
        using var fake = new FakeHost();
        string app = Install(fake, "1.5.0");
        string good = File.ReadAllText(app);
        File.WriteAllText(app, good.Replace("case \"$*\" in ", "case \"$*\" in dc*trial.npy) echo no > \"$4\" ;; "));
        var (found, why) = HostApp.Check(new SshSession(fake.Host));
        Assert.Equal("1.5.0", found!.Version);
        Assert.Contains("cannot be read", why);
        Assert.Contains("cannot be read", Send(fake, Amplifier())!.StatusMessage);
        File.WriteAllText(app, good);
        Assert.Equal("", HostApp.Check(new SshSession(fake.Host)).Trouble ?? "");
        File.WriteAllText(app, good.Replace("case \"$*\" in ", "case \"$*\" in dc*trial.npy) exit 9 ;; "));
        Assert.Equal(RunStatus.Success, Send(fake, Amplifier())!.Status);

        string ws = Path.Combine(_root, "sp"), net = Path.Combine(ws, "bench.cnl");
        Directory.CreateDirectory(ws);
        File.WriteAllText(Path.Combine(ws, "part.s1p"), "# GHz S RI R 50\n1 0.1 0\n2 0.2 0\n");
        File.WriteAllText(net, "Port:T1 a 0 Num=1 Z=50 Ohm\nSnP:X1 a 0 File=\"part.s1p\"\nanalysis SP1 type=sparam start=1 GHz stop=2 GHz step=1 GHz\n");
        var sent = HostServe.Run(new(fake.Host) { Work = RemoteWork.Circuit },
            new HostCall(net, "bench", "circuit", rid => RunInputs.Of(Path.Combine(ws, "empty.cnl"), "", [], rid), []) { Verb = ["simulate", net, "-o", HostServe.Own + "/r.npy"] }, null, default);
        o.WriteLine(sent.Refusal + sent.Output + sent.Words);
        Assert.Contains(sent.Notes, n => n.Contains("bench.cnl"));
    }

    private sealed class Each(Action<RunProgress> then) : IProgress<RunProgress> { public void Report(RunProgress p) => then(p); }

    private sealed class Seen(List<RunProgress> into) : IProgress<RunProgress> { public void Report(RunProgress p) { lock (into) into.Add(p); } }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
