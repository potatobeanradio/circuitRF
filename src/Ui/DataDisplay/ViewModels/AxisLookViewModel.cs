// ================================================================
//  AxisLookViewModel.cs  —  one axis's colour, minor ticks and, for X2,
//  its side: what the button with the axis's name opens.
// ================================================================

using System;
using System.Globalization;
using System.Threading.Tasks;
using Avalonia.Media;
using CircuitRF.Ui.Theming;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiaSharp;

namespace CircuitRF.Ui.DataDisplay.ViewModels;

public partial class AxisLookViewModel : ObservableObject
{
    private readonly Plot   _plot;
    private readonly AxisId _id;
    private readonly Action _changed;
    private readonly Func<Rgba, Task<Rgba?>> _pick;
    private bool _loading;

    public AxisLookViewModel(Plot plot, AxisId id, Action changed, Func<Rgba, Task<Rgba?>> pick)
    {
        _plot    = plot;
        _id      = id;
        _changed = changed;
        _pick    = pick;
        RefreshFromPlot();
    }

    public string Name => _id.ToString();
    public string Tip  => _id switch
    {
        AxisId.X  => "Bottom axis",
        AxisId.X2 => IsAtBottom ? "Second axis, under X" : "Top axis",
        AxisId.Y  => "Left axis",
        AxisId.Y2 => "Right axis",
        AxisId.Y3 => "Outer left axis",
        _         => "Outer right axis",
    } + ": color and minor ticks";

    private AxisLook Look
    {
        get => _plot.Axes.Look(_id);
        set { _plot.Axes.SetLook(_id, value); RefreshFromPlot(); _changed(); }
    }

    /// <summary>Drawn in a colour that is not the plot's own: picked, or a trace's.</summary>
    public bool   HasColor => _plot.AxisColor(_id) is not null;
    public bool   IsPlots  => !HasColor;
    public bool   IsTraces => HasColor && Look.Color is null;
    public IBrush Swatch   => _plot.AxisColor(_id) is { } c ? new SolidColorBrush(Color.FromArgb(c.Alpha, c.Red, c.Green, c.Blue)) : Brushes.Transparent;

    [ObservableProperty] private string _minorText = "";

    /// <summary>A log axis's minor ticks are 2…9 of each decade.</summary>
    public bool MinorEnabled => (_id is AxisId.X or AxisId.X2 ? _plot.Axes.XScale : _id is AxisId.Y ? _plot.Axes.YScale : AxisScale.Linear)
                                != AxisScale.Log;

    partial void OnMinorTextChanged(string value)
    {
        if (_loading) return;
        int? count;
        if (string.IsNullOrWhiteSpace(value)) count = null;
        else if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n <= AxisLook.MaxMinorTicks) count = n;
        else return;                        // not a count yet: the plot stays as it was
        _plot.Axes.SetLook(_id, Look with { MinorTicks = count });
        _changed();
    }

    public bool HasPlace   => _id == AxisId.X2;
    public bool IsAtBottom => _plot.Axes.X2AtBottom;

    // X2's part of the plot's width, in per cent.
    [ObservableProperty] private string _widthText  = "";
    [ObservableProperty] private string _offsetText = "";

    partial void OnWidthTextChanged(string value)  => SetPart(value, 100, v => _plot.Axes.X2Width  = v);
    partial void OnOffsetTextChanged(string value) => SetPart(value, 0,   v => _plot.Axes.X2Offset = v);

    private void SetPart(string text, double whenEmpty, Action<double> set)
    {
        if (_loading) return;
        double v = whenEmpty;
        if (!string.IsNullOrWhiteSpace(text)
            && (!double.TryParse(text.Trim().TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out v) || v is < 0 or > 100)) return;
        set(v / 100);
        _changed();
    }

    private static string Percent(double fraction, double unset) =>
        fraction == unset ? "" : Math.Round(fraction * 100, 2).ToString(CultureInfo.InvariantCulture);

    [RelayCommand] private void PutAtTop()    => PutAt(bottom: false);
    [RelayCommand] private void PutAtBottom() => PutAt(bottom: true);

    private void PutAt(bool bottom)
    {
        if (_plot.Axes.X2AtBottom == bottom) return;
        _plot.Axes.X2AtBottom = bottom;
        _plot.SetAxesViewport();
        RefreshFromPlot();
        _changed();
    }

    [RelayCommand]
    private async Task PickColorAsync()
    {
        var now = _plot.AxisColor(_id) ?? SKColors.Black;
        if (await _pick(new Rgba(now.Red, now.Green, now.Blue, now.Alpha)) is { } c)
            Look = Look with { Color = new SKColor(c.R, c.G, c.B, c.A) };
    }

    [RelayCommand] private void PlotColor()  => Look = Look with { Color = null, From = AxisColorFrom.Plot };
    [RelayCommand] private void TraceColor() => Look = Look with { Color = null, From = AxisColorFrom.Trace };

    public void RefreshFromPlot()
    {
        _loading = true;
        try
        {
            MinorText  = Look.MinorTicks?.ToString(CultureInfo.InvariantCulture) ?? "";
            WidthText  = Percent(_plot.Axes.X2Width, 1);
            OffsetText = Percent(_plot.Axes.X2Offset, 0);
        }
        finally { _loading = false; }
        foreach (var p in new[] { nameof(HasColor), nameof(IsPlots), nameof(IsTraces), nameof(Swatch), nameof(MinorEnabled), nameof(IsAtBottom), nameof(Tip) }) OnPropertyChanged(p);
    }
}
