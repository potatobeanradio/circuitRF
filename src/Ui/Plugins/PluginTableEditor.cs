using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using CircuitRF.Design.Plugins;
using CircuitRF.Ui.Converters;
using CircuitRF.Ui.Messages;
using Material.Icons;
using Material.Icons.Avalonia;

namespace CircuitRF.Ui.Plugins;

/// <summary>
/// A <c>table</c> parameter's control (X2, DOH-3): its rows of typed cells, each column drawn as that kind's own control
/// would be, and Add, Remove, Up, Down and Copy acting on the selected row. Each row ends in a message cell of fixed
/// width: a cell circuitRF cannot send, or a message the plugin addressed to the row, is shown there with its icon, the
/// whole text as a tooltip. The cell itself is marked as a refused field is. Its value is the table's text
/// (<see cref="PluginParams.TableText"/>); <see cref="Changed"/> fires on any edit, never on <see cref="SetText"/>.
/// </summary>
public sealed class PluginTableEditor : StackPanel
{
    public const double MessageWidth = 170;
    public const int DefaultChars = 8;

    private readonly PluginParam _param;
    private readonly Func<PluginParamContext> _context;
    private readonly Grid _grid = new() { ColumnSpacing = 6, RowSpacing = 3 };
    private readonly Button _add, _remove, _up, _down, _copy;
    private readonly List<List<string>> _rows = [];
    private readonly List<(Control[] Cells, TextBlock Number, MaterialIcon Icon, TextBlock Message)> _drawn = [];
    private IReadOnlyList<PluginMessage> _pluginMessages = [];
    private int _selected = -1;
    private bool _writing;

    public PluginTableEditor(PluginParam param, string text, Func<PluginParamContext> context)
    {
        _param = param;
        _context = context;
        Spacing = 4;
        Children.Add(_grid);
        _add = Small("Add", "Add a row");
        _remove = Small("Remove", "Remove the selected row");
        _up = Small("↑", "Move the selected row up");
        _down = Small("↓", "Move the selected row down");
        _copy = Small("Copy", "Add a copy of the selected row");
        _add.Click += (_, _) => Edit(() => { var row = Columns.Select(PluginParams.DefaultText).ToList(); int at = _selected >= 0 ? _selected + 1 : _rows.Count; _rows.Insert(at, row); _selected = at; });
        _remove.Click += (_, _) => Edit(() => { if (_selected < 0) return; _rows.RemoveAt(_selected); _selected = Math.Min(_selected, _rows.Count - 1); });
        _up.Click += (_, _) => Edit(() => { if (_selected <= 0) return; (_rows[_selected - 1], _rows[_selected]) = (_rows[_selected], _rows[_selected - 1]); _selected--; });
        _down.Click += (_, _) => Edit(() => { if (_selected < 0 || _selected >= _rows.Count - 1) return; (_rows[_selected + 1], _rows[_selected]) = (_rows[_selected], _rows[_selected + 1]); _selected++; });
        _copy.Click += (_, _) => Edit(() => { if (_selected < 0) return; _rows.Insert(_selected + 1, [.. _rows[_selected]]); _selected++; });
        Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { _add, _remove, _up, _down, _copy } });
        SetText(text);
    }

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
        if (_selected >= _rows.Count) _selected = _rows.Count - 1;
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
            foreach (var _ in Columns) _grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            _grid.ColumnDefinitions.Add(new ColumnDefinition(MessageWidth, GridUnitType.Pixel));   // always reserved
            for (int r = 0; r <= _rows.Count; r++) _grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

            for (int c = 0; c < Columns.Count; c++)
            {
                var col = Columns[c];
                string unit = col.Kind == PluginParamKind.Quantity && col.Unit is { } u ? $" ({PluginValueFormat.Glyph(u)})" : "";
                Put(new TextBlock { Text = col.DisplayLabel + unit, FontSize = 11, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Bottom }, 0, c + 1);
            }

            for (int r = 0; r < _rows.Count; r++)
            {
                int row = r;
                var number = new TextBlock { Text = (r + 1).ToString(CultureInfo.InvariantCulture), FontSize = 11, MinWidth = 18, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center, Cursor = new Cursor(StandardCursorType.Hand) };
                number.PointerPressed += (_, _) => { _selected = row; Mark(); };
                Put(number, r + 1, 0);
                var cells = new Control[Columns.Count];
                for (int c = 0; c < Columns.Count; c++)
                {
                    while (_rows[r].Count < Columns.Count) _rows[r].Add(PluginParams.DefaultText(Columns[_rows[r].Count]));
                    cells[c] = Cell(Columns[c], row, c);
                    cells[c].GotFocus += (_, _) => { if (_selected != row) { _selected = row; Mark(); } };
                    Put(cells[c], r + 1, c + 1);
                }
                var icon = new MaterialIcon { Width = 13, Height = 13, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
                var message = new TextBlock { FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.85 };
                var cell = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Width = MessageWidth, ClipToBounds = true, Children = { icon, message } };
                Put(cell, r + 1, Columns.Count + 1);
                _drawn.Add((cells, number, icon, message));
            }
        }
        finally { _writing = false; }
        Mark();

        void Put(Control control, int row, int col) { Grid.SetRow(control, row); Grid.SetColumn(control, col); _grid.Children.Add(control); }
    }

    private Control Cell(PluginParam col, int row, int c)
    {
        string text = _rows[row][c];
        switch (col.Kind)
        {
            case PluginParamKind.Bool:
            {
                var box = new CheckBox { IsChecked = text.Trim().ToLowerInvariant() is "true" or "1" or "yes" or "on", VerticalAlignment = VerticalAlignment.Center };
                box.IsCheckedChanged += (_, _) => CellChanged(row, c, box.IsChecked == true ? "true" : "false");
                return box;
            }
            case PluginParamKind.Choice:
            {
                var combo = new ComboBox { ItemsSource = col.Options, FontSize = 12, MinWidth = 80 };
                combo.SelectedItem = col.Options.Contains(text) ? text : null;
                combo.SelectionChanged += (_, _) => CellChanged(row, c, combo.SelectedItem as string ?? "");
                return combo;
            }
            default:
            {
                var box = new TextBox { Text = text, FontSize = 12 };
                box.Width = PluginUi.TypedWidth(box, Math.Clamp(col.Chars ?? DefaultChars, PluginParam.CharsMin, PluginParam.CharsMax));
                box.TextChanged += (_, _) => CellChanged(row, c, box.Text ?? "");
                return box;
            }
        }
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

        for (int r = 0; r < _drawn.Count; r++)
        {
            var (cells, number, icon, message) = _drawn[r];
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
            message.Text = shown?.text ?? "";
            ToolTip.SetTip(message, shown?.text);
            if (shown is { } s)
            {
                icon.Kind = (MaterialIconKind)MessageLevelToIconConverter.Instance.Convert(s.level, typeof(MaterialIconKind), null, CultureInfo.InvariantCulture);
                icon.Foreground = (IBrush)MessageLevelToColorConverter.Instance.Convert(s.level, typeof(IBrush), null, CultureInfo.InvariantCulture);
            }
        }
    }

    private static Button Small(string label, string tip)
    {
        var b = new Button { Content = label, FontSize = 11, Padding = new Thickness(8, 1), MinWidth = 30, HorizontalContentAlignment = HorizontalAlignment.Center };
        ToolTip.SetTip(b, tip);
        return b;
    }
}
