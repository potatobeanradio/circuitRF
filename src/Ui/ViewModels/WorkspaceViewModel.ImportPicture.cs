using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CircuitRF.Design.Layout;
using CircuitRF.Design.PictureData;
using CircuitRF.Ui.Views.Dialogs;
using CommunityToolkit.Mvvm.Input;

namespace CircuitRF.Ui.ViewModels;

/// <summary>
/// File ▸ Import ▸ Drawing from Picture… (docs/briefs/brief-vector-picture-data.md VPD-4). Asks for the file, and for the picture
/// when a document holds several; the reading and the rebuilding are <see cref="PictureDataReader"/>'s, <see cref="PictureLayoutImport"/>'s,
/// <see cref="PictureSchematicImport"/>'s and <see cref="PictureThreeDImport"/>'s, which <c>circuitrf convert</c> calls too.
/// </summary>
public partial class WorkspaceViewModel
{
    private const string ImportPictureName = "Import Drawing";

    private bool CanImportPictureDrawing() => CurrentWorkspacePath is not null;

    [RelayCommand(CanExecute = nameof(CanImportPictureDrawing))]
    private async Task ImportPictureDrawing(Window? owner)
    {
        if (ResolveOwner(owner) is not { } window) return;
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = ImportPictureName, AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Pictures and documents")
                    { Patterns = ["*.svg", "*.pdf", "*.emf", "*.pptx", "*.docx", "*.xlsx", "*.odp", "*.odt", "*.key", "*.pages", "*.numbers"] },
                new FilePickerFileType("All files") { Patterns = ["*"] },
            ],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) await ImportPictureDrawingAsync(window, path);
    }

    internal async Task ImportPictureDrawingAsync(Window? owner, string path)
    {
        if (CurrentWorkspaceRoot is not { } root || ResolveOwner(owner) is not { } window) return;
        var read = await Task.Run(() => PictureDataReader.ReadFile(path));
        if (read.Refusal is { } refusal) { Messages.Error($"{ImportPictureName}: {refusal}", path); return; }
        var picture = read.Pictures.Count == 1 ? read.Pictures[0] : await PictureChooserDialog.ShowAsync(window, read.Pictures);
        if (picture is null) return;

        string folder = SelectedTreeFolder() ?? root;
        var techRes = ResolveTechFor(null, null);   // the workspace's own, as every layout import's
        PictureImportResult made;
        try
        {
            made = await Task.Run(() => picture.Drawing.IsLayout
                ? PictureLayoutImport.Import(picture.Drawing, folder, picture.Name, techRes.Tech,
                    rows => Dispatcher.UIThread.InvokeAsync(() => ResolveImportLayerMappingAsync(window, "Picture", techRes.Tech, rows)).GetAwaiter().GetResult()
                                is { } settled ? LayoutLayerMapping.BuildChoices(settled) : null)
                : picture.Drawing.IsThreeD ? PictureThreeDImport.Import(picture.Drawing, folder, picture.Name, techRes.Tech, root)
                : PictureSchematicImport.Import(picture.Drawing, folder, picture.Name, root));
        }
        catch (System.Exception ex) when (ex is IOException or System.UnauthorizedAccessException or InvalidDataException)
        {
            Messages.Error($"{ImportPictureName}: {ex.Message}", path);
            return;
        }
        if (made.Cancelled) { Messages.Info($"{ImportPictureName} cancelled: nothing was created."); return; }

        foreach (string note in made.Notes) Messages.Info(note, made.ViewPath);
        foreach (string warning in made.Warnings) Messages.Warning(warning, made.ViewPath);
        ApplyImportToTechnology(techRes, made.LayersToAdd, stackup: null);
        if (made.MaterialsToAdd.Count > 0)
        {
            string names = FormatTruncatedNameList([.. made.MaterialsToAdd.Select(m => m.Name)]);
            string? why = techRes is { Tech: { } tech, ResolvedPath: { } techPath } ? AddMaterialsTo(tech, techPath, made.MaterialsToAdd)
                                                                                    : "the workspace has no technology.";
            FlushPendingTechLive();   // before the view opens, or it is checked against the technology without them
            if (why is null) Messages.Info($"Added to the technology, which is now unsaved: {names}.", made.ViewPath);
            else Messages.Warning($"Materials not added ({names}): {why}", made.ViewPath);
        }
        _factory.ProjectTreeTool?.Refresh();
        Messages.Success($"Imported the drawing in \"{Path.GetFileName(path)}\" as {FormatTruncatedNameList([.. made.CreatedCellDirs.Select(Path.GetFileName)])}.", made.ViewPath);
        if (picture.Drawing.IsLayout) OpenPrimaryLayoutIfResolvable(made.CellDir!);
        else if (picture.Drawing.IsThreeD) OpenOrActivateC3dEditor(made.ViewPath!);
        else OpenOrActivateSchematic(made.ViewPath!);
    }
}
