using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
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

    /// <summary>The toolbar button for one of <see cref="PluginButtonLeaf.Icons"/>, or of the plugin's own <paramref name="glyphs"/>.</summary>
    public static Button ToolButton(string icon, string tip, Action click, IReadOnlyDictionary<string, string>? glyphs = null)
    {
        if (glyphs?.GetValueOrDefault(icon) is { } own) return ToolButton(OwnGlyph(own), tip, click, 18);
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
        return ToolButton(OwnGlyph(PlaceCell), tip, click, 18);
    }

    /// <summary>SVG path data on a 24 by 24 box, filled in the toolbar's glyph colour. Drawn on that box whatever it covers, so a row of
    /// them keeps one size and one baseline.</summary>
    private static Control OwnGlyph(string data)
    {
        var path = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(data), Width = 24, Height = 24 };
        path.Bind(Avalonia.Controls.Shapes.Shape.FillProperty, path.GetResourceObservable("SystemBaseMediumColor", AsBrush));
        return new Viewbox { Width = 18, Height = 18, Child = path };
    }

    /// <summary>A toolbar tab's button: a glyph, or its title where it has none. <see cref="SetLit"/> marks the one shown.</summary>
    public static Button TabButton(string? icon, string title, Action click, IReadOnlyDictionary<string, string> glyphs)
    {
        Button b;
        if (icon is not null) b = ToolButton(icon, title, click, glyphs);
        else
        {
            b = new Button { Content = new TextBlock { Text = title, FontSize = 12 }, Padding = new Thickness(6, 3), MinWidth = 0, Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
            b.Click += (_, _) => click();
        }
        b.CornerRadius = new CornerRadius(3);
        return b;
    }

    public static void SetLit(Button b, bool lit)
    {
        if (!lit) { b.Background = Brushes.Transparent; return; }
        b.Bind(TemplatedControl.BackgroundProperty, b.GetResourceObservable("SystemAccentColor", v => v is Color c ? new SolidColorBrush(c, 0.35) : null));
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

    /// <summary>Lets every combo box under <paramref name="host"/> be as narrow as its pane: the theme's 64 px floor goes, and the text may
    /// use all but the chevron's own width, where the theme keeps a fixed 32 px clear of it.</summary>
    public static void TightCombos(Control host)
    {
        host.Resources["ComboBoxThemeMinWidth"] = 0.0;
        // the template hands the padding to the text's place, so the chevron's room is in it
        host.Styles.Add(new Style(x => x.OfType<ComboBox>()) { Setters = { new Setter(Layoutable.MinWidthProperty, 0.0), new Setter(TemplatedControl.PaddingProperty, ComboPadding) } });
        host.Styles.Add(new Style(x => x.OfType<ComboBox>().Template().OfType<PathIcon>().Name("DropDownGlyph")) { Setters = { new Setter(Layoutable.MarginProperty, new Thickness(0, 0, 6, 0)) } });
        host.Styles.Add(new Style(x => x.OfType<ComboBox>().Template().OfType<ContentControl>().Name("ContentPresenter"))
        {
            Setters = { new Setter(Grid.ColumnSpanProperty, 2) },
        });
    }

    public static readonly Thickness ComboPadding = new(8, 5, 21, 5);

    /// <summary>How wide <paramref name="text"/> is in <paramref name="like"/>'s own font.</summary>
    public static double TextWidth(TextBlock like, string text)
        => new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(like.FontFamily, like.FontStyle, like.FontWeight), like.FontSize, null).WidthIncludingTrailingWhitespace;

    /// <summary>A judged state's colour (<see cref="PluginStepStates.IsJudged"/>).</summary>
    public static Color StateColor(string state) => state switch
    {
        PluginStepStates.Good => Color.FromRgb(0x43, 0xA0, 0x47),
        PluginStepStates.Fair => Color.FromRgb(0xF2, 0xC0, 0x1E),
        PluginStepStates.Poor => Color.FromRgb(0xF5, 0x7C, 0x00),
        _                     => Color.FromRgb(0xE5, 0x39, 0x35),
    };

    /// <summary>A judged state's glyph: its shape says it too, for an eye that does not tell the colours apart.</summary>
    public static MaterialIconKind StateGlyph(string state) => state switch
    {
        PluginStepStates.Good => MaterialIconKind.CheckCircle,
        PluginStepStates.Fair => MaterialIconKind.MinusCircle,
        PluginStepStates.Poor => MaterialIconKind.AlertCircle,
        _                     => MaterialIconKind.CloseCircle,
    };

    public static string StateText(string state) => state switch
    {
        PluginStepStates.Good => "Meets its target", PluginStepStates.Fair => "Close to its target", PluginStepStates.Poor => "Short of its target", _ => "Misses its target",
    };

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
    /// unit, numbers right-aligned, a judged cell with its state's glyph. Brief 3's <c>table</c> view draws the same object. Its columns
    /// share the width there is (<see cref="PluginTableGrid"/>).
    /// </summary>
    /// <param name="widths">What the columns have needed so far, kept by the caller across replies: a column never narrows, so a value that
    /// loses a digit moves nothing.</param>
    /// <param name="tips">Tooltips for the headings and first-column cells that read these texts (<see cref="PluginParam.Tips"/>).</param>
    public static Control Table(PluginReadoutValue value, List<double>? widths = null, IReadOnlyDictionary<string, string>? tips = null)
    {
        if (!value.IsTable) return new SelectableTextBlock { Text = value.Text, FontSize = 12 };
        int cols = System.Math.Max(value.Columns!.Count, value.Rows!.Count == 0 ? 0 : value.Rows.Max(r => r.Count));
        var grid = new PluginTableGrid(cols, widths);
        for (int c = 0; c < cols; c++)
        {
            grid.Children.Add(new TextBlock { Text = c < value.Columns.Count ? value.Columns[c] : "", FontSize = 12, FontWeight = FontWeight.SemiBold, Opacity = 0.8, TextWrapping = TextWrapping.Wrap,
                                              VerticalAlignment = VerticalAlignment.Bottom });
            Explain(grid.Children[^1], c < value.Columns.Count ? value.Columns[c] : "");
        }
        for (int r = 0; r < value.Rows.Count; r++)
            for (int c = 0; c < cols; c++)
            {
                string text = c < value.Rows[r].Count ? value.Rows[r][c] : "";
                var cell = new SelectableTextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Top };
                if (value.States?[r] is { } states && c < states.Count && states[c] is { } state)
                {
                    var glyph = new MaterialIcon { Kind = StateGlyph(state), Width = 14, Height = 14, Foreground = new SolidColorBrush(StateColor(state)), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 5, 0) };
                    ToolTip.SetTip(glyph, StateText(state));
                    DockPanel.SetDock(glyph, Avalonia.Controls.Dock.Left);
                    grid.Children.Add(new DockPanel { Children = { glyph, cell } });
                }
                else grid.Children.Add(cell);
                if (c == 0) Explain(cell, text);
            }
        grid.Complete();
        grid.ClipToBounds = true;
        return grid;

        // a heading carries its unit, "Loss (dB)", which its tip need not repeat
        void Explain(Control c, string text)
        {
            if (tips is { Count: > 0 } && (tips.GetValueOrDefault(text) ?? tips.GetValueOrDefault(text.Split(" (")[0])) is { } tip) ToolTip.SetTip(c, tip);
        }
    }

    /// <summary>A quiet card: the box a group stands in, and a table that stands in none.</summary>
    public static Border Card(Control child)
    {
        var box = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 8), Child = child };
        box.Classes.Add(CardClass);
        box.Bind(Border.BorderBrushProperty, box.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        box.Bind(Border.BackgroundProperty, box.GetResourceObservable("SystemBaseLowColor", v => v is Color c ? new SolidColorBrush(c, 0.22) : null));
        return box;
    }

    public const string CardClass = "plg-card";

    /// <summary>A theme resource as a brush: some keys hold a <see cref="Color"/>, which a brush property cannot take.</summary>
    public static object? AsBrush(object? value) => value is Color c ? new SolidColorBrush(c) : value;
}
