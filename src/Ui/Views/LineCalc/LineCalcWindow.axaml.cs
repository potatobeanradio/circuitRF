using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using CircuitRF.Design.Layout;
using CircuitRF.Render.DataDisplay;
using CircuitRF.Ui.Capture;
using CircuitRF.Ui.DataDisplay;
using CircuitRF.Ui.Diagnostics;
using CircuitRF.Ui.LineCalc;
using CircuitRF.Ui.Theming;
using CircuitRF.Ui.ViewModels;
using CircuitRF.Ui.Views.Dialogs;
using CircuitRF.Ui.Views.Match;

namespace CircuitRF.Ui.Views.LineCalc;

/// <summary>Tools ▸ Line Calculator. Unowned, like the Match Designer, so it can sit behind the workspace.</summary>
public partial class LineCalcWindow : Window, ICrfMenuWindow
{
    private bool _plotWired;
    private Window? _opener;

    public LineCalcWindow()
    {
        InitializeComponent();
        // A box is read when it is left, or on Enter: a solve for every key typed would be behind the typing
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Source is not TextBox box || e.Key != Key.Enter) return;
            BindingOperations.GetBindingExpressionBase(box, TextBox.TextProperty)?.UpdateSource();
            box.SelectAll();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        // Bubbling, after a list has closed on it or a drag was put back
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || Shown is not { Editing: true } vm) return;
            vm.Editing = false;
            e.Handled = true;
        };
        DataContextChanged += (_, _) => { ApplyTheme(); WirePlot(); Drawn(); };
        SectionView.SizeChanged += (_, _) => Drawn();
        void Drawn() => Shown?.DrawnAt(SectionView.Bounds.Width, SectionView.Bounds.Height);
        CircuitRF.Ui.Theming.ThemeChrome.Follow(this, ApplyTheme);
        Closed += (_, _) => { Shown?.Cancel(); Shown?.Leave(); };
    }

    /// <summary>The open workspace, whose technologies Import offers first; asked when its menu opens.</summary>
    public Func<string?>? WorkspaceRoot { get; init; }

    // Filled before it opens: items added while it opens are not laid out
    private void OnImport(object? sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        string? root = WorkspaceRoot?.Invoke();
        foreach (var choice in WorkspaceTechnologyChoices.Enumerate(root, root is null ? null : Path.Combine(root, "tech")))
        {
            var row = new MenuItem { Header = new TextBlock { Text = choice.Label } };   // a name is not an access key
            ToolTip.SetTip(row, choice.AbsolutePath);
            row.Click += (_, _) => Import(choice.AbsolutePath);
            menu.Items.Add(row);
        }
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        var shipped = new MenuItem { Header = "Built in" };
        foreach (var entry in ShippedTechnologies.All)
        {
            var row = new MenuItem { Header = new TextBlock { Text = entry.Id } };
            row.Click += (_, _) => Shown?.Import(ShippedTechnologies.Load(entry));
            shipped.Items.Add(row);
        }
        menu.Items.Add(shipped);
        var browse = new MenuItem { Header = "Browse…" };
        browse.Click += async (_, _) => await Browse();
        menu.Items.Add(browse);
        menu.ShowAt(ImportButton);
    }

    private async Task Browse()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import a Technology",
            SuggestedStartLocation = await StorageProvider.TryGetReachableFolderAsync(WorkspaceRoot?.Invoke()),
            FileTypeFilter = [new FilePickerFileType("circuitRF Technology") { Patterns = ["*.ctech"] }],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) Import(path);
        ComeBack();
    }

    private void Import(string path)
    {
        try { Shown?.Import(TechPersistence.LoadFromFile(path)); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException or FormatException or NotSupportedException)
        {
            Shown?.Say($"{Path.GetFileName(path)}: {x.Message}");
        }
    }

    private LineCalcViewModel? Shown => DataContext as LineCalcViewModel;

    public string WindowMenuHeader => Shown?.Title ?? LineCalcViewModel.ToolName;

    /// <param name="technology">The board and the length unit to open on, or null.</param>
    /// <param name="length">The unit lengths open in without one; null for the window's own.</param>
    /// <param name="frequency">The unit the frequency opens in; null for the window's own.</param>
    /// <param name="schematic">Where Place Component and Place as SnP put the line, asked when one is pressed.</param>
    /// <param name="threeD">Where Place in 3D puts it, asked the same way.</param>
    /// <param name="workspaceRoot">The open workspace, asked when Import's menu opens.</param>
    public static LineCalcWindow ShowStandalone(Window? owner, Technology? technology = null, LayoutUnit? length = null, string? frequency = null,
        Func<SchematicViewModel?>? schematic = null, Func<CircuitRF.Ui.ThreeD.C3dEditorViewModel?>? threeD = null,
        Func<string?>? workspaceRoot = null)
    {
        var window = new LineCalcWindow
        {
            WorkspaceRoot = workspaceRoot,
            DataContext = new LineCalcViewModel(technology, length, frequency) { SchematicTarget = schematic, ThreeDTarget = threeD },
            WindowStartupLocation = WindowStartupLocation.Manual,
            _opener = owner,
        };
        if (owner is not null)
            window.Position = MatchWindowPlacement.Cascade(owner.Position, owner.RenderScaling, owner.Screens?.ScreenFromWindow(owner)?.WorkingArea);
        window.Show();
        return window;
    }

    private static readonly Dictionary<EditableComponent, LineCalcWindow> OnInstances = [];

    /// <summary>Opens on a placed part, or raises the window already on it.</summary>
    /// <param name="threeD">Where Place in 3D puts the line.</param>
    public static LineCalcWindow ShowForInstance(Window? owner, LineCalcInstance instance, Func<CircuitRF.Ui.ThreeD.C3dEditorViewModel?>? threeD = null)
    {
        if (OnInstances.TryGetValue(instance.Part, out var open))
        {
            open.Activate();
            return open;
        }
        var window = new LineCalcWindow
        {
            DataContext = new LineCalcViewModel(SchematicTechnology.Of(instance.Schematic.EditModel), PreferredUnits.Length, PreferredUnits.Frequency, instance)
                { SchematicTarget = () => instance.Schematic, ThreeDTarget = threeD },
            WindowStartupLocation = WindowStartupLocation.Manual,
            _opener = owner,
        };
        OnInstances[instance.Part] = window;
        window.Closed += (_, _) => OnInstances.Remove(instance.Part);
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

    private void OnHelp(object? sender, RoutedEventArgs e) => DocLauncher.Open("reference/line-calculator.html");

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
        ComeBack();
    }

    private void OnExportTouchstone(object? sender, RoutedEventArgs e) => Export(touchstone: true);
    private void OnExportCsv(object? sender, RoutedEventArgs e) => Export(touchstone: false);

    private async void Export(bool touchstone)
    {
        if (await Save(touchstone, null) is { } path) Shown?.Say($"Wrote {Path.GetFileName(path)}.");
        ComeBack();
    }

    /// <summary>In front again after a save panel. This window has no owner, so closing the panel can bring the workspace's forward.</summary>
    private void ComeBack()
    {
        if (!IsVisible) return;
        Activate();
        NewWindowFront.Keep(this, _opener);
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    private async void OnPlaceSnp(object? sender, RoutedEventArgs e)
    {
        if (Shown is not { } vm) return;
        if (vm.SchematicTarget?.Invoke() is not { } schematic) { vm.Say("Open a schematic to place the SnP in."); return; }
        if (await Save(touchstone: true, schematic.WorkspaceRoot ?? schematic.EditModel.SchematicDirectory) is { } path) vm.PlaceSnp(schematic, path);
    }

    /// <summary>Asks where, opening in <paramref name="folder"/>, and writes the sweep there. Null when nothing was written.</summary>
    private async Task<string?> Save(bool touchstone, string? folder)
    {
        if (Shown is not { } vm) return null;
        string extension = touchstone ? $"s{vm.PortCount}p" : "csv", kind = touchstone ? "Touchstone" : "CSV";
        // A free name: the file already there may be one an SnP reads
        string part = vm.Element.Part.ToString(), name = part;
        for (int n = 2; folder is not null && File.Exists(Path.Combine(folder, $"{name}.{extension}")); n++) name = $"{part}{n}";
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = touchstone ? "Export S-parameters" : "Export RLGC",
            SuggestedFileName = name,
            SuggestedStartLocation = await StorageProvider.TryGetReachableFolderAsync(folder),
            DefaultExtension = extension,
            FileTypeChoices = [new FilePickerFileType($"{kind} (.{extension})") { Patterns = [$"*.{extension}"] }],
        });
        if (file?.TryGetLocalPath() is not { } path || await vm.Export(touchstone) is not { } text) return null;
        try
        {
            await File.WriteAllTextAsync(path, text);
            return path;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { vm.Say(x.Message); return null; }
    }
}
