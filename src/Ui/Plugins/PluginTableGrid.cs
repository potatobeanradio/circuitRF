using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace CircuitRF.Ui.Plugins;

/// <summary>
/// A table's cells, row by row from its header, in columns that share the width there is: each as wide as its longest line where they all
/// fit, and otherwise the widest ones narrowed first, no further than their longest word, the text wrapping. Where even the words do not
/// fit, each row is a list instead: a column's heading, and its value beside it. So a table in a narrow pane is taller rather than running
/// out of it or breaking its words, and a panel never scrolls sideways.
/// </summary>
/// <param name="kept">What the columns have needed so far — their longest lines, then their longest words — kept across replies: a column
/// never narrows.</param>
internal sealed class PluginTableGrid(int columns, List<double>? kept) : Panel
{
    private const double Gap = 14, TightGap = 8, RowGap = 3, RowBreak = 8;
    private readonly List<double> _kept = kept ?? [];
    private readonly List<Rect> _places = [];
    private int _cells;

    /// <summary>After every cell: the headings again for each row past the first, for the list.</summary>
    public void Complete()
    {
        _cells = Children.Count;
        for (int i = 2 * columns; i < _cells; i++)
            if (Children[i % columns] is TextBlock h) Children.Add(Heading(h));
    }

    private static TextBlock Heading(TextBlock of) => new() { Text = of.Text, FontSize = of.FontSize, FontWeight = of.FontWeight, Opacity = of.Opacity, TextWrapping = TextWrapping.Wrap };

    protected override Size MeasureOverride(Size available)
    {
        _places.Clear();
        if (columns == 0) return default;
        int rows = _cells / columns;
        while (_kept.Count < 2 * columns) _kept.Add(0);
        for (int i = 0; i < _cells; i++)
        {
            int c = i % columns;
            Children[i].Measure(Size.Infinity);
            _kept[c] = Math.Max(_kept[c], Math.Ceiling(Children[i].DesiredSize.Width));
            _kept[columns + c] = Math.Max(_kept[columns + c], Math.Min(LongestWord(Children[i]), _kept[c]));
        }
        double[] full = [.. _kept.Take(columns)], least = [.. _kept.Skip(columns).Take(columns)];
        double width = available.Width, gap = full.Sum() + Gap * (columns - 1) <= width ? Gap : TightGap, room = width - gap * (columns - 1);
        if (least.Sum() > room) return List(rows, width);

        var widths = full.Sum() <= room ? full : Capped(full, least, room);
        double y = 0;
        for (int r = 0; r < rows; r++)
        {
            double x = 0, height = 0;
            for (int c = 0; c < columns; c++)
            {
                var cell = Children[r * columns + c];
                cell.Measure(new Size(widths[c], double.PositiveInfinity));
                height = Math.Max(height, cell.DesiredSize.Height);
            }
            for (int c = 0; c < columns; c++) { _places.Add(new Rect(x, y, widths[c], height)); x += widths[c] + gap; }
            y += height + RowGap;
        }
        return new Size(widths.Sum() + gap * (columns - 1), Math.Max(0, y - RowGap));
    }

    /// <summary>Each row as its headings down the left and its values beside them; a blank cell is left out.</summary>
    private Size List(int rows, double width)
    {
        for (int i = 0; i < Children.Count; i++) _places.Add(default);
        double head = Math.Min(0.45 * width, Children.Take(columns).Max(h => { h.Measure(Size.Infinity); return h.DesiredSize.Width; }));
        double y = 0;
        for (int r = 1; r < rows; r++)
        {
            for (int c = 0; c < columns; c++)
            {
                int cell = r * columns + c, h = r == 1 ? c : _cells + (r - 2) * columns + c;
                if (Text(Children[cell]) is not { Text.Length: > 0 }) continue;
                Children[h].Measure(new Size(head, double.PositiveInfinity));
                double room = Math.Max(20, width - head - Gap);
                Children[cell].Measure(new Size(room, double.PositiveInfinity));
                double height = Math.Max(Children[h].DesiredSize.Height, Children[cell].DesiredSize.Height);
                _places[h] = new Rect(0, y, head, height);
                _places[cell] = new Rect(head + Gap, y, Math.Min(room, Children[cell].DesiredSize.Width), height);
                y += height + 1;
            }
            y += RowBreak;
        }
        return new Size(width, Math.Max(0, y - RowBreak));
    }

    protected override Size ArrangeOverride(Size size)
    {
        for (int i = 0; i < Children.Count; i++)
        {
            var at = i < _places.Count ? _places[i] : default;
            Children[i].Arrange(at.Width > 0 ? at : new Rect(-20000, 0, 1, 1));      // not in this form of the table
        }
        return size;
    }

    /// <summary>Every column no wider than one common limit, set so that they fill <paramref name="room"/>.</summary>
    private static double[] Capped(double[] full, double[] least, double room)
    {
        double low = 0, high = full.Max();
        double[] At(double cap) => [.. full.Select((w, c) => Math.Max(least[c], Math.Min(w, cap)))];
        for (int i = 0; i < 30; i++)
        {
            double mid = (low + high) / 2;
            if (At(mid).Sum() > room) high = mid; else low = mid;
        }
        return At(low);
    }

    private static TextBlock Text(Control cell) => cell is DockPanel d ? (TextBlock)d.Children[1] : (TextBlock)cell;

    /// <summary>The narrowest <paramref name="cell"/> reads at: its longest word, and the glyph beside it when it has one.</summary>
    private static double LongestWord(Control cell)
    {
        var text = Text(cell);
        string word = (text.Text ?? "").Split(' ', '\n').MaxBy(w => w.Length)!;
        double glyph = cell is DockPanel ? 19 : 0;
        return word.Length == 0 ? glyph : Math.Ceiling(PluginUi.TextWidth(text, word)) + glyph + 1;
    }
}
