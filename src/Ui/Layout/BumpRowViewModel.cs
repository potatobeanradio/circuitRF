using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CircuitRF.Ui.Layout;

/// <summary>One bump type in the technology editor's Bumps tab. A length is read in the technology's display unit; a box that cannot be read
/// says so under the row and changes nothing. Choices come from the technology's own layers, conductors and materials.</summary>
public sealed partial class BumpRowViewModel : ObservableObject
{
    private const string NoCap = "None";
    private readonly TechEditorViewModel _owner;
    private bool _refreshing;

    internal TechBump Bump { get; }

    [ObservableProperty] private string _name = "";
    [ObservableProperty] private TechBumpShape _shape;
    [ObservableProperty] private LayerOptionItem? _layer;
    [ObservableProperty] private string? _on;
    [ObservableProperty] private string? _material;
    [ObservableProperty] private string? _cap;
    [ObservableProperty] private string _diameter = "";
    [ObservableProperty] private string _height = "";
    [ObservableProperty] private string _capHeight = "";
    [ObservableProperty] private string _ball = "";
    [ObservableProperty] private string _land = "";
    [ObservableProperty] private string _current = "";
    [ObservableProperty] private string? _error;

    public static IReadOnlyList<TechBumpShape> Shapes { get; } = Enum.GetValues<TechBumpShape>();
    public IReadOnlyList<LayerOptionItem> Layers { get; }
    public IReadOnlyList<string> Conductors { get; }
    public IReadOnlyList<string> Materials { get; }
    public IReadOnlyList<string> Caps { get; }

    /// <summary>The unit of every length in the row.</summary>
    public string Unit => LayoutUnits.Suffix(_owner.Working.DefaultDisplayUnit);

    public bool IsBall => Bump.Shape == TechBumpShape.Ball;
    public bool IsPillar => !IsBall;
    public bool HasCap => IsPillar && Bump.CapMaterial is not null;
    /// <summary>A ball given its size before reflow works its own height out.</summary>
    public bool HasHeight => !IsBall || Bump.BallDiameterDbu is null;

    public IRelayCommand RemoveCommand { get; }

    public BumpRowViewModel(TechBump bump, TechEditorViewModel owner)
    {
        (Bump, _owner) = (bump, owner);
        var tech = owner.Working;
        Layers = [.. tech.Layers.Select(l => new LayerOptionItem(l.Key, $"{l.Name} ({l.Key.Layer}/{l.Key.Datatype})"))];
        Conductors = With(tech.Stackup.Layers.Where(l => l.Kind == StackupKind.Conductor).Select(l => l.Name), bump.On);
        Materials = With(owner.MaterialsTable.AllMaterialNames, bump.Material);
        Caps = [NoCap, .. With(owner.MaterialsTable.AllMaterialNames, bump.CapMaterial)];
        RemoveCommand = new RelayCommand(() => owner.RemoveBump(bump));
        Refresh();

        // What the file names stays in the list, known or not, so the row shows it.
        static IReadOnlyList<string> With(IEnumerable<string> known, string? named)
            => [.. known.Concat(string.IsNullOrEmpty(named) ? [] : new[] { named }).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    private void Refresh()
    {
        _refreshing = true;
        Name = Bump.Name;
        Shape = Bump.Shape;
        Layer = Layers.FirstOrDefault(l => l.Key == Bump.Layer);
        On = Conductors.FirstOrDefault(c => c == Bump.On);
        Material = Materials.FirstOrDefault(m => string.Equals(m, Bump.Material, StringComparison.OrdinalIgnoreCase));
        Cap = Bump.CapMaterial is { } cap ? Caps.FirstOrDefault(m => string.Equals(m, cap, StringComparison.OrdinalIgnoreCase)) : NoCap;
        Diameter = Text(Bump.DiameterDbu);
        Height = Text(Bump.HeightDbu);
        CapHeight = Text(Bump.CapHeightDbu);
        Ball = Text(Bump.BallDiameterDbu);
        Land = Text(Bump.LandDbu);
        Current = Bump.MaxCurrent?.ToString("0.###", CultureInfo.InvariantCulture) ?? "";
        Error = null;
        _refreshing = false;
    }

    private string Text(long? dbu) => dbu is { } d ? LayoutUnits.Format(d, _owner.Working.DefaultDisplayUnit, LayoutUnits.DefaultDbuPerMicron) : "";

    /// <summary>Writes one box, by its tag.</summary>
    public void Commit(string? field)
    {
        if (_refreshing) return;
        switch (field)
        {
            case "Name" when Name.Trim() is { Length: > 0 } name: Set(b => b.Name = name); break;
            case "Shape" when Shape != Bump.Shape:
                Set(b =>
                {
                    b.Shape = Shape;
                    if (Shape == TechBumpShape.Ball) (b.CapMaterial, b.CapHeightDbu) = (null, null);
                    else b.BallDiameterDbu = null;
                });
                break;
            case "Layer" when Layer is { } layer: Set(b => b.Layer = layer.Key); break;
            case "On" when On is { } on: Set(b => b.On = on); break;
            case "Material" when Material is { } material: Set(b => b.Material = material); break;
            case "Cap" when Cap is { } cap:
                // A cap needs a height at once; a third of the bump is a usual one.
                Set(b => (b.CapMaterial, b.CapHeightDbu) = cap == NoCap ? ((string?)null, (long?)null) : (cap, b.CapHeightDbu ?? b.HeightDbu / 3));
                break;
            case "Diameter": Length(Diameter, false, (b, v) => b.DiameterDbu = v!.Value); break;
            case "Height": Length(Height, false, (b, v) => b.HeightDbu = v!.Value); break;
            case "CapHeight": Length(CapHeight, false, (b, v) => b.CapHeightDbu = v); break;
            case "Ball": Length(Ball, true, (b, v) => b.BallDiameterDbu = v); break;
            case "Land": Length(Land, true, (b, v) => b.LandDbu = v); break;
            case "Current":
                if (Current.Trim().Length == 0) Set(b => b.MaxCurrent = null);
                else if (double.TryParse(Current, NumberStyles.Float, CultureInfo.InvariantCulture, out double amps) && amps > 0) Set(b => b.MaxCurrent = amps);
                else Error = "Enter amps, e.g. 0.5";
                break;
        }
    }

    private void Length(string text, bool blank, Action<TechBump, long?> write)
    {
        if (blank && text.Trim().Length == 0) { Set(b => write(b, null)); return; }
        if (LayoutUnits.TryParse(text, _owner.Working.DefaultDisplayUnit, LayoutUnits.DefaultDbuPerMicron, out long dbu) && dbu > 0) Set(b => write(b, dbu));
        else Error = "Enter a length, e.g. 75 um";
    }

    private void Set(Action<TechBump> write)
    {
        var before = _owner.SnapshotJson();
        write(Bump);
        Error = null;
        _owner.CommitEdit(before, $"Edit bump type {Bump.Name}");
    }
}
