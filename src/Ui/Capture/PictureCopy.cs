// A drawing or a plot on its own, copied and exported by the choices of Settings ▸ Copy / Image Export: the same recording, formats,
// text and clipboard as Copy Window (WindowCaptureDocument, WindowCapture.Build), without the window's frame.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CircuitRF.Render;
using CircuitRF.Render.DataDisplay;
using SkiaSharp;

namespace CircuitRF.Ui.Capture;

/// <summary>A picture to copy or export. <paramref name="Draw"/> paints it at the origin, <paramref name="Width"/> by
/// <paramref name="Height"/> points; its number is the colour bands a field is drawn in, or null for a field drawn smoothly, in pixels.</summary>
/// <param name="AnyThread">Draw touches no control and no view model, so it can run off the UI thread.</param>
public sealed record CopiedPicture(Action<SKCanvas, int?> Draw, float Width, float Height, bool AnyThread = false);

public static class PictureCopy
{
    /// <summary>What <paramref name="picture"/> is in the format <paramref name="settings"/> say. A vector format draws a field in
    /// bands; a bitmap has it as the screen does.</summary>
    public static WindowCapturePayload Build(CopiedPicture picture, WindowCaptureSettings settings, List<string> notes)
    {
        using var document = Record(picture, settings);
        return WindowCapture.Build(document, settings, WindowCaptureFonts.Resolve, notes);
    }

    /// <summary>As <see cref="Build"/>, with only the drawing of a picture that needs it on the UI thread: the files are always made off it.</summary>
    private static async Task<WindowCapturePayload> BuildAsync(CopiedPicture picture, WindowCaptureSettings settings)
    {
        if (picture.AnyThread) return await Task.Run(() => Build(picture, settings, []));
        using var document = Record(picture, settings);
        return await Task.Run(() => WindowCapture.Build(document, settings, WindowCaptureFonts.Resolve, []));
    }

    private static WindowCaptureDocument Record(CopiedPicture picture, WindowCaptureSettings settings)
    {
        using var recorder = new SKPictureRecorder();
        var canvas = recorder.BeginRecording(new SKRect(0, 0, picture.Width, picture.Height));
        using (PlotDocumentScope.Enter()) picture.Draw(canvas, settings.IsBitmap ? null : settings.FieldBands);
        return new WindowCaptureDocument(recorder.EndRecording(), picture.Width, picture.Height, null, ThemeService.CurrentVariant, WindowCaptureFonts.TitleFace);
    }

    /// <summary>Copies <paramref name="picture"/> as the settings say. Returns what to tell the user.</summary>
    public static async Task<string> CopyAsync(Control anchor, CopiedPicture picture)
    {
        if (TopLevel.GetTopLevel(anchor) is not { } window) return "";
        var settings = WindowCaptureSettings.Current();
        try
        {
            return await WindowCaptureClipboard.SetAsync(window, await BuildAsync(picture, settings))
                ? $"Copied as {NameOf(settings.Format)}." : "This window has no clipboard.";
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or IOException or System.Xml.XmlException)
        {
            return "Not copied: " + e.Message;
        }
    }

    /// <summary>The formats a picture can be written in here, the chosen copy format first.</summary>
    public static IReadOnlyList<WindowCaptureFormat> Formats(WindowCaptureSettings settings) =>
    [
        settings.Format,
        .. new[] { WindowCaptureFormat.Svg, WindowCaptureFormat.Pdf, WindowCaptureFormat.Bitmap }
            .Concat(WindowCaptureSettings.OnWindows ? [WindowCaptureFormat.Emf] : []).Where(f => f != settings.Format),
    ];

    /// <summary>The bytes of a file in <paramref name="format"/>; null when it cannot be made here.</summary>
    public static byte[]? Bytes(CopiedPicture picture, WindowCaptureFormat format, WindowCaptureSettings settings) =>
        WindowCaptureSnapshot.Of(Build(picture, settings with { Format = format }, []), format, "").Bytes();

    /// <summary>Asks where to write <paramref name="picture"/> and writes it, in the format of the extension chosen. Returns what to
    /// tell the user, empty when nothing was chosen.</summary>
    /// <param name="name">The suggested file name, without an extension.</param>
    public static async Task<string> ExportAsync(Control anchor, CopiedPicture picture, string name)
    {
        if (TopLevel.GetTopLevel(anchor) is not { } window) return "";
        var settings = WindowCaptureSettings.Current();
        var formats = Formats(settings);
        var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Picture",
            SuggestedFileName = name,
            DefaultExtension = ExtensionOf(formats[0]),
            ShowOverwritePrompt = true,
            FileTypeChoices = [.. formats.Select(f => new FilePickerFileType(NameOf(f)) { Patterns = ["*." + ExtensionOf(f)] })],
        });
        if (file?.TryGetLocalPath() is not { } path) return "";
        string extension = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        if (formats.Where(f => ExtensionOf(f) == extension).ToList() is not [var format, ..])
            return $"Not written: end the name in {string.Join(", ", formats.Select(f => "." + ExtensionOf(f)))}.";
        try
        {
            var payload = await BuildAsync(picture, settings with { Format = format });
            if (await Task.Run(() => WindowCaptureSnapshot.Of(payload, format, "").Bytes()) is not { } bytes) return $"The {NameOf(format)} could not be made.";
            await File.WriteAllBytesAsync(path, bytes);
            return $"Wrote {Path.GetFileName(path)}.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.Xml.XmlException)
        {
            return "Not written: " + e.Message;
        }
    }

    private static string NameOf(WindowCaptureFormat f) => f == WindowCaptureFormat.Bitmap ? "PNG" : f.ToString().ToUpperInvariant();
    private static string ExtensionOf(WindowCaptureFormat f) => f == WindowCaptureFormat.Bitmap ? "png" : f.ToString().ToLowerInvariant();
}
