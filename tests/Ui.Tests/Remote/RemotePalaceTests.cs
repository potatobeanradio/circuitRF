using System.Text.RegularExpressions;
using CircuitRF.Design.Em3d;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Remote;
using CircuitRF.Engine;
using CircuitRF.Engine.Em3d;
using CircuitRF.Engine.Mom;
using CircuitRF.Ui.Tests.Em3d;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Remote;

/// <summary>brief-em3d-145 gates 1, 6, 7, 8 and 10 for Palace: the real solver, reached through the fake host.</summary>
[Collection("RemoteHost")]
public sealed class RemotePalaceTests(ITestOutputHelper output) : IDisposable
{
    private readonly FakeHost _host = Ready();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crf-remote-" + Guid.NewGuid().ToString("N")[..8]);

    private static FakeHost Ready()
    {
        string? palace = SolverDiscovery.For(SolverTool.Palace).Find(out _)?.Path;
        var host = new FakeHost();
        if (palace is not null) host.Profile("CIRCUITRF_PALACE", palace);
        return host;
    }

    public void Dispose()
    {
        _host.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Workspace(string name, bool fields = false)
    {
        string cem = PalaceBackendTests.SmallWorkspace(_root, name);
        if (fields)
        {
            var setup = EmSetupPersistence.LoadFromFile(cem);
            setup.Palace!.SaveFieldsGHz = [1];
            EmSetupPersistence.SaveToFile(cem, setup);
        }
        return cem;
    }

    private EmRunResult Run(string cem, RemoteRunRequest? remote, RunControl? control = null, CancellationToken ct = default)
    {
        var setup = EmSetupPersistence.LoadFromFile(cem);
        string cws = Path.Combine(Path.GetDirectoryName(cem)!, ".cws");
        var source = EmSetupResolver.Resolve(cem, setup.LayoutRef, cws, new TechnologyCache()).Source;
        return EmRunService.Run(setup, source, Path.Combine(Path.GetDirectoryName(cem)!, "results"), ct, control, maxCores: 2,
                                target: new EmRunTarget { SetupPath = cem, Remote = remote });
    }

    private void Said(EmRunResult r)
    {
        foreach (string n in (r.Notes ?? []).Concat(r.Warnings).Concat(r.Error is { } e ? [e] : [])) output.WriteLine(n);
    }

    /// <summary>A Touchstone without what names the run: its times, its stamp and where it ran.</summary>
    internal static string Numbers(string snp)
        => string.Join('\n', File.ReadLines(snp).Where(l => !l.StartsWith('!')));

    [PalaceFact]
    [Trait("Category", "Benchmark")]
    public void TheAnswerIsTheSame_ThroughCutsWhileSolvingAndWhileTheFieldsComeBack()
    {
        var here = Run(Workspace("here", fields: true), null);
        Said(here);
        Assert.Equal(EmRunStatus.Ok, here.Status);

        bool solving = false, fields = false;
        var stages = new List<string>();
        var control = new RunControl
        {
            MinReportIntervalMs = 0,
            Progress = new Immediate(p =>
            {
                if (stages.Count == 0 || stages[^1] != p.Stage) stages.Add(p.Stage);
                if (!solving && p.Stage.Contains("(Palace on lab-box)") && p.Stage.Contains("unknowns")) { solving = true; _host.Cut(); }
                if (!fields && p.Stage.StartsWith("copying the saved fields")) { fields = true; _ = Task.Run(() => _host.Cut()); }
            }),
        };
        string cem = Workspace("there", fields: true);
        var there = Run(cem, new RemoteRunRequest(_host.Host), control);
        output.WriteLine(string.Join('\n', stages));
        Said(there);
        Assert.Equal(EmRunStatus.Ok, there.Status);
        Assert.True(solving && fields);
        // Every stage says which computer it is on, in two words.
        Assert.Contains("Meshing (Gmsh) · this computer", stages);
        Assert.Contains(stages, s => s.StartsWith("Adaptive sweep", StringComparison.Ordinal) && s.EndsWith(" · lab-box"));
        Assert.All(stages.Where(s => s.Length > 0), s => Assert.True(s.Contains("lab-box") || s.EndsWith("this computer"), s));
        Assert.Contains(there.Notes!, n => n.Contains("Connected to lab-box again"));
        Assert.Equal(Numbers(here.SnpPath!), Numbers(there.SnpPath!));
        string[] Fields(EmRunResult r) => [.. Directory.EnumerateFiles(Path.Combine(Path.GetDirectoryName(r.SnpPath!)!, "ms.palace", "postpro", "paraview"), "*", SearchOption.AllDirectories)
            .Select(f => Path.GetFileName(f) + " " + new FileInfo(f).Length).Order()];
        Assert.Equal(Fields(here), Fields(there));
        Assert.Contains("! circuitRF-EM solved on: lab-box", File.ReadAllText(there.SnpPath!));
        Assert.Equal("lab-box", EmResultRecord.Load(there.RecordPath!).Record?.Solver.Host);
        // Nothing of the run is left, there or here.
        Assert.Empty(Directory.GetDirectories(Path.Combine(_host.Home, ".circuitrf", "runs")));
        Assert.Empty(RemoteRunRecord.All());
    }

    /// <summary>With a Gmsh on the host the mesh is made there, none is sent, and Palace starts on it; it can be had while the solve goes on. Stopped there:
    /// the solve is not what is asked.</summary>
    [PalaceFact]
    public void AHostWithGmsh_MakesTheMeshItSolves()
    {
        string? gmsh = SolverDiscovery.Gmsh.Find(out _)?.Path;
        if (gmsh is null) return;
        _host.Profile("CIRCUITRF_GMSH", gmsh);
        using var enough = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var stages = new List<string>();
        string[] meshes = [];
        HostMeshFound? found = null;
        string? why = "not asked";
        int here = -1;
        bool told = false;
        var run = Run(Workspace("there"), new RemoteRunRequest(_host.Host), new RunControl
        {
            Token = enough.Token, MinReportIntervalMs = 0, MeshMadeElsewhere = () => told = true,
            Progress = new Immediate(p =>
            {
                if (stages.Count == 0 || stages[^1] != p.Stage) stages.Add(p.Stage);
                if (!p.Stage.Contains("unknowns") || enough.IsCancellationRequested) return;
                meshes = Directory.GetFiles(_host.Home, "*.msh", SearchOption.AllDirectories);
                here = Directory.GetFiles(_root, "*.msh", SearchOption.AllDirectories).Length;
                var record = Assert.Single(RemoteRunRecord.All());
                found = HostMesh.Look(record, out _);
                if (found is not null) why = HostMesh.Bring(record, found, null, default);
                enough.Cancel();
            }),
        }, enough.Token);
        Said(run);
        output.WriteLine(string.Join('\n', stages));
        Assert.Equal("model.msh", Path.GetFileName(Assert.Single(meshes)));
        Assert.Contains(stages, s => s.StartsWith("Meshing", StringComparison.Ordinal) && s.EndsWith(" · lab-box"));
        Assert.DoesNotContain(stages, s => s.StartsWith("Meshing", StringComparison.Ordinal) && s.EndsWith("this computer"));
        Assert.Equal(0, here);
        Assert.True(told);
        Assert.Null(why);
        Assert.Equal(found!.Length, new FileInfo(found.Path).Length);
        Assert.True(MshReader.Read(found.Path).TetCount > 0);
        Assert.Equal(found.RunDirectory, Path.Combine(_root, "there", "results", "ms.palace"));
    }

    [PalaceFact]
    [Trait("Category", "Benchmark")]
    public void FieldsCutShort_LeaveNoPartialFolder_AndTheResultsStand()
    {
        var control = new RunControl
        {
            MinReportIntervalMs = 0,
            Progress = new Immediate(p => { if (p.Stage.StartsWith("copying the saved fields")) _host.Set("truncate", "40000"); }),
        };
        var run = Run(Workspace("there", fields: true), new RemoteRunRequest(_host.Host), control);
        Said(run);
        Assert.Equal(EmRunStatus.Ok, run.Status);
        Assert.Contains(run.Warnings!, w => w.Contains("The saved fields could not be copied from lab-box"));
        Assert.True(File.Exists(run.SnpPath));
        Assert.False(Directory.Exists(Path.Combine(Path.GetDirectoryName(run.SnpPath!)!, "ms.palace", "postpro", "paraview")));
    }

    [PalaceFact]
    [Trait("Category", "Benchmark")]
    public void CircuitRfClosedMidSolve_TheRunIsCollectedAsItWasSent()
    {
        var reference = Run(Workspace("reference"), null);
        string cem = Workspace("left");
        using var close = new CancellationTokenSource();
        var request = new RemoteRunRequest(_host.Host);
        var control = new RunControl
        {
            Token = close.Token, MinReportIntervalMs = 0,
            Progress = new Immediate(p => { if (p.Stage.Contains("unknowns") && !close.IsCancellationRequested) { request.LeaveRunning(); close.Cancel(); } }),
        };
        Assert.Equal(EmRunStatus.Cancelled, Run(cem, request, control).Status);
        var record = Assert.Single(RemoteRunRecord.All());
        Assert.Equal(RemoteDebt.None, record.Debt);

        // The design goes on being edited meanwhile: its layout is now another one.
        string clay = Path.Combine(Path.GetDirectoryName(cem)!, "ms", "layout", "ms.clay");
        var view = LayoutPersistence.LoadFromFile(clay);
        var strip = view.Shapes.OfType<RectShape>().First();
        view.Shapes.Add(new RectShape { Layer = strip.Layer, X1 = strip.X1, Y1 = strip.Y2 + 500_000, X2 = strip.X1 + 500_000, Y2 = strip.Y2 + 1_000_000 });
        LayoutPersistence.SaveToFile(clay, view);

        var collected = Em3dCollect.Run(record, new RunControl());
        Said(collected);
        Assert.Equal(EmRunStatus.Ok, collected.Status);
        Assert.Contains(collected.Notes!, n => n.Contains("nothing is solved twice"));
        Assert.Equal(Numbers(reference.SnpPath!), Numbers(collected.SnpPath!));
        Assert.Equal(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(cem)!, "results")), Path.GetDirectoryName(Path.GetFullPath(collected.SnpPath!)));
        Assert.Empty(RemoteRunRecord.All());

        // Taken up once, it is gone: the same record again says so and solves nothing.
        Assert.Equal(EmRunStatus.Refused, Em3dCollect.Run(record, new RunControl()).Status);
    }

    [PalaceFact]
    public void AJobTooBigForTheHost_IsRefusedAndNothingIsStaged()
    {
        _host.Memory(2.1, 2.1);     // two of it are always left for the person there
        var r = Run(Workspace("big"), new RemoteRunRequest(_host.Host));
        Said(r);
        Assert.Equal(EmRunStatus.Refused, r.Status);
        Assert.Contains("lab-box's", r.Error);
        Assert.DoesNotContain("--force", r.Error);
        Assert.False(Directory.Exists(Path.Combine(_host.Home, ".circuitrf", "runs")) && Directory.GetDirectories(Path.Combine(_host.Home, ".circuitrf", "runs")).Length > 0);
        Assert.Empty(RemoteRunRecord.All());
    }

    /// <summary>Gate 4's refusals that are the host's and not the connection's. Each ends the run before the mesh.</summary>
    [RemoteFact]
    public void AHostThatCannotSolve_IsRefusedBeforeMeshing()
    {
        string cem = Workspace("cannot");
        _host.Set("env", "SHELL=/bin/bash; export SHELL\n");        // no Palace named there
        string Refusal()
        {
            var r = Run(cem, new RemoteRunRequest(_host.Host));
            Said(r);
            Assert.Equal(EmRunStatus.Refused, r.Status);
            Assert.Empty(Directory.GetFiles(_root, "*.msh", SearchOption.AllDirectories));
            return r.Error!;
        }
        Assert.Contains("Palace was not found on lab-box", Refusal());
        _host.Profile("CIRCUITRF_PALACE", _host.WriteProgram("opt/palace", "#!/bin/sh\necho 'Palace version: 1234abc'\necho 'Schema version: 1-7-0'\n"));
        string old = Refusal();
        Assert.Contains("1234abc", old);
        Assert.Contains("profile on lab-box", old);
        Assert.DoesNotContain("Settings ▸ Solvers", old);
        _host.Set("etc/host.conf", "work_folder = /dev/null/runs\n");
        Assert.Contains("/dev/null/runs", Refusal());
    }

    /// <summary>The EM panel with a host chosen: a solver missing here is not greyed, Cores is off, and a planar setup notices nothing.</summary>
    [RemoteFact]
    public void TheEmPanel_WithAHost_OffersWhatIsNotHere()
    {
        var palace = Em3dSolvers.Get(Em3dSolverId.Palace);
        var setup = new EmSetup { Name = "p", LayoutRef = "a.clay", AnalysisKind = EmAnalysisKind.Planar, Solver3D = Em3dSolverChoice.One(Em3dSolverId.Palace) };
        var planar = new EmSetup { Name = "q", LayoutRef = "a.clay", AnalysisKind = EmAnalysisKind.Planar };
        var none = new Dictionary<Em3dSolverId, bool> { [Em3dSolverId.Palace] = false };
        CircuitRF.Ui.Layout.Em.EmSetupEditorViewModel Panel(EmSetup s)
        {
            var vm = new CircuitRF.Ui.Layout.Em.EmSetupEditorViewModel(Path.Combine(_root, s.Name + ".cem"), s);
            vm.UpdateSolverAvailability(none);
            return vm;
        }
        var (three, flat) = (Panel(setup), Panel(planar));
        Assert.NotNull(three.SolverUnavailable(palace));
        Assert.True(three.CoresApply);
        RemoteSettings.Update(s => { s.Add(_host.Host); s.Choose(RemoteWork.Em3d, _host.Host); });
        Assert.Null(three.SolverUnavailable(palace));
        Assert.False(three.CoresApply);
        Assert.Contains("lab-box", three.SolveCoresNote);
        Assert.True(flat.CoresApply);
    }

    internal sealed class Immediate(Action<RunProgress> on) : IProgress<RunProgress> { public void Report(RunProgress p) => on(p); }
}
