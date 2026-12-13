// brief-wsc — Edit ▸ Copy Window in the macOS menu bar of every window, not only the workspace's.
//
// macOS shows the KEY window's menu, and a window with no NativeMenu of its own (every dialog, and every tool window
// that is not a dock float) shows only the bare application menu, so the command was invisible exactly where it is
// most useful. The shortcut works there regardless (WindowCaptureShortcut); this makes it discoverable.
//
// When a window opens:
//   - a Dock float (HostWindow) is left alone: the workspace attaches its own menu to it on activation, and that menu
//     already has the item;
//   - a window with a menu of its own gets the item appended to that menu's Edit (the instance is never replaced: a
//     window's NativeMenu is fixed for its lifetime, src/Ui/CLAUDE.md);
//   - a window hosting the harmonicaRF or wBond menu view is left alone: those views attach their menus themselves,
//     and add the item to them (AddTo) when they are built;
//   - any other window gets a menu of its own holding Edit ▸ Copy Window.

using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace CircuitRF.Ui.Capture;

public static class WindowCaptureMenu
{
    private const string EditHeader = "Edit";

    private static bool _installed;

    /// <summary>Once per process; macOS only, the one platform whose menu bar follows the key window.</summary>
    internal static void Install()
    {
        if (_installed || !OperatingSystem.IsMacOS()) return;
        _installed = true;
        Window.WindowOpenedEvent.AddClassHandler<Window>((w, _) => OnOpened(w));
    }

    private static void OnOpened(Window window)
    {
        if (window is Dock.Avalonia.Controls.HostWindow) return;
        if (NativeMenu.GetMenu(window) is { } own)
        {
            AddTo(own);
            return;
        }
        if (window.GetVisualDescendants().Any(v => v is Views.Harmonica.HarmonicaMenuView or Views.WBond.WBondMenuView)) return;
        try
        {
            NativeMenu.SetMenu(window, Fallback());
        }
        catch (Exception ex) when (App.IsKnownNativeMenuMismatch(ex))
        {
            Console.Error.WriteLine($"circuitRF: no Edit menu for '{window.Title}': " + ex.Message);
        }
    }

    /// <summary>A menu bar of one menu, Edit ▸ Copy Window, for a window that has none.</summary>
    public static NativeMenu Fallback()
    {
        var edit = new NativeMenu();
        edit.Items.Add(Item());
        var root = new NativeMenu();
        root.Items.Add(new NativeMenuItem(EditHeader) { Menu = edit });
        return root;
    }

    /// <summary>Appends Copy Window to <paramref name="root"/>'s Edit menu, after a separator; nothing when it has no
    /// Edit menu or already has the item.</summary>
    public static void AddTo(NativeMenu root)
    {
        var edit = root.Items.OfType<NativeMenuItem>().FirstOrDefault(i => i.Header == EditHeader)?.Menu;
        if (edit is null || edit.Items.OfType<NativeMenuItem>().Any(i => i.Header == WindowCapture.MenuHeader)) return;
        if (edit.Items.Count > 0) edit.Items.Add(new NativeMenuItemSeparator());
        edit.Items.Add(Item());
    }

    private static NativeMenuItem Item()
    {
        var item = new NativeMenuItem(WindowCapture.MenuHeader) { Gesture = WindowCaptureShortcut.Gesture, ToolTip = WindowCapture.MenuToolTip };
        // Posted, so the menu has closed before the window is recorded; the key window is the one whose menu it was.
        item.Click += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (WindowCapture.ActiveWindow() is { } window) _ = WindowCapture.CopyAsync(window);
        }, DispatcherPriority.Background);
        return item;
    }
}
