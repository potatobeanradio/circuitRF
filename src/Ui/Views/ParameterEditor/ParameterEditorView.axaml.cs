using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using CircuitRF.Ui.ViewModels;
using CircuitRF.Ui.Views.Dialogs;
using CircuitRF.Ui.Controls;

namespace CircuitRF.Ui.Views.ParameterEditor;

public partial class ParameterEditorView : UserControl
{
    // Suppress SelectionChanged re-entrancy when RefreshFromModel updates StagedUnit bindings.
    private bool _suppressUnitCommit;

    public ParameterEditorView()
    {
        InitializeComponent();
        KeepTypingAcrossRebuild.Attach(this);   // a commit that rebuilds the rows keeps the field being typed in
        DataContextChanged += OnDataContextChanged;

        // The vendor part picker (brief vendorlib-3 R-vl3-1a): keys in the Part field drive the
        // drop-down, a click on a row chooses it.
        VendorPartBox.AddHandler(KeyDownEvent, OnVendorPartBoxKeyDown, RoutingStrategies.Tunnel);
        // Tunnel: the ListBox claims Enter for itself on the way back up.
        VendorPartList.AddHandler(KeyDownEvent, OnVendorPartListKeyDown, RoutingStrategies.Tunnel);
        VendorPartList.AddHandler(PointerReleasedEvent, OnVendorPartListPointerReleased, handledEventsToo: true);
        VerilogASymbolButton.Click += (_, _) => OpenVerilogASymbolMenu();
        SnpSymbolButton.Click += (_, _) => OpenSnpSymbolMenu();
    }

    /// <summary>An SnP's symbol menu (brief vendorlib-11): one row per glyph, its picture and its name.</summary>
    private void OpenSnpSymbolMenu()
    {
        if (DataContext is not ParameterEditorViewModel vm || vm.SnpSymbols.Count == 0) return;
        var menu = new MenuFlyout();
        foreach (var symbol in vm.SnpSymbols)
        {
            var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10 };
            row.Children.Add(new CircuitRF.Ui.Controls.PaletteGlyphControl
            {
                Kind = symbol.Kind, PortCount = symbol.PortCount, Width = 48, Height = 39,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            });
            row.Children.Add(new TextBlock { Text = symbol.Label, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
            menu.Items.Add(new MenuItem { Header = row, Command = vm.ChooseSnpSymbolCommand, CommandParameter = symbol });
        }
        menu.ShowAt(SnpSymbolButton);
    }

    /// <summary>
    /// A Verilog-A model's symbol menu (brief-vendorlib-7 R-vl7-3a), built when it opens: one row per symbol, its glyph
    /// and its name as the row's own header — the Model Composer's Export menu — and Browse… for a <c>.csym</c>.
    /// </summary>
    private void OpenVerilogASymbolMenu()
    {
        if (DataContext is not ParameterEditorViewModel vm || vm.VerilogASymbols.Count == 0) return;
        var menu = new MenuFlyout();
        foreach (var symbol in vm.VerilogASymbols)
        {
            var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10 };
            row.Children.Add(new CircuitRF.Ui.Controls.PaletteGlyphControl
            {
                Kind = Design.Schematic.SymbolKind.VerilogA, SymbolCellDir = symbol.GlyphRef, Width = 48, Height = 39,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            });
            row.Children.Add(new TextBlock { Text = symbol.Label, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
            menu.Items.Add(new MenuItem { Header = row, Command = vm.ChooseVerilogASymbolCommand, CommandParameter = symbol });
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = "Browse…", Command = vm.BrowseVerilogASymbolCommand });
        menu.ShowAt(VerilogASymbolButton);
    }

    /// <summary>Picks a <c>.csym</c> for a Verilog-A model's symbol.</summary>
    private async Task<string?> PickVerilogASymbolFileAsync()
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return null;
        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title          = "Choose Symbol",
            AllowMultiple  = false,
            FileTypeFilter = [new FilePickerFileType("Symbol (*.csym)") { Patterns = ["*.csym", "*.CSYM"] }],
        });
        return files.Count == 1 ? files[0].TryGetLocalPath() : null;
    }

    /// <summary>
    /// The drop-down opening scrolls its highlighted row — the placed part, when the whole file is
    /// listed — into view, and when it was opened by the ▾ button rather than by typing, hands that
    /// row the keyboard so ↑/↓ and Enter work at once.
    /// </summary>
    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ParameterEditorViewModel.IsVendorPartListOpen) || Vm is not { IsVendorPartListOpen: true }) return;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (VendorPartList.SelectedItem is not { } item) return;
            VendorPartList.ScrollIntoView(item);
            if (!VendorPartBox.IsKeyboardFocusWithin) VendorPartList.ContainerFromItem(item)?.Focus();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>
    /// The Part field drives the drop-down without leaving it: ↓/↑ open the list (on the whole file)
    /// and move its highlight while the caret stays in the box, so typing and stepping mix freely;
    /// Enter chooses the highlighted row; Escape puts the placed part back.
    /// </summary>
    private void OnVendorPartBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm is not { IsVendorPart: true } vm) return;
        switch (e.Key)
        {
            case Key.Down or Key.Up:
                if (!vm.IsVendorPartListOpen) vm.ShowAllVendorPartsCommand.Execute(null);
                else if (vm.VendorPartMatches.Count > 0)
                {
                    int at = VendorPartList.SelectedIndex;
                    VendorPartList.SelectedIndex = Math.Clamp(
                        at < 0 ? 0 : at + (e.Key == Key.Down ? 1 : -1), 0, vm.VendorPartMatches.Count - 1);
                }
                if (VendorPartList.SelectedIndex >= 0) VendorPartList.ScrollIntoView(VendorPartList.SelectedIndex);
                e.Handled = true;
                break;
            case Key.Enter when vm.IsVendorPartListOpen && vm.VendorPartMatches.Count > 0:
                vm.ChooseVendorPart(VendorPartList.SelectedItem as VendorPartChoice ?? vm.VendorPartMatches[0]);
                CaretToEnd();
                e.Handled = true;
                break;
            case Key.Escape:
                vm.CancelVendorPartQuery();
                e.Handled = true;
                break;
        }
    }

    private void OnVendorPartListKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm is not { } vm) return;
        if (e.Key == Key.Enter && VendorPartList.SelectedItem is VendorPartChoice choice)
        {
            vm.ChooseVendorPart(choice);
            VendorPartBox.Focus();
            CaretToEnd();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            vm.CancelVendorPartQuery();
            VendorPartBox.Focus();
            e.Handled = true;
        }
    }

    private void OnVendorPartListPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (Vm is not { } vm) return;
        if ((e.Source as Control)?.DataContext is VendorPartChoice choice)
        {
            vm.ChooseVendorPart(choice);
            CaretToEnd();
        }
    }

    /// <summary>After a choice the field reads the chosen part, with nothing of what was typed left selected.</summary>
    private void CaretToEnd()
    {
        VendorPartBox.ClearSelection();
        VendorPartBox.CaretIndex = VendorPartBox.Text?.Length ?? 0;
    }

    private ParameterEditorViewModel? _boundVm;

    private void OnDataContextChanged(object? sender, System.EventArgs e)
    {
        if (_boundVm is not null)
        {
            _boundVm.PropertyChanged -= OnVmPropertyChanged;
            _boundVm.WBondLayoutUpdated -= OnWBondLayoutUpdated;
            _boundVm.OpenMatchDesignerRequested -= OnOpenMatchDesigner;
            _boundVm.OpenFilterDesignerRequested -= OnOpenFilterDesigner;
            _boundVm.OpenLcFilterDesignerRequested -= OnOpenLcFilterDesigner;
            _boundVm.OpenSignalDesignerRequested -= OnOpenSignalDesigner;
            _boundVm.OpenPhasedArrayToolRequested -= OnOpenPhasedArrayTool;
            _boundVm.OpenSnpViewerRequested -= OnOpenSnpViewer;
        }
        _boundVm = DataContext as ParameterEditorViewModel;
        if (_boundVm is not null)
        {
            _boundVm.PropertyChanged += OnVmPropertyChanged;
            _boundVm.WBondLayoutUpdated += OnWBondLayoutUpdated;
            _boundVm.OpenMatchDesignerRequested += OnOpenMatchDesigner;
            _boundVm.OpenFilterDesignerRequested += OnOpenFilterDesigner;
            _boundVm.OpenLcFilterDesignerRequested += OnOpenLcFilterDesigner;
            _boundVm.OpenSignalDesignerRequested += OnOpenSignalDesigner;
            _boundVm.OpenPhasedArrayToolRequested += OnOpenPhasedArrayTool;
            _boundVm.OpenSnpViewerRequested += OnOpenSnpViewer;
        }

        if (DataContext is ParameterEditorViewModel vm)
        {
            vm.PickSnpFileAsync       = PickSnpFileAsync;
            vm.PickEmFieldFileAsync   = PickEmFieldFileAsync;
            vm.ConfirmAdoptAsync      = ConfirmAdoptAsync;
            vm.ShowEmRunSettingsAsync = ShowEmRunSettingsAsync;
            vm.PickSpiceFileAsync     = PickSpiceFileAsync;
            vm.PickFootprintFileAsync = PickFootprintFileAsync;
            vm.PickModelFileAsync     = PickModelFileAsync;
            vm.PickVerilogASymbolFileAsync = PickVerilogASymbolFileAsync;
            vm.PickModelParameterAsync = PickModelParameterAsync;
            vm.PickParameterSetFileAsync = PickParameterSetFileAsync;
            vm.PickSddEquationAsync   = PickSddEquationAsync;
            vm.RevealFileAsync        = RevealFileAsync;
            vm.OpenCvEditorDialogAsync = OpenCvEditorDialogAsync;
            vm.ChangeWorkspaceTechnologyAsync = ChangeWorkspaceTechnologyAsync;
            vm.OpenTechnologyFile             = OpenTechnologyFile;
        }
    }

    /// <summary>
    /// Opens the Match Designer for the selected instance. Only the view knows which window owns this
    /// panel, which is why the view-model raises an event rather than opening one itself.
    /// </summary>
    private void OnOpenMatchDesigner(CircuitRF.Design.Schematic.EditableComponent comp)
    {
        if (Vm?.SchematicVm is not { } schematicVm) return;
        Views.Match.MatchDesignerWindow.Show(schematicVm, comp, TopLevel.GetTopLevel(this) as Window);
    }

    /// <summary>Opens the Filter Designer with the selected filter part's family preselected.</summary>
    private void OnOpenFilterDesigner(CircuitRF.Design.Schematic.EditableComponent comp)
        => Views.Filters.FilterDesignerWindow.Show(Vm?.SchematicVm, comp.Symbol, TopLevel.GetTopLevel(this) as Window);

    private void OnOpenLcFilterDesigner(CircuitRF.Design.Schematic.EditableComponent comp)
    {
        if (Vm?.SchematicVm is not { } schematicVm) return;
        Views.Filters.LcFilterDesignerWindow.Show(schematicVm, comp, TopLevel.GetTopLevel(this) as Window);
    }

    /// <summary>Opens the Signal Designer for the selected MOD_Source.</summary>
    private void OnOpenSignalDesigner(CircuitRF.Design.Schematic.EditableComponent comp)
    {
        if (Vm?.SchematicVm is not { } schematicVm) return;
        Views.Signals.SignalDesignerWindow.Show(schematicVm, comp, TopLevel.GetTopLevel(this) as Window);
    }

    /// <summary>Opens the Phased Array tool on the selected Phased Antenna Array — the window already open on it, when there is one.</summary>
    private void OnOpenPhasedArrayTool(CircuitRF.Design.Schematic.EditableComponent comp)
    {
        if (Vm?.SchematicVm is not { PreparePhasedArrayCircuit: { } prepare } schematicVm) return;
        // The tool closes with the window that owns it, so a Component Parameters dialog hands it the window IT belongs to:
        // closing the dialog must not close the tool it opened.
        var top = TopLevel.GetTopLevel(this) as Window;
        var owner = top is Views.Dialogs.ParameterEditorDialog { Owner: Window behind } ? behind : top;
        Views.PhasedArray.PhasedArrayWindow.ShowFor(schematicVm, comp, prepare, owner);
    }

    /// <summary>Opens the S-Parameter Viewer on the selected SnP component's Touchstone file.</summary>
    private void OnOpenSnpViewer(string path, Func<string, string?> setComponentFile)
        => Views.SParameters.SParameterViewerWindow.ShowForFile(path, TopLevel.GetTopLevel(this) as Window, setComponentFile);

    private async Task OpenCvEditorDialogAsync()
    {
        var vm = Vm;
        if (vm?.SchematicVm is null || vm.Target is null) return;

        var cvVm = new NonlinearCvEditorViewModel();
        cvVm.SetTarget(vm.SchematicVm, vm.Target);

        var owner = TopLevel.GetTopLevel(this) as Window;
        var dialog = new NonlinearCvEditorDialog { DataContext = cvVm };
        dialog.Closed += (_, _) => cvVm.Dispose();
        dialog.Show(owner!);
        await Task.CompletedTask;
    }

    /// <summary>brief-cosim-pattern-2 R-cp2-1 — a result record, or an older result's Touchstone, which the view model offers to adopt.</summary>
    private async Task<string?> PickEmFieldFileAsync()
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return null;
        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title         = "Open EM Result Record",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("EM result record (*.cemr)") { Patterns = ["*.cemr"] },
                new FilePickerFileType("Older EM result (*.sNp)")
                {
                    Patterns = CircuitRF.Ui.Controls.TouchstonePatterns.Snp,
                },
            ],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private Task<bool> ConfirmAdoptAsync(string snpName, string recordName)
        => Views.Dialogs.TextConfirmDialog.AskAsync(TopLevel.GetTopLevel(this) as Window, "Older EM Result",
            $"Write a result record for {snpName}?",
            $"{snpName} is from a run older than result records. {recordName} would be written beside it from what the result's files hold. " +
            "Its data files are not touched, and its settings read \"not recorded\".", "Write Record");

    private Task ShowEmRunSettingsAsync(string? recordPath)
    {
        var dialog = Views.Dialogs.EmRunSettingsDialog.Build(recordPath);
        return TopLevel.GetTopLevel(this) is Window owner ? dialog.ShowDialog(owner) : Task.CompletedTask;
    }

    private async Task<string?> PickSnpFileAsync()
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return null;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title         = "Open Touchstone File",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Touchstone (*.sNp, *.snp)")
                {
                    Patterns = CircuitRF.Ui.Controls.TouchstonePatterns.Snp,
                },
                FilePickerFileTypes.All,
            ],
        });

        return files.Count == 1 ? files[0].TryGetLocalPath() : null;
    }

    /// <summary>
    /// Picks the <c>.clay</c> the footprint combobox's <b>Custom…</b> row points at
    /// (brief-footprint-2 R-fp2-4a).
    ///
    /// <para>Custom means "point at one", never "draw one here" — the series is not a footprint
    /// editor, and a land pattern is a <c>.clay</c> the layout editor already edits.</para>
    /// </summary>
    private void OnFootprintPadsLostFocus(object? sender, RoutedEventArgs e)
        => (DataContext as ParameterEditorViewModel)?.CommitFootprintPads(FootprintPadsBox.Text);

    private void OnFootprintPadsKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        (DataContext as ParameterEditorViewModel)?.CommitFootprintPads(FootprintPadsBox.Text);
        e.Handled = true;
    }

    private async Task<string?> PickFootprintFileAsync()
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return null;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title         = "Choose a Land Pattern",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Layout view (*.clay)") { Patterns = ["*.clay", "*.CLAY"] },
                FilePickerFileTypes.All,
            ],
        });

        return files.Count == 1 ? files[0].TryGetLocalPath() : null;
    }

    /// <summary>
    /// Picks the SPICE file a <c>SpiceModel</c> component runs.
    ///
    /// <para>The filter is wide on purpose, and wider than the project tree's own "Copy to Workspace
    /// as Cell…" menu item offers. That item appears on a bookmarked file with nothing having read
    /// it, so its extension list is the whole of what decides; here the user has already said what
    /// the file is by choosing it, and a vendor writes a model deck into whatever extension it
    /// pleases — <c>.lib</c> and <c>.txt</c> included.</para>
    /// </summary>
    private async Task<string?> PickSpiceFileAsync()
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return null;

        var patterns = new List<string>();
        foreach (var ext in CircuitRF.Design.Schematic.SpiceModelPeek.FileExtensions)
        {
            patterns.Add("*" + ext);
            patterns.Add("*" + ext.ToUpperInvariant());
        }

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title         = "Open SPICE Model or Subcircuit",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("SPICE model or subcircuit") { Patterns = [.. patterns] },
                FilePickerFileTypes.All,
            ],
        });

        return files.Count == 1 ? files[0].TryGetLocalPath() : null;
    }

    /// <summary>
    /// Picks a model library for a file-valued parameter (today: a kit part's ModelLibrary override).
    ///
    /// <para>The filter names all three platforms' shared-library extensions rather than only this
    /// machine's. A worker's library is a property of the KIT, not of the host running the editor —
    /// a design authored on a Mac may name the Linux build the worker will actually load.</para>
    /// </summary>
    private async Task<string?> PickModelFileAsync()
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return null;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title         = "Choose Model File",
            AllowMultiple = false,
            FileTypeFilter =
            [
                // BOTH forms in the DEFAULT filter, because a picker opens on its first entry and
                // this parameter accepts either. Splitting them left source-only below the fold: a
                // user who had just downloaded a model family opened the picker onto their own `.va`
                // and saw it greyed out, which reads as "circuitRF cannot take this file" rather
                // than "switch the dropdown". Both are first-class inputs — a compiled artefact is
                // loaded as-is, and source is compiled once and cached on its own content — so
                // neither belongs behind the other.
                new FilePickerFileType("Verilog-A model (*.va, *.vams, *.osdi)")
                {
                    Patterns = ["*.va", "*.vams", "*.osdi", "*.VA", "*.VAMS", "*.OSDI"],
                },
                // The two narrowing entries, for a folder holding both forms of the same model.
                new FilePickerFileType("Compiled Verilog-A model (*.osdi)")
                {
                    Patterns = ["*.osdi", "*.OSDI"],
                },
                new FilePickerFileType("Verilog-A source (*.va, *.vams)")
                {
                    Patterns = ["*.va", "*.vams", "*.VA", "*.VAMS"],
                },
                new FilePickerFileType("Model library (*.so, *.dll, *.dylib)")
                {
                    Patterns = ["*.so", "*.dll", "*.dylib", "*.SO", "*.DLL", "*.DYLIB"],
                },
                FilePickerFileTypes.All,
            ],
        });

        return files.Count == 1 ? files[0].TryGetLocalPath() : null;
    }

    /// <summary>
    /// The microstrip Technology picker's write path. Only the VIEW can reach the workspace, and it
    /// resolves it from the SCHEMATIC's own ancestor <c>.cws</c> rather than from whichever window is
    /// in front: this panel is routinely hosted in a non-modal dialog, which is not a WorkspaceWindow,
    /// so <c>WorkspaceLocator</c>'s window walk would fall through to "any workspace" — and with two
    /// open that is the wrong project (MW1 R-mw1-14's own failure mode).
    /// </summary>
    private async Task<bool> ChangeWorkspaceTechnologyAsync(string techPath)
    {
        var workspace = WorkspaceForSchematic() ?? Views.WorkspaceLocator.For(this);
        if (workspace is null) return false;
        return await workspace.ChangeWorkspaceDefaultTechnologyAsync(techPath);
    }

    /// <summary>Edit… — opens the selected <c>.ctech</c> as a document, exactly as double-clicking it
    /// in the Project Tree does. Same workspace resolution as the picker's write path.</summary>
    private void OpenTechnologyFile(string techPath)
        => (WorkspaceForSchematic() ?? Views.WorkspaceLocator.For(this))?.OpenTechnologyDocument(techPath);

    private ViewModels.WorkspaceViewModel? WorkspaceForSchematic()
    {
        var dir = Vm?.SchematicVm?.EditModel.SchematicDirectory;
        var cws = CircuitRF.Design.Workspace.WorkspaceRootFinder.FindAncestorCws(dir);
        if (cws is null) return null;

        return Views.WorkspaceLocator.AllWindows()
            .Select(w => w.DataContext as ViewModels.WorkspaceViewModel)
            .FirstOrDefault(vm => vm?.CurrentWorkspacePath is { } p
                               && string.Equals(Path.GetFullPath(p), Path.GetFullPath(cws),
                                                StringComparison.OrdinalIgnoreCase));
    }

    private Task RevealFileAsync(string path)
    {
        try
        {
            CircuitRF.Ui.FileReveal.Reveal(path);
        }
        catch (Exception)
        {
            // A missing file or file manager shouldn't crash the app.
        }
        return Task.CompletedTask;
    }

    private ParameterEditorViewModel? Vm => DataContext as ParameterEditorViewModel;

    // ── Instance name ─────────────────────────────────────────────────────────

    private void OnInstanceNameLostFocus(object? sender, RoutedEventArgs e) => Vm?.CommitInstanceName();

    private void OnInstanceNameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Return or Key.Enter)
        {
            Vm?.CommitInstanceName();
            e.Handled = true;
        }
    }

    // ── Parameter name TextBox (editable for extensible types; read-only otherwise) ──

    private void OnParamNameLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox tb && tb.DataContext is ParameterRowViewModel row)
            row.CommitName();
    }

    private void OnParamNameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Return or Key.Enter)
        {
            if (sender is TextBox tb && tb.DataContext is ParameterRowViewModel row)
            {
                row.CommitName();
                e.Handled = true;
            }
        }
    }

    // ── Parameter expression TextBox ──────────────────────────────────────────

    /// <summary>brief-sdl-10 D7 — Make These the Cell's Own Values: the listing of every other placement, then, confirmed,
    /// the cell written and this instance cleared (one undo step here).</summary>
    private async void OnMakeCellOwnValuesClick(object? sender, RoutedEventArgs e)
    {
        if (Vm?.PlanCellOwnValues() is not { } plan) return;
        var owner = TopLevel.GetTopLevel(this) as Window;
        if (plan.Refusal is { } why)
        {
            await TextConfirmDialog.AskAsync(owner, "Make These the Cell's Own Values", "Nothing was changed", why, null);
            return;
        }
        if (!await TextConfirmDialog.AskAsync(owner, "Make These the Cell's Own Values",
                $"Make {plan.Instance}'s values {plan.CellName}'s own?", plan.Summary(), "Make Them the Cell's Own"))
            return;
        string status = Vm.ApplyCellOwnValues(plan);
        await TextConfirmDialog.AskAsync(owner, "Make These the Cell's Own Values", "Done", status, null);
    }

    private void OnParamExprLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox tb && tb.DataContext is ParameterRowViewModel row)
        {
            row.CommitExpression();
            Vm?.TriggerResort();
        }
    }

    private void OnParamExprKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Return or Key.Enter)
        {
            if (sender is TextBox tb && tb.DataContext is ParameterRowViewModel row)
            {
                row.CommitExpression();
                Vm?.TriggerResort();
                e.Handled = true;
            }
        }
    }

    // ── Unit ComboBox ─────────────────────────────────────────────────────────

    private void OnUnitSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressUnitCommit) return;
        if (sender is ComboBox cb && cb.DataContext is ParameterRowViewModel row
            && cb.SelectedItem is string unit)
        {
            _suppressUnitCommit = true;
            row.CommitUnit(unit);
            _suppressUnitCommit = false;
        }
    }

    // ── Footer ────────────────────────────────────────────────────────────────

    private void OnHelpClick(object? sender, RoutedEventArgs e)
    {
        // A vendor library part's Help is its LIBRARY's: the documents it came with (brief vendorlib-3).
        if (DataContext is ParameterEditorViewModel { ShowVendorPartPanel: true } vendor && sender is Control anchor)
            CircuitRF.Ui.Schematic.VendorLibraryHelp.Open(anchor, vendor.VendorHelpRoot);
        // Open the Reference Guide section for this component (offline, bundled docs).
        else if (DataContext is ParameterEditorViewModel { Target: { } target })
            DocLauncher.OpenComponent(target.Symbol);
        else
            DocLauncher.Open("reference/components.html");
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        // Walk up to the hosting Window and close it (dialog host only; ignored when embedded).
        if (TopLevel.GetTopLevel(this) is Window win)
            win.Close();
    }

    /// <summary>
    /// The wBond panel's Update Layout button closes the dialog once the command has run — the owner
    /// asked for the layout to be left focused, and a parameter dialog still floating over it is exactly
    /// what would not be.
    ///
    /// <para>Driven by the view model's own <c>WBondLayoutUpdated</c> event rather than by a second
    /// <c>Click</c> handler on the same button: Avalonia raises <c>Click</c> BEFORE it executes
    /// <c>Command</c>, so closing from there would tear the DataContext down first and the update would
    /// never run.</para>
    ///
    /// <para>Gated on the host being a <see cref="ParameterEditorDialog"/> specifically, because this
    /// same control is also the DOCKED Properties inspector — which must not disappear — and Harmonica's
    /// own C(V) host, which is not this dialog either.</para>
    /// </summary>
    private void OnWBondLayoutUpdated()
    {
        if (TopLevel.GetTopLevel(this) is ParameterEditorDialog dialog) dialog.Close();
    }

    private async void OnParamBrowseClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Avalonia.Controls.Control { DataContext: ViewModels.ParameterRowViewModel row })
            await row.BrowseForFileAsync();
    }

    /// <summary>Shows the model's own declared parameters and returns the chosen one, or null.</summary>
    private async Task<CircuitRF.Design.Schematic.VerilogAParameterInfo?> PickModelParameterAsync(
        string modelName,
        IReadOnlyList<CircuitRF.Design.Schematic.VerilogAParameterInfo> declared,
        IReadOnlyCollection<string> alreadyPresent)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return null;
        var dlg = new ModelParameterPickerDialog(modelName, declared, alreadyPresent);
        return await dlg.ShowDialog<CircuitRF.Design.Schematic.VerilogAParameterInfo?>(owner);
    }

    /// <summary>
    /// Picks a fitted parameter set to load onto a compiled model.
    ///
    /// <para>The filter names the extensions these sets actually arrive under — a model family ships
    /// its fitted parameters as an includable Verilog-A fragment, so <c>.va</c>/<c>.vams</c> and a
    /// plain <c>.txt</c>/<c>.inc</c> are all in use for the same content. Everything is offered as
    /// well, because the extension is convention rather than format.</para>
    /// </summary>
    private async Task<string?> PickParameterSetFileAsync()
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return null;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title         = "Load Model Parameters",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Verilog-A parameter set")
                {
                    Patterns = ["*.va", "*.vams", "*.inc", "*.txt",
                                "*.VA", "*.VAMS", "*.INC", "*.TXT"],
                },
                FilePickerFileTypes.All,
            ],
        });

        return files.Count == 1 ? files[0].TryGetLocalPath() : null;
    }

    /// <summary>Shows the slots this SDD can still use and returns the chosen one, or null.</summary>
    private async Task<CircuitRF.Ui.Schematic.SddEquationSlot?> PickSddEquationAsync(
        string instanceName,
        int portCount,
        IReadOnlyList<CircuitRF.Ui.Schematic.SddEquationSlot> slots,
        IReadOnlyList<string> notes)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return null;
        var dlg = new SddEquationPickerDialog(instanceName, portCount, slots, notes);
        return await dlg.ShowDialog<CircuitRF.Ui.Schematic.SddEquationSlot?>(owner);
    }

    private void OnParamRemoveClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Avalonia.Controls.Control { DataContext: ViewModels.ParameterRowViewModel row })
            row.RemoveSelf();
    }

    /// <summary>A complex value's tune button: one checkable item per part (overview D18).</summary>
    private void OnTunePartsClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is not Avalonia.Controls.Control { DataContext: ViewModels.ParameterRowViewModel row } button) return;
        var flyout = new MenuFlyout();
        foreach (var key in row.TuneKeys)
        {
            var item = new MenuItem
            {
                Header     = CircuitRF.Ui.Tuning.TunePartText.Label(key),
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked  = row.IsPartTuned(key),
            };
            item.Click += (_, _) => row.ToggleTunePart(key);
            flyout.Items.Add(item);
        }
        flyout.ShowAt(button);
    }

    // ── wBond array names ─────────────────────────────────────────────────────
    //
    // Committed on Enter or lost focus — the staged-text idiom every other name field in this
    // application uses. Never per keystroke: an array name must be non-blank and unique (it is a pin
    // name), and a half-typed one is routinely neither, so a per-character commit would be refused
    // and snap the box back mid-word.

    private void OnWBondArrayNameCommit(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Avalonia.Controls.Control { DataContext: ViewModels.WBondArrayEditRow row })
            row.Commit();
    }

    private void OnWBondArrayNameKeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key is not (Avalonia.Input.Key.Enter or Avalonia.Input.Key.Return)) return;
        if (sender is not Avalonia.Controls.Control { DataContext: ViewModels.WBondArrayEditRow row }) return;

        row.Commit();
        e.Handled = true;
    }

    // ── §5.5.1/WB44: the per-array controlling parameters ─────────────────────
    //
    // Committed on Enter or lost focus, exactly as the array-name box above and for the same reason:
    // a half-typed expression is routinely unparseable, and committing per keystroke would fight the
    // user for the box — here it would also re-run elaboration on every character.

    private void OnWBondControlLoopHeightCommit(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Avalonia.Controls.Control { DataContext: ViewModels.WBondControlRow row })
            row.CommitLoopHeight();
    }

    private void OnWBondControlLoopHeightKeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key is not (Avalonia.Input.Key.Enter or Avalonia.Input.Key.Return)) return;
        if (sender is not Avalonia.Controls.Control { DataContext: ViewModels.WBondControlRow row }) return;

        row.CommitLoopHeight();
        e.Handled = true;
    }

    private void OnWBondControlDiameterCommit(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Avalonia.Controls.Control { DataContext: ViewModels.WBondControlRow row })
            row.CommitDiameter();
    }

    private void OnWBondControlDiameterKeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key is not (Avalonia.Input.Key.Enter or Avalonia.Input.Key.Return)) return;
        if (sender is not Avalonia.Controls.Control { DataContext: ViewModels.WBondControlRow row }) return;

        row.CommitDiameter();
        e.Handled = true;
    }

    private void OnMlinZ0Commit(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is ViewModels.ParameterEditorViewModel vm) vm.CommitMlinZ0Command.Execute(null);
    }

    private void OnMlinZ0KeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key is not (Avalonia.Input.Key.Enter or Avalonia.Input.Key.Return)) return;
        if (DataContext is not ViewModels.ParameterEditorViewModel vm) return;

        vm.CommitMlinZ0Command.Execute(null);
        e.Handled = true;
    }
}
