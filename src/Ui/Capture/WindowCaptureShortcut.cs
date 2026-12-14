// brief-wsc R-wsc-1 — the Copy Window shortcut, in every window this process opens.
//
// Ctrl+Alt+Shift+C, Cmd+Option+Shift+C on macOS: clear of each operating system's own screenshot keys and reachable
// with no fn key. Installed ONCE as a tunnelling class handler on TopLevel rather than a KeyBinding per window, so a
// floating dock window, a tool window and a modal dialog opened later all have it, and it runs before any control's own
// key handling (the wBond editor takes any Shift+C as its own).

using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace CircuitRF.Ui.Capture;

public static class WindowCaptureShortcut
{
    private static bool _installed;

    /// <summary>The gesture as menus show it on this platform.</summary>
    public static KeyGesture Gesture => new(Key.C, Primary(OperatingSystem.IsMacOS()) | KeyModifiers.Alt | KeyModifiers.Shift);

    /// <summary>The gesture spelled for a user: "⌥⇧⌘C" on macOS, as its menus show it (Option, Shift, Command, in Apple's order),
    /// "Ctrl+Alt+Shift+C" elsewhere.</summary>
    public static string Text => OperatingSystem.IsMacOS() ? "⌥⇧⌘C" : "Ctrl+Alt+Shift+C";

    private static KeyModifiers Primary(bool mac) => mac ? KeyModifiers.Meta : KeyModifiers.Control;

    /// <summary>True for exactly the capture gesture: C (by its key or its position) with the platform's command
    /// modifier, Alt and Shift, and nothing else.</summary>
    public static bool Matches(Key key, PhysicalKey physical, KeyModifiers modifiers, bool mac)
        => (key == Key.C || physical == PhysicalKey.C)
           && modifiers == (Primary(mac) | KeyModifiers.Alt | KeyModifiers.Shift);

    public static void Install()
    {
        if (_installed) return;
        _installed = true;
        WindowCaptureMenu.Install();
        WindowCapturePopups.Install();
        InputElement.KeyDownEvent.AddClassHandler<TopLevel>((top, e) =>
        {
            if (!Matches(e.Key, e.PhysicalKey, e.KeyModifiers, OperatingSystem.IsMacOS())) return;
            e.Handled = true;
            if (WindowCapture.WindowFor(top) is { } window) _ = WindowCapture.CopyAsync(window);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }
}
