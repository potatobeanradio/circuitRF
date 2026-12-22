// ================================================================
//  ModelComparison.Settings.cs  —  a document's stored comparison
//
//  Steps.Compare.Settings: the model the document's fit is compared
//  with, and the conditions — the large-signal measurement's
//  ("Measured", the default), or the frequency, bias and size stated
//  here ("Stated"). The window's Model Comparison dialog writes it and
//  `model compare <doc.cmc>` reads it, so the two run one comparison.
//
//  The comparison takes the report's options (Steps.Report.Settings:
//  the load disc, the drive, the compression, the source's 2f0) and
//  applies these over them. A document that stores no comparison
//  leaves the report's options as they are.
// ================================================================
using System.Numerics;
using CircuitRF.Core.Devices.Composed;
using System.Text.Json.Nodes;
using CircuitRF.Design.VendorLibraries.ModelLibrary;
using CircuitRF.Harmonica;

namespace CircuitRF.Design.Modeling;

/// <summary>Where a comparison's frequency and bias come from.</summary>
public enum CompareConditions
{
    /// <summary>The large-signal measurement's frequency, bias and size; each model drawing a measured quiescent current at its
    /// own gate voltage.</summary>
    Measured,
    /// <summary>The values <see cref="CompareSettings"/> states.</summary>
    Stated,
}

/// <summary>A document's stored comparison (<c>Steps.Compare.Settings</c>).</summary>
public sealed record CompareSettings
{
    /// <summary>The model the document's fit is compared with: a <c>.cmodel</c> or a model folder, as written — relative to the
    /// <c>.cmc</c> unless rooted. Null: none chosen yet.</summary>
    public string? Versus { get; init; }

    public CompareConditions Conditions { get; init; } = CompareConditions.Measured;

    /// <summary>Stated conditions: the fundamental, the drain voltage, and the gate voltage or the quiescent drain current
    /// (amps) each model is biased to draw. Used only with <see cref="CompareConditions.Stated"/>.</summary>
    public double? FrequencyHz { get; init; }
    public double? Vds { get; init; }
    public double? Vgs { get; init; }
    public double? Idq { get; init; }
    /// <summary>The size both models are placed at, <c>4x75um</c>; null: the measurement's, else the document's base size.</summary>
    public string? Size { get; init; }

    /// <summary>R_opt and the source's fundamental impedance, in either mode; null: from the I–V data's Imax, and the conjugate
    /// of the reference model's input.</summary>
    public double? RoptOhms { get; init; }
    public Complex? SourceZ { get; init; }

    public bool Dc { get; init; } = true;
    public bool SParams { get; init; } = true;
    public bool PaModes { get; init; } = true;
    public bool Noise { get; init; } = true;
    public IReadOnlyList<PaClass> Modes { get; init; } = ReportOptions.Default.Modes;

    public static CompareSettings Default { get; } = new();

    private static readonly string[] Keys =
        ["Versus", "Conditions", "FrequencyHz", "Vds", "Vgs", "Idq", "Size", "RoptOhms", "SourceZ", "Sections", "Modes"];
    private static readonly string[] SectionNames = ["Dc", "SParams", "PaModes", "Noise"];

    public static CompareSettings Parse(JsonNode node, string f)
    {
        var o = CmcExtrinsic.Obj(node, f);
        CmcExtrinsic.Only(o, f, Keys);
        double? N(string k) => CmcExtrinsic.Num(o, k, $"{f}.{k}");
        string? versus = CmcExtrinsic.Str(o, "Versus", $"{f}.Versus", required: false);
        if (versus is not null && string.IsNullOrWhiteSpace(versus)) throw new CmcFormatException($"{f}.Versus", "it is empty.");
        var conditions = CmcExtrinsic.Str(o, "Conditions", $"{f}.Conditions", required: false) is { } cw
            ? Enum.TryParse<CompareConditions>(cw, out var cv) && Enum.IsDefined(cv) ? cv
              : throw new CmcFormatException($"{f}.Conditions", $"'{cw}' is not Measured or Stated.")
            : CompareConditions.Measured;
        string? size = CmcExtrinsic.Str(o, "Size", $"{f}.Size", required: false);
        if (size is not null && DeviceSizes.Parse(size) is null)
            throw new CmcFormatException($"{f}.Size", $"'{size}' is not a size: fingers × unit width, 4x75um.");
        double? vgs = N("Vgs"), idq = N("Idq");
        if (vgs is not null && idq is not null) throw new CmcFormatException($"{f}.Idq", "the bias is a gate voltage or a drain current, not both.");
        if (idq is <= 0) throw new CmcFormatException($"{f}.Idq", "a quiescent current is above zero.");
        if (N("FrequencyHz") is <= 0) throw new CmcFormatException($"{f}.FrequencyHz", "a frequency is above zero.");
        if (N("RoptOhms") is <= 0) throw new CmcFormatException($"{f}.RoptOhms", "R_opt is above zero.");
        var sections = o["Sections"] is { } sn ? CurrentFitSettings.Names(sn, $"{f}.Sections") : SectionNames;
        foreach (string s in sections)
            if (!SectionNames.Contains(s)) throw new CmcFormatException($"{f}.Sections", $"'{s}' is not one of {string.Join(", ", SectionNames)}.");
        var modes = o["Modes"] is { } mn
            ? [.. CurrentFitSettings.Names(mn, $"{f}.Modes").Select(m => Enum.TryParse<PaClass>(m, out var v) ? v
                : throw new CmcFormatException($"{f}.Modes", $"'{m}' is not one of {string.Join(", ", Enum.GetNames<PaClass>())}."))]
            : Default.Modes;
        return new CompareSettings
        {
            Versus = versus, Conditions = conditions,
            FrequencyHz = N("FrequencyHz"), Vds = N("Vds"), Vgs = vgs, Idq = idq, Size = size,
            RoptOhms = N("RoptOhms"),
            SourceZ = o["SourceZ"] is { } z ? CurrentFitSettings.Pair(z, $"{f}.SourceZ") is var (re, im) ? new Complex(re, im) : null : null,
            Dc = sections.Contains("Dc"), SParams = sections.Contains("SParams"), PaModes = sections.Contains("PaModes"),
            Noise = sections.Contains("Noise"), Modes = modes,
        };
    }

    public JsonNode ToJson()
    {
        var o = new JsonObject();
        if (Versus is not null) o["Versus"] = Versus;
        if (Conditions != CompareConditions.Measured) o["Conditions"] = Conditions.ToString();
        void Opt(string k, double? v) { if (v is { } x) o[k] = x; }
        Opt("FrequencyHz", FrequencyHz); Opt("Vds", Vds); Opt("Vgs", Vgs); Opt("Idq", Idq);
        if (Size is not null) o["Size"] = Size;
        Opt("RoptOhms", RoptOhms);
        if (SourceZ is { } c) o["SourceZ"] = new JsonArray(c.Real, c.Imaginary);
        bool[] on = [Dc, SParams, PaModes, Noise];
        if (on.Any(x => !x)) o["Sections"] = new JsonArray([.. SectionNames.Where((_, i) => on[i]).Select(s => (JsonNode)s)]);
        if (!Modes.SequenceEqual(Default.Modes)) o["Modes"] = new JsonArray([.. Modes.Select(m => (JsonNode)m.ToString())]);
        return o;
    }

    /// <summary><paramref name="report"/> with these settings applied: the sections and classes, and — stated — the frequency,
    /// bias and source, or — measured — none of them, so the measurement supplies them.</summary>
    public ReportOptions Apply(ReportOptions report)
    {
        bool stated = Conditions == CompareConditions.Stated;
        return report with
        {
            Dc = Dc, SParams = SParams, PaModes = PaModes, Noise = Noise, Modes = Modes,
            FrequencyHz = stated ? FrequencyHz : null, Vds = stated ? Vds : null,
            Vgs = stated ? Vgs : null, Idq = stated ? Idq : null,
            RoptOhms = RoptOhms, SourceZ = SourceZ,
        };
    }

    /// <summary>The size both models are placed at, or null for the measurement's (else the base).</summary>
    public DeviceSize? PlacedSize => Conditions == CompareConditions.Stated && Size is { } s ? DeviceSizes.Parse(s) : null;

    /// <summary><see cref="Versus"/> as a full path, read against the <c>.cmc</c>'s folder; null when none is chosen.</summary>
    public string? VersusPath(string cmcPath) =>
        Versus is { } v ? Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(cmcPath))!, v)) : null;

    /// <summary>How <paramref name="modelPath"/> is written in the document: relative to the <c>.cmc</c>'s folder, with
    /// <c>/</c>, unless it is on another volume.</summary>
    public static string VersusText(string cmcPath, string modelPath)
    {
        string rel = Path.GetRelativePath(Path.GetDirectoryName(Path.GetFullPath(cmcPath))!, Path.GetFullPath(modelPath));
        return Path.IsPathRooted(rel) ? rel : rel.Replace('\\', '/');
    }
}

/// <summary>What a document's large-signal measurement states for a comparison, read with no model.</summary>
/// <param name="Set">The measurement's data set.</param>
/// <param name="IdqA">The quiescent drain current it states, amps; each model is biased at its own gate voltage to draw it.</param>
/// <param name="Size">The size it was measured at, or null when the document states none.</param>
public sealed record MeasuredCompareConditions(string Set, double FrequencyHz, double Vds, double? Vgs, double? IdqA, DeviceSize? Size);

/// <summary>A model the fit can be compared with: a <c>.cmodel</c> or a FET model folder, found in a process kit.</summary>
/// <param name="Name">The model's name: the file's stem or the part's.</param>
/// <param name="Kit">The kit's name.</param>
/// <param name="Path">The <c>.cmodel</c> or the model folder.</param>
/// <param name="IsPart">A model folder — a part placed by its own netlist — rather than a composed model.</param>
public sealed record ComparableModel(string Name, string Kit, string Path, bool IsPart)
{
    /// <summary>Where it is, and what it is: <c>Kit · models · composed model</c>.</summary>
    public string Where
    {
        get
        {
            string folder = System.IO.Path.GetDirectoryName(Path) is { } d ? System.IO.Path.GetFileName(d) : "";
            return $"{Kit} · {folder} · {(IsPart ? "model part" : "composed model")}";
        }
    }
}

public static partial class ModelComparison
{
    /// <summary>The step's block in <c>Steps</c>.</summary>
    public const string SettingsStep = "Compare";

    /// <summary>The document's stored comparison, or the default when it stores none.</summary>
    public static CompareSettings Settings(CmcDocument doc) =>
        doc.Steps is JsonObject s && s[SettingsStep] is JsonObject o && o["Settings"] is { } n
            ? CompareSettings.Parse(n, $"Steps.{SettingsStep}.Settings") : CompareSettings.Default;

    /// <summary>Whether the document stores a comparison.</summary>
    public static bool HasSettings(CmcDocument doc) => doc.Steps is JsonObject s && s[SettingsStep] is not null;

    public static void Validate(CmcDocument doc)
    {
        if (doc.Steps is not JsonObject s || s[SettingsStep] is not { } n) return;
        CmcExtrinsic.Only(CmcExtrinsic.Obj(n, $"Steps.{SettingsStep}"), $"Steps.{SettingsStep}", ["Settings"]);
        Settings(doc);
    }

    public static CmcDocument WithSettings(CmcDocument doc, CompareSettings settings)
    {
        var steps = doc.Steps is JsonObject s ? (JsonObject)JsonNode.Parse(s.ToJsonString())! : new JsonObject();
        steps[SettingsStep] = new JsonObject { ["Settings"] = settings.ToJson() };
        return doc with { Steps = steps };
    }

    /// <summary>The options a comparison of the document runs with: the report's, with the stored comparison's applied when
    /// it stores one.</summary>
    public static ReportOptions Options(CmcDocument doc)
    {
        var report = ModelValidationReport.Options(doc);
        return HasSettings(doc) ? Settings(doc).Apply(report) : report;
    }

    /// <summary>
    /// What the document's large-signal measurement states — its frequency, drain voltage, gate voltage or quiescent current,
    /// and size — read from the document and the measurement's file, with no model. Null when the document has no power
    /// sweep or loadpull whose frequency and bias are known: a comparison then needs them stated.
    /// </summary>
    public static MeasuredCompareConditions? MeasuredConditions(string cmcPath, CmcDocument doc)
    {
        cmcPath = Path.GetFullPath(cmcPath);
        var ctx = new ModelValidation.Context(cmcPath, doc, new Dictionary<string, NormalisedData>(), "", null,
                                              ValidationSettings.Default, Path.GetDirectoryName(cmcPath)!, null);
        if (ModelValidation.MeasuredPaStated(ctx) is not var (set, c)) return null;
        return new MeasuredCompareConditions(set.Name, c.FrequencyHz!.Value, c.Vds!.Value,
                                             c.IdQuiescent is null ? c.Vgs : null, c.IdQuiescent, DeviceSizes.Of(doc, set) ?? DeviceSizes.Base(doc));
    }

    /// <summary>
    /// The models in <paramref name="kits"/> (name, folder) a FET fit can be compared with: every <c>.cmodel</c> in a kit's
    /// <c>models/</c>, and every active model folder with three pins anywhere in it — a published device or a compiled native
    /// part. Hidden folders are skipped, a model folder is a leaf, and the walk is bounded, so a kit cannot make it slow.
    /// Sorted by kit, then name.
    /// </summary>
    public static IReadOnlyList<ComparableModel> KitModels(IEnumerable<(string Name, string Dir)> kits)
    {
        const int MaxDepth = 5;
        var list = new List<ComparableModel>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (kit, root) in kits)
        {
            if (!Directory.Exists(root) || !seen.Add(Path.GetFullPath(root))) continue;
            string models = Path.Combine(root, ProcessKits.ProcessKits.ModelsFolder);
            try
            {
                if (Directory.Exists(models))
                    foreach (string f in Directory.EnumerateFiles(models, "*" + CmodelFile.Extension, SearchOption.TopDirectoryOnly))
                        list.Add(new ComparableModel(Path.GetFileNameWithoutExtension(f), kit, Path.GetFullPath(f), IsPart: false));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            var stack = new Stack<(string Dir, int Depth)>();
            stack.Push((root, 0));
            while (stack.Count > 0)
            {
                var (dir, depth) = stack.Pop();
                if (ModelFolder.Is(dir))
                {
                    var (m, _) = ModelPartManifest.Read(Path.Combine(dir, ModelFolder.PartFileName));
                    if (m is { Kind: ModelPartManifest.KindActive, Pins.Count: 3 })
                        list.Add(new ComparableModel(m.Part.Length > 0 ? m.Part : Path.GetFileName(dir), kit, Path.GetFullPath(dir), IsPart: true));
                    continue;
                }
                if (depth >= MaxDepth) continue;
                try
                {
                    foreach (string d in Directory.EnumerateDirectories(dir))
                        if (!Path.GetFileName(d).StartsWith('.')) stack.Push((d, depth + 1));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        return [.. list.OrderBy(m => m.Kit, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.IsPart)
                       .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The process kit a document sits in — its <c>fits/</c> folder's parent, or a folder up to three levels above
    /// it that is a kit — or null.</summary>
    public static string? KitOf(string cmcPath)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(cmcPath));
        for (int k = 0; k < 4 && dir is not null; k++, dir = Path.GetDirectoryName(dir))
            if (ProcessKits.ProcessKits.IsKit(dir)) return dir;
        return null;
    }
}
