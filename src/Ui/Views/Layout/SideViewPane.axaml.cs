using System.ComponentModel;
using Avalonia.Controls;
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
        DataContextChanged += (_, _) => Follow(DataContext as LayoutEditorViewModel);
        AttachedToVisualTree += (_, _) => Follow(DataContext as LayoutEditorViewModel);
        DetachedFromVisualTree += (_, _) => Follow(null);
    }

    /// <summary>The layout it is under, and the cut line drawn on that.</summary>
    internal void Attach(LayoutCanvas plan, SideCutOverlay line)
    {
        Picture.Plan = line.Plan = plan;
        _line = line;
        plan.ViewportChanged += (_, _) => { if (_vm?.ShowSideView == true) Redraw(); };
        // One magnifier for both. It and drawing a cut both want the next drag: the last one asked for has it.
        plan.ZoomBoxArmedChanged += (_, _) =>
        {
            ZoomBoxBtn.Classes.Set("ToolActive", plan.ZoomBoxArmed);
            if (plan.ZoomBoxArmed && _vm is not null) _vm.SideCutArmed = false;
            Picture.ShowCursor();
        };
    }

    private void Follow(LayoutEditorViewModel? vm)
    {
        if (_vm is not null) { _vm.PropertyChanged -= OnChanged; _vm.SideCutMoved -= Recut; }
        _vm = vm;
        if (vm is not null) { vm.PropertyChanged += OnChanged; vm.SideCutMoved += Recut; }
        ApplyOpen();
        Recut();
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(LayoutEditorViewModel.ShowSideView): ApplyOpen(); Recut(); break;
            case nameof(LayoutEditorViewModel.SideViewHeight): ApplyHeight(); break;
            case nameof(LayoutEditorViewModel.SideHeightScale): Picture.FitHeights(); break;
            case nameof(LayoutEditorViewModel.SideCutArmed) when _vm?.SideCutArmed == true: Picture.Plan?.DisarmZoomBox(); break;
            case nameof(LayoutEditorViewModel.SideViewMessage) or nameof(LayoutEditorViewModel.DisplayUnit): Recut(); break;
        }
    }

    private void Recut()
    {
        if (_vm?.ShowSideView == true) Picture.Recut();
        Redraw();
        // A toggle turns itself on or off when it is pressed, whatever it stands for did.
        (AlongX.IsChecked, AlongY.IsChecked, Drawn.IsChecked) = (_vm?.IsSideCutAlongX, _vm?.IsSideCutAlongY, _vm?.IsSideCutDrawn);
    }

    private void Redraw() { Picture.InvalidateVisual(); _line?.InvalidateVisual(); }

    private void ApplyOpen()
    {
        IsVisible = _vm?.ShowSideView == true;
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

    private void OnFit(object? sender, RoutedEventArgs e) { Picture.Fit(); Picture.Focus(); }

    private void OnZoomBox(object? sender, RoutedEventArgs e) { Picture.ToggleZoomBox(); Picture.Focus(); }

    // ── Copy and Export ──────────────────────────────────────────────────────

    private void OnMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
        => CopyItem.IsEnabled = ExportItem.IsEnabled = Picture.Picture() is not null;

    private async void OnCopyPicture(object? sender, RoutedEventArgs e)
    {
        if (Picture.Picture() is { } picture) Say(await PictureCopy.CopyAsync(this, picture));
    }

    private async void OnExportPicture(object? sender, RoutedEventArgs e)
    {
        string name = _vm?.CurrentLayoutPath is { Length: > 0 } path ? Path.GetFileNameWithoutExtension(path) : "Layout";
        if (Picture.Picture() is { } picture) Say(await PictureCopy.ExportAsync(this, picture, name + " side view"));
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
