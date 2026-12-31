using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using CircuitRF.Design.Plugins;

namespace CircuitRF.Ui.Plugins;

/// <summary>What New asks when a plugin's documents are of several types (<see cref="PluginManifest.TypeParam"/>): one button for each.</summary>
public static class PluginTypeDialog
{
    /// <summary>The type chosen, or null when the window was closed.</summary>
    public static async Task<string?> AskAsync(Window owner, PluginManifest manifest)
    {
        string? chosen = null;
        await Build(manifest, type => chosen = type).ShowDialog(owner);
        return chosen;
    }

    /// <summary>The dialog, unshown; <paramref name="chose"/> hears the type as the window closes.</summary>
    public static Window Build(PluginManifest manifest, System.Action<string> chose)
    {
        var type = manifest.TypeParam!;
        var dialog = new Window
        {
            Title = $"New {manifest.Name} document", SizeToContent = SizeToContent.WidthAndHeight, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (string option in type.Options)
        {
            var b = new Button { Content = option, MinWidth = 130, HorizontalContentAlignment = HorizontalAlignment.Center, Padding = new Thickness(12, 10), IsDefault = option == type.Options.First() };
            b.Click += (_, _) => { chose(option); dialog.Close(); };
            buttons.Children.Add(b);
        }
        var cancel = new Button { Content = "Cancel", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
        cancel.Click += (_, _) => dialog.Close();
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20), Spacing = 12,
            Children = { new TextBlock { Text = type.DisplayLabel, FontWeight = FontWeight.SemiBold, FontSize = 15 }, buttons, cancel },
        };
        return dialog;
    }
}
