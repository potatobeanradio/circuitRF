using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace CircuitRF.Ui.Docking;

// ─────────────────────────────────────────────────────────────────────────────
//  The dock-layout block persisted inside .cws — OUR schema, not the docking
//  library's (brief-dock-layout-persistence.md §2, R-dock-3).
//
//  .cws is a human-readable, long-lived file. A third-party library's serialized
//  object graph is neither: it is opaque to a reader, and a library upgrade can
//  invalidate every saved workspace in the field. A dozen fields of our own cost
//  little and stay stable.
//
//  These are plain POCOs so System.Text.Json round-trips them with the same
//  conventions the rest of .cws already uses (PascalCase, no naming policy).
//  They carry no Avalonia and no Dock types — DockLayoutCapture/the factory are
//  where the Dock model is touched.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>Which edge of the shell a tool panel is docked to.</summary>
public static class DockSide
{
    public const string Left   = "Left";
    public const string Right  = "Right";
    public const string Top    = "Top";
    public const string Bottom = "Bottom";

    public static bool IsValid(string? s) =>
        s is Left or Right or Top or Bottom;
}

/// <summary>
/// One tool panel's placement. Identity is the panel's compile-time <see cref="Id"/>
/// (R-dock-1) — never a file path, never a title, never a list index.
/// </summary>
public sealed class CwsDockPanel
{
    /// <summary>A copy with every field — renumbering a merged layout's tabs must not reach back into the input.</summary>
    internal CwsDockPanel Clone() => (CwsDockPanel)MemberwiseClone();

    /// <summary>Stable compile-time panel id (e.g. "ProjectTree"). See <see cref="DockPanelIds"/>.</summary>
    public string Id { get; set; } = "";

    /// <summary>False when the panel is closed. A closed panel is still recorded so the state is explicit.</summary>
    public bool Open { get; set; } = true;

    /// <summary>One of <see cref="DockSide"/>.</summary>
    public string Side { get; set; } = DockSide.Left;

    /// <summary>Size along the docking axis, as the docking library's proportion (0..1).</summary>
    public double Proportion { get; set; }

    /// <summary>Index of the tabbed group within this side, outermost-first.</summary>
    public int Group { get; set; }

    /// <summary>Tab order within the group.</summary>
    public int Order { get; set; }

    /// <summary>True for the visible tab of its group.</summary>
    public bool Active { get; set; }

    /// <summary>
    /// <b>This panel's column sits BETWEEN the outer side column and the documents</b> — the arrangement
    /// a user gets by dropping a panel against the document area's own left or right edge, rather than
    /// against the outer edge of the window.
    ///
    /// <para>Owner report this exists for (2026-08-17): the Array Inductance panel docked immediately
    /// left of the layout document came back <i>below the Properties inspector</i> — because
    /// <see cref="Side"/> alone cannot tell the two apart. It correctly captured <c>Left</c>, and the
    /// restore put it in the one place the schema could express: another row of the outer left column.
    /// </para>
    ///
    /// <para><b>Only meaningful for <see cref="DockSide.Left"/> and <see cref="DockSide.Right"/>.</b> Top
    /// and bottom panels are inboard by construction — the builder has always placed them inside the
    /// document column, above and below the documents — so the flag is normalised to false for them
    /// rather than carrying a distinction that does not exist.</para>
    ///
    /// <para>An inboard column's WIDTH is this panel's own <see cref="Proportion"/>, not a
    /// <see cref="CwsDockSide"/> entry: there can be two Left columns at different widths, and a value
    /// keyed on the side alone cannot hold both. That also matches what Dock itself stores — its
    /// <c>CreateSplitLayout</c> writes the panel's share of the split onto the tool dock.</para>
    ///
    /// <para>Additive and defaulted false, so a <c>.cws</c> written before this existed reads back
    /// exactly as it did.</para>
    /// </summary>
    public bool Inboard { get; set; }

    /// <summary>On a closed panel: the id of the panel it was put away WITH, and comes back with — the Messages button hides everything
    /// tabbed with Messages. Null for a panel closed on its own, which stays closed when that button is pressed again.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? HiddenWith { get; set; }

    /// <summary>
    /// <b>The panel is AUTO-HIDDEN</b> — collapsed to a labelled strip on its own side of the window,
    /// from which it flies out on demand. Dock's own name for it is <i>pinned</i>
    /// (<c>IRootDock.LeftPinnedDockables</c> and its three siblings); the schema uses the name the
    /// user sees on the button.
    ///
    /// <para><b>Auto-hidden is a kind of OPEN, not a kind of closed</b> — <see cref="Open"/> stays
    /// true. That is the whole shape of the bug this field exists for (owner, 2026-09-11: auto-hiding
    /// the Project Tree and saving the workspace lost the panel completely on reopen). A pinned
    /// dockable is not in the dock TREE at all — it hangs off the root's own pinned list — so the
    /// capture walk never saw it, and the "panel we did not find" fallback wrote it down as closed.
    /// A panel recorded as closed is one the builder places nowhere.</para>
    ///
    /// <para><see cref="Side"/> is the side the STRIP is on, read from the pinned list the dockable
    /// is actually in, because that is what Dock keys the strip and the later un-hide off. The other
    /// four fields describe its HOME — the tool dock it came from and returns to — which the builder
    /// rebuilds (empty) so the panel has somewhere to go back to, and which is where its group, its
    /// tab order and its column width come from. The home dock is left in the tree exactly as Dock
    /// itself leaves it when the last tool of a dock is pinned.</para>
    ///
    /// <para>Additive and defaulted false, so a <c>.cws</c> written before this existed reads back
    /// exactly as it did, and no version bump is needed: an older build ignores the property and
    /// restores the panel docked, which is the behaviour it has always had.</para>
    /// </summary>
    public bool AutoHidden { get; set; }

    /// <summary>
    /// How wide the auto-hidden panel's <b>flyout</b> is, in logical pixels — the width it takes over
    /// the canvas when its strip tab is clicked. Zero when there is nothing recorded, which leaves the
    /// docking library's own default in force.
    ///
    /// <para><b>Why this is not <see cref="Proportion"/>.</b> A flyout is not in the dock tree and takes
    /// no share of any column: the library sizes it from a PIXEL rectangle it keeps on the dockable
    /// itself (<c>IDockable.GetPinnedBounds</c>/<c>SetPinnedBounds</c>), which it seeds from the panel's
    /// docked width at the moment the user auto-hides it and rewrites whenever they drag the flyout's
    /// splitter. <see cref="Proportion"/> describes the empty home dock the panel returns to when it is
    /// un-hidden, which is a different measurement of a different thing — and recording only that is
    /// what the owner saw on 2026-09-11: auto-hide came back, the flyout came back at the library's
    /// default width every time.</para>
    ///
    /// <para><b>Both dimensions are stored, and both must be.</b> Left and right strips size on the
    /// width and top and bottom on the height, so only one of the two is ever read — but the library
    /// treats a rectangle with either dimension unset as "not measured yet" and OVERWRITES the whole
    /// thing from the flyout's actual bounds on the first layout pass. Restoring a width alone is
    /// therefore indistinguishable from restoring nothing.</para>
    ///
    /// <para>Additive and defaulted to 0, so a <c>.cws</c> written before this existed reads back
    /// exactly as it did.</para>
    /// </summary>
    public double AutoHiddenWidth { get; set; }

    /// <summary>The flyout's height in logical pixels. See <see cref="AutoHiddenWidth"/>.</summary>
    public double AutoHiddenHeight { get; set; }
}

/// <summary>
/// Size of one whole docking side across its own axis (the left/right column's share of the window
/// width). The split BETWEEN groups on that side lives on each group's own
/// <see cref="CwsDockPanel.Proportion"/>; this is the one number that has nowhere else to live.
/// Only meaningful for <see cref="DockSide.Left"/>/<see cref="DockSide.Right"/> — Top and Bottom
/// groups sit inside the document column and are sized entirely by their own proportion.
/// </summary>
public sealed class CwsDockSide
{
    public string Side       { get; set; } = DockSide.Left;
    public double Proportion { get; set; }

    /// <summary>
    /// True for the column that sits <b>between</b> the tool columns and the documents — the one Dock
    /// builds when a panel is dropped beside the documents. A side can have both, so this is part of the
    /// key, not a variant.
    ///
    /// <para><b>Why an inboard column needs an entry of its own</b> (owner, 2026-08-17: "the width of my
    /// layout document was not respected when I re-opened my workspace"). Its width used to be read off
    /// its first PANEL's <c>Proportion</c> — but a panel's proportion is its share of its own column,
    /// measured DOWN, while a column's is its share of the document row, measured ACROSS. Two unrelated
    /// quantities in one field: a workspace whose two wirebond panels were stacked 0.67/0.33 reopened with
    /// the column taking 0.67 of the window's width and the layout document squeezed into what was left.</para>
    ///
    /// <para>Additive, so the format version does not move: a file written before this reads back
    /// <c>false</c> everywhere, which is what every entry in such a file meant.</para>
    /// </summary>
    public bool Inboard { get; set; }
}

/// <summary>One torn-off window: logical geometry (R-dock-7) plus which panels it contains.</summary>
public sealed class CwsFloatingWindow
{
    public double X      { get; set; }
    public double Y      { get; set; }
    public double Width  { get; set; }
    public double Height { get; set; }

    /// <summary>Panel ids, in tab order.</summary>
    public List<string> Panels { get; set; } = [];

    /// <summary>Id of the visible tab. Null/unknown falls back to the first panel.</summary>
    public string? Active { get; set; }
}

/// <summary>
/// A torn-off DOCUMENT window: logical geometry plus the documents it hosts, by the same
/// workspace-relative key <c>.cws</c>'s own <c>OpenDocuments</c> uses.
///
/// <para>Kept separate from <see cref="CwsFloatingWindow"/> because the two restore completely
/// differently: a tool panel is a compile-time singleton the layout builder can place directly, while
/// a document is opened by the workspace (file I/O, dirty tracking, undo routing) and only then moved
/// into a window. Merging them into one list would hide that difference behind a type check.</para>
///
/// <para>R-dock-2 still holds: this is ARRANGEMENT. A document named here that is not in
/// <c>OpenDocuments</c> is dropped, and a window left with no documents is dropped with it.</para>
/// </summary>
public sealed class CwsFloatingDocumentWindow
{
    public double X      { get; set; }
    public double Y      { get; set; }
    public double Width  { get; set; }
    public double Height { get; set; }

    /// <summary>Workspace-relative document paths, in tab order.</summary>
    public List<string> Documents { get; set; } = [];

    /// <summary>Path of the visible tab. Null/unknown falls back to the first document.</summary>
    public string? Active { get; set; }
}

/// <summary>
/// One node of the DOCKED document area, when the user has split it into several panes.
///
/// <para><b>Why this exists:</b> <see cref="CwsDockLayout.DocumentOrder"/> records docked documents
/// as one flat list, which can only ever describe a single tab strip. Dragging a document to the edge
/// of the document area splits it into two side-by-side <c>IDocumentDock</c>s — an arrangement the
/// flat list cannot express at all, so it restored as an ordinary tab. Owner-reported (2026-07-30).</para>
///
/// <para>A node is either a SPLIT (<see cref="Children"/> non-empty, <see cref="Orientation"/> set)
/// or a LEAF pane (<see cref="Documents"/> holding workspace-relative keys in tab order). The tree
/// mirrors the docking library's own proportional nesting, so a split-then-split-again arrangement
/// round-trips without a special case.</para>
///
/// <para>R-dock-2 still governs: this is ARRANGEMENT. <c>.cws</c>'s own <c>OpenDocuments</c> decides
/// WHAT is open — a key named here that is not open is dropped, and a pane left with nothing is
/// dropped with it rather than restoring as an empty pane.</para>
/// </summary>
public sealed class CwsDocumentRegion
{
    /// <summary>"Horizontal" or "Vertical" for a split; null for a leaf pane.</summary>
    public string? Orientation { get; set; }

    /// <summary>This node's share of its parent's axis (0..1). 0 means "let the library decide".</summary>
    public double Proportion { get; set; }

    /// <summary>Child nodes, outermost-first. Empty for a leaf.</summary>
    public List<CwsDocumentRegion> Children { get; set; } = [];

    /// <summary>Leaf only: workspace-relative document keys, in tab order.</summary>
    public List<string> Documents { get; set; } = [];

    /// <summary>Leaf only: key of the visible tab. Null/unknown falls back to the first document.</summary>
    public string? Active { get; set; }

    /// <summary>True when this node is a pane rather than a split.</summary>
    public bool IsLeaf => Children.Count == 0;
}

/// <summary>
/// A screen's working area in LOGICAL (DPI-independent) units — recorded alongside the
/// layout per R-dock-8 so restore can tell "the same setup as last time" from "a different
/// setup", and so a bug report about a lost window is diagnosable at all.
/// </summary>
public sealed class CwsScreen
{
    public double X      { get; set; }
    public double Y      { get; set; }
    public double Width  { get; set; }
    public double Height { get; set; }
}

/// <summary>
/// The versioned dock-layout block (R-dock-4). Absent = default layout, silently.
/// A <see cref="Version"/> the running code does not understand = default layout, reported.
/// Neither is an error.
/// </summary>
public sealed class CwsDockLayout
{
    /// <summary>Bump when a change would make an older build misread a newer file.</summary>
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;

    /// <summary>Working areas of the screens present when this layout was saved (R-dock-8).</summary>
    public List<CwsScreen> Screens { get; set; } = [];

    /// <summary>Docked and closed tool panels. A panel listed in no collection gets its default placement.</summary>
    public List<CwsDockPanel> Panels { get; set; } = [];

    /// <summary>Per-side column sizes. See <see cref="CwsDockSide"/>.</summary>
    public List<CwsDockSide> Sides { get; set; } = [];

    public List<CwsFloatingWindow> FloatingWindows { get; set; } = [];

    /// <summary>Torn-off document windows. See <see cref="CwsFloatingDocumentWindow"/>.</summary>
    public List<CwsFloatingDocumentWindow> FloatingDocumentWindows { get; set; } = [];

    /// <summary>
    /// Document tab ARRANGEMENT only (R-dock-2) — workspace-relative paths, in tab order.
    /// <c>.cws</c>'s own <c>OpenDocuments</c> stays authoritative for WHAT is open; when the
    /// two disagree, the open list wins and the layout entry is dropped.
    /// </summary>
    public List<string> DocumentOrder { get; set; } = [];

    /// <summary>Workspace-relative path of the visible document tab, or null.</summary>
    public string? ActiveDocument { get; set; }

    /// <summary>
    /// How many component-glyph columns the docked Library was showing, or null when it was showing
    /// none (floated, or dragged narrower than one glyph).
    ///
    /// <para><b>Why the count and not just the column's proportion.</b> A proportion is a FRACTION
    /// of the window, and the workspace window's size is not saved — so a Library two glyphs wide in
    /// a wide window reopened one glyph wide in a narrower one, and even at the same size a column a
    /// pixel short of two slots (rounding, or a scroll bar present on the first pass) reads back as
    /// one. The pin re-derives the fraction from this count against the window as it opens.</para>
    ///
    /// <para>Additive and omitted when null, so no version bump: an older build ignores it and
    /// reads the count off the proportion as it always did.</para>
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LibraryGlyphColumns { get; set; }

    /// <summary>
    /// The docked document area's own pane structure — written ONLY when it is actually SPLIT.
    ///
    /// <para>Null (the overwhelmingly common case) means one tab strip, and
    /// <see cref="DocumentOrder"/>/<see cref="ActiveDocument"/> describe it exactly as they always
    /// have. Confining the new structure to the split case keeps every unsplit workspace's block
    /// byte-identical to before, so the new code path cannot regress the ordinary layout.</para>
    ///
    /// <para><b>No <see cref="Version"/> bump:</b> the field is purely additive. An older build
    /// ignores an unknown JSON property and falls back to <see cref="DocumentOrder"/> — the split
    /// flattens back to tabs, which is exactly the old behaviour, not a misread. Bumping the version
    /// would instead make an older build discard the WHOLE layout, which is strictly worse.</para>
    /// </summary>
    public CwsDocumentRegion? DocumentRegion { get; set; }
}

/// <summary>
/// The compile-time identity of every tool panel (R-dock-1). These strings are a FILE FORMAT —
/// they appear verbatim in every saved <c>.cws</c>. Renaming one silently drops that panel's
/// saved placement for every existing workspace; add a new id instead, or migrate explicitly.
/// </summary>
public static class DockPanelIds
{
    public const string ProjectTree = "ProjectTree";
    public const string Palette     = "Palette";
    public const string Properties  = "Properties";
    public const string Analyses    = "Analyses";
    public const string Messages    = "Messages";

    /// <summary>L5b's violations panel. Tabbed with Messages by default — both are "what the tool has
    /// to tell you about this design", and neither is worth its own permanent strip of window.</summary>
    public const string Drc         = "Drc";

    /// <summary>
    /// brief-lvs-12-gui.md's results panel — does the artwork implement the drawing? Tabbed with
    /// Messages and DRC by default, for the reason those two are: all three are "what the tool has
    /// to tell you about this design".
    ///
    /// <para><b>In both shipped default layouts since 2026-09-21, as the THIRD tab</b> — behind
    /// Messages and DRC, never in front of them. It is the one of the three a design most often
    /// has nothing to say about, so it costs a tab nobody has to close and is where a designer
    /// would look for it rather than something to be discovered under View ▸ Panels.</para>
    /// </summary>
    public const string Lvs         = "Lvs";

    /// <summary>
    /// wbond.md §10.1 (WB39a/M3) — the profile view and the Array Inductance panel, as dockable tools
    /// that follow the active layout. That is what makes "the wBond Editor" stop being a separate
    /// editor and become the Layout Editor with two panels open: push into a wirebond cell (WB40) and
    /// these two show its wires' shape and its arrays' inductance.
    ///
    /// <para>Absent from both shipped default layouts, deliberately — most designs have no wirebonds,
    /// and a panel that would be empty for most users is one they would have to learn about only to
    /// close. They are opened from View ▸ Panels and, once opened, are captured and restored with
    /// every other panel.</para>
    /// </summary>
    public const string WBondProfile    = "WBondProfile";
    public const string WBondInductance = "WBondInductance";

    /// <summary>
    /// RC-10's one history panel (<c>docs/design/revision-control.md</c> §5.10, R-rc10-1) — the
    /// versions a designer kept AND the restore points circuitRF took, in one list with one filter.
    ///
    /// <para><b>Named History, and deliberately not Versions.</b> That word has a precise meaning in
    /// §5.2 — titled, permanent, travels with a copy — and it is the word that distinguishes the two
    /// kinds of row. A panel in which everything is a version has no word left for the distinction,
    /// and a designer who learns these are all versions and then finds half of them did not arrive
    /// with a copy (§5.2a) has been told something false.</para>
    ///
    /// <para>Absent from both shipped default layouts, deliberately: it is looked at on the days
    /// something went wrong, and a panel permanently occupying a strip of window for that is one most
    /// users close. It opens from View ▸ Panels and is then captured and restored with every other
    /// panel.</para>
    /// </summary>
    public const string History = "History";

    /// <summary>
    /// brief-find-instance-panel.md's Instances panel — the placed components of the focused
    /// schematic or layout, filtered by name and type, double-click to zoom to one.
    ///
    /// <para>Absent from both shipped default layouts, deliberately: it appears when asked for
    /// (Design ▸ Find Instance…, Ctrl/⌘+F, or View ▸ Panels) and is then captured and restored with
    /// every other panel.</para>
    /// </summary>
    public const string Instances = "Instances";

    /// <summary>
    /// brief-impedance-3's Impedance panel — the Impedance Analysis settings, its run, its results and
    /// Export PDF, following the active layout as the DRC and LVS panels do. It replaced a modal dialog
    /// whose only way out was a PDF.
    ///
    /// <para>Absent from both shipped default layouts, deliberately: the layout toolbar's Z₀ tile puts it
    /// on screen when it is wanted, docked in the side column where its settings and rows have height,
    /// and it is then captured and restored with every other panel.</para>
    /// </summary>
    public const string Impedance = "Impedance";

    /// <summary>
    /// brief-review-6's Review panel — the Layout Review's checks and thresholds, its run, its findings and
    /// their acceptances, following the active layout as the DRC and Impedance panels do. Absent from both
    /// shipped default layouts, like Impedance: Design ▸ Review Layout… puts it on screen beside a side-column
    /// panel, and it is then captured and restored with every other panel.
    /// </summary>
    public const string Review = "Review";

    /// <summary>
    /// brief-ipx-1's Nets panel: the nets the active layout names, each with its shape count and layers, and the copper of those
    /// selected outlined on the canvas. Absent from both shipped default layouts, like Impedance and Review: View ▸ Panels ▸ Nets
    /// puts it on screen, and it is then captured and restored with every other panel.
    /// </summary>
    public const string Nets = "Nets";

    /// <summary>
    /// brief-tuneopt-4's Tuning panel — sliders over the focused schematic's tune-enabled values, with
    /// the Data Display following them live.
    ///
    /// <para><b>In both shipped default layouts, tabbed BEHIND Analyses</b> — it works on the same
    /// schematic the Analyses panel shows, and sits where someone choosing what to simulate would look
    /// for it. A saved layout that never heard of it gains it beside wherever that layout put Analyses
    /// (<see cref="DockLayoutDefaults.WithMissingPanelsFilled"/>).</para>
    /// </summary>
    public const string Tuning = "Tuning";

    /// <summary>
    /// brief-tuneopt-10's Optimizer panel — goals, the opt-enabled variables, the algorithm, and a run
    /// the Data Display follows. <b>In both shipped default layouts, tabbed BEHIND Tuning</b>: it edits
    /// the same variable entries Tuning does, so it sits beside them; a saved layout that never heard
    /// of it gains it beside wherever that layout put Tuning.
    /// </summary>
    public const string Optimizer = "Optimizer";

    /// <summary>
    /// brief-yield-10's Yield panel — tolerances, yield specs, a Monte Carlo / yield / corner run and its trial table.
    /// <b>In both shipped default layouts, tabbed BEHIND Optimizer</b>: its tolerances are the same variable entries
    /// and its specs the same goals (yield overview D1, D4); a saved layout that never heard of it gains it beside
    /// wherever that layout put the Optimizer.
    /// </summary>
    public const string Yield = "Yield";

    /// <summary>
    /// brief-sens-3's Sensitivity panel — the Yield panel's view with one mode: what each goal is sensitive to at the
    /// nominal design. <b>In both shipped default layouts, tabbed between Tuning and the Optimizer</b>, the order a
    /// designer works in; a saved layout that never heard of it gains it immediately BEFORE the Optimizer
    /// (<see cref="DockLayoutDefaults.WithMissingPanelsFilled"/>).
    /// </summary>
    public const string Sensitivity = "Sensitivity";

    /// <summary>
    /// <b>The two ids RC-10 retired, and they must keep resolving</b> (R-rc10-3).
    ///
    /// <para><c>RestorePoints</c> and <c>VersionHistory</c> are written into every <c>.cwsuser</c> in
    /// existence. Both now resolve to <see cref="History"/>, and a layout that docked BOTH collapses to
    /// one instance — not two tabs of the same panel, and not an empty pane. This is the one place the
    /// merge can break a workspace somebody already has, and it is also the shape of every future panel
    /// retirement: <see cref="DockLayoutRetirement"/> is where it is done, once, for the one builder
    /// every arrangement in the application comes through.</para>
    ///
    /// <para><b>They are not in <see cref="All"/>.</b> Capture filters on that list, so a layout saved
    /// after this build names only the merged panel and the mapping is needed for old files alone.</para>
    /// </summary>
    public const string RestorePoints  = "RestorePoints";
    public const string VersionHistory = "VersionHistory";

    public static readonly string[] All =
    [
        ProjectTree, Palette, Properties, Analyses, Messages, Drc, Lvs, WBondProfile,
        WBondInductance, History, Instances, Impedance, Tuning, Sensitivity, Optimizer, Yield, Review, Nets,
    ];

    /// <summary>
    /// <b>Retired ids and what they now resolve to</b> (R-rc10-3). Read by
    /// <see cref="DockLayoutRetirement"/> and by <c>CircuitRfDockFactory</c>, so a menu command, a
    /// toolbar toggle and a saved layout all agree without three copies of the mapping.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> Retired =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [RestorePoints]  = History,
            [VersionHistory] = History,
        };

    /// <summary>The id a caller's string actually names — itself, unless it is a retired one.</summary>
    public static string Resolve(string? id)
        => id is { Length: > 0 } && Retired.TryGetValue(id, out string? now) ? now : id ?? "";
}
