using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using CircuitRF.Ui.Layout.Em;
using CircuitRF.Ui.ViewModels;

namespace CircuitRF.Ui.Views.Shared;

/// <summary>brief-em3d-145 R-em3d145-9 — "on lab-box" beside Simulate, while 3D EM runs go to another computer: a click opens
/// Settings ▸ Remote. Not shown when they run here, or for a setup circuitRF solves itself.</summary>
public sealed class RunHostButton : Button
{
    /// <summary>Whether the setup beside it is one that can go to a host.</summary>
    public static readonly StyledProperty<bool> AppliesProperty = AvaloniaProperty.Register<RunHostButton, bool>(nameof(Applies));

    public bool Applies { get => GetValue(AppliesProperty); set => SetValue(AppliesProperty, value); }

    protected override Type StyleKeyOverride => typeof(Button);

    public RunHostButton()
    {
        Background = Avalonia.Media.Brushes.Transparent;
        BorderThickness = new Thickness(0);
        Padding = new Thickness(4, 2);
        FontSize = 11;
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        IsVisible = false;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        EmRunHost.Changed += OnHostChanged;
        Update();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        EmRunHost.Changed -= OnHostChanged;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == AppliesProperty) Update();
    }

    private void OnHostChanged() => Dispatcher.UIThread.Post(Update);

    private void Update()
    {
        var host = Applies ? EmRunHost.Current : null;
        IsVisible = host is not null;
        if (host is null) return;
        Content = $"on {host.Display}";
        ToolTip.SetTip(this, $"Solves on {host.Destination}. Everything else stays on this computer. Click to change it (Settings ▸ Remote).");
    }

    protected override void OnClick()
    {
        base.OnClick();
        (WorkspaceLocator.For(this))?.OpenRemoteSettings();
    }
}
