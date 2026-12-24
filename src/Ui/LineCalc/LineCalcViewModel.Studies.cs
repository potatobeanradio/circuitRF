// The Line Calculator's board details, and the two tabs that ask the line more than one question: over frequency, and with the
// board's tolerances. Both are worked out only while their tab is open.

using System.Globalization;
using System.Text;
using CircuitRF.Core.Devices;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.ThreeD;
using CircuitRF.Engine.Mom.LineSolver;
using CircuitRF.Render;
using CircuitRF.Render.DataDisplay;
using CircuitRF.Ui.DataDisplay.ViewModels;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.ViewModels;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RfCore;

namespace CircuitRF.Ui.LineCalc;

/// <summary>One line of the tolerance table, as shown.</summary>
public sealed record LineToleranceShown(string Label, string Low, string High, string Change);

public sealed partial class LineCalcViewModel
{
    // ── the board's details ─────────────────────────────────────────────────────────────────────

    private static readonly IReadOnlyList<LineCoverChoice> OpenCovers =
        [new("Air", LineCover.Air), new("Solder mask, coating", LineCover.SolderMask), new("Dielectric", LineCover.Dielectric)];
    private static readonly IReadOnlyList<LineCoverChoice> CoversUnderPlane =
        [new("Same dielectric", LineCover.Air), new("Another dielectric", LineCover.Dielectric)];
    private static readonly IReadOnlyList<LineCoverChoice> NoCover = [new("Nothing to set", LineCover.Air)];

    public static IReadOnlyList<RoughnessChoice> RoughnessModels { get; } =
    [
        new("Hammerstad, RMS", RoughnessModelKind.HammerstadBekkadal), new("Snowball (Huray), Rz", RoughnessModelKind.CannonballHuray),
        new("Gradient, RMS", RoughnessModelKind.Gradient), new("Groisse, RMS", RoughnessModelKind.Groisse),
    ];

    /// <summary>The boxes only the field solver reads.</summary>
    public IReadOnlyList<LineCalcField> Details { get; }

    /// <summary>The first three are the cover's, drawn under the choice of it.</summary>
    public IEnumerable<LineCalcField> CoverBoxes => Details.Take(3);
    public IEnumerable<LineCalcField> OtherDetails => Details.Skip(3);

    /// <summary>The boxes are open: from the start for a technology that has something to say in them.</summary>
    [ObservableProperty] private bool _showDetails;

    /// <summary>The formula's column says so when it leaves out something that is set.</summary>
    [ObservableProperty] private string _formulaHeader = "Formula";

    [ObservableProperty] private IReadOnlyList<LineCoverChoice> _coverChoices;
    [ObservableProperty] private LineCoverChoice? _cover;
    [ObservableProperty] private RoughnessChoice _roughnessModel;

    partial void OnCoverChanged(LineCoverChoice? value)
    {
        if (value is null) return;   // the list is being changed
        UseDetails();
        Refresh();
    }

    partial void OnRoughnessModelChanged(RoughnessChoice value) => Refresh();

    private IReadOnlyList<LineCalcField> OpenDetails(LineBoardDetails d)
    {
        LineCalcField Box(string key, string label, LineCalcQuantity quantity, double start, IReadOnlyList<LineCalcUnit>? units = null) =>
            new(new LineCalcBox(key, label, quantity, start), start, units is null && quantity == LineCalcQuantity.Length ? _openLengthsIn : null, Edited, UnitChosen, units);
        return
        [
            Box("CoverH", "Thickness", LineCalcQuantity.Length, d.CoverH), Box("CoverEr", "εr", LineCalcQuantity.Number, d.CoverEr),
            Box("CoverTanD", "tan δ", LineCalcQuantity.Number, d.CoverTanD),
            Box("LowerH", "H2, lower layer", LineCalcQuantity.Length, d.LowerH), Box("LowerEr", "H2 εr", LineCalcQuantity.Number, d.LowerEr),
            Box("LowerTanD", "H2 tan δ", LineCalcQuantity.Number, d.LowerTanD),
            Box("Cutout", "Opening in the plane", LineCalcQuantity.Length, d.Cutout),
            Box("Etch", "Top narrower by", LineCalcQuantity.Length, d.Etch),
            Box("Rough", "Roughness", LineCalcQuantity.Length, d.Roughness, LineCalcField.Micrometres),
        ];
    }

    /// <summary>Offers what the line on screen has a place for.</summary>
    private void OfferDetails()
    {
        var kept = Cover?.Cover ?? LineCover.Air;
        CoverChoices = Element.Details.HasFlag(LineDetailUse.Cover) ? OpenCovers : Element.Details.HasFlag(LineDetailUse.OtherAbove) ? CoversUnderPlane : NoCover;
        Cover = CoverChoices.FirstOrDefault(c => c.Cover == kept) ?? CoverChoices[0];
        UseDetails();
    }

    private void UseDetails()
    {
        bool cover = Cover?.Cover is not (null or LineCover.Air), lower = Element.Details.HasFlag(LineDetailUse.LowerLayer);
        foreach (var box in Details)
            box.IsUsed = box.Key switch
            {
                "CoverH" => cover && Element.Details.HasFlag(LineDetailUse.Cover),
                "CoverEr" or "CoverTanD" => cover,
                "LowerH" or "LowerEr" or "LowerTanD" => lower,
                "Cutout" => Element.Details.HasFlag(LineDetailUse.Cutout),
                "Etch" => !Element.Details.HasFlag(LineDetailUse.Round),
                _ => true,
            };
    }

    private LineBoardDetails ReadDetails()
    {
        if (!Element.HasField) return LineBoardDetails.Bare;
        Need(Details.Where(d => d.IsUsed));
        var d = TypedDetails();
        // The technology says what is behind the opening
        return _reading?.Under is { } under && d.Cutout > 0 && !(d.LowerH > 0)
            ? d with { LowerH = under.HMeters, LowerEr = under.Er, LowerTanD = under.TanD, LowerPlane = under.Plane } : d;
    }

    private LineBoardDetails TypedDetails()
    {
        double At(string key) => Details.First(d => d.Key == key) is { IsUsed: true, Value: { } v } box
            ? v >= 0 ? v : throw TransmissionLineException.Refuse("negative", "{name} cannot be negative.", ("name", box.Label)) : 0;
        return new(Cover?.Cover ?? LineCover.Air, At("CoverH"), At("CoverEr"), At("CoverTanD"), At("LowerH"), At("LowerEr"), At("LowerTanD"),
            At("Cutout"), Etch: At("Etch"), RoughnessModel: RoughnessModel.Model, Roughness: At("Rough"));
    }

    // ── the tabs ────────────────────────────────────────────────────────────────────────────────

    private const int ResultsTab = 0, FrequencyTab = 1, ToleranceTab = 2;

    [ObservableProperty] private int _tab;
    [ObservableProperty] private bool _hasSection;

    partial void OnTabChanged(int value) => StudyAgain();

    private void InitializeStudies()
    {
        LineCalcField Frequency(string key, string label, double hertz) =>
            new(new LineCalcBox(key, label, LineCalcQuantity.Frequency, hertz), hertz, _frequencyUnit, _ => StudyAgain(), _ => { });
        LineCalcField Fraction(string key, string label, double start) =>
            new(new LineCalcBox(key, label, LineCalcQuantity.Number, start), start, null, _ => StudyAgain(), _ => { }, LineCalcField.Percent);
        (StartFrequency, StopFrequency) = (Frequency("Start", "From", 0.1e9), Frequency("Stop", "To", 10e9));
        (HeightTolerance, ErTolerance) = (Fraction("dH", "Heights ±", 0.1), Fraction("dEr", "εr ±", 0.05));
        WidthTolerance = new(new LineCalcBox("dW", "Width ±", LineCalcQuantity.Length, 20e-6), 20e-6, _openLengthsIn, _ => StudyAgain(), _ => { });
        PlotContainer = PlotHost.AddPlot(PlotType.Rect, FreqUnit.GHz, left: 0, top: 0, width: 560, height: 280);
    }

    private void ElementHasStudies()
    {
        HasSection = Element.HasField;
        if (!HasSection) Tab = ResultsTab;   // the other tabs are for a line with a cross-section
        OnPropertyChanged(nameof(CanPlace));
        OnPropertyChanged(nameof(CanPlaceSnp));
        OnPropertyChanged(nameof(CanPlace3D));
    }

    private CancellationTokenSource? _studying;

    /// <summary>Done when the open tab has its answer.</summary>
    public Task Studied { get; private set; } = Task.CompletedTask;

    /// <summary>Works out the open tab for the boxes as they stand, after the last one of them was typed.</summary>
    private void StudyAgain()
    {
        _studying?.Cancel();
        if (Tab == ResultsTab || PlotContainer is null) return;
        var cancel = _studying = new CancellationTokenSource();
        Studied = Study(cancel.Token);
    }

    private async Task Study(CancellationToken ct)
    {
        try
        {
            await Task.Delay(150, ct);
            if (Tab == FrequencyTab) await SweepAgain(ct); else await TolerateAgain(ct);
        }
        catch (OperationCanceledException) { }
        // Boxes that hold no line: the status line says why
        catch (TransmissionLineException) { if (!ct.IsCancellationRequested) ClearStudies(); }
    }

    private void ClearStudies()
    {
        (_sweep, Tolerances) = (null, []);
        Plot.Traces.Clear();
        PlotContainer.RequestPlotRedraw();
    }

    // ── over frequency ──────────────────────────────────────────────────────────────────────────

    public LineCalcField StartFrequency { get; private set; } = null!;
    public LineCalcField StopFrequency { get; private set; } = null!;
    public static IReadOnlyList<string> Curves { get; } = ["Impedance", "Loss", "Effective εr", "S-parameters"];
    [ObservableProperty] private string _curve = Curves[0];

    public DataDisplayViewModel PlotHost { get; } = new(new DataSourceLibraryViewModel(), addEmptyPlot: false, selectEmptyPlot: false);
    public PlotContainerViewModel PlotContainer { get; private set; } = null!;
    public Plot Plot => PlotContainer.PlotVM.Plot;

    private sealed record SweepShown(bool Pair, bool FromDc, double[] F, LineFieldSweepResult Field, IReadOnlyDictionary<string, double[]>? Formula);
    private SweepShown? _sweep;

    partial void OnCurveChanged(string value) => Draw();

    private async Task SweepAgain(CancellationToken ct)
    {
        if (!Element.HasField) { ClearStudies(); return; }
        var (element, given, details, f) = (Element, Given(), ReadDetails(), Frequencies());
        bool fromDc = StartFrequency.Value == 0;
        var shown = await Task.Run(() =>
        {
            var field = element.Sweep(given, details, f, 50, ct);
            Dictionary<string, double[]>? formula = null;
            if (!element.FieldSolved)
            {
                var at = f.Select(x => element.Analyze(new(given.Keys.ToDictionary(k => k, k => k == "F" ? x : given[k]))).Readings.ToDictionary(r => r.Label, r => r.Value)).ToList();
                formula = at[0].Keys.ToDictionary(k => k, k => at.Select(a => a[k]).ToArray());
            }
            return new SweepShown(element.Electrical.Any(b => b.Key == "Zd"), fromDc, f, field, formula);
        }, ct);
        ct.ThrowIfCancellationRequested();
        _sweep = shown;
        _sweepLength = given["L"];
        Draw();
    }

    private double _sweepLength;

    /// <summary>The frequencies solved. A sweep from zero is solved from its next step: at 0 Hz only the loss and the S-parameters have a
    /// value (<see cref="LineFieldSweepResult.DcS"/>), and the impedance and εeff have no limit.</summary>
    private double[] Frequencies()
    {
        Need([StartFrequency, StopFrequency]);
        double a = StartFrequency.Value!.Value, b = StopFrequency.Value!.Value;
        if (!(a >= 0 && b > a)) throw TransmissionLineException.Refuse("frequency-range", "The sweep runs from zero or more to a higher frequency.");
        return [.. Enumerable.Range(0, 101).Select(i => a + (b - a) * i / 100).Where(f => f > 0)];
    }

    private void Draw()
    {
        if (_sweep is not { } s) return;
        Plot.Traces.Clear();
        double[] Of(Func<LineFieldPoint, double> value) => [.. s.Field.Points.Select(value)];
        double[]? Formula(string label, double per = 1) => s.Formula?.GetValueOrDefault(label)?.Select(x => x / per).ToArray();
        void Add(string label, double[]? y, bool formula = false) { if (y is not null) AddCurve(s.F, y, formula ? label + ", formula" : label, formula); }
        // A curve with a value at 0 Hz, first when the sweep starts there
        void AddFromDc(string label, double atDc, double[]? y, bool formula = false)
        {
            if (y is null) return;
            if (s.FromDc) AddCurve([0, .. s.F], [atDc, .. y], formula ? label + ", formula" : label, formula);
            else Add(label, y, formula);
        }

        switch (Curve)
        {
            case "Impedance" when s.Pair:
                Add("Ze", Of(p => p.ZEven)); Add("Ze", Formula("Ze"), true);
                Add("Zo", Of(p => p.ZOdd)); Add("Zo", Formula("Zo"), true);
                break;
            case "Impedance":
                Add("Z0", Of(p => p.ZMag)); Add("Z0", Formula("Z0"), true);
                break;
            case "Loss" when s.Pair:
                AddFromDc("Even mode", 0, Of(p => p.AlphaEvenDbPerM)); AddFromDc("Even mode", 0, Formula("Loss, even mode", _sweepLength), true);
                AddFromDc("Odd mode", 0, Of(p => p.AlphaTotalDbPerM)); AddFromDc("Odd mode", 0, Formula("Loss, odd mode", _sweepLength), true);
                break;
            case "Loss":
                AddFromDc("Total", 0, Of(p => p.AlphaTotalDbPerM)); AddFromDc("Total", 0, Formula("Loss over the length", _sweepLength), true);
                AddFromDc("Metal", 0, Of(p => p.AlphaConductorDbPerM)); AddFromDc("Dielectric", 0, Of(p => p.AlphaDielectricDbPerM));
                break;
            case "Effective εr" when s.Pair:
                Add("Even mode", Of(p => p.EeffEven)); Add("Even mode", Formula("Effective εr, even mode"), true);
                Add("Odd mode", Of(p => p.EeffOdd)); Add("Odd mode", Formula("Effective εr, odd mode"), true);
                break;
            case "Effective εr":
                Add("εeff", Of(p => p.Eeff)); Add("εeff", Formula("Effective εr"), true);
                break;
            default:
                static double Db(System.Numerics.Complex x) => 20 * Math.Log10(Math.Max(x.Magnitude, 1e-9));
                if (s.Pair)
                {
                    var dc = RFNetwork.SingleEndedToMixedMode(s.Field.DcS);
                    AddFromDc("Sdd21", Db(dc.Sdd[1, 0]), Of(p => Db(p.Sdd21)));
                    AddFromDc("Sdd11", Db(dc.Sdd[0, 0]), Of(p => Db(p.Sdd11)));
                    AddFromDc("Scc21", Db(dc.Scc[1, 0]), Of(p => Db(p.Scc21)));
                }
                else { AddFromDc("S21", Db(s.Field.DcS[1, 0]), Of(p => Db(p.S21))); AddFromDc("S11", Db(s.Field.DcS[0, 0]), Of(p => Db(p.S11))); }
                break;
        }
        Plot.CustomTitleOn = true;
        Plot.CustomTitle = Curve switch
        {
            "Impedance" => "Impedance, Ω", "Loss" => "Loss, dB/m",
            "S-parameters" => string.Create(CultureInfo.InvariantCulture, $"S-parameters, dB, {_sweepLength / ShownUnit.Scale:G4} {ShownUnit.Name} long, 50 Ω"),
            _ => Curve,
        };
        Plot.SetXScale(AxisScale.Linear);
        Plot.Autoscale(force: true);
        // The curves clear of the frame
        var w = Plot.Axes.Window;
        if (w.Width > 0 && w.Height > 0) Plot.Axes.Window = new PlotRect(w.X, w.Y - 0.1 * w.Height, w.Width, 1.2 * w.Height);
        PlotContainer.OnPlotChanged(this, EventArgs.Empty);
        PlotContainer.RequestPlotRedraw();
    }

    /// <summary>Each curve in the next colour, a formula's too: dashes alone are easy to miss where two curves lie close.</summary>
    private void AddCurve(double[] f, double[] y, string label, bool dashed)
    {
        int index = TraceProperties.LineColorOrder[Plot.Traces.Count % TraceProperties.LineColorOrder.Length];
        var trace = new Trace(new SNP([1e9], 1), MatrixType.S, 0, 0, DependentVarFormat.Real, secondaryAxis: false,
            new TraceProperties { LineColorIndex = index, MarkerColorIndex = index, FillColorIndex = index, LineType = dashed ? LineType.Dashed : LineType.Solid, Custom = false })
            { Label = label, CubeName = label, Expression = label, QuantityName = label };
        trace.SetCubeData(f, null, y, "freq", "Hz", PlotType.Rect, Plot.FreqUnits, transformBaked: true);
        Plot.Traces.Add(trace);
    }

    // ── tolerance ───────────────────────────────────────────────────────────────────────────────

    public LineCalcField HeightTolerance { get; private set; } = null!;
    public LineCalcField ErTolerance { get; private set; } = null!;
    public LineCalcField WidthTolerance { get; private set; } = null!;
    [ObservableProperty] private IReadOnlyList<LineToleranceShown> _tolerances = [];
    [ObservableProperty] private string _toleranceOf = "";

    private async Task TolerateAgain(CancellationToken ct)
    {
        if (!Element.HasField) { ClearStudies(); return; }
        Need([HeightTolerance, ErTolerance, WidthTolerance]);
        var (element, given, details, field) = (Element, Given(), ReadDetails(), UsesField);
        string key = element.Electrical.Any(b => b.Key == "Zd") ? "Zd" : "Z0";
        var (dh, der, dw) = (HeightTolerance.Value!.Value, ErTolerance.Value!.Value, WidthTolerance.Value!.Value);
        LineCalcAnswer At(LineCalcValues v)
        {
            ct.ThrowIfCancellationRequested();
            return field ? element.AnalyzeField(v, details, ct) : element.Analyze(v);
        }
        var (nominal, rows) = await Task.Run(() => (At(given).Electrical[key], element.Tolerance(given, key, dh, der, dw, At)), ct);
        ct.ThrowIfCancellationRequested();
        var c = CultureInfo.InvariantCulture;
        ToleranceOf = string.Create(c, $"{(key == "Zd" ? "Differential impedance" : "Z0")} {nominal:F2} Ω");
        Tolerances = [.. rows.Select(r => new LineToleranceShown(r.Label, r.Low.ToString("F2", c), r.High.ToString("F2", c),
            string.Create(c, $"{100 * (r.Low / nominal - 1):+0.0;−0.0} / {100 * (r.High / nominal - 1):+0.0;−0.0} %")))];
    }

    // ── what leaves the window ──────────────────────────────────────────────────────────────────

    /// <summary>The schematic Place goes to, asked when it is pressed.</summary>
    public Func<SchematicViewModel?>? SchematicTarget { get; init; }

    public int PortCount => Element.Electrical.Any(b => b.Key == "Zd") ? 4 : 2;

    /// <summary>The line as a Touchstone file, from 0 Hz, or its R, L, G, C and loss as CSV, over the frequencies of the second tab. Null, and the
    /// status line says why, for boxes that hold no line.</summary>
    public async Task<string?> Export(bool touchstone)
    {
        try
        {
            Need([.. Physical, .. Board]);
            var (element, given, details, f) = (Element, Given(), ReadDetails(), Frequencies());
            var sweep = await Task.Run(() => element.Sweep(given, details, f, 50));
            if (!touchstone) return Csv(sweep);
            using var text = new StringWriter(CultureInfo.InvariantCulture);
            TouchstoneIO.Write(sweep.SnpFromDc(), text);
            return text.ToString();
        }
        catch (TransmissionLineException e) { Refused(e); return null; }
    }

    private static string Csv(LineFieldSweepResult sweep)
    {
        var c = CultureInfo.InvariantCulture;
        bool pair = sweep.MixedModeSnp is not null;
        var text = new StringBuilder(pair
            ? "Freq_Hz,Zdiff_Ohm,Zodd_Ohm,Zeven_Ohm,Eeff_odd,Eeff_even,Rdiff_Ohm_per_m,Ldiff_H_per_m,Gdiff_S_per_m,Cdiff_F_per_m,Loss_metal_dB_per_m,Loss_dielectric_dB_per_m,Loss_dB_per_m\n"
            : "Freq_Hz,Z0_Ohm,Eeff,R_Ohm_per_m,L_H_per_m,G_S_per_m,C_F_per_m,Loss_metal_dB_per_m,Loss_dielectric_dB_per_m,Loss_dB_per_m\n");
        foreach (var p in sweep.Points)
        {
            double[] row = pair
                ? [p.FreqHz, p.ZDiff, p.ZOdd, p.ZEven, p.EeffOdd, p.EeffEven, p.RPerM, p.LPerM, p.GPerM, p.CPerM, p.AlphaConductorDbPerM, p.AlphaDielectricDbPerM, p.AlphaTotalDbPerM]
                : [p.FreqHz, p.ZMag, p.Eeff, p.RPerM, p.LPerM, p.GPerM, p.CPerM, p.AlphaConductorDbPerM, p.AlphaDielectricDbPerM, p.AlphaTotalDbPerM];
            text.Append(string.Join(',', row.Select(x => x.ToString("G9", c)))).Append('\n');
        }
        return text.ToString();
    }

    /// <summary>Stops what is being worked out: the window is closed.</summary>
    public void Cancel()
    {
        _asked++;
        _next = null;
        _running?.Cancel();
        _studying?.Cancel();
    }

    public void Say(string message) => (IsError, Status) = (false, message);

    public bool CanPlace => LineCalcParts.Symbols.ContainsKey(Element.Part);

    /// <summary>Puts the part on the pointer of the schematic, with these dimensions. The board is the schematic's. In a window opened
    /// on a placed part, writes that part instead.</summary>
    [RelayCommand]
    private void Place()
    {
        if (IsInstance) { UpdateInstance(); return; }
        try { Need(Element.Part == LineCalcPart.Coaxial ? Physical.Concat(Board) : Physical); } catch (TransmissionLineException e) { Refused(e); return; }
        if (PartToPlace() is not { } part) return;
        if (SchematicTarget?.Invoke() is not { } schematic) { Say("Open a schematic to place the part in."); return; }
        var fragment = new SchematicEditModel { GridSize = 100.0 };
        fragment.Components.Add(NameMaterials(part, SchematicTechnology.Of(schematic.EditModel)));
        if (!schematic.ArmFragmentPlacement(fragment)) return;
        Say(part.Symbol == SymbolKind.Coax || Board.All(b => b.Box.Quantity == LineCalcQuantity.Frequency || !_technology.TryGetValue(b.Key, out double t) || Math.Abs(b.Value!.Value - t) <= 1e-6 * t) && _technology.Count > 0
                && (!PlacesFieldSolved(part.Symbol) || IsTechnologyBoard(ReadDetails()))
            ? "Click on the schematic to place the part."
            : "Click on the schematic to place the part. It simulates on the schematic's own substrate, not the one typed here.");
    }

    /// <summary>The part simulates by the field solver, as the window does.</summary>
    private bool PlacesFieldSolved(SymbolKind kind) => UsesField && ComponentTypeRegistry.HasFieldSwitch(kind);

    /// <summary>What lies over and under the metal is what the technology has there, so a placed part finds the same. Etch is the
    /// part's own.</summary>
    private bool IsTechnologyBoard(LineBoardDetails d)
    {
        var t = _technologyDetails;
        static bool Same(double a, double b) => Math.Abs(a - b) <= 1e-6 * Math.Abs(b);
        return d.Cover == t.Cover && (d.Cover == LineCover.Air || Same(d.CoverH, t.CoverH) && Same(d.CoverEr, t.CoverEr) && Same(d.CoverTanD, t.CoverTanD))
            && Same(d.Roughness, t.Roughness) && (d.Roughness == 0 || d.RoughnessModel == t.RoughnessModel) && !(d.LowerH > 0) && !(d.Cutout > 0);
    }

    public bool CanPlaceSnp => Element.HasField;

    /// <summary>The 3D view Place in 3D goes to, asked when it is pressed.</summary>
    public Func<ThreeD.C3dEditorViewModel?>? ThreeDTarget { get; init; }

    /// <summary>A line of one cross-section from end to end.</summary>
    public bool CanPlace3D => Element.HasField;

    /// <summary>Puts the line in the 3D view as solids with ports (<see cref="C3dLines"/>), through its Paste.</summary>
    [RelayCommand]
    private void Place3D()
    {
        try
        {
            Need([.. Physical, .. Board]);
            if (ThreeDTarget?.Invoke() is not { } view) { Say("Open a 3D view to place the line in."); return; }
            var (copy, note) = SolidLine(view.Elaboration?.Technology);
            if (view.PasteToPlace(C3dFragment.Serialize(copy)) is { } refusal) { Say(refusal); return; }
            Say(string.Join(" ", new[] { "Click in the 3D view to place the line. Esc leaves it at the origin.", note }.OfType<string>()));
        }
        catch (TransmissionLineException e) { Refused(e); }
    }

    internal (C3dFragment.Payload Copy, string? Note) SolidLine(Technology? technology)
    {
        var v = Given();
        double length = v.Positive("L");
        string name = Element.Part.ToString();
        if (Element.Part != LineCalcPart.Coaxial) return (C3dLines.Planar(Element.Section(v, ReadDetails()), length, name, technology), null);
        double offset = v.NotNegative("Offset");
        Element.Section(v, LineBoardDetails.Bare);   // refuses a pin that does not fit
        return (C3dLines.Coaxial(v.Positive("W"), v.Positive("D"), length, v["Er"], v["TanD"], v["Sigma"], name, technology, offset,
            Material(CoaxMaterials.Dielectric), Material(CoaxMaterials.Conductor)),
            offset > 0 ? "Placed without ports: a coaxial port needs a centred pin." : null);
    }

    /// <summary>Puts an SnP that reads <paramref name="path"/>, which <see cref="Export"/> wrote, on the pointer of <paramref name="schematic"/>.</summary>
    public void PlaceSnp(SchematicViewModel schematic, string path)
    {
        var fragment = new SchematicEditModel { GridSize = 100.0 };
        fragment.Components.Add(SnpToPlace(SnpPathPolicy.ToStored(path, schematic.WorkspaceRoot, schematic.EditModel.SchematicDirectory)));
        if (!schematic.ArmFragmentPlacement(fragment)) return;
        Say($"Click on the schematic to place the SnP. It covers 0 Hz{(StartFrequency.Value > 0 ? $" and {StartFrequency.Text}" : "")} to {StopFrequency.Text} {StopFrequency.Unit.Name}.");
    }

    internal EditableComponent SnpToPlace(string file)
    {
        var part = new EditableComponent { Symbol = SymbolKind.Snp, InstanceName = ComponentTypeRegistry.InstancePrefix(SymbolKind.Snp) + "1" };
        foreach (var d in ComponentTypeRegistry.DefaultParameters(SymbolKind.Snp, PortCount))
            part.Parameters.Add(new EditableParameter
            {
                Name = d.Name, Unit = d.Unit, ShowOnSchematic = d.ShowOnSchematic, Dimension = d.Dimension,
                Expression = d.Name switch
                {
                    "File" => file,
                    "PinConfig" when PortCount == 4 => nameof(SnpPinConfig.DualRow),   // odd ports face even ones: 1 to 2 is one line, 3 to 4 the other
                    _ => d.Expression,
                },
            });
        return part;
    }

    internal EditableComponent? PartToPlace()
    {
        if (!LineCalcParts.Symbols.TryGetValue(Element.Part, out var kind)) return null;
        var part = new EditableComponent { Symbol = kind, InstanceName = ComponentTypeRegistry.InstancePrefix(kind) + "1" };
        foreach (var d in ComponentTypeRegistry.DefaultParameters(kind, 0))
        {
            var row = new EditableParameter { Name = d.Name, Expression = d.Expression, Unit = d.Unit, ShowOnSchematic = d.ShowOnSchematic, Dimension = d.Dimension };
            // A cable's dielectric and metal are its own
            if ((kind == SymbolKind.Coax ? Physical.Concat(Board) : Physical).FirstOrDefault(b => b.Key == LineCalcParts.Box(d.Name)) is { Value: { } value } box)
            {
                // cm and in are not units of the schematic's lengths
                var unit = box.Box.Quantity != LineCalcQuantity.Length || box.Unit.Name is "mm" or "µm" or "mil" ? box.Unit : LineCalcField.Lengths[0];
                row.Expression = (value / (box.Box.Quantity == LineCalcQuantity.Length ? unit.Scale : 1)).ToString("G6", CultureInfo.InvariantCulture);
                if (box.Box.Quantity == LineCalcQuantity.Length) row.Unit = unit.Name;
            }
            part.Parameters.Add(row);
        }
        if (kind == SymbolKind.Coax && RoughnessModel == RoughnessModels[0] && Details.First(d => d.Key == "Rough").Value is > 0 and var rough)
            part.Parameters.Add(new EditableParameter
            {
                Name = MicrostripSubstrateInjection.RoughnessParameter, Expression = (rough * 1e6).ToString("G6", CultureInfo.InvariantCulture), Unit = "um", Dimension = UnitDimension.Length,
            });
        if (PlacesFieldSolved(kind))
        {
            part.Parameters.Add(new EditableParameter { Name = ComponentTypeRegistry.FieldSolveParameter, Expression = "yes" });
            foreach (var (key, name) in new[] { ("Etch", LineFields.EtchParameter), ("Cutout", LineFields.CutoutParameter) })
            {
                var box = Details.First(d => d.Key == key);
                if (!box.IsUsed) continue;
                var unit = box.Unit.Name is "mm" or "µm" or "mil" ? box.Unit : LineCalcField.Lengths[0];
                part.Parameters.Add(new EditableParameter
                {
                    Name = name, Dimension = UnitDimension.Length, Unit = unit.Name,
                    Expression = ((box.Value ?? 0) / unit.Scale).ToString("G6", CultureInfo.InvariantCulture),
                });
            }
        }
        return part;
    }
}
