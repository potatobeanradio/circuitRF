// The Inspector's Bumps rows: the height and diameter of each bump type in a placed layout, which can follow the view's variables. A blank box
// is the technology's own size, shown grey.

using System.Collections.ObjectModel;
using CircuitRF.Design.ThreeD;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CircuitRF.Ui.ThreeD;

public sealed partial class C3dPropertiesViewModel
{
    public ObservableCollection<C3dBumpSizeRow> BumpSizes { get; } = [];
    [ObservableProperty] private bool _hasBumpSizes;

    private void ClearBumpSizes()
    {
        HasBumpSizes = false;
        BumpSizes.Clear();
    }

    private void LoadBumpSizes(int index)
    {
        var inst = editor.Document.Instances[index];
        if (inst.View != C3dInstanceView.Layout || editor.Elaboration?.BumpTypes.GetValueOrDefault(inst.Name) is not { Count: > 0 } types) return;
        string Own(long dbu) => LayoutUnits.Format(dbu, editor.Document.DisplayUnit, LayoutUnits.DefaultDbuPerMicron);
        foreach (var t in types)
            BumpSizes.Add(new C3dBumpSizeRow(t.Name, inst.Params?.GetValueOrDefault(t.Name + ".Height")?.Expr ?? "", inst.Params?.GetValueOrDefault(t.Name + ".Diameter")?.Expr ?? "",
                                             t.BallDiameterDbu is null ? Own(t.HeightDbu) : "from solder", "as drawn", (field, text) => editor.SetBumpSize(index, $"{t.Name}.{field}", text)));
        HasBumpSizes = true;
    }
}

public sealed partial class C3dBumpSizeRow(string name, string height, string diameter, string ownHeight, string ownDiameter, Func<string, string, string?> commit) : ObservableObject
{
    public string Name => name;
    public string OwnHeight => ownHeight;
    public string OwnDiameter => ownDiameter;
    [ObservableProperty] private string _height = height;
    [ObservableProperty] private string _diameter = diameter;
    [ObservableProperty] private string? _error;

    public void Commit(string field) => Error = commit(field, field == "Height" ? Height : Diameter);
}
