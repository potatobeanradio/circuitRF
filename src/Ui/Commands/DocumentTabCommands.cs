using CommunityToolkit.Mvvm.Input;
using Dock.Model.Core;
using CircuitRF.Ui.ViewModels;

namespace CircuitRF.Ui.Commands;

/// <summary>
/// Commands for circuitRF's own entries in the document tab-strip context menu
/// (<c>Styles/DocumentTabContextMenu.axaml</c>).
///
/// Static, and parameterized by the dockable itself, on purpose. The menu is one shared
/// <see cref="Avalonia.Controls.ContextMenu"/> instance whose DataContext is whichever
/// <c>IDockable</c> was right-clicked, and a torn-off document lives in a floating host window
/// whose DataContext is NOT the WorkspaceViewModel — so routing through
/// <c>$parent[DockControl].DataContext</c> would work in the main window and quietly do nothing in
/// a floating one.
/// </summary>
public static class DocumentTabCommands
{
    /// <summary>Platform-correct label, bound by the menu item via <c>x:Static</c>.</summary>
    public static string RevealLabel => FileReveal.Label;

    /// <summary>
    /// Reveals the right-clicked document's file. The parameter is the dockable (the menu's own
    /// DataContext); a document that is not file-backed, or is still a scratch document, is a
    /// no-op — the menu item hides itself in that case rather than showing as disabled.
    /// </summary>
    public static IRelayCommand<object?> Reveal { get; } = new RelayCommand<object?>(
        dockable => FileReveal.Reveal((dockable as IFileBackedDocument)?.FilePath));

    /// <summary>Copy Path — the folder holding the right-clicked document's file, onto the clipboard.
    /// Hidden, like <see cref="Reveal"/>, on a document with no file.</summary>
    public static IAsyncRelayCommand<object?> CopyPath { get; } = new AsyncRelayCommand<object?>(
        dockable => PathClipboard.CopyAsync((dockable as IFileBackedDocument)?.FilePath, full: false),
        AsyncRelayCommandOptions.AllowConcurrentExecutions);

    /// <summary>Copy Full Path — the right-clicked document's file path, onto the clipboard.</summary>
    public static IAsyncRelayCommand<object?> CopyFullPath { get; } = new AsyncRelayCommand<object?>(
        dockable => PathClipboard.CopyAsync((dockable as IFileBackedDocument)?.FilePath, full: true),
        AsyncRelayCommandOptions.AllowConcurrentExecutions);

    /// <summary>Reveal in Workspace Tree — the Workspace Tree takes focus with the right-clicked document's row expanded
    /// to, selected and scrolled into sight. Hidden on a document that is not a file of the workspace's tree. The
    /// workspace is resolved from the dockable, as <see cref="Save"/>'s is, so a floating tab reveals into its own
    /// workspace's tree.</summary>
    public static IRelayCommand<object?> RevealInTree { get; } = new RelayCommand<object?>(
        dockable =>
        {
            if (dockable is IDockable d && WorkspaceViewModel.WorkspaceOf(d) is { } workspace)
                workspace.RevealInWorkspaceTree(d);
        });

    /// <summary>Open Schematic / Open Symbol / Open Layout / Open 3D View — the primary view of that kind of the cell the
    /// right-clicked document belongs to. Each hides when the cell has no such primary, or when it is the document's own
    /// view (<see cref="WorkspaceViewModel.RelatedViewPath(IDockable?, ViewType)"/>).</summary>
    public static IRelayCommand<object?> OpenSchematic { get; } = OpenRelated(ViewType.Schematic);
    public static IRelayCommand<object?> OpenSymbol    { get; } = OpenRelated(ViewType.Symbol);
    public static IRelayCommand<object?> OpenLayout    { get; } = OpenRelated(ViewType.Layout);
    public static IRelayCommand<object?> OpenThreeD    { get; } = OpenRelated(ViewType.ThreeD);

    /// <summary>Create Schematic / Symbol / Layout / 3D View: the tree's New &lt;view&gt; on the right-clicked document's cell,
    /// shown where the cell has no file of that view (<see cref="WorkspaceViewModel.CreatableViewCell(IDockable?, ViewType)"/>).</summary>
    public static IRelayCommand<object?> CreateSchematic { get; } = CreateRelated(ViewType.Schematic);
    public static IRelayCommand<object?> CreateSymbol    { get; } = CreateRelated(ViewType.Symbol);
    public static IRelayCommand<object?> CreateLayout    { get; } = CreateRelated(ViewType.Layout);
    public static IRelayCommand<object?> CreateThreeD    { get; } = CreateRelated(ViewType.ThreeD);

    /// <summary>New Empty 3D View / New 3D View from Layout on a layout tab: the Workspace Tree's New ▸ 3D View and New 3D
    /// View from Layout on the layout's cell.</summary>
    public static IRelayCommand<object?> NewEmptyThreeD { get; } = NewThreeD(fromLayout: false);
    public static IRelayCommand<object?> NewThreeDFromLayout { get; } = NewThreeD(fromLayout: true);

    private static IRelayCommand<object?> NewThreeD(bool fromLayout) => new RelayCommand<object?>(
        dockable =>
        {
            if (dockable is IDockable d && WorkspaceViewModel.WorkspaceOf(d) is { } workspace)
                _ = workspace.NewThreeDViewFromLayoutTabAsync(d, fromLayout);
        });

    /// <summary>Create EM Setup / View EM Setup on a layout tab: the layout toolbar's EM button, for the right-clicked layout.</summary>
    public static IRelayCommand<object?> LayoutEmSetup { get; } = new RelayCommand<object?>(
        dockable =>
        {
            if (dockable is IDockable d && WorkspaceViewModel.WorkspaceOf(d) is { } workspace)
                workspace.OpenOrCreateLayoutEmSetup(d);
        });

    private static IRelayCommand<object?> CreateRelated(ViewType view) => new RelayCommand<object?>(
        dockable =>
        {
            if (dockable is IDockable d && WorkspaceViewModel.WorkspaceOf(d) is { } workspace)
                _ = workspace.CreateRelatedViewAsync(d, view);
        });

    private static IRelayCommand<object?> OpenRelated(ViewType view) => new RelayCommand<object?>(
        dockable =>
        {
            if (dockable is IDockable d && WorkspaceViewModel.WorkspaceOf(d) is { } workspace)
                workspace.OpenRelatedView(d, view);
        });

    /// <summary>
    /// Saves the right-clicked document — the tab it was invoked on, never the active one, which is
    /// the whole difference between this and File ▸ Save.
    ///
    /// <para>Both save commands resolve the workspace from the DOCKABLE
    /// (<see cref="WorkspaceViewModel.WorkspaceOf"/>) for the same reason
    /// <see cref="Reveal"/> takes the dockable: a torn-off document's window has the document as its
    /// DataContext, so anything routed through the visual tree works docked and quietly does nothing
    /// floating. Nothing is written here — every route is the one File ▸ Save already uses; see
    /// <c>WorkspaceViewModel.TabSave.cs</c>.</para>
    ///
    /// <para><b><c>AllowConcurrentExecutions</c> is what keeps the item permanently enabled</b>, and
    /// that is the point rather than a side effect. An <c>AsyncRelayCommand</c> otherwise reports
    /// <c>CanExecute</c> false while it runs, and the shared menu is re-parented and re-DataContexted
    /// between right-clicks — a missed <c>CanExecuteChanged</c> would leave Save greyed on a dirty
    /// document with nothing on screen to say why. The two states a gate would have expressed are
    /// reported instead, by the route, in words.</para>
    /// </summary>
    public static IAsyncRelayCommand<object?> Save { get; } = new AsyncRelayCommand<object?>(
        async dockable =>
        {
            if (dockable is IDockable d && WorkspaceViewModel.WorkspaceOf(d) is { } workspace)
                await workspace.SaveFromTabAsync(d);
        },
        AsyncRelayCommandOptions.AllowConcurrentExecutions);

    /// <summary>Writes the right-clicked document to a file the user picks, and follows it there.
    /// Offered on every document kind that can BE followed to a new file — see
    /// <see cref="WorkspaceViewModel.HasSaveAsRoute"/> for the one saveable kind that cannot.</summary>
    public static IAsyncRelayCommand<object?> SaveAs { get; } = new AsyncRelayCommand<object?>(
        async dockable =>
        {
            if (dockable is IDockable d && WorkspaceViewModel.WorkspaceOf(d) is { } workspace)
                await workspace.SaveAsFromTabAsync(d);
        },
        AsyncRelayCommandOptions.AllowConcurrentExecutions);

    /// <summary>Duplicate… — a copy of the right-clicked document's file, with a new name in the same folder.</summary>
    public static IAsyncRelayCommand<object?> DuplicateFile { get; } = new AsyncRelayCommand<object?>(
        dockable => OnFile(dockable, (workspace, path, owner) => workspace.DuplicateFileAsync(path, owner)),
        AsyncRelayCommandOptions.AllowConcurrentExecutions);

    /// <summary>Rename… — the right-clicked document's file, and every reference to it in the open workspaces.</summary>
    public static IAsyncRelayCommand<object?> RenameFile { get; } = new AsyncRelayCommand<object?>(
        dockable => OnFile(dockable, (workspace, path, owner) => workspace.RenameFileAsync(path, owner)),
        AsyncRelayCommandOptions.AllowConcurrentExecutions);

    private static async Task OnFile(object? dockable, Func<WorkspaceViewModel, string, Avalonia.Controls.Window?, Task> act)
    {
        if (dockable is IDockable d && WorkspaceViewModel.WorkspaceOf(d) is { } workspace
            && WorkspaceViewModel.RenamableTabFile(d) is { } path)
            await act(workspace, path, workspace.HostWindowOf(d));
    }

    /// <summary>Save As Cell in New Workspace… — the right-clicked view's whole cell, with what it needs, into a new
    /// workspace that then opens. See <c>WorkspaceViewModel.SaveToNewWorkspace.cs</c>.</summary>
    public static IAsyncRelayCommand<object?> SaveCellToNewWorkspace { get; } = new AsyncRelayCommand<object?>(
        dockable => ToNewWorkspace(dockable, NewWorkspaceScope.Cell),
        AsyncRelayCommandOptions.AllowConcurrentExecutions);

    /// <summary>Save As View in New Workspace… — the right-clicked view alone, with what it needs.</summary>
    public static IAsyncRelayCommand<object?> SaveViewToNewWorkspace { get; } = new AsyncRelayCommand<object?>(
        dockable => ToNewWorkspace(dockable, NewWorkspaceScope.View),
        AsyncRelayCommandOptions.AllowConcurrentExecutions);

    private static async Task ToNewWorkspace(object? dockable, NewWorkspaceScope scope)
    {
        if (dockable is IDockable d && WorkspaceViewModel.WorkspaceOf(d) is { } workspace
            && WorkspaceViewModel.CellViewPathOf(d) is { Length: > 0 } path)
            await workspace.SaveToNewWorkspaceAsync(path, null, scope, workspace.HostWindowOf(d));
    }
}
