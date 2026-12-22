// What the mesh button of a run does (RunMeshButtons): which view shows the mesh of a setup, whatever kind it is.

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CircuitRF.Design.Em3d;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Remote;
using CircuitRF.Ui.Layout;
using CircuitRF.Ui.Layout.Em;
using CircuitRF.Ui.Messages;
using CircuitRF.Ui.ThreeD;

namespace CircuitRF.Ui.ViewModels;

public partial class WorkspaceViewModel
{
    /// <summary>The buttons of one run's row; null for a setup with nothing meshed that a view draws.</summary>
    private RunMeshButtons? MeshButtonsFor(EmSetupEditorViewModel vm, EmSetup setup, RemoteRunRequest? remote, Func<Task>? plot)
    {
        bool threeD = setup.Is3D || setup.IsThermal;
        if (!threeD && !vm.IsPlanarAnalysis && remote is null) return null;
        string? host = remote?.Host.Display;
        RunMeshButtons? buttons = null;
        buttons = new RunMeshButtons(host, () => remote?.Following is { } r ? RemoteRunRecord.Load(r.Key) ?? r : null, () => Messages,
                                     plot ?? (() => ShowMeshOfAsync(vm, setup, remote?.Collect)), a => Dispatcher.UIThread.Post(a));
        // An FDTD grid is worked out here from the setup, and so is a planar mesh whose run is on a host: there is nothing to wait for.
        if (threeD ? HostMesh.RunDirectories(setup, "").Count == 0 : remote is not null && vm.IsPlanarAnalysis) buttons.Here();
        return buttons;
    }

    /// <summary>The mesh files in <paramref name="setup"/>'s run directories, each with what tells it from a later one.</summary>
    internal static IReadOnlyDictionary<string, (DateTime Written, long Length)> MeshFiles(EmSetup setup, string resultsRoot)
        => HostMesh.RunDirectories(setup, resultsRoot).Select(d => new FileInfo(Path.Combine(d, GmshGeoWriter.MeshFile))).Where(f => f.Exists)
                   .ToDictionary(f => f.FullName, f => (f.LastWriteTimeUtc, f.Length));

    /// <summary>Whether a 3D or thermal run that has ended left a mesh of its own here. An earlier run's, still there because this one stopped before
    /// it meshed, is not. A run that makes a mesh here, uses the one that is here or copies it from its host says so itself
    /// (<see cref="Engine.RunControl.MeshMade"/>): this is for one whose mesh came back among a host's results.</summary>
    /// <param name="before">The mesh files there were when it started.</param>
    /// <param name="takenUp">When a run taken up again was first started: its mesh may have been here before it was.</param>
    internal static bool LeftAMesh(EmSetup setup, string resultsRoot, IReadOnlyDictionary<string, (DateTime Written, long Length)> before, DateTime? takenUp)
        => HostMesh.RunDirectories(setup, resultsRoot).Count == 0
           || MeshFiles(setup, resultsRoot).Any(f => !before.TryGetValue(f.Key, out var was) || was != f.Value || f.Value.Written > takenUp);

    private Task ShowMeshOfAsync(EmSetupEditorViewModel vm, EmSetup setup, RemoteRunRecord? taken)
        => taken is not null ? ShowMeshOfAsync(taken) : setup.Is3D || setup.IsThermal ? Shown(() => ShowCemMesh(vm.FilePath)) : ShowPlanarMeshAsync(vm);

    /// <summary>Shows the mesh of a run known by its record: the document it was started from is opened for it.</summary>
    internal async Task ShowMeshOfAsync(RemoteRunRecord record)
    {
        string? Option(string key) => record.Options.GetValueOrDefault(key) is { Length: > 0 } v ? v : null;
        string path = Option("setupPath") ?? record.DocumentPath;
        if (!File.Exists(path)) { Messages.Warning($"'{Path.GetFileName(path)}' is not on this computer any more, so its mesh has no view to be drawn in."); return; }
        if (CircuitRF.Design.ThreeD.C3dSetups.IsThreeDView(path)) { ShowC3dMesh(path, Option("embedded")); return; }
        if (EmSetupPersistence.LoadFromFile(path) is var setup && (setup.Is3D || setup.IsThermal)) { ShowCemMesh(path); return; }
        OpenOrActivateEmSetup(path);
        if (_openDocsByPath.Values.OfType<EmSetupDocument>().FirstOrDefault(d => d.FilePath is { } f && SamePath(f, path)) is { } cem)
            await ShowPlanarMeshAsync(cem.ViewModel);
    }

    private static Task Shown(Action show) { show(); return Task.CompletedTask; }

    /// <summary>Brings the 3D view at <paramref name="path"/> forward on <paramref name="setup"/>, with its mesh (or its grid) on.</summary>
    private void ShowC3dMesh(string path, string? setup)
    {
        OpenOrActivateC3dEditor(path);
        if (_openDocsByPath.GetValueOrDefault(C3dEditorDocument.KeyFor(path)) is not C3dEditorDocument doc) return;
        if (setup is not null) doc.ViewModel.SetActiveSetup(setup);
        doc.ViewModel.Viewer.ShowMeshWhenAvailable = true;
        doc.ViewModel.Viewer.RefreshSolverOverlays();
    }

    /// <summary>The planar mesh, in its layout: the one the run solves, or one made here now when the run is on a host.</summary>
    private async Task ShowPlanarMeshAsync(EmSetupEditorViewModel vm)
    {
        if (vm.PlanarMeshReport is null && !vm.IsMeshing) await MeshEmSetupAsync(vm);
        if (vm.PlanarMeshReport is null || ResolveEmLayout(vm.FilePath, vm.Working.LayoutRef) is not { } source) return;
        PushEmMeshToLayout(vm);
        OpenOrActivateLayout(source.AbsolutePath);
        foreach (var open in _openDocsByPath.Values.OfType<LayoutDocument>())
            if (open.FilePath is { } f && SamePath(f, source.AbsolutePath)) open.ViewModel.ShowPlanarMesh = true;
    }
}
