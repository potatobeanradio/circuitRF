using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CircuitRF.Ui.Docking;
using Dock.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;
using Dock.Model.Mvvm;
using Dock.Model.Mvvm.Controls;
using Dock.Model.Mvvm.Core;

namespace CircuitRF.Ui.ViewModels.Dock;

/// <summary>
/// Builds the Dock layout from a <see cref="CwsDockLayout"/> — the same schema
/// <c>.cws</c> persists and Hide/Show Dockers stashes (brief-dock-layout-persistence.md
/// R-dock-10). There is ONE builder; the §2.0 default arrangement is simply
/// <see cref="DockLayoutDefaults.Default"/> fed through it, so the restore path is exercised on
/// every launch rather than only when a saved layout happens to exist.
///
/// The §2.0 default it produces:
///   RootDock
///     ProportionalDock (Horizontal)
///       ProportionalDock (Vertical)     [20% width — left column, full height]
///         ToolDock  group 0              [65% of left — Project Tree + Library Palette]
///         ToolDock  group 1              [35% of left — Properties + Analyses]
///       ProportionalDock (Vertical)     [document column]
///         DocumentDock
///         ToolDock  Messages             [20% — Bottom side, inside the document column]
///
/// Both left ToolDocks are tabbed. Tab switching works correctly because App.axaml applies
/// CrfToolControlCachedContentTemplate (the tool analog of DockDocumentControlCachedContentTemplate):
/// a plain ContentControl replaces DeferredContentControl+ControlRecyclingDataTemplate so
/// Avalonia re-resolves the App DataTemplate on each tab switch, realizing the correct view
/// for the new dockable type rather than retaining the previously realized view.
///
/// Messages is aligned with the document area only (not spanning the left panel).
/// The left column spans the full window height so both left panels share the height.
/// </summary>
public partial class CircuitRfDockFactory : Factory
{
    // Expose the document dock so WorkspaceViewModel can add/remove tabs.
    private IDocumentDock? _documentDock;
    public IDocumentDock? DocumentDock => _documentDock;

    /// <summary>
    /// One pane of a restored SPLIT document area: the dock that was built for it, and the documents
    /// the saved layout says belong in it.
    /// </summary>
    /// <param name="Dock">The document dock built for this pane.</param>
    /// <param name="Documents">Workspace-relative keys, in tab order.</param>
    /// <param name="Active">Key of the pane's visible tab, or null.</param>
    public readonly record struct RestoredDocumentPane(
        IDocumentDock Dock, IReadOnlyList<string> Documents, string? Active);

    /// <summary>
    /// Panes produced by the last <see cref="CreateLayoutFromState"/> when the saved layout described
    /// a SPLIT document area — empty otherwise (the ordinary single-tab-strip case).
    ///
    /// <para>The builder only creates the docks; it does not move documents into them, because a
    /// document belongs to the workspace (file identity, dirty tracking, undo routing) and the factory
    /// has no business resolving one. The workspace does the moving, exactly as it already does for
    /// restored torn-off windows.</para>
    /// </summary>
    public IReadOnlyList<RestoredDocumentPane> RestoredDocumentPanes { get; private set; } = [];

    // Expose the ToolDock hosting the Project Tree so launch-pane focus can be applied after layout init.
    private IToolDock? _projectTreeDock;
    public IToolDock? ProjectTreeDock => _projectTreeDock;

    // The root produced by the last BuildLayout, so a rebuild can carry over floating DOCUMENT
    // windows that already exist as real OS windows (see CarryOverDocumentWindows).
    private IRootDock? _currentRoot;

    // Expose the dock tools so WorkspaceViewModel can access the message sink and properties panel.
    public MessagesTool?     MessagesTool     { get; private set; }
    public ProjectTreeTool?  ProjectTreeTool  { get; private set; }
    public PropertiesTool?   PropertiesTool   { get; private set; }
    public AnalysesTool?     AnalysesTool     { get; private set; }
    public PaletteTool?      PaletteTool      { get; private set; }
    public DrcTool?          DrcTool          { get; private set; }

    /// <summary>brief-lvs-12-gui.md's LVS results panel — <see cref="DrcTool"/>'s own contract,
    /// following the active layout.</summary>
    public LvsTool?          LvsTool          { get; private set; }

    /// <summary>brief-find-instance-panel.md's Instances panel — the focused schematic's or layout's
    /// placed components, following the focused document as the DRC and LVS panels do.</summary>
    public InstancesTool?    InstancesTool    { get; private set; }

    /// <summary>brief-impedance-3's Impedance panel, following the active layout as the DRC and LVS
    /// panels do.</summary>
    public ImpedanceTool?    ImpedanceTool    { get; private set; }

    /// <summary>brief-review-6's Review panel, following the active layout as the Impedance panel does.</summary>
    public ReviewTool?       ReviewTool       { get; private set; }

    /// <summary>brief-ipx-1's Nets panel, following the active layout as the Review panel does.</summary>
    public NetsTool?         NetsTool         { get; private set; }

    /// <summary>brief-tuneopt-4's Tuning panel, following the focused schematic and tabbed behind Analyses.</summary>
    public TuningTool?       TuningTool       { get; private set; }
    /// <summary>brief-tuneopt-10's Optimizer panel, following the focused schematic and tabbed behind Tuning.</summary>
    public OptimizerTool?    OptimizerTool    { get; private set; }
    /// <summary>brief-yield-10's Yield panel, following the focused schematic and tabbed behind the Optimizer.</summary>
    public YieldTool?        YieldTool        { get; private set; }
    /// <summary>brief-sens-3's Sensitivity panel — the Yield panel's view, one mode — tabbed between the Optimizer and Yield.</summary>
    public SensitivityTool?  SensitivityTool  { get; private set; }

    /// <summary>
    /// RC-10's one history panel (§5.10) — the versions and the restore points in one list.
    /// <b>Replaces the two properties this factory carried before</b>, which is what makes "a layout
    /// naming both retired ids collapses to one instance" true rather than aspirational: an id maps to
    /// an INSTANCE here, so two surviving entries would put one dockable into two docks.
    /// </summary>
    public HistoryTool? HistoryTool { get; private set; }

    /// <summary>wbond.md §10.1 (WB39a/M3) — the two wBond panels, following the active layout.</summary>
    public WBondProfileTool?    WBondProfileTool    { get; private set; }
    public WBondInductanceTool? WBondInductanceTool { get; private set; }

    /// <summary>
    /// The workspace this factory serves. Set once, immediately after construction — a factory is
    /// per view model, which is what makes it the authority on who owns a float it creates
    /// (MW1 R-mw1-11).
    /// </summary>
    public WorkspaceViewModel? Owner { get; set; }

    public CircuitRfDockFactory()
    {
        // Required for tab tear-off: tells Dock what window type to create when a tab
        // is dragged outside the DockControl bounds.  DockControl.HostWindowFactory
        // is also set in WorkspaceWindow code-behind (belt-and-suspenders).
        // CrfHostWindow redirects the OS close box for TOOL tear-offs to its own teardown (Dock's
        // own close path crashes for a tool); document tear-offs still close normally.
        //
        // Every float is STAMPED with its owning workspace here, at the one point Dock ever asks for
        // a host window (see InitDockWindow's note on why the locator is unconditional). Ownership is
        // then a fact rather than a heuristic — see CrfHostWindow.OwningWorkspace.
        DefaultHostWindowLocator = () => new CrfHostWindow { OwningWorkspace = Owner };
    }

    // ── Layout construction ───────────────────────────────────────────────────

    public override IRootDock CreateLayout() =>
        BuildLayout(DockLayoutDefaults.Default(), freshTools: true, preserveDocumentDock: false);

    /// <summary>
    /// Full reset — creates fresh tool instances and a welcome stub DocumentDock.
    /// Used by New Workspace to start a completely clean session.
    /// </summary>
    public IRootDock CreateDefaultLayout() => CreateLayout();

    /// <summary>
    /// Full reset (fresh tool instances, welcome stub DocumentDock) built around an arbitrary
    /// arrangement rather than the hardcoded §2.0 default — lets a caller honor the Settings ▸ On
    /// Launch ▸ Window Layout preference (<see cref="DockLayoutDefaults.For"/>) when starting a
    /// completely clean session, e.g. New Workspace, Open Workspace, or Close Workspace.
    /// </summary>
    public IRootDock CreateDefaultLayout(CwsDockLayout state) =>
        BuildLayout(state, freshTools: true, preserveDocumentDock: false);

    /// <summary>
    /// Geometry-only reset — rebuilds the default proportional skeleton while
    /// re-hosting the EXISTING <see cref="DocumentDock"/> (with all open tabs,
    /// active tab, and selection intact) and the existing tool instances.
    /// Used by View → Reset Layout so document content is never discarded.
    /// </summary>
    public IRootDock CreateLayoutPreservingContent(CwsDockLayout? state = null) =>
        BuildLayout(state ?? DockLayoutDefaults.Default(), freshTools: false, preserveDocumentDock: true);

    /// <summary>
    /// Rebuilds the shell around an arbitrary arrangement while keeping every open document and
    /// every tool instance. This is the one entry point used by both <c>.cws</c> layout restore and
    /// the Hide/Show Dockers toggle.
    /// </summary>
    /// <param name="state">The arrangement to apply.</param>
    /// <param name="floatingGeometry">
    /// Validates each floating window's saved rectangle against the screens that actually exist
    /// (R-dock-6). Supplied by the caller because screen enumeration is an Avalonia concern; when
    /// null, saved geometry is used as-is (headless/test path).
    /// </param>
    public IRootDock CreateLayoutFromState(
        CwsDockLayout state,
        Func<CwsFloatingWindow, ScreenRect>? floatingGeometry = null,
        Func<string, bool>? documentIsOpen = null) =>
        BuildLayout(state, freshTools: false, preserveDocumentDock: true, floatingGeometry, documentIsOpen);

    /// <summary>
    /// The single layout builder. Every arrangement in the app — default, restored, collapsed —
    /// comes through here.
    /// </summary>
    private IRootDock BuildLayout(
        CwsDockLayout state,
        bool freshTools,
        bool preserveDocumentDock,
        Func<CwsFloatingWindow, ScreenRect>? floatingGeometry = null,
        Func<string, bool>? documentIsOpen = null)
    {
        // Every tool float is about to be rebuilt from the schema (docked, re-floated, or closed), so
        // the previous root's tool windows must go — otherwise the OS windows outlive the model that
        // owns them and a workspace reopened after a close comes back with a duplicate of every panel
        // that happened to be torn off. Document floats are deliberately untouched (see the method).
        PurgeClosedHostWindows();
        CloseFloatingToolWindows(_currentRoot);

        // ── Tool instances ────────────────────────────────────────────────────
        if (freshTools)
        {
            ProjectTreeTool = new ProjectTreeTool();
            PropertiesTool  = new PropertiesTool();
            AnalysesTool    = new AnalysesTool();
            PaletteTool     = new PaletteTool();
            MessagesTool    = new MessagesTool();
            DrcTool         = new DrcTool();
            LvsTool         = new LvsTool();
            InstancesTool   = new InstancesTool();
            ImpedanceTool   = new ImpedanceTool();
            ReviewTool      = new ReviewTool();
            NetsTool        = new NetsTool();
            TuningTool      = new TuningTool();
            OptimizerTool   = new OptimizerTool();
            YieldTool       = new YieldTool();
            SensitivityTool = new SensitivityTool();
            HistoryTool = new HistoryTool();
            WBondProfileTool    = new WBondProfileTool();
            WBondInductanceTool = new WBondInductanceTool();
        }
        else
        {
            // Keep existing tool instances so their VM state (active schematic,
            // workspace binding, etc.) is not reset.
            ProjectTreeTool ??= new ProjectTreeTool();
            PropertiesTool  ??= new PropertiesTool();
            AnalysesTool    ??= new AnalysesTool();
            PaletteTool     ??= new PaletteTool();
            MessagesTool    ??= new MessagesTool();
            DrcTool         ??= new DrcTool();
            LvsTool         ??= new LvsTool();
            InstancesTool   ??= new InstancesTool();
            ImpedanceTool   ??= new ImpedanceTool();
            ReviewTool      ??= new ReviewTool();
            NetsTool        ??= new NetsTool();
            TuningTool      ??= new TuningTool();
            OptimizerTool   ??= new OptimizerTool();
            YieldTool       ??= new YieldTool();
            SensitivityTool ??= new SensitivityTool();
            HistoryTool ??= new HistoryTool();
            WBondProfileTool    ??= new WBondProfileTool();
            WBondInductanceTool ??= new WBondInductanceTool();
        }

        // Every tool instance is about to be given a new home in a brand-new tree, so whatever the LAST
        // tree recorded about where it came from is stale. OriginalOwner is Dock's "put it back here"
        // field — it is set below for an auto-hidden panel and read by the un-hide — and a pointer left
        // over from a discarded tree would send a panel into a dock that is no longer on screen.
        foreach (var stale in AllTools()) if (stale is not null) stale.OriginalOwner = null;

        ITool? ToolFor(string id) => id switch
        {
            DockPanelIds.ProjectTree => ProjectTreeTool,
            DockPanelIds.Palette     => PaletteTool,
            DockPanelIds.Properties  => PropertiesTool,
            DockPanelIds.Analyses    => AnalysesTool,
            DockPanelIds.Messages    => MessagesTool,
            DockPanelIds.Drc         => DrcTool,
            DockPanelIds.Lvs         => LvsTool,
            DockPanelIds.Instances   => InstancesTool,
            DockPanelIds.Impedance   => ImpedanceTool,
            DockPanelIds.Review      => ReviewTool,
            DockPanelIds.Nets        => NetsTool,
            DockPanelIds.Tuning      => TuningTool,
            DockPanelIds.Optimizer   => OptimizerTool,
            DockPanelIds.Yield       => YieldTool,
            DockPanelIds.Sensitivity => SensitivityTool,
            DockPanelIds.History     => HistoryTool,
            DockPanelIds.WBondProfile    => WBondProfileTool,
            DockPanelIds.WBondInductance => WBondInductanceTool,
            _                        => null,
        };

        // ── DocumentDock ──────────────────────────────────────────────────────
        IDocumentDock documentDock;
        if (preserveDocumentDock && _documentDock is not null)
        {
            documentDock = _documentDock;
            GatherDockedSidePanesInto(_currentRoot, documentDock);
        }
        else
        {
            var welcome = new StubDocument("Welcome", StubDocument.StubKind.Welcome);
            documentDock = new DocumentDock
            {
                Id               = "Documents",
                Title            = "Documents",
                IsCollapsable    = false,
                EmptyContent     = null,   // Dock's default is the string "No documents open" — see EmptyDocumentArea
                VisibleDockables = CreateList<IDockable>(welcome),
                ActiveDockable   = welcome,
            };
        }
        _documentDock  = documentDock;
        _projectTreeDock = null;

        // RC-10 R-rc10-3. A panel the saved layout names that no longer exists resolves to the one that
        // replaced it, and a layout naming BOTH retired ids collapses to one instance.
        //
        // BEFORE the fill below, and the order is load-bearing: filling first would add the merged
        // panel at its default spot and then find it already placed, so a designer who had the old
        // panel docked somewhere would get a second copy of it somewhere else.
        state = DockLayoutRetirement.Apply(state);

        // A panel the saved layout never heard of (added in a later build) gets its default spot.
        state = DockLayoutDefaults.WithMissingPanelsFilled(state);

        // Auto-hidden panels, collected while the sides are built and attached to the root's own pinned
        // lists once it exists. (side the strip is on, the tool, the home dock it returns to, and the
        // pixel size of its flyout — see CwsDockPanel.AutoHiddenWidth for why that is not a proportion.)
        var autoHidden = new List<(string Side, ITool Tool, IToolDock Home, double FlyoutW, double FlyoutH)>();

        // ── Tool docks, per side ──────────────────────────────────────────────
        //
        // `inboard` splits each side into its TWO possible columns: the outer one at the window edge, and
        // one sitting between it and the document tabs — the arrangement a user gets by dropping a panel
        // against the document area's own edge. They are different places, and before CwsDockPanel.Inboard
        // the schema could only say "Left", so a panel docked beside the documents came back as another
        // row of the outer left column, under whatever was already there (owner, 2026-08-17).
        List<IDock> BuildSide(string side, bool inboard = false)
        {
            var docks = new List<IDock>();
            var groups = state.Panels
                .Where(p => p.Open && p.Side == side && p.Inboard == inboard)
                .GroupBy(p => p.Group)
                .OrderBy(g => g.Key);

            foreach (var group in groups)
            {
                var ordered = group.OrderBy(p => p.Order).ToList();

                // An AUTO-HIDDEN panel is a member of this group without being a tab in it: it belongs to
                // the strip at the edge of the window, and this dock is only the home it returns to. So it
                // is placed nowhere in the tab strip, but it still KEEPS this dock alive — building the
                // dock empty is exactly what Dock itself leaves behind when the last tool in one is
                // auto-hidden, and without it the panel has no group, no width and nowhere to go back to.
                var shown  = ordered.Where(p => !p.AutoHidden).ToList();
                var hidden = ordered.Where(p =>  p.AutoHidden)
                                    .Select(p => (Panel: p, Tool: ToolFor(p.Id)))
                                    .Where(x => x.Tool is not null)
                                    .ToList();

                var tools = shown.Select(p => ToolFor(p.Id)).OfType<IDockable>().ToList();
                if (tools.Count == 0 && hidden.Count == 0) continue;

                var activePanel = shown.FirstOrDefault(p => p.Active) ?? shown.FirstOrDefault();
                var active      = activePanel is null ? null
                                : ToolFor(activePanel.Id) as IDockable ?? tools.FirstOrDefault();

                var proportion = ordered[0].Proportion;
                if (proportion is <= 0.0 or > 1.0) proportion = 1.0 / Math.Max(1, groups.Count());

                var toolDock = new ToolDock
                {
                    Id               = $"{side}ToolDock{group.Key}",
                    Title            = $"{side}ToolDock{group.Key}",
                    Proportion       = proportion,
                    ActiveDockable   = active,
                    VisibleDockables = CreateList(tools.ToArray()),
                    Alignment        = AlignmentOf(side),
                    GripMode         = GripMode.Visible,
                };

                // Attached to the root once it exists — the pinned lists hang off the root, which is built
                // several steps below this one.
                foreach (var h in hidden)
                    autoHidden.Add((h.Panel.Side, h.Tool!, toolDock,
                                    h.Panel.AutoHiddenWidth, h.Panel.AutoHiddenHeight));

                if (tools.Contains(ProjectTreeTool!) || hidden.Any(h => ReferenceEquals(h.Tool, ProjectTreeTool)))
                    _projectTreeDock = toolDock;

                docks.Add(toolDock);
            }
            return docks;
        }

        var leftDocks   = BuildSide(DockSide.Left);
        var rightDocks  = BuildSide(DockSide.Right);
        var topDocks    = BuildSide(DockSide.Top);
        var bottomDocks = BuildSide(DockSide.Bottom);

        var leftInboardDocks  = BuildSide(DockSide.Left,  inboard: true);
        var rightInboardDocks = BuildSide(DockSide.Right, inboard: true);

        double SideProportion(string side, double fallback)
        {
            var s = state.Sides.FirstOrDefault(x => x.Side == side && !x.Inboard);
            return s is { Proportion: > 0.0 and < 1.0 } ? s.Proportion : fallback;
        }

        /// <summary>
        /// An inboard column's share of the document row — its own recorded width, and nothing inferred.
        ///
        /// <para>It used to be read off the column's first PANEL, which is a different measurement
        /// entirely: a panel's proportion is its share of its own column, measured DOWN, not the column's
        /// share of the row, measured ACROSS. Two stacked panels at 0.67/0.33 therefore reopened with the
        /// column claiming 0.67 of the width and the layout document squeezed into the rest (owner,
        /// 2026-08-17). A file written before <see cref="CwsDockSide.Inboard"/> existed has no entry and
        /// takes the default, which is right: there is nothing trustworthy to recover from it.</para>
        /// </summary>
        double InboardProportion(string side)
        {
            var s = state.Sides.FirstOrDefault(x => x.Side == side && x.Inboard);
            return s is { Proportion: > 0.0 and < 1.0 } ? s.Proportion : DockLayoutDefaults.LeftColumnProportion;
        }

        // ── Document area: one tab strip, or the saved split ─────────────────
        // Only a genuinely split saved area produces anything but `documentDock` here, so the
        // ordinary layout takes byte-for-byte the same path it always has.
        var panes = new List<RestoredDocumentPane>();
        var documentArea = BuildDocumentArea(state.DocumentRegion, documentDock, documentIsOpen, panes);
        RestoredDocumentPanes = panes;

        // ── Inboard columns: [left inboard] | documents | [right inboard] ─────
        // Wrapped around the DOCUMENT AREA rather than added to the document column, because that is the
        // shape Dock's own CreateSplitLayout produces for this gesture: it replaces the document dock with
        // a horizontal split holding the tool and the documents, leaving any top/bottom docks outside it.
        // Building the same shape is what makes the restore indistinguishable from the drag.
        if (leftInboardDocks.Count > 0 || rightInboardDocks.Count > 0)
        {
            var inboardChildren = new List<IDockable>();

            // An inboard column's width is the panel's OWN proportion — see CwsDockPanel.Inboard.
            if (leftInboardDocks.Count > 0)
            {
                inboardChildren.Add(BuildColumn("LeftInboardColumn", leftInboardDocks,
                                                InboardProportion(DockSide.Left)));
                inboardChildren.Add(new ProportionalDockSplitter());
            }

            inboardChildren.Add(documentArea);

            if (rightInboardDocks.Count > 0)
            {
                inboardChildren.Add(new ProportionalDockSplitter());
                inboardChildren.Add(BuildColumn("RightInboardColumn", rightInboardDocks,
                                                InboardProportion(DockSide.Right)));
            }

            documentArea = new ProportionalDock
            {
                Id               = "DocumentRow",
                Title            = "DocumentRow",
                Orientation      = Orientation.Horizontal,
                ActiveDockable   = documentDock,
                VisibleDockables = CreateList(inboardChildren.ToArray()),
            };
        }

        // ── Document column: [top docks…] / documents / [bottom docks…] ───────
        var columnChildren = new List<IDockable>();
        foreach (var d in topDocks) { columnChildren.Add(d); columnChildren.Add(new ProportionalDockSplitter()); }
        columnChildren.Add(documentArea);
        foreach (var d in bottomDocks) { columnChildren.Add(new ProportionalDockSplitter()); columnChildren.Add(d); }

        var documentColumn = new ProportionalDock
        {
            Id               = "DocumentColumn",
            Title            = "DocumentColumn",
            Orientation      = Orientation.Vertical,
            ActiveDockable   = documentDock,
            VisibleDockables = CreateList(columnChildren.ToArray()),
        };

        // ── Outer: [left column] | document column | [right column] ──────────
        var outerChildren = new List<IDockable>();

        if (leftDocks.Count > 0)
        {
            outerChildren.Add(BuildColumn("LeftColumn", leftDocks, SideProportion(DockSide.Left, DockLayoutDefaults.LeftColumnProportion)));
            outerChildren.Add(new ProportionalDockSplitter());
        }

        outerChildren.Add(documentColumn);

        if (rightDocks.Count > 0)
        {
            outerChildren.Add(new ProportionalDockSplitter());
            outerChildren.Add(BuildColumn("RightColumn", rightDocks, SideProportion(DockSide.Right, DockLayoutDefaults.LeftColumnProportion)));
        }

        var outerLayout = new ProportionalDock
        {
            Id               = "OuterLayout",
            Title            = "OuterLayout",
            Orientation      = Orientation.Horizontal,
            ActiveDockable   = documentDock,
            VisibleDockables = CreateList(outerChildren.ToArray()),
        };

        // ── Root ──────────────────────────────────────────────────────────────
        var root = CreateRootDock();
        root.Id               = "Root";
        root.Title            = "Root";
        root.IsCollapsable    = false;
        root.VisibleDockables = CreateList<IDockable>(outerLayout);
        root.ActiveDockable   = outerLayout;
        root.DefaultDockable  = outerLayout;

        // ── Auto-hidden panels ────────────────────────────────────────────────
        // The strips at the edges of the window. Attached here rather than during BuildSide because they
        // hang off the ROOT, not off the tree — which is the whole reason they were invisible to the
        // layout capture until 2026-09-11. InitLayout walks these lists as well as the tree, so the tools
        // get their Owner, their Factory and their Pinned docking state with nothing further from here.
        foreach (var (side, tool, home, flyoutW, flyoutH) in autoHidden)
            DockAutoHide.Pin(this, root, side, tool, home, flyoutW, flyoutH);

        // ── Floating tool windows ─────────────────────────────────────────────
        foreach (var saved in state.FloatingWindows)
        {
            var tools = saved.Panels.Select(ToolFor).OfType<IDockable>().ToList();
            if (tools.Count == 0) continue;

            var activeId = saved.Active is { } a && saved.Panels.Contains(a) ? a : saved.Panels[0];
            var active   = ToolFor(activeId) as IDockable ?? tools[0];

            var toolDock = new ToolDock
            {
                Id               = "FloatingToolDock",
                Title            = "FloatingToolDock",
                Proportion       = double.NaN,
                ActiveDockable   = active,
                VisibleDockables = CreateList(tools.ToArray()),
                Alignment        = Alignment.Unset,
                GripMode         = GripMode.Visible,
            };

            var winRoot = CreateRootDock();
            winRoot.Id               = "FloatingRoot";
            winRoot.Title            = "FloatingRoot";
            winRoot.VisibleDockables = CreateList<IDockable>(toolDock);
            winRoot.ActiveDockable   = toolDock;
            winRoot.DefaultDockable  = toolDock;

            // R-dock-6 lives entirely in the caller's validator — a floating window's saved
            // rectangle is NEVER trusted straight onto the screen.
            var geom = floatingGeometry?.Invoke(saved)
                       ?? new ScreenRect(saved.X, saved.Y, saved.Width, saved.Height);

            var window = CreateDockWindow();
            window.Id     = "FloatingWindow";
            window.Title  = active.Title ?? "";
            window.X      = geom.X;
            window.Y      = geom.Y;
            window.Width  = geom.Width;
            window.Height = geom.Height;
            window.Layout = winRoot;
            // The BACK-reference, and it is load-bearing — see FloatTool for the full reasoning.
            // Dock's own CreateWindowFrom sets both directions; a hand-built float that sets only
            // window.Layout is silently undockable.
            winRoot.Window = window;
            // R-dock-14: this window hosts tools by construction (the loop skips windows with none),
            // so it takes the owned mode — the same one CreateWindowFrom assigns to a drag tear-off,
            // resolved through the same helper so the two paths cannot drift. Ownership governs
            // stacking, not position: the window still went through R-dock-6's validation above.
            window.OwnerMode = OwnerModeFor(toolDock);

            AddWindowWithoutHost(root, window);
        }

        // A torn-off DOCUMENT window is already a real, shown OS window hosting live documents — a
        // rebuild must not orphan it. Carried over whenever the documents themselves are (Reset
        // Layout, a .cws layout restore, the Hide/Show Dockers toggle); a full reset drops them
        // along with every document.
        if (preserveDocumentDock)
            CarryOverDocumentWindows(_currentRoot, root);

        _currentRoot = root;
        return root;
    }

    /// <summary>
    /// Moves every document in a DOCKED pane other than the primary strip into the primary strip, so a
    /// rebuild that re-hosts only the primary cannot leave them behind.
    ///
    /// <para>Field report, 2026-09-29: the technology opened beside a layout could vanish for good.
    /// Technology ▾ ▸ Edit… puts the <c>.ctech</c> in a side pane, and Reset Layout (like the launch
    /// Window Layout preset and Hide/Show Dockers) builds a new tree around the primary strip alone —
    /// the side pane was simply not in it. The document stayed registered as open, so every later
    /// Edit… "activated" a tab that was on no screen, and the reset meant to recover from that was the
    /// cause of it. Gathered into the primary strip here, a rebuild that restores a split
    /// (<c>RestoreSplitDocumentPanes</c>) moves them back out exactly as it moves a reopened document,
    /// and one that does not leaves them as ordinary, visible tabs.</para>
    ///
    /// <para>Only the docked tree is walked. A torn-off DOCUMENT window is carried over whole by
    /// <see cref="CarryOverDocumentWindows"/> and must stay where the user put it.</para>
    /// </summary>
    internal static void GatherDockedSidePanesInto(IRootDock? oldRoot, IDocumentDock primary)
    {
        if (oldRoot is null) return;
        primary.VisibleDockables ??= new List<IDockable>();

        foreach (var pane in DockLayoutCapture.EnumerateDocumentDocks(oldRoot).ToList())
        {
            if (ReferenceEquals(pane, primary) || pane.VisibleDockables is not { Count: > 0 } docs) continue;

            foreach (var doc in docs.ToList())
            {
                if (doc is null) continue;
                docs.Remove(doc);
                primary.VisibleDockables.Add(doc);
                doc.Owner = primary;
            }
            pane.ActiveDockable = null;
            primary.ActiveDockable ??= primary.VisibleDockables.FirstOrDefault();
        }
    }

    /// <summary>
    /// Closes the previous root's floating TOOL windows before a new layout replaces it.
    ///
    /// <para><b>Tool floats go, document floats stay</b>, and the asymmetry is deliberate. A tool panel
    /// is an app-level singleton whose placement the layout being built is about to decide, so leaving
    /// the old window open would duplicate the panel. A torn-off document is the user's own work and
    /// survives a workspace switch by design (brief-foreign-documents.md R-fgn-2) — it is carried onto
    /// the new root by <see cref="CarryOverDocumentWindows"/> instead.</para>
    ///
    /// <para>Headless-safe: a window that was built but never presented has no <c>Host</c>, so nothing
    /// here touches Avalonia.</para>
    /// </summary>
    private void CloseFloatingToolWindows(IRootDock? root)
    {
        if (root?.Windows is not { Count: > 0 } windows) return;

        foreach (var window in windows.ToList())
        {
            if (window?.Layout is null) continue;
            if (!ContainsTool(window.Layout)) continue;

            CloseFloatingWindow(root, window);
        }
    }

    /// <summary>
    /// Closes ONE floating window and deregisters it completely.
    ///
    /// <para>Split out of <see cref="CloseFloatingToolWindows"/> so the P/A panel toggle can close the
    /// single window it is hiding without going anywhere near a layout rebuild — and, more to the point,
    /// so it cannot teardown a float by hand and get the <c>HostWindows</c> bookkeeping subtly wrong. Every
    /// caveat below was paid for once already; there must be exactly one copy of it.</para>
    ///
    /// <para>Headless-safe: a window that was built but never presented has no <c>Host</c>, so nothing here
    /// touches Avalonia.</para>
    /// </summary>
    public void CloseFloatingWindow(IRootDock? root, IDockWindow window)
    {
        root?.Windows?.Remove(window);

        var host = window.Host;
        window.Owner = null;
        window.Host  = null;

        // Deregister HERE, from the factory that owns the collection, rather than relying on the
        // host to reach it through window.Factory: that chain is null whenever Dock has already
        // run RemoveWindow, and a MISSED removal leaves a closed Window in HostWindows —
        // which crashes the very next window drag inside
        // Window.SortWindowsByZOrder ("Invalid window at index N", thrown for a null PlatformImpl).
        if (host is not null) HostWindows.Remove(host);

        // CrfHostWindow knows how to close without triggering Dock's crashing CloseWindow
        // cascade; anything else falls back to Dock's own exit.
        if (host is CrfHostWindow crf) crf.CloseForLayoutRebuild();
        else                           host?.Exit();
    }

    /// <summary>
    /// Closes every floating window of the current root that no longer SHOWS anything.
    ///
    /// <para><b>The invariant this keeps: an emptied floating window is never left on screen.</b> Owner,
    /// 2026-09-12, for the Workspace panel — undocked, then closed: the contents went and the window
    /// stayed. It is the 2026-08-17 report's shape, and by then it had been fixed twice at the two routes
    /// that were known to produce it (the panel toggle, then the chrome's ✕). This is the same thing said
    /// once as a POST-CONDITION instead, because the list of routes is what keeps turning out to be
    /// incomplete: a float can also be emptied by Dock's own close cascade, by a tab's context menu, or by
    /// a hide that filed the panel under the FLOAT's root rather than the shell's — and none of those pass
    /// through this codebase's own close paths at all. Whatever emptied it, the window goes.</para>
    ///
    /// <para>Asked of every float, not only tool floats: an empty DOCUMENT float is the blank window
    /// <see cref="CarryOverDocumentWindows"/> already refuses to carry, for the same reason.</para>
    ///
    /// <para>Headless-safe, like <see cref="CloseFloatingWindow"/> it delegates to: a window that was
    /// built but never presented has no <c>Host</c>, so nothing here touches Avalonia.</para>
    /// </summary>
    /// <returns>How many windows were closed — nothing in the app reads it, the tests do.</returns>
    public int CloseEmptiedFloatingWindows()
    {
        if (_currentRoot?.Windows is not { Count: > 0 } windows) return 0;

        var closed = 0;
        foreach (var window in windows.ToList())
        {
            if (window is null) continue;
            if (HasContent(window.Layout)) continue;

            CloseFloatingWindow(_currentRoot, window);
            closed++;
        }
        return closed;
    }

    /// <summary>The root this factory's layout is currently built on, for callers that need to reach its
    /// floating windows (the panel toggle) without re-deriving it.</summary>
    public IRootDock? CurrentRoot => _currentRoot;

    /// <summary>
    /// Drops any already-closed window from <see cref="Dock.Model.Core.IFactory.HostWindows"/>.
    ///
    /// <para>Belt-and-braces against an unrecoverable crash rather than a substitute for correct
    /// teardown. <c>Dock.Avalonia.Internal.WindowActivationHelper.ActivateAllWindows</c> — reached on
    /// every floating-window drag — passes <c>HostWindows.OfType&lt;Window&gt;()</c> straight to
    /// <c>Window.SortWindowsByZOrder</c>, which throws <c>ArgumentException("Invalid window at index
    /// N")</c> for any entry whose <c>PlatformImpl</c> is null, i.e. any closed window. One stale
    /// entry therefore takes the whole app down the next time the user moves a panel, with no way to
    /// recover. Cheap to check, and the failure it prevents is total.</para>
    /// </summary>
    public void PurgeClosedHostWindows()
    {
        foreach (var host in HostWindows.ToList())
            if (host is Avalonia.Controls.Window { PlatformImpl: null })
                HostWindows.Remove(host);
    }

    /// <summary>
    /// Moves already-presented floating DOCUMENT windows from the previous root onto the new one.
    ///
    /// <para>Deliberately does NOT go through <see cref="AddWindowWithoutHost"/> or
    /// <c>InitDockWindow</c>: those assign <c>window.Host</c>, and passing null would drop the live
    /// host of a window that is currently on screen — the window would stay visible but stop being
    /// reachable through the model. Only the ownership link needs updating.</para>
    /// </summary>
    private void CarryOverDocumentWindows(IRootDock? previous, IRootDock target)
    {
        if (previous?.Windows is not { Count: > 0 } windows) return;

        foreach (var window in windows.ToList())
        {
            if (window is null) continue;
            if (window.Layout is null) { windows.Remove(window); continue; }
            if (ContainsTool(window.Layout)) continue;   // tool floats are rebuilt from the schema

            // An EMPTY floating window is dropped, never carried and never re-presented.
            //
            // Owner report this fixes: tearing off a tool panel also produced a blank document
            // window, sized and positioned like one recently closed. Root cause: a floating window
            // whose documents are gone can still sit in root.Windows with a non-null (but empty)
            // layout — the close cascade runs through this factory's ASYNC CloseDockable confirm
            // hook, so the window's own removal and the dockable removals do not complete in
            // lockstep. `InitLayout` then runs `IRootDock.ShowWindows`, which presents EVERY window
            // in the list, and the leftover surfaces as a blank window at its old geometry. A
            // floating window with nothing in it is not a window worth keeping.
            if (!HasContent(window.Layout))
            {
                windows.Remove(window);
                var stale = window.Host;
                window.Host = null;
                if (stale is not null) HostWindows.Remove(stale);
                if (stale is CrfHostWindow crf) crf.CloseForLayoutRebuild();
                continue;
            }

            windows.Remove(window);                      // never listed under two roots at once
            target.Windows ??= CreateList<IDockWindow>();
            target.Windows.Add(window);
            window.Owner = target;
        }
    }

    // ── Reopening a closed tool panel ─────────────────────────────────────────

    /// <summary>
    /// The tool instance for a <see cref="DockPanelIds"/> id, or null for an unknown id.
    ///
    /// <para>The instances live on this factory for the session's lifetime, so a panel the user has
    /// CLOSED is still here with all of its state (the Properties inspector's current context, the
    /// tree's filter flags, the Messages log). Reopening one therefore restores the panel the user
    /// had, not a blank replacement.</para>
    /// </summary>
    public ITool? ToolById(string? id) => DockPanelIds.Resolve(id) switch
    {
        DockPanelIds.ProjectTree => ProjectTreeTool,
        DockPanelIds.Palette     => PaletteTool,
        DockPanelIds.Properties  => PropertiesTool,
        DockPanelIds.Analyses    => AnalysesTool,
        DockPanelIds.Messages    => MessagesTool,
        DockPanelIds.Drc         => DrcTool,
        DockPanelIds.Lvs         => LvsTool,
        DockPanelIds.Instances   => InstancesTool,
        DockPanelIds.Impedance   => ImpedanceTool,
        DockPanelIds.Review      => ReviewTool,
        DockPanelIds.Nets        => NetsTool,
        DockPanelIds.Tuning      => TuningTool,
        DockPanelIds.Optimizer   => OptimizerTool,
        DockPanelIds.Yield       => YieldTool,
        DockPanelIds.Sensitivity => SensitivityTool,
        DockPanelIds.History     => HistoryTool,
        DockPanelIds.WBondProfile    => WBondProfileTool,
        DockPanelIds.WBondInductance => WBondInductanceTool,
        _                        => null,
    };

    /// <summary>Every tool panel instance this factory owns, in <see cref="DockPanelIds.All"/> order.</summary>
    private IEnumerable<ITool?> AllTools() =>
    [
        ProjectTreeTool, PaletteTool, PropertiesTool, AnalysesTool, MessagesTool, DrcTool, LvsTool,
        WBondProfileTool, WBondInductanceTool, HistoryTool, InstancesTool, ImpedanceTool, TuningTool,
        SensitivityTool, OptimizerTool, YieldTool, ReviewTool, NetsTool,
    ];

    // ── Auto-hidden panels ────────────────────────────────────────────────────
    //
    // Asked by everything that decides whether a panel is "there": an auto-hidden panel is in none of
    // the trees TryFindTool searches, so without these it reads as closed and the caller opens a SECOND
    // copy of a panel that is already in the window. See DockAutoHide.

    /// <summary>Whether <paramref name="tool"/> is collapsed to a strip at the edge of the shell.</summary>
    public bool IsToolAutoHidden(ITool? tool) => DockAutoHide.IsAutoHidden(_currentRoot, tool);

    /// <summary>Whether an auto-hidden <paramref name="tool"/> is flown out over the canvas right now.</summary>
    public bool IsAutoHiddenToolShowing(ITool? tool) => DockAutoHide.IsFlyoutShowing(_currentRoot, tool);

    /// <summary>
    /// Flies an auto-hidden panel out, or puts it away again — the same thing clicking its strip tab
    /// does. The panel STAYS auto-hidden either way, which is what makes it the right answer for a
    /// toolbar toggle: a press that un-hid the panel instead would silently undo a setting the user
    /// chose, and there would be no press that simply looks at it.
    /// </summary>
    public void ToggleAutoHiddenTool(ITool tool) => TogglePreviewPinnedDockable(tool);

    /// <summary>
    /// Locates a tool that is currently shown, whether docked in the shell or in a floating window.
    ///
    /// <para>Deliberately searches the real trees by reference rather than asking
    /// <c>FindRoot</c>/<c>Owner</c>: a closed dockable can keep a stale <c>Owner</c> pointing at the
    /// dock it was removed from, which would report a closed panel as still open — the one answer this
    /// must never get wrong, since it decides between "focus it" and "make a new window for it".</para>
    /// </summary>
    public bool TryFindTool(ITool tool, out IDock? parent, out IDockWindow? window)
    {
        parent = null;
        window = null;
        if (_currentRoot is null) return false;

        if (FindParentDock(_currentRoot, tool) is { } dockedParent)
        {
            parent = dockedParent;
            return true;
        }

        foreach (var w in _currentRoot.Windows ?? Enumerable.Empty<IDockWindow>())
        {
            if (w?.Layout is null) continue;
            if (FindParentDock(w.Layout, tool) is { } floatingParent)
            {
                parent = floatingParent;
                window = w;
                return true;
            }
        }
        return false;
    }

    private static IDock? FindParentDock(IDockable root, IDockable target)
    {
        if (root is not IDock dock || dock.VisibleDockables is null) return null;

        foreach (var child in dock.VisibleDockables)
        {
            if (ReferenceEquals(child, target)) return dock;
            if (child is IDock && FindParentDock(child, target) is { } found) return found;
        }
        return null;
    }

    /// <summary>
    /// Opens <paramref name="tool"/> in a new floating window at <paramref name="geometry"/> and
    /// presents it. Used to bring back a panel the user has closed.
    /// </summary>
    public IDockWindow? FloatTool(ITool tool, ScreenRect geometry)
    {
        if (_currentRoot is null) return null;

        var toolDock = new ToolDock
        {
            Id               = "FloatingToolDock",
            Title            = "FloatingToolDock",
            Proportion       = double.NaN,
            ActiveDockable   = tool,
            VisibleDockables = CreateList<IDockable>(tool),
            Alignment        = Alignment.Unset,
            GripMode         = GripMode.Visible,
        };

        var winRoot = CreateRootDock();
        winRoot.Id               = "FloatingRoot";
        winRoot.Title            = "FloatingRoot";
        winRoot.VisibleDockables = CreateList<IDockable>(toolDock);
        winRoot.ActiveDockable   = toolDock;
        winRoot.DefaultDockable  = toolDock;

        var window = CreateDockWindow();
        window.Id        = "FloatingWindow";
        window.Title     = tool.Title ?? "";
        window.X         = geometry.X;
        window.Y         = geometry.Y;
        window.Width     = geometry.Width;
        window.Height    = geometry.Height;
        window.Layout    = winRoot;

        // THE BACK-REFERENCE — a floated root must point back at its own window.
        //
        // Owner-reported bug this fixes: a floating tool panel sometimes could not be re-docked at
        // all — dragging its title bar moved the OS window but no other window offered a drop
        // target — while a panel torn off by dragging its TAB always could. Reset Layout "fixed" it
        // because that re-docks the panel, and undocking it afterwards goes through Dock's own
        // tear-off path instead of ours.
        //
        // Dock's FactoryBase.CreateWindowFrom (the tear-off path) ends with BOTH directions:
        //     dockWindow.Layout = rootDock;
        //     rootDock.Window   = dockWindow;
        // Our hand-built floats set only the first. FactoryBase then reads the missing one — e.g.
        // IsCurrentGlobalTrackingRootStale does `if (currentRootDock.Window != null) return true;`
        // — so a floated root with a null Window is indistinguishable from the MAIN root, and the
        // docking machinery treats the window as though it were the shell.
        //
        // Rule: any window built by hand rather than by CreateWindowFrom must set both directions.
        winRoot.Window = window;

        window.OwnerMode = OwnerModeFor(toolDock);   // same decision as every other float

        // The real AddWindow here (not AddWindowWithoutHost): this window is being opened NOW, so
        // resolving its host immediately is exactly right.
        AddWindow(_currentRoot, window);
        window.Present(false);
        return window;
    }

    /// <summary>
    /// True when the tree holds at least one real dockable (not just empty container docks).
    ///
    /// <para>A SPLITTER is not content. It is a real dockable, so the plain "not a dock" test below would
    /// count it — and an emptied proportional dock keeps its splitters, so a window holding nothing but
    /// grab-handles would read as occupied and be kept on screen.</para>
    /// </summary>
    internal static bool HasContent(IDockable? dockable)
    {
        if (dockable is null) return false;
        if (dockable is ISplitter) return false;
        if (dockable is not IDock dock) return true;
        if (dock.VisibleDockables is null) return false;

        foreach (var child in dock.VisibleDockables)
            if (HasContent(child)) return true;

        return false;
    }

    /// <summary>
    /// Registers a floating window on the root <b>without</b> creating its host window yet.
    ///
    /// <para><c>FactoryBase.AddWindow</c> calls <c>InitDockWindow(window, owner)</c>, whose
    /// single-argument form eagerly resolves a host — i.e. constructs a real <c>CrfHostWindow</c>,
    /// which needs an Avalonia windowing platform. Building a layout is not the moment that has to
    /// happen: <c>HostAdapter.Present</c> resolves the host lazily when the window is actually shown,
    /// which <c>InitLayout</c> → <c>IRootDock.ShowWindows</c> does in the running app. Deferring it
    /// keeps layout CONSTRUCTION free of a display requirement, which is what lets the whole
    /// build/capture round trip be tested headlessly.</para>
    /// </summary>
    private void AddWindowWithoutHost(IRootDock root, IDockWindow window)
    {
        root.Windows ??= CreateList<IDockWindow>();
        root.Windows.Add(window);
        OnWindowAdded(window);
        InitDockWindow(window, root, hostWindow: null);
    }

    /// <summary>
    /// Builds the docked document area from a saved region, or returns <paramref name="primary"/>
    /// unchanged when there is no split to rebuild.
    ///
    /// <para><b>The primary dock is always the FIRST surviving pane.</b> On a restore it is the
    /// preserved <c>_documentDock</c> — the one already holding every reopened tab — so the documents
    /// that belong in other panes are MOVED out of it afterwards by the workspace. Building empty
    /// docks and moving everything in would be the other way round, and would lose the tabs of any
    /// document the saved region forgot to mention.</para>
    ///
    /// <para><b>Panes whose documents are not open are dropped, not built empty.</b>
    /// <paramref name="documentIsOpen"/> is the open list (R-dock-2: membership is its call, never the
    /// layout's). Building a pane for documents that no longer exist would leave a permanently blank
    /// half of the window that the user cannot get rid of except by resetting the layout.</para>
    /// </summary>
    private IDockable BuildDocumentArea(
        CwsDocumentRegion? region,
        IDocumentDock primary,
        Func<string, bool>? documentIsOpen,
        List<RestoredDocumentPane> panes)
    {
        if (region is null) return primary;

        var built = BuildRegionNode(region, documentIsOpen, panes, depth: 0);
        if (built is null || panes.Count < 2)
        {
            // Nothing survived, or it collapsed to one pane — that IS the ordinary single strip.
            panes.Clear();
            return primary;
        }

        // Hand the first pane's identity to the preserved dock, then re-point every recorded pane so
        // pane 0 names the dock that actually holds the reopened tabs.
        var placeholder = panes[0].Dock;
        ReplaceInTree(built, placeholder, primary);
        panes[0] = panes[0] with { Dock = primary };
        _documentDock = primary;

        return built;
    }

    private IDockable? BuildRegionNode(
        CwsDocumentRegion node,
        Func<string, bool>? documentIsOpen,
        List<RestoredDocumentPane> panes,
        int depth)
    {
        if (depth > 16) return null;

        if (node.IsLeaf)
        {
            var keys = node.Documents.Where(k => documentIsOpen?.Invoke(k) ?? true).ToList();
            if (keys.Count == 0) return null;

            var dock = new DocumentDock
            {
                Id    = $"Documents{panes.Count + 1}",
                Title = "Documents",

                // COLLAPSABLE, unlike the primary dock. The primary is IsCollapsable = false because
                // the main document area must never vanish — but an extra pane that keeps existing
                // after its last document is closed leaves a dead "No documents open" region the user
                // cannot dismiss (owner-reported). Dock's own CollapseDock returns immediately on
                // !IsCollapsable, so this flag is the entire difference between a pane that gives its
                // space back and one that is stuck there until Reset Layout.
                IsCollapsable = true,

                EmptyContent     = null,   // Dock's default is the string "No documents open" — see EmptyDocumentArea
                Proportion       = node.Proportion is > 0.0 and < 1.0 ? node.Proportion : double.NaN,
                VisibleDockables = CreateList<IDockable>(),
            };

            var active = node.Active is { } a && keys.Contains(a) ? a : keys[0];
            panes.Add(new RestoredDocumentPane(dock, keys, active));
            return dock;
        }

        var children = new List<IDockable>();
        foreach (var child in node.Children)
        {
            if (BuildRegionNode(child, documentIsOpen, panes, depth + 1) is not { } built) continue;
            if (children.Count > 0) children.Add(new ProportionalDockSplitter());
            children.Add(built);
        }

        if (children.Count == 0) return null;
        if (children.Count == 1) return children[0];

        return new ProportionalDock
        {
            Id               = "DocumentSplit",
            Title            = "DocumentSplit",
            Orientation      = node.Orientation == "Vertical" ? Orientation.Vertical : Orientation.Horizontal,
            Proportion       = node.Proportion is > 0.0 and < 1.0 ? node.Proportion : double.NaN,
            ActiveDockable   = children[0],
            VisibleDockables = CreateList(children.ToArray()),
        };
    }

    /// <summary>Swaps one dockable for another in a freshly built tree, preserving position.</summary>
    private static void ReplaceInTree(IDockable node, IDockable find, IDockable replace)
    {
        if (node is not IDock dock || dock.VisibleDockables is not { } children) return;

        for (int i = 0; i < children.Count; i++)
        {
            if (ReferenceEquals(children[i], find))
            {
                if (replace is IDockable r) { r.Proportion = find.Proportion; children[i] = r; }
                if (ReferenceEquals(dock.ActiveDockable, find)) dock.ActiveDockable = replace;
                return;
            }
            if (children[i] is { } c) ReplaceInTree(c, find, replace);
        }
    }

    private IProportionalDock BuildColumn(string id, List<IDock> docks, double proportion)
    {
        var children = new List<IDockable>();
        for (int i = 0; i < docks.Count; i++)
        {
            if (i > 0) children.Add(new ProportionalDockSplitter());
            children.Add(docks[i]);
        }

        return new ProportionalDock
        {
            Id               = id,
            Title            = id,
            Proportion       = proportion,
            Orientation      = Orientation.Vertical,
            ActiveDockable   = docks[0],
            VisibleDockables = CreateList(children.ToArray()),
        };
    }

    private static Alignment AlignmentOf(string side) => side switch
    {
        DockSide.Right  => Alignment.Right,
        DockSide.Top    => Alignment.Top,
        DockSide.Bottom => Alignment.Bottom,
        _               => Alignment.Left,
    };

    // ── Tab-close hook ─────────────────────────────────────────────────────────

    /// <summary>
    /// Set by WorkspaceViewModel. Called before each CloseDockable with the dockable
    /// being closed. Return true to proceed with the close, false to cancel it.
    /// Null = no hook (always proceed).
    /// </summary>
    public Func<IDockable, Task<bool>>? CloseDockableConfirm { get; set; }

    /// <summary>
    /// Set by WorkspaceViewModel: true when closing this dockable would lose unsaved work — the same
    /// answer its close prompts act on. <c>CrfHostWindow</c> asks it before letting a floating
    /// document window's close box through. Null = nothing is ever dirty.
    /// </summary>
    public Func<IDockable, bool>? IsDirtyForClose { get; set; }

    /// <summary>
    /// Set by WorkspaceViewModel. Called ONCE before a bulk close (Close all / other / left / right
    /// tabs) with every dockable that close would remove; returns the ones that may actually close.
    /// Null = each target goes through <see cref="CloseDockable"/>, one prompt at a time.
    /// </summary>
    public Func<IReadOnlyList<IDockable>, Task<IReadOnlyCollection<IDockable>>>? CloseDockablesConfirm { get; set; }

    /// <summary>
    /// True while a close prompt is awaiting an answer. The prompt is a modal dialog and two must never
    /// be open at once: Dock's bulk closes (and <c>CloseWindow</c>) loop over <see cref="CloseDockable"/>
    /// without awaiting it, so every dirty tab used to open its own modal on the same owner, the dialogs
    /// disabled one another and the UI locked — on macOS, the whole window server (GitHub #6).
    /// A close requested while a prompt is open is QUEUED and run after it, never dropped: Dock's
    /// <c>CloseWindow</c> loop would otherwise leave every tab after the first dirty one unclosed.
    /// </summary>
    public bool IsClosePromptOpen { get; private set; }

    private readonly Queue<Action> _pendingCloses = new();

    public override void CloseDockable(IDockable dockable)
    {
        if (CloseDockableConfirm is null)
        {
            // FactoryBase.DockableClosed fires from base.CloseDockable internally.
            base.CloseDockable(dockable);
            return;
        }
        if (IsClosePromptOpen)
        {
            _pendingCloses.Enqueue(() => { if (IsStillOpen(dockable)) CloseDockable(dockable); });
            return;
        }
        _ = ConfirmAndCloseAsync(dockable);
    }

    // A clean document's confirm completes synchronously, so this whole method does too and the tab is
    // gone when CloseDockable returns — callers that close and then inspect the layout rely on that.
    private async Task ConfirmAndCloseAsync(IDockable dockable)
    {
        bool proceed;
        IsClosePromptOpen = true;
        try
        {
            proceed = await CloseDockableConfirm!(dockable);
        }
        catch (Exception ex)
        {
            // The caller discards this task, so an exception here would otherwise vanish.
            System.Diagnostics.Trace.TraceError($"Close prompt failed: {ex}");
            proceed = false;
        }
        finally
        {
            IsClosePromptOpen = false;
        }

        // The layout may have changed while the prompt was open (the tab was removed some other way) —
        // closing a dockable that is already gone is not ours to do.
        if (proceed && IsStillOpen(dockable))
            base.CloseDockable(dockable);

        RunPendingCloses();
    }

    // ── Bulk closes ────────────────────────────────────────────────────────────
    // Dock's own versions call CloseDockable once per tab and never await it — the stacked-modal
    // lockup described on IsClosePromptOpen. Ours collect the tabs first, ask ONCE, then close what
    // the answer allows. Which tabs each takes mirrors Dock's own (Left/Right also serve the menu's
    // Above/Below wording in a vertical tab strip).

    public override void CloseAllDockables(IDockable dockable)   => CloseDockables(BulkTargets(dockable, BulkClose.All));
    public override void CloseOtherDockables(IDockable dockable) => CloseDockables(BulkTargets(dockable, BulkClose.Other));
    public override void CloseLeftDockables(IDockable dockable)  => CloseDockables(BulkTargets(dockable, BulkClose.Left));
    public override void CloseRightDockables(IDockable dockable) => CloseDockables(BulkTargets(dockable, BulkClose.Right));

    internal enum BulkClose { All, Other, Left, Right }

    internal static IReadOnlyList<IDockable> BulkTargets(IDockable dockable, BulkClose which)
    {
        if (dockable.Owner is not IDock { VisibleDockables: { } tabs }) return [];
        int at = tabs.IndexOf(dockable);
        if (at < 0) return [];
        return tabs
            .Where((_, i) => which switch
            {
                BulkClose.Other => i != at,
                BulkClose.Left  => i < at,
                BulkClose.Right => i > at,
                _               => true,
            })
            .Where(d => d.CanClose)
            .ToList();
    }

    /// <summary>
    /// Closes <paramref name="targets"/> after at most ONE prompt (see <see cref="CloseDockablesConfirm"/>).
    /// Requested while another prompt is open, it waits for that one rather than stacking a second.
    /// </summary>
    public void CloseDockables(IReadOnlyList<IDockable> targets) => _ = CloseDockablesAsync(targets);

    /// <summary>
    /// <see cref="CloseDockables"/>, finishing when the prompt has been answered and what it allowed is
    /// closed. A request queued behind another prompt finishes at once, having closed nothing yet.
    /// </summary>
    public Task CloseDockablesAsync(IReadOnlyList<IDockable> targets)
    {
        if (targets.Count == 0) return Task.CompletedTask;
        if (CloseDockablesConfirm is null)
        {
            // CloseDockable queues behind an open prompt itself, so these still ask one at a time.
            foreach (var d in targets) CloseDockable(d);
            return Task.CompletedTask;
        }
        if (IsClosePromptOpen)
        {
            _pendingCloses.Enqueue(() => CloseDockables(targets.Where(IsStillOpen).ToList()));
            return Task.CompletedTask;
        }
        return ConfirmAndCloseManyAsync(targets);
    }

    private async Task ConfirmAndCloseManyAsync(IReadOnlyList<IDockable> targets)
    {
        IReadOnlyCollection<IDockable> allowed;
        IsClosePromptOpen = true;
        try
        {
            allowed = await CloseDockablesConfirm!(targets);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError($"Close prompt failed: {ex}");
            allowed = [];
        }
        finally
        {
            IsClosePromptOpen = false;
        }

        foreach (var d in targets)
            if (allowed.Contains(d) && IsStillOpen(d))
                base.CloseDockable(d);

        RunPendingCloses();
    }

    // Runs queued close requests until one of them opens a prompt of its own; that prompt's completion
    // resumes the queue. A request whose tab is already gone does nothing.
    private void RunPendingCloses()
    {
        while (!IsClosePromptOpen && _pendingCloses.TryDequeue(out var next))
            next();
    }

    internal static bool IsStillOpen(IDockable dockable) =>
        dockable.Owner is IDock { VisibleDockables: { } tabs } && tabs.Contains(dockable);

    /// <summary>
    /// R-dock-14: a floating <b>tool</b> window belongs to the workspace window — it stays above its
    /// owner and raises with it on every platform, with no <c>Activated</c> hook to maintain and no
    /// risk of the raise stealing focus (R-dock-15). A torn-off <b>document</b> window is a peer and
    /// is explicitly left unowned. <c>Topmost</c> on its own would be the wrong tool: it would float the
    /// panel above every other application, permanently — which is why <see cref="FloatingPanelsOnTop"/>
    /// sets it only while a window of the panel's own workspace is active. The owner relationship
    /// below did not keep a panel above anything on macOS; that class is what does.
    ///
    /// <para><b>Which owner mode actually does that here — decompiled, not assumed.</b>
    /// <c>HostWindow.ResolveOwnerWindow</c> handles <see cref="DockWindowOwnerMode.RootWindow"/> by
    /// looking for the root dock's own <c>IDockWindow</c>. Our shell's root dock has none — it is
    /// hosted by a <c>DockControl</c> inside <c>WorkspaceWindow</c>, not by a floating dock window —
    /// so that mode resolves to a <b>null owner</b> and would leave tool windows UNOWNED, the exact
    /// opposite of what is wanted. <see cref="DockWindowOwnerMode.Default"/> is the mode that works:
    /// its final fallback resolves <c>Factory.DockControls.First()</c>'s visual root, which IS the
    /// workspace window. <see cref="DockWindowOwnerMode.None"/> is the only mode that reliably
    /// produces a peer, so documents get it explicitly rather than by inheriting a global default.</para>
    ///
    /// <para>Note the trade, since it will be noticed: an owned window is always above its owner, so
    /// the workspace window can no longer be placed on top of a floating tool panel. That is standard
    /// tool-palette behaviour and is what was asked for.</para>
    /// </summary>
    /// <summary>
    /// A document dropped on a window's ROOT joins the documents already showing there.
    ///
    /// <para>A document dropped on a torn-off document window can resolve to that window's root
    /// rather than its tab strip, and Dock's <c>DockManager.DockDockableIntoRoot</c> (decompiled,
    /// Dock 12.0.0.2) then ADDS a fresh document dock to the root, moves the document into it, and
    /// sets the root's active dockable only when it had none. A root shows exactly its active dockable,
    /// so the new dock is never drawn: the window kept the first document's tab alone and the dropped
    /// document was in the model and on no screen. The new dock's documents are folded into the dock
    /// the root shows, after the last tab, and the dropped one is made active.</para>
    /// </summary>
    public override void MoveDockable(IDock sourceDock, IDock targetDock, IDockable sourceDockable, IDockable? targetDockable)
    {
        base.MoveDockable(sourceDock, targetDock, sourceDockable, targetDockable);
        if (!_foldingStrayDocumentDock) FoldStrayDocumentDock(targetDock);
    }

    private bool _foldingStrayDocumentDock;

    /// <summary>Folds <paramref name="dock"/> into its root's shown document dock when it is a document dock
    /// sitting directly under a root that does not show it. Returns true when it folded.</summary>
    internal bool FoldStrayDocumentDock(IDock dock)
    {
        if (dock is not IDocumentDock stray || stray.Owner is not IRootDock root) return false;
        if (ReferenceEquals(root.ActiveDockable, stray)) return false;
        if (FirstDocumentDockIn(root.ActiveDockable) is not { } shown || ReferenceEquals(shown, stray)) return false;

        var moving = stray.VisibleDockables?.ToList() ?? [];
        if (moving.Count == 0) return false;

        _foldingStrayDocumentDock = true;
        try
        {
            foreach (var doc in moving)
                base.MoveDockable(stray, shown, doc, shown.VisibleDockables?.LastOrDefault());
            if (root.VisibleDockables?.Contains(stray) == true)
                RemoveDockable(stray, collapse: false);
        }
        finally { _foldingStrayDocumentDock = false; }

        var dropped = moving[^1];
        SetActiveDockable(dropped);
        SetFocusedDockable(shown, dropped);
        return true;
    }

    private static IDocumentDock? FirstDocumentDockIn(IDockable? dockable) => dockable switch
    {
        IDocumentDock d => d,
        IDock { VisibleDockables: { } children } => children.Select(FirstDocumentDockIn).FirstOrDefault(d => d is not null),
        _ => null,
    };

    public override IDockWindow? CreateWindowFrom(IDockable dockable)
    {
        var window = base.CreateWindowFrom(dockable);
        if (window is not null)
            window.OwnerMode = OwnerModeFor(dockable);
        return window;
    }

    /// <summary>
    /// The options-taking overload must re-assert the owner mode, not merely inherit it.
    /// <c>FactoryBase.CreateWindowFrom(dockable, options)</c> calls the single-argument form (so the
    /// override above does run) and then applies the options — and
    /// <c>DockWindowOptions.ApplyTo</c> assigns <c>window.OwnerMode = OwnerMode</c>
    /// <b>unconditionally</b>, silently overwriting our decision whenever a caller supplies options.
    /// <c>SplitToWindow</c> — the path both a drag tear-off and this app's own layout restore go
    /// through — is exactly such a caller. Verified by decompiling, after nearly shipping the fix on
    /// one overload only.
    /// </summary>
    public override IDockWindow? CreateWindowFrom(IDockable dockable, DockWindowOptions? options)
    {
        var window = base.CreateWindowFrom(dockable, options);
        if (window is not null)
            window.OwnerMode = OwnerModeFor(dockable);
        return window;
    }

    /// <summary>
    /// A floating window that ALREADY has a live host keeps it — never gets a second one built.
    ///
    /// <para>Owner report, 2026-08-12: "Fit Windows to Frame creates a duplicate document window for
    /// any document detached from the dock." Confirmed against decompiled Dock 12.0.0.2:
    /// <c>FactoryBase.InitLayout</c> walks <c>rootDock.Windows</c> calling this two-argument overload,
    /// whose base implementation is <c>InitDockWindow(window, owner, GetHostWindow(window.Id))</c> —
    /// and <c>GetHostWindow</c> falls through to <c>DefaultHostWindowLocator</c>, i.e.
    /// <c>new CrfHostWindow()</c>, UNCONDITIONALLY. The three-argument form then assigns
    /// <c>window.Host = host</c>, so the live host of a window that is currently on screen is
    /// overwritten; <c>InitLayout</c> finishes with <c>ShowWindows</c>, which presents the brand-new
    /// one. The original window is still on screen but no longer reachable through the model — the
    /// duplicate.</para>
    ///
    /// <para>This is only reachable because <see cref="CarryOverDocumentWindows"/> deliberately moves
    /// a presented float onto the new root <b>with its host intact</b> (see that method's own note),
    /// which is what makes a layout rebuild keep torn-off documents open at all. Every
    /// <c>InitLayout</c> caller inherits the bug — <c>FitWindowsToFrame</c>, <c>ResetLayout</c>,
    /// workspace switch, <c>ApplyDockLayout</c> — so the fix belongs here, at the one place Dock asks
    /// for a host, rather than at each of them.</para>
    ///
    /// <para>A window with no host yet (a freshly deserialized layout, a restore) still takes the base
    /// path and gets one built, which is the case the locator exists for.</para>
    /// </summary>
    public override void InitDockWindow(IDockWindow window, IDockable? owner)
    {
        if (window.Host is not null)
        {
            InitDockWindow(window, owner, window.Host);
            return;
        }
        base.InitDockWindow(window, owner);
    }

    /// <summary>Tool floats are owned by the shell; document floats are peers. See <see cref="CreateWindowFrom"/>.</summary>
    internal static DockWindowOwnerMode OwnerModeFor(IDockable? dockable) =>
        ContainsTool(dockable) ? DockWindowOwnerMode.Default : DockWindowOwnerMode.None;

    internal static bool ContainsTool(IDockable? dockable)
    {
        if (dockable is null) return false;
        if (dockable is ITool) return true;
        if (dockable is IDock { VisibleDockables: { } children })
            foreach (var child in children)
                if (ContainsTool(child)) return true;
        return false;
    }

    /// <summary>
    /// Opens a document tab in the DocumentDock. Accepts any Dock Document subclass
    /// (StubDocument, SchematicDocument, etc.). Called by WorkspaceViewModel.
    /// </summary>
    public void OpenDocument(Document doc)
    {
        if (_documentDock is null) return;
        OpenDocumentIn(_documentDock, doc);
    }

    /// <summary>
    /// Adds <paramref name="doc"/> as a tab of the primary strip WITHOUT making it the active one or
    /// taking focus — a document an action dirtied in the background (a tuning Push into a sub-cell
    /// nobody had open, brief-tuneopt-4 R-to4-8) has to be visible, and must not pull the user off
    /// the document they are working in.
    /// </summary>
    public void OpenDocumentInBackground(Document doc)
    {
        if (_documentDock is null) return;
        var active = _documentDock.ActiveDockable;
        AddDockable(_documentDock, doc);
        if (active is not null && !ReferenceEquals(_documentDock.ActiveDockable, active))
            SetActiveDockable(active);
    }

    /// <summary>Opens <paramref name="doc"/> as the active tab of a GIVEN document strip — a side pane
    /// or a torn-off window's strip, not only the primary one <see cref="OpenDocument"/> uses.</summary>
    public void OpenDocumentIn(IDocumentDock strip, Document doc)
    {
        AddDockable(strip, doc);
        SetActiveDockable(doc);
        SetFocusedDockable(strip, doc);
    }

    /// <summary>
    /// Opens <paramref name="doc"/> in a NEW document pane immediately to the RIGHT of the pane that
    /// holds <paramref name="beside"/>, taking <paramref name="proportion"/> of the two panes' shared
    /// width. Returns false — leaving <paramref name="doc"/> exactly where it is — when the neighbour
    /// is not in a document dock at all.
    ///
    /// <para>This is the same arrangement the user reaches by dragging a tab onto the right edge of
    /// the document area, and it is built the same way, through Dock's own <c>SplitToDock</c>. Two
    /// things that path does NOT do for us: <c>SplitToDock</c> only WRAPS, so the document has to be
    /// taken out of its current strip first (the drag manager is what does that during a drag —
    /// <c>SplitDocumentAreaLayoutTests</c> records it); and it hands both sides an even share, so the
    /// proportions are set AFTER the call rather than on the dock passed in, where they are discarded.</para>
    ///
    /// <para>The new pane is <c>IsCollapsable</c>, for the reason a restored extra pane is: a pane that
    /// outlives its last document leaves a dead region the user cannot dismiss.</para>
    /// </summary>
    public bool SplitDocumentRightOf(IDockable doc, IDockable beside, double proportion)
    {
        if (ReferenceEquals(doc, beside)) return false;
        if (beside.Owner is not IDocumentDock host) return false;

        var pane = new DocumentDock
        {
            Id               = $"DocumentsSide{++_sidePaneCount}",
            Title            = "Documents",
            IsCollapsable    = true,
            EmptyContent     = null,   // Dock's default is the string "No documents open" — see EmptyDocumentArea
            VisibleDockables = CreateList<IDockable>(),
        };

        RemoveDockable(doc, collapse: false);
        AddDockable(pane, doc);
        SplitToDock(host, pane, DockOperation.Right);

        pane.Proportion = proportion;
        host.Proportion = 1.0 - proportion;

        SetActiveDockable(doc);
        SetFocusedDockable(pane, doc);
        return true;
    }

    private int _sidePaneCount;

    /// <summary>
    /// Opens <paramref name="tool"/> in a NEW tool column immediately LEFT of <paramref name="area"/>
    /// (the document area), taking <paramref name="proportion"/> of their shared width. Returns false,
    /// changing nothing, unless <paramref name="area"/> sits in a VERTICAL column.
    ///
    /// <para>The vertical owner is the condition for <c>SplitToDock</c> to WRAP the area in a new
    /// horizontal split, which is the inboard shape <see cref="CreateLayoutFromState"/> rebuilds
    /// (and the one a user's drag to the documents' left edge makes). Under a horizontal owner it
    /// would instead insert the column into that row, which reads back as a different column.</para>
    ///
    /// <para>Only the document area is re-parented, so only its views are realised again; the rest
    /// of the shell, and every floating window, is untouched.</para>
    /// </summary>
    public bool DockToolLeftOf(IDock area, ITool tool, double proportion)
    {
        if (area.Owner is not IProportionalDock { Orientation: Orientation.Vertical }) return false;

        var toolDock = new ToolDock
        {
            Id               = "LeftInboardToolDock",
            Title            = "LeftInboardToolDock",
            ActiveDockable   = tool,
            VisibleDockables = CreateList<IDockable>(tool),
            Alignment        = Alignment.Left,
            GripMode         = GripMode.Visible,
        };

        SplitToDock(area, toolDock, DockOperation.Left);
        if (!ReferenceEquals(tool.Owner, toolDock)) return false;

        // SplitToDock leaves both sides NaN; set after the call, as SplitDocumentRightOf does.
        toolDock.Proportion = proportion;
        area.Proportion     = 1.0 - proportion;

        SetActiveDockable(tool);
        return true;
    }

    /// <summary>
    /// Closes a dockable immediately, bypassing the async dirty-save confirm hook.
    /// Used by Remove-to-Trash so the tab closes without a "Save before closing?" dialog
    /// (the file is going away — saving would be wrong).
    /// </summary>
    public void ForceCloseDockable(IDockable dockable) => base.CloseDockable(dockable);

    /// <summary>
    /// Removes the welcome stub tab synchronously, bypassing the async confirm hook.
    /// Called by RestoreOpenDocuments before re-opening a workspace's saved documents.
    /// No-op if no welcome stub is present.
    /// </summary>
    public void RemoveWelcomeStub()
    {
        if (_documentDock is null) return;
        var stub = _documentDock.VisibleDockables?.OfType<StubDocument>().FirstOrDefault();
        if (stub is not null)
            base.CloseDockable(stub); // bypass async confirm hook — welcome stub is never dirty
    }
}
