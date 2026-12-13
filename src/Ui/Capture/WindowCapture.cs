// brief-wsc — Copy Window: the focused top-level window, framed as the docs figures are, on the clipboard as
// SVG or PDF with a PNG fallback.
//
// RECORDING. The window is drawn once into an SKPicture through the docs figures' own entry (UiArtworkGenerator.Record),
// synchronously on the UI thread and inside four scopes that the capture alone needs, each undone before it returns:
//   - UiArtworkGenerator.CaptureScope: controls that cache their drawing as a bitmap for speed draw geometry instead,
//     and measured times are left out, exactly as in a docs figure;
//   - DocsPaintRemap.Scope: pure black nudged one bit, because Skia's SVG device drops a pure-black fill's paint and
//     its opacity with it (a 20 % black button body becomes an opaque slab);
//   - PlotDocumentScope: a renderer that draws a mesh for a live frame draws paths, which a vector device keeps;
//   - the font's contextual alternates off: Skia's SVG device drops a glyph with no character, and Inter's case-height
//     hyphen beside a capital is one.
// Nothing reaches the screen meanwhile: the compositor presents only after the UI thread yields.
//
// NOT UiArtworkGenerator.SettleAnimations: it clears every control's Transitions for good, which is right for a
// throwaway docs window and would break a live one. A live window's animations have long since finished.
//
// A 3D VIEW draws its frame in a composition visual a recording never sees, so each visible pane is handed a picture to
// draw in its own place for the recording (Viewer3DPane.CaptureSubstitute): the GPU's frame re-rendered offscreen
// (WindowCapture3D.Picture) or the view as lines (WindowCapture3D.Lines).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Notifications;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.VisualTree;
using CircuitRF.Render.Scene3D.Fields;
using CircuitRF.Ui.Diagnostics;
using CircuitRF.Ui.Viewer3D;
using CircuitRF.Ui.Views.Viewer3D;
using SkiaSharp;

namespace CircuitRF.Ui.Capture;

public static class WindowCapture
{
    /// <summary>The menu's words for it.</summary>
    public const string MenuHeader = "Copy Window";

    /// <summary>The menu item's tooltip, wherever it appears (WorkspaceWindow.axaml spells it too).</summary>
    public const string MenuToolTip = "Copies this window as a vector picture";

    /// <summary>The Settings line that changes how a 3D view is drawn, as a note names it.</summary>
    public const string ThreeDSettingPath = "Settings ▸ General ▸ Window Capture ▸ 3D views";

    /// <summary>A second request this soon after one is the same key press reaching two handlers (a menu's key
    /// equivalent and the window's own), and is dropped.</summary>
    public const int RepeatWindowMs = 600;

    /// <summary>The 3D picture's pixels per DIP: sharp when the pasted window is enlarged, without the copy's 4x, which
    /// inside a clipboard SVG would be tens of megabytes.</summary>
    public const double PicturePixelsPerDip = 2;

    private static long _lastStart = long.MinValue;

    /// <summary>The window that has focus, or null.</summary>
    public static Window? ActiveWindow()
        => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows.FirstOrDefault(w => w.IsActive);

    /// <summary>The window a request from <paramref name="source"/> captures: a popup (an open menu, a tooltip) stands
    /// for the window it belongs to.</summary>
    public static TopLevel? WindowFor(TopLevel? source)
        => source is Window w ? w : ActiveWindow() ?? source;

    /// <summary>Copy <paramref name="window"/> to the clipboard as the settings say, and report what was copied.</summary>
    public static async Task CopyAsync(TopLevel window)
    {
        long now = Stopwatch.GetTimestamp();
        if (_lastStart != long.MinValue && Stopwatch.GetElapsedTime(_lastStart, now).TotalMilliseconds < RepeatWindowMs) return;
        _lastStart = now;

        var settings = WindowCaptureSettings.Current();
        var notes = new List<string>();
        WindowCapturePayload payload;
        try
        {
            using var document = Record(window, settings, notes);
            payload = await Task.Run(() => Build(document, settings, WindowCaptureFonts.Resolve, notes));
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or OutOfMemoryException
                                      or System.IO.IOException or System.Xml.XmlException)
        {
            Report(window, "The window could not be copied: " + e.Message, error: true);
            return;
        }

        bool done = await WindowCaptureClipboard.SetAsync(window, payload);
        if (!done) { Report(window, "The window could not be copied: it has no clipboard.", error: true); return; }
        Report(window, Describe(settings, payload, notes), error: false);
    }

    /// <summary>
    /// <paramref name="window"/> recorded as it is now, with its 3D views drawn as <paramref name="settings"/> say;
    /// what was left out goes to <paramref name="notes"/>. On the UI thread.
    /// </summary>
    public static WindowCaptureDocument Record(TopLevel window, WindowCaptureSettings settings, List<string> notes)
    {
        var size = window.Bounds.Size;
        if (size.Width < 1 || size.Height < 1) throw new InvalidOperationException("the window has no size.");

        var panes = Prepare3D(window, settings, notes);
        SKPicture picture;
        bool hadFeatures = window.IsSet(Avalonia.Controls.Documents.TextElement.FontFeaturesProperty);
        var features = Avalonia.Controls.Documents.TextElement.GetFontFeatures(window);
        try
        {
            using var flag = UiArtworkGenerator.CaptureScope();
            using var remap = Application.Current is { } app ? DocsPaintRemap.Scope(app) : null;
            using var vector = CircuitRF.Render.DataDisplay.PlotDocumentScope.Enter(budgetSurfaces: true);
            Avalonia.Controls.Documents.TextElement.SetFontFeatures(window, FontFeatureCollection.Parse("-calt"));
            window.UpdateLayout();
            picture = UiArtworkGenerator.Record(window);
            picture = WithPopups(window, picture, size);
        }
        finally
        {
            if (hadFeatures) Avalonia.Controls.Documents.TextElement.SetFontFeatures(window, features);
            else window.ClearValue(Avalonia.Controls.Documents.TextElement.FontFeaturesProperty);
            window.UpdateLayout();
            foreach (var (pane, substitute) in panes)
            {
                pane.CaptureSubstitute = null;
                substitute.Dispose();
            }
        }

        string title = window is Window { Title: { Length: > 0 } t } ? t : "circuitRF";
        return new WindowCaptureDocument(picture, (float)size.Width, (float)size.Height, title,
                                         CircuitRF.Render.ThemeService.CurrentVariant, WindowCaptureFonts.TitleFace);
    }

    /// <summary><paramref name="picture"/> with every popup open over <paramref name="window"/> (WindowCapturePopups)
    /// drawn on top where it sits, clipped to the window; the same picture when there is none.</summary>
    private static SKPicture WithPopups(TopLevel window, SKPicture picture, Size size)
    {
        var popups = WindowCapturePopups.Over(window);
        if (popups.Count == 0) return picture;
        using var recorder = new SKPictureRecorder();
        var canvas = recorder.BeginRecording(new SKRect(0, 0, (float)size.Width, (float)size.Height));
        canvas.DrawPicture(picture);
        foreach (var (root, offset) in popups)
        {
            Avalonia.Controls.Documents.TextElement.SetFontFeatures(root, FontFeatureCollection.Parse("-calt"));
            try
            {
                root.UpdateLayout();
                using var popup = UiArtworkGenerator.Record(root);
                canvas.Save();
                canvas.Translate((float)offset.X, (float)offset.Y);
                canvas.DrawPicture(popup);
                canvas.Restore();
            }
            finally
            {
                root.ClearValue(Avalonia.Controls.Documents.TextElement.FontFeaturesProperty);
                root.UpdateLayout();
            }
        }
        picture.Dispose();
        return recorder.EndRecording();
    }

    /// <summary>
    /// Everything a capture puts on the clipboard, from <paramref name="document"/>: the chosen format (for EMF, the
    /// outlined SVG the metafile is built from) and the PNG fallback. Off the UI thread.
    /// </summary>
    public static WindowCapturePayload Build(WindowCaptureDocument document, WindowCaptureSettings settings,
                                             Func<string, int, bool, SKTypeface?> resolve, List<string> notes)
    {
        var size = document.Size;
        if (settings.Format == WindowCaptureFormat.Emf)
        {
            string forMetafile = WindowCaptureDocument.Outlined(document.Svg(notes), resolve, notes);
            return new WindowCapturePayload(null, null, document.Png(), forMetafile, size.Width, size.Height);
        }

        // A text-mode PDF is drawn directly, so the SVG (and what its lints say) is made only when something uses it.
        bool needSvg = settings.Format == WindowCaptureFormat.Svg || settings.Outlines;
        string? svg = needSvg ? document.Svg(notes) : null;
        string? outlined = settings.Outlines ? WindowCaptureDocument.Outlined(svg!, resolve, notes) : null;
        byte[]? pdf = null;
        string? vector = null;
        if (settings.Format == WindowCaptureFormat.Pdf) pdf = settings.Outlines ? WindowCaptureDocument.PdfFromSvg(outlined!) : document.Pdf();
        else vector = settings.Outlines ? outlined : WindowCaptureDocument.WithFonts(svg!, resolve);
        return new WindowCapturePayload(pdf, vector, document.Png(), null, size.Width, size.Height);
    }

    // ── 3D views ─────────────────────────────────────────────────────────────

    private static List<(Viewer3DPane Pane, SKPicture Substitute)> Prepare3D(TopLevel window, WindowCaptureSettings settings,
                                                                             List<string> notes)
    {
        var prepared = new List<(Viewer3DPane, SKPicture)>();
        foreach (var pane in window.GetVisualDescendants().OfType<Viewer3DPane>())
        {
            if (!pane.IsEffectivelyVisible || pane.Bounds.Width < 1 || pane.Bounds.Height < 1) continue;
            if (pane.DataContext is not Viewer3DViewModel vm) continue;

            SKPicture? substitute = null;
            if (settings.ThreeD == WindowCapture3D.Picture)
            {
                substitute = PictureOf(pane, vm, out string? why);
                if (substitute is null)
                {
                    substitute = LinesOf(pane, vm, settings, out _);
                    notes.Add($"The 3D view's picture could not be drawn ({why}); it was copied as lines.");
                }
            }
            else
            {
                substitute = LinesOf(pane, vm, settings, out string? why);
                if (substitute is null) notes.Add($"The 3D view could not be drawn as lines: {why}");
                else
                {
                    // brief-em3d-144 — the field plots are drawn as colour bands and the mesh as lines; the view's own field, drawn with no
                    // plot, is not
                    var left = new List<string>();
                    if (vm.FieldDrawn.Vertices.Length > 0 && vm.VectorFields().Count == 0) left.Add("field");
                    if (left.Count > 0)
                        notes.Add($"The 3D view's {string.Join(" and ", left)} cannot be drawn as lines and {(left.Count > 1 ? "were" : "was")} " +
                                  $"left out; {ThreeDSettingPath} ▸ Picture draws {(left.Count > 1 ? "them" : "it")}.");
                }
            }
            if (substitute is null) continue;
            pane.CaptureSubstitute = substitute;
            prepared.Add((pane, substitute));
        }
        return prepared;
    }

    /// <summary>The GPU's frame of <paramref name="pane"/>, drawn again offscreen at <see cref="PicturePixelsPerDip"/>,
    /// as a picture the pane's size in DIPs. Without the overlay's chrome: the overlay is a control of its own and the
    /// recording draws it.</summary>
    private static SKPicture? PictureOf(Viewer3DPane pane, Viewer3DViewModel vm, out string? why)
    {
        double scaling = TopLevel.GetTopLevel(pane)?.RenderScaling ?? 1;
        int multiple = Math.Max(1, (int)Math.Round(PicturePixelsPerDip / scaling));
        var (w, h) = Viewer3DPictureCopy.PanePixels(pane);
        var shot = vm.CapturePicture(w, h, multiple, out why);
        if (shot is null) return null;

        var info = new SKImageInfo(shot.Width, shot.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var image = SKImage.FromPixelCopy(info, shot.Rgba);
        if (image is null) { why = "its pixels could not be read"; return null; }

        float pw = (float)pane.Bounds.Width, ph = (float)pane.Bounds.Height;
        using var recorder = new SKPictureRecorder();
        var canvas = recorder.BeginRecording(new SKRect(0, 0, pw, ph));
        canvas.DrawImage(image, new SKRect(0, 0, pw, ph), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        return recorder.EndRecording();
    }

    /// <summary><paramref name="pane"/>'s view as lines (Copy as Vector's drawing) the pane's size in DIPs, without its axis
    /// indicator and scale bar (the overlay draws both), in the window's own light or dark ink.</summary>
    private static SKPicture? LinesOf(Viewer3DPane pane, Viewer3DViewModel vm, WindowCaptureSettings settings, out string? why)
    {
        float pw = (float)pane.Bounds.Width, ph = (float)pane.Bounds.Height;
        var lines = Viewer3DVectorExport.Picture(vm, pw, ph, out why);
        if (lines is null) return null;
        lines = lines with
        {
            Chrome = null,
            Style = lines.Style with { TextAsPaths = settings.Outlines, Variant = CircuitRF.Render.ThemeService.CurrentVariant },
        };
        using var recorder = new SKPictureRecorder();
        var canvas = recorder.BeginRecording(new SKRect(0, 0, pw, ph));
        canvas.Scale(pw / lines.Width, ph / lines.Height);
        lines.Draw(canvas);
        return recorder.EndRecording();
    }

    // ── Reporting ────────────────────────────────────────────────────────────

    private static string Describe(WindowCaptureSettings settings, WindowCapturePayload payload, List<string> notes)
    {
        string text;
        if (settings.Format == WindowCaptureFormat.Emf) text = "Copied the window as EMF.";
        else
        {
            string format = settings.Format == WindowCaptureFormat.Pdf ? "PDF" : "SVG";
            long bytes = payload.Pdf?.LongLength ?? System.Text.Encoding.UTF8.GetByteCount(payload.Svg ?? "");
            text = $"Copied the window as {format} ({bytes / 1024.0:N0} kB{(settings.Outlines ? ", text as outlines" : "")}).";
        }
        return notes.Count == 0 ? text : text + " " + string.Join(" ", notes.Distinct());
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TopLevel, WindowNotificationManager> Toasts = new();

    /// <summary>The result in the Messages panel of the workspace the window belongs to, and briefly on the window
    /// itself, since the shortcut is pressed with no panel in view.</summary>
    private static void Report(TopLevel window, string text, bool error)
    {
        var sink = Views.WorkspaceLocator.For(window)?.Messages;
        if (error) sink?.Warning(text); else sink?.Info(text);

        var toasts = Toasts.GetValue(window, w => new WindowNotificationManager(w)
        {
            Position = NotificationPosition.BottomRight,
            MaxItems = 1,
        });
        toasts.Show(new Notification(error ? "Not copied" : "Window copied", text,
                                     error ? NotificationType.Warning : NotificationType.Success, TimeSpan.FromSeconds(4)));
    }
}
