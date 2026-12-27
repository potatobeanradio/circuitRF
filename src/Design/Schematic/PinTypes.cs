using CircuitRF.Design.Symbol;

namespace CircuitRF.Design.Schematic;

/// <summary>
/// Whether the pins joined on each net agree on their <see cref="SymbolPin.PinType"/>. A pin with no type is not judged, except
/// that circuitRF has no optical part: an optical pin wired to a built-in part is a mistake without anyone typing the part.
/// Any other type may meet one, since R and C also draw a thermal network.
/// </summary>
public static class PinTypes
{
    public const string Optical = "optical", Electrical = "electrical";

    /// <summary>As stored: trimmed, and null for a pin with none.</summary>
    public static string? Settle(string? type) => string.IsNullOrWhiteSpace(type) ? null : type.Trim();

    public static bool IsOptical(SymbolPin pin) => string.Equals(Settle(pin.PinType), Optical, StringComparison.OrdinalIgnoreCase);

    internal static bool AnyIn(Dictionary<string, CellSymbolResolution>? resolutions)
        => resolutions is not null && resolutions.Values.Any(r => r.Symbol?.Pins.Any(p => Settle(p.PinType) is not null) == true);

    /// <summary>The drawn symbol's pin at a port, or null for a built-in part.</summary>
    internal static SymbolPin? PinAt(EditableComponent comp, int portIndex, Dictionary<string, CellSymbolResolution>? resolutions)
        => resolutions?.GetValueOrDefault(comp.Id)?.Symbol?.Pins.FirstOrDefault(p => p.PortIndex == portIndex);

    /// <summary>One sentence a net whose pins differ, naming one pin of each type.</summary>
    /// <param name="cell">The sub-cell the nets are in; null for the schematic itself.</param>
    internal static IEnumerable<string> Mismatches(SchematicEditModel model, IReadOnlyList<NetExtractor.PinNet> pins,
                                                   Dictionary<string, CellSymbolResolution>? resolutions, string? cell)
    {
        var parts = new Dictionary<string, EditableComponent>(StringComparer.Ordinal);
        foreach (var c in model.Components) parts.TryAdd(c.InstanceName, c);

        foreach (var net in pins.GroupBy(p => p.Net, StringComparer.Ordinal))
        {
            var types = new List<(string Type, string Pin)>();
            foreach (var p in net)
                if (p.Type is { } type && !Has(types, type))
                    types.Add((type, $"{p.Instance}.{Name(p)}"));
            if (Has(types, Optical) && !Has(types, Electrical)
                && net.FirstOrDefault(p => parts.TryGetValue(p.Instance, out var c) && IsElectricalPart(c)) is { } part)
                types.Add((Electrical, part.Instance));
            if (types.Count > 1)
                yield return $"{(cell is null ? "" : $"Cell '{cell}': ")}pin types differ on net '{net.Key}': "
                           + string.Join(", ", types.Select(t => $"{t.Pin} is {t.Type}")) + ".";
        }

        string Name(NetExtractor.PinNet p)
            => parts.TryGetValue(p.Instance, out var c) && PinAt(c, p.PortIndex, resolutions)?.Name is { Length: > 0 } n ? n : $"{p.PortIndex + 1}";
    }

    private static bool Has(List<(string Type, string Pin)> types, string type)
        => types.Any(t => t.Type.Equals(type, StringComparison.OrdinalIgnoreCase));

    /// <summary>A cell's Pin and a voltage probe take the net as it is, and an SDD's equations may describe an optical part.</summary>
    private static bool IsElectricalPart(EditableComponent c)
        => c.CellRef is null && c.Symbol is not (SymbolKind.Pin or SymbolKind.VProbe or SymbolKind.Sdd or SymbolKind.Unknown);
}
