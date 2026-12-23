// brief-wsc — Copy Window: the focused top-level window, framed as the docs figures are, on the clipboard as
// SVG, PDF or EMF with a PNG fallback, or as the PNG alone (WindowCaptureFormat.Bitmap).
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
// (WindowCapture3D.Bitmap) or the view as lines (WindowCapture3D.Lines, FilledLines), its grid included when it shows one. The
// lines are drawn off the UI thread before the recording (Prepare3DAsync): on a large model with field plots, a mesh or fills they
// take seconds, and the window stays live meanwhile, with a progress row that cancels after ProgressAppearsAfter.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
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
using CircuitRF.Ui.Messages;
using CircuitRF.Ui.Viewer3D;
using CircuitRF.Ui.Views.Viewer3D;
using SkiaSharp;

namespace CircuitRF.Ui.Capture;

public static class WindowCapture
{
    /// <summary>The menu's words for it.</summary>
    public const string MenuHeader = "Copy Window";

    /// <summary>The menu item's tooltip, wherever it appears (WorkspaceWindow.axaml spells it too).</summary>
    public const string MenuToolTip = "Copies this window as a picture";

    /// <summary>The Settings line that changes how a 3D view is drawn, as a note names it.</summary>
    public const string ThreeDSettingPath = "Settings ▸ Copy / Image Export ▸ 3D Views ▸ Draw as";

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

    /// <summary>How long a copy must still be running before its progress row appears in the Messages panel: most copies are
    /// done well within it, and a row for each would bury the panel.</summary>
    public static readonly TimeSpan ProgressAppearsAfter = TimeSpan.FromSeconds(1);

    /// <summary>The settings of the capture being recorded, or null: how a control that draws a field in pixels on screen knows to draw
    /// it as shapes. Set for the length of one synchronous recording, on the UI thread.</summary>
    public static WindowCaptureSettings? Recording { get; private set; }

    private static bool _copying;

    /// <summary>Copy <paramref name="window"/> to the clipboard as the settings say, and report what was copied. A 3D view drawn as
    /// lines is drawn off the UI thread, and the slow part of a large model's copy, with the field plots, the mesh and the fills, can be
    /// seconds: past <see cref="ProgressAppearsAfter"/> a progress row shows it, and its right-click menu cancels it.</summary>
    public static async Task CopyAsync(TopLevel window)
    {
        long now = Stopwatch.GetTimestamp();
        if (_copying) return;
        if (_lastStart != long.MinValue && Stopwatch.GetElapsedTime(_lastStart, now).TotalMilliseconds < RepeatWindowMs) return;
        _lastStart = now;
        _copying = true;
        try { await CopyCoreAsync(window); }
        finally { _copying = false; }
    }

    private static async Task CopyCoreAsync(TopLevel window)
    {
        // every scroller where it is at the instant of the command: the copy is of that window, however the panels move meanwhile
        var scrolls = ScrollSnapshot.Take(window);
        // what Save to File… suggests, read now: the document that has focus when the copy is asked for
        string name = WindowCaptureSnapshot.NameFor(window);
        var settings = WindowCaptureSettings.Current();
        var notes = new List<string>();
        using var cts = new CancellationTokenSource();
        var cancellation = new RunCancellation("copying the window", cts.Cancel);
        var sink = Views.WorkspaceLocator.For(window)?.Messages;
        var row = sink is null ? null : new DeferredProgressRow(sink, "Copying the window", ProgressAppearsAfter, cancellation);
        WindowCapturePayload payload;
        var panes = new List<(Viewer3DPane Pane, SKPicture Substitute)>();
        try
        {
            panes = await Prepare3DAsync(window, settings, notes, row, cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            var drawn = panes;
            panes = [];   // Record owns them from here: it disposes them, thrown or not
            // the window as it was when the copy was asked for: this copy's own progress row is not part of it
            WindowCaptureDocument recorded;
            using (row?.Withdraw()) recorded = Record(window, settings, notes, drawn, scrolls);
            using var document = recorded;
            row?.Report("Copying the window", "writing the copy", indeterminate: true);
            payload = await Task.Run(() => Build(document, settings, WindowCaptureFonts.Resolve, notes), cts.Token);
        }
        catch (OperationCanceledException)
        {
            cancellation.Finish();
            foreach (var (_, substitute) in panes) substitute.Dispose();
            const string cancelled = "Copy Window was cancelled: nothing was copied.";
            if (row?.Finish(MessageLevel.Info, cancelled) != true) Report(window, cancelled, error: false, posted: false);
            return;
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or OutOfMemoryException
                                      or System.IO.IOException or System.Xml.XmlException)
        {
            cancellation.Finish();
            foreach (var (_, substitute) in panes) substitute.Dispose();
            string text = "The window could not be copied: " + e.Message;
            Report(window, text, error: true, posted: row?.Finish(MessageLevel.Warning, text) == true);
            return;
        }
        finally { cancellation.Finish(); }

        bool done = await WindowCaptureClipboard.SetAsync(window, payload);
        if (!done)
        {
            const string none = "The window could not be copied: it has no clipboard.";
            Report(window, none, error: true, posted: row?.Finish(MessageLevel.Warning, none) == true);
            return;
        }
        string said = Describe(settings, payload, notes);
        // Save to File… writes THIS copy, whatever the clipboard holds by the time it is pressed
        var snapshot = WindowCaptureSnapshot.Of(payload, settings.Format, name);
        Func<Task> save = () => snapshot.SaveAsync(SaveOwner(window), sink);
        bool posted = row?.FinishWithAction(MessageLevel.Success, said, WindowCaptureSnapshot.SaveLabel, save) == true;
        Report(window, said, error: false, posted: posted, saveAction: save);
    }

    /// <summary>The window a Save to File… picker opens over: the copied one while it is open, else the one with focus.</summary>
    private static TopLevel SaveOwner(TopLevel copied)
        => copied is Window { IsVisible: false } ? ActiveWindow() ?? copied : copied;

    /// <summary>
    /// <paramref name="window"/> recorded as it is now, with its 3D views drawn as <paramref name="settings"/> say;
    /// what was left out goes to <paramref name="notes"/>. On the UI thread.
    /// </summary>
    public static WindowCaptureDocument Record(TopLevel window, WindowCaptureSettings settings, List<string> notes)
        => Record(window, settings, notes, Prepare3D(window, settings, notes));

    /// <summary>As above, with each 3D pane's picture already drawn (<see cref="Prepare3DAsync"/>); they are given to their panes for
    /// the recording and disposed after it.</summary>
    /// <param name="scrolls">Where the window's scrollers were when the copy was asked for (<see cref="ScrollSnapshot.Take"/>):
    /// put back for the recording, then returned to where they are now.</param>
    public static WindowCaptureDocument Record(TopLevel window, WindowCaptureSettings settings, List<string> notes,
                                               List<(Viewer3DPane Pane, SKPicture Substitute)> panes, ScrollSnapshot? scrolls = null)
    {
        var size = window.Bounds.Size;
        if (size.Width < 1 || size.Height < 1)
        {
            foreach (var (_, substitute) in panes) substitute.Dispose();
            throw new InvalidOperationException("the window has no size.");
        }
        foreach (var (pane, substitute) in panes) pane.CaptureSubstitute = substitute;
        // A torn-off window rebuilds its content on any resource change, the remap below included (CrfHostWindow).
        CircuitRF.Ui.ViewModels.Dock.CrfHostWindow.PinOverlayLayers(window);
        SKPicture picture;
        var scrolled = scrolls?.Apply();
        bool hadFeatures = window.IsSet(Avalonia.Controls.Documents.TextElement.FontFeaturesProperty);
        var features = Avalonia.Controls.Documents.TextElement.GetFontFeatures(window);
        try
        {
            using var flag = UiArtworkGenerator.CaptureScope();
            using var remap = Application.Current is { } app ? DocsPaintRemap.Scope(app) : null;
            using var vector = CircuitRF.Render.DataDisplay.PlotDocumentScope.Enter(budgetSurfaces: true);
            Recording = settings;
            Avalonia.Controls.Documents.TextElement.SetFontFeatures(window, FontFeatureCollection.Parse("-calt"));
            window.UpdateLayout();
            picture = UiArtworkGenerator.Record(window);
            picture = WithPopups(window, picture, size);
        }
        finally
        {
            Recording = null;
            if (hadFeatures) Avalonia.Controls.Documents.TextElement.SetFontFeatures(window, features);
            else window.ClearValue(Avalonia.Controls.Documents.TextElement.FontFeaturesProperty);
            scrolled?.Dispose();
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
        if (settings.IsBitmap) return new WindowCapturePayload(null, null, document.Png(), null, size.Width, size.Height);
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
        foreach (var (pane, picture, lines) in Plan3D(window, settings, notes))
            if ((picture ?? Drawn(lines!, CancellationToken.None, notes)) is { } substitute) prepared.Add((pane, substitute));
        return prepared;
    }

    /// <summary>Each visible 3D pane's picture for the recording: a GPU picture on the UI thread, lines drawn on a worker, one pane
    /// after another, with <paramref name="row"/> told which.</summary>
    private static async Task<List<(Viewer3DPane Pane, SKPicture Substitute)>> Prepare3DAsync(
        TopLevel window, WindowCaptureSettings settings, List<string> notes, DeferredProgressRow? row, CancellationToken ct)
    {
        var plan = Plan3D(window, settings, notes);
        var prepared = new List<(Viewer3DPane, SKPicture)>();
        try
        {
            for (int i = 0; i < plan.Count; i++)
            {
                var (pane, picture, lines) = plan[i];
                if (picture is not null) { prepared.Add((pane, picture)); continue; }
                row?.Report("Copying the window", plan.Count > 1 ? $"3D view {i + 1} of {plan.Count}" : "the 3D view", indeterminate: true);
                var lineNotes = new List<string>();
                var substitute = await Task.Run(() => Drawn(lines!, ct, lineNotes), ct);
                notes.AddRange(lineNotes);
                if (substitute is not null) prepared.Add((pane, substitute));
            }
        }
        catch
        {
            foreach (var (_, substitute) in prepared) substitute.Dispose();
            foreach (var (_, picture, _) in plan) picture?.Dispose();
            throw;
        }
        return prepared;
    }

    /// <summary>A pane's lines, drawn: null with a note when they could not be.</summary>
    private static SKPicture? Drawn(Func<CancellationToken, SKPicture> lines, CancellationToken ct, List<string> notes)
    {
        try { return lines(ct); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or OutOfMemoryException)
        {
            notes.Add($"The 3D view could not be drawn as lines: {e.Message}");
            return null;
        }
    }

    /// <summary>What each visible 3D pane will be drawn as, read on the UI thread: a GPU picture, taken now, or the lines to draw.</summary>
    private static List<(Viewer3DPane Pane, SKPicture? Picture, Func<CancellationToken, SKPicture>? Lines)> Plan3D(
        TopLevel window, WindowCaptureSettings settings, List<string> notes)
    {
        var plan = new List<(Viewer3DPane, SKPicture?, Func<CancellationToken, SKPicture>?)>();
        foreach (var pane in window.GetVisualDescendants().OfType<Viewer3DPane>())
        {
            if (!pane.IsEffectivelyVisible || pane.Bounds.Width < 1 || pane.Bounds.Height < 1) continue;
            if (pane.DataContext is not Viewer3DViewModel vm) continue;

            if (settings.ThreeDDrawn == WindowCapture3D.Bitmap)
            {
                if (PictureOf(pane, vm, out string? why) is { } picture) { plan.Add((pane, picture, null)); continue; }
                notes.Add($"The 3D view's picture could not be drawn ({why}); it was copied as lines.");
                if (LinesOf(pane, vm, settings with { ThreeD = WindowCapture3D.Lines }, out _) is { } fallback) plan.Add((pane, null, fallback));
                continue;
            }
            var lines = LinesOf(pane, vm, settings, out string? whyNot);
            if (lines is null) { notes.Add($"The 3D view could not be drawn as lines: {whyNot}"); continue; }
            // brief-em3d-144 — the field plots are drawn as colour bands and the mesh as lines; the view's own field, drawn with no
            // plot, is not
            if (vm.FieldDrawn.Vertices.Length > 0 && vm.VectorFields().Count == 0)
                notes.Add($"The 3D view's field cannot be drawn as lines and was left out; {ThreeDSettingPath} ▸ Bitmap draws it.");
            plan.Add((pane, null, lines));
        }
        return plan;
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
    /// indicator and scale bar (the overlay draws both), in the window's own light or dark ink; filled, and with the view's grid when
    /// it shows one, as <paramref name="settings"/> say. Read on the UI thread; the drawing returned runs on any.</summary>
    private static Func<CancellationToken, SKPicture>? LinesOf(Viewer3DPane pane, Viewer3DViewModel vm, WindowCaptureSettings settings, out string? why)
    {
        float pw = (float)pane.Bounds.Width, ph = (float)pane.Bounds.Height;
        var look = Viewer3DVectorExport.VectorLook.Of(settings, grid: true);
        var draw = Viewer3DVectorExport.Prepare(vm, pw, ph, look, out why);
        if (draw is null) return null;
        bool outlines = settings.Outlines;
        var variant = CircuitRF.Render.ThemeService.CurrentVariant;
        return ct =>
        {
            var lines = draw(ct);
            lines = lines with { Chrome = null, Style = lines.Style with { TextAsPaths = outlines, Variant = variant } };
            using var recorder = new SKPictureRecorder();
            var canvas = recorder.BeginRecording(new SKRect(0, 0, pw, ph));
            canvas.Scale(pw / lines.Width, ph / lines.Height);
            lines.Draw(canvas);
            return recorder.EndRecording();
        };
    }

    // ── Reporting ────────────────────────────────────────────────────────────

    private static string Describe(WindowCaptureSettings settings, WindowCapturePayload payload, List<string> notes)
    {
        string text;
        if (settings.IsBitmap)
            text = $"Copied the window as a bitmap ({Math.Ceiling(payload.Width * WindowCaptureDocument.PngScale):0} × {Math.Ceiling(payload.Height * WindowCaptureDocument.PngScale):0} pixels).";
        else if (settings.Format == WindowCaptureFormat.Emf) text = "Copied the window as EMF.";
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
    /// <param name="posted">The progress row already says it, so the Messages panel is not told twice.</param>
    /// <param name="saveAction">A copy's Save to File…, the button on its row.</param>
    private static void Report(TopLevel window, string text, bool error, bool posted, Func<Task>? saveAction = null)
    {
        var sink = posted ? null : Views.WorkspaceLocator.For(window)?.Messages;
        if (error) sink?.Warning(text);
        else if (saveAction is not null) sink?.PostAction(MessageLevel.Info, text, WindowCaptureSnapshot.SaveLabel, saveAction);
        else sink?.Info(text);

        var toasts = Toasts.GetValue(window, w => new WindowNotificationManager(w)
        {
            Position = NotificationPosition.BottomRight,
            MaxItems = 1,
        });
        toasts.Show(new Notification(error ? "Not copied" : "Window copied", text,
                                     error ? NotificationType.Warning : NotificationType.Success, TimeSpan.FromSeconds(4)));
    }
}

/// <summary>
/// Every scroller of a window and its offset, taken the instant Copy Window is asked for. A copy can take seconds with the window
/// live, and meanwhile the Messages panel scrolls to its newest row (its own progress row among them) and anything else may move;
/// the copy is of the window as it was asked for, so the recording puts each offset back and returns it after.
/// </summary>
public sealed class ScrollSnapshot
{
    private readonly List<(ScrollViewer Viewer, Vector Offset)> _offsets;

    private ScrollSnapshot(List<(ScrollViewer, Vector)> offsets) => _offsets = offsets;

    /// <summary>The offsets now. UI thread.</summary>
    public static ScrollSnapshot Take(TopLevel window)
        => new([.. window.GetVisualDescendants().OfType<ScrollViewer>().Select(v => (v, v.Offset))]);

    /// <summary>Each scroller still in the window at its offset then; disposing the scope returns it to its offset now. UI thread.</summary>
    public IDisposable Apply()
    {
        var now = new List<(ScrollViewer, Vector)>();
        foreach (var (viewer, offset) in _offsets)
        {
            if (!viewer.IsAttachedToVisualTree() || viewer.Offset == offset) continue;
            now.Add((viewer, viewer.Offset));
            viewer.Offset = offset;
        }
        return new Undo(now);
    }

    private sealed class Undo(List<(ScrollViewer Viewer, Vector Offset)> now) : IDisposable
    {
        public void Dispose()
        {
            foreach (var (viewer, offset) in now) viewer.Offset = offset;
            now.Clear();
        }
    }
}
