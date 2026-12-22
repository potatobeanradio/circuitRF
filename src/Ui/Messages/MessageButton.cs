using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CircuitRF.Ui.Messages;

/// <summary>A button on a message whose words and state change while its operation goes on. It is greyed out, never taken away: a row's
/// controls do not move.</summary>
public sealed partial class MessageButton(string label, Func<Task> invoke) : ObservableObject
{
    [ObservableProperty] private string _label = label;
    [ObservableProperty] private bool _isEnabled;
    [ObservableProperty] private string? _tip;

    /// <summary>Wide enough for every label it will have.</summary>
    public double MinWidth { get; init; }

    public Func<Task> Invoke { get; } = invoke;
}
