using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using CircuitRF.Core.Design;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Symbol;
namespace CircuitRF.Design.Schematic;

// ──────────────────────────────────────────────────────────────────────────────
//  .csch file format — rev 1 (alpha, no back-compat per policy).
//  JSON serialisation modelled on splotRF's DataDisplayConfig.cs:
//    - System.Text.Json with enum-as-string
//    - Paths not payloads (bitmaps store file path)
//    - Nullable/defaulted fields for within-version graceful load
//    - format_version: reject on mismatch (alpha policy)
// ──────────────────────────────────────────────────────────────────────────────

// ── JSON model types ──────────────────────────────────────────────────────────

public sealed class CschFile
{
    public int    FormatVersion { get; set; } = 2;
    public string CellName      { get; set; } = "";
    public double GridSize           { get; set; } = 100.0;
    public bool   GridSnap           { get; set; } = true;
    /// <summary>Fine authoring grid divisor k (p = GridSize/k). Absent in old files → default 20.</summary>
    public int    AuthorGridDivisor  { get; set; } = 20;

    public List<CschComponent>  Components    { get; set; } = [];
    public List<CschWire>       Wires         { get; set; } = [];
    public List<CschNetLabel>   NetLabels     { get; set; } = [];
    public List<CschDot>        Dots          { get; set; } = [];
    public List<CschCanvasObject> CanvasObjects { get; set; } = [];
    public CschViewState        View          { get; set; } = new();

    // Absent in old files → null → loaded as empty (graceful within-version load).
    // Written only when non-empty to keep analysis-free .csch files compact.
    public List<CschAnalysis>?    Analyses     { get; set; }
    public List<CschMeasurement>? Measurements { get; set; }

    /// <summary>User override for the run's results file name (blank/absent = default
    /// &lt;schematicKey&gt;.npy). See SchematicEditModel.ResultsFileName.</summary>
    public string? ResultsFileName { get; set; }

    /// <summary>Corner selections, keyed by <c>&lt;kit&gt;|&lt;kit-relative corner file&gt;</c>.
    /// Absent (null) when no corner is selected — the case for every design that never opens the
    /// Corners block. See SchematicEditModel.CornerSelections.</summary>
    public Dictionary<string, string>? CornerSelections { get; set; }

    /// <summary>The tuning and optimization block (docs/design/tuning-optimization.md). Absent when
    /// the schematic has none, so a schematic that never tuned anything writes the bytes it always did.
    /// An optional field with null as its default — no <c>FormatVersion</c> bump, by the convention
    /// every optional field this format has gained follows.</summary>
    public CschTuning? Tuning { get; set; }

    /// <summary>The schematic's own technology, relative to the <c>.csch</c> (brief-artsch-6 R-as6-1). Absent
    /// for every schematic that takes the workspace default — no <c>FormatVersion</c> bump, by the same
    /// convention as every optional field.</summary>
    public string? TechRef { get; set; }

    /// <summary>The provenance block of a schematic created from artwork (R-as6-5); absent otherwise.</summary>
    public ArtworkProvenance? ArtworkSource { get; set; }

    /// <summary>brief-pcd-13 D1: a designed cell's operation history; omitted when it has none.</summary>
    public List<CircuitRF.Design.PCellDesigner.Operations.PCellOperation>? PCellOperations { get; set; }

    /// <summary>The provenance block of a schematic created from a picture (brief-img-2 R-im2-5); absent otherwise.</summary>
    public Imaging.ImageProvenance? ImageSource { get; set; }

    /// <summary>The provenance block of a schematic created by Import Schematic (brief-schimp-1 R-si1-8); absent otherwise.</summary>
    public Import.SchematicImportProvenance? SchematicImportSource { get; set; }
}

/// <summary>
/// The <c>.csch</c> spelling of a <see cref="TuningSetup"/>: the same parts, each list omitted
/// when empty. The elements are the model's own types — plain data, bound directly.
/// </summary>
public sealed class CschTuning
{
    public List<TunableEntry>?     Variables { get; set; }
    public List<TuningPreset>?     Presets   { get; set; }
    public List<OptimizationGoal>? Goals     { get; set; }
    public OptimizerSettings?      Optimizer { get; set; }

    /// <summary>The panels' significant digits (<see cref="TuningSetup.Digits"/>); absent at the default.</summary>
    public int? Digits { get; set; }

    // The statistical parts (docs/design/yield.md) — each absent when empty, so a schematic with no
    // statistical content writes the bytes it always did; no FormatVersion bump, by the same convention.
    public List<StatCorrelation>?  Correlations { get; set; }
    public StatisticsSettings?     Statistics   { get; set; }
    public List<CornerDefinition>? Corners      { get; set; }
    public CenteringSettings?      Centering    { get; set; }
    public DoeSettings?            Doe          { get; set; }
    public SensitivitySettings?    Sensitivity  { get; set; }

    public static CschTuning? From(TuningSetup? s) => s is null || s.IsEmpty ? null : new()
    {
        Variables    = s.Variables.Count    > 0 ? [.. s.Variables.Select(v => v.Clone())]    : null,
        Presets      = s.Presets.Count      > 0 ? [.. s.Presets.Select(p => p.Clone())]      : null,
        Goals        = s.Goals.Count        > 0 ? [.. s.Goals.Select(g => g.Clone())]        : null,
        Optimizer    = s.Optimizer?.Clone(),
        Digits       = s.Digits,
        Correlations = s.Correlations.Count > 0 ? [.. s.Correlations.Select(c => c.Clone())] : null,
        Statistics   = s.Statistics?.Clone(),
        Corners      = s.Corners.Count      > 0 ? [.. s.Corners.Select(c => c.Clone())]      : null,
        Centering    = s.Centering?.Clone(),
        Doe          = s.Doe?.Clone(),
        Sensitivity  = s.Sensitivity?.Clone(),
    };

    public TuningSetup ToSetup() => new()
    {
        Variables    = Variables    ?? [],
        Presets      = Presets      ?? [],
        Goals        = Goals        ?? [],
        Optimizer    = Optimizer,
        Digits       = Digits,
        Correlations = Correlations ?? [],
        Statistics   = Statistics,
        Corners      = Corners      ?? [],
        Centering    = Centering,
        Doe          = Doe,
        Sensitivity  = Sensitivity,
    };
}

public sealed class CschComponent
{
    // Id is NOT persisted — it is runtime identity only; assigned fresh on import.
    public string InstanceName { get; set; } = "";

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public SymbolKind Symbol   { get; set; }

    /// <summary>The original "Symbol" string when it didn't match any known <see cref="SymbolKind"/>
    /// (R-hk-19a) — set by <see cref="Deserialize"/>'s per-component tolerant parse, never written
    /// by the ordinary path. Null for every recognized component.</summary>
    public string? UnknownSymbolRawName { get; set; }

    public double X            { get; set; }
    public double Y            { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public SymbolRotation Rotation { get; set; }
    public bool   MirrorX         { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public DisableState Disable   { get; set; } = DisableState.None;

    public List<CschParameter> Parameters { get; set; } = [];

    /// <summary>Per-label world-position deltas [[dx,dy], ...]. Null when all zero (omitted from file).</summary>
    public List<double[]>? LabelOffsets { get; set; }

    /// <summary>Whether to render the type label; omitted (null) when true (default).</summary>
    public bool? ShowTypeLabel    { get; set; }
    /// <summary>Whether to render the instance name; omitted (null) when true (default).</summary>
    public bool? ShowInstanceName { get; set; }

    /// <summary>
    /// Whether to render the footprint as a third label; omitted (null) when false, which is the
    /// default (brief-footprint-2 R-fp2-5a). Written only when somebody turned it on, so a
    /// <c>.csch</c> that never touches footprints stays byte-identical.
    /// </summary>
    public bool? ShowFootprintLabel { get; set; }

    /// <summary>Whether the <c>File</c> label shows the file name without its folder; omitted (null)
    /// when false, the default, so a file that never sets it stays byte-identical.</summary>
    public bool? ShowFileNameOnly { get; set; }

    /// <summary>
    /// An explicit per-instance override of pin-name visibility, or null — which is BOTH the file's
    /// default and the model's, and means "let the symbol decide" rather than any particular answer.
    /// Written only when the user has toggled it, so a schematic that never touches it stays
    /// byte-identical and keeps following its symbol's own pin names.
    /// </summary>
    public bool? ShowPinNames { get; set; }

    /// <summary>
    /// Relative path from the schematic directory to the referenced cell folder.
    /// Null for built-in components. Omitted from file when null (WhenWritingNull).
    /// </summary>
    public string? CellRef { get; set; }

    /// <summary>
    /// Explicitly detached port indices. Omitted (null) when empty — the common case.
    /// </summary>
    public List<int>? DetachedPorts { get; set; }

    /// <summary>
    /// The content hash of the referenced cell's published INTERFACE at the moment this component was
    /// placed (SL3 R-sl3-4) — pins, port count and declared parameter names, reduced by
    /// <see cref="CellInterfaceHash"/>. Written beside <see cref="CellRef"/> because that is the only
    /// place the fact "this design was authored against THAT shape" can live.
    ///
    /// <para><b>Absent is not a warning</b> (R-sl3-5): every <c>.csch</c> written before this field
    /// existed reads back null, which means <i>never recorded</i> and renders exactly as it did
    /// before. <c>WhenWritingNull</c>, no <c>FormatVersion</c> bump — the established convention for
    /// every optional field these formats have gained.</para>
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CellInterfaceHash { get; set; }

    /// <summary>Models existing artwork (brief-artsch-6 R-as6-4); written only when true.</summary>
    public bool? FromArtwork { get; set; }

    /// <summary>The artwork anchor, DBU, as [[x,y], …]; absent when empty.</summary>
    public List<long[]>? ArtworkAnchor { get; set; }

    /// <summary>What was measured off the artwork, name → SI value; absent when empty.</summary>
    public SortedDictionary<string, double>? ArtworkMeasured { get; set; }

    /// <summary>What a line-type swap set aside, name → [expression, unit] (AS-11); absent when empty.</summary>
    public SortedDictionary<string, string[]>? SwapRemembered { get; set; }

    /// <summary>brief-pcd-0 §4.2: a designed cell's offset placement; absent when null.</summary>
    public OffsetPlacement? Offset { get; set; }

    /// <summary>brief-pcd-0 §4.3: an MSHAPE's stretch bindings; absent when null or empty.</summary>
    public List<StretchBinding>? Stretch { get; set; }
}

public sealed class CschParameter
{
    public string Name            { get; set; } = "";

    /// <summary>
    /// The expression, when it is one. <b>Null — and therefore absent from the file — when
    /// <see cref="Value"/> carries the parameter instead</b>, so a payload parameter does not also
    /// write an empty string beside its own document. An ordinary parameter with nothing in it is
    /// omitted for the same reason and reads back as "".
    /// </summary>
    public string? Expression     { get; set; }

    public string Unit            { get; set; } = "";
    public bool   ShowOnSchematic { get; set; } = true;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public UnitDimension Dimension { get; set; } = UnitDimension.None;

    /// <summary>
    /// A parameter whose value is a JSON DOCUMENT, stored as one — a nested object rather than a
    /// string full of <c>\"</c>.
    /// </summary>
    /// <remarks>
    /// <b>Owner, 2026-08-20:</b> <i>"how much work is it to support the expression as a nested object
    /// in the .csch json? If it won't break anything else or conflict with another philosophy, then
    /// please do it."</i>
    ///
    /// <para>It is the last step of making an embedded design readable. <c>MatchEmbedding.Encode</c>
    /// already writes plain JSON instead of base64, but a JSON document inside a JSON STRING is
    /// escaped — <c>"{\"F1\":1800000000,…}"</c> — so every quote in it is two characters and the
    /// whole design is one very long line. Written here it is an ordinary nested object under
    /// <c>WriteIndented</c>: one field per line, no escapes, and diffable.</para>
    ///
    /// <para><b>The rule is general, not a Match special case.</b> Any parameter whose expression
    /// begins with <c>{</c> is stored this way, because that is exactly the set of parameters whose
    /// value is a document rather than an expression: circuitRF's expression language has no brace
    /// token, so no real expression can collide with the discriminator. It is the same test
    /// <c>MatchEmbedding.TryDecode</c> and <c>CnlWriter.FormatParam</c> already branch on, which is
    /// what keeps the three from disagreeing about what a payload is.</para>
    ///
    /// <para>Exactly one of <see cref="Expression"/> and this is written. The reader accepts either —
    /// a hand-authored file, or one written before this existed, still loads.</para>
    /// </remarks>
    public JsonNode? Value { get; set; }

    /// <summary>The expression this parameter carries, whichever form it was written in.</summary>
    /// <remarks>A <see cref="Value"/> that is a JSON STRING is the expression itself, unquoted.
    /// circuitRF never writes one (<see cref="From"/> stores only documents there), but a hand-written
    /// <c>{"Name": "W", "Value": "30um"}</c> is unambiguous — and returning its JSON spelling handed
    /// the netlist <c>W="30um"</c>, a quoted string where a length was meant.</remarks>
    public string ReadExpression()
        => Value is JsonValue v && v.TryGetValue<string>(out var text) ? text
         : Value?.ToJsonString() ?? Expression ?? "";

    /// <summary>Builds one, choosing the form from the expression itself.</summary>
    public static CschParameter From(
        string name, string expression, string unit, bool showOnSchematic, UnitDimension dimension)
    {
        var p = new CschParameter
        {
            Name = name, Unit = unit, ShowOnSchematic = showOnSchematic, Dimension = dimension,
        };

        // TryParse, not just a leading '{': a value that merely STARTS with a brace and is not valid
        // JSON has to survive verbatim, and losing it to an exception on save would be the worst
        // possible trade for a formatting improvement.
        if (expression.TrimStart().StartsWith('{'))
        {
            try
            {
                p.Value = JsonNode.Parse(expression);
                if (p.Value is not null) return p;
            }
            catch (JsonException) { /* not a document after all — store it as the string it is */ }
        }

        p.Expression = expression;
        return p;
    }
}

public sealed class CschWire
{
    // Id is NOT persisted — assigned fresh on import.
    public List<double[]> Points { get; set; } = [];   // [[x,y], ...]
}

public sealed class CschNetLabel
{
    // Id is NOT persisted — assigned fresh on import.
    public double X    { get; set; }
    public double Y    { get; set; }
    public string Name { get; set; } = "";

    // Wire anchor. OwnerWireIndex null ⇒ legacy/unanchored (omitted from file when null).
    public int?   OwnerWireIndex { get; set; }
    public int    SegmentIndex   { get; set; }
    public double AlongT         { get; set; }
    public double OffsetX        { get; set; }
    public double OffsetY        { get; set; }
}

public sealed class CschDot
{
    // Id is NOT persisted — assigned fresh on import.
    public double X  { get; set; }
    public double Y  { get; set; }
}

public sealed class CschCanvasObject
{
    // Id is NOT persisted — assigned fresh on import.

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public CanvasObjectKind Kind { get; set; }

    // Shared placement
    public double X            { get; set; }
    public double Y            { get; set; }
    public double Width        { get; set; } = 300.0;
    public double Height       { get; set; } = 200.0;
    public double RotationDeg  { get; set; }
    public double Transparency { get; set; }
    public bool   IsLocked     { get; set; }
    public int    ZOrder       { get; set; }

    // Bitmap
    public string? ImagePath { get; set; }

    // Text
    public string? Text       { get; set; }
    public string? FontFamily { get; set; }
    public float   FontSize   { get; set; } = 12f;
    public bool    IsBold     { get; set; }
    public bool    IsItalic   { get; set; }
    public uint    ColorArgb  { get; set; } = 0xFF202020;

    // Text, as the symbol editor's TextPrimitive states it. Null on every other kind (WhenWritingNull),
    // and null on a text written before these existed — which is how the reader knows that record's
    // X/Y named the centre of its box rather than an anchor corner.
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public SymbolFontStyle?  FontStyle { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public SymbolTextAlign?  Align     { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public SymbolTextVAlign? VAlign    { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public SymbolColorRole?  ColorRole { get; set; }

    // Primitive shape
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public PrimitiveShape Shape { get; set; }
    public float LineWidth { get; set; } = 2f;
    public uint  PrimColor { get; set; } = 0xFF202020;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ArrowheadStyle Arrowheads { get; set; }
    public float ArrowSize { get; set; } = 12f;
    public double P1X { get; set; }
    public double P1Y { get; set; }
    public double P2X { get; set; }
    public double P2Y { get; set; } = 200.0;

    // Shape style beyond the colour. Null unless set (WhenWritingNull), so a shape written before these existed
    // re-saves byte for byte.
    public bool? Dashed    { get; set; }
    public uint? FillColor { get; set; }
}

public sealed class CschViewState
{
    public double PanX { get; set; }
    public double PanY { get; set; }
    public double Zoom { get; set; } = 1.0;
}

// ── Serializer ────────────────────────────────────────────────────────────────

/// <summary>
/// Reads and writes .csch files. Framework-free (no Avalonia).
/// Modelled on splotRF's DataDisplayConfig / PlotExporter pattern:
/// references not payloads, enum-as-string, format_version reject-on-mismatch.
/// </summary>
public static class SchematicPersistence
{
    public const int CurrentFormatVersion = 2;

    /// <summary>The reader's own options — <see cref="SchematicLoadAudit"/> binds an analysis with
    /// them to ask whether the reader would keep it.</summary>
    internal static JsonSerializerOptions ReaderOptions => _jsonOpts;

    private static readonly JsonSerializerOptions _jsonOpts = new()
    {
        WriteIndented              = true,
        DefaultIgnoreCondition     = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
        Converters                 = { new JsonStringEnumConverter() },
    };

    // ── Write ─────────────────────────────────────────────────────────────────

    /// <summary>Corner definitions as a schematic's tuning block holds them — what <c>yield corners --generate</c> prints
    /// for a <c>.csch</c> (brief-yield-6), the file's own spelling.</summary>
    public static string CornersJson(IReadOnlyList<CornerDefinition> corners)
        => JsonSerializer.Serialize(corners, _jsonOpts);

    public static string Serialize(SchematicEditModel model, string cellName = "",
                                   double panX = 0, double panY = 0, double zoom = 1.0)
    {
        var file = ToFileModel(model, cellName, panX, panY, zoom);
        return JsonSerializer.Serialize(file, _jsonOpts);
    }

    /// <param name="rebaseDirectory">
    /// True (the default) for a real save: the model now lives at <paramref name="path"/>, so its
    /// base directory moves there. <b>False for a write that is not where the document lives</b> —
    /// the only one is <see cref="RecoveryManager.AutoSave"/>, whose destination is a per-session
    /// scratch folder under LocalApplicationData. Rebasing onto that folder silently repoints every
    /// relative reference the document carries (SPICE model file, Touchstone, CellRef) at
    /// <c>…/circuitRF/recovery/&lt;session&gt;/</c>, where nothing the user ever pointed at exists —
    /// and it happens 30 seconds into editing an unsaved schematic, with no gesture behind it.
    /// </param>
    public static void SaveToFile(string path, SchematicEditModel model, string cellName = "",
                                  double panX = 0, double panY = 0, double zoom = 1.0,
                                  bool rebaseDirectory = true)
    {
        if (rebaseDirectory) RebaseCellRefs(model, Path.GetDirectoryName(Path.GetFullPath(path)));
        AtomicFile.WriteAllText(path, Serialize(model, cellName, panX, panY, zoom));
        // A model saved to a path now has a known on-disk location. Record its directory so
        // CellRef relative-path resolution works — mirrors what LoadFromFile does on open.
        // Without this, a schematic created via New Schematic keeps SchematicDirectory = null
        // for its whole session (saving alone never reloaded it), so cell placement — which needs
        // the base dir to compute and resolve CellRef — aborted silently at its first guard.
        if (rebaseDirectory)
            model.SchematicDirectory = Path.GetDirectoryName(Path.GetFullPath(path));
    }

    /// <summary>
    /// Re-spells every path-form cell reference for a schematic about to live in
    /// <paramref name="newDirectory"/>, so each one still names the cell it named. A no-op for an
    /// ordinary save, where the directory does not change.
    ///
    /// <para><b>Without this, Save As broke every cell reference in the file.</b> A reference is
    /// relative to the schematic's own folder, and the save wrote it unchanged and then moved that
    /// folder — so a schematic saved out of a cell as a Known File drew every instance Not Found.</para>
    ///
    /// <para>A reference that already names nothing is left exactly as written: there is no target
    /// to re-spell it against, and its original spelling is what a host-workspace lookup reads
    /// (<see cref="Workspace.ExternalCellRef.FindInHostWorkspace"/>). Virtual references, <c>ws://</c>
    /// ones and rooted ones do not depend on the folder and are never touched.</para>
    /// </summary>
    /// <summary>
    /// Whether <paramref name="cellRef"/> is spelled relative to the schematic's own folder — the only kind a move between
    /// folders re-spells. A URI (<c>ws://</c>, <c>vendormodel://</c>, …), a rooted path and a virtual provider reference
    /// (a kit part, a wire bond, a SPICE model, a composed FET, a Verilog-A module) mean the same thing from any folder.
    /// Save As and a paste into another sheet both ask this, so neither joins a URI to a folder.
    /// </summary>
    public static bool IsFolderRelative(string? cellRef) =>
        cellRef is { Length: > 0 }
        && !cellRef.Contains("://", StringComparison.Ordinal) && !Path.IsPathRooted(cellRef)
        && !PdkKitRegistry.IsKitRef(cellRef) && !WBondSymbolProvider.IsWBondRef(cellRef)
        && !SpiceModelSymbolProvider.IsSpiceModelRef(cellRef) && !ComposedFetSymbolProvider.IsComposedFetRef(cellRef)
        && !VerilogASymbolProvider.IsVerilogARef(cellRef);

    private static void RebaseCellRefs(SchematicEditModel model, string? newDirectory)
    {
        string? oldDirectory = model.SchematicDirectory;
        if (oldDirectory is null || newDirectory is null) return;
        if (string.Equals(Path.GetFullPath(oldDirectory), Path.GetFullPath(newDirectory), StringComparison.OrdinalIgnoreCase))
            return;

        foreach (var comp in model.Components)
        {
            if (comp.CellRef is not { Length: > 0 } cellRef || !IsFolderRelative(cellRef)) continue;

            if (Workspace.ExternalCellRef.ResolveCellDir(cellRef, oldDirectory, out _, out bool exists) is not { } cellDir
                || !exists)
                continue;
            comp.CellRef = Workspace.ExternalCellRef.MakeCellRef(newDirectory, cellDir);
        }
    }

    // ── Read ──────────────────────────────────────────────────────────────────

    public static (SchematicEditModel model, CschViewState view, string cellName) Deserialize(
        string json, string? cschDirectory = null)
    {
        // The "Symbol" field is parsed per-component, tolerant of a value naming a type this
        // build doesn't recognize (R-hk-19a — e.g. a since-removed type, or a file from a newer
        // version). A single unrecognized component must never abort the WHOLE file: the
        // Components array is pulled out and parsed element-by-element BEFORE the one-shot typed
        // deserialize of everything else, so a bad "Symbol" string can never propagate up through
        // List<CschComponent>'s own converter and fail the entire CschFile.
        var root = JsonNode.Parse(json) as JsonObject
            ?? throw new InvalidDataException("Failed to deserialize .csch file.");

        // What the lenient read below will ignore, misread or drop — said BEFORE the components are
        // pulled out, because the tolerant per-component parse is exactly what swallows it.
        var findings = SchematicLoadAudit.Audit(root, _jsonOpts);

        var componentsNode = root["Components"] as JsonArray;
        root.Remove("Components");

        var file = JsonSerializer.Deserialize<CschFile>(root.ToJsonString(), _jsonOpts)
            ?? throw new InvalidDataException("Failed to deserialize .csch file.");

        if (file.FormatVersion != CurrentFormatVersion)
            throw new InvalidDataException(
                $".csch format_version {file.FormatVersion} does not match " +
                $"expected {CurrentFormatVersion}. Regenerate the file.");

        if (componentsNode is not null)
            foreach (var elem in componentsNode)
                file.Components.Add(ParseComponentTolerant(elem));

        var model = FromFileModel(file, cschDirectory);
        model.LoadFindings = findings;
        return (model, file.View, file.CellName);
    }

    /// <summary>
    /// Parses one Components[] array element. Falls back to <see cref="SymbolKind.Unknown"/> +
    /// <see cref="CschComponent.UnknownSymbolRawName"/> (never throws, never drops the component)
    /// when "Symbol" doesn't match any current <see cref="SymbolKind"/> member — every OTHER field
    /// on that same element (InstanceName/X/Y/Rotation/etc.) still parses normally when present, so
    /// the component still renders at its original position, just as a generic placeholder.
    /// </summary>
    private static CschComponent ParseComponentTolerant(JsonNode? elem)
    {
        if (elem is not JsonObject obj)
            return new CschComponent { InstanceName = "?", Symbol = SymbolKind.Unknown, UnknownSymbolRawName = "(malformed)" };

        try
        {
            return JsonSerializer.Deserialize<CschComponent>(obj.ToJsonString(), _jsonOpts)
                ?? new CschComponent { InstanceName = "?", Symbol = SymbolKind.Unknown, UnknownSymbolRawName = "(null)" };
        }
        catch (JsonException)
        {
            string rawSymbol = TryGetString(obj, "Symbol") ?? "(missing)";
            string instanceName = TryGetString(obj, "InstanceName") ?? "?";
            try
            {
                // Retry with just "Symbol" patched to a known value — recovers every OTHER field
                // (X/Y/Rotation/Parameters/...) exactly, on the assumption the Symbol string was
                // the only thing that didn't match. Falls through to the minimal fallback below if
                // something else on this element was also malformed.
                var patched = obj.DeepClone().AsObject();
                patched["Symbol"] = nameof(SymbolKind.Unknown);
                var cc = JsonSerializer.Deserialize<CschComponent>(patched.ToJsonString(), _jsonOpts);
                if (cc is not null)
                {
                    cc.Symbol = SymbolKind.Unknown;
                    cc.UnknownSymbolRawName = rawSymbol;
                    return cc;
                }
            }
            catch (JsonException) { /* fall through to the minimal, always-safe placeholder */ }

            return new CschComponent
            {
                InstanceName = instanceName,
                Symbol = SymbolKind.Unknown,
                UnknownSymbolRawName = rawSymbol,
                X = TryGetDouble(obj, "X"),
                Y = TryGetDouble(obj, "Y"),
            };
        }
    }

    private static double TryGetDouble(JsonObject obj, string prop)
    {
        try { return obj[prop]?.GetValue<double>() ?? 0; }
        catch (Exception) { return 0; }
    }

    private static string? TryGetString(JsonObject obj, string prop)
    {
        try { return obj[prop]?.GetValue<string>(); }
        catch (Exception) { return null; }
    }

    public static (SchematicEditModel model, CschViewState view, string cellName) LoadFromFile(
        string path)
    {
        string json = File.ReadAllText(path);
        return Deserialize(json, Path.GetDirectoryName(path));
    }

    // ── Convert SchematicEditModel ↔ CschFile ─────────────────────────────────

    private static CschFile ToFileModel(
        SchematicEditModel m, string cellName,
        double panX, double panY, double zoom)
    {
        var file = new CschFile
        {
            FormatVersion    = CurrentFormatVersion,
            CellName         = cellName,
            GridSize         = m.GridSize,
            GridSnap         = m.GridSnap,
            AuthorGridDivisor = m.AuthorGridDivisor,
            View             = new CschViewState { PanX = panX, PanY = panY, Zoom = zoom },
        };

        foreach (var c in m.Components)
        {
            var cc = new CschComponent
            {
                InstanceName = c.InstanceName,
                Symbol = c.Symbol, X = c.X, Y = c.Y,
                Rotation = c.Rotation, MirrorX = c.MirrorX,
                Disable = c.Disable,
                UnknownSymbolRawName = c.UnknownSymbolRawName,
            };
            foreach (var p in c.Parameters)
                cc.Parameters.Add(CschParameter.From(
                    p.Name, p.Expression, p.Unit, p.ShowOnSchematic, p.Dimension));
            if (c.LabelOffsets.Any(o => o.DX != 0 || o.DY != 0))
                cc.LabelOffsets = c.LabelOffsets.Select(o => new[] { o.DX, o.DY }).ToList();
            // Omit when true (the default) to keep files compact.
            if (!c.ShowTypeLabel)    cc.ShowTypeLabel    = false;
            if (!c.ShowInstanceName) cc.ShowInstanceName = false;
            // Omit when false (the default) for the same reason: an untouched file gains nothing.
            if (c.ShowFootprintLabel) cc.ShowFootprintLabel = true;
            if (c.ShowFileNameOnly)   cc.ShowFileNameOnly   = true;
            // Null is the default AND a meaningful state ("follow the symbol"), so this one is
            // written whenever it is set — either way round.
            if (c.ShowPinNames is bool spn) cc.ShowPinNames = spn;
            if (c.CellRef is not null) cc.CellRef = c.CellRef;
            // SL3 R-sl3-10: SAVE never records, refreshes or clears this — it writes back exactly
            // what was loaded. The recorded hash is the only evidence that the design was authored
            // against a different interface, and a product that erases that evidence on save has
            // implemented nothing. Accept (an explicit gesture) is the one thing that rewrites it.
            if (c.CellInterfaceHash is not null) cc.CellInterfaceHash = c.CellInterfaceHash;
            if (c.DetachedPorts.Count > 0) cc.DetachedPorts = c.DetachedPorts.OrderBy(i => i).ToList();
            // Each written only when it says something, so a schematic not made from artwork is unchanged.
            if (c.FromArtwork) cc.FromArtwork = true;
            if (c.ArtworkAnchor.Count > 0) cc.ArtworkAnchor = [.. c.ArtworkAnchor.Select(p => new[] { p.X, p.Y })];
            if (c.ArtworkMeasured.Count > 0) cc.ArtworkMeasured = new(c.ArtworkMeasured, StringComparer.Ordinal);
            if (c.SwapRemembered.Count > 0)
                cc.SwapRemembered = new(c.SwapRemembered.ToDictionary(kv => kv.Key, kv => new[] { kv.Value.Expression, kv.Value.Unit }),
                                        StringComparer.Ordinal);
            cc.Offset = c.Offset;
            if (c.Stretch is { Count: > 0 } stretch) cc.Stretch = [.. stretch];
            file.Components.Add(cc);
        }

        foreach (var w in m.Wires)
        {
            var cw = new CschWire();
            foreach (var (x, y) in w.Points)
                cw.Points.Add([x, y]);
            file.Wires.Add(cw);
        }

        foreach (var n in m.NetLabels)
        {
            int? ownerIdx = null;
            if (n.IsAnchored)
            {
                int idx = m.Wires.FindIndex(w => w.Id == n.OwnerWireId);
                if (idx >= 0) ownerIdx = idx;
            }
            file.NetLabels.Add(new CschNetLabel
            {
                X = n.X, Y = n.Y, Name = n.Name,
                OwnerWireIndex = ownerIdx,
                SegmentIndex   = n.SegmentIndex, AlongT = n.AlongT,
                OffsetX        = n.OffsetX, OffsetY = n.OffsetY,
            });
        }

        foreach (var d in m.Dots)
            file.Dots.Add(new CschDot { X = d.X, Y = d.Y });

        foreach (var obj in m.CanvasObjects)
            file.CanvasObjects.Add(ToCanvasObjectRecord(obj));

        // Analyses + measurements via the shared encoder (§5.4).
        if (m.Analyses.Count > 0)
            file.Analyses = m.Analyses.Select(AnalysisSerialization.ToDto).ToList();
        if (m.Measurements.Count > 0)
            file.Measurements = m.Measurements.Select(AnalysisSerialization.ToDto).ToList();

        file.ResultsFileName = string.IsNullOrEmpty(m.ResultsFileName) ? null : m.ResultsFileName;

        // Written only when a corner is actually selected, so a design that never touched the
        // Corners block re-serializes byte-identically.
        if (m.CornerSelections.Count > 0)
            file.CornerSelections = new Dictionary<string, string>(m.CornerSelections, StringComparer.Ordinal);

        file.Tuning = CschTuning.From(m.Tuning);
        file.TechRef = string.IsNullOrEmpty(m.TechRef) ? null : m.TechRef;
        file.ArtworkSource = m.ArtworkSource;
        file.PCellOperations = m.PCellOperations is { Count: > 0 } ops ? ops : null;
        file.ImageSource = m.ImageSource;
        file.SchematicImportSource = m.SchematicImportSource;

        return file;
    }

    private static SchematicEditModel FromFileModel(CschFile file, string? directory)
    {
        var m = new SchematicEditModel
        {
            GridSize            = file.GridSize,
            GridSnap            = file.GridSnap,
            AuthorGridDivisor   = file.AuthorGridDivisor,
            SchematicDirectory  = directory,
        };

        foreach (var cc in file.Components)
        {
            var c = new EditableComponent
            {
                InstanceName = cc.InstanceName,
                Symbol = cc.Symbol, X = cc.X, Y = cc.Y,
                Rotation = cc.Rotation, MirrorX = cc.MirrorX,
                Disable = cc.Disable,
                UnknownSymbolRawName = cc.UnknownSymbolRawName,
            };
            foreach (var cp in cc.Parameters)
                c.Parameters.Add(new EditableParameter
                    { Name = cp.Name, Expression = cp.ReadExpression(), Unit = cp.Unit, ShowOnSchematic = cp.ShowOnSchematic, Dimension = cp.Dimension });
            // A Package drawn before it had a flange choice gets the row, so the choice can be made on it.
            if (c.Symbol == SymbolKind.Package && !c.Parameters.Exists(p => p.Name == CircuitRF.Core.Devices.PackageModel.FlangeParameter))
                c.Parameters.Insert(c.Parameters.FindIndex(p => p.Name == CircuitRF.Core.Devices.PackageModel.DensityParameter) + 1, new EditableParameter
                    { Name = CircuitRF.Core.Devices.PackageModel.FlangeParameter, Expression = CircuitRF.Core.Packages.PackageFlange.Typical, ShowOnSchematic = false });
            // Likewise one whose bias leads can be bent or straight.
            if (c.Symbol == SymbolKind.Package && !c.Parameters.Exists(p => p.Name == CircuitRF.Core.Devices.PackageModel.BiasLeadsParameter)
                && CircuitRF.Core.Packages.PackageBodies.Find(c.PackageType()?.Name) is { HasBiasLeads: true })
                c.Parameters.Insert(c.Parameters.FindIndex(p => p.Name == CircuitRF.Core.Devices.PackageModel.FlangeParameter) + 1, new EditableParameter
                    { Name = CircuitRF.Core.Devices.PackageModel.BiasLeadsParameter, Expression = CircuitRF.Core.Packages.PackageBiasLeads.Bent, ShowOnSchematic = false });
            if (cc.LabelOffsets is not null)
                foreach (var lo in cc.LabelOffsets)
                    if (lo.Length >= 2) c.LabelOffsets.Add((lo[0], lo[1]));
            // Null means "not written" → use the persisted default (true).
            if (cc.ShowTypeLabel    is bool stl) c.ShowTypeLabel    = stl;
            if (cc.ShowInstanceName is bool sin) c.ShowInstanceName = sin;
            if (cc.ShowFootprintLabel is bool sfl) c.ShowFootprintLabel = sfl;
            if (cc.ShowFileNameOnly   is bool sfn) c.ShowFileNameOnly   = sfn;
            c.ShowPinNames = cc.ShowPinNames;
            if (cc.CellRef is not null) c.CellRef = cc.CellRef;
            if (cc.CellInterfaceHash is not null) c.CellInterfaceHash = cc.CellInterfaceHash;
            if (cc.DetachedPorts is not null)
                foreach (var idx in cc.DetachedPorts) c.DetachedPorts.Add(idx);
            c.FromArtwork = cc.FromArtwork == true;
            if (cc.ArtworkAnchor is not null)
                foreach (var pt in cc.ArtworkAnchor)
                    if (pt.Length >= 2) c.ArtworkAnchor.Add((pt[0], pt[1]));
            if (cc.ArtworkMeasured is not null)
                foreach (var (k, v) in cc.ArtworkMeasured) c.ArtworkMeasured[k] = v;
            if (cc.SwapRemembered is not null)
                foreach (var (k, v) in cc.SwapRemembered)
                    if (v is { Length: >= 1 }) c.SwapRemembered[k] = new RememberedParameter(v[0], v.Length >= 2 ? v[1] : "");
            c.Offset = cc.Offset;
            if (cc.Stretch is { Count: > 0 } stretch) c.Stretch = stretch;
            m.Components.Add(c);
        }

        foreach (var cw in file.Wires)
        {
            var w = new EditableWire();
            foreach (var pt in cw.Points)
            {
                if (pt.Length >= 2) w.Points.Add((pt[0], pt[1]));
            }
            m.Wires.Add(w);
        }

        foreach (var n in file.NetLabels)
        {
            var lbl = new EditableNetLabel { X = n.X, Y = n.Y, Name = n.Name };
            if (n.OwnerWireIndex is int wi && wi >= 0 && wi < m.Wires.Count)
            {
                lbl.OwnerWireId  = m.Wires[wi].Id;
                lbl.SegmentIndex = n.SegmentIndex;
                lbl.AlongT       = n.AlongT;
                lbl.OffsetX      = n.OffsetX;
                lbl.OffsetY      = n.OffsetY;
            }
            m.NetLabels.Add(lbl);
        }

        foreach (var d in file.Dots)
            m.Dots.Add(new EditableDot { X = d.X, Y = d.Y });

        foreach (var co in file.CanvasObjects)
        {
            var obj = FromCanvasObjectRecord(co, directory);
            if (obj is not null) m.CanvasObjects.Add(obj);
        }

        // Analyses + measurements via the shared encoder (§5.4); absent → empty (graceful load).
        if (file.Analyses is not null)
            foreach (var dto in file.Analyses)
            {
                var a = AnalysisSerialization.FromDto(dto);
                if (a is not null) m.Analyses.Add(a);
            }
        if (file.Measurements is not null)
            foreach (var dto in file.Measurements)
                m.Measurements.Add(AnalysisSerialization.FromDto(dto));

        m.ResultsFileName = string.IsNullOrEmpty(file.ResultsFileName) ? null : file.ResultsFileName;

        if (file.CornerSelections is not null)
            foreach (var (key, section) in file.CornerSelections)
                if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(section))
                    m.CornerSelections[key] = section;

        if (file.Tuning?.ToSetup() is { IsEmpty: false } tuning)
            m.Tuning = tuning;

        m.TechRef = string.IsNullOrWhiteSpace(file.TechRef) ? null : file.TechRef;
        m.ArtworkSource = file.ArtworkSource;
        m.PCellOperations = file.PCellOperations is { Count: > 0 } ops ? ops : null;
        m.ImageSource = file.ImageSource;
        m.SchematicImportSource = file.SchematicImportSource;

        return m;
    }

    // ── Canvas object helpers ──────────────────────────────────────────────────

    private static CschCanvasObject ToCanvasObjectRecord(EditableCanvasObject obj)
    {
        var rec = new CschCanvasObject
        {
            Kind = obj.Kind,
            X = obj.X, Y = obj.Y, Width = obj.Width, Height = obj.Height,
            RotationDeg = obj.RotationDeg, Transparency = obj.Transparency,
            IsLocked = obj.IsLocked, ZOrder = obj.ZOrder,
        };

        if (obj is EditableBitmap bm)
            rec.ImagePath = bm.ImagePath;

        else if (obj is EditableText txt)
        {
            rec.Text = txt.Text;
            rec.FontSize = (float)txt.FontSize;
            rec.IsBold   = txt.FontStyle == SymbolFontStyle.Bold;
            rec.IsItalic = txt.FontStyle == SymbolFontStyle.Italic;
            rec.FontStyle = txt.FontStyle; rec.Align = txt.Align;
            rec.VAlign = txt.VAlign; rec.ColorRole = txt.ColorRole;
        }

        else if (obj is EditablePrimitive prim)
        {
            rec.Shape = prim.Shape; rec.LineWidth = prim.LineWidth;
            rec.PrimColor = prim.ColorArgb ?? EditablePrimitive.ThemeColorArgb;
            rec.Dashed = prim.Dashed ? true : null;
            rec.FillColor = prim.FillArgb;
            rec.Arrowheads = prim.Arrowheads; rec.ArrowSize = prim.ArrowSize;
            rec.P1X = prim.P1X; rec.P1Y = prim.P1Y;
            rec.P2X = prim.P2X; rec.P2Y = prim.P2Y;
        }

        return rec;
    }

    private static EditableCanvasObject? FromCanvasObjectRecord(CschCanvasObject rec, string? dir)
    {
        void ApplyBase(EditableCanvasObject o)
        {
            o.X = rec.X; o.Y = rec.Y; o.Width = rec.Width; o.Height = rec.Height;
            o.RotationDeg = rec.RotationDeg; o.Transparency = rec.Transparency;
            o.IsLocked = rec.IsLocked; o.ZOrder = rec.ZOrder;
        }

        switch (rec.Kind)
        {
            case CanvasObjectKind.Bitmap:
            {
                var bm = new EditableBitmap { ImagePath = rec.ImagePath ?? "" };
                // Resolve relative path
                if (!string.IsNullOrEmpty(bm.ImagePath) && !Path.IsPathFullyQualified(bm.ImagePath)
                    && dir is not null)
                    bm.ImagePath = Path.GetFullPath(Path.Combine(dir, bm.ImagePath));
                ApplyBase(bm);
                return bm;
            }
            case CanvasObjectKind.Text:
            {
                // A record with no Align is from before text was drawn: its X/Y is the centre of the
                // box it was given, so it reads back centred on that point.
                bool legacy = rec.Align is null;
                var txt = new EditableText
                {
                    Text      = rec.Text ?? "Text",
                    FontSize  = rec.FontSize > 0 ? rec.FontSize : EditableText.DefaultFontSize,
                    FontStyle = rec.FontStyle
                                ?? (rec.IsBold ? SymbolFontStyle.Bold
                                    : rec.IsItalic ? SymbolFontStyle.Italic : SymbolFontStyle.Regular),
                    Align     = rec.Align  ?? SymbolTextAlign.Center,
                    VAlign    = rec.VAlign ?? (legacy ? SymbolTextVAlign.Middle : SymbolTextVAlign.Top),
                    ColorRole = rec.ColorRole ?? SymbolColorRole.SymbolLine,
                };
                ApplyBase(txt);
                return txt;
            }
            default:   // Rect, Circle, Line
            {
                var prim = new EditablePrimitive
                {
                    Shape = rec.Shape, LineWidth = rec.LineWidth,
                    ColorArgb = rec.PrimColor == EditablePrimitive.ThemeColorArgb ? null : rec.PrimColor,
                    Dashed = rec.Dashed == true, FillArgb = rec.FillColor,
                    Arrowheads = rec.Arrowheads, ArrowSize = rec.ArrowSize,
                    P1X = rec.P1X, P1Y = rec.P1Y, P2X = rec.P2X, P2Y = rec.P2Y,
                };
                ApplyBase(prim);
                return prim;
            }
        }
    }

    // ── Clipboard (JSON selection fragment) ──────────────────────────────────

    /// <summary>Serializes a selection of objects to a JSON fragment for clipboard use.
    /// <paramref name="sourceGridSize"/> is the source design's P (connection grid pitch);
    /// it is embedded in the payload so the paste path can detect cross-grid pastes (§5).</summary>
    /// <param name="netLabels">The net labels to carry. A label travels only with the wire it is
    /// anchored to — one whose owner is not among <paramref name="wires"/> is left behind, since a
    /// name with no wire under it names nothing. <b>Until 2026-09-24 no label travelled at all</b>:
    /// the fragment was wires and parts only, so copying a drawing into another schematic dropped
    /// every net name (RFin, VDD…) while the picture on the clipboard still showed them.</param>
    /// <param name="technologyPath">The ABSOLUTE path of the technology the source schematic resolves, carried as
    /// the fragment's <c>TechRef</c> so a reader with no technology of its own — the Smith Chart, turning a pasted
    /// MLIN into a TLIN — can model the line on the board it was drawn for (<see cref="SelectionTechnologyPath"/>).
    /// A schematic paste ignores it.</param>
    public static string SerializeSelection(
        IEnumerable<EditableComponent> comps,
        IEnumerable<EditableWire> wires,
        IEnumerable<EditableCanvasObject> canvasObjs,
        double sourceGridSize = 100.0,
        IEnumerable<EditableNetLabel>? netLabels = null,
        string? technologyPath = null)
    {
        var scratch = new SchematicEditModel { GridSize = sourceGridSize };
        if (technologyPath is { Length: > 0 } && Path.IsPathRooted(technologyPath)) scratch.TechRef = technologyPath;
        foreach (var c in comps)      scratch.Components.Add(c.Clone());

        // A clone takes a fresh Id, so each label's owner is re-pointed at its wire's clone.
        var cloneOf = new Dictionary<string, EditableWire>();
        foreach (var w in wires)
        {
            var clone = w.Clone();
            cloneOf[w.Id] = clone;
            scratch.Wires.Add(clone);
        }

        foreach (var o in canvasObjs) scratch.CanvasObjects.Add(o.Clone());

        foreach (var n in netLabels ?? [])
        {
            // A label standing alone names the net at the point it sits on — the pin under it — so it travels as it is.
            if (!n.IsAnchored)
            {
                scratch.NetLabels.Add(new EditableNetLabel { X = n.X, Y = n.Y, Name = n.Name });
                continue;
            }
            if (!cloneOf.TryGetValue(n.OwnerWireId, out var owner)) continue;
            scratch.NetLabels.Add(new EditableNetLabel
            {
                X = n.X, Y = n.Y, Name = n.Name,
                OwnerWireId  = owner.Id,
                SegmentIndex = n.SegmentIndex, AlongT = n.AlongT,
                OffsetX      = n.OffsetX,      OffsetY = n.OffsetY,
            });
        }

        return Serialize(scratch);
    }

    /// <summary>
    /// Deserializes a clipboard fragment (produced by SerializeSelection).
    /// Returns empty lists if the JSON is not a valid schematic fragment.
    /// <c>SourceGridSize</c> is the P that was in effect when the content was copied — used by
    /// <c>SchematicPasteCommand</c> to detect and handle cross-grid pastes (§5).
    /// </summary>
    public static (List<EditableComponent> Comps, List<EditableWire> Wires,
                   List<EditableCanvasObject> CanvasObjs, double SourceGridSize) DeserializeSelection(string json)
    {
        var f = DeserializeSelectionWithLabels(json);
        return (f.Comps, f.Wires, f.CanvasObjs, f.SourceGridSize);
    }

    /// <summary><see cref="DeserializeSelection"/> with the fragment's net labels, each anchored to
    /// one of the returned wires by <c>OwnerWireId</c>.</summary>
    public static (List<EditableComponent> Comps, List<EditableWire> Wires,
                   List<EditableCanvasObject> CanvasObjs, List<EditableNetLabel> NetLabels,
                   double SourceGridSize) DeserializeSelectionWithLabels(string json)
    {
        var file = JsonSerializer.Deserialize<CschFile>(json, _jsonOpts);
        if (file is null) return ([], [], [], [], 100.0);

        // Accept any version for clipboard fragments — don't reject on version mismatch.
        var model = FromFileModel(file, null);
        // Anchored labels ride their wires; a free-standing one names the pin it sits on (a fragment carries one only when
        // its copier passed it — SerializeSelection).
        return (model.Components, model.Wires, model.CanvasObjects, model.NetLabels, file.GridSize);
    }

    /// <summary>The technology path a fragment was copied with (<see cref="SerializeSelection"/>'s
    /// <c>technologyPath</c>), or null — none was carried, or the text is not a fragment.</summary>
    public static string? SelectionTechnologyPath(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<CschFile>(json, _jsonOpts)?.TechRef is { Length: > 0 } path && Path.IsPathRooted(path)
                ? path : null;
        }
        catch (JsonException) { return null; }
    }
}
