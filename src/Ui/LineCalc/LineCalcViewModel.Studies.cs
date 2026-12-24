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

    // In the order of OpenDetails, for the window
    public LineCalcField CoverThickness => Details[0];
    public LineCalcField CoverEr => Details[1];
    public LineCalcField CoverTanD => Details[2];
    public LineCalcField FinishBox => Details[3];
    public LineCalcField ShieldBox => Details[4];
    public LineCalcField LowerThickness => Details[5];
    public LineCalcField LowerEr => Details[6];
    public LineCalcField LowerTanD => Details[7];
    public IEnumerable<LineCalcField> OtherDetails => Details.Skip(8);

    /// <summary>A flat grounded lid is over the line. The technology has no say in it, and its height stays while it is off.</summary>
    [ObservableProperty] private bool _shield;

    /// <summary>The line is open above, so there is somewhere for a shield.</summary>
    [ObservableProperty] private bool _canShield;

    partial void OnShieldChanged(bool value)
    {
        if (value && ShieldBox.Value is null or 0) ShieldBox.Value = 2e-3;
        HoldsView = false;   // there is more to show, or less
        UseDetails();
        Refresh();
    }

    public static IReadOnlyList<LineFinishChoice> Finishes { get; } =
    [
        new("None", LineFinish.None), new("ENIG", LineFinish.Enig), new("ENEPIG", LineFinish.Enepig), new("Immersion silver", LineFinish.ImmersionSilver),
        new("Immersion tin", LineFinish.ImmersionTin), new("Immersion gold (DIG)", LineFinish.ImmersionGold), new("HASL, lead-free", LineFinish.Hasl),
    ];

    [ObservableProperty] private LineFinishChoice _finish;

    /// <summary>The metal is open to the air: a finish goes nowhere else.</summary>
    [ObservableProperty] private bool _canChooseFinish;

    partial void OnFinishChanged(LineFinishChoice value)
    {
        FinishBox.Value = LineFinishes.UsualThickness(value.Finish);
        UseDetails();
        Refresh();
    }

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
        if (!_fillingBoard) _typedDetails = true;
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
            Box("FinishT", "Finish thickness", LineCalcQuantity.Length, d.FinishT, LineCalcField.Micrometres),
            Box("Shield", "Shield height", LineCalcQuantity.Length, d.Shield),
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
        _fillingBoard = true;
        Cover = CoverChoices.FirstOrDefault(c => c.Cover == kept) ?? CoverChoices[0];
        _fillingBoard = false;
        UseDetails();
    }

    private void UseDetails()
    {
        bool cover = Cover?.Cover is not (null or LineCover.Air), lower = Element.Details.HasFlag(LineDetailUse.LowerLayer), open = Element.Details.HasFlag(LineDetailUse.Cover);
        (CanChooseFinish, CanShield) = (open && !cover, open);
        foreach (var box in Details)
            box.IsUsed = box.Key switch
            {
                "CoverH" => cover && Element.Details.HasFlag(LineDetailUse.Cover),
                "CoverEr" or "CoverTanD" => cover,
                "FinishT" => CanChooseFinish && Finish.Finish != LineFinish.None,
                "Shield" => open && Shield,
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
            At("Cutout"), Etch: At("Etch"), RoughnessModel: RoughnessModel.Model, Roughness: At("Rough"),
            Shield: At("Shield"), Finish: Finish.Finish, FinishT: At("FinishT"));
    }

    // ── the tabs ────────────────────────────────────────────────────────────────────────────────

    private const int ResultsTab = 0, FrequencyTab = 1, ToleranceTab = 2;

    [ObservableProperty] private int _tab;
    [ObservableProperty] private bool _hasSection;

    partial void OnTabChanged(int value) => ShowNeighbour();

    /// <summary>Redraws where the drawing gains or loses the second line; else only the open tab is worked out.</summary>
    private void ShowNeighbour()
    {
        OnPropertyChanged(nameof(ShowsNeighbour));
        if (ShowsNeighbour != _neighbourDrawn) Refresh(); else StudyAgain();
    }

    private void InitializeStudies()
    {
        LineCalcField Frequency(string key, string label, double hertz) =>
            new(new LineCalcBox(key, label, LineCalcQuantity.Frequency, hertz), hertz, _frequencyUnit, _ => StudyAgain(), _ => { });
        LineCalcField Fraction(string key, string label, double start) =>
            new(new LineCalcBox(key, label, LineCalcQuantity.Number, start), start, null, _ => StudyAgain(), _ => { }, LineCalcField.Percent);
        (StartFrequency, StopFrequency) = (Frequency("Start", "From", 0.1e9), Frequency("Stop", "To", 10e9));
        (HeightTolerance, ErTolerance) = (Fraction("dH", "Heights ±", 0.1), Fraction("dEr", "εr ±", 0.05));
        WidthTolerance = new(new LineCalcBox("dW", "Width ±", LineCalcQuantity.Length, 20e-6), 20e-6, _openLengthsIn, _ => StudyAgain(), _ => { });
        Centres = new(new LineCalcBox("Centres", "Centre to centre", LineCalcQuantity.Length, 0), 0, _openLengthsIn, _ => Refresh(), _ => { }) { Value = null };
        Air = new(new LineCalcBox("Air", "Air above", LineCalcQuantity.Length, 0), 0, _openLengthsIn, _ => { HoldsView = false; Refresh(); }, _ => { }) { Value = null };
        PlotContainer = PlotHost.AddPlot(PlotType.Rect, FreqUnit.GHz, left: 0, top: 0, width: 560, height: 280);
    }

    private void ElementHasStudies()
    {
        HasSection = Element.HasField;
        string kept = Curve;
        if (kept is NextLine or NextPair) kept = IsPair ? NextPair : NextLine;
        if (HasSection) Curves = LineCalcPlot.Curves(Element);
        Curve = Curves.Contains(kept) ? kept : Curves[0];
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
    private const string NextLine = LineCalcPlot.NextLine, NextPair = LineCalcPlot.NextPair;

    /// <summary>From this line's centre to the next one's; empty for the calculator's own choice.</summary>
    public LineCalcField Centres { get; private set; } = null!;

    /// <summary>The curve is the crosstalk to a second line like this one, which the drawing then shows.</summary>
    public bool ShowsNeighbour => Tab == FrequencyTab && Element.HasField && Curve is NextLine or NextPair && Element.Part != LineCalcPart.Coaxial;
    private bool _neighbourDrawn;

    private double NeighbourShown(LineCalcValues given, LineBoardDetails details)
    {
        _neighbourDrawn = ShowsNeighbour;
        return _neighbourDrawn ? CentresOf(Element, given, details, Centres.Value) : 0;
    }

    /// <summary>The distance typed; with none, room for three heights of the board between the two.</summary>
    private static double CentresOf(LineCalcElement element, LineCalcValues given, LineBoardDetails details, double? typed)
    {
        if (typed is { } centres)
            return centres > 0 ? centres : throw TransmissionLineException.Refuse("centres", "Centre to centre must be more than zero.");
        return element.UsualCentres(given, details);
    }

    [ObservableProperty] private IReadOnlyList<string> _curves = LineCalcPlot.Curves(LineCalcElements.All[0]);
    [ObservableProperty] private string _curve = LineCalcPlot.Curves(LineCalcElements.All[0])[0];

    private bool IsPair => Element.IsPair;

    public DataDisplayViewModel PlotHost { get; } = new(new DataSourceLibraryViewModel(), addEmptyPlot: false, selectEmptyPlot: false);
    public PlotContainerViewModel PlotContainer { get; private set; } = null!;
    public Plot Plot => PlotContainer.PlotVM.Plot;

    private LineCalcSweep? _sweep;

    partial void OnCurveChanged(string value)
    {
        if (value is null) return;   // the list is being changed
        Draw();
        ShowNeighbour();
    }

    private async Task SweepAgain(CancellationToken ct, bool draft = false)
    {
        if (!Element.HasField) { ClearStudies(); return; }
        var (element, given, details, f) = (Element, Given(), ReadDetails(), Frequencies());
        bool fromDc = StartFrequency.Value == 0;
        double? next = ShowsNeighbour ? CentresOf(element, given, details, Centres.Value) : null;
        var shown = await Task.Run(() => LineCalcSweep.Run(element, given, details, f, fromDc, next, ct, draft), ct);
        ct.ThrowIfCancellationRequested();
        _sweep = shown;
        Draw();
    }

    private double[] Frequencies()
    {
        Need([StartFrequency, StopFrequency]);
        return LineCalcSweep.Frequencies(StartFrequency.Value!.Value, StopFrequency.Value!.Value);
    }

    private string? _drawn;

    private void Draw()
    {
        if (_sweep is not { } s || Curve is null || !LineCalcPlot.Fill(Plot, s, Curve, ShownUnit.Name, ShownUnit.Scale, sameCurve: Curve == _drawn)) return;
        _drawn = Curve;
        PlotContainer.OnPlotChanged(this, EventArgs.Empty);
        PlotContainer.RequestPlotRedraw();
    }

    // ── tolerance ───────────────────────────────────────────────────────────────────────────────

    public LineCalcField HeightTolerance { get; private set; } = null!;
    public LineCalcField ErTolerance { get; private set; } = null!;
    public LineCalcField WidthTolerance { get; private set; } = null!;
    [ObservableProperty] private IReadOnlyList<LineToleranceShown> _tolerances = [];
    [ObservableProperty] private string _toleranceOf = "";

    private async Task TolerateAgain(CancellationToken ct, bool draft = false)
    {
        if (!Element.HasField) { ClearStudies(); return; }
        Need([HeightTolerance, ErTolerance, WidthTolerance]);
        var (element, given, details, field) = (Element, Given(), ReadDetails(), UsesField);
        string key = element.IsPair ? "Zd" : "Z0";
        var (dh, der, dw) = (HeightTolerance.Value!.Value, ErTolerance.Value!.Value, WidthTolerance.Value!.Value);
        LineCalcAnswer At(LineCalcValues v)
        {
            ct.ThrowIfCancellationRequested();
            return field ? element.AnalyzeField(v, details, ct, draft) : element.Analyze(v);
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

    public int PortCount => IsPair ? 4 : 2;

    /// <summary>The line as a Touchstone file, from 0 Hz, or its R, L, G, C and loss as CSV, over the frequencies of the second tab. Null, and the
    /// status line says why, for boxes that hold no line.</summary>
    public async Task<string?> Export(bool touchstone)
    {
        try
        {
            Need([.. Physical, .. Board]);
            var (element, given, details, f) = (Element, Given(), ReadDetails(), Frequencies());
            var sweep = await Task.Run(() => element.Sweep(given, details, f, 50));
            return touchstone ? LineCalcSweep.Touchstone(sweep) : LineCalcSweep.Csv(sweep);
        }
        catch (TransmissionLineException e) { Refused(e); return null; }
    }

    /// <summary>Stops what is being worked out: the window is closed.</summary>
    public void Cancel()
    {
        _asked++;
        _next = null;
        _running?.Cancel();
        _sharpening?.Cancel();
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
        var there = SchematicTechnology.Of(schematic.EditModel);
        bool same = part.Symbol == SymbolKind.Coax || OnSameBoard(part, there);
        fragment.Components.Add(NameMaterials(part, there));
        if (!schematic.ArmFragmentPlacement(fragment)) return;
        Say(same
            ? "Click on the schematic to place the part."
            : "Click on the schematic to place the part. It simulates on the schematic's own substrate, not the one typed here.");
    }

    /// <summary>The part simulates by the field solver, as the window does.</summary>
    private bool PlacesFieldSolved(SymbolKind kind) => UsesField && ComponentTypeRegistry.HasFieldSwitch(kind);

    /// <summary>The schematic's technology gives <paramref name="part"/> the substrate typed here: on the layer a new part takes, or on
    /// the one chosen here, which the part then names.</summary>
    internal bool OnSameBoard(EditableComponent part, Technology? there)
    {
        bool Matches(LineTechnologyBoard? t) => t is not null
            && Board.All(b => b.Key == "F" || t.Board.TryGetValue(b.Key, out double v) && b.Value is { } typed && Math.Abs(typed - v) <= 1e-6 * Math.Abs(v))
            && (!PlacesFieldSolved(part.Symbol) || IsTechnologyBoard(ReadDetails(), t.Details));
        if (Matches(LineInstance.OnTechnology(there, Element.Part))) return true;
        if (Layer is not { } layer || !Matches(LineInstance.OnTechnology(there, Element.Part, layer))) return false;
        string row = LineFieldInjection.LayerRows(part.Symbol).Signal;
        if (part.Parameters.FirstOrDefault(p => p.Name == row) is not { } named)
            part.Parameters.Add(named = new EditableParameter { Name = row });
        named.Expression = layer;
        return true;
    }

    /// <summary>What lies over and under the metal is what a technology has there, so a placed part finds the same. Etch is the
    /// part's own.</summary>
    private static bool IsTechnologyBoard(LineBoardDetails d, LineBoardDetails t)
    {
        static bool Same(double a, double b) => Math.Abs(a - b) <= 1e-6 * Math.Abs(b);
        return d.Cover == t.Cover && (d.Cover == LineCover.Air || Same(d.CoverH, t.CoverH) && Same(d.CoverEr, t.CoverEr) && Same(d.CoverTanD, t.CoverTanD))
            && Same(d.Roughness, t.Roughness) && (d.Roughness == 0 || d.RoughnessModel == t.RoughnessModel) && !(d.LowerH > 0) && !(d.Cutout > 0) && !(d.Shield > 0) && d.Plating.Count == 0;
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
        if (Element.Part != LineCalcPart.Coaxial)
        {
            var d = ReadDetails();
            return (C3dLines.Planar(Element.Section(v, d with { Finish = LineFinish.None }), length, name, technology), d.Plating.Count > 0 ? "Its metal has no finish there." : null);
        }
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
