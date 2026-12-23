using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using CircuitRF.Design.Plugins;

namespace CircuitRF.Ui.Plugins;

/// <summary>
/// A plugin's slider: a drag lands on whole steps, and on a notch (<see cref="PluginSliderMarks"/>) when the pointer comes within a few
/// pixels of it. Only a drag is drawn to them: a value typed, or set by a document or a reply, is kept as it is. The plugin may narrow the
/// range shown to the part that matters; a value outside that widens it again, up to what the parameter allows. A double-click on the
/// thumb goes to the middle of the band it is in, where the plugin gives bands; each middle has a shorter mark, and a drag lands on it too.
/// </summary>
public sealed class PluginSlider : Slider
{
    /// <summary>How near a notch, in pixels, a drag is taken to it.</summary>
    public const double Reach = 6;

    private readonly double _least, _most, _step;
    private PluginSliderMarks _marks = PluginSliderMarks.None;
    private PluginSliderMarks? _waiting;
    private bool _dragging;

    protected override Type StyleKeyOverride => typeof(Slider);

    public PluginSlider(double least, double most, double step)
    {
        (_least, _most, _step) = (least, most, step);
        (Minimum, Maximum) = (least, most);
        if (step > 0) SmallChange = step;
        // Tunnelled, and added before the template's own, so a press that itself moves the thumb is already a drag.
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            var at = e.GetCurrentPoint(this);
            _dragging = at.Properties.IsLeftButtonPressed;
            if (!_dragging || e.ClickCount != 2 || !OnThumb(at.Position) || _marks.MiddleOf(Value) is not { } middle) return;
            _dragging = false;
            e.Handled = true;       // no drag starts from it
            Set(middle);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, (_, _) => Released(), RoutingStrategies.Bubble | RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, (_, _) => Released(), RoutingStrategies.Bubble | RoutingStrategies.Direct, handledEventsToo: true);
        ValueChanged += (_, _) =>
        {
            if (!_dragging) return;
            double at = Landing(Value);
            if (Math.Abs(at - Value) > 1e-9 * (Maximum - Minimum)) Value = at;
        };
    }

    /// <summary>What the plugin's last reply marked on it. A range that changes under a drag waits for the drag to end.</summary>
    public void Mark(PluginSliderMarks marks)
    {
        if (marks.Same(_waiting ?? _marks)) return;
        if (_dragging) { _waiting = marks; return; }
        (_marks, _waiting) = (marks, null);
        double low = Math.Clamp(marks.Min ?? _least, _least, _most), high = Math.Clamp(marks.Max ?? _most, _least, _most);
        if (!(high > low)) (low, high) = (_least, _most);
        (Minimum, Maximum) = (Math.Min(low, Value), Math.Max(high, Value));
        InvalidateVisual();
    }

    /// <summary>Sets a value that was not dragged to, showing more of the range when it lies outside what is shown.</summary>
    public void Set(double value)
    {
        value = Math.Clamp(value, _least, _most);
        if (value < Minimum) Minimum = value;
        if (value > Maximum) Maximum = value;
        Value = value;
    }

    private void Released()
    {
        _dragging = false;
        if (_waiting is { } marks) { _waiting = null; Mark(marks); }
    }

    private double Landing(double value)
    {
        if (Run() is var (_, length) && length > 0)
        {
            double perPixel = (Maximum - Minimum) / length;
            var near = _marks.Notches.Concat(_marks.Middles).Where(n => n >= Minimum && n <= Maximum).OrderBy(n => Math.Abs(n - value)).Take(1).ToArray();
            if (near.Length > 0 && Math.Abs(near[0] - value) <= Reach * perPixel) return near[0];
        }
        return _step > 0 ? Math.Clamp(_least + Math.Round((value - _least) / _step) * _step, Minimum, Maximum) : value;
    }

    /// <summary>Where the thumb's middle runs: from which x, and how far.</summary>
    private (double From, double Length) Run()
    {
        if (this.GetVisualDescendants().OfType<Track>().FirstOrDefault() is not { } track || track.TranslatePoint(default, this) is not { } at) return (0, 0);
        double thumb = track.Thumb?.Bounds.Width ?? 0;
        return (at.X + thumb / 2, track.Bounds.Width - thumb);
    }

    private bool OnThumb(Point at)
        => this.GetVisualDescendants().OfType<Track>().FirstOrDefault()?.Thumb is { } thumb && thumb.TranslatePoint(default, this) is { } corner
           && new Rect(corner, thumb.Bounds.Size).Contains(at);

    /// <summary>A notch's x, or null while it is outside the range shown — what a harness drags to.</summary>
    public double? XOf(double value) => value < Minimum || value > Maximum || Run() is not (var from, > 0 and var length) ? null : from + length * (value - Minimum) / (Maximum - Minimum);

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_marks.Notches.Count + _marks.Bands.Count == 0 || !this.TryFindResource("SystemBaseMediumColor", ActualThemeVariant, out var found) || found is not Color color) return;
        var pen = new Pen(new SolidColorBrush(color, 0.45), 1);      // faint, and behind the track, which is drawn over it
        double middle = Bounds.Height / 2;
        foreach (var (at, half) in _marks.Notches.Select(n => (n, 4.0)).Concat(_marks.Middles.Select(m => (m, 2.5))))
            if (XOf(at) is { } x) context.DrawLine(pen, new Point(x, middle - half), new Point(x, middle + half));
    }
}
