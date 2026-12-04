using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using CircuitRF.Ui.ViewModels;
using CircuitRF.Ui.Views.Dialogs;

namespace CircuitRF.Ui.Views.Properties;

/// <summary>The Properties panel for a free shape placed in a schematic — see the .axaml. The colour buttons open the
/// Data Display's colour picker, as its annotation inspector's do.</summary>
public partial class SchematicShapeInspectorView : UserControl
{
    public SchematicShapeInspectorView() => InitializeComponent();

    private async void PickColor(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SchematicShapeInspectorViewModel vm || TopLevel.GetTopLevel(this) is not Window window) return;
        var seed = vm.ColorArgb is { } c ? Color.FromUInt32(c) : (Foreground as ISolidColorBrush)?.Color ?? Colors.Black;
        if (await new ColorPickerDialog(new Rgba(seed.R, seed.G, seed.B, seed.A)).ShowDialog<Rgba?>(window) is { } v
            && ReferenceEquals(DataContext, vm))
            vm.SetColor(new Color(v.A, v.R, v.G, v.B).ToUInt32());
    }

    private void ResetColor(object? sender, RoutedEventArgs e)
        => (DataContext as SchematicShapeInspectorViewModel)?.SetColor(null);

    private async void PickFillColor(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SchematicShapeInspectorViewModel vm || TopLevel.GetTopLevel(this) is not Window window) return;
        var seed = Color.FromUInt32(vm.FillArgb ?? SchematicShapeInspectorViewModel.DefaultFillArgb);
        if (await new ColorPickerDialog(new Rgba(seed.R, seed.G, seed.B, seed.A)).ShowDialog<Rgba?>(window) is { } v
            && ReferenceEquals(DataContext, vm))
            vm.SetFill(new Color(v.A, v.R, v.G, v.B).ToUInt32());
    }
}
