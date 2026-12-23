using System.Globalization;
using CircuitRF.Design.Layout.Em;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CircuitRF.Ui.LineCalc;

/// <summary>A unit a box can be typed in, and what one of it is in base SI.</summary>
public sealed record LineCalcUnit(string Name, double Scale)
{
    public override string ToString() => Name;
}

/// <summary>One box of the Line Calc window: a number and its unit.</summary>
public sealed partial class LineCalcField : ObservableObject
{
    public static readonly IReadOnlyList<LineCalcUnit> Lengths =
        [new("mm", 1e-3), new("µm", 1e-6), new("mil", 2.54e-5), new("cm", 1e-2), new("in", 2.54e-2)];
    public static readonly IReadOnlyList<LineCalcUnit> Frequencies = [new("GHz", 1e9), new("MHz", 1e6), new("kHz", 1e3)];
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

    private readonly Action<LineCalcField> _edited;
    private bool _setting;

    public LineCalcField(LineCalcBox box, Action<LineCalcField> edited)
    {
        Box = box;
        _edited = edited;
        Units = UnitsOf(box.Quantity);
        // A foil's thickness reads in µm where the rest of the board reads in mm
        _unit = box.Quantity == LineCalcQuantity.Length && box.Default < 1e-4 ? Units[1] : Units[0];
        _text = (box.Default / _unit.Scale).ToString("G6", CultureInfo.InvariantCulture);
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
        get => double.TryParse(Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
               && double.IsFinite(v) ? v * Unit.Scale : null;
        set
        {
            _setting = true;
            Text = value is { } v ? (v / Unit.Scale).ToString("G6", CultureInfo.InvariantCulture) : "";
            _setting = false;
        }
    }

    partial void OnTextChanged(string value) { if (!_setting) _edited(this); }

    /// <summary>A new unit restates the same quantity: the number is converted and the line does not change.</summary>
    partial void OnUnitChanged(LineCalcUnit? oldValue, LineCalcUnit newValue)
    {
        if (oldValue is null || newValue is null || !double.TryParse(Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return;
        _setting = true;
        Text = (v * oldValue.Scale / newValue.Scale).ToString("G6", CultureInfo.InvariantCulture);
        _setting = false;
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
/// Tools ▸ Line Calc. Analyze takes the physical boxes to the electrical ones and Synthesize takes them back; the results
/// always describe the physical boxes as they stand. The boxes and every number are the chosen <see cref="LineCalcElement"/>'s.
/// </summary>
public sealed partial class LineCalcViewModel : ObservableObject
{
    public const string ToolName = "Line Calc";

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

    public LineCalcViewModel()
    {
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
            if (held is not null) { box.Unit = held.Unit; box.Text = held.Text; }
            return _substrate[b.Key] = box;
        })];
        AdjustChoices = [.. value.Adjustable.Select(key => new LineDimensionChoice(key, value.Physical.First(b => b.Key == key).Label))];
        Adjust = AdjustChoices.FirstOrDefault();
        CanChooseAdjust = AdjustChoices.Count > 1;
        Refresh();

        LineCalcField New(LineCalcBox box) => new(box, Edited);
    }

    private void Edited(LineCalcField box)
    {
        if (!Shown.Contains(box)) return;   // being filled, not typed
        if (Electrical.Contains(box))
            foreach (var (key, value) in Element.Restate(Given(), box.Key)) this[key].Value = value;
        Refresh();
    }

    /// <summary>Physical to electrical.</summary>
    [RelayCommand]
    private void Analyze() => Run(() =>
    {
        var answer = Answer();
        foreach (var (key, value) in answer.Electrical) this[key].Value = value;
        Show(answer);
    });

    /// <summary>Electrical to physical. Off the UI thread: the parts whose cross-section is field-solved take seconds.</summary>
    [RelayCommand]
    private async Task Synthesize()
    {
        var (element, adjust) = (Element, Adjust?.Key);
        LineCalcValues? given = null;
        Run(() =>
        {
            // The boxes about to be written may be empty
            Need([.. Electrical, .. Board, .. Physical.Where(f => !element.Solved(adjust).Contains(f.Key))]);
            given = Given();
            Status = "Calculating…";
        });
        if (given is null) return;

        IReadOnlyDictionary<string, double>? found = null;
        TransmissionLineException? refused = null;
        try { found = await Task.Run(() => element.Synthesize(given, adjust)); }
        catch (TransmissionLineException e) { refused = e; }
        if (Element != element) return;   // another part was chosen meanwhile; the answer is not for its boxes
        Run(() =>
        {
            if (refused is not null) throw refused;
            foreach (var (key, value) in found!) this[key].Value = value;
            // The results describe the boxes as they are shown, rounding included
            Show(Answer());
        });
    }

    private void Refresh() => Run(() =>
    {
        var answer = Answer();
        Show(answer);
        if (Status.Length == 0 && !answer.Electrical.All(e => Agrees(this[e.Key], e.Value)))
            Status = "Physical and Electrical differ. Analyze updates Electrical; Synthesize updates Physical.";
    });

    private static bool Agrees(LineCalcField box, double value) =>
        box.Value is { } shown && Math.Abs(shown - value) <= 1e-3 * Math.Abs(value) + box.Box.Quantity switch
        {
            LineCalcQuantity.Angle => 0.1, LineCalcQuantity.Impedance or LineCalcQuantity.Decibel => 0.01, _ => 0,
        };

    private void Run(Action work)
    {
        try
        {
            IsError = false;
            Status = "";
            work();
        }
        catch (TransmissionLineException e)
        {
            Results = [.. Results.Select(r => r with { Value = "—" })];
            IsError = true;
            Status = e.Message;
        }
    }

    private LineCalcAnswer Answer()
    {
        Need([.. Physical, .. Board]);
        return Element.Analyze(Given());
    }

    private void Show(LineCalcAnswer answer)
    {
        Results = [.. answer.Readings.Select(r => new LineCalcRow(r.Label, Format(r)))];
        Status = string.Join(" ", answer.Warnings);
    }

    private string Format(LineCalcReading r)
    {
        var c = CultureInfo.InvariantCulture;
        if (!double.IsFinite(r.Value)) return "—";
        // Lengths in the unit the dimensions are typed in
        var unit = Physical.First(f => f.Box.Quantity == LineCalcQuantity.Length).Unit;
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
