// The Inspector's Package bodies row: what a placed layout does with the bodies of its packages. Shown for a layout instance that
// places a package, and for one set to anything but Shown.

using CircuitRF.Design.ThreeD;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CircuitRF.Ui.ThreeD;

public sealed partial class C3dPropertiesViewModel
{
    /// <summary>The choices, in <see cref="C3dPackageBodies"/>' order.</summary>
    public static IReadOnlyList<string> PackageBodyChoices { get; } = ["Shown", "In solve", "Hidden"];

    public const string PackageBodiesTip = "Shown: drawn, left out of every run. In solve: set L and C to 0 on the schematic Package.";

    [ObservableProperty] private bool _hasPackageBodies;
    [ObservableProperty] private string? _packageBodies;
    private int _packageBodiesOf = -1;

    private void ClearPackageBodies() => (HasPackageBodies, _packageBodiesOf) = (false, -1);

    private void LoadPackageBodies(int index)
    {
        var inst = editor.Document.Instances[index];
        if (inst.View != C3dInstanceView.Layout) return;
        bool any = editor.Elaboration?.Packages.Any(p => p.Instance == inst.Name || p.Instance.StartsWith(inst.Name + "[", StringComparison.Ordinal)) == true;
        if (!any && inst.PackageBodies == C3dPackageBodies.Shown) return;
        (HasPackageBodies, _packageBodiesOf, PackageBodies) = (true, index, PackageBodyChoices[(int)inst.PackageBodies]);
    }

    partial void OnPackageBodiesChanged(string? value)
    {
        if (_loading || _packageBodiesOf < 0 || value is null) return;
        editor.SetPackageBodies(_packageBodiesOf, (C3dPackageBodies)PackageBodyChoices.ToList().IndexOf(value));
    }
}
