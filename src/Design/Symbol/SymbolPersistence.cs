using System.Text.Json;
using System.Text.Json.Serialization;

using CircuitRF.Design.Cells;
using CircuitRF.Design.Schematic;
namespace CircuitRF.Design.Symbol;

// ──────────────────────────────────────────────────────────────────────────────
//  .csym file format — rev 1 (alpha, no back-compat per policy).
//  Mirrors SchematicPersistence.cs conventions:
//    - System.Text.Json, enum-as-string
//    - References not payloads (Bitmap stores file path)
//    - Nullable / defaulted fields for graceful within-version loads
//    - format_version: reject on mismatch (alpha policy)
//    - Id never persisted
// ──────────────────────────────────────────────────────────────────────────────

// ── JSON file model ───────────────────────────────────────────────────────────

public sealed class CsymFile
{
    public int    FormatVersion { get; set; } = 1;
    /// <summary>
    /// Grid pitch P_src (100 units per grid square by default) — the connection grid
    /// this symbol's pins are on. <see cref="SymbolPersistence.OffGridPins"/> judges them by it.
    /// </summary>
    public double GridSize     { get; set; } = 100.0;

    /// <summary>
    /// Number of ports this symbol can map pins to. Defaults to the pin count
    /// when 0 (backward-compat with files written before 4c).
    /// </summary>
    public int PortCount { get; set; }

    /// <summary>Ordered primitive list; each entry carries a "$type" discriminator.</summary>
    public List<SymbolPrimitive> Primitives { get; set; } = [];

    /// <summary>Pin definitions: local coord + port mapping + optional name.</summary>
    public List<CsymPin> Pins { get; set; } = [];
}

public sealed class CsymPin
{
    // Id is NOT persisted — runtime identity only (no persistent id on pins).
    public double  LocalX    { get; set; }
    public double  LocalY    { get; set; }
    public int     PortIndex { get; set; }
    public string? Name      { get; set; }

    /// <summary>
    /// See <see cref="SymbolPin.NameAlign"/>. <b>Additive, and omitted when it is the default</b>, so
    /// every symbol that has never had a right- or centre-aligned pin name re-serializes byte for byte
    /// and needs no <see cref="SymbolPersistence.CurrentFormatVersion"/> bump — the same shape
    /// <c>LayoutFile.Pins</c> already uses. A build that predates the field ignores it and draws what
    /// it always drew.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public SymbolPinNameAlign NameAlign { get; set; } = SymbolPinNameAlign.Left;

    /// <summary>See <see cref="SymbolPin.PinType"/>. Omitted when the pin has none, so no version bump, as <see cref="NameAlign"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PinType { get; set; }
}

// ── Serializer ────────────────────────────────────────────────────────────────

/// <summary>
/// Reads and writes .csym files. Framework-free (no Avalonia / Skia).
/// Mirrors SchematicPersistence: references not payloads, enum-as-string,
/// format_version reject-on-mismatch.
/// </summary>
public static class SymbolPersistence
{
    public const int CurrentFormatVersion = 6;   // was 5: TextPrimitive VAlign/Rotation/ForceReadable

    private static readonly JsonSerializerOptions _jsonOpts = new()
    {
        WriteIndented               = true,
        DefaultIgnoreCondition      = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
        Converters                  = { new JsonStringEnumConverter() },
    };

    // ── Write ─────────────────────────────────────────────────────────────────

    /// <param name="gridSize">Null writes the symbol's own.</param>
    public static string Serialize(Symbol symbol, double? gridSize = null)
    {
        var file = ToFileModel(symbol, gridSize ?? symbol.GridSize);
        return JsonSerializer.Serialize(file, _jsonOpts);
    }

    public static void SaveToFile(string path, Symbol symbol, double? gridSize = null)
        => AtomicFile.WriteAllText(path, Serialize(symbol, gridSize));

    // ── Read ──────────────────────────────────────────────────────────────────

    public static Symbol Deserialize(string json)
    {
        var file = JsonSerializer.Deserialize<CsymFile>(json, _jsonOpts)
            ?? throw new InvalidDataException("Failed to deserialize .csym file.");

        if (file.FormatVersion > CurrentFormatVersion)
            throw new InvalidDataException(
                $".csym format_version {file.FormatVersion} is newer than " +
                $"expected {CurrentFormatVersion}. Update the application.");
        // Versions < CurrentFormatVersion are accepted; fields added in later versions
        // default gracefully (e.g. PortCount defaults to 0 → falls back to pin count).

        return FromFileModel(file);
    }

    /// <summary>One sentence for every pin off the symbol's connection grid. A schematic connects such a pin at the
    /// nearest grid point, which is not where it is drawn.</summary>
    public static IReadOnlyList<string> OffGridPins(Symbol symbol)
    {
        double grid = symbol.GridSize;
        bool On(double v) => Math.Abs(v - Math.Round(v / grid) * grid) < 1e-6;
        return [.. symbol.Pins.Where(p => !On(p.LocalX) || !On(p.LocalY)).Select(p => string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"pin {p.PortIndex + 1}{(p.Name is { Length: > 0 } n && n != $"{p.PortIndex + 1}" ? $" '{n}'" : "")} is at ({p.LocalX:0.###}, {p.LocalY:0.###}), off the {grid:0.###}-unit connection grid. A schematic connects it at the nearest grid point, not where it is drawn. Move it in the symbol editor."))];
    }

    /// <summary>One sentence for every key of a <c>.csym</c> the reader does not know, and so ignored: a pin written
    /// with <c>X</c>/<c>Y</c> otherwise lands at the origin without a word. Matching is the reader's own,
    /// case-insensitive; a primitive is judged by the type its <c>$type</c> names.</summary>
    public static IReadOnlyList<string> UnknownFields(string json)
    {
        if (System.Text.Json.Nodes.JsonNode.Parse(json) is not System.Text.Json.Nodes.JsonObject root) return [];
        var found = new List<string>();
        Keys(root, typeof(CsymFile), "the symbol file", "the top level");
        Each("Pins", _ => typeof(CsymPin), "pin");
        Each("Primitives", o => _primitives.GetValueOrDefault(o["$type"]?.ToString() ?? ""), "primitive");
        return found;

        void Each(string list, Func<System.Text.Json.Nodes.JsonObject, Type?> typeOf, string what)
        {
            var node = root.FirstOrDefault(p => string.Equals(p.Key, list, StringComparison.OrdinalIgnoreCase)).Value;
            if (node is not System.Text.Json.Nodes.JsonArray items) return;
            for (int i = 0; i < items.Count; i++)
                if (items[i] is System.Text.Json.Nodes.JsonObject o && typeOf(o) is { } t)
                    Keys(o, t, o["$type"] is { } tag ? $"a {tag} primitive" : $"a {what}", $"{list}[{i}]");
        }

        void Keys(System.Text.Json.Nodes.JsonObject o, Type type, string owner, string place)
        {
            var known = type.GetProperties().Select(p => p.Name).ToList();
            foreach (var (key, _) in o)
                if (key != "$type" && !known.Contains(key, StringComparer.OrdinalIgnoreCase))
                    found.Add($"'{key}' is not a field of {owner} and was ignored, at {place}. Its fields: {string.Join(", ", known)}.");
        }
    }

    private static readonly Dictionary<string, Type> _primitives =
        typeof(SymbolPrimitive).GetCustomAttributes(typeof(JsonDerivedTypeAttribute), false)
            .Cast<JsonDerivedTypeAttribute>().ToDictionary(a => a.TypeDiscriminator?.ToString() ?? "", a => a.DerivedType);

    public static Symbol LoadFromFile(string path)
    {
        var symbol = Deserialize(File.ReadAllText(path));
        ResolveRelativeBitmapPaths(symbol, Path.GetDirectoryName(Path.GetFullPath(path)));
        return symbol;
    }

    /// <summary>
    /// Turns a relative <see cref="BitmapPrimitive.ImagePathRef"/> into an absolute path against the
    /// <c>.csym</c>'s own folder — the convention the field documents, and the one
    /// <c>SchematicPersistence</c> already applies to <c>.csch</c> bitmaps. See
    /// <c>LayoutPersistence.ResolveRelativeBitmapPaths</c> for why this has to happen at load time
    /// rather than in the renderer.
    /// </summary>
    internal static void ResolveRelativeBitmapPaths(Symbol symbol, string? symbolDir)
    {
        if (string.IsNullOrEmpty(symbolDir)) return;

        foreach (var bmp in symbol.Primitives.OfType<BitmapPrimitive>())
            if (!string.IsNullOrEmpty(bmp.ImagePathRef) && !Path.IsPathFullyQualified(bmp.ImagePathRef))
                bmp.ImagePathRef = Path.GetFullPath(
                    Path.Combine(symbolDir, CircuitRF.Core.RefPath.ToNative(bmp.ImagePathRef)));
    }

    // ── Convert Symbol ↔ CsymFile ─────────────────────────────────────────────

    private static CsymFile ToFileModel(Symbol sym, double gridSize)
    {
        var file = new CsymFile
        {
            FormatVersion = CurrentFormatVersion,
            GridSize      = gridSize,
            PortCount     = sym.PortCount,
        };

        // Primitives: stored directly (polymorphic via [JsonPolymorphic] on SymbolPrimitive).
        file.Primitives.AddRange(sym.Primitives);

        // Pins
        foreach (var pin in sym.Pins)
            file.Pins.Add(new CsymPin
            {
                LocalX    = pin.LocalX,
                LocalY    = pin.LocalY,
                PortIndex = pin.PortIndex,
                Name      = pin.Name,
                NameAlign = pin.NameAlign,
                PinType   = PinTypes.Settle(pin.PinType),
            });

        return file;
    }

    private static Symbol FromFileModel(CsymFile file)
    {
        var pins = file.Pins
            .Select(p => new SymbolPin(p.LocalX, p.LocalY, p.PortIndex, p.Name) { NameAlign = p.NameAlign, PinType = p.PinType })
            .ToList();
        return new Symbol(file.Primitives, pins, file.PortCount) { GridSize = file.GridSize > 0 ? file.GridSize : 100.0 };
    }
}
