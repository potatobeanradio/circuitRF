using System.Globalization;
using CircuitRF.Design.Em3d;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Remote;
using CircuitRF.Engine;
using CircuitRF.Ui.Tests.Em3d;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Remote;

/// <summary>brief-em3d-145 gates 1, 6, 8, 10 and 15 for openEMS: the real solver, reached through the fake host. Its probes are watched
/// from here, and the host goes from one port to the next by itself.</summary>
[Collection("RemoteHost")]
public sealed class RemoteOpenEmsTests(ITestOutputHelper output) : IDisposable
{
    private readonly FakeHost _host = Ready();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crf-remote-" + Guid.NewGuid().ToString("N")[..8]);

    private static FakeHost Ready()
    {
        string? openEms = SolverDiscovery.For(SolverTool.OpenEms).Find(out _)?.Path;
        var host = new FakeHost();
        if (openEms is not null) host.Profile("CIRCUITRF_OPENEMS", openEms);
        return host;
    }

    public void Dispose()
    {
        _host.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private EmRunResult Run(string name, RemoteRunRequest? remote, RunControl? control = null, long? maxSteps = null)
    {
        string cem = PalaceBackendTests.SmallWorkspace(_root, name);
        var setup = EmSetupPersistence.LoadFromFile(cem);
        setup.Solver3D = Em3dSolverId.OpenEms;
        setup.OpenEms = new CemOpenEms { SaveFieldsGHz = [1], MaxTimeSteps = maxSteps };
        EmSetupPersistence.SaveToFile(cem, setup);
        var source = EmSetupResolver.Resolve(cem, setup.LayoutRef, Path.Combine(Path.GetDirectoryName(cem)!, ".cws"), new TechnologyCache()).Source;
        var r = EmRunService.Run(setup, source, Path.Combine(Path.GetDirectoryName(cem)!, "results"), control?.Token ?? default, control, maxCores: 4,
                                 target: new EmRunTarget { SetupPath = cem, Remote = remote });
        Said(r);
        return r;
    }

    private void Said(EmRunResult r)
    {
        output.WriteLine($"── {r.Status}");
        foreach (string n in (r.Notes ?? []).Concat(r.Warnings).Concat(r.Error is { } e ? [e] : [])) output.WriteLine(n);
    }

    private static string RunDir(EmRunResult r) => Directory.GetDirectories(Path.GetDirectoryName(r.SnpPath!)!, "*.openems").Single();

    private static string[] Fields(EmRunResult r)
        => [.. Directory.EnumerateFiles(RunDir(r), "*field*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(RunDir(r), f)).Order()];

    private static double[] Numbers(EmRunResult r)
        => [.. File.ReadLines(r.SnpPath!).Where(l => !l.StartsWith('!') && !l.StartsWith('#'))
                   .SelectMany(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Select(t => double.Parse(t, CultureInfo.InvariantCulture))];

    [OpenEmsFact]
    [Trait("Category", "Benchmark")]
    public void EachPortStopsOnItsDecay_ThroughACut_AndTheAnswerIsTheSame()
    {
        var here = Run("here", null);
        Assert.Equal(EmRunStatus.Ok, here.Status);

        // The host's openEMS never reaches its own energy criterion, so only the decay seen from here can end a port.
        string real = SolverDiscovery.For(SolverTool.OpenEms).Find(out _)!.Path;
        _host.Profile("CIRCUITRF_OPENEMS", _host.WriteProgram("bin/openEMS",
            $"#!/bin/sh\nif [ -f model.xml ]; then sed 's/endCriteria=\"[^\"]*\"/endCriteria=\"1e-30\"/' model.xml > m && rm model.xml && mv m model.xml; fi\nexec '{real}' \"$@\"\n"));
        bool cut = false;
        var there = Run("there", new RemoteRunRequest(_host.Host), new RunControl
        {
            MinReportIntervalMs = 0,
            Progress = new RemotePalaceTests.Immediate(p => { if (!cut && p.Stage.Contains("port 1 of 2 · lab-box") && p.StageCompleted > 0) { cut = true; _host.Cut(); } }),
        });
        Assert.Equal(EmRunStatus.Ok, there.Status);
        Assert.True(cut);
        foreach (string port in new[] { "p1", "p2" })
            Assert.Contains("Found file \"ABORT\"", File.ReadAllText(Path.Combine(RunDir(there), port, OpenEmsRun.LogFile)));
        double[] a = Numbers(here), b = Numbers(there);
        Assert.Equal(a.Length, b.Length);
        // Both criteria are 50 dB down, and each is looked at from time to time, so the two runs stop some steps apart.
        for (int i = 0; i < a.Length; i++) Assert.InRange(b[i], a[i] - 5e-3, a[i] + 5e-3);
        Assert.NotEmpty(Fields(here));
        Assert.Equal(Fields(here), Fields(there));
        Assert.Contains("! circuitRF-EM solved on: lab-box", File.ReadAllText(there.SnpPath!));
        Assert.Empty(Directory.GetDirectories(Path.Combine(_host.Home, ".circuitrf", "runs")));
    }

    [OpenEmsFact]
    [Trait("Category", "Benchmark")]
    public void LeftDuringItsFirstPort_EveryPortIsDoneThere_AndIsCollected()
    {
        using var close = new CancellationTokenSource();
        var request = new RemoteRunRequest(_host.Host);
        Assert.Equal(EmRunStatus.Cancelled, Run("left", request, new RunControl
        {
            Token = close.Token, MinReportIntervalMs = 0,
            Progress = new RemotePalaceTests.Immediate(p => { if (p.Stage.Contains("port 1 of 2 · lab-box") && p.StageCompleted > 0 && !close.IsCancellationRequested) { request.LeaveRunning(); close.Cancel(); } }),
        }, maxSteps: 20_000).Status);
        string job = Assert.Single(Directory.GetDirectories(Path.Combine(_host.Home, ".circuitrf", "runs")));
        Assert.True(FakeHost.Until(() => Directory.GetFiles(Path.Combine(job, "steps"), "exit", SearchOption.AllDirectories).Length == 2, 90));
        int steps = Directory.GetDirectories(Path.Combine(job, "steps")).Length;

        var collected = Em3dCollect.Run(Assert.Single(RemoteRunRecord.All()), new RunControl());
        Said(collected);
        Assert.Equal(EmRunStatus.Ok, collected.Status);
        Assert.Equal(2, steps);
        Assert.Contains(collected.Notes!, n => n.Contains("nothing is solved twice"));
    }

    [OpenEmsFact]
    [Trait("Category", "Benchmark")]
    public void AFileChangedOnTheHost_IsRefusedThereBeforeOpenEmsIsStarted()
    {
        // openEMS itself would read what it can and exit 0.
        _host.Set("bin/sha256sum", "#!/bin/sh\necho 'model.xml: FAILED'\nexit 1\n");
        FakeHost.MakeExecutable(Path.Combine(_host.Root, "bin", "sha256sum"));
        var run = Run("damaged", new RemoteRunRequest(_host.Host));
        Assert.Equal(EmRunStatus.Refused, run.Status);
        Assert.Contains("did not arrive on lab-box as circuitRF wrote it (model.xml: FAILED)", run.Error);
    }
}
