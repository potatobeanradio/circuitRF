using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Material.Icons;
using Material.Icons.Avalonia;

namespace CircuitRF.Ui.Views.Dialogs;

/// <summary>
/// Asks whether the kit to import is a folder or an archive, before opening the right picker.
///
/// <para>A single picker cannot do both on every platform — folder and file selection are separate
/// system dialogs — and guessing wrong sends the user to a picker that cannot see what they are
/// looking for. Asking first is one extra click and always lands them in the right place.</para>
/// </summary>
public static class PdkImportPromptDialog
{
    /// <summary>What a PDK and a process kit are, and what becomes of each here. Held by <c>DocAnchors</c>.</summary>
    internal const string HelpPage = "reference/kits-and-libraries.html";

    public enum Choice { Folder, Archive, PythonPackage }

    public static async Task<Choice?> PickAsync(Window owner)
    {
        Choice? result = null;

        var dialog = new Window
        {
            Title = "Import PDK",
            Width = 460,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
        };

        var folderBtn  = new Button { Content = "Kit _folder…",  HorizontalAlignment = HorizontalAlignment.Stretch };
        var archiveBtn = new Button { Content = "Kit _archive (.zip)…", HorizontalAlignment = HorizontalAlignment.Stretch };
        // A gdsfactory kit is an installed Python package, not a folder a user points at (brief-gdf-2 R-gdf2-5a).
        var pythonBtn  = new Button { Content = "A _Python package (gdsfactory)…", HorizontalAlignment = HorizontalAlignment.Stretch };
        var cancelBtn  = new Button { Content = "Cancel", HorizontalAlignment = HorizontalAlignment.Right, IsCancel = true };

        var helpBtn    = new Button
        {
            Content = new MaterialIcon { Kind = MaterialIconKind.HelpCircleOutline, Width = 16, Height = 16 },
            Padding = new Avalonia.Thickness(6, 3), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(helpBtn, "PDKs and process kits: how they differ");

        helpBtn.Click    += (_, _) => DocLauncher.Open(HelpPage);
        folderBtn.Click  += (_, _) => { result = Choice.Folder;  dialog.Close(); };
        archiveBtn.Click += (_, _) => { result = Choice.Archive; dialog.Close(); };
        pythonBtn.Click  += (_, _) => { result = Choice.PythonPackage; dialog.Close(); };
        cancelBtn.Click  += (_, _) => { result = null;           dialog.Close(); };

        dialog.Content = new StackPanel
        {
            Margin  = new Avalonia.Thickness(20),
            Spacing = 10,
            Children =
            {
                new TextBlock
                {
                    Text = "Where is the kit?",
                    FontWeight = FontWeight.SemiBold,
                    FontSize = 15,
                },
                new TextBlock
                {
                    Text = "A foundry's PDK or a circuitRF process kit: its folder, or a .zip of it. " +
                           "A zipped PDK is unpacked into this workspace. For a zipped process kit, " +
                           "you choose where to keep it.",
                    TextWrapping = TextWrapping.Wrap,
                    Opacity = 0.8,
                },
                folderBtn,
                archiveBtn,
                pythonBtn,
                new Grid { Children = { helpBtn, cancelBtn } },
            },
        };

        await dialog.ShowDialog(owner);
        return result;
    }
}
