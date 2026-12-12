using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.Views.Dialogs;

namespace CircuitRF.Ui.ViewModels;

/// <summary>
/// <b>Save As Cell in New Workspace…</b> and <b>Save As View in New Workspace…</b> — on a document tab's menu and on the
/// Project Tree's cell and view rows. A name and a location are asked; <see cref="NewWorkspaceFromCell"/> makes the
/// workspace with the cell (or the one view) and the files it needs; the new workspace opens in a window of its own and
/// takes focus. Nothing here decides which files travel: that is the Design-side function's, so a headless caller makes
/// the same workspace.
///
/// <para><b>What is open is what is copied</b>, as Duplicate Cell does: an open schematic or layout with unsaved edits is
/// written over its copy (<see cref="CellDuplicate.WriteOpenEdits"/>), and the original stays open, dirty and untouched.</para>
/// </summary>
public partial class WorkspaceViewModel
{
    /// <summary>The file a tab's Save As … in New Workspace items act on: the saveable document's own path, else any
    /// file-backed document's (the path Open &lt;view&gt; reads).</summary>
    internal static string? CellViewPathOf(global::Dock.Model.Core.IDockable? dockable)
        => DocumentFilePath(dockable) ?? (dockable as CircuitRF.Ui.Commands.IFileBackedDocument)?.FilePath;

    /// <inheritdoc/>
    public Task SaveToNewWorkspaceAsync(ProjectTree.ProjectTreeNodeViewModel node, NewWorkspaceScope scope)
        => node.IsCell
            ? SaveToNewWorkspaceAsync(null, node.AbsolutePath, NewWorkspaceScope.Cell, null)
            : SaveToNewWorkspaceAsync(node.AbsolutePath, null, scope, null);

    /// <summary>
    /// The gesture, for a view file (<paramref name="viewPath"/>, either scope) or a cell folder (<paramref name="cellDir"/>,
    /// the whole cell). <paramref name="owner"/> parents the dialog — the floating host for a torn-off tab.
    /// </summary>
    internal async Task SaveToNewWorkspaceAsync(string? viewPath, string? cellDir, NewWorkspaceScope scope, Window? owner)
    {
        cellDir ??= NewWorkspaceFromCell.CellDirOf(viewPath);
        if (cellDir is null || CircuitRF.Design.Workspace.WorkspaceRootFinder.WorkspaceDirOf(cellDir) is null)
        {
            Messages.Warning($"'{Path.GetFileName(viewPath ?? cellDir)}' is not a saved view of a cell in a workspace, so there is no cell to save in a new workspace.");
            return;
        }
        var window = owner ?? ResolveOwner(null);
        if (window is null) return;

        string sourceWs = CircuitRF.Design.Workspace.WorkspaceRootFinder.WorkspaceDirOf(cellDir) ?? WorkspaceRootDir ?? cellDir;
        string cellName = Path.GetFileName(cellDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        string suggested = scope == NewWorkspaceScope.View && viewPath is not null
            ? Path.GetFileNameWithoutExtension(viewPath)
            : cellName;
        string title = scope == NewWorkspaceScope.View ? "Save As View in New Workspace" : "Save As Cell in New Workspace";

        var result = await new NewWorkspaceDialog(Path.GetDirectoryName(sourceWs), title, suggested)
            .ShowDialog<NewWorkspaceResult?>(window);
        if (result is null) return;

        if (UnwritableParentRefusal(result.ParentDir, "The workspace was not created") is { } refusal)
        {
            Messages.Error(refusal);
            return;
        }

        NewWorkspaceFromCellResult made;
        try
        {
            made = await Task.Run(() => scope == NewWorkspaceScope.View || viewPath is not null
                ? NewWorkspaceFromCell.Create(viewPath!, scope, result.ParentDir, result.Name)
                : NewWorkspaceFromCell.CreateFromCell(cellDir, result.ParentDir, result.Name));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            Messages.Error($"The workspace was not created: {ex.Message}");
            return;
        }

        var fromEditors = CellDuplicate.WriteOpenEdits(made.Copies, _registry, AllLayoutSessions());

        Messages.Success($"Saved '{(scope == NewWorkspaceScope.View ? suggested : cellName)}' in a new workspace "
                       + $"({made.Copies.Count} file{(made.Copies.Count == 1 ? "" : "s")})", made.WorkspaceDir);
        if (fromEditors.Count > 0)
            Messages.Info($"The copy includes the unsaved edits to {fromEditors.Count} open view(s).");
        if (made.References.Count > 0)
            Messages.Info("Referenced, not copied: " + string.Join("; ", made.References), made.CwsPath);

        App.OpenWorkspaceInNewWindow(made.CwsPath, made.DocumentPath);
    }
}
