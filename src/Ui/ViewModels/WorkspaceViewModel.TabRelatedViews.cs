using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Dock.Model.Core;
using CircuitRF.Ui.Commands;

namespace CircuitRF.Ui.ViewModels;

/// <summary>
/// Open Schematic View / Open Symbol View / Open Layout View / Open 3D View, on a document tab's own context menu — the other views of
/// the cell the right-clicked document belongs to. Each opens that view's PRIMARY only, the same file the Workspace
/// Tree's cell menu opens, and each hides when the cell has no file of that view, or when it is the document's own
/// view. A cell with several and none named primary opens the one named after the cell, else the oldest. A <c>.cem</c>'s Open Layout View is the exception: it opens the <c>.clay</c> the setup points at. Where the cell
/// has no file of a view at all, Create &lt;view&gt; takes the Open item's place and runs the tree's New &lt;view&gt;.
/// </summary>
public partial class WorkspaceViewModel
{
    /// <summary>
    /// The primary <paramref name="target"/> view of the cell the right-clicked document belongs to, or null when the
    /// menu item should hide: the document has no file, belongs to no cell, IS a <paramref name="target"/> view, or its
    /// cell has no primary of that view.
    /// </summary>
    internal static string? RelatedViewPath(IDockable? dockable, ViewType target)
    {
        if ((dockable as IFileBackedDocument)?.FilePath is not { Length: > 0 } path) return null;

        // A .cem's layout is the one it POINTS AT, not its cell's primary — read from the editor's working setup, so a
        // Change Layout not yet saved is followed too.
        if (target == ViewType.Layout && dockable is CircuitRF.Ui.Layout.Em.EmSetupDocument em)
            return CemLayoutPath(path, em.ViewModel.Working.LayoutRef);

        return RelatedViewPath(path, target);
    }

    /// <summary>
    /// The <c>.clay</c> a <c>.cem</c>'s layout reference names, or null when it names nothing, names a 3D view rather
    /// than a layout, or the file is not there. Resolved by <see cref="EmSetupResolver.ResolveLayoutPath"/> against the
    /// nearest <c>.cws</c> above the <c>.cem</c>, which is what a run resolves it against.
    /// </summary>
    internal static string? CemLayoutPath(string cemPath, string? layoutRef)
    {
        if (layoutRef is not { Length: > 0 }) return null;
        string full = Path.GetFullPath(cemPath);
        string? cws = CircuitRF.Design.Workspace.WorkspaceRootFinder.FindAncestorCws(Path.GetDirectoryName(full));
        string? layout = EmSetupResolver.ResolveLayoutPath(full, layoutRef, cws);
        return layout is not null
               && string.Equals(Path.GetExtension(layout), CellFolder.ViewExtension(ViewType.Layout), StringComparison.OrdinalIgnoreCase)
               && File.Exists(layout)
            ? layout : null;
    }

    /// <summary>The by-path half of <see cref="RelatedViewPath(IDockable?, ViewType)"/>.</summary>
    internal static string? RelatedViewPath(string documentPath, ViewType target)
    {
        if (target == ViewType.Layout
            && string.Equals(Path.GetExtension(documentPath), ".cem", StringComparison.OrdinalIgnoreCase))
        {
            try { return CemLayoutPath(documentPath, EmSetupPersistence.LoadFromFile(documentPath).LayoutRef); }
            catch (Exception) { return null; }   // unreadable: nothing to point at, and the item hides
        }

        var own = ViewTypeOfExtension(Path.GetExtension(documentPath));
        if (own == target) return null;
        if (CellDirOf(documentPath, own) is not { } cellDir) return null;

        var pr = CellFolder.ResolvePrimary(cellDir, target);
        if (pr.State == PrimaryState.NoPrimary) return ActingPrimary(cellDir, target);
        if (pr.State is not (PrimaryState.SoleFile or PrimaryState.NamedPresent) || pr.ResolvedName is null) return null;
        return Path.Combine(CellFolder.SubFolderPath(cellDir, target), pr.ResolvedName);
    }

    /// <summary>
    /// The file Open &lt;view&gt; opens for a cell holding several files of a view and naming none primary — the first view
    /// made, as nearly as the folder can say: the one named after the cell (the name a cell's first view is given), else the
    /// oldest. A view made through circuitRF names its predecessor primary as it is written (CellCreate), so this is the
    /// cell whose files were written some other way. Only the menu reads it: what a run elaborates still follows the
    /// <c>.ccell</c>.
    /// </summary>
    private static string? ActingPrimary(string cellDir, ViewType target)
    {
        string dir = CellFolder.SubFolderPath(cellDir, target);
        string ext = CellFolder.ViewExtension(target);
        if (!Directory.Exists(dir)) return null;
        string cellName = Path.GetFileName(cellDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var files = new DirectoryInfo(dir).GetFiles("*" + ext)
            .Where(f => string.Equals(f.Extension, ext, StringComparison.OrdinalIgnoreCase)).ToList();
        if (files.Count == 0) return null;
        var named = files.FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f.Name), cellName, StringComparison.OrdinalIgnoreCase));
        return (named ?? files.OrderBy(f => f.CreationTimeUtc).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).First()).FullName;
    }

    /// <summary>The tab menu's Open &lt;view&gt;: opens (or brings forward) the cell's primary <paramref name="target"/>
    /// view through the same openers the Workspace Tree uses.</summary>
    internal void OpenRelatedView(IDockable dockable, ViewType target)
    {
        if (RelatedViewPath(dockable, target) is { } path) OpenCellViewFile(target, path);
    }

    /// <summary>
    /// The cell folder the tab menu's Create &lt;view&gt; makes a <paramref name="target"/> view in, or null when the item
    /// should hide. It shows where Open &lt;view&gt; cannot: the document belongs to a cell, is not itself a
    /// <paramref name="target"/> view, and the cell has NO file of that view. A cell holding such files with no primary
    /// named has the view, so it shows no Create (its Open opens the one acting as primary). A <c>.cem</c> shows no Create Layout View: its
    /// layout is the one it points at, which a new cell layout would not be.
    /// </summary>
    internal static string? CreatableViewCell(IDockable? dockable, ViewType target)
    {
        if ((dockable as IFileBackedDocument)?.FilePath is not { Length: > 0 } path) return null;
        return CreatableViewCell(path, target);
    }

    /// <summary>The by-path half of <see cref="CreatableViewCell(IDockable?, ViewType)"/>.</summary>
    internal static string? CreatableViewCell(string documentPath, ViewType target)
    {
        if (target == ViewType.Layout
            && string.Equals(Path.GetExtension(documentPath), ".cem", StringComparison.OrdinalIgnoreCase)) return null;

        var own = ViewTypeOfExtension(Path.GetExtension(documentPath));
        if (own == target) return null;
        // A layout tab offers New Empty 3D View and New 3D View from Layout in Create 3D View's place.
        if (own == ViewType.Layout && target == ViewType.ThreeD) return null;
        if (CellDirOf(documentPath, own) is not { } cellDir) return null;
        return CellFolder.ResolvePrimary(cellDir, target).State == PrimaryState.NoView ? cellDir : null;
    }

    /// <summary>
    /// The cell of a layout tab, for its New Empty 3D View and New 3D View from Layout items; null hides them (not a
    /// <c>.clay</c>, or one that belongs to no cell). Shown whether or not the cell has a 3D view already: each makes
    /// another, as the Workspace Tree's New ▸ 3D View items do.
    /// </summary>
    internal static string? LayoutTabCell(IDockable? dockable)
        => (dockable as IFileBackedDocument)?.FilePath is { Length: > 0 } path ? LayoutTabCell(path) : null;

    /// <summary>The by-path half of <see cref="LayoutTabCell(IDockable?)"/>.</summary>
    internal static string? LayoutTabCell(string documentPath)
        => ViewTypeOfExtension(Path.GetExtension(documentPath)) == ViewType.Layout ? CellDirOf(documentPath, ViewType.Layout) : null;

    /// <summary>The layout tab's New Empty 3D View (<paramref name="fromLayout"/> false) or New 3D View from Layout: the
    /// Workspace Tree's New ▸ 3D View / New 3D View from Layout on the layout's cell.</summary>
    internal Task NewThreeDViewFromLayoutTabAsync(IDockable dockable, bool fromLayout)
    {
        if (LayoutTabCell(dockable) is not { } cellDir) return Task.CompletedTask;
        string cellName = Path.GetFileName(cellDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return fromLayout ? NewThreeDViewFromLayoutAsync(cellDir) : New3DViewInCellAsync(cellDir, cellName);
    }

    /// <summary>The tab menu's Create &lt;view&gt;: the Workspace Tree's own New Schematic / Symbol / Layout / 3D View on
    /// the document's cell — the same name prompt, written and opened the same way.</summary>
    internal Task CreateRelatedViewAsync(IDockable dockable, ViewType target)
    {
        if (CreatableViewCell(dockable, target) is not { } cellDir) return Task.CompletedTask;
        string cellName = Path.GetFileName(cellDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return target switch
        {
            ViewType.Schematic => NewSchematicInCellAsync(cellDir, cellName),
            ViewType.Symbol    => NewSymbolInCellAsync(cellDir, cellName),
            ViewType.Layout    => NewLayoutInCellAsync(cellDir, cellName),
            ViewType.ThreeD    => New3DViewInCellAsync(cellDir, cellName),
            _                  => Task.CompletedTask,
        };
    }

    /// <summary>
    /// The workspace a layout tab's EM Setup item works in: the <c>.cws</c> of the workspace the tab's window holds, else
    /// the nearest one above the file. Null hides the item: not a saved <c>.clay</c>, or not inside that workspace.
    /// </summary>
    internal static string? LayoutEmSetupWorkspace(IDockable? dockable)
    {
        if ((dockable as IFileBackedDocument)?.FilePath is not { Length: > 0 } path) return null;
        string full = Path.GetFullPath(path);
        string? cws = WorkspaceOf(dockable)?.CurrentWorkspacePath
                      ?? CircuitRF.Design.Workspace.WorkspaceRootFinder.FindAncestorCws(Path.GetDirectoryName(full));
        return LayoutEmSetupWorkspace(full, cws);
    }

    /// <summary>The by-path half of <see cref="LayoutEmSetupWorkspace(IDockable?)"/>.</summary>
    internal static string? LayoutEmSetupWorkspace(string clayPath, string? cwsPath)
    {
        if (!string.Equals(Path.GetExtension(clayPath), CellFolder.ViewExtension(ViewType.Layout), StringComparison.OrdinalIgnoreCase)
            || cwsPath is null || Path.GetDirectoryName(cwsPath) is not { Length: > 0 } workspaceDir) return null;
        return CircuitRF.Design.Workspace.WorkspaceRootFinder.IsOutside(Path.GetFullPath(clayPath), workspaceDir) ? null : cwsPath;
    }

    /// <summary>
    /// Whether the layout already has an EM setup — View EM Setup when it does, Create EM Setup when it does not; null when
    /// the item hides (<see cref="LayoutEmSetupWorkspace(IDockable?)"/>). It is the toolbar EM button's own test: the setup
    /// at the conventional path, else any setup in the workspace whose layout resolves to this one.
    /// </summary>
    internal static bool? LayoutEmSetupExists(IDockable? dockable)
        => LayoutEmSetupWorkspace(dockable) is { } cws ? LayoutEmSetupExists(((IFileBackedDocument)dockable!).FilePath!, cws) : null;

    /// <summary>The by-path half of <see cref="LayoutEmSetupExists(IDockable?)"/>, for a layout inside <paramref name="cwsPath"/>'s workspace.</summary>
    internal static bool LayoutEmSetupExists(string clayPath, string cwsPath)
    {
        string full = Path.GetFullPath(clayPath);
        return File.Exists(EmSetupCreate.PathOf(Path.GetDirectoryName(cwsPath)!, Path.GetFileNameWithoutExtension(full)))
               || EmSetupResolver.FindSetupsForLayout(cwsPath, full).Count > 0;
    }

    /// <summary>The tab menu's Create / View EM Setup: what the layout toolbar's EM button does.</summary>
    internal void OpenOrCreateLayoutEmSetup(IDockable dockable)
    {
        if ((dockable as IFileBackedDocument)?.FilePath is { Length: > 0 } path) OpenOrCreateEmSetupForLayout(path);
    }

    private static ViewType? ViewTypeOfExtension(string ext)
    {
        foreach (var t in new[] { ViewType.Schematic, ViewType.Symbol, ViewType.Layout, ViewType.ThreeD })
            if (string.Equals(ext, CellFolder.ViewExtension(t), StringComparison.OrdinalIgnoreCase)) return t;
        return null;
    }

    /// <summary>
    /// The cell folder a document belongs to. A view file in its own view sub-folder belongs to the folder above it
    /// (with or without a <c>.ccell</c>, as <see cref="CellFolder.SiblingView"/> reads it). Any other document — a
    /// <c>.cem</c> in the cell's <c>em/</c>, a <c>.cdd</c> beside the <c>.ccell</c> — belongs to the nearest of its own
    /// folder or that folder's parent that holds a <c>.ccell</c>. A loose document belongs to no cell.
    /// </summary>
    private static string? CellDirOf(string documentPath, ViewType? own)
    {
        string full = Path.GetFullPath(documentPath);
        if (Path.GetDirectoryName(full) is not { Length: > 0 } dir) return null;

        if (own is { } view
            && string.Equals(Path.GetFileName(dir), CellFolder.SubFolderName(view), StringComparison.OrdinalIgnoreCase))
            return Path.GetDirectoryName(dir);

        if (File.Exists(Path.Combine(dir, CellFolder.CcellFileName))) return dir;
        if (Path.GetDirectoryName(dir) is { Length: > 0 } parent
            && File.Exists(Path.Combine(parent, CellFolder.CcellFileName))) return parent;
        return null;
    }
}
