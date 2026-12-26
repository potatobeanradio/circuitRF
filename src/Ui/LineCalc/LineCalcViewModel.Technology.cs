using CircuitRF.Render;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em.LineSolver;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CircuitRF.Ui.LineCalc;

/// <summary>One row of the Element list: a line or a shape, or the heading over a group of them.</summary>
public sealed record LineCalcElementRow(string Label, LineCalcElement? Element)
{
    public bool IsHeading => Element is null;
}

/// <summary>What the drawing shows of the field.</summary>
public enum LineFieldShown { None, Electric, Magnetic }

public sealed record LineFieldChoice(string Label, LineFieldShown Shown)
{
    public override string ToString() => Label;
}

/// <summary>The technology the board's boxes are filled from, and the two lists over the drawing and the boxes.</summary>
public sealed partial class LineCalcViewModel
{
    // ── the Element list ────────────────────────────────────────────────────────────────────────

    public IReadOnlyList<LineCalcElementRow> ElementRows { get; } =
    [
        new("Cross-sections", null), .. LineCalcElements.All.Where(e => !e.IsPlanarShape).Select(e => new LineCalcElementRow(e.Label, e)),
        new("Planar shapes", null), .. LineCalcElements.All.Where(e => e.IsPlanarShape).Select(e => new LineCalcElementRow(e.Label, e)),
    ];

    public LineCalcElementRow? ElementRow
    {
        get => ElementRows.First(r => r.Element == Element);
        set { if (value?.Element is { } chosen) Element = chosen; else OnPropertyChanged(); }
    }

    // ── the technology ──────────────────────────────────────────────────────────────────────────

    private Technology? _technology;
    private string? _layerChosen;      // comes back with a line that can be on it
    private bool _fillingBoard;
    private readonly HashSet<string> _typedBoard = [];   // boxes typed over since the technology filled them
    private bool _typedDetails;

    /// <summary>The conductors the line on screen can be on, top first.</summary>
    [ObservableProperty] private IReadOnlyList<string> _layers = [];
    [ObservableProperty] private string? _layer;

    /// <summary>A placed part's board is its schematic's.</summary>
    public bool CanImport => _instance is null;
    public bool CanChooseLayer => CanImport && Layers.Count > 1;
    public string LayerHint => _technology is null ? "" : "None for this line";
    public string TechnologyName => _technology is null ? "None" : _technology.Name;

    private LineTechnologyBoard? BoardOf(LineCalcElement element) =>
        (_layerChosen is { } chosen ? LineInstance.OnTechnology(_technology, element.Part, chosen) : null) ?? LineInstance.OnTechnology(_technology, element.Part);

    /// <summary>Fills the board's boxes, and what is over the metal, from <paramref name="technology"/>. The dimensions stay.</summary>
    public void Import(Technology technology)
    {
        ArgumentNullException.ThrowIfNull(technology);
        if (!CanImport) return;
        (_technology, _layerChosen) = (technology, null);
        OpenMaterials(technology);
        OnPropertyChanged(nameof(TechnologyName));
        OnPropertyChanged(nameof(LayerHint));
        OnPropertyChanged(nameof(Dielectrics));
        OnPropertyChanged(nameof(Conductors));
        OnPropertyChanged(nameof(ShowMaterials));
        _typedBoard.Clear();
        _typedDetails = false;
        OfferLayers();
        if (Element.Part == LineCalcPart.Coaxial) Say($"{technology.Name}: choose its materials under Dielectric and Conductor.");
        else if (Layers.Count == 0) (IsError, Status) = (true, $"{technology.Name} has no layer for this line.");
        else FillAgain();
    }

    partial void OnLayerChanged(string? value)
    {
        if (_fillingBoard || value is null) return;
        _layerChosen = value;
        FillAgain();
    }

    private void FillAgain()
    {
        _typedBoard.Clear();
        _typedDetails = false;
        TakeBoard();
        if (BoardOf(Element) is { Details.IsBare: false }) ShowDetails = true;
        Refresh();
    }

    /// <summary>Fills every box from a cut of a trace, and says how near this line comes to it until something is changed.</summary>
    public void Open(TraceLineMatch match)
    {
        ArgumentNullException.ThrowIfNull(match);
        _layerChosen = match.Layer;
        Element = LineCalcElements.Of(match.Part);
        foreach (var box in Physical.Concat(Board)) if (match.Values.TryGetValue(box.Key, out double v)) box.Restore(v);
        foreach (var box in Board) _typedBoard.Add(SubstrateKey(Element, box.Key));
        _typedDetails = true;
        _fillingBoard = true;
        var d = match.Details;
        List<(string, double)> over = [("LowerH", d.LowerH), ("Cutout", d.Cutout)];
        if (d.Cover != LineCover.Air) over.AddRange([("CoverH", d.CoverH), ("CoverEr", d.CoverEr), ("CoverTanD", d.CoverTanD)]);
        if (d.LowerH > 0) over.AddRange([("LowerEr", d.LowerEr), ("LowerTanD", d.LowerTanD)]);
        foreach (var (key, value) in over) Details.First(b => b.Key == key).Restore(value);
        Cover = CoverChoices.FirstOrDefault(c => c.Cover == d.Cover) ?? CoverChoices[0];
        _fillingBoard = false;
        UseDetails();
        ShowDetails = !d.IsBare;
        _opened = match.Text;
        _ = Describe(Then.FillElectrical);
    }

    private string _opened = "";   // about the cut the boxes came from

    private void OfferLayers()
    {
        _fillingBoard = true;
        Layers = LineInstance.LayersFor(_technology, Element.Part);
        Layer = BoardOf(Element)?.Layer is { } on ? Layers.FirstOrDefault(l => l.Equals(on, StringComparison.OrdinalIgnoreCase)) : null;
        _fillingBoard = false;
        OnPropertyChanged(nameof(CanChooseLayer));
    }

    /// <summary>The technology's numbers for the line on screen, in every box not typed over.</summary>
    private void TakeBoard()
    {
        if (!CanImport || BoardOf(Element) is not { } board) return;
        foreach (var box in Board)
            if (board.Board.TryGetValue(box.Key, out double v) && !_typedBoard.Contains(SubstrateKey(Element, box.Key))) box.Restore(v);
        if (_typedDetails || !Element.HasField) return;
        var d = board.Details;
        _fillingBoard = true;
        // The covers' own numbers stay where there is no cover
        foreach (var (key, value) in d.Cover == LineCover.Air ? [("Rough", d.Roughness)]
                     : new[] { ("CoverH", d.CoverH), ("CoverEr", d.CoverEr), ("CoverTanD", d.CoverTanD), ("Rough", d.Roughness) })
            Details.First(b => b.Key == key).Restore(value);
        Cover = CoverChoices.FirstOrDefault(c => c.Cover == d.Cover) ?? CoverChoices[0];
        _fillingBoard = false;
    }

    // ── the drawing ─────────────────────────────────────────────────────────────────────────────

    public IReadOnlyList<LineFieldChoice> FieldChoices { get; } =
        [new("Dimensions", LineFieldShown.None), new("Electric field", LineFieldShown.Electric), new("Magnetic field", LineFieldShown.Magnetic)];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowField))] private LineFieldChoice _fieldShown = new("Dimensions", LineFieldShown.None);

    public bool ShowField
    {
        get => FieldShown?.Shown is { } shown && shown != LineFieldShown.None;
        set => FieldShown = FieldChoices[value ? 1 : 0];
    }

    partial void OnFieldShownChanged(LineFieldChoice value)
    {
        if (value is null) return;
        if ((FieldMap is null) == ShowField) HoldsView = false;   // the two drawings have different margins
        Refresh();
    }

    /// <summary>The air drawn over an open board; empty for the drawing's own.</summary>
    public LineCalcField Air { get; private set; } = null!;

    /// <summary>The line can have air drawn over it: it is open above.</summary>
    [ObservableProperty] private bool _hasAir;

    private LineCrossSection Drawn(LineCrossSection section)
    {
        HasAir = LineCrossSectionRenderer.HasAir(section);
        return LineCrossSectionRenderer.WithAir(section, Air.Value, ShowField);
    }
}
