using System;
using System.Collections.Generic;
using System.IO;

namespace CircuitRF.Ui.Schematic;

/// <summary>When each row of the workspace's own tree was last modified, for the tree's newest-first order.</summary>
public static class ProjectTreeTimes
{
    /// <summary>
    /// By path. A file has its own time, a folder its newest file's, and a cell its newest view's or document's: what a run leaves in a
    /// cell is not an edit of it. Libraries, referenced workspaces and cells, and Known Files have none, and nothing of theirs is read:
    /// they belong to someone else, may be on a slow share, and keep their place after the workspace's own rows.
    /// </summary>
    public static IReadOnlyDictionary<string, DateTime> Read(ProjectTreeNode root)
    {
        var times = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        foreach (var child in root.Children) Visit(child);
        return times;

        DateTime? Visit(ProjectTreeNode node)
        {
            if (node.IsReferencedCell || node.Kind is NodeKind.LibrariesGroup or NodeKind.Library or NodeKind.ReferencedWorkspace
                or NodeKind.KnownFilesGroup or NodeKind.KnownFile) return null;

            DateTime? newest = null;
            if (node.Children.Count > 0 || Directory.Exists(node.AbsolutePath))
            {
                bool cell = node.Kind == NodeKind.Cell;
                foreach (var child in node.Children)
                    if (Visit(child) is { } at && !(cell && child.Kind == NodeKind.OtherFile) && (newest is null || at > newest)) newest = at;
                newest ??= Stamp(cell ? Path.Combine(node.AbsolutePath, Design.Cells.CellFolder.CcellFileName) : node.AbsolutePath);
            }
            else newest = Stamp(node.AbsolutePath);
            if (newest is { } time) times[node.AbsolutePath] = time;
            return newest;
        }
    }

    private static DateTime? Stamp(string path)
    {
        try
        {
            if (File.Exists(path)) return File.GetLastWriteTimeUtc(path);
            return Directory.Exists(path) ? Directory.GetLastWriteTimeUtc(path) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
