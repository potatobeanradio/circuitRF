// brief-wsc — the popups open over a window, so Copy Window takes them with it.
//
// On the desktop a flyout (Plot Properties), an open drop-down list or a context menu is a PopupRoot: a top level of
// its own that the operating system floats over the window, so a recording of the window's visual tree never sees it.
// A popup is found here instead: every Popup that opens is noted (a class handler on Popup.IsOpen), and at capture
// time each one still open, hosted in a PopupRoot over this window, is recorded and drawn where it sits. A flyout's
// Popup is not in the window's visual tree at all, which is why it is tracked as it opens rather than looked for.
// Tooltips are left out: one is open only because the pointer happened to rest somewhere.
//
// A popup the platform draws in the window's own overlay layer is already in the window's recording.

using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace CircuitRF.Ui.Capture;

internal static class WindowCapturePopups
{
    private static readonly List<WeakReference<Popup>> Opened = [];
    private static bool _installed;

    internal static void Install()
    {
        if (_installed) return;
        _installed = true;
        Popup.IsOpenProperty.Changed.AddClassHandler<Popup>((popup, _) =>
        {
            Opened.RemoveAll(r => !r.TryGetTarget(out var p) || ReferenceEquals(p, popup) || !p.IsOpen);
            if (popup.IsOpen) Opened.Add(new WeakReference<Popup>(popup));
        });
    }

    /// <summary>The popup windows open over <paramref name="window"/>, in the order they opened, each with its
    /// top-left in the window's coordinates.</summary>
    internal static List<(TopLevel Root, Point Offset)> Over(TopLevel window)
    {
        var result = new List<(TopLevel, Point)>();
        foreach (var r in Opened)
        {
            if (!r.TryGetTarget(out var popup) || !popup.IsOpen || popup.Child is null or ToolTip) continue;
            if (TopLevel.GetTopLevel(popup.Child) is not PopupRoot root || !root.IsVisible || root.Bounds.Width < 1 || root.Bounds.Height < 1) continue;
            // A submenu's popup is parented to its menu's popup: follow the chain down to a window.
            TopLevel? owner = root.ParentTopLevel;
            while (owner is PopupRoot parent) owner = parent.ParentTopLevel;
            if (!ReferenceEquals(owner, window)) continue;
            var screen = root.PointToScreen(new Point(0, 0));
            result.Add((root, window.PointToClient(screen)));
        }
        return result;
    }
}
