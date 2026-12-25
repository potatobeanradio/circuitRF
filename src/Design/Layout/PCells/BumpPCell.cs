using CircuitRF.Design.Schematic;

namespace CircuitRF.Design.Layout.PCells;

/// <summary>
/// The artwork of a <c>BUMP</c> (docs/design/flip-chip.md §6.2): one bump of its type at the origin, on the type's drawing layer, over a pad of
/// the conductor it is built on. A is that pad and B the bump's far end, which is on no copper of this layout.
/// </summary>
public static class BumpPCell
{
    public const string GeneratorId = Core.Devices.BumpModel.TypeName;

    public static PCellResult Generate(IReadOnlyDictionary<string, PCellValue> parameters, Technology? technology, PCellLayerSelection layerSelection)
    {
        string? named = parameters.Text(BumpInjection.TypeParam) is { Length: > 0 } t ? t.Trim() : null;
        if (technology is null || (named is null ? technology.Bumps.FirstOrDefault() : BumpTypes.Find(technology, named)) is not { } type
            || BumpTypes.ConductorOf(technology, type) is not { DrawingLayers: [var metal, ..] })
            return new PCellResult([], [new("A", 0, 0, new LayerKey(1, 0), 0, 0.0), new("B", 0, 0, new LayerKey(1, 0), 0, 0.0)],
                                   Diagnostics: [$"The technology has no bump type{(named is null ? "" : $" '{named}'")}. Add it on its Bumps tab."]);
        long across = PCellUnits.MetresToDbu(parameters.Real(BumpInjection.DiameterParam, Footprints.Bumps.Nm(type.DiameterDbu) * 1e-9), LayoutUnits.DefaultDbuPerMicron);
        return new PCellResult([new CircleShape { Layer = metal, R = across / 2 }, new CircleShape { Layer = type.Layer, R = across / 2 }],
                               [new("A", 0, 0, metal, across, 0.0), new("B", 0, 0, type.Layer, across, 0.0)]);
    }
}
