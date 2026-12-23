using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using CircuitRF.Design.Layout;
using CircuitRF.Render.DataDisplay;
using CircuitRF.Ui.Capture;
using CircuitRF.Ui.DataDisplay;
using CircuitRF.Ui.Diagnostics;
using CircuitRF.Ui.LineCalc;
using CircuitRF.Ui.ViewModels;
using CircuitRF.Ui.Views.Match;

namespace CircuitRF.Ui.Views.LineCalc;

/// <summary>Tools ▸ Line Calculator. Unowned, like the Match Designer, so it can sit behind the workspace.</summary>
public partial class LineCalcWindow : Window, ICrfMenuWindow
{
    private bool _plotWired;

    public LineCalcWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => { ApplyTheme(); WirePlot(); };
        ActualThemeVariantChanged += (_, _) => ApplyTheme();
        Closed += (_, _) => Shown?.Cancel();
    }

    private LineCalcViewModel? Shown => DataContext as LineCalcViewModel;

    public string WindowMenuHeader => LineCalcViewModel.ToolName;

    /// <param name="technology">The board and the length unit to open on, or null.</param>
    /// <param name="length">The unit lengths open in without one; null for the window's own.</param>
    /// <param name="frequency">The unit the frequency opens in; null for the window's own.</param>
    /// <param name="schematic">Where Place in Schematic goes, asked when it is pressed.</param>
    public static LineCalcWindow ShowStandalone(Window? owner, Technology? technology = null, LayoutUnit? length = null, string? frequency = null,
        Func<SchematicViewModel?>? schematic = null)
    {
        var window = new LineCalcWindow
        {
            DataContext = new LineCalcViewModel(technology, length, frequency) { SchematicTarget = schematic },
            WindowStartupLocation = WindowStartupLocation.Manual,
        };
        if (owner is not null)
            window.Position = MatchWindowPlacement.Cascade(owner.Position, owner.RenderScaling, owner.Screens?.ScreenFromWindow(owner)?.WorkingArea);
        window.Show();
        return window;
    }

    private void ApplyTheme()
    {
        if (Shown is not { } vm) return;
        vm.PlotHost.Theme = PlotView.PlotTheme = ActualThemeVariant == ThemeVariant.Dark ? RenderTheme.Dark : RenderTheme.Light;
    }

    private void WirePlot()
    {
        if (_plotWired || Shown is not { } vm) return;
        _plotWired = true;
        var container = vm.PlotContainer;
        PlotView.NextMarkerIndexProvider = container.GetNextMarkerIndex;
        PlotView.FindMarkerInfoBoxVmProvider = container.FindMarkerInfoBoxVm;
        PlotView.ContainerProvider = () => container;
        PlotView.SelectedMarkersProvider = container.GetSelectedMarkers;
        PlotView.StepSelectedMarkersHandler = container.StepSelectedMarkers;
        PlotView.PlotChanged += container.OnPlotChanged;
        PlotView.MarkerMoved += (_, _) => container.OnMarkerMoved();
        PlotView.MarkerAdded += container.OnMarkerAdded;
        PlotView.CopyPictureHandler = () => Copy(PlotPicture());
        PlotView.ExportPictureHandler = () => Export(PlotPicture(), vm.Curve.ToLowerInvariant());
        container.PlotNeedsRedraw += (_, _) => PlotView.InvalidateVisual();
    }

    /// <summary>The plot as it is on screen, cropped to it.</summary>
    internal CopiedPicture? PlotPicture()
    {
        if (Shown is not { } vm) return null;
        var picture = PlotExporter.Compose([vm.PlotContainer]);
        var theme = vm.PlotHost.Theme;
        return new((canvas, _) => PlotExporter.Draw(canvas, picture, theme), picture.Page.Width, picture.Page.Height);
    }

    /// <summary>The cross-section or its field; a part without one, as it is drawn on screen.</summary>
    internal CopiedPicture? DrawingPicture()
    {
        if (Shown is { HasSection: true }) return SectionView.Picture();
        return new((canvas, _) =>
        {
            using var recorded = UiArtworkGenerator.Record(PartView);
            canvas.DrawPicture(recorded);
        }, (float)PartView.Bounds.Width, (float)PartView.Bounds.Height);
    }

    private async void OnCopyDrawing(object? sender, RoutedEventArgs e) => await Copy(DrawingPicture());
    private async void OnExportDrawing(object? sender, RoutedEventArgs e) => await Export(DrawingPicture(), Shown?.ShowField == true ? "field" : "line");

    private async Task Copy(CopiedPicture? picture)
    {
        if (picture is not null) Shown?.Say(await PictureCopy.CopyAsync(this, picture));
    }

    private async Task Export(CopiedPicture? picture, string what)
    {
        if (picture is null || Shown is not { } vm) return;
        if (await PictureCopy.ExportAsync(this, picture, $"{vm.Element.Part} {what}") is { Length: > 0 } said) vm.Say(said);
    }

    private void OnExportTouchstone(object? sender, RoutedEventArgs e) => Export(touchstone: true);
    private void OnExportCsv(object? sender, RoutedEventArgs e) => Export(touchstone: false);

    private async void Export(bool touchstone)
    {
        if (Shown is not { } vm) return;
        string extension = touchstone ? $"s{vm.PortCount}p" : "csv", kind = touchstone ? "Touchstone" : "CSV";
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = touchstone ? "Export S-parameters" : "Export RLGC",
            SuggestedFileName = vm.Element.Part.ToString(),
            DefaultExtension = extension,
            FileTypeChoices = [new FilePickerFileType($"{kind} (.{extension})") { Patterns = [$"*.{extension}"] }],
        });
        if (file?.TryGetLocalPath() is not { } path || await vm.Export(touchstone) is not { } text) return;
        try
        {
            await File.WriteAllTextAsync(path, text);
            vm.Say($"Wrote {Path.GetFileName(path)}.");
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { vm.Say(x.Message); }
    }
}
