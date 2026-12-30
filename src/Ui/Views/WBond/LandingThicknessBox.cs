using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using CircuitRF.Ui.WBond;

namespace CircuitRF.Ui.Views.WBond;

/// <summary>The thickness below one end's pads (<see cref="WBondLandingRow.CommitThickness"/>): taken on Enter or when it loses focus.</summary>
public sealed class LandingThicknessBox : TextBox
{
    public static readonly StyledProperty<bool> EndProperty = AvaloniaProperty.Register<LandingThicknessBox, bool>(nameof(End));

    /// <summary>The array's end rather than its start.</summary>
    public bool End { get => GetValue(EndProperty); set => SetValue(EndProperty, value); }

    protected override Type StyleKeyOverride => typeof(TextBox);

    public LandingThicknessBox() => LostFocus += (_, _) => Commit();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Return) { Commit(); e.Handled = true; return; }
        base.OnKeyDown(e);
    }

    private void Commit()
    {
        if (DataContext is WBondLandingRow row && (Text ?? "") != (End ? row.EndThickness : row.StartThickness)) row.CommitThickness(End, Text);
    }
}
