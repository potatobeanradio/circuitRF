// brief-wsc R-wsc-6 — a window capture on the clipboard: the chosen vector format first, a PNG LAST as the fallback.
//
// Windows writes its own clipboard in one session (WindowsClipboard.SetWindowCapture): the chosen format — EMF
// (CF_ENHMETAFILE, built from the outlined SVG), SVG or PDF — and then the PNG. Elsewhere one Avalonia DataTransferItem
// carries the platform's vector type and then the bitmap.

using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using CircuitRF.Ui.Clipboard;

namespace CircuitRF.Ui.Capture;

/// <summary>What one capture puts on the clipboard: exactly one of <see cref="Pdf"/>, <see cref="Svg"/> and
/// <see cref="EmfSvg"/> (the outlined SVG a Windows metafile is built from), and the bitmap.</summary>
public sealed record WindowCapturePayload(byte[]? Pdf, string? Svg, byte[] Png, string? EmfSvg, float Width, float Height);

public static class WindowCaptureClipboard
{
    /// <summary>Puts <paramref name="payload"/> on <paramref name="window"/>'s clipboard; false when it has none.</summary>
    public static async Task<bool> SetAsync(TopLevel window, WindowCapturePayload payload)
    {
        if (OperatingSystem.IsWindows())
        {
            IntPtr hwnd = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            return WindowsClipboard.SetWindowCapture(hwnd, payload.EmfSvg ?? "", payload.Pdf, payload.Svg, payload.Png,
                                                     payload.Width, payload.Height);
        }

        if (window.Clipboard is not { } clipboard) return false;
        var item = new DataTransferItem();
        ClipboardFormats.SetVector(item, payload.Pdf, payload.Svg);
        using (var ms = new MemoryStream(payload.Png))
            item.Set(DataFormat.Bitmap, new Bitmap(ms));
        var transfer = new DataTransfer();
        transfer.Add(item);
        await clipboard.SetDataAsync(transfer);
        return true;
    }
}
