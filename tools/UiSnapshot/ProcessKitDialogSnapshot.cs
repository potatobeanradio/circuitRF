using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CircuitRF.Ui.Views.Dialogs;

/// <summary>
/// brief-pk-2 — the New Process Kit dialog filled in (<c>--process-kit-dialog new</c>), and New Workspace with a scratch
/// process kit chosen as its technology (<c>--process-kit-dialog workspace</c>). The kit is made here, in a temp folder.
/// <c>--process-kit-dialog save-as-new-workspace</c> is the same dialog as Save As Cell in New Workspace… asks it, with a
/// folder of the suggested name already there, so the numbered suggestion shows.
/// </summary>
static class ProcessKitDialogSnapshot
{
    public static int Run(string scenario, string output)
    {
        string scratch = Path.Combine(Path.GetTempPath(), "crf-pk2-snap-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(scratch);
        Window window;
        if (scenario == "save-as-new-workspace")
        {
            // Save As Cell / View in New Workspace…: the same dialog with only a name and a location.
            Directory.CreateDirectory(Path.Combine(scratch, "Board"));
            window = new NewWorkspaceDialog(scratch, "Save As Cell in New Workspace", "Board");
        }
        else if (scenario == "new")
        {
            var d = new NewProcessKitDialog(scratch);
            d.FindControl<TextBox>("NameBox")!.Text = "ExampleProcess";
            window = d;
        }
        else
        {
            string kit = Path.Combine(scratch, "ExampleProcess");
            CircuitRF.Design.ProcessKits.ProcessKits.Create(kit, "ExampleProcess", "mmic-GaAs_2LM_100um");
            var d = new NewWorkspaceDialog(scratch);
            d.Show();
            if (!d.UseKit(kit)) { Console.Error.WriteLine("the scratch kit was refused"); return 1; }
            window = d;
        }
        window.Show();
        for (int k = 0; k < 8; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.UpdateLayout(); }
        window.CaptureRenderedFrame()!.Save(output);
        Console.WriteLine($"wrote {output}");
        return 0;
    }
}
