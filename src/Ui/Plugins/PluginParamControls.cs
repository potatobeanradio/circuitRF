using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using CircuitRF.Design.Plugins;
using CircuitRF.Ui.ViewModels;

namespace CircuitRF.Ui.Plugins;

/// <summary>
/// One parameter's control, as both the action dialog and the panel draw it — built in one place
/// (<see cref="PluginParamControls.Build"/>) so the two cannot differ.
/// </summary>
public sealed class PluginParamControl(PluginParam param, Control editor, Control? trailing, int? chars, Func<string> read, Action<string> write)
{
    private bool _writing;

    public PluginParam Param { get; } = param;
    /// <summary>The input: a box, a picker, a check box — or, for a readout, the value's text.</summary>
    public Control Editor { get; } = editor;
    /// <summary>What sits beside it: the unit, or the file picker's <c>…</c>.</summary>
    public Control? Trailing { get; } = trailing;
    /// <summary>The size hint in force, already clamped; null takes the row's width.</summary>
    public int? Chars { get; } = chars;

    /// <summary>A picker's lines (<see cref="PluginParam.IsPicker"/>), set as a reply gives them; null on any other control.</summary>
    public Action<IReadOnlyList<string>>? SetLines { get; init; }

    /// <summary>Puts the reply's lines into a picker without it counting as the user's edit.</summary>
    public void FillLines(IReadOnlyList<string> lines)
    {
        _writing = true;
        try { SetLines?.Invoke(lines); } finally { _writing = false; }
    }

    /// <summary>The control's text, as <see cref="PluginParams"/> reads it.</summary>
    public string Read() => read();

    /// <summary>Puts text into the control without it counting as the user's edit.</summary>
    public void Write(string text)
    {
        _writing = true;
        try { write(text); } finally { _writing = false; }
    }

    /// <summary>The user changed the value (never raised by <see cref="Write"/>).</summary>
    public event Action<PluginParamControl>? Changed;
    internal void RaiseChanged() { if (!_writing) Changed?.Invoke(this); }

    public void SetEnabled(bool on)
    {
        Editor.IsEnabled = on;
        if (Trailing is not null) Trailing.IsEnabled = on;
    }

    /// <summary>Marks the control as holding text that cannot be sent — a class the panel styles, and the reason as a
    /// tooltip. Never anything that takes space, so nothing beside it moves.</summary>
    public void SetError(string? error)
    {
        Editor.Classes.Set(PluginParamControls.InvalidClass, error is not null);
        ToolTip.SetTip(Editor, error ?? Param.Tip);
    }

    /// <summary>
    /// Lays the control into <paramref name="grid"/>'s three columns (label, control, trailing) at
    /// <paramref name="row"/>. A size hint makes a box about that many characters wide with its unit or picker right
    /// beside it; without one the box takes the row's width and widens with the window. A picker is as wide as its widest choice needs.
    /// </summary>
    public void PlaceIn(Grid grid, int row)
    {
        double? widest = Param.IsPicker && Editor is ComboBox list ? list.Width : Param.IsTyped && Chars is { } chars && Editor is TextBox typed ? PluginUi.TypedWidth(typed, chars)
                       : Editor is ComboBox picker ? PluginUi.PickerWidth(picker) : null;
        if (widest is { } most)
        {
            var sized = Editor;
            // as wide as its hint where there is room, and narrower rather than pushing its unit out of a narrow pane
            var together = new Grid { ColumnDefinitions = { new ColumnDefinition(1, GridUnitType.Star) { MaxWidth = most }, new ColumnDefinition(GridLength.Auto) }, ColumnSpacing = 8 };
            sized.MinWidth = 0;
            together.Children.Add(sized);
            if (Trailing is not null) { Grid.SetColumn(Trailing, 1); together.Children.Add(Trailing); }
            Grid.SetRow(together, row); Grid.SetColumn(together, 1); Grid.SetColumnSpan(together, 2);
            grid.Children.Add(together);
            return;
        }
        Grid.SetRow(Editor, row); Grid.SetColumn(Editor, 1);
        grid.Children.Add(Editor);
        if (Trailing is not null) { Grid.SetRow(Trailing, row); Grid.SetColumn(Trailing, 2); grid.Children.Add(Trailing); }
    }
}

/// <summary>Builds a parameter's control from its declaration (<c>plugins.md</c> §3.1): a quantity is typed with an
/// SI prefix or an expression, a choice, substrate, technology, cell or result is a picker, a file is a box with a
/// <c>…</c> picker, a bool a check box, and a readout the plugin's value.</summary>
public static class PluginParamControls
{
    /// <summary>The class a control carries while its text cannot be sent.</summary>
    public const string InvalidClass = "plg-invalid";

    /// <summary>The unit a quantity's box shows its number in, which stands beside the box: Settings' for a frequency, else the one the
    /// declaration writes its default in ("100 pF"), else the declared base unit.</summary>
    internal static string ShownUnit(PluginParam p)
    {
        if (p.Unit == "Hz") return CircuitRF.Ui.Theming.PreferredUnits.Frequency ?? "GHz";
        foreach (var e in new[] { p.Default, p.Max, p.Min })
            if (e is { ValueKind: System.Text.Json.JsonValueKind.String } s
                && CircuitRF.Core.Expressions.Units.SplitTrailingUnit(s.GetString() ?? "", includeIdentityUnits: true).Unit is { } u && Same(u, p.Unit ?? "")) return u;
        return p.Unit ?? "";
    }

    /// <summary>That unit as a label.</summary>
    internal static string ShownUnitLabel(PluginParam p) => ShownUnit(p) is var u && u.EndsWith("Ohm", StringComparison.Ordinal) ? u.Replace("Ohm", "Ω")
        : u.Length == 2 && u[0] == 'u' ? "µ" + u[1] : PluginValueFormat.Glyph(u);

    private static bool Same(string a, string b)
        => a == b || CircuitRF.Core.Expressions.Units.BaseUnit(a) == CircuitRF.Core.Expressions.Units.BaseUnit(b);

    /// <summary>A quantity's text as the number in <paramref name="unit"/>, where the text states a unit: "120 GHz" in MHz is 120000. Any
    /// other text, such as an expression or something half typed, is shown as it is.</summary>
    internal static string InUnit(string text, string unit)
    {
        var (number, typed) = CircuitRF.Core.Expressions.Units.SplitTrailingUnit(text.Trim(), includeIdentityUnits: true);
        if (typed is null || !Same(typed, unit) || !Number(number, out double v)) return text;
        if (unit.EndsWith("Hz", StringComparison.Ordinal) && !FreqUnitHelper.Units.Contains(typed)) return text;
        // fifteen digits: 120.3 GHz in MHz is 120300, not the last bit of a product
        return typed == unit ? number : Scaled(v * CircuitRF.Core.Expressions.Units.SuffixScale(typed) / CircuitRF.Core.Expressions.Units.SuffixScale(unit));
    }

    private static string Scaled(double v) => v.ToString("G15", CultureInfo.InvariantCulture);

    /// <summary>A quantity's stored text as its box shows it: a bare number, which is in the declared unit, given that unit first.</summary>
    internal static string Shown(PluginParam p, string text)
        => InUnit(Number(text.Trim(), out _) ? $"{text.Trim()} {p.Unit}" : text, ShownUnit(p));

    /// <summary>What a quantity's box sends: its number, or arithmetic on numbers, in <paramref name="unit"/>. Text that states a unit, or names a
    /// variable (which already is a frequency), is sent as it is.</summary>
    internal static string WithUnit(string text, string unit)
    {
        string t = text.Trim();
        if (t.Length == 0 || CircuitRF.Core.Expressions.Units.SplitTrailingUnit(t, includeIdentityUnits: true).Item2 is not null) return t;
        if (Number(t, out _)) return $"{t} {unit}";
        return System.Text.RegularExpressions.Regex.IsMatch(t, @"(?<![\d.])[A-Za-z_]") ? t : $"({t}) {unit}";
    }

    private static bool Number(string t, out double v) => double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out v);

    /// <summary>
    /// A slider (DOH-1): a <c>quantity</c> or <c>real</c> over [min, max], its value beside it. The value keeps one number of decimals and one
    /// width, so nothing moves as it changes; double-clicking it types one in place — Enter or a click elsewhere takes it, Escape does not.
    /// </summary>
    private static (Control Editor, Control Trailing, Func<string> Read, Action<string> Write) Slider(PluginParam p, string initial, Action changed)
    {
        bool quantity = p.Kind == PluginParamKind.Quantity;
        double Bound(System.Text.Json.JsonElement? e)
            => e is not { } v ? 0
             : v.ValueKind == System.Text.Json.JsonValueKind.Number ? v.GetDouble()
             : PluginParams.EvaluateQuantity(v.GetString() ?? "", p.Unit ?? "", null).Value ?? 0;
        double? Parse(string t) => quantity ? PluginParams.EvaluateQuantity(t, p.Unit ?? "", null).Value : Number(t, out double d) ? d : null;

        double min = Bound(p.Min), max = Bound(p.Max), step = p.SliderStep is > 0 and var given ? given : 0;
        var slider = new PluginSlider(min, max, step)
        {
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center, MinWidth = 50,
        };
        slider.Value = Parse(initial) ?? min;

        string unit = quantity ? ShownUnit(p) : "";
        double scale = quantity ? CircuitRF.Core.Expressions.Units.SuffixScale(unit) : 1;
        // as many decimals as the step has, or three figures of the range
        double finest = (step > 0 ? step : (max - min) / 1000) / scale;
        int decimals = 0;
        while (decimals < 9 && Math.Abs(finest * Math.Pow(10, decimals) - Math.Round(finest * Math.Pow(10, decimals))) > 1e-6 * finest * Math.Pow(10, decimals)) decimals++;
        if (step == 0) decimals = Math.Min(decimals, Math.Max(0, (int)Math.Ceiling(-Math.Log10(finest))));
        string label = quantity ? ShownUnitLabel(p) : p.Unit is { Length: > 0 } u ? PluginValueFormat.Glyph(u) : "";
        // a value typed between two steps is shown with the figures it needs, up to two more, which the width allows for
        string Fixed(double v, int d) => (v / scale).ToString("F" + d.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        string Bare(double v)
        {
            int d = decimals;
            while (step > 0 && d < decimals + 2 && Math.Abs(double.Parse(Fixed(v, d), CultureInfo.InvariantCulture) * scale - v) > 1e-6 * step) d++;
            return Fixed(v, d);
        }
        string Said(double v) => label.Length == 0 ? Bare(v) : $"{Bare(v)} {label}";

        var shown = new TextBlock { FontSize = 12, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Text = Said(slider.Value) };
        var typed = new TextBox { FontSize = 12, Padding = new Thickness(3, 1), MinWidth = 0, MinHeight = 0, IsVisible = false, TextAlignment = TextAlignment.Right,
                                  VerticalAlignment = VerticalAlignment.Center, Name = SliderEntryName };
        var box = new Panel { Background = Brushes.Transparent, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Ibeam), Children = { shown, typed },
                              MinHeight = 24, Width = Math.Max(PluginUi.TextWidth(shown, Said(min)), PluginUi.TextWidth(shown, Said(max))) + (step > 0 ? PluginUi.TextWidth(shown, decimals > 0 ? "00" : ".00") : 0) + 10 };
        ToolTip.SetTip(box, "Double-click to type a value");
        shown.Margin = new Thickness(0, 0, 4, 0);
        slider.ValueChanged += (_, _) => { shown.Text = Said(slider.Value); changed(); };

        void Close(bool take)
        {
            if (!typed.IsVisible) return;
            string t = (typed.Text ?? "").Trim();
            typed.IsVisible = false;      // first: hiding it takes its focus, which would close it again
            shown.Opacity = 1;
            if (!take || Parse(quantity ? WithUnit(t, unit) : t) is not { } v) return;
            slider.Set(v);
        }
        box.DoubleTapped += (_, e) =>
        {
            e.Handled = true;
            if (typed.IsVisible || !slider.IsEffectivelyEnabled) return;
            typed.Text = Bare(slider.Value);
            typed.IsVisible = true;
            shown.Opacity = 0;
            typed.Focus();
            typed.SelectAll();
        };
        typed.KeyDown += (_, e) =>
        {
            if (e.Key is not (Avalonia.Input.Key.Enter or Avalonia.Input.Key.Escape)) return;
            Close(e.Key == Avalonia.Input.Key.Enter);
            slider.Focus();
            e.Handled = true;
        };
        // Its own context menu takes the focus too, and must not close it.
        typed.LostFocus += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!typed.IsKeyboardFocusWithin && typed.ContextFlyout?.IsOpen != true) Close(true);
        }, Avalonia.Threading.DispatcherPriority.Background);
        // A press on something that takes no focus, a plot or a pane, is a click elsewhere as well.
        void Elsewhere(object? _, Avalonia.Input.PointerPressedEventArgs e)
        {
            if (typed.IsVisible && e.Source is Visual v && v != box && !Avalonia.VisualTree.VisualExtensions.IsVisualAncestorOf(box, v)) Close(true);
        }
        TopLevel? top = null;
        box.AttachedToVisualTree += (_, _) => { top = TopLevel.GetTopLevel(box); top?.AddHandler(Avalonia.Input.InputElement.PointerPressedEvent, Elsewhere, Avalonia.Interactivity.RoutingStrategies.Tunnel); };
        box.DetachedFromVisualTree += (_, _) => { top?.RemoveHandler(Avalonia.Input.InputElement.PointerPressedEvent, Elsewhere); top = null; };

        // twelve figures: a snapped 0.3 is 0.3, not the last bit of a sum
        return (slider, box, () => slider.Value.ToString("G12", CultureInfo.InvariantCulture), t => { if (Parse(t) is { } v) slider.Set(v); });
    }

    /// <summary>The name of a slider's in-place entry — what a harness types into.</summary>
    public const string SliderEntryName = "PluginSliderEntry";

    /// <param name="chars">The size hint in force here — a panel leaf's own, else the declaration's — or null.</param>
    /// <param name="host">The window a file picker opens from.</param>
    /// <param name="context">Where values resolve — a table marks its cells with it, and a document parameter's relative
    /// path is written against its <see cref="PluginParamContext.DocumentPath"/>. Null resolves in the workspace alone.</param>
    public static PluginParamControl Build(PluginParam p, string? workspaceDir, string initial, int? chars, Func<TopLevel?> host,
                                           Func<PluginParamContext>? context = null)
    {
        context ??= () => new PluginParamContext(workspaceDir);
        PluginParamControl? made = null;
        void Changed() => made?.RaiseChanged();

        Control editor;
        Control? trailing = null;
        Func<string> read;
        Action<string> write;
        Action<IReadOnlyList<string>>? setLines = null;

        switch (p.Kind)
        {
            case PluginParamKind.Int when p.IsPicker:
            {
                // its width is the hint's, not the lines', so a new list moves nothing beside it
                var combo = new ComboBox { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Left, Width = PluginUi.TypedWidth(new TextBox { FontSize = 12 }, chars ?? 24) + 20, PlaceholderText = "none" };
                IReadOnlyList<string> lines = [];
                string kept = initial;
                void Show()
                {
                    combo.SelectedIndex = int.TryParse(kept, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n >= 1 && n <= lines.Count ? n - 1 : -1;
                    ToolTip.SetTip(combo, combo.SelectedItem as string ?? p.Tip);
                }
                bool filling = false;
                combo.SelectionChanged += (_, _) =>
                {
                    if (filling || combo.SelectedIndex < 0) return;
                    kept = (combo.SelectedIndex + 1).ToString(CultureInfo.InvariantCulture);
                    Changed();
                };
                setLines = given =>
                {
                    if (given.SequenceEqual(lines)) return;
                    filling = true;
                    lines = given;
                    combo.ItemsSource = lines;
                    Show();
                    filling = false;
                };
                read = () => kept;
                write = t => { filling = true; kept = t; Show(); filling = false; };
                editor = combo;
                break;
            }
            case PluginParamKind.Quantity or PluginParamKind.Real when p.IsSlider:
            {
                (editor, trailing, read, write) = Slider(p, initial, Changed);
                break;
            }
            case PluginParamKind.Bool:
            {
                var box = new CheckBox { IsChecked = initial == "true" };
                box.IsCheckedChanged += (_, _) => Changed();
                read = () => box.IsChecked == true ? "true" : "false";
                write = t => box.IsChecked = t.Trim().ToLowerInvariant() is "true" or "1" or "yes" or "on";
                editor = box;
                break;
            }
            case PluginParamKind.Choice:
            case PluginParamKind.Substrate:
            case PluginParamKind.Technology when !p.Anywhere:
            case PluginParamKind.Cell:
            case PluginParamKind.Result:
            {
                IReadOnlyList<string> items = PluginParams.ChoicesFor(p, workspaceDir)!, only = ["*"], shown = items;
                var combo = new ComboBox { ItemsSource = items, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Stretch };
                combo.SelectedItem = items.Contains(initial) ? initial : items.FirstOrDefault();
                if (items.Count == 0) combo.PlaceholderText = workspaceDir is null ? "needs an open workspace" : "none in this workspace";
                bool filling = false;
                combo.SelectionChanged += (_, _) => { if (!filling) Changed(); };
                read = () => combo.SelectedItem as string ?? "";
                // the options a reply names, and always the one chosen; the control stays as wide as its widest
                void Narrow(string? chosen)
                {
                    var now = PluginParams.Offered(items, only, chosen);
                    filling = true;
                    if (!now.SequenceEqual(shown)) { shown = now; combo.ItemsSource = now; }
                    combo.SelectedItem = chosen;
                    filling = false;
                }
                write = t => { if (items.Contains(t) && t != combo.SelectedItem as string) { Narrow(t); Changed(); } };
                if (p.Kind == PluginParamKind.Choice)
                    setLines = given => { if (!given.SequenceEqual(only)) { only = given; Narrow(combo.SelectedItem as string); } };
                editor = combo;
                break;
            }
            case PluginParamKind.Technology:   // from anywhere: the workspace's, circuitRF's own, or any file
            case PluginParamKind.Device:
            {
                // X8 (DOH-6b): the workspace's models, device cells and kit devices; "…" picks a model anywhere, and
                // "none" sends null. A value that is not a choice (a model outside the workspace) is kept as one.
                bool tech = p.Kind == PluginParamKind.Technology;
                string None = p.NoneText ?? "none";
                List<string> items = tech && !p.Optional ? [] : [None];
                items.AddRange(PluginParams.ChoicesFor(p, workspaceDir)!);
                if (initial.Length > 0 && !items.Contains(initial)) items.Add(initial);
                var combo = new ComboBox { ItemsSource = items, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Stretch };
                combo.SelectedItem = initial.Length > 0 ? initial : None;
                combo.SelectionChanged += (_, _) => Changed();
                void Put(string t)
                {
                    if (t.Length > 0 && !items.Contains(t)) { items.Add(t); combo.ItemsSource = null; combo.ItemsSource = items; }
                    combo.SelectedItem = t.Length > 0 ? t : None;
                }
                var pick = new Button { Content = "…", FontSize = 12, Padding = new Thickness(8, 2) };
                pick.Click += async (_, _) =>
                {
                    if (host()?.StorageProvider is not { } storage) return;
                    var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
                    {
                        AllowMultiple = false,
                        FileTypeFilter = [tech ? new FilePickerFileType("Technology") { Patterns = ["*.ctech"] } : new FilePickerFileType("Composed model") { Patterns = ["*.cmodel"] }],
                    });
                    if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) Put(path);
                };
                read = () => combo.SelectedItem as string is { } s && s != None ? s : "";
                write = Put;
                editor = combo;
                trailing = pick;
                break;
            }
            case PluginParamKind.Table:
            {
                // X2: the rows themselves. Its label stands above it (the window lays it out full width).
                var table = new PluginTableEditor(p, initial, context);
                table.Changed += Changed;
                read = () => table.Text;
                write = table.SetText;
                editor = table;
                break;
            }
            case PluginParamKind.Document:
            {
                // X1: another document of this plugin's type, kept as a path relative to the document it is in so the
                // pair can be moved together. The box takes a typed path too; empty refers to nothing.
                var box = new TextBox { Text = initial, FontSize = 12, PlaceholderText = "none" };
                var pick = new Button { Content = "…", FontSize = 12, Padding = new Thickness(8, 2) };
                pick.Click += async (_, _) =>
                {
                    if (host()?.StorageProvider is not { } storage) return;
                    var ctx = context();
                    string ext = ctx.Manifest?.Document?.Extension ?? "";
                    var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
                    {
                        AllowMultiple = false,
                        FileTypeFilter = ext.Length == 0 ? null : [new FilePickerFileType(ctx.Manifest!.Document!.Name) { Patterns = ["*" + ext] }],
                    });
                    if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
                    string from = ctx.DocumentPath is { } dp ? System.IO.Path.GetDirectoryName(dp)! : ctx.WorkspaceDir ?? "";
                    box.Text = from.Length > 0 ? System.IO.Path.GetRelativePath(from, path) : path;
                };
                box.TextChanged += (_, _) => Changed();
                read = () => box.Text ?? "";
                write = t => box.Text = t;
                editor = box;
                trailing = pick;
                break;
            }
            case PluginParamKind.File:
            {
                var box = new TextBox { Text = initial, FontSize = 12 };
                var pick = new Button { Content = "…", FontSize = 12, Padding = new Thickness(8, 2) };
                pick.Click += async (_, _) =>
                {
                    if (host()?.StorageProvider is not { } storage) return;
                    var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
                    {
                        AllowMultiple = false,
                        FileTypeFilter = p.Extensions.Count == 0 ? null :
                            [new FilePickerFileType(string.Join(", ", p.Extensions)) { Patterns = [.. p.Extensions.Select(e => "*" + (e.StartsWith('.') ? e : "." + e))] }],
                    });
                    if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) box.Text = path;
                };
                box.TextChanged += (_, _) => Changed();
                read = () => box.Text ?? "";
                write = t => box.Text = t;
                editor = box;
                trailing = pick;
                break;
            }
            case PluginParamKind.Readout:
            {
                var value = new SelectableTextBlock { Text = "—", FontSize = 12, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center };
                read = () => value.Text ?? "";
                write = t => value.Text = t;
                editor = value;
                break;
            }
            case PluginParamKind.Quantity:
            {
                // the number alone, in the unit that stands beside the box
                string unit = ShownUnit(p), given = initial, shown = Shown(p, initial);
                var box = new TextBox { Text = shown, FontSize = 12 };
                box.TextChanged += (_, _) => Changed();
                // "120 GHz" typed whole is taken as it says, and shown as the number once the box is left
                box.LostFocus += (_, _) => { string t = box.Text ?? ""; if (InUnit(t, unit) is var n && n != t) { given = t; shown = n; box.Text = n; } };
                read = () => box.Text is var t && t == shown ? given : WithUnit(t ?? "", unit);
                write = t => { given = t; shown = Shown(p, t); box.Text = shown; };
                editor = box;
                trailing = new TextBlock { Text = ShownUnitLabel(p), FontSize = 12, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, MinWidth = 28 };
                break;
            }
            default:
            {
                var box = new TextBox { Text = initial, FontSize = 12 };
                box.TextChanged += (_, _) => Changed();
                read = () => box.Text ?? "";
                write = t => box.Text = t;
                editor = box;
                break;
            }
        }

        made = new PluginParamControl(p, editor, trailing,
            p.IsTyped && chars is { } c ? Math.Clamp(c, PluginParam.CharsMin, PluginParam.CharsMax) : null, read, write) { SetLines = setLines };
        return made;
    }
}
