using Avalonia.Controls;
using CircuitRF.Ui.Layout;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.ViewModels.ProjectTree;
using CircuitRF.Ui.Views.Dialogs;
using Dock.Model.Core;

namespace CircuitRF.Ui.ViewModels;

/// <summary>
/// Rename… and Duplicate… on a technology, a material library or a Touchstone file, from the Workspace tree and from a
/// document's tab. <see cref="WorkspaceFileRename"/> does the files; this asks, and brings every OPEN window — this
/// workspace's and any other's — back in step with them.
/// </summary>
public partial class WorkspaceViewModel
{
    /// <inheritdoc/>
    public Task RenameFileAsync(ProjectTreeNodeViewModel node) => RenameFileAsync(node.AbsolutePath, null);

    /// <inheritdoc/>
    public Task DuplicateFileAsync(ProjectTreeNodeViewModel node) => DuplicateFileAsync(node.AbsolutePath, null);

    /// <summary>The file a document tab's Rename… and Duplicate… act on, or null when they are not offered there: only a
    /// technology or a material library is a document of its own, and only one this workspace can rename.</summary>
    internal static string? RenamableTabFile(IDockable? dockable)
    {
        if (dockable is not (TechDocument or MaterialsDocument)) return null;
        if ((dockable as Commands.IFileBackedDocument)?.FilePath is not { Length: > 0 } path) return null;
        return WorkspaceOf(dockable)?.CurrentWorkspaceRoot is { } root
            && WorkspaceFileRename.WhyNotOurs(path, root, "renamed") is null ? path : null;
    }

    internal async Task RenameFileAsync(string path, Window? owner)
    {
        if (CurrentWorkspaceRoot is not { } root) return;
        path = Path.GetFullPath(path);
        string oldName = Path.GetFileName(path);

        if (WorkspaceFileRename.WhyNotRename(path, root) is { } why) { Messages.Warning(why); return; }

        var window = ResolveOwner(owner);
        if (window is null) return;

        string stem  = Path.GetFileNameWithoutExtension(path);
        string? typed = await new InputNameDialog($"Rename {oldName}", $"New name ({Path.GetExtension(path)}):", stem)
            .ShowDialog<string?>(window);
        if (typed is null) return;
        typed = WorkspaceFileRename.StemOf(typed, path);
        string newPath = WorkspaceFileRename.Sibling(path, typed);
        string newName = Path.GetFileName(newPath);
        if (typed == stem) return;
        if (NameValidator.Validate(typed) is { } invalid) { Messages.Error($"Invalid name: {invalid}"); return; }
        if (File.Exists(newPath) && !string.Equals(path, newPath, StringComparison.OrdinalIgnoreCase))
        {
            Messages.Error($"'{newName}' already exists.");
            return;
        }

        // Every window holding a document that may name the file: what is written below is the files on disk, and the
        // documents are read back from them, so an unsaved edit has to be settled first — in the other windows too.
        foreach (var vm in OpenWorkspaces())
            if (vm.HasAnyDirtyWork()
                && (ReferenceEquals(vm, this) ? window : Views.WorkspaceLocator.WindowFor(vm)) is { } host
                && !await vm.PromptSaveBeforeClose(host, $"renaming '{oldName}'"))
                return;

        await RenameFileToAsync(path, newPath);
    }

    /// <summary>
    /// The rename itself, with nothing left to ask. <b>No open document is dirtied by it</b>: a reference is changed in the
    /// file and the document is read back from there, never edited in memory, so a tab that was clean stays clean.
    /// </summary>
    internal async Task RenameFileToAsync(string path, string newPath)
    {
        if (CurrentWorkspaceRoot is not { } root) return;
        string oldName = Path.GetFileName(path), newName = Path.GetFileName(newPath);
        var windows = OpenWorkspaces();

        WorkspaceFileRename.Plan plan;
        MoveRewriteResult result;
        try
        {
            plan = WorkspaceFileRename.Prepare(path, [root, .. OtherOpenWorkspaceRoots()]);

            // These tools keep their document in a window of their own and would write the old name back.
            if (plan.Referrers.FirstOrDefault(OpenInItsOwnWindow) is { } held)
            {
                Messages.Warning($"'{Path.GetFileName(held)}' uses '{oldName}' and is open in its own window. Close it, then rename.");
                return;
            }
            result = WorkspaceFileRename.Rename(plan, newPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Messages.Error($"Rename failed: {ex.Message}");
            return;
        }

        NoteWorkspaceWrite();
        foreach (string failure in result.Failures) Messages.Warning($"Reference not updated: {failure}");
        foreach (var vm in windows) await vm.FollowRenamedFile(path, newPath, result.RewrittenFiles);
        Views.SParameters.SParameterViewerWindow.FollowRename(path, newPath);

        int n = result.RewrittenFiles.Count;
        Messages.Success(n == 0 ? $"Renamed '{oldName}' to '{newName}'."
                                : $"Renamed '{oldName}' to '{newName}'; updated {n} file{(n == 1 ? "" : "s")} that use{(n == 1 ? "s" : "")} it.",
                         newPath);
    }

    internal async Task DuplicateFileAsync(string path, Window? owner)
    {
        if (CurrentWorkspaceRoot is not { } root) return;
        path = Path.GetFullPath(path);
        string oldName = Path.GetFileName(path);
        if (!File.Exists(path)) { Messages.Warning($"'{oldName}' is not there any more."); return; }
        if (WorkspaceFileRename.WhyNotOurs(path, root, "duplicated") is { } why) { Messages.Warning(why); return; }

        var window = ResolveOwner(owner);
        if (window is null) return;

        string? typed = await new InputNameDialog($"Duplicate {oldName}", $"New name ({Path.GetExtension(path)}):",
                                                  WorkspaceFileRename.CopyStem(path)).ShowDialog<string?>(window);
        if (typed is null) return;
        typed = WorkspaceFileRename.StemOf(typed, path);
        if (NameValidator.Validate(typed) is { } invalid) { Messages.Error($"Invalid name: {invalid}"); return; }
        string newPath = WorkspaceFileRename.Sibling(path, typed);

        string? unsaved = OpenDocumentAnywhere(path) switch
        {
            TechDocument      { IsDirty: true } t => TechPersistence.Serialize(t.ViewModel.Working),
            MaterialsDocument { IsDirty: true } m => m.ViewModel.SnapshotJson(),
            _                                     => null,
        };

        try { WorkspaceFileRename.Duplicate(path, newPath, unsaved); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Messages.Error($"Duplicate failed: {ex.Message}");
            return;
        }

        NoteWorkspaceWrite();
        if (IsKnownFile(path)) AddKnownFile(newPath);   // refreshes the tree and the open displays' source lists itself
        else RefreshAfterFileNames();
        if (unsaved is not null) Messages.Info($"The copy includes the unsaved edits to '{oldName}'.");
        Messages.Success("Duplicated", newPath);
    }

    /// <summary>This window's workspace first, then every other one open in this process.</summary>
    private List<WorkspaceViewModel> OpenWorkspaces()
        => [this, .. Views.WorkspaceLocator.AllWindows().Select(w => w.DataContext).OfType<WorkspaceViewModel>()
                          .Where(vm => !ReferenceEquals(vm, this)).Distinct()];

    private static bool OpenInItsOwnWindow(string file)
        => Views.RailRf.RailRfWindow.ViewModelFor(file) is not null
        || Views.ModelComposer.ModelComposerWindow.IsOpen(file)
        || Views.Chain.ChainBudgetWindow.IsOpen(file);

    private bool IsKnownFile(string path)
    {
        if (CurrentWorkspacePath is not { } cwsPath || CurrentWorkspaceRoot is not { } root) return false;
        try
        {
            return WorkspacePersistence.LoadFromFile(cwsPath).KnownFiles
                .Any(k => string.Equals(Path.GetFullPath(WorkspaceRefs.Resolve(k, root)), path, StringComparison.OrdinalIgnoreCase));
        }
        catch { return false; }   // an unreadable .cws is reported where it is opened
    }

    /// <summary>
    /// Brings this window in step with a renamed file: the caches keyed by its path, the orphan-technology choices naming
    /// it, its own tab (which reopens at the new name) and every open document whose stored reference was rewritten.
    /// </summary>
    private async Task FollowRenamedFile(string oldPath, string newPath, IReadOnlyList<string> rewritten)
    {
        foreach (var (key, choice) in _sessionTechOverrides.ToList())
            if (string.Equals(choice.Path, oldPath, StringComparison.OrdinalIgnoreCase))
                _sessionTechOverrides[key] = choice with { Path = newPath };

        bool library = Path.GetExtension(oldPath).Equals(MaterialLibraryPersistence.Extension, StringComparison.OrdinalIgnoreCase);
        if (library) _techCache.ClearLiveLibrary(oldPath);

        await ReloadDocumentsAt([oldPath, newPath, .. rewritten],
            p => string.Equals(Path.GetFullPath(p), oldPath, StringComparison.OrdinalIgnoreCase) ? newPath : p);

        // A document with no technology of its own follows the workspace default, whose name is what changed: nothing in
        // the document was rewritten, so nothing above reached it.
        if (library || Path.GetExtension(oldPath).Equals(".ctech", StringComparison.OrdinalIgnoreCase)) RefreshAllOpenLayoutTech();
        RefreshAfterFileNames();
    }

    private void RefreshAfterFileNames()
    {
        _factory.ProjectTreeTool?.Refresh();
        foreach (var lib in OpenDataDisplayLibraries()) lib.RefreshAvailableDataSources();
    }
}
