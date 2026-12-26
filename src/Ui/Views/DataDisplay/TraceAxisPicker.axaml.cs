using System;
using System.Linq;
using Avalonia.Controls;
using CircuitRF.Ui.DataDisplay.ViewModels;

namespace CircuitRF.Ui.Views.DataDisplay;

/// <summary>The trace card's axis button and its popup.</summary>
public partial class TraceAxisPicker : UserControl
{
    public TraceAxisPicker()
    {
        InitializeComponent();
        Face.Click += (_, _) =>
        {
            Mark();
            Picker.IsOpen = !Picker.IsOpen;
        };
        foreach (var button in Choices.Children.OfType<Button>())
            button.Click += (_, _) => Choose((string)button.Tag!);
    }

    private void Choose(string axis)
    {
        Picker.IsOpen = false;
        if (DataContext is not TraceRowViewModel row) return;
        row.Slot = axis switch
        {
            "X"  => row.Slot with { X2 = false },
            "X2" => row.Slot with { X2 = true },
            _    => row.Slot with { Y = Enum.Parse<YAxisId>(axis) },
        };
    }

    /// <summary>Highlights the X and the Y the trace is on.</summary>
    private void Mark()
    {
        if (DataContext is not TraceRowViewModel row) return;
        foreach (var button in Choices.Children.OfType<Button>())
        {
            var tag = (string)button.Tag!;
            if (tag == "X2") Grid.SetRow(button, row.X2AtBottom ? 3 : 0);          // where it is drawn
            button.Classes.Set("active", tag == row.Slot.Y.ToString() || tag == (row.Slot.X2 ? "X2" : "X"));
        }
    }
}
