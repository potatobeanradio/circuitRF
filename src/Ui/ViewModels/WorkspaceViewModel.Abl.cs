// File ▸ Import ▸ ABL… and File ▸ Export ▸ ABL… (brief ABL-1 R-abl-71). Picking, prompting and reporting: the read, the
// preview, the import and the export are AblReader's, AblImport's and AblExport's, which `circuitrf convert` calls too.

using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CircuitRF.Design.Interchange.Abl;
using CircuitRF.Design.Schematic;
using CircuitRF.Ui.Messages;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.Views.Dialogs;
using CommunityToolkit.Mvvm.Input;

namespace CircuitRF.Ui.ViewModels;

public partial class WorkspaceViewModel
{
    private static FilePickerFileType AblFileType => new("ABL library (*.xml)") { Patterns = ["*.xml"] };

    [RelayCommand(CanExecute = nameof(CanImportSchematic))]
    private async Task ImportAbl(Window? owner)
    {
        if (CurrentWorkspaceRoot is not { } root || ResolveOwner(owner) is not { } window) return;
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import ABL", AllowMultiple = false,
            FileTypeFilter = [AblFileType, new FilePickerFileType("All files") { Patterns = ["*"] }],
        });
        if (files.Count == 0 || files[0].Path.LocalPath is not { Length: > 0 } path) return;
        await ShowImportAblDialogAsync(window, path, SelectedTreeFolder() ?? root);
    }

    private async Task ShowImportAblDialogAsync(Window owner, string path, string targetFolder)
    {
        var result = await new ImportAblDialog(new ImportAblViewModel(path, targetFolder)).ShowDialog<AblImportResult?>(owner);
        if (result is null) return;
        if (!result.Ok) { Messages.Error($"Import ABL: {result.Refusal}"); return; }
        foreach (string line in result.Messages)
            Messages.Post(line.Contains("connectivity differs", System.StringComparison.Ordinal) ? MessageLevel.Warning : MessageLevel.Info, line);
        _factory.ProjectTreeTool?.Refresh();
        if (result.Cells.Count == 1) OpenOrActivateSchematic(AblImport.SchematicOf(result.Cells[0]));
    }

    private bool CanExportAbl() => ResolveActiveDocumentForCommands() is SchematicDocument;

    [RelayCommand(CanExecute = nameof(CanExportAbl))]
    private async Task ExportAbl(Window? owner)
    {
        if (ResolveActiveDocumentForCommands() is not SchematicDocument doc || ResolveOwner(owner) is not { } window) return;
        string name = doc.FilePath is { Length: > 0 } saved ? Path.GetFileNameWithoutExtension(saved) : "schematic";
        var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export ABL", SuggestedFileName = name, DefaultExtension = "xml", FileTypeChoices = [AblFileType],
        });
        if (file?.Path.LocalPath is not { Length: > 0 } path) return;

        // A copy, as it stands unsaved: the export reads the nets with every part enabled, and the editor keeps its own model.
        var live = doc.ActiveViewModel.EditModel;
        var copy = SchematicPersistence.Deserialize(SchematicPersistence.Serialize(live, name), live.SchematicDirectory).model;
        var result = AblExport.Write([(name, copy, doc.FilePath is { Length: > 0 } of ? AblExport.FolderOf(of) : null)], path);
        if (!result.Ok) { Messages.Error($"Export ABL: {result.Refusal}"); return; }
        Messages.Success(result.Messages[0], path);
        for (int i = 1; i < result.Messages.Count; i++) Messages.Info(result.Messages[i]);
    }
}
