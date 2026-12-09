using System;
using System.IO;
using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Render.DataDisplay;
using CircuitRF.Ui.DataDisplay.Controls;
using CircuitRF.Ui.DataDisplay.ViewModels;
using CircuitRF.Ui.LineSolver;

namespace CircuitRF.Ui.Views.LineSolver;

public partial class LineFieldSolverWindow : Window, ICrfMenuWindow
{
    public string WindowMenuHeader => (DataContext as LineFieldSolverViewModel)?.Title ?? "Line Field Solver";

    private bool _plotsWired;

    public LineFieldSolverWindow()
    {
        InitializeComponent();

        void ApplyTheme()
        {
            if (DataContext is not LineFieldSolverViewModel vm) return;
            var theme = ActualThemeVariant == ThemeVariant.Dark ? RenderTheme.Dark : RenderTheme.Light;
            vm.PlotHost.Theme = theme;
            this.FindControl<PlotControl>("LossPlotControl")?.SetValue(PlotControl.PlotThemeProperty, theme);
            this.FindControl<PlotControl>("ImpedancePlotControl")?.SetValue(PlotControl.PlotThemeProperty, theme);
            this.FindControl<PlotControl>("SParamPlotControl")?.SetValue(PlotControl.PlotThemeProperty, theme);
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

    public static LineFieldSolverWindow ShowStandalone(Technology? technology, Window? owner)
    {
        var vm = new LineFieldSolverViewModel(technology);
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
}
