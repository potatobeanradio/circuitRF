// File ▸ Open File…: any file, and circuitRF works out what it is.
//
// The per-kind Open entries each filtered to one extension, so a document of a kind without its own entry
// (a .csmith, a .crail, a .c3d) could only be opened from the project tree or a file manager. This is the
// one entry that takes anything. It goes through App.OpenFiles — the dispatcher a file-manager double-click
// uses — so a workspace among the picks is opened first and its documents after it, and everything else
// lands in OpenAnyFile below, which goes one step further than a double-click can: a Touchstone file, an
// interchange file (to its import), a data file, and a sentence for whatever circuitRF cannot read.

using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CircuitRF.Design.Imaging;
using CircuitRF.Design.Layout.Interchange;
using CommunityToolkit.Mvvm.Input;
using RfCore;

namespace CircuitRF.Ui.ViewModels;

public partial class WorkspaceViewModel
{
    /// <summary>File ▸ Open File…: a picker on every file, then <see cref="App.OpenFiles"/> in its menu form.</summary>
    [RelayCommand]
    private async Task OpenFileFromMenu(Window? owner)
    {
        if (ResolveOwner(owner) is not { } window) return;
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title          = "Open",
            AllowMultiple  = true,
            // "All Files" first: whatever the user has, circuitRF looks at it. The second row is a
            // convenience for finding circuitRF's own documents in a crowded folder.
            FileTypeFilter =
            [
                new FilePickerFileType("All Files") { Patterns = ["*.*"] },
                new FilePickerFileType("circuitRF documents") { Patterns = [.. OwnDocumentPatterns] },
            ],
        });
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray();
        if (paths.Length > 0) App.OpenFiles(this, paths, fromMenu: true);
    }

    /// <summary>The documents circuitRF opens as its own, for the picker's second filter.</summary>
    internal static readonly string[] OwnDocumentPatterns =
    [
        "*.cws", "*.crfw", "*.csch", "*.clay", "*.csym", "*.c3d", "*.cdd", "*.cddt", "*.ctech", "*.cmat", "*.cem",
        "*.charm", "*.crail", "*.csmith", "*.cchain", "*.cmc", "*.crlib", "*.wBond",
    ];

    /// <summary>
    /// Opens <paramref name="path"/> however circuitRF can: as a document (<see cref="OpenDocumentByPath"/>), a
    /// Touchstone file in the S-Parameter Viewer, an interchange file through its import, a data file into the
    /// workspace's Known Files. Says so in Messages when it is none of those, or when what it needs — an open
    /// workspace, an active 3D view — is not there.
    /// </summary>
    public void OpenAnyFile(string path)
    {
        string name = Path.GetFileName(path);
        if (!File.Exists(path)) { Messages.Error($"'{path}' is not there."); return; }

        if (OpenDocumentByPath(path)) return;

        var (route, format) = RouteFor(path);
        switch (route)
        {
            case OpenRoute.Touchstone:
                OpenInSParameterViewer(path);
                return;

            case OpenRoute.Step:
                _ = OpenStepFile(path);
                return;

            case OpenRoute.Import:
                switch (format)
                {
                    case InterchangeFormat.Gdsii:
                        Import(ImportGdsiiLibraryCommand, "GDSII", () => ImportStreamLibraryAsync(null, StreamRoute.Gdsii, path));
                        return;
                    case InterchangeFormat.Oasis:
                        Import(ImportOasisGdstkCommand, "OASIS", () => ImportStreamLibraryAsync(null, StreamRoute.OasisGdstk, path),
                               GdstkUnavailableReason);
                        return;
                    case InterchangeFormat.Dxf:
                        Import(ImportDxfLibraryCommand, "DXF", () => ImportDxfLibraryAsync(null, path));
                        return;
                    case InterchangeFormat.Board:
                        Import(ImportBoardCommand, "board", () => ImportBoardAsync(null, path));
                        return;
                    case InterchangeFormat.Gerber:
                        Import(ImportGerberCommand, "Gerber", () => ImportGerberAsync(null, path));
                        return;
                    case InterchangeFormat.Ipc2581:
                        Import(ImportIpc2581Command, "IPC-2581", () => ImportIpc2581Async(null, path));
                        return;
                    case InterchangeFormat.Abl:
                        Import(ImportAblCommand, "ABL", () => ImportSchematicFileAsync(path, null));
                        return;
                }
                break;

            // What File ▸ Import ▸ Data… takes: measured and simulated data, read by Data Displays.
            case OpenRoute.Data:
                if (CurrentWorkspacePath is null)
                {
                    Messages.Warning($"'{name}' is a data file, which circuitRF reads from a workspace's Known Files: open a workspace first.");
                    return;
                }
                AddKnownFile(path);
                Messages.Info($"Added '{name}' to the workspace's Known Files, where a Data Display can read it.", path);
                return;

            // A vector picture, or a document that may hold one: its drawing, when it has the data.
            case OpenRoute.Drawing:
                Import(ImportPictureDrawingCommand, Path.GetExtension(path).TrimStart('.').ToUpperInvariant(), () => ImportPictureDrawingAsync(null, path));
                return;

            case OpenRoute.Picture:
                Messages.Info($"'{name}' is a picture. Tools ▸ Digitise Image… reads a plot or a board from one, and "
                            + "File ▸ Import ▸ Image turns one into a Touchstone file.");
                return;
        }

        Messages.Warning($"circuitRF does not recognise '{name}'.");

        void Import(System.Windows.Input.ICommand command, string format, Func<Task> run, string? unavailable = null)
        {
            if (command.CanExecute(null)) { _ = run(); return; }
            string article = format[0] is 'A' or 'E' or 'I' or 'O' or 'U' ? "an" : "a";
            Messages.Warning(unavailable is not null && CurrentWorkspacePath is not null
                ? $"'{name}' is {article} {format} file. {unavailable}"
                : $"'{name}' is {article} {format} file, which circuitRF imports into a workspace: open a workspace first.");
        }
    }

    /// <summary>Where a file that is not a circuitRF document goes from File ▸ Open File….</summary>
    internal enum OpenRoute { Touchstone, Import, Step, Data, Picture, Drawing, Unknown }

    /// <summary>
    /// Where <paramref name="path"/> goes when <see cref="OpenDocumentByPath"/> has no editor for it — decided
    /// from the file alone, so it can be asked of any path. The interchange formats are
    /// <see cref="InterchangeDetect"/>'s, the rule <c>circuitrf convert</c> infers its source from; a
    /// <c>.clay</c> never arrives here, because it is a document.
    /// </summary>
    internal static (OpenRoute Route, InterchangeFormat? Format) RouteFor(string path)
    {
        if (TouchstoneIO.ParsePortsFromExtension(path) is > 0 || TouchstoneIO.IsVersion2Path(path))
            return (OpenRoute.Touchstone, null);
        if (IsDataFile(path)) return (OpenRoute.Data, null);
        if (RasterImage.Extensions.Contains(Path.GetExtension(path).ToLowerInvariant())) return (OpenRoute.Picture, null);

        if (InterchangeDetect.Detect(path) is { } f && f != InterchangeFormat.Clay)
            return (f == InterchangeFormat.Step ? OpenRoute.Step : OpenRoute.Import, f);

        // A picture whose extension is missing or wrong, by its signature — after the interchange formats,
        // as `circuitrf check` orders it.
        if (RasterImage.DetectFormat(path) is not null) return (OpenRoute.Picture, null);
        return (Design.PictureData.PictureDataReader.CouldHold(path) ? OpenRoute.Drawing : OpenRoute.Unknown, null);
    }

    /// <summary>A STEP file imports into the ACTIVE 3D view; with none, the sentence says how to get one.</summary>
    private async Task OpenStepFile(string path)
    {
        string name = Path.GetFileName(path);
        if (!ImportStepCommand.CanExecute(null) || ActiveC3dEditor() is not { } editor)
        {
            Messages.Warning($"'{name}' is a STEP file, which circuitRF imports into a 3D view. "
                           + (CircuitRF.Ui.ThreeD.GeometryKernelAvailability.DisabledReason("Import STEP") ?? "Open or create one, then open the file again."));
            return;
        }
        if (editor.ImportStepRefusal() is { } refusal) { Messages.Error(refusal); return; }
        if (ResolveOwner(null) is not { } window) return;
        await ShowStepImportAsync(editor, path, window, null);
    }

    private static bool IsDataFile(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return RfCore.Loadpull.LoadpullFiles.Patterns.Any(p => string.Equals(p.TrimStart('*'), ext, StringComparison.OrdinalIgnoreCase))
            || ext is ".npy" or ".ds" or ".mdf" or ".mdif" or ".hzn";
    }
}
