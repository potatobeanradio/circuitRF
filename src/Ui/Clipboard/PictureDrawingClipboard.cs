// The drawing in a picture on the clipboard (docs/briefs/brief-vector-picture-data.md VPD-4). Asked for only after circuitRF's own
// format was looked for and was not there: a picture copied in another program still has the drawing it was made from, when
// that program kept its bytes.

using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Input.Platform;
using CircuitRF.Design.PictureData;

namespace CircuitRF.Ui.Clipboard;

internal static class PictureDrawingClipboard
{
    /// <summary>The drawing, or null when the clipboard holds no SVG, PDF or EMF with one.</summary>
    public static async Task<PictureDrawing?> ReadAsync(IClipboard clipboard)
    {
        foreach (var format in new[] { ClipboardFormats.SvgNativeFormat, ClipboardFormats.SvgMimeFormat, ClipboardFormats.PdfNativeMacFormat, ClipboardFormats.PdfNativeWinFormat })
        {
            if (await ClipboardRead.Try(() => clipboard.TryGetValueAsync(format), null) is not { Length: > 0 } bytes) continue;
            var read = await Task.Run(() => PictureDataReader.Read(bytes, "Pasted"));
            if (read.Pictures.FirstOrDefault() is { } picture) return picture.Drawing;
        }
        if (OperatingSystem.IsWindows() && WindowsClipboard.TryGetEmf() is { } emf)
            return (await Task.Run(() => PictureDataReader.Read(emf, "Pasted"))).Pictures.FirstOrDefault()?.Drawing;
        return null;
    }
}
