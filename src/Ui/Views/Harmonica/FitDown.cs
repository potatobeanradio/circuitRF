using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace CircuitRF.Ui.Views.Harmonica;

/// <summary>
/// Fills its box with its child, drawn smaller as a whole when the box is too small for it. The strip's font has a floor, so below some
/// window size its rows and values would otherwise run out of their cards.
/// </summary>
public sealed class FitDown : Decorator
{
    private const double Smallest = 0.6;
    private Size _for;
    private double _scale = 1;

    protected override Size MeasureOverride(Size available)
    {
        if (Child is not Grid grid || double.IsInfinity(available.Width) || double.IsInfinity(available.Height)) return base.MeasureOverride(available);
        // Within one box size the scale only goes down, so a value that changes its length does not make the text breathe.
        if (available != _for) (_for, _scale) = (available, 1);
        grid.Measure(Size.Infinity);
        double width = NaturalWidth(grid), height = grid.DesiredSize.Height;
        if (width > 0 && height > 0)
            _scale = Math.Max(Smallest, Math.Min(_scale, Math.Min(available.Width / width, available.Height / height)));
        grid.Measure(available / _scale);
        return available;
    }

    protected override Size ArrangeOverride(Size final)
    {
        if (Child is null) return final;
        Child.RenderTransformOrigin = RelativePoint.TopLeft;
        Child.RenderTransform = _scale < 1 ? new ScaleTransform(_scale, _scale) : null;
        Child.Arrange(new Rect(final / _scale));
        return final;
    }

    /// <summary>Star columns end up equal, but measured without a limit each reports its own content: the widest one counts for all.</summary>
    private static double NaturalWidth(Grid grid)
    {
        double width = 0;
        foreach (var child in grid.Children)
            width += child is Grid inner && inner.ColumnDefinitions.Count > 1
                ? inner.ColumnDefinitions.Count * inner.Children.Max(c => c.DesiredSize.Width) + (inner.ColumnDefinitions.Count - 1) * inner.ColumnSpacing
                : child.DesiredSize.Width;
        return width + (grid.Children.Count - 1) * grid.ColumnSpacing;
    }
}
