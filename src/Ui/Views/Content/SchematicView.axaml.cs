using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CircuitRF.Ui.Clipboard;
using CircuitRF.Ui.Commands.Schematic;
using CircuitRF.Ui.Controls;
using CircuitRF.Ui.Layout;
using CircuitRF.Ui.Renderers;
using SkiaSharp;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.ViewModels;
using CircuitRF.Ui.Views.Dialogs;

namespace CircuitRF.Ui.Views.Content;

public partial class SchematicView : UserControl
{
    // Tracks the VM we're currently subscribed to so we can unsubscribe on retarget.
    private SchematicViewModel? _subscribedVm;

    // Tracks the SchematicDocument we're subscribed to for ActiveViewModelChanged.
    private SchematicDocument? _subscribedDoc;

    public SchematicView()
    {
        InitializeComponent();

        DataContextChanged += OnDataContextChanged;

        // Canvas events
        SchematicCanvasCtrl.ComponentDoubleTapped  += OnComponentDoubleTapped;
        SchematicCanvasCtrl.TextLabelDoubleTapped  += OnTextLabelDoubleTapped;
        SchematicCanvasCtrl.WireDoubleTapped       += OnWireDoubleTapped;
        SchematicCanvasCtrl.CanvasTextDoubleTapped += OnCanvasTextDoubleTapped;
        SchematicCanvasCtrl.ViewportChanged        += OnViewportChanged;

        // Wire ContextMenu.Closed in code-behind (AXAML can't bind RoutedEvents on ContextMenu).
        if (InlineEditBox.ContextMenu is { } inlineMenu)
            inlineMenu.Closed += OnInlineEditContextMenuClosed;

        // Forward wheel events from the inline edit box to the canvas so zoom works
        // even when the mouse is over the TextBox.  Tunneling fires before the TextBox's
        // internal ScrollViewer can consume the event.
        InlineEditBox.AddHandler(
            InputElement.PointerWheelChangedEvent,
            OnInlineEditWheel,
            RoutingStrategies.Tunnel);

        // A vendor part's inline edit: ↑/↓ move the search list's highlight with the caret left in the
        // box (tunnel — a single-line TextBox takes Up/Down for its own caret), and a press on a row
        // chooses it before the press can take the box's focus.
        InlineEditBox.AddHandler(InputElement.KeyDownEvent, OnVendorInlineKeyDown, RoutingStrategies.Tunnel);
        InlineEditBox.AddHandler(InputElement.KeyDownEvent, OnCanvasTextInlineKeyDown, RoutingStrategies.Tunnel);
        VendorInlineList.AddHandler(InputElement.PointerPressedEvent, OnVendorInlinePointerPressed,
                                    RoutingStrategies.Tunnel);
        // The highlighted row stays in view — on opening (the placed part, often far down a same-kind
        // list) and after every ↑/↓. Posted: the rows are realized after the selection lands.
        VendorInlineList.SelectionChanged += (_, _) =>
            Dispatcher.UIThread.Post(() =>
            {
                if (VendorInlineList.SelectedItem is { } item) VendorInlineList.ScrollIntoView(item);
            }, DispatcherPriority.Loaded);

        // Focus-independent shortcut handler.  Window.KeyBindings marks Escape handled before
        // visual-tree routing begins, so a plain OnKeyDown override never fires after a toolbar
        // click.  Tunnel + handledEventsToo:true lets us intercept the key regardless.
        this.AddHandler(
            InputElement.KeyDownEvent,
            OnViewKeyDownTunnel,
            RoutingStrategies.Tunnel,
            handledEventsToo: true);

        // Mirrors LayoutEditorView and SymbolEditorView: a click into this canvas is the signal that
        // THIS document is the one being worked on, which is the only signal there is when it was
        // already the active tab of its own pane (a side-by-side document split, 2026-08-29).
        SchematicCanvasCtrl.GotFocus += (_, _) => _subscribedDoc?.NotifyCanvasInteracted();

        // Clipboard shortcuts (async; must be handled here, not in the canvas)
        SchematicCanvasCtrl.ClipboardCopyRequested  += async (_, _) => await OnClipboardCopy();
        SchematicCanvasCtrl.ClipboardCutRequested   += async (_, _) => await OnClipboardCut();
        SchematicCanvasCtrl.ClipboardPasteRequested += async (_, _) => await OnClipboardPaste();
    }

    // ── VM binding ────────────────────────────────────────────────────────────

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        // Unsubscribe from the previous document's events.
        if (_subscribedDoc is not null)
        {
            _subscribedDoc.ActiveViewModelChanged   -= OnActiveViewModelChanged;
            _subscribedDoc.ActivationFocusRequested -= OnActivationFocusRequested;
            _subscribedDoc.ZoomToFitRequested       -= OnZoomToFitRequestedFromMenu;
            _subscribedDoc.ExportPictureRequested   -= OnExportPictureRequested;
            _subscribedDoc.ZoomToWorldRectRequested -= OnZoomToWorldRectRequested;
            _subscribedDoc.PlaceCellInstanceRequested -= OnPlaceCellInstanceRequestedFromMenu;
            _subscribedDoc.PropertyChanged          -= OnDocPropertyChanged;
            _subscribedDoc = null;
        }

        RebindActiveViewModel();

        // Subscribe to the new document's events.
        if (DataContext is SchematicDocument doc)
        {
            _subscribedDoc = doc;
            doc.ActiveViewModelChanged   += OnActiveViewModelChanged;
            doc.ActivationFocusRequested += OnActivationFocusRequested;
            doc.ZoomToFitRequested       += OnZoomToFitRequestedFromMenu;
            doc.ExportPictureRequested   += OnExportPictureRequested;
            doc.ZoomToWorldRectRequested += OnZoomToWorldRectRequested;
            doc.PlaceCellInstanceRequested += OnPlaceCellInstanceRequestedFromMenu;
            doc.PropertyChanged          += OnDocPropertyChanged;
            // If this tab was activated before the view bound (first open), the request is pending.
            if (doc.ConsumeActivationFocus()) FocusCanvasDeferred();
        }
        RefreshExportToLibrary();
    }

    // brief vendorlib-10 R-vl10-1a — the toolbar's Export to Library… follows the document's saved state: a Pin added
    // makes the document dirty and a save makes it clean, and both arrive here as IsDirty.
    private void OnDocPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(SchematicDocument.IsDirty) or nameof(SchematicDocument.Title))
            RefreshExportToLibrary();
    }

    private void RefreshExportToLibrary()
    {
        string? why = _subscribedDoc?.Hierarchy is null ? "Export to Library needs an open workspace."
                    : ViewModels.WorkspaceViewModel.ExportToLibraryBlockedReason(_subscribedDoc);
        ExportToLibraryBtn.IsEnabled = why is null;
        ToolTip.SetTip(ExportToLibraryBtn, why is null
            ? "Export to Library… — package this cell as a self-contained model in a model library"
            : $"Export to Library… — {why}");
    }

    private void OnToolbarExportToLibrary(object? sender, RoutedEventArgs e)
    {
        if (_subscribedDoc is { Hierarchy: { } host } doc) _ = host.ExportToLibraryAsync(doc);
    }

    // View->Zoom to Fit dispatches here from WorkspaceViewModel via SchematicDocument.RequestZoomToFit().
    private void OnZoomToFitRequestedFromMenu() => SchematicCanvasCtrl.ZoomToFit();

    // The Instances panel's double-click dispatches here the same way.
    private void OnZoomToWorldRectRequested(double minX, double minY, double maxX, double maxY)
        => SchematicCanvasCtrl.FrameWorldRect(minX, minY, maxX, maxY);

    // Design ▸ Place Cell Instance… dispatches here the same way.
    private void OnPlaceCellInstanceRequestedFromMenu() => _ = BeginCellPlacementAsync();

    /// <summary>
    /// Shows the cell picker and arms a click-to-place of whatever it returns — the schematic's
    /// counterpart of the layout editor's Instance toolbar button, sharing that button's dialog and
    /// its <b>Reference Cell…</b> loop (the picker CLOSES to run the cross-workspace flow, so two
    /// modals never stack over one owner window; see the dialog's own note).
    ///
    /// <para>The picker lives here in code-behind, not in the view-model, for the same reason every
    /// other dialog in this project does — the UI firewall. What it returns goes to
    /// <c>SchematicViewModel.BeginCellPlacement</c>, and the click that follows takes the ordinary
    /// cell-placement path a Project Tree drag already takes.</para>
    /// </summary>
    private async Task BeginCellPlacementAsync()
    {
        if (_subscribedDoc is not { } doc) return;
        var vm = doc.ActiveViewModel;
        var owner = TopLevel.GetTopLevel(this) as Window;
        if (owner is null) return;

        // The schematic's own folder is the cell's `schematic/` sub-folder; references are made
        // against it, exactly as CommitCellPlacementAsync makes them.
        string baseDir = vm.EditModel.SchematicDirectory ?? vm.WorkspaceRoot ?? "";
        bool canReference = doc.Hierarchy?.CanReferenceExternalCell ?? false;

        while (true)
        {
            var dialog = new InstanceCellPickerDialog(
                vm.WorkspaceRoot, baseDir, vm.CurrentCellDir,
                ViewType.Symbol, canReference);
            var pick = await dialog.ShowDialog<CellPickResult?>(owner);
            if (pick is null) return;

            if (pick.ReferenceRequested)
            {
                if (doc.Hierarchy is not { } host) return;
                string? broughtIn = await host.ReferenceExternalCellAsync();
                if (broughtIn is null) continue;   // cancelled or refused — back to the list
                pick = new CellPickResult(broughtIn, broughtIn);
            }

            if (pick.AbsoluteCellDir.Length == 0) return;
            vm.BeginCellPlacement(pick.AbsoluteCellDir);
            SchematicCanvasCtrl.Focus();
            return;
        }
    }

    // Tab activated → grab keyboard focus so Select All / nudges work without a click.
    private void OnActivationFocusRequested()
    {
        _subscribedDoc?.ConsumeActivationFocus();
        FocusCanvasDeferred();
    }

    private void FocusCanvasDeferred() =>
        Dispatcher.UIThread.Post(() => SchematicCanvasCtrl.Focus(), DispatcherPriority.Background);

    private void OnActiveViewModelChanged(object? sender, EventArgs e)
    {
        RebindActiveViewModel();
        SchematicCanvasCtrl.InvalidateVisual();
        RefreshExportToLibrary();   // pushed in, the export is of the top schematic only
    }

    private void RebindActiveViewModel()
    {
        if (_subscribedVm is not null)
        {
            _subscribedVm.PropertyChanged   -= OnViewModelPropertyChanged;
            _subscribedVm.Selection.Changed -= OnSelectionChanged;
            _subscribedVm.AutoGenSymbolCallback = null;
            _subscribedVm.AskCpwgGap = null;
            _subscribedVm = null;
        }

        var vm = DataContext is SchematicDocument doc ? doc.ActiveViewModel : null;
        SchematicCanvasCtrl.EditContext = vm;

        if (vm is not null)
        {
            _subscribedVm = vm;
            vm.AskCpwgGap = AskCpwgGapAsync;
            vm.PropertyChanged   += OnViewModelPropertyChanged;
            vm.Selection.Changed += OnSelectionChanged;
            vm.AutoGenSymbolCallback = ShowAutoGenPromptAsync;
            UpdateToolButtonStates();
            UpdateDisableButtonStates();
            UpdateSnapModeButton();
        }
    }

    private async Task<bool> ShowAutoGenPromptAsync(string cellName)
    {
        var owner = TopLevel.GetTopLevel(this) as Window;
        if (owner is null) return false;
        var dialog = new SaveChangesDialog(
            $"A symbol for \"{cellName}\" has not been created. Do you want one to be auto-generated?",
            saveLabel:     "Yes",
            dontSaveLabel: null,
            cancelLabel:   "No",
            title:         "Generate Symbol");
        var result = await dialog.ShowDialog<SaveChangesResult>(owner);
        return result == SaveChangesResult.Save;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SchematicViewModel.ActiveTool)
                           or nameof(SchematicViewModel.PlacementSymbol))
            UpdateToolButtonStates();
        if (e.PropertyName == nameof(SchematicViewModel.SnapMode))
            UpdateSnapModeButton();
    }

    private void OnSelectionChanged(object? sender, EventArgs e) => UpdateDisableButtonStates();

    private void UpdateToolButtonStates()
    {
        var vm   = Vm;
        var tool = vm?.ActiveTool ?? SchematicViewModel.Tool.Select;

        SelectToolBtn.Classes.Set("ToolActive", tool == SchematicViewModel.Tool.Select);
        ZoomBoxToolBtn.Classes.Set("ToolActive", tool == SchematicViewModel.Tool.ZoomBox);
        WireToolBtn.Classes.Set("ToolActive", tool == SchematicViewModel.Tool.Wire);
        TextToolBtn.Classes.Set("ToolActive", tool == SchematicViewModel.Tool.Text);
        RectangleToolBtn.Classes.Set("ToolActive", tool == SchematicViewModel.Tool.Rectangle);
        PlaceGroundBtn.Classes.Set("ToolActive",
            tool == SchematicViewModel.Tool.Place && vm?.PlacementSymbol == SymbolKind.Ground);
        PlacePortBtn.Classes.Set("ToolActive",
            tool == SchematicViewModel.Tool.Place && vm?.PlacementSymbol == SymbolKind.Term);
    }

    private void UpdateDisableButtonStates()
    {
        bool hasSelection = Vm?.Selection.Ids.Count > 0;
        RotateCcwBtn.IsEnabled    = hasSelection;
        RotateCwBtn.IsEnabled     = hasSelection;
        MirrorHBtn.IsEnabled      = hasSelection;
        MirrorVBtn.IsEnabled      = hasSelection;
        DeleteBtn.IsEnabled       = hasSelection;
        DisableOpenBtn.IsEnabled  = hasSelection;
        DisableShortBtn.IsEnabled = hasSelection;

        // Push In: enabled when exactly one cell-instance is selected and has a resolvable schematic.
        var doc  = DataContext as SchematicDocument;
        var vm   = Vm;
        EditableComponent? singleComp = null;
        if (vm?.Selection.Ids.Count == 1)
            singleComp = vm.EditModel.FindComponent(vm.Selection.Ids.First());
        string? pushReason = null;
        PushInBtn.IsEnabled = singleComp?.CellRef is not null
                              && (doc?.Hierarchy?.CanPushInto(singleComp, vm?.EditModel, out pushReason) ?? false);
        // brief vendorlib-12 R-vl12-1: on a library part the button says which two commands change it instead.
        ToolTip.SetTip(PushInBtn, singleComp is not null && VendorModelAuthoring.IsModelPart(singleComp)
            ? pushReason : "Push Into Cell  (Ctrl+])");

        // Pop Out: enabled whenever the doc nav stack has depth > 0.
        PopOutBtn.IsEnabled = doc?.CanPopOut ?? false;
    }

    private SchematicViewModel? Vm =>
        (DataContext as SchematicDocument)?.ActiveViewModel;

    // ── Global schematic key handling (focus-independent via tunnel) ──────────────

    // Tunnel handler registered in constructor with handledEventsToo:true.
    // Fires whenever focus is inside this UserControl regardless of which child holds it,
    // and regardless of whether the Window-level Escape KeyBinding already marked the event handled.
    private void OnViewKeyDownTunnel(object? sender, KeyEventArgs e)
    {
        if (!IsKeyboardFocusWithin) return;               // focus not inside this view — skip

        // The inline edit box owns its own typing and Enter. Escape is special: the Window-level
        // Escape KeyBinding (DisarmPlacementCommand) marks the event Handled before the TextBox's
        // bubble KeyDown (OnInlineEditKeyDown) can run, so the box's own Escape branch never fires —
        // leaving the box open and letting the deferred LostFocus commit MOVE a net label. This tunnel
        // handler is registered handledEventsToo:true, so intercept Escape HERE to guarantee a full
        // cancel (the net label must not move) and to close the box. Other keys fall through to the box.
        if (InlineEditBox.IsKeyboardFocusWithin)
        {
            if (e.Key == Key.Escape && Vm is not null)
            {
                Vm.CancelInlineEdit();   // kind → None: any deferred MaybeDismissInlineEdit/Commit is a no-op
                DismissInlineEditBox();  // IsVisible = false → MaybeDismissInlineEdit early-returns
                Vm.SetSelectTool();
                e.Handled = true;
            }
            return;                       // box owns Enter + typing; only Escape needs handling here
        }

        var vm = Vm;
        if (vm is null) return;

        // While a text is being typed, its characters must reach the canvas: no letter is a shortcut.
        // Escape still falls through, and ends the text as it ends any tool.
        if (vm.IsTypingText && e.Key != Key.Escape) return;

        bool ctrl = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        if (ctrl)
        {
            // Push Into Cell: Ctrl/⌘+]
            if (e.Key == Key.OemCloseBrackets)
            {
                var doc  = DataContext as SchematicDocument;
                var comp = vm.Selection.Ids.Count == 1
                    ? vm.EditModel.FindComponent(vm.Selection.Ids.First()) : null;
                string? reason = null;
                if (doc is not null && comp?.CellRef is not null
                    && doc.Hierarchy?.CanPushInto(comp, vm.EditModel, out reason) == true)
                    doc.Hierarchy.PushIntoCell(doc, comp);
                // brief vendorlib-12 R-vl12-1: a library part is not pushed into; the key says why and does nothing else.
                else if (comp is not null && VendorModelAuthoring.IsModelPart(comp) && reason is not null)
                    doc?.Hierarchy?.ShowStatus(reason);
                e.Handled = true;
                return;
            }
            // Pop Out: Ctrl/⌘+[
            if (e.Key == Key.OemOpenBrackets)
            {
                var doc = DataContext as SchematicDocument;
                if (doc?.CanPopOut == true)
                    doc.Hierarchy?.PopOutOf(doc);
                e.Handled = true;
                return;
            }
            return;
        }

        switch (e.Key)
        {
            case Key.Escape:
                if (vm.HasActiveOperation) vm.SetSelectTool();
                else vm.Selection.Clear();
                SchematicCanvasCtrl.InvalidateVisual();
                e.Handled = true;
                break;
            case Key.S:
                vm.SetSelectTool();
                SchematicCanvasCtrl.InvalidateVisual();
                e.Handled = true;
                break;
            case Key.W:
                vm.SetWireTool();
                // W on an already-armed wire tool changes no property, so nothing else would re-send
                // the cross to the OS if it had been lost.
                SchematicCanvasCtrl.ReassertCursor();
                SchematicCanvasCtrl.InvalidateVisual();
                e.Handled = true;
                break;
            case Key.Z:
                vm.SetZoomBoxTool();
                SchematicCanvasCtrl.InvalidateVisual();
                e.Handled = true;
                break;
            case Key.F:
                SchematicCanvasCtrl.ZoomToFit();
                e.Handled = true;
                break;
            // Q — Disable → Open Circuit (same as the toolbar button).
            case Key.Q:
                vm.DisableSelection(DisableState.Open);
                SchematicCanvasCtrl.InvalidateVisual();
                e.Handled = true;
                break;
            // T — Place Term, P — Place Pin (quick placement, like W for Wire).
            case Key.T:
                vm.BeginPlacement(SymbolKind.Term);
                SchematicCanvasCtrl.Focus();
                SchematicCanvasCtrl.ShowPlacementGhostAtPointer();
                e.Handled = true;
                break;
            case Key.P:
                vm.BeginPlacement(SymbolKind.Pin);
                SchematicCanvasCtrl.Focus();
                SchematicCanvasCtrl.ShowPlacementGhostAtPointer();
                e.Handled = true;
                break;
            // Shift+G — cycle the snap mode (rare); plain G — Place Ground (common), below.
            case Key.G when e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                vm.CycleSnapMode();
                UpdateSnapModeButton();
                e.Handled = true;
                break;
            case Key.G:
                vm.BeginPlacement(SymbolKind.Ground);
                SchematicCanvasCtrl.Focus();
                SchematicCanvasCtrl.ShowPlacementGhostAtPointer();
                e.Handled = true;
                break;
        }
    }

    // ── Zoom buttons ──────────────────────────────────────────────────────────

    private void OnZoomToFit(object? sender, RoutedEventArgs e) => SchematicCanvasCtrl.ZoomToFit();
    private void OnZoomOut(object? sender, RoutedEventArgs e)   => SchematicCanvasCtrl.ZoomOut();

    // ── Tool buttons ──────────────────────────────────────────────────────────

    private void OnSelectTool(object? sender, RoutedEventArgs e)
    {
        Vm?.SetSelectTool();
        SchematicCanvasCtrl.Focus();
    }

    private void OnWireTool(object? sender, RoutedEventArgs e)
    {
        Vm?.SetWireTool();
        SchematicCanvasCtrl.Focus();
    }

    private void OnTextTool(object? sender, RoutedEventArgs e)
    {
        Vm?.SetTextTool();
        SchematicCanvasCtrl.Focus();
    }

    private void OnRectangleTool(object? sender, RoutedEventArgs e)
    {
        Vm?.SetRectangleTool();
        SchematicCanvasCtrl.Focus();
    }

    private void OnZoomBoxTool(object? sender, RoutedEventArgs e)
    {
        Vm?.SetZoomBoxTool();
        SchematicCanvasCtrl.Focus();
    }

    private void OnPlaceGround(object? sender, RoutedEventArgs e)
    {
        Vm?.BeginPlacement(SymbolKind.Ground);
        SchematicCanvasCtrl.Focus();
    }

    private void OnPlaceTerm(object? sender, RoutedEventArgs e)
    {
        Vm?.BeginPlacement(SymbolKind.Term);
        SchematicCanvasCtrl.Focus();
    }

    private void OnPlacePin(object? sender, RoutedEventArgs e)
    {
        Vm?.BeginPlacement(SymbolKind.Pin);
        SchematicCanvasCtrl.Focus();
    }

    // ── Transform buttons ─────────────────────────────────────────────────────

    private void OnRotateCcw(object? sender, RoutedEventArgs e)  => Vm?.RotateSelection(clockwise: false);
    private void OnRotateCw(object? sender, RoutedEventArgs e)   => Vm?.RotateSelection(clockwise: true);
    private void OnMirrorH(object? sender, RoutedEventArgs e)    => Vm?.MirrorSelection(horizontal: true);
    private void OnMirrorV(object? sender, RoutedEventArgs e)    => Vm?.MirrorSelection(horizontal: false);
    private void OnDelete(object? sender, RoutedEventArgs e)     => Vm?.DeleteSelection();

    // ── Grid snap tri-state ───────────────────────────────────────────────────

    private void OnCycleSnapMode(object? sender, RoutedEventArgs e)
    {
        Vm?.CycleSnapMode();
        UpdateSnapModeButton();
        SchematicCanvasCtrl.Focus();
    }

    private void UpdateSnapModeButton()
    {
        var mode = Vm?.SnapMode ?? SnapMode.FineGrid;
        SnapModeBtn.Classes.Set("snap-connection", mode == SnapMode.ConnectionGrid);
        SnapModeBtn.Classes.Set("snap-fine",       mode == SnapMode.FineGrid);
        ToolTip.SetTip(SnapModeBtn, Vm?.SnapModeTooltip ?? "Snap: Off  (Shift+G)");
    }

    // ── Hierarchy toolbar ─────────────────────────────────────────────────────

    private void OnToolbarPushIn(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SchematicDocument doc || Vm is null) return;
        var comp = Vm.Selection.Ids.Count == 1
            ? Vm.EditModel.FindComponent(Vm.Selection.Ids.First()) : null;
        if (comp is null) return;
        doc.Hierarchy?.PushIntoCell(doc, comp);
        SchematicCanvasCtrl.InvalidateVisual();
    }

    /// <summary>
    /// Canvas context menu ▸ Pop Out — the same one level of hierarchy the toolbar's Pop Out button
    /// and Ctrl+[ move, through the same <see cref="IHierarchyHost"/> call, so the three surfaces
    /// cannot disagree about what popping out does.
    /// </summary>
    private void OnCtxPopOut(object? sender, RoutedEventArgs e) => OnToolbarPopOut(sender, e);

    private void OnToolbarPopOut(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SchematicDocument doc) return;
        doc.Hierarchy?.PopOutOf(doc);
        SchematicCanvasCtrl.InvalidateVisual();
    }

    // ── Breadcrumb bar ────────────────────────────────────────────────────────

    private void OnPopToTop(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SchematicDocument doc) return;
        doc.Hierarchy?.PopToLevel(doc, 0);
        SchematicCanvasCtrl.InvalidateVisual();
    }

    private void OnBreadcrumbClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SchematicDocument doc || sender is not Button btn) return;
        if (btn.Tag is int frameIndex)
            doc.Hierarchy?.PopToLevel(doc, frameIndex);
        SchematicCanvasCtrl.InvalidateVisual();
    }

    // ── Disable state ─────────────────────────────────────────────────────────

    private void OnDisableOpen(object? sender, RoutedEventArgs e)  => Vm?.DisableSelection(DisableState.Open);
    private void OnDisableShort(object? sender, RoutedEventArgs e) => Vm?.DisableSelection(DisableState.Short);

    // ── Save ──────────────────────────────────────────────────────────────────

    private async void OnSaveCsch(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SchematicDocument doc) return;
        if (doc.Hierarchy is { } host)
            await host.SaveSchematicDocumentAsync(doc);
    }

    // ── Context menu ──────────────────────────────────────────────────────────

    /// <summary>The tunable keys of the parameter value the right-click landed on: one for a plain
    /// number, four parts for a complex value (overview D18), none otherwise.</summary>
    private IReadOnlyList<string> TuneKeysOfContextTarget(EditableComponent? comp)
    {
        if (comp is null || Vm is not { Tuning: { } tuning } vm) return [];
        if (SchematicCanvasCtrl.ContextMenuParamIndex is not { } i || i < 0 || i >= comp.Parameters.Count) return [];
        return tuning.KeysFor(vm.EditModel, comp, comp.Parameters[i]);
    }

    private void OnCtxTune(object? sender, RoutedEventArgs e)
    {
        // A complex value's item is a submenu of its parts; only a plain number's toggles here.
        var id   = SchematicCanvasCtrl.ContextMenuTargetId;
        var comp = id is not null ? Vm?.EditModel.FindComponent(id) : null;
        if (TuneKeysOfContextTarget(comp) is [var key] && Vm?.Tuning is { } tuning && ReferenceEquals(e.Source, CtxTune))
            tuning.SetTuned(key, !tuning.IsTuned(key));
    }

    /// <summary>Tolerance…: adds the value's tolerance (or switches it off) and shows the Yield panel on it.</summary>
    private void OnCtxTolerance(object? sender, RoutedEventArgs e)
    {
        var id   = SchematicCanvasCtrl.ContextMenuTargetId;
        var comp = id is not null ? Vm?.EditModel.FindComponent(id) : null;
        if (TuneKeysOfContextTarget(comp) is [var key] && Vm?.Tolerance is { } tolerance)
        {
            bool on = !tolerance.IsToleranced(key);
            tolerance.SetToleranced(key, on);
            if (on) tolerance.Reveal(key);
        }
    }

    // ── brief-img-6 R-im6-3: a placed picture's Create … from Image rows ────────────────────────────

    private bool IsImageRow(object? entry) =>
        ReferenceEquals(entry, CtxImageSep) || ReferenceEquals(entry, CtxImageSchematic) || ReferenceEquals(entry, CtxImageLayout);

    /// <summary>The rows the bitmap under the right-click offers — none on a bitmap whose picture does not resolve,
    /// or where nothing hosts the dialog.</summary>
    private IReadOnlyList<Recognition.ImageContextRow> ImageRowsAtContextMenu() =>
        ContextMenuBitmap() is { } bitmap && (DataContext as SchematicDocument)?.Hierarchy is Recognition.IImageDialogHost
            ? Recognition.ImageEntryPoints.SchematicBitmapRows((DataContext as SchematicDocument)?.FilePath, bitmap)
            : [];

    private EditableBitmap? ContextMenuBitmap() =>
        SchematicCanvasCtrl.ContextMenuBitmapId is { } id ? Vm?.EditModel.FindCanvasObject(id) as EditableBitmap : null;

    private void ShowImageRows(IReadOnlyList<Recognition.ImageContextRow> rows)
    {
        CtxImageSchematic.IsVisible = rows.Any(r => r.MakeSchematic);
        CtxImageSchematic.IsEnabled = Recognition.ImageEntryPoints.SchematicFromImageOffered;
        CtxImageLayout.IsVisible = rows.Any(r => !r.MakeSchematic);
        CtxImageSep.IsVisible = rows.Count > 0;
        if (rows.FirstOrDefault(r => r.MakeSchematic) is { } s)
            ToolTip.SetTip(CtxImageSchematic, Recognition.ImageEntryPoints.SchematicFromImageOffered ? s.Tip : Recognition.ImageEntryPoints.SchematicNotOfferedTip);
        if (rows.FirstOrDefault(r => !r.MakeSchematic) is { } l) ToolTip.SetTip(CtxImageLayout, l.Tip);
    }

    /// <summary>Canvas menu ▸ Filter Designer…: the Designer on no part, its Place into this schematic.</summary>
    private void OnCtxFilterDesigner(object? sender, RoutedEventArgs e)
        => Views.Filters.FilterDesignerWindow.Show(Vm, null, TopLevel.GetTopLevel(this) as Window);

    private void OnCtxImageSchematic(object? sender, RoutedEventArgs e) => OpenImageDialogOnBitmap(makeSchematic: true);
    private void OnCtxImageLayout(object? sender, RoutedEventArgs e) => OpenImageDialogOnBitmap(makeSchematic: false);

    private void OpenImageDialogOnBitmap(bool makeSchematic)
    {
        if (DataContext is not SchematicDocument { Hierarchy: Recognition.IImageDialogHost host } doc || ContextMenuBitmap() is not { } bitmap)
            return;
        host.ShowImageDialogFor(Recognition.ImageEntryPoints.SourceOf(doc.FilePath, bitmap), makeSchematic,
                                TopLevel.GetTopLevel(this) as Window);
    }

    /// <summary>
    /// <b>Convert Again</b> and <b>Revert to S-Parameters</b> on an instance of a cell a plugin derived from a file (brief S2L-2 R-s2l2-5). Convert Again
    /// opens the plugin that made the cell on the recorded file and options, and what it places goes over the same cell; Revert puts the part back by the
    /// swap run the other way. Each is disabled, with the reason as its tooltip, when it cannot run: an unsaved schematic (both rewrite the file),
    /// a plugin that is not installed, a file that is missing, unreadable or active.
    /// </summary>
    private void AddDerivedRows(EditableComponent comp, SchematicViewModel vm, SchematicDocument doc, CircuitRF.Ui.Plugins.IPluginInstanceHost host)
    {
        if (doc.FilePath is not { } schematic) return;
        string full = System.IO.Path.GetFullPath(schematic);
        string? cellDir = CircuitRF.Design.Workspace.ExternalCellRef.ResolveCellDir(comp.CellRef!, System.IO.Path.GetDirectoryName(full)!, out _, out bool exists);
        if (cellDir is null || !exists || CircuitRF.Design.Cells.DerivedCheck.Recorded(cellDir) is not { } derived) return;

        string? unsaved = doc.IsDirty ? "Save the schematic first: this rewrites it, and the file is read again afterwards." : null;
        var again = new MenuItem { Header = "Convert Again" };
        var entry = CircuitRF.Ui.Plugins.PluginHost.Discover().FirstOrDefault(e => e.Manifest?.Id == derived.Plugin);
        CircuitRF.Design.Plugins.PluginInstanceTarget.Result? target = null;
        string? againWhy = unsaved
            ?? (entry is null ? $"Install the {derived.Plugin} plugin to convert again: it made this cell." : null)
            ?? (entry is not null && CircuitRF.Ui.Plugins.PluginHost.UnavailableReason(entry) is { } u ? $"{entry.DisplayName} {u}." : null);
        if (againWhy is null)
        {
            target = CircuitRF.Design.Plugins.PluginInstanceTarget.ForDerivedCell(vm.EditModel, full, comp.InstanceName, vm.EditModel.HostWorkspaceRoot);
            againWhy = target.Refusal;
        }
        again.IsEnabled = againWhy is null;
        ToolTip.SetShowOnDisabled(again, true);
        ToolTip.SetTip(again, againWhy ?? $"Open {entry!.DisplayName} on {derived.File}, with the options it was given, and place over {System.IO.Path.GetFileName(cellDir)}.");
        if (againWhy is null && target?.Context is { } context)
            again.Click += (_, _) => host.OpenPluginOnInstance(entry!, (System.Text.Json.Nodes.JsonObject)context.DeepClone());

        var revert = new MenuItem { Header = "Revert to S-Parameters" };
        string? revertWhy = unsaved ?? (CircuitRF.Design.Schematic.InstanceSwap.CanRevert(derived) ? null : "The cell does not record the part it replaced.");
        revert.IsEnabled = revertWhy is null;
        ToolTip.SetShowOnDisabled(revert, true);
        ToolTip.SetTip(revert, revertWhy ?? $"Put the S-parameter block on {derived.File} back where this instance is. The cell stays in the workspace.");
        if (revertWhy is null) revert.Click += (_, _) => host.RevertToSParameters(full, comp.InstanceName);

        foreach (Control c in new Control[] { new Separator(), again, revert })
        {
            ComponentContextMenu.Items.Add(c);
            _pluginRows.Add(c);
        }
    }

    /// <summary>The rows a plugin adds to the component menu (brief S2L-1), removed and rebuilt at every opening.</summary>
    private readonly List<Control> _pluginRows = [];

    /// <summary>
    /// After circuitRF's own items, one row per installed plugin that claims this instance's type; or, for a type only a vetted plugin
    /// claims, its offer disabled with how to get it and a last row that opens Settings ▸ Plugins there (R-s2l1-3, R-s2l1-4). The
    /// rows are <see cref="PluginInstanceMenu"/>'s; circuitRF's own refusals of the instance (<see cref="PluginInstanceTarget"/>) disable them.
    /// </summary>
    private void AddPluginRows(EditableComponent? comp)
    {
        if (comp is null || Vm is not { } vm || DataContext is not SchematicDocument { Hierarchy: CircuitRF.Ui.Plugins.IPluginInstanceHost host } doc) return;
        if (comp.CellRef is not null) { AddDerivedRows(comp, vm, doc, host); return; }
        if (CircuitRF.Design.Plugins.PluginInstanceTarget.TypeOf(vm.EditModel, comp.InstanceName) is not { } type) return;

        var entries = CircuitRF.Ui.Plugins.PluginHost.Discover();
        var index = CircuitRF.Ui.Plugins.PluginHost.Index();
        bool claimed = entries.Any(en => en.Manifest?.InstanceContexts.Any(c => c.Claims(type)) == true);
        // The check elaborates the design, so it is made only when an installed plugin could use its answer
        CircuitRF.Design.Plugins.PluginInstanceTarget.Result? target = null;
        string? refusal = null;
        if (claimed)
        {
            if (doc.FilePath is not { } path) refusal = "Save the schematic first: the plugin is given its file.";
            else
            {
                target = CircuitRF.Design.Plugins.PluginInstanceTarget.From(vm.EditModel, System.IO.Path.GetFullPath(path), comp.InstanceName, vm.EditModel.HostWorkspaceRoot);
                refusal = target.Refusal;
            }
        }
        var rows = CircuitRF.Design.Plugins.PluginInstanceMenu.Items(type, entries, index, refusal, CircuitRF.Ui.Plugins.PluginHost.UnavailableReason);
        if (rows.Count == 0) return;

        var context = target?.Context;
        foreach (var control in CircuitRF.Ui.Plugins.PluginInstanceRows.Create(rows,
                     entry => { if (context is not null) host.OpenPluginOnInstance(entry, (System.Text.Json.Nodes.JsonObject)context.DeepClone()); },
                     host.OpenPluginSettingsAt))
        {
            ComponentContextMenu.Items.Add(control);
            _pluginRows.Add(control);
        }
    }

    private void OnContextMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        foreach (var stale in _pluginRows) ComponentContextMenu.Items.Remove(stale);
        _pluginRows.Clear();
        bool hasTarget = !string.IsNullOrEmpty(SchematicCanvasCtrl.ContextMenuTargetId);

        // One ContextMenu instance serves two menus: the COMPONENT menu (a right-click that hit
        // something) and the CANVAS menu (one that did not). Every component item is hidden for the
        // canvas menu by walking the menu itself rather than by a list of names, so an item added
        // later cannot leak onto the canvas menu by being forgotten here; Pop Out and the Filter
        // Designer are the inverse.
        foreach (var entry in ComponentContextMenu.Items)
        {
            if (ReferenceEquals(entry, CtxPopOut) || ReferenceEquals(entry, CtxFilterDesigner) || IsImageRow(entry)
                || ReferenceEquals(entry, CtxExportPicture)) continue;   // on both menus
            if (entry is Control control) control.IsVisible = hasTarget;
        }
        CtxPopOut.IsVisible = CtxFilterDesigner.IsVisible = !hasTarget;
        ShowImageRows(hasTarget ? [] : ImageRowsAtContextMenu());

        if (!hasTarget)
        {
            // Pop Out is the canvas menu's first item. Disabled with its reason at the top level
            // rather than hidden — the row is how the action is discoverable at all.
            bool canPop = (DataContext as SchematicDocument)?.CanPopOut ?? false;
            CtxPopOut.IsEnabled = canPop;
            ToolTip.SetTip(CtxPopOut, canPop
                ? "Pop Out  (Ctrl+[)"
                : "Already at the top level of this schematic.");
            return;
        }

        var id   = SchematicCanvasCtrl.ContextMenuTargetId;
        var comp = id is not null ? Vm?.EditModel.FindComponent(id) : null;

        // Tune: only on a right-click that landed on a parameter value the Tuning panel offers. A
        // complex value offers its four parts as a submenu (overview D18).
        var tuneKeys = TuneKeysOfContextTarget(comp);
        // An SnP block's S-parameter offset is never tuned (brief-sens-2).
        if (comp?.Symbol is SymbolKind.Snp or SymbolKind.EmFieldData)
            tuneKeys = [.. tuneKeys.Where(k => !(CircuitRF.Core.Design.TunableKey.TryParse(k, out var tk) && tk.IsSnpEntryShape))];
        CtxTune.IsVisible = tuneKeys.Count > 0;
        CtxTune.Items.Clear();
        if (tuneKeys is [var tuneKey])
            CtxTune.Header = Vm?.Tuning?.IsTuned(tuneKey) == true ? "Stop Tuning" : "Tune";
        else if (tuneKeys.Count > 1 && Vm?.Tuning is { } tuning)
        {
            CtxTune.Header = "Tune";
            foreach (var key in tuneKeys)
            {
                var item = new MenuItem
                {
                    Header     = CircuitRF.Ui.Tuning.TunePartText.Label(key),
                    ToggleType = MenuItemToggleType.CheckBox,
                    IsChecked  = tuning.IsTuned(key),
                };
                item.Click += (_, _) => tuning.SetTuned(key, !tuning.IsTuned(key));
                CtxTune.Items.Add(item);
            }
        }

        // Tolerance…: a plain number the Tuning catalog offers, in a session with a Yield panel.
        CtxTolerance.IsVisible = tuneKeys.Count == 1 && Vm?.Tolerance is not null;
        if (tuneKeys is [var tolKey] && Vm?.Tolerance is { } tol)
            CtxTolerance.Header = tol.IsToleranced(tolKey) ? "Remove Tolerance" : "Tolerance…";

        // GND is a special symbol — hide the items that have no meaning for it.
        bool isGnd  = comp?.Symbol == SymbolKind.Ground;
        bool isCell = comp?.CellRef is not null;
        CtxEditParameters.IsVisible  = !isGnd;
        CtxSep1.IsVisible            = !isGnd;
        CtxMoveLabels.IsVisible      = !isGnd;
        CtxResetLabels.IsVisible     = !isGnd;
        CtxLabelsSubMenu.IsVisible   = !isGnd;
        CtxSep2.IsVisible            = !isGnd;
        CtxDisableOpen.IsVisible     = !isGnd;
        CtxDisableShort.IsVisible    = !isGnd;

        // Choosing the state the selection is already in re-enables it (DisableSelection's toggle,
        // decided over EVERY selected component), so the row says which of the two it will do.
        var selected = Vm is { } svm
            ? svm.Selection.Ids.Select(svm.EditModel.FindComponent).OfType<EditableComponent>().ToList()
            : [];
        bool AllIn(DisableState st) => selected.Count > 0 && selected.All(c => c.Disable == st);
        CtxDisableOpen.Header  = AllIn(DisableState.Open)  ? "Enable (currently Open)"  : "Disable (Open)";
        CtxDisableShort.Header = AllIn(DisableState.Short) ? "Enable (currently Short)" : "Disable (Short)";

        // Sort Placement belongs to a multi-part selection; its refusal (a wired part) is the tooltip.
        CtxSortPlacement.IsVisible = selected.Count >= 2;
        if (selected.Count >= 2)
        {
            string? refusal = Vm?.SortPlacementRefusal();
            CtxSortPlacement.IsEnabled = refusal is null;
            ToolTip.SetTip(CtxSortPlacement, refusal
                ?? $"Arrange the {selected.Count} selected components in instance-name order, in free space.");
        }

        // brief vendorlib-12: a library part is somebody else's design. Push In is not offered on it at all; its two
        // commands are, each greyed with its reason as the tooltip.
        bool isLibraryPart = comp is not null && VendorModelAuthoring.IsLibraryPart(comp);
        CtxPushIn.IsVisible      = isCell && !isLibraryPart;
        CtxOpenInNewTab.IsVisible = isCell && !isLibraryPart;
        CtxEditVendorModel.IsVisible = isLibraryPart;
        CtxCopyToWorkspace.IsVisible = isLibraryPart;
        if (isLibraryPart)
        {
            string? schDir = Vm?.EditModel.SchematicDirectory, host = Vm?.EditModel.HostWorkspaceRoot;
            string? editWhy = VendorModelAuthoring.EditRefusal(comp!, schDir, host);
            string? copyWhy = VendorModelAuthoring.CopyRefusal(comp!, schDir, host)
                              ?? (DataContext is SchematicDocument { Hierarchy.CanReferenceExternalCell: true } ? null
                                  : "Copy to Workspace needs an open workspace to copy into.");
            CtxEditVendorModel.IsEnabled = editWhy is null;
            CtxCopyToWorkspace.IsEnabled = copyWhy is null;
            ToolTip.SetTip(CtxEditVendorModel, editWhy ?? "Open the model's own schematic. Saving it changes the part for every design that places it.");
            ToolTip.SetTip(CtxCopyToWorkspace, copyWhy ?? "Copy the model into this workspace as an ordinary cell you can edit.");
        }
        CtxShowInArtwork.IsVisible = CircuitRF.Ui.Recognition.ArtworkCrossProbe.Offers(comp);

        CtxLineCalc.IsVisible = comp is not null && LineCalcParts.Has(comp.Symbol);

        // Swap Line Type: on a line, for every selected line when the clicked one is selected.
        var swapTargets = Vm?.LineSwapTargets(id) ?? [];
        CtxSwapLineType.IsVisible = swapTargets.Count > 0;
        CtxSwapLineType.Items.Clear();
        foreach (var kind in swapTargets.Count > 0 ? LineTypeSwap.KindsFor(swapTargets[0].Symbol) : [])
        {
            var item = new MenuItem { Header = LineTypeSwap.MenuName(kind), Tag = kind, IsEnabled = swapTargets.Any(t => t.Symbol != kind) };
            item.Click += OnCtxSwapLineType;
            CtxSwapLineType.Items.Add(item);
        }

        // Re-reference — only for an instance whose cell reference does not resolve, and only for a
        // reference that NAMES A FOLDER: a kit part or a wBond also reads NotFound, and pointing at a
        // cell folder is not the repair for either (CellReferenceRepair.IsRepairable is the one place
        // that list is written down).
        CtxReReference.IsVisible =
            comp?.CellRef is { Length: > 0 } cellRef
            && Schematic.CellReferenceRepair.IsRepairable(cellRef)
            && CellSymbolResolver.Resolve(cellRef, Vm?.EditModel.SchematicDirectory).State
                   == CellSymbolState.NotFound;

        // Flatten to Cell — a Match and nothing else. Shown only for one, and DISABLED with the
        // reason as its tooltip when the design refuses, the schematic is unsaved or there is no
        // workspace to write into: those are states the user has to act on, and a silently missing
        // item reads as a bug.
        CtxPlaceSiteParts.IsVisible = SchematicViewModel.HasSites(comp);
        CtxSynthesizeFilter.IsVisible = Vm?.SynthesizeTarget(id) is not null;
        CtxEditInPCellDesigner.IsVisible = CircuitRF.Ui.PCellDesigner.PCellDesignerViewModel.DesignedCellOf(comp, Vm?.EditModel.SchematicDirectory) is not null;
        CtxParametersToVariables.IsVisible = Vm is { } pv && Commands.Schematic.ParametersToVariables.Offers(
            pv.EditModel, Commands.Schematic.ParametersToVariables.Targets(pv.EditModel, pv.Selection.Ids, id));

        bool isMatch = comp?.Symbol == SymbolKind.Match;
        CtxFlattenMatch.IsVisible = isMatch;
        if (isMatch)
        {
            var availability = Matching.MatchFlattenService.Availability(Vm, comp);
            CtxFlattenMatch.IsEnabled = availability.CanRun;
            ToolTip.SetTip(CtxFlattenMatch, availability.Reason);
        }
        if (isCell && comp is not null && !isLibraryPart)
        {
            var doc      = DataContext as SchematicDocument;
            string? reason = null;
            bool can = doc?.Hierarchy?.CanPushInto(comp, Vm?.EditModel, out reason) ?? false;
            CtxPushIn.IsEnabled       = can;
            CtxOpenInNewTab.IsEnabled = can;
            if (!can && reason is not null)
            {
                ToolTip.SetTip(CtxPushIn,      reason);
                ToolTip.SetTip(CtxOpenInNewTab, reason);
            }
            else
            {
                ToolTip.SetTip(CtxPushIn,      null);
                ToolTip.SetTip(CtxOpenInNewTab, null);
            }
        }

        // Reflect the target component's current label-visibility state via eye icons.
        bool typeLabelVisible    = comp?.ShowTypeLabel    ?? true;
        bool instanceNameVisible = comp?.ShowInstanceName ?? true;
        CtxShowTypeLabel.Icon    = MakeEyeIcon(typeLabelVisible);
        CtxShowInstanceName.Icon = MakeEyeIcon(instanceNameVisible);

        // Hidden rather than greyed on a component with no footprint, for the same reason Pin Names
        // is: it is not an action that exists there — nothing would be drawn either way.
        bool hasFootprint = comp?.Footprint is { Length: > 0 };
        CtxShowFootprintLabel.IsVisible = hasFootprint;
        if (hasFootprint) CtxShowFootprintLabel.Icon = MakeEyeIcon(comp!.ShowFootprintLabel);

        // Pin names — a resolved cell instance only. Hidden rather than greyed for the same reason
        // Re-reference and Flatten are: it is not an action that exists for a resistor, whose pin
        // labels are drawn as part of its artwork.
        string? ctxId = SchematicCanvasCtrl.ContextMenuTargetId;
        bool canPinNames = ctxId is not null && (Vm?.CanTogglePinNames(ctxId) ?? false);
        CtxShowPinNames.IsVisible = canPinNames;
        if (canPinNames)
            CtxShowPinNames.Icon = MakeEyeIcon(Vm!.PinNamesVisible(ctxId!));

        AddPluginRows(comp);
    }

    private static Material.Icons.Avalonia.MaterialIcon MakeEyeIcon(bool visible) =>
        new() { Kind = visible ? Material.Icons.MaterialIconKind.Eye
                               : Material.Icons.MaterialIconKind.EyeOff,
                Width = 14, Height = 14 };

    /// <summary>
    /// Context menu ▸ Edit Parameters — the SAME dialog double-clicking the component body opens
    /// (owner, 2026-08-17: it "opens an inline text editor. It is supposed to open the Component
    /// Parameters dialog box").
    ///
    /// <para>This was a placeholder left from before that dialog existed: it opened the inline label
    /// editor on the component's FIRST parameter, which is neither the dialog nor a choice the user
    /// made — a component with several parameters silently offered exactly one of them, and a component
    /// with none did nothing at all. It now routes through <see cref="OpenParameterEditorFor"/>, so the
    /// two ways of asking for a component's parameters cannot answer differently.</para>
    /// </summary>
    private void OnCtxEditParameters(object? sender, RoutedEventArgs e)
    {
        var id   = SchematicCanvasCtrl.ContextMenuTargetId;
        var comp = id is not null ? Vm?.EditModel.FindComponent(id) : null;
        if (comp is null) return;

        OpenParameterEditorFor(comp);
    }

    /// <summary>Context menu ▸ Place Site Parts — the SAME operation as the Properties readout's button
    /// (<see cref="SchematicViewModel.PlaceSiteParts"/>).</summary>
    private void OnCtxPlaceSiteParts(object? sender, RoutedEventArgs e)
    {
        if (SchematicCanvasCtrl.ContextMenuTargetId is { } id) Vm?.PlaceSiteParts(id);
        SchematicCanvasCtrl.InvalidateVisual();
    }

    /// <summary>
    /// Context menu ▸ Synthesise… — the LC Filter Designer on the clicked Filter, through the same
    /// <c>LcFilterDesignerWindow.Show</c> the Properties panel's Synthesise… calls, so a second
    /// request brings the open window forward rather than opening another (brief FD-P §2).
    /// </summary>
    private void OnCtxSynthesizeFilter(object? sender, RoutedEventArgs e)
    {
        if (Vm is null || Vm.SynthesizeTarget(SchematicCanvasCtrl.ContextMenuTargetId) is not { } comp) return;
        Views.Filters.LcFilterDesignerWindow.Show(Vm, comp, TopLevel.GetTopLevel(this) as Window);
    }

    /// <summary>Context menu ▸ Edit in PCell Designer (brief-pcd-6 R-pcd6-1): the designer on the clicked part's designed
    /// cell, through the workspace, one window per cell folder.</summary>
    private void OnCtxEditInPCellDesigner(object? sender, RoutedEventArgs e)
    {
        var comp = SchematicCanvasCtrl.ContextMenuTargetId is { } id ? Vm?.EditModel.FindComponent(id) : null;
        if (CircuitRF.Ui.PCellDesigner.PCellDesignerViewModel.DesignedCellOf(comp, Vm?.EditModel.SchematicDirectory) is { } cell)
            WorkspaceLocator.For(this)?.OpenPCellDesignerOn(cell);
    }

    /// <summary>Context menu ▸ Parameters to Variables: <see cref="Commands.Schematic.ParametersToVariables"/> on the
    /// selected parts (or the clicked one), one undo step.</summary>
    private void OnCtxParametersToVariables(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var parts = Commands.Schematic.ParametersToVariables.Targets(vm.EditModel, vm.Selection.Ids, SchematicCanvasCtrl.ContextMenuTargetId);
        if (Commands.Schematic.ParametersToVariables.Command(vm.EditModel, parts) is { } cmd) vm.Execute(cmd);
        SchematicCanvasCtrl.InvalidateVisual();
    }

    /// <summary>
    /// Context menu ▸ Flatten to Cell… — the SAME operation the Match Designer's own footer button
    /// runs (match.md §11, brief §4: "both routes go through one command object"). The dialog and
    /// the window ownership are the view's; everything else is
    /// <see cref="Matching.MatchFlattenService"/>'s.
    /// </summary>
    private async void OnCtxFlattenMatch(object? sender, RoutedEventArgs e)
    {
        var id   = SchematicCanvasCtrl.ContextMenuTargetId;
        var comp = id is not null ? Vm?.EditModel.FindComponent(id) : null;
        if (Vm is null || comp is not { Symbol: SymbolKind.Match }) return;

        var availability = Matching.MatchFlattenService.Availability(Vm, comp);
        if (!availability.CanRun || availability.ParentDir is null)
        {
            Vm.MessageSink?.Warning(availability.Reason);
            return;
        }

        var owner = TopLevel.GetTopLevel(this) as Window;
        var dialog = new Dialogs.MatchFlattenDialog(
            comp.InstanceName, availability.DefaultName, availability.ParentDir);
        var choice = owner is null
            ? null
            : await dialog.ShowDialog<Dialogs.MatchFlattenChoice?>(owner);
        if (choice is null) return;

        var result = Matching.MatchFlattenService.Run(
            Vm, comp, choice.ParentDir, choice.CellName, choice.ReplaceInPlace);
        if (result.Ok) Vm.MessageSink?.Success(result.Message);
        else Vm.MessageSink?.Warning(result.Message);

        SchematicCanvasCtrl.InvalidateVisual();
    }

    /// <summary>
    /// Context menu ▸ Re-reference Cell… — the workspace's job, not the canvas's: it writes the
    /// <c>.cws</c>, owns the picker's parent window and refreshes every open document, so the view
    /// only identifies which instance was clicked.
    /// </summary>
    private async void OnCtxReReference(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SchematicDocument doc) return;
        var id   = SchematicCanvasCtrl.ContextMenuTargetId;
        var comp = id is not null ? Vm?.EditModel.FindComponent(id) : null;
        if (comp is null || doc.Hierarchy is null) return;

        await doc.Hierarchy.ReReferenceCellAsync(doc, comp);
        SchematicCanvasCtrl.InvalidateVisual();
    }

    private void OnCtxPushIn(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SchematicDocument doc) return;
        var id   = SchematicCanvasCtrl.ContextMenuTargetId;
        var comp = id is not null ? Vm?.EditModel.FindComponent(id) : null;
        if (comp is null) return;
        doc.Hierarchy?.PushIntoCell(doc, comp);
        SchematicCanvasCtrl.InvalidateVisual();
    }

    /// <summary>brief vendorlib-12 R-vl12-2a: the model folder's schematic as its own document tab — not a push-in.</summary>
    private void OnCtxEditVendorModel(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SchematicDocument doc) return;
        var id   = SchematicCanvasCtrl.ContextMenuTargetId;
        var comp = id is not null ? Vm?.EditModel.FindComponent(id) : null;
        if (comp is null) return;
        doc.Hierarchy?.EditVendorModel(doc, comp);
    }

    /// <summary>brief vendorlib-12 R-vl12-3: the model copied into the workspace as a cell, then the re-point question.</summary>
    private async void OnCtxCopyToWorkspace(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SchematicDocument doc || doc.Hierarchy is null) return;
        var id   = SchematicCanvasCtrl.ContextMenuTargetId;
        var comp = id is not null ? Vm?.EditModel.FindComponent(id) : null;
        if (comp is null) return;
        await doc.Hierarchy.CopyVendorModelToWorkspaceAsync(doc, comp);
        SchematicCanvasCtrl.InvalidateVisual();
    }

    private void OnCtxShowInArtwork(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SchematicDocument doc) return;
        var id   = SchematicCanvasCtrl.ContextMenuTargetId;
        var comp = id is not null ? Vm?.EditModel.FindComponent(id) : null;
        if (comp is null) return;
        doc.Hierarchy?.ShowInArtwork(doc, comp);
    }

    /// <summary>Context menu ▸ Open in Line Calculator….</summary>
    private void OnCtxLineCalc(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SchematicDocument doc && Vm is { } vm && SchematicCanvasCtrl.ContextMenuTargetId is { } id
            && vm.EditModel.FindComponent(id) is { } comp)
            doc.Hierarchy?.OpenInLineCalculator(doc, vm, comp);
    }

    /// <summary>Context menu ▸ Swap Line Type ▸ a type (brief-artsch-11). The swap, its one undo step and its
    /// report are the view model's; a coplanar line with no gap to keep asks for one here.</summary>
    private async void OnCtxSwapLineType(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || sender is not MenuItem { Tag: SymbolKind kind }) return;
        var targets = vm.LineSwapTargets(SchematicCanvasCtrl.ContextMenuTargetId);
        if (targets.Count == 0) return;
        await vm.SwapLineTypeAsync(targets, kind);
        SchematicCanvasCtrl.InvalidateVisual();
    }

    /// <summary>The gap for coplanar lines that have none measured or remembered, metres; null on cancel.</summary>
    private async Task<double?> AskCpwgGapAsync(IReadOnlyList<string> lines)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner || Vm is null) return null;
        var unit = MicrostripSubstrateInjection.LengthUnitFor(SchematicTechnology.Of(Vm.EditModel)) switch
        {
            "mil" => CircuitRF.WBond.WBondUnit.Mil,
            "um" or "µm" => CircuitRF.WBond.WBondUnit.Um,
            _ => CircuitRF.WBond.WBondUnit.Mm,
        };
        string who = lines.Count == 1 ? lines[0] : $"{lines.Count} lines ({string.Join(", ", lines)})";
        long? nm = await Dialogs.WBondValuePromptDialog.PromptLengthAsync(
            owner, "Swap Line Type", $"Gap from the strip to the coplanar ground for {who}:", 250_000, unit);
        return nm is { } v && v > 0 ? v * 1e-9 : null;
    }

    private void OnCtxOpenInNewTab(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SchematicDocument doc) return;
        var id   = SchematicCanvasCtrl.ContextMenuTargetId;
        var comp = id is not null ? Vm?.EditModel.FindComponent(id) : null;
        if (comp is null) return;
        doc.Hierarchy?.OpenCellInNewTab(doc, comp);
    }

    private void OnCtxRotate(object? sender, RoutedEventArgs e) =>
        Vm?.RotateSelection(clockwise: false);

    private void OnCtxSortPlacement(object? sender, RoutedEventArgs e)
    {
        if (Vm?.SortSelectedPlacement() is { } region)
            SchematicCanvasCtrl.RevealWorldRect(region.MinX, region.MinY, region.MaxX, region.MaxY);
    }

    private void OnCtxDisconnect(object? sender, RoutedEventArgs e)
        => Vm?.DisconnectSelection();

    private void OnCtxMoveLabels(object? sender, RoutedEventArgs e)  => Vm?.BeginMoveLabels();
    private void OnCtxResetLabels(object? sender, RoutedEventArgs e) => Vm?.ResetLabelOffsets();

    private void OnCtxShowTypeLabel(object? sender, RoutedEventArgs e)
    {
        var id = SchematicCanvasCtrl.ContextMenuTargetId;
        if (id is not null) Vm?.ToggleLabelVisibility(id, isTypeLabel: true);
    }

    private void OnCtxShowInstanceName(object? sender, RoutedEventArgs e)
    {
        var id = SchematicCanvasCtrl.ContextMenuTargetId;
        if (id is not null) Vm?.ToggleLabelVisibility(id, isTypeLabel: false);
    }

    private void OnCtxShowFootprintLabel(object? sender, RoutedEventArgs e)
    {
        var id = SchematicCanvasCtrl.ContextMenuTargetId;
        if (id is not null) Vm?.ToggleFootprintLabel(id);
    }

    private void OnCtxShowPinNames(object? sender, RoutedEventArgs e)
    {
        var id = SchematicCanvasCtrl.ContextMenuTargetId;
        if (id is not null) Vm?.TogglePinNames(id);
    }

    // ── Clipboard (Ctrl+C / Ctrl+X / Ctrl+V) ─────────────────────────────────

    private async Task OnClipboardCopy()
    {
        if (DataContext is not SchematicDocument doc) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return;
        await CopySelectionToClipboardAsync(doc, clipboard, cut: false);
    }

    private async Task OnClipboardCut()
    {
        if (DataContext is not SchematicDocument doc) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return;
        await CopySelectionToClipboardAsync(doc, clipboard, cut: true);
    }

    private async Task OnClipboardPaste()
    {
        if (DataContext is not SchematicDocument doc) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return;

        // The whole paste — schematic content, or a parts table copied from a spreadsheet or a
        // PDF — lives in the VM, so this path and the Edit-menu path cannot drift apart.
        await doc.ActiveViewModel.ClipboardPasteAsync(clipboard);
    }

    private async Task CopySelectionToClipboardAsync(SchematicDocument doc, IClipboard clipboard, bool cut)
    {
        var vm    = doc.ActiveViewModel;
        var model = vm.EditModel;

        var comps = vm.Selection.GetSelectedComponentIds(model)
            .Select(id => model.FindComponent(id)).OfType<EditableComponent>().ToList();
        var wires = vm.Selection.GetSelectedWireIds(model)
            .Select(id => model.FindWire(id)).OfType<EditableWire>().ToList();
        var objs  = vm.Selection.GetSelectedCanvasObjectIds(model)
            .Select(id => model.FindCanvasObject(id)).OfType<EditableCanvasObject>().ToList();

        // Segments selected via per-segment click: each segment becomes a 2-point wire.
        // Whole-wire copies take precedence — don't duplicate a wire that's already included.
        var wholeWireIds = new HashSet<string>(wires.Select(w => w.Id));
        foreach (var (wireId, segIdx) in vm.Selection.GetSelectedSegments(model))
        {
            if (wholeWireIds.Contains(wireId)) continue;   // whole wire already included
            var srcWire = model.FindWire(wireId);
            if (srcWire is null || segIdx >= srcWire.Points.Count - 1) continue;
            var segWire = new EditableWire();
            segWire.Points.Add(srcWire.Points[segIdx]);
            segWire.Points.Add(srcWire.Points[segIdx + 1]);
            wires.Add(segWire);
        }

        if (comps.Count == 0 && wires.Count == 0 && objs.Count == 0) return;

        var netLabels = vm.CopiedNetLabels(comps, wholeWireIds);
        IntPtr ownerHwnd = TopLevel.GetTopLevel(this)?.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        await SchematicClipboard.CopyAsync(clipboard, comps, wires, objs, model.GridSize,
                                           netLabels, model.SchematicDirectory, ownerHwnd,
                                           SchematicTechnology.Resolve(model).Path);
        if (cut) vm.DeleteSelection();
    }

    private async void OnCtxCopy(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SchematicDocument doc) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return;
        await CopySelectionToClipboardAsync(doc, clipboard, cut: false);
    }

    private void OnCtxExportPicture(object? sender, RoutedEventArgs e) => OnExportPictureRequested();

    /// <summary>File ▸ Export ▸ Picture… and the canvas menu's row: what the canvas shows, drawn as Copy draws a selection.</summary>
    private async void OnExportPictureRequested()
    {
        if (DataContext is SchematicDocument doc && TopLevel.GetTopLevel(this) is Window owner)
            await BuildPictureExport(doc).SaveAsync(owner, doc.ActiveViewModel.MessageSink);
    }

    internal PictureExport BuildPictureExport(SchematicDocument doc)
    {
        var (variant, transparent) = Theming.ClipboardRenderPolicy.Resolve();
        var (panX, panY, zoom) = SchematicCanvasCtrl.CurrentView;
        return PictureExport.OfSchematic(
            doc.FilePath is { Length: > 0 } saved ? Path.GetFileNameWithoutExtension(saved) : "schematic",
            doc.ActiveViewModel.EditModel, panX, panY, zoom, SchematicCanvasCtrl.Bounds.Width, SchematicCanvasCtrl.Bounds.Height,
            SchematicRenderTheme.FromTheme(ThemeService.Active, variant), transparent);
    }

    private void OnCtxDelete(object? sender, RoutedEventArgs e) =>
        Vm?.DeleteSelection();

    // ── Inline text editing (text label double-tap) ───────────────────────────

    // World-space anchor kept while a component label is being edited so the edit box
    // can follow zoom and pan.  Null for wire net-label edits (those use screen-click pos).
    // PrefixWorldUnits = width of the "<Name> = " prefix in world units (measured at the
    //   renderer's reference size 70 so it is zoom-independent); 0 for type/name rows and
    //   for name-mode edits (InlineEditIncludesName), where the box starts at the label's left edge.
    private sealed record ComponentLabelAnchor(
        double CompX, double CompY, int Row, double ODx, double ODy,
        SymbolKind Symbol, int PortCount,
        double PrefixWorldUnits = 0, double? GlyphHalfH = null);
    private ComponentLabelAnchor? _labelAnchor;

    private void OnTextLabelDoubleTapped(object? sender, TextLabelHitArgs e)
    {
        if (Vm is null) return;

        // A SpiceModel's File / Name / Section / PinConfig / Pitch label is a readout of its own
        // dialog panel, so double-clicking it opens THAT (owner, 2026-09-01) rather than an inline
        // box the view model would refuse anyway. Answering the gesture with the control that can
        // actually set the value — the Name combo lists what the file holds — beats a dead
        // double-click, and it is the same dialog the component body and the context menu open.
        if (e.HitResult.Kind == SchematicHitTest.HitKind.ComponentParam
            && Vm.EditModel.FindComponent(e.HitResult.Id) is { Symbol: SymbolKind.SpiceModel } smComp
            && SpiceModelSymbolProvider.IsPanelParameter(
                   smComp.Parameters.ElementAtOrDefault(e.HitResult.SubIndex)?.Name))
        {
            OpenParameterEditorFor(smComp);
            return;
        }

        Vm.BeginInlineEditForHit(e.HitResult, e.ScreenX, e.ScreenY);

        // Build world-space anchor so the box can reposition on zoom/pan.
        var hit      = e.HitResult;
        var editComp = Vm.EditModel.FindComponent(hit.Id);
        if (editComp is not null)
        {
            // Compute the visual row (0=type, 1=name, 2+=displayed params in order).
            // For ComponentParam, hit.SubIndex is the FULL-list parameter index; we must
            // count how many shown params come before it to get the visual row number.
            int row;
            if (hit.Kind == SchematicHitTest.HitKind.ComponentType)
            {
                row = 0;
            }
            else if (hit.Kind == SchematicHitTest.HitKind.ComponentName)
            {
                row = 1;
            }
            else if (hit.Kind == SchematicHitTest.HitKind.ComponentVendorValue)
            {
                row = hit.SubIndex;   // the value row's own row, after the parameter rows
            }
            else // ComponentParam
            {
                int dispIdx = 0;
                for (int pi = 0; pi < editComp.Parameters.Count && pi < hit.SubIndex; pi++)
                {
                    var pp = editComp.Parameters[pi];
                    if (pp.ShowOnSchematic && !string.IsNullOrEmpty(pp.Expression))
                        dispIdx++;
                }
                row = 2 + dispIdx;
            }

            var (oDx, oDy) = editComp.GetLabelOffset(row);

            // Prefix width in WORLD units: measure "<Name> = " at the renderer's reference size (70)
            // so it is zoom-independent (the renderer scales the same text by zoom*70, and
            // multiplying by zoom at reposition time gives the correct screen offset at any zoom).
            // For name-mode edits (InlineEditIncludesName) the box starts at the label's left edge.
            double prefixWorldUnits = 0;
            if (hit.Kind == SchematicHitTest.HitKind.ComponentVendorValue)
            {
                using var mf = new SKFont(SkiaFonts.PlexRegular, 70f);
                prefixWorldUnits = mf.MeasureText("C = ");
            }
            else if (hit.Kind == SchematicHitTest.HitKind.ComponentParam
                && hit.SubIndex < editComp.Parameters.Count
                && !(Vm?.InlineEditIncludesName ?? false))
            {
                var pName = editComp.Parameters[hit.SubIndex].Name;
                if (!string.IsNullOrEmpty(pName))
                {
                    using var mf = new SKFont(SkiaFonts.PlexRegular, 70f);
                    prefixWorldUnits = mf.MeasureText($"{pName} = ");
                }
            }

            // Match the renderer's DrawLabels (glyphHalfH = GlyphBbMaxY - Y). Always the REAL
            // drawn extent, via the one shared definition — never a per-SymbolKind list. The list
            // that used to be here named SnP and the Tuner family and so silently excluded every
            // cell-reference component (an imported kit part), leaving its inline editor over the
            // built-in placeholder's height instead of the resolved cell symbol's.
            double? anchorGlyphHalfH = Vm is null
                ? null
                : Vm.EditModel.EffectiveGlyphBbOf(editComp).MaxY - editComp.Y;
            _labelAnchor = new ComponentLabelAnchor(
                editComp.X, editComp.Y, row, oDx, oDy,
                editComp.Symbol, editComp.PortCount, prefixWorldUnits, anchorGlyphHalfH);
        }
        else
        {
            _labelAnchor = null;
        }

        ShowInlineEditBoxForLabel();
    }

    private void OnViewportChanged(object? sender, EventArgs e)
    {
        if (InlineEditBox.IsVisible && (_labelAnchor is not null || _textAnchor is not null))
            RepositionInlineEditBox();
    }

    // ── Free text double-tap → edit its content in place ──────────────────────

    // A free text being edited: the WORLD left edge and first baseline of its box, and its font size —
    // so the box sits over the text at the text's own size, and follows zoom and pan.
    private sealed record CanvasTextAnchor(double Left, double Baseline, double FontSize);
    private CanvasTextAnchor? _textAnchor;

    private void OnCanvasTextDoubleTapped(object? sender, EditableText txt)
    {
        if (Vm is null) return;
        _labelAnchor = null;
        // The box's top-left, as the symbol editor opens its own inline editor there; the baseline is
        // where ShowInlineEditBox expects it, one ascent below that top.
        var (x0, y0, _, _) = SymbolGeometry.BboxOf(txt.ToPrimitive());
        _textAnchor = new CanvasTextAnchor(x0, y0 + txt.FontSize * SchematicInlineEditBox.AscenderRatio, txt.FontSize);
        var (sx, sy) = SchematicCanvasCtrl.WorldToScreen(_textAnchor.Left, _textAnchor.Baseline);
        Vm.BeginCanvasTextEdit(txt.Id, sx, sy);
        ShowInlineEditBox(sx, sy, Vm.InlineEditValue, txt.FontSize);
    }

    // Screen position of this label row's text anchor (Skia baseline / left edge), derived from the
    // SAME LabelRowGeometry the renderer uses — the single source of truth for the inline box position.
    // For value-only edits the box starts past the "<Name> = " prefix; for name-edits (VAR/SDD) it
    // starts at the label's left edge (InlineEditIncludesName → PrefixWorldUnits already zero).
    private (double X, double Y) ComputeComponentLabelScreen()
    {
        var a = _labelAnchor!;
        var (baseXw, baseYw, _, _) = SchematicComponent.LabelRowGeometry(
            a.CompX, a.CompY, a.Row, a.ODx, a.ODy, a.Symbol, a.PortCount, a.GlyphHalfH);
        double offsetW = (Vm?.InlineEditIncludesName ?? false) ? 0 : a.PrefixWorldUnits;
        return SchematicCanvasCtrl.WorldToScreen(baseXw + offsetW, baseYw);
    }

    private void RepositionInlineEditBox()
    {
        if (_textAnchor is { } ta)
        {
            double fs = Math.Max(SchematicCanvasCtrl.CurrentZoom * ta.FontSize, 9.0);
            InlineEditBox.FontSize = fs;
            var (tx, ty) = SchematicCanvasCtrl.WorldToScreen(ta.Left, ta.Baseline);
            InlineEditBox.Width   = CalcInlineEditWidth(InlineEditBox.Text ?? "", fs);
            _inlineEditAnchorLeft = tx - TextBoxLeftPad;
            InlineEditBox.Margin  = new Thickness(
                _inlineEditAnchorLeft, ty - TextBoxTopPad - fs * SchematicInlineEditBox.AscenderRatio, 0, 0);
            return;
        }
        if (_labelAnchor is null) return;

        double zoom     = SchematicCanvasCtrl.CurrentZoom;
        double fontSize = Math.Max(zoom * 70, 9.0);   // matches renderer; floor for legibility
        InlineEditBox.FontSize = fontSize;

        var (sx, sy) = ComputeComponentLabelScreen();   // sy = Skia baseline in screen px

        InlineEditBox.Width   = CalcInlineEditWidth(InlineEditBox.Text ?? "", fontSize);
        _inlineEditAnchorLeft = sx - TextBoxLeftPad;
        InlineEditBox.Margin  = new Thickness(
            _inlineEditAnchorLeft,
            sy - TextBoxTopPad - fontSize * SchematicInlineEditBox.AscenderRatio,
            0, 0);
    }

    // ── Wire net-label double-tap ─────────────────────────────────────────────

    private void OnWireDoubleTapped(object? sender, WireHitArgs e)
    {
        if (Vm is null) return;
        Vm.BeginWireNodeLabelEdit(e.WireId, e.WorldX, e.WorldY, e.ScreenX, e.ScreenY);
        ShowInlineEditBox(e.ScreenX, e.ScreenY, Vm.InlineEditValue);
    }

    // ── Component body double-tap → param edit ────────────────────────────────

    private void OnComponentDoubleTapped(object? sender, EditableComponent comp)
        => OpenParameterEditorFor(comp);

    /// <summary>
    /// Opens the parameter editor for one component — the single implementation behind BOTH the
    /// component-body double-click and the context menu's Edit Parameters. VAR/MEAS get their own
    /// multi-line editor; Ground gets nothing, which the context menu also enforces by hiding the item.
    /// </summary>
    private void OpenParameterEditorFor(EditableComponent comp)
    {
        if (Vm is null) return;

        // Guard: Ground → do not open (single check, per spec).
        if (comp.Symbol == SymbolKind.Ground) return;

        var owner = TopLevel.GetTopLevel(this) as Window;

        // VAR / MEAS → dedicated multi-line editor (Mode A text paste, Mode B rows).
        if (comp.Symbol is SymbolKind.Var or SymbolKind.Meas)
        {
            var varVm = new VarEditorViewModel();
            varVm.SetTarget(Vm, comp, showClose: true);
            var varDialog = new VarEditorDialog { DataContext = varVm };
            varDialog.Closed += (_, _) => varVm.Dispose();
            varDialog.Show(owner!);
            return;
        }

        // Match -> the Match Designer, NOT the 420 px generic dialog (match.md §9.8). A matching
        // network's parameters are a band, two terminations and a rack of linked sliders; the generic
        // editor can only offer them as text rows, and its ONE interesting parameter (`Design`) is a
        // base64 blob it deliberately hides. One window per instance — MatchDesignerWindow.Show
        // raises an existing one rather than opening a second working copy of the same design.
        if (comp.Symbol == SymbolKind.Match)
        {
            Views.Match.MatchDesignerWindow.Show(Vm, comp, owner);
            return;
        }

        var editorVm = new ParameterEditorViewModel();
        editorVm.SetTargetDirect(Vm, comp, showClose: true);

        var dialog = new ParameterEditorDialog { DataContext = editorVm };
        dialog.Closed += (_, _) => editorVm.Dispose();

        // DIALOG_MODAL_FLAG: false = non-modal (default, lets user see schematic update live).
        //                    true  = modal (one-line flip for owner experiment).
        const bool isModal = false;
        if (isModal && owner is not null)
            _ = dialog.ShowDialog(owner);
        else
            dialog.Show(owner!);  // owner may be null when no window parent (e.g. embedded in non-Window host)
    }

    // ── Shared inline edit box helper ─────────────────────────────────────────

    // The box's padding, its ascender ratio and its width rule all live on the control itself now
    // (SchematicInlineEditBox), because the Match Designer's network pane hosts the SAME editor over
    // its own canvas and the two must place it identically. Height is still left unset so Avalonia
    // auto-sizes to the font's natural line height.
    private const double TextBoxLeftPad = SchematicInlineEditBox.LeftPad;
    private const double TextBoxTopPad  = SchematicInlineEditBox.TopPad;

    // TextBox Margin.Left anchor (= text left edge - TextBoxLeftPad); fixed while user types.
    private double _inlineEditAnchorLeft;

    // Component-label path: position from the world anchor (single source of truth = LabelRowGeometry).
    private void ShowInlineEditBoxForLabel()
    {
        double zoom = SchematicCanvasCtrl.CurrentZoom;
        InlineEditBox.FontSize = Math.Max(zoom * 70, 9.0);
        InlineEditBox.Text     = Vm!.InlineEditValue;

        InlineEditBox.TextChanged -= OnInlineEditTextChanged;
        InlineEditBox.TextChanged += OnInlineEditTextChanged;

        InlineEditBox.IsVisible = true;
        RepositionInlineEditBox();        // position from the world anchor (single source)
        FocusAndSelectInlineEditBox();
    }

    private void FocusAndSelectInlineEditBox()
    {
        Dispatcher.UIThread.Post(() =>
        {
            InlineEditBox.Focus();
            int selLen = Vm?.InlineEditSelLength ?? -1;
            if (selLen < 0) { InlineEditBox.SelectAll(); return; }   // -1 ⇒ select all
            var t     = InlineEditBox.Text ?? "";
            int start = Math.Clamp(Vm?.InlineEditSelStart ?? 0, 0, t.Length);
            int end   = Math.Clamp(start + selLen, start, t.Length);
            InlineEditBox.SelectionStart = start;
            InlineEditBox.SelectionEnd   = end;
        }, DispatcherPriority.Input);
    }

    private void ShowInlineEditBox(double screenX, double screenY, string initialText, double fontWorldSize = 70)
    {
        // screenX = text left edge in screen pixels (from DrawLabels lx).
        // screenY = Skia text baseline in screen pixels (from DrawLabels ly).
        // fontWorldSize = the drawn text's size in world units (70 for every label the renderer draws).
        double zoom     = SchematicCanvasCtrl.CurrentZoom;
        double fontSize = Math.Max(zoom * fontWorldSize, 9.0);   // no upper cap — matches renderer
        InlineEditBox.FontSize = fontSize;
        // Only a text on the canvas holds several lines; every other inline edit is one value.
        InlineEditBox.AcceptsReturn = Vm is { IsCanvasTextInlineEditing: true };

        double width = CalcInlineEditWidth(initialText, fontSize);
        InlineEditBox.Width  = width;
        // Height is not set explicitly — Avalonia auto-sizes to the font's natural line height.

        _inlineEditAnchorLeft = screenX - TextBoxLeftPad;
        double top            = screenY - TextBoxTopPad - fontSize * SchematicInlineEditBox.AscenderRatio;
        InlineEditBox.Margin  = new Thickness(_inlineEditAnchorLeft, top, 0, 0);
        InlineEditBox.Text    = initialText;

        InlineEditBox.TextChanged -= OnInlineEditTextChanged;
        InlineEditBox.TextChanged += OnInlineEditTextChanged;

        InlineEditBox.IsVisible = true;
        FocusAndSelectInlineEditBox();
    }

    private void OnInlineEditTextChanged(object? sender, TextChangedEventArgs e)
    {
        string text  = InlineEditBox.Text ?? "";
        // A vendor part's search filters as it is typed; every other inline edit takes its text at commit.
        if (Vm is { IsVendorInlineEditing: true } vendorVm) vendorVm.InlineEditValue = text;
        double width = CalcInlineEditWidth(text, InlineEditBox.FontSize);
        InlineEditBox.Width  = width;
        // Keep left edge fixed; box grows to the right as user types.
        InlineEditBox.Margin = new Thickness(_inlineEditAnchorLeft, InlineEditBox.Margin.Top, 0, 0);
    }

    // A MEASUREMENT against the label typeface, not an assumed per-character advance — the same
    // correction ReadoutStripView already took for its own strip editor (RESOLVED.md, 2026-08-13).
    private static double CalcInlineEditWidth(string text, double fontSize) =>
        SchematicInlineEditBox.WidthFor(text, fontSize);

    private void OnVendorInlineKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm is not { IsVendorInlineOpen: true } vm || e.Key is not (Key.Down or Key.Up)) return;
        vm.MoveVendorInlineSelection(e.Key == Key.Down ? 1 : -1);
        if (vm.SelectedVendorInlineMatch is { } item) VendorInlineList.ScrollIntoView(item);
        e.Handled = true;
    }

    /// <summary>On a canvas text Enter still commits, as it does on every inline edit, and Shift+Enter starts a new line.
    /// Taken on the way down: a box that accepts returns would otherwise take a plain Enter as a line of its own.</summary>
    private void OnCanvasTextInlineKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm is not { IsCanvasTextInlineEditing: true } || e.Key is not (Key.Return or Key.Enter)) return;
        e.Handled = true;
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift)) { CommitAndDismissInlineEdit(); return; }
        string text = InlineEditBox.Text ?? "";
        int from = Math.Min(InlineEditBox.SelectionStart, InlineEditBox.SelectionEnd);
        int to   = Math.Max(InlineEditBox.SelectionStart, InlineEditBox.SelectionEnd);
        InlineEditBox.Text = text[..from] + "\n" + text[to..];
        InlineEditBox.SelectionStart = InlineEditBox.SelectionEnd = InlineEditBox.CaretIndex = from + 1;
    }

    private void OnVendorInlinePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (Vm is not { } vm || (e.Source as Control)?.DataContext is not VendorPartChoice choice) return;
        vm.SelectedVendorInlineMatch = choice;
        // The typed text is replaced by the part chosen, so the commit takes the row, not the query.
        InlineEditBox.Text = choice.Part;
        CommitAndDismissInlineEdit();
        e.Handled = true;
    }

    private void OnInlineEditWheel(object? sender, PointerWheelEventArgs e)
    {
        // Intercept wheel events on the TextBox (tunneling) and forward them to the canvas
        // so scroll-wheel zoom works even when the mouse is over the inline edit box.
        var canvasPos = InlineEditBox.TranslatePoint(e.GetPosition(InlineEditBox), SchematicCanvasCtrl);
        if (canvasPos is { } p)
            SchematicCanvasCtrl.ZoomAtPoint(p, e.Delta.Y);
        e.Handled = true;
    }

    private void DismissInlineEditBox()
    {
        _labelAnchor = null;
        _textAnchor  = null;
        InlineEditBox.TextChanged -= OnInlineEditTextChanged;
        InlineEditBox.IsVisible    = false;
    }

    // True while the InlineEditBox's ContextMenu is open.  We use this in MaybeDismissInlineEdit
    // to avoid committing the edit the instant the popup steals keyboard focus.
    private bool _inlineEditContextMenuOpen;

    private void OnInlineEditLostFocus(object? sender, RoutedEventArgs e)
    {
        // Defer so the ContextMenu (if just opened) has time to set _inlineEditContextMenuOpen.
        Dispatcher.UIThread.Post(MaybeDismissInlineEdit, DispatcherPriority.Background);
    }

    private void MaybeDismissInlineEdit()
    {
        if (!InlineEditBox.IsVisible) return;
        if (InlineEditBox.IsFocused || InlineEditBox.IsKeyboardFocusWithin) return;
        if (_inlineEditContextMenuOpen) return;  // popup is open; wait for Closed
        CommitAndDismissInlineEdit();
    }

    private void OnInlineEditContextMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _inlineEditContextMenuOpen = true;
        InlineCtxCut.IsEnabled  = !string.IsNullOrEmpty(InlineEditBox.SelectedText);
        InlineCtxCopy.IsEnabled = !string.IsNullOrEmpty(InlineEditBox.SelectedText);
    }

    // Fired when the ContextMenu popup closes (user picked an item, pressed Escape, or clicked
    // outside).  Re-check focus at Background priority; if focus went to the canvas the edit
    // box will be committed and dismissed, otherwise it stays open.
    private void OnInlineEditContextMenuClosed(object? sender, RoutedEventArgs e)
    {
        _inlineEditContextMenuOpen = false;
        Dispatcher.UIThread.Post(MaybeDismissInlineEdit, DispatcherPriority.Background);
    }

    private async void OnInlineCtxCopy(object? sender, RoutedEventArgs e)
    {
        var text = InlineEditBox.SelectedText;
        if (string.IsNullOrEmpty(text)) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard != null) await clipboard.SetTextAsync(text);
    }

    private async void OnInlineCtxCut(object? sender, RoutedEventArgs e)
    {
        var text = InlineEditBox.SelectedText;
        if (string.IsNullOrEmpty(text)) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard != null) await clipboard.SetTextAsync(text);

        var start = Math.Min(InlineEditBox.SelectionStart, InlineEditBox.SelectionEnd);
        var end   = Math.Max(InlineEditBox.SelectionStart, InlineEditBox.SelectionEnd);
        var full  = InlineEditBox.Text ?? "";
        InlineEditBox.Text       = full[..start] + full[end..];
        InlineEditBox.CaretIndex = start;
    }

    private async void OnInlineCtxPaste(object? sender, RoutedEventArgs e)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return;
        var paste = await ClipboardRead.TextAsync(clipboard);
        if (string.IsNullOrEmpty(paste)) return;

        var start = Math.Min(InlineEditBox.SelectionStart, InlineEditBox.SelectionEnd);
        var end   = Math.Max(InlineEditBox.SelectionStart, InlineEditBox.SelectionEnd);
        var full  = InlineEditBox.Text ?? "";
        InlineEditBox.Text       = full[..start] + paste + full[end..];
        InlineEditBox.CaretIndex = start + paste.Length;
    }

    private void OnInlineCtxSelectAll(object? sender, RoutedEventArgs e) =>
        InlineEditBox.SelectAll();

    private void CommitAndDismissInlineEdit()
    {
        // Dismiss first so that the LostFocus this triggers (and any already-queued deferred post)
        // sees IsVisible=false and returns early from MaybeDismissInlineEdit — belt-and-suspenders
        // on top of the VM-level idempotency guard in CommitInlineEdit.
        string text = InlineEditBox.Text ?? "";
        DismissInlineEditBox();
        if (Vm is not null)
        {
            Vm.InlineEditValue = text;
            Vm.CommitInlineEdit();
        }
    }

    private void OnInlineEditKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm is null) return;
        if (e.Key is Key.Return or Key.Enter)
        {
            CommitAndDismissInlineEdit();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Vm.CancelInlineEdit();
            DismissInlineEditBox();
            Vm.SetSelectTool();
            e.Handled = true;
        }
    }

}
