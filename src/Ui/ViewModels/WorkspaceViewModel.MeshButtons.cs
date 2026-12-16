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

    /// <summary>Whether the run left its mesh where a view can draw it.</summary>
    private static bool MeshIsHere(EmSetupEditorViewModel vm, EmSetup setup, string resultsRoot)
        => !(setup.Is3D || setup.IsThermal) ? vm.IsPlanarAnalysis
         : HostMesh.RunDirectories(setup, resultsRoot) is var dirs && (dirs.Count == 0 || dirs.Any(d => File.Exists(Path.Combine(d, GmshGeoWriter.MeshFile))));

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
