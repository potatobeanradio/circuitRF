using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Schematic;
using CircuitRF.Ui.Layout;
using CircuitRF.Ui.Schematic;
using Dock.Model.Core;

namespace CircuitRF.Ui.ViewModels;

/// <summary>
/// Closing a schematic or layout tab with unsaved SUB-CELLS: the cells edited by pushing into them from that tab, whether or not
/// it has been popped back out since. The close prompt names them, Save writes them and Don't Save drops them, exactly as the
/// tab's own cell. One that another open tab also holds is not this tab's to ask about; that tab asks when it closes.
/// </summary>
public partial class WorkspaceViewModel
{
    /// <summary>The tabs one Close all / other / left / right is closing; empty otherwise.</summary>
    private IReadOnlyList<IDockable> _closingTogether = [];

    /// <summary>The files of the unsaved sub-cells that closing <paramref name="dockable"/> would leave open nowhere.</summary>
    internal IReadOnlyList<string> UnsavedSubCellsOf(IDockable dockable)
    {
        var paths = new List<string>();
        if (dockable is SchematicDocument schematic)
        {
            foreach (var s in schematic.SubCellSessions)
                if (s.UndoRedo.IsModified && !ReferenceEquals(s, schematic.ViewModel) && !HeldByAnotherTab(schematic, s)
                    && _registry.TryGetPath(s, out var path) && path is not null) paths.Add(path);
        }
        else if (dockable is LayoutDocument layout)
        {
            foreach (var s in layout.SubCellSessions)
                if (s.IsDirty && !ReferenceEquals(s, layout.ViewModel) && !HeldByAnotherTab(layout, s)
                    && _layoutRegistry.TryGetPath(s, out var path) && path is not null) paths.Add(path);
        }
        return paths;
    }

    private bool HeldByAnotherTab(SchematicDocument tab, SchematicViewModel session)
        => _openDocsByPath.Values.OfType<SchematicDocument>().Concat(_scratchDocs)
            .Any(d => !ReferenceEquals(d, tab) && !_closingTogether.Contains(d)
                      && (ReferenceEquals(d.ViewModel, session) || d.SubCellSessions.Contains(session)));

    private bool HeldByAnotherTab(LayoutDocument tab, LayoutEditorViewModel session)
        => _openDocsByPath.Values.OfType<LayoutDocument>().Concat(_scratchLayouts)
            .Any(d => !ReferenceEquals(d, tab) && !_closingTogether.Contains(d)
                      && (ReferenceEquals(d.ViewModel, session) || d.SubCellSessions.Contains(session)));

    /// <summary>Whether the tab's own document is unsaved, its sub-cells apart. Every other kind has none.</summary>
    private static bool IsOwnWorkUnsaved(IDockable dockable) => dockable switch
    {
        SchematicDocument d => d.HasOwnUnsavedWork,
        LayoutDocument d    => d.HasOwnUnsavedWork,
        _                   => true,
    };

    /// <summary>The single-tab prompt: the document, its unsaved sub-cells, or both, by name.</summary>
    internal static string ClosePromptMessage(string label, bool ownWork, IReadOnlyList<string> subCells, int maxListed = 10)
    {
        if (subCells.Count == 0) return $"Save '{label}' before closing?";
        var names = subCells.Take(maxListed).Select(p => $"'{Path.GetFileNameWithoutExtension(p)}'").ToList();
        string listed = string.Join(", ", names) + (subCells.Count > maxListed ? $" and {subCells.Count - maxListed} more" : "");
        string cells = subCells.Count == 1 ? "sub-cell" : "sub-cells";
        return ownWork ? $"Save '{label}' and its {cells} {listed} before closing?"
                       : $"Save {listed}, edited inside '{label}', before closing?";
    }

    /// <summary>The bulk prompt's names: each unsaved tab, and each unsaved sub-cell once.</summary>
    private List<string> UnsavedNamesOf(IReadOnlyList<IDockable> dirty)
    {
        var names = dirty.Where(IsOwnWorkUnsaved).Select(CloseLabelOf).ToList();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // A sub-cell that is one of these tabs too is already named by it.
        foreach (var d in dirty)
            if (IsOwnWorkUnsaved(d) && ((d as SchematicDocument)?.FilePath ?? (d as LayoutDocument)?.FilePath) is { } own) seen.Add(Path.GetFullPath(own));
        foreach (var d in dirty)
            foreach (string path in UnsavedSubCellsOf(d))
                if (seen.Add(path)) names.Add($"{Path.GetFileNameWithoutExtension(path)} (in {CloseLabelOf(d)})");
        return names;
    }

    /// <summary>Writes the closing tab's unsaved sub-cells. False when one was not written, so the tab stays open.</summary>
    internal async Task<bool> SaveSubCellsForClose(IDockable dockable, Window window)
    {
        var paths = UnsavedSubCellsOf(dockable);
        if (paths.Count == 0) return true;
        bool schematic = dockable is SchematicDocument;
        if (schematic && !await ConfirmModelEditsAsync(paths, window)) return false;

        bool all = true;
        foreach (string path in paths)
            try
            {
                if (schematic && _registry.TryGet(path, out var sch) && sch is not null)
                {
                    SchematicPersistence.SaveToFile(path, sch.EditModel, Path.GetFileNameWithoutExtension(path));
                    NotifySessionSaved(path);
                }
                else if (_layoutRegistry.TryGet(path, out var lay) && lay is not null)
                {
                    LayoutPersistence.SaveToFile(path, lay.Model);
                    lay.MarkSaved();
                    NotifyLayoutSessionSaved(path);
                }
                Messages.Success("Saved", path);
            }
            catch (Exception ex)
            {
                Messages.Error($"Failed to save '{path}': {ex.Message}");
                all = false;
            }
        if (schematic) await RefreshSavedModelsAsync(paths);
        return all;
    }

    /// <summary>
    /// Drops the unsaved edits of a tab closed with Don't Save, its own and the sub-cells' the prompt named, so reopening shows
    /// the files. Runs once the tab has gone. A session another open tab holds stays, with its edits on that tab's screen.
    /// </summary>
    private void DiscardDeclinedSessions(IDockable closed)
    {
        if (closed is SchematicDocument schematic)
            foreach (var session in schematic.SubCellSessions.Prepend(schematic.ViewModel).Distinct())
            {
                if (StillOpen(session, ReferenceEquals(session, schematic.ViewModel)) || !_registry.TryGetPath(session, out var path) || path is null) continue;
                DiscardSessionIfUnreferenced(path);
                UpdateCellDirtyForSession(path);
            }
        else if (closed is LayoutDocument layout)
            foreach (var session in layout.SubCellSessions.Prepend(layout.ViewModel).Distinct())
            {
                if (LayoutStillOpen(session, ReferenceEquals(session, layout.ViewModel)) || !_layoutRegistry.TryGetPath(session, out var path) || path is null) continue;
                DiscardLayoutSessionIfUnreferenced(path);
                UpdateCellDirtyForLayoutSession(path);
            }

        // The closed tab is already out of these lists. Tabs closing together drop a shared session with the last of them.
        // The tab's OWN cell was asked about by name, so only a tab SHOWING it keeps it, not one that was once pushed into it.
        bool StillOpen(SchematicViewModel s, bool own) => _openDocsByPath.Values.OfType<SchematicDocument>().Concat(_scratchDocs)
            .Any(d => d.NavFrames.Any(f => ReferenceEquals(f.Session, s)) || (!own && d.SubCellSessions.Contains(s)));
        bool LayoutStillOpen(LayoutEditorViewModel s, bool own) => _openDocsByPath.Values.OfType<LayoutDocument>().Concat(_scratchLayouts)
            .Any(d => d.NavFrames.Any(f => ReferenceEquals(f.Session, s)) || (!own && d.SubCellSessions.Contains(s)));
    }
}
