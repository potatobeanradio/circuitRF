using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CircuitRF.Ui.Schematic;
using Material.Icons;

namespace CircuitRF.Ui.ViewModels.ProjectTree;

// ProjectTreeItemKind (4-kind 6b stub) is intentionally deleted — NodeKind (from
// ProjectTreeNode) is the canonical discriminator.  ProjectTreeItemViewModel (6b stub)
// is replaced by ProjectTreeNodeViewModel below.

/// <summary>
/// View-model wrapper for a <see cref="ProjectTreeNode"/> produced by
/// <see cref="WorkspaceScanner.Scan"/>.  Exposes display-ready properties (bold, italic,
/// warning, icon) and a <see cref="FilteredChildren"/> collection that re-computes whenever
/// the injected <see cref="ProjectTreeFilterState"/> changes.
///
/// Commands (Activate, MakePrimary, Reveal, New*) delegate to the injected
/// <see cref="ITreeActions"/> — provided by WorkspaceViewModel.  Null actions = no-op
/// (occurs before a workspace is set).
/// </summary>
public sealed partial class ProjectTreeNodeViewModel : ObservableObject
{
    private readonly ProjectTreeNode        _node;
    private readonly ProjectTreeFilterState _filter;

    /// <summary>The node that built this one; null on the workspace root. Only the root subscribes to
    /// filter changes — see the constructor for why.</summary>
    private readonly ProjectTreeNodeViewModel? _parent;

    /// <summary>The row this one is listed under; null for the workspace root.</summary>
    public ProjectTreeNodeViewModel? Parent => _parent;
    private readonly ITreeActions?          _actions;

    /// <summary>SL4 R-sl4-10 — raised the first time an unwalked referenced sub-tree is expanded, so
    /// the tool can read it. Threaded down the whole tree from the root rather than reached through
    /// <see cref="ITreeActions"/>: this is the TREE re-reading itself, not an action on a document,
    /// and every other member of that interface is the latter.</summary>
    private readonly Action<ProjectTreeNodeViewModel>? _onExpandUnreadReference;

    // ── Identity / model data (read from the node — never re-derived here) ────

    public NodeKind  Kind          => _node.Kind;
    public bool      IsPrimary     => _node.IsPrimary;
    public bool      IsTestBench   => _node.IsTestBench;
    public string?   WarningReason => _node.WarningReason;
    public string    RelativePath  => _node.RelativePath;
    public string    AbsolutePath  => _node.AbsolutePath;

    /// <summary>True when this node's path is a DIRECTORY rather than a file. Only a Known File can
    /// be either, which is why the flag lives on the node at all — every other kind is settled by
    /// its <see cref="Kind"/>.</summary>
    public bool      IsDirectory   => _node.IsDirectory;

    /// <summary>
    /// Display name shown in the tree label.
    /// Known File directories show their relative path so the user can tell
    /// them apart when two dirs share the same folder name.
    /// All other nodes show the raw scanner name.
    /// </summary>
    public string Name => (Kind == NodeKind.KnownFile && _node.IsDirectory)
        ? _node.RelativePath
        : _node.Name;

    /// <summary>
    /// Text shown in the node tooltip.
    /// The Known Files GROUP is a synthetic node built by the scanner with an empty relative path,
    /// so the shared tooltip rendered blank for it — it describes what the folder holds instead.
    /// Known File directories show the absolute path (the label already shows relative).
    /// All other nodes show the relative path.
    /// </summary>
    public string TooltipPath => Kind switch
    {
        NodeKind.KnownFilesGroup                  => "External files that are known to this workspace are listed here.",
        NodeKind.KnownFile when _node.IsDirectory => _node.AbsolutePath,
        // HZN-3 — a Hertzon project is named by the project inside it.
        _ when IsHznProject                       => HznProjectName is { Length: > 0 } hzn ? hzn : _node.RelativePath,
        NodeKind.HznDesign3D                      => "3D design",
        NodeKind.HznDesignCircuit                 => HznMenuText.CircuitNotOpened,
        // A referenced cell's relative path is relative to the OTHER workspace, which says nothing
        // about where the cell actually is — and two projects routinely hold a cell of the same name.
        // The full path is the only thing that tells the two rows apart. (An unresolvable reference
        // has no path, and its AbsolutePath is the ws:// text the .cws actually holds, which is what
        // a repair needs to see.)
        _ when IsReferencedCell                   => _node.AbsolutePath,
        _                                         => _node.RelativePath,
    };

    // ── Computed display properties (bind → render; never re-derive flags) ────

    public bool IsWarning => WarningReason is not null;
    public bool IsBold    => IsPrimary;
    /// <summary>SL4 R-sl4-11: the "not read yet" placeholder is italic like a warning but is NOT one
    /// — an unread library is an ordinary, expected state of the on-focus rescan, and colouring it as
    /// a problem would teach users that the shared-library workflow is going wrong.</summary>
    public bool IsItalic  => IsWarning || Kind == NodeKind.NotReadYet;

    /// <summary>Material icon glyph — combines Kind + IsTestBench + directory flag.</summary>
    public MaterialIconKind IconKind => IsReferencedCell
        // One cell referenced out of another workspace, drawn with the SAME network glyph a
        // referenced workspace carries (owner, 2026-09-04). The two rows mean the same thing to a
        // user — this is not mine, it lives somewhere else — and one glyph for that reading is worth
        // more than a second one that distinguishes cell from workspace, which the row's own name
        // and position already do.
        ? MaterialIconKind.FolderNetworkOutline
        // …and so do the folders INSIDE it (owner, 2026-09-04): the whole row, opened up, is still
        // one thing that lives in someone else's workspace, and a plain folder glyph three rows down
        // reads as content of this one. Scoped to a referenced CELL and no further: a cell reached
        // through a referenced WORKSPACE is browsed like any other cell — the branch it hangs under
        // already says where it came from, and marking every folder in a 200-cell library would say
        // it 200 times.
        : Kind is NodeKind.CellViewFolder or NodeKind.UserFolder
          && ReferenceScope == ReferenceBranch.Cell
        ? MaterialIconKind.FolderNetworkOutline
        : (Kind, IsTestBench) switch
    {
        (NodeKind.Workspace,       _)     => MaterialIconKind.Folder,
        (NodeKind.Cell,            true)  => MaterialIconKind.TestTube,
        (NodeKind.Cell,            false) => MaterialIconKind.IntegratedCircuitChip,
        (NodeKind.Library,         _)     => MaterialIconKind.BookOpenPageVariant,
        (NodeKind.LibrariesGroup,  _)     => MaterialIconKind.BookOpenPageVariant,
        // MW2: a referenced WORKSPACE is not a library — it brings a technology, a kit set and a
        // .cws of its own — so it gets its own glyph rather than borrowing the book.
        (NodeKind.ReferencedWorkspace,      _) => MaterialIconKind.FolderNetworkOutline,
        (NodeKind.CellViewFolder,  _)     => MaterialIconKind.FolderOutline,
        (NodeKind.ViewFile,        _)     => MaterialIconKind.FileOutline,
        (NodeKind.DataDisplayFile, _)     => MaterialIconKind.ChartLine,
        (NodeKind.DataDisplayTemplateFile, _) => MaterialIconKind.ChartLineVariant,
        (NodeKind.HarmonicaFile, _)      => MaterialIconKind.ChartBellCurve,
        (NodeKind.WBondFile, _)          => MaterialIconKind.VectorPolyline,
        // R-rail1-11 — a .crail. A power rail is what it is about, and the flash reads as one at
        // 16 px where anything more literal does not.
        (NodeKind.RailFile, _)           => MaterialIconKind.FlashOutline,
        // R-smith1-8 — a .csmith. The chart IS the document, and a scatter of points on axes is
        // what reads as one at 16 px.
        (NodeKind.SmithFile, _)          => MaterialIconKind.ChartScatterPlot,
        // brief-modelcomposer-14 — a .cmc: a device model in the making.
        (NodeKind.ModelComposerFile, _)  => MaterialIconKind.IntegratedCircuitChip,
        // A .cchain: stages in a row, which is what a budget is.
        (NodeKind.ChainFile, _)          => MaterialIconKind.ArrowRightBoldBoxOutline,
        // R-rail24-1a — a .crlib. It is a TABLE of parts, and a list glyph is what reads as one at
        // 16 px; the capacitor-ish glyphs all claim more about the contents than the file does.
        (NodeKind.PartLibraryFile, _)    => MaterialIconKind.FormatListBulletedType,
        // brief-em3d-53 — a .cmat: a table of materials, shown where technologies are.
        (NodeKind.MaterialLibraryFile, _) => MaterialIconKind.Texture,
        (NodeKind.ColorThemeFile,  _)     => MaterialIconKind.Palette,
        (NodeKind.TechFile,        _)     => MaterialIconKind.LayersOutline,
        (NodeKind.EmSetupFile,     _)     => MaterialIconKind.SineWave,
        // HZN-3 — a project, its 3D designs (the cube the 3D view menu uses) and its circuits (the schematic's glyph).
        (NodeKind.HznFile,         _)     => MaterialIconKind.FileTreeOutline,
        (NodeKind.HznDesign3D,     _)     => MaterialIconKind.CubeOutline,
        (NodeKind.HznDesignCircuit, _)    => MaterialIconKind.FileDocumentOutline,
        (NodeKind.HznRefusal,      _)     => MaterialIconKind.AlertCircleOutline,
        (NodeKind.KnownFile,       _) when IsHznProject => MaterialIconKind.FileTreeOutline,
        (NodeKind.KnownFile,       _)     => _node.IsDirectory
                                                ? MaterialIconKind.FolderOutline
                                                : MaterialIconKind.FileOutline,
        (NodeKind.KnownFilesGroup, _)     => MaterialIconKind.FolderOutline,
        (NodeKind.UserFolder,      _)     => MaterialIconKind.Folder,
        (NodeKind.OtherFile,       _)     => MaterialIconKind.FileOutline,
        // SL4 R-sl4-11 — the unwalked referenced sub-tree's placeholder row.
        (NodeKind.NotReadYet,      _)     => MaterialIconKind.DotsHorizontal,
        _                                 => MaterialIconKind.FileOutline,
    };

    // ── Context-menu visibility helpers (bind IsVisible on MenuItem) ──────────

    public bool IsViewFile           => Kind == NodeKind.ViewFile;
    public bool IsCell               => Kind == NodeKind.Cell;

    /// <summary>
    /// This row IS one <c>.cws</c> <c>ReferencedCells</c> entry — a cell of another workspace, listed
    /// here on its own. It is still a cell (it opens and places like any other); what differs is the
    /// glyph, the filter toggle it rides, and that the destructive cell commands are not offered on
    /// someone else's folder — "Remove Reference" drops the listing instead.
    /// </summary>
    public bool IsReferencedCell     => _node.IsReferencedCell;

    /// <summary>A cell this workspace owns — everything Rename / Duplicate / Remove Cell may touch.</summary>
    public bool IsOwnCell            => IsCell && !IsReferencedCell;
    public bool IsKnownFile          => Kind == NodeKind.KnownFile;
    public bool IsWorkspaceOrLibrary => Kind is NodeKind.Workspace or NodeKind.Library;

    /// <summary>
    /// Where a new cell, technology or folder may be created. A USER FOLDER belongs here and was
    /// simply never added: the workspace scanner has always recursed into one and a CellRef is a
    /// relative path, so a cell inside a folder already worked in every consumer — there was just no
    /// way to put one there from the tree, which made the folder look unsupported when it was not.
    /// </summary>
    public bool CanCreateInside => Kind is NodeKind.Workspace or NodeKind.Library or NodeKind.UserFolder;

    /// <summary>True for .cdd Data Display files — drives "Remove Data Display" context item.</summary>
    public bool IsDataDisplayFile => Kind == NodeKind.DataDisplayFile;

    /// <summary>True for .ctech technology files — drives the "Set as Workspace Default" /
    /// "Reload Technology" context items. No editor yet (L0d); double-click stays a no-op.</summary>
    public bool IsTechFile => Kind == NodeKind.TechFile;

    /// <summary>A technology, material library or Touchstone file of this workspace — drives Rename… and Duplicate….
    /// Not under a referenced workspace or library: that file is renamed where it belongs.</summary>
    public bool IsRenamableFile =>
        !IsDirectory && !IsWarning && ReferenceScope is null && WorkspaceFileRename.Applies(AbsolutePath);

    /// <summary>brief-L6-L7-em-ui.md R-em-9 — a .cem EM setup document.</summary>
    public bool IsEmSetupFile => Kind == NodeKind.EmSetupFile;

    /// <summary>True for .wBond wirebond designs — drives the two §9.2 routes that bring one into
    /// a design ("Add to Schematic", "Add as Cell…"). Double-click still opens the wBond editor
    /// (route 1), which is what a user reaching for the file itself means.</summary>
    public bool IsWBondFile => Kind == NodeKind.WBondFile;

    /// <summary>brief-railrf-1-document.md R-rail1-11 — a <c>.crail</c> railRF document.</summary>
    public bool IsRailFile => Kind == NodeKind.RailFile;

    /// <summary>brief-smith-1-document.md R-smith1-8 — a <c>.csmith</c> Smith Chart document.</summary>
    public bool IsSmithFile => Kind == NodeKind.SmithFile;

    /// <summary>brief-railrf-24-part-library-editor.md R-rail24-1a — a <c>.crlib</c> part library.</summary>
    public bool IsPartLibraryFile => Kind == NodeKind.PartLibraryFile;

    /// <summary>True when this .ctech node is the workspace's current default technology.
    /// Resolved through the host so it reflects the live .cws state when the menu opens.</summary>
    public bool IsWorkspaceDefaultTech => _actions?.IsWorkspaceDefaultTech(this) ?? false;

    /// <summary>
    /// True for nodes the one "Remove" item covers — everything that goes to the Trash and needs no
    /// scan of its own beyond the confirmation.
    ///
    /// <para><b>Five document kinds were missing and had no in-app delete at all</b> (owner report,
    /// 2026-09-06: a technology could only be removed with the file manager). <c>.cem</c>,
    /// <c>.charm</c>, <c>.wBond</c> and <c>.ccolor</c> join <c>.cdd</c> here; <c>.ctech</c>
    /// deliberately does NOT, because removing one changes what other documents MEAN and it has its
    /// own command and its own confirmation (<see cref="RemoveTechnologyCommand"/>).</para>
    ///
    /// <para>NOTE: results dirs and .npy files are classified as UserFolder/OtherFile (no dedicated
    /// NodeKind).</para>
    /// </summary>
    public bool IsRemovableFile =>
        (Kind == NodeKind.ViewFile &&
            Path.GetExtension(AbsolutePath).ToLowerInvariant() is ".csch" or ".csym" or ".clay" or ".c3d")
        || Kind is NodeKind.OtherFile
                or NodeKind.UserFolder
                or NodeKind.DataDisplayFile
                or NodeKind.DataDisplayTemplateFile
                or NodeKind.EmSetupFile
                or NodeKind.HarmonicaFile
                or NodeKind.WBondFile
                or NodeKind.RailFile
                or NodeKind.SmithFile
                or NodeKind.ModelComposerFile
                or NodeKind.ChainFile
                or NodeKind.PartLibraryFile
                or NodeKind.MaterialLibraryFile
                or NodeKind.ColorThemeFile;

    /// <summary>
    /// The Remove item's label — the document type by name, because "Remove" alone on a menu that a
    /// right-click opened over one row says nothing about which row, and these five kinds sit beside
    /// each other in the tree.
    /// </summary>
    public string RemoveHeader => Kind switch
    {
        NodeKind.DataDisplayFile => "Remove Data Display",
        NodeKind.DataDisplayTemplateFile => "Remove Data Display Template",
        NodeKind.EmSetupFile     => "Remove EM Setup",
        NodeKind.HarmonicaFile   => "Remove harmonicaRF Document",
        NodeKind.WBondFile       => "Remove Wirebond Design",
        NodeKind.RailFile        => "Remove railRF Document",
        NodeKind.SmithFile       => "Remove Smith Chart",
        NodeKind.ModelComposerFile => "Remove Model Composer Document",
        NodeKind.ChainFile       => "Remove Chain Budget",
        NodeKind.ColorThemeFile  => "Remove Color Theme",
        NodeKind.PartLibraryFile => "Remove Part Library",
        NodeKind.MaterialLibraryFile => "Remove Material Library",
        NodeKind.UserFolder      => "Remove Folder",
        NodeKind.ViewFile        => Path.GetExtension(AbsolutePath).ToLowerInvariant() switch
        {
            ".csch" => "Remove Schematic",
            ".csym" => "Remove Symbol",
            ".clay" => "Remove Layout",
            ".c3d"  => "Remove 3D View",
            _       => "Remove File",
        },
        _                        => "Remove File",
    };

    /// <summary>
    /// True when this node offers ANY remove action — the single separator above the remove group at
    /// the bottom of the context menu rides this.
    ///
    /// <para>One separator, computed from what is actually visible below it, rather than one
    /// per-kind separator each hoping nothing else is showing: the per-kind ones drew a rule at the
    /// top of a menu on kinds where everything between them and the next item was hidden, which is
    /// exactly what the owner saw above "Reveal in Finder" on a technology.</para>
    /// </summary>
    public bool HasRemoveAction =>
        IsRemovableFile || IsTechFile || IsReferencedWorkspace || IsReferencedCell || IsOwnCell
        || IsOwnViewFolder;

    /// <summary>
    /// The view type a cell's <c>schematic/</c>, <c>symbol/</c>, <c>layout/</c> or <c>3d/</c> row
    /// stands for, or null on any other row.
    /// </summary>
    public ViewType? ViewFolderType => Kind != NodeKind.CellViewFolder
        ? null
        : Path.GetFileName(Path.TrimEndingDirectorySeparator(AbsolutePath)).ToLowerInvariant() switch
        {
            CellFolder.SchematicSubFolder => ViewType.Schematic,
            CellFolder.SymbolSubFolder    => ViewType.Symbol,
            CellFolder.LayoutSubFolder    => ViewType.Layout,
            CellFolder.ThreeDSubFolder    => ViewType.ThreeD,
            _                             => null,
        };

    /// <summary>A cell's view sub-folder — drives "Open View", which opens that view's primary.</summary>
    public bool IsViewFolder => ViewFolderType is not null;

    /// <summary>
    /// A view sub-folder of a cell this workspace owns — drives "Remove All Views". Never offered
    /// inside a referenced workspace, library or cell: those folders are another project's files.
    /// </summary>
    public bool IsOwnViewFolder => IsViewFolder && ReferenceScope is null;

    /// <summary>"Remove All Layout Views": the menu names the view type, because the cell's other views stay.</summary>
    public string RemoveAllViewsHeader => ViewFolderType is { } type ? RemoveAllViewsLabel(type) : "Remove All Views";

    /// <summary>The menu item's, the confirmation's title and its button's text for one view type.</summary>
    public static string RemoveAllViewsLabel(ViewType type) => type switch
    {
        ViewType.Schematic => "Remove All Schematic Views",
        ViewType.Symbol    => "Remove All Symbol Views",
        ViewType.Layout    => "Remove All Layout Views",
        _                  => "Remove All 3D Views",
    };

    /// <summary>Drives "Copy Path" / "Copy Full Path": every row Reveal is offered on, when its path
    /// is a real one — an unresolved reference carries the text the <c>.cws</c> holds instead.</summary>
    public bool CanCopyPath => CanReveal && Path.IsPathRooted(AbsolutePath);

    /// <summary>True for openable leaf files (.csch / .csym / .clay / .cdd / .charm / .ctech) — drives
    /// the "Open" context item.</summary>
    public bool IsOpenableFile =>
        Kind is NodeKind.DataDisplayFile or NodeKind.DataDisplayTemplateFile or NodeKind.HarmonicaFile or NodeKind.TechFile
             or NodeKind.EmSetupFile or NodeKind.WBondFile or NodeKind.RailFile
             or NodeKind.SmithFile or NodeKind.ModelComposerFile or NodeKind.ChainFile
        || (Kind == NodeKind.ViewFile && Path.GetExtension(AbsolutePath).ToLowerInvariant() is ".csch" or ".csym" or ".clay")
        || IsOpenableKnownFile;

    /// <summary>
    /// True for a Known File that is a circuitRF DOCUMENT — one the app has an editor for. Such a
    /// file opens in a tab like any other, foreign or not: it is bookmarked from outside the
    /// workspace, so what it opens as is an orphan document (brief-foreign-documents.md — foreignness
    /// is decided by the file's own path, never by how it was opened).
    ///
    /// <para>Excludes a directory (a folder called <c>x.clay</c> is still a folder), a broken
    /// reference (nothing to open), and every non-document extension — a bookmarked <c>.snp</c> or
    /// <c>.pdf</c> still has only "Open External…", which is why that item stays.</para>
    /// </summary>
    public bool IsOpenableKnownFile =>
        Kind == NodeKind.KnownFile
        && !IsDirectory
        && !IsWarning
        && WorkspaceScanner.ClassifyFile(AbsolutePath) is not NodeKind.OtherFile and not NodeKind.ColorThemeFile and not NodeKind.HznFile;

    /// <summary>
    /// True for a Known File that could become a cell — a <c>.csch</c>, <c>.csym</c> or <c>.clay</c>,
    /// the three views a cell folder has a home for. Drives "Copy to Workspace as Cell…"; the file
    /// itself is only VALIDATED when that command runs, since reading every bookmarked file to
    /// decide whether to show a menu item would make opening the menu do the work.
    /// </summary>
    public bool IsKnownFileCopyableAsCell =>
        Kind == NodeKind.KnownFile
        && !IsDirectory
        && !IsWarning
        && CellViewFileValidator.ViewTypeFor(AbsolutePath) is not null;

    /// <summary>
    /// True for a picture file IM-1 reads — a Known File, or a file inside the workspace folder — which drives
    /// <i>Create Schematic from Image…</i> and <i>Create Layout from Image…</i> (brief-img-6-entry-points.md R-im6-4).
    /// Extension only, exactly as <see cref="IsKnownFileCopyableAsCell"/> is, so building the menu never decodes a
    /// file; a broken Known File gets no row.
    /// </summary>
    public bool IsImageFile =>
        !IsDirectory
        && !IsWarning
        && (Kind == NodeKind.KnownFile || (Kind == NodeKind.OtherFile && IsInsideWorkspace))
        && CircuitRF.Ui.Recognition.PasteImageAvailability.IsPictureFile(AbsolutePath);

    /// <summary>
    /// brief NZ-2 — True for a result file (<c>.npy</c>), a Known File or inside the workspace folder, which drives
    /// <i>Open Noise and Gain Circles</i>. Extension only, as <see cref="IsTouchstoneFile"/> is, so building the menu never
    /// reads a file; a result with no noise is refused by name when the item is chosen.
    /// </summary>
    public bool IsResultFile =>
        !IsDirectory
        && !IsWarning
        && (Kind == NodeKind.KnownFile || (Kind == NodeKind.OtherFile && IsInsideWorkspace))
        && Path.GetExtension(AbsolutePath).Equals(".npy", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True for a Touchstone file (<c>.s1p</c> … <c>.sNp</c>) — a Known File, or a file inside the workspace folder —
    /// which drives <i>Open in S-Parameter Viewer</i> and opens the viewer on a double-click. Extension only, as
    /// <see cref="IsImageFile"/> is, so building the menu never reads a file; a broken Known File gets no row.
    /// </summary>
    public bool IsTouchstoneFile =>
        !IsDirectory
        && !IsWarning
        && (Kind == NodeKind.KnownFile || (Kind == NodeKind.OtherFile && IsInsideWorkspace))
        && RfCore.TouchstoneIO.ParsePortsFromExtension(AbsolutePath) is > 0;

    /// <summary>
    /// True for a Known File that is a SPICE <c>.model</c> card file — drives "Copy to Workspace as
    /// Cell…" for model cards.
    ///
    /// <para>Extension only, exactly as <see cref="IsKnownFileCopyableAsCell"/> is: the item appears
    /// on a bookmarked path with nothing having read it, and parsing every bookmarked file to decide
    /// whether to show a menu item would make opening the menu do the work. What the file actually
    /// holds is settled when the command runs, which is also where the user can be told about it.</para>
    /// </summary>
    public bool IsModelCardFile =>
        Kind == NodeKind.KnownFile
        && !IsDirectory
        && !IsWarning
        && ModelCardCellBuilder.IsSpiceCellFile(AbsolutePath);

    /// <summary>True when this node has unsaved work — drives the "Save" context item.
    /// Resolved through the host so it reflects live dirty state when the menu opens.</summary>
    public bool IsSaveable => _actions?.IsNodeDirty(this) ?? false;

    /// <summary>Context-menu label for the Save action — varies by node kind.</summary>
    public string SaveHeader => Kind switch
    {
        NodeKind.Cell            => "Save Cell",
        NodeKind.DataDisplayFile => "Save Data Display",
        NodeKind.TechFile        => "Save Technology",
        NodeKind.EmSetupFile     => "Save EM Setup",
        NodeKind.ViewFile when Path.GetExtension(AbsolutePath).ToLowerInvariant() == ".csch" => "Save Schematic",
        NodeKind.ViewFile when Path.GetExtension(AbsolutePath).ToLowerInvariant() == ".csym" => "Save Symbol",
        NodeKind.ViewFile when Path.GetExtension(AbsolutePath).ToLowerInvariant() == ".clay" => "Save Layout",
        _                        => "Save",
    };

    /// <summary>
    /// True when this Known File's path is inside the workspace root.
    /// A relative path that doesn't start with ".." and isn't rooted is inside.
    /// Used to disable Copy-to-Workspace for already-in-workspace files.
    /// </summary>
    public bool IsInsideWorkspace =>
        !RelativePath.StartsWith("..", StringComparison.Ordinal)
        && !Path.IsPathRooted(RelativePath);

    public bool CanReveal            => Kind is NodeKind.ViewFile
                                          or NodeKind.CellViewFolder
                                          or NodeKind.Cell
                                          or NodeKind.Workspace
                                          or NodeKind.Library
                                          // The other workspace's own folder. Offered even when the
                                          // reference is BROKEN, like the Library row beside it:
                                          // Reveal falls back to the nearest folder that IS there and
                                          // says so, which is exactly what repairing a moved project
                                          // starts with.
                                          or NodeKind.ReferencedWorkspace
                                          or NodeKind.UserFolder
                                          or NodeKind.DataDisplayFile
                                          or NodeKind.DataDisplayTemplateFile
                                          or NodeKind.HarmonicaFile
                                          or NodeKind.WBondFile
                                          or NodeKind.RailFile
                                          or NodeKind.SmithFile
                                          or NodeKind.ModelComposerFile
                                          or NodeKind.ChainFile
                                          or NodeKind.HznFile
                                          or NodeKind.ColorThemeFile
                                          or NodeKind.TechFile
                                          or NodeKind.EmSetupFile
                                          or NodeKind.KnownFile
                                          or NodeKind.OtherFile;

    /// <summary>
    /// Drives the "Open Referenced Workspace in New Window" item, on the two rows that name another
    /// workspace: a CELL that lives in one — reached through a Referenced Workspace sub-tree, or a
    /// library cell that happens to sit inside someone else's workspace — and the REFERENCED
    /// WORKSPACE row itself, which is the row a user looking for the whole project reaches for first.
    ///
    /// <para>An UNRESOLVED reference is excluded: its node carries the reason it could not be found
    /// instead of a real path, and the walk-up from a path that is not there can land on some
    /// ancestor workspace that has nothing to do with it.</para>
    /// </summary>
    public bool CanOpenReferencedWorkspace =>
        (IsCell || (Kind == NodeKind.ReferencedWorkspace && !IsWarning))
        && ForeignWorkspaceCws is not null;

    /// <summary>
    /// The Referenced Workspaces row for one alias. Offered even when the reference is BROKEN — an
    /// entry pointing at a workspace that has moved away is the one a user most wants to be rid of,
    /// so the removal is gated on the node kind alone and never on the reference resolving.
    /// </summary>
    public bool IsReferencedWorkspace => Kind == NodeKind.ReferencedWorkspace;

    /// <summary>
    /// RC-2 R-rc2-5: this row's reference was explicitly made editable, so it is marked. The
    /// ordinary case — a read-only reference — carries no mark, because marking every reference
    /// would mark none of them.
    /// </summary>
    public bool IsEditableReference => _node.IsEditableReference;

    /// <summary>The one sentence the mark's tooltip carries. It names the consequence rather than the
    /// setting, because "editable" on its own reads like a capability and the thing worth knowing is
    /// that two people doing this at once is not arbitrated.</summary>
    public string EditableReferenceTooltip =>
        "Cells in this referenced workspace can be edited from here. Changes land in that " +
        "workspace, not in this one, and circuitRF does not arbitrate two people editing it at once.";

    /// <summary>RC-2 R-rc2-4: the per-reference override, offered on the Referenced Workspace row
    /// itself. Its label states what invoking it will DO, so the menu reads as an action rather than
    /// as a checkbox whose current state has to be inferred.</summary>
    public string ToggleReferenceEditableHeader =>
        IsEditableReference ? "Make Reference Read-Only" : "Allow Editing Through This Reference…";

    // ── RC-9: the pin, on the Referenced Workspace row (R-rc9-8, R-rc9-12) ────────────────────────

    /// <summary>This reference's pin state, or null when there is none to report.</summary>
    private CircuitRF.Design.Revision.PinState? Pin
        => IsReferencedWorkspace ? _actions?.PinStateFor(this) : null;

    /// <summary>True when this design is fixed to one version of that workspace.</summary>
    public bool IsPinnedReference
        => Pin is { Status: not CircuitRF.Design.Revision.PinStatus.Unpinned };

    /// <summary>
    /// R-rc9-12. <b>The state, on the row, with an action beside it</b> — not an ambient event and not
    /// a prompt. The librarian publishes whenever they like and nothing here changes until somebody
    /// takes it, so this is how a designer finds out: by looking.
    /// </summary>
    public bool HasNewerVersion => Pin is { HasNewerVersion: true };

    /// <summary>R-rc9-16. The pin names a version that cannot be reached, so cells through this alias
    /// do not resolve — <b>and circuitRF has deliberately not fallen back to whatever is there
    /// now.</b></summary>
    public bool PinCannotBeHonoured
        => Pin is { Status: CircuitRF.Design.Revision.PinStatus.CannotBeHonoured };

    /// <summary>The one sentence the pin mark's tooltip carries. It names the consequence rather than
    /// the mechanism, because "pinned" on its own says nothing about what the designer will
    /// see.</summary>
    public string PinTooltip => Pin?.Status switch
    {
        CircuitRF.Design.Revision.PinStatus.NewerAvailable =>
            "This design uses a fixed version of this workspace, and a newer one exists. Nothing here "
          + "has changed, and nothing will until you take it.",
        CircuitRF.Design.Revision.PinStatus.CannotBeHonoured =>
            "This design uses a version of this workspace that cannot be reached, so its cells do not "
          + "resolve. circuitRF does not fall back to whatever is there now.",
        CircuitRF.Design.Revision.PinStatus.Current =>
            "This design uses a fixed version of this workspace. A change made there does not appear "
          + "here until you take the newer version.",
        _ => "",
    };

    /// <summary>Its label states what invoking it will DO, for the reason the editability toggle's
    /// does.</summary>
    public string TogglePinHeader =>
        IsPinnedReference ? "Follow the Newest Version" : "Use a Fixed Version…";

    /// <summary>The other workspace's <c>.cws</c>, or null when this cell belongs to the open one.</summary>
    private string? ForeignWorkspaceCws => _actions?.ForeignWorkspaceCwsFor(this);

    /// <summary>Platform-correct label for the Reveal menu item.</summary>
    public string RevealLabel =>
        RuntimeInformation.IsOSPlatform(OSPlatform.OSX)     ? "Reveal in Finder"
        : RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "Reveal in Explorer"
        : "Reveal in File Manager";

    // ── Commands (wired to ITreeActions) ──────────────────────────────────────

    /// <summary>Activate / open this node (double-click action).</summary>
    public IRelayCommand ActivateCommand { get; }

    /// <summary>Make Primary — write .ccell, refresh tree.</summary>
    public IRelayCommand MakePrimaryCommand { get; }

    /// <summary>Reveal in OS file manager.</summary>
    public IRelayCommand RevealCommand { get; }

    /// <summary>Copy Path — the folder holding this row's file or folder, onto the clipboard.</summary>
    public IAsyncRelayCommand CopyPathCommand { get; }

    /// <summary>Copy Full Path — this row's own path, onto the clipboard.</summary>
    public IAsyncRelayCommand CopyFullPathCommand { get; }

    /// <summary>Open View — on a cell's view sub-folder, opens that view's primary document.</summary>
    public IRelayCommand OpenViewCommand { get; }

    /// <summary>Remove All Views — moves a cell's whole view sub-folder to the Trash, after a
    /// confirmation that counts the files going with it.</summary>
    public IAsyncRelayCommand RemoveAllViewsCommand { get; }

    /// <summary>Opens the workspace a foreign cell belongs to, in a window of its own.</summary>
    public IRelayCommand OpenReferencedWorkspaceCommand { get; }

    /// <summary>Drops one referenced-cell listing (never the cell itself, which is another
    /// workspace's file).</summary>
    public IAsyncRelayCommand RemoveCellReferenceCommand { get; }

    /// <summary>Removes this Referenced Workspace entry from the open workspace's own <c>.cws</c>.</summary>
    public IAsyncRelayCommand RemoveWorkspaceReferenceCommand { get; }

    /// <summary>RC-2 R-rc2-4: flips this reference between read-only (the default) and editable.</summary>
    public IAsyncRelayCommand ToggleReferenceEditableCommand { get; }

    /// <summary>RC-9 R-rc9-8: fixes this design to one version of that workspace, or lets it follow
    /// the newest again.</summary>
    public IAsyncRelayCommand TogglePinCommand { get; }

    /// <summary>RC-9 R-rc9-12: moves the pin to the newest version. Offered only when there is
    /// one.</summary>
    public IAsyncRelayCommand TakeNewerVersionCommand { get; }

    /// <summary>New Cell on workspace/library nodes.</summary>
    public IAsyncRelayCommand NewCellCommand { get; }

    /// <summary>New Folder — offered on anything a cell can be created in.</summary>
    public IAsyncRelayCommand NewFolderCommand { get; }

    /// <summary>New Technology… on workspace/library nodes.</summary>
    public IAsyncRelayCommand NewTechnologyCommand { get; }

    /// <summary>New Symbol on cell nodes.</summary>
    public IAsyncRelayCommand NewSymbolCommand { get; }

    /// <summary>New Schematic on cell nodes.</summary>
    public IAsyncRelayCommand NewSchematicCommand { get; }

    /// <summary>Open Known File with the OS default handler.</summary>
    public IRelayCommand OpenExternalCommand { get; }

    /// <summary>Copy an external Known File into the workspace and re-point the reference.</summary>
    public IRelayCommand CopyToWorkspaceCommand { get; }

    /// <summary>Copy a Known File view into a NEW cell in the workspace (validated first).</summary>
    public IAsyncRelayCommand CopyToWorkspaceAsCellCommand { get; }
    public IRelayCommand CreateSchematicFromImageCommand { get; }
    public IRelayCommand CreateLayoutFromImageCommand { get; }
    public IRelayCommand CreateTouchstoneFromPlotCommand { get; }
    /// <summary>Opens this Touchstone file in the S-Parameter Viewer.</summary>
    public IRelayCommand OpenInSParameterViewerCommand { get; }
    /// <summary>brief NZ-2 — a new Data Display of this result's noise, gain and stability circles.</summary>
    public IRelayCommand OpenNoiseCirclesCommand { get; }
    /// <summary>brief NZ-8 — the envelope run's constellation, EVM table and spectrum in a new Data Display.</summary>
    public IRelayCommand OpenSignalQualityCommand { get; }
    /// <summary>brief TRN-5 — the transient run's waveforms, output spectrum and measures in a new Data Display.</summary>
    public IRelayCommand OpenTransientCommand { get; }
    /// <summary>R-rdh-2 — the harmonic-balance run's waveforms, output spectrum and measures in a new Data Display.</summary>
    public IRelayCommand OpenHbCommand { get; }
    /// <summary>brief-dfr32-3 R-dfr32-3-2 — moves the saved field files of this 3D view's or EM setup's runs to the Trash.</summary>
    public IRelayCommand DeleteSavedFieldsCommand { get; }

    /// <summary>brief-dfr32-3 — a 3D view or an EM setup whose runs hold saved fields: read when the row's menu opens
    /// (<see cref="RefreshDynamicMenuState"/>), never while the tree is built.</summary>
    public bool HasSavedFields => !IsDirectory && (Kind == NodeKind.EmSetupFile ||
                                  AbsolutePath.EndsWith(CircuitRF.Design.ThreeD.C3dPersistence.Extension, StringComparison.OrdinalIgnoreCase))
                                  && _actions?.HasSavedFields(this) == true;
    /// <summary>Builds a cell from a SPICE <c>.model</c> card in this file (Known File nodes only).</summary>
    public IAsyncRelayCommand CreateCellFromModelCardCommand { get; }

    /// <summary>Remove the Known File reference from .cws (does NOT delete the file on disk).</summary>
    public IRelayCommand RemoveKnownFileCommand { get; }

    /// <summary>Open this cell's primary schematic in a Content tab.</summary>
    public IRelayCommand OpenSchematicCommand { get; }

    /// <summary>Open this cell's primary symbol in a Content tab.</summary>
    public IRelayCommand OpenSymbolCommand { get; }

    /// <summary>Open this cell's primary layout in a Content tab.</summary>
    public IRelayCommand OpenLayoutCommand { get; }

    /// <summary>Open this cell's primary 3D view in the 3D editor.</summary>
    public IRelayCommand OpenThreeDCommand { get; }

    /// <summary>Edit Parameters — open this cell's <c>.ccell</c>, which a double-click no longer does
    /// when the cell has a schematic, layout or 3D view.</summary>
    public IRelayCommand EditParametersCommand { get; }

    /// <summary>New Layout — prompts for a name, creates .clay in this cell's layout/ folder, opens it.</summary>
    public IAsyncRelayCommand NewLayoutCommand { get; }

    /// <summary>New 3D View — prompts for a name, creates .c3d in this cell's 3d/ folder (making the
    /// folder when it is the cell's first 3D view).</summary>
    public IAsyncRelayCommand New3DViewCommand { get; }

    /// <summary>brief-em3d-48 — New 3D View from Layout: the cell's layout as the first instance of a new .c3d.</summary>
    public IAsyncRelayCommand New3DViewFromLayoutCommand { get; }

    /// <summary>Remove this file or directory (moves to Trash). Visible only for removable file/dir nodes.</summary>
    public IRelayCommand RemoveFileCommand { get; }

    /// <summary>Remove this .ctech (moves to Trash), after counting what still resolves to it and
    /// settling what the workspace default becomes. Visible only for TechFile nodes.</summary>
    public IAsyncRelayCommand RemoveTechnologyCommand { get; }

    /// <summary>Remove this cell folder (moves to Trash). Visible only for Cell nodes.</summary>
    public IAsyncRelayCommand RemoveCellCommand { get; }

    /// <summary>Duplicate this cell folder to a new name. Visible only for Cell nodes.</summary>
    public IAsyncRelayCommand DuplicateCellCommand { get; }

    /// <summary>Rename this cell folder. Visible only for Cell nodes.</summary>
    public IAsyncRelayCommand RenameCellCommand { get; }

    /// <summary>Duplicate… / Rename… on a file other documents refer to (<see cref="IsRenamableFile"/>).</summary>
    public IAsyncRelayCommand DuplicateFileCommand { get; }
    public IAsyncRelayCommand RenameFileCommand { get; }

    /// <summary>Save As Cell in New Workspace… — on a cell row the cell itself, on a view row the view's cell.</summary>
    public IAsyncRelayCommand SaveCellToNewWorkspaceCommand { get; }

    /// <summary>Save As View in New Workspace… — a view row's own file, with what it needs.</summary>
    public IAsyncRelayCommand SaveViewToNewWorkspaceCommand { get; }

    /// <summary>Close Workspace, on a cell or folder row — the tree header's own item, reachable without scrolling to
    /// the top.</summary>
    public IAsyncRelayCommand CloseWorkspaceCommand { get; }

    /// <summary>The rows that offer Close Workspace: a cell and a folder of the user's own.</summary>
    public bool OffersCloseWorkspace => IsCell || Kind == NodeKind.UserFolder;

    /// <summary>A cell view's row (<c>.csch</c>, <c>.csym</c>, <c>.clay</c>, <c>.c3d</c>): shows both Save As … in New
    /// Workspace items. Decided by the extension alone — the menu is bound for every row, so no disk is asked here; the
    /// command refuses in words a file that turns out to be in no cell.</summary>
    public bool IsCellViewFile => IsViewFile
        && Path.GetExtension(AbsolutePath).ToLowerInvariant() is ".csch" or ".csym" or ".clay" or ".c3d";

    /// <summary>Save this node: cell saves all dirty views; file saves only itself.</summary>
    public IAsyncRelayCommand SaveCommand { get; }

    /// <summary>Write this .ctech node into .cws as the workspace default technology.</summary>
    public IAsyncRelayCommand SetAsWorkspaceDefaultCommand { get; }

    /// <summary>Invalidate the cached Technology for this .ctech node (prompts first if a live,
    /// unsaved editor override exists for it).</summary>
    public IAsyncRelayCommand ReloadTechnologyCommand { get; }

    /// <summary>wbond.md §9.2 route 2 — add this .wBond's wires to the active schematic as a component.</summary>
    public IAsyncRelayCommand AddWBondToSchematicCommand { get; }

    /// <summary>wbond.md §9.2 route 3 — add this .wBond's wires AND its embedded geometry as a new cell.</summary>
    public IAsyncRelayCommand AddWBondAsCellCommand { get; }

    /// <summary>brief-authored-board-4 R-ab4-4b — create a part library for this <c>.crail</c>,
    /// seeded with the part numbers it asks about.</summary>
    public IAsyncRelayCommand NewPartLibraryForRailDocumentCommand { get; }

    // ── Primary-view availability (computed once at construction for cell nodes) ──

    public bool CanOpenSchematic { get; }
    public bool CanOpenSymbol    { get; }
    public bool CanOpenLayout    { get; }
    public bool CanOpenThreeD    { get; }

    // ── Tree state ─────────────────────────────────────────────────────────────

    private bool _isExpanded;
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            OnPropertyChanged();
            // SL4 R-sl4-10: expanding a referenced sub-tree that has not been read yet IS the
            // gesture that reads it. The flag is set first so the rescan's CollectExpandedPaths
            // sees this node expanded and the freshly-walked contents come back already open —
            // otherwise the user's click would appear to do nothing.
            if (value && HoldsUnreadReference) _onExpandUnreadReference?.Invoke(this);
            if (value && IsHznProject) RefreshHznChildren();      // HZN-3 — the first expansion reads the project
        }
    }

    /// <summary>
    /// True for a referenced library or workspace whose contents have not been walked yet — the node
    /// whose single child is the <see cref="NodeKind.NotReadYet"/> placeholder (R-sl4-11).
    /// </summary>
    public bool HoldsUnreadReference =>
        Kind is NodeKind.Library or NodeKind.ReferencedWorkspace
        && Children.Count == 1 && Children[0].Kind == NodeKind.NotReadYet;

    /// <summary>
    /// brief-em3d-98 R-em3d98-5 item 3 — a <c>.c3d</c> row's "solved" glyphs: pushed by the workspace (the open editor's
    /// in-memory answer, else the on-disk check run in the background), and put back by <see cref="Dock.ProjectTreeTool"/>
    /// after a rescan as the dirty mark is. Null for every other row, and until the check answers — no placeholder.
    /// </summary>
    private CircuitRF.Ui.ThreeD.SolveBadgeSet? _solveBadges;
    public CircuitRF.Ui.ThreeD.SolveBadgeSet? SolveBadges
    {
        get => _solveBadges;
        set { if (!Equals(_solveBadges, value)) { _solveBadges = value; OnPropertyChanged(); } }
    }

    // True when the cell has a dirty (unsaved) editing session.
    // Set by WorkspaceViewModel when any session for this cell's .csch changes dirty state.
    private bool _isDirty;
    public bool IsDirty
    {
        get => _isDirty;
        set { if (_isDirty != value) { _isDirty = value; OnPropertyChanged(); } }
    }

    /// <summary>
    /// TM1 R-tm1-12/-13 — true while a move-drop hovering over the tree would land HERE.
    ///
    /// <para><b>A row highlight, deliberately not an insertion caret.</b> The tree is SORTED, not
    /// user-ordered — <see cref="FilteredChildren"/> is rebuilt by the scanner on every refresh — so
    /// a caret between two rows would promise an ordering the tree cannot keep, and the first thing
    /// the user would do after dropping is watch the row jump elsewhere. A row highlight promises
    /// exactly what the operation delivers: <i>this folder</i>.</para>
    ///
    /// <para>Set only on the row that will actually RECEIVE the drop, which for a hover over a cell
    /// is that cell's parent — see <c>ProjectTreeTool.DropTargetFolder</c>.</para>
    /// </summary>
    private bool _isDropTarget;
    public bool IsDropTarget
    {
        get => _isDropTarget;
        set { if (_isDropTarget != value) { _isDropTarget = value; OnPropertyChanged(); } }
    }

    // All children (unfiltered) — used for expand-state collection before refresh.
    public ObservableCollection<ProjectTreeNodeViewModel> Children { get; }

    // Filtered children — the TreeDataTemplate's ItemsSource.  Cleared and rebuilt on
    // every filter-state change.  An empty collection means no expander arrow is shown.
    public ObservableCollection<ProjectTreeNodeViewModel> FilteredChildren { get; } = new();

    // ── Construction ───────────────────────────────────────────────────────────

    /// <param name="expandedPaths">
    /// Absolute paths that were expanded before a refresh; passed down recursively
    /// so restored expansion is set on initial construction (no second pass needed).
    /// </param>
    /// <param name="actions">
    /// Callback interface provided by WorkspaceViewModel; null when no workspace is set.
    /// </param>
    public ProjectTreeNodeViewModel(
        ProjectTreeNode         node,
        ProjectTreeFilterState  filter,
        HashSet<string>?        expandedPaths = null,
        ITreeActions?           actions       = null,
        ProjectTreeNodeViewModel? parent      = null,
        Action<ProjectTreeNodeViewModel>? onExpandUnreadReference = null)
    {
        _node    = node;
        _filter  = filter;
        _actions = actions;
        _parent  = parent;

        ReferenceScope =
            node.IsReferencedCell               ? ReferenceBranch.Cell
            : node.Kind == NodeKind.ReferencedWorkspace ? ReferenceBranch.Workspace
            : node.Kind == NodeKind.Library             ? ReferenceBranch.Library
            : parent?.ReferenceScope;
        _onExpandUnreadReference = onExpandUnreadReference;

        // Workspace root is always expanded initially; other nodes restore from saved paths.
        _isExpanded = node.Kind == NodeKind.Workspace
            || (expandedPaths?.Contains(node.AbsolutePath) ?? false);

        // Resolve primary-view availability for cell nodes (a couple of Directory.GetFiles calls).
        if (node.Kind == NodeKind.Cell)
        {
            CanOpenSchematic = CellFolder.ResolvePrimary(node.AbsolutePath, ViewType.Schematic).State
                is PrimaryState.SoleFile or PrimaryState.NamedPresent;
            CanOpenSymbol = CellFolder.ResolvePrimary(node.AbsolutePath, ViewType.Symbol).State
                is PrimaryState.SoleFile or PrimaryState.NamedPresent;
            CanOpenLayout = CellFolder.ResolvePrimary(node.AbsolutePath, ViewType.Layout).State
                is PrimaryState.SoleFile or PrimaryState.NamedPresent;
            CanOpenThreeD = CellFolder.ResolvePrimary(node.AbsolutePath, ViewType.ThreeD).State
                is PrimaryState.SoleFile or PrimaryState.NamedPresent;
        }

        // Build child VMs recursively; each child applies the same filter state.
        Children = new ObservableCollection<ProjectTreeNodeViewModel>(
            IsHznProject
                ? HznInitialChildren(open: _isExpanded)
                : node.Children.Select(c => new ProjectTreeNodeViewModel(
                    c, filter, expandedPaths, actions, parent: this,
                    onExpandUnreadReference: onExpandUnreadReference)));

        // React to filter-state changes — ONLY at the root. ApplyFilter is already a full recursive
        // pass, and it has to be: the text filter (§3.3a) hands each node whether an ANCESTOR matched,
        // which a node re-filtering itself in isolation cannot know. Every node subscribing would run
        // n redundant passes and leave correctness resting on handler ORDER (children subscribe during
        // their own construction, so the root happens to run last and overwrite them) — true today,
        // and silently broken by any future change to when children are built.
        if (_parent is null)
            _filter.PropertyChanged += (_, e) =>
            {
                // HasSearchQuery is DERIVED from SearchQuery and is raised alongside it, so reacting
                // to both ran the entire filter TWICE for every keystroke — measured at 2 x 4,221
                // node passes and 16,882 collection notifications on a 600-cell workspace. Nothing
                // derived belongs in this set; only a real filter input does.
                if (e.PropertyName is nameof(ProjectTreeFilterState.HasSearchQuery)
                                   or nameof(ProjectTreeFilterState.IsSearching)
                                   or nameof(ProjectTreeFilterState.SearchTerm)
                                   or nameof(ProjectTreeFilterState.AllOn)
                                   or nameof(ProjectTreeFilterState.NewestFirst)) return;
                // SetAll assigns ten categories and then raises CategoriesChanged once — one pass,
                // not ten.
                if (_filter.IsBatching) return;
                ApplyFilter();
            };

        ApplyFilter();

        // ── Wire commands ──────────────────────────────────────────────────────

        InitHznCommands();

        ActivateCommand = new RelayCommand(() => _actions?.OpenNode(this));

        MakePrimaryCommand = new RelayCommand(
            () => _actions?.MakePrimary(this),
            () => _actions is not null && IsViewFile);

        RevealCommand = new RelayCommand(
            () => _actions?.Reveal(this),
            () => _actions is not null && CanReveal);

        CopyPathCommand     = new AsyncRelayCommand(() => PathClipboard.CopyAsync(AbsolutePath, full: false),
                                                    () => CanCopyPath);
        CopyFullPathCommand = new AsyncRelayCommand(() => PathClipboard.CopyAsync(AbsolutePath, full: true),
                                                    () => CanCopyPath);

        OpenViewCommand = new RelayCommand(
            () => _actions?.OpenViewFolder(this),
            () => _actions is not null && IsViewFolder);

        RemoveAllViewsCommand = new AsyncRelayCommand(
            () => _actions?.RemoveAllViewsAsync(this) ?? Task.CompletedTask,
            () => _actions is not null && IsOwnViewFolder);

        OpenReferencedWorkspaceCommand = new RelayCommand(
            () => { if (ForeignWorkspaceCws is { } cws) _actions?.OpenWorkspacePathInNewWindow(cws); },
            () => CanOpenReferencedWorkspace);

        RemoveWorkspaceReferenceCommand = new AsyncRelayCommand(
            () => _actions?.RemoveWorkspaceReferenceAsync(this) ?? Task.CompletedTask,
            () => _actions is not null && IsReferencedWorkspace);

        ToggleReferenceEditableCommand = new AsyncRelayCommand(
            () => _actions?.ToggleReferenceEditableAsync(this) ?? Task.CompletedTask,
            () => _actions is not null && IsReferencedWorkspace);

        TogglePinCommand = new AsyncRelayCommand(
            () => _actions?.TogglePinAsync(this) ?? Task.CompletedTask,
            () => _actions is not null && IsReferencedWorkspace);

        TakeNewerVersionCommand = new AsyncRelayCommand(
            () => _actions?.TakeNewerVersionAsync(this) ?? Task.CompletedTask,
            () => _actions is not null && HasNewerVersion);

        RemoveCellReferenceCommand = new AsyncRelayCommand(
            () => _actions?.RemoveCellReferenceAsync(this) ?? Task.CompletedTask,
            () => _actions is not null && IsReferencedCell);

        NewCellCommand = new AsyncRelayCommand(
            () => _actions?.NewCellAsync(this) ?? Task.CompletedTask,
            () => _actions is not null && CanCreateInside);

        NewFolderCommand = new AsyncRelayCommand(
            () => _actions?.NewFolderAsync(this) ?? Task.CompletedTask,
            () => _actions is not null && CanCreateInside);

        NewTechnologyCommand = new AsyncRelayCommand(
            () => _actions?.NewTechnologyAsync(this) ?? Task.CompletedTask,
            () => _actions is not null && CanCreateInside);

        NewSymbolCommand = new AsyncRelayCommand(
            () => _actions?.NewSymbolAsync(this) ?? Task.CompletedTask,
            () => _actions is not null && IsCell);

        NewSchematicCommand = new AsyncRelayCommand(
            () => _actions?.NewSchematicAsync(this) ?? Task.CompletedTask,
            () => _actions is not null && IsCell);

        NewLayoutCommand = new AsyncRelayCommand(
            () => _actions?.NewLayoutAsync(this) ?? Task.CompletedTask,
            () => _actions is not null && IsCell);

        New3DViewCommand = new AsyncRelayCommand(
            () => _actions?.New3DViewAsync(this) ?? Task.CompletedTask,
            () => _actions is not null && IsCell);

        New3DViewFromLayoutCommand = new AsyncRelayCommand(
            () => _actions?.New3DViewFromLayoutAsync(this) ?? Task.CompletedTask,
            () => _actions is not null && IsCell);

        OpenExternalCommand = new RelayCommand(
            () => _actions?.OpenExternal(this),
            () => _actions is not null && IsKnownFile && !IsWarning);

        CopyToWorkspaceCommand = new RelayCommand(
            () => _actions?.CopyToWorkspace(this),
            () => _actions is not null && IsKnownFile && !IsWarning && !IsInsideWorkspace);

        CopyToWorkspaceAsCellCommand = new AsyncRelayCommand(
            () => _actions?.CopyKnownFileToWorkspaceAsCellAsync(this) ?? Task.CompletedTask,
            () => _actions is not null && IsKnownFileCopyableAsCell);

        CreateSchematicFromImageCommand = new RelayCommand(
            () => _actions?.CreateFromImageFile(this, makeSchematic: true),
            () => Recognition.ImageEntryPoints.SchematicFromImageOffered && _actions is not null && IsImageFile);

        CreateLayoutFromImageCommand = new RelayCommand(
            () => _actions?.CreateFromImageFile(this, makeSchematic: false),
            () => _actions is not null && IsImageFile);

        CreateTouchstoneFromPlotCommand = new RelayCommand(
            () => _actions?.CreateTouchstoneFromImageFile(this),
            () => _actions is not null && IsImageFile);

        OpenInSParameterViewerCommand = new RelayCommand(
            () => _actions?.OpenInSParameterViewer(this),
            () => _actions is not null && IsTouchstoneFile);

        OpenNoiseCirclesCommand = new RelayCommand(
            () => _actions?.OpenNoiseCircles(this),
            () => _actions is not null && IsResultFile);

        OpenSignalQualityCommand = new RelayCommand(
            () => _actions?.OpenSignalQuality(this),
            () => _actions is not null && IsResultFile);

        OpenTransientCommand = new RelayCommand(
            () => _actions?.OpenTransient(this),
            () => _actions is not null && IsResultFile);

        OpenHbCommand = new RelayCommand(
            () => _actions?.OpenHb(this),
            () => _actions is not null && IsResultFile);

        DeleteSavedFieldsCommand = new RelayCommand(() => _actions?.DeleteSavedFields(this), () => _actions is not null);

        CreateCellFromModelCardCommand = new AsyncRelayCommand(
            () => _actions?.CreateCellFromModelCardAsync(this) ?? Task.CompletedTask,
            () => _actions is not null && IsModelCardFile);

        RemoveKnownFileCommand = new RelayCommand(
            () => _actions?.RemoveKnownFile(this),
            () => _actions is not null && IsKnownFile);

        OpenSchematicCommand = new RelayCommand(
            () => _actions?.OpenCellSchematic(this),
            () => _actions is not null && IsCell && CanOpenSchematic);

        OpenSymbolCommand = new RelayCommand(
            () => _actions?.OpenCellSymbol(this),
            () => _actions is not null && IsCell && CanOpenSymbol);

        OpenLayoutCommand = new RelayCommand(
            () => _actions?.OpenCellLayout(this),
            () => _actions is not null && IsCell && CanOpenLayout);

        OpenThreeDCommand = new RelayCommand(
            () => _actions?.OpenCellThreeD(this),
            () => _actions is not null && IsCell && CanOpenThreeD);

        EditParametersCommand = new RelayCommand(
            () => _actions?.OpenCellParameters(this),
            () => _actions is not null && IsCell);

        RemoveFileCommand = new RelayCommand(
            () => _actions?.RemoveFile(this),
            () => _actions is not null && IsRemovableFile);

        RemoveTechnologyCommand = new AsyncRelayCommand(
            () => _actions?.RemoveTechnologyAsync(this) ?? Task.CompletedTask,
            () => _actions is not null && IsTechFile);

        RemoveCellCommand = new AsyncRelayCommand(
            () => _actions?.RemoveCellAsync(this) ?? Task.CompletedTask,
            () => _actions is not null && IsOwnCell);

        DuplicateCellCommand = new AsyncRelayCommand(
            () => _actions?.DuplicateCellAsync(this) ?? Task.CompletedTask,
            () => _actions is not null && IsOwnCell);

        RenameCellCommand = new AsyncRelayCommand(
            () => _actions?.RenameCellAsync(this) ?? Task.CompletedTask,
            () => _actions is not null && IsOwnCell);

        DuplicateFileCommand = new AsyncRelayCommand(
            () => _actions?.DuplicateFileAsync(this) ?? Task.CompletedTask,
            () => _actions is not null && IsRenamableFile);

        RenameFileCommand = new AsyncRelayCommand(
            () => _actions?.RenameFileAsync(this) ?? Task.CompletedTask,
            () => _actions is not null && IsRenamableFile);

        SaveCellToNewWorkspaceCommand = new AsyncRelayCommand(
            () => _actions?.SaveToNewWorkspaceAsync(this, NewWorkspaceScope.Cell) ?? Task.CompletedTask,
            () => _actions is not null && (IsOwnCell || IsCellViewFile));

        SaveViewToNewWorkspaceCommand = new AsyncRelayCommand(
            () => _actions?.SaveToNewWorkspaceAsync(this, NewWorkspaceScope.View) ?? Task.CompletedTask,
            () => _actions is not null && IsCellViewFile);

        CloseWorkspaceCommand = new AsyncRelayCommand(
            () => _actions?.CloseWorkspaceFromTreeAsync() ?? Task.CompletedTask,
            () => _actions is not null && OffersCloseWorkspace);

        SaveCommand = new AsyncRelayCommand(
            () => _actions?.SaveNodeAsync(this) ?? Task.CompletedTask);

        SetAsWorkspaceDefaultCommand = new AsyncRelayCommand(
            () => _actions?.SetAsWorkspaceDefaultAsync(this) ?? Task.CompletedTask,
            () => _actions is not null && IsTechFile);

        ReloadTechnologyCommand = new AsyncRelayCommand(
            () => _actions?.ReloadTechnologyAsync(this) ?? Task.CompletedTask,
            () => _actions is not null && IsTechFile);

        AddWBondToSchematicCommand = new AsyncRelayCommand(
            () => _actions?.AddWBondToSchematicAsync(this) ?? Task.CompletedTask,
            () => _actions is not null && IsWBondFile);

        AddWBondAsCellCommand = new AsyncRelayCommand(
            () => _actions?.AddWBondAsCellAsync(this) ?? Task.CompletedTask,
            () => _actions is not null && IsWBondFile);

        NewPartLibraryForRailDocumentCommand = new AsyncRelayCommand(
            () => _actions?.NewPartLibraryForRailDocumentAsync(this) ?? Task.CompletedTask,
            () => _actions is not null && IsRailFile);
    }

    /// <summary>
    /// Fires INPC for properties that depend on live state (dirty flag, dirty-header) so the
    /// context menu shows current values when it opens.  Called by the Opening handler in the view.
    /// </summary>
    public void RefreshDynamicMenuState()
    {
        OnPropertyChanged(nameof(IsSaveable));
        OnPropertyChanged(nameof(SaveHeader));
        OnPropertyChanged(nameof(IsWorkspaceDefaultTech));
        OnPropertyChanged(nameof(HasSavedFields));
    }

    // ── Filter ─────────────────────────────────────────────────────────────────

    /// <param name="ancestorMatchedSearch">True when this node's own name did not have to match
    /// because an ANCESTOR's did. Without this, searching for a cell would show the cell row and
    /// then hide everything inside it (its schematic/symbol/layout are named for their views, not
    /// for the cell), so the one row you were looking for could not be opened into.</param>
    internal void ApplyFilter(bool ancestorMatchedSearch = false)
    {
        _ownNameMatched  = _filter.IsSearching && MatchesSearchText();
        _searchSatisfied = ancestorMatchedSearch || MatchesSearchText();

        // Bottom-up: children must be filtered before we check ancestor-preservation.
        foreach (var child in Children)
            child.ApplyFilter(_searchSatisfied);

        // Is there a real match somewhere below? This is what the auto-expand reads — NOT "do I have
        // visible children", which is true of everything a match passes through.
        _matchBelow = false;
        foreach (var child in Children)
            if (child._ownNameMatched || child._matchBelow) { _matchBelow = true; break; }

        if (SyncFilteredChildren())
            OnPropertyChanged(nameof(FilteredChildren));

        ApplySearchExpansion();
    }

    /// <summary>
    /// Brings <see cref="FilteredChildren"/> in line with what the filters now allow, touching it ONLY
    /// where it actually differs. Returns true when anything changed.
    ///
    /// <para><b>This used to be <c>Clear()</c> followed by re-adding every visible child</b>, and that
    /// is what made typing in the search box feel slow (owner, 2026-08-25). The matching itself is
    /// cheap — 1.5 ms for a 4,221-node tree — but each of those notifications is work Avalonia must do
    /// on the UI thread: a Reset tears down every realized container for that node, and each Add
    /// builds one back. <c>ObservableCollection.Clear()</c> raises its Reset <b>even when the
    /// collection is empty</b>, so every LEAF in the tree announced a teardown on every keystroke while
    /// its (zero) children could not possibly have changed. Measured: ~16,882 notifications per
    /// keystroke, against a few dozen that describe a real change.</para>
    ///
    /// <para>By name, both lists are subsequences of <see cref="Children"/> in the same order, and the walk below is one
    /// pass of removals and insertions. Newest first, a row that is there but later on is moved.</para>
    /// </summary>
    private bool SyncFilteredChildren()
    {
        _desired.Clear();
        foreach (var child in Children)
            if (child.IsVisibleUnderFilter())
                _desired.Add(child);
        SortNewestFirst();

        // The overwhelmingly common case on a keystroke: this node's visible set is exactly what it
        // already was. Say nothing at all.
        if (_desired.Count == FilteredChildren.Count)
        {
            bool same = true;
            for (int i = 0; i < _desired.Count; i++)
                if (!ReferenceEquals(_desired[i], FilteredChildren[i])) { same = false; break; }
            if (same) return false;
        }

        int at = 0;
        var wanted = new HashSet<ProjectTreeNodeViewModel>(_desired);
        foreach (var want in _desired)
        {
            // Filtered out: remove exactly those, rather than removing `want` too and adding it straight back.
            while (at < FilteredChildren.Count && !wanted.Contains(FilteredChildren[at])) FilteredChildren.RemoveAt(at);
            if (at < FilteredChildren.Count && ReferenceEquals(FilteredChildren[at], want)) { at++; continue; }

            int found = -1;
            for (int i = at + 1; i < FilteredChildren.Count; i++)
                if (ReferenceEquals(FilteredChildren[i], want)) { found = i; break; }

            if (found >= 0)
                FilteredChildren.Move(found, at);    // the order changed
            else
                FilteredChildren.Insert(at, want);   // newly visible

            at++;
        }

        while (FilteredChildren.Count > at) FilteredChildren.RemoveAt(FilteredChildren.Count - 1);
        return true;
    }

    /// <summary>
    /// The rows of the workspace, or of a folder in it, newest first when that is the order. A cell's own rows keep theirs: its views are
    /// always listed the same way. A row with no time (a reference) stays behind those that have one, in its usual order.
    /// </summary>
    private void SortNewestFirst()
    {
        if (!_filter.NewestFirst || Kind is not (NodeKind.Workspace or NodeKind.UserFolder) || _desired.Count < 2) return;
        DateTime TimeOf(ProjectTreeNodeViewModel row) => _filter.ModifiedTimes.TryGetValue(row.AbsolutePath, out var at) ? at : DateTime.MinValue;
        var sorted = _desired.OrderByDescending(TimeOf).ToList();   // stable, so equal times stay by name
        _desired.Clear();
        _desired.AddRange(sorted);
    }

    /// <summary>Which referenced branch a node belongs to, if any — the filter toggle that owns it.</summary>
    private enum ReferenceBranch { Library, Workspace, Cell }

    /// <summary>
    /// The referenced branch this node is part of, or null when it is ordinary workspace content.
    /// Computed once, from the node's own kind and its parent's answer, so the filter never walks
    /// upward per node per pass. SL4's "not read yet" placeholder inherits it like any other child —
    /// it IS the branch as far as the filter is concerned, and a rule that could hide it would leave
    /// the branch rendering empty, which is the one thing the placeholder exists to prevent.
    /// </summary>
    private ReferenceBranch? ReferenceScope { get; }

    /// <summary>Scratch buffer for <see cref="SyncFilteredChildren"/> — per node rather than per call,
    /// so a full-tree pass allocates nothing.</summary>
    private readonly List<ProjectTreeNodeViewModel> _desired = [];

    /// <summary>True when this node is on a path the text filter kept — either its own name matched
    /// or an ancestor's did. Always true when no text filter is active.</summary>
    private bool _searchSatisfied = true;

    /// <summary>True when THIS node's own name matched the live query — not "was kept by the filter",
    /// which is also true of everything a matched ancestor passes through.</summary>
    private bool _ownNameMatched;

    /// <summary>True when some descendant's own name matched. Together with
    /// <see cref="_ownNameMatched"/> this is the auto-expand rule — see
    /// <see cref="ApplySearchExpansion"/>.</summary>
    private bool _matchBelow;

    /// <summary>This node's expansion state before the current search forced it open, or null when
    /// no search has forced it. Restored the moment the search box is cleared, so browsing a large
    /// workspace does not leave every folder hanging open behind the user.</summary>
    private bool? _expandedBeforeSearch;

    private bool MatchesSearchText()
    {
        if (!_filter.HasSearchQuery) return true;

        // The workspace ROOT never matches on its own name (owner, 2026-08-25: "if I enter the
        // project name into the filter search, all the files show up"). Its Name IS the workspace
        // name, and a node whose name matches passes its ENTIRE subtree through — which is the right
        // rule for a folder the user can see and clicked toward, and catastrophic here, because the
        // root is the ancestor of everything. Typing the workspace's own name therefore granted the
        // whole tree a free pass and the filter appeared to do nothing.
        //
        // It is also the one node that is never RENDERED: the panel header already names the
        // workspace and the TreeView binds to this node's children, so there is not even a matched
        // row on screen to explain the result. Excluding it costs nothing — no visible row is lost.
        if (Kind == NodeKind.Workspace) return false;

        return Name.Contains(_filter.SearchTerm, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A match six levels down is invisible behind a collapsed folder, so a live search opens the
    /// path to it — and puts it back the way it was when the box is cleared.
    ///
    /// <para><b>It opens the path to a match and the match itself, and nothing else.</b> The rule was
    /// originally "expand anything with visible children", which is true of every node a match passes
    /// its subtree through — so typing a single character expanded the ENTIRE tree and the TreeView
    /// had to realize a container for all 4,220 nodes of a 600-cell workspace (measured). That is a
    /// search REVEALING its matches vs. a search flinging every folder open, and the difference is
    /// most of what "search feels slow" was: the deepest and most numerous level — a matched cell's
    /// <c>schematic</c>/<c>symbol</c>/<c>layout</c> folders and their files — is exactly the part
    /// nobody searched for.</para>
    ///
    /// <para>A matched node is still expanded itself, so typing an import folder's name does show what
    /// is inside it (§1.1a) — one level, not its whole subtree.</para>
    /// </summary>
    private void ApplySearchExpansion()
    {
        if (_filter.IsSearching)
        {
            _expandedBeforeSearch ??= IsExpanded;
            if (_matchBelow || _ownNameMatched) IsExpanded = true;
        }
        else if (_expandedBeforeSearch is { } saved)
        {
            IsExpanded = saved;
            _expandedBeforeSearch = null;
        }
    }

    private bool IsVisibleUnderFilter()
    {
        var f = _filter;

        // Everything under a referenced root answers to that root's own toggle rather than to Cells
        // (owner, 2026-09-04). Ancestor-preservation keeps a row whose descendants are visible, so a
        // branch whose cells rode the Cells toggle could not be hidden by its own checkbox at all —
        // turning "Referenced Workspaces" off simply did nothing while Cells was on. One toggle owns
        // one branch, top to bottom.
        if (ReferenceScope is { } scope)
        {
            bool branchOn = scope switch
            {
                ReferenceBranch.Cell      => f.ReferencedCells,
                ReferenceBranch.Workspace => f.ReferencedWorkspaces,
                _                         => f.Libraries,
            };
            return (branchOn && _searchSatisfied) || FilteredChildren.Count > 0;
        }

        bool ownMatch = Kind switch
        {
            NodeKind.Workspace       => true,
            // A cell satisfies Cells; a TestBench cell ALSO satisfies TestBenches.
            NodeKind.Cell            => f.Cells || (f.TestBenches && IsTestBench),
            NodeKind.CellViewFolder  => f.Cells,
            NodeKind.ViewFile        => f.Cells,
            NodeKind.LibrariesGroup  => f.Libraries,
            NodeKind.DataDisplayFile => f.DataDisplays,
            NodeKind.DataDisplayTemplateFile => f.DataDisplays,
            // A .charm is a results-facing document beside a .cdd — same toggle, no seventh checkbox.
            NodeKind.HarmonicaFile   => f.DataDisplays,
            // A .wBond is a design document; it rides the Cells toggle rather than earning its own.
            NodeKind.WBondFile       => f.Cells,
            // A .crail is a design document about one board; it rides the Cells toggle for the
            // .wBond's reason rather than earning a checkbox of its own.
            NodeKind.RailFile        => f.Cells,
            // A .csmith is a design document about one matching network; it rides the Cells toggle
            // for the .wBond's and .crail's reason rather than earning a checkbox of its own.
            NodeKind.SmithFile       => f.Cells,
            NodeKind.ModelComposerFile => f.Cells,
            NodeKind.ChainFile       => f.Cells,
            // A .hzn is a 3D design document: Cells, as a .wBond. Its rows answer with it (or with Known Files when it is one).
            NodeKind.HznFile         => f.Cells,
            NodeKind.NotReadYet or NodeKind.HznDesign3D or NodeKind.HznDesignCircuit or NodeKind.HznRefusal
                when _parent is { IsHznProject: true } => HznRowVisibleUnder(f),
            // A .crlib is the model half of a design document — it rides the Cells toggle for the
            // .wBond's, .crail's and .csmith's reason rather than earning a checkbox of its own.
            NodeKind.PartLibraryFile => f.Cells,
            NodeKind.ColorThemeFile  => f.ColorThemes,
            NodeKind.TechFile        => f.TechFiles,
            // A material library is process configuration a technology names: shown with the technologies.
            NodeKind.MaterialLibraryFile => f.TechFiles,
            // An EM setup is process/analysis configuration alongside the technology it reads, so it
            // rides the same filter toggle rather than earning a seventh checkbox of its own.
            NodeKind.EmSetupFile     => f.TechFiles,
            NodeKind.KnownFile       => f.KnownFiles,
            NodeKind.KnownFilesGroup => f.KnownFiles,
            NodeKind.UserFolder      => f.WorkspaceFileSystem,
            NodeKind.OtherFile       => f.WorkspaceFileSystem,
            _                        => true,
        };

        // Ancestor-preservation: visible if this node survives BOTH filters on its own merits, OR
        // any descendant is visible. The two filters are ANDed — a category toggle that hides a kind
        // must go on hiding it while a search is running, or clearing a checkbox would appear to do
        // nothing the moment the user typed anything.
        return (ownMatch && _searchSatisfied) || FilteredChildren.Count > 0;
    }
}
