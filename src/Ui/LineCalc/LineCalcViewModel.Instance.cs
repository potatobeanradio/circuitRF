using CircuitRF.Core.Expressions;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Design.Schematic;
using CircuitRF.Ui.Commands.Schematic;
using CircuitRF.Ui.ViewModels;
using CommunityToolkit.Mvvm.Input;

namespace CircuitRF.Ui.LineCalc;

/// <summary>The placed part a window was opened on.</summary>
public sealed class LineCalcInstance
{
    private LineCalcInstance(SchematicViewModel schematic, EditableComponent part, LineInstanceReading loaded, Func<bool>? isOpen)
    {
        (Schematic, Part, Loaded, IsOpen) = (schematic, part, loaded, isOpen ?? (() => true));
        Opened = part.Clone();
        FrequencyHz = loaded.FrequencyHz ?? (LineEntryConversion.ReferenceFrequencyHz(schematic.EditModel) is > 0 and var f ? f : null);
    }

    public SchematicViewModel Schematic { get; }
    public EditableComponent Part { get; }

    /// <summary>The part as it was when the boxes were filled from it, or last written.</summary>
    public EditableComponent Opened { get; private set; }
    public LineInstanceReading Loaded { get; private set; }
    public double? FrequencyHz { get; }

    /// <summary>The schematic is still open.</summary>
    public Func<bool> IsOpen { get; }

    /// <summary>The part is still in its schematic.</summary>
    public bool IsPlaced => IsOpen() && Schematic.EditModel.FindComponent(Part.Id) is not null;

    /// <summary>What opens a window on <paramref name="part"/>, or why it cannot be.</summary>
    public static (LineCalcInstance? Instance, string? Refusal) Of(SchematicViewModel schematic, EditableComponent part, Func<bool>? isOpen = null) =>
        LineInstance.Read(part, schematic.EditModel) is { Reading: { } loaded } ? (new(schematic, part, loaded, isOpen), null)
            : (null, LineInstance.Read(part, schematic.EditModel).Refusal);

    /// <summary>The part has just been written: later edits count from here.</summary>
    internal void Written(LineInstanceReading now) => (Opened, Loaded) = (Part.Clone(), now);
}

public sealed partial class LineCalcViewModel
{
    private readonly LineCalcInstance? _instance;
    private LineInstanceReading? _reading;     // the part as the element on screen; null where it cannot become that
    private string _notThisPart = "";

    /// <summary>The window is on a placed part.</summary>
    public bool IsInstance => _instance is not null;

    public string Title => _instance is null ? ToolName : $"{ToolName} — {_instance.Part.InstanceName}";

    public string PlaceText => _instance is null ? "Place Component" : $"Update {_instance.Part.InstanceName}";

    public string PlaceTip => _instance is null
        ? "Places this component, with these dimensions, in the active schematic. It simulates by its formula and can be tuned."
        : "Writes what you changed to this component in the schematic. Undo is in the schematic.";

    private void Follow(LineCalcInstance instance)
    {
        instance.Schematic.EditModel.Changed += OnSchematicChanged;
        // Its own Z0 and phase, for a line that has them
        AnalyzeCommand.Execute(null);
    }

    /// <summary>Stops listening to the schematic.</summary>
    public void Leave()
    {
        if (_instance is not null) _instance.Schematic.EditModel.Changed -= OnSchematicChanged;
    }

    private void OnSchematicChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(PlaceText));
    }

    private LineCalcUnit? StatedUnit(LineCalcElement element, LineCalcBox box) =>
        _reading is { } r && r.Part == element.Part && r.Units.TryGetValue(box.Key, out string? unit)
            ? LineCalcField.Lengths.FirstOrDefault(u => UnitNormalizer.ToEngineUnit(u.Name) == UnitNormalizer.ToEngineUnit(unit)) : null;

    /// <summary>The placed part as <paramref name="element"/>, on the board the schematic gives that.</summary>
    private void ReadInstanceAs(LineCalcElement element)
    {
        _substrate.Clear();
        _reading = null;
        var (part, model) = (_instance!.Part, _instance.Schematic.EditModel);
        var kind = LineCalcParts.Symbols[element.Part];
        if (kind != part.Symbol)
        {
            if (!LineTypeSwap.IsSwappable(part) || !LineTypeSwap.KindsFor(part.Symbol).Contains(kind))
            {
                _notThisPart = $"{part.InstanceName} cannot become {ComponentTypeRegistry.DisplayName(kind)}: its pins differ.";
                return;
            }
            double? gap = element.Physical.FirstOrDefault(b => b.Key == "G") is { } g ? Start(element, g) : null;
            var swap = LineTypeSwap.Swap(part, kind, LineInstance.SwapContext(model, gap));
            if (swap.Component is null) { _notThisPart = swap.Refusal ?? ""; return; }
            part = swap.Component;
        }
        (_reading, var why) = LineInstance.Read(part, model, element.Part);
        _notThisPart = why ?? "";
    }

    /// <summary>The same line as another part keeps the dimensions typed for it. A cable has none in common with a strip.</summary>
    private void CarryOver(IReadOnlyList<LineCalcField> from, IReadOnlyList<LineCalcField> to, LineCalcElement element)
    {
        if (_reading is null || element.Part == LineCalcPart.Coaxial || from.Any(f => f.Key == "D")) return;
        foreach (var box in to)
            if (from.FirstOrDefault(f => f.Key == box.Key && f.Units == box.Units) is { } same) box.TakeFrom(same);
    }

    /// <summary>The boxes over and under the metal, as the schematic's technology has them. Etch and the opening are the part's own.</summary>
    private void ShowBoardDetails()
    {
        if (_reading?.Details is not { } d) return;
        void Put(string key, double value) => Details.First(b => b.Key == key).Restore(value);
        Put("CoverH", d.CoverH); Put("CoverEr", d.CoverEr); Put("CoverTanD", d.CoverTanD); Put("LowerH", 0); Put("Rough", d.Roughness);
        (Finish, Shield) = (Finishes[0], false);
        RoughnessModel = RoughnessModels[0];
        Cover = CoverChoices.FirstOrDefault(c => c.Cover == d.Cover) ?? CoverChoices[0];
    }

    /// <summary>Puts the schematic's own board back in the boxes.</summary>
    [RelayCommand]
    private void ResetBoard()
    {
        if (_instance is null) return;
        ReadInstanceAs(Element);
        if (_reading is not { } r) { (IsError, Status) = (true, _notThisPart); return; }
        foreach (var box in Board)
        {
            if (r.Board.TryGetValue(box.Key, out double v)) box.Restore(v);
            _substrate[SubstrateKey(Element, box.Key)] = box;
        }
        ShowBoardDetails();
        ShowMaterialsOf(r);
        Refresh();
    }

    /// <summary>Writes the changed boxes to the placed part, as one undo step.</summary>
    private void UpdateInstance()
    {
        void Refuse(string why) => (IsError, Status) = (true, why);
        var (it, model) = (_instance!, _instance!.Schematic.EditModel);
        string name = it.Part.InstanceName;
        LineInstanceEdit edit;
        try
        {
            if (!it.IsPlaced) { Refuse($"{name} is no longer in an open schematic."); return; }
            if (_reading is null) { Refuse(_notThisPart); return; }
            Need([.. Physical, .. Board]);
            static Dictionary<string, double> Of(IEnumerable<LineCalcField> boxes) => boxes.ToDictionary(b => b.Key, b => b.Value!.Value);
            edit = new(Element.Part, Of(Physical), Of(Board), Element.HasField ? TypedDetails() : LineBoardDetails.Bare, UsesField,
                Physical.Concat(Details).Where(b => b.Unit.Name is "mm" or "µm" or "mil")
                    .ToDictionary(b => b.Key, b => b.Unit.Name), Element.Part == LineCalcPart.Coaxial ? NamedDielectric : "", Element.Part == LineCalcPart.Coaxial ? NamedConductor : "");
        }
        catch (TransmissionLineException e) { Refused(e); return; }

        var (written, refusal) = LineInstance.Write(it.Part, it.Opened, it.Loaded, edit, model);
        if (refusal is not null) { Refuse(refusal); return; }
        if (written is null) { Say($"{name} already has these values."); return; }
        it.Schematic.Execute(new SwapLineTypeCommand(model, [(it.Part, written)], written.Symbol == it.Part.Symbol ? $"Update {name}" : null));
        if (LineInstance.Read(it.Part, model, Element.Part).Reading is { } now)
        {
            it.Written(now);
            _reading = now;
        }
        Say($"Updated {name}.");
    }
}
