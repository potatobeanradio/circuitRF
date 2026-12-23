using System.Globalization;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.PCells;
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

    private readonly Action<LineCalcField> _edited, _unitChosen;
    private bool _setting;
    // The value behind a number a change of unit wrote, which six digits only round; null once a number is typed
    private double? _held;

    /// <param name="start">What it opens on, base SI.</param>
    /// <param name="unit">The unit to open in, or null for the quantity's first.</param>
    public LineCalcField(LineCalcBox box, double start, LineCalcUnit? unit, Action<LineCalcField> edited, Action<LineCalcField> unitChosen)
    {
        Box = box;
        (_edited, _unitChosen) = (edited, unitChosen);
        Units = UnitsOf(box.Quantity);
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

/// <summary>One line of the results, as shown.</summary>
public sealed record LineCalcRow(string Label, string Value);

/// <summary>
/// Tools ▸ Line Calculator. Analyze takes the physical boxes to the electrical ones and Synthesize takes them back; the results
/// always describe the physical boxes as they stand. The boxes and every number are the chosen <see cref="LineCalcElement"/>'s.
/// </summary>
public sealed partial class LineCalcViewModel : ObservableObject
{
    public const string ToolName = LineCalcElement.ToolName;

    private readonly Dictionary<LineCalcPart, (IReadOnlyList<LineCalcField> Physical, IReadOnlyList<LineCalcField> Electrical)> _boxes = [];
    // One board for every part: a substrate typed for one line is there for the next
    private readonly Dictionary<string, LineCalcField> _substrate = [];

    public IReadOnlyList<LineCalcElement> Elements => LineCalcElements.All;

    [ObservableProperty] private LineCalcElement _element;
    [ObservableProperty] private IReadOnlyList<LineCalcField> _physical = [];
    [ObservableProperty] private IReadOnlyList<LineCalcField> _electrical = [];
    [ObservableProperty] private IReadOnlyList<LineCalcField> _board = [];
    [ObservableProperty] private IReadOnlyList<LineDimensionChoice> _adjustChoices = [];
    [ObservableProperty] private LineDimensionChoice? _adjust;
    [ObservableProperty] private bool _canChooseAdjust;

    [ObservableProperty] private IReadOnlyList<LineCalcRow> _results = [];
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _isError;

    public IReadOnlyList<LineCalcUnit> LengthUnits => LineCalcField.Lengths;

    /// <summary>The unit every length is in, and choosing one puts them all in it; null while boxes were set one by one to
    /// different units.</summary>
    [ObservableProperty] private LineCalcUnit? _lengthUnit;

    /// <summary>The results are being worked out again; the ones shown are for the dimensions before the last edit.</summary>
    [ObservableProperty] private bool _isSolving;

    private readonly LineCalcUnit _frequencyUnit;
    private LineCalcUnit _openLengthsIn;   // for the boxes of a part not shown yet
    private bool _settingUnits;
    private LineCalcAnswer? _shown;

    private readonly IReadOnlyDictionary<string, double> _technology = new Dictionary<string, double>();   // its board, by box key

    /// <param name="technology">The board and the length unit to open on; null for the window's own board.</param>
    /// <param name="length">The unit lengths open in when no technology says; null for mm.</param>
    /// <param name="frequency">The unit the frequency opens in; null for GHz.</param>
    public LineCalcViewModel(Technology? technology = null, LayoutUnit? length = null, string? frequency = null)
    {
        if (SubstrateResolver.ResolveElectrical(technology, PCellLayerSelection.Default).Substrate is { } s)
            _technology = new Dictionary<string, double>
            {
                ["H"] = s.HeightMeters, ["T"] = s.ThicknessMeters, ["Er"] = s.RelativePermittivity,
                ["Sigma"] = s.ConductivitySPerM, ["TanD"] = s.LossTangent,
            };
        string name = (technology?.DefaultDisplayUnit ?? length) is { } unit ? LayoutUnits.Suffix(unit) : "";
        _lengthUnit = _openLengthsIn = LengthUnits.FirstOrDefault(u => u.Name == name) ?? LengthUnits[0];
        _frequencyUnit = LineCalcField.Frequencies.FirstOrDefault(u => u.Name == frequency) ?? LineCalcField.Frequencies[0];
        _element = Elements[0];
        OnElementChanged(_element);
    }

    /// <summary>The box <paramref name="key"/> of the part on screen.</summary>
    public LineCalcField this[string key] => Shown.First(f => f.Key == key);

    private IEnumerable<LineCalcField> Shown => Physical.Concat(Electrical).Concat(Board);

    partial void OnElementChanged(LineCalcElement value)
    {
        if (!_boxes.TryGetValue(value.Part, out var boxes))
            _boxes[value.Part] = boxes = ([.. value.Physical.Select(New)], [.. value.Electrical.Select(New)]);
        Physical = boxes.Physical;
        Electrical = boxes.Electrical;
        Board = [.. value.Substrate.Select(b =>
        {
            // The same quantity can be named for the part (H between a stripline's planes): the box follows, its number stays
            if (_substrate.TryGetValue(b.Key, out var held) && held.Box == b) return held;
            var box = New(b);
            if (held is not null) box.TakeFrom(held);
            return _substrate[b.Key] = box;
        })];
        AdjustChoices = [.. value.Adjustable.Select(key => new LineDimensionChoice(key, value.Physical.First(b => b.Key == key).Label))];
        Adjust = AdjustChoices.FirstOrDefault();
        CanChooseAdjust = AdjustChoices.Count > 1;
        ReadLengthUnit();
        Refresh();

        LineCalcField New(LineCalcBox box) => new(box, Start(value, box), box.Quantity switch
        {
            LineCalcQuantity.Length => _openLengthsIn, LineCalcQuantity.Frequency => _frequencyUnit, _ => null,
        }, Edited, UnitChosen);
    }

    /// <summary>What a box opens on: the technology's number for the board, and for a dimension the part's own, a strip's in
    /// proportion to the technology's substrate, as three digits in the unit shown.</summary>
    private double Start(LineCalcElement element, LineCalcBox box)
    {
        if (element.Substrate.Contains(box) && _technology.TryGetValue(box.Key, out double board)) return board;
        if (box.Quantity != LineCalcQuantity.Length) return box.Default;
        double value = box.Default;
        if (element.ScalesWithHeight.Contains(box.Key) && _technology.TryGetValue("H", out double h))
            value *= h / element.Substrate.First(b => b.Key == "H").Default;
        return double.Parse((value / _openLengthsIn.Scale).ToString("G3", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)
               * _openLengthsIn.Scale;
    }

    partial void OnLengthUnitChanged(LineCalcUnit? value)
    {
        if (_settingUnits || value is null) return;
        _openLengthsIn = value;
        _settingUnits = true;
        foreach (var box in _boxes.Values.SelectMany(b => b.Physical.Concat(b.Electrical)).Concat(_substrate.Values))
            if (box.Box.Quantity == LineCalcQuantity.Length) box.Unit = value;
        _settingUnits = false;
        ShowRows();
    }

    private void UnitChosen(LineCalcField box)
    {
        if (_settingUnits || !Shown.Contains(box)) return;
        ReadLengthUnit();
        ShowRows();
    }

    private void ReadLengthUnit()
    {
        var units = Shown.Where(f => f.Box.Quantity == LineCalcQuantity.Length).Select(f => f.Unit).Distinct().ToList();
        _settingUnits = true;
        LengthUnit = units.Count == 1 ? units[0] : null;
        _settingUnits = false;
    }

    private void Edited(LineCalcField box)
    {
        if (!Shown.Contains(box)) return;   // being filled, not typed
        if (Electrical.Contains(box))
            foreach (var (key, value) in Element.Restate(Given(), box.Key)) this[key].Value = value;
        Refresh();
    }

    /// <summary>What to do with an answer besides showing it.</summary>
    private enum Then { Compare, FillElectrical, Nothing }

    private int _asked;                 // the newest question; an older one's answer is dropped
    private (int Asked, LineCalcElement Element, LineCalcValues Given, Then Then)? _next;
    private bool _busy;

    /// <summary>Done when no answer is being worked out.</summary>
    public Task Settled { get; private set; } = Task.CompletedTask;

    /// <summary>Physical to electrical.</summary>
    [RelayCommand]
    private Task Analyze() => Describe(Then.FillElectrical);

    /// <summary>Electrical to physical. Off the UI thread: the parts whose cross-section is field-solved take seconds.</summary>
    [RelayCommand]
    private async Task Synthesize()
    {
        var (element, adjust) = (Element, Adjust?.Key);
        LineCalcValues given;
        try
        {
            // The boxes about to be written may be empty
            Need([.. Electrical, .. Board, .. Physical.Where(f => !element.Solved(adjust).Contains(f.Key))]);
            given = Given();
        }
        catch (TransmissionLineException e) { Refused(e); return; }

        int asked = ++_asked;
        _next = null;
        (IsError, Status) = (false, Calculating);
        IReadOnlyDictionary<string, double>? found = null;
        TransmissionLineException? refused = null;
        try { found = await Task.Run(() => element.Synthesize(given, adjust)); }
        catch (TransmissionLineException e) { refused = e; }
        if (asked != _asked) return;   // a box or the part was changed meanwhile; the answer is not for what is shown

        foreach (var (key, value) in found ?? new Dictionary<string, double>()) this[key].Value = value;
        // The results describe the boxes as they are shown, rounding included, and after a refusal the boxes stand as they were
        asked = _asked + 1;
        await Describe(Then.Nothing);
        if (refused is not null && asked == _asked) Refused(refused);
    }

    private const string Calculating = "Calculating…";

    private void Refresh() => _ = Describe(Then.Compare);

    /// <summary>The results for the physical boxes as they stand. A closed-form part answers before this returns; a
    /// field-solved one off the UI thread, one solve at a time and the newest boxes next.</summary>
    private Task Describe(Then then)
    {
        int asked = ++_asked;
        _next = null;
        (IsError, Status) = (false, "");
        LineCalcValues given;
        try
        {
            Need([.. Physical, .. Board]);
            given = Given();
            if (!Element.FieldSolved)
            {
                Take(Element.Analyze(given), then);
                IsSolving = false;
                return Task.CompletedTask;
            }
        }
        catch (TransmissionLineException e) { Blank(e); return Task.CompletedTask; }

        _next = (asked, Element, given, then);
        (IsSolving, Status) = (true, Calculating);
        return _busy ? Settled : Settled = SolveNext();
    }

    private async Task SolveNext()
    {
        _busy = true;
        try
        {
            while (_next is { } job)
            {
                _next = null;
                LineCalcAnswer? answer = null;
                TransmissionLineException? refused = null;
                try { answer = await Task.Run(() => job.Element.Analyze(job.Given)); }
                catch (TransmissionLineException e) { refused = e; }
                if (job.Asked != _asked) continue;
                if (refused is not null) Blank(refused);
                else Take(answer!, job.Then);
                IsSolving = false;
            }
        }
        finally { _busy = false; }
    }

    private void Take(LineCalcAnswer answer, Then then)
    {
        if (then == Then.FillElectrical)
            foreach (var (key, value) in answer.Electrical) this[key].Value = value;
        _shown = answer;
        ShowRows();
        Status = string.Join(" ", answer.Warnings);
        if (then == Then.Compare && Status.Length == 0 && !answer.Electrical.All(e => Agrees(this[e.Key], e.Value)))
            Status = "Physical and Electrical differ. Analyze updates Electrical; Synthesize updates Physical.";
    }

    private void Refused(TransmissionLineException e) => (IsError, Status) = (true, e.Message);

    /// <summary>The dimensions as typed have no results.</summary>
    private void Blank(TransmissionLineException e)
    {
        _shown = null;
        Results = [.. Results.Select(r => r with { Value = "—" })];
        IsSolving = false;
        Refused(e);
    }

    private void ShowRows()
    {
        if (_shown is not null) Results = [.. _shown.Readings.Select(r => new LineCalcRow(r.Label, Format(r)))];
    }

    private static bool Agrees(LineCalcField box, double value) =>
        box.Value is { } shown && Math.Abs(shown - value) <= 1e-3 * Math.Abs(value) + box.Box.Quantity switch
        {
            LineCalcQuantity.Angle => 0.1, LineCalcQuantity.Impedance or LineCalcQuantity.Decibel => 0.01, _ => 0,
        };

    private string Format(LineCalcReading r)
    {
        var c = CultureInfo.InvariantCulture;
        if (!double.IsFinite(r.Value)) return "—";
        // Lengths in the unit the dimensions are typed in
        var unit = LengthUnit ?? Physical.First(f => f.Box.Quantity == LineCalcQuantity.Length).Unit;
        return r.Quantity switch
        {
            LineCalcQuantity.Length => (r.Value / unit.Scale).ToString("G6", c) + " " + unit.Name,
            LineCalcQuantity.Angle => r.Value.ToString("F2", c) + "°",
            LineCalcQuantity.Impedance => (Math.Abs(r.Value) < 0.005 ? 0 : r.Value).ToString("F2", c) + " Ω",
            LineCalcQuantity.Decibel => r.Value.ToString("F4", c) + " dB",
            LineCalcQuantity.Capacitance => (r.Value * 1e12).ToString("F4", c) + " pF",
            _ => r.Value.ToString("F4", c),
        };
    }

    private LineCalcValues Given() => new(Shown.Where(f => f.Value is not null).ToDictionary(f => f.Key, f => f.Value!.Value));

    private static void Need(IEnumerable<LineCalcField> boxes)
    {
        if (boxes.FirstOrDefault(f => f.Value is null) is { } empty) throw TransmissionLineException.Refuse("empty-box", "{box}: type a number.", ("box", empty.Label));
    }
}
