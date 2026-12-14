using Avalonia.Controls;
using Avalonia.Headless;
using CircuitRF.Ui.Capture;
using CircuitRF.Ui.Diagnostics;

/// <summary>
/// Writes a captured top level by the output's extension: <c>.svg</c> is vector, drawn through
/// <see cref="UiArtworkGenerator.RenderShownWindow"/> (the docs figures' SVG device, post-pass and lints);
/// anything else is the headless frame as a PNG, as before. With <c>--window-capture</c>, Copy Window's own
/// path instead (brief-wsc): <c>.svg</c> or <c>.pdf</c>, with <c>.fallback.png</c> and <c>.outlined.svg</c> beside it.
/// </summary>
static class SnapshotSave
{
    /// <summary>Set by <c>--window-capture</c> (and <c>--capture-text</c> / <c>--capture-3d</c>).</summary>
    public static WindowCaptureSettings? WindowCapture { get; set; }

    /// <summary>As Copy Window has them when its copy finishes: the scrollers where they were when it was asked for, and its own
    /// progress row, withdrawn for the recording (--messages --copy-midway).</summary>
    public static (CircuitRF.Ui.Capture.ScrollSnapshot Scrolls, CircuitRF.Ui.Messages.IProgressMessage Row)? Midway { get; set; }

    public static bool IsSvg(string path) => path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);

    public static void Save(TopLevel window, string path)
    {
        if (WindowCapture is { } settings) { SaveCapture(window, path, settings); return; }
        if (!IsSvg(path)) { window.CaptureRenderedFrame()!.Save(path); return; }
        foreach (string note in UiArtworkGenerator.RenderShownWindow(window, path))
            Console.WriteLine("lint: " + note);
    }

    private static void SaveCapture(TopLevel window, string path, WindowCaptureSettings settings)
    {
        bool pdf = path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
        bool png = path.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
        settings = settings with { Format = pdf ? WindowCaptureFormat.Pdf : png ? WindowCaptureFormat.Bitmap : WindowCaptureFormat.Svg };
        var notes = new List<string>();
        CircuitRF.Ui.Capture.WindowCaptureDocument recorded;
        if (Midway is { } m)
            using (m.Row.Withdraw()) recorded = CircuitRF.Ui.Capture.WindowCapture.Record(window, settings, notes, [], m.Scrolls);
        else recorded = CircuitRF.Ui.Capture.WindowCapture.Record(window, settings, notes);
        using var document = recorded;
        var payload = CircuitRF.Ui.Capture.WindowCapture.Build(document, settings, WindowCaptureFonts.Resolve, notes);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string stem = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, Path.GetFileNameWithoutExtension(path));
        if (pdf) File.WriteAllBytes(path, payload.Pdf!);
        else if (png) File.WriteAllBytes(path, payload.Png);
        else File.WriteAllText(path, payload.Svg!);
        if (!png) File.WriteAllBytes(stem + ".fallback.png", payload.Png);
        if (payload.EmfSvg is not null) File.WriteAllText(stem + ".outlined.svg", payload.EmfSvg);
        Console.WriteLine($"window capture: {settings.Format}, text {settings.Text}, 3D {settings.ThreeD}; " +
                          $"{new FileInfo(path).Length / 1024.0:N0} kB, framed {payload.Width:0} x {payload.Height:0} pt");
        foreach (string note in notes) Console.WriteLine("note: " + note);
    }
}
