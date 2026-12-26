using Avalonia.Controls;
using CircuitRF.Ui.DataDisplay.ViewModels;

namespace CircuitRF.Ui.Views.DataDisplay;

/// <summary>An axis's name in the Axes section, and the popup it opens.</summary>
public partial class AxisLookButton : UserControl
{
    public AxisLookButton()
    {
        InitializeComponent();
        Face.Click += (_, _) => Panel.IsOpen = !Panel.IsOpen;
        // Closed first: the picker is a window, and would leave the popup open behind it.
        ColorButton.Click += (_, _) =>
        {
            Panel.IsOpen = false;
            (DataContext as AxisLookViewModel)?.PickColorCommand.Execute(null);
        };
    }
}
