// Copy Window ▸ Save to File…: the button on a copy's Messages row writes THAT copy to a file, in the format it was copied in.
//
// Each successful copy keeps what it put on the clipboard (only the part the file needs: the PNG for a bitmap copy, the SVG or PDF
// for those, the outlined SVG an EMF is built from), held by its own row's button. So it does not matter what is on the clipboard
// now: a user can copy several windows and save each one afterwards. Clearing the Messages panel lets them go.
//
// One format per copy, by design: the file is the picture that was copied, not a re-export of it, so the picker offers that format
// alone.

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Dock.Model.Controls;
using Dock.Model.Core;
using CircuitRF.Ui.Clipboard;
using CircuitRF.Ui.Messages;

namespace CircuitRF.Ui.Capture;

/// <summary>One Copy Window's picture, kept for Save to File…: its format, its content and where it came from.</summary>
public sealed class WindowCaptureSnapshot
{
    /// <summary>The caption of the button on the copy's Messages row.</summary>
    public const string SaveLabel = "Save to File…";

    private readonly byte[]? _bytes;
    private readonly string? _emfSvg;
    private readonly float _width, _height;

    private WindowCaptureSnapshot(WindowCaptureFormat format, byte[]? bytes, string? emfSvg, float width, float height,
                                  string title)
    {
        Format = format;
        _bytes = bytes;
        _emfSvg = emfSvg;
        _width = width;
        _height = height;
        Title = title;
    }

    /// <summary>The format the window was copied in, and the only one it is saved in.</summary>
    public WindowCaptureFormat Format { get; }

    /// <summary>What the copy is named after (<see cref="NameFor"/>), which the suggested file name is.</summary>
    public string Title { get; }

    /// <summary>What <paramref name="payload"/> holds in <paramref name="format"/>; the rest of it (the PNG fallback beside a
    /// vector format) is not kept.</summary>
    public static WindowCaptureSnapshot Of(WindowCapturePayload payload, WindowCaptureFormat format, string title)
        => format switch
        {
            WindowCaptureFormat.Bitmap => new(format, payload.Png, null, payload.Width, payload.Height, title),
            WindowCaptureFormat.Pdf    => new(format, payload.Pdf, null, payload.Width, payload.Height, title),
            WindowCaptureFormat.Emf    => new(format, null, payload.EmfSvg, payload.Width, payload.Height, title),
            _                          => new(format, payload.Svg is { } svg ? System.Text.Encoding.UTF8.GetBytes(svg) : null,
                                              null, payload.Width, payload.Height, title),
        };

    /// <summary>The file type's name, as the picker lists it.</summary>
    public string TypeName => Format switch
    {
        WindowCaptureFormat.Bitmap => "PNG image",
        WindowCaptureFormat.Pdf    => "PDF",
        WindowCaptureFormat.Emf    => "EMF (Enhanced Metafile)",
        _                          => "SVG",
    };

    /// <summary>The file's extension, without the dot.</summary>
    public string Extension => Format switch
    {
        WindowCaptureFormat.Bitmap => "png",
        WindowCaptureFormat.Pdf    => "pdf",
        WindowCaptureFormat.Emf    => "emf",
        _                          => "svg",
    };

    /// <summary>
    /// What a copy of <paramref name="window"/> is named after: the tab name of the document that has focus in it, else the window's
    /// title; either without the unsaved mark. Read when the copy is asked for. UI thread.
    /// </summary>
    public static string NameFor(TopLevel window)
    {
        var root = window is Dock.Avalonia.Controls.HostWindow host
            ? host.Window?.Layout
            : window.GetVisualDescendants().OfType<Dock.Avalonia.Controls.DockControl>().Select(d => d.Layout).OfType<IRootDock>().FirstOrDefault();
        return NameFor(root, (window as Window)?.Title);
    }

    /// <summary>As above, from the window's dock layout (null for a window with none, such as a dialog) and its title.</summary>
    public static string NameFor(IRootDock? root, string? windowTitle)
    {
        string? name = root?.FocusedDockable is IDocument document and not ITool ? document.Title : null;
        if (string.IsNullOrWhiteSpace(name)) name = windowTitle;
        name = name?.Trim() ?? "";
        string unsaved = CircuitRF.Ui.ViewModels.WorkspaceViewModel.DirtyMark.Trim();
        if (name.StartsWith(unsaved, StringComparison.Ordinal)) name = name[unsaved.Length..].Trim();
        return name.Length == 0 ? "circuitRF" : name;
    }

    /// <summary>The name the picker suggests: <see cref="Title"/>, with only the characters a file name cannot hold changed
    /// to '-'. Without its extension: the picker appends DefaultExtension itself, and both spelled it twice
    /// (SuggestedFileNameGateTests).</summary>
    public string SuggestedName
    {
        get
        {
            var invalid = Path.GetInvalidFileNameChars().Concat(['/', '\\', ':', '*', '?', '"', '<', '>', '|']).ToHashSet();
            string name = new string([.. Title.Select(c => invalid.Contains(c) ? '-' : c)]).Trim();
            return name.Length == 0 ? "circuitRF" : name;
        }
    }

    /// <summary>The file's bytes, exactly as copied; null when they could not be made (an EMF off Windows, or a metafile GDI+
    /// could not build).</summary>
    public byte[]? Bytes()
    {
        if (Format != WindowCaptureFormat.Emf) return _bytes;
        if (_emfSvg is not { Length: > 0 } svg || !OperatingSystem.IsWindows()) return null;
        return WindowsClipboard.WindowCaptureEmfBytes(svg, _width, _height);
    }

    // The folder the last copy was saved in, this session: saving several copies one after another starts each where the last went.
    private static IStorageFolder? _lastFolder;

    /// <summary>Asks where to save, over <paramref name="owner"/>, and writes the copy there; the outcome goes to
    /// <paramref name="messages"/>. Nothing is written when the picker is cancelled.</summary>
    public async Task SaveAsync(TopLevel owner, IMessageSink? messages)
    {
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save Window Copy",
            SuggestedFileName = SuggestedName,
            SuggestedStartLocation = _lastFolder,
            DefaultExtension = Extension,
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType(TypeName) { Patterns = [$"*.{Extension}"] }],
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        try { _lastFolder = await file.GetParentAsync(); }
        catch (Exception) { /* only the next picker's start folder */ }

        try
        {
            if (Bytes() is not { } bytes)
            {
                messages?.Warning($"The window copy could not be saved: its {TypeName} could not be written.");
                return;
            }
            await File.WriteAllBytesAsync(path, bytes);
            messages?.Success($"Saved the window copy as {Path.GetFileName(path)}.", path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            messages?.Warning($"The window copy could not be saved: {e.Message}", path);
        }
    }
}
