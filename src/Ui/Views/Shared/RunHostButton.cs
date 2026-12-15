using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using CircuitRF.Design.Remote;
using CircuitRF.Ui.Layout.Em;
using CircuitRF.Ui.ViewModels;

namespace CircuitRF.Ui.Views.Shared;

/// <summary>brief-em3d-145 R-em3d145-9 — "on lab-box" beside Simulate, while runs like the one beside it go to another computer: a
/// click opens Settings ▸ Remote. Not shown when they run here.</summary>
public sealed class RunHostButton : Button
{
    /// <summary>What kind of run Simulate beside it starts; null: none.</summary>
    public static readonly StyledProperty<RemoteWork?> WorkProperty = AvaloniaProperty.Register<RunHostButton, RemoteWork?>(nameof(Work));

    public RemoteWork? Work { get => GetValue(WorkProperty); set => SetValue(WorkProperty, value); }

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
        if (change.Property == WorkProperty) Update();
    }

    private void OnHostChanged() => Dispatcher.UIThread.Post(Update);

    private void Update()
    {
        var host = Work is { } work ? EmRunHost.For(work) : null;
        IsVisible = host is not null;
        if (host is null) return;
        Content = $"on {host.Display}";
        ToolTip.SetTip(this, $"Runs on {host.Destination}. The results come back to this computer. Click to change it (Settings ▸ Remote).");
    }

    protected override void OnClick()
    {
        base.OnClick();
        (WorkspaceLocator.For(this))?.OpenRemoteSettings();
    }
}
