using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using CircuitRF.Design.Plugins;
using CircuitRF.Ui.Converters;
using CircuitRF.Ui.Messages;
using Material.Icons;
using Material.Icons.Avalonia;

namespace CircuitRF.Ui.Plugins;

/// <summary>
/// A <c>table</c> parameter's control (X2, DOH-3): its rows of typed cells, each column drawn as that kind's own control
/// would be, and Add, Remove, Up, Down and Copy acting on the selected row — there always is one. A quantity's column is headed with the
/// unit its cells are numbers in. The columns share the pane's width in proportion to what they hold; in a pane
/// too narrow for them each row becomes its cells one after another, each under its own label, on as many lines as they need. Each row ends in the icon of what is
/// wrong with it — a cell circuitRF cannot send, or a message the plugin addressed to the row — and the line beside the buttons (<see cref="Bar"/>) says the
/// selected row's, or the first there is. The cell itself is marked as a refused field is. Its value is the table's text
/// (<see cref="PluginParams.TableText"/>); <see cref="Changed"/> fires on any edit, never on <see cref="SetText"/>.
/// </summary>
public sealed class PluginTableEditor : StackPanel
{
    private const double IconWidth = 14;
    public const int DefaultChars = 8;

    private readonly PluginParam _param;
    private readonly Func<PluginParamContext> _context;
    private readonly Grid _grid = new() { ColumnSpacing = 4, RowSpacing = 3 };
    private readonly TextBlock _said = new() { FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.85, Margin = new Thickness(6, 0, 0, 0) };
    private readonly Button _add, _remove, _up, _down, _copy;
    private readonly List<List<string>> _rows = [];
    private readonly List<(Control[] Cells, TextBlock Number, MaterialIcon Icon)> _drawn = [];
    private IReadOnlyList<PluginMessage> _pluginMessages = [];
    private int _selected = -1;
    private bool _writing;

    public PluginTableEditor(PluginParam param, string text, Func<PluginParamContext> context)
    {
        _param = param;
        _context = context;
        Spacing = 4;
        Children.Add(_grid);
        PluginUi.TightCombos(this);
        _add = Small(MaterialIconKind.Plus, "Add a row");
        _copy = Small(MaterialIconKind.ContentCopy, "Copy the row");
        _up = Small(MaterialIconKind.ChevronUp, "Move the row up");
        _down = Small(MaterialIconKind.ChevronDown, "Move the row down");
        _remove = Small(MaterialIconKind.Delete, "Remove the row");
        _add.Click += (_, _) => Edit(() => { var row = Columns.Select(PluginParams.DefaultText).ToList(); int at = _selected >= 0 ? _selected + 1 : _rows.Count; _rows.Insert(at, row); _selected = at; });
        _remove.Click += (_, _) => Edit(() => { if (_selected < 0) return; _rows.RemoveAt(_selected); _selected = Math.Min(_selected, _rows.Count - 1); });
        _up.Click += (_, _) => Edit(() => { if (_selected <= 0) return; (_rows[_selected - 1], _rows[_selected]) = (_rows[_selected], _rows[_selected - 1]); _selected--; });
        _down.Click += (_, _) => Edit(() => { if (_selected < 0 || _selected >= _rows.Count - 1) return; (_rows[_selected + 1], _rows[_selected]) = (_rows[_selected], _rows[_selected + 1]); _selected++; });
        _copy.Click += (_, _) => Edit(() => { if (_selected < 0) return; _rows.Insert(_selected + 1, [.. _rows[_selected]]); _selected++; });
        SizeChanged += (_, e) => Fit(e.NewSize.Width);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { _add, _copy, _up, _down, _remove } };
        DockPanel.SetDock(buttons, Avalonia.Controls.Dock.Left);
        Bar = new DockPanel { Children = { buttons, _said } };
        SetText(text);
    }

    /// <summary>The row buttons and what a row says, for whoever draws the table's label to put on the label's own row.</summary>
    public Control Bar { get; }

    private IReadOnlyList<PluginParam> Columns => _param.Columns ?? [];

    /// <summary>The user changed the table.</summary>
    public event Action? Changed;

    /// <summary>The table's text, as <see cref="PluginParams"/> reads it.</summary>
    public string Text => PluginParams.TableText(_rows);

    /// <summary>The selected row, 0-based, or -1 — what a snapshot or a test sets.</summary>
    public int SelectedRow { get => _selected; set { _selected = value; Mark(); } }

    /// <summary>Shows <paramref name="text"/> without it counting as an edit (an undo, a reply's <c>set</c>).</summary>
    public void SetText(string text)
    {
        if (text == Text && _drawn.Count == _rows.Count && _drawn.Count > 0) return;
        _rows.Clear();
        _rows.AddRange(PluginParams.TableRows(text) ?? []);
        _selected = Math.Clamp(_selected, Math.Min(0, _rows.Count - 1), _rows.Count - 1);
        Rebuild();
    }

    /// <summary>The plugin's messages for this table's rows, from the last reply (<c>param</c> and <c>row</c>).</summary>
    public void SetPluginMessages(IReadOnlyList<PluginMessage> messages)
    {
        _pluginMessages = messages.Where(m => m.Param == _param.Name && m.Row is not null).ToList();
        Mark();
    }

    private void Edit(Action change)
    {
        change();
        Rebuild();
        Changed?.Invoke();
    }

    private void Rebuild()
    {
        _writing = true;
        try
        {
            _grid.Children.Clear();
            _grid.ColumnDefinitions.Clear();
            _grid.RowDefinitions.Clear();
            _drawn.Clear();
            _grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));             // row number
            if (_stacked) _grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            else foreach (var col in Columns)
                _grid.ColumnDefinitions.Add(col.Kind == PluginParamKind.Bool ? new ColumnDefinition(GridLength.Auto)
                    : new ColumnDefinition(Weight(col), GridUnitType.Star) { MaxWidth = Weight(col) * 1.6 });
            _grid.RowSpacing = _stacked ? 10 : 3;
            int last = _grid.ColumnDefinitions.Count;
            _grid.ColumnDefinitions.Add(new ColumnDefinition(IconWidth, GridUnitType.Pixel));   // always reserved
            for (int r = 0; r <= _rows.Count; r++) _grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

            if (!_stacked) for (int c = 0; c < Columns.Count; c++) Put(Head(Columns[c]), 0, c + 1);

            for (int r = 0; r < _rows.Count; r++)
            {
                int row = r;
                var number = new TextBlock { Text = (r + 1).ToString(CultureInfo.InvariantCulture), FontSize = 11, MinWidth = 12, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center, Cursor = new Cursor(StandardCursorType.Hand) };
                number.PointerPressed += (_, _) => { _selected = row; Mark(); };
                Put(number, r + 1, 0);
                var cells = new Control[Columns.Count];
                var line = new WrapPanel { ItemSpacing = 6, LineSpacing = 4 };
                if (_stacked) Put(line, r + 1, 1);
                for (int c = 0; c < Columns.Count; c++)
                {
                    while (_rows[r].Count < Columns.Count) _rows[r].Add(PluginParams.DefaultText(Columns[_rows[r].Count]));
                    cells[c] = Cell(Columns[c], row, c);
                    cells[c].GotFocus += (_, _) => { if (_selected != row) { _selected = row; Mark(); } };
                    if (!_stacked) { Put(cells[c], r + 1, c + 1); continue; }
                    if (Columns[c].Kind != PluginParamKind.Bool) cells[c].Width = Weight(Columns[c]);
                    line.Children.Add(new StackPanel { Spacing = 1, Children = { Head(Columns[c]), cells[c] } });
                }
                var icon = new MaterialIcon { Width = 13, Height = 13, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
                Put(icon, r + 1, last);
                _drawn.Add((cells, number, icon));
            }
        }
        finally { _writing = false; }
        Mark();

        static TextBlock Head(PluginParam col)
        {
            var head = new TextBlock { Text = HeadText(col), FontSize = 11, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Bottom };
            ToolTip.SetTip(head, col.Tip);
            return head;
        }
        void Put(Control control, int row, int col) { Grid.SetRow(control, row); Grid.SetColumn(control, col); _grid.Children.Add(control); }
    }

    private Control Cell(PluginParam col, int row, int c)
    {
        string text = _rows[row][c];
        switch (col.Kind)
        {
            case PluginParamKind.Bool:
            {
                var box = new CheckBox { MinWidth = 0, IsChecked = text.Trim().ToLowerInvariant() is "true" or "1" or "yes" or "on", VerticalAlignment = VerticalAlignment.Center };
                box.IsCheckedChanged += (_, _) => CellChanged(row, c, box.IsChecked == true ? "true" : "false");
                return box;
            }
            case PluginParamKind.Choice:
            {
                var combo = new ComboBox { ItemsSource = col.Options, FontSize = 12, MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
                combo.SelectedItem = col.Options.Contains(text) ? text : null;
                combo.SelectionChanged += (_, _) => CellChanged(row, c, combo.SelectedItem as string ?? "");
                return combo;
            }
            default:
            {
                var box = new TextBox { FontSize = 12, MinWidth = 0, Padding = new Thickness(5, 5, 3, 5) };
                if (col.Kind != PluginParamKind.Quantity)
                {
                    box.Text = text;
                    box.TextChanged += (_, _) => CellChanged(row, c, box.Text ?? "");
                    return box;
                }
                // the number in the unit that heads the column; the row keeps its text as it was given until it is edited
                string unit = PluginParamControls.ShownUnit(col), shown = PluginParamControls.Shown(col, text);
                box.Text = shown;
                box.TextChanged += (_, _) => { if (box.Text != shown) { shown = box.Text ?? ""; CellChanged(row, c, PluginParamControls.WithUnit(shown, unit)); } };
                box.LostFocus += (_, _) => { if (PluginParamControls.InUnit(box.Text ?? "", unit) is var n && n != box.Text) { shown = n; box.Text = n; } };
                return box;
            }
        }
    }

    private static string HeadText(PluginParam col)
        => col.Kind == PluginParamKind.Quantity ? $"{col.DisplayLabel} ({PluginParamControls.ShownUnitLabel(col)})" : col.DisplayLabel;

    /// <summary>What a column needs: its longest option with the chevron, or as many characters as it holds, and its heading's longest word.</summary>
    private static double Weight(PluginParam col)
    {
        double head = HeadText(col).Split(' ').Max(w => PluginUi.TextWidth(new TextBlock { FontSize = 11 }, w)) + 2;
        var like = new TextBlock { FontSize = 12 };
        double cell = col.Kind switch
        {
            PluginParamKind.Bool   => 20,
            PluginParamKind.Choice => col.Options.Max(o => PluginUi.TextWidth(like, o)) + PluginUi.ComboPadding.Left + PluginUi.ComboPadding.Right + 3,
            _ => PluginUi.TextWidth(like, new string('0', Math.Clamp(col.Chars ?? DefaultChars, PluginParam.CharsMin, PluginParam.CharsMax))) + 13,
        };
        return Math.Ceiling(Math.Max(head, cell));
    }

    private bool _stacked;

    /// <summary>Whether the columns no longer fit side by side; drawn again only when that changes.</summary>
    private void Fit(double width)
    {
        double need = Columns.Sum(Weight) + 12 + IconWidth + (Columns.Count + 1) * _grid.ColumnSpacing;
        if (width < 1 || need > width == _stacked) return;
        _stacked = need > width;
        Avalonia.Threading.Dispatcher.UIThread.Post(Rebuild);
    }

    private void CellChanged(int row, int c, string text)
    {
        if (_writing || row >= _rows.Count || _rows[row][c] == text) return;
        _rows[row][c] = text;
        Mark();
        Changed?.Invoke();
    }

    /// <summary>Marks the selected row, each cell that cannot be sent, and each row's message — circuitRF's own refusal
    /// first, else the plugin's most severe message for that row.</summary>
    private void Mark()
    {
        var errors = PluginParams.TableErrors(_param, Text, _context());
        _remove.IsEnabled = _up.IsEnabled = _down.IsEnabled = _copy.IsEnabled = _selected >= 0;
        _up.IsEnabled &= _selected > 0;
        _down.IsEnabled &= _selected >= 0 && _selected < _rows.Count - 1;
        _add.IsEnabled = _param.MaxRows is not { } max || _rows.Count < max;
        _remove.IsEnabled &= _param.MinRows is not { } min || _rows.Count > min;
        _copy.IsEnabled &= _add.IsEnabled;

        string? selectedSays = null, firstSays = null;
        for (int r = 0; r < _drawn.Count; r++)
        {
            var (cells, number, icon) = _drawn[r];
            number.FontWeight = r == _selected ? FontWeight.Bold : FontWeight.Normal;
            number.Opacity = r == _selected ? 1 : 0.6;
            for (int c = 0; c < cells.Length; c++)
            {
                var why = errors.FirstOrDefault(e => e.Row == r + 1 && e.Column == Columns[c].Name)?.Message;
                cells[c].Classes.Set(PluginParamControls.InvalidClass, why is not null);
                ToolTip.SetTip(cells[c], why);
            }
            var own = errors.FirstOrDefault(e => e.Row == r + 1);
            var theirs = _pluginMessages.Where(m => m.Row == r + 1)
                                        .OrderBy(m => m.Severity switch { "error" => 0, "warning" => 1, _ => 2 }).FirstOrDefault();
            (MessageLevel level, string text)? shown =
                own is not null ? (MessageLevel.Error, own.Column is { } col ? $"{Columns.First(x => x.Name == col).DisplayLabel}: {own.Message}" : own.Message)
              : theirs is not null ? (theirs.Severity switch { "error" => MessageLevel.Error, "warning" => MessageLevel.Warning, _ => MessageLevel.Info }, theirs.Text)
              : null;
            icon.IsVisible = shown is not null;
            ToolTip.SetTip(icon, shown?.text);
            if (shown is { } says) { firstSays ??= $"Row {r + 1}: {says.text}"; if (r == _selected) selectedSays = $"Row {r + 1}: {says.text}"; }
            if (shown is { } s)
            {
                icon.Kind = (MaterialIconKind)MessageLevelToIconConverter.Instance.Convert(s.level, typeof(MaterialIconKind), null, CultureInfo.InvariantCulture);
                icon.Foreground = (IBrush)MessageLevelToColorConverter.Instance.Convert(s.level, typeof(IBrush), null, CultureInfo.InvariantCulture);
            }
        }
        _said.Text = selectedSays ?? firstSays ?? "";
        ToolTip.SetTip(_said, _said.Text.Length > 0 ? _said.Text : null);
    }

    private static Button Small(MaterialIconKind glyph, string tip) => PluginUi.ToolButton(glyph, tip, () => { }, 14);
}
