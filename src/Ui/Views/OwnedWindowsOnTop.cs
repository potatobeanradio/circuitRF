using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using CircuitRF.Ui.ViewModels.Dock;

namespace CircuitRF.Ui.Views;

/// <summary>
/// macOS: a window owned by another (Settings, Component Parameters) is <c>Topmost</c> while any window of its group — its owner, itself,
/// or what either of them owns — is the active one. Clicking the owner raises it over everything it owns until Avalonia orders those
/// windows front again, which shows as a flash; one window level up, the owner cannot cover them at all.
/// </summary>
/// <remarks>
/// Windows and X11 keep an owned window above its owner themselves, and on Windows giving up <c>Topmost</c> puts a window in front of every
/// ordinary one, another application's included, so this is macOS only. There, dropping the level leaves the window behind what was raised
/// meanwhile and above its owner. Floating dock panels keep their own rule (<see cref="FloatingPanelsOnTop"/>).
/// </remarks>
internal static class OwnedWindowsOnTop
{
    private static bool _installed;
    private static bool _pending;

    internal static void Install()
    {
        if (_installed || !OperatingSystem.IsMacOS()) return;
        _installed = true;
        // Gaining activation acts at once; losing it waits a pass, since focus moving within a group leaves no window active in between.
        WindowBase.IsActiveProperty.Changed.AddClassHandler<Window>((_, e) => { if (e.NewValue is true) Apply(); else Schedule(); });
    }

    /// <summary>Whether <paramref name="window"/> is kept above its owner while <paramref name="active"/> is the active window.</summary>
    internal static bool OnTopWhile<T>(T? active, T window, Func<T, T?> ownerOf) where T : class
    {
        if (active is null || ownerOf(window) is null) return false;
        return ReferenceEquals(Root(active), Root(window));

        T Root(T w) { while (ownerOf(w) is { } o) w = o; return w; }
    }

    private static void Schedule()
    {
        if (_pending) return;
        _pending = true;
        Dispatcher.UIThread.Post(() => { _pending = false; Apply(); }, DispatcherPriority.Background);
    }

    private static void Apply()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
        var active = desktop.Windows.FirstOrDefault(w => w.IsActive);
        foreach (var window in desktop.Windows.ToList())
        {
            if (window is CrfHostWindow || window.PlatformImpl is null || window.Owner is null) continue;
            bool onTop = OnTopWhile(active, window, w => w.Owner as Window);
            if (window.Topmost != onTop) window.Topmost = onTop;
        }
    }
}
