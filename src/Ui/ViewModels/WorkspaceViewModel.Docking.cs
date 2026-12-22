using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CircuitRF.Ui.DataDisplay;
using CircuitRF.Ui.Docking;
using CircuitRF.Ui.Layout;
using CircuitRF.Ui.Markdown;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.ViewModels.Dock;
using Dock.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;

namespace CircuitRF.Ui.ViewModels;

// ─────────────────────────────────────────────────────────────────────────────
//  Dock-layout persistence and the Hide/Show Dockers toggle
//  (brief-dock-layout-persistence.md).
//
//  Two rules govern everything here and are worth stating before the code:
//
//  R-dock-5 — a layout problem NEVER prevents a workspace from opening. Every restore
//  path below falls back to the default layout and reports; none of them can throw
//  into the workspace-open sequence.
//
//  R-dock-9 — the collapsed (Hide Dockers) arrangement is SESSION state, never .cws
//  state. A workspace saved while collapsed reopens EXPANDED with its real arrangement
//  intact; nobody wants to reopen a project and wonder where their panels went.
// ─────────────────────────────────────────────────────────────────────────────

public partial class WorkspaceViewModel
{
    // ---- Hide/Show Dockers (§4A) --------------------------------------------

    /// <summary>
    /// The arrangement in force before the current collapse, held so §4A's toggle can restore it
    /// EXACTLY (R-dock-11: sizes, tab selections and floating geometry all come back as they were).
    /// Uses §2's schema rather than a second representation (R-dock-10), which is why the toggle
    /// exercises the persistence code on every use.
    ///
    /// <para>Session state, deliberately: never written to <c>.cws</c>, and it survives a workspace
    /// switch within a session because hiding the dockers is a view preference, not a property of
    /// the design.</para>
    /// </summary>
    private CwsDockLayout? _preCollapseLayout;

    [ObservableProperty] private bool _dockersCollapsed;

    /// <summary>Menu label — tells the user which way the next press will go.</summary>
    public string DockersMenuHeader => DockersCollapsed ? "Show Dockers" : "Hide Dockers";

    partial void OnDockersCollapsedChanged(bool value)
    {
        OnPropertyChanged(nameof(DockersMenuHeader));
        DockersCollapsedChanged?.Invoke();
    }

    /// <summary>Raised when <see cref="DockersMenuHeader"/> changes, so the macOS NativeMenu item
    /// (which is not part of any visual tree and does not re-evaluate bindings) can be relabelled.</summary>
    public event Action? DockersCollapsedChanged;

    /// <summary>
    /// §4A: collapse every tool dock so the document area fills the window; press again to restore
    /// the previous arrangement exactly. Floating TOOL windows collapse with the docked panels —
    /// a toggle that leaves a floating Messages panel covering the canvas has not done its job.
    /// Document tabs, the menu bar and the status bar all stay: "hide the dockers" means the panels,
    /// not the application.
    /// </summary>
    [RelayCommand]
    private void HideShowDockers()
    {
        try
        {
            if (!DockersCollapsed) CollapseDockers();
            else                   ExpandDockers();
        }
        catch (Exception ex)
        {
            // Same rule as restore: a layout operation never leaves the user stuck.
            Messages.Warning($"Could not toggle the dockers: {ex.Message}");
        }
    }

    private void CollapseDockers()
    {
        _preCollapseLayout = CaptureDockLayout();
        ApplyDockLayout(DockLayoutDefaults.Collapsed(_preCollapseLayout));
        DockersCollapsed = true;
    }

    private void ExpandDockers()
    {
        ApplyDockLayout(_preCollapseLayout ?? DockLayoutDefaults.Default());
        _preCollapseLayout = null;
        DockersCollapsed = false;
    }

    /// <summary>
    /// Applies the "Show Dockers" On Launch preference (default true = shown). Called once after
    /// app launch and once after every new workspace is created. When <paramref name="showDockers"/>
    /// is false, collapses the dockers exactly as View ▸ Hide Dockers would — but only when they are
    /// not ALREADY collapsed, so this can never re-expand a session someone (or an earlier call to
    /// this same method) already collapsed.
    /// </summary>
    internal void ApplyShowDockersOnLaunchPreference(bool showDockers)
    {
        if (showDockers || DockersCollapsed) return;
        try { CollapseDockers(); }
        catch (Exception ex)
        {
            Messages.Warning($"Could not apply the Show Dockers preference: {ex.Message}");
        }
    }

    /// <summary>
    /// Re-applies the collapsed state after the layout tree has been rebuilt for some other reason
    /// (a workspace switch, Reset Layout). R-dock-9: the toggle is a view preference and survives a
    /// workspace switch within a session.
    /// </summary>
    private void ReapplyCollapsedStateIfNeeded()
    {
        if (!DockersCollapsed) return;
        // Capture what was just applied — after a workspace switch that is the NEW workspace's own
        // arrangement, which is what "Show Dockers" must restore to, not the previous workspace's.
        _preCollapseLayout = CaptureDockLayout() ?? _preCollapseLayout;
        ApplyDockLayout(DockLayoutDefaults.Collapsed(_preCollapseLayout));
    }

    // ---- Is a panel on screen? (the toolbar's own toggle state) --------------

    /// <summary>
    /// Raised whenever a tool panel may have appeared or disappeared — a toggle, a show, a panel
    /// closed by its own tab X, or a whole layout applied.
    ///
    /// <para>Deliberately UNTYPED: every listener re-reads whatever it cares about through
    /// <see cref="IsToolPanelShowing"/>. Carrying the panel id would tempt a listener into tracking
    /// state of its own, and the one thing that can never be stale is the tree itself.</para>
    /// </summary>
    public event Action? ToolPanelVisibilityChanged;

    private void RaiseToolPanelVisibilityChanged()
    {
        // The workspace toolbar's own toggles read their checked state through the three properties
        // below, so every route that can change what is on screen renotifies them here — the same
        // single notification the event already exists for, rather than a second mechanism that could
        // fall out of step with it.
        OnPropertyChanged(nameof(IsLibraryPanelShowing));
        OnPropertyChanged(nameof(IsPropertiesPanelShowing));
        OnPropertyChanged(nameof(IsMessagesPanelShowing));
        OnPropertyChanged(nameof(IsHistoryPanelShowing));

        // The impedance results are drawn on the canvas only while their panel is open (R-dfr31-5-1).
        if (_factory.ImpedanceTool is { } impedance) impedance.Panel.IsOpen = IsToolPanelOpen(impedance);

        ToolPanelVisibilityChanged?.Invoke();
    }

    /// <summary>Whether <paramref name="tool"/> is anywhere in the window — docked, floating, auto-hidden
    /// or tabbed behind another. Unlike <see cref="IsToolPanelShowing"/>, it need not be in front.</summary>
    private bool IsToolPanelOpen(ITool tool) =>
        _factory.IsToolAutoHidden(tool) || _factory.TryFindTool(tool, out _, out _);

    // ---- The workspace toolbar's three panel toggles ------------------------
    //
    // Bound ONE WAY, and computed from the dock tree on every read (never a stored flag): a panel is
    // also closed by its own tab X, dragged into a float, or replaced wholesale by a layout restore,
    // and none of those pass through the button. A ToggleButton flips its own IsChecked on click, so
    // the binding's job is to CORRECT that flip whenever the tree disagrees — which is why the
    // notification above is unconditional rather than raised only on a change.

    /// <summary>Whether the Library (component palette) panel is on screen — the toolbar toggle's state.</summary>
    public bool IsLibraryPanelShowing => IsToolPanelShowing(DockPanelIds.Palette);

    /// <summary>Whether the Properties inspector is on screen — the toolbar toggle's state.</summary>
    public bool IsPropertiesPanelShowing => IsToolPanelShowing(DockPanelIds.Properties);

    /// <summary>Whether the Messages panel is on screen — the toolbar toggle's state.</summary>
    public bool IsMessagesPanelShowing => IsToolPanelShowing(DockPanelIds.Messages);

    /// <summary>Whether the History panel is on screen — its toolbar toggle's state. <b>One panel and
    /// one toggle since RC-10</b> (§5.10): the designer never has to know which one to open.</summary>
    public bool IsHistoryPanelShowing => IsToolPanelShowing(DockPanelIds.History);

    /// <summary>
    /// Whether <paramref name="panelId"/> is <b>in view</b> right now — in the tree, docked in the shell
    /// or in a floating window, AND the front tab of whatever holds it.
    ///
    /// <para><b>In view, not merely present</b> (owner, 2026-08-18: a panel tabbed behind another comes to
    /// the front). A panel behind another tab is one the user cannot see, so a button that reported it as
    /// showing would be claiming something the screen contradicts — and, worse, would mean pressing a
    /// checked button made the panel APPEAR. With this reading the button stays a clean two-state control
    /// over <see cref="ToggleToolPanelCommand"/>'s three: unchecked always means the next press puts the
    /// panel in view, checked always means the next press takes it away.</para>
    ///
    /// <para>Answered from the live tree rather than from a flag kept alongside it: a panel can also be
    /// closed by its own tab X, dragged into a float, tabbed behind a sibling, or replaced wholesale by a
    /// layout restore — and none of those pass through the button.</para>
    /// </summary>
    public bool IsToolPanelShowing(string? panelId)
    {
        if (panelId is null || _factory.ToolById(panelId) is not { } tool) return false;

        // AUTO-HIDDEN: in the window as a strip, but in view only while it is flown out. Answered first
        // because such a panel is in none of the trees TryFindTool searches — it hangs off the root's own
        // pinned lists (DockAutoHide) — so the test below would report it as closed and the toggle bound
        // to this would then open a SECOND copy of a panel that is already there.
        if (_factory.IsToolAutoHidden(tool)) return _factory.IsAutoHiddenToolShowing(tool);

        return _factory.TryFindTool(tool, out var parent, out _)
            && parent is not null
            && IsFrontTab(tool, parent);
    }

    /// <summary>
    /// Whether <paramref name="tool"/> is the tab in front of <paramref name="parent"/>.
    ///
    /// <para>A dock holding ONE dockable counts as showing it whatever <c>ActiveDockable</c> says: nothing
    /// can be in front of it, and a dock built or restored without that pointer set would otherwise report
    /// a plainly visible panel as hidden — costing one dead press of the button to "bring forward" a panel
    /// that is already the only thing there.</para>
    /// </summary>
    private static bool IsFrontTab(IDockable tool, IDock parent) =>
        ReferenceEquals(parent.ActiveDockable, tool)
        || parent.VisibleDockables is not { Count: > 1 };

    // ---- Reopening a tool panel (View menu) ----------------------------------

    /// <summary>Default size for a tool panel opened from the View menu, in logical units.</summary>
    private const double ReopenedPanelWidth  = 380;
    private const double ReopenedPanelHeight = 520;

    /// <summary>
    /// View ▸ Project Tree / Library / Properties / Analyses / Messages.
    ///
    /// <para>Focuses the panel if it is showing anywhere — docked in the shell or in a floating
    /// window — and otherwise opens it in a new floating window. Closing a tool panel used to strand
    /// it: nothing brought it back short of View ▸ Reset Layout, which also discards every other
    /// panel placement the user had set up.</para>
    ///
    /// <para>The tool INSTANCE survives being closed (the factory holds it for the session), so this
    /// restores the panel the user had — the Properties inspector's context, the tree's filters, the
    /// Messages log — rather than a blank replacement.</para>
    /// </summary>
    /// <summary>
    /// <b>Toggle</b> a tool panel: bring it to the front if it is behind another tab, hide it if it is
    /// already the front tab, and put it back where it was if it is not in the tree at all.
    ///
    /// <para><b>Three states — reversing the two-state rule of 2026-08-17</b> (owner, 2026-08-18: "if the
    /// Properties is tabbed behind Analyses, I want Properties to come to the front. This should be true
    /// to [any] window tool that is behind another pane"). The earlier ruling — showing ANYWHERE means the
    /// next press hides it — was made against a real complaint: a panel tabbed with another took THREE
    /// presses for one cycle, and which press did what depended on a tab order the user was not thinking
    /// about.</para>
    ///
    /// <para><b>What makes the middle state safe this time is not here, it is in
    /// <see cref="IsToolPanelShowing"/></b>, which now reports a panel behind another tab as NOT showing.
    /// The old middle state was invisible to the user: the panel was reported as showing, so a press that
    /// merely raised it looked like a press that did nothing, and the cycle read as three. With "showing"
    /// meaning "in view", every press moves between exactly the two states the user can see — press once
    /// to look at it, press again to put it away — and the toggle's third branch is how the first of those
    /// gets done when the panel is behind a sibling rather than closed. Any control bound to
    /// <see cref="IsToolPanelShowing"/> therefore still reads as a plain two-state toggle.</para>
    ///
    /// <para>Separate from <see cref="ShowToolPanel"/> rather than replacing it: a MENU item named after a
    /// panel means "show me that panel", and a menu that closed what you asked for would be a trap. A KEY
    /// or a button that reads as a state is the case a second press should undo.</para>
    ///
    /// <para>Closed through <c>ForceCloseDockable</c>, bypassing the dirty-confirm hook: a tool panel is
    /// never dirty, and asking about one would be asking a question with one answer.</para>
    /// </summary>
    [RelayCommand]
    private void ToggleToolPanel(string? panelId)
    {
        try { ToggleToolPanelCore(panelId); }
        finally { CloseEmptiedFloatingToolWindows(); RaiseToolPanelVisibilityChanged(); }
    }

    private void ToggleToolPanelCore(string? panelId)
    {
        if (panelId is null || _factory.ToolById(panelId) is not { } tool) return;

        // AUTO-HIDDEN: fly it out, or put it away — and it stays auto-hidden either way. Every branch
        // below is about a panel that is in the tree or is gone from it, and an auto-hidden panel is
        // neither: it would fall through to "not in the tree", be restored to its home from the remembered
        // placement, and the setting the user chose would be silently undone by a press meant to look at
        // the panel. Worse, ShowToolPanel's float would add the tool to a second container while it is
        // still in a pinned list.
        if (_factory.IsToolAutoHidden(tool))
        {
            _factory.ToggleAutoHiddenTool(tool);
            return;
        }

        // Not in the tree at all: put it back where it was last (see RestorePanelToItsHome), falling
        // through to ShowToolPanel's float only when there is nowhere remembered.
        if (!_factory.TryFindTool(tool, out var parent, out var window) || parent is null)
        {
            var companions = CompanionsOf(panelId);
            // The wirebond panels go back without rebuilding the shell, which flashes every window; only when that
            // finds no place do they take the general route below.
            if (ShowWBondPanelWithoutRebuild(panelId)) { RestoreCompanions(tool, companions); return; }
            if (!RestorePanelToItsHome(panelId, tool)) ShowToolPanel(panelId);
            RestoreCompanions(tool, companions);
            return;
        }

        // In the tree but BEHIND a sibling tab: this press brings it into view. Nothing is remembered and
        // nothing is hidden — the panel has not moved, it was merely not the one on top.
        if (!IsFrontTab(tool, parent))
        {
            BringToFront(tool, parent, window);
            return;
        }

        // In view, so this press hides it — and, for Messages docked, every panel tabbed with it: hidden alone it left DRC and LVS
        // holding the whole lower section open, and the press gave the documents no room.
        if (panelId == DockPanelIds.Messages && window is null) HideCompanions(panelId, tool, parent);
        RememberPanelHome(panelId, tool);

        // A FLOATING panel is hidden by closing its window, not by Dock's hide.
        //
        // Owner, 2026-08-17: "their window contents disappears and the window is not closed when toggling,
        // also I see that flash bug." Both, measured against the real library rather than reasoned about:
        // HideDockable files the tool under the FLOAT's root, not the shell's — so the empty floating
        // window stays on screen (the vanished contents), and the shell-root hidden check at restore time
        // misses it and falls all the way through to the rebuild (the flash).
        //
        // Hide/restore is the right answer for a DOCKED panel because its place is a slot in a tree that
        // has to be held open. A floating panel's place is a rectangle on a screen, which is a value —
        // already recorded by RememberPanelHome — so there is nothing to hold open and no reason to keep
        // an empty window alive to hold it.
        if (window is not null)
        {
            HideFloatingPanel(panelId, tool, window);
            return;
        }

        // HIDE, not close — see DockPanelHiding for the whole reasoning. Closing lets the emptied
        // ToolDock collapse out of the tree, and the only way back is then a full rebuild: the flash the
        // owner reported, and the reason the keyboard shortcut stopped working (the view handling the key
        // was re-created underneath it).
        try { DockPanelHiding.Hide(_factory, tool); }
        catch (Exception ex)
        {
            Messages.Warning($"Could not hide the {tool.Title} panel: {ex.Message}");
            try { _factory.ForceCloseDockable(tool); } catch { /* reported above */ }
        }
    }

    /// <summary>
    /// Raises a panel that is in the tree but behind a sibling tab, and — when it lives in a floating
    /// window that the shell is covering — brings that window forward too, since "behind another pane" is
    /// just as true of a window as of a tab.
    ///
    /// <para><b>The tab in front, but NOT keyboard focus</b> — deliberately, and for the same reason the
    /// restore paths say so: <c>WirePanelKeys</c> gates the bare P and A keys on not being in a text field,
    /// and these panels are mostly fields. Pushing focus into the panel this raises would turn the next
    /// press of that key into a typed letter.</para>
    /// </summary>
    private void BringToFront(ITool tool, IDock parent, IDockWindow? window)
    {
        try
        {
            parent.ActiveDockable = tool;
            _factory.SetActiveDockable(tool);

            if (window?.Host is Window host) host.Activate();
        }
        catch (Exception ex)
        {
            Messages.Warning($"Could not bring the {tool.Title} panel forward: {ex.Message}");
        }
    }

    /// <summary>Hides every other panel in <paramref name="parent"/>, each marked as put away with <paramref name="panelId"/>. Last tab
    /// first, so the position each one records is the one it had with the tabs before it still there.</summary>
    private void HideCompanions(string panelId, ITool tool, IDock parent)
    {
        foreach (var other in (parent.VisibleDockables ?? []).OfType<ITool>().Reverse().ToList())
        {
            if (ReferenceEquals(other, tool) || other.Id is not { Length: > 0 } id || !DockPanelIds.All.Contains(id)) continue;

            RememberPanelHome(id, other);
            if (_panelHomes.TryGetValue(id, out var home) && home.Docked is { } place) place.HiddenWith = panelId;

            try { DockPanelHiding.Hide(_factory, other); }
            catch (Exception ex) { Messages.Warning($"Could not hide the {other.Title} panel: {ex.Message}"); }
        }
    }

    /// <summary>The panels put away with <paramref name="panelId"/> and still closed, in tab order.</summary>
    private IReadOnlyList<string> CompanionsOf(string panelId) =>
        [.. _panelHomes.Where(h => h.Value.Docked?.HiddenWith == panelId && IsClosed(h.Key)).OrderBy(h => h.Value.Docked!.Order).Select(h => h.Key)];

    private bool IsClosed(string panelId) =>
        _factory.ToolById(panelId) is { } tool && !_factory.IsToolAutoHidden(tool) && !_factory.TryFindTool(tool, out _, out _);

    /// <summary>Puts <paramref name="companions"/> back beside <paramref name="front"/>, which stays the tab in front.</summary>
    private void RestoreCompanions(ITool front, IReadOnlyList<string> companions)
    {
        if (companions.Count == 0) return;
        foreach (var id in companions)
            if (IsClosed(id) && _factory.ToolById(id) is { } tool) RestorePanelToItsHome(id, tool);
        if (_factory.TryFindTool(front, out var parent, out var window) && parent is not null) BringToFront(front, parent, window);
    }

    /// <summary>
    /// Hides a panel that is in a floating window: closes the window when this panel is all it holds, and
    /// otherwise closes just the panel and leaves its co-tenants alone.
    /// </summary>
    private void HideFloatingPanel(string panelId, ITool tool, IDockWindow window)
    {
        try
        {
            // A float the user has dragged a second panel into is still that other panel's window. Close
            // only this one; RememberPanelHome has already promised the restore its OWN rectangle rather
            // than a seat back in a window it no longer shares.
            if (window.Layout is { } layout && DockPanelHiding.HoldsOtherTools(layout, tool))
            {
                _factory.ForceCloseDockable(tool);
                return;
            }

            _factory.CloseFloatingWindow(_factory.CurrentRoot, window);
        }
        catch (Exception ex)
        {
            Messages.Warning($"Could not hide the {tool.Title} panel: {ex.Message}");
        }
    }

    /// <summary>
    /// Closes a floating TOOL window because the user pressed its own close box.
    ///
    /// <para><b>The bug this fixes (owner, 2026-09-02): the Library palette's floating window could not be
    /// closed.</b> <see cref="Dock.CrfHostWindow.OnClosing"/> cancelled the close outright for any window
    /// holding a tool, because Dock's own close cascade (<c>HostWindow.OnClosed</c> →
    /// <c>IFactory.CloseWindow</c> → a recursive <c>CloseDockable</c>) throws an unrecoverable
    /// <see cref="NullReferenceException"/> on a tool teardown. Cancelling avoided the crash and left the
    /// user with a window that ignored its own close box — the only way out was to drag the panel back
    /// into the shell.</para>
    ///
    /// <para><b>Why the close box does not need that cascade at all.</b> It is the same operation the
    /// panel toggle already performs on a floating panel, and has since 2026-08-17: write the window's
    /// rectangle down (<see cref="RememberPanelHome"/>), then close the window through
    /// <c>CloseFloatingWindow</c>, which detaches it before closing so Dock's cascade never starts. The
    /// panels are not destroyed — the factory holds the instances for the session, so the toolbar toggle,
    /// View ▸ Panels and the <c>P</c>/<c>A</c> keys all bring the same panel back, at the same rectangle,
    /// with its own state intact.</para>
    ///
    /// <para>Every tool in the window is recorded, not just the front tab: the close box takes a shared
    /// float's co-tenants with it, and each of them has to be able to come back on its own.</para>
    /// </summary>
    internal void CloseFloatingToolWindow(IDockWindow window)
    {
        try
        {
            // BEFORE the window leaves the tree — RememberPanelHome reads the live arrangement for the
            // rectangle, and there is no rectangle to read once the window is detached.
            foreach (var tool in DockPanelHiding.ToolsIn(window.Layout))
                if (tool.Id is { Length: > 0 } id && DockPanelIds.All.Contains(id))
                    RememberPanelHome(id, tool);

            _factory.CloseFloatingWindow(_factory.CurrentRoot, window);
        }
        catch (Exception ex)
        {
            Messages.Warning($"Could not close the floating panel window: {ex.Message}");
        }
        finally
        {
            RaiseToolPanelVisibilityChanged();
        }
    }

    /// <summary>
    /// Closes ONE tool panel because the user pressed the ✕ in its own chrome — docked or floating.
    ///
    /// <para><b>Why the ✕ needs us at all</b> (owner, 2026-09-02, and it is the whole of the reported
    /// bug): on a FLOATING tool chrome, Dock 12.0.0.2's <c>PART_CloseButton</c> does nothing. Traced
    /// from a real click — the press reaches
    /// <c>Button#PART_CloseButton &lt; StackPanel &lt; DockPanel &lt; Grid#PART_Grip &lt; …
    /// &lt; ToolChromeControl</c> and <see cref="CircuitRfDockFactory.CloseDockable"/> is never
    /// entered. It is the same defect already recorded one control over in
    /// <c>CircuitRfStyles.axaml</c>, where that chrome's MENU items (Float / Dock / Dock as Tabbed
    /// Document) were found to do nothing either and the dead button was removed. A DOCKED panel's ✕
    /// is unaffected and always worked, which is exactly the asymmetry the owner saw between the
    /// floated Library and the docked Properties inspector.</para>
    ///
    /// <para>So <see cref="Views.ToolChromeCloseButton"/> intercepts that click — on the shell and on
    /// every float alike, since the first fix reached only the float and the docked panel went on
    /// ignoring its own ✕ — and calls this. The behaviour
    /// is deliberately the panel toggle's, not a bare <c>CloseDockable</c>: remember where the panel
    /// was, then close the whole window when this panel is all it holds — closing just the dockable
    /// leaves the empty floating window on screen, which is the 2026-08-17 report all over again.</para>
    /// </summary>
    /// <returns>
    /// True when this actually closed something. False when the panel cannot be located in a floating
    /// window — the caller then closes the host window itself, which is never wrong for a tool float and
    /// is a great deal better than doing nothing because the bookkeeping was unavailable. That case is
    /// real: a close was traced arriving on a host whose model layout no longer named the panel it was
    /// showing.
    /// </returns>
    internal bool CloseToolPanel(ITool tool)
    {
        try
        {
            if (tool.Id is not { Length: > 0 } id) return false;

            // WHERE THE PANEL IS decides what closing it means, and the live tree is asked FIRST.
            //
            // The auto-hide question below reads the SHELL root's pinned lists, and it used to be asked
            // first. A panel that is in a floating window and also named in one of those lists — which
            // nothing is supposed to leave behind, and which is exactly the kind of bookkeeping that goes
            // stale without anyone noticing — would then be HIDDEN, and Dock files a floating tool's hide
            // under the FLOAT's own root: the contents vanish and the window stays on screen. That is the
            // 2026-08-17 report, and it is what this ordering makes unreachable.
            var inTree = _factory.TryFindTool(tool, out var parent, out var window) && parent is not null;

            // AUTO-HIDDEN, and the ✕ is on its flyout: the panel is in no tree, so TryFindTool refuses
            // and the button would do nothing at all. HideDockable un-hides it first (Dock's own
            // UnpinDockable), so the strip goes with the panel rather than being left behind pointing at
            // nothing.
            if (!inTree && _factory.IsToolAutoHidden(tool))
            {
                RememberPanelHome(id, tool);
                try { DockPanelHiding.Hide(_factory, tool); }
                catch (Exception hideFailed)
                {
                    Messages.Warning($"Could not close the {tool.Title} panel: {hideFailed.Message}");
                    return false;
                }
                return true;
            }

            if (!inTree) return false;

            RememberPanelHome(id, tool);

            // A FLOATING panel is put away by closing its window; a DOCKED one is HIDDEN in place. The
            // asymmetry, and why closing a docked panel outright is the wrong move, is DockPanelHiding's
            // whole subject — this is the same pair of branches ToggleToolPanelCore takes.
            if (window is not null)
            {
                HideFloatingPanel(id, tool, window);
                return true;
            }

            try { DockPanelHiding.Hide(_factory, tool); }
            catch (Exception hideFailed)
            {
                Messages.Warning($"Could not hide the {tool.Title} panel: {hideFailed.Message}");
                try { _factory.ForceCloseDockable(tool); } catch { /* reported above */ }
            }
            return true;
        }
        catch (Exception ex)
        {
            Messages.Warning($"Could not close the {tool.Title} panel: {ex.Message}");
            return false;
        }
        finally
        {
            CloseEmptiedFloatingToolWindows();
            RaiseToolPanelVisibilityChanged();
        }
    }

    // ── Where a closed panel goes back to ─────────────────────────────────────
    //
    // Owner, 2026-08-17: pressing A hid the Array Inductance panel and pressing it again brought it back
    // as a FLOATING window — because ShowToolPanel's only answer for a panel that is not in the tree is to
    // float one. "Put it back where it was" needs somewhere to have remembered it.
    //
    // Two records per panel, because they answer two different questions:
    //   • the live ToolDock it sat in, plus its index — an exact, CHEAP restore that needs no rebuild, and
    //     therefore does not re-realise the document views (which would throw away every open canvas's
    //     pan and zoom for a keystroke);
    //   • its schema placement — side, group, order, width, inboard, or its floating rectangle — which
    //     survives that dock being disposed, and survives a restart once it is written to the `.cws`.

    private readonly Dictionary<string, PanelHome> _panelHomes = new(StringComparer.Ordinal);

    /// <param name="Dock">The tool dock it was in, if that dock is still alive. Weakly held by intent —
    /// see <see cref="RestorePanelToItsHome"/>, which verifies it is still in the tree before using it.</param>
    private readonly record struct PanelHome(IToolDock? Dock, int Index, CwsDockPanel? Docked, CwsFloatingWindow? Float);

    /// <summary>Records where <paramref name="tool"/> is, so closing it does not lose the place.</summary>
    private void RememberPanelHome(string panelId, ITool tool)
    {
        IToolDock? hostDock = null;
        int index = 0;

        if (_factory.TryFindTool(tool, out var parent, out _) && parent is IToolDock td)
        {
            hostDock = td;
            index = Math.Max(0, td.VisibleDockables?.IndexOf(tool) ?? 0);
        }

        CwsDockPanel? docked = null;
        CwsFloatingWindow? floated = null;

        if (CaptureDockLayout() is { } live)
        {
            if (live.Panels.FirstOrDefault(p => p.Id == panelId) is { } p)
            {
                p.Open = false;   // recorded as a PLACE, not as something showing
                // …and a place to come back VISIBLE to. A panel put away and asked for again is being
                // asked for, so restoring it as another strip at the edge would answer with nothing on
                // screen. The home dock this names is the same one either way.
                p.AutoHidden = false;
                docked = p;
            }
            else if (live.FloatingWindows.FirstOrDefault(w => w.Panels.Contains(panelId)) is { } w)
            {
                // Its own rectangle, holding only this panel: restoring one member of a shared float into
                // a window with the others still in it is not a thing this can promise.
                floated = new CwsFloatingWindow
                {
                    X = w.X, Y = w.Y, Width = w.Width, Height = w.Height,
                    Panels = [panelId], Active = panelId,
                };
            }
        }

        // Nothing found anywhere, and something already remembered: KEEP the older record.
        //
        // Not defensive padding — it is the ordering that makes the floating toggle work. Hiding a float
        // records the rectangle and then closes the window, and closing raises DockableClosing, which
        // arrives back here through OnToolPanelClosing after the window has left the tree. A second pass
        // that finds nothing would overwrite the rectangle with "nowhere" and the panel would come back as
        // a fresh default-placed float. A record naming no place carries no information, so there is never
        // a reason to prefer one over a record that names one.
        if (hostDock is null && docked is null && floated is null && _panelHomes.ContainsKey(panelId)) return;

        _panelHomes[panelId] = new PanelHome(hostDock, index, docked, floated);
    }

    /// <summary>
    /// Puts a closed panel back where it was. Returns false when nothing is remembered, so the caller can
    /// fall back to opening it in a new window.
    /// </summary>
    private bool RestorePanelToItsHome(string panelId, ITool tool, bool rebuild = true)
    {
        // ── The library's own path: it is HIDDEN, so it knows where it goes ──
        // The one that costs nothing and LOOKS like nothing — the same operation as dragging the panel
        // back by hand, and the only path that does not redraw the shell.
        if (Layout is IRootDock shellRoot && shellRoot.HiddenDockables?.Contains(tool) == true)
        {
            try
            {
                if (DockPanelHiding.Restore(_factory, shellRoot, tool))
                {
                    _panelHomes.Remove(panelId);

                    // The tab in front, but NOT keyboard focus — a key that shows a panel must leave the
                    // keyboard where the user had it.
                    if (tool.Owner is IDock back)
                    {
                        back.ActiveDockable = tool;
                        _factory.SetActiveDockable(tool);
                    }
                    return true;
                }
            }
            catch (Exception ex)
            {
                Messages.Warning($"Could not restore the {tool.Title} panel: {ex.Message}");
            }
        }

        // A missing record leaves `home` default, and every path below is written against its parts —
        // so "nothing remembered" falls through to the layout's own placement at the end rather than
        // returning here. Returning was right while the only callers were the two wBond panels, which
        // no layout knows about; it is wrong for a panel the default layout DOES place.
        _panelHomes.TryGetValue(panelId, out var home);

        // ── It was FLOATING: re-open its own window, at its own rectangle ─────
        // Before the two paths below, and not merely because they would miss: a panel the user floated
        // belongs in a float, and the rectangle is the whole of what "where it was" means for one. This
        // adds a window and presents it — it does not touch the shell, so there is no rebuild and no flash.
        //
        // The remembered rectangle still goes through the placer (R-dock-6): a float that was on a second
        // monitor at hide time must not re-open off the edge of the world if that monitor has since gone.
        if (home.Float is { } saved)
        {
            try
            {
                var placer = new FloatingWindowPlacer(CurrentScreens(), sameConfiguration: false);

                if (_factory.FloatTool(tool, placer.Place(new ScreenRect(saved.X, saved.Y, saved.Width, saved.Height))) is not null)
                {
                    _panelHomes.Remove(panelId);
                    return true;
                }
            }
            catch (Exception ex)
            {
                Messages.Warning($"Could not reopen the {tool.Title} panel window: {ex.Message}");
            }
        }

        // ── The cheap path: its old tool dock is still there ──────────────────
        // Preferred whenever it applies, because the alternative rebuilds the whole shell — and that
        // re-realises every document's view, discarding the pan and zoom of every open canvas. Not a price
        // a keystroke should ever pay.
        if (home.Dock is { } dock && Layout is IRootDock root && DockLayoutCapture.Contains(root, dock))
        {
            try
            {
                int at = Math.Clamp(home.Index, 0, dock.VisibleDockables?.Count ?? 0);
                _factory.InsertDockable(dock, tool, at);

                // The same triple OpenDocument uses, plus the direct assignment: the panel the user just
                // asked for has to be the tab IN FRONT, or the next press of the same key reads it as
                // "showing but behind another" and brings it forward instead of hiding it — three presses
                // for one cycle (owner, 2026-08-17).
                // The tab in front, but NOT keyboard focus: a key that shows a panel must leave the
                // keyboard where the user had it.
                dock.ActiveDockable = tool;
                _factory.SetActiveDockable(tool);

                _panelHomes.Remove(panelId);
                return true;
            }
            catch (Exception ex)
            {
                Messages.Warning($"Could not restore the {tool.Title} panel in place: {ex.Message}");
            }
        }

        // ── Without a rebuild: tabbed into its remembered group, if that group is on screen ─
        // The caller (the wirebond panels' toggle) places the panel itself when this is false — a rebuild
        // re-creates every view in the shell, and the whole window flashes.
        if (!rebuild)
        {
            if (CaptureDockLayout() is not { } now) return false;
            var where = home.Docked ?? now.Panels.FirstOrDefault(p => p.Id == panelId && !p.Open);
            var sibling = where is null ? null : now.Panels.FirstOrDefault(p =>
                p.Id != panelId && p.Open && !p.AutoHidden
                && p.Side == where.Side && p.Group == where.Group && p.Inboard == where.Inboard);
            if (sibling is null || !TabInFrontBeside(tool, sibling.Id)) return false;
            _panelHomes.Remove(panelId);
            return true;
        }

        // ── The exact path: rebuild around its remembered placement ───────────
        // Needed when its column no longer exists at all (it was the only panel in it), and it is the only
        // path a placement read back from a `.cws` can take.
        if (CaptureDockLayout() is not { } live) return false;

        // Nothing remembered, but the arrangement still names a place: Capture writes a closed entry for
        // every panel of the default layout it did not find in the tree, and a workspace restored from a
        // `.cws` carries the user's own last placement there (see CaptureDockLayoutForPersistence).
        // Docking it there beats ShowToolPanel's float, which drops a window over the canvas.
        var placement = home.Docked ?? live.Panels.FirstOrDefault(p => p.Id == panelId && !p.Open);

        if (placement is { } d)
        {
            // Only ONE panel in a group can be the tab in front, and the group it is going back into
            // already has one — whatever was left showing when this panel was hidden.
            //
            // This is the whole of the owner's 2026-08-17 report. BuildSide resolves the active tab as
            // `ordered.FirstOrDefault(p => p.Active)` over panels sorted by Order, so leaving the old
            // active flag set meant the panel with the LOWER order won — the user pressed A, the Array
            // Inductance panel appeared behind the Wire Profile, and the next A brought it forward
            // rather than hiding it.
            foreach (var sibling in live.Panels)
                if (sibling.Side == d.Side && sibling.Group == d.Group && sibling.Inboard == d.Inboard)
                    sibling.Active = false;

            // REOPENED in place when the place came from this layout's own closed entry — adding a
            // second entry for the same id would leave the panel named twice, and R-dock-1 makes the id
            // the identity. Only a remembered record, which is not in this list, has to be added.
            if (live.Panels.Contains(d))
            {
                d.Open   = true;
                d.Active = true;
            }
            else
                live.Panels.Add(new CwsDockPanel
                {
                    Id = panelId, Open = true, Side = d.Side, Group = d.Group, Order = d.Order,
                    Active = true, Proportion = d.Proportion, Inboard = d.Inboard,
                });
        }
        else if (home.Float is { } f)
            live.FloatingWindows.Add(f);
        else
            return false;

        // What was put away with it comes back in the same rebuild, behind it, rather than in one rebuild each.
        foreach (var id in CompanionsOf(panelId))
        {
            var place = _panelHomes[id].Docked!.Clone();
            place.Open = true;
            place.Active = false;
            place.HiddenWith = null;
            live.Panels.RemoveAll(p => p.Id == id);
            live.Panels.Add(place);
            _panelHomes.Remove(id);
        }

        _panelHomes.Remove(panelId);
        ApplyDockLayout(live);
        return true;
    }

    /// <summary>
    /// Remembers where a panel was when it is closed by any route — its own tab X, not only the P/A
    /// toggle — so every way of hiding one leaves the same trail back.
    /// </summary>
    private void OnToolPanelClosing(IDockable? dockable)
    {
        if (dockable is not ITool { Id: { Length: > 0 } id } tool || !DockPanelIds.All.Contains(id)) return;

        RememberPanelHome(id, tool);

        // POSTED, not raised here: this fires while the panel is still in the tree, so a listener
        // asking IsToolPanelShowing right now would be told "yes" about a panel that is going.
        Avalonia.Threading.Dispatcher.UIThread.Post(RaiseToolPanelVisibilityChanged);
    }

    [RelayCommand]
    private void ShowToolPanel(string? panelId)
    {
        try
        {
            if (panelId != DockPanelIds.Nets || !TryDockNetsPanel()) ShowToolPanelCore(panelId);
        }
        finally { RaiseToolPanelVisibilityChanged(); }
    }

    private void ShowToolPanelCore(string? panelId)
    {
        if (_factory.ToolById(panelId) is not { } tool) return;

        try
        {
            // AUTO-HIDDEN: a menu item named after a panel means "show me that panel", so fly the strip
            // out. TryFindTool cannot see it (DockAutoHide), and the fall-through below would float a
            // SECOND copy of a tool that is still in a pinned list — one dockable in two containers,
            // which no later operation can undo.
            if (_factory.IsToolAutoHidden(tool))
            {
                if (!_factory.IsAutoHiddenToolShowing(tool)) _factory.ToggleAutoHiddenTool(tool);
                ShellWindow()?.Activate();
                return;
            }

            if (_factory.TryFindTool(tool, out var parent, out var window))
            {
                if (parent is not null)
                {
                    _factory.SetActiveDockable(tool);
                    _factory.SetFocusedDockable(parent, tool);
                }

                // A panel in a floating window needs THAT window brought forward, not the shell's.
                if (window?.Host is Window host) host.Activate();
                else                             ShellWindow()?.Activate();
                return;
            }

            // Put away with another panel, not closed by the user: it goes back to its dock. A DRC run with the lower section
            // hidden would otherwise open its results in a window over the layout.
            if (panelId is not null && _panelHomes.TryGetValue(panelId, out var home) && home.Docked?.HiddenWith is not null
                && RestorePanelToItsHome(panelId, tool)) return;

            var placer = new FloatingWindowPlacer(CurrentScreens(), sameConfiguration: false);
            _factory.FloatTool(tool, placer.Place(DefaultReopenedPanelRect()));
        }
        catch (Exception ex)
        {
            Messages.Warning($"Could not open the {tool.Title} panel: {ex.Message}");
        }
    }

    /// <summary>
    /// Where a reopened panel goes when it has no remembered position: offset from the shell window so
    /// it lands over the app rather than at the screen origin, then validated like any other floating
    /// window (R-dock-6) so it can never open somewhere unreachable.
    /// </summary>
    private ScreenRect DefaultReopenedPanelRect()
    {
        var shell = ShellWindow();
        if (shell is null) return new ScreenRect(80, 80, ReopenedPanelWidth, ReopenedPanelHeight);

        var scaling = shell.Screens is { } screens
            ? AvaloniaScreenSource.ScalingAtDevicePoint(shell.Position.X, shell.Position.Y, screens)
            : 1.0;

        return new ScreenRect(
            ScreenPlacement.DeviceToLogical(shell.Position.X, scaling) + 96,
            ScreenPlacement.DeviceToLogical(shell.Position.Y, scaling) + 96,
            ReopenedPanelWidth,
            ReopenedPanelHeight);
    }

    // ---- Opening a document in its own window --------------------------------

    /// <summary>
    /// How far down and right a document opened in its own window sits from the shell's own corner,
    /// in logical units.
    ///
    /// <para><b>It is the title-bar height, not a taste.</b> The requirement is that the workspace
    /// window's title bar stays visible behind the new one (owner, 2026-08-19), and the top of the
    /// new window's frame lands exactly at the bottom of the shell's title bar at this offset.
    /// A smaller number would cover part of the very thing the offset exists to leave showing.</para>
    /// </summary>
    private const double OwnWindowOffset = ScreenPlacement.TitleBarHeight;

    /// <summary>Fallback size for a document window opened when there is no shell to measure — a
    /// headless test, or a launch action that runs before the window exists.</summary>
    private const double OwnWindowFallbackWidth  = 1100;
    private const double OwnWindowFallbackHeight = 760;

    /// <summary>
    /// Moves a just-opened document out of the shell's tab strip and into its own window, sized like
    /// the shell and offset down-right from it.
    ///
    /// <para><b>The document must already be open.</b> <c>SplitToWindow</c> floats a dockable that is
    /// owned by a dock, so the caller opens it normally first and this takes it straight back out —
    /// within the same dispatcher turn, so no docked tab is ever laid out or seen.</para>
    ///
    /// <para><b>Reuses the drag tear-off path deliberately</b>, exactly as
    /// <see cref="RestoreFloatingDocumentWindows"/> does: remove from owner → <c>CreateWindowFrom</c>
    /// → <c>AddWindow</c> → geometry → present → focus. Hand-assembling a window model instead is what
    /// produced the "cannot be re-docked" bug recorded on <c>CircuitRfDockFactory.FloatTool</c>.</para>
    ///
    /// <para>Never throws. A float that cannot be built leaves the document as an ordinary docked tab,
    /// which is a strictly usable outcome and is what this did before.</para>
    /// </summary>
    /// <returns>True when the document ended up in its own window.</returns>
    internal bool OpenDocumentInOwnWindow(IDockable document)
    {
        if (document is null) return false;
        if (_factory.DocumentDock is not { } shellDock) return false;

        // Not docked where we expect (a headless factory, an already-floated document) — leave it be
        // rather than asking Dock to move something out of a dock that does not own it.
        if (!ReferenceEquals(document.Owner, shellDock)) return false;

        try
        {
            // The placer is the R-dock-6 safety net, not the placement: ShellOffsetRect has already
            // trimmed the window to the shell's screen, so a reachable rectangle comes back
            // byte-identical and the offset survives. It only bites when the shell itself is somewhere
            // this pass cannot measure.
            var placer = new FloatingWindowPlacer(CurrentScreens(), sameConfiguration: false);
            var rect   = placer.Place(ShellOffsetRect());

            _factory.SplitToWindow(shellDock, document, rect.X, rect.Y, rect.Width, rect.Height, null);
            _factory.SetActiveDockable(document);
        }
        catch (Exception ex)
        {
            Messages.Warning(
                $"'{document.Title}' could not be opened in its own window, so it stays docked. ({ex.Message})");
            return false;
        }

        // Per-window wiring — the active-document override, per-window undo key bindings and the macOS
        // menu attach — normally rides on OnDocumentDockPropertyChanged, which a PROGRAMMATIC float
        // does not go through. Without this nudge the new window's File menu targets the SHELL's active
        // document rather than its own (Save, Save-As, Close Window), Ctrl+W is unbound there, and on
        // macOS there is no menu bar at all. Same two posts
        // RestoreFloatingDocumentWindows makes, for the same reason.
        Avalonia.Threading.Dispatcher.UIThread.Post(
            TryWireHostWindowsUndo, Avalonia.Threading.DispatcherPriority.Background);
        Avalonia.Threading.Dispatcher.UIThread.Post(
            TryWireWindowFocusTracking, Avalonia.Threading.DispatcherPriority.Background);

        return true;
    }

    /// <summary>
    /// The shell's own rectangle, offset down and right by <see cref="OwnWindowOffset"/> — and TRIMMED
    /// at the screen edge rather than slid back to it.
    ///
    /// <para><b>Trimming is the whole subtlety.</b> A maximized shell already fills the working area,
    /// so an offset copy of it overhangs the bottom-right by exactly the offset.
    /// <see cref="ScreenPlacement.Place"/> repairs an overhang by clamping the POSITION, which would
    /// slide the new window straight back onto the shell's corner and lose the one thing the offset was
    /// for. Giving up the offset's worth of width and height instead keeps the shell's title bar
    /// showing and still satisfies "roughly the same size".</para>
    /// </summary>
    private ScreenRect ShellOffsetRect()
    {
        var shell = ShellWindow();
        if (shell is null)
            return new ScreenRect(OwnWindowOffset, OwnWindowOffset,
                                  OwnWindowFallbackWidth, OwnWindowFallbackHeight);

        // Position is DEVICE pixels; ClientSize is already logical. Mixing them is the bug
        // AvaloniaScreenSource exists to prevent, and it is invisible on an unscaled display.
        var scaling = shell.Screens is { } screens
            ? AvaloniaScreenSource.ScalingAtDevicePoint(shell.Position.X, shell.Position.Y, screens)
            : 1.0;

        double x = ScreenPlacement.DeviceToLogical(shell.Position.X, scaling) + OwnWindowOffset;
        double y = ScreenPlacement.DeviceToLogical(shell.Position.Y, scaling) + OwnWindowOffset;

        double width  = shell.ClientSize.Width  > 1.0 ? shell.ClientSize.Width  : OwnWindowFallbackWidth;
        double height = shell.ClientSize.Height > 1.0 ? shell.ClientSize.Height : OwnWindowFallbackHeight;

        return TrimToScreen(new ScreenRect(x, y, width, height), CurrentScreens());
    }

    /// <summary>
    /// Shrinks <paramref name="wanted"/> so it fits inside whichever screen its top-left corner is on,
    /// leaving that corner exactly where it is. Returns it unchanged when no screen contains the corner
    /// — there is nothing to trim against, and <see cref="ScreenPlacement.Place"/> is the backstop.
    /// </summary>
    internal static ScreenRect TrimToScreen(ScreenRect wanted, IReadOnlyList<ScreenRect> screens)
    {
        foreach (var screen in screens)
        {
            if (wanted.X < screen.X || wanted.X >= screen.Right) continue;
            if (wanted.Y < screen.Y || wanted.Y >= screen.Bottom) continue;

            return new ScreenRect(
                wanted.X,
                wanted.Y,
                Math.Max(ScreenPlacement.MinWindowSize, Math.Min(wanted.Width,  screen.Right  - wanted.X)),
                Math.Max(ScreenPlacement.MinWindowSize, Math.Min(wanted.Height, screen.Bottom - wanted.Y)));
        }

        return wanted;
    }

    // ---- Capture / apply -----------------------------------------------------

    /// <summary>Current screens' working areas in logical units; empty when no display is available.</summary>
    private IReadOnlyList<ScreenRect> CurrentScreens()
    {
        var screens = ShellWindow()?.Screens;
        return AvaloniaScreenSource.WorkingAreas(screens);
    }

    /// <summary>
    /// MY shell window — the one whose DataContext is this view model, never "the first workspace
    /// window in the process" (MW1 R-mw1-14). It is the sibling of
    /// <see cref="Views.WorkspaceLocator.For"/>, in the other direction, and shares its
    /// implementation so the two cannot answer differently.
    /// </summary>
    private Window? ShellWindow() => Views.WorkspaceLocator.WindowFor(this);

    /// <summary>
    /// The size a workspace window opens at — <c>WorkspaceWindow.axaml</c>'s own declared
    /// <c>Width</c>/<c>Height</c>, which is what "a standard workspace window" means.
    /// </summary>
    /// <remarks>
    /// Restated here rather than read off the window, deliberately: the question this answers is
    /// "would a docked tab be big enough to work in", and the yardstick for that has to be the
    /// shipped default rather than whatever size the shell happens to have been dragged to. A shell
    /// the user has made small would otherwise lower its own bar and dock a document into a region
    /// too small to use.
    /// </remarks>
    internal const double StandardWorkspaceWidth  = 1200;

    /// <inheritdoc cref="StandardWorkspaceWidth"/>
    internal const double StandardWorkspaceHeight = 800;

    /// <summary>
    /// Would a document docked into this shell get at least a standard workspace window's worth of
    /// room? <b>Measured off the real document region</b>, never inferred from the window size — the
    /// panels either side of it take an arbitrary share and only the control itself knows what is
    /// left.
    /// </summary>
    /// <remarks>
    /// False when there is nothing to measure (no shell, no realized document region, a headless
    /// factory). That is the useful answer rather than a cautious one: the caller's fallback is to
    /// open in a window of its own, which is usable everywhere, where docking into a region whose
    /// size is unknown is the outcome being avoided.
    /// </remarks>
    internal bool DockedDocumentRegionFitsStandardWindow()
    {
        if (ShellWindow() is not { } shell) return false;

        var region = shell.GetVisualDescendants().OfType<DocumentControl>()
                          .FirstOrDefault(c => c.Bounds is { Width: > 1.0, Height: > 1.0 });
        if (region is null) return false;

        return region.Bounds.Width  >= StandardWorkspaceWidth
            && region.Bounds.Height >= StandardWorkspaceHeight;
    }

    /// <summary>
    /// Snapshots the live arrangement. Returns null only when there is no root dock to read.
    /// </summary>
    internal CwsDockLayout? CaptureDockLayout()
    {
        if (Layout is not IRootDock root) return null;

        var screens = CurrentScreens();
        var shell   = ShellWindow()?.Screens;

        var layout = DockLayoutCapture.Capture(
            root,
            screens,
            documentKey: DocumentKeyFor,
            windowGeometry: w => LiveGeometryOf(w, shell));

        // The Library's glyph count, which its proportion alone cannot carry — see the field.
        if (_factory.PaletteTool?.GlyphColumnsToSave is > 0 and var held) layout.LibraryGlyphColumns = held;
        return layout;
    }

    /// <summary>
    /// The arrangement to WRITE: the live one, plus the remembered place of every closed panel — added as
    /// an <c>Open = false</c> entry, or written OVER the default-placement entry <c>Capture</c> leaves for
    /// a closed panel that belongs to the default layout.
    ///
    /// <para>That is what lets "put it back where it was" survive a restart rather than only a session.
    /// <see cref="DockLayoutCapture.Capture"/> walks the live tree and a closed panel is not in it, so the
    /// place would otherwise be forgotten the moment the workspace was saved with the panel hidden — and
    /// pressing the key next session would float it, which is the behaviour being fixed.</para>
    ///
    /// <para>Harmless to every reader: <c>BuildSide</c> filters on <c>Open</c>, so a closed entry places
    /// nothing. Deliberately NOT folded into <c>Capture</c> itself, which is a pure walker of a live tree
    /// and has no business knowing what this view model remembers.</para>
    /// </summary>
    private CwsDockLayout? CaptureDockLayoutForPersistence()
    {
        if (CaptureDockLayout() is not { } layout) return null;

        foreach (var (id, home) in _panelHomes)
        {
            if (home.Docked is not { } d) continue;
            if (layout.FloatingWindows.Any(w => w.Panels.Contains(id))) continue;

            RecordClosedPanelPlacement(layout, id, d);
        }

        return layout;
    }

    /// <summary>
    /// Writes "<paramref name="panelId"/> is closed, and this is where it belongs" into
    /// <paramref name="layout"/> — as a new <c>Open = false</c> entry, or OVER the one already there.
    ///
    /// <para><b>Over, not skipped, and that distinction is the whole method.</b>
    /// <see cref="DockLayoutCapture.Capture"/> writes an <c>Open = false</c> entry for every panel of the
    /// DEFAULT layout it did not find in the live tree, at the DEFAULT placement. For the two wBond
    /// panels that never happens — they are in no default layout — which is why simply adding was enough
    /// while they were the only panels anything toggled. It is not enough for Library, Properties or
    /// Messages: the default-placement entry is already there, so leaving it alone would file the shipped
    /// position over the one the user actually had, and the first press of the toolbar button after
    /// reopening the workspace would move the panel to the default instead of back where they left it.</para>
    ///
    /// <para>An entry that is OPEN is left alone: the live tree is then the truth about that panel, and
    /// the remembered record is stale (it was restored after being remembered).</para>
    /// </summary>
    internal static void RecordClosedPanelPlacement(CwsDockLayout layout, string panelId, CwsDockPanel place)
    {
        if (layout.Panels.FirstOrDefault(p => p.Id == panelId) is { } existing)
        {
            if (existing.Open) return;

            existing.Side       = place.Side;
            existing.Group      = place.Group;
            existing.Order      = place.Order;
            existing.Inboard    = place.Inboard;
            existing.Proportion = place.Proportion;
            existing.Active     = false;
            existing.AutoHidden = false;   // a closed panel is closed; see RememberPanelHome
            existing.HiddenWith = place.HiddenWith;
            return;
        }

        layout.Panels.Add(new CwsDockPanel
        {
            Id = panelId, Open = false, Side = place.Side, Group = place.Group, Order = place.Order,
            Active = false, Proportion = place.Proportion, Inboard = place.Inboard, HiddenWith = place.HiddenWith,
        });
    }

    /// <summary>
    /// Seeds the remembered places from a layout just read off disk, so the first press of P or A in a new
    /// session puts the panel back where the last one left it.
    /// </summary>
    private void SeedPanelHomesFrom(CwsDockLayout layout)
    {
        foreach (var p in layout.Panels)
        {
            if (p.Open || p.Id is not { Length: > 0 }) continue;
            _panelHomes[p.Id] = new PanelHome(null, 0, p, null);
        }
    }

    /// <summary>
    /// A floating window's geometry as it is on screen RIGHT NOW, in logical units.
    ///
    /// <para><b>The refresh is the whole point.</b> <c>IDockWindow.X/Y/Width/Height</c> are not live:
    /// they hold whatever <c>HostAdapter.Present</c> last wrote, and the only thing that pulls the real
    /// values back out of the host is <c>IDockWindow.Save()</c>. Dock calls that for drags IT drives,
    /// but dragging a floating window by its ordinary OS title bar never routes through Dock at all —
    /// so reading the model alone records where the window was first PLACED, not where the user left
    /// it, and a moved-then-saved panel comes back at its old position. Reported by the owner; the
    /// original capture had exactly this bug.</para>
    ///
    /// <para><c>Save()</c> is a no-op when the window has no host (a model built but never presented,
    /// as in every headless test), which is why it can be called unconditionally. It also reads NORMAL
    /// bounds rather than the maximized rect, so a maximized panel restores at a usable size.</para>
    /// </summary>
    private static ScreenRect LiveGeometryOf(IDockWindow window, Screens? screens)
    {
        try { window.Save(); }
        catch { /* best effort — a stale rectangle is far better than a failed capture */ }

        return AvaloniaScreenSource.ToLogical(window.X, window.Y, window.Width, window.Height, screens);
    }

    /// <summary>
    /// Rebuilds the shell around <paramref name="state"/>, keeping every open document and every
    /// tool instance. Floating windows go through R-dock-6 validation on the way.
    /// </summary>
    /// <param name="placer">
    /// Shared placement state, so the cascade covers tool AND document windows in one restore rather
    /// than letting two independent passes land windows on top of each other. Created fresh when null.
    /// </param>
    // ── Persisting the arrangement when it actually changes ───────────────────
    //
    // Owner report this fixes (2026-08-17): "the Wire Profile and Array Inductance dockable positions are
    // not respected when I re-open the saved workspace."
    //
    // The `.cws` — and with it the dock layout — was written only on an explicit save, the tree-filter
    // debounce, clean exit, or a workspace switch. **Nothing wrote it because a panel MOVED.** So an
    // arrangement was recorded only by accident, whenever some unrelated action happened to trigger a
    // save while the panels were where the user wanted them. That is the identical failure shape already
    // documented for open documents on PersistOutgoingWorkspaceSession, one layer along.
    //
    // Why it surfaced on these two panels and not the others: every OTHER panel is in the shipped default
    // layout at roughly the position users expect, so a missing or stale layout block still puts them
    // somewhere plausible and they LOOK respected. The two wBond panels are deliberately absent from that
    // default (most designs have no wirebonds), so a stale block loses them completely and they come back
    // closed — "including whether they were docked or not", exactly as reported.

    /// <summary>
    /// Subscribes to the Dock events that mean "the arrangement changed", so a moved, docked, floated or
    /// closed panel is recorded like any other session state. Called once, at construction.
    ///
    /// <para><b>Deliberately not <c>DockableAdded</c>/<c>DockableRemoved</c> or the activation events</b>
    /// — for PERSISTENCE. Those fire in bulk while a layout is being BUILT, and on every tab switch, which
    /// is not an arrangement change and would arm a disk write on every click. Activation IS subscribed
    /// below, but only to renotify the toolbar; it never reaches
    /// <see cref="OnDockArrangementChanged"/>.</para>
    /// </summary>
    private void WireDockArrangementPersistence()
    {
        // BEFORE it goes, while it still has a place to record — see OnToolPanelClosing.
        _factory.DockableClosing   += (_, e) => OnToolPanelClosing(e.Dockable);

        // WHICH TAB IS IN FRONT is part of "is this panel in view" (see IsToolPanelShowing), so a tab
        // switch changes the answer for TWO panels — the one that came forward and the one it covered —
        // without any panel being added, removed or moved. Nothing else in this list fires for that.
        //
        // Cheap on purpose: this only re-reads the tree for whatever is bound, and it is deliberately NOT
        // routed through OnDockArrangementChanged, which would arm a `.cws` write on every click.
        _factory.ActiveDockableChanged += (_, _) => RaiseToolPanelVisibilityChanged();

        _factory.DockableDocked    += (_, _) => OnDockArrangementChanged();
        _factory.DockableUndocked  += (_, _) => OnDockArrangementChanged();
        _factory.DockableClosed    += (_, _) => OnDockArrangementChanged();

        // AND the post-condition: whatever route a panel left by, a floating window it has emptied is
        // closed rather than left on screen. Here as well as in this file's own close paths because the
        // routes that do NOT pass through them are the ones that keep producing the report — Dock's own
        // close cascade, a tab's context menu, a hide that filed the panel under the float's own root.
        // See CircuitRfDockFactory.CloseEmptiedFloatingWindows.
        _factory.DockableClosed    += (_, _) => CloseEmptiedFloatingToolWindows();
        _factory.DockableMoved     += (_, _) => OnDockArrangementChanged();
        _factory.DockableSwapped   += (_, _) => OnDockArrangementChanged();
        _factory.WindowMoveDragEnd += (_, _) => OnDockArrangementChanged();
        _factory.WindowOpened      += (_, _) => OnDockArrangementChanged();
        _factory.WindowClosed      += (_, _) => OnDockArrangementChanged();
    }

    /// <summary>
    /// Closes any floating window this workspace owns that has just been emptied — the one place the
    /// invariant "an empty floating window is not a window worth keeping" is enforced after the fact.
    ///
    /// <para><b>Suppressed during a layout rebuild</b>, which empties and refills windows on its way
    /// through: a window that is momentarily empty mid-rebuild is not an emptied window, and closing it
    /// would take the panels being re-hosted into it with it.</para>
    /// </summary>
    internal void CloseEmptiedFloatingToolWindows()
    {
        if (_layoutRebuildDepth > 0) return;

        try { _factory.CloseEmptiedFloatingWindows(); }
        catch (Exception ex)
        {
            Messages.Warning($"Could not close an emptied floating panel window: {ex.Message}");
        }
    }

    private void OnDockArrangementChanged()
    {
        if (_layoutRebuildDepth > 0) return;
        ScheduleCwsSave();
    }

    private int _layoutRebuildDepth;

    /// <summary>
    /// Runs <paramref name="rebuild"/> with arrangement-change persistence suppressed.
    ///
    /// <para><b>This guard is not tidiness, it prevents data loss.</b> Applying a layout raises the very
    /// events above, so a restore would arm a save of what it just applied — and if the restore had
    /// DEGRADED (a layout block that failed to apply falls back to the default, R-dock-5), that debounced
    /// write would overwrite the user's good saved arrangement with the fallback three seconds after
    /// opening the workspace.</para>
    /// </summary>
    internal void WhileRebuildingLayout(Action rebuild)
    {
        _layoutRebuildDepth++;
        try { rebuild(); }
        finally { _layoutRebuildDepth--; }
    }

    /// <summary>
    /// The same suppression, held across an <c>await</c> — which the <see cref="Action"/> form cannot
    /// do. Used to cover a whole workspace open, from the moment the shell goes up to the moment the
    /// documents have been placed in it.
    ///
    /// <para><b>Why an open needs it and a single apply does not.</b> The open now spans several
    /// dispatcher turns by design (the shell renders, then the generated-cell pass, then the layout
    /// reads), and for that whole span the tree on screen is deliberately INCOMPLETE — the split
    /// document panes exist but are empty until phase two fills them. The three-second `.cws`
    /// debounce is a DispatcherTimer, so it fires perfectly happily inside that span, and what it
    /// would write is the half-built arrangement over the user's real one. The same hazard was
    /// already there while the restore ran on the DEFAULT layout; it is simply no longer left to
    /// chance.</para>
    /// </summary>
    internal IDisposable SuspendLayoutPersistence() => new LayoutPersistenceSuspension(this);

    private sealed class LayoutPersistenceSuspension : IDisposable
    {
        private WorkspaceViewModel? _owner;

        public LayoutPersistenceSuspension(WorkspaceViewModel owner)
        {
            _owner = owner;
            owner._layoutRebuildDepth++;
        }

        public void Dispose()
        {
            if (_owner is null) return;
            _owner._layoutRebuildDepth--;
            _owner = null;
        }
    }

    /// <summary>True while an arrangement is being rebuilt or a workspace opened — see
    /// <see cref="SuspendLayoutPersistence"/> for what a write landing in that window would cost.</summary>
    internal bool LayoutPersistenceSuspended => _layoutRebuildDepth > 0;

    /// <param name="documentMembership">
    /// R-dock-2's membership test, overridden. Null means "the documents that are open RIGHT NOW",
    /// which is right for every rebuild of a shell that is already populated (Hide/Show Dockers,
    /// Reset Layout). The workspace-open path supplies its own, because there it runs BEFORE the
    /// documents exist — see <see cref="ApplyRestoredDockShell"/>.
    /// </param>
    /// <param name="fillDocumentPanes">
    /// False leaves the split panes built but EMPTY, for a caller that will populate them itself
    /// once its documents are open (<see cref="FinishRestoredDockLayout"/>).
    /// </param>
    private void ApplyDockLayout(CwsDockLayout state, FloatingWindowPlacer? placer = null,
                                Func<string, bool>? documentMembership = null,
                                bool fillDocumentPanes = true)
    {
        _layoutRebuildDepth++;
        try { ApplyDockLayoutCore(state, placer, documentMembership, fillDocumentPanes); }
        finally { _layoutRebuildDepth--; }

        // A rebuild replaces the whole tree, so any panel may have appeared or vanished — the one
        // notification a toolbar toggle cannot work out for itself.
        RaiseToolPanelVisibilityChanged();
    }

    private void ApplyDockLayoutCore(CwsDockLayout state, FloatingWindowPlacer? placer,
                                     Func<string, bool>? documentMembership = null,
                                     bool fillDocumentPanes = true)
    {
        placer ??= FloatingWindowPlacer.For(state, CurrentScreens());

        // R-dock-2: the open list decides membership, so the builder is told which of the region's
        // documents are actually open. A pane whose documents are all gone is never built, rather
        // than restoring as a blank half-window the user cannot dismiss.
        var wsDirForRegion = CurrentWorkspacePath is { } cwsForRegion
            ? Path.GetDirectoryName(cwsForRegion)
            : null;

        var membership = documentMembership
            ?? (wsDirForRegion is null ? null : key => ResolveOpenDocument(key, wsDirForRegion) is not null);

        var newLayout = _factory.CreateLayoutFromState(
            state,
            w => placer.Place(w.X, w.Y, w.Width, w.Height),
            membership);
        // InitLayout also executes IRootDock.ShowWindows (confirmed by decompiling
        // FactoryBase.InitLayout), so the floating windows this arrangement re-created are presented
        // here — calling ShowWindows again afterwards would present each of them twice.
        _factory.InitLayout(newLayout);
        Layout = newLayout;

        // CreateLayoutFromState keeps the tool INSTANCES, so nothing that holds a reference to them
        // needs re-wiring — but the containers changed, so the two subscriptions keyed on the
        // container/tool identity are refreshed, exactly as Reset Layout already does.
        _factory.PaletteTool?.SetPlacementService(PlacementService);
        _factory.PaletteTool?.SetMru(_recentlyPlaced);
        PublishVendorLibraries();
        SubscribeToFilterState();
        SubscribeToTreeSelection();

        if (fillDocumentPanes) RestoreSplitDocumentPanes(wsDirForRegion);
    }

    /// <summary>
    /// Moves each restored document into the pane the saved layout put it in.
    ///
    /// <para>Every reopened document starts in the primary dock, because that is the one
    /// <c>BuildLayout</c> preserved with all its tabs. The builder created the other panes but left
    /// them empty on purpose — it has no way to resolve a document key to a document, and no business
    /// doing so. This is the same restore-then-move shape <see cref="RestoreFloatingDocumentWindows"/>
    /// already uses for torn-off windows, and it reuses <c>IFactory.MoveDockable</c> for the same
    /// reason: it is the path a user's own drag takes.</para>
    ///
    /// <para>Never throws. A pane that cannot be populated leaves its documents as ordinary tabs in
    /// the primary strip — a usable outcome, per R-dock-5.</para>
    /// </summary>
    private void RestoreSplitDocumentPanes(string? workspaceDir)
    {
        var panes = _factory.RestoredDocumentPanes;
        if (panes.Count < 2 || workspaceDir is null) return;
        if (_factory.DocumentDock is not { } primary) return;

        // Pane 0 IS the primary dock — its documents are already there and must not be moved.
        for (int i = 1; i < panes.Count; i++)
        {
            var pane = panes[i];

            // The pane must still BE in the live tree. It always is when this runs inline off an
            // apply, but the workspace open now fills the panes in a later phase (see
            // FinishRestoredDockLayout), and a dock that has left the tree in between would swallow
            // every document moved into it — worse than the tab strip this falls back to, because a
            // detached dock is not on screen at all.
            if (Layout is null || !DockLayoutCapture.EnumerateDocumentDocks(Layout).Contains(pane.Dock))
                continue;

            try
            {
                IDockable? active = null;
                foreach (var key in pane.Documents)
                {
                    if (ResolveOpenDocument(key, workspaceDir) is not { } doc) continue;
                    if (!ReferenceEquals(doc.Owner, primary)) continue;

                    _factory.MoveDockable(primary, pane.Dock, doc, null);
                    if (pane.Active is { } a && string.Equals(a, key, StringComparison.OrdinalIgnoreCase))
                        active = doc;
                }

                active ??= pane.Dock.VisibleDockables?.FirstOrDefault();
                if (active is not null) _factory.SetActiveDockable(active);
            }
            catch (Exception ex)
            {
                Messages.Warning($"A split document pane could not be restored; its documents stay in the main tab strip. ({ex.Message})");
            }
        }
    }

    /// <summary>
    /// Workspace-relative key for a document, matching the form <c>.cws</c>'s own
    /// <c>OpenDocuments</c> uses so the two can be reconciled (R-dock-2). Null for a document with
    /// no stable identity (a scratch tab) or one outside the workspace.
    /// </summary>
    private string? DocumentKeyFor(IDockable dockable)
    {
        if (CurrentWorkspacePath is not { } cws) return null;
        var wsDir = Path.GetDirectoryName(cws);
        if (wsDir is null) return null;

        string? abs = dockable switch
        {
            SchematicDocument sd            => sd.FilePath,
            SymbolEditorDocument syed       => syed.ViewModel.CurrentSymbolPath,
            CellParameterEditorDocument cpd => Path.GetDirectoryName(cpd.ViewModel.EditModel.CcellPath),
            DataDisplayDocument dd          => dd.FilePath,
            LayoutDocument lad              => lad.FilePath,
            TechDocument td                 => td.FilePath,
            MarkdownDocument mdd            => mdd.FilePath,
            _                               => null,
        };

        if (abs is null || WorkspaceRootFinder.IsOutside(abs, wsDir)) return null;
        try   { return RefPath.ToStored(Path.GetRelativePath(wsDir, abs)); }
        catch { return null; }
    }

    // ---- Torn-off document windows -------------------------------------------

    /// <summary>
    /// Closes torn-off documents that BELONG to the workspace being closed or switched away from.
    ///
    /// <para><b>Owner report this fixes:</b> a torn-off document survived a workspace close, so
    /// reopening that workspace showed the same file in two windows.</para>
    ///
    /// <para><b>This narrows brief-foreign-documents.md R-fgn-2, and only where it was wrong.</b> That
    /// rule ("a workspace switch replaces the contents of the WINDOW it happens in; other windows are
    /// not affected") was implemented as "every torn-off document survives" — a reading the original
    /// completion note explicitly flagged for owner confirmation. The principle behind it is sound and
    /// is kept: a switch performed in the main window has no business reaching into a separate one. But
    /// it only applies to a document that is genuinely not the workspace's. A document whose file lives
    /// INSIDE the workspace is that workspace's own, tear-off being presentation only (R-fgn-1) — it
    /// closes with it, exactly as its docked sibling always has. A FOREIGN document (opened from
    /// outside via File ▸ Open) still survives and becomes foreign to whatever opens next, which is
    /// what R-fgn-2 was actually protecting.</para>
    ///
    /// <para>Scratch documents have no path and therefore belong to no workspace; they survive, as
    /// before. Dirty work is not silently discarded: <see cref="HasAnyDirtyWork"/> and
    /// <see cref="PromptSaveBeforeClose"/> count these same documents (see their own note on what
    /// <c>includeFloated: false</c> now means).</para>
    /// </summary>
    /// <param name="cwsPath">The <c>.cws</c> of the workspace being left. Null = nothing belongs to it.</param>
    private void CloseFloatedDocumentsOwnedByWorkspace(string? cwsPath)
    {
        if (cwsPath is null || Path.GetDirectoryName(cwsPath) is not { } wsDir) return;

        foreach (var dockable in _openDocsByPath.Values.ToList())
        {
            if (IsDockableDocked(dockable)) continue;          // handled by the ordinary teardown
            if (!BelongsToWorkspace(dockable, wsDir)) continue; // foreign — not this workspace's to close

            try { _factory.ForceCloseDockable(dockable); }
            catch (Exception ex)
            {
                Messages.Warning($"A torn-off document window could not be closed: {ex.Message}");
            }
        }
    }

    // ---- Floating TOOL windows, when their workspace window closes ------------

    /// <summary>
    /// Closes the floating <b>tool panel</b> windows this workspace owns.
    ///
    /// <para><b>Owner-reported, 2026-09-07: a floated Restore Points panel outlived File ▸ Close
    /// Workspace Window and went on showing the closed workspace's list.</b> Nothing closed an owned
    /// float on any per-window path — <see cref="App"/>'s sweep runs only for File ▸ Quit — so every
    /// floated panel of a closed window was orphaned: Properties, Messages, Library, DRC and the two
    /// history panels alike. Worse than stale, because the buttons still worked: the view model behind
    /// them was alive, so <i>Go back to this</i> on an orphaned panel would have restored a workspace
    /// whose window had gone.</para>
    ///
    /// <para><b>Tool panels only, and torn-off DOCUMENT windows are deliberately left alone.</b> A tool
    /// panel belongs to the workspace (R-dock-13) and holds nothing of its own, so its workspace
    /// closing settles it. What happens to a torn-off document when its window closes is a different
    /// and already-litigated question (R-fgn-1/-2, and
    /// <see cref="CloseFloatedDocumentsOwnedByWorkspace"/> is where a workspace SWITCH answers it) —
    /// re-opening it as a side effect of this fix would be changing an owner decision nobody asked
    /// about. A float holding both is left, because it holds a document.</para>
    ///
    /// <para><b>Called from the window's own <c>OnClosed</c>, never from <c>OnCleanExit</c>.</b> Quit
    /// asks every window before closing any of them (MW1 R-mw1-18), so a cancel at the second window
    /// leaves the first one open — and <c>OnCleanExit</c> has already run on it by then. Closing its
    /// panels there would take them away from a window the user had just chosen to keep.</para>
    /// </summary>
    internal void CloseFloatingToolWindows()
    {
        if (Avalonia.Application.Current?.ApplicationLifetime
                is not IClassicDesktopStyleApplicationLifetime desktop) return;

        foreach (var window in desktop.Windows.OfType<Dock.CrfHostWindow>().ToList())
        {
            if (!ReferenceEquals(window.OwningWorkspace, this)) continue;  // MW1 R-mw1-11: mine only
            if (!WindowFloatsATool(window)) continue;
            if (FindAnyDocumentInWindow(window) is not null) continue;     // holds a document: not ours to decide

            try { window.Close(); }
            catch (Exception ex)
            {
                Messages.Warning($"A floating panel window could not be closed: {ex.Message}");
            }
        }
    }

    /// <summary>True when the document's own file lives inside <paramref name="workspaceDir"/>.</summary>
    internal static bool BelongsToWorkspace(IDockable dockable, string workspaceDir)
    {
        string? abs = dockable switch
        {
            SchematicDocument sd            => sd.FilePath,
            SymbolEditorDocument syed       => syed.ViewModel.CurrentSymbolPath,
            CellParameterEditorDocument cpd => Path.GetDirectoryName(cpd.ViewModel.EditModel.CcellPath),
            DataDisplayDocument dd          => dd.FilePath,
            LayoutDocument lad              => lad.FilePath,
            TechDocument td                 => td.FilePath,
            // Its file watcher and GPU session belong to this workspace: left open, it would keep
            // regenerating through the NEXT workspace's layout resolution.
            Viewer3D.Viewer3DDocument v3d   => v3d.CemPath,
            _                               => null,
        };

        return abs is not null && !WorkspaceRootFinder.IsOutside(abs, workspaceDir);
    }

    /// <summary>
    /// Whether a floated document counts for a workspace-switch dirty check. Mirrors
    /// <see cref="CloseFloatedDocumentsOwnedByWorkspace"/> exactly — anything that switch will CLOSE
    /// must be something the switch first OFFERS TO SAVE, or unsaved work vanishes silently.
    /// </summary>
    internal bool FloatedDocumentClosesWithWorkspace(IDockable dockable) =>
        CurrentWorkspacePath is { } cws &&
        Path.GetDirectoryName(cws) is { } wsDir &&
        BelongsToWorkspace(dockable, wsDir);

    /// <summary>
    /// Re-floats the documents a saved layout says were torn off. Runs AFTER
    /// <see cref="ApplyDockLayout"/>, because that rebuilds the whole tree onto a fresh root: a
    /// window created before the rebuild would be orphaned by it.
    ///
    /// <para>The heavy lifting is <c>IFactory.SplitToWindow</c> — the very code path a user's own
    /// drag tear-off takes (remove from owner → <c>CreateWindowFrom</c> → <c>AddWindow</c> → set
    /// geometry → present → focus). Reusing it rather than hand-assembling a window model is what
    /// makes the restored window behave identically to a dragged one, owner mode included.</para>
    ///
    /// <para>R-dock-2 throughout: a document named here that is not actually open is skipped, and a
    /// window left with nothing simply never appears. Never throws — a float that cannot be
    /// reconstructed leaves its documents as ordinary docked tabs, which is a strictly usable
    /// outcome.</para>
    /// </summary>
    private void RestoreFloatingDocumentWindows(CwsDockLayout layout, FloatingWindowPlacer placer)
    {
        if (layout.FloatingDocumentWindows.Count == 0) return;
        if (_factory.DocumentDock is not { } shellDock) return;
        if (CurrentWorkspacePath is not { } cws) return;
        if (Path.GetDirectoryName(cws) is not { } wsDir) return;

        bool floatedAny = false;

        foreach (var saved in layout.FloatingDocumentWindows)
        {
            // Membership is the open list's call, not the layout's.
            var docs = saved.Documents
                .Select(key => ResolveOpenDocument(key, wsDir))
                .OfType<IDockable>()
                .Where(d => ReferenceEquals(d.Owner, shellDock))
                .ToList();

            if (docs.Count == 0) continue;

            try
            {
                var rect = placer.Place(saved.X, saved.Y, saved.Width, saved.Height);

                // SplitToWindow floats exactly one dockable; the rest of the tabs move in after it.
                _factory.SplitToWindow(shellDock, docs[0], rect.X, rect.Y, rect.Width, rect.Height, null);
                floatedAny = true;

                if (FindWindowHosting(docs[0]) is not { Layout: { } winLayout }) continue;
                if (DockLayoutCapture.FindDocumentDock(winLayout) is not { } targetDock) continue;

                foreach (var extra in docs.Skip(1))
                    _factory.MoveDockable(shellDock, targetDock, extra, null);

                var active = saved.Active is { } activeKey
                    ? ResolveOpenDocument(activeKey, wsDir) ?? docs[0]
                    : docs[0];
                _factory.SetActiveDockable(active);
            }
            catch (Exception ex)
            {
                Messages.Warning($"A torn-off document window could not be restored; its documents stay docked. ({ex.Message})");
            }
        }

        // Per-window wiring — the active-document override, per-window undo key bindings and the
        // macOS menu attach — is installed by the deferred scans below. They normally run off
        // OnDocumentDockPropertyChanged; a programmatic float does not go through that hook, so
        // without this nudge a restored torn-off window's File menu would target the SHELL's active
        // document rather than its own, Ctrl+W would be unbound there, and on macOS there would be no
        // menu bar at all.
        if (floatedAny)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(
                TryWireHostWindowsUndo, Avalonia.Threading.DispatcherPriority.Background);
            Avalonia.Threading.Dispatcher.UIThread.Post(
                TryWireWindowFocusTracking, Avalonia.Threading.DispatcherPriority.Background);
        }
    }

    /// <summary>The open document for a workspace-relative layout key, or null when it is not open.</summary>
    private IDockable? ResolveOpenDocument(string key, string workspaceDir)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        var abs = Path.IsPathRooted(key) ? key : Path.GetFullPath(Path.Combine(workspaceDir, key));
        return _openDocsByPath.TryGetValue(abs, out var doc) ? doc : null;
    }

    /// <summary>The floating window whose layout currently contains <paramref name="dockable"/>.</summary>
    private IDockWindow? FindWindowHosting(IDockable dockable)
    {
        if (Layout is not IRootDock root || root.Windows is null) return null;

        foreach (var window in root.Windows)
        {
            if (window?.Layout is not { } winLayout) continue;
            foreach (var docDock in DockLayoutCapture.EnumerateDocumentDocks(winLayout))
                if (docDock.VisibleDockables?.Contains(dockable) == true)
                    return window;
        }
        return null;
    }

    // ---- .cws integration ----------------------------------------------------

    /// <summary>
    /// The arrangement to persist. R-dock-9: while collapsed, the UNDERLYING arrangement is saved,
    /// never the collapsed one — the collapsed state is session-only and a workspace saved while
    /// collapsed reopens expanded.
    /// </summary>
    internal CwsDockLayout? DockLayoutToPersist() =>
        DockersCollapsed ? _preCollapseLayout : CaptureDockLayoutForPersistence();

    /// <summary>
    /// Parses a workspace's saved arrangement without applying it, so the caller can use its
    /// document order while restoring tabs and only rebuild the shell once, afterwards. Never
    /// throws. An ABSENT block reports nothing — that is the ordinary case for every workspace
    /// saved before this feature existed (R-dock-4).
    /// </summary>
    private static DockLayoutSerialization.ReadResult ReadDockLayout(CwsFile cws)
    {
        try   { return DockLayoutSerialization.TryRead(cws.DockLayout); }
        catch (Exception ex)
        {
            return new DockLayoutSerialization.ReadResult(
                null, $"Saved window layout could not be read; using the default layout. ({ex.Message})");
        }
    }

    // ---- The restore, in two phases: the shell, then the documents ----------
    //
    // Owner instruction, 2026-09-04: a big workspace must open in a systematic order — the panels
    // land where the workspace says they go and are ON SCREEN before the documents start loading.
    //
    // It used to be one call, made LAST, and the reason it was there is real: the apply rebuilds the
    // whole tree and re-hosts the existing DocumentDock, so doing it after the restore meant the
    // rebuilt shell picked up a dock that already had its tabs. The cost was that everything slow in
    // an open — the generated-cell pass, then reading a 27 MB .clay — happened while the window was
    // still showing the DEFAULT arrangement, and the user's own panel layout snapped into place at
    // the very end, after the documents. The panels appeared to be ignored until the wait was over.
    //
    // Splitting it costs nothing, because only two steps of the apply actually need the documents to
    // exist, and neither is part of building the shell:
    //   * which split panes to build at all — R-dock-2 membership, which the shell phase answers
    //     from the OPEN LIST it is about to restore instead of from the documents already open;
    //   * moving each document into its pane and re-floating the torn-off windows, which is the
    //     whole of phase two.
    // Everything else — the tool docks, the sides, the inboard columns, the floating TOOL windows —
    // is arrangement, and arrangement is exactly what the user is waiting to see.

    /// <summary>The placer phase one built, held for phase two so both use one — see
    /// <see cref="FloatingWindowPlacer"/>'s own note on why the restore may not build two.</summary>
    private FloatingWindowPlacer? _restorePlacer;

    /// <summary>A hand-edited or corrupt count above this is ignored rather than honoured — the pin
    /// would simply fail to fit it, but there is no reason to ask.</summary>
    private const int MaxRestoredGlyphColumns = 32;

    /// <summary>
    /// Phase one: the SHELL. Puts the tool panels where the workspace says they go, builds (but does
    /// not fill) the split document panes, and reports why the saved arrangement could not be used
    /// when that is the case.
    ///
    /// <para>R-dock-5 unchanged: nothing here can throw into the workspace-open sequence, and every
    /// failure leaves the shell on the default layout with a message the user can act on.</para>
    /// </summary>
    /// <param name="willBeOpen">
    /// Which document keys the restore that follows is going to open. R-dock-2 is unchanged — the
    /// open list still decides membership — but at this point the answer has to come from the list
    /// rather than from <c>_openDocsByPath</c>, which is still empty. Reading it from the live
    /// dictionary here would drop every split pane, since none of its documents is open YET.
    /// </param>
    private void ApplyRestoredDockShell(DockLayoutSerialization.ReadResult read, Func<string, bool> willBeOpen)
    {
        _restorePlacer = null;

        if (read.Report is not null) Messages.Warning(read.Report);

        // A workspace with no usable saved arrangement keeps the clean-slate DEFAULT one, and that
        // arrangement's Library is two glyphs wide whatever size the window is (field report,
        // 2026-09-22: a maximised window opened a new workspace at three). Only asked when nothing
        // saved will be applied — a saved arrangement carries the width its user chose, and the
        // request would override it.
        if (read.Layout is not { } layout)
        {
            _factory.PaletteTool?.RequestDefaultWidth();
            return;
        }

        // The Library opens at the glyph count it was saved at, not at whatever the saved fraction of
        // THIS window comes to (field report, 2026-09-22: two columns closed, one reopened). The
        // factory keeps its tool instances on this rebuild, so the request survives the apply.
        if (layout.LibraryGlyphColumns is > 0 and <= MaxRestoredGlyphColumns and var saved)
            _factory.PaletteTool?.RequestGlyphColumns(saved);

        // Before applying it: the CLOSED entries are places, not panels, and the apply drops them.
        SeedPanelHomesFrom(layout);

        try
        {
            // One placer for the whole restore — see FloatingWindowPlacer's own note.
            var placer = FloatingWindowPlacer.For(layout, CurrentScreens());
            ApplyDockLayout(layout, placer, willBeOpen, fillDocumentPanes: false);
            _restorePlacer = placer;
        }
        catch (Exception ex)
        {
            Messages.Warning($"Saved window layout could not be applied; using the default layout. ({ex.Message})");
            _factory.PaletteTool?.RequestDefaultWidth();
        }
    }

    /// <summary>
    /// Phase two: the DOCUMENTS, into the shell that is already on screen. Moves each restored
    /// document into the pane the saved layout put it in and re-floats the torn-off windows.
    ///
    /// <para>A phase one that fell back to the default layout leaves <see cref="_restorePlacer"/>
    /// null and this does nothing but the collapsed-state pass — the documents stay as ordinary tabs
    /// in the primary strip, which is the same degraded-but-usable outcome R-dock-5 always
    /// specified.</para>
    /// </summary>
    private void FinishRestoredDockLayout(DockLayoutSerialization.ReadResult read)
    {
        if (read.Layout is { } layout && _restorePlacer is { } placer)
        {
            try
            {
                // Suppressed for the same reason the apply itself is: these moves raise the very
                // arrangement-changed events that would arm a `.cws` write of what was just restored.
                var wsDir = CurrentWorkspacePath is { } cws ? Path.GetDirectoryName(cws) : null;
                WhileRebuildingLayout(() => RestoreSplitDocumentPanes(wsDir));

                RestoreFloatingDocumentWindows(layout, placer);
            }
            catch (Exception ex)
            {
                Messages.Warning($"Saved window layout could not be applied; using the default layout. ({ex.Message})");
            }
        }

        _restorePlacer = null;

        // A view preference, not a property of the design — it survives the workspace switch.
        ReapplyCollapsedStateIfNeeded();

        ReArrangeDocumentTabStrips();

        FocusActiveDocumentAfterOpen();
    }

    /// <summary>
    /// When a workspace has opened, the ACTIVE DOCUMENT takes the keyboard, so its keys work with no preliminary click — the
    /// schematic's, the layout's, the 3D editor's, any editor's.
    ///
    /// <para><b>Owner report, 2026-10-04:</b> a workspace opened on a <c>.c3d</c>, the document looked focused, and no key
    /// reached it. The restore makes every panel AND every document ask for focus as its tab is selected and its view binds, all
    /// within a few dispatcher turns: the Project Tree and the Library post theirs at <c>Input</c>, the editors at <c>Loaded</c>
    /// or <c>Background</c>, so which one ends up holding the keyboard was decided by post order, and nothing made the document
    /// win. This asks once more, at <c>ContextIdle</c> — after every higher-priority post the restore queued has run — so the
    /// document's request is the last word. A view not yet bound consumes it when it binds (the pending flag), as on any tab
    /// change.</para>
    /// </summary>
    private void FocusActiveDocumentAfterOpen()
        => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            var active = (_activeDocumentPane ?? _factory.DocumentDock)?.ActiveDockable;
            (active as CircuitRF.Ui.Commands.IActivatableDocument)?.RequestActivationFocus();
        }, Avalonia.Threading.DispatcherPriority.ContextIdle);

    /// <summary>
    /// Re-arranges the document tab strips after the restore has changed which documents are open.
    ///
    /// <para><b>Owner report, 2026-09-17:</b> opening a workspace posted "Opened …/TxDirectConversion.csch"
    /// and no such tab appeared. The document WAS in the dock and in the right place — captured back
    /// into the <c>.cwsuser</c> in tab order, and present in the visual tree as a realized
    /// <c>DocumentTabStripItem</c> arranged at the right x. What was wrong was one number: the strip's
    /// scroll viewer was ARRANGED at 88px — the width of the Welcome tab that was its only tab a
    /// moment earlier — while its DesiredSize had already grown to the real 442px. It clips, so
    /// everything past the first tab was cut away, and the body showed a document whose tab could not
    /// be seen.</para>
    ///
    /// <para><b>Measure is right and arrange is stale, which is why nothing self-corrects.</b> Every
    /// control from the strip down reports the new DesiredSize and <c>IsArrangeValid</c> true, so the
    /// layout system believes it is settled: the strip was still arranged minutes later, and
    /// invalidating MEASURE over the whole subtree changed nothing (re-measuring yields the same 442
    /// and so asks for no new arrange). Only an arrange invalidation moves it, which is what this
    /// does — no wait, no timer, no extra frame: the strip is correct on the same idle pass that
    /// paints the restored tabs.</para>
    ///
    /// <para><b>Why the restore and not every open.</b> The documents are added in one synchronous
    /// burst into a dock whose strip is being laid out for the first time in that same pass — the
    /// ancestors arrange before the new tab items have measured, and nothing re-arranges them
    /// afterwards. A workspace that happened to <c>await</c> inside the restore escaped it by
    /// accident: the examples with a <c>.clay</c> to pre-read came up correct and every other one did
    /// not, which is exactly how a bug this visible survived.</para>
    /// </summary>
    private void ReArrangeDocumentTabStrips()
    {
        foreach (var window in WorkspaceWindows())
            foreach (var strip in window.GetVisualDescendants().OfType<DocumentTabStrip>())
            {
                strip.InvalidateArrange();
                foreach (var child in strip.GetVisualDescendants().OfType<Control>())
                    child.InvalidateArrange();
            }
    }

    /// <summary>This workspace's own windows: the one holding the shell, plus the host window of
    /// every float in its dock tree. Deliberately NOT every window the process has open — another
    /// workspace's window is not this view model's to touch.</summary>
    private IEnumerable<Window> WorkspaceWindows()
    {
        if (ResolveOwner(null) is { } owner) yield return owner;

        if (Layout is not IRootDock root || root.Windows is null) yield break;
        foreach (var dockWindow in root.Windows)
            if (dockWindow.Host is Window host)
                yield return host;
    }

    /// <summary>
    /// Lets the shell phase one just installed actually REACH THE SCREEN before the caller starts
    /// the next slow step. Without it the panels are only in the model: the open goes straight on to
    /// the generated-cell pass and the layout reads, and the first frame anyone sees is the one after
    /// all of that — which is the whole of what phase one was meant to avoid.
    ///
    /// <para><c>Background</c> sits BELOW <c>Loaded</c> and <c>Render</c>, so an operation that
    /// completes at that priority has waited for the layout and render passes the new tree queued
    /// ahead of it. Off the UI thread, or with no Avalonia application at all (the headless test and
    /// CLI paths), there is nothing to wait for and this is a no-op rather than a hang.</para>
    /// </summary>
    private static async Task ShellRenderedAsync()
    {
        if (Avalonia.Application.Current is null) return;

        var dispatcher = Avalonia.Threading.Dispatcher.UIThread;
        if (!dispatcher.CheckAccess()) return;

        await dispatcher.InvokeAsync(static () => { }, Avalonia.Threading.DispatcherPriority.Background);
    }
}
