// Validation (brief-modelcomposer-11 R-mc11-4, R-mc11-5; overview D13, D16): how well the composed model predicts every
// kind of data the document holds, at the MEASUREMENT plane, through the engines a design will use.
//
//   S-parameters  every measured bias of every CW S set: the model's S at the device plane (the testbench at the data's
//                 device-plane bias, through ideal tees) with the pads re-embedded, against the data. |ΔS| per bias, and
//                 its median and 95th percentile over every entry — small entries are judged by |ΔS|, never by dB.
//   DC I–V        every point of every DC set: the model's terminal currents at the device-plane bias (a self-heating model
//                 heats itself, as the measurement did), RMS ΔId relative to the set's current range.
//   Pulsed I–V    every mapped point of every pulsed set: the channel current at the point's mapped trap state and its
//                 quiescent junction temperature (MC-10's mapping, MC-9's heating). A circuit's DC solve cannot hold a
//                 trap state, so this one is evaluated at the core, on the intrinsic data MC-4 computed.
//   Large signal  a power sweep (Pout, gain, PAE, DE, drain current against input power) and a two-tone sweep (carrier,
//                 IM3, IM5) by HB with the data's terminations; a loadpull file run through the loadpull engine over its own
//                 loads, the model interpolated to each measured drive.
//
// Every item but the pulsed one generates an ordinary .cnl testbench and runs it through the function its verb calls
// (SParameterEngine, NonlinearDcEngine, CircuitEvaluation for HB and loadpull). Results are DataSets with measured and
// model cubes on the same axes, for MC-15's overlays; the summary is one line per item. Tolerances are settings, kept in
// the .cmc (Steps.Validate). A cancelled validation reports nothing (D13): it throws.

using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Design.Circuit;
using CircuitRF.Engine;
using CircuitRF.Engine.Modeling;
using RfCore.Data;
using RfCore.Loadpull;

namespace CircuitRF.Design.Modeling;

/// <summary>What an S point's model bias holds equal to the measurement's (<see cref="ValidationSettings.SBiasAt"/>).</summary>
public enum SBiasMatch { Current, Voltage }

/// <summary>What one validation item compares.</summary>
public enum ValidationKind { SParams, DcIv, PulsedIv, PowerSweep, TwoTone, Loadpull }

/// <summary>The tolerances an item passes within (R-mc11-4).</summary>
public sealed record ValidationTolerances
{
    /// <summary>The median and the 95th percentile of the S error over every graded entry: |ΔS|, relative to |S| where the
    /// measured entry is larger than 1, S21 and S12 graded up to the measured fT and S11 and S22 to half of it (review 6 —
    /// 0.01 and 0.03 over the whole band graded Red models a designer reading the plots called excellent).</summary>
    public double SMedian { get; init; } = 0.03;
    public double S95 { get; init; } = 0.2;
    /// <summary>RMS ΔId over the set's current range.</summary>
    public double IvRelative { get; init; } = 0.02;
    /// <summary>RMS ΔPout (and ΔIM3, ΔIM5), dB.</summary>
    public double PowerDb { get; init; } = 0.5;
    /// <summary>RMS ΔPAE (or ΔDE), percentage points.</summary>
    public double EfficiencyPoints { get; init; } = 3;
    /// <summary>RMS ΔAM/PM at compression, degrees.</summary>
    public double AmPmDegrees { get; init; } = 5;
    /// <summary>The mismatch between measured and model impedances — Zin at compression, the MXP and MXE loads — as a VSWR.</summary>
    public double ImpedanceVswr { get; init; } = 1.5;
    /// <summary>The largest S11 and S22 complex VSWR between model and measurement over the S item's biases and band (brief-pk-5a
    /// R-pk5a-7). Null: reported, not graded — over a whole grid two near-open reflections read as an unbounded VSWR.</summary>
    public double? SVswr { get; init; }
    /// <summary>Output power at a power sweep's compression point (P1dB or P3dB), dB (brief-pk-7). Null: <see cref="PowerDb"/>.
    /// A process kit holds compression tighter than the sweep's RMS power error.</summary>
    public double? CompressionDb { get; init; }

    public static ValidationTolerances Default { get; } = new();
}

/// <summary>The validation's settings: tolerances, the data sets (empty: every one), the harmonic count, and the gain
/// compression a loadpull is compared at.</summary>
public sealed record ValidationSettings
{
    public ValidationTolerances Tolerances { get; init; } = ValidationTolerances.Default;
    public IReadOnlyList<string> DataSets { get; init; } = [];
    public int MaxHarmonic { get; init; } = 5;
    /// <summary>The gain compression, dB, at which a loadpull's model and measurement are compared, load by load.</summary>
    public double Compression { get; init; } = 3;
    /// <summary>The gain <see cref="Compression"/> is measured on: <c>Gt_dB</c> (the default) or <c>Gp_dB</c> (brief LPW).</summary>
    public string CompressionReference { get; init; } = CompressionGain.Gt;
    /// <summary>Where <see cref="Compression"/> is measured from: the gain's running maximum (the default) or its
    /// small-signal value at the lowest drive.</summary>
    public CompressionType CompressionType { get; init; } = CompressionType.Gmax;
    /// <summary>The biases an S item is judged at, each the data's own (Vgs, Vds) to 1 mV (brief-pk-5a R-pk5a-7). Empty: every
    /// bias. A kit judges its model at a few operating biases, not over the whole grid.</summary>
    public IReadOnlyList<(double Vgs, double Vds)> SBiases { get; init; } = [];
    /// <summary>The band, Hz, every entry of an S item is judged over; null: each entry below its share of the set's measured
    /// fT (<see cref="ModelValidation.ReflectionFtShare"/>), every frequency when the set shows no fT.</summary>
    public (double Low, double High)? SBand { get; init; }
    /// <summary>What an S point's model bias holds to the measurement: the drain current the S data recorded at that bias
    /// (the default), or the gate voltage. Near pinch-off a few tens of millivolts of threshold between the DC and the S
    /// measurement double the current, and the comparison at one Vgs then compares two operating points.</summary>
    public SBiasMatch SBiasAt { get; init; } = SBiasMatch.Current;

    public static ValidationSettings Default { get; } = new();

    private static readonly string[] Keys = ["Tolerances", "DataSets", "MaxHarmonic", "Compression", "CompressionReference", "CompressionType", "SBiases", "SBand", "SBiasAt"];
    private static readonly string[] ToleranceKeys = ["SMedian", "S95", "IvRelative", "PowerDb", "EfficiencyPoints", "AmPmDegrees", "ImpedanceVswr", "SVswr", "CompressionDb"];

    public static ValidationSettings Parse(JsonNode node, string f)
    {
        var o = CmcExtrinsic.Obj(node, f);
        CmcExtrinsic.Only(o, f, Keys);
        var t = ValidationTolerances.Default;
        if (o["Tolerances"] is { } tn)
        {
            var to = CmcExtrinsic.Obj(tn, $"{f}.Tolerances");
            CmcExtrinsic.Only(to, $"{f}.Tolerances", ToleranceKeys);
            double P(string k, double d)
            {
                double v = CmcExtrinsic.Num(to, k, $"{f}.Tolerances.{k}") ?? d;
                return v > 0 ? v : throw new CmcFormatException($"{f}.Tolerances.{k}", $"{v} is not positive.");
            }
            t = new ValidationTolerances
            {
                SMedian = P("SMedian", t.SMedian), S95 = P("S95", t.S95), IvRelative = P("IvRelative", t.IvRelative),
                PowerDb = P("PowerDb", t.PowerDb), EfficiencyPoints = P("EfficiencyPoints", t.EfficiencyPoints),
                AmPmDegrees = P("AmPmDegrees", t.AmPmDegrees), ImpedanceVswr = P("ImpedanceVswr", t.ImpedanceVswr) is var w && w > 1 ? w
                    : throw new CmcFormatException($"{f}.Tolerances.ImpedanceVswr", $"{w} is not a VSWR above 1."),
                SVswr = CmcExtrinsic.Num(to, "SVswr", $"{f}.Tolerances.SVswr") is { } sv
                    ? sv > 1 ? sv : throw new CmcFormatException($"{f}.Tolerances.SVswr", $"{sv} is not a VSWR above 1.")
                    : null,
                CompressionDb = CmcExtrinsic.Num(to, "CompressionDb", $"{f}.Tolerances.CompressionDb") is { } cd
                    ? cd > 0 ? cd : throw new CmcFormatException($"{f}.Tolerances.CompressionDb", $"{cd} is not positive.")
                    : null,
            };
        }
        int harm = (int)(CmcExtrinsic.Num(o, "MaxHarmonic", $"{f}.MaxHarmonic") ?? 5);
        if (harm < 1) throw new CmcFormatException($"{f}.MaxHarmonic", $"{harm} is not a harmonic count.");
        double compression = CmcExtrinsic.Num(o, "Compression", $"{f}.Compression") ?? 3;
        if (!(compression > 0)) throw new CmcFormatException($"{f}.Compression", $"{compression} is not a compression in dB.");
        string reference = CompressionGain.Gt;
        if (o["CompressionReference"] is { } rn)
        {
            string r = rn.GetValueKind() == System.Text.Json.JsonValueKind.String ? rn.GetValue<string>() : "";
            reference = r is "Gt" or "Gt_dB" ? CompressionGain.Gt : r is "Gp" or "Gp_dB" ? CompressionGain.Gp
                : throw new CmcFormatException($"{f}.CompressionReference", $"'{r}' is not Gt or Gp.");
        }
        var ctype = CompressionType.Gmax;
        if (o["CompressionType"] is { } tn2)
        {
            string r = tn2.GetValueKind() == System.Text.Json.JsonValueKind.String ? tn2.GetValue<string>() : "";
            ctype = r == "Gmax" ? CompressionType.Gmax : r == "Gss" ? CompressionType.Gss
                : throw new CmcFormatException($"{f}.CompressionType", $"'{r}' is not Gmax or Gss.");
        }
        var biases = new List<(double, double)>();
        if (o["SBiases"] is { } bn)
        {
            if (bn is not JsonArray ba) throw new CmcFormatException($"{f}.SBiases", "it is not a list of [Vgs, Vds] pairs.");
            for (int i = 0; i < ba.Count; i++)
                biases.Add(ba[i] is JsonArray { Count: 2 } pair && Real(pair[0]) is { } bg && Real(pair[1]) is { } bd ? (bg, bd)
                    : throw new CmcFormatException($"{f}.SBiases[{i}]", "it is not a [Vgs, Vds] pair of numbers."));
        }
        (double, double)? band = null;
        if (o["SBand"] is { } fn)
        {
            band = fn is JsonArray { Count: 2 } fa && Real(fa[0]) is { } lo && Real(fa[1]) is { } hi && lo >= 0 && hi > lo ? (lo, hi)
                : throw new CmcFormatException($"{f}.SBand", "it is not a [low, high] pair of frequencies in Hz, low below high.");
        }
        var at = SBiasMatch.Current;
        if (o["SBiasAt"] is { } an)
        {
            string r = an.GetValueKind() == System.Text.Json.JsonValueKind.String ? an.GetValue<string>() : "";
            at = r == "Current" ? SBiasMatch.Current : r == "Voltage" ? SBiasMatch.Voltage
                : throw new CmcFormatException($"{f}.SBiasAt", $"'{r}' is not Current or Voltage.");
        }
        return new ValidationSettings
        {
            SBiases = biases,
            SBiasAt = at,
            SBand = band,
            Tolerances = t,
            DataSets = o["DataSets"] is { } d ? CurrentFitSettings.Names(d, $"{f}.DataSets") : [],
            MaxHarmonic = harm,
            Compression = compression,
            CompressionReference = reference,
            CompressionType = ctype,
        };
    }

    private static double? Real(JsonNode? n) =>
        n is JsonValue v && v.TryGetValue<double>(out double x) && double.IsFinite(x) ? x : null;

    public JsonNode ToJson()
    {
        var o = new JsonObject();
        var t = Tolerances;
        if (t != ValidationTolerances.Default)
        {
            var to = new JsonObject
            {
                ["SMedian"] = t.SMedian, ["S95"] = t.S95, ["IvRelative"] = t.IvRelative,
                ["PowerDb"] = t.PowerDb, ["EfficiencyPoints"] = t.EfficiencyPoints,
                ["AmPmDegrees"] = t.AmPmDegrees, ["ImpedanceVswr"] = t.ImpedanceVswr,
            };
            if (t.SVswr is { } sv) to["SVswr"] = sv;
            if (t.CompressionDb is { } cdb) to["CompressionDb"] = cdb;
            o["Tolerances"] = to;
        }
        if (SBiases.Count > 0) o["SBiases"] = new JsonArray([.. SBiases.Select(b => (JsonNode)new JsonArray(b.Vgs, b.Vds))]);
        if (SBand is { } sb) o["SBand"] = new JsonArray(sb.Low, sb.High);
        if (SBiasAt != SBiasMatch.Current) o["SBiasAt"] = SBiasAt.ToString();
        if (DataSets.Count > 0) o["DataSets"] = new JsonArray([.. DataSets.Select(n => (JsonNode)n)]);
        if (MaxHarmonic != 5) o["MaxHarmonic"] = MaxHarmonic;
        if (Compression != 3) o["Compression"] = Compression;
        if (CompressionReference != CompressionGain.Gt) o["CompressionReference"] = CompressionGain.Short(CompressionReference);
        if (CompressionType != CompressionType.Gmax) o["CompressionType"] = CompressionType.ToString();
        return o;
    }
}

/// <summary>One measure an item is judged by: its value, the tolerance it passes within, and the unit both are in.</summary>
public sealed record ValidationMetric(string Name, double Value, double Tolerance, string Unit);

/// <summary>
/// One item: the data set, what it compared, whether it passed, its one line, its measured-and-model DataSet and the
/// testbench it ran (empty for the pulsed item, which runs no circuit).
/// </summary>
public sealed record ValidationItem(string Set, ValidationKind Kind, bool Passed, string Line, DataSet Data, string Testbench)
{
    /// <summary>What the item ran at — bias, terminations, frequency, temperature, self-heating, solver settings — one line
    /// each, enough to reproduce it.</summary>
    public IReadOnlyList<string> Conditions { get; init; } = [];
    /// <summary>The measures it is judged by.</summary>
    public IReadOnlyList<ValidationMetric> Metrics { get; init; } = [];
    /// <summary>Its line as table cells, header and value, in the line's order and without the set or the pass mark (the
    /// report's results table gives both); empty for a kind that writes only its line.</summary>
    public IReadOnlyList<(string Header, string Value)> Cells { get; init; } = [];
    /// <summary>The points (or drive levels) the solve did not converge at, out of <see cref="Count"/>.</summary>
    public int Failed { get; init; }
    public int Count { get; init; }
    /// <summary>In a document over several sizes (MC-FAM R-mcfam-9): the size the item placed the model at and compared;
    /// null otherwise.</summary>
    public DeviceSize? Size { get; init; }
    /// <summary>Whether that size is the one held out of training — the family's figure of merit (R-mcfam-8).</summary>
    public bool HeldOut { get; init; }
    /// <summary>A large-signal item's conditions as its bench applied them — the file's own where the set states none, the
    /// gate voltage that draws a stated quiescent current — for the report's tables; null for other kinds.</summary>
    public LargeSignalConditions? Applied { get; init; }
}

/// <summary>A validation: the model it ran, every item, and a line for each set that has no item (and why).</summary>
public sealed record ValidationResult(string ModelPath, IReadOnlyList<ValidationItem> Items, IReadOnlyList<string> Notes)
{
    public bool Passed => Items.All(i => i.Passed);

    /// <summary>Every item's line, then the notes; over several sizes, one block per size — its heading, then its items —
    /// and the summary table after them (MC-FAM R-mcfam-9).</summary>
    public IReadOnlyList<string> Lines => !IsFamily ? [.. Items.Select(i => i.Line), .. Notes]
        : [.. Items.GroupBy(i => i.Size!.Key).SelectMany(g => new[] { Heading(g.First()) }.Concat(g.Select(i => "  " + i.Line))),
           .. SizeTable, .. Notes];

    /// <summary>Whether the items were placed at more than one size.</summary>
    public bool IsFamily => Items.Any(i => i.Size is not null);

    /// <summary>One row per size, smallest periphery first: each of its items' kind, set and pass mark, the held-out size
    /// marked — empty for a one-size document.</summary>
    public IReadOnlyList<string> SizeTable => [.. SizeRows.Select(r => r.Line)];

    /// <summary><see cref="SizeTable"/>'s rows with the size each is for and whether all its items passed, for a caller that
    /// files them by size rather than reading the text back.</summary>
    public IReadOnlyList<(DeviceSize Size, string Line, bool Passed)> SizeRows => !IsFamily ? []
        : [.. Items.Where(i => i.Size is not null).GroupBy(i => i.Size!.Key).OrderBy(g => g.First().Size!.Periphery)
                   .Select(g => (g.First().Size!, $"{Heading(g.First())[..^1]} {string.Join(" · ", g.Select(Cell))} {ModelValidation.Mark(g.All(i => i.Passed))}",
                                 g.All(i => i.Passed)))];

    private static string Heading(ValidationItem i) => $"{i.Size}{(i.HeldOut ? " (held out)" : "")}:";

    private static string Cell(ValidationItem i) =>
        $"{i.Kind switch { ValidationKind.SParams => "S", ValidationKind.DcIv => "DC", ValidationKind.PulsedIv => "pulsed", _ => i.Kind.ToString() }} " +
        $"{i.Set}" + (i.Metrics.Count > 0 ? $" {i.Metrics[0].Name} {i.Metrics[0].Value.ToString("G3", System.Globalization.CultureInfo.InvariantCulture)}" : "") +
        $" {ModelValidation.Mark(i.Passed)}";
}

public static class ModelValidation
{
    public const string StepName = "Validate";

    /// <summary>The folder, in the document's cache, that the current state is exported to when no .cmodel is named.</summary>
    public const string CacheFolder = "validate";

    // ── The document ──────────────────────────────────────────────────────────

    public static ValidationSettings Settings(CmcDocument doc) =>
        Step(doc)?["Settings"] is { } s ? ValidationSettings.Parse(s, $"Steps.{StepName}.Settings") : ValidationSettings.Default;

    public static void Validate(CmcDocument doc)
    {
        if (Step(doc) is not { } o) return;
        CmcExtrinsic.Only(o, $"Steps.{StepName}", ["Settings"]);
        Settings(doc);
    }

    public static CmcDocument WithSettings(CmcDocument doc, ValidationSettings settings)
    {
        var steps = doc.Steps is JsonObject s ? (JsonObject)JsonNode.Parse(s.ToJsonString())! : new JsonObject();
        steps[StepName] = new JsonObject { ["Settings"] = settings.ToJson() };
        return doc with { Steps = steps };
    }

    private static JsonObject? Step(CmcDocument doc) =>
        doc.Steps is JsonObject s && s[StepName] is { } n ? CmcExtrinsic.Obj(n, $"Steps.{StepName}") : null;

    // ── The run ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Validates <paramref name="cmodelPath"/>, or — when it is null — the document's current state, exported into its
    /// cache (<c>&lt;name&gt;.cmc-cache/validate/model.cmodel</c>, derived data) — what the window and the <c>model</c> verb
    /// call (R-mc11-4). Throws <see cref="OperationCanceledException"/> when cancelled: a cancelled validation reports
    /// nothing.
    /// </summary>
    public static ValidationResult RunFile(string cmcPath, string? cmodelPath = null, ValidationSettings? settings = null,
                                           RunControl? rc = null)
    {
        cmcPath = Path.GetFullPath(cmcPath);
        var doc = CmcFile.Read(cmcPath);
        settings ??= Settings(doc);
        var (model, data, work) = Prepare(cmcPath, doc, cmodelPath, rc);
        return Run(cmcPath, doc, data, model, settings, work, rc);
    }

    /// <summary>
    /// What a run needs before its items: the document's data, the work folder, and the model's path — <paramref name="cmodelPath"/>,
    /// or the current state exported into the work folder when it is null.
    /// </summary>
    internal static (string Model, IReadOnlyDictionary<string, NormalisedData> Data, string Work) Prepare(
        string cmcPath, CmcDocument doc, string? cmodelPath, RunControl? rc)
    {
        // The cache opens first: a rebuild swaps its whole folder, and would take a work folder made before it along.
        var data = new CmcCache(cmcPath).Open(doc, rc).Data;
        string work = Path.Combine(CmcCache.FolderFor(cmcPath), CacheFolder);
        Directory.CreateDirectory(work);
        if (cmodelPath is null)
        {
            cmodelPath = Path.Combine(work, "model.cmodel");
            var model = CmodelExport.Assemble(cmcPath, doc, work, rc: rc);
            using var buffer = new MemoryStream();
            CmodelFile.Write(model with { Symbol = null }, buffer);
            File.WriteAllBytes(cmodelPath, buffer.ToArray());
        }
        return (Path.GetFullPath(cmodelPath), data, work);
    }

    /// <summary>
    /// Validates <paramref name="cmodelPath"/> against the document's data. <paramref name="work"/> is where generated
    /// files a testbench names (a loadpull grid) are written.
    /// </summary>
    public static ValidationResult Run(string cmcPath, CmcDocument doc, IReadOnlyDictionary<string, NormalisedData> data,
                                       string cmodelPath, ValidationSettings settings, string work, RunControl? rc = null)
    {
        // A model FOLDER is a part placed by its own netlist — a device a worker evaluates, say — measured by the same benches.
        var part = Directory.Exists(cmodelPath) ? ValidationPart.Open(cmodelPath) : null;
        var model = part is null ? CmodelFile.Read(cmodelPath) : null;
        var whole = new Context(Path.GetFullPath(cmcPath), doc, data, cmodelPath, model, settings, work, rc) { Part = part };
        var items = new List<ValidationItem>();
        var notes = new List<string>();
        if (part is not null)
            notes.Add($"The model is the part {part.Cell}, placed at the device plane by its own netlist: what reads a composed model's own " +
                      "equations — data at the intrinsic plane, pulsed I–V — is not validated." +
                      (part.HasN && part.HasW ? "" : $" It declares no {(part.HasN ? "W" : part.HasW ? "N" : "N or W")}, so it is placed at its own size there."));
        // The charges, the C–V slices and every intrinsic-plane comparison de-embed the data with the DOCUMENT's network; a
        // model exported from a refit network read against a document still holding the old one reads Red there while its
        // S is Green (review 7). Said, so nobody refits charges that were never wrong.
        if (model is not null && NetworkDiffers(cmcPath, doc, model))
            notes.Add("The model's extrinsic network is not the document's: the Charge and C–V sections de-embed the data with the " +
                      "document's network, so they compare the model with data its own network would not give. Validate against " +
                      "the document the model was exported from.");
        var sets = settings.DataSets.Count == 0 ? doc.DataSets
            : [.. settings.DataSets.Select(n => doc.DataSets.FirstOrDefault(s => s.Name == n)
                                                ?? throw new ModelingException(StepName, $"there is no data set '{n}'."))];
        // MC-FAM R-mcfam-9: over several sizes each set is validated at its own size — the model placed at that N × W —
        // and a set whose points are at several sizes once per size, the others' points left out.
        bool family = DeviceSizes.IsFamily(doc, data);
        var held = family ? DeviceSizes.HeldOut(doc, data) : null;
        var runs = new List<(CmcDataSet Set, Context Ctx, DeviceSize? Size)>();
        foreach (var set in sets)
        {
            if (!family) { runs.Add((set, whole, null)); continue; }
            var sizes = data.TryGetValue(set.Name, out var nd0)
                ? nd0.Points.Select(p => DeviceSizes.Of(doc, set, p)).OfType<DeviceSize>().DistinctBy(z => z.Key).ToList()
                : [.. new[] { DeviceSizes.Of(doc, set) }.OfType<DeviceSize>()];
            foreach (var z in sizes)
            {
                var ctxAt = whole with { At = z };
                var named = set;
                if (sizes.Count > 1 && nd0 is not null)
                {
                    named = set with { Name = $"{set.Name}@{z.Key}" };
                    var only = nd0.WithPoints([.. nd0.Points.Select(p => DeviceSizes.Of(doc, set, p) is { } pz && pz.Same(z) ? p : p with { Excluded = true })]);
                    var d2 = new Dictionary<string, NormalisedData>(data, StringComparer.Ordinal) { [named.Name] = only };
                    ctxAt = ctxAt with { Data = d2, Doc = doc with { DataSets = [.. doc.DataSets, named] } };
                }
                runs.Add((named, ctxAt, z));
            }
        }
        foreach (var (set, ctx, size) in runs)
        {
            rc?.ThrowIfCancellationRequested();
            try
            {
                var item = set.Kind switch
                {
                    DataSetKind.SParams => SParams(ctx, set),
                    DataSetKind.DcIv => Dc(ctx, set),
                    DataSetKind.SimulatedTables when data.TryGetValue(set.Name, out var nd) && nd.Points.Any(p => double.IsFinite(p.Id)) => Dc(ctx, set),
                    DataSetKind.PulsedIv => Pulsed(ctx, set),
                    DataSetKind.LargeSignal => set.Conditions.LargeSignal!.Measurement switch
                    {
                        LargeSignalMeasurement.PowerSweep => PowerSweep(ctx, set),
                        LargeSignalMeasurement.TwoTone => TwoTone(ctx, set),
                        _ => Loadpull(ctx, set),
                    },
                    _ => null,
                };
                if (item is null) notes.Add($"{set.Name}: {set.Kind} data is not validated.");
                else items.Add(size is null ? item : item with { Size = size, HeldOut = held is not null && size.Same(held) });
            }
            // A refusal naming the set itself drops its own "name: " prefix, so the note names the set once.
            catch (ModelingException ex)
            {
                string why = ex.Input == set.Name && ex.Message.StartsWith($"{set.Name}: ", StringComparison.Ordinal)
                    ? ex.Message[(set.Name.Length + 2)..] : ex.Message;
                notes.Add($"{set.Name}: not validated — {why}");
            }
            // A part's device worker that refuses one set refuses every set (a missing parameter, a library it cannot
            // load): the run is refused with the worker's own sentence. A parallel sweep hands it back wrapped.
            catch (Exception ex) when (WorkerRefusal(ex) is { } refusal)
            {
                throw new ModelingException("model validate", refusal.Message);
            }
        }
        return new ValidationResult(cmodelPath, items, notes);
    }

    /// <summary>Every item's testbench written beside the <c>.cmc</c> as <c>&lt;name&gt;.validate.&lt;set&gt;.cnl</c> —
    /// "show testbench" (R-mc11-4). Returns the paths.</summary>
    public static IReadOnlyList<string> WriteTestbenches(string cmcPath, ValidationResult result)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(cmcPath))!, stem = Path.GetFileNameWithoutExtension(cmcPath);
        var paths = new List<string>();
        foreach (var item in result.Items.Where(i => i.Testbench.Length > 0))
        {
            string path = Path.Combine(dir, $"{stem}.validate.{Safe(item.Set)}.cnl");
            File.WriteAllText(path, item.Testbench);
            paths.Add(path);
        }
        return paths;
    }

    private static string Safe(string name) => string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));

    /// <summary>Whether <paramref name="model"/>'s extrinsic network differs from the one <paramref name="doc"/> would export;
    /// false when the document's cannot be built (the validation then says what is wrong on its own).</summary>
    internal static bool NetworkDiffers(string cmcPath, CmcDocument doc, ComposedModel model)
    {
        try { return CmodelExport.Network(Path.GetDirectoryName(Path.GetFullPath(cmcPath))!, doc).Netlist != model.Network.Netlist; }
        catch (Exception ex) when (ex is IOException or ModelingException or UnauthorizedAccessException) { return false; }
    }

    internal sealed record Context(string CmcPath, CmcDocument Doc, IReadOnlyDictionary<string, NormalisedData> Data,
                                   string ModelPath, ComposedModel? Composed, ValidationSettings Settings, string Work, RunControl? Rc)
    {
        public string Dir => Path.GetDirectoryName(CmcPath)!;

        /// <summary>The model part validated in place of a composed model, or null (a <c>.cmodel</c>).</summary>
        public ValidationPart? Part { get; init; }

        /// <summary>The composed model; refused for a model part, which an item reading a model's own equations cannot use.</summary>
        public ComposedModel Model => Composed ?? throw new ModelingException(StepName,
            "this needs a composed model's own equations, and the model validated is a part placed by its netlist.");
        /// <summary>In a document over several sizes, the size this item places the model at (MC-FAM R-mcfam-9).</summary>
        public DeviceSize? At { get; init; }

        /// <summary>The device validated: the item's size in a family; else the DOCUMENT's periphery, which is the measured
        /// device's, when it has one — so a family model validated against another size's data is placed at that size (PK-6
        /// R-pk6-1) — else the model's.</summary>
        public int N => At?.Fingers ?? Doc.BasePeriphery?.Fingers ?? Composed?.BasePeriphery.Fingers ?? 1;

        /// <summary>The unit width placed, metres, or null when it is the model's own W0.</summary>
        public double? W => (At?.UnitWidth ?? (Doc.BasePeriphery is { } bp ? CmodelFile.UnitWidthMetres(bp.UnitWidth) : null)) is { } w
                            && CmodelFile.UnitWidthMetres(Model.BasePeriphery.UnitWidth) is { } w0 && Math.Abs(w / w0 - 1) > 1e-12 ? w : null;
        /// <summary>The unit width placed over the model's W0.</summary>
        public double WidthRatio => W is { } w ? w / CmodelFile.UnitWidthMetres(Model.BasePeriphery.UnitWidth)!.Value : 1.0;

        /// <summary>The model's width offset over its unit width, ΔW / W0.</summary>
        public double OffsetRatio => Model.BasePeriphery.WidthOffset is null ? 0.0
            : Model.BasePeriphery.WidthOffsetMetres / (CmodelFile.UnitWidthMetres(Model.BasePeriphery.UnitWidth) ?? double.NaN);

        /// <summary>The composed model's network as the drain-side two-port, at the size placed.</summary>
        public C2[] DrainTwoPort(double f0, int maxHarmonic) => CircuitRF.Harmonica.ComposedClassLoads.DrainTwoPort(
            ComposedNetworkTemplate.Build(Model), N, Model.BasePeriphery.Fingers, 1.0, f0, maxHarmonic, WidthRatio, OffsetRatio);
        public ValidationTolerances Tol => Settings.Tolerances;
        private IntrinsicResult? _intrinsic;
        public IntrinsicResult Intrinsic => _intrinsic ??= new IntrinsicExtraction(CmcPath).Run(Doc, Data, rc: Rc);
        public string Device(bool intrinsic, string g, string d, string s = "0") => Part is { } part
            ? intrinsic
                ? throw new ModelingException(StepName, "the data is stated at the intrinsic plane, and a model part is placed at the device plane by its netlist.")
                : ValidationBench.Device(part, At?.Fingers ?? Doc.BasePeriphery?.Fingers, g, d, s,
                                         At?.UnitWidth ?? (Doc.BasePeriphery is { } bp ? CmodelFile.UnitWidthMetres(bp.UnitWidth) : null))
            : ValidationBench.Device(ModelPath, N, intrinsic, g, d, s, w: W);
    }

    private static NormalisedData DataOf(Context ctx, CmcDataSet set) =>
        ctx.Data.TryGetValue(set.Name, out var nd) ? nd : throw new ModelingException(set.Name, "its data did not import.");

    /// <summary>The set's points at the device plane: the bias moved through the bias path and the pads (MC-4's own
    /// re-referencing with no network), and whether the set is stated at the intrinsic plane.</summary>
    internal static (double[] Vgs, double[] Vds, bool Intrinsic) DevicePlane(Context ctx, CmcDataSet set, NormalisedData nd)
    {
        var plane = set.Conditions.ReferencePlane ?? ReferencePlane.Probe;
        var pads = PadDeembedding.Load(CmcExtrinsic.Pads(ctx.Doc), ctx.Dir);
        bool beforePads = plane is ReferencePlane.Instrument or ReferencePlane.Probe;
        var (vgs, vds) = IntrinsicExtraction.ReReference(set, nd, beforePads ? pads.DcDrop() : null, DcTransfer.Identity,
                                                         beforePads && pads.DcNeedsCurrents, []);
        return (vgs, vds, plane == ReferencePlane.Intrinsic);
    }

    private static double AmbientOf(CmcDataSet set, BiasPoint p) =>
        double.IsFinite(p.AmbientC) ? p.AmbientC : set.Conditions.AmbientC ?? 25.0;

    private static ParallelOptions Parallel(Context ctx) =>
        new() { CancellationToken = ctx.Rc?.Token ?? CancellationToken.None, MaxDegreeOfParallelism = Environment.ProcessorCount };

    private static (Core.Design.Library Lib, Core.Design.TestBench Tb) Read(string cnl) => new CnlReader().Read(cnl);

    // ── S-parameters ──────────────────────────────────────────────────────────

    private static ValidationItem SParams(Context ctx, CmcDataSet set)
    {
        var nd = DataOf(ctx, set);
        if (nd.S is null || nd.Ports != 2) throw new ModelingException(set.Name, "it holds no 2-port S-parameters.");
        var (vgs, vds, intrinsic) = DevicePlane(ctx, set, nd);
        double[] f = nd.FrequenciesHz!;
        var points = Enumerable.Range(0, nd.Count).Where(k => !nd.Points[k].Excluded).ToArray();
        if (points.Length == 0) throw new ModelingException(set.Name, "every bias point is excluded.");
        points = SelectedBiases(ctx, set, nd, points);
        ctx.Rc?.BeginStage($"Validating S of {set.Name}", points.Length);

        int nf = f.Length;
        var model = new Complex[nd.Count * nf * 4];
        // R-mccg-7: a set is compared in the configuration it was measured in; the data is never converted.
        var measuredAs = set.Conditions.MeasuredAs;
        if (measuredAs == MeasuredConfiguration.CommonDrain) throw new ModelingException(set.Name, TerminalConfiguration.CommonDrainRefusal);
        string device = measuredAs == MeasuredConfiguration.CommonGate ? ctx.Device(intrinsic, "0", "d", "s") : ctx.Device(intrinsic, "g", "d");
        // The model's gate voltage at each point: the one that draws the drain current the S data recorded there, or the
        // data's own (SBiasAt).
        var (vgsAt, matched) = CurrentMatched(ctx, set, nd, points, vgs, vds, measuredAs, ctx.Device(intrinsic, "g", "d"));
        System.Threading.Tasks.Parallel.ForEach(points, Parallel(ctx), k =>
        {
            var p = nd.Points[k];
            var (lib, tb) = Read(ValidationBench.SParams(set.Name, device, AmbientOf(set, p), vgsAt[k], vds[k], f, nd.Z0, measuredAs));
            using var nl = new Elaborator(lib).Elaborate(tb);
            var s = SParameterEngine.Run(nl, lib, tb, null, f, HbCircuitRun.Settings())["S"];
            for (int q = 0; q < nf; q++)
                for (int i = 0; i < 2; i++)
                    for (int j = 0; j < 2; j++)
                        model[(k * nf + q) * 4 + i * 2 + j] = (Complex)s[q, i, j];
            ctx.Rc?.TickStage();
        });
        ctx.Rc?.ThrowIfCancellationRequested();

        // Back to the measurement plane: the same pads the data was de-embedded through.
        var plane = set.Conditions.ReferencePlane ?? ReferencePlane.Probe;
        var modelData = new NormalisedData { Points = nd.Points, Ports = 2, FrequenciesHz = f, S = model, Z0 = nd.Z0 };
        if (plane is ReferencePlane.Instrument or ReferencePlane.Probe)
            modelData = PadDeembedding.Load(CmcExtrinsic.Pads(ctx.Doc), ctx.Dir).Embed(modelData, set.Name, ctx.Rc);

        // The band each entry is judged over (R-pk5a-7): the settings' SBand for every entry; else S21 and S12 below the
        // set's measured fT and S11 and S22 below ReflectionFtShare of it — above, a designer does not lean on the model's
        // small-signal S, so it is plotted, not graded; every frequency when the set shows no fT (a switch, a cold FET).
        double ft = measuredAs == MeasuredConfiguration.CommonSource ? MeasuredFt(nd, points) : double.NaN;
        double fHiTransfer = ctx.Settings.SBand is { } sb0 ? sb0.High : double.IsFinite(ft) ? ft : double.PositiveInfinity;
        double fHiReflection = ctx.Settings.SBand is { } sb1 ? sb1.High : double.IsFinite(ft) ? ReflectionFtShare * ft : double.PositiveInfinity;
        double fLo = ctx.Settings.SBand?.Low ?? 0;
        bool Judged(int q, int e) => f[q] >= fLo && f[q] <= (e is 0 or 3 ? fHiReflection : fHiTransfer);
        var band = Enumerable.Range(0, nf).Where(q => Judged(q, 1)).ToArray();
        if (band.Length == 0)
            throw new ModelingException(set.Name, $"no frequency of the data ({GHz(f[0])} – {GHz(f[^1])} GHz) is inside the validation's SBand.");
        int reflections = Enumerable.Range(0, nf).Count(q => Judged(q, 0));

        // Each entry's error: |ΔS|, relative to |S| where the measured entry is larger than 1 — a fixed 0.01 on an S21 of 8
        // is a 0.1 % tolerance, finer than the measurement repeats, and S21's low band then decided every grade.
        var all = new List<double>();
        var vswr11 = new List<double>();
        var vswr22 = new List<double>();
        var lossless11 = new List<double>();
        var lossless22 = new List<double>();
        var perBias = Enumerable.Repeat(double.NaN, nd.Count).ToArray();
        foreach (int k in points)
        {
            double ss = 0;
            int count = 0;
            for (int q = 0; q < nf; q++)
            {
                int o = (k * nf + q) * 4;
                for (int e = 0; e < 4; e++)
                {
                    if (!Judged(q, e)) continue;
                    double d = Complex.Abs(modelData.S![o + e] - nd.S[o + e]) / Math.Max(1, Complex.Abs(nd.S[o + e]));
                    all.Add(d);
                    ss += d * d;
                    count++;
                }
                if (!Judged(q, 0)) continue;
                // The complex VSWR between the two answers, the repository's rule for comparing reflections.
                // A near-lossless one is kept apart: between two reflections at the Smith chart's edge it is the ratio of
                // two small resistances, and one cold bias would decide the largest.
                (Complex.Abs(nd.S[o]) > NearLossless ? lossless11 : vswr11).Add(Between(nd.S[o], modelData.S![o]));
                (Complex.Abs(nd.S[o + 3]) > NearLossless ? lossless22 : vswr22).Add(Between(nd.S[o + 3], modelData.S![o + 3]));
            }
            perBias[k] = count > 0 ? Math.Sqrt(ss / count) : double.NaN;
        }
        all.Sort();
        double median = Quantile(all, 0.5), p95 = Quantile(all, 0.95);
        bool pass = median <= ctx.Tol.SMedian && p95 <= ctx.Tol.S95;
        double Worst(List<double> v) => v.Count == 0 ? double.NaN : v.Any(x => !double.IsFinite(x)) ? double.PositiveInfinity : v.Max();
        // Every reflection near-lossless (a switch held off): nothing else to grade, so those are.
        if (vswr11.Count == 0) (vswr11, lossless11) = (lossless11, []);
        if (vswr22.Count == 0) (vswr22, lossless22) = (lossless22, []);
        vswr11.Sort(); vswr22.Sort();
        double max11 = Worst(vswr11), max22 = Worst(vswr22);
        double vswrTol = ctx.Tol.SVswr ?? double.NaN;
        if (ctx.Tol.SVswr is { } sv) pass &= max11 <= sv && max22 <= sv;

        var point = PointAxis(nd);
        // i and j, not two axes called "port": a Data Display slice binds to an axis by NAME, so two of one name pin together.
        Axis Port(string name) => new(name, [1, 2], "port");
        var freq = new Axis("freq", f, "Hz");
        var ds = new DataSet();
        ds.Add("S.meas", new DataCube([point, freq, Port("i"), Port("j")], nd.S));
        ds.Add("S.model", new DataCube([point, freq, Port("i"), Port("j")], modelData.S!));
        ds.Add("dS", new DataCube([point], perBias));
        ds.Add("Vgs", new DataCube([point], [.. nd.Points.Select(p => p.Vgs)]));
        ds.Add("Vds", new DataCube([point], [.. nd.Points.Select(p => p.Vds)]));
        // The model's own gate voltage where it was moved to the measured current, the data's elsewhere (the plots name it).
        ds.Add("Vgs.model", new DataCube([point], [.. Enumerable.Range(0, nd.Count).Select(k => matched[k] ? nd.Points[k].Vgs + (vgsAt[k] - vgs[k]) : nd.Points[k].Vgs)]));
        string line = $"S {set.Name}{(measuredAs == MeasuredConfiguration.CommonSource ? "" : $" ({TerminalConfiguration.Spelling(measuredAs)})")}: S error median {G(median)}, 95 % {G(p95)} · VSWR S11 median {G(Quantile(vswr11, 0.5))}, " +
                      $"max {G(max11)} · S22 median {G(Quantile(vswr22, 0.5))}, max {G(max22)}" +
                      (lossless11.Count + lossless22.Count == 0 ? ""
                          : $" · |S| above {G(NearLossless)}, apart: " + string.Join(", ",
                              new[] { ("S11", lossless11), ("S22", lossless22) }.Where(x => x.Item2.Count > 0)
                                  .Select(x => $"{x.Item1} max {G(Worst(x.Item2))} over {x.Item2.Count}"))) +
                      $" {Mark(pass)}";
        int k0 = points[0];
        var ambient = points.Select(k => AmbientOf(set, nd.Points[k])).ToList();
        return new ValidationItem(set.Name, ValidationKind.SParams, pass, line, ds,
            ValidationBench.SParams(set.Name, device, AmbientOf(set, nd.Points[k0]), vgsAt[k0], vds[k0], f, nd.Z0, measuredAs))
        {
            Cells =
            [
                ("S error median", G(median)), ("S error 95 %", G(p95)),
                ("S11 VSWR median", G(Quantile(vswr11, 0.5))), ("S11 VSWR max", G(max11)),
                ("S22 VSWR median", G(Quantile(vswr22, 0.5))), ("S22 VSWR max", G(max22)),
                ("|S| > " + G(NearLossless) + ": S11 VSWR max", lossless11.Count > 0 ? $"{G(Worst(lossless11))} ({lossless11.Count})" : "—"),
                ("|S| > " + G(NearLossless) + ": S22 VSWR max", lossless22.Count > 0 ? $"{G(Worst(lossless22))} ({lossless22.Count})" : "—"),
            ],
            Conditions =
            [
                Biases(points.Length, points.Select(k => vgs[k]), points.Select(k => vds[k]), intrinsic ? "intrinsic" : "device"),
                MatchedText(points, vgs, vgsAt, matched, measuredAs),
                $"Frequency: {GHz(f[0])} – {GHz(f[^1])} GHz, {nf} point(s); " + (ctx.Settings.SBand is not null
                    ? $"every entry graded at {band.Length} point(s) of the data's {nf}, {GHz(f[band[0]])} – {GHz(f[band[^1]])} GHz, the validation's SBand"
                    : double.IsFinite(ft)
                        ? $"graded: S21 and S12 up to {GHz(Math.Min(ft, f[^1]))} GHz (the measured fT is {GHz(ft)} GHz), S11 and S22 up to " +
                          $"{GHz(Math.Min(ReflectionFtShare * ft, f[^1]))} GHz (fT × {G(ReflectionFtShare)}); above, plotted, not graded"
                        : "every frequency graded (the data shows no fT)") +
                (reflections == 0 ? "; no S11 or S22 point is graded" : ""),
                "Error: |ΔS| per entry, relative to |S| where the measured entry is larger than 1 (S21 in gain), so a gain entry is judged by its relative error",
                $"Ports: {G(nd.Z0)} Ω, bias through ideal tees (1 H, 1 F)" +
                (plane is ReferencePlane.Instrument or ReferencePlane.Probe ? $"; the model's S re-embedded in the pads to the {Plane(plane)} plane" : ""),
                Ambient(ctx, ambient),
                "Solver: linear S-parameters at the DC operating point of each bias",
            ],
            Metrics =
            [
                new("S error median", median, ctx.Tol.SMedian, ""), new("S error 95th percentile", p95, ctx.Tol.S95, ""),
                new("S11 VSWR max", max11, vswrTol, ""), new("S22 VSWR max", max22, vswrTol, ""),
                .. lossless11.Count > 0 ? [new ValidationMetric($"S11 VSWR max, |S| above {G(NearLossless)}", Worst(lossless11), double.NaN, "")] : (ValidationMetric[])[],
                .. lossless22.Count > 0 ? [new ValidationMetric($"S22 VSWR max, |S| above {G(NearLossless)}", Worst(lossless22), double.NaN, "")] : (ValidationMetric[])[],
            ],
            Count = points.Length,
        };
    }

    /// <summary>
    /// The S points the item is judged at (R-pk5a-7): every one, or each of the settings' SBiases, matched to the data's own
    /// bias within 1 mV. A stated bias the data does not hold is a refusal naming the nearest it does.
    /// </summary>
    /// <summary>The share of the measured fT up to which an S item grades S11 and S22 (S21 and S12 to fT itself).</summary>
    public const double ReflectionFtShare = 0.5;
    /// <summary>An S point is moved to its recorded drain current only above this share of the set's largest — below it the
    /// recorded current is leakage, and no bias reproduces it.</summary>
    internal const double MatchFloor = 1e-3;
    /// <summary>The furthest an S point's gate voltage is moved to draw its recorded current, V; a larger move is not a
    /// threshold drift, so the point stays at its own Vgs and the conditions say so.</summary>
    internal const double MatchMaxShift = 0.25;

    /// <summary>
    /// The device's fT as the S data measures it, Hz: at each point with current gain (|h21| ≥ 10 at the bottom of the band),
    /// the median of |h21|·f over the frequencies where |h21| is 2 to 10 — the −20 dB/decade the short-circuit current gain
    /// falls along — and over the points, the median of the three highest. NaN when no point has the gain.
    /// </summary>
    internal static double MeasuredFt(NormalisedData nd, IReadOnlyList<int> points)
    {
        double[] f = nd.FrequenciesHz!;
        int nf = f.Length;
        var fts = new List<double>();
        foreach (int k in points)
        {
            double H(int q)
            {
                int o = (k * nf + q) * 4;
                Complex s11 = nd.S![o], s12 = nd.S[o + 1], s21 = nd.S[o + 2], s22 = nd.S[o + 3];
                return Complex.Abs(-2 * s21 / ((1 - s11) * (1 + s22) + s12 * s21));
            }
            if (!(H(0) >= 10)) continue;
            var x = new List<double>();
            for (int q = 0; q < nf; q++)
                if (H(q) is var h && h >= 2 && h <= 10) x.Add(h * f[q]);
            if (x.Count < 2) continue;
            x.Sort();
            fts.Add(Quantile(x, 0.5));
        }
        if (fts.Count == 0) return double.NaN;
        fts.Sort();
        return Quantile(fts.TakeLast(3).ToList(), 0.5);
    }

    /// <summary>
    /// Each S point's model gate voltage (<see cref="ValidationSettings.SBiasAt"/>): with Current, the one at which a DC solve
    /// of the model draws the drain current the data recorded at that bias, found within <see cref="MatchMaxShift"/> of the
    /// data's own; the data's own where the setting is Voltage, the set was not measured common source, the point records
    /// no current or only leakage, or no gate voltage that near draws it.
    /// </summary>
    private static (double[] VgsAt, bool[] Matched) CurrentMatched(Context ctx, CmcDataSet set, NormalisedData nd, int[] points,
                                                                   double[] vgs, double[] vds, MeasuredConfiguration measuredAs, string device)
    {
        var at = (double[])vgs.Clone();
        var matched = new bool[nd.Count];
        if (ctx.Settings.SBiasAt != SBiasMatch.Current || measuredAs != MeasuredConfiguration.CommonSource) return (at, matched);
        var recorded = points.Where(k => double.IsFinite(nd.Points[k].Id)).ToArray();
        if (recorded.Length == 0) return (at, matched);
        double floor = MatchFloor * recorded.Max(k => Math.Abs(nd.Points[k].Id));
        System.Threading.Tasks.Parallel.ForEach(recorded.Where(k => Math.Abs(nd.Points[k].Id) >= floor && Math.Abs(vds[k]) > 1e-6),
                                                Parallel(ctx), k =>
        {
            if (GateVoltageFor(device, AmbientOf(set, nd.Points[k]), vds[k], nd.Points[k].Id, vgs[k], MatchMaxShift, set.Name) is not { } v) return;
            at[k] = v;
            matched[k] = true;
        });
        ctx.Rc?.ThrowIfCancellationRequested();
        return (at, matched);
    }

    /// <summary>
    /// The gate voltage, within <paramref name="window"/> of <paramref name="guess"/>, at which <paramref name="device"/> (on
    /// g, d) draws <paramref name="id"/> at <paramref name="vds"/> in a DC solve at <paramref name="ambientC"/>; null when no
    /// voltage in the window does. Drain current rises with gate voltage: bracket within the window, then bisect to 0.1 mV.
    /// </summary>
    internal static double? GateVoltageFor(string device, double ambientC, double vds, double id, double guess, double window, string set = "bias")
    {
        var settings = HbCircuitRun.Settings();
        double F(double v)
        {
            var (lib, tb) = Read(ValidationBench.Dc(set, device, ambientC, v, vds));
            using var nl = new Elaborator(lib).Elaborate(tb);
            var r = NonlinearDcEngine.Run(nl, settings);
            return r.Converged ? r.ProbeCurrents["IPD"] - id : double.NaN;
        }
        double lo = guess - window, hi = guess + window;
        if (!(F(lo) <= 0 && F(hi) >= 0)) return null;
        for (int n = 0; n < 30 && hi - lo > 1e-4; n++)
        {
            double mid = 0.5 * (lo + hi), fm = F(mid);
            if (!double.IsFinite(fm)) return null;
            if (fm <= 0) lo = mid; else hi = mid;
        }
        return 0.5 * (lo + hi);
    }

    /// <summary>The condition line saying where the model's gate voltage was moved to the measured current, and how far.</summary>
    private static string MatchedText(int[] points, double[] vgs, double[] at, bool[] matched, MeasuredConfiguration measuredAs)
    {
        if (measuredAs != MeasuredConfiguration.CommonSource) return "Bias: the model at the data's gate voltage (not measured common source)";
        var moved = points.Where(k => matched[k]).Select(k => at[k] - vgs[k]).ToList();
        if (moved.Count == 0) return "Bias: the model at the data's gate voltage (no recorded drain current to match)";
        var abs = moved.Select(Math.Abs).Order().ToList();
        int big = moved.Select((d, i) => (d, i)).MaxBy(x => Math.Abs(x.d)).i;
        int kBig = points.Where(k => matched[k]).ElementAt(big);
        return $"Bias: the model at the drain current the S data recorded (same Idq, not same Vgs) at {moved.Count} of {points.Length} point(s) — " +
               $"its gate voltage moved by a median {G(1e3 * Quantile(abs, 0.5))} mV, at most {G(1e3 * moved[big])} mV (at Vgs {G(vgs[kBig])} V); " +
               "the rest at the data's gate voltage (leakage only, or no gate voltage within " + $"{G(1e3 * MatchMaxShift)} mV draws it)";
    }

    private static int[] SelectedBiases(Context ctx, CmcDataSet set, NormalisedData nd, int[] points)
    {
        if (ctx.Settings.SBiases.Count == 0) return points;
        var chosen = new List<int>();
        foreach (var (g, d) in ctx.Settings.SBiases)
        {
            int best = points.MinBy(k => Math.Abs(nd.Points[k].Vgs - g) + Math.Abs(nd.Points[k].Vds - d));
            var p = nd.Points[best];
            if (Math.Abs(p.Vgs - g) > 1e-3 || Math.Abs(p.Vds - d) > 1e-3)
                throw new ModelingException(set.Name, $"it holds no S at Vgs {G(g)} V, Vds {G(d)} V (the validation's SBiases); " +
                                                      $"the nearest is Vgs {G(p.Vgs)} V, Vds {G(p.Vds)} V.");
            if (!chosen.Contains(best)) chosen.Add(best);
        }
        return [.. chosen.Order()];
    }

    // ── DC I–V ────────────────────────────────────────────────────────────────

    /// <summary>The device worker's refusal inside <paramref name="ex"/>, directly or as a parallel sweep wraps it.</summary>
    private static Core.Devices.External.ExternalDeviceException? WorkerRefusal(Exception ex) =>
        ex as Core.Devices.External.ExternalDeviceException ??
        (ex as AggregateException)?.Flatten().InnerExceptions.OfType<Core.Devices.External.ExternalDeviceException>().FirstOrDefault();

    private static ValidationItem Dc(Context ctx, CmcDataSet set)
    {
        var nd = DataOf(ctx, set);
        var (vgs, vds, intrinsic) = DevicePlane(ctx, set, nd);
        var points = Enumerable.Range(0, nd.Count).Where(k => !nd.Points[k].Excluded && double.IsFinite(nd.Points[k].Id)).ToArray();
        if (points.Length == 0) throw new ModelingException(set.Name, "it has no point with a drain current.");
        ctx.Rc?.BeginStage($"Validating DC of {set.Name}", points.Length);

        string device = ctx.Device(intrinsic, "g", "d");
        var id = Enumerable.Repeat(double.NaN, nd.Count).ToArray();
        var ig = Enumerable.Repeat(double.NaN, nd.Count).ToArray();
        var settings = HbCircuitRun.Settings();
        System.Threading.Tasks.Parallel.ForEach(points, Parallel(ctx), k =>
        {
            var (lib, tb) = Read(ValidationBench.Dc(set.Name, device, AmbientOf(set, nd.Points[k]), vgs[k], vds[k]));
            using var nl = new Elaborator(lib).Elaborate(tb);
            var r = NonlinearDcEngine.Run(nl, settings);
            if (r.Converged) (ig[k], id[k]) = (r.ProbeCurrents["IPG"], r.ProbeCurrents["IPD"]);
            ctx.Rc?.TickStage();
        });
        ctx.Rc?.ThrowIfCancellationRequested();

        var (rms, rel, n) = Error(points.Select(k => (nd.Points[k].Id, id[k])));
        int failed = points.Length - n;
        var worst = WorstLine(set, nd, points, id);
        bool pass = failed == 0 && rel <= ctx.Tol.IvRelative && !(worst?.Relative > ctx.Tol.IvRelative);

        var point = PointAxis(nd);
        var ds = new DataSet();
        ds.Add("Vgs", new DataCube([point], [.. nd.Points.Select(p => p.Vgs)]));
        ds.Add("Vds", new DataCube([point], [.. nd.Points.Select(p => p.Vds)]));
        ds.Add("Id.meas", new DataCube([point], [.. nd.Points.Select(p => p.Id)]));
        ds.Add("Id.model", new DataCube([point], id));
        ds.Add("Ig.meas", new DataCube([point], [.. nd.Points.Select(p => p.Ig)]));
        ds.Add("Ig.model", new DataCube([point], ig));
        ds.Add("T", new DataCube([point], [.. nd.Points.Select(p => AmbientOf(set, p))]));
        string line = $"DC {set.Name}: Id RMS {Pct(rel)} of range" +
                      (worst is { } w ? $", {Pct(w.Relative)} on the worst line ({w.Name})" : "") +
                      (failed > 0 ? $", {failed} point(s) did not converge" : "") + $" {Mark(pass)}";
        int k0 = points[0];
        return new ValidationItem(set.Name, ValidationKind.DcIv, pass, line, ds,
            ValidationBench.Dc(set.Name, device, AmbientOf(set, nd.Points[k0]), vgs[k0], vds[k0]))
        {
            Cells =
            [
                ("Id RMS (% of range)", Pct(rel).Replace(" %", "")),
                ("Worst line (% of range)", worst is { } wc ? Pct(wc.Relative).Replace(" %", "") : "—"),
                ("Worst line at", worst is { } wa ? wa.Name : "—"),
                ("Not converged", failed > 0 ? $"{failed}" : "—"),
            ],
            Conditions =
            [
                Biases(points.Length, points.Select(k => vgs[k]), points.Select(k => vds[k]), intrinsic ? "intrinsic" : "device"),
                Ambient(ctx, points.Select(k => AmbientOf(set, nd.Points[k]))),
                $"Solver: DC Newton, residual tolerance {G(settings.NonlinearAbsTol)}, at most {settings.NonlinearMaxIter} iterations",
            ],
            Metrics = worst is { } wl
                ? [new("Id RMS error", 100 * rel, 100 * ctx.Tol.IvRelative, "% of range"),
                   new($"Id RMS error on the worst line ({wl.Name})", 100 * wl.Relative, 100 * ctx.Tol.IvRelative, "% of range")]
                : [new("Id RMS error", 100 * rel, 100 * ctx.Tol.IvRelative, "% of range")],
            Failed = failed, Count = points.Length,
        };
    }

    /// <summary>The fewest points a line needs to be scored on its own.</summary>
    internal const int LinePoints = 3;

    /// <summary>
    /// The measured line the model misses most: the points sharing the voltage the set steps (Vds, or Vgs when it takes fewer
    /// values) at one temperature, each line's RMS error as a fraction of the WHOLE set's range — so a line is held to the
    /// set's tolerance, and a pinched-off line whose own range is noise is not. One line among seventeen can be 50 mA out on
    /// a 400 mA set while the overall RMS still reads 2 %. Null with fewer than two lines.
    /// </summary>
    internal static (string Name, double Relative)? WorstLine(CmcDataSet set, NormalisedData nd, IReadOnlyList<int> points, double[] model)
    {
        var ok = points.Where(k => double.IsFinite(model[k])).ToArray();
        if (ok.Length == 0) return null;
        double range = ok.Max(k => nd.Points[k].Id) - ok.Min(k => nd.Points[k].Id);
        if (!(range > 0)) return null;
        int Count(Func<BiasPoint, double> v) => ok.Select(k => Math.Round(v(nd.Points[k]), 3)).Distinct().Count();
        bool byVds = Count(p => p.Vds) <= Count(p => p.Vgs);
        var lines = ok.GroupBy(k => (V: Math.Round(byVds ? nd.Points[k].Vds : nd.Points[k].Vgs, 3), T: Math.Round(AmbientOf(set, nd.Points[k]), 1)))
                      .Where(g => g.Count() >= LinePoints).ToList();
        if (lines.Count < 2) return null;
        var worst = lines.Select(g => (g.Key, Rms: Math.Sqrt(g.Average(k => (model[k] - nd.Points[k].Id) * (model[k] - nd.Points[k].Id)))))
                         .MaxBy(x => x.Rms);
        bool oneT = lines.Select(g => g.Key.T).Distinct().Count() == 1;
        string name = $"{(byVds ? "Vds" : "Vgs")} {G(worst.Key.V)} V" + (oneT ? "" : $", {G(worst.Key.T)} °C");
        return (name, worst.Rms / range);
    }

    // ── Pulsed I–V ────────────────────────────────────────────────────────────

    private static ValidationItem Pulsed(Context ctx, CmcDataSet set)
    {
        ctx.Rc?.BeginStage($"Validating pulsed I–V of {set.Name}", 1);
        var report = new List<string>();
        var settings = CurrentFit.Settings(ctx.Doc) with { DataSets = [set.Name] };
        var ip = CurrentFit.Gather(ctx.Doc, ctx.Data, ctx.Intrinsic, settings, report, ThermalFit.Heating(ctx.Doc));
        var program = ComposedCoreProgram.Compile(ctx.Model, "validation");
        Span<double> s = stackalloc double[RuntimeEvaluator.MaxInputs], g = stackalloc double[RuntimeEvaluator.MaxInputs];
        int nTrap = program.Traps?.States.Count ?? 0;
        var model = new double[ip.X.Length];
        for (int k = 0; k < ip.X.Length; k++)
        {
            var x = ip.X[k];
            double t = ip.HasT ? x[2] : ip.TemperatureC;
            program.DcSeeds(x[0], x[1], t, s);
            if (ip.Trapped && nTrap > 0)
                for (int j = 0; j < nTrap; j++) s[program.TrapLane + j] = x[x.Length - nTrap + j];
            model[k] = program.Channel(s[..program.Width], g);
        }
        var (rms, rel, _) = Error(ip.Id.Select((m, k) => (m, model[k])));
        bool pass = rel <= ctx.Tol.IvRelative;
        var axis = new Axis("point", [.. Enumerable.Range(0, ip.X.Length).Select(i => (double)i)]);
        var ds = new DataSet();
        ds.Add("Vgsi", new DataCube([axis], [.. ip.X.Select(x => x[0])]));
        ds.Add("Vdsi", new DataCube([axis], [.. ip.X.Select(x => x[1])]));
        ds.Add("Id.meas", new DataCube([axis], ip.Id));
        ds.Add("Id.model", new DataCube([axis], model));
        ctx.Rc?.TickStage();
        string line = $"Pulsed {set.Name}: Id RMS {Pct(rel)} of range over {ip.X.Length} point(s) {Mark(pass)}";
        var c = set.Conditions;
        var conditions = new List<string>
        {
            Biases(ip.X.Length, ip.X.Select(x => x[0]), ip.X.Select(x => x[1]), "intrinsic"),
            "Evaluated at the model's core, not in a circuit: each point at its mapped trap state and its quiescent junction temperature",
        };
        if (c.Quiescent is { } q) conditions.Add($"Quiescent bias: Vgs {G(q.Vgs)} V, Vds {G(q.Vds)} V");
        if (c.PulseWidth is { } w) conditions.Add($"Pulse: {G(w * 1e6)} µs" + (c.Period is { } per ? $" every {G(per * 1e6)} µs" : ""));
        conditions.Add(Ambient(ctx, ip.HasT ? ip.X.Select(x => x[2]) : [ip.TemperatureC]));
        return new ValidationItem(set.Name, ValidationKind.PulsedIv, pass, line, ds, "")
        {
            Conditions = conditions,
            Metrics = [new("Id RMS error", 100 * rel, 100 * ctx.Tol.IvRelative, "% of range")],
            Count = ip.X.Length,
        };
    }

    // ── Large signal ──────────────────────────────────────────────────────────

    /// <summary>A large-signal CSV's rows: the input power axis, and each mapped quantity by name (NaN where absent).</summary>
    private static (double[] Pin, Dictionary<string, double[]> Columns) Sweep(Context ctx, CmcDataSet set)
    {
        // A logarithmic quantity is read in its own unit as written; only a current is scaled by its column's unit.
        var im = set.Import;
        var plain = set with { Import = im with { Columns = [.. im.Columns!.Select(c => CmcFile.LargeSignalUnit(c.Quantity) is null ? c : c with { Unit = null })] } };
        var rows = DataImport.CsvRows(plain, ctx.Dir, null).Select(r => r.Values).OrderBy(r => r["pin"]).ToList();
        if (rows.Count == 0) throw new ModelingException(set.Name, "it has no rows.");
        var cols = new Dictionary<string, double[]>(StringComparer.Ordinal);
        foreach (string q in CmcFile.LargeSignalQuantities)
            if (rows.Any(r => r.ContainsKey(q))) cols[q] = [.. rows.Select(r => r.TryGetValue(q, out var v) ? v : double.NaN)];
        return (cols["pin"], cols);
    }

    /// <summary>Runs a generated HB testbench through the run service; its HB result.</summary>
    private static DataSet RunHb(Context ctx, string cnl) => Evaluate(ctx, cnl, "HB", "V");

    /// <summary>Runs a generated testbench through the run service (what its verb calls); the result holding
    /// <paramref name="cube"/>.</summary>
    private static DataSet Evaluate(Context ctx, string cnl, string what, string cube)
    {
        var r = CircuitEvaluation.Evaluate(PreparedCircuit.FromText(cnl, ctx.Work, ctx.Work),
                                           new CircuitEvaluationRequest { Measurements = false, Control = ctx.Rc?.Child() });
        if (r.Status == RunStatus.Cancelled) throw new OperationCanceledException();
        if (r.Status != RunStatus.Success) throw new ModelingException(what, r.StatusMessage);
        return r.Results.FirstOrDefault(x => x.Data.Contains(cube))?.Data
               ?? throw new ModelingException(what, $"the run produced no {cube}.");
    }

    /// <summary>
    /// What the HB result says at every drive level and spectral index: the power into the load and the RF power the gate
    /// takes (W, at <paramref name="spectral"/>), and the DC currents and supply power. Pout and Pin come from the probes
    /// at the device's terminals, so a passive network around them cannot be mistaken for the device.
    /// </summary>
    internal static (double[] Pout, double[] PinDelivered, double[] Id, double[] Ig, double[] Pdc) Powers(DataSet ds, int spectral)
    {
        var v = ds["V"]; var i = ds["I"];
        int nodeAx = AxisIndex(v, "node"), branchAx = AxisIndex(i, "branch");
        int sweeps = v.Axes[0].Name is "node" ? 1 : v.Axes[0].Length;
        var pout = new double[sweeps]; var pin = new double[sweeps]; var id = new double[sweeps]; var ig = new double[sweeps]; var pdc = new double[sweeps];
        for (int k = 0; k < sweeps; k++)
        {
            Complex V(string node, int h) => Cell(v, k, nodeAx, Label(v, nodeAx, node), h);
            Complex I(string probe, int h) => Cell(i, k, branchAx, Label(i, branchAx, probe), h);
            // With pads the output is read at the load, outside the drain pad (ValidationBench.PowerSweep).
            bool outside = Array.IndexOf(i.Axes[branchAx].Labels ?? [], "IPO") >= 0;
            pout[k] = 0.5 * (V(outside ? "ox" : "dx", spectral) * Complex.Conjugate(I(outside ? "IPO" : "IPD", spectral))).Real;
            pin[k] = 0.5 * (V("gx", spectral) * Complex.Conjugate(I("IPG", spectral))).Real;
            id[k] = -I("IPD", 0).Real;
            ig[k] = I("IPG", 0).Real;
            pdc[k] = V("dx", 0).Real * id[k] + V("gx", 0).Real * ig[k];
        }
        return (pout, pin, id, ig, pdc);
    }

    private static int AxisIndex(DataCube c, string name)
    {
        for (int a = 0; a < c.Rank; a++) if (c.Axes[a].Name == name) return a;
        throw new ModelingException("HB", $"the result has no {name} axis.");
    }

    private static int Label(DataCube c, int axis, string label) =>
        Array.IndexOf(c.Axes[axis].Labels ?? [], label) is >= 0 and var i ? i
        : throw new ModelingException("HB", $"the result has no '{label}'.");

    /// <summary>One element of a [sweep?, named, spectral] cube.</summary>
    private static Complex Cell(DataCube c, int sweep, int namedAxis, int named, int spectral)
    {
        int nNamed = c.Axes[namedAxis].Length, nSpec = c.Axes[namedAxis + 1].Length;
        int offset = namedAxis == 0 ? 0 : sweep * nNamed * nSpec;
        return c.ComplexValues[offset + named * nSpec + spectral];
    }

    /// <summary>
    /// A loadpull file read through RfCore's <c>LoadpullFiles</c> — the call the Data Display and <c>render</c> make, so
    /// validation reads the same figures they draw — at one frequency, with the frequency it states. Several one-load power
    /// sweeps are one set of loads (brief PK-4).
    /// </summary>
    private static (DataSet Data, double? Hz) ReadLoadpull(IReadOnlyList<string> srcs, CmcDataSet set, double? hz)
    {
        DataSet meas;
        try { meas = LoadpullFiles.ReadSet(srcs); }
        catch (Exception ex) when (ex is FormatException or IOException or InvalidDataException)
        { throw new ModelingException(set.Sources[0], $"it is not a readable loadpull file ({ex.Message})."); }
        if (!meas.Contains("GammaLoad") || !meas.Contains("PavlDbm"))
            throw new ModelingException(set.Sources[0], "it carries no load grid or drive levels.");
        return OneFrequency(meas, hz, set.Name);
    }

    /// <summary>
    /// A PowerSweep set read from a loadpull file of ONE load (a <c>.satwave</c>, a one-block <c>.cst</c>): the sweep is
    /// the load's drive-up — available power, Pout, Gt, PAE and drain efficiency as the file reads them — and the
    /// conditions it does not state come from the file: frequency, bias, source and load terminations, the load's
    /// harmonic terminations where the waves measured or the header states them, and the source's where the header states them.
    /// </summary>
    private static (LargeSignalConditions C, double[] Pin, Dictionary<string, double[]> Columns) SweepFromLoadpull(Context ctx, CmcDataSet set)
    {
        var c = set.Conditions.LargeSignal!;
        string src = DataImport.ResolveSource(ctx.Dir, set.Sources[0]);
        if (!File.Exists(src)) throw new ModelingException(set.Sources[0], "the file does not exist.");
        var (lp, fFile) = ReadLoadpull([src], set, c.FrequencyHz);
        var gamma = lp["GammaLoad"].ComplexValues;
        if (gamma.Length != 1)
            throw new ModelingException(set.Name, $"the file holds {gamma.Length} loads; a power sweep is one load's drive-up " +
                                                  "(make it a Loadpull set to compare every load).");
        var pavl = lp["PavlDbm"].RealValues;
        int[] rows = [.. Enumerable.Range(0, pavl.Length).Where(k => double.IsFinite(pavl[k])).OrderBy(k => pavl[k])];
        if (rows.Length == 0) throw new ModelingException(set.Name, "no drive level is stated.");
        var cols = new Dictionary<string, double[]>(StringComparer.Ordinal) { ["pin"] = [.. rows.Select(k => pavl[k])] };
        foreach (var (cube, q) in new[] { ("Pout_dBm", "pout"), ("Gt_dB", "gain"), ("PAE", "pae"), ("Efficiency", "de") })
            if (lp.Contains(cube)) { var v = lp[cube].RealValues; cols[q] = [.. rows.Select(k => v[k])]; }
        if (lp.Contains("BiasILoad")) { var v = lp["BiasILoad"].RealValues; cols["id"] = [.. rows.Select(k => v[k])]; }
        if (lp.Contains("BiasISrc")) { var v = lp["BiasISrc"].RealValues; cols["ig"] = [.. rows.Select(k => v[k])]; }

        static Complex Z(Complex g) => 50 * (1 + g) / (1 - g);
        var loadHarm = c.LoadHarmonics;
        if (loadHarm.Count == 0)
        {
            var h = new List<Complex>();
            for (int n = 2; lp.Contains(LoadpullWaves.HarmonicGammaName(n)); n++)
            {
                var g = lp[LoadpullWaves.HarmonicGammaName(n)].ComplexValues[0];
                if (double.IsNaN(g.Real)) break;
                h.Add(Z(g));
            }
            loadHarm = h;
        }
        var sourceHarm = c.SourceHarmonics;
        if (sourceHarm.Count == 0)
        {
            var h = new List<Complex>();
            for (int n = 2; lp.Contains(LoadpullWaves.HarmonicSourceZName(n)); n++) h.Add(lp[LoadpullWaves.HarmonicSourceZName(n)].ComplexValues[0]);
            sourceHarm = h;
        }
        var filled = c with
        {
            FrequencyHz = c.FrequencyHz ?? fFile ?? throw new ModelingException(set.Name, "the frequency is not stated and the file does not carry one."),
            Vgs = c.Vgs ?? OperatingPoint(lp, "BiasVSrc") ?? throw new ModelingException(set.Name, "the gate bias is not stated."),
            Vds = c.Vds ?? OperatingPoint(lp, "BiasVLoad") ?? throw new ModelingException(set.Name, "the drain bias is not stated."),
            SourceZ = c.SourceZ ?? (lp.Contains("ZSource") ? lp["ZSource"].ComplexValues[0] : 50),
            LoadZ = c.LoadZ ?? (lp.Contains("ZLoad") ? lp["ZLoad"].ComplexValues[0] : Z(gamma[0])),
            LoadHarmonics = loadHarm,
            SourceHarmonics = sourceHarm,
        };
        return (filled, cols["pin"], cols);
    }

    /// <summary>
    /// The first measured power sweep or loadpull set whose frequency and drain voltage are known — stated, or read from its
    /// file — biased for its quiescent current when it states one: the conditions the report's PA classes take their
    /// frequency and bias from, so the classes are predicted where the device was measured. Null when there is none.
    /// </summary>
    internal static (string Set, LargeSignalConditions C)? MeasuredPaConditions(Context ctx)
    {
        foreach (var (set, c) in MeasuredPaSets(ctx))
        {
            try { return (set.Name, Quiescent(ctx, set, c, set.Conditions.AmbientC ?? 25, [])); }
            catch (Exception ex) when (ex is ModelingException or IOException or FormatException or InvalidDataException) { }
        }
        return null;
    }

    /// <summary>The first set <see cref="MeasuredPaConditions"/> would take, with its conditions as stated or read from its file
    /// and no model biased for its quiescent current: what the measurement says, which needs no model. Null when there is none.</summary>
    internal static (CmcDataSet Set, LargeSignalConditions C)? MeasuredPaStated(Context ctx) =>
        MeasuredPaSets(ctx).Select(x => ((CmcDataSet, LargeSignalConditions)?)x).FirstOrDefault();

    private static IEnumerable<(CmcDataSet Set, LargeSignalConditions C)> MeasuredPaSets(Context ctx)
    {
        foreach (var set in ctx.Doc.DataSets.Where(s => s.Kind == DataSetKind.LargeSignal && s.Conditions.LargeSignal is
                                                        { Measurement: LargeSignalMeasurement.PowerSweep or LargeSignalMeasurement.Loadpull }))
        {
            // A yield cannot sit in a try with a catch: the conditions are read inside it and handed out after it.
            LargeSignalConditions c;
            try
            {
                c = set.Conditions.LargeSignal!;
                if (set.Import.Format == ImportSettings.Loadpull && c.Measurement == LargeSignalMeasurement.PowerSweep)
                    c = SweepFromLoadpull(ctx, set).C;
                else if (c.Measurement == LargeSignalMeasurement.Loadpull && set.Sources.Count > 0)
                {
                    var (meas, fFile) = ReadLoadpull([.. set.Sources.Select(x => DataImport.ResolveSource(ctx.Dir, x))], set, c.FrequencyHz);
                    c = c with
                    {
                        FrequencyHz = c.FrequencyHz ?? fFile,
                        Vgs = c.Vgs ?? OperatingPoint(meas, "BiasVSrc"),
                        Vds = c.Vds ?? OperatingPoint(meas, "BiasVLoad"),
                    };
                }
                if (c.FrequencyHz is null || c.Vds is null || (c.Vgs is null && c.IdQuiescent is null)) continue;
            }
            catch (Exception ex) when (ex is ModelingException or IOException or FormatException or InvalidDataException) { continue; }
            yield return (set, c);
        }
    }

    private static ValidationItem PowerSweep(Context ctx, CmcDataSet set)
    {
        var c = set.Conditions.LargeSignal!;
        double[] pin; Dictionary<string, double[]> cols;
        if (set.Import.Format == ImportSettings.Loadpull) (c, pin, cols) = SweepFromLoadpull(ctx, set);
        else (pin, cols) = Sweep(ctx, set);
        double t = set.Conditions.AmbientC ?? 25;
        var notes = new List<string>();
        c = Quiescent(ctx, set, c, t, notes);
        var pads = LargeSignalPads(ctx, set, notes);
        ctx.Rc?.BeginStage($"Validating power sweep {set.Name}", 1);
        string cnl = ValidationBench.PowerSweep(set.Name, ctx.Device(false, "gx", "dx"), t, c, pin, ctx.Settings.MaxHarmonic, pads);
        var hb = RunHb(ctx, cnl);
        var (pout, pdel, id, ig, pdc) = Powers(hb, 1);
        var (zin, phase) = InputAndPhase(hb, 1);
        ctx.Rc?.TickStage();

        // Gain and PAE both take the file's Pin, which the bench drives as available power: a measured PAE column is formed
        // with that Pin, and a delivered power here compared a different quantity (brief-pk-5a R-pk5a-4).
        double[] poutDbm = [.. pout.Select(Dbm)];
        double[] gain = [.. poutDbm.Select((p, k) => p - pin[k])];
        double[] pae = [.. pout.Select((p, k) => 100 * (p - 1e-3 * Math.Pow(10, pin[k] / 10)) / pdc[k])];
        double[] de = [.. pout.Select((p, k) => 100 * p / pdc[k])];
        var axis = new Axis("Pin", pin, "dBm");
        var ds = new DataSet();
        void Pair(string name, string q, double[] model)
        {
            if (cols.TryGetValue(q, out var meas)) ds.Add($"{name}.meas", new DataCube([axis], meas));
            ds.Add($"{name}.model", new DataCube([axis], model));
        }
        // A file with Pout and no gain column has its gain all the same, by the model's definition (Pout − Pin): the report
        // plots it against each side's own Pout.
        if (!cols.ContainsKey("gain") && cols.TryGetValue("pout", out var filePout))
            cols = new Dictionary<string, double[]>(cols) { ["gain"] = [.. filePout.Select((p, k) => p - pin[k])] };
        Pair("Pout", "pout", poutDbm); Pair("Gain", "gain", gain); Pair("PAE", "pae", pae); Pair("DE", "de", de);
        Pair("Id", "id", id); Pair("Ig", "ig", ig);
        // The model's input match and AM–PM, which a power sweep's file seldom measures: the report's tables show them.
        ds.Add("IRL.model", new DataCube([axis], [.. pdel.Select((p, k) => 10 * Math.Log10(Math.Max(1e-12, 1 - p / (1e-3 * Math.Pow(10, pin[k] / 10)))))]));
        ds.Add("Zin.model", new DataCube([axis], zin));
        ds.Add("AMPM.model", new DataCube([axis], [.. phase.Select(p => Unwrapped(p - phase[0]))]));

        var parts = new List<string>();
        var metrics = new List<ValidationMetric>();
        bool pass = true;
        if (cols.TryGetValue("pout", out var mp))
        {
            double e = Rms(mp, poutDbm);
            pass &= e <= ctx.Tol.PowerDb;
            parts.Add($"Pout RMS {G(e)} dB");
            metrics.Add(new("Pout RMS error", e, ctx.Tol.PowerDb, "dB"));
        }
        else if (cols.TryGetValue("gain", out var mg))
        {
            double e = Rms(mg, gain);
            pass &= e <= ctx.Tol.PowerDb;
            parts.Add($"gain RMS {G(e)} dB");
            metrics.Add(new("Gain RMS error", e, ctx.Tol.PowerDb, "dB"));
        }
        foreach (var (q, model, label) in new[] { ("pae", pae, "PAE"), ("de", de, "DE") })
            if (cols.TryGetValue(q, out var me))
            {
                double e = Rms(me, model);
                pass &= e <= ctx.Tol.EfficiencyPoints;
                parts.Add($"{label} RMS {G(e)} pp");
                metrics.Add(new($"{label} RMS error", e, ctx.Tol.EfficiencyPoints, "pp"));
                break;
            }
        if (parts.Count == 0) throw new ModelingException(set.Name, "it has no pout, gain, pae or de column to compare.");

        // The compression comparison (R-pk5a-1): small-signal gain, and Pout and PAE at the measured sweep's compression point.
        double[]? measGain = cols.TryGetValue("gain", out var cg) ? cg
                           : cols.TryGetValue("pout", out var cp) ? [.. cp.Select((p, k) => p - pin[k])] : null;
        if (measGain is not null && cols.TryGetValue("pout", out var measPout))
        {
            double ssErr = gain[0] - measGain[0];
            bool ssPass = Math.Abs(ssErr) <= ctx.Tol.PowerDb;
            pass &= ssPass;
            parts.Add($"small-signal gain {Signed(ssErr)} dB");
            metrics.Add(new("Small-signal gain error", ssErr, ctx.Tol.PowerDb, "dB"));
            // brief-pk-7: decibels of small-signal gain at the measured terminations are rarely the model's — a model whose S
            // matches its S data misses them when the terminations are not where the comparison puts them.
            if (Math.Abs(ssErr) >= SmallSignalPlaneHintDb)
                notes.Add($"The small-signal gain misses by {G(Math.Abs(ssErr))} dB. When the model's S matches the S data at this bias, a miss " +
                          "this size usually means the stated terminations are at another plane than the comparison assumes: a loadpull " +
                          "taken at the probe tips with a feed line each side (ReferencePlane probe, the lines as TwoPorts pads), " +
                          "whatever the file's own header says. A kit's measurement notes say where each kind of data was measured.");
            int level = PowerSweepCompression.Level(measGain);
            var m = level > 0 ? PowerSweepCompression.At(pin, measPout, measGain, level) : null;
            var s = level > 0 ? PowerSweepCompression.At(pin, poutDbm, gain, level) : null;
            if (m is null) parts.Add("compression not reached in the measurement");
            else if (s is null)
            {
                pass = false;
                parts.Add($"P{level}dB measured at {G(m.Value.Pout)} dBm, not reached by the model");
                metrics.Add(new($"P{level}dB error", double.NaN, ctx.Tol.CompressionDb ?? ctx.Tol.PowerDb, "dB"));
            }
            else
            {
                double pErr = s.Value.Pout - m.Value.Pout;
                double compTol = ctx.Tol.CompressionDb ?? ctx.Tol.PowerDb;
                pass &= Math.Abs(pErr) <= compTol;
                parts.Add($"P{level}dB {Signed(pErr)} dB");
                metrics.Add(new($"P{level}dB error", pErr, compTol, "dB"));
                if (cols.TryGetValue("pae", out var measPae))
                {
                    double eErr = PowerSweepCompression.Interpolate(pin, pae, s.Value.Pin) - PowerSweepCompression.Interpolate(pin, measPae, m.Value.Pin);
                    pass &= Math.Abs(eErr) <= ctx.Tol.EfficiencyPoints;
                    parts.Add($"PAE at P{level}dB {Signed(eErr)} pp");
                    metrics.Add(new($"PAE at P{level}dB error", eErr, ctx.Tol.EfficiencyPoints, "pp"));
                }
            }
        }
        return new ValidationItem(set.Name, ValidationKind.PowerSweep, pass,
                                  $"Power {set.Name}: {string.Join(" · ", parts)} {Mark(pass)}", ds, cnl)
        {
            Cells = PartCells(parts),
            Conditions = [.. LargeSignalConditionsText(ctx, c, pin, t, twoTone: false), .. notes],
            Metrics = metrics,
            Failed = Unconverged(pout), Count = pin.Length,
            Applied = c,
        };
    }

    /// <summary>A large-signal line's parts as table cells: each "label value unit" part as a column "label (unit)"; a part that
    /// is a sentence ("compression not reached …") gives no cell, and stays in the line.</summary>
    private static IReadOnlyList<(string Header, string Value)> PartCells(IEnumerable<string> parts) =>
        [.. parts.Select(p => System.Text.RegularExpressions.Regex.Match(p, @"^(.+?) ([+−-]?[\d.]+(?:e[+−-]?\d+)?|NaN|Infinity) (dB|dBm|pp|%|°)$"))
                 .Where(m => m.Success).Select(m => ($"{m.Groups[1].Value} ({m.Groups[3].Value})", m.Groups[2].Value))];

    /// <summary>A phase difference in degrees, folded into (−180, 180].</summary>
    private static double Unwrapped(double deg) => deg - 360 * Math.Ceiling((deg - 180) / 360);

    /// <summary>The device's input impedance at the gate (V/I at <paramref name="spectral"/>) and the phase of its output
    /// voltage over its input voltage, degrees, at every drive level of an HB result — what Powers reads, at the same probes.</summary>
    internal static (Complex[] Zin, double[] PhaseDeg) InputAndPhase(DataSet ds, int spectral)
    {
        var v = ds["V"]; var i = ds["I"];
        int nodeAx = AxisIndex(v, "node"), branchAx = AxisIndex(i, "branch");
        int sweeps = v.Axes[0].Name is "node" ? 1 : v.Axes[0].Length;
        var zin = new Complex[sweeps]; var phase = new double[sweeps];
        bool outside = Array.IndexOf(i.Axes[branchAx].Labels ?? [], "IPO") >= 0;
        for (int k = 0; k < sweeps; k++)
        {
            Complex vg = Cell(v, k, nodeAx, Label(v, nodeAx, "gx"), spectral), ig = Cell(i, k, branchAx, Label(i, branchAx, "IPG"), spectral);
            Complex vo = Cell(v, k, nodeAx, Label(v, nodeAx, outside ? "ox" : "dx"), spectral);
            zin[k] = ig == Complex.Zero ? new Complex(double.NaN, double.NaN) : vg / ig;
            phase[k] = (vo / vg).Phase * 180 / Math.PI;
        }
        return (zin, phase);
    }

    /// <summary>The small-signal gain miss, dB, at which a power sweep's comparison says where to look first (brief-pk-7).</summary>
    internal const double SmallSignalPlaneHintDb = 1.0;

    private static ValidationItem TwoTone(Context ctx, CmcDataSet set)
    {
        var c = set.Conditions.LargeSignal!;
        var (pin, cols) = Sweep(ctx, set);
        ctx.Rc?.BeginStage($"Validating two-tone {set.Name}", 1);
        double t = set.Conditions.AmbientC ?? 25;
        string cnl = ValidationBench.TwoTone(set.Name, ctx.Device(false, "gx", "dx"), t, c, pin, ctx.Settings.MaxHarmonic);
        var ds0 = RunHb(ctx, cnl);
        double f1 = c.FrequencyHz!.Value - c.SpacingHz!.Value / 2, f2 = c.FrequencyHz.Value + c.SpacingHz.Value / 2;
        int Mix(double hz)
        {
            var mix = ds0["V"].Axes[AxisIndex(ds0["V"], "node") + 1].Values;
            for (int m = 0; m < mix.Length; m++) if (Math.Abs(mix[m] - hz) < 1) return m;
            throw new ModelingException(set.Name, $"the spectrum does not hold {G(hz / 1e9)} GHz; raise MaxHarmonic.");
        }
        double[] carrier = [.. Powers(ds0, Mix(f1)).Pout.Select(Dbm)];
        double[] im3 = [.. Powers(ds0, Mix(2 * f1 - f2)).Pout.Select(Dbm)];
        double[] im5 = [.. Powers(ds0, Mix(3 * f1 - 2 * f2)).Pout.Select(Dbm)];
        ctx.Rc?.TickStage();

        var axis = new Axis("Pin", pin, "dBm");
        var ds = new DataSet();
        var parts = new List<string>();
        var metrics = new List<ValidationMetric>();
        bool pass = true;
        foreach (var (q, model, label) in new[] { ("pout", carrier, "Pout"), ("im3", im3, "IM3"), ("im5", im5, "IM5") })
        {
            ds.Add($"{label}.model", new DataCube([axis], model));
            if (!cols.TryGetValue(q, out var meas)) continue;
            ds.Add($"{label}.meas", new DataCube([axis], meas));
            double e = Rms(meas, model);
            pass &= e <= ctx.Tol.PowerDb;
            parts.Add($"{label} RMS {G(e)} dB");
            metrics.Add(new($"{label} RMS error", e, ctx.Tol.PowerDb, "dB"));
        }
        if (parts.Count == 0) throw new ModelingException(set.Name, "it has no pout, im3 or im5 column to compare.");
        return new ValidationItem(set.Name, ValidationKind.TwoTone, pass,
                                  $"Two-tone {set.Name}: {string.Join(" · ", parts)} {Mark(pass)}", ds, cnl)
        {
            Cells = PartCells(parts),
            Conditions = LargeSignalConditionsText(ctx, c, pin, t, twoTone: true),
            Metrics = metrics,
            Failed = carrier.Count(v => !double.IsFinite(v)), Count = pin.Length,
        };
    }

    private static ValidationItem Loadpull(Context ctx, CmcDataSet set)
    {
        var c = set.Conditions.LargeSignal!;
        var srcs = new List<string>();
        foreach (string s in set.Sources)
        {
            string full = DataImport.ResolveSource(ctx.Dir, s);
            if (!File.Exists(full)) throw new ModelingException(s, "the file does not exist.");
            srcs.Add(full);
        }
        var (meas, fFile) = ReadLoadpull(srcs, set, c.FrequencyHz);

        double f0 = c.FrequencyHz ?? fFile ?? throw new ModelingException(set.Name, "the frequency is not stated and the file does not carry one.");
        var zSource = c.SourceZ ?? (meas.Contains("ZSource") ? meas["ZSource"].ComplexValues[0] : 50);
        double vgs = c.Vgs ?? OperatingPoint(meas, "BiasVSrc") ?? throw new ModelingException(set.Name, "the gate bias is not stated.");
        double vds = c.Vds ?? OperatingPoint(meas, "BiasVLoad") ?? throw new ModelingException(set.Name, "the drain bias is not stated.");
        var gamma = meas["GammaLoad"].ComplexValues;
        var pavl = meas["PavlDbm"].RealValues;
        int nGrid = gamma.Length, nPin = pavl.Length / nGrid;
        var zl = meas.Contains("ZLoad") ? meas["ZLoad"].ComplexValues : [.. gamma.Select(g => 50 * (1 + g) / (1 - g))];
        var finite = pavl.Where(double.IsFinite).ToArray();
        if (finite.Length == 0) throw new ModelingException(set.Name, "no drive level is stated.");
        // The model's ladder steps by the smallest gap between the measured drives, at most 200 rungs, and runs 10 dB past
        // the highest measured drive so a model that compresses later than the device still reaches compression.
        double[] levels = [.. finite.Select(v => Math.Round(v, 6)).Distinct().Order()];
        double lo = levels[0], hi = levels[^1] + 10;
        double gap = levels.Length > 1 ? levels.Zip(levels.Skip(1), (a, b) => b - a).Min() : 1;
        double step = Math.Max(Math.Max(gap, 0.1), (hi - lo) / 199);
        double comp = ctx.Settings.Compression;
        string compRef = ctx.Settings.CompressionReference;
        var compType = ctx.Settings.CompressionType;
        // The engine stops each load at `comp` dB below its gain's running maximum. Measured from the small-signal gain the
        // same depth is reached at a higher drive when the gain expands first, so the model is driven further, by the
        // largest expansion a device of this kind shows, to reach the comparison point.
        double stopAt = compType == CompressionType.Gss ? comp + 3 : comp;

        // The model load-pulled over the file's own loads, through the loadpull engine `circuitrf lp` runs, each load driven
        // up to the compression the comparison is made at: the grid is a .gam beside the generated testbench, which names it
        // by its full path so the testbench runs unchanged anywhere.
        string gam = Path.Combine(ctx.Work, $"{Safe(set.Name)}.gam");
        File.WriteAllLines(gam, ["# impedance Z0=50 re_im", .. zl.Select(z => $"{ValidationBench.R(z.Real)} {ValidationBench.R(z.Imaginary)}")]);
        string cnl = ValidationBench.Loadpull(set.Name, ctx.Device(false, "g", "d"), set.Conditions.AmbientC ?? 25, f0, vgs, vds,
                                              zSource, c.SourceHarmonics, c.LoadHarmonics, gam, lo, step, hi, ctx.Settings.MaxHarmonic, stopAt,
                                              CompressionGain.Short(compRef));
        ctx.Rc?.BeginStage($"Validating loadpull {set.Name}", 1);
        var model = Evaluate(ctx, cnl, "loadpull", "StopCode");
        ctx.Rc?.TickStage();

        // At compression, not drive by drive (owner, review 4): each load where BOTH reached P-comp dB on their own
        // drive-up, every figure the measurement carries — a file without efficiency or AM/PM simply compares fewer.
        var measLp = Canonical(meas);
        if (!measLp.Contains(compRef))
            throw new ModelingException(set.Name, $"the measurement carries no {CompressionGain.Short(compRef)}, so it cannot be compared " +
                                                  $"at {CompressionGain.Short(compRef)} compression.");
        var measAt = AtCompression(measLp, nGrid, comp, compRef, compType);
        var modelAt = AtCompression(model, nGrid, comp, compRef, compType);
        int reached = Enumerable.Range(0, nGrid).Count(g => double.IsFinite(measAt["Pout_dBm"][g]));
        if (reached == 0)
            throw new ModelingException(set.Name, $"the measurement reaches {G(comp)} dB compression at no load, so nothing is compared at " +
                                                  "compression; lower the Compression (the Validate step's, or the report's) to one the data reaches.");

        var metrics = new List<ValidationMetric>();
        var parts = new List<string>();
        bool pass = true;
        int compared = 0;
        void Rms(string key, string label, double tol, string unit)
        {
            var d = Enumerable.Range(0, nGrid).Where(g => double.IsFinite(measAt[key][g]) && double.IsFinite(modelAt[key][g]))
                              .Select(g => measAt[key][g] - modelAt[key][g]).ToList();
            if (d.Count == 0) return;
            if (key == "Pout_dBm") compared = d.Count;
            double e = Math.Sqrt(d.Average(x => x * x));
            pass &= e <= tol;
            parts.Add($"{label} RMS {G(e)} {unit}");
            metrics.Add(new($"{label} RMS error at P-{G(comp)}dB", e, tol, unit));
        }
        Rms("Pout_dBm", "Pout", ctx.Tol.PowerDb, "dB");
        Rms("Gt_dB", "Gt", ctx.Tol.PowerDb, "dB");
        Rms("PAE", "PAE", ctx.Tol.EfficiencyPoints, "pp");
        Rms("Efficiency", "DE", ctx.Tol.EfficiencyPoints, "pp");
        Rms("AMPM_deg", "AM/PM", ctx.Tol.AmPmDegrees, "°");
        // The measurement compresses at these loads and the model at none of them: that is the model's failure, not a pass
        // over nothing (it read "over 0 load(s) ✓").
        if (compared == 0)
        {
            pass = false;
            parts.Insert(0, $"the model reaches {G(comp)} dB compression at none of the {reached} load(s) the measurement does, driven to {G(hi)} dBm");
        }
        var zin = Enumerable.Range(0, nGrid)
            .Where(g => double.IsFinite(measAt["Zin_real"][g]) && double.IsFinite(modelAt["Zin_real"][g]))
            .Select(g => Mismatch(new Complex(measAt["Zin_real"][g], measAt["Zin_imag"][g]), new Complex(modelAt["Zin_real"][g], modelAt["Zin_imag"][g])))
            .Where(double.IsFinite).ToList();
        if (zin.Count > 0)
        {
            double v = Vswr(Math.Sqrt(zin.Average(x => x * x)));
            pass &= v <= ctx.Tol.ImpedanceVswr;
            parts.Add($"Zin VSWR {G(v)}");
            metrics.Add(new($"Zin mismatch at P-{G(comp)}dB, VSWR", v, ctx.Tol.ImpedanceVswr, ""));
        }

        // The optimum loads, each side's own at compression, wherever the measurement has one.
        var measSurf = new LoadpullSurface(measLp);
        var modelSurf = new LoadpullSurface(model);
        var cc = ConstraintSpec.AtCompression(comp, compRef, compType);
        void Optimum(string name, string metric, string label, double tol, string unit, bool max)
        {
            var m = (max ? measSurf.MaxPower(0, cc, SurfacePlane.Gamma) : measSurf.MaxEfficiency(0, cc, SurfacePlane.Gamma))?.Interpolated;
            var s = (max ? modelSurf.MaxPower(0, cc, SurfacePlane.Gamma) : modelSurf.MaxEfficiency(0, cc, SurfacePlane.Gamma))?.Interpolated;
            if (m is not { } gm || s is not { } gs) return;
            double vm = measSurf.MetricAtCoord(0, metric, gm, cc, SurfacePlane.Gamma), vs = modelSurf.MetricAtCoord(0, metric, gs, cc, SurfacePlane.Gamma);
            double vswr = Vswr(Mismatch(50 * (1 + gm) / (1 - gm), 50 * (1 + gs) / (1 - gs)));
            pass &= vswr <= ctx.Tol.ImpedanceVswr;
            metrics.Add(new($"{name} load mismatch, VSWR", vswr, ctx.Tol.ImpedanceVswr, ""));
            string what = $"{name} ZL VSWR {G(vswr)}";
            if (double.IsFinite(vm) && double.IsFinite(vs))
            {
                double d = Math.Abs(vm - vs);
                pass &= d <= tol;
                metrics.Add(new($"{name} {label} error", d, tol, unit));
                what += $", Δ{label} {G(d)} {unit}";
            }
            parts.Add(what);
        }
        Optimum("MXP", "Pout_dBm", "Pout", ctx.Tol.PowerDb, "dB", max: true);
        Optimum("MXE", "Efficiency", "DE", ctx.Tol.EfficiencyPoints, "pp", max: false);

        var gridAx = new Axis("gridPoint", [.. Enumerable.Range(0, nGrid).Select(i => (double)i)]);
        var ds = new DataSet();
        ds.Add("GammaLoad", new DataCube([gridAx], gamma));
        ds.Add("Compression", DataCube.Scalar(comp));
        // Each side's loadpull for the plot, on its own drive levels.
        foreach (var (side, lp) in new[] { ("meas", measLp), ("model", model) })
            foreach (var (from, to) in new[] { ("PavlDbm", "PavlDbm"), ("Pout_dBm", "Pout"), ("Gt_dB", "Gt"), ("PAE", "PAE"), ("Efficiency", "Efficiency") })
                if (lp.Contains(from)) ds.Add($"{to}.{side}", lp[from]);
        foreach (var (side, at) in new[] { ("meas", measAt), ("model", modelAt) })
            foreach (var (key, v) in at) ds.Add($"{key}@compression.{side}", new DataCube([gridAx], v));

        string line = $"Loadpull {set.Name} at P-{G(comp)}dB: {string.Join(" · ", parts)} over {compared} load(s) {Mark(pass)}";
        double ambientC = set.Conditions.AmbientC ?? 25;
        var gammaAbs = gamma.Select(Complex.Abs).ToArray();
        return new ValidationItem(set.Name, ValidationKind.Loadpull, pass, line, ds, cnl)
        {
            Conditions =
            [
                $"Frequency: {GHz(f0)} GHz; bias Vgs {G(vgs)} V, Vds {G(vds)} V at the device's terminals",
                $"Source: {Terminations(zSource, c.SourceHarmonics, ctx.Settings.MaxHarmonic)}",
                $"Load: the file's {nGrid} load(s), |Γ| {G(gammaAbs.Min())} – {G(gammaAbs.Max())} (50 Ω); " +
                Terminations(null, c.LoadHarmonics, ctx.Settings.MaxHarmonic),
                $"Compared at {G(comp)} dB compression of {CompressionGain.Short(compRef)}" +
                (compType == CompressionType.Gss ? " from its small-signal value" : "") +
                $", at each of the {reached} load(s) the measurement reaches it at; " +
                "impedances as the VSWR between measured and model",
                $"Drive: the model from {G(lo)} dBm in {G(step)} dB steps to compression, or to {G(hi)} dBm",
                Ambient(ctx, [ambientC]),
                $"Solver: the loadpull engine (circuitrf lp); {ValidationBench.HbText(ctx.Settings.MaxHarmonic)}",
            ],
            Metrics = metrics,
            Failed = reached - compared, Count = reached,
        };
    }

    /// <summary>A loadpull's DataSet with the names compression is read from: Pout_dBm from the watts, and Gt_dB from Pout
    /// and the available drive where the file carries no gain.</summary>
    private static DataSet Canonical(DataSet lp)
    {
        var ds = new DataSet();
        foreach (var (name, cube) in lp.Cubes) ds.Add(name, cube);
        if (!ds.Contains("Pout_dBm"))
        {
            var w = Watts(lp);
            ds.Add("Pout_dBm", new DataCube([.. lp["PavlDbm"].Axes], [.. w.Select(Dbm)]));
        }
        if (!ds.Contains("Gt_dB"))
        {
            var p = ds["Pout_dBm"].RealValues; var a = ds["PavlDbm"].RealValues;
            ds.Add("Gt_dB", new DataCube([.. lp["PavlDbm"].Axes], [.. p.Select((v, k) => v - a[k])]));
        }
        return ds;
    }

    /// <summary>
    /// Each load's figures at <paramref name="compression"/> dB below its running Gt maximum along its own drive-up — the
    /// gain rule the loadpull engine stops on — interpolated between the two drives either side; NaN for a load that never
    /// compresses that far, or a figure the DataSet does not carry. Tickle points and points that did not converge are
    /// left out. <paramref name="reference"/> names the gain (<c>Gt_dB</c> or <c>Gp_dB</c>) and <paramref name="type"/>
    /// whether the depth is from its running maximum or from its value at the lowest drive (brief LPW).
    /// </summary>
    internal static Dictionary<string, double[]> AtCompression(DataSet lp, int nGrid, double compression,
                                                               string reference = CompressionGain.Gt,
                                                               CompressionType type = CompressionType.Gmax)
    {
        string[] keys = ["Pout_dBm", "Gt_dB", "PAE", "Efficiency", "AMPM_deg", "Zin_real", "Zin_imag"];
        var at = keys.ToDictionary(k => k, _ => Enumerable.Repeat(double.NaN, nGrid).ToArray(), StringComparer.Ordinal);
        var pavl = lp["PavlDbm"].RealValues;
        var gt = lp[CompressionGain.Normalize(reference)].RealValues;
        var conv = lp.Contains("Converged") ? lp["Converged"].RealValues : null;
        var tickle = lp.Contains("IsTickle") ? lp["IsTickle"].RealValues : null;
        int nP = pavl.Length / nGrid;
        for (int g = 0; g < nGrid; g++)
        {
            var row = Enumerable.Range(g * nP, nP)
                .Where(j => double.IsFinite(pavl[j]) && double.IsFinite(gt[j]) && (conv is null || conv[j] == 1) && (tickle is null || tickle[j] != 1))
                .OrderBy(j => pavl[j]).ToArray();
            double gmax = double.NegativeInfinity, before = double.NaN;
            for (int k = 0; k < row.Length; k++)
            {
                gmax = type == CompressionType.Gss ? gt[row[0]] : Math.Max(gmax, gt[row[k]]);
                double depth = gmax - gt[row[k]];
                if (depth >= compression && k > 0)
                {
                    double t = (compression - before) / (depth - before);
                    foreach (string key in keys)
                        if (lp.Contains(key))
                        {
                            var v = lp[key].RealValues;
                            at[key][g] = v[row[k - 1]] + t * (v[row[k]] - v[row[k - 1]]);
                        }
                    break;
                }
                before = depth;
            }
        }
        return at;
    }

    /// <summary>How far apart two impedances are, independent of any reference: |Z1 − Z2| / |Z1 + Z2*|, the reflection
    /// one sees looking into the other.</summary>
    internal static double Mismatch(Complex z1, Complex z2) => Complex.Abs(z1 - z2) / Complex.Abs(z1 + Complex.Conjugate(z2));

    /// <summary>A measured S11 or S22 above this magnitude is reported apart from the VSWR graded: at the Smith chart's edge
    /// the complex VSWR between two reflections is the ratio of their small resistances, so a pinched-off or cold bias's
    /// loss decided the largest over a whole grid.</summary>
    internal const double NearLossless = 0.95;

    /// <summary>The complex VSWR between a measured and a model reflection; unbounded where either is active (|Γ| above 1),
    /// where the formula's |s| passes 1 and it would read negative — a model reflecting more than it receives.</summary>
    internal static double Between(Complex measured, Complex model)
    {
        double v = RfCore.RfHelpers.VswrFromGamma(measured, model);
        return v >= 1 ? v : double.PositiveInfinity;
    }

    internal static double Vswr(double gamma) => gamma >= 1 ? double.PositiveInfinity : (1 + gamma) / (1 - gamma);

    /// <summary>
    /// A loadpull file's DataSet at one frequency: a multi-frequency file (every cube on a leading <c>freq</c> axis) sliced
    /// at <paramref name="hz"/> — refused when it holds several and none is named, or not the one named — and the
    /// frequency the file states, if it states one.
    /// </summary>
    private static (DataSet Data, double? Hz) OneFrequency(DataSet meas, double? hz, string set)
    {
        var g = meas["GammaLoad"];
        if (g.Rank < 2 || g.Axes[0].Name != "freq")
        {
            double? f = meas.Contains("__Freq") ? meas["__Freq"].RealValues[0]
                      : meas.Contains("ZSource") ? meas["ZSource"].Axes[0].Values[0] : null;
            return (meas, f);
        }
        double[] freqs = g.Axes[0].Values;
        int fi;
        if (hz is { } want)
        {
            fi = Array.FindIndex(freqs, v => Math.Abs(v - want) <= 1e-6 * want);
            if (fi < 0) throw new ModelingException(set, $"the file holds no data at {G(want / 1e9)} GHz; it holds {string.Join(", ", freqs.Select(v => G(v / 1e9)))} GHz.");
        }
        else if (freqs.Length == 1) fi = 0;
        else throw new ModelingException(set, $"the file holds {freqs.Length} frequencies ({string.Join(", ", freqs.Select(v => G(v / 1e9)))} GHz); state FrequencyHz.");
        var one = new DataSet();
        foreach (var (name, cube) in meas.Cubes)
            one.Add(name, cube.Rank > 0 && cube.Axes[0].Name == "freq" ? cube.At("freq", fi) : cube);
        return (one, freqs[fi]);
    }

    /// <summary>Linear interpolation of <paramref name="y"/> over ascending <paramref name="x"/> at <paramref name="at"/>; within
    /// 0.05 dB of an end, that end's value; NaN beyond.</summary>
    internal static double Interpolate(double[] x, double[] y, double at)
    {
        if (x.Length == 0 || at < x[0] - 0.05 || at > x[^1] + 0.05) return double.NaN;
        if (at <= x[0]) return y[0];
        if (at >= x[^1]) return y[^1];
        int j = Array.FindIndex(x, v => v >= at);
        if (x[j] == at || x[j] == x[j - 1]) return y[j];
        double t = (at - x[j - 1]) / (x[j] - x[j - 1]);
        return y[j - 1] + t * (y[j] - y[j - 1]);
    }

    /// <summary>
    /// A loadpull of the model over <paramref name="gammas"/> (50 Ω), as the loadpull DataSet RfCore's surface and the Data
    /// Display read, under the canonical names a measured file and an enriched run carry (<c>gridPoint × pinStep</c>:
    /// Pout_W, Pout_dBm, Gt_dB, Gp_dB, Efficiency and PAE in %, Pdc_W, PavlDbm, IsTickle, the bias, Converged; GammaLoad,
    /// ZLoad, StopCode).
    ///
    /// <para><b>The loadpull engine's drive-up, one load at a time and the loads in parallel</b> (owner, review 4). Each load
    /// is driven from <paramref name="pinStart"/> by the engine `circuitrf lp` runs, and stops where its gain has fallen
    /// <paramref name="compression"/> dB or at <paramref name="pinMax"/>. A fixed ladder solved every rung to the cap and
    /// kept only those up to compression: where the gain is high the rest was deep overdrive that failed to converge at
    /// every rung, and a class at 2 GHz ran for many minutes. One engine run per load rather than one over the disc,
    /// because the engine solves its loads in turn; the region of convergence is now the loads the engine's continuation
    /// and cold retries bring to compression or the cap. <paramref name="testbench"/> is the whole disc as one loadpull,
    /// which <c>circuitrf lp</c> runs as written.</para>
    /// </summary>
    internal static DataSet LoadSweep(Context ctx, string set, double ambientC, double f0, double vgs, double vds, Complex sourceZ,
                                      IReadOnlyList<Complex> sourceHarmonics, IReadOnlyList<Complex> loadHarmonics,
                                      IReadOnlyList<Complex> gammas, double pinStart, double pinStep, double pinMax,
                                      double compression, out string testbench)
    {
        int nG = gammas.Count;
        var zl = gammas.Select(g => 50 * (1 + g) / (1 - g)).ToArray();
        string device = ctx.Device(false, "g", "d");
        string Gam(string name, IEnumerable<Complex> z)
        {
            string path = Path.Combine(ctx.Work, $"{Safe(name)}.gam");
            File.WriteAllLines(path, ["# impedance Z0=50 re_im", .. z.Select(x => $"{ValidationBench.R(x.Real)} {ValidationBench.R(x.Imaginary)}")]);
            return path;
        }
        string Bench(string gam) => ValidationBench.Loadpull(set, device, ambientC, f0, vgs, vds, sourceZ, sourceHarmonics, loadHarmonics,
                                                             gam, pinStart, pinStep, pinMax, ctx.Settings.MaxHarmonic, compression);
        testbench = Bench(Gam(set, zl));

        var runs = new DataSet?[nG];
        ctx.Rc?.BeginStage($"Load-pulling {set}", nG);
        System.Threading.Tasks.Parallel.For(0, nG, Parallel(ctx), g =>
        {
            try { runs[g] = Evaluate(ctx, Bench(Gam($"{set} {g}", [zl[g]])), "loadpull", "StopCode"); }
            catch (OperationCanceledException) { return; }
            catch (ModelingException) { }
            ctx.Rc?.TickStage();
        });
        ctx.Rc?.ThrowIfCancellationRequested();

        // Each load's ladder is as long as its own drive-up; the shorter ones are padded, not converged.
        int nP = Math.Max(1, runs.Max(r => r is not null && r.Contains("PavlDbm") ? r["PavlDbm"].Axes[^1].Length : 0));
        string[] names = ["Converged", "IsTickle", "PavlDbm", "Pout_W", "Pout_dBm", "Gt_dB", "Gp_dB", "Efficiency", "PAE", "Pdc_W",
                          "BiasVLoad", "BiasILoad", "BiasVSrc", "BiasISrc", "Zin_real", "Zin_imag", "AMPM_deg", "IRL_dB"];
        var gridAxis = new Axis("gridPoint", [.. Enumerable.Range(0, nG).Select(i => (double)i)]);
        var pinAxis = new Axis("pinStep", [.. Enumerable.Range(0, nP).Select(i => (double)i)]);
        var ds = new DataSet();
        foreach (string n in names)
        {
            bool flag = n is "Converged" or "IsTickle";
            var v = Enumerable.Repeat(flag ? 0.0 : double.NaN, nG * nP).ToArray();
            for (int g = 0; g < nG; g++)
                if (runs[g] is { } r && r.Contains(n))
                {
                    var row = r[n].RealValues;
                    Array.Copy(row, 0, v, g * nP, Math.Min(row.Length, nP));
                }
            ds.Add(n, new DataCube([gridAxis, pinAxis], v));
        }
        ds.Add("ZLoad", new DataCube([gridAxis], zl));
        ds.Add("GammaLoad", new DataCube([gridAxis], [.. gammas]));
        ds.Add("StopCode", new DataCube([gridAxis], [.. runs.Select(r => r is not null && r.Contains("StopCode") ? r["StopCode"].RealValues[0] : 3)]));
        // The frequency, on the carrier a loadpull file's reader writes: without it a surface's summary reads 0 GHz.
        ds.Add("__Freq", new DataCube([new Axis("freq", [f0], "Hz")], [f0]));
        return ds;
    }

    private static double? OperatingPoint(DataSet ds, string cube) =>
        ds.Contains(cube) && ds[cube].RealValues.FirstOrDefault(double.IsFinite) is var v && double.IsFinite(v) ? v : null;

    /// <summary>A loadpull result's output power in watts: <c>Pout_W</c> or <c>Pout</c>, or <c>Pout_dBm</c> converted.</summary>
    private static double[] Watts(DataSet ds) =>
        ds.Contains("Pout_W") ? ds["Pout_W"].RealValues
        : ds.Contains("Pout") ? ds["Pout"].RealValues
        : ds.Contains("Pout_dBm") ? [.. ds["Pout_dBm"].RealValues.Select(p => Math.Pow(10, (p - 30) / 10))]
        : throw new ModelingException("loadpull", "the result carries no output power.");

    // ── What a test ran at ────────────────────────────────────────────────────

    /// <summary>The biases a test ran at: <c>Biases: 12 point(s) at the device plane — Vgs …, Vds …</c>.</summary>
    internal static string Biases(int count, IEnumerable<double> vgs, IEnumerable<double> vds, string plane) =>
        $"Biases: {count} point(s) at the {plane} plane — Vgs {Values(vgs, "V")}, Vds {Values(vds, "V")}";

    /// <summary>
    /// The distinct values of a sweep, as a reader reproduces them: every one when there are few (<c>2, 6 V</c>), its span
    /// and count when there are many (<c>−4 … 0 V, 21 values</c>).
    /// </summary>
    internal static string Values(IEnumerable<double> values, string unit)
    {
        var v = Snapped(values).Select(x => Math.Round(x, 4) + 0.0).Distinct().Order().ToList();
        string u = unit.Length > 0 ? " " + unit : "";
        return v.Count switch
        {
            0 => "—",
            <= 8 => string.Join(", ", v.Select(G)) + u,
            _ => $"{G(v[0])} … {G(v[^1])}{u}, {v.Count} values",
        };
    }

    /// <summary>The ambient a test ran at and how the model heats itself there: Rth at that ambient, or isothermal.</summary>
    internal static string Ambient(Context ctx, IEnumerable<double> ambientC) => ctx.Part is { } part
        ? $"Ambient: {Values([.. ambientC.Where(double.IsFinite).Select(x => Math.Round(x, 2)).Distinct().Order()], "°C")}; " +
          $"self-heating as the part {part.Cell} computes it"
        : Ambient(ctx.Model.Thermal, ambientC);

    internal static string Ambient(ModelThermal? thermal, IEnumerable<double> ambientC)
    {
        var t = ambientC.Where(double.IsFinite).Select(x => Math.Round(x, 2)).Distinct().Order().ToList();
        string at = $"Ambient: {Values(t, "°C")}; ";
        if (thermal is null) return at + "isothermal (the model has no self-heating)";
        string rth = string.Join(", ", (t.Count > 0 ? t : [thermal.Tref]).Take(3).Select(x => $"{G(thermal.RthAt(x))} °C/W at {G(x)} °C"));
        double cth = thermal.Poles.Sum(p => p.Cth);
        return at + $"self-heating on, Rth {rth}" + (cth > 0 ? $", Cth {G(cth)} J/°C over {thermal.Poles.Count} pole(s)" : "");
    }

    internal static string Plane(ReferencePlane plane) => plane.ToString().ToLowerInvariant();

    internal static string GHz(double hz) => G(hz / 1e9);

    /// <summary>A termination as the testbench applies it: <c>Z(f0) 50 Ω; 2f0 short, 3f0 short</c>. Null
    /// <paramref name="fundamental"/> leaves it out (a loadpull's swept load).</summary>
    internal static string Terminations(Complex? fundamental, IReadOnlyList<Complex> harmonics, int maxHarm)
    {
        var parts = new List<string>();
        if (fundamental is { } z1) parts.Add($"f0 {Ohms(z1)}");
        for (int k = 2; k <= maxHarm; k++)
            parts.Add($"{k}f0 {(k - 2 < harmonics.Count ? Ohms(harmonics[k - 2]) : "short")}");
        return string.Join(", ", parts);
    }

    /// <summary>An impedance as a reader types it back: <c>50 Ω</c>, <c>12.5+j8.1 Ω</c>, <c>short</c>, <c>open</c>.</summary>
    internal static string Ohms(Complex z) =>
        Complex.Abs(z) <= 1e-3 ? "short" : Complex.Abs(z) >= 1e5 ? "open"
        : Math.Abs(z.Imaginary) <= 1e-6 * Complex.Abs(z) ? $"{G(z.Real)} Ω"
        : Math.Abs(z.Real) <= 1e-3 ? $"{(z.Imaginary < 0 ? "−" : "+")}j{G(Math.Abs(z.Imaginary))} Ω"
        : $"{G(z.Real)}{(z.Imaginary < 0 ? "−" : "+")}j{G(Math.Abs(z.Imaginary))} Ω";

    private static IReadOnlyList<string> LargeSignalConditionsText(Context ctx, LargeSignalConditions c, double[] pin, double ambientC, bool twoTone)
    {
        int h = ctx.Settings.MaxHarmonic;
        return
        [
            (twoTone ? $"Frequency: two tones {GHz(c.FrequencyHz!.Value)} GHz ± {G(c.SpacingHz!.Value / 2e6)} MHz"
                     : $"Frequency: {GHz(c.FrequencyHz!.Value)} GHz") + $"; bias Vgs {G(c.Vgs!.Value)} V, Vds {G(c.Vds!.Value)} V at the device's terminals",
            $"Source: {Terminations(c.SourceZ ?? 50, c.SourceHarmonics, h)}",
            $"Load: {Terminations(c.LoadZ ?? 50, c.LoadHarmonics, h)}",
            $"Drive: available power {Values(pin, "dBm")}" + (twoTone ? " per tone" : ""),
            Ambient(ctx, [ambientC]),
            $"Solver: {(twoTone ? ValidationBench.TwoToneText(h) : ValidationBench.HbText(h))}",
        ];
    }

    /// <summary>
    /// The conditions biased for the set's quiescent drain current when it states one (R-pk5a-3): the gate voltage at which a
    /// DC solve of the model draws it at the set's Vds, found by bracketing from the stated gate voltage and bisecting.
    /// </summary>
    private static LargeSignalConditions Quiescent(Context ctx, CmcDataSet set, LargeSignalConditions c, double ambientC, List<string> notes)
    {
        if (c.IdQuiescent is not { } target) return c;
        double vds = c.Vds!.Value;
        string device = ctx.Device(false, "g", "d");
        var settings = HbCircuitRun.Settings();
        double Id(double vgs)
        {
            var (lib, tb) = Read(ValidationBench.Dc(set.Name, device, ambientC, vgs, vds));
            using var nl = new Elaborator(lib).Elaborate(tb);
            var r = NonlinearDcEngine.Run(nl, settings);
            return r.Converged ? r.ProbeCurrents["IPD"] : double.NaN;
        }
        double start = c.Vgs ?? 0, lo = start, hi = start, step = 0.05;
        double fLo = Id(lo) - target, fHi = fLo;
        for (int k = 0; k < 40 && !(fLo <= 0 && fHi >= 0); k++)
        {
            if (!(fLo <= 0)) { lo -= step; fLo = Id(lo) - target; }
            if (!(fHi >= 0)) { hi += step; fHi = Id(hi) - target; }
            step *= 1.5;
        }
        if (!(fLo <= 0 && fHi >= 0))
            throw new ModelingException(set.Name, $"the model draws no {G(target * 1e3)} mA at Vds {G(vds)} V between Vgs {G(lo)} and {G(hi)} V.");
        for (int k = 0; k < 40 && hi - lo > 1e-5; k++)
        {
            double mid = 0.5 * (lo + hi);
            if (Id(mid) - target <= 0) lo = mid; else hi = mid;
        }
        double vgs = 0.5 * (lo + hi);
        notes.Add($"Quiescent: Vgs {G(vgs)} V draws the stated {G(target * 1e3)} mA at Vds {G(vds)} V" +
                  (c.Vgs is { } stated ? $"; the stated Vgs is {G(stated)} V" : ""));
        return c with { Vgs = vgs };
    }

    /// <summary>
    /// The pads a large-signal bench embeds the device in (R-pk5a-2): the document's TwoPorts files, when the set's plane is
    /// before the pads (probe or instrument, probe when unstated, as for S). Other pads are not embedded, and the item says so.
    /// </summary>
    private static (string Gate, string Drain)? LargeSignalPads(Context ctx, CmcDataSet set, List<string> notes)
    {
        var plane = set.Conditions.ReferencePlane ?? ReferencePlane.Probe;
        var p = CmcExtrinsic.Pads(ctx.Doc);
        if (p.Kind == PadsKind.None || plane is not (ReferencePlane.Instrument or ReferencePlane.Probe)) return null;
        if (p.Kind != PadsKind.TwoPorts)
        {
            notes.Add($"Pads: not embedded — a large-signal bench embeds TwoPorts pads only, and these are {p.Kind}");
            return null;
        }
        notes.Add($"Pads: the device between {p.Gate} and {p.Drain}, the terminations at the {Plane(plane)} plane");
        return (DataImport.ResolveSource(ctx.Dir, p.Gate!), DataImport.ResolveSource(ctx.Dir, p.Drain!));
    }

    /// <summary>The drive levels a sweep produced no output at — where HB did not converge.</summary>
    private static int Unconverged(double[] pout) => pout.Count(p => !(p > 0));

    // ── Arithmetic ────────────────────────────────────────────────────────────

    internal static double Dbm(double watts) => watts > 0 ? 10 * Math.Log10(watts * 1e3) : double.NaN;

    /// <summary>RMS of measured − model over the pairs where both are finite; RMS relative to the measured range; count.</summary>
    internal static (double Rms, double Relative, int Count) Error(IEnumerable<(double Meas, double Model)> pairs)
    {
        var list = pairs.Where(p => double.IsFinite(p.Meas) && double.IsFinite(p.Model)).ToList();
        if (list.Count == 0) return (double.NaN, double.NaN, 0);
        double rms = Math.Sqrt(list.Average(p => (p.Meas - p.Model) * (p.Meas - p.Model)));
        double range = list.Max(p => p.Meas) - list.Min(p => p.Meas);
        return (rms, range > 0 ? rms / range : rms, list.Count);
    }

    private static double Rms(double[] meas, double[] model) => Error(meas.Zip(model)).Rms;

    internal static double Quantile(List<double> sorted, double q)
    {
        if (sorted.Count == 0) return double.NaN;
        double x = q * (sorted.Count - 1);
        int i = (int)Math.Floor(x);
        double frac = x - i;
        if (frac == 0 || i + 1 >= sorted.Count) return sorted[i];
        // An unbounded entry (an active reflection's VSWR) makes the quantile unbounded, never NaN.
        return double.IsPositiveInfinity(sorted[i + 1]) ? double.PositiveInfinity : sorted[i] + frac * (sorted[i + 1] - sorted[i]);
    }

    private static Axis PointAxis(NormalisedData nd) =>
        new("point", [.. Enumerable.Range(0, nd.Count).Select(i => (double)i)], labels: [.. nd.Points.Select(p => p.PointId)]);

    /// <summary>Three significant figures as a reader writes them: <c>0.848</c>, <c>25.5</c>, <c>1000</c>, <c>4e-7</c>, never
    /// <c>1E+03</c> or <c>-0</c>.</summary>
    internal static string G(double v)
    {
        if (!double.IsFinite(v)) return v.ToString(CultureInfo.InvariantCulture);
        double a = Math.Abs(v);
        if (a < 1e-15) return "0";
        if (a is >= 1e-3 and < 1e6)
        {
            double unit = Math.Pow(10, Math.Floor(Math.Log10(a)) - 2);
            return (Math.Round(v / unit) * unit + 0.0).ToString("0.######", CultureInfo.InvariantCulture);
        }
        return v.ToString("0.##e0", CultureInfo.InvariantCulture);
    }

    /// <summary><paramref name="values"/> with the ones negligible beside the largest (a solver's 1e-11 V for 0) made 0.</summary>
    internal static IEnumerable<double> Snapped(IEnumerable<double> values)
    {
        var v = values.Where(double.IsFinite).ToList();
        double scale = v.Count > 0 ? v.Max(Math.Abs) : 0;
        return v.Select(x => Math.Abs(x) <= 1e-6 * scale ? 0.0 : x);
    }
    private static string Pct(double v) => (100 * v).ToString("G3", CultureInfo.InvariantCulture) + " %";
    internal static string Mark(bool pass) => pass ? "✓" : "✗";

    private static string Signed(double v) => (v >= 0 ? "+" : "") + G(v);
}

/// <summary>
/// A power sweep's compression point (brief-pk-5a R-pk5a-1): where the gain, falling from the sweep's PEAK gain, first
/// crosses the peak less 1 or 3 dB — 3 when the measured sweep reaches it, 1 when it reaches only that, none otherwise.
/// Referencing the peak rather than the first point keeps a sweep that expands before it compresses honest.
/// </summary>
public static class PowerSweepCompression
{
    /// <summary>3, 1 or 0: the deepest of P3dB and P1dB the gain reaches after its peak.</summary>
    public static int Level(IReadOnlyList<double> gain)
    {
        int k0 = Peak(gain);
        double drop = 0;
        for (int k = k0; k < gain.Count; k++) if (double.IsFinite(gain[k])) drop = Math.Max(drop, gain[k0] - gain[k]);
        return drop >= 3 ? 3 : drop >= 1 ? 1 : 0;
    }

    /// <summary>The input and output power where the gain first falls <paramref name="level"/> dB below its peak, by
    /// linear interpolation between the two points either side; null when it never does.</summary>
    public static (double Pin, double Pout)? At(IReadOnlyList<double> pin, IReadOnlyList<double> pout, IReadOnlyList<double> gain, int level)
    {
        int k0 = Peak(gain);
        double target = gain[k0] - level;
        for (int k = k0; k + 1 < gain.Count; k++)
        {
            if (!(gain[k] >= target && gain[k + 1] <= target)) continue;
            double w = gain[k] == gain[k + 1] ? 0 : (gain[k] - target) / (gain[k] - gain[k + 1]);
            return (pin[k] + w * (pin[k + 1] - pin[k]), pout[k] + w * (pout[k + 1] - pout[k]));
        }
        return null;
    }

    /// <summary><paramref name="y"/> at <paramref name="x0"/>, linearly between the samples of an increasing <paramref name="x"/>.</summary>
    public static double Interpolate(IReadOnlyList<double> x, IReadOnlyList<double> y, double x0)
    {
        if (x0 <= x[0]) return y[0];
        for (int k = 0; k + 1 < x.Count; k++)
            if (x0 <= x[k + 1]) return y[k] + (x0 - x[k]) / (x[k + 1] - x[k]) * (y[k + 1] - y[k]);
        return y[^1];
    }

    private static int Peak(IReadOnlyList<double> gain)
    {
        int k0 = 0;
        for (int k = 1; k < gain.Count; k++) if (double.IsFinite(gain[k]) && !(gain[k] <= gain[k0])) k0 = k;
        return k0;
    }
}
