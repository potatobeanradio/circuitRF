// The diode model as the .cmc carries it (brief PK-6 R-pk6-4), and the operations the `model` verb calls on a Diode
// document: fit, validate, export.
//
//   "Diode": {
//     "Settings": { "Validate": [ "dc_85C" ], "MaxFrequencies": 40,
//                   "Export": { "Cell": "SD-1", "Library": "../Devices", "Symbol": "symbols/diode.csym" } },
//     "Result":   { "TnomC": 25, "Values": { "Is": 1.2e-13, "N": 1.08, …, "Ls": 2e-11, "Cpa": 1e-14, … },
//                   "Report": [ "…" ] },
//     "Network": "…", "Data": "…" }                     (CmcStamps: what the fit read)
//
// The data sets are the Active kind's DcIv and SParams, read through the same importers: vgs is the anode's voltage, vds
// the cathode's (0 when the file states none) and id the anode current (ig when a set has no id: a diode measured on a
// transistor's gate terminals), so a diode's VA/VC/IA columns import as they are.
// Every set is fitted except those Settings.Validate names, which are only compared with the fit. The fit temperature is
// the fitted sets' AmbientC, one for all of them; it becomes the card's Tnom.

using System.Text.Json.Nodes;
using CircuitRF.Engine;
using static CircuitRF.Design.Modeling.CmcExtrinsic;

namespace CircuitRF.Design.Modeling.Diode;

/// <summary>Where an exported diode cell goes: its name, the library folder (relative to the <c>.cmc</c>) and an optional symbol.</summary>
public sealed record DiodeExportSettings(string Cell, string Library, string? Symbol = null);

/// <summary>The diode step's settings.</summary>
public sealed record DiodeStepSettings
{
    /// <summary>Data sets held out of the fit and only compared with it.</summary>
    public IReadOnlyList<string> Validate { get; init; } = [];
    /// <summary>At most this many frequencies of each bias are fitted, spread evenly; every one is compared.</summary>
    public int MaxFrequencies { get; init; } = 40;
    public DiodeExportSettings? Export { get; init; }

    public static DiodeStepSettings Default { get; } = new();

    public static DiodeStepSettings Parse(JsonNode node, string f)
    {
        var o = Obj(node, f);
        Only(o, f, ["Validate", "MaxFrequencies", "Export"]);
        DiodeExportSettings? export = null;
        if (o["Export"] is { } en)
        {
            string g = $"{f}.Export";
            var e = Obj(en, g);
            Only(e, g, ["Cell", "Library", "Symbol"]);
            export = new DiodeExportSettings(Str(e, "Cell", $"{g}.Cell")!, Str(e, "Library", $"{g}.Library")!, Str(e, "Symbol", $"{g}.Symbol", required: false));
            if (CircuitRF.Design.Cells.NameValidator.Validate(export.Cell) is { } why)
                throw new CmcFormatException($"{g}.Cell", $"'{export.Cell}' is not a cell name: {why}");
        }
        IReadOnlyList<string> validate = o["Validate"] is JsonArray va
            ? [.. va.Select((x, i) => x is JsonValue v && v.TryGetValue<string>(out var t) ? t : throw new CmcFormatException($"{f}.Validate[{i}]", "it is not a data set's name."))]
            : o["Validate"] is null ? [] : throw new CmcFormatException($"{f}.Validate", "it is not a list of data set names.");
        int max = 40;
        if (Num(o, "MaxFrequencies", $"{f}.MaxFrequencies") is { } m)
        {
            if (m < 3 || m != Math.Floor(m)) throw new CmcFormatException($"{f}.MaxFrequencies", "it is a whole number, at least 3.");
            max = (int)m;
        }
        return new DiodeStepSettings { Validate = validate, MaxFrequencies = max, Export = export };
    }

    public JsonNode ToJson()
    {
        var o = new JsonObject();
        if (Validate.Count > 0) o["Validate"] = new JsonArray([.. Validate.Select(v => (JsonNode)v)]);
        if (MaxFrequencies != 40) o["MaxFrequencies"] = MaxFrequencies;
        if (Export is { } e)
        {
            var eo = new JsonObject { ["Cell"] = e.Cell, ["Library"] = e.Library };
            if (e.Symbol is not null) eo["Symbol"] = e.Symbol;
            o["Export"] = eo;
        }
        return o;
    }
}

/// <summary>What a diode fit leaves in the document: the Diode component's parameters and the extrinsics, the temperature
/// they were fitted at, and the report.</summary>
public sealed record DiodeStepRecord
{
    public double TnomC { get; init; }
    public IReadOnlyDictionary<string, double> Values { get; init; } = new Dictionary<string, double>(StringComparer.Ordinal);
    public IReadOnlyList<string> Report { get; init; } = [];

    public static DiodeStepRecord Parse(JsonNode node, string f)
    {
        var o = Obj(node, f);
        Only(o, f, ["TnomC", "Values", "Report"]);
        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (k, v) in Obj(o["Values"] ?? new JsonObject(), $"{f}.Values"))
        {
            if (!DiodeFit.JunctionNames.Contains(k) && !DiodeFit.ExtrinsicNames.Contains(k))
                throw new CmcFormatException($"{f}.Values.{k}", $"it is not a diode value; they are {string.Join(", ", DiodeFit.JunctionNames.Concat(DiodeFit.ExtrinsicNames))}.");
            values[k] = NumberOf(v, $"{f}.Values.{k}");
        }
        return new DiodeStepRecord
        {
            TnomC = Num(o, "TnomC", $"{f}.TnomC") ?? throw new CmcFormatException($"{f}.TnomC", "it is missing."),
            Values = values,
            Report = o["Report"] is JsonArray r ? [.. r.Select((x, i) => x is JsonValue v && v.TryGetValue<string>(out var t) ? t
                                                               : throw new CmcFormatException($"{f}.Report[{i}]", "it is not text."))] : [],
        };
    }

    public JsonNode ToJson()
    {
        var values = new JsonObject();
        foreach (string k in DiodeFit.JunctionNames.Concat(DiodeFit.ExtrinsicNames))
            if (Values.TryGetValue(k, out double v)) values[k] = v;
        var o = new JsonObject { ["TnomC"] = TnomC, ["Values"] = values };
        if (Report.Count > 0) o["Report"] = new JsonArray([.. Report.Select(x => (JsonNode)x)]);
        return o;
    }
}

/// <summary>A diode validation: one item per data set, each with whether it is within <see cref="DiodeStep.Tolerances"/>.</summary>
public sealed record DiodeValidation(IReadOnlyList<(DiodeSetMetrics Metrics, bool Fitted, bool Passed)> Items, IReadOnlyList<string> Notes)
{
    public bool Passed => Items.All(i => i.Passed);
}

public static class DiodeStep
{
    public const string StepName = "Diode";

    /// <summary>What a diode validation holds a data set to: the DC current within 10 % RMS above the floor, and S11 and S22
    /// within VSWR 1.2 of the data — the reflection tolerance a process kit holds its transistors to.</summary>
    public static (double DcRms, double Vswr) Tolerances { get; } = (0.10, 1.2);

    public static DiodeStepSettings Settings(CmcDocument doc) =>
        Step(doc)?["Settings"] is { } n ? DiodeStepSettings.Parse(n, $"Steps.{StepName}.Settings") : DiodeStepSettings.Default;

    public static DiodeStepRecord? Record(CmcDocument doc) =>
        Step(doc)?["Result"] is { } n ? DiodeStepRecord.Parse(n, $"Steps.{StepName}.Result") : null;

    /// <summary>The block's keys checked — <see cref="CmcFile.Validate"/>'s call.</summary>
    public static void Validate(CmcDocument doc)
    {
        if (Step(doc) is not { } o) return;
        if (doc.Kind != CmcKind.Diode)
            throw new CmcFormatException($"Steps.{StepName}", $"a {doc.Kind} document has no diode step.");
        Only(o, $"Steps.{StepName}", ["Settings", "Result", CmcStamps.NetworkKey, CmcStamps.DataKey]);
        var s = Settings(doc);
        foreach (string name in s.Validate)
            if (doc.DataSets.All(d => d.Name != name))
                throw new CmcFormatException($"Steps.{StepName}.Settings.Validate", $"no data set is named '{name}'.");
        Record(doc);
    }

    public static CmcDocument WithSettings(CmcDocument doc, DiodeStepSettings settings)
    {
        var steps = StepsCopy(doc);
        var o = steps[StepName] as JsonObject ?? new JsonObject();
        o["Settings"] = settings.ToJson();
        steps[StepName] = o;
        return doc with { Steps = steps };
    }

    public static CmcDocument Apply(CmcDocument doc, DiodeStepSettings settings, DiodeStepRecord record)
    {
        var steps = StepsCopy(doc);
        steps[StepName] = new JsonObject { ["Settings"] = settings.ToJson(), ["Result"] = record.ToJson() };
        return doc with { Steps = steps };
    }

    private static JsonObject? Step(CmcDocument doc) =>
        doc.Steps is JsonObject s && s[StepName] is { } n ? Obj(n, $"Steps.{StepName}") : null;

    private static JsonObject StepsCopy(CmcDocument doc) =>
        doc.Steps is JsonObject s ? (JsonObject)JsonNode.Parse(s.ToJsonString())! : new JsonObject();

    // ── The data ──────────────────────────────────────────────────────────────

    /// <summary>A data set as the diode fit reads it: its DC points, or its S biases, and its temperature.</summary>
    internal sealed record DiodeSet(CmcDataSet Set, double TemperatureC, IReadOnlyList<DiodeDcPoint> Dc, IReadOnlyList<DiodeSPoint> S)
    {
        /// <summary>What was left out of the set before it was fitted or compared, one sentence each.</summary>
        public IReadOnlyList<string> Notes { get; init; } = [];
    }

    internal static IReadOnlyList<DiodeSet> Sets(CmcDocument doc, IReadOnlyDictionary<string, NormalisedData> data)
    {
        var sets = new List<DiodeSet>();
        foreach (var set in doc.DataSets.Where(s => s.Kind is DataSetKind.DcIv or DataSetKind.SParams))
        {
            if (!data.TryGetValue(set.Name, out var nd)) throw new ModelingException(set.Name, "its data is not open.");
            var points = nd.Points.Select((p, k) => (p, k)).Where(t => !t.p.Excluded).ToList();
            var temps = points.Select(t => t.p.AmbientC).Where(double.IsFinite).Distinct().ToList();
            double t = set.Conditions.AmbientC ?? (temps.Count == 1 ? temps[0]
                : throw new ModelingException(set.Name, temps.Count == 0
                    ? "it states no temperature; give it one (--condition AmbientC=25)."
                    : $"its points are at {temps.Count} temperatures; a diode data set is at one."));
            if (set.Kind == DataSetKind.DcIv)
            {
                // The anode current; a diode measured on a transistor's gate terminals states it as ig, so that is read when
                // the set has no id at all.
                bool gate = points.All(x => !double.IsFinite(x.p.Id)) && points.Any(x => double.IsFinite(x.p.Ig));
                var dc = points.Select(x => (x.p, I: gate ? x.p.Ig : x.p.Id)).Where(x => double.IsFinite(x.I))
                               .Select(x => new DiodeDcPoint(x.p.PointId, x.p.Vgs - (double.IsFinite(x.p.Vds) ? x.p.Vds : 0), x.I)).ToList();
                sets.Add(new DiodeSet(set, t, dc, []));
            }
            else
            {
                int nf = nd.FrequenciesHz!.Length;
                var sp = points.Select(x => new DiodeSPoint(x.p.PointId, x.p.Vgs - (double.IsFinite(x.p.Vds) ? x.p.Vds : 0), nd.FrequenciesHz!,
                                                            [.. Enumerable.Range(0, nf * 4).Select(e => nd.S![x.k * nf * 4 + e])], nd.Z0)
                                                            { I = Math.Max(double.IsFinite(x.p.Id) ? Math.Abs(x.p.Id) : 0, double.IsFinite(x.p.Ig) ? Math.Abs(x.p.Ig) : 0) })
                               .ToList();
                sets.Add(new DiodeSet(set, t, [], sp));
            }
        }

        // An S bias whose stated current is the DC sweep's compliance was not at its stated voltage: the analyser held the
        // current and the junction sat wherever that current put it. It is left out, as the DC points at compliance are.
        var held = DiodeFit.Compliance([.. sets.SelectMany(x => x.Dc)]);
        double rev = held.Where(p => p.V < 0).Select(p => Math.Abs(p.I)).DefaultIfEmpty(double.NaN).Min();
        double fwd = held.Where(p => p.V > 0).Select(p => Math.Abs(p.I)).DefaultIfEmpty(double.NaN).Min();
        for (int k = 0; k < sets.Count; k++)
        {
            if (sets[k].S.Count == 0) continue;
            bool At(DiodeSPoint b) => (b.V < 0 ? rev : fwd) is var c && double.IsFinite(c) && b.I >= 0.998 * c;
            var out_ = sets[k].S.Where(At).ToList();
            if (out_.Count == 0) continue;
            sets[k] = sets[k] with
            {
                S = [.. sets[k].S.Where(b => !At(b))],
                Notes = [$"{sets[k].Set.Name}: {out_.Count} bias(es) ({string.Join(", ", out_.Select(b => DiodeFit.G(b.V) + " V"))}) state the DC " +
                         $"sweep's compliance current, so the junction was not at the stated voltage; left out."],
            };
        }
        return sets;
    }

    // ── The operations ────────────────────────────────────────────────────────

    /// <summary>Fits the document's diode and writes the result into it. Refused or cancelled, nothing is written.</summary>
    public static DiodeStepRecord FitFile(string cmcPath, RunControl? rc = null)
    {
        var (doc, data, s) = Open(cmcPath, rc);
        var record = Fit(doc, data, s, rc);
        rc?.ThrowIfCancellationRequested();
        CmcFile.Write(cmcPath, CmcStamps.Stamp(Apply(doc, s, record), StepName, CmcStamps.DataDigest(cmcPath, doc), cmcPath));
        return record;
    }

    /// <summary>The fit <see cref="FitFile"/> runs, on an open document; nothing is written.</summary>
    public static DiodeStepRecord Fit(CmcDocument doc, IReadOnlyDictionary<string, NormalisedData> data, DiodeStepSettings s, RunControl? rc = null)
    {
        if (doc.Kind != CmcKind.Diode) throw new ModelingException("Kind", $"a {doc.Kind} document has no diode step.");
        var all = Sets(doc, data);
        var fitted = all.Where(x => !s.Validate.Contains(x.Set.Name)).ToList();
        var dcSets = fitted.Where(x => x.Set.Kind == DataSetKind.DcIv).ToList();
        if (dcSets.Count == 0)
            throw new ModelingException($"Steps.{StepName}", "no DC I–V data set is fitted; import one (--as DcIv), or take it out of Settings.Validate.");
        var temps = fitted.Select(x => x.TemperatureC).Distinct().ToList();
        if (temps.Count > 1)
            throw new ModelingException($"Steps.{StepName}",
                $"the fitted sets are at {string.Join(", ", temps.Select(DiodeFit.G))} °C; a diode is fitted at one temperature. " +
                "Name the others in Settings.Validate, and they are compared with the fit at their own.");
        double t = temps[0];
        var lines = new List<string>();
        var p = DiodeFit.FitDc([.. dcSets.SelectMany(x => x.Dc)], t, lines);
        rc?.ThrowIfCancellationRequested();
        var sSets = fitted.Where(x => x.Set.Kind == DataSetKind.SParams).ToList();
        if (sSets.Count > 0) DiodeFit.FitS([.. sSets.SelectMany(x => x.S)], t, p, lines, s.MaxFrequencies);
        else
        {
            foreach (string k in new[] { "Cj0", "Tt", "Ls", "Cpa", "Cpc", "Cp" }) p[k] = 0;
            p["Vj"] = 1; p["M"] = 0.5; p["Fc"] = DiodeFit.Fc;
            lines.Add("charge: no S-parameters fitted, so no capacitance, transit time or extrinsic element is modelled.");
        }
        foreach (var x in fitted) lines.AddRange(Compare(x, p, t).Lines);
        return new DiodeStepRecord { TnomC = t, Values = p, Report = lines };
    }

    private static DiodeSetMetrics Compare(DiodeSet x, IReadOnlyDictionary<string, double> p, double tnom)
    {
        var m = x.Set.Kind == DataSetKind.DcIv ? DiodeFit.CompareDc(x.Set.Name, x.Dc, p, x.TemperatureC, tnom)
                                               : DiodeFit.CompareS(x.Set.Name, x.S, p, x.TemperatureC, tnom);
        return x.Notes.Count == 0 ? m : m with { Lines = [.. x.Notes, .. m.Lines], MetricLine = m.MetricLine + x.Notes.Count };
    }

    /// <summary>
    /// Compares the fitted diode with every DcIv and SParams set of the document — the held-out ones and the fitted ones — at
    /// <see cref="Tolerances"/>. Refused with no fit, or a stale one.
    /// </summary>
    public static DiodeValidation ValidateFile(string cmcPath, RunControl? rc = null)
    {
        var (doc, data, s) = Open(cmcPath, rc);
        var record = Record(doc) ?? throw new ModelingException($"Steps.{StepName}", "nothing is fitted yet; fit before validating.");
        if (CmcStamps.StaleSteps(cmcPath, doc).Contains(StepName))
            throw new ModelingException($"Steps.{StepName}", CmcStamps.Describe([StepName]));
        var items = new List<(DiodeSetMetrics, bool, bool)>();
        foreach (var x in Sets(doc, data))
        {
            rc?.ThrowIfCancellationRequested();
            var m = Compare(x, record.Values, record.TnomC);
            bool ok = x.Set.Kind == DataSetKind.DcIv
                ? !(m.DcRmsRelative > Tolerances.DcRms)
                : !(m.WorstVswr11 > Tolerances.Vswr) && !(m.WorstVswr22 > Tolerances.Vswr);
            items.Add((m, !s.Validate.Contains(x.Set.Name), ok));
        }
        var notes = new List<string>
        {
            $"tolerances: DC current within {DiodeFit.Pct(Tolerances.DcRms)} RMS above the floor; S11 and S22 within VSWR {DiodeFit.G(Tolerances.Vswr)} of the data.",
        };
        return new DiodeValidation(items, notes);
    }

    /// <summary>
    /// Creates the fitted diode as a cell where <c>Settings.Export</c> says. Refuses with no fit, a stale fit or an existing
    /// cell name; the document itself is not changed.
    /// </summary>
    public static DiodeExportResult ExportFile(string cmcPath)
    {
        var doc = CmcFile.Read(cmcPath);
        var e = Settings(doc).Export ?? throw new ModelingException($"Steps.{StepName}.Settings.Export", "it names no cell and library to export to.");
        var record = Record(doc) ?? throw new ModelingException($"Steps.{StepName}", "nothing is fitted yet; fit before exporting.");
        if (CmcStamps.StaleSteps(cmcPath, doc).Contains(StepName))
            throw new ModelingException($"Steps.{StepName}", CmcStamps.Describe([StepName]));
        return DiodeCellExport.Export(Resolve(cmcPath, e.Library), e.Cell, record, e.Symbol is null ? null : Resolve(cmcPath, e.Symbol));
    }

    private static (CmcDocument, IReadOnlyDictionary<string, NormalisedData>, DiodeStepSettings) Open(string cmcPath, RunControl? rc)
    {
        var doc = CmcFile.Read(cmcPath);
        var data = new CmcCache(cmcPath).Open(doc, rc).Data;
        return (doc, data, Settings(doc));
    }

    private static string Resolve(string cmcPath, string relative) =>
        DataImport.ResolveSource(Path.GetDirectoryName(Path.GetFullPath(cmcPath))!, relative);
}
