using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using CircuitRF.Ui.Capture;
using Material.Icons;
using Material.Icons.Avalonia;

namespace CircuitRF.Ui.Plugins.Views;

/// <summary>The right-click menu of a view that is not a plot: Copy and Export…, as a plot's own menu has them.</summary>
internal static class PluginPicture
{
    /// <param name="name">The suggested file name, without an extension.</param>
    /// <param name="say">Told what happened, in a few words.</param>
    public static ContextMenu Menu(Control owner, Func<CopiedPicture?> picture, Func<string> name, Action<string> say)
    {
        var copy = Item("Copy", MaterialIconKind.ContentCopy, p => PictureCopy.CopyAsync(owner, p));
        var export = Item("Export…", MaterialIconKind.FileExportOutline, p => PictureCopy.ExportAsync(owner, p, name()));
        var menu = new ContextMenu { Items = { copy, export } };
        menu.Opening += (_, _) => copy.IsEnabled = export.IsEnabled = picture() is not null;
        return menu;

        MenuItem Item(string header, MaterialIconKind icon, Func<CopiedPicture, Task<string>> run)
        {
            var item = new MenuItem { Header = header, Icon = new MaterialIcon { Kind = icon } };
            item.Click += async (_, _) => { if (picture() is { } p && await run(p) is { Length: > 0 } said) say(said); };
            return item;
        }
    }
}
