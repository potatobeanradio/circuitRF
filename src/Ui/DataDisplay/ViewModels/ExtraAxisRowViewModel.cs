// ================================================================
//  ExtraAxisRowViewModel.cs  —  one of Y3, Y4 and X2 in the Labels and
//  Axes sections. A row is there only while a trace is on that axis.
// ================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using CircuitRF.Text;
using CircuitRF.Ui.Theming;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CircuitRF.Ui.DataDisplay.ViewModels;

public partial class ExtraAxisRowViewModel : ObservableObject
{
    private readonly Plot      _plot;
    private readonly ExtraAxis _axis;
    private readonly Action    _changed;
    private bool _loading;

    public string Name        { get; }
    public string Tip         { get; }
    public string Placeholder { get; }
    public AxisLookViewModel Look { get; }

    [ObservableProperty] private string _minText  = "";
    [ObservableProperty] private string _maxText  = "";
    [ObservableProperty] private string _stepText = "";
    [ObservableProperty] private bool   _autoscale;
    [ObservableProperty] private bool   _labelOn;
    [ObservableProperty] private string _label = "";

    public bool FieldsEnabled => !Autoscale;

    /// <summary>The top X axis's lines are its decades on a log X.</summary>
    public bool StepEnabled => !(ReferenceEquals(_axis, _plot.Axes.X2) && _plot.Axes.XScale == AxisScale.Log);

    private ExtraAxisRowViewModel(Plot plot, ExtraAxis axis, AxisId id, string tip, string placeholder, Action changed,
                                  Func<Rgba, Task<Rgba?>>? pick)
    {
        _plot       = plot;
        _axis       = axis;
        _changed    = changed;
        Name        = id.ToString();
        Look        = new AxisLookViewModel(plot, id, changed, pick ?? (_ => Task.FromResult<Rgba?>(null)));
        Tip         = tip;
        Placeholder = placeholder;
        RefreshFromPlot();
    }

    /// <summary>The rows of the axes in use, in the order the axis picker shows them.</summary>
    public static IReadOnlyList<ExtraAxisRowViewModel> RowsFor(Plot plot, Action changed,
                                                                Func<Rgba, Task<Rgba?>>? pick = null)
    {
        var rows = new List<ExtraAxisRowViewModel>(3);
        if (!plot.PlotType.IsRect()) return rows;
        var a = plot.Axes;
        if (a.Y3.Show) rows.Add(new(plot, a.Y3, AxisId.Y3, "Outer left axis",  "Outer left Y-axis label",  changed, pick));
        if (a.Y4.Show) rows.Add(new(plot, a.Y4, AxisId.Y4, "Outer right axis", "Outer right Y-axis label", changed, pick));
        if (a.X2.Show) rows.Add(new(plot, a.X2, AxisId.X2, "Second X axis",    "Second X-axis label",      changed, pick));
        return rows;
    }

    public void RefreshFromPlot()
    {
        _loading = true;
        try
        {
            Autoscale = _axis.Autoscale;
            MinText   = Format(_axis.Min);
            MaxText   = Format(_axis.Max);
            StepText  = _axis.Step > 0 ? Format(_axis.Step) : "";
            LabelOn   = _axis.LabelOn;
            Label     = _axis.Label;
        }
        finally { _loading = false; }
        Look.RefreshFromPlot();
        OnPropertyChanged(nameof(FieldsEnabled));
        OnPropertyChanged(nameof(StepEnabled));
    }

    partial void OnMinTextChanged(string value) => ApplyRange();
    partial void OnMaxTextChanged(string value) => ApplyRange();

    // On every keystroke, as the other limits are: what does not read as a range yet leaves the plot as it was.
    private void ApplyRange()
    {
        if (_loading || Autoscale) return;
        if (!TryParse(MinText, out double a) || !TryParse(MaxText, out double b)) return;
        if (ReferenceEquals(_axis, _plot.Axes.X2) && _plot.Axes.XScale == AxisScale.Log && (a <= 0 || b <= 0)) return;
        if (_axis.SetRange(Math.Min(a, b), Math.Max(a, b))) _changed();
    }

    partial void OnStepTextChanged(string value)
    {
        if (_loading) return;
        if (string.IsNullOrWhiteSpace(value)) _axis.Step = 0;
        else if (TryParse(value, out double v) && v > 0) _axis.Step = v;
        else return;
        _changed();
    }

    partial void OnAutoscaleChanged(bool value)
    {
        OnPropertyChanged(nameof(FieldsEnabled));
        if (_loading) return;
        _axis.Autoscale = value;
        if (value)
        {
            _plot.FitExtra(_axis);
            RefreshFromPlot();
        }
        _changed();
    }

    partial void OnLabelOnChanged(bool value)
    {
        if (_loading) return;
        _axis.LabelOn = value;
        LabelEdited();
    }

    partial void OnLabelChanged(string value)
    {
        if (_loading) return;
        _axis.Label = value;
        LabelEdited();
    }

    /// <summary>A typed label is one column where the traces' own were one each, so the margins follow.</summary>
    private void LabelEdited()
    {
        _plot.SetAxesViewport();
        _changed();
    }

    private static string Format(double v) => v.ToString("G6", CultureInfo.InvariantCulture);

    private static bool TryParse(string? text, out double v)
        => NumericText.TryParseDouble(text ?? "", out v) && double.IsFinite(v);
}
