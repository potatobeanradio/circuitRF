using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.Input;
using CircuitRF.Design.Schematic.Import;
using CircuitRF.Ui.Views.Dialogs;

namespace CircuitRF.Ui.ViewModels;

/// <summary>
/// File ▸ Import ▸ Netlist…. <b>No conversion here</b>: which netlist a file is, its reading and its drawing are
/// <see cref="NetlistImport"/>'s. What is here is picking, naming and reporting.
/// </summary>
public partial class WorkspaceViewModel
{
    private const string ImportNetlistCommandName = "Import Netlist";

    /// <summary>Into the tree's selected folder, else the workspace root, as Import Schematic goes.</summary>
    [RelayCommand(CanExecute = nameof(CanImportSchematic))]
    private async Task ImportNetlist(Window? owner)
    {
        if (CurrentWorkspaceRoot is not { } root) return;
        var window = ResolveOwner(owner);
        if (window is null) return;
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = ImportNetlistCommandName,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Netlists") { Patterns = [.. NetlistImport.FileExtensions.SelectMany(e => new[] { "*" + e, "*" + e.ToUpperInvariant() })] },
                new FilePickerFileType("All files") { Patterns = ["*"] },
            ],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        string folder = SelectedTreeFolder() ?? root;

        var read = await Task.Run(() => NetlistImport.Read(path));
        if (!read.Ok) { Messages.Error($"{ImportNetlistCommandName}: {read.Refusal}", path); return; }

        // Definitions and no circuit of their own: which to build is a choice, and Model or Subcircuit… already asks it.
        if (read.Kind == NetlistFileKind.SpiceLibrary)
        {
            await CreateCellsFromSpiceDefinitionsAsync(path, placeholders: true);
            return;
        }

        string? name = read.SuggestedName;
        do
        {
            name = await new InputNameDialog(ImportNetlistCommandName, "Cell name:", name).ShowDialog<string?>(window);
            if (name is null) return;
            if (SchematicImport.CellNameRefusal(folder, name) is not { } bad) break;
            Messages.Error($"{ImportNetlistCommandName}: {bad}");
        }
        while (true);

        ReportNetlistImport(await Task.Run(() => NetlistImport.Import(read, folder, name)), path);
    }

    /// <summary>What was made, what could not be, each unrecognised component as a warning, then the new schematic opens.</summary>
    internal void ReportNetlistImport(NetlistImportResult result, string sourcePath)
    {
        if (result.Refusal is { } refusal)
        {
            Messages.Error($"{ImportNetlistCommandName}: {refusal}", sourcePath);
            foreach (string line in result.Warnings) Messages.Warning(line, sourcePath);
            return;
        }
        foreach (string line in result.Notes) Messages.Info(line, result.SchematicPath);
        foreach (string line in result.Warnings) Messages.Warning(line, result.SchematicPath);
        Messages.Success($"Imported {Path.GetFileName(sourcePath)}"
            + (result.Warnings.Count > 0 ? $" with {result.Warnings.Count} warning(s)" : ""), result.SchematicPath);
        _factory.ProjectTreeTool?.Refresh();
        if (result.SchematicPath is { } schematic) OpenOrActivateSchematic(schematic);
    }
}
