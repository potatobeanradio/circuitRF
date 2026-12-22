using System;
using System.IO;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Render.DataDisplay;
using CircuitRF.Ui.DataDisplay.Controls;
using CircuitRF.Ui.DataDisplay.ViewModels;
using CircuitRF.Ui.LineSolver;
using CircuitRF.Ui.ViewModels;

namespace CircuitRF.Ui.Views.LineSolver;

public partial class LineFieldSolverWindow : Window, ICrfMenuWindow
{
    public string WindowMenuHeader => (DataContext as LineFieldSolverViewModel)?.Title ?? "Line Field Solver";

    private bool _plotsWired;
    private bool _watchingLineList;
    private DispatcherTimer? _lineListWatch;

    public LineFieldSolverWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnCommitEnter, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnLineListKey, RoutingStrategies.Tunnel);
        LayoutUpdated += (_, _) =>
        {
            if (_watchingLineList) AttachLineItemHandlers();
        };

        void ApplyTheme()
        {
            if (DataContext is not LineFieldSolverViewModel vm) return;
            var theme = ActualThemeVariant == ThemeVariant.Dark ? RenderTheme.Dark : RenderTheme.Light;
            vm.PlotHost.Theme = theme;
            this.FindControl<PlotControl>("LossPlotControl")?.SetValue(PlotControl.PlotThemeProperty, theme);
            this.FindControl<PlotControl>("ImpedancePlotControl")?.SetValue(PlotControl.PlotThemeProperty, theme);
            this.FindControl<PlotControl>("SParamPlotControl")?.SetValue(PlotControl.PlotThemeProperty, theme);
            this.FindControl<PlotControl>("SmithPlotControl")?.SetValue(PlotControl.PlotThemeProperty, theme);
        }

        DataContextChanged += (_, _) => { ApplyTheme(); WirePlots(); };
        ActualThemeVariantChanged += (_, _) => ApplyTheme();
        Closed += (_, _) => (DataContext as LineFieldSolverViewModel)?.Cancel();
    }

    private void WirePlots()
    {
        if (_plotsWired || DataContext is not LineFieldSolverViewModel vm) return;
        _plotsWired = true;
        WireOne("LossPlotControl", vm.LossContainer);
        WireOne("ImpedancePlotControl", vm.ImpedanceContainer);
        WireOne("SParamPlotControl", vm.SParamContainer);
        WireOne("SmithPlotControl", vm.SmithContainer);
    }

    private void WireOne(string controlName, PlotContainerViewModel container)
    {
        if (this.FindControl<PlotControl>(controlName) is not { } plot) return;
        plot.NextMarkerIndexProvider = container.GetNextMarkerIndex;
        plot.FindMarkerInfoBoxVmProvider = container.FindMarkerInfoBoxVm;
        plot.ContainerProvider = () => container;
        plot.SelectedMarkersProvider = container.GetSelectedMarkers;
        plot.StepSelectedMarkersHandler = container.StepSelectedMarkers;
        plot.PlotChanged += container.OnPlotChanged;
        plot.MarkerMoved += (_, _) => container.OnMarkerMoved();
        plot.MarkerAdded += container.OnMarkerAdded;
        container.PlotNeedsRedraw += (_, _) => plot.InvalidateVisual();
    }

    /// <summary>
    /// <paramref name="schematic"/> is where Place component goes, read when the button is pressed.
    /// </summary>
    public static LineFieldSolverWindow ShowStandalone(Technology? technology, Window? owner,
                                                       Func<SchematicViewModel?>? schematic = null)
    {
        var vm = new LineFieldSolverViewModel(technology) { SchematicProvider = schematic };
        var window = new LineFieldSolverWindow { DataContext = vm };
        if (owner is null)
        {
            window.Show();
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            window.Show();
        }
        return window;
    }

    private async void OnExportTouchstone(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not LineFieldSolverViewModel vm || vm.LastResult is not { } res) return;
        bool diff = LineStructureCatalog.Info(res.Kind).IsDifferential;
        string ext = diff ? "s4p" : "s2p";
        string suffix = diff && vm.ShowMixedMode ? "_mixedmode" : "";
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Touchstone S-Parameters",
            SuggestedFileName = $"{res.Kind}{suffix}.{ext}",
            DefaultExtension = ext,
            FileTypeChoices = [new FilePickerFileType($"Touchstone (.{ext})") { Patterns = [$"*.{ext}"] }],
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        LineSolverService.ExportTouchstone(res, path, mixedMode: diff && vm.ShowMixedMode);
        vm.StatusText = $"Exported Touchstone to {Path.GetFileName(path)}";
    }

    private async void OnExportCsv(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not LineFieldSolverViewModel vm || vm.LastResult is not { } res) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export RLGC & Loss Table (CSV)",
            SuggestedFileName = $"{res.Kind}_rlgc.csv",
            DefaultExtension = "csv",
            FileTypeChoices = [new FilePickerFileType("CSV (.csv)") { Patterns = ["*.csv"] }],
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        string csv = LineSolverService.FormatRlgcCsv(res);
        await File.WriteAllTextAsync(path, csv, Encoding.UTF8);
        vm.StatusText = $"Exported RLGC CSV to {Path.GetFileName(path)}";
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    // The combo commits a row when the drop-down closes. Highlighting a row, or
    // arrowing onto it, left the previous cross-section on screen until Solve.
    // The highlighted row is the selection, so the canvas follows it immediately.
    private void OnLineDropDownOpened(object? sender, EventArgs e)
    {
        _watchingLineList = true;
        _lineListWatch ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        _lineListWatch.Tick -= OnLineListWatchTick;
        _lineListWatch.Tick += OnLineListWatchTick;
        _lineListWatch.Start();
        Dispatcher.UIThread.Post(AttachLineItemHandlers, DispatcherPriority.Loaded);
    }

    private void OnLineDropDownClosed(object? sender, EventArgs e)
    {
        _watchingLineList = false;
        _lineListWatch?.Stop();
    }

    private void OnLineListWatchTick(object? sender, EventArgs e) => ApplyHighlightedLine();

    private void OnLineListKey(object? sender, KeyEventArgs e)
    {
        if (!_watchingLineList) return;
        if (e.Key is not (Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown))
            return;
        Dispatcher.UIThread.Post(ApplyHighlightedLine, DispatcherPriority.Input);
    }

    private void AttachLineItemHandlers()
    {
        if (!_watchingLineList) return;
        foreach (var item in LineListItems())
        {
            item.PointerPressed -= OnLineItemPressed;
            item.PointerPressed += OnLineItemPressed;
            item.PointerEntered -= OnLineItemHighlighted;
            item.PointerEntered += OnLineItemHighlighted;
            item.GotFocus -= OnLineItemHighlighted;
            item.GotFocus += OnLineItemHighlighted;
        }
        ApplyHighlightedLine();
    }

    private void OnLineItemPressed(object? sender, PointerPressedEventArgs e) => ApplyLineItem(sender);

    private void OnLineItemHighlighted(object? sender, RoutedEventArgs e) => ApplyLineItem(sender);

    private void ApplyHighlightedLine()
    {
        if (!_watchingLineList) return;
        // The drop-down lives in its own popup root, so the window's visual tree
        // does not contain the rows. The row under the pointer, or the focused
        // row, is the structure the canvas should already be drawing.
        foreach (var item in LineListItems())
        {
            if (!item.IsPointerOver) continue;
            ApplyLineItem(item);
            return;
        }
        if (FocusedLineItem() is { } focused)
        {
            ApplyLineItem(focused);
            return;
        }
        foreach (var item in LineListItems())
        {
            if (!item.IsFocused) continue;
            ApplyLineItem(item);
            return;
        }
    }

    private ComboBoxItem? FocusedLineItem()
    {
        foreach (var item in LineListItems())
        {
            if (item.IsFocused) return item;
        }
        var focus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        var fromWindow = focus as ComboBoxItem ?? (focus as Visual)?.FindAncestorOfType<ComboBoxItem>();
        if (fromWindow?.DataContext is LineStructureInfo) return fromWindow;
        if (LineCombo is null) return null;
        var popupFocus = TopLevel.GetTopLevel(LineCombo)?.FocusManager?.GetFocusedElement();
        var fromCombo = popupFocus as ComboBoxItem ?? (popupFocus as Visual)?.FindAncestorOfType<ComboBoxItem>();
        return fromCombo?.DataContext is LineStructureInfo ? fromCombo : null;
    }

    private void ApplyLineItem(object? sender)
    {
        if (sender is not ComboBoxItem item) return;
        if (item.DataContext is not LineStructureInfo info) return;
        if (DataContext is not LineFieldSolverViewModel vm) return;
        if (vm.SelectedStructure?.Kind == info.Kind) return;
        vm.SelectedStructure = info;
        Dispatcher.UIThread.Post(AttachLineItemHandlers, DispatcherPriority.Loaded);
    }

    private ComboBoxItem[] LineListItems()
    {
        // ComboBox rows are realized on the popup, not under this window. Asking
        // the combo for its containers finds them; walking OverlayLayer does not.
        if (LineCombo is null) return [];
        var items = new System.Collections.Generic.List<ComboBoxItem>();
        for (int i = 0; i < LineCombo.ItemCount; i++)
        {
            if (LineCombo.ContainerFromIndex(i) is ComboBoxItem item
                && item.DataContext is LineStructureInfo)
                items.Add(item);
        }
        return [.. items];
    }

    /// <summary>Enter commits the box the way leaving it does.</summary>
    private void OnGeometryLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: GeometryFieldRow row })
            row.Commit();
    }

    private void OnCommitEnter(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.Source is not TextBox) return;
        TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null);
        e.Handled = true;
    }

    private async void OnSaveSetup(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not LineFieldSolverViewModel vm) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save line setup",
            SuggestedFileName = $"{vm.SelectedStructure.Kind}.json",
            DefaultExtension = "json",
            FileTypeChoices = [new FilePickerFileType("Line setup") { Patterns = ["*.json"] }],
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        LineSolverService.SaveSetup(vm.CaptureSetup(), path);
        vm.StatusText = $"Saved {Path.GetFileName(path)}";
    }

    private async void OnOpenSetup(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not LineFieldSolverViewModel vm) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open line setup",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Line setup") { Patterns = ["*.json"] }],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        try
        {
            vm.ApplySetup(LineSolverService.LoadSetup(path));
            vm.StatusText = $"Opened {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            vm.StatusText = ex.Message;
        }
    }

    private async void OnCopyCsv(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not LineFieldSolverViewModel vm || vm.LastResult is not { } res) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return;
        await clipboard.SetTextAsync(LineSolverService.FormatRlgcCsv(res));
        vm.StatusText = "Copied the RLGC table.";
    }

    private void OnPlaceComponent(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not LineFieldSolverViewModel vm) return;
        if (vm.LastResult is not { } res)
        {
            vm.StatusText = "Solve the line before placing it.";
            return;
        }
        if (vm.SchematicProvider?.Invoke() is not { } schematic)
        {
            vm.StatusText = "There is no schematic to place into. Open a schematic and try again.";
            return;
        }

        int ports = res.Solve.SingleEndedSnp.Ports;
        string ext = ports == 2 ? "s2p" : $"s{ports}p";
        string path = Path.Combine(Path.GetTempPath(), $"circuitRF-{res.Kind}.{ext}");
        LineSolverService.ExportTouchstone(res, path);

        var comp = new EditableComponent { Symbol = SymbolKind.Snp, InstanceName = "SNP1" };
        foreach (var dp in ComponentTypeRegistry.DefaultParameters(SymbolKind.Snp, ports))
            comp.Parameters.Add(new EditableParameter
            {
                Name = dp.Name,
                Expression = dp.Name switch
                {
                    "File" => path,
                    "NumPorts" => ports.ToString(),
                    _ => dp.Expression,
                },
                Unit = dp.Unit,
                ShowOnSchematic = dp.ShowOnSchematic,
                Dimension = dp.Dimension,
            });
        var model = new SchematicEditModel { GridSize = 100.0 };
        model.Components.Add(comp);
        vm.StatusText = schematic.ArmFragmentPlacement(model)
            ? "Click on the schematic to place the S-parameter block."
            : "There is no schematic to place into.";
    }
}
