using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using CircuitRF.Ui.DataDisplay;
using CircuitRF.Ui.Layout;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.ViewModels.Dock;
using Dock.Model.Core;

namespace CircuitRF.Ui.ViewModels;

/// <summary>
/// The <b>Window</b> menu: every open circuitRF window, selectable to bring it to the front.
///
/// <para>Order is deliberate and fixed: the workspace window first (it is the anchor of the whole
/// session), then any torn-off DOCUMENT windows, then a separator, then any floating TOOL windows,
/// then a separator and any standalone EDITOR windows — the Match Designer today, anything else that
/// implements <see cref="ICrfMenuWindow"/> tomorrow. Documents are the user's own work and tools are
/// chrome, so tools sit below the rule; an editor window is neither a dock host nor a document, which
/// is why it gets a band of its own rather than being filed under one of theirs.</para>
///
/// <para>A dirty entry is marked with the same leading bullet the document tabs already use
/// (<see cref="DirtyMark"/>), so the menu and the tab strip cannot disagree about what "unsaved"
/// looks like.</para>
///
/// <para>Built as a live <see cref="ObservableCollection{T}"/> of ready-made controls bound through
/// <c>ItemsSource</c>, plus an event the macOS <c>NativeMenu</c> listens to — the exact shape
/// "Open Recent" already established (<c>RecentMenuItems</c> / <c>RecentWorkspacesChanged</c>), so
/// both menu surfaces stay in sync from one rebuild.</para>
/// </summary>
public partial class WorkspaceViewModel
{
    /// <summary>Same marker the document tab titles use for unsaved work.</summary>
    public const string DirtyMark = "• ";

    /// <summary>Menu items for the in-window <c>Window</c> menu (bound via <c>ItemsSource</c>).</summary>
    public ObservableCollection<Control> WindowMenuItems { get; } = new();

    /// <summary>Raised after every rebuild so the macOS NativeMenu can mirror the same entries.</summary>
    public event Action? WindowMenuChanged;

    /// <summary>One entry in the Window menu, resolved independently of any menu framework.</summary>
    public sealed record WindowMenuEntry(string Header, Window Target, bool SeparatorBefore);

    /// <summary>
    /// Rebuilds <see cref="WindowMenuItems"/> and notifies the native-menu mirror.
    ///
    /// <para>Called on demand — immediately before either menu surface opens — rather than tracked
    /// incrementally. Window lifetime here is driven by Dock (tear-off, re-dock, close) and by dirty
    /// state that changes on every keystroke; subscribing to all of that would be a lot of
    /// bookkeeping to keep a menu correct that is only ever read at the moment it is opened.</para>
    /// </summary>
    public void RebuildWindowMenuItems()
    {
        WindowMenuItems.Clear();

        // The Tile commands come first, above a rule: they act on this window's document area, and
        // the list below them is the windows themselves. Same entries as the native menu.
        foreach (var tile in EnumerateTileEntries())
        {
            var item = new MenuItem { Header = tile.Header, IsEnabled = tile.Enabled };
            if (tile.Gesture is { } g) item.InputGesture = Avalonia.Input.KeyGesture.Parse(g);
            var arrangement = tile.Arrangement;
            item.Click += (_, _) => TileDocuments(arrangement);
            WindowMenuItems.Add(item);
        }
        WindowMenuItems.Add(new Separator());

        foreach (var entry in EnumerateWindowEntries())
        {
            if (entry.SeparatorBefore)
                WindowMenuItems.Add(new Separator());

            var item = new MenuItem { Header = entry.Header };
            var target = entry.Target;                 // capture, never the loop variable
            item.Click += (_, _) => FocusWindow(target);
            WindowMenuItems.Add(item);
        }

        // NEVER leave this collection empty.
        //
        // An Avalonia MenuItem reports HasSubMenu from its item COUNT, so an empty ItemsSource makes
        // "Window" a leaf: clicking it opens nothing, and SubmenuOpened — where the rebuild is
        // driven from — can never fire. That is a self-latching dead menu, and it is exactly the bug
        // this guard fixes (the menu appeared but was permanently empty). The same disabled-placeholder
        // shape "Open Recent" already uses for its own empty case.
        if (WindowMenuItems.Count == 0)
            WindowMenuItems.Add(new MenuItem { Header = "(No Windows)", IsEnabled = false });

        WindowMenuChanged?.Invoke();
    }

    /// <summary>One Tile command as either menu surface shows it. <see cref="Gesture"/> is the
    /// cross-platform spelling (<c>Ctrl+…</c>); the macOS menu swaps in <c>Meta</c>.</summary>
    public sealed record TileMenuEntry(string Header, Docking.TileArrangement Arrangement, bool Enabled, string? Gesture);

    /// <summary>The Tile commands at the top of the Window menu, in order, with whether each can act
    /// right now. One list for both menu surfaces.</summary>
    public IReadOnlyList<TileMenuEntry> EnumerateTileEntries()
    {
        bool canTile   = CanTileDocuments;
        bool canMerge = CanMergeAllDocuments;
        return
        [
            new("Tile Side by Side", Docking.TileArrangement.SideBySide, canTile,   "Ctrl+OemPipe"),
            new("Tile Stacked",      Docking.TileArrangement.Stacked,    canTile,   null),
            new("Tile Grid",         Docking.TileArrangement.Grid,       canTile,   null),
            new("Merge All Documents", Docking.TileArrangement.MergeAll,     canMerge, "Ctrl+Shift+OemPipe"),
        ];
    }

    /// <summary>
    /// The Window menu's contents, in display order. Public so the macOS NativeMenu builder and the
    /// tests can consume the same resolution the in-window menu uses — there is one ordering rule,
    /// not two.
    /// </summary>
    public IReadOnlyList<WindowMenuEntry> EnumerateWindowEntries()
    {
        var entries = new List<WindowMenuEntry>();
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            return entries;

        // 1. The workspace window itself, first.
        var shell = desktop.Windows.FirstOrDefault(w => ReferenceEquals(w.DataContext, this));
        if (shell is not null)
            entries.Add(new WindowMenuEntry(ShellHeader(), shell, SeparatorBefore: false));

        // 2/3. Floating windows, split document-first then tool. A closed window can linger in
        // desktop.Windows briefly, so PlatformImpl is checked (the same guard RaiseFloatingToolWindows
        // uses — a stale entry there once crashed Window.SortWindowsByZOrder).
        //
        // MY floats only (MW1 R-mw1-11). desktop.Windows is every float in the PROCESS, so window B
        // would list window A's torn-off panels and offer to raise them as if they were its own.
        // Ownership is the stamp the creating factory applied, never a guess from position or title.
        var floats = desktop.Windows
            .OfType<CrfHostWindow>()
            .Where(w => w.PlatformImpl is not null)
            .Where(w => ReferenceEquals(w.OwningWorkspace, this))
            .ToList();

        foreach (var w in floats.Where(w => !w.FloatsAnyTool()))
            entries.Add(new WindowMenuEntry(FloatHeader(w, "Document"), w, SeparatorBefore: false));

        var tools = floats.Where(w => w.FloatsAnyTool()).ToList();
        for (int i = 0; i < tools.Count; i++)
            entries.Add(new WindowMenuEntry(FloatHeader(tools[i], "Panel"), tools[i], SeparatorBefore: i == 0));

        // 4. Standalone editor windows. Enumerated through ICrfMenuWindow rather than by naming
        //    MatchDesignerWindow here: a menu built from a list of concrete window types is a menu a
        //    new window is silently missing from. Same PlatformImpl guard as the floats — a window
        //    that has just closed can linger in desktop.Windows.
        var editors = desktop.Windows
            .OfType<ICrfMenuWindow>()
            .Where(w => w.OwningWorkspace is null || ReferenceEquals(w.OwningWorkspace, this))
            .OfType<Window>()
            .Where(w => w.PlatformImpl is not null)
            .ToList();

        for (int i = 0; i < editors.Count; i++)
            entries.Add(new WindowMenuEntry(
                ((ICrfMenuWindow)editors[i]).WindowMenuHeader, editors[i], SeparatorBefore: i == 0));

        // 5. The OTHER workspace windows (MW1 R-mw1-12), below a separator of their own.
        //
        // This is what makes the Window menu the navigation surface for multi-window: every window
        // can reach every other from its own menu, so the set is never something the user has to
        // hunt for in the OS window list. Each is labelled by its workspace folder name with the
        // same DirtyMark convention the rest of the menu uses — one spelling of "unsaved", not two.
        var others = desktop.Windows
            .OfType<Views.WorkspaceWindow>()
            .Where(w => w.PlatformImpl is not null && !ReferenceEquals(w.DataContext, this))
            .ToList();

        for (int i = 0; i < others.Count; i++)
        {
            string header = others[i].DataContext is WorkspaceViewModel other
                ? other.ShellHeader()
                : "Workspace";
            entries.Add(new WindowMenuEntry(header, others[i], SeparatorBefore: i == 0));
        }

        return entries;
    }

    /// <summary>
    /// Workspace name (or a neutral label when none is open), marked dirty if any DOCKED document is.
    ///
    /// <para>Scoped to docked documents on purpose: a torn-off document gets its own entry in this
    /// menu carrying its own bullet, so counting it here too would mark the workspace dirty for work
    /// that the menu already attributes to another window.</para>
    ///
    /// <para>The name comes from the containing FOLDER, never the file stem — <c>.cws</c> is a
    /// dotfile, so <c>Path.GetFileNameWithoutExtension(".cws")</c> returns ".cws", not the workspace
    /// name. This trap is documented in src/Ui/CLAUDE.md; do not "simplify" it back.</para>
    /// </summary>
    internal string ShellHeader()
    {
        var dir = CurrentWorkspacePath is null ? null : System.IO.Path.GetDirectoryName(CurrentWorkspacePath);
        var name = string.IsNullOrWhiteSpace(dir) ? "circuitRF" : System.IO.Path.GetFileName(dir);
        if (string.IsNullOrWhiteSpace(name)) name = "circuitRF";

        var dirty = _factory.DocumentDock?.VisibleDockables?.Any(IsDockableDirty) == true;
        return dirty ? DirtyMark + name : name;
    }

    /// <summary>
    /// Label for a floating window: the titles of what it hosts, comma-joined (a torn-off window can
    /// hold more than one tab). Falls back to <paramref name="fallback"/> for a window whose layout is
    /// mid-teardown and reports nothing.
    /// </summary>
    private static string FloatHeader(CrfHostWindow window, string fallback)
    {
        var parts = DockablesIn(window.Window?.Layout)
            .Select(DockableLabel)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToList();

        return parts.Count == 0 ? fallback : string.Join(", ", parts);
    }

    /// <summary>
    /// A dockable's menu label. Document titles already carry <see cref="DirtyMark"/> when unsaved, so
    /// they are used as-is — EXCEPT <see cref="DataDisplayDocument"/>, whose <c>IsDirty</c> is not wired
    /// to live edits (its title bullet can be stale), so its dirty state is re-derived from the
    /// authoritative baseline comparison instead.
    /// </summary>
    private static string DockableLabel(IDockable dockable)
    {
        var title = dockable.Title ?? string.Empty;

        if (dockable is DataDisplayDocument dd)
        {
            var bare = title.StartsWith(DirtyMark, StringComparison.Ordinal)
                ? title[DirtyMark.Length..]
                : title;
            return IsDockableDirty(dd) ? DirtyMark + bare : bare;
        }

        return title;
    }

    /// <summary>
    /// Unsaved-work test per document type. Mirrors the set <c>HasAnyDirtyWork</c> already covers, so
    /// the Window menu marks exactly what the close/quit prompt would offer to save.
    /// </summary>
    private static bool IsDockableDirty(IDockable dockable) => dockable switch
    {
        SchematicDocument d    => d.IsDirty,
        SymbolEditorDocument d => d.IsDirty,
        LayoutDocument d       => d.IsDirty,
        TechDocument d         => d.IsDirty,
        ThreeD.C3dEditorDocument d => d.IsDirty,
        // DataDisplayDocument.IsDirty is never wired to live edits (documented in src/Ui/CLAUDE.md);
        // HasUnsavedChanges() is the authoritative baseline comparison.
        DataDisplayDocument d  => d.ViewModel.Window.HasUnsavedChanges(),
        _                      => false,
    };

    /// <summary>Every dockable in a floating window's layout, depth-first. Null-guarded throughout:
    /// a window being torn down can present a partially-stripped tree.</summary>
    private static IEnumerable<IDockable> DockablesIn(IDockable? root)
    {
        if (root is null) yield break;

        if (root is IDock { VisibleDockables: { } children })
        {
            foreach (var child in children)
            {
                if (child is null) continue;
                foreach (var d in DockablesIn(child))
                    yield return d;
            }
            yield break;
        }

        yield return root;
    }

    /// <summary>Brings a window to the front and gives it focus, un-minimizing first if needed.</summary>
    private static void FocusWindow(Window window)
    {
        if (window.PlatformImpl is null) return;      // already closed

        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;

        window.Activate();
        window.Focus();
    }
}
