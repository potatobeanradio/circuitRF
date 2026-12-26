using System.Globalization;
using CircuitRF.Core.Devices;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Design.Layout.PCells;
using CircuitRF.Engine.Mom.LineSolver;
using CircuitRF.Render;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CircuitRF.Ui.LineCalc;

/// <summary>A unit a box can be typed in, and what one of it is in base SI.</summary>
public sealed record LineCalcUnit(string Name, double Scale)
{
    public override string ToString() => Name;
}

/// <summary>One box of the Line Calculator window: a number and its unit.</summary>
public sealed partial class LineCalcField : ObservableObject
{
    public static readonly IReadOnlyList<LineCalcUnit> Lengths =
        [new("mm", 1e-3), new("µm", 1e-6), new("mil", 2.54e-5), new("cm", 1e-2), new("in", 2.54e-2)];
    public static readonly IReadOnlyList<LineCalcUnit> Frequencies = [new("GHz", 1e9), new("MHz", 1e6), new("kHz", 1e3), new("Hz", 1)];
    public static readonly IReadOnlyList<LineCalcUnit> Angles = [new("deg", 1), new("rad", 180 / Math.PI)];
    public static readonly IReadOnlyList<LineCalcUnit> Ohms = [new("Ω", 1)];
    public static readonly IReadOnlyList<LineCalcUnit> Conductivities = [new("S/m", 1)];
    public static readonly IReadOnlyList<LineCalcUnit> Decibels = [new("dB", 1)];
    public static readonly IReadOnlyList<LineCalcUnit> Capacitances = [new("pF", 1e-12), new("fF", 1e-15)];
    public static readonly IReadOnlyList<LineCalcUnit> None = [new("", 1)];

    public static IReadOnlyList<LineCalcUnit> UnitsOf(LineCalcQuantity quantity) => quantity switch
    {
        LineCalcQuantity.Length => Lengths,
        LineCalcQuantity.Frequency => Frequencies,
        LineCalcQuantity.Angle => Angles,
        LineCalcQuantity.Impedance => Ohms,
        LineCalcQuantity.Decibel => Decibels,
        LineCalcQuantity.Conductivity => Conductivities,
        LineCalcQuantity.Capacitance => Capacitances,
        _ => None,
    };

    public static readonly IReadOnlyList<LineCalcUnit> Micrometres = [new("µm", 1e-6)];
    public static readonly IReadOnlyList<LineCalcUnit> Percent = [new("%", 1e-2)];

    private readonly Action<LineCalcField> _edited, _unitChosen;
    private bool _setting;
    // The value behind a number a change of unit wrote, which six digits only round; null once a number is typed
    private double? _held;

    /// <param name="start">What it opens on, base SI.</param>
    /// <param name="unit">The unit to open in, or null for the quantity's first.</param>
    /// <param name="units">The units to offer; null for the quantity's.</param>
    public LineCalcField(LineCalcBox box, double start, LineCalcUnit? unit, Action<LineCalcField> edited, Action<LineCalcField> unitChosen,
        IReadOnlyList<LineCalcUnit>? units = null)
    {
        Box = box;
        (_edited, _unitChosen) = (edited, unitChosen);
        Units = units ?? UnitsOf(box.Quantity);
        _unit = unit ?? Units[0];
        _held = start;
        _text = (start / _unit.Scale).ToString("G6", CultureInfo.InvariantCulture);
    }

    public LineCalcBox Box { get; }
    public string Key => Box.Key;
    public string Label => Box.Label;
    public IReadOnlyList<LineCalcUnit> Units { get; }
    public bool HasUnitChoice => Units.Count > 1;
    public bool HasFixedUnit => Units.Count == 1 && Units[0].Name.Length > 0;

    /// <summary>The box means something for the line on screen.</summary>
    [ObservableProperty] private bool _isUsed = true;

    [ObservableProperty] private string _text;
    [ObservableProperty] private LineCalcUnit _unit;

    /// <summary>The value in base SI (degrees for an angle), or null when the box holds no number. A decimal comma is read
    /// as a point.</summary>
    public double? Value
    {
        get => _held ?? (double.TryParse(Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
               && double.IsFinite(v) ? v * Unit.Scale : null);
        set
        {
            _held = null;
            _setting = true;
            Text = value is { } v ? (v / Unit.Scale).ToString("G6", CultureInfo.InvariantCulture) : "";
            _setting = false;
        }
    }

    /// <summary>Shows <paramref name="text"/>, for exactly <paramref name="held"/> when that is given, and says nothing of it.</summary>
    public void Rewrite(string text, double? held = null)
    {
        (_held, _setting) = (held, true);
        Text = text;
        _setting = false;
    }

    /// <summary>Fills the box with <paramref name="value"/> as it opens with one: exactly that until it is typed over, whatever the text
    /// rounds to.</summary>
    public void Restore(double value) => (Value, _held) = (value, value);

    /// <summary>The number, the unit and the value behind them of <paramref name="other"/>, which names the same quantity.</summary>
    public void TakeFrom(LineCalcField other)
    {
        _setting = true;
        (Unit, Text, _held) = (other.Unit, other.Text, other._held);
        _setting = false;
    }

    partial void OnTextChanged(string value)
    {
        if (_setting) return;
        _held = null;
        _edited(this);
    }

    /// <summary>A new unit restates the same quantity: the number is converted and the line does not change.</summary>
    partial void OnUnitChanged(LineCalcUnit? oldValue, LineCalcUnit newValue)
    {
        if (_setting || oldValue is null || newValue is null) return;
        // Unit is already the new one here
        if ((_held ?? Value / newValue.Scale * oldValue.Scale) is { } v)
        {
            _held = v;
            _setting = true;
            Text = (v / newValue.Scale).ToString("G6", CultureInfo.InvariantCulture);
            _setting = false;
        }
        _unitChosen(this);
    }
}

/// <summary>A dimension synthesis can change, by its box's key.</summary>
public sealed record LineDimensionChoice(string Key, string Label)
{
    public override string ToString() => Label;
}

/// <summary>One line of the results, as shown: from the field solver, and from the part's formula.</summary>
public sealed record LineCalcRow(string Label, string Field, string Formula);

/// <summary>Which answer Analyze and Synthesize go by.</summary>
public sealed record LineCalcMethod(string Label, bool Field)
{
    public override string ToString() => Label;
}

/// <summary>What is over the metal, as offered for the line on screen.</summary>
public sealed record LineCoverChoice(string Label, LineCover Cover)
{
    public override string ToString() => Label;
}

/// <summary>What is plated on the open metal.</summary>
public sealed record LineFinishChoice(string Label, LineFinish Finish)
{
    public override string ToString() => Label;
}

/// <summary>A roughness model, and what its number is.</summary>
public sealed record RoughnessChoice(string Label, RoughnessModelKind Model)
{
    public override string ToString() => Label;
}

/// <summary>
/// Tools ▸ Line Calculator. Analyze takes the physical boxes to the electrical ones and Synthesize takes them back; the results
/// always describe the physical boxes as they stand. The boxes and every number are the chosen <see cref="LineCalcElement"/>'s.
/// A line with a cross-section has two answers side by side, the field solve and the part's own formula, and <see cref="Method"/>
/// says which of them the two buttons go by.
/// </summary>
public sealed partial class LineCalcViewModel : ObservableObject
{
    public const string ToolName = LineCalcElement.ToolName;

    private readonly Dictionary<LineCalcPart, (IReadOnlyList<LineCalcField> Physical, IReadOnlyList<LineCalcField> Electrical)> _boxes = [];
    // One board for every part: a substrate typed for one line is there for the next
    private readonly Dictionary<string, LineCalcField> _substrate = [];

    public IReadOnlyList<LineCalcElement> Elements => LineCalcElements.All;
    public IReadOnlyList<LineCalcMethod> Methods { get; } = [new("Field solver", true), new("Formula", false)];

    [ObservableProperty] private LineCalcElement _element;
    [ObservableProperty] private LineCalcMethod _method;
    [ObservableProperty] private bool _canChooseMethod;
    [ObservableProperty] private IReadOnlyList<LineCalcField> _physical = [];
    [ObservableProperty] private IReadOnlyList<LineCalcField> _electrical = [];
    [ObservableProperty] private IReadOnlyList<LineCalcField> _board = [];
    [ObservableProperty] private IReadOnlyList<LineDimensionChoice> _adjustChoices = [];
    [ObservableProperty] private LineDimensionChoice? _adjust;
    [ObservableProperty] private bool _canChooseAdjust;

    [ObservableProperty] private IReadOnlyList<LineCalcRow> _results = [];
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _isError;

    /// <summary>The cross-section drawn; null for a part that has none.</summary>
    [ObservableProperty] private LineCrossSection? _section;
    [ObservableProperty] private bool _fieldInDb;
    [ObservableProperty] private bool _fieldArrows;
    [ObservableProperty] private CrossSectionFieldMap? _fieldMap;

    public IReadOnlyList<LineCalcUnit> LengthUnits => LineCalcField.Lengths;

    /// <summary>The unit every length is in, and choosing one puts them all in it; null while boxes were set one by one to
    /// different units.</summary>
    [ObservableProperty] private LineCalcUnit? _lengthUnit;

    /// <summary>The unit results and drawings are written in.</summary>
    [ObservableProperty] private LineCalcUnit _shownUnit;

    /// <summary>An answer is being worked out.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(FieldIsOld)), NotifyPropertyChangedFor(nameof(FormulaIsOld))] private bool _isSolving;

    /// <summary>The numbers in that column are for the dimensions before the last edit.</summary>
    public bool FieldIsOld => IsSolving && Element.HasField;
    public bool FormulaIsOld => (IsSolving || _drag is { Moved: true, FormulaLags: true }) && Element.FieldSolved;

    private readonly LineCalcUnit _frequencyUnit;
    private LineCalcUnit _openLengthsIn;   // for the boxes of a part not shown yet
    private bool _settingUnits;
    private LineCalcAnswer? _field, _formula;

    /// <param name="technology">The board and the length unit to open on; null for the window's own board.</param>
    /// <param name="length">The unit lengths open in when no technology says; null for mm.</param>
    /// <param name="frequency">The unit the frequency opens in; null for GHz.</param>
    /// <param name="instance">The placed part to open on; null for a window of its own.</param>
    public LineCalcViewModel(Technology? technology = null, LayoutUnit? length = null, string? frequency = null, LineCalcInstance? instance = null)
    {
        (_instance, _reading) = (instance, instance?.Loaded);
        _technology = technology;
        OpenMaterials(technology);
        _element = _reading is { } on ? LineCalcElements.Of(on.Part) : LineCalcElements.All[0];
        var details = _reading?.Details ?? BoardOf(_element)?.Details ?? LineBoardDetails.Bare;
        string name = (technology?.DefaultDisplayUnit ?? length) is { } unit ? LayoutUnits.Suffix(unit) : "";
        _lengthUnit = _shownUnit = _openLengthsIn = LengthUnits.FirstOrDefault(u => u.Name == name) ?? LengthUnits[0];
        _frequencyUnit = LineCalcField.Frequencies.FirstOrDefault(u => u.Name == frequency) ?? LineCalcField.Frequencies[0];
        _method = _methodChosen = Methods[_reading is { FieldSolved: false } r && ComponentTypeRegistry.HasFieldSwitch(LineCalcParts.Symbols[r.Part]) ? 1 : 0];
        _roughnessModel = RoughnessModels[0];
        _finish = Finishes[0];
        Details = OpenDetails(details);
        _showDetails = !details.IsBare;
        _coverChoices = OpenCovers;
        _cover = OpenCovers.First(c => c.Cover == details.Cover);
        InitializeStudies();
        OnElementChanged(_element);
        if (instance is not null) Follow(instance);
    }

    /// <summary>The box <paramref name="key"/> of the part on screen.</summary>
    public LineCalcField this[string key] => Shown.Concat(Details).First(f => f.Key == key);

    private IEnumerable<LineCalcField> Shown => Physical.Concat(Electrical).Concat(Board);

    /// <summary>The answer on top is the field solver's.</summary>
    private bool UsesField => Method.Field;

    partial void OnElementChanged(LineCalcElement value)
    {
        HoldsView = false;
        _opened = "";
        _place = default;
        var before = Physical;
        bool reread = _instance is not null && _reading?.Part != value.Part && before.Count > 0;
        if (reread) ReadInstanceAs(value);
        if (!_boxes.TryGetValue(value.Part, out var boxes))
            _boxes[value.Part] = boxes = ([.. value.Physical.Select(New)], [.. value.Electrical.Select(New)]);
        if (reread) CarryOver(before, boxes.Physical, value);
        Physical = boxes.Physical;
        Electrical = boxes.Electrical;
        Board = [.. value.Substrate.Select(b =>
        {
            // The same quantity can be named for the part (H between a stripline's planes): the box follows, its number stays
            string kept = SubstrateKey(value, b.Key);
            if (_substrate.TryGetValue(kept, out var held) && held.Box == b) return held;
            var box = New(b);
            if (held is not null) box.TakeFrom(held);
            return _substrate[kept] = box;
        })];
        AdjustChoices = [.. value.Adjustable.Select(key => new LineDimensionChoice(key, value.AdjustLabel(key)))];
        Adjust = AdjustChoices.FirstOrDefault();
        CanChooseAdjust = AdjustChoices.Count > 1;
        CanChooseMethod = value.HasField;
        // A line with one answer shows which; the choice made comes back with a line that has both
        _settingMethod = true;
        Method = Methods[(CanChooseMethod ? _methodChosen.Field : value.HasField) ? 0 : 1];
        _settingMethod = false;
        (_field, _formula, Section, FieldMap) = (null, null, null, null);
        OnPropertyChanged(nameof(ElementRow));
        OfferLayers();
        OfferDetails();
        TakeBoard();
        if (reread) ShowBoardDetails();
        ReadLengthUnit();
        OnPropertyChanged(nameof(ShowMaterials));
        ElementHasStudies();
        Refresh();
        if (reread && _reading is null) (IsError, Status) = (true, _notThisPart);

        LineCalcField New(LineCalcBox box) => new(box, Start(value, box), box.Quantity switch
        {
            LineCalcQuantity.Length => StatedUnit(value, box) ?? _openLengthsIn, LineCalcQuantity.Frequency => _frequencyUnit, _ => null,
        }, Edited, UnitChosen);
    }

    /// <summary>The lines on a board share one; a cable's dielectric and metal are its own.</summary>
    private static string SubstrateKey(LineCalcElement element, string box) =>
        element.Part == LineCalcPart.Coaxial && box != "F" ? "cable " + box : box;

    private LineCalcMethod _methodChosen;
    private bool _settingMethod;

    partial void OnMethodChanged(LineCalcMethod value)
    {
        if (_settingMethod) return;
        _methodChosen = value;
        Refresh();
    }

    /// <summary>What a box opens on: the technology's number for the board, and for a dimension the part's own, a strip's in
    /// proportion to the technology's substrate, as three digits in the unit shown.</summary>
    private double Start(LineCalcElement element, LineCalcBox box)
    {
        if (_reading is { } placed && placed.Part == element.Part && placed[box.Key] is { } stated) return stated;
        if (box.Quantity == LineCalcQuantity.Frequency && _instance?.FrequencyHz is { } at) return at;
        // A cable is on no board
        if (element.Part == LineCalcPart.Coaxial)
            switch (box.Key)
            {
                case "W": return CoaxialLineModel.DefaultInnerMeters;
                case "D": return CoaxialLineModel.DefaultOuterMeters;
                case "Er": return CoaxialLineModel.DefaultEpsR;
                case "TanD": return CoaxialLineModel.DefaultTanD;
                case "Sigma": return box.Default;
            }
        var technology = BoardOf(element)?.Board;
        if (element.Substrate.Contains(box) && technology?.TryGetValue(box.Key, out double board) == true) return board;
        if (box.Quantity != LineCalcQuantity.Length) return box.Default;
        double value = box.Default;
        if (element.ScalesWithHeight.Contains(box.Key) && technology?.TryGetValue("H", out double h) == true)
            value *= h / element.Substrate.First(b => b.Key == "H").Default;
        return double.Parse((value / _openLengthsIn.Scale).ToString("G3", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)
               * _openLengthsIn.Scale;
    }

    partial void OnLengthUnitChanged(LineCalcUnit? value)
    {
        if (_settingUnits || value is null) return;
        _openLengthsIn = ShownUnit = value;
        _settingUnits = true;
        foreach (var box in _boxes.Values.SelectMany(b => b.Physical.Concat(b.Electrical)).Concat(_substrate.Values).Concat(Details).Append(WidthTolerance).Append(Air).Append(Centres))
            if (box.Box.Quantity == LineCalcQuantity.Length && box.Units == LineCalcField.Lengths) box.Unit = value;
        _settingUnits = false;
        ShowRows();
    }

    private void UnitChosen(LineCalcField box)
    {
        if (_settingUnits || !Shown.Concat(Details).Contains(box)) return;
        ReadLengthUnit();
        ShowRows();
    }

    private void ReadLengthUnit()
    {
        var units = Shown.Concat(Details).Where(f => f.Box.Quantity == LineCalcQuantity.Length && f.Units == LineCalcField.Lengths)
            .Select(f => f.Unit).Distinct().ToList();
        _settingUnits = true;
        LengthUnit = units.Count == 1 ? units[0] : null;
        _settingUnits = false;
        ShownUnit = LengthUnit ?? Physical.First(f => f.Box.Quantity == LineCalcQuantity.Length).Unit;
    }

    private void Edited(LineCalcField box)
    {
        if (!Shown.Concat(Details).Contains(box)) return;   // being filled, not typed
        _opened = "";
        Took(box);
        Refresh();
    }

    /// <summary>A box now holds a number of the user's.</summary>
    private void Took(LineCalcField box)
    {
        if (Electrical.Contains(box))
            foreach (var (key, value) in Element.Restate(Given(), box.Key)) this[key].Value = value;
        TypedOver(box);
        if (Board.Contains(box)) _typedBoard.Add(SubstrateKey(Element, box.Key));
        if (Details.Contains(box) && box != ShieldBox && box != FinishBox) _typedDetails = true;   // a technology has neither
    }

    /// <summary>What to do with an answer besides showing it.</summary>
    private enum Then { Compare, FillElectrical, Nothing }

    /// <summary>A question for the solvers, put with everything it depends on.</summary>
    private sealed record Job(int Asked, LineCalcElement Element, LineCalcValues Given, LineBoardDetails Details, Then Then, bool UsesField, LineCrossSection? Draw, bool Magnetic, IReadOnlyList<double>? Drive, CrossSectionFieldMap? Over);

    private int _asked;                 // the newest question; an older one's answer is dropped
    private Job? _next;
    private CancellationTokenSource? _running;
    private bool _busy;

    /// <summary>Done when no answer is being worked out.</summary>
    public Task Settled { get; private set; } = Task.CompletedTask;

    /// <summary>Physical to electrical.</summary>
    [RelayCommand]
    private Task Analyze() => Describe(Then.FillElectrical);

    /// <summary>Electrical to physical. Off the UI thread: a field solve is repeated until the dimensions are found.</summary>
    [RelayCommand]
    private async Task Synthesize()
    {
        var (element, adjust, usesField) = (Element, Adjust?.Key, UsesField);
        LineCalcValues given;
        LineBoardDetails details;
        try
        {
            // The boxes about to be written may be empty, and so may the electrical ones that are not aimed at
            Need([.. Electrical.Where(f => element.Targets(adjust).Contains(f.Key)), .. Board, .. Physical.Where(f => !element.Solved(adjust).Contains(f.Key))]);
            (given, details) = (Given(), ReadDetails());
        }
        catch (TransmissionLineException e) { Refused(e); return; }

        int asked = ++_asked;
        _next = null;
        _running?.Cancel();
        var cancel = _running = new CancellationTokenSource();
        (IsError, Status) = (false, Calculating);
        IReadOnlyDictionary<string, double>? found = null;
        TransmissionLineException? refused = null;
        try
        {
            found = await Task.Run(() => usesField ? element.SynthesizeField(given, details, adjust, cancel.Token) : element.Synthesize(given, adjust));
        }
        catch (TransmissionLineException e) { refused = e; }
        catch (OperationCanceledException) { return; }
        if (asked != _asked) return;   // a box or the part was changed meanwhile; the answer is not for what is shown

        foreach (var (key, value) in found ?? new Dictionary<string, double>()) this[key].Value = value;
        // The results describe the boxes as they are shown, rounding included, and after a refusal the boxes stand as they were.
        // One dimension meets one number, and the other electrical boxes are then what came of it.
        asked = _asked + 1;
        await Describe(found is not null && element.Targets(adjust).Count < Electrical.Count ? Then.FillElectrical : Then.Nothing);
        if (refused is not null && asked == _asked) Refused(refused);
    }

    private const string Calculating = "Calculating…";

    private void Refresh() => _ = Describe(Then.Compare);

    /// <summary>The results for the physical boxes as they stand. A closed form answers before this returns; a field solve off the
    /// UI thread, one at a time and the newest boxes next.</summary>
    private Task Describe(Then then)
    {
        int asked = ++_asked;
        _next = null;
        _running?.Cancel();
        _sharpening?.Cancel();
        (IsError, Status) = (false, "");
        LineCalcValues given;
        LineBoardDetails details;
        LineCrossSection? draw;
        bool usesField = UsesField;
        bool solves = Element.HasField || Element.FieldSolved;
        try
        {
            Need([.. Physical, .. Board]);
            (given, details) = (Given(), ReadDetails());
            FormulaHeader = details.IsBare ? "Formula" : "Formula, bare line";
            draw = Element.HasField ? Drawn(Element.Section(given, AsDrawn(given, details))) : null;
            // With its field shown a line is drawn anew once it has one: its outline alone first would flash
            if (!ShowField || draw is null) (Section, FieldMap) = (draw, null);
            if (!Element.FieldSolved)
            {
                _formula = null;
                try { _formula = Element.Analyze(given); }
                catch (TransmissionLineException) when (usesField) { }   // the field solve has the last word on these dimensions
                if (_formula is not null) Take(_formula, usesField ? null : then);
            }
        }
        catch (TransmissionLineException e) { Blank(e); return Task.CompletedTask; }

        StudyAgain();
        if (!solves) { IsSolving = false; return Task.CompletedTask; }
        _next = new(asked, Element, given, details, then, usesField, ShowField ? draw : null, FieldShown.Shown == LineFieldShown.Magnetic,
            DriveShown, HoldsView ? FieldMap : null);
        IsSolving = true;
        if (usesField || Element.FieldSolved) Status = Calculating;
        return _busy ? Settled : Settled = SolveNext();
    }

    /// <summary>The first line driven and its neighbour quiet; null for a line on its own.</summary>
    private IReadOnlyList<double>? DriveShown => ShowsNeighbour ? IsPair ? [1, -1, 0, 0] : [1, 0] : null;

    private async Task SolveNext()
    {
        _busy = true;
        try
        {
            while (_next is { } job)
            {
                _next = null;
                var cancel = _running = new CancellationTokenSource();
                try
                {
                    if (job.Element.HasField)
                    {
                        var mapping = job.Draw is not { } drawn ? null
                            : Task.Run(() => LineCrossSectionRenderer.FieldMap(drawn, job.Given["F"], job.Magnetic, job.Drive, cancel.Token, job.Over));
                        var answer = await Task.Run(() => job.Element.AnalyzeField(job.Given, job.Details, cancel.Token));
                        var map = mapping is null ? null : await mapping;
                        if (job.Asked != _asked) continue;
                        _field = answer;
                        if (map is not null) (Section, FieldMap) = (job.Draw, map);
                        Take(answer, job.UsesField ? job.Then : null);
                        if (job.Details.Shield > 0)
                        {
                            var shield = await Task.Run(() => job.Element.ShieldRows(job.Given, job.Details, cancel.Token));
                            if (job.Asked != _asked) continue;
                            _field = answer with { Readings = [.. answer.Readings, .. shield] };
                            ShowRows();
                        }
                    }
                    if (job.Element.FieldSolved)
                    {
                        var answer = await Task.Run(() => job.Element.Analyze(job.Given));
                        if (job.Asked != _asked) continue;
                        _formula = answer;
                        Take(answer, job.UsesField ? null : job.Then);
                    }
                }
                catch (OperationCanceledException) { continue; }
                catch (TransmissionLineException e)
                {
                    if (job.Asked != _asked) continue;
                    if (job.Draw is not null) Section = job.Draw;
                    Blank(e);
                }
                IsSolving = false;
                if (_next is null) await Sharpen();
            }
        }
        finally { _busy = false; }
    }

    // The drawing's size, and the finer field being solved for it
    private (double Width, double Height) _drawing;
    private int _sizes;
    private CancellationTokenSource? _sharpening;

    /// <summary>The drawing is this large now: one made larger has its field solved finer, once it stays that size.</summary>
    public async void DrawnAt(double width, double height)
    {
        _drawing = (width, height);
        int size = ++_sizes;
        await Task.Delay(200);
        if (size == _sizes) SharpenIfIdle();
    }

    private void SharpenIfIdle()
    {
        if (_busy) return;   // the solve now running ends with it
        Settled = Alone();
        async Task Alone()
        {
            _busy = true;
            try { await Sharpen(); }
            finally { _busy = false; }
            if (_next is not null) await SolveNext();
        }
    }

    /// <summary>Solves the field shown again on a finer grid, where the drawing is large enough to show the difference.</summary>
    private async Task Sharpen()
    {
        while (_drag is null && FieldMap is { } map && Section is { } section && this["F"].Value is { } f)
        {
            var grid = LineCrossSectionRenderer.FieldGrid(section, _drawing.Width, _drawing.Height);
            if (grid.Columns <= 1.2 * map.Nx && grid.Rows <= 1.2 * map.Ny) return;
            grid = (Math.Max(grid.Columns, map.Nx), Math.Max(grid.Rows, map.Ny));
            var (cancel, drive) = (_sharpening = new CancellationTokenSource(), DriveShown);
            try
            {
                var fine = await Task.Run(() => LineCrossSectionRenderer.FieldMap(section, f, map.Magnetic, drive, cancel.Token, map, grid: grid));
                if (cancel.IsCancellationRequested || !ReferenceEquals(FieldMap, map)) return;
                FieldMap = fine;
            }
            catch (OperationCanceledException) { return; }
            catch (TransmissionLineException) { return; }
        }
    }

    /// <summary>Shows <paramref name="answer"/>. <paramref name="then"/> is null for the answer that is only there to compare with.</summary>
    private void Take(LineCalcAnswer answer, Then? then)
    {
        if (then == Then.FillElectrical)
            foreach (var (key, value) in answer.Electrical) this[key].Value = value;
        ShowRows();
        if (then is null) return;
        (IsError, Status) = (false, string.Join(" ", answer.Warnings.Prepend(_opened).Where(w => w.Length > 0)));
        if (then == Then.Compare && Status.Length == 0 && !answer.Electrical.All(e => Agrees(this[e.Key], e.Value)))
            Status = "Physical and Electrical differ. Analyze updates Electrical; Synthesize updates Physical.";
        if (Shield && CanShield && !UsesField) Status = $"{LineBoardDetails.FormulaHasNoShield} {Status}".TrimEnd();
    }

    private void Refused(TransmissionLineException e) => (IsError, Status) = (true, e.Message);

    /// <summary>The dimensions as typed have no results.</summary>
    private void Blank(TransmissionLineException e)
    {
        (_field, _formula, FieldMap, HoldsView) = (null, null, null, false);
        Results = [.. Results.Select(r => r with { Field = Nothing, Formula = Nothing })];
        IsSolving = false;
        Refused(e);
    }

    private const string Nothing = "—";

    private void ShowRows()
    {
        // The field's rows for a shield come after those both have
        if ((_field?.Readings.Count > _formula?.Readings.Count ? _field : _formula ?? _field) is not { } rows) return;
        string At(LineCalcAnswer? answer, int i) => answer is null || i >= answer.Readings.Count ? Nothing : Format(answer.Readings[i]);
        Results = [.. rows.Readings.Select((r, i) => new LineCalcRow(r.Label, At(_field, i), At(_formula, i)))];
    }

    private static bool Agrees(LineCalcField box, double value) =>
        box.Value is { } shown && Math.Abs(shown - value) <= 1e-3 * Math.Abs(value) + box.Box.Quantity switch
        {
            LineCalcQuantity.Angle => 0.1, LineCalcQuantity.Impedance or LineCalcQuantity.Decibel => 0.01, _ => 0,
        };

    // Lengths in the unit the dimensions are typed in
    private string Format(LineCalcReading r) => r.Text(ShownUnit.Name, ShownUnit.Scale) ?? Nothing;

    private LineCalcValues Given() => new(Shown.Where(f => f.Value is not null).ToDictionary(f => f.Key, f => f.Value!.Value));

    private static void Need(IEnumerable<LineCalcField> boxes)
    {
        if (boxes.FirstOrDefault(f => f.Value is null) is { } empty) throw TransmissionLineException.Refuse("empty-box", "{box}: type a number.", ("box", empty.Label));
    }
}
