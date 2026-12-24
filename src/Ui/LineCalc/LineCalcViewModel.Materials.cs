using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Schematic;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CircuitRF.Ui.LineCalc;

/// <summary>A cable's materials by name, in place of typing their numbers.</summary>
public sealed partial class LineCalcViewModel
{
    public const string TypedMaterial = "Typed";

    private IReadOnlyList<TechMaterial> _materials = [];
    private bool _fillingMaterial;

    public IReadOnlyList<string> Dielectrics { get; private set; } = [TypedMaterial];
    public IReadOnlyList<string> Conductors { get; private set; } = [TypedMaterial];

    [ObservableProperty] private string _cableDielectric = TypedMaterial;
    [ObservableProperty] private string _cableConductor = TypedMaterial;

    /// <summary>The line is a cable and there are materials to name.</summary>
    public bool ShowMaterials => Element.Part == LineCalcPart.Coaxial && Dielectrics.Count + Conductors.Count > 2;

    private string NamedDielectric => CableDielectric == TypedMaterial ? "" : CableDielectric;
    private string NamedConductor => CableConductor == TypedMaterial ? "" : CableConductor;

    /// <summary>The placed part's own library, else the technology.</summary>
    private void OpenMaterials(Technology? technology)
    {
        string? library = _instance is { } it ? WBondPlacement.ResolveMaterialLibrary(it.Part, it.Schematic.EditModel.SchematicDirectory) : null;
        _materials = CoaxMaterials.From(technology, library).Materials;
        IReadOnlyList<string> Names(string row) => [TypedMaterial, .. CoaxMaterials.Usable(row, _materials).Select(m => m.Name)];
        (Dielectrics, Conductors) = (Names(CoaxMaterials.Dielectric), Names(CoaxMaterials.Conductor));
        if (_reading is { } r) ShowMaterialsOf(r);
    }

    private void ShowMaterialsOf(LineInstanceReading r)
    {
        string In(IReadOnlyList<string> names, string name) => names.FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? TypedMaterial;
        _fillingMaterial = true;
        (CableDielectric, CableConductor) = (In(Dielectrics, r.Dielectric), In(Conductors, r.Conductor));
        _fillingMaterial = false;
    }

    private TechMaterial? Material(string row) =>
        (row == CoaxMaterials.Dielectric ? NamedDielectric : NamedConductor) is { Length: > 0 } name ? _materials.FirstOrDefault(m => m.Name == name) : null;

    partial void OnCableDielectricChanged(string value) => Take(CoaxMaterials.Dielectric);
    partial void OnCableConductorChanged(string value) => Take(CoaxMaterials.Conductor);

    /// <summary>Fills the boxes from the material chosen.</summary>
    private void Take(string row)
    {
        if (_fillingMaterial || Element.Part != LineCalcPart.Coaxial || Material(row) is not { } m) return;
        if (row == CoaxMaterials.Dielectric)
        {
            this["Er"].Restore(m.Epsr!.Value);
            this["TanD"].Restore(m.TanD ?? 0);
        }
        else this["Sigma"].Restore(m.Sigma20!.Value);
        Refresh();
    }

    /// <summary>A number typed over a material's is a typed number.</summary>
    private void TypedOver(LineCalcField box)
    {
        if (Element.Part != LineCalcPart.Coaxial) return;
        _fillingMaterial = true;
        if (box.Key is "Er" or "TanD") CableDielectric = TypedMaterial;
        if (box.Key == "Sigma") CableConductor = TypedMaterial;
        _fillingMaterial = false;
    }

    /// <summary>The part names its materials where the schematic it goes to has the same ones, and states their numbers where not.</summary>
    internal EditableComponent NameMaterials(EditableComponent part, Technology? there)
    {
        if (part.Symbol != SymbolKind.Coax) return part;
        foreach (string row in new[] { CoaxMaterials.Dielectric, CoaxMaterials.Conductor })
            if (Material(row) is { } m && CoaxMaterials.Usable(row, there?.ResolvedMaterials ?? []).FirstOrDefault(t => t.Name == m.Name) is { } same
                && CoaxMaterials.Values(row, same) == CoaxMaterials.Values(row, m))
                part = CoaxMaterials.Choose(part, row, m.Name);
        return part;
    }
}
