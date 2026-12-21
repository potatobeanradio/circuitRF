using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using CircuitRF.Design.Plugins;
using Material.Icons;
using Material.Icons.Avalonia;

namespace CircuitRF.Ui.Plugins;

/// <summary>Small pieces the plugin dialogs share, built in code as <c>CellExistsDialog</c> is.</summary>
internal static class PluginUi
{
    /// <summary>A square button of the workspace toolbar's look: a glyph, with <paramref name="tip"/> on hover and as its accessible name.</summary>
    public static Button ToolButton(MaterialIconKind glyph, string tip, Action click, double size = 18)
    {
        var icon = new MaterialIcon { Kind = glyph, Width = size, Height = size };
        icon.Bind(TemplatedControl.ForegroundProperty, icon.GetResourceObservable("SystemBaseMediumColor", AsBrush));
        return ToolButton(icon, tip, click, size);
    }

    /// <summary>The toolbar button for one of <see cref="PluginButtonLeaf.Icons"/>.</summary>
    public static Button ToolButton(string icon, string tip, Action click)
    {
        if (icon != "place")
            return ToolButton(icon switch
            {
                "run"      => MaterialIconKind.PlayCircleOutline,
                "external" => MaterialIconKind.OpenInNew,
                "update"   => MaterialIconKind.CloudDownloadOutline,
                "help"     => MaterialIconKind.HelpCircleOutline,
                "copy"     => MaterialIconKind.ContentCopy,
                "save"     => MaterialIconKind.ContentSave,
                "export"   => MaterialIconKind.FileExportOutline,
                "import"   => MaterialIconKind.DatabaseImportOutline,
                "reset"    => MaterialIconKind.Restore,
                "settings" => MaterialIconKind.CogOutline,
                "plot"     => MaterialIconKind.ChartLine,
                _          => MaterialIconKind.PuzzleOutline,
            }, tip, click);
        // no icon in the set says it: a cell's box symbol, its pins, and a plus
        var cell = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(PlaceCell), Width = 18, Height = 18, Stretch = Stretch.Uniform };
        cell.Bind(Avalonia.Controls.Shapes.Shape.FillProperty, cell.GetResourceObservable("SystemBaseMediumColor", AsBrush));
        return ToolButton(cell, tip, click, 18);
    }

    private const string PlaceCell =
        "F0 M5,3 H19 V21 H5 Z M7,5 V19 H17 V5 Z M1,7 H5 V9 H1 Z M1,15 H5 V17 H1 Z M19,7 H23 V9 H19 Z M19,15 H23 V17 H19 Z " +
        "M11,8 H13 V11 H16 V13 H13 V16 H11 V13 H8 V11 H11 Z";

    private static Button ToolButton(Control glyph, string tip, Action click, double size)
    {
        var b = new Button
        {
            Content = glyph, Width = size + 10, Height = size + 10, Padding = new Thickness(0), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        };
        b.Resources["ButtonBackgroundDisabled"] = Brushes.Transparent;
        // a glyph keeps its own colour, so it fades where a text button's label would grey
        b.PropertyChanged += (_, e) => { if (e.Property == InputElement.IsEffectivelyEnabledProperty) glyph.Opacity = b.IsEffectivelyEnabled ? 1 : 0.35; };
        ToolTip.SetTip(b, tip);
        ToolTip.SetShowOnDisabled(b, true);
        Avalonia.Automation.AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>A plugin's own web address (its manifest's <c>homepage</c>) as text to select, with a button that copies it. Not a link:
    /// it stands in the question whether to trust the plugin.</summary>
    public static Control Address(string address)
    {
        var text = new SelectableTextBlock { Text = address, FontSize = 11, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        Button? copy = null;
        copy = ToolButton(MaterialIconKind.ContentCopy, "Copy the address", async () =>
        {
            if (TopLevel.GetTopLevel(copy)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(address);
        }, 14);
        DockPanel.SetDock(copy, Avalonia.Controls.Dock.Right);
        return new DockPanel { HorizontalAlignment = HorizontalAlignment.Left, HorizontalSpacing = 4, Children = { copy, text } };
    }

    /// <summary>The bordered tile <c>PCellTrustDialog</c> draws its details in, following the theme.</summary>
    public static Border Tile(Control child)
    {
        var border = new Border
        {
            Margin = new Thickness(0, 12, 0, 0), Padding = new Thickness(10, 8),
            CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Child = child,
        };
        border.Bind(Border.BorderBrushProperty, border.GetResourceObservable("CrfTileBorderBrush", AsBrush));
        border.Bind(Border.BackgroundProperty, border.GetResourceObservable("CrfCardBrush", AsBrush));
        return border;
    }

    /// <summary>
    /// The width of a box holding about <paramref name="chars"/> characters in <paramref name="box"/>'s own font —
    /// measured, so it follows the theme's font and size rather than assuming one. Digits are the measure because
    /// they are what most plugin fields hold, and every font draws them at one width.
    /// </summary>
    public static double TypedWidth(TextBox box, int chars)
    {
        var typeface = new Typeface(box.FontFamily, box.FontStyle, box.FontWeight);
        var text = new FormattedText(new string('0', chars), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                                     typeface, box.FontSize, null);
        // The template's padding and border are not applied until the box is styled; this is what they add.
        const double Chrome = 22;
        return System.Math.Ceiling(text.Width + Chrome);
    }

    /// <summary>How wide <paramref name="combo"/> is with its longest choice shown, so choosing another moves nothing.</summary>
    public static double PickerWidth(ComboBox combo)
    {
        var typeface = new Typeface(combo.FontFamily, combo.FontStyle, combo.FontWeight);
        double widest = 0;
        foreach (object? item in combo.ItemsSource ?? System.Array.Empty<string>())
            widest = System.Math.Max(widest, new FormattedText(item as string ?? "", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, combo.FontSize, null).Width);
        // the padding, the border and the arrow the template adds
        const double Chrome = 52;
        return System.Math.Ceiling(System.Math.Max(widest, 24) + Chrome);
    }

    /// <summary>
    /// A table readout (<c>plugins.md</c> §5.2): a header row and the rows, every cell already formatted in its column's
    /// unit, numbers right-aligned. Brief 3's <c>table</c> view draws the same object.
    /// </summary>
    public static Control Table(PluginReadoutValue value)
    {
        if (!value.IsTable) return new SelectableTextBlock { Text = value.Text, FontSize = 12 };
        var grid = new Grid { ColumnSpacing = 14, RowSpacing = 2 };
        int cols = System.Math.Max(value.Columns!.Count, value.Rows!.Count == 0 ? 0 : value.Rows.Max(r => r.Count));
        for (int c = 0; c < cols; c++) grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        for (int r = 0; r <= value.Rows.Count; r++) grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (int c = 0; c < value.Columns.Count; c++)
            Put(new TextBlock { Text = value.Columns[c], FontSize = 12, FontWeight = FontWeight.SemiBold, Opacity = 0.8 }, 0, c);
        for (int r = 0; r < value.Rows.Count; r++)
            for (int c = 0; c < value.Rows[r].Count; c++)
            {
                string text = value.Rows[r][c];
                bool numeric = text.Length > 0 && (char.IsAsciiDigit(text[0]) || text[0] is '-' or '+' or '.');
                Put(new SelectableTextBlock { Text = text, FontSize = 12, HorizontalAlignment = numeric ? HorizontalAlignment.Right : HorizontalAlignment.Left }, r + 1, c);
            }
        return grid;

        void Put(Control cell, int row, int col) { Grid.SetRow(cell, row); Grid.SetColumn(cell, col); grid.Children.Add(cell); }
    }

    /// <summary>A theme resource as a brush: some keys hold a <see cref="Color"/>, which a brush property cannot take.</summary>
    public static object? AsBrush(object? value) => value is Color c ? new SolidColorBrush(c) : value;
}
