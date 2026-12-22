using Avalonia;
using Avalonia.Controls;

namespace CircuitRF.Ui.Plugins;

/// <summary>Groups side by side in equal columns, or one above another where a column would be too narrow for its rows: a <c>row</c> of nothing
/// but groups. Every column is as tall as the tallest, so the cards line up.</summary>
internal sealed class PluginColumns : Panel
{
    private const double Gap = 8, Narrowest = 250;

    private bool Stacked(double width) => double.IsFinite(width) && (width - Gap * (Children.Count - 1)) / Children.Count < Narrowest;

    protected override Size MeasureOverride(Size available)
    {
        int n = Children.Count;
        if (n == 0) return default;
        double each = Stacked(available.Width) ? available.Width : (available.Width - Gap * (n - 1)) / n;
        foreach (var c in Children) c.Measure(new Size(each, double.PositiveInfinity));
        return Stacked(available.Width)
            ? new Size(Children.Max(c => c.DesiredSize.Width), Children.Sum(c => c.DesiredSize.Height) + Gap * (n - 1))
            : new Size(Children.Sum(c => c.DesiredSize.Width) + Gap * (n - 1), Children.Max(c => c.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size size)
    {
        int n = Children.Count;
        bool stacked = Stacked(size.Width);
        double each = stacked ? size.Width : (size.Width - Gap * (n - 1)) / Math.Max(n, 1), at = 0;
        foreach (var c in Children)
        {
            c.Arrange(stacked ? new Rect(0, at, each, c.DesiredSize.Height) : new Rect(at, 0, each, size.Height));
            at += (stacked ? c.DesiredSize.Height : each) + Gap;
        }
        return size;
    }
}
