// ================================================================
//  AxesLimitsViewModel.cs
//
//  Flyout ViewModel for manually setting axis window limits.
//  Bound to AxesLimitsView.axaml.
//
//  Supports Rect plots (separate X, Y, Y2 autoscale flags) and
//  Smith/Polar plots (single AutoscaleMag flag tied to both X and Y).
//
//  Text fields update the plot in real-time as the user types.
//  Invalid input is silently ignored — no error messages are shown.
// ================================================================

using System;
using System.Globalization;
using System.Threading.Tasks;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CircuitRF.Ui.DataDisplay;
using CircuitRF.Ui.Theming;

namespace CircuitRF.Ui.DataDisplay.ViewModels;

public partial class AxesLimitsViewModel : ViewModelBase
{
    private readonly Plot   _plot;
    private readonly Action _close;
    // Prevents TryApply* from firing during programmatic text refresh.
    private bool _suppressApply;

    public event EventHandler? PlotNeedsRedraw;

    // ---- Plot type helpers -----------------------------------------------

    public bool   IsRect     => _plot.PlotType.IsRect();
    public bool   IsComplex  => _plot.PlotType.IsComplex();

    /// <summary>Unit suffix shown next to the X Axis header on Rect plots — the X quantity's own
    /// unit, not an assumed frequency (see <see cref="Plot.XAxisUnitLabel"/>).</summary>
    public string XUnitLabel => _plot.XAxisUnitLabel;

    /// <summary>True when the Y2 (secondary right) axis section should be visible.</summary>
    public bool ShowY2 => IsRect && _plot.Axes.ShowSecondary;

    // ---- X axis ----------------------------------------------------------

    [ObservableProperty] private string _xMinText = "";
    [ObservableProperty] private string _xMaxText = "";
    [ObservableProperty] private bool   _xAutoscale;

    public bool XFieldsEnabled => !XAutoscale;

    partial void OnXMinTextChanged(string value) => TryApplyX();
    partial void OnXMaxTextChanged(string value) => TryApplyX();

    // ---- X axis scale (Linear | Log) -------------------------------------

    /// <summary>
    /// True when the X axis is logarithmic. Bound to the Log side of the Linear|Log selector in the
    /// X Axis block, beside the Autoscale checkbox — and only meaningful on a Rect plot
    /// (<see cref="ShowXScale"/> hides it elsewhere, because a Smith or Polar X carries Re(Γ)).
    ///
    /// <para>Setting it goes through <see cref="Plot.SetXScale"/> rather than
    /// <c>Axes.XScale</c>, because flipping the mode is not just a flag: the window that was correct
    /// in one mode is usually not one the other can draw, and the two want different framings.
    /// The Min/Max boxes are refreshed afterwards because that re-framing MOVED them.</para>
    /// </summary>
    [ObservableProperty] private bool _xLogScale;

    /// <summary>Rect only — see <see cref="XLogScale"/>.</summary>
    public bool ShowXScale => IsRect;

    partial void OnXLogScaleChanged(bool value)
    {
        if (_suppressApply) return;
        _plot.SetXScale(value ? AxisScale.Log : AxisScale.Linear);
        OnPropertyChanged(nameof(XStepEnabled));
        RefreshXText();
        foreach (var row in ExtraAxes) row.RefreshFromPlot();      // X2 maps as X does
        XLook.RefreshFromPlot();
        RaiseRedraw();
    }

    /// <summary><c>Axes.EqualAspect</c> (brief NZ-8): one world unit as many pixels along X as along Y. Rect only, beside
    /// <see cref="XLogScale"/>; the renderer ignores it on a log axis.</summary>
    [ObservableProperty] private bool _equalAspect;

    partial void OnEqualAspectChanged(bool value)
    {
        if (_suppressApply) return;
        _plot.Axes.EqualAspect = value;
        RaiseRedraw();
    }

    partial void OnXAutoscaleChanged(bool value)
    {
        if (_suppressApply) return;
        if (IsComplex)
            SetBothAxesAutoscale(value);
        else
        {
            _plot.AutoscaleX = value;
            OnPropertyChanged(nameof(XFieldsEnabled));
            if (value) RefreshXText();
            RaiseRedraw();
        }
    }

    // ---- Y axis (primary left) -------------------------------------------

    [ObservableProperty] private string _yMinText = "";
    [ObservableProperty] private string _yMaxText = "";
    [ObservableProperty] private bool   _yAutoscale;

    public bool YFieldsEnabled => !YAutoscale;

    partial void OnYMinTextChanged(string value) => TryApplyY();
    partial void OnYMaxTextChanged(string value) => TryApplyY();

    partial void OnYAutoscaleChanged(bool value)
    {
        if (_suppressApply) return;
        if (IsComplex)
            SetBothAxesAutoscale(value);
        else
        {
            _plot.AutoscaleY = value;
            OnPropertyChanged(nameof(YFieldsEnabled));
            if (value) RefreshYText();
            RaiseRedraw();
        }
    }

    // ---- Y axis scale (Linear | Log) — the left axis, Rect only (discussion #52) ----

    /// <summary>True when the left Y axis is logarithmic: <see cref="XLogScale"/> for Y, through <see cref="Plot.SetYScale"/>.
    /// The right axis stays linear.</summary>
    [ObservableProperty] private bool _yLogScale;

    /// <summary>Rect only, as <see cref="ShowXScale"/>.</summary>
    public bool ShowYScale => IsRect;

    partial void OnYLogScaleChanged(bool value)
    {
        if (_suppressApply) return;
        _plot.SetYScale(value ? AxisScale.Log : AxisScale.Linear);
        OnPropertyChanged(nameof(YStepEnabled));
        RefreshYText();
        YLook.RefreshFromPlot();
        RaiseRedraw();
    }

    // ---- Y2 axis (secondary right) ---------------------------------------

    [ObservableProperty] private string _y2MinText = "";
    [ObservableProperty] private string _y2MaxText = "";
    [ObservableProperty] private bool   _y2Autoscale;

    public bool Y2FieldsEnabled => !Y2Autoscale;

    partial void OnY2MinTextChanged(string value) => TryApplyY2();
    partial void OnY2MaxTextChanged(string value) => TryApplyY2();

    partial void OnY2AutoscaleChanged(bool value)
    {
        if (_suppressApply) return;
        _plot.AutoscaleRightY = value;
        OnPropertyChanged(nameof(Y2FieldsEnabled));
        if (value) RefreshY2Text();
        RaiseRedraw();
    }

    // ---- Major grid step (Rect) --------------------------------------------

    /// <summary>The spacing of each axis's major grid lines, in the axis's own units; empty is automatic. Rect only
    /// (<see cref="ShowStep"/>). Unlike the limits it stays editable with Auto on: Auto fits the window, the step only
    /// says where the lines inside it fall.</summary>
    [ObservableProperty] private string _xStepText  = "";
    [ObservableProperty] private string _yStepText  = "";
    [ObservableProperty] private string _y2StepText = "";

    /// <summary>The step fields are offered on a Rect plot; a Smith or Polar grid is not a lattice of steps.</summary>
    public bool ShowStep => IsRect;

    /// <summary>The X step does nothing on a log axis, whose lines are its decades.</summary>
    public bool XStepEnabled => !XLogScale;

    /// <summary>Nor the Y step on a log left axis.</summary>
    public bool YStepEnabled => !YLogScale;

    partial void OnXStepTextChanged(string value)  => TryApplyStep(value, v => _plot.Axes.XStep  = v);
    partial void OnYStepTextChanged(string value)  => TryApplyStep(value, v => _plot.Axes.YStep  = v);
    partial void OnY2StepTextChanged(string value) => TryApplyStep(value, v => _plot.Axes.Y2Step = v);

    /// <summary>Empty text is automatic; a positive number is the step; anything else (a transient while typing, a zero,
    /// a negative) leaves the plot as it was — rejected, never coerced, as the limits are.</summary>
    private void TryApplyStep(string text, Action<double> set)
    {
        if (_suppressApply) return;
        if (string.IsNullOrWhiteSpace(text)) set(0);
        else if (TryParse(text, out double v) && v > 0) set(v);
        else return;
        RaiseRedraw();
    }

    private static string FormatStep(double v) => v > 0 ? FormatValue(v) : "";

    /// <summary>Y3, Y4 and X2, each while a trace is on it.</summary>
    public System.Collections.Generic.IReadOnlyList<ExtraAxisRowViewModel> ExtraAxes { get; }

    // ---- Each axis's colour, minor ticks and side ---------------------------

    public AxisLookViewModel XLook  { get; }
    public AxisLookViewModel YLook  { get; }
    public AxisLookViewModel Y2Look { get; }

    /// <summary>Shows the colour picker, over a window only the host knows.</summary>
    public Func<Rgba, Task<Rgba?>>? ColorPicker { get; set; }

    private Task<Rgba?> PickColor(Rgba seed) => ColorPicker?.Invoke(seed) ?? Task.FromResult<Rgba?>(null);

    // ---- Constructor -----------------------------------------------------

    public AxesLimitsViewModel(Plot plot, Action close)
    {
        _plot  = plot;
        _close = close;

        // Initialise backing fields directly to avoid triggering partial callbacks
        // before the object is fully constructed.
        _suppressApply = true;
        try
        {
#pragma warning disable MVVMTK0034
            _xAutoscale  = IsComplex ? _plot.AutoscaleMag    : _plot.AutoscaleX;
            _yAutoscale  = IsComplex ? _plot.AutoscaleMag    : _plot.AutoscaleY;
            _y2Autoscale = _plot.AutoscaleRightY;
            _xLogScale   = _plot.Axes.XScale == AxisScale.Log;
            _yLogScale   = _plot.Axes.YScale == AxisScale.Log;
            _equalAspect = _plot.Axes.EqualAspect;
            _xMinText    = FormatValue(_plot.Axes.Window.Left);
            _xMaxText    = FormatValue(_plot.Axes.Window.Right);
            _yMinText    = FormatValue(_plot.Axes.Window.Top);
            _yMaxText    = FormatValue(_plot.Axes.Window.Bottom);
            _y2MinText   = FormatValue(_plot.Axes.WindowSecondary.Top);
            _y2MaxText   = FormatValue(_plot.Axes.WindowSecondary.Bottom);
            _xStepText   = FormatStep(_plot.Axes.XStep);
            _yStepText   = FormatStep(_plot.Axes.YStep);
            _y2StepText  = FormatStep(_plot.Axes.Y2Step);
#pragma warning restore MVVMTK0034
        }
        finally { _suppressApply = false; }
        ExtraAxes = ExtraAxisRowViewModel.RowsFor(_plot, RaiseRedraw, PickColor);
        XLook  = new AxisLookViewModel(_plot, AxisId.X,  RaiseRedraw, PickColor);
        YLook  = new AxisLookViewModel(_plot, AxisId.Y,  RaiseRedraw, PickColor);
        Y2Look = new AxisLookViewModel(_plot, AxisId.Y2, RaiseRedraw, PickColor);
    }

    [RelayCommand]
    private void Close() => _close();

    /// <summary>
    /// Re-reads every field from the plot — after an autoscale, a pan or new data moved the window, or an
    /// undo put the flags back. Nothing is applied while it does.
    /// </summary>
    public void RefreshFromPlot()
    {
        bool saved = _suppressApply;
        _suppressApply = true;
        try
        {
            XAutoscale  = IsComplex ? _plot.AutoscaleMag : _plot.AutoscaleX;
            YAutoscale  = IsComplex ? _plot.AutoscaleMag : _plot.AutoscaleY;
            Y2Autoscale = _plot.AutoscaleRightY;
            XLogScale   = _plot.Axes.XScale == AxisScale.Log;
            YLogScale   = _plot.Axes.YScale == AxisScale.Log;
            EqualAspect = _plot.Axes.EqualAspect;
            XStepText   = FormatStep(_plot.Axes.XStep);
            YStepText   = FormatStep(_plot.Axes.YStep);
            Y2StepText  = FormatStep(_plot.Axes.Y2Step);
            RefreshXText();
            RefreshYText();
            RefreshY2Text();
        }
        finally { _suppressApply = saved; }
        foreach (var row in ExtraAxes) row.RefreshFromPlot();
        foreach (var look in new[] { XLook, YLook, Y2Look }) look.RefreshFromPlot();
        OnPropertyChanged(nameof(XFieldsEnabled));
        OnPropertyChanged(nameof(YFieldsEnabled));
        OnPropertyChanged(nameof(Y2FieldsEnabled));
        OnPropertyChanged(nameof(ShowY2));
        OnPropertyChanged(nameof(XUnitLabel));
        OnPropertyChanged(nameof(XStepEnabled));
        OnPropertyChanged(nameof(YStepEnabled));
    }

    // ---- Private apply logic ---------------------------------------------

    /// <summary>
    /// Applies the typed X limits to the plot — on EVERY KEYSTROKE, which is what makes the guard
    /// below necessary rather than merely tidy.
    ///
    /// <para><b>The positive-minimum guard, and why the obvious reason is not the reason.</b> There
    /// is no OK button and no commit-on-blur: <c>OnXMinTextChanged</c> fires per character, so a
    /// user typing <c>0.001</c> passes through <c>""</c>, <c>"0"</c>, <c>"0."</c>, <c>"0.0"</c> on
    /// the way — and <c>"0"</c> PARSES. On a linear axis that is a harmless transient; on a log axis
    /// it is the map's undefined point, arriving several times a second while someone types.</para>
    ///
    /// <para><b>Rejected, never coerced.</b> Silently rewriting the typed value and pushing it back
    /// into <see cref="XMinText"/> is a coercing control writing over the user's own edit — the
    /// defect this repo has already paid for once, in the Match Designer's slider, where a
    /// two-way-bound control's write-back turned eight edits into fourteen undos. A transient that
    /// does not apply simply leaves the plot as it was until the next character makes it valid.</para>
    /// </summary>
    private void TryApplyX()
    {
        if (_suppressApply || XAutoscale) return;
        if (!TryParse(XMinText, out double xMin) || !TryParse(XMaxText, out double xMax)) return;
        if (Math.Abs(xMax - xMin) < 1e-15) return;
        if (_plot.Axes.XScale == AxisScale.Log && (xMin <= 0 || xMax <= 0)) return;

        if (IsComplex)
        {
            ApplySquareFromEditedAxis(xMin, xMax, editedIsX: true);
            return;
        }

        var w = _plot.Axes.Window;
        _plot.Axes.Window      = new PlotRect(Math.Min(xMin, xMax), w.Y, Math.Abs(xMax - xMin), w.Height);
        _plot.Axes.WindowState = _plot.Axes.Window;

        // On Rect plots the secondary axis shares the X range.
        if (IsRect && _plot.Axes.ShowSecondary)
        {
            var ws = _plot.Axes.WindowSecondary;
            _plot.Axes.WindowSecondary      = new PlotRect(Math.Min(xMin, xMax), ws.Y, Math.Abs(xMax - xMin), ws.Height);
            _plot.Axes.WindowSecondaryState = _plot.Axes.WindowSecondary;
        }

        RaiseRedraw();
    }

    private void TryApplyY()
    {
        if (_suppressApply || YAutoscale) return;
        if (!TryParse(YMinText, out double yMin) || !TryParse(YMaxText, out double yMax)) return;
        if (Math.Abs(yMax - yMin) < 1e-15) return;
        if (IsRect && _plot.Axes.YScale == AxisScale.Log && (yMin <= 0 || yMax <= 0)) return;   // as TryApplyX

        if (IsComplex)
        {
            ApplySquareFromEditedAxis(yMin, yMax, editedIsX: false);
            return;
        }

        var w = _plot.Axes.Window;
        _plot.Axes.Window      = new PlotRect(w.X, Math.Min(yMin, yMax), w.Width, Math.Abs(yMax - yMin));
        _plot.Axes.WindowState = _plot.Axes.Window;
        RaiseRedraw();
    }

    /// <summary>
    /// Smith/Polar (brief-dd-plot-type-integrity.md §3): a manual edit of ONE axis still yields a
    /// square window centred at the origin — reuses <see cref="Plot.SquareCentredOnOrigin"/>, the
    /// SAME helper <see cref="Plot.Autoscale"/> uses, so a manual edit followed by an autoscale can
    /// never jump between two different notions of "square". The edited axis's span is applied as
    /// the square's span (its own extent on both sides of the origin, even if asymmetric); the other
    /// axis is whatever that square implies — the COUPLED axis's text boxes are refreshed so the
    /// user sees it immediately.
    ///
    /// <para><b>The edited axis's own boxes are deliberately NOT refreshed, and that is a fix
    /// rather than an omission.</b> These fields apply on every keystroke, and the two ends of one
    /// axis are read together: refreshing both wrote the square back over the end the user had not
    /// reached yet, so typing "-0.1" into Min re-wrote Max to the OLD outer limit, the square came
    /// back the size it already was, and Min was overwritten with it. The window could therefore
    /// never be made smaller from this flyout — a Polar plot asked for -0.1 … 0.1 simply stayed at
    /// unity, with no error anywhere.</para>
    /// </summary>
    private void ApplySquareFromEditedAxis(double lo, double hi, bool editedIsX)
    {
        var edited = editedIsX
            ? new PlotRect(Math.Min(lo, hi), 0, Math.Abs(hi - lo), 0)
            : new PlotRect(0, Math.Min(lo, hi), 0, Math.Abs(hi - lo));

        var square = Plot.SquareCentredOnOrigin(edited);
        _plot.Axes.Window      = square;
        _plot.Axes.WindowState = square;

        if (editedIsX) RefreshYText();
        else           RefreshXText();
        RaiseRedraw();
    }

    private void TryApplyY2()
    {
        if (_suppressApply || Y2Autoscale) return;
        if (!TryParse(Y2MinText, out double y2Min) || !TryParse(Y2MaxText, out double y2Max)) return;
        if (Math.Abs(y2Max - y2Min) < 1e-15) return;

        var ws = _plot.Axes.WindowSecondary;
        _plot.Axes.WindowSecondary      = new PlotRect(ws.X, Math.Min(y2Min, y2Max), ws.Width, Math.Abs(y2Max - y2Min));
        _plot.Axes.WindowSecondaryState = _plot.Axes.WindowSecondary;
        RaiseRedraw();
    }

    // ---- Smith/Polar: X and Y share AutoscaleMag ------------------------

    /// <summary>
    /// Sets AutoscaleMag and syncs both XAutoscale and YAutoscale backing fields
    /// without re-triggering their partial callbacks (avoids infinite recursion).
    /// </summary>
    private void SetBothAxesAutoscale(bool value)
    {
        _plot.AutoscaleMag = value;

        // Update sibling field via backing field to avoid re-entering this method.
        bool savedSuppress = _suppressApply;
        _suppressApply = true;
        try
        {
#pragma warning disable MVVMTK0034
            if (_xAutoscale != value) { _xAutoscale = value; OnPropertyChanged(nameof(XAutoscale)); }
            if (_yAutoscale != value) { _yAutoscale = value; OnPropertyChanged(nameof(YAutoscale)); }
#pragma warning restore MVVMTK0034
        }
        finally { _suppressApply = savedSuppress; }

        OnPropertyChanged(nameof(XFieldsEnabled));
        OnPropertyChanged(nameof(YFieldsEnabled));

        if (value) { RefreshXText(); RefreshYText(); }
        RaiseRedraw();
    }

    // ---- Refresh text fields from current model state -------------------
    // Save-and-restore _suppressApply so nested calls from constructors or
    // SetBothAxesAutoscale don't prematurely re-enable TryApply*.

    private void RefreshXText()
    {
        bool saved = _suppressApply;
        _suppressApply = true;
        try
        {
            XMinText = FormatValue(_plot.Axes.Window.Left);
            XMaxText = FormatValue(_plot.Axes.Window.Right);
        }
        finally { _suppressApply = saved; }
    }

    private void RefreshYText()
    {
        bool saved = _suppressApply;
        _suppressApply = true;
        try
        {
            YMinText = FormatValue(_plot.Axes.Window.Top);
            YMaxText = FormatValue(_plot.Axes.Window.Bottom);
        }
        finally { _suppressApply = saved; }
    }

    private void RefreshY2Text()
    {
        bool saved = _suppressApply;
        _suppressApply = true;
        try
        {
            Y2MinText = FormatValue(_plot.Axes.WindowSecondary.Top);
            Y2MaxText = FormatValue(_plot.Axes.WindowSecondary.Bottom);
        }
        finally { _suppressApply = saved; }
    }

    // ---- Helpers --------------------------------------------------------

    private static bool TryParse(string text, out double value) =>
        NumericText.TryParseDouble(text, out value) &&
        double.IsFinite(value);

    private static string FormatValue(double v) =>
        v.ToString("G6", CultureInfo.InvariantCulture);

    private void RaiseRedraw() => PlotNeedsRedraw?.Invoke(this, EventArgs.Empty);
}
