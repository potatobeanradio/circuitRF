using System.ComponentModel;
using Avalonia.VisualTree;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.Input;
using Avalonia.Interactivity;
using CircuitRF.Ui.Capture;
using CircuitRF.Ui.Controls;
using CircuitRF.Ui.Layout;

namespace CircuitRF.Ui.Views.Layout;

/// <summary>The side view under a layout: its header, its picture, and the grip on its top edge.</summary>
public partial class SideViewPane : UserControl
{
    private LayoutEditorViewModel? _vm;
    private SideCutOverlay? _line;
    private double? _gripFrom;
    private double _gripHeight;

    public SideViewPane()
    {
        InitializeComponent();
        Picture.CopyRequested += CopyShown;
        TracePicture.CopyRequested += CopyShown;
        Picture.ViewMoved += EnableSoon;
        TracePicture.ViewMoved += EnableSoon;
        _settled.Tick += (_, _) => { _settled.Stop(); Enable(); };
        DataContextChanged += (_, _) => Follow(DataContext as LayoutEditorViewModel);
        AttachedToVisualTree += (_, _) => Follow(DataContext as LayoutEditorViewModel);
        DetachedFromVisualTree += (_, _) => Follow(null);
    }

    /// <summary>The layout it is under, and the cut line drawn on that.</summary>
    internal void Attach(LayoutCanvas plan, SideCutOverlay line)
    {
        Picture.Plan = TracePicture.Plan = line.Plan = plan;
        _line = line;
        plan.ViewportChanged += (_, _) => { if (_vm?.ShowSideView == true) { Redraw(); EnableSoon(); } };
        // One magnifier for both. It and drawing a cut both want the next drag: the last one asked for has it.
        plan.ZoomBoxArmedChanged += (_, _) =>
        {
            ZoomBoxBtn.Classes.Set("ToolActive", plan.ZoomBoxArmed);
            if (plan.ZoomBoxArmed && _vm is not null) _vm.SideCutArmed = false;
            Picture.ShowCursor();
            TracePicture.ShowCursor();
            Enable();
        };
    }

    private void Follow(LayoutEditorViewModel? vm)
    {
        if (_vm is not null) { _vm.PropertyChanged -= OnChanged; _vm.SideCutMoved -= Recut; _vm.TraceCut.Moved -= Recut; _vm.TraceCut.PropertyChanged -= OnCutChanged; _vm.LayerViewChanged -= OnLayersChanged; }
        _vm = vm;
        if (vm is not null)
        {
            vm.PropertyChanged += OnChanged;
            vm.SideCutMoved += Recut;
            vm.TraceCut.Moved += Recut;
            vm.TraceCut.PropertyChanged += OnCutChanged;
            vm.LayerViewChanged += OnLayersChanged;
            vm.OpenImpedancePanel = () => this.FindAncestorOfType<LayoutEditorView>()?.OpenImpedancePanel();
            vm.TraceCut.OpenLine = match => WorkspaceLocator.For(this)?.OpenInLineCalculator(match, vm.Technology);
        }
        TraceTools.DataContext = TraceLine.DataContext = LineCalcBtn.DataContext = vm?.TraceCut;
        TracePicture.Follow(vm);
        ApplyOpen();
        Recut();
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(LayoutEditorViewModel.ShowSideView) or nameof(LayoutEditorViewModel.SideShowsTrace): ApplyOpen(); Recut(); break;
            case nameof(LayoutEditorViewModel.SideViewHeight): ApplyHeight(); break;
            case nameof(LayoutEditorViewModel.SideHeightScale): Picture.FitHeights(); EnableSoon(); break;
            case nameof(LayoutEditorViewModel.Technology) or nameof(LayoutEditorViewModel.IsImpedancePanelOpen): Enable(); break;
            case nameof(LayoutEditorViewModel.SideCutArmed) when _vm?.SideCutArmed == true: Picture.Plan?.DisarmZoomBox(); break;
            case nameof(LayoutEditorViewModel.SideViewMessage) or nameof(LayoutEditorViewModel.NoTraceText) or nameof(LayoutEditorViewModel.DisplayUnit): Recut(); break;
        }
    }

    private void Recut()
    {
        if (_vm is { ShowSideView: true, SideShowsTrace: false }) Picture.Recut();
        Redraw();
        // A toggle turns itself on or off when it is pressed, whatever it stands for did.
        (AlongX.IsChecked, AlongY.IsChecked, Drawn.IsChecked) = (_vm?.IsSideCutAlongX, _vm?.IsSideCutAlongY, _vm?.IsSideCutDrawn);
        (OfTrace.IsChecked, OfLayout.IsChecked) = (Traces, !Traces);
        (NoTrace.Text, NoTrace.IsVisible) = (_vm?.NoTraceText, Traces && _vm?.TraceCut.Section is null);
        Enable();
    }

    // ── What can be pressed ──────────────────────────────────────────────────
    //
    // A button that would do nothing is disabled. One that is lit because it is what is shown stays lit, and takes no press.

    private readonly DispatcherTimer _settled = new() { Interval = TimeSpan.FromMilliseconds(120) };

    private void OnCutChanged(object? sender, PropertyChangedEventArgs e) { if (e.PropertyName == nameof(TraceCutViewModel.Shown)) Enable(); }
    private void OnLayersChanged(LayoutEditorViewModel vm) => EnableSoon();

    /// <summary>Once the picture stops moving: whether there is anything to fit takes measuring the layout.</summary>
    private void EnableSoon()
    {
        if (_vm?.ShowSideView != true) return;
        _settled.Stop();
        _settled.Start();
    }

    private void Enable()
    {
        if (_vm is not { ShowSideView: true } vm) return;
        var cut = vm.TraceCut;
        bool section = cut.Section is not null, picture = vm.SideCutNow is not null;
        FitBtn.IsEnabled = Traces ? TracePicture.CanFit : Picture.CanFit;
        ZoomBoxBtn.IsEnabled = (Traces ? section : picture) || Picture.Plan?.ZoomBoxArmed == true;
        Can(OfLayout, true, !Traces);
        Can(OfTrace, section || vm.Technology is not null, Traces && (section || vm.IsImpedancePanelOpen));   // with no section it opens the panel

        Can(AlongX, picture, vm.IsSideCutAlongX);
        Can(AlongY, picture, vm.IsSideCutAlongY);
        Drawn.IsEnabled = ScaleBox.IsEnabled = picture;
        PositionBox.IsEnabled = picture && !vm.IsSideCutDrawn;

        Can(DimensionsBtn, section, cut.ShowsDimensions);
        Can(ElectricBtn, section, cut.ShowsElectric);
        Can(MagneticBtn, section, cut.ShowsMagnetic);
        FieldArrowsBtn.IsEnabled = FieldDbBtn.IsEnabled = section && !cut.ShowsDimensions;

        static void Can(ToggleButton button, bool can, bool lit)
            => (button.IsEnabled, button.IsHitTestVisible, button.IsTabStop) = (can, !lit, !lit);
    }

    private bool Traces => _vm?.SideShowsTrace == true;

    private void Redraw()
    {
        if (Traces) TracePicture.InvalidateVisual(); else Picture.InvalidateVisual();
        _line?.InvalidateVisual();
    }

    private void ApplyOpen()
    {
        bool opened = !IsVisible && _vm?.ShowSideView == true;
        IsVisible = _vm?.ShowSideView == true;
        // Opening takes room from the layout, and what was cut may have been there
        if (opened) Dispatcher.UIThread.Post(() =>
        {
            if (_vm is { SideShowsTrace: true, TraceCut: { Place: { } at, Section: { } section } } vm)
            {
                long x = (long)at.X, y = (long)at.Y, r = (long)(section.WidthM * 1e6 * vm.Model.DbuPerMicron);
                vm.RequestRevealRegion(new Bbox(x - r, y - r, x + r, y + r));
            }
        }, DispatcherPriority.Background);
        LayoutTools.IsVisible = HeightTools.IsVisible = Picture.IsVisible = !Traces;
        TraceTools.IsVisible = LineCalcBtn.IsVisible = TraceLine.IsVisible = TracePicture.IsVisible = Traces;
        if (IsVisible && Traces) TracePicture.Open();
        if (_line is not null) _line.IsVisible = IsVisible;
        ApplyHeight();
    }

    /// <summary>A third of the tab unless it was dragged, and never so tall that the layout is squeezed out.</summary>
    internal void ApplyHeight()
    {
        if (Parent is not Control host || host.Bounds.Height <= 0) return;
        Height = Clamp(_vm?.SideViewHeight ?? Math.Round(host.Bounds.Height / 3));
    }

    private double Clamp(double height)
    {
        double most = Parent is Control host ? Math.Max(LayoutEditorViewModel.MinSideViewHeight, host.Bounds.Height - 120) : height;
        return Math.Clamp(height, LayoutEditorViewModel.MinSideViewHeight, most);
    }

    private void OnFit(object? sender, RoutedEventArgs e) { if (Traces) { TracePicture.Fit(); TracePicture.Focus(); } else { Picture.Fit(); Picture.Focus(); } }

    private void OnZoomBox(object? sender, RoutedEventArgs e) { if (Traces) { TracePicture.ToggleZoomBox(); TracePicture.Focus(); } else { Picture.ToggleZoomBox(); Picture.Focus(); } }

    // ── Copy and Export ──────────────────────────────────────────────────────

    private void OnMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
        => CopyItem.IsEnabled = ExportItem.IsEnabled = Picture.Picture() is not null;

    private void OnTraceMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
        => CopyTraceItem.IsEnabled = ExportTraceItem.IsEnabled = TracePicture.Picture() is not null;

    private async Task<CopiedPicture?> Shown() => Traces ? await TracePicture.PictureAsync() : Picture.Picture();

    private void OnCopyPicture(object? sender, RoutedEventArgs e) => CopyShown();

    private async void CopyShown()
    {
        if (await Shown() is { } picture) Say(await PictureCopy.CopyAsync(this, picture));
    }

    private async void OnExportPicture(object? sender, RoutedEventArgs e)
    {
        string name = _vm?.CurrentLayoutPath is { Length: > 0 } path ? Path.GetFileNameWithoutExtension(path) : "Layout";
        if (await Shown() is { } picture) Say(await PictureCopy.ExportAsync(this, picture, name + (Traces ? " section" : " side view")));
    }

    private void Say(string said)
    {
        if (said.StartsWith("Copied", StringComparison.Ordinal) || said.StartsWith("Wrote", StringComparison.Ordinal)) _vm?.ReportMessage(said);
        else if (said.Length > 0) _vm?.ReportError(said);
    }

    // ── The grip ─────────────────────────────────────────────────────────────

    private void OnGripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null || Parent is not Control host) return;
        e.Handled = true;
        if (e.ClickCount >= 2) { _gripFrom = null; _vm.CommitSideViewHeight(null); return; }
        (_gripFrom, _gripHeight) = (e.GetPosition(host).Y, Bounds.Height);
        e.Pointer.Capture(Grip);
    }

    private void OnGripMoved(object? sender, PointerEventArgs e)
    {
        if (_gripFrom is not { } from || _vm is null || Parent is not Control host) return;
        _vm.SideViewHeight = Clamp(_gripHeight + from - e.GetPosition(host).Y);
        e.Handled = true;
    }

    private void OnGripReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_gripFrom is null) return;
        _gripFrom = null;
        e.Pointer.Capture(null);
        if (_vm?.SideViewHeight is { } height) _vm.CommitSideViewHeight(height);
        e.Handled = true;
    }

    // ── The position ─────────────────────────────────────────────────────────

    private void OnPositionCommit(object? sender, RoutedEventArgs e) => CommitPosition();

    private void OnPositionKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CommitPosition();
        e.Handled = true;
    }

    private void CommitPosition()
    {
        if (_vm is null || !PositionBox.IsEnabled) return;
        if (PositionBox.Text?.Trim() != _vm.SideCutPositionText) _vm.CommitSideCutPosition(PositionBox.Text);
        PositionBox.Text = _vm.SideCutPositionText;
    }
}
