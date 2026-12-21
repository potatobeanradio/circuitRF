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
        ToolTip.SetTip(Editor, error);
    }

    /// <summary>
    /// Lays the control into <paramref name="grid"/>'s three columns (label, control, trailing) at
    /// <paramref name="row"/>. A size hint makes a box about that many characters wide with its unit or picker right
    /// beside it; without one the box takes the row's width and widens with the window.
    /// </summary>
    public void PlaceIn(Grid grid, int row)
    {
        if (Param.IsTyped && Chars is { } chars && Editor is TextBox sized)
        {
            sized.Width = PluginUi.TypedWidth(sized, chars);
            sized.HorizontalAlignment = HorizontalAlignment.Left;
            var together = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            together.Children.Add(sized);
            if (Trailing is not null) together.Children.Add(Trailing);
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

    /// <summary>A frequency's text as the number in <paramref name="unit"/>, where the text states a unit: "120 GHz" in MHz is 120000. Any
    /// other text, such as an expression or something half typed, is shown as it is.</summary>
    internal static string InUnit(string text, string unit)
    {
        var (number, typed) = CircuitRF.Core.Expressions.Units.SplitTrailingUnit(text.Trim(), includeIdentityUnits: true);
        if (typed is null || !FreqUnitHelper.Units.Contains(typed) || !Number(number, out double v)) return text;
        // fifteen digits: 120.3 GHz in MHz is 120300, not the last bit of a product
        return (v * FreqUnitHelper.Multiplier(typed) / FreqUnitHelper.Multiplier(unit)).ToString("G15", CultureInfo.InvariantCulture);
    }

    /// <summary>What a frequency box sends: its number, or arithmetic on numbers, in <paramref name="unit"/>. Text that states a unit, or names a
    /// variable (which already is a frequency), is sent as it is.</summary>
    internal static string WithUnit(string text, string unit)
    {
        string t = text.Trim();
        if (t.Length == 0 || CircuitRF.Core.Expressions.Units.SplitTrailingUnit(t, includeIdentityUnits: true).Item2 is not null) return t;
        if (Number(t, out _)) return $"{t} {unit}";
        return System.Text.RegularExpressions.Regex.IsMatch(t, @"(?<![\d.])[A-Za-z_]") ? t : $"({t}) {unit}";
    }

    private static bool Number(string t, out double v) => double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out v);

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

        switch (p.Kind)
        {
            case PluginParamKind.Quantity or PluginParamKind.Real when p.IsSlider:
            {
                // DOH-1: a slider over [min, max], its value shown beside it at a fixed width so nothing moves as it
                // changes. The text sent is the bare number in base SI, which reads back exactly.
                double Bound(System.Text.Json.JsonElement? e)
                    => e is not { } v ? 0
                     : v.ValueKind == System.Text.Json.JsonValueKind.Number ? v.GetDouble()
                     : PluginParams.EvaluateQuantity(v.GetString() ?? "", p.Unit ?? "", null).Value ?? 0;
                double? Parse(string t) => p.Kind == PluginParamKind.Quantity
                    ? PluginParams.EvaluateQuantity(t, p.Unit ?? "", null).Value
                    : double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) ? d : null;
                var slider = new Slider
                {
                    Minimum = Bound(p.Min), Maximum = Bound(p.Max), HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Center, MinWidth = 120,
                };
                if (p.SliderStep is > 0 and var step) { slider.SmallChange = step; slider.TickFrequency = step; slider.IsSnapToTickEnabled = true; }
                slider.Value = Parse(initial) ?? slider.Minimum;
                var shown = new TextBlock { FontSize = 12, MinWidth = 72, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                void Show() => shown.Text = PluginValueFormat.ControlText(p, System.Text.Json.Nodes.JsonValue.Create(slider.Value))
                                            .Replace("Ohm", "Ω") + (p.Kind == PluginParamKind.Real && p.Unit is { Length: > 0 } u ? " " + PluginValueFormat.Glyph(u) : "");
                Show();
                slider.ValueChanged += (_, _) => { Show(); Changed(); };
                read = () => slider.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                write = t => { if (Parse(t) is { } v) slider.Value = v; };
                editor = slider;
                trailing = shown;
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
            case PluginParamKind.Technology:
            case PluginParamKind.Cell:
            case PluginParamKind.Result:
            {
                IReadOnlyList<string> items = PluginParams.ChoicesFor(p, workspaceDir)!;
                var combo = new ComboBox { ItemsSource = items, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Stretch };
                combo.SelectedItem = items.Contains(initial) ? initial : items.FirstOrDefault();
                if (items.Count == 0) combo.PlaceholderText = workspaceDir is null ? "needs an open workspace" : "none in this workspace";
                combo.SelectionChanged += (_, _) => Changed();
                read = () => combo.SelectedItem as string ?? "";
                write = t => { if (items.Contains(t)) combo.SelectedItem = t; };
                editor = combo;
                break;
            }
            case PluginParamKind.Device:
            {
                // X8 (DOH-6b): the workspace's models, device cells and kit devices; "…" picks a model anywhere, and
                // "none" sends null. A value that is not a choice (a model outside the workspace) is kept as one.
                const string None = "none";
                var items = new List<string> { None };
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
                        FileTypeFilter = [new FilePickerFileType("Composed model") { Patterns = ["*.cmodel"] }],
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
            case PluginParamKind.Quantity when p.Unit == "Hz":
            {
                // the number alone, in the unit Settings asks for, which stands beside the box
                string unit = CircuitRF.Ui.Theming.PreferredUnits.Frequency ?? "GHz";
                string given = initial, shown = InUnit(Stated(initial), unit);
                // a bare number that circuitRF or a document gives is in hertz
                static string Stated(string t) => Number(t.Trim(), out _) ? t.Trim() + " Hz" : t;
                var box = new TextBox { Text = shown, FontSize = 12 };
                box.TextChanged += (_, _) => Changed();
                // "120 GHz" typed whole is taken as it says, and shown as the number once the box is left
                box.LostFocus += (_, _) => { string t = box.Text ?? ""; if (InUnit(t, unit) is var n && n != t) { given = t; shown = n; box.Text = n; } };
                read = () => box.Text is var t && t == shown ? given : WithUnit(t ?? "", unit);
                write = t => { given = t; shown = InUnit(Stated(t), unit); box.Text = shown; };
                editor = box;
                trailing = new TextBlock { Text = unit, FontSize = 12, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, MinWidth = 28 };
                break;
            }
            default:
            {
                var box = new TextBox { Text = initial, FontSize = 12 };
                box.TextChanged += (_, _) => Changed();
                read = () => box.Text ?? "";
                write = t => box.Text = t;
                editor = box;
                if (p.Kind == PluginParamKind.Quantity)
                    trailing = new TextBlock { Text = PluginValueFormat.Glyph(p.Unit!), FontSize = 12, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, MinWidth = 28 };
                break;
            }
        }

        made = new PluginParamControl(p, editor, trailing,
            p.IsTyped && chars is { } c ? Math.Clamp(c, PluginParam.CharsMin, PluginParam.CharsMax) : null, read, write);
        return made;
    }
}
