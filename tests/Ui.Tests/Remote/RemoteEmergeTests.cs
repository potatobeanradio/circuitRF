using CircuitRF.Design.Em3d;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Remote;
using CircuitRF.Engine;
using CircuitRF.Engine.Em3d;
using CircuitRF.Ui.Tests.Em3d;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Remote;

/// <summary>brief-em3d-145 gates 1, 6, 8 and 10 for EMerge: the real solver, reached through the fake host. It meshes there and waits
/// for the memory check's answer, which is given here.</summary>
[Collection("RemoteHost")]
public sealed class RemoteEmergeTests(ITestOutputHelper output) : IDisposable
{
    private readonly FakeHost _host = Ready();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crf-remote-" + Guid.NewGuid().ToString("N")[..8]);

    private static FakeHost Ready()
    {
        string? emerge = SolverDiscovery.Emerge.Find(out _)?.Path;
        var host = new FakeHost();
        if (emerge is not null) host.Profile("CIRCUITRF_EMERGE", emerge);
        return host;
    }

    public void Dispose()
    {
        _host.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private EmRunResult Run(string name, RemoteRunRequest? remote, RunControl? control = null)
    {
        string cem = PalaceBackendTests.SmallWorkspace(_root, name);
        var setup = EmSetupPersistence.LoadFromFile(cem);
        setup.Solver3D = Em3dSolverId.Emerge;
        setup.Emerge = new CemEmerge { Quality = PalaceQuality.Draft, SaveFieldsGHz = [1] };
        EmSetupPersistence.SaveToFile(cem, setup);
        var source = EmSetupResolver.Resolve(cem, setup.LayoutRef, Path.Combine(Path.GetDirectoryName(cem)!, ".cws"), new TechnologyCache()).Source;
        var r = EmRunService.Run(setup, source, Path.Combine(Path.GetDirectoryName(cem)!, "results"), control?.Token ?? default, control, maxCores: 2,
                                 target: new EmRunTarget { SetupPath = cem, Remote = remote });
        Said(r);
        return r;
    }

    /// <summary>EMerge leaves its mesh where the 3D view looks for it: the elements it counted, in the units a Gmsh mesh is drawn in.</summary>
    [EmergeFact]
    public void TheMeshIsAFile_TheViewCanDraw()
    {
        string? made = null;
        var run = Run("mesh", null, new RunControl { MeshOnly = true, MeshMade = f => made = f });
        Assert.Equal(EmRunStatus.Ok, run.Status);
        string file = Path.Combine(run.MeshOnly!.RunDirectory, GmshGeoWriter.MeshFile);
        var mesh = MshReader.Read(file);
        Assert.Equal(run.MeshOnly.Elements, mesh.TetCount);
        Assert.True(mesh.TriangleCount > 0);
        Assert.InRange(mesh.Nodes.Max(), 1000, 100_000);        // a board of millimetres, in micrometres
        Assert.Equal(file, made);
    }

    private void Said(EmRunResult r)
    {
        output.WriteLine($"── {r.Status}");
        foreach (string n in (r.Notes ?? []).Concat(r.Warnings).Concat(r.Error is { } e ? [e] : [])) output.WriteLine(n);
    }

    private static string[] Fields(EmRunResult r)
        => [.. Directory.EnumerateFiles(Directory.GetDirectories(Path.GetDirectoryName(r.SnpPath!)!, "*.emerge").Single() + "/postpro", "*", SearchOption.AllDirectories)
                        .Select(f => Path.GetFileName(f) + " " + new FileInfo(f).Length).Order()];

    [EmergeFact]
    [Trait("Category", "Benchmark")]
    public void TheAnswerIsTheSame_ThroughACut_AndARunLeftBeforeItsMemoryWasJudgedIsJudgedWhenItIsCollected()
    {
        var here = Run("here", null);
        Assert.Equal(EmRunStatus.Ok, here.Status);

        bool cut = false;
        var stages = new List<string>();
        var there = Run("there", new RemoteRunRequest(_host.Host), new RunControl
        {
            MinReportIntervalMs = 0,
            Progress = new RemotePalaceTests.Immediate(p =>
            {
                if (stages.Count == 0 || stages[^1] != p.Stage) stages.Add(p.Stage);
                if (!cut && p.Stage.EndsWith(" · lab-box") && p.Stage.Contains("assembling")) { cut = true; _host.Cut(); }
            }),
        });
        output.WriteLine(string.Join('\n', stages));
        Assert.Equal(EmRunStatus.Ok, there.Status);
        Assert.True(cut);
        Assert.Equal(RemotePalaceTests.Numbers(here.SnpPath!), RemotePalaceTests.Numbers(there.SnpPath!));
        Assert.Equal(Fields(here), Fields(there));
        Assert.Contains("! circuitRF-EM solved on: lab-box", File.ReadAllText(there.SnpPath!));
        Assert.Empty(Directory.GetDirectories(Path.Combine(_host.Home, ".circuitrf", "runs")));

        using var close = new CancellationTokenSource();
        var request = new RemoteRunRequest(_host.Host);
        Assert.Equal(EmRunStatus.Cancelled, Run("left", request, new RunControl
        {
            Token = close.Token, MinReportIntervalMs = 0,
            Progress = new RemotePalaceTests.Immediate(p => { if (p.Stage.Contains("Meshing") && !close.IsCancellationRequested) { request.LeaveRunning(); close.Cancel(); } }),
        }).Status);
        var record = Assert.Single(RemoteRunRecord.All());
        Assert.Equal("0", record.Options["asked"]);
        var collected = Em3dCollect.Run(record, new RunControl());
        Said(collected);
        Assert.Equal(EmRunStatus.Ok, collected.Status);
        Assert.Equal(RemotePalaceTests.Numbers(here.SnpPath!), RemotePalaceTests.Numbers(collected.SnpPath!));
    }

    [EmergeFact]
    [Trait("Category", "Benchmark")]
    public void AMeshPastTheHostsLimit_IsRefusedByTheHostsFigure_AndNothingGoesOnThere()
    {
        _host.Memory(2.1, 2.1);     // two of it are always left for the person there
        var run = Run("big", new RemoteRunRequest(_host.Host));
        Assert.Equal(EmRunStatus.Refused, run.Status);
        Assert.Contains("lab-box's", run.Error);
        Assert.Contains("cannot run there", run.Error);
        Assert.True(FakeHost.Until(() => _host.Processes("circuitrf_emerge.py").Count == 0));
    }
}
