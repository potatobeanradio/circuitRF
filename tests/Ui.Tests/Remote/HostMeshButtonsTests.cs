using CircuitRF.Design.Em3d;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Remote;
using CircuitRF.Engine.Em3d;
using CircuitRF.Ui.Messages;
using CircuitRF.Ui.ViewModels.Dock;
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

        await buttons.Mesh.Invoke();
        Assert.Equal("half a mesh, and the rest", File.ReadAllText(Path.Combine(here, "model.msh")));
        Assert.Equal((RunMeshButtons.Plot, true), (buttons.Mesh.Label, buttons.Mesh.IsEnabled));
        Assert.Equal(0, plotted);
        await buttons.Mesh.Invoke();
        Assert.Equal(1, plotted);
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
