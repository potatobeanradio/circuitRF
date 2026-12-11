using System;
using System.IO;
using Dock.Model.Core;
using CircuitRF.Ui.Commands;

namespace CircuitRF.Ui.ViewModels;

/// <summary>
/// Open Schematic / Open Symbol / Open Layout / Open 3D View, on a document tab's own context menu — the other views of
/// the cell the right-clicked document belongs to. Each opens that view's PRIMARY only, the same file the Workspace
/// Tree's cell menu opens, and each hides when the cell has no primary of that view, or when it is the document's own
/// view.
/// </summary>
public partial class WorkspaceViewModel
{
    /// <summary>
    /// The primary <paramref name="target"/> view of the cell the right-clicked document belongs to, or null when the
    /// menu item should hide: the document has no file, belongs to no cell, IS a <paramref name="target"/> view, or its
    /// cell has no primary of that view.
    /// </summary>
    internal static string? RelatedViewPath(IDockable? dockable, ViewType target)
        => (dockable as IFileBackedDocument)?.FilePath is { Length: > 0 } path ? RelatedViewPath(path, target) : null;

    /// <summary>The by-path half of <see cref="RelatedViewPath(IDockable?, ViewType)"/>.</summary>
    internal static string? RelatedViewPath(string documentPath, ViewType target)
    {
        var own = ViewTypeOfExtension(Path.GetExtension(documentPath));
        if (own == target) return null;
        if (CellDirOf(documentPath, own) is not { } cellDir) return null;

        var pr = CellFolder.ResolvePrimary(cellDir, target);
        if (pr.State is not (PrimaryState.SoleFile or PrimaryState.NamedPresent) || pr.ResolvedName is null) return null;
        return Path.Combine(CellFolder.SubFolderPath(cellDir, target), pr.ResolvedName);
    }

    /// <summary>The tab menu's Open &lt;view&gt;: opens (or brings forward) the cell's primary <paramref name="target"/>
    /// view through the same openers the Workspace Tree uses.</summary>
    internal void OpenRelatedView(IDockable dockable, ViewType target)
    {
        if (RelatedViewPath(dockable, target) is { } path) OpenCellViewFile(target, path);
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
