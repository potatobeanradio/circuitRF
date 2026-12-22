using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using CircuitRF.Ui.ViewModels;
using CircuitRF.Ui.Views.Content;
using CircuitRF.Ui.Views.Palette;
using Dock.Avalonia.Controls;

namespace CircuitRF.Ui.Views;


public partial class WorkspaceWindow : Window
{
    private WorkspaceViewModel? _vm;
    // Set to true once the user confirms a close/quit prompt so the second Close() call
    // (re-triggered after saving) bypasses the prompt check.
    private bool _closingConfirmed;

    // The "Open Recent" NativeMenuItem declared in XAML. Looked up by walking the
    // NativeMenu tree the first time it's needed.  Using the XAML-declared instance
    // (rather than a dynamically-created one) ensures Avalonia's macOS backend has
    // already created the AppKit platform handle, so IsEnabled changes and submenu-item
    // mutations are properly synced to NSMenuItem/NSMenu at runtime.
    private NativeMenuItem? _openRecentNativeItem;

    // The "Save All" NativeMenuItem — header is updated to "Save" when a document is active.
    private NativeMenuItem? _saveNativeItem;

    // The "Hide Dockers"/"Show Dockers" NativeMenuItem — a NativeMenuItem is an AvaloniaObject with
    // no DataContext, so its header cannot bind and is relabelled here instead.
    private NativeMenuItem? _dockersNativeItem;

    // Which activations the macOS menu-bar repaint runs on. Armed by this window's own Deactivated,
    // consumed by its Activated; see MenuBarRepairGate for the rule and what broke without it.
    private readonly MenuBarRepairGate _menuBarRepair = new();

    public WorkspaceWindow()
    {
        InitializeComponent();
        // Belt-and-suspenders: also set HostWindowFactory directly on the control so
        // both Dock dispatch paths (factory locator and DockControl) produce a CrfHostWindow,
        // which neutralizes the OS close box for TOOL tear-offs (whose close path crashes
        // Dock's teardown); document tear-offs still close normally.
        //
        // STAMPED with this window's workspace, like the factory's own locator does (MW1 R-mw1-11) and
        // for the same reason: a float's owner must be a fact, not a guess from position or z-order. Read
        // inside the lambda because it runs when a tab is dragged out, not now — DataContext is still
        // null at construction, so capturing it here would stamp every tear-off with nothing.
        MainDockControl.HostWindowFactory = () => new CircuitRF.Ui.ViewModels.Dock.CrfHostWindow
        {
            OwningWorkspace = DataContext as WorkspaceViewModel,
        };
        AddHandler(InputElement.KeyDownEvent, OnWindowKeyDownTunnel, RoutingStrategies.Tunnel);
        // A .cws dropped on any document opens that workspace in a new window, as on the Project Tree.
        WorkspaceFileDrop.Attach(this);
        // A DOCKED tool panel's ✕ is the same dead Dock button as a floated one's, and the first fix
        // reached only the float (owner, 2026-09-02). Same helper, registered on this TopLevel too; no
        // window fallback, because the shell must never close itself over an unidentifiable panel.
        ToolChromeCloseButton.Attach(this, () => DataContext as WorkspaceViewModel);
        // A docked Library palette is two component glyphs wide and stays two glyphs wide while the
        // window is resized — a dock column is a FRACTION of the window, so without this the palette
        // grows a strip of empty space and then jumps to three columns. Armed only while the palette
        // IS that width, so any other width the user drags it to is left alone. See PaletteColumnPin.
        PaletteColumnPin.Attach(this);
        FitToScreen();
        // R-dock-14: bring the floating tool panels forward with the workspace. `Window` exposes no
        // OnActivated to override, so this is the event.
        Activated += (_, _) =>
        {
            // FIRST, before any of the work below, because it depends on none of it: becomeKeyWindow
            // has already installed the menu synchronously and this only asks AppKit to draw it. See
            // MacOsAppMenu.RedrawMenuBar. False means the menu is somehow not installed yet, which is
            // the one case worth a second try.
            //
            // ONLY on an activation that followed an in-application focus change, which is the only
            // one AppKit does not draw for itself — see MenuBarRepairGate. Repainting on the way back
            // from another application ate the menu-bar click that caused the activation, which is
            // the owner's "the menu does not pull down" (2026-09-21).
            //
            // Being first is correctness, not a fix, and the measurement says so: the handler's
            // remaining work is 0.3-0.6 ms, and moving the call here changed nothing about the
            // intermittent half-second of bare menu bar the owner still sees coming back from another
            // application. That delay is not this handler and it is not the repair either — over
            // eight real application switches the repair ran 13-16 ms after the activation request,
            // every time, never once reporting the menu as not yet installed. Leave it first anyway:
            // a repaint queued behind window raising and menu rebuilding is a latency waiting to
            // happen on a larger workspace.
            bool repairing = _menuBarRepair.TakeRepair();
            bool repainted = !repairing || MacOsAppMenu.RedrawMenuBar();
            if (!repairing)
                Diagnostics.MenuBarProbe.Note(
                    "Activated: no repaint — the application itself was reactivated, which draws the bar");

            // What the menu bar would have waited behind if the call above were anywhere else. Free
            // unless CRF_MENU_DIAG is set, and the one number that says whether a report of a slow
            // menu bar is this handler or AppKit itself.
            var sinceRepaint = System.Diagnostics.Stopwatch.StartNew();

            RaiseFloatingToolWindows();
            // Cheap (a handful of windows) and idempotent; RaiseFloatingToolWindows re-entering
            // Activated simply rebuilds again, which is harmless.
            _vm?.RebuildWindowMenuItems();
            // Which window the user was last in front of — the answer for anything that arrives with
            // no window of its own (MW1 R-mw1-15), and, on macOS, which shell's menu the app-scope
            // fallback should be (R-mw1-13).
            App.NoteWorkspaceActivated(this);
            AttachNativeMenuAtApplicationScope();
            // The re-export replaces the menu bar, so the Quit item is back to its plain title —
            // rename it again, at Background priority so the export has happened first. A no-op when
            // the title is already right, which is the common case (see MacOsAppMenu). The repaint
            // above is deliberately NOT posted with it.
            Avalonia.Threading.Dispatcher.UIThread.Post(
                () =>
                {
                    if (!repainted) MacOsAppMenu.RedrawMenuBar();
                    MacOsAppMenu.NameQuitItem("circuitRF");
                },
                Avalonia.Threading.DispatcherPriority.Background);
            // Settings ▸ Revision Control writes preferences directly and tells no window about it, so
            // coming back to the workspace is where the toolbar's two history buttons find out that
            // git was named, or that "keep a history" was switched. Cheap by construction — see
            // WorkspaceHistoryService.KeepingHistoryHere, which runs no git.
            _vm?.RefreshRevisionButtonAvailability();
            // The clipboard changes while the user is in another application, so coming back is one of the two moments
            // Edit ▸ Paste Image as … asks it again (the other is the Edit menu opening). Never polled.
            _ = _vm?.RefreshPasteImage();

            Diagnostics.MenuBarProbe.Note(
                $"Activated: {sinceRepaint.Elapsed.TotalMilliseconds:F1} ms of handler ran AFTER the menu repaint");
        };
        // The other half of the menu-bar repair above: while this window is NOT active the bar holds
        // the application-only menu, and that is the only moment it can be got hold of — it is
        // Avalonia's own, built in native code, with no managed API that hands it over. A dialog
        // taking focus is exactly this event, so the menu is always captured before the repair that
        // swaps through it needs it. Background priority so the bar has actually changed first.
        //
        // The same pass arms the repair, and it has to be this one: whether the application ITSELF
        // is still active is what tells a dialog of ours taking focus (nothing will redraw the bar,
        // so the repair is wanted) from another application taking it (macOS redraws the bar on the
        // way back, and repairing there eats the menu-bar click that brought us back). AppKit has
        // delivered both its resign-key and its resign-active by the time a Background post runs,
        // which is why the reading is taken here rather than in the handler itself.
        Deactivated += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(
            () =>
            {
                MacOsAppMenu.RememberBareMenuBar();
                bool stillActive = MacOsAppMenu.ApplicationIsActive();
                _menuBarRepair.NoteDeactivated(stillActive);
                Diagnostics.MenuBarProbe.Note(
                    $"Deactivated: applicationStillActive={stillActive} — menu-bar repair " +
                    (stillActive ? "armed" : "not armed"));
            },
            Avalonia.Threading.DispatcherPriority.Background);
    }

    /// <summary>
    /// Shrinks the declared 1200x800 opening size to whatever the display it opens on can actually
    /// show, before the window is shown.
    /// </summary>
    /// <remarks>
    /// The arithmetic — and why the window is centred at all — is
    /// <see cref="WorkspaceWindowPlacement.Fit"/>'s, kept out of here so it can be asserted by test
    /// against synthetic screens; placement is otherwise only checkable by opening the application on
    /// each platform and looking, which is how this shipped wrong.
    ///
    /// <para><b>In the constructor, not <c>OnOpened</c>.</b> <c>CenterScreen</c> is applied by
    /// <c>Show()</c> off the size the window has by then, so a resize afterwards centres the OLD size
    /// and leaves the window visibly off-centre (and jumping). Setting it here means Avalonia centres
    /// the fitted size the first time.</para>
    ///
    /// <para>Guarded because a headless test host has no real display: <c>Screens</c> can be null or
    /// report nothing, and the declared size is then exactly what should be used.</para>
    /// </remarks>
    private void FitToScreen()
    {
        try
        {
            var screen = Screens?.ScreenFromWindow(this) ?? Screens?.Primary;
            if (screen is null) return;

            var (w, h) = WorkspaceWindowPlacement.Fit(
                Width, Height,
                screen.WorkingArea.Width, screen.WorkingArea.Height,
                screen.Scaling,
                MinWidth, MinHeight);

            Width  = w;
            Height = h;
        }
        catch
        {
            // No usable display information — open at the declared size, as before.
        }
    }

    // While a placement is armed, R / Shift+R rotate the ghost and M / Shift+M mirror it, regardless of
    // which control has focus (palette tile, canvas, …) — clicking a Library tile leaves focus ON the
    // tile, so a key handled only by the canvas never arrives (M did exactly that, 2026-10-25). Scoped
    // to the schematic-placement context so it never steals the keys from the Symbol Editor, a text
    // field, or other panels. Tunnel = fires before the SchematicView tunnel and the canvas bubble, so
    // it wins when armed and they don't act twice.
    private void OnWindowKeyDownTunnel(object? sender, KeyEventArgs e)
    {
        // Esc goes to a paste reading its picture first (IMF-9, R-imf9-6): it is cancelled and the key is handled, so the
        // editor neither deselects nor ends a tool. With no paste running, Esc means what it always did.
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && _vm?.CancelPasteInFlight() == true)
        {
            e.Handled = true;
            return;
        }
        if (TryHandleWirePanelKeys(e)) return;

        if (_vm is null || _vm.PlacementService.Pending is null) return;  // only when armed
        if (e.Key is not (Key.R or Key.M)) return;
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0) return;  // leave ⌘/Ctrl+R/M alone
        if (!IsPlacementKeyContext(FocusManager?.GetFocusedElement())) return;

        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (e.Key == Key.R) _vm.PlacementService.Rotate(clockwise: shift);
        else                _vm.PlacementService.Mirror(horizontal: !shift);
        e.Handled = true;
    }

    /// <summary>
    /// <c>P</c> / <c>A</c> toggle the Wire Profile and Array Inductance panels (wbond.md §10.1).
    ///
    /// <para><b>On the WINDOW, and not on a view</b> — owner-reported three times. These keys were handled
    /// by the layout view, gated on where keyboard focus was; and showing or hiding a dockable MOVES focus
    /// (Dock focuses what is left in the dock it emptied, and the surrounding content is re-realised), so
    /// the very act the key performs disarmed the key. Every attempt to put focus back afterwards was a
    /// patch on the symptom that raced Dock's own handling and lost.</para>
    ///
    /// <para>The logic itself lives in <see cref="WirePanelKeys"/> because this window is not the only
    /// surface that needs it — a floating panel is its own <c>TopLevel</c>, and takes focus when presented.
    /// See that class for the whole reasoning.</para>
    /// </summary>
    private bool TryHandleWirePanelKeys(KeyEventArgs e)
    {
        if (!WirePanelKeys.Handle(this, _vm, e)) return false;

        e.Handled = true;
        return true;
    }

    // True only when focus is inside a schematic editor or the Library Palette (and not a text field),
    // i.e. the contexts where R / M rotating and mirroring the ghost is the intended meaning.
    private static bool IsPlacementKeyContext(IInputElement? focused)
    {
        if (focused is TextBox) return false;            // typing — don't steal R
        if (focused is not Visual v) return false;
        return v.FindAncestorOfType<SchematicView>()   is not null
            || v.FindAncestorOfType<PaletteToolView>() is not null;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null)
        {
            _vm.RecentWorkspacesChanged -= RebuildNativeRecentMenu;
            _vm.WindowMenuChanged       -= RebuildNativeWindowMenu;
            _vm.SaveScopeChanged        -= UpdateNativeSaveHeader;
            _vm.RunOnChanged            -= FillRunOn;
            _vm.DockersCollapsedChanged -= UpdateNativeDockersHeader;
            _vm.ThreeDMenuVisibilityChanged -= RepaintMenuBarForThreeDMenu;
        }
        if (_vm is not null) { _vm.AutoGenSymbolPrompt = null; _vm.ConfirmEmSolvesPrompt = null; }
        _vm = DataContext as WorkspaceViewModel;
        if (_vm is not null)
        {
            // Update Schematic from Layout can place a cell that has no symbol; asking whether to
            // generate one needs a Window, which the view model has none of. Same prompt the schematic
            // canvas already shows for a palette drop of the same symbol-less cell.
            _vm.AutoGenSymbolPrompt = ShowAutoGenSymbolPromptAsync;
            _vm.ConfirmEmSolvesPrompt = ShowEmSolvesPromptAsync;
            // Edit ▸ Paste Image as … reads this window's clipboard (brief-img-6 R-im6-2).
            _vm.PictureClipboard = () => new CircuitRF.Ui.Clipboard.TopLevelPictureClipboard(this);
            _vm.RecentWorkspacesChanged += RebuildNativeRecentMenu;
            // Declared for exactly this and previously left unsubscribed, which is why the macOS
            // Window menu never updated after the one build in OnOpened.
            _vm.WindowMenuChanged       += RebuildNativeWindowMenu;
            _vm.SaveScopeChanged        += UpdateNativeSaveHeader;
            _vm.DockersCollapsedChanged += UpdateNativeDockersHeader;
            _vm.ThreeDMenuVisibilityChanged += RepaintMenuBarForThreeDMenu;
            RebuildNativeRecentMenu();
            RebuildNativeExamplesMenu();
            _vm.RunOnChanged += FillRunOn;
            CircuitRF.Ui.Layout.Em.EmRunHost.Changed -= OnRunHostChanged;
            CircuitRF.Ui.Layout.Em.EmRunHost.Changed += OnRunHostChanged;
            CircuitRF.Ui.Layout.LockedSelection.Changed -= OnLockedSelectionChanged;
            CircuitRF.Ui.Layout.LockedSelection.Changed += OnLockedSelectionChanged;
            FillRunOn();
        }
    }

    private void OnRunHostChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(() => _vm?.RaiseRunOn());

    // Edit ▸ Select Locked Items follows the layout toolbar's padlock, which sets the same value.
    private void OnLockedSelectionChanged() => _vm?.RaiseSelectLockedItems();

    /// <summary>brief-em3d-146 R-em3d146-17 — Simulate ▸ Run On, on both surfaces.</summary>
    private void FillRunOn()
    {
        if (_vm is not { } vm) return;
        Shared.RunOnMenu.Fill(RunOnMenuItem, vm.RunOnWork, vm.OpenRemoteSettings);
        var simulate = NativeMenu.GetMenu(this)?.Items.OfType<NativeMenuItem>().FirstOrDefault(i => i.Header == "Simulate")?.Menu;
        if (simulate?.Items.OfType<NativeMenuItem>().FirstOrDefault(i => i.Header == Shared.RunOnMenu.Header)?.Menu is { } native)
            Shared.RunOnMenu.Fill(native, vm.RunOnWork, vm.OpenRemoteSettings);
    }

    /// <summary>
    /// Fills in the macOS File ▸ New ▸ Examples submenu, or removes the item when this build ships none.
    ///
    /// <para><b>Removed rather than disabled.</b> Avalonia does not reliably sync
    /// <c>IsEnabled = false</c> back to AppKit once a menu has been shown, which is why
    /// <see cref="RebuildNativeRecentMenu"/> uses a disabled PLACEHOLDER ROW instead of disabling its
    /// parent. There is no equivalent here worth showing: "Open Recent" with nothing in it still says
    /// something true, while an Examples submenu holding one greyed apology says only that the
    /// installer went wrong.</para>
    ///
    /// <para>Built once, on the first DataContext: unlike the recent list, what a build ships cannot
    /// change while it is running. The rows come from the same <c>WorkspaceViewModel.Examples</c>
    /// enumeration the in-window mirror is built from — a NativeMenuItem is an AvaloniaObject with no
    /// DataContext, so the collection itself cannot be shared, but the source of it is.</para>
    /// </summary>
    private void RebuildNativeExamplesMenu()
    {
        if (_vm is null) return;
        if (NativeMenu.GetMenu(this) is not { } rootMenu) return;

        foreach (var top in rootMenu.Items)
        {
            if (top is not NativeMenuItem fileItem || fileItem.Header != "File") continue;

            NativeMenuItem? newItem = null;
            foreach (var sub in fileItem.Menu?.Items ?? [])
                if (sub is NativeMenuItem ni && ni.Header == "New") { newItem = ni; break; }
            if (newItem?.Menu is not { } newMenu) return;

            NativeMenuItem? examplesItem = null;
            foreach (var sub in newMenu.Items)
                if (sub is NativeMenuItem ni && ni.Header == "Examples") { examplesItem = ni; break; }
            if (examplesItem?.Menu is not { } menu) return;

            if (WorkspaceViewModel.Examples.Count == 0)
            {
                // The separator above it goes too, or the New menu keeps a rule with nothing under it.
                int at = newMenu.Items.IndexOf(examplesItem);
                newMenu.Items.Remove(examplesItem);
                if (at > 0 && newMenu.Items[at - 1] is NativeMenuItemSeparator sep)
                    newMenu.Items.Remove(sep);
                return;
            }

            menu.Items.Clear();
            // One submenu per topic, as the in-window mirror builds it (ExampleWorkspaces.Grouped).
            foreach (var (title, examples) in ExampleWorkspaces.Grouped(WorkspaceViewModel.Examples))
            {
                var topic = new NativeMenu();
                foreach (var example in examples)
                    topic.Items.Add(new NativeMenuItem(example.MenuText)
                    {
                        Command          = _vm.OpenExampleCommand,
                        CommandParameter = example.Folder,
                    });
                menu.Items.Add(new NativeMenuItem(title) { Menu = topic });
            }
            return;
        }
    }

    /// <summary>The "generate a symbol?" prompt, worded by the caller so one dialog can cover one cell
    /// or several. Transcribes <c>SchematicView.ShowAutoGenPromptAsync</c> — same dialog, same Yes/No
    /// shape — because a user must not be asked the same question two different ways depending on which
    /// route brought the symbol-less cell onto the schematic.</summary>
    /// <summary>brief-sdl-6 D5 — the one question a run with several uncached EM solves asks.</summary>
    private async Task<bool> ShowEmSolvesPromptAsync(string message)
    {
        var dialog = new Dialogs.SaveChangesDialog(
            message,
            saveLabel:     "Run",
            dontSaveLabel: null,
            cancelLabel:   "Cancel",
            title:         "EM Solves");
        return await dialog.ShowDialog<Dialogs.SaveChangesResult>(this) == Dialogs.SaveChangesResult.Save;
    }

    private async Task<bool> ShowAutoGenSymbolPromptAsync(string message)
    {
        var dialog = new Dialogs.SaveChangesDialog(
            message,
            saveLabel:     "Yes",
            dontSaveLabel: null,
            cancelLabel:   "No",
            title:         "Generate Symbol");
        return await dialog.ShowDialog<Dialogs.SaveChangesResult>(this) == Dialogs.SaveChangesResult.Save;
    }

    /// <summary>
    /// This window's OWN <c>NativeMenu</c>, captured the first time AppKit has built it.
    ///
    /// <para><b>Its own, not the application-scope one</b> (MW1 R-mw1-13). The app-scope menu is a
    /// fallback for when no window is key, and with two shells open it is whichever activated last —
    /// so restoring a shell's menu bar from it would hand window B the menu whose commands bind to
    /// window A. A window's <c>NativeMenu</c> instance is fixed for its lifetime (see
    /// <c>src/Ui/CLAUDE.md</c>), so capturing it once is safe and re-setting the SAME instance is
    /// what the restore path has always done.</para>
    /// </summary>
    internal NativeMenu? OwnNativeMenu { get; private set; }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        OwnNativeMenu ??= NativeMenu.GetMenu(this);
        (App.Current as App)?.NotifyWindowCountChanged();
        // AppKit has now built the native menu from the XAML — safe to find and populate.
        RebuildNativeRecentMenu();
        UpdateNativeSaveHeader();
        UpdateNativeDockersHeader();

        // Locate the native Window item and hook NeedsUpdate now that AppKit has built the menu.
        EnsureWindowNativeItem();
        EnsureEditNativeItem();
        EnsurePluginsNativeItem();
        EnsureDataDisplayTemplatesNativeItem();

        // Seed the Window menu now. SubmenuOpened alone is not enough: an empty ItemsSource makes
        // the parent a leaf with no submenu, so that event would never fire and the menu would stay
        // permanently empty (owner-reported). Refreshed again on Activated and on SubmenuOpened.
        _vm?.RebuildWindowMenuItems();
        RebuildNativeWindowMenu();

        // R-dock-12 baseline: the menu the OS shows when no window is key. It is NOT what makes a
        // floating window show the menu — observed directly, with this in place the owner still saw an
        // empty menu bar while a floating tool window was key. Avalonia does not fall back to the
        // application-scope menu for a key window that has none of its own; what works is attaching the
        // SAME NativeMenu instance to each floated window (WorkspaceViewModel.
        // AttachSharedNativeMenuIfMacOS, run for every float). One instance on several windows is not
        // the "duplicate menu" R-dock-12 warns against — nothing is copied, so nothing can drift.
        AttachNativeMenuAtApplicationScope();

        // brief-em3d-63 R-em3d63-3c — once per process, after a window is on screen, never on the launch path.
        CircuitRF.Ui.ThreeD.GeometryKernelAvailability.ProbeOnceInBackground();
        // brief-em3d-68 — the kernel commands' enabled state and tooltips follow the probe's answer.
        CircuitRF.Ui.ThreeD.GeometryKernelAvailability.Changed += OnKernelCapabilityChanged;
    }

    private void OnKernelCapabilityChanged() => (DataContext as WorkspaceViewModel)?.RefreshThreeDMenu();

    /// <summary>
    /// R-dock-12. Deliberately NOT guarded by <c>OperatingSystem.IsMacOS()</c>: the attachment is a
    /// plain attached-property set that is inert on Windows/Linux (which have no native menu bar), and
    /// keeping it unconditional means the wiring is exercised — and testable — on every platform
    /// rather than existing only in a macOS-shaped branch nobody else ever runs.
    /// </summary>
    internal static void AttachNativeMenuAtApplicationScope(Window shell, Application? app)
    {
        var menu = NativeMenu.GetMenu(shell);
        if (menu is null || app is null) return;
        if (ReferenceEquals(NativeMenu.GetMenu(app), menu)) return;
        NativeMenu.SetMenu(app, menu);
    }

    private void AttachNativeMenuAtApplicationScope() =>
        AttachNativeMenuAtApplicationScope(this, Application.Current);

    // Re-entrancy guard for RaiseFloatingToolWindows: our own Activate() call re-raises Activated.
    private bool _raisingFloatingTools;

    /// <summary>
    /// R-dock-14: floating TOOL windows come to the front with the workspace window; torn-off
    /// DOCUMENT windows do not. R-dock-15: raising must not steal focus — the workspace stays active.
    ///
    /// <para><b>Why this is an Activated hook after all.</b> The brief preferred the owner
    /// relationship precisely to avoid one, and that was the right thing to try first — but it does
    /// not deliver the behaviour here, confirmed twice. <c>DockWindowOwnerMode.RootWindow</c> resolves
    /// to a NULL owner because our shell's root dock has no <c>IDockWindow</c> (it is hosted by a
    /// <c>DockControl</c>); <c>Default</c>, whose last-resort branch resolves the shell through
    /// <c>Factory.DockControls</c>, evidently did not resolve either — the owner reported floating
    /// panels still sitting behind other applications, and that branch also sets
    /// <c>copyOwnerChrome</c>, which would have retitled the panels with the workspace window's own
    /// title (it did not). The owner modes are kept — <c>None</c> on documents is what positively
    /// stops THEM being owned — but the raise is done explicitly.</para>
    ///
    /// <para>Activate-all-then-reactivate-the-initiator is Dock's own idiom for this
    /// (<c>WindowActivationHelper.ActivateAllWindows</c>, which it runs on every window drag); that
    /// helper is <c>internal</c>, so this is the same shape over just our tool windows.</para>
    /// </summary>
    private void RaiseFloatingToolWindows()
    {
        if (_raisingFloatingTools) return;

        // A modal prompt over this window outranks the panels. They are owned by this window too, so
        // raising them here raises them OVER the prompt — and the one the user is most likely to be
        // looking for is the quit prompt, which ModalPromptFront exists for. Owner report,
        // 2026-09-21, where the window in front was a torn-off document rather than a panel.
        if (ModalPromptFront.HasOpenPrompt(this)) return;

        // Nor while a dialog of this window is open (Settings, Component Parameters): activating each panel and then this window again
        // reorders the dialog with them, on every click. FloatingPanelsOnTop still brings the panels forward.
        if (OwnedWindows.Any(w => w.IsVisible && w is not CircuitRF.Ui.ViewModels.Dock.CrfHostWindow)) return;

        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;

        var tools = desktop.Windows
            .OfType<CircuitRF.Ui.ViewModels.Dock.CrfHostWindow>()
            .Where(w => w.PlatformImpl is not null && w.FloatsAnyTool())
            .ToList();

        if (tools.Count == 0) return;

        _raisingFloatingTools = true;
        try
        {
            foreach (var tool in tools)
                tool.Activate();

            // Focus comes straight back to the workspace (R-dock-15). Without this the raise would
            // hand the keyboard to whichever panel happened to be raised last.
            Activate();
        }
        catch (Exception ex)
        {
            _vm?.Messages.Warning($"Could not raise the floating panels: {ex.Message}");
        }
        finally
        {
            // Released one dispatcher pass later, NOT synchronously: the Activated events our own
            // Activate() calls produce arrive asynchronously from the platform, at a higher priority
            // than Background — so they land while the guard is still set and cannot start a raise
            // loop. Releasing here in the ordinary way would let exactly that happen.
            Avalonia.Threading.Dispatcher.UIThread.Post(
                () => _raisingFloatingTools = false,
                Avalonia.Threading.DispatcherPriority.Background);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        CircuitRF.Ui.Layout.Em.EmRunHost.Changed -= OnRunHostChanged;
        CircuitRF.Ui.Layout.LockedSelection.Changed -= OnLockedSelectionChanged;
        CircuitRF.Ui.ThreeD.GeometryKernelAvailability.Changed -= OnKernelCapabilityChanged;

        // This window's floating TOOL panels go with it. Nothing closed them on any per-window path —
        // App's sweep runs only for File ▸ Quit — so a floated Restore Points, Properties or Messages
        // panel outlived its own workspace window and went on describing it, with live buttons behind
        // a view model whose window had gone (owner-reported, 2026-09-07).
        //
        // HERE and not in OnCleanExit: Quit asks every window before closing any of them, so a cancel
        // at the second window leaves the first open — and OnCleanExit has already run on it by then.
        // OnClosed runs only when this window really has closed.
        _vm?.CloseFloatingToolWindows();

        Avalonia.Threading.Dispatcher.UIThread.Post(
            () => (App.Current as App)?.NotifyWindowCountChanged(),
            Avalonia.Threading.DispatcherPriority.Background);
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_closingConfirmed) return;
        if (_vm is null) return;

        // Nothing dirty: the close IS the clean exit, and it has to be announced as one. OnCleanExit
        // was reached only through the save-prompt branch below, so a window closed with no unsaved
        // work left its autosave timer running, its .cws write unflushed, its generated-cells folder
        // on disk — and, the visible one, its recovery session directory undeleted.
        //
        // Owner report, 2026-09-01: on macOS, closing the workspace window and then using the
        // background File menu's New Workspace raised a prompt offering to restore or discard a file.
        // That is CheckForRecovery, which every new WorkspaceViewModel runs and which reads any
        // recovery directory that is not its OWN as a prior session left by an ungraceful exit. The
        // window that just closed cleanly had left exactly one — so the app offered to recover work
        // from a session the user had deliberately, and cleanly, finished.
        //
        // macOS is where it shows because closing the last window there does not end the process
        // (ShutdownMode.OnExplicitShutdown — the app stays resident with its Dock icon), so a second
        // WorkspaceViewModel is built while the first one's remnants are still on disk.
        //
        // An EM analysis in flight is NOT clean-exit work either (owner, 2026-09-11), and it is not
        // covered by HasAnyDirtyWork — a .cem that was saved before Simulate was pressed is not
        // dirty, so a run of hours sailed straight through this branch with nothing said.
        if (!_vm.IsEmWorkInFlight && !_vm.HasAnyDirtyWork())
        {
            _vm.OnCleanExit();
            _closingConfirmed = true;
            return;
        }

        e.Cancel = true;
        try
        {
            if (await ConfirmCloseAsync())
            {
                Close();
            }
            else
            {
                // User cancelled: release the app-quit latch so a subsequent Quit isn't silently swallowed.
                (App.Current as App)?.AbortQuit();
            }
        }
        catch (Exception ex)
        {
            _vm.Messages.Error($"Couldn't complete close/save: {ex.Message}");
            (App.Current as App)?.AbortQuit();
        }
    }

    /// <summary>
    /// Settles this window's unsaved work and marks it clear to close. Returns false when the user
    /// cancelled, in which case nothing has been saved or discarded and the window must stay open.
    ///
    /// <para><b>Separated from <see cref="OnClosing"/> for File ▸ Quit</b> (MW1 R-mw1-18). Quit has to
    /// ask EVERY workspace window BEFORE closing any of them, so that cancelling the second window's
    /// prompt leaves the first one open too — closing as it went would already have destroyed the
    /// window the user was trying to keep. Idempotent: a window that has already confirmed says yes
    /// without asking again.</para>
    /// </summary>
    internal async Task<bool> ConfirmCloseAsync(bool quitting = false)
    {
        if (_closingConfirmed) return true;
        if (_vm is null) return true;

        // FIRST, and before the save prompt: an EM run is the one piece of work in this window that
        // cannot be saved and picked up again — an EM sweep writes nothing until it finishes, so
        // whatever it has solved exists only in the process that is about to end. Asked once per
        // window, like the save prompt, and on the same two-pass quit path, so cancelling here leaves
        // every window open (MW1 R-mw1-18).
        // brief-em3d-145 R-em3d145-18 — a run on another computer goes on without circuitRF, so it has a question of its own.
        var remote = _vm.IsEmWorkInFlight ? await _vm.ConfirmDespiteRemoteRunsAsync(this) : null;
        if (remote == false) return false;
        if (remote is null && _vm.IsEmWorkInFlight && !await _vm.ConfirmDespiteEmWork(
                this,
                quitting
                    ? "Quitting circuitRF ENDS it. An EM sweep writes nothing until it finishes, so "
                      + "everything it has solved so far — minutes to hours of full-wave points — is "
                      + "discarded, and no Touchstone is written."
                    : "Closing this window takes the run's progress rows, its Stop and its Cancel with "
                      + "it. The solve itself keeps going until circuitRF exits — and on Windows and "
                      + "Linux, closing the last window IS exiting, which discards everything it has "
                      + "solved so far.",
                quitting ? "Quit anyway" : "Close it anyway"))
            return false;
        _vm.LeaveRemoteRunsGoing();

        if (!_vm.HasAnyDirtyWork())
        {
            _vm.OnCleanExit();
            _closingConfirmed = true;
            return true;
        }

        if (!await _vm.PromptSaveBeforeClose(this, "closing")) { _vm.FollowRemoteRuns(); return false; }

        _vm.OnCleanExit();
        _closingConfirmed = true;
        return true;
    }

    // About menu item click (used for the in-window Help menu on Windows/Linux).
    private async void OnAboutMenuItemClick(object? sender, RoutedEventArgs e)
    {
        await new Dialogs.AboutWindow().ShowDialog(this);
    }

    // ---- NativeMenu "Save All" / "Save" header (macOS native menu bar) ------

    private void EnsureSaveNativeItem()
    {
        if (_saveNativeItem is not null) return;
        if (_vm is null) return;

        var rootMenu = NativeMenu.GetMenu(this);
        if (rootMenu is null) return;

        foreach (var top in rootMenu.Items)
        {
            if (top is not NativeMenuItem fileItem || fileItem.Header != "File") continue;
            if (fileItem.Menu is null) break;
            foreach (var sub in fileItem.Menu.Items)
            {
                // brief-file-menu-restructure.md: matched by Command identity, not Header text — the
                // item's literal XAML header is now "Save" (was "Save All"), which used to be this
                // lookup's own search key and would otherwise never match again.
                if (sub is NativeMenuItem ni && ReferenceEquals(ni.Command, _vm.SaveAllDocumentsCommand))
                {
                    _saveNativeItem = ni;
                    return;
                }
            }
            break;
        }
    }

    private void UpdateNativeSaveHeader()
    {
        EnsureSaveNativeItem();
        if (_saveNativeItem is null || _vm is null) return;
        _saveNativeItem.Header = _vm.SaveMenuHeader;
    }

    // ---- NativeMenu "Hide/Show Dockers" header (macOS native menu bar) ------

    private void EnsureDockersNativeItem()
    {
        if (_dockersNativeItem is not null || _vm is null) return;
        _dockersNativeItem = FindNativeItemByCommand(_vm.HideShowDockersCommand, "View");
    }

    /// <summary>
    /// 3D editor bugs round 5 — the 3D menu has just been shown or hidden: have AppKit draw the bar now. The item's
    /// hidden flag is already set (Avalonia forwards <c>NativeMenuItem.IsVisible</c> to <c>setHidden:</c> synchronously,
    /// read from its exporter), but a change to a top-level item's CONTENTS is drawn at AppKit's leisure — the 3D title
    /// reached the bar about half a second after the menus beside it. Only a different menu OBJECT repaints the bar,
    /// which is what <see cref="MacOsAppMenu.RedrawMenuBar"/> swaps through, in one run-loop pass.
    ///
    /// <para>Only while circuitRF is the frontmost application: in the background the bar is another application's,
    /// and on the way back macOS redraws it itself (<see cref="MenuBarRepairGate"/> records what a swap during a
    /// reactivation costs). The flip comes from the active document changing, not from a reactivation alone.</para>
    ///
    /// <para>And only from the key window: with two workspace windows, the other one's 3D menu is not on the bar.</para>
    /// </summary>
    private void RepaintMenuBarForThreeDMenu()
    {
        if (!MacOsAppMenu.ApplicationIsActive()) return;
        // Only the key window's menu is on the bar, so a flip in any other workspace window has nothing to draw — and a
        // swap still ends whatever menu the user is pulling down in the window that IS key (MenuBarRepairGate).
        if (!IsActive) return;
        Diagnostics.MenuBarProbe.Note("3D menu shown or hidden: repainting the menu bar");
        MacOsAppMenu.RedrawMenuBar();
    }

    private void UpdateNativeDockersHeader()
    {
        EnsureDockersNativeItem();
        if (_dockersNativeItem is null || _vm is null) return;
        _dockersNativeItem.Header = _vm.DockersMenuHeader;
    }

    /// <summary>
    /// Locates a NativeMenuItem by COMMAND IDENTITY inside a named top-level menu. Matching by header
    /// text is what broke the Save lookup once already (this file's own note above) — a header that
    /// changes at runtime, as this one does by design, cannot also be the search key.
    /// </summary>
    private NativeMenuItem? FindNativeItemByCommand(System.Windows.Input.ICommand command, string topLevelHeader)
    {
        if (NativeMenu.GetMenu(this) is not { } rootMenu) return null;

        foreach (var top in rootMenu.Items)
        {
            if (top is not NativeMenuItem topItem || topItem.Header != topLevelHeader) continue;
            if (topItem.Menu is null) return null;
            foreach (var sub in topItem.Menu.Items)
                if (sub is NativeMenuItem ni && ReferenceEquals(ni.Command, command))
                    return ni;
            return null;
        }
        return null;
    }

    // ---- NativeMenu "Open Recent" (macOS native menu bar) -------------------

    // Walks the native menu tree once to locate the XAML-declared "Open Recent" item.
    private void EnsureOpenRecentNativeItem()
    {
        if (_openRecentNativeItem is not null) return;

        var rootMenu = NativeMenu.GetMenu(this);
        if (rootMenu is null) return;

        foreach (var top in rootMenu.Items)
        {
            if (top is not NativeMenuItem fileItem || fileItem.Header != "File") continue;
            if (fileItem.Menu is null) break;
            foreach (var sub in fileItem.Menu.Items)
            {
                if (sub is NativeMenuItem ni && ni.Header == "Open Recent")
                {
                    _openRecentNativeItem = ni;
                    return;
                }
            }
            break;
        }
    }

    /// <summary>
    /// Rebuilds the in-window Window menu just before it opens.
    ///
    /// <para>On-open rather than tracked: entries depend on window lifetime (tear-off, re-dock,
    /// close — all driven by Dock) and on per-keystroke dirty state. Subscribing to all of that would
    /// be substantial bookkeeping to keep correct something only ever read at open time.</para>
    /// </summary>
    private void OnWindowMenuOpened(object? sender, RoutedEventArgs e)
    {
        _vm?.RebuildWindowMenuItems();
        RebuildNativeWindowMenu();
    }

    /// <summary>
    /// Mirrors the Window menu into the macOS menu bar from the SAME
    /// <c>EnumerateWindowEntries()</c> the in-window menu uses — one ordering rule, two surfaces.
    /// <c>NativeMenuItem</c> is an <c>AvaloniaObject</c> with no DataContext, so entries are built
    /// in code and their actions attached directly, exactly as "Open Recent" already does.
    /// </summary>
    // What the native Window menu was last built from. See RebuildNativeWindowMenu.
    private (string Header, Window Target, bool Separator)[]? _nativeWindowMenuBuiltFrom;
    private bool[]? _nativeTileMenuBuiltFrom;

    private void RebuildNativeWindowMenu()
    {
        if (_vm is null) return;
        EnsureWindowNativeItem();
        if (_windowNativeItem?.Menu is not { } target) return;

        // Rebuild only when the ANSWER changed, not every time the question is asked. This runs on
        // every activation, and it clears and refills a live NativeMenu — which on macOS is a native
        // NSMenu the menu bar is displaying, so every call hands Avalonia's exporter a menu to
        // re-export whether or not a single entry differs. Switching to another application and back
        // does not usually open or close a window, so the common case is an identical list, and the
        // common case should cost nothing.
        var entries  = _vm.EnumerateWindowEntries();
        var tiles    = _vm.EnumerateTileEntries();
        var builtFrom = entries.Select(e => (e.Header, e.Target, e.SeparatorBefore)).ToArray();
        var tileState = tiles.Select(t => t.Enabled).ToArray();
        if (_nativeWindowMenuBuiltFrom is { } previous
            && previous.Length == builtFrom.Length
            && previous.SequenceEqual(builtFrom)
            && _nativeTileMenuBuiltFrom is { } previousTiles
            && previousTiles.SequenceEqual(tileState))
            return;

        _nativeWindowMenuBuiltFrom = builtFrom;
        _nativeTileMenuBuiltFrom   = tileState;

        target.Items.Clear();
        foreach (var tile in tiles)
        {
            var item = new NativeMenuItem(tile.Header) { IsEnabled = tile.Enabled };
            if (tile.Gesture is { } g) item.Gesture = Avalonia.Input.KeyGesture.Parse(g.Replace("Ctrl+", "Meta+"));
            var arrangement = tile.Arrangement;
            item.Click += (_, _) => _vm?.TileDocuments(arrangement);
            target.Items.Add(item);
        }
        target.Items.Add(new NativeMenuItemSeparator());

        foreach (var entry in entries)
        {
            if (entry.SeparatorBefore)
                target.Items.Add(new NativeMenuItemSeparator());

            var item = new NativeMenuItem(entry.Header);
            var window = entry.Target;
            item.Click += (_, _) =>
            {
                if (window.PlatformImpl is null) return;
                if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                window.Activate();
            };
            target.Items.Add(item);
        }
    }

    // XAML-declared "Window" native menu item, located once by header walk.
    private NativeMenuItem? _windowNativeItem;

    /// <summary>
    /// Locates the XAML-declared "Window" native item and hooks its just-in-time refresh.
    ///
    /// <para><b>Why NeedsUpdate matters, and why the first attempt was broken on macOS:</b> the
    /// in-window <c>Menu</c> is hidden on macOS (<c>IsVisible="{OnPlatform True, macOS=False}"</c>),
    /// so its <c>SubmenuOpened</c> — which is what drove the rebuild — never fires there at all. The
    /// native menu was therefore built exactly once, in <c>OnOpened</c>, before any workspace or
    /// floating window existed, and then never again: the owner saw a single stale "circuitRF" entry.
    /// <c>NativeMenu.NeedsUpdate</c> is Avalonia's documented hook for "add, remove or modify menu
    /// items before a menu is shown" — the macOS counterpart of SubmenuOpened.</para>
    ///
    /// <para><c>NativeMenuItem</c> is an <c>AvaloniaObject</c>, not a <c>Control</c>, so <c>x:Name</c>
    /// generates no field; the item is found by walking the native menu tree, exactly as
    /// <see cref="EnsureOpenRecentNativeItem"/> does for "Open Recent".</para>
    /// </summary>
    private void EnsureWindowNativeItem()
    {
        if (_windowNativeItem is not null) return;

        var rootMenu = NativeMenu.GetMenu(this);
        if (rootMenu is null) return;

        foreach (var top in rootMenu.Items)
        {
            if (top is NativeMenuItem ni && ni.Header == "Window" && ni.Menu is not null)
            {
                _windowNativeItem = ni;
                // Rebuild the model right before the OS shows the menu. Refreshes the VM collection
                // too, so both surfaces come from the one enumeration.
                ni.Menu.NeedsUpdate += (_, _) => _vm?.RebuildWindowMenuItems();
                break;
            }
        }
    }

    // XAML-declared "Edit" native menu item, located once by header walk.
    private NativeMenuItem? _editNativeItem;

    /// <summary>
    /// Hooks the native Edit menu's just-in-time refresh: Paste Image as … is enabled only when the clipboard holds a
    /// picture (brief-img-6 R-im6-2), asked right before the menu shows. NeedsUpdate is the macOS counterpart of the
    /// in-window menu's SubmenuOpened, which never fires there — the pair <see cref="EnsureWindowNativeItem"/> documents.
    /// </summary>
    private void EnsureEditNativeItem()
    {
        if (_editNativeItem is not null || NativeMenu.GetMenu(this) is not { } rootMenu) return;
        foreach (var top in rootMenu.Items)
            if (top is NativeMenuItem { Header: "Edit", Menu: { } menu } ni)
            {
                _editNativeItem = ni;
                menu.NeedsUpdate += (_, _) => _ = _vm?.RefreshPasteImage();
                break;
            }
    }

    /// <summary>The in-window Edit menu opening: Paste Image as … asks the clipboard (brief-img-6 R-im6-2). Only the
    /// Edit item's own opening — a submenu inside it bubbles the same event.</summary>
    // ---- File ▸ New ▸ New Data Display from Template ----------------------------------

    // The XAML-declared native submenu, found once by header walk (a NativeMenuItem gets no x:Name field).
    private NativeMenu? _templatesNativeMenu;
    private NativeMenu? _insertTemplateNativeMenu;   // File ▸ Insert Data Display Template

    /// <summary>Finds File ▸ New ▸ New Data Display from Template on the native bar and refills it each time New is
    /// about to show — NeedsUpdate, the macOS counterpart of the in-window item's SubmenuOpened — so a template saved
    /// since is listed.</summary>
    private void EnsureDataDisplayTemplatesNativeItem()
    {
        if (_templatesNativeMenu is not null || NativeMenu.GetMenu(this) is not { } rootMenu) return;
        foreach (var top in rootMenu.Items)
        {
            if (top is not NativeMenuItem { Header: "File", Menu: { } file }) continue;
            foreach (var sub in file.Items)
                if (sub is NativeMenuItem { Header: "Insert Data Display Template", Menu: { } insert })
                {
                    _insertTemplateNativeMenu = insert;
                    file.NeedsUpdate += (_, _) => RebuildNativeDataDisplayTemplatesMenu();
                }
            foreach (var sub in file.Items)
            {
                if (sub is not NativeMenuItem { Header: "New", Menu: { } newMenu }) continue;
                foreach (var item in newMenu.Items)
                    if (item is NativeMenuItem { Header: "New Data Display from Template", Menu: { } menu })
                        _templatesNativeMenu = menu;
                if (_templatesNativeMenu is null) return;
                RebuildNativeDataDisplayTemplatesMenu();
                newMenu.NeedsUpdate += (_, _) => RebuildNativeDataDisplayTemplatesMenu();
                return;
            }
        }
    }

    private void RebuildNativeDataDisplayTemplatesMenu()
    {
        if (_vm is not { } vm) return;
        var templates = vm.DataDisplayTemplates;
        void Fill(NativeMenu? menu, System.Windows.Input.ICommand command)
        {
            if (menu is null) return;
            menu.Items.Clear();
            foreach (var t in templates)
                menu.Items.Add(new NativeMenuItem(t.Name) { Command = command, CommandParameter = t.Key });
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(new NativeMenuItem("Browse…") { Command = command, CommandParameter = "browse" });
        }
        Fill(_templatesNativeMenu, vm.NewDataDisplayFromTemplateCommand);
        Fill(_insertTemplateNativeMenu, vm.InsertDataDisplayTemplateCommand);
    }

    /// <summary>The in-window item opening: its rows are re-read, so a template saved since is listed. Only its own
    /// opening — nothing inside it has a submenu, but the guard costs nothing.</summary>
    private void OnDataDisplayTemplatesMenuOpened(object? sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(sender, e.Source)) return;
        _vm?.RebuildDataDisplayTemplateMenuItems();
    }

    // ---- Tools ▸ Plugins (brief-plg-1) -------------------------------------------------

    // The XAML-declared native "Plugins" submenu, found once by header walk (a NativeMenuItem gets no x:Name field).
    private NativeMenu? _pluginsNativeMenu, _toolsNativeMenu;
    private NativeMenuItem? _pluginsNativeItem;
    private readonly List<Control> _toolsPluginRows = [];
    private readonly List<NativeMenuItemBase> _toolsPluginNativeRows = [];

    /// <summary>Finds Tools ▸ Plugins on the native bar and refills it just before Tools is shown — NeedsUpdate is
    /// the macOS counterpart of the in-window menu's SubmenuOpened, which never fires there.</summary>
    private void EnsurePluginsNativeItem()
    {
        if (_pluginsNativeMenu is not null || NativeMenu.GetMenu(this) is not { } rootMenu) return;
        foreach (var top in rootMenu.Items)
            if (top is NativeMenuItem { Header: "Tools", Menu: { } tools })
            {
                foreach (var sub in tools.Items)
                    if (sub is NativeMenuItem { Header: "Plugins", Menu: { } plugins } item) (_pluginsNativeMenu, _pluginsNativeItem, _toolsNativeMenu) = (plugins, item, tools);
                if (_pluginsNativeMenu is null) return;
                RebuildPluginsMenus();
                tools.NeedsUpdate += (_, _) => { RebuildPluginsMenus(); _vm?.RefreshToolsMenu(); };
                return;
            }
    }

    private void OnToolsMenuOpened(object? sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, sender)) return;
        RebuildPluginsMenus();
        _vm?.RefreshToolsMenu();
    }

    /// <summary>Both surfaces from one catalogue read — manifests only, nothing started.</summary>
    private void RebuildPluginsMenus()
    {
        IReadOnlyList<CircuitRF.Design.Plugins.PluginEntry> entries;
        try { entries = CircuitRF.Ui.Plugins.PluginHost.Discover(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { entries = []; }

        void Open(CircuitRF.Design.Plugins.PluginEntry entry) { if (_vm is { } vm) _ = vm.OpenPluginAsync(entry); }
        void Manage() => _vm?.OpenPluginSettings();
        var (inTools, submenu) = CircuitRF.Ui.Plugins.PluginsMenu.Split(entries, CircuitRF.Ui.Plugins.PluginHost.InToolsMenu);
        string empty = entries.Count > 0 ? CircuitRF.Ui.Plugins.PluginsMenu.AllInTools : CircuitRF.Ui.Plugins.PluginsMenu.Empty;
        CircuitRF.Ui.Plugins.PluginsMenu.Fill(PluginsMenuItem, submenu, Open, Manage, empty);
        CircuitRF.Ui.Plugins.PluginsMenu.FillTools((ItemsControl)PluginsMenuItem.Parent!, PluginsMenuItem, inTools, Open, _toolsPluginRows);
        if (_pluginsNativeMenu is not { } native) return;
        CircuitRF.Ui.Plugins.PluginsMenu.Fill(native, submenu, Open, Manage, empty);
        CircuitRF.Ui.Plugins.PluginsMenu.FillTools(_toolsNativeMenu!, _pluginsNativeItem!, inTools, Open, _toolsPluginNativeRows);
    }

    private void OnEditMenuOpened(object? sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(e.Source, sender)) _ = _vm?.RefreshPasteImage();
    }

    private void RebuildNativeRecentMenu()
    {
        EnsureOpenRecentNativeItem();
        if (_openRecentNativeItem?.Menu is not { } menu) return;

        menu.Items.Clear();

        var recents = _vm?.RecentWorkspacesList;
        if (recents is null || recents.Count == 0)
        {
            // Standard macOS pattern: keep parent enabled, show disabled placeholder.
            // Avalonia does not reliably sync IsEnabled=false back to AppKit after a
            // menu has already been shown/enabled, so we avoid that toggle entirely.
            menu.Items.Add(new NativeMenuItem("(No Recent Workspaces)") { IsEnabled = false });
            return;
        }

        foreach (var path in recents)
        {
            var workspaceDir = Path.GetDirectoryName(path);
            var name = workspaceDir is not null ? Path.GetFileName(workspaceDir) : path;
            menu.Items.Add(new NativeMenuItem(name)
            {
                Command          = _vm!.OpenRecentWorkspaceCommand,
                CommandParameter = path,
            });
        }

        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(new NativeMenuItem("Clear Recent")
        {
            Command = _vm!.ClearRecentWorkspacesCommand,
        });
    }
}
