// ================================================================
//  MarkerEditorViewModel.cs
//
//  Thin wrapper that exposes Marker model properties as observable
//  two-way bindings for the compact marker editor flyout.
//  Writing any property updates the model directly; the caller
//  (MarkerInfoBoxViewModel) is notified via the Changed event so
//  it can refresh the info box content.
//
//  Frequency entry is buffered in FreqDisplayText and only committed
//  to the model when CommitFrequency() is called (user presses Enter).
//  The committed value is snapped to the nearest frequency in the
//  trace's data set.
// ================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RfCore;
using CircuitRF.Ui.DataDisplay;

namespace CircuitRF.Ui.DataDisplay.ViewModels;

/// <summary>One entry of the impedance-reference picker: the port's own reference, the chart, a value, or port
/// <paramref name="Port"/>'s reference.</summary>
public sealed record ImpedanceReferenceItem(string Label, MarkerImpedanceReference Reference, int Port = 0)
{
    public override string ToString() => Label;
}

/// <summary>One entry of the <b>Same as</b> picker: Off (a null <paramref name="Id"/>), or a marker to sit at the frequency
/// of — its name in the closed box, and where it is in the list.</summary>
public sealed record SameFrequencyItem(string Name, string Label, string? Id)
{
    public override string ToString() => Label;
}

/// <summary>One row in the multi-marker section of the MarkerEditorView.</summary>
public sealed class MultiTraceLineItem
{
    public string DataText { get; init; } = "";
    public string Z0Text   { get; init; } = "";
}

public partial class MarkerEditorViewModel : ViewModelBase
{
    private readonly Marker                _marker;
    private readonly MarkerInfoBoxViewModel _parent;

    public event EventHandler? MarkerChanged;

    private bool MarkerIsLive => _parent is not null && _parent.Trace.Markers.Contains(_marker);

    // ---- Picker lists ---------------------------------------------------

    public static IReadOnlyList<MarkerStyle>     AllStyles          { get; } = Enum.GetValues<MarkerStyle>().ToList();
    public static IReadOnlyList<MatrixFormat>    AllFormats         { get; } = Enum.GetValues<MatrixFormat>().ToList();
    public static IReadOnlyList<PrecisionFormat> AllPrecisionFormats{ get; } = Enum.GetValues<PrecisionFormat>().ToList();

    // ---- Marker name ----------------------------------------------------

    [ObservableProperty]
    private string _name;

    partial void OnNameChanged(string value)
    {
        if (!MarkerIsLive) return;
        _marker.Name = value;
        foreach (var follower in _deltaFollowers) follower.DeltaTo = _marker.Name;   // a rename takes its Δ readers along
        NotifyParent();
    }

    // ---- Frequency (edit buffer — committed to model on Enter) ----------
    //  FreqDisplayText is the raw string the user types; it is NOT written
    //  to Marker.Freq until CommitFrequency() is called.  That call also
    //  snaps the value to the nearest supported frequency.

    [ObservableProperty]
    private string _freqDisplayText = string.Empty;

    public void CommitFrequency()
    {
        if (!MarkerIsLive) return;
        if (!NumericText.TryParseDouble(FreqDisplayText, out double val))
            return;

        double freqHz = val / _marker.FreqUnits.Scale();
        if (!_parent.TrySetFrequency(freqHz) ||
            !_parent.Trace.TryGetMarkerFrequency(_marker, out double snapped)) return;

        // Reflect the snapped (possibly different) value back to the text field.
        FreqDisplayText = (snapped * _marker.FreqUnits.Scale()).ToString("G6");
        SyncSameFrequency();   // a typed frequency is this marker's own
        NotifyParent();
    }

    // ---- At another marker's frequency (discussion #125) -----------------

    private static readonly SameFrequencyItem SameFrequencyOff = new("Off", "Off", null);

    /// <summary>Off, then every marker this one can sit at the frequency of.</summary>
    public IReadOnlyList<SameFrequencyItem> SameFrequencyItems { get; private set; } = [SameFrequencyOff];

    /// <summary>The picker shows on a marker of a frequency sweep, a simulated one included; greyed while there is no other
    /// marker to choose.</summary>
    public bool ShowSameFrequency { get; private set; }
    public bool CanPickSameFrequency => SameFrequencyItems.Count > 1;

    private SameFrequencyItem _sameFrequency = SameFrequencyOff;
    public SameFrequencyItem SameFrequency
    {
        get => _sameFrequency;
        set
        {
            if (value is null || value == _sameFrequency || !MarkerIsLive) return;
            _sameFrequency = value;
            _parent.Container.SetSameFrequencyAs(_marker, value.Id);
            if (_parent.Trace.TryGetMarkerFrequency(_marker, out double hz))
                FreqDisplayText = (hz * _marker.FreqUnits.Scale()).ToString("G6");
            OnPropertyChanged();
            NotifyParent();
        }
    }

    /// <summary>The picker shows what the marker follows now.</summary>
    private void SyncSameFrequency()
    {
        _sameFrequency = SameFrequencyItems.FirstOrDefault(i => i.Id is not null
            && string.Equals(i.Id, _marker.FreqFrom, StringComparison.OrdinalIgnoreCase)) ?? SameFrequencyOff;
        OnPropertyChanged(nameof(SameFrequency));
    }

    // ---- Matrix format --------------------------------------------------

    [ObservableProperty]
    private MatrixFormat _matrixFormat;

    partial void OnMatrixFormatChanged(MatrixFormat value)
    {
        if (!MarkerIsLive) return;
        _marker.MatrixFormat = value;
        NotifyParent();
    }

    // ---- Impedance format -----------------------------------------------
    //  Separate from MatrixFormat on purpose: the impedance is not the quantity the trace plots, so
    //  it does not follow the trace's own spelling. On a Rect plot of S(1,1) the marker's format IS
    //  dB (taken from the y-axis), and until this existed the termination was printed with it — a
    //  decibel impedance. R+jX is the default because that is the number a matching network is
    //  built from.

    [ObservableProperty]
    private MatrixFormat _impedanceFormat;

    partial void OnImpedanceFormatChanged(MatrixFormat value)
    {
        if (!MarkerIsLive) return;
        _marker.MatrixFormatImpedance = value;
        NotifyParent();
    }

    // ---- Marker style ---------------------------------------------------

    [ObservableProperty]
    private MarkerStyle _style;

    partial void OnStyleChanged(MarkerStyle value)
    {
        if (!MarkerIsLive) return;
        _marker.Style = value;
        NotifyParent();
    }

    // ---- Precision digits -----------------------------------------------

    [ObservableProperty]
    private int _digits;

    partial void OnDigitsChanged(int value)
    {
        if (!MarkerIsLive) return;
        _marker.MaximumFractionDigits = Math.Clamp(value, 1, 9);
        NotifyParent();
    }

    // ---- Impedance reference, type and reflection readouts (issue #100) --
    //  What the impedance row is read against changes only the number in the box; the trace's Z0 Override is what
    //  renormalises S and moves the curve.

    /// <summary>Port (the port's own reference), Chart, Value, then each other port of the trace by number.</summary>
    public IReadOnlyList<ImpedanceReferenceItem> ReferenceItems { get; }

    [ObservableProperty]
    private ImpedanceReferenceItem? _selectedReference;

    partial void OnSelectedReferenceChanged(ImpedanceReferenceItem? value)
    {
        OnPropertyChanged(nameof(ShowReferenceValue));
        if (!MarkerIsLive || value is null) return;
        _marker.ImpedanceReference     = value.Reference;
        _marker.ImpedanceReferencePort = value.Port;
        // The stored Norm Z switch follows, so a reader that knows only the switch still reads Chart as normalised.
        _marker.UseNormalizedImpedance = value.Reference == MarkerImpedanceReference.Chart;
        NotifyParent();
    }

    public bool ShowReferenceValue =>
        ShowImpedanceFormatSelector && SelectedReference?.Reference == MarkerImpedanceReference.Value;

    [ObservableProperty]
    private string _referenceValueText = "50";

    /// <summary>Commits the typed Zv ("75", "57+j19"); anything unparseable, or a zero, snaps back.</summary>
    public void CommitReferenceValue()
    {
        if (MarkerIsLive && ComplexStringHelper.TryParse(ReferenceValueText, out var z) && z != Complex.Zero)
        {
            _marker.ImpedanceReferenceValue = z;
            NotifyParent();
        }
        ReferenceValueText = ComplexStringHelper.Format(_marker.ImpedanceReferenceValue);
    }

    [ObservableProperty]
    private bool _readAdmittance;

    partial void OnReadAdmittanceChanged(bool value)
    {
        if (!MarkerIsLive) return;
        _marker.ReadAdmittance = value;
        NotifyParent();
    }

    public bool ShowVswrReadout   { get => Has(MarkerReadouts.Vswr);         set => SetReadout(MarkerReadouts.Vswr, value); }
    public bool ShowReturnLoss    { get => Has(MarkerReadouts.ReturnLoss);   set => SetReadout(MarkerReadouts.ReturnLoss, value); }
    public bool ShowMismatchLoss  { get => Has(MarkerReadouts.MismatchLoss); set => SetReadout(MarkerReadouts.MismatchLoss, value); }
    public bool ShowQ             { get => Has(MarkerReadouts.Q);            set => SetReadout(MarkerReadouts.Q, value); }

    private bool Has(MarkerReadouts r) => _marker.Readouts.HasFlag(r);

    private void SetReadout(MarkerReadouts r, bool on)
    {
        if (!MarkerIsLive || Has(r) == on) return;
        _marker.Readouts = on ? _marker.Readouts | r : _marker.Readouts & ~r;
        NotifyParent();
    }

    private static IReadOnlyList<ImpedanceReferenceItem> BuildReferenceItems(MarkerInfoBoxViewModel? parent, Marker marker)
    {
        var items = new List<ImpedanceReferenceItem>
        {
            new("Port", MarkerImpedanceReference.Port),
            new("Chart", MarkerImpedanceReference.Chart),
            new("Value", MarkerImpedanceReference.Value),
        };
        if (parent is not null)
            foreach (int port in parent.Trace.MarkerReferencePorts(marker))
                items.Add(new($"Port {port}", MarkerImpedanceReference.Port, port));
        return items;
    }

    private ImpedanceReferenceItem? ItemFor(Marker m) =>
        ReferenceItems.FirstOrDefault(i => i.Reference == m.ImpedanceReference
            && (m.ImpedanceReference != MarkerImpedanceReference.Port || i.Port == m.ImpedanceReferencePort))
        ?? ReferenceItems[0];

    // ---- Precision format (Auto/Fixed/Scientific) -----------------------

    [ObservableProperty]
    private PrecisionFormat _formatString;

    partial void OnFormatStringChanged(PrecisionFormat value)
    {
        if (!MarkerIsLive) return;
        _marker.FormatString = value;
        NotifyParent();
    }

    // ---- Multi-marker / delta mode (Rect plots only) --------------------

    [ObservableProperty]
    private bool _isMulti;

    partial void OnIsMultiChanged(bool value)
    {
        if (!MarkerIsLive) return;
        _marker.IsMulti = value;
        NotifyParent();
        // IsMulti controls whether a vertical line is drawn in the PlotControl.
        // NotifyParent() only redraws the InfoBox, so we must also invalidate the plot.
        _parent.Container.RequestPlotRedraw();
    }

    [ObservableProperty]
    private bool _isDelta;

    partial void OnIsDeltaChanged(bool value)
    {
        if (!MarkerIsLive) return;
        _marker.IsDelta = value;
        NotifyParent();
    }

    // ---- Δ to a reference marker (discussion #52) ------------------------

    /// <summary>"Off", then the name of every other marker on this plot — the markers this one can read its Δ from.</summary>
    public IReadOnlyList<string> DeltaToChoices { get; }

    /// <summary>The position in <see cref="DeltaToChoices"/> of the reference; 0 is Off.</summary>
    [ObservableProperty]
    private int _deltaToIndex;

    partial void OnDeltaToIndexChanged(int value)
    {
        if (!MarkerIsLive) return;
        _marker.DeltaTo = value > 0 && value < DeltaToChoices.Count ? DeltaToChoices[value] : null;
        NotifyParent();
    }

    /// <summary>The markers on this plot reading their Δ from this one when the editor opened: renaming it renames their
    /// reference with it, a letter at a time, without ever passing to another marker that has the name for a moment.</summary>
    private readonly IReadOnlyList<Marker> _deltaFollowers = [];

    /// <summary>Δ to shows where the readout has it: an ordinary marker on a Rect, Smith or Polar plot.</summary>
    public bool ShowDeltaToControls => _parent is not null && !IsContour && !IsSpectrum && !_marker.FreePosition
        && _parent.PlotType is PlotType.Rect or PlotType.Smith or PlotType.Polar;

    // ---- ShowInfoBox toggle ---------------------------------------------

    /// <summary>Info-box visibility is locked ON for Table plots — a Table has no on-canvas way to
    /// re-open a hidden box, so switching to Table forces all boxes on and disables this toggle.</summary>
    public bool CanToggleInfoBox => _parent is null || _parent.PlotType != PlotType.Table;

    [ObservableProperty]
    private bool _showInfoBox;

    partial void OnShowInfoBoxChanged(bool value)
    {
        if (!MarkerIsLive) return;
        _marker.ShowInfoBox = value;
        NotifyParent();
        // Targeted add/remove of THIS marker's InfoBox only — a full rebuild would recreate
        // every InfoBox VM (including the one this editor flyout is bound to) and dismiss the flyout.
        _parent?.Container.SetMarkerInfoBoxVisibility(_marker, _parent.Trace);
        _parent?.Container.RequestPlotRedraw();   // a saved change: one undo step, and the document is dirty
    }

    // ---- The info box's card --------------------------------------------

    /// <summary>The info box drawn on the display's card, or as text alone. A marker that never chose (a file from
    /// before) reads as on: its box has a border.</summary>
    [ObservableProperty]
    private bool _infoBoxCard;

    partial void OnInfoBoxCardChanged(bool value)
    {
        if (!MarkerIsLive) return;
        _marker.InfoBoxCard = value;
        NotifyParent();
    }

    // ---- VSWR enable + value -------------------------------------------

    [ObservableProperty]
    private bool _vswrEnabled;

    partial void OnVswrEnabledChanged(bool value)
    {
        if (!MarkerIsLive) return;
        _marker.VswrEnabled = value;
        NotifyParent();
        _parent?.Container.RequestPlotRedraw();
    }

    [ObservableProperty]
    private string _vswrValueText = "2";

    public void CommitVswrValue()
    {
        if (!MarkerIsLive) return;
        if (NumericText.TryParseDouble(VswrValueText, out double v))
        {
            _marker.VswrValue = v;
            VswrValueText = v.ToString("G6");
            NotifyParent();
            _parent?.Container.RequestPlotRedraw();
        }
        else
        {
            VswrValueText = _marker.VswrValue.ToString("G6");
        }
    }

    // ---- Contour mode (Mode 1 free / Mode 2 snapped) -------------------

    [ObservableProperty]
    private bool _contourSnapped;

    partial void OnContourSnappedChanged(bool value)
    {
        if (!MarkerIsLive) return;
        _marker.ContourSnapped = value;
        _marker.PositionStatic = _parent!.Trace.ResolveContourMarkerPosition(_marker, _marker.PositionStatic);
        NotifyParent();
        _parent.Container.RequestPlotRedraw();
    }

    // ---- Impedance (buffered, contour markers only) ---------------------

    [ObservableProperty]
    private string _impedanceText = "";

    private Complex RealZ0()
    {
        var z0 = _parent!.Trace.Z0;
        return z0 == Complex.Zero ? new Complex(50, 0) : z0;
    }

    public void SyncImpedanceText()
    {
        if (_parent is null || !_parent.Trace.IsContourTrace) return;
        var pos = _marker.PositionStatic;
        // Trace.ContourImpedance is the single Γ→Z conversion — the info box's "Z=" row reads the
        // same call, so this field and that row cannot state different terminations for one marker.
        ImpedanceText = ComplexStringHelper.Format(
            _parent.Trace.ContourImpedance(new Complex(pos.X, pos.Y),
                                           gammaPlane: _parent.PlotType != PlotType.Rect), "G6");
    }

    public void CommitImpedance()
    {
        if (!MarkerIsLive || _parent is null || !_parent.Trace.IsContourTrace) return;
        // An unparseable entry is not an error to report — the field simply snaps back to the
        // marker's actual impedance, which is the correction the user needs to see.
        if (!ComplexStringHelper.TryParse(ImpedanceText, out Complex z)) { SyncImpedanceText(); return; }
        Complex posC = _parent.PlotType == PlotType.Rect
            ? z
            : RfHelpers.Z2G(z / RealZ0());
        var world = new System.Numerics.Vector2((float)posC.Real, (float)posC.Imaginary);
        _marker.PositionStatic = _parent.Trace.ResolveContourMarkerPosition(_marker, world);
        SyncImpedanceText();
        NotifyParent();
        _parent.Container.RequestPlotRedraw();
    }

    // ---- Visibility gates -----------------------------------------------

    public bool IsContour  => _parent is not null && _parent.Trace.IsContourTrace;
    public bool IsSpectrum => _parent is not null && _parent.Trace.IsHarmonicStem;
    public bool IsRectPlot => _parent is not null && _parent.PlotType == PlotType.Rect;

    /// <summary>VSWR controls show only for markers on a Smith/Γ plot (§6.1 gate).</summary>
    public bool ShowVswrControls =>
        _parent is not null &&
        PlotRenderer.VswrAvailableFor(_parent.Container.PlotVM.Plot, _parent.Trace, _marker);

    /// <summary>Contour mode toggle shows only for contour markers.</summary>
    public bool ShowContourModeToggle => _parent is not null && _parent.Trace.IsContourTrace;

    /// <summary>True when the host plot is a Rect chart and not a contour trace.</summary>
    public bool ShowMultiDeltaControls => _parent is not null && _parent.PlotType == PlotType.Rect && !IsContour;

    /// <summary>Z0 line shows only for network matrix traces (S/Y/Z) — the only traces with a
    /// meaningful port reference impedance. Hidden for cube-bound traces (HB spectra, families,
    /// measurement expressions), contours, and derived (stability/gain) traces.</summary>
    public bool ShowZ0Line =>
        _parent is not null && !_parent.Trace.IsCubeBound && !_parent.Trace.IsContourTrace
        && !_parent.Trace.IsDerived;

    /// <summary>Frequency field shown only for traces whose X axis is the network 'freq' axis
    /// (SNP/derived traces). Cube-bound traces (HB spectra, measurement expressions, families,
    /// contours) are swept on other axes and have no editable frequency.</summary>
    public bool ShowFrequencyField =>
        _parent is not null && !_parent.Trace.IsCubeBound && !IsContour && !IsSpectrum;

    /// <summary>Impedance field shown for contour markers.</summary>
    public bool ShowImpedanceField => IsContour;

    /// <summary>
    /// Matrix-format selector is only meaningful where the marker displays a COMPLEX value.
    /// That covers Smith/Polar plots (markers show complex values) and contour markers (the
    /// coordinate/impedance readout is complex Z/Γ) — including contour-on-Rect, where the plot
    /// type alone would otherwise hide it. Hidden for ordinary scalar Rect traces.
    /// Defaults true when no parent (design time).
    /// </summary>
    public bool ShowFormatSelector =>
        _parent is null || _parent.PlotType != PlotType.Rect || IsContour;

    /// <summary>
    /// The impedance format selector shows wherever an impedance is actually READ OUT — a contour
    /// marker's "Z=" row, and a reflection marker (S(i,i)) on any plot type, Rect included. It is a
    /// second selector rather than a reuse of <see cref="ShowFormatSelector"/> because the two
    /// quantities are formatted independently, and because on a Rect plot the Γ selector is
    /// deliberately hidden (the trace value there is scalar) while the impedance is still shown —
    /// which is exactly the case that had no way to change its own format at all.
    /// </summary>
    public bool ShowImpedanceFormatSelector =>
        _parent is null || IsContour || _marker.FreePosition || _parent.Trace.MarkerShowsImpedance(_marker);

    // ---- Design-time instance (AXAML previewer) -------------------------
    //
    //  Usage in MarkerEditorView.axaml:
    //    <Design.DataContext>
    //        <x:Static Member="vm:MarkerEditorViewModel.DesignInstance"/>
    //    </Design.DataContext>

    private static readonly Lazy<MarkerEditorViewModel> _designInstance =
        new(CreateDesignInstance);
    public static MarkerEditorViewModel DesignInstance => _designInstance.Value;

    private static MarkerEditorViewModel CreateDesignInstance()
    {
        var snp   = new SNP(new[] { 1e9, 2e9, 3e9 }, 2, MatrixType.S, MatrixFormat.DB);
        var trace = new Trace(snp, MatrixType.S, 0, 0, DependentVarFormat.Db);
        var marker = new Marker(trace, 2.45e9, isMulti: false, isDelta: false, index: 1)
        {
            Style                  = MarkerStyle.Medium,
            MaximumFractionDigits  = 3,
            UseNormalizedImpedance = false,
            FormatString           = PrecisionFormat.G,
        };
        return new MarkerEditorViewModel(marker);
    }

    // ---- Constructors ---------------------------------------------------

    // Private design-time constructor — _parent is null; guarded in all accessors.
    private MarkerEditorViewModel(Marker marker)
    {
        _marker          = marker;
        _parent          = null!;
        _name            = marker.Name;
#pragma warning disable MVVMTK0034
        _freqDisplayText = (marker.Freq * marker.FreqUnits.Scale()).ToString("G6");
        _showInfoBox     = marker.ShowInfoBox;
        _infoBoxCard     = marker.InfoBoxCard ?? true;
        _vswrEnabled     = marker.VswrEnabled;
        _vswrValueText   = marker.VswrValue.ToString("G6");
        _contourSnapped  = marker.ContourSnapped;
        _impedanceText   = "";
#pragma warning restore MVVMTK0034
        _matrixFormat    = marker.MatrixFormat;
        _impedanceFormat = marker.MatrixFormatImpedance;
        _style           = marker.Style;
        _digits          = marker.MaximumFractionDigits;
        _formatString    = marker.FormatString;
        _isMulti         = marker.IsMulti;
        _isDelta         = marker.IsDelta;
        ReferenceItems   = BuildReferenceItems(null, marker);
        _selectedReference = ItemFor(marker);
        DeltaToChoices   = ["Off"];
    }

    public MarkerEditorViewModel(MarkerInfoBoxViewModel parent)
    {
        _marker      = parent.Marker;
        _parent      = parent;

        _name           = _marker.Name;
#pragma warning disable MVVMTK0034
        _freqDisplayText= (_marker.Freq * _marker.FreqUnits.Scale()).ToString("G6");
        _showInfoBox    = _marker.ShowInfoBox;
        _infoBoxCard    = _marker.InfoBoxCard ?? true;
        _vswrEnabled    = _marker.VswrEnabled;
        _vswrValueText  = _marker.VswrValue.ToString("G6");
        _contourSnapped = _marker.ContourSnapped;
        _impedanceText  = "";
#pragma warning restore MVVMTK0034
        _matrixFormat   = _marker.MatrixFormat;
        _impedanceFormat= _marker.MatrixFormatImpedance;
        _style          = _marker.Style;
        _digits         = _marker.MaximumFractionDigits;
        _formatString   = _marker.FormatString;
        _isMulti        = _marker.IsMulti;
        _isDelta        = _marker.IsDelta;
        ReferenceItems  = BuildReferenceItems(parent, _marker);
        _selectedReference = ItemFor(_marker);
        _readAdmittance = _marker.ReadAdmittance;
        _referenceValueText = ComplexStringHelper.Format(_marker.ImpedanceReferenceValue);
        var others      = parent.Container.PlotVM.Plot.Traces.SelectMany(t => t.Markers).Where(m => m.Id != _marker.Id).ToList();
        DeltaToChoices  = ["Off", .. others.Select(m => m.Name).Distinct(StringComparer.Ordinal)];
        _deltaToIndex   = _marker.DeltaTo is { } to ? Math.Max(0, DeltaToChoices.ToList().IndexOf(to)) : 0;
        _deltaFollowers = others.Where(m => m.DeltaTo == _marker.Name).ToList();
        if (parent.Container.FrequencySourcesFor(_marker) is { } sources)
        {
            ShowSameFrequency  = true;
            SameFrequencyItems = [SameFrequencyOff, .. sources.Where(s => s.Refusal is null).Select(s => new SameFrequencyItem(s.Name, s.Label, s.Id))];
            SyncSameFrequency();
        }
        SyncImpedanceText();
    }

    // ---- Data-point display (always shown) and multi-marker rows --------

    /// <summary>Own trace data description, e.g. "dB(S(2,1))=−12.3 dB ∠−45°".</summary>
    public string OwnDataLine => _parent is null ? "dB(S(2,1)) = −3.45 dB ∠−45°"
        : _parent.Trace.GetEditorDataLine(_marker, showFilePrefix: false);

    /// <summary>Own trace reference impedance, e.g. "Z0=50 Ω" — the reference the readout above is
    /// actually against (the port's own when Z0 Override is off), not the trace's port-1 mirror.</summary>
    public string OwnZ0Line => _parent is null ? "Z0=50 Ω"
        : $"Z0={ComplexStringHelper.Format(_parent.Trace.MarkerZ0)} Ω";

    /// <summary>True when the extra-trace section should be visible: a multi-marker on a Rect plot,
    /// or a contour marker with sibling contour traces to read out beside its own.</summary>
    public bool HasMultiLines =>
        _parent is not null &&
        ((IsMulti && _parent.PlotType == PlotType.Rect) || SiblingContours.Count > 0);

    /// <summary>The OTHER contour traces in this marker's plot, in placement order. Empty unless the
    /// marker sits on a contour — the readout only makes sense between loadpull surfaces.</summary>
    private IReadOnlyList<Trace> SiblingContours =>
        _parent is null || !_parent.Trace.IsContourTrace
            ? Array.Empty<Trace>()
            : _parent.Container.PlotVM.Plot.Traces
                     .Where(t => t.IsContourTrace && t != _parent.Trace).ToList();

    /// <summary>
    /// One item per other trace in the plot.  Values are absolute or delta depending on IsDelta.
    /// For a contour marker these are the plot's other contour metrics at the SAME termination —
    /// the same rows, in the same order, that the info box shows under the marker's own.
    /// </summary>
    public IReadOnlyList<MultiTraceLineItem> MultiLines
    {
        get
        {
            if (!HasMultiLines) return Array.Empty<MultiTraceLineItem>();

            if (_parent!.Trace.IsContourTrace)
            {
                var coord = new Complex(_marker.PositionStatic.X, _marker.PositionStatic.Y);
                return SiblingContours
                    .Select(t => new MultiTraceLineItem
                    {
                        DataText = t.ContourMetricLine(_marker, coord),
                        Z0Text   = "",
                    })
                    .ToList();
            }

            var result = new List<MultiTraceLineItem>();
            foreach (var t in _parent.Container.PlotVM.Plot.Traces)
            {
                if (t == _parent.Trace) continue;
                // An annotation trace is not a reading — see Trace.IsAnnotation. The editor and
                // the info box show the same rows, so the filter is the same filter.
                if (t.IsAnnotation) continue;
                bool tHasZ0 = !t.IsCubeBound && !t.IsContourTrace && !t.IsDerived;
                result.Add(new MultiTraceLineItem
                {
                    // Delegate to Trace.GetMultiMarkerLine so formatting is identical to the InfoBox.
                    DataText = _parent.Trace.GetMultiMarkerLine(_marker, t),
                    Z0Text   = tHasZ0 ? $"Z0={ComplexStringHelper.Format(t.MarkerZ0)} Ω" : "",
                });
            }
            return result;
        }
    }

    // ---- Helpers --------------------------------------------------------

    private void NotifyParent()
    {
        _parent?.OnMarkerMoved();
        _parent?.Container.OnMarkerEdited(_marker);   // every field of the editor comes through here
        MarkerChanged?.Invoke(this, EventArgs.Empty);
        OnPropertyChanged(nameof(OwnDataLine));
        OnPropertyChanged(nameof(HasMultiLines));
        OnPropertyChanged(nameof(MultiLines));
        SyncImpedanceText();
    }

    public string FreqUnitLabel => _marker.FreqUnits.Description();
}
