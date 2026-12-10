using Avalonia.Headless;
using Avalonia.Threading;
using CircuitRF.Render.Scene3D;
using CircuitRF.Render.Scene3D.Export;
using CircuitRF.Ui.ThreeD;
using CircuitRF.Ui.Views.ThreeD;

/// <summary>--gltf-export-dialog: File ▸ Export ▸ glTF… as it opens, over an empty scene (the dialog's own layout).</summary>
internal static class GltfExportSnapshot
{
    public static int Show(string output)
    {
        var vm = new GltfExportDialogViewModel(Path.Combine(Path.GetTempPath(), "model.glb"),
            new GltfExportSource(Scene3DModel.Empty(), [], null, null, "model"), null, []);
        var dialog = new GltfExportDialog(vm);
        dialog.Show();
        for (int k = 0; k < 20; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); dialog.UpdateLayout(); Thread.Sleep(20); }
        dialog.CaptureRenderedFrame()!.Save(output);
        Console.WriteLine($"wrote {output}");
        return 0;
    }
}
