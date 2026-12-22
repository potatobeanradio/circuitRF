using System.Collections;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;

namespace CircuitRF.Ui.Controls;

/// <summary>
/// The frequency plan editor: one card per <see cref="ViewModels.FrequencySpecViewModel"/> segment (Step / Points /
/// Single, Lin / Log, Start / Stop / count or step) and a + Segment button. The rows and what + Segment does belong to
/// the host — the EM Setup panel, Export to Library (brief vendorlib-11 R-vl11-4a) and the S-parameter analysis — so the control owns markup only.
/// </summary>
public partial class FrequencyPlanEditor : UserControl
{
    public static readonly StyledProperty<IEnumerable?> SegmentsProperty =
        AvaloniaProperty.Register<FrequencyPlanEditor, IEnumerable?>(nameof(Segments));

    public static readonly StyledProperty<ICommand?> AddSegmentCommandProperty =
        AvaloniaProperty.Register<FrequencyPlanEditor, ICommand?>(nameof(AddSegmentCommand));

    /// <summary>brief-em3d-143 — the heading over the cards; unset, <c>Sweep</c>.</summary>
    public static readonly StyledProperty<string?> HeadingProperty =
        AvaloniaProperty.Register<FrequencyPlanEditor, string?>(nameof(Heading));

    /// <summary>brief-em3d-143 — + Segment's tooltip; unset, the frequency plan's.</summary>
    public static readonly StyledProperty<string?> AddSegmentTipProperty =
        AvaloniaProperty.Register<FrequencyPlanEditor, string?>(nameof(AddSegmentTip));

    /// <summary>Whether + Segment is offered. False on a plan of one sweep (the AC analysis).</summary>
    public static readonly StyledProperty<bool> ShowAddSegmentProperty =
        AvaloniaProperty.Register<FrequencyPlanEditor, bool>(nameof(ShowAddSegment), true);

    public bool ShowAddSegment
    {
        get => GetValue(ShowAddSegmentProperty);
        set => SetValue(ShowAddSegmentProperty, value);
    }

    public string? Heading
    {
        get => GetValue(HeadingProperty);
        set => SetValue(HeadingProperty, value);
    }

    public string? AddSegmentTip
    {
        get => GetValue(AddSegmentTipProperty);
        set => SetValue(AddSegmentTipProperty, value);
    }

    /// <summary>The plan's rows.</summary>
    public IEnumerable? Segments
    {
        get => GetValue(SegmentsProperty);
        set => SetValue(SegmentsProperty, value);
    }

    /// <summary>What + Segment runs.</summary>
    public ICommand? AddSegmentCommand
    {
        get => GetValue(AddSegmentCommandProperty);
        set => SetValue(AddSegmentCommandProperty, value);
    }

    public FrequencyPlanEditor() => InitializeComponent();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SegmentsProperty) Rows.ItemsSource = Segments;
        else if (change.Property == AddSegmentCommandProperty) AddButton.Command = AddSegmentCommand;
        else if (change.Property == ShowAddSegmentProperty) AddButton.IsVisible = ShowAddSegment;
        else if (change.Property == HeadingProperty && Heading is { } heading) HeadingText.Text = heading;
        else if (change.Property == AddSegmentTipProperty && AddSegmentTip is { } tip) ToolTip.SetTip(AddButton, tip);
    }
}
