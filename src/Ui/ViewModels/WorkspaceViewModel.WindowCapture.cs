using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using CircuitRF.Ui.Capture;

namespace CircuitRF.Ui.ViewModels;

public partial class WorkspaceViewModel
{
    /// <summary>
    /// Edit ▸ Copy Window (brief-wsc): the window that has focus to the clipboard, as
    /// Settings ▸ General ▸ Copy Window & Copy as Vector says. Posted, so the menu that was clicked has closed before the window is
    /// recorded. The shortcut does the same from any window (<see cref="WindowCaptureShortcut"/>).
    /// </summary>
    [RelayCommand]
    private void CopyWindow()
        => Dispatcher.UIThread.Post(() =>
        {
            if (WindowCapture.ActiveWindow() is { } window) _ = WindowCapture.CopyAsync(window);
        }, DispatcherPriority.Background);
}
