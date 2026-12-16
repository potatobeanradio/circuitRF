using System.Reflection;
using CircuitRF.Design.Em3d;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Remote;
using CircuitRF.Design.Thermal;
using CircuitRF.Design.ThreeD;
using CircuitRF.Design.Workspace;
using CircuitRF.Engine;
using CircuitRF.Engine.Em3d;
using CircuitRF.Ui.Layout.Em;
using CircuitRF.Ui.Messages;
using CircuitRF.Ui.Tests.Viewer3D;
using CircuitRF.Ui.ThreeD;
using CircuitRF.Ui.ViewModels;
using CircuitRF.Ui.ViewModels.Dock;
using Dock.Model.Core;
using Xunit;

namespace CircuitRF.Ui.Tests.Remote;

[Collection("RemoteHost")]
public sealed class HostMeshButtonsTests : IDisposable
{
    private readonly FakeHost _host = new();
    private readonly string _root = Directory.CreateTempSubdirectory("crf-meshbtn-").FullName;

    public void Dispose() { _host.Dispose(); Directory.Delete(_root, recursive: true); }

    /// <summary>A run by the host's own circuitRF: its mesh is offered once it is whole, not while it is being written; Retrieve Mesh puts it
    /// where the 3D view reads it, and the button is Plot Mesh from then on.</summary>
    [RemoteFact]
    public async Task AWholeMeshIsOffered_Retrieved_AndThenPlotted()
    {
        var setup = new EmSetup { Name = "chip", Solver3D = Em3dSolverId.Palace };
        string folder = Path.Combine(_host.Home, "work", "abcd1234");
        var record = new RemoteRunRecord("abcd1234", _host.Host, RemoteWork.Em3d, "chip", DateTimeOffset.Now)
        {
            Folder = folder, ResultsRoot = Path.Combine(_root, "results"), SetupText = EmSetupPersistence.Serialize(setup),
        };
        record.Write();
        string here = Assert.Single(HostMesh.RunDirectories(record)), there = Path.Combine(folder, "files", "in", "ws", "results", Path.GetFileName(here));
        Directory.CreateDirectory(there);
        File.WriteAllText(Path.Combine(there, "model.msh"), "half a me");

        int plotted = 0;
        var said = new Said();
        var buttons = new RunMeshButtons("lab-box", () => record, () => said, () => { plotted++; return Task.CompletedTask; }, a => a());
        await buttons.LookAsync();
        Assert.False(buttons.Mesh.IsEnabled);

        File.WriteAllText(Path.Combine(there, "model.msh"), "half a mesh, and the rest");
        File.WriteAllText(Path.Combine(there, PalaceRun.MeshHashFile), "x\n");
        await buttons.Status!.Invoke();
        Assert.Contains("Its mesh is ready", Assert.Single(said.Lines));
        Assert.Equal((RunMeshButtons.Retrieve, true), (buttons.Mesh.Label, buttons.Mesh.IsEnabled));

        var copying = buttons.Mesh.Invoke();
        buttons.There();                                    // the host's answer to an earlier question, arriving meanwhile
        Assert.False(buttons.Mesh.IsEnabled);
        await copying;
        Assert.Equal("half a mesh, and the rest", File.ReadAllText(Path.Combine(here, "model.msh")));
        Assert.Equal((RunMeshButtons.Plot, true), (buttons.Mesh.Label, buttons.Mesh.IsEnabled));
        Assert.Equal(0, plotted);
        await buttons.Mesh.Invoke();
        Assert.Equal(1, plotted);
    }

    /// <summary>A 3D view's run answered with "Run Here" starts again on this computer, and its mesh still opens in that 3D view: the second run's
    /// button had lost it and opened the .c3d as though it were a .cem.</summary>
    [RemoteFact]
    public async Task ARunStartedAgainHere_KeepsTheViewItsMeshOpensIn()
    {
        List<bool> sent = [];
        var rows = new Rows();
        Func<Task> plot = () => Task.CompletedTask;
        using (RunsGoTo(_host.Host, RemoteWork.Em3d))
        {
            var setup = new EmSetup { Name = "chip", Solver3D = Em3dSolverId.Palace };
            var shell = new WorkspaceViewModel { CurrentWorkspacePath = Path.Combine(_root, ".cws"), MessagesOverride = rows };
            Func<EmSetup, RunControl, string, EmRunPlace, EmRunResult> run = (_, _, _, place) =>
            {
                sent.Add(place.Remote is not null);
                if (place.Remote is { } remote) remote.RunHere = true;
                return new EmRunResult(EmRunStatus.Refused, null, null, null, null, null, "no", []);
            };
            var start = typeof(WorkspaceViewModel).GetMethods(Any).Single(m => m.Name == "RunEmSetupAsync" && m.GetParameters().Length > 1);
            await (Task<bool>)start.Invoke(shell, [new EmSetupEditorViewModel(Path.Combine(_root, "chip.c3d"), setup, embedded: true), setup, run, false, null, null, false, plot, null])!;
        }

        Assert.Equal([true, false], sent);
        Assert.Equal(2, rows.Buttons.Count);
        Assert.All(rows.Buttons, b => Assert.Same(plot, typeof(RunMeshButtons).GetField("_plot", Any)!.GetValue(b[^1].Invoke.Target)));
    }

    /// <summary>A 3D view's run that its host did not make, run from the "Run Here" button of its message: the view has the results without being
    /// asked. And Plot Mesh shows the setup that was run, whichever is the active one by then. A small thermal setup, on real Gmsh.</summary>
    [CircuitRF.Ui.Tests.Em3d.GmshFact]
    public async Task RunHere_GivesTheViewItsResults_AndPlotMeshShowsTheSetupThatRan()
    {
        const long um = 1000;
        string cws = Path.Combine(_root, ".cws"), path = Path.Combine(_root, "Cell", "3d", "Cell.c3d");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        TechPersistence.SaveToFile(Path.Combine(_root, "tech.ctech"), new Technology { Name = "tech", Materials = [new TechMaterial { Name = "Copper", Sigma20 = 5.8e7, ThermalK = 400 }] });
        WorkspacePersistence.SaveToFile(cws, new CwsFile { DefaultTechRef = "tech.ctech" });
        System.Text.Json.JsonElement Setup(string name) => EmSetupPersistence.ToEmbedded(new EmSetup
        {
            Name = name, Problem3D = Em3dProblemType.Thermal,
            Thermal = new CemThermal { Boundaries = [new CemThermalBoundary { Face = "block/zmin", Kind = ThermalBoundaryKind.FixedT, TempC = "25" }] },
        });
        C3dPersistence.SaveToFile(path, new C3dDocument
        {
            Objects = [new C3dBox { Name = "block", Material = "Copper", Min = new C3dPoint3(0, 0, 0), Size = new C3dPoint3(1000 * um, 1000 * um, 200 * um) }],
            HeatSources = [new C3dHeatSource { Name = "fingers", Power = "1", Sheet = new C3dHeatSheet
                { Plane = C3dPlane.XY, Offset = 200 * um, Rect = new() { Min = new C3dPoint2(450 * um, 450 * um), Size = new C3dPoint2(100 * um, 100 * um) } } }],
            Setups = [Setup("Steady"), Setup("Other")],
        });

        var rows = new Rows();
        var shell = new WorkspaceViewModel { CurrentWorkspacePath = cws, MessagesOverride = rows };
        var c3d = new C3dEditorViewModel(path, C3dPersistence.LoadFromFile(path), () => new RecordingBackend(), () => cws, a => a())
        {
            ResultsRootProvider = () => Path.Combine(_root, "results"),
        };
        using var _ = c3d;
        c3d.RestoreActiveSetup("Steady");
        ((Dictionary<string, IDockable>)typeof(WorkspaceViewModel).GetField("_openDocsByPath", Any)!.GetValue(shell)!)[C3dEditorDocument.KeyFor(path)] = new C3dEditorDocument(c3d);

        Environment.SetEnvironmentVariable(SshProgram.Variable, Path.Combine(_root, "no-ssh"));       // the host cannot be reached
        using (RunsGoTo(_host.Host, RemoteWork.Thermal)) await shell.RunC3dSetupAsync(c3d, null);
        Assert.False(c3d.Viewer.FieldsAvailable);
        await Assert.Single(rows.Actions, a => a.Label == "Run Here").Act();
        Assert.True(c3d.Viewer.FieldsAvailable);

        c3d.SetActiveSetup("Other");
        Assert.False(c3d.Viewer.MeshAvailable);
        await ((Func<Task>)typeof(RunMeshButtons).GetField("_plot", Any)!.GetValue(rows.Buttons[^1][^1].Invoke.Target)!)();
        Assert.Equal("Steady", c3d.ActiveSetupName);
        Assert.True(c3d.Viewer.ShowMesh);
    }

    private const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    /// <summary>The window's choice of host for a kind of run, until it is disposed.</summary>
    private static IDisposable RunsGoTo(RemoteHost host, RemoteWork work)
    {
        var chosen = typeof(EmRunHost).GetField("_settings", Any)!;
        var read = typeof(EmRunHost).GetField("_read", Any)!;
        var (was, wasRead) = (chosen.GetValue(null), read.GetValue(null));
        chosen.SetValue(null, new RemoteSettings { Hosts = [host], RunOn = { [work] = host.Destination } });
        read.SetValue(null, true);
        return new Undo(() => { chosen.SetValue(null, was); read.SetValue(null, wasRead); });
    }

    private sealed class Undo(Action undo) : IDisposable { public void Dispose() => undo(); }

    /// <summary>A mesh an earlier run left is not this run's, unless this run is that one, taken up again; one that came since is.</summary>
    [Fact]
    public void AnEarlierRunsMesh_IsNotThisRuns()
    {
        var setup = new EmSetup { Name = "chip", Solver3D = Em3dSolverId.Palace };
        string mesh = Path.Combine(Assert.Single(HostMesh.RunDirectories(setup, _root)), GmshGeoWriter.MeshFile);
        Directory.CreateDirectory(Path.GetDirectoryName(mesh)!);
        File.WriteAllText(mesh, "earlier");
        var before = WorkspaceViewModel.MeshFiles(setup, _root);
        Assert.False(WorkspaceViewModel.LeftAMesh(setup, _root, before, null));
        Assert.True(WorkspaceViewModel.LeftAMesh(setup, _root, before, DateTime.UtcNow.AddHours(-1)));
        File.WriteAllText(mesh, "this run's");
        Assert.True(WorkspaceViewModel.LeftAMesh(setup, _root, before, null));
    }

    /// <summary>Keeps the buttons and the actions each run's row was given.</summary>
    private sealed class Rows : IMessageSink, IProgressMessage
    {
        public List<IReadOnlyList<MessageButton>> Buttons { get; } = [];
        public List<(string Label, Func<Task> Act)> Actions { get; } = [];
        public void Post(MessageLevel level, string text, string? filePath = null) { }
        public void PostAction(MessageLevel level, string text, string actionLabel, Func<Task> action, string? filePath = null) => Actions.Add((actionLabel, action));
        public void Clear() { }
        public IProgressMessage BeginProgress(string text) => this;
        public void Update(string text, string? counter = null, double? percentComplete = null, bool indeterminate = false) { }
        public void Finish(MessageLevel level, string outcome, bool keepBar = true) { }
        public void Complete(MessageLevel level, string text) { }
        public void SetButtons(IReadOnlyList<MessageButton> buttons) => Buttons.Add(buttons);
    }

    /// <summary>Not the panel itself: it posts to the UI thread, which another test may hold and nobody runs.</summary>
    private sealed class Said : IMessageSink
    {
        public List<string> Lines { get; } = [];
        public void Post(MessageLevel level, string text, string? filePath = null) => Lines.Add(text);
        public void Clear() => Lines.Clear();
    }

    /// <summary>A Windows host's paths, however it wrote them, become this computer's; another folder's that begins alike does not.</summary>
    [RemoteFact]
    public void AWindowsHostsPaths_BecomeThisComputers()
    {
        const string top = "C:/Users/me/.circuitrf/runs/ab12/files/in";
        var places = new RunPlaces(top, [new("/home/me/ws", top + "/ws"), new("/home/me", top)]);
        Assert.Equal("/home/me/ws/results/my filter.s2p", places.Here(@"C:\Users\me\.circuitrf\runs\ab12\files\in\ws\results\my filter.s2p"));
        Assert.Equal("Wrote '/home/me/ws/a.npy' and more", places.Here(@"Wrote 'c:\users\me\.circuitrf\runs\ab12\files\in\ws/a.npy' and more"));
        Assert.Equal(@"C:\Users\me\.circuitrf\runs\ab12\files\in-2\x", places.Here(@"C:\Users\me\.circuitrf\runs\ab12\files\in-2\x"));
        Assert.Equal("/home/me/ws/results/a.s2p", places.HereFrom("ws/results/a.s2p"));
    }
}
