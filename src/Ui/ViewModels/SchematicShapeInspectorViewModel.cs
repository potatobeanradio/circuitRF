using System;
using Avalonia.Media;
using CircuitRF.Ui.Commands.Schematic;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CircuitRF.Ui.ViewModels;

/// <summary>
/// The Properties panel for a free line, rectangle or circle on a schematic — what it shows while the selection is one
/// shape and nothing else: line colour, width, dashed, and a rectangle's or circle's fill. The rows are the Data
/// Display annotation inspector's, and each one commits as the text inspector's does: one undoable command through the
/// schematic's own stack.
/// </summary>
public sealed partial class SchematicShapeInspectorViewModel : ObservableObject
{
    /// <summary>The fill a shape is given when Fill is ticked — the Data Display's, a light translucent tint.</summary>
    public const uint DefaultFillArgb = 0x4080A0C0;

    private SchematicViewModel? _vm;
    private EditablePrimitive?  _shape;
    private bool                _refreshing;

    /// <summary>True while the selection is one shape and nothing else.</summary>
    [ObservableProperty] private bool    _isActive;
    [ObservableProperty] private bool    _canFill;
    [ObservableProperty] private decimal _lineWidth;
    [ObservableProperty] private bool    _dashed;
    [ObservableProperty] private bool    _hasFill;
    [ObservableProperty] private IBrush? _colorSwatch;
    [ObservableProperty] private IBrush? _fillSwatch;

    /// <summary>Raised when <see cref="IsActive"/> changes, so the panel can switch what it shows.</summary>
    public event Action? ActiveChanged;

    partial void OnIsActiveChanged(bool value) => ActiveChanged?.Invoke();

    public void SetContext(SchematicViewModel? vm)
    {
        if (_vm is not null)
        {
            _vm.Selection.Changed -= OnChanged;
            _vm.EditModel.Changed -= OnChanged;
        }
        _vm = vm;
        if (_vm is not null)
        {
            _vm.Selection.Changed += OnChanged;
            _vm.EditModel.Changed += OnChanged;
        }
        Refresh();
    }

    private void OnChanged(object? sender, EventArgs e) => Refresh();

    private EditablePrimitive? Selected()
    {
        if (_vm is null || _vm.Selection.Count != 1 || _vm.Selection.HasSelectedSegments) return null;
        foreach (var id in _vm.Selection.Ids)
            return _vm.EditModel.FindCanvasObject(id) as EditablePrimitive;
        return null;
    }

    /// <summary>Re-reads the rows from the selected shape.</summary>
    public void Refresh()
    {
        _refreshing = true;
        try
        {
            _shape   = Selected();
            IsActive = _shape is not null;
            if (_shape is not { } s) return;
            CanFill     = s.Shape != PrimitiveShape.Line;
            LineWidth   = (decimal)s.LineWidth;
            Dashed      = s.Dashed;
            HasFill     = s.FillArgb is not null;
            ColorSwatch = Swatch(s.ColorArgb ?? ThemeLineArgb());
            FillSwatch  = Swatch(s.FillArgb);
        }
        finally { _refreshing = false; }
    }

    private static IBrush? Swatch(uint? argb) => argb is { } c ? new SolidColorBrush(Color.FromUInt32(c)) : null;

    /// <summary>The colour a shape with none of its own is drawn in: the active theme's symbol line, as the canvas
    /// draws it.</summary>
    private static uint ThemeLineArgb()
        => (uint)SchematicRenderTheme.FromTheme(ThemeService.Active, ThemeService.CurrentVariant).SymbolLine;

    /// <summary>The fill colour; null is no fill.</summary>
    public uint? FillArgb => _shape?.FillArgb;

    private void Set<T>(string name, T oldValue, T newValue, Action<EditablePrimitive, T> setter)
    {
        if (_refreshing || _vm is null || _shape is not { } s || Equals(oldValue, newValue)) return;
        _vm.Execute(new SetCanvasObjectPropertyCommand<T>(_vm.EditModel, s, name, oldValue, newValue, v => setter(s, v)));
    }

    partial void OnLineWidthChanged(decimal value)
    {
        if (value > 0) Set("Thickness", _shape?.LineWidth ?? 0f, (float)value, (s, v) => s.LineWidth = v);
    }
    partial void OnDashedChanged(bool value) => Set("Dashed", _shape?.Dashed ?? false, value, (s, v) => s.Dashed = v);
    partial void OnHasFillChanged(bool value) => SetFill(value ? _shape?.FillArgb ?? DefaultFillArgb : null);

    public void SetColor(uint? argb) => Set("Color", _shape?.ColorArgb, argb, (s, v) => s.ColorArgb = v);
    public void SetFill(uint? argb)  => Set("Fill", _shape?.FillArgb, argb, (s, v) => s.FillArgb = v);
}
