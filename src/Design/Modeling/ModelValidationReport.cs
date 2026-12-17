// The Model Validation Report (brief-modelcomposer-11 R-mc11-6): one run that shows the model's fit to every kind of data
// the document holds and what it predicts as a power amplifier, as DataSets the Data Display draws, a one-line summary per
// result, and every testbench it ran.
//
//   DC         each DC and pulsed I–V set, measured against model (the validation's own items, R-mc11-4).
//   Thermal    with a self-heating model and DC data at one or more ambients: each DC point's equivalent junction
//              temperature — where the isothermal model carries the measured current — against its dissipated power, the
//              slope per ambient against the model's Rth there, and the DC error where the device is hottest.
//   Charge     the model's Qg and Qd against the line integral of the measured capacitances, over (vgs, vds), as a
//              difference map in % of each charge's range.
//   C–V        each capacitance, and the circuit set Cgs Cgd Cds Cm, against vgs at a family of fixed vds and against vds at
//              a family of fixed vgs — the model's curves with the measured points nearest each fixed voltage.
//   S          every S set (each at its own ambient), with the chosen biases picked out for the plots.
//   PA modes   for Class B, J, F and F⁻¹ (any of harmonicaRF's classes) — harmonicaRF's own method: each class's
//              INTRINSIC terminations to the fifth harmonic from PaClassPresets (Z0 = R_opt), carried to the extrinsic
//              plane in closed form through the model's own extrinsic network with the device's output capacitance
//              linearized at the intrinsic DC bias (ComposedClassLoads in src/Harmonica — the transform harmonicaRF's own
//              presets use for a composed DUT: the drain-side two-port with both gates AC-shorted); the
//              source's 2f0 as the user states. Then a loadpull of the fundamental over a disc about the class's own
//              fundamental load: the performance at that load, at the maximum-power and maximum-efficiency loads (MXP,
//              MXE) at the stated compression through RfCore's loadpull surface — the Data Display's performance summary —
//              and the region of the disc where HB converged up to that compression.
//
// Ahead of them, Coverage: every data set's bias points at the device plane, and the PA bias — where the model was fitted
// and checked, for the designer who did not build it. Each section also states the conditions that reproduce it and its
// scorecard rows; ModelReportCard holds the card those make, with where the model is backed by data and how it was fitted.
//
// Everything runs through the run services validation uses; the report writes a folder: report.npy (one group per
// section), report.json (the card), summary.txt (the card as text), and testbenches/ with the .cnl each section ran. The Data Display document and the
// dialog that sets these options belong to the window (MC-15); this is the headless half both the window and the model
// verb call. A cancelled report writes nothing.

using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Design.Circuit;
using CircuitRF.Engine;
using CircuitRF.Engine.Modeling;
using CircuitRF.Harmonica;
using RfCore.Data;
using RfCore.Export;
using RfCore.Loadpull;

namespace CircuitRF.Design.Modeling;

/// <summary>The PA conditions a report resolves (<see cref="ModelValidationReport.ResolvePaConditions"/>): each value with where
/// it came from in a few words — "fT/8, fT 7.75 GHz", "from the knee".</summary>
public sealed record PaDefaults(double FrequencyHz, string FrequencyHint, double Vgs, string VgsHint, double Vds, string VdsHint,
                                double RoptOhms, string RoptHint, Complex SourceZ, string SourceHint);

/// <summary>What a report includes and how (R-mc11-6). Every field has the default the dialog opens on.</summary>
public sealed record ReportOptions
{
    public bool Dc { get; init; } = true;
    public bool Thermal { get; init; } = true;
    public bool Charge { get; init; } = true;
    public bool CapacitanceSlices { get; init; } = true;
    public bool SParams { get; init; } = true;
    public bool PaModes { get; init; } = true;
    /// <summary>Each measured power sweep or loadpull against the model, at compression.</summary>
    public bool LargeSignal { get; init; } = true;
    /// <summary>The model's noise parameters against each bias the Noise step lists (KN-3).</summary>
    public bool Noise { get; init; } = true;

    /// <summary>The biases the S plots pick out (the nearest measured point of each set); empty: the lowest, middle and
    /// highest drain current of each set.</summary>
    public IReadOnlyList<(double Vgs, double Vds)> SBiases { get; init; } = [];

    /// <summary>Every measured bias of each S set, in place of <see cref="SBiases"/> (the document's <c>"SBiases": "all"</c>).</summary>
    public bool SEveryBias { get; init; }

    /// <summary>The fixed drain and gate voltages of the C–V families; empty: five spread over the data.</summary>
    public IReadOnlyList<double> FixedVds { get; init; } = [];
    public IReadOnlyList<double> FixedVgs { get; init; } = [];

    public IReadOnlyList<PaClass> Modes { get; init; } = [PaClass.B, PaClass.J, PaClass.F, PaClass.FInverse];
    /// <summary>The fundamental, Hz; null: a measured large-signal set's frequency, else an eighth of the model's fT at the
    /// PA bias — far enough below fT that the device has gain to compress.</summary>
    public double? FrequencyHz { get; init; }
    /// <summary>The PA bias at the device plane; null: a measured large-signal set's drain voltage and quiescent current,
    /// else half the largest measured vds — the drain swings to about twice its bias, so the swing stays inside the data —
    /// and the vgs where the model's drain current is 2 % of Imax at that vds (class AB just above threshold).</summary>
    public double? Vgs { get; init; }
    public double? Vds { get; init; }
    public int MaxHarmonic { get; init; } = 5;
    /// <summary>The source's fundamental impedance; null: the conjugate of the model's input impedance at the bias, loaded
    /// by <see cref="RoptOhms"/>.</summary>
    public Complex? SourceZ { get; init; }
    /// <summary>The source's 2f0 termination at the extrinsic plane; null: a short. Higher harmonics are shorted.</summary>
    public Complex? Source2f0 { get; init; }
    /// <summary>The optimum load resistance R_opt each class's intrinsic terminations are scaled to (harmonicaRF's presets
    /// take it as their Z0); null: 2·(vds − vknee)/Imax, vknee taken as a tenth of vds and Imax the largest drain current in
    /// the I–V data.</summary>
    public double? RoptOhms { get; init; }
    /// <summary>The loadpull disc, centred on each class's own fundamental load: rings out to <see cref="GammaRadius"/> (in
    /// Γ renormalised to that load), each with <see cref="Spokes"/> points, and its centre.</summary>
    public double GammaRadius { get; init; } = 0.75;
    public int Rings { get; init; } = 6;
    public int Spokes { get; init; } = 12;
    /// <summary>The first drive, dBm. Low enough for a high-gain stage at the default fT/8 frequency: this GaN example's class
    /// loads are within 5 dB of P-1dB at −10 dBm there, and a first rung that high leaves the tickle too far behind to warm-start.</summary>
    public double PinStart { get; init; } = -30;
    public double PinStep { get; init; } = 1;
    public double PinMax { get; init; } = 40;
    public double Compression { get; init; } = 3;
    /// <summary>A comparison's quiescent drain current, A: each model is biased at the gate voltage at which it draws this at
    /// the drain voltage; null takes the stated gate voltage or the measurement's. Not stored with the document.</summary>
    public double? Idq { get; init; }
    /// <summary>A comparison's DC-IV grid: gate voltages <c>Lo</c> to <c>Hi</c> by <c>Step</c>, drain voltages 0 to
    /// <c>VdsMax</c>; null takes the I–V data's span, else one around the bias. Not stored with the document.</summary>
    public (double Lo, double Hi, double Step, double VdsMax)? DcivGrid { get; init; }

    public static ReportOptions Default { get; } = new();

    // ── The document (Steps.Report.Settings) ─────────────────────────────────

    private static readonly string[] Keys =
    [
        "Sections", "SBiases", "FixedVds", "FixedVgs", "Modes", "FrequencyHz", "Vgs", "Vds", "MaxHarmonic", "SourceZ", "Source2f0",
        "RoptOhms", "GammaRadius", "Rings", "Spokes", "PinStart", "PinStep", "PinMax", "Compression",
    ];
    private static readonly string[] SectionNames = ["Dc", "Thermal", "Charge", "CapacitanceSlices", "SParams", "PaModes", "LargeSignal", "Noise"];

    public static ReportOptions Parse(JsonNode node, string f)
    {
        var o = CmcExtrinsic.Obj(node, f);
        CmcExtrinsic.Only(o, f, Keys);
        var d = Default;
        double? N(string k) => CmcExtrinsic.Num(o, k, $"{f}.{k}");
        double[] Ns(string k) => o[k] is JsonArray a ? [.. a.Select((x, i) => CmcExtrinsic.NumberOf(x, $"{f}.{k}[{i}]"))] : [];
        Complex? Z(string k) => o[k] is { } z ? CurrentFitSettings.Pair(z, $"{f}.{k}") is var (re, im) ? new Complex(re, im) : null : null;
        var sections = o["Sections"] is { } sn ? CurrentFitSettings.Names(sn, $"{f}.Sections") : SectionNames;
        foreach (string s in sections)
            if (!SectionNames.Contains(s)) throw new CmcFormatException($"{f}.Sections", $"'{s}' is not one of {string.Join(", ", SectionNames)}.");
        var modes = o["Modes"] is { } mn
            ? [.. CurrentFitSettings.Names(mn, $"{f}.Modes").Select(m => Enum.TryParse<PaClass>(m, out var v) ? v
                : throw new CmcFormatException($"{f}.Modes", $"'{m}' is not one of {string.Join(", ", Enum.GetNames<PaClass>())}."))]
            : d.Modes;
        bool every = o["SBiases"] is JsonValue sv && (sv.TryGetValue(out string? word)
            ? word == "all" ? true : throw new CmcFormatException($"{f}.SBiases", $"'{word}' is not a list of [vgs, vds] pairs or \"all\".")
            : throw new CmcFormatException($"{f}.SBiases", "expected a list of [vgs, vds] pairs or \"all\"."));
        var biases = o["SBiases"] is JsonArray ba
            ? [.. ba.Select((x, i) => CurrentFitSettings.Pair(x!, $"{f}.SBiases[{i}]"))] : new List<(double, double)>();
        return new ReportOptions
        {
            Dc = sections.Contains("Dc"), Thermal = sections.Contains("Thermal"), Charge = sections.Contains("Charge"),
            CapacitanceSlices = sections.Contains("CapacitanceSlices"), SParams = sections.Contains("SParams"),
            PaModes = sections.Contains("PaModes"), LargeSignal = sections.Contains("LargeSignal"), Noise = sections.Contains("Noise"),
            SBiases = biases, SEveryBias = every, FixedVds = Ns("FixedVds"), FixedVgs = Ns("FixedVgs"), Modes = modes,
            FrequencyHz = N("FrequencyHz"), Vgs = N("Vgs"), Vds = N("Vds"), MaxHarmonic = (int)(N("MaxHarmonic") ?? d.MaxHarmonic),
            SourceZ = Z("SourceZ"), Source2f0 = Z("Source2f0"), RoptOhms = N("RoptOhms"),
            GammaRadius = N("GammaRadius") ?? d.GammaRadius, Rings = (int)(N("Rings") ?? d.Rings), Spokes = (int)(N("Spokes") ?? d.Spokes),
            PinStart = N("PinStart") ?? d.PinStart, PinStep = N("PinStep") ?? d.PinStep, PinMax = N("PinMax") ?? d.PinMax,
            Compression = N("Compression") ?? d.Compression,
        };
    }

    public JsonNode ToJson()
    {
        var d = Default;
        var o = new JsonObject();
        bool[] on = [Dc, Thermal, Charge, CapacitanceSlices, SParams, PaModes, LargeSignal, Noise];
        if (on.Any(x => !x)) o["Sections"] = new JsonArray([.. SectionNames.Where((_, i) => on[i]).Select(s => (JsonNode)s)]);
        if (SEveryBias) o["SBiases"] = "all";
        else if (SBiases.Count > 0) o["SBiases"] = new JsonArray([.. SBiases.Select(b => (JsonNode)new JsonArray(b.Vgs, b.Vds))]);
        if (FixedVds.Count > 0) o["FixedVds"] = new JsonArray([.. FixedVds.Select(v => (JsonNode)v)]);
        if (FixedVgs.Count > 0) o["FixedVgs"] = new JsonArray([.. FixedVgs.Select(v => (JsonNode)v)]);
        if (!Modes.SequenceEqual(d.Modes)) o["Modes"] = new JsonArray([.. Modes.Select(m => (JsonNode)m.ToString())]);
        void Opt(string k, double? v) { if (v is { } x) o[k] = x; }
        void Z(string k, Complex? z) { if (z is { } c) o[k] = new JsonArray(c.Real, c.Imaginary); }
        Opt("FrequencyHz", FrequencyHz); Opt("Vgs", Vgs); Opt("Vds", Vds);
        if (MaxHarmonic != d.MaxHarmonic) o["MaxHarmonic"] = MaxHarmonic;
        Z("SourceZ", SourceZ); Z("Source2f0", Source2f0); Opt("RoptOhms", RoptOhms);
        if (GammaRadius != d.GammaRadius) o["GammaRadius"] = GammaRadius;
        if (Rings != d.Rings) o["Rings"] = Rings;
        if (Spokes != d.Spokes) o["Spokes"] = Spokes;
        if (PinStart != d.PinStart) o["PinStart"] = PinStart;
        if (PinStep != d.PinStep) o["PinStep"] = PinStep;
        if (PinMax != d.PinMax) o["PinMax"] = PinMax;
        if (Compression != d.Compression) o["Compression"] = Compression;
        return o;
    }
}

/// <summary>One section of a report: its name, its DataSet, its summary lines, and the testbenches it ran (file name →
/// text).</summary>
public sealed record ReportSection(string Name, DataSet Data, IReadOnlyList<string> Lines, IReadOnlyDictionary<string, string> Files)
{
    /// <summary>What the section ran at, enough to reproduce it; a line indented two spaces belongs to the one above.</summary>
    public IReadOnlyList<string> Conditions { get; init; } = [];
    /// <summary>Its scorecard rows.</summary>
    public IReadOnlyList<ScoreRow> Scores { get; init; } = [];
    /// <summary>Its tables, and what they share (<see cref="SectionText.Tables"/>).</summary>
    public IReadOnlyList<ReportTable> Tables { get; init; } = [];
    public IReadOnlyList<string> TableNotes { get; init; } = [];
    /// <summary>The section's first line says in a sentence what its tables show, so a page with the tables omits it.</summary>
    public bool TablesSummarise { get; init; }
    /// <summary>Its results as tables, and the lines they do not carry (<see cref="SectionText.ResultTables"/>).</summary>
    public IReadOnlyList<ReportTable> ResultTables { get; init; } = [];
    public IReadOnlyList<string> ResultNotes { get; init; } = [];
    /// <summary>Its conditions as tables, and the lines they do not carry (<see cref="SectionText.ConditionTables"/>).</summary>
    public IReadOnlyList<ReportTable> ConditionTables { get; init; } = [];
    public IReadOnlyList<string> ConditionNotes { get; init; } = [];
    /// <summary>Further groups the section's plots read beside its own (a comparison's two loadpulls), each written as a group
    /// of <c>report.npy</c> under its name.</summary>
    public IReadOnlyDictionary<string, DataSet> Groups { get; init; } = new Dictionary<string, DataSet>();
}

/// <summary>A report: the model it ran, its sections in order, and its card.</summary>
public sealed record ModelReport(string ModelPath, IReadOnlyList<ReportSection> Sections)
{
    public IReadOnlyList<string> Lines => [.. Sections.SelectMany(s => s.Lines)];
    public ReportCard Card { get; init; } = new();
}

public static partial class ModelValidationReport
{
    public const string StepName = "Report";

    // ── The document ──────────────────────────────────────────────────────────

    /// <summary>The report's options as the document stores them. A report that states no Compression takes the Validate
    /// step's, so the report's measured loadpull items and its PA classes are read at the compression the Validate step
    /// compares at (issue #121: a Validate step at 1 dB still produced a report at the 3 dB default).</summary>
    public static ReportOptions Options(CmcDocument doc)
    {
        var n = doc.Steps is JsonObject s && s[StepName] is JsonObject o ? o["Settings"] : null;
        var options = n is not null ? ReportOptions.Parse(n, $"Steps.{StepName}.Settings") : ReportOptions.Default;
        return n?["Compression"] is null ? options with { Compression = ModelValidation.Settings(doc).Compression } : options;
    }

    public static void Validate(CmcDocument doc)
    {
        if (doc.Steps is not JsonObject s || s[StepName] is not { } n) return;
        CmcExtrinsic.Only(CmcExtrinsic.Obj(n, $"Steps.{StepName}"), $"Steps.{StepName}", ["Settings"]);
        Options(doc);
    }

    public static CmcDocument WithOptions(CmcDocument doc, ReportOptions options)
    {
        var steps = doc.Steps is JsonObject s ? (JsonObject)JsonNode.Parse(s.ToJsonString())! : new JsonObject();
        // The Compression is stored only where it differs from the Validate step's, which an unstated one follows.
        var settings = options.ToJson().AsObject();
        settings.Remove("Compression");
        if (options.Compression != ModelValidation.Settings(doc).Compression) settings["Compression"] = options.Compression;
        steps[StepName] = new JsonObject { ["Settings"] = settings };
        return doc with { Steps = steps };
    }

    // ── The run ───────────────────────────────────────────────────────────────

    /// <summary>
    /// The report of <paramref name="cmodelPath"/> — or, when null, of the document's current state exported into its
    /// cache — against the document's data (R-mc11-6). Throws <see cref="OperationCanceledException"/> when cancelled.
    /// </summary>
    public static ModelReport Generate(string cmcPath, string? cmodelPath = null, ReportOptions? options = null, RunControl? rc = null)
    {
        cmcPath = Path.GetFullPath(cmcPath);
        var doc = CmcFile.Read(cmcPath);
        options ??= Options(doc);

        // The validation's items carry the DC, pulsed and S sections; it also exports the current state when asked to.
        var fitSets = doc.DataSets.Where(s => s.Kind is DataSetKind.DcIv or DataSetKind.PulsedIv or DataSetKind.SParams or DataSetKind.LargeSignal)
                                  .Where(s => s.Kind switch { DataSetKind.SParams => options.SParams, DataSetKind.LargeSignal => options.LargeSignal, _ => options.Dc })
                                  .Select(s => s.Name).ToList();
        // An empty DataSets would mean every set — the large-signal ones included — so with none to validate there is no run.
        var (modelPath, data, work) = ModelValidation.Prepare(cmcPath, doc, cmodelPath, rc);
        // The items are graded as the Validate step grades them — its tolerances, biases and compression reference — at the
        // report's compression (issue #121: the report ran on the defaults, so a loadpull file was read at 3 dB whatever
        // either step said).
        var settings = ModelValidation.Settings(doc) with { Compression = options.Compression };
        var validation = fitSets.Count > 0
            ? ModelValidation.Run(cmcPath, doc, data, modelPath, settings with { DataSets = fitSets }, work, rc)
            : new ValidationResult(modelPath, [], []);
        // A model FOLDER is a part placed by its own netlist (a device a worker evaluates): the validation's comparisons
        // with measurement are its report; the sections that evaluate a composed model's own equations are left out.
        var part = Directory.Exists(validation.ModelPath) ? ValidationPart.Open(validation.ModelPath) : null;
        var ctx = new ModelValidation.Context(cmcPath, doc, data, validation.ModelPath,
                                              part is null ? CmodelFile.Read(validation.ModelPath) : null,
                                              settings with { MaxHarmonic = options.MaxHarmonic }, work, rc) { Part = part };
        var program = part is null ? ComposedCoreProgram.Compile(ctx.Model, "report") : null;

        var sections = new List<ReportSection>();
        PaBiasPoint? paBias = null;
        if (options.Dc && validation.Items.Any(i => i.Kind is ValidationKind.DcIv or ValidationKind.PulsedIv))
        {
            var dcItems = validation.Items.Where(i => i.Kind is ValidationKind.DcIv or ValidationKind.PulsedIv).ToList();
            sections.Add(Transconductance(FromItems("DC", dcItems), dcItems, NominalVds(ctx, options)));
        }
        if (part is not null)
        {
            var left = new List<string>();
            if (options.Thermal) left.Add("Thermal");
            if (options.Charge) left.Add("Charge");
            if (options.CapacitanceSlices) left.Add("C–V");
            if (options.PaModes) left.Add("the PA classes");
            if (left.Count > 0)
                sections.Add(Note("Not reported", $"Not reported: {(left.Count == 1 ? left[0] : string.Join(", ", left[..^1]) + " and " + left[^1])}. Those sections need a composed model's equations; " +
                                                  $"this model is the part {part.Cell}, which runs from its own netlist."));
        }
        if (program is not null && options.Thermal && ctx.Model.Thermal is { } th && Thermal(ctx.Doc, ctx.Data, ctx.Intrinsic, program, th) is { } thermal)
            sections.Add(thermal);
        if (program is not null && (options.Charge || options.CapacitanceSlices))
        {
            ChargeData? charges = null;
            var (chargeIntrinsic, chargeSize) = OneSize(ctx.Doc, ctx.Data, ctx.Intrinsic);
            string[] sizeLine = chargeSize is null ? [] :
                [$"Size: {chargeSize}'s points only, the capacitances at the base periphery; every size is compared in the S section"];
            // Typed charges (MC-18) are constants with no measurement to draw them against: one line says what they are.
            if (ChargeFit.Record(doc)?.Typed is { } typed) sections.Add(Note("Charge", $"Charge: typed — {typed.Text}."));
            else
            {
                // The charges are compared at 25 °C (ChargeSurface), so against the points measured nearest it only.
                try { charges = ChargeFit.Gather(doc, data, chargeIntrinsic, ChargeFit.Settings(doc), []).AtTemperature(25); }
                catch (ModelingException ex) { sections.Add(Note("Charge", $"Charge: not reported — {ex.Message}")); }
            }
            if (charges is not null)
            {
                if (options.Charge && charges.SpansArea)
                {
                    ctx.Rc?.BeginStage("Report: charge surfaces");
                    var poly = charges.Domain.Polygon;
                    double[] vgs = Regrid.Axis(poly.Min(p => p.Vgs), poly.Max(p => p.Vgs), ChargeConstituentSettings.DefaultGridStep);
                    double[] vds = Regrid.Axis(poly.Min(p => p.Vds), poly.Max(p => p.Vds), ChargeConstituentSettings.DefaultGridStep);
                    var anchor = ChargeFit.Record(ctx.Doc)?.Anchor ?? ChargeFit.Anchor(charges, ChargeFitSettings.Default, []);
                    var cs = ChargeSurface(program, charges, anchor, vgs, vds, ctx.Rc);
                    sections.Add(cs with { Conditions = [ChargeSets(ctx), .. sizeLine, .. cs.Conditions] });
                }
                else if (options.Charge)
                {
                    var poly = charges.Domain.Polygon;
                    sections.Add(Note("Charge",
                        $"Charge: not compared — the S data spans Vgs {G(poly.Min(p => p.Vgs))} … {G(poly.Max(p => p.Vgs))} V and " +
                        $"Vds {G(poly.Min(p => p.Vds))} … {G(poly.Max(p => p.Vds))} V, no area of the bias plane to integrate the " +
                        "measured capacitances over; the S section compares them at each measured bias."));
                }
                if (options.CapacitanceSlices && Slices(program, charges, options) is var cv)
                    sections.Add(cv with { Conditions = [ChargeSets(ctx), .. sizeLine, .. cv.Conditions] });
            }
        }
        if (options.SParams && validation.Items.Any(i => i.Kind == ValidationKind.SParams))
            sections.Add(SPicked(validation.Items.Where(i => i.Kind == ValidationKind.SParams), options));
        var large = validation.Items.Where(i => i.Kind is ValidationKind.PowerSweep or ValidationKind.Loadpull or ValidationKind.TwoTone).ToList();
        if (options.LargeSignal && large.Count > 0) sections.Add(LargeSignal(ctx, large, options));
        if (options.Noise) sections.Add(HasNoiseMeasurements(doc) ? Noise(ctx) : NoNoise());
        if (program is not null && options.PaModes)
        {
            var bias = paBias = PaBias(ctx, program, options);
            var drain = ctx.DrainTwoPort(bias.FrequencyHz, options.MaxHarmonic);
            foreach (var mode in options.Modes)
            {
                rc?.ThrowIfCancellationRequested();
                sections.Add(Mode(ctx, program, mode, bias, drain, options));
            }
        }
        if (ctx.Composed is { Network: not null } composed) sections.Add(NetworkSection(composed, ctx));
        if (validation.Notes.Count > 0)
            sections.Add(Note("Notes", [.. validation.Notes]) with
            {
                // A part's own note says what a part placed by its netlist is not checked for: information, not a test.
                Scores = [.. validation.Notes.Where(n => n.Contains(" — ", StringComparison.Ordinal) &&
                                                         !(part is not null && n.StartsWith($"The model is the part {part.Cell},", StringComparison.Ordinal)))
                    .Select(n => new ScoreRow("Notes", n[..n.IndexOf(':')], "not checked", Grade.Yellow,
                                              $"This data could not be compared: {n[(n.IndexOf(" — ", StringComparison.Ordinal) + 3)..]}"))],
            });
        // MC-FAM R-mcfam-9: over several sizes, the validation's summary row per size, the held-out size marked.
        if (validation.IsFamily) sections.Add(Note("Sizes", [.. validation.SizeTable]) with { ResultTables = [SizesTable(validation)] });
        var validated = validation.Items.Select(i => i.Set).ToHashSet(StringComparer.Ordinal);
        sections.Insert(0, Coverage(ctx, paBias, ReportGrades.Roles(ctx, validated)));

        var (validity, methods, simulation, coverage) = ReportGrades.FrontMatter(ctx, validated, options.MaxHarmonic);
        var card = new ReportCard
        {
            Model = cmodelPath is null ? $"the current state of {Path.GetFileName(cmcPath)}"
                  : part is not null ? $"the part {part.Cell}" : Path.GetFileName(validation.ModelPath),
            Document = Path.GetFileName(cmcPath),
            Scores = [.. sections.SelectMany(s => s.Scores)],
            Validity = validity, Methods = methods, Simulation = simulation, Coverage = coverage,
            Sections = [.. sections.Select(s => new SectionText(s.Name, s.Conditions, s.Lines, [.. s.Files.Keys])
                            { Tables = s.Tables, TableNotes = s.TableNotes, TablesSummarise = s.TablesSummarise,
                              ResultTables = s.ResultTables, ResultNotes = s.ResultNotes,
                              ConditionTables = s.ConditionTables, ConditionNotes = s.ConditionNotes })],
        };
        return new ModelReport(validation.ModelPath, sections) { Card = card };
    }

    /// <summary>
    /// The intrinsic data the Charge and C–V sections read. One size: the data as it is. Several sizes (MC-FAM): one size's
    /// points — the base's, or the size with the most usable points when the base was not measured — every other point
    /// excluded. Each size's capacitances are at the base periphery already, but they differ from size to size by what the
    /// periphery rules leave (an edge capacitance per finger), so an interpolant through all of them oscillates between
    /// near-coincident sites at one bias, and the line integral over it never settles (a CPW family of ten sizes ran over
    /// an hour; an E-mode family gave NaN). The model's charges are the base core's, so the base size is what they are
    /// judged against; every size is compared in the S section.
    /// </summary>
    internal static (IntrinsicResult Intrinsic, DeviceSize? Size) OneSize(CmcDocument doc, IReadOnlyDictionary<string, NormalisedData> data,
                                                                           IntrinsicResult intrinsic)
    {
        if (!DeviceSizes.IsFamily(doc, data)) return (intrinsic, null);
        var b = DeviceSizes.Base(doc);
        var usable = new Dictionary<string, (DeviceSize Size, int Points)>(StringComparer.Ordinal);
        foreach (var ds in intrinsic.Sets.Values.Where(d => d.Contains("C11") && d.Contains("Excluded")))
        {
            double[] ex = ds["Excluded"].RealValues;
            var sizes = DeviceSizes.SizesOf(ds, ex.Length, b);
            for (int p = 0; p < ex.Length; p++)
                if (ex[p] == 0) usable[sizes[p].Key] = (sizes[p], (usable.TryGetValue(sizes[p].Key, out var u) ? u.Points : 0) + 1);
        }
        if (usable.Count == 0) return (intrinsic, null);
        var chosen = b is not null && usable.ContainsKey(b.Key) ? b : usable.Values.OrderByDescending(u => u.Points).First().Size;
        var sets = new Dictionary<string, DataSet>(StringComparer.Ordinal);
        foreach (var (name, ds) in intrinsic.Sets)
        {
            if (!ds.Contains("Excluded")) { sets[name] = ds; continue; }
            var excluded = ds["Excluded"];
            var sizes = DeviceSizes.SizesOf(ds, excluded.RealValues.Length, b);
            var copy = new DataSet();
            foreach (var (cube, value) in ds.Cubes) copy.Add(cube, value);
            copy.Add("Excluded", new DataCube([excluded.Axes[0]],
                [.. excluded.RealValues.Select((v, p) => v != 0 || !sizes[p].Same(chosen) ? 1.0 : 0.0)]));
            sets[name] = copy;
        }
        return (new IntrinsicResult(sets, intrinsic.Notes), chosen);
    }

    /// <summary>The sets the capacitances came from, as a condition line.</summary>
    private static string ChargeSets(ModelValidation.Context ctx) =>
        $"Data sets: {string.Join(", ", ChargeFit.Chosen(ctx.Doc, ctx.Intrinsic, ChargeFit.Settings(ctx.Doc)).Select(s => s.Name))}, " +
        "their capacitances at the intrinsic plane";

    // ── Coverage ──────────────────────────────────────────────────────────────

    /// <summary>The Coverage section's groups, in the order they are drawn: the cube prefix and what its points are.</summary>
    public static readonly IReadOnlyList<(string Group, string Meaning)> CoverageGroups =
    [
        ("IV fit", "the I–V fit's points (DC and pulsed)"), ("CV fit", "the C–V fit's points (S data)"),
        ("Checked", "points used only to check the model"), ("Large signal", "large-signal measurements"), ("PA bias", "the PA sections' bias"),
    ];

    /// <summary>Every data set's bias points at the device plane, as the validation's testbenches apply them, grouped by what
    /// they were used for, and the PA sections' bias — the picture of where the model was fitted and checked.</summary>
    private static ReportSection Coverage(ModelValidation.Context ctx, PaBiasPoint? pa, (IReadOnlySet<string> Iv, IReadOnlySet<string> Cv, IReadOnlySet<string> Checked) roles)
    {
        var groups = CoverageGroups.ToDictionary(g => g.Group, _ => (Vgs: new List<double>(), Vds: new List<double>()));
        foreach (var set in ctx.Doc.DataSets)
        {
            string? group = roles.Iv.Contains(set.Name) ? "IV fit" : roles.Cv.Contains(set.Name) ? "CV fit"
                          : roles.Checked.Contains(set.Name) ? (set.Kind == DataSetKind.LargeSignal ? "Large signal" : "Checked") : null;
            if (group is null) continue;
            if (set.Conditions.LargeSignal is { Vgs: { } lg, Vds: { } ld })
            {
                groups[group].Vgs.Add(lg); groups[group].Vds.Add(ld);
                continue;
            }
            if (!ctx.Data.TryGetValue(set.Name, out var nd) || nd.Count == 0) continue;
            double[] vgs, vds;
            try { (vgs, vds, _) = ModelValidation.DevicePlane(ctx, set, nd); }
            catch (ModelingException) { continue; }
            foreach (int k in Enumerable.Range(0, nd.Count).Where(k => !nd.Points[k].Excluded && double.IsFinite(vgs[k]) && double.IsFinite(vds[k])))
            {
                groups[group].Vgs.Add(vgs[k]); groups[group].Vds.Add(vds[k]);
            }
        }
        if (pa is not null) { groups["PA bias"].Vgs.Add(pa.Vgs); groups["PA bias"].Vds.Add(pa.Vds); }
        var ds = new DataSet();
        foreach (var (group, _) in CoverageGroups)
        {
            var (vgs, vds) = groups[group];
            if (vgs.Count == 0) continue;
            var axis = new Axis("point", [.. Enumerable.Range(0, vgs.Count).Select(i => (double)i)]);
            ds.Add($"{group}.Vgs", new DataCube([axis], [.. vgs]));
            ds.Add($"{group}.Vds", new DataCube([axis], [.. vds]));
        }
        var conditions = new List<string>
        {
            "Every data set's bias points at the device plane, excluded points left out, as the testbenches apply them; " +
            "the Data table says which sets fitted the model and which checked it",
            "Markers: " + string.Join("; ", CoverageGroups.Where(g => ds.Contains($"{g.Group}.Vgs"))
                                                          .Select(g => $"{ReportMarkers.Symbol(g.Group)} {g.Meaning}")),
        };
        if (pa is not null) conditions.Add($"PA bias (the PA class sections): Vgs {G(pa.Vgs)} V, Vds {G(pa.Vds)} V");
        return new ReportSection("Coverage", ds, [], new Dictionary<string, string>()) { Conditions = conditions };
    }

    /// <summary>Where a report is written when no folder is named: <c>&lt;name&gt;-report/</c> beside the <c>.cmc</c>.</summary>
    public static string DefaultFolder(string cmcPath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(cmcPath))!, Path.GetFileNameWithoutExtension(cmcPath) + "-report");

    /// <summary>
    /// Writes <paramref name="report"/> into <paramref name="folder"/>: <c>report.npy</c> (one group per section),
    /// <c>summary.txt</c> and <c>testbenches/</c>. Written into a sibling folder and swapped in, so a failure leaves the
    /// previous report whole. Returns the paths written.
    /// </summary>
    public static IReadOnlyList<string> Write(ModelReport report, string folder)
    {
        folder = Path.GetFullPath(folder);
        string tmp = folder + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            Directory.CreateDirectory(Path.Combine(tmp, "testbenches"));
            var ds = new DataSet();
            foreach (var s in report.Sections)
            {
                foreach (var (name, cube) in s.Data.Cubes) ds.AddToGroup(Group(s.Name), name, cube);
                foreach (var (group, data) in s.Groups)
                    foreach (var (name, cube) in data.Cubes) ds.AddToGroup(group, name, cube);
            }
            using (var fs = File.Create(Path.Combine(tmp, "report.npy"))) DataSetExporter.ExportNpy(ds, fs);
            File.WriteAllText(Path.Combine(tmp, "summary.txt"), report.Card.ToText());
            File.WriteAllText(Path.Combine(tmp, ReportCard.FileName), report.Card.ToJson());
            foreach (var s in report.Sections)
                foreach (var (name, text) in s.Files) File.WriteAllText(Path.Combine(tmp, "testbenches", name), text);
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
            Directory.Move(tmp, folder);
        }
        catch
        {
            try { if (Directory.Exists(tmp)) Directory.Delete(tmp, recursive: true); } catch (IOException) { }
            throw;
        }
        return [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)];
    }

    private static string Group(string section) => string.Concat(section.Select(c => char.IsLetterOrDigit(c) ? c : '_'));

    /// <summary>The Sizes section as a table: a row per size, smallest periphery first; a column per item it was checked by,
    /// named by its kind and the end of its set's name, holding the item's first measure and its pass mark.</summary>
    private static ReportTable SizesTable(ValidationResult v)
    {
        static string Kind(ValidationItem i) => i.Kind switch { ValidationKind.SParams => "S", ValidationKind.DcIv => "DC", ValidationKind.PulsedIv => "Pulsed",
                                                               ValidationKind.PowerSweep => "Power", _ => i.Kind.ToString() };
        static string Key(ValidationItem i) => $"{Kind(i)} {(i.Set.LastIndexOf('_') is var u and >= 0 ? i.Set[(u + 1)..] : i.Set)}";
        var sized = v.Items.Where(i => i.Size is not null).ToList();
        var keys = sized.Select(Key).Distinct().ToList();
        string Header(string key) => sized.First(i => Key(i) == key) is var i && i.Metrics.Count > 0
            ? $"{key}: {i.Metrics[0].Name}" + (i.Metrics[0].Unit.Length > 0 ? $" ({i.Metrics[0].Unit})" : "") : key;
        var rows = sized.GroupBy(i => i.Size!.Key).OrderBy(g => g.First().Size!.Periphery).Select(g => (IReadOnlyList<string>)
        [
            $"{g.First().Size}{(g.First().HeldOut ? " (held out)" : "")}",
            .. keys.Select(k => g.FirstOrDefault(i => Key(i) == k) is { } i
                ? (i.Metrics.Count > 0 ? G(i.Metrics[0].Value) + " " : "") + ModelValidation.Mark(i.Passed) : "—"),
            ModelValidation.Mark(g.All(i => i.Passed)),
        ]).ToList();
        return new ReportTable("", ["Size", .. keys.Select(Header), "All pass"], rows);
    }

    /// <summary>
    /// The extrinsic network as a table: each value at the base size, the formula it follows — a rule's, or the law the network
    /// draws — and, when the model is placed at another size, what that gives there.
    /// </summary>
    private static ReportSection NetworkSection(ComposedModel model, ModelValidation.Context ctx)
    {
        var t = ComposedNetworkTemplate.Build(model);
        int n0 = model.BasePeriphery.Fingers;
        bool away = ctx.N != n0 || ctx.WidthRatio != 1;
        string Value(string name, double v) => t.UnitOf(name) is { } unit ? ConservationCheck.Si(v, unit == "Ohm" ? "Ω" : unit) : G(v);
        var (at, here) = (t.LawValues(n0, n0), t.LawValues(ctx.N, n0, ctx.WidthRatio));
        var rows = new List<IReadOnlyList<string>>();
        foreach (var (name, v, rule) in t.Variables)
        {
            string scaling = t.Laws.Coefficients.TryGetValue(name, out var laws) ? $"in {string.Join(", ", laws)}"
                : rule == PeripheryScaling.Fixed ? "fixed" : $"× {PeripheryScaling.Formula(rule)}";
            rows.Add([name, Value(name, v), scaling, .. away ? [Value(name, v * PeripheryScaling.Factor(rule, ctx.N, n0, ctx.WidthRatio, ctx.OffsetRatio))] : Array.Empty<string>()]);
        }
        foreach (var law in t.Laws.Laws)
            rows.Add([law.Name, Value(law.Name, at[law.Name]), $"= {law.Expression}", .. away ? [Value(law.Name, here[law.Name])] : Array.Empty<string>()]);
        foreach (var (element, parameter, expression) in t.Laws.OnElements)
            rows.Add([$"{element}.{parameter}", "", $"= {expression}", .. away ? [""] : Array.Empty<string>()]);
        return Note("Extrinsic network", [.. rows.Select(r => $"{r[0]}: {(r[1].Length > 0 ? r[1] + ", " : "")}{r[2]}{(away && r[3].Length > 0 ? $"; {r[3]} as placed" : "")}")]) with
        {
            ResultTables = [new ReportTable("", ["Value", "At the base size", "Scaling", .. away ? ["As placed"] : Array.Empty<string>()], rows)],
        };
    }

    private static ReportSection Note(string name, params string[] lines) => new(name, new DataSet(), lines, new Dictionary<string, string>());

    /// <summary>A section of validation items: their cubes under <c>&lt;set&gt;.&lt;cube&gt;</c>, their lines, their testbenches.</summary>
    private static ReportSection FromItems(string name, IEnumerable<ValidationItem> items)
    {
        var ds = new DataSet();
        var lines = new List<string>();
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        var conditions = new List<string>();
        var scores = new List<ScoreRow>();
        foreach (var item in items)
        {
            foreach (var (cube, value) in item.Data.Cubes) ds.Add($"{item.Set}.{cube}", value);
            lines.Add(item.Line);
            string bench = $"{Group(name)}.{Group(item.Set)}.cnl";
            if (item.Testbench.Length > 0) files[bench] = item.Testbench;
            conditions.Add($"'{item.Set}'" + (item.Testbench.Length > 0 ? $" — testbench {bench}" : "") + ":");
            conditions.AddRange(item.Conditions.Select(c => "  " + c));
            scores.Add(ReportGrades.Row(name, item));
        }
        var (tables, notes) = ItemTables(items);
        var (condTable, condNotes) = ConditionTable(name, items);
        return new ReportSection(name, ds, lines, files)
        {
            Conditions = conditions, Scores = scores,
            ResultTables = tables, ResultNotes = tables.Count > 0 ? notes : [],
            ConditionTables = condTable is null ? [] : [condTable], ConditionNotes = condNotes,
        };
    }

    /// <summary>
    /// The items' conditions as one table when there are several sets: a row per set, a column per condition (its label, the
    /// text before the first colon). A condition that reads the same for every set is a note above the table instead.
    /// </summary>
    internal static (ReportTable? Table, List<string> Notes) ConditionTable(string name, IEnumerable<ValidationItem> items)
    {
        var all = items.ToList();
        if (all.Count < 3) return (null, []);
        static (string Label, string Value) Split(string c)
        {
            int i = c.IndexOf(": ", StringComparison.Ordinal);
            return i is > 0 and <= 32 ? (c[..i], c[(i + 2)..]) : ("", c);
        }
        var parsed = all.Select(i => i.Conditions.Select(Split).GroupBy(x => x.Label).ToDictionary(g => g.Key, g => string.Join("; ", g.Select(x => x.Value)))).ToList();
        var labels = parsed.SelectMany(d => d.Keys).Distinct().ToList();
        var notes = new List<string>();
        var columns = new List<string>();
        foreach (string l in labels)
        {
            var values = parsed.Select(d => d.GetValueOrDefault(l, "—")).Distinct().ToList();
            if (values.Count == 1) notes.Add(l.Length > 0 ? $"{l}: {values[0]}" : values[0]);
            else columns.Add(l);
        }
        var rows = all.Select((item, k) => (IReadOnlyList<string>)[item.Set, $"{Group(name)}.{Group(item.Set)}.cnl",
                                                                   .. columns.Select(c => parsed[k].GetValueOrDefault(c, "—"))]).ToList();
        return (new ReportTable("", ["Set", "Testbench", .. columns.Select(c => c.Length > 0 ? c : "Note")], rows), notes);
    }

    /// <summary>The items' results as tables, one per kind that gives cells: the set, its size where the items were placed
    /// at several, the cells, and the pass mark. The lines of the items that give no cells are the notes.</summary>
    internal static (List<ReportTable> Tables, List<string> Notes) ItemTables(IEnumerable<ValidationItem> items)
    {
        var all = items.ToList();
        bool sized = all.Any(i => i.Size is not null);
        var tables = new List<ReportTable>();
        foreach (var kind in all.Where(i => i.Cells.Count > 0).GroupBy(i => i.Kind))
        {
            var first = kind.First();
            IReadOnlyList<string> headers = ["Set", .. sized ? ["Size"] : (string[])[], .. first.Cells.Select(c => c.Header), "Pass"];
            var rows = kind.Select(i => (IReadOnlyList<string>)[i.Set, .. sized ? [$"{i.Size}{(i.HeldOut ? " (held out)" : "")}"] : (string[])[],
                                                                .. i.Cells.Select(c => c.Value), ModelValidation.Mark(i.Passed)]).ToList();
            tables.Add(new ReportTable("", headers, rows).WithoutEmptyColumns());
        }
        return (tables, [.. all.Where(i => i.Cells.Count == 0).Select(i => i.Line)]);
    }

    /// <summary>The drain voltage the report calls nominal: the one its options state, a measured large-signal set's, else
    /// half the largest measured — the PA sections' own rule.</summary>
    private static double NominalVds(ModelValidation.Context ctx, ReportOptions o) =>
        o.Vds ?? ModelValidation.MeasuredPaConditions(ctx)?.C.Vds ?? DefaultVds(ctx.Data);

    /// <summary>A transfer sweep needs this many gate voltages at the nominal Vds for its gm to be differenced.</summary>
    internal const int GmMinPoints = 12;

    /// <summary>
    /// gm against Vgs at the nominal drain voltage, measured against the model, for every DC set that sweeps the gate finely
    /// there (<see cref="GmMinPoints"/>): both the central difference of their own drain currents at the set's measured
    /// Vds nearest the nominal one, so the model's gm is its DC gm, self-heating included, as the measurement's is. Reported,
    /// not graded — the Id row grades the same data. Cubes <c>&lt;set&gt;.gm.{Vgs,meas,model,Vds}</c>, siemens.
    /// </summary>
    internal static ReportSection Transconductance(ReportSection dc, IReadOnlyList<ValidationItem> items, double nominalVds)
    {
        var lines = new List<string>(dc.Lines);
        var conditions = new List<string>(dc.Conditions);
        var gmRows = new List<IReadOnlyList<string>>();
        bool any = false;
        foreach (var item in items.Where(i => i.Kind == ValidationKind.DcIv))
        {
            var d = item.Data;
            if (!d.Contains("Vgs") || !d.Contains("Vds") || !d.Contains("Id.meas") || !d.Contains("Id.model")) continue;
            double[] g = d["Vgs"].RealValues, v = d["Vds"].RealValues, im = d["Id.meas"].RealValues, io = d["Id.model"].RealValues;
            var vdsValues = v.Select(x => Math.Round(x, 3)).Distinct().ToList();
            if (vdsValues.Count == 0) continue;
            double vds = vdsValues.MinBy(x => Math.Abs(x - nominalVds));
            var at = Enumerable.Range(0, g.Length).Where(k => Math.Abs(v[k] - vds) < 1e-3 && double.IsFinite(im[k]) && double.IsFinite(io[k]))
                               .GroupBy(k => Math.Round(g[k], 4)).Select(x => x.First()).OrderBy(k => g[k]).ToArray();
            if (at.Length < GmMinPoints) continue;
            int n = at.Length - 2;
            var x = new double[n]; var gm = new double[n]; var gmModel = new double[n];
            for (int i = 0; i < n; i++)
            {
                int a = at[i], c = at[i + 1], b = at[i + 2];
                double dv = g[b] - g[a];
                (x[i], gm[i], gmModel[i]) = (g[c], (im[b] - im[a]) / dv, (io[b] - io[a]) / dv);
            }
            var axis = new Axis("gmpoint", [.. Enumerable.Range(0, n).Select(i => (double)i)]);
            dc.Data.Add($"{item.Set}.gm.Vgs", new DataCube([axis], x));
            dc.Data.Add($"{item.Set}.gm.meas", new DataCube([axis], gm));
            dc.Data.Add($"{item.Set}.gm.model", new DataCube([axis], gmModel));
            dc.Data.Add($"{item.Set}.gm.Vds", new DataCube([new Axis("one", [0.0])], [vds]));
            int pm = Array.IndexOf(gm, gm.Max()), po = Array.IndexOf(gmModel, gmModel.Max());
            double rms = Math.Sqrt(gm.Zip(gmModel, (p, q) => (q - p) * (q - p)).Average());
            lines.Add($"gm {item.Set} at Vds {G(vds)} V: peak measured {G(1e3 * gm[pm])} mS at Vgs {G(x[pm])} V, model {G(1e3 * gmModel[po])} mS " +
                      $"at Vgs {G(x[po])} V ({(gmModel[po] / gm[pm] - 1) * 100:+0.#;−0.#;0} %); RMS difference {G(100 * rms / gm[pm])} % of the measured peak");
            gmRows.Add([item.Set, G(vds), G(1e3 * gm[pm]), G(x[pm]), G(1e3 * gmModel[po]), G(x[po]),
                        ((gmModel[po] / gm[pm] - 1) * 100).ToString("+0.#;−0.#;0", CultureInfo.InvariantCulture), G(100 * rms / gm[pm])]);
            any = true;
        }
        if (any)
            conditions.Add($"gm against Vgs: at the measured Vds nearest the nominal {G(nominalVds)} V (the PA sections' drain voltage), " +
                           "the central difference of the measured and of the model's drain currents over the gate sweep — DC gm, self-heating " +
                           "included on both sides; reported, not graded");
        return dc with
        {
            Lines = lines, Conditions = conditions,
            ConditionNotes = dc.ConditionTables.Count > 0 && any ? [.. dc.ConditionNotes, conditions[^1]] : dc.ConditionNotes,
            ResultTables = gmRows.Count == 0 ? dc.ResultTables
                : [.. dc.ResultTables, new ReportTable("gm against Vgs", ["Set", "Vds (V)", "Peak gm measured (mS)", "at Vgs (V)", "Peak gm model (mS)",
                                                                         "at Vgs (V)", "Peak Δ (%)", "RMS Δ (% of peak)"], gmRows)],
        };
    }

    // ── Large signal against measurement ─────────────────────────────────────

    /// <summary>The headers of every large-signal table, in the loadpull summary's order.</summary>
    private static readonly string[] LargeHeaders =
        ["Freq (GHz)", "VDD (V)", "Idq (mA)", "Zs (Ω)", "Zin (Ω)", "ZL (Ω)", "Pout (dBm)", "DE (%)", "Gt (dB)", "AM–PM (°)", "IRL (dB)"];

    /// <summary>
    /// Each measured large-signal set against the model (owner, review 5): the validation's own items, and for every power
    /// sweep a table of the measurement and the model at the same load, each at its own compression point (the measured
    /// sweep's P3dB, or P1dB when it reaches only that). A sweep marked as taken at the device's optimum load
    /// (<see cref="LargeSignalConditions.Optimum"/>) is also load-pulled in the model about that load, and the model's own
    /// optimum is tabled beside the measured one with the VSWR between the two loads.
    /// </summary>
    private static ReportSection LargeSignal(ModelValidation.Context ctx, IReadOnlyList<ValidationItem> items, ReportOptions o)
    {
        var section = FromItems("Large signal", items);
        var tables = new List<ReportTable>();
        var notes = new List<string>();
        var files = new Dictionary<string, string>(section.Files, StringComparer.Ordinal);
        foreach (var item in items.Where(i => i.Kind == ValidationKind.PowerSweep && i.Applied is not null))
        {
            var c = item.Applied!;
            var d = item.Data;
            if (!d.Contains("Pout.model")) continue;
            double[] pin = [.. d["Pout.model"].Axes[0].Values];
            double[] Real(string cube) => d.Contains(cube) ? d[cube].RealValues : [.. pin.Select(_ => double.NaN)];
            double[] measPout = Real("Pout.meas"), modelPout = Real("Pout.model");
            double[] measGain = d.Contains("Gain.meas") ? Real("Gain.meas") : [.. measPout.Select((p, k) => p - pin[k])];
            double[] modelGain = Real("Gain.model");
            int level = d.Contains("Pout.meas") ? PowerSweepCompression.Level(measGain) : PowerSweepCompression.Level(modelGain);
            if (level == 0) { notes.Add($"'{item.Set}': the measured sweep does not compress 1 dB, so it is not tabled at compression."); continue; }
            double idqMeas = c.IdQuiescent ?? (Real("Id.meas") is { Length: > 0 } im ? Math.Abs(im[0]) : double.NaN);
            double idqModel = Real("Id.model") is { Length: > 0 } id ? Math.Abs(id[0]) : double.NaN;
            var zin = d.Contains("Zin.model") ? d["Zin.model"].ComplexValues : [];
            List<string> Row(string side, double[] pout, double[] gain, double idq, bool model)
            {
                var at = PowerSweepCompression.At(pin, pout, gain, level);
                string V(string cube) => at is { } a && d.Contains(cube) && PowerSweepCompression.Interpolate(pin, Real(cube), a.Pin) is var v && double.IsFinite(v) ? G(v) : "—";
                string z = model && at is { } a2 && zin.Length == pin.Length
                    ? Zs(new Complex(PowerSweepCompression.Interpolate(pin, [.. zin.Select(x => x.Real)], a2.Pin),
                                     PowerSweepCompression.Interpolate(pin, [.. zin.Select(x => x.Imaginary)], a2.Pin))) : "—";
                return [$"{item.Set} {side}", G(c.FrequencyHz!.Value / 1e9), G(c.Vds!.Value), double.IsFinite(idq) ? G(idq * 1e3) : "—",
                        Zs(c.SourceZ ?? 50), z, Zs(c.LoadZ ?? 50), at is { } p ? G(p.Pout) : "—", V(model ? "DE.model" : "DE.meas"),
                        at is { } q ? G(q.Pout - q.Pin) : "—", model ? V("AMPM.model") : "—", model ? V("IRL.model") : "—"];
            }
            var rows = new List<IReadOnlyList<string>>();
            if (d.Contains("Pout.meas")) rows.Add(Row("measured", measPout, measGain, idqMeas, model: false));
            rows.Add(Row("model", modelPout, modelGain, idqModel, model: true));
            string what = c.Optimum switch { LargeSignalOptimum.MaxPower => " — the measured MXP load", LargeSignalOptimum.MaxEfficiency => " — the measured MXE load", _ => "" };
            tables.Add(new ReportTable($"'{item.Set}' at P{level}dB, at the measured load{what}", ["", .. LargeHeaders], rows));

            if (c.Optimum is { } optimum)
            {
                ctx.Rc?.ThrowIfCancellationRequested();
                if (Optimum(ctx, item.Set, c, optimum, pin, level, files, notes) is { } table) tables.Add(table);
            }
        }
        if (items.Any(i => i.Kind == ValidationKind.PowerSweep))
            notes.Add("Each side at its own compression. Zin, AM–PM, IRL: model only (the files do not measure them).");
        return section with { Tables = tables, TableNotes = notes, Files = files };
    }

    /// <summary>
    /// The model's own optimum about a measured one: a loadpull of the model over a disc about the measured load, at the
    /// sweep's frequency, bias and terminations, driven to the same compression, and its MXP (or MXE) tabled beside the
    /// measured load with the VSWR between the two. Null, with a note, when the bench needs pads a loadpull does not embed.
    /// </summary>
    private static ReportTable? Optimum(ModelValidation.Context ctx, string set, LargeSignalConditions c, LargeSignalOptimum optimum,
                                       double[] pin, int level, Dictionary<string, string> files, List<string> notes)
    {
        var cmc = ctx.Doc.DataSets.First(s => s.Name == set);
        if ((cmc.Conditions.ReferencePlane ?? ReferencePlane.Probe) is ReferencePlane.Instrument or ReferencePlane.Probe &&
            CmcExtrinsic.Pads(ctx.Doc).Kind != PadsKind.None)
        {
            notes.Add($"'{set}': the model's own optimum is not searched — the sweep is at the probe tips, and the search's loadpull does not embed pads.");
            return null;
        }
        Complex zl = c.LoadZ ?? 50, gl = (zl - 50) / (zl + 50);
        var grid = Disc(gl, 0.6, 5, 12);
        double t = cmc.Conditions.AmbientC ?? 25;
        var lp = ModelValidation.LoadSweep(ctx, $"{set} optimum", t, c.FrequencyHz!.Value, c.Vgs!.Value, c.Vds!.Value, c.SourceZ ?? 50,
                                           c.SourceHarmonics, c.LoadHarmonics, grid, pin[0], 1, pin[^1] + 10, level, out string cnl);
        files[$"Large_signal.{Group(set)}.optimum.cnl"] = cnl;
        var surface = new LoadpullSurface(lp);
        var cons = ConstraintSpec.AtCompression(level);
        var best = (optimum == LargeSignalOptimum.MaxPower ? surface.MaxPower(0, cons, SurfacePlane.Gamma) : surface.MaxEfficiency(0, cons, SurfacePlane.Gamma))?.Interpolated;
        string name = optimum == LargeSignalOptimum.MaxPower ? "MXP" : "MXE";
        if (best is not { } gb)
        {
            notes.Add($"'{set}': no load about the measured {name} load brought the model to P{level}dB, so its own {name} is not tabled.");
            return null;
        }
        double M(string metric) => surface.MetricAtCoord(0, metric, gb, cons, SurfacePlane.Gamma);
        Complex zModel = 50 * (1 + gb) / (1 - gb);
        double zr = M("Zin_real"), zi = M("Zin_imag"), idq = lp["BiasILoad"].RealValues.FirstOrDefault(double.IsFinite);
        string F(double v) => double.IsFinite(v) ? G(v) : "—";
        IReadOnlyList<string> row = [$"model's {name}", G(c.FrequencyHz.Value / 1e9), G(c.Vds.Value), F(Math.Abs(idq) * 1e3), Zs(c.SourceZ ?? 50),
            double.IsFinite(zr) && double.IsFinite(zi) ? Zs(new Complex(zr, zi)) : "—", Zs(zModel), F(M("Pout_dBm")), F(M("Efficiency")),
            F(M("Gt_dB")), F(M("AMPM_deg")), F(M("IRL_dB")), G(RfCore.RfHelpers.VswrFromZ(zl, zModel))];
        return new ReportTable($"'{set}': the model's own {name} load, about the measured one (a disc of {grid.Count} loads out to |Γ| 0.6), at P{level}dB",
                               ["", .. LargeHeaders, "VSWR to measured ZL"], [row]);
    }

    // ── S at the chosen biases ────────────────────────────────────────────────

    private static ReportSection SPicked(IEnumerable<ValidationItem> items, ReportOptions o)
    {
        var section = FromItems("S", items);
        var ds = section.Data;
        var lines = section.Lines.ToList();
        var perBias = new List<(string Set, (double Vgs, double Vds, double DS)[] Points)>();
        foreach (var item in items)
        {
            double[] vgs = item.Data["Vgs"].RealValues, vds = item.Data["Vds"].RealValues, dS = item.Data["dS"].RealValues;
            var picked = new List<int>();
            if (o.SEveryBias)
                picked.AddRange(Enumerable.Range(0, vgs.Length).Where(k => double.IsFinite(dS[k])).OrderBy(k => vds[k]).ThenBy(k => vgs[k]));
            else if (o.SBiases.Count > 0)
                foreach (var (g, d) in o.SBiases)
                    picked.Add(Enumerable.Range(0, vgs.Length).MinBy(k => Math.Pow(vgs[k] - g, 2) + Math.Pow(vds[k] - d, 2)));
            else
            {
                // The lowest, middle and highest |S21| at the lowest frequency stand in for the drain current's range.
                var s = item.Data["S.meas"];
                int nf = s.Axes[1].Length;
                var order = Enumerable.Range(0, vgs.Length).Where(k => double.IsFinite(dS[k]))
                                      .OrderBy(k => s.ComplexValues[k * nf * 4 + 2].Magnitude).ToList();
                if (order.Count > 0) picked.AddRange([order[0], order[order.Count / 2], order[^1]]);
            }
            picked = [.. picked.Distinct()];
            ds.Add($"{item.Set}.Picked", new DataCube([new Axis("pick", [.. picked.Select(k => (double)k)])], [.. picked.Select(k => (double)k)]));
            foreach (int k in picked)
                lines.Add($"S {item.Set} at Vgs {G(vgs[k])} V, Vds {G(vds[k])} V: |ΔS| RMS {G(dS[k])}");
            perBias.Add((item.Set, [.. picked.Select(k => (vgs[k], vds[k], dS[k]))]));
        }
        return section with { Lines = lines, ResultTables = [.. section.ResultTables, .. PerBiasTables(perBias)] };
    }

    /// <summary>|ΔS| at the chosen biases, one row per set and drain voltage, one column per gate voltage: one table for the
    /// sets that share their gate voltages.</summary>
    private static IEnumerable<ReportTable> PerBiasTables(List<(string Set, (double Vgs, double Vds, double DS)[] Points)> sets)
    {
        foreach (var group in sets.Where(s => s.Points.Length > 0)
                                  .GroupBy(s => string.Join(";", s.Points.Select(p => G(p.Vgs)).Distinct().OrderBy(v => double.Parse(v, CultureInfo.InvariantCulture)))))
        {
            var vgsCols = group.Key.Split(';');
            var rows = new List<IReadOnlyList<string>>();
            foreach (var (set, points) in group)
                foreach (var atVds in points.GroupBy(p => G(p.Vds)).OrderBy(g => g.First().Vds))
                {
                    var at = atVds.GroupBy(p => G(p.Vgs)).ToDictionary(g => g.Key, g => g.First().DS);
                    rows.Add([set, atVds.Key, .. vgsCols.Select(c => at.TryGetValue(c, out double d) ? G(d) : "—")]);
                }
            yield return new ReportTable("|ΔS| RMS at the chosen biases", ["Set", "Vds (V)", .. vgsCols.Select(c => $"Vgs {c} V")], rows);
        }
    }

    // ── Thermal ───────────────────────────────────────────────────────────────

    /// <summary>
    /// The data's Rth over some of the thermal section's points: the least-squares slope, through the origin, of the rise
    /// against the dissipated power, °C/W — from the points above a tenth of the largest power of all, so the unresolvable
    /// rises near zero do not set it. Null with fewer than two such points.
    /// </summary>
    internal static double? DataRth(IReadOnlyList<double> p, IReadOnlyList<double> rise, IReadOnlyList<int> points)
    {
        double pMax = p.Count > 0 ? p.Max() : 0;
        var idx = points.Where(k => p[k] > 0.1 * pMax).ToList();
        return idx.Count < 2 ? null : idx.Sum(k => p[k] * rise[k]) / idx.Sum(k => p[k] * p[k]);
    }

    /// <summary>
    /// [R11] §2.8's equivalent-temperature check: at each self-heated DC point, the temperature at which the isothermal
    /// model carries the measured channel current; its rise over the ambient against the dissipated power is a line whose
    /// slope is the data's Rth at that ambient. Each ambient's slope is set against the model's <c>RthAt</c>.
    /// </summary>
    internal static ReportSection? Thermal(CmcDocument doc, IReadOnlyDictionary<string, NormalisedData> data, IntrinsicResult intrinsic,
                                           ComposedCoreProgram program, ModelThermal thermal)
    {
        var dcSets = doc.DataSets.Where(s => s.Kind == DataSetKind.DcIv).ToList();
        if (dcSets.Count == 0 || !program.HasT) return null;
        var lines = new List<string>();
        var rthRows = new List<IReadOnlyList<string>>();
        var ds = new DataSet();
        var allP = new List<double>(); var allRise = new List<double>(); var allT = new List<double>();
        var scores = new List<ScoreRow>();
        foreach (var set in dcSets)
        {
            CurrentFit.IvPoints ip;
            try { ip = CurrentFit.Gather(doc, data, intrinsic, CurrentFit.Settings(doc) with { DataSets = [set.Name] }, [], ThermalHeating.None, withTraps: false); }
            catch (ModelingException) { continue; }
            var iso = Isothermal(program);
            for (int k = 0; k < ip.X.Length; k++)
            {
                double ta = ip.HasT ? ip.X[k][2] : ip.TemperatureC;
                double p = CurrentFit.Power(ip.X[k][0], ip.X[k][1], double.IsFinite(ip.Ig[k]) ? ip.Ig[k] : 0, ip.Id[k]);
                if (ThermalFit.JunctionTemperature(iso, ip.X[k][0], ip.X[k][1], ip.Id[k], ta) is not { } tj) continue;
                allP.Add(p); allRise.Add(tj - ta); allT.Add(ta);
            }
        }
        if (allP.Count == 0) return Note("Thermal", "Thermal: no DC point resolved an equivalent junction temperature.");
        var axis = new Axis("point", [.. Enumerable.Range(0, allP.Count).Select(i => (double)i)]);
        ds.Add("P", new DataCube([axis], [.. allP]));
        ds.Add("Rise.data", new DataCube([axis], [.. allRise]));
        ds.Add("Rise.model", new DataCube([axis], [.. allP.Select((p, k) => thermal.RthAt(allT[k]) * p)]));
        ds.Add("Tambient", new DataCube([axis], [.. allT]));
        foreach (var group in allT.Select((t, k) => (t, k)).GroupBy(x => Math.Round(x.t, 2)))
        {
            if (DataRth(allP, allRise, [.. group.Select(x => x.k)]) is not { } rth) continue;
            double model = thermal.RthAt(group.Key);
            lines.Add($"Rth at {G(group.Key)} °C: data {G(rth)} °C/W, model {G(model)} °C/W ({G(100 * (model - rth) / rth)} %)");
            rthRows.Add([G(group.Key), G(rth), G(model), G(100 * (model - rth) / rth)]);
            double dev = Math.Abs(model - rth) / rth;
            var grade = ReportGrades.Banded(dev, ReportGrades.RthGreen, ReportGrades.RthYellow);
            scores.Add(new ScoreRow("Thermal", $"Rth at {G(group.Key)} °C", $"model {G(model)} °C/W against the data's {G(rth)} °C/W ({G(100 * dev)} %)", grade,
                grade switch
                {
                    Grade.Green => "Self-heating matches the data: the channel temperature, and the current droop it causes, can be trusted.",
                    Grade.Yellow => "Self-heating is somewhat off: expect the hot-channel current and efficiency at high dissipation to be a little wrong.",
                    _ => "Self-heating disagrees with the data: currents at high dissipation, and anything thermal, are not reliable.",
                }));
        }
        if (lines.Count == 0) lines.Add("Thermal: too few heated DC points to estimate Rth from the data.");
        return new ReportSection("Thermal", ds, lines, new Dictionary<string, string>())
        {
            ResultTables = rthRows.Count == 0 ? [] : [new ReportTable("", ["Ambient (°C)", "Rth data (°C/W)", "Rth model (°C/W)", "Δ (%)"], rthRows)],
            Conditions =
            [
                $"DC sets: {string.Join(", ", dcSets.Select(s => s.Name))}; {allP.Count} point(s) resolved an equivalent junction temperature",
                "Each DC point's equivalent junction temperature is where the isothermal model carries its measured current; its rise " +
                "over the ambient against the dissipated power is the data's Rth — fitted over points above 10 % of the largest power",
                ModelValidation.Ambient(thermal, allT),
            ],
            Scores = scores,
        };
    }

    /// <summary>The model's channel current at a temperature, with no self-heating — what the equivalent temperature solves.</summary>
    private static Func<double[], (double F, double Dg, double Dd)> Isothermal(ComposedCoreProgram program) => x =>
    {
        Span<double> s = stackalloc double[RuntimeEvaluator.MaxInputs], g = stackalloc double[RuntimeEvaluator.MaxInputs];
        program.DcSeeds(x[0], x[1], x[2], s);
        double id = program.Channel(s[..program.Width], g);
        return (id, g[0], g[1]);
    };

    // ── Charge surface difference ─────────────────────────────────────────────

    /// <summary>The model's Qg and Qd over the grid (<paramref name="vgs"/>, <paramref name="vds"/>) against the line integral of the
    /// measured capacitances from <paramref name="anchor"/>, and their difference in % of each charge's range inside the data's
    /// hull — the report's Charge section and the Charge step's maps (MC-15).</summary>
    internal static ReportSection ChargeSurface(ComposedCoreProgram program, ChargeData data, (double Vgs, double Vds) anchor,
                                                double[] vgs, double[] vds, RunControl? rc)
    {
        var poly = data.Domain.Polygon;
        var axes = new[] { new Axis("vgs", vgs, "V"), new Axis("vds", vds, "V") };
        var ds = new DataSet();
        var lines = new List<string>();
        var chargeRows = new List<IReadOnlyList<string>>();
        var scores = new List<ScoreRow>();
        foreach (bool gate in (bool[])[true, false])
        {
            var (c1, c2) = data.Row(gate);
            var f1 = Regrid.Rbf(data.X, c1); var f2 = Regrid.Rbf(data.X, c2);
            double typical = Math.Sqrt(c1.Concat(c2).Average(v => v * v));
            var (a, b) = LineIntegral.OntoGrid(f1, f2, anchor, vgs, vds, 1e-7 * typical * ChargeConstituentSettings.DefaultGridStep, rc);
            var measured = new double[a.Length]; var model = new double[a.Length]; var diff = new double[a.Length];
            double q0 = Charge(program, anchor.Vgs, anchor.Vds, gate);
            var inside = new HashSet<int>();
            for (int i = 0; i < vgs.Length; i++)
                for (int j = 0; j < vds.Length; j++)
                {
                    int k = i * vds.Length + j;
                    measured[k] = 0.5 * (a[k] + b[k]);
                    model[k] = Charge(program, vgs[i], vds[j], gate) - q0;
                    if (ChargeFit.Inside(poly, (vgs[i], vds[j]))) inside.Add(k);
                }
            string q = gate ? "Qg" : "Qd";
            if (inside.Count == 0)
            {
                // Nothing to compare is not a failed comparison: no grade.
                lines.Add($"Charge {q}: not compared — no point of the grid lies inside the data's hull");
                continue;
            }
            double range = inside.Max(k => measured[k]) - inside.Min(k => measured[k]);
            for (int k = 0; k < diff.Length; k++)
                diff[k] = inside.Contains(k) && range > 0 ? 100 * (model[k] - measured[k]) / range : double.NaN;
            ds.Add($"{q}.data", new DataCube(axes, measured));
            ds.Add($"{q}.model", new DataCube(axes, model));
            ds.Add($"d{q}", new DataCube(axes, diff));
            double rms = Math.Sqrt(inside.Average(k => diff[k] * diff[k]));
            double largest = inside.Max(k => Math.Abs(diff[k]));
            lines.Add($"Charge {q}: model against the data's line integral, RMS {G(rms)} % of range, largest {G(largest)} %");
            chargeRows.Add([q, G(rms), G(largest)]);
            var grade = ReportGrades.Banded(rms, ReportGrades.ChargeGreen, ReportGrades.ChargeYellow);
            scores.Add(new ScoreRow("Charge", q, $"RMS {G(rms)} % of range, largest {G(largest)} % (Green ≤ {G(ReportGrades.ChargeGreen)} %, Yellow ≤ {G(ReportGrades.ChargeYellow)} %)", grade,
                grade switch
                {
                    Grade.Green => $"{q} follows the measured capacitances: gain roll-off, matching and harmonic content can be trusted.",
                    Grade.Yellow => $"{q} departs from the measured capacitances in places — see the Charge plots; matching and harmonics there are approximate.",
                    _ => $"{q} does not follow the measured capacitances: matching, bandwidth and harmonic terminations are not reliable.",
                }));
        }
        return new ReportSection("Charge", ds, lines, new Dictionary<string, string>())
        {
            ResultTables = chargeRows.Count == 0 ? [] : [new ReportTable("Model against the data's line integral", ["Charge", "RMS (% of range)", "Largest (% of range)"], chargeRows)],
            ResultNotes = chargeRows.Count == 0 ? [] : [.. lines.Where(l => l.Contains("not compared"))],
            Conditions =
            [
                $"Grid: Vgs {G(vgs[0])} … {G(vgs[^1])} V, Vds {G(vds[0])} … {G(vds[^1])} V, {G(vgs.Length > 1 ? vgs[1] - vgs[0] : 0)} V steps, intrinsic plane; " +
                "only points inside the data's hull are compared",
                $"The data's charge: the line integral of the measured capacitances from Vgs {G(anchor.Vgs)} V, Vds {G(anchor.Vds)} V, where both charges are 0",
                "The model's charges at 25 °C",
            ],
            Scores = scores,
        };
    }

    private static double Charge(ComposedCoreProgram program, double vgs, double vds, bool gate)
    {
        Span<double> s = stackalloc double[RuntimeEvaluator.MaxInputs];
        Span<double> gg = stackalloc double[RuntimeEvaluator.MaxInputs], gd = stackalloc double[RuntimeEvaluator.MaxInputs];
        program.DcSeeds(vgs, vds, 25, s);
        var (qg, qd) = program.Charges(s[..program.Width], gg, gd);
        return gate ? qg : qd;
    }

    // ── C–V families ──────────────────────────────────────────────────────────

    /// <summary>The circuit capacitances from the matrix: Cgs = C11 + C12, Cgd = −C12, Cds = C22 + C12, written as [P1] does,
    /// with the transcapacitance Cm = C21 − C12.</summary>
    internal static readonly (string Name, Func<double, double, double, double, double> Of)[] Circuit =
    [
        ("Cgs", (c11, c12, _, _) => c11 + c12), ("Cgd", (_, c12, _, _) => -c12),
        ("Cds", (_, c12, _, c22) => c22 + c12), ("Cm", (_, c12, c21, _) => c21 - c12),
    ];

    private static ReportSection Slices(ComposedCoreProgram program, ChargeData data, ReportOptions o)
    {
        var ds = new DataSet();
        var lines = new List<string>();
        var cvRows = new List<IReadOnlyList<string>>();
        foreach (bool sweepGate in (bool[])[true, false])
        {
            var swept = data.X.Select(p => sweepGate ? p.Vgs : p.Vds).ToArray();
            var fixedOf = data.X.Select(p => sweepGate ? p.Vds : p.Vgs).ToArray();
            var family = (sweepGate ? o.FixedVds : o.FixedVgs) is { Count: > 0 } given ? given.ToArray() : Spread(fixedOf, 5);
            var (lo, hi) = ChargeFit.SliceSpan(swept);
            const int n = 101;
            var x = Enumerable.Range(0, n).Select(k => lo + (hi - lo) * k / (n - 1)).ToArray();
            string sweptName = sweepGate ? "vgs" : "vds", fixedName = sweepGate ? "vds" : "vgs";
            var familyAxis = new Axis(fixedName, family, "V");
            var sweepAxis = new Axis(sweptName, x, "V");
            var cubes = new Dictionary<string, double[]>(StringComparer.Ordinal);
            foreach (string c in ChargeFitRecord.Capacitances.Concat(Circuit.Select(c => c.Name))) cubes[c] = new double[family.Length * n];
            for (int fi = 0; fi < family.Length; fi++)
            {
                var slice = ChargeFit.Slice(program, sweepGate, family[fi], lo, hi, n);
                double[][] m = [.. ChargeFitRecord.Capacitances.Select(c => slice[c].RealValues)];
                for (int k = 0; k < n; k++)
                {
                    for (int c = 0; c < 4; c++) cubes[ChargeFitRecord.Capacitances[c]][fi * n + k] = m[c][k];
                    foreach (var (name, of) in Circuit) cubes[name][fi * n + k] = of(m[0][k], m[1][k], m[2][k], m[3][k]);
                }
            }
            string tag = sweepGate ? "vsVgs" : "vsVds";
            foreach (var (name, values) in cubes) ds.Add($"{tag}.{name}.model", new DataCube([familyAxis, sweepAxis], values));

            // The measured points nearest each fixed voltage — within half the family's spacing.
            double half = family.Length > 1 ? 0.5 * family.Zip(family.Skip(1), (a, b) => Math.Abs(b - a)).Min() : double.PositiveInfinity;
            var member = fixedOf.Select(v => family.Select((f, i) => (D: Math.Abs(v - f), i)).MinBy(t => t.D) is var t && t.D <= half ? t.i : -1).ToArray();
            var pts = Enumerable.Range(0, data.X.Count).Where(k => member[k] >= 0).ToArray();
            var pAxis = new Axis("point", [.. pts.Select(k => (double)k)]);
            ds.Add($"{tag}.member", new DataCube([pAxis], [.. pts.Select(k => family[member[k]])]));
            ds.Add($"{tag}.{sweptName}", new DataCube([pAxis], [.. pts.Select(k => swept[k])]));
            double[][] meas = [data.C11, data.C12, data.C21, data.C22];
            for (int c = 0; c < 4; c++) ds.Add($"{tag}.{ChargeFitRecord.Capacitances[c]}.meas", new DataCube([pAxis], [.. pts.Select(k => meas[c][k])]));
            foreach (var (name, of) in Circuit)
                ds.Add($"{tag}.{name}.meas", new DataCube([pAxis], [.. pts.Select(k => of(data.C11[k], data.C12[k], data.C21[k], data.C22[k]))]));
            lines.Add($"C–V against {sweptName}: {family.Length} curves at {fixedName} = {string.Join(", ", family.Select(G))} V, {pts.Length} measured point(s)");
            cvRows.Add([sweptName, $"{fixedName} = {string.Join(", ", family.Select(G))} V", $"{family.Length}", $"{pts.Length}"]);
        }
        return new ReportSection("C-V", ds, lines, new Dictionary<string, string>())
        {
            ResultTables = [new ReportTable("", ["Swept", "Curves at", "Curves", "Measured points"], cvRows)],
            Conditions =
            [
                "The measured points shown are those within half the family's spacing of each fixed voltage",
            ],
        };
    }

    /// <summary><paramref name="count"/> of the distinct values, spread from the lowest to the highest.</summary>
    private static double[] Spread(IEnumerable<double> values, int count)
    {
        var distinct = values.Select(v => Math.Round(v, 6)).Distinct().Order().ToArray();
        if (distinct.Length <= count) return distinct;
        return [.. Enumerable.Range(0, count).Select(i => distinct[(int)Math.Round(i * (distinct.Length - 1) / (double)(count - 1))]).Distinct()];
    }

    // ── PA modes ──────────────────────────────────────────────────────────────

    internal sealed record PaBiasPoint(double FrequencyHz, double Vgs, double Vds, double Ropt, Complex SourceZ, double AmbientC, double C22)
    {
        /// <summary>Where the frequency and the bias came from, as condition lines.</summary>
        public IReadOnlyList<string> Basis { get; init; } = [];
        /// <summary>The same, in a few words each, for the report dialog's empty fields.</summary>
        public string FrequencyHint { get; init; } = "";
        public string VgsHint { get; init; } = "";
        public string VdsHint { get; init; } = "";
        public string RoptHint { get; init; } = "";
        public string SourceHint { get; init; } = "";
    }

    /// <summary>
    /// The I–V data's largest drain current at the base periphery the PA classes run the model at: in a document of several
    /// sizes each set's current is divided by its size's core ratio. Taken as measured, the largest size's own Imax made
    /// R_opt several times too small for the base device, and every class's load sat far from the model's own
    /// maximum-power load (review 7). 0 when there is no I–V data.
    /// </summary>
    internal static double DataImax(CmcDocument doc, IReadOnlyDictionary<string, NormalisedData> data)
    {
        var b = DeviceSizes.Base(doc);
        double imax = 0;
        foreach (var set in doc.DataSets.Where(s => s.Kind is DataSetKind.DcIv or DataSetKind.PulsedIv or DataSetKind.SimulatedTables))
            if (data.TryGetValue(set.Name, out var d))
                foreach (var p in d.Points.Where(p => !p.Excluded && double.IsFinite(p.Id)))
                {
                    double ratio = b is { } bz && DeviceSizes.Of(doc, set, p) is { } z ? DeviceSizes.Ratio(z, bz) : 1.0;
                    imax = Math.Max(imax, Math.Abs(p.Id) / ratio);
                }
        return imax;
    }

    /// <summary>A frequency an eighth of fT or more below it leaves a FET ~18 dB of current gain — enough power gain to drive
    /// to compression; at the S data's median (often near fT on a millimetre-wave process) a class read about 1 dB of gain.</summary>
    internal const double FtDivisor = 8;

    /// <summary>The PA conditions: the stated ones, a measured large-signal set's where none is stated, and the defaults the
    /// options describe otherwise.</summary>
    private static PaBiasPoint PaBias(ModelValidation.Context ctx, ComposedCoreProgram program, ReportOptions o)
    {
        var basis = new List<string>();
        var measured = o.Vgs is null || o.Vds is null || o.FrequencyHz is null ? ModelValidation.MeasuredPaConditions(ctx) : null;
        var points = ctx.Data.Values.SelectMany(d => d.Points).Where(p => !p.Excluded).ToList();
        double vds = o.Vds ?? measured?.C.Vds ?? DefaultVds(ctx.Data);
        string vdsHint = o.Vds is not null ? "as stated" : measured is { C.Vds: not null } ms ? $"as measured in '{ms.Set}'" : "half the largest measured";
        string vgsHint, fHint;
        double t = ctx.Model.Temperature.Mode == TemperatureMode.Single ? ctx.Model.Temperature.T0 : 25;
        double gLo = points.Count > 0 ? points.Min(p => p.Vgs) : -5, gHi = points.Count > 0 ? points.Max(p => p.Vgs) : 0;
        // Imax from the data, not the model at (the highest vgs, the highest vds): the I–V data never reaches that corner —
        // the current saturates and the junction heats first — so a network is unconstrained there, and one read 34 A
        // where the data's largest current was 0.16 A, which made R_opt 1 Ω and every class a −60 dB attenuator.
        double imax = DataImax(ctx.Doc, ctx.Data) is var di && di > 0 ? di : Math.Abs(Id(program, gHi, vds, t));
        double vgs;
        if (o.Vgs is { } sv) { vgs = sv; vgsHint = "as stated"; basis.Add($"Bias: Vgs {G(vgs)} V, Vds {G(vds)} V, as the report's options state"); }
        else if (measured is { C.Vgs: { } mv } m)
        {
            vgs = mv;
            vgsHint = $"as measured in '{m.Set}'";
            basis.Add($"Bias: as measured in '{m.Set}' — Vds {G(vds)} V" +
                      (m.C.IdQuiescent is { } iq ? $", Idq {G(iq * 1e3)} mA (Vgs {G(vgs)} V draws it in the model)" : $", Vgs {G(vgs)} V"));
        }
        else
        {
            vgs = Bisect(v => Math.Abs(Id(program, v, vds, t)) - 0.02 * imax, gLo, gHi);
            vgsHint = "class AB, Id at 2 % of Imax";
            basis.Add($"Bias: class AB just above threshold — Vgs {G(vgs)} V, where the model draws 2 % of Imax ({G(imax * 1e3)} mA, " +
                      $"the I–V data's largest current) at Vds {G(vds)} V, half the largest measured Vds");
        }
        double f0;
        if (o.FrequencyHz is { } sf) { f0 = sf; fHint = "as stated"; basis.Add($"Frequency: {ModelValidation.GHz(f0)} GHz, as the report's options state"); }
        else if (measured is { C.FrequencyHz: { } mf } m2)
        {
            f0 = mf;
            fHint = $"as measured in '{m2.Set}'";
            basis.Add($"Frequency: {ModelValidation.GHz(f0)} GHz, as measured in '{m2.Set}'");
        }
        else
        {
            double ft = TransitionFrequency(ctx, vgs, vds, t);
            f0 = double.IsFinite(ft) ? Nice(ft / FtDivisor) : DefaultFrequencyHz(ctx.Doc, ctx.Data);
            fHint = double.IsFinite(ft) ? $"fT/{G(FtDivisor)}, fT {ModelValidation.GHz(ft)} GHz" : "the S data's median";
            basis.Add(double.IsFinite(ft)
                ? $"Frequency: {ModelValidation.GHz(f0)} GHz, about fT/{G(FtDivisor)} — the model's fT is {ModelValidation.GHz(ft)} GHz at this bias " +
                  "(|h21| = 1), so the device has the gain to compress"
                : $"Frequency: {ModelValidation.GHz(f0)} GHz, the S data's median (the model's fT could not be found at this bias)");
        }
        double ropt = o.RoptOhms ?? (imax > 0 ? 2 * 0.9 * vds / imax : 50);   // vknee = vds/10
        var zs = o.SourceZ ?? InputMatch(ctx, f0, vgs, vds, ropt, t);
        return new PaBiasPoint(f0, vgs, vds, ropt, zs, t, OutputCapacitance(ctx, program, vgs, vds, t).C22)
        {
            Basis = basis, FrequencyHint = fHint, VgsHint = vgsHint, VdsHint = vdsHint,
            RoptHint = o.RoptOhms is null ? "from the knee" : "as stated", SourceHint = o.SourceZ is null ? "conjugate match" : "as stated",
        };
    }

    /// <summary>
    /// The PA conditions the report would take with <paramref name="options"/> — each value and, in a few words, where it came
    /// from — through the very function the report resolves them with, for the report dialog's empty fields. The model is
    /// assembled from <paramref name="doc"/> into a scratch folder, so the document's cache is never touched. Null when the
    /// document has no composed model to evaluate yet.
    /// </summary>
    public static PaDefaults? ResolvePaConditions(string cmcPath, CmcDocument doc, IReadOnlyDictionary<string, NormalisedData> data,
                                                  ReportOptions options, RunControl? rc = null)
    {
        string scratch = Directory.CreateTempSubdirectory("crf-pa-conditions-").FullName;
        try
        {
            var model = CmodelExport.Assemble(cmcPath, doc, scratch, rc: rc);
            string modelPath = Path.Combine(scratch, "model.cmodel");
            using (var buffer = new MemoryStream())
            {
                CmodelFile.Write(model with { Symbol = null }, buffer);
                File.WriteAllBytes(modelPath, buffer.ToArray());
            }
            var composed = CmodelFile.Read(modelPath);
            var ctx = new ModelValidation.Context(Path.GetFullPath(cmcPath), doc, data, modelPath, composed,
                                                  ModelValidation.Settings(doc) with { MaxHarmonic = options.MaxHarmonic }, scratch, rc);
            var b = PaBias(ctx, ComposedCoreProgram.Compile(composed, "report"), options);
            return new PaDefaults(b.FrequencyHz, b.FrequencyHint, b.Vgs, b.VgsHint, b.Vds, b.VdsHint, b.Ropt, b.RoptHint, b.SourceZ, b.SourceHint);
        }
        catch (Exception ex) when (ex is ModelingException or CmcFormatException or IOException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
        finally
        {
            try { Directory.Delete(scratch, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// The model's fT at the bias: where its short-circuit current gain |h21| falls through 1, interpolated in log–log over
    /// a sweep from 100 MHz to 1 THz; NaN when it never does or the sweep does not solve.
    /// </summary>
    internal static double TransitionFrequency(ModelValidation.Context ctx, double vgs, double vds, double t)
    {
        double[] f = [.. Enumerable.Range(0, 41).Select(k => 1e8 * Math.Pow(10, k / 10.0))];
        try
        {
            var (lib, tb) = new Core.Netlist.CnlReader().Read(ValidationBench.SParams("report", ctx.Device(false, "g", "d"), t, vgs, vds, f, 50));
            using var nl = new Core.Elaboration.Elaborator(lib).Elaborate(tb);
            var s = SParameterEngine.Run(nl, f, HbCircuitRun.Settings())["S"];
            double prev = double.NaN;
            for (int k = 0; k < f.Length; k++)
            {
                Complex s11 = (Complex)s[k, 0, 0], s12 = (Complex)s[k, 0, 1], s21 = (Complex)s[k, 1, 0], s22 = (Complex)s[k, 1, 1];
                double h21 = Complex.Abs(-2 * s21 / ((1 - s11) * (1 + s22) + s12 * s21));
                if (k > 0 && prev > 1 && h21 <= 1)
                {
                    double a = Math.Log(prev), b = Math.Log(h21);
                    return f[k - 1] * Math.Pow(f[k] / f[k - 1], a / (a - b));
                }
                prev = h21;
            }
        }
        catch (Exception ex) when (ex is ModelingException or InvalidOperationException or ArgumentException) { }
        return double.NaN;
    }

    /// <summary>A frequency rounded to two significant figures, so the report's PA frequency reads as one a designer would pick.</summary>
    internal static double Nice(double hz)
    {
        if (!(hz > 0)) return hz;
        double unit = Math.Pow(10, Math.Floor(Math.Log10(hz)) - 1);
        return Math.Round(hz / unit) * unit;
    }

    /// <summary>The PA classes' frequency when none is stated: the S data's median frequency, else 2 GHz. Public so the
    /// report dialog shows the value the report will use.</summary>
    public static double DefaultFrequencyHz(CmcDocument doc, IReadOnlyDictionary<string, NormalisedData> data)
    {
        var f = doc.DataSets.Where(s => s.Kind == DataSetKind.SParams && data.ContainsKey(s.Name))
                   .SelectMany(s => data[s.Name].FrequenciesHz ?? []).ToList();
        return f.Count > 0 ? Median(f) : 2e9;
    }

    /// <summary>The PA classes' drain voltage when none is stated: half the largest measured, else 10 V.</summary>
    public static double DefaultVds(IReadOnlyDictionary<string, NormalisedData> data)
    {
        var points = data.Values.SelectMany(d => d.Points).Where(p => !p.Excluded).ToList();
        return points.Count > 0 ? 0.5 * points.Max(p => p.Vds) : 10;
    }

    private static double Id(ComposedCoreProgram program, double vgs, double vds, double t)
    {
        Span<double> s = stackalloc double[RuntimeEvaluator.MaxInputs], g = stackalloc double[RuntimeEvaluator.MaxInputs];
        program.DcSeeds(vgs, vds, t, s);
        return program.Channel(s[..program.Width], g);
    }

    private static double Bisect(Func<double, double> f, double lo, double hi)
    {
        double flo = f(lo);
        if (Math.Sign(flo) == Math.Sign(f(hi))) return lo;
        for (int i = 0; i < 60; i++)
        {
            double m = 0.5 * (lo + hi), fm = f(m);
            if (Math.Sign(fm) == Math.Sign(flo)) { lo = m; flo = fm; } else hi = m;
        }
        return 0.5 * (lo + hi);
    }

    /// <summary>The conjugate of the model's input impedance at the bias with <paramref name="rl"/> on the drain — the
    /// source a small-signal match would present.</summary>
    internal static Complex InputMatch(ModelValidation.Context ctx, double f0, double vgs, double vds, double rl, double t)
    {
        var (lib, tb) = new Core.Netlist.CnlReader().Read(ValidationBench.SParams("report", ctx.Device(false, "g", "d"), t, vgs, vds, [f0], 50));
        using var nl = new Core.Elaboration.Elaborator(lib).Elaborate(tb);
        var s = SParameterEngine.Run(nl, [f0], HbCircuitRun.Settings())["S"];
        Complex s11 = (Complex)s[0, 0, 0], s12 = (Complex)s[0, 0, 1], s21 = (Complex)s[0, 1, 0], s22 = (Complex)s[0, 1, 1];
        Complex gl = (rl - 50) / (rl + 50), gin = s11 + s12 * s21 * gl / (1 - s22 * gl);
        Complex zin = 50 * (1 + gin) / (1 - gin);
        return new Complex(Math.Max(zin.Real, 0.5), -zin.Imaginary);
    }

    /// <summary>
    /// The model's drain self-capacitance C22 = ∂Qd/∂vds at the intrinsic DC bias of (<paramref name="b"/>'s) vgs and vds —
    /// harmonicaRF's linearized output capacitance (R9D §3.4: a nonlinear capacitor at its DC operating point).
    /// </summary>
    internal static (double C22, double Vgsi, double Vdsi) OutputCapacitance(ModelValidation.Context ctx, ComposedCoreProgram program,
                                                                           double vgs, double vds, double t)
    {
        var (lib, tb) = new Core.Netlist.CnlReader().Read(ValidationBench.Dc("report", ctx.Device(false, "g", "d"), t, vgs, vds));
        using var nl = new Core.Elaboration.Elaborator(lib).Elaborate(tb);
        var dc = NonlinearDcEngine.Run(nl, HbCircuitRun.Settings());
        if (!dc.Converged) throw new ModelingException(StepName, $"the DC solve at Vgs {G(vgs)} V, Vds {G(vds)} V did not converge.");
        double V(string node) => nl.Nodes.IndexOf(node) is var i and > 0 ? dc.NodeVoltages[i - 1] : 0.0;
        double vgsi = V("X1.gi") - V("X1.si"), vdsi = V("X1.di") - V("X1.si");
        double tj = t + (ctx.Model.Thermal is null ? 0 : V("X1.t"));
        // The program is the base core's; the device placed is its core factor times it.
        double core = PeripheryScaling.CoreFactor(ctx.N, ctx.Model.BasePeriphery.Fingers, ctx.WidthRatio, ctx.OffsetRatio);
        return (ChargeFit.Capacitances(program, vgsi, vdsi, tj).C22 * core, vgsi, vdsi);
    }

    /// <summary>The loadpull disc about <paramref name="centre"/>: its centre, then <c>rings × spokes</c> points out to
    /// <paramref name="radius"/> in Γ renormalised to the centre — the disc's own Möbius automorphism, so every point stays
    /// on the chart.</summary>
    internal static IReadOnlyList<Complex> Disc(Complex centre, double radius, int rings, int spokes) =>
        [centre, .. from r in Enumerable.Range(1, rings) from s in Enumerable.Range(0, spokes)
                    let g = Complex.FromPolarCoordinates(radius * r / rings, 2 * Math.PI * s / spokes)
                    select (g + centre) / (1 + Complex.Conjugate(centre) * g)];

    internal static string Label(PaClass cls) => cls switch
    {
        PaClass.B => "Class B", PaClass.J => "Class J", PaClass.JStar => "Class J*", PaClass.F => "Class F", _ => "Class F-1",
    };

    private static ReportSection Mode(ModelValidation.Context ctx, ComposedCoreProgram program, PaClass cls, PaBiasPoint b,
                                      C2[] drain, ReportOptions o)
    {
        string label = Label(cls), stem = Group(label);
        var notes = new List<string>();
        var loads = ComposedClassLoads.ExtrinsicLoads(cls, b.Ropt, b.FrequencyHz, b.C22, drain, notes);
        Complex g1 = (loads[0] - 50) / (loads[0] + 50);
        var grid = Disc(g1, o.GammaRadius, o.Rings, o.Spokes);
        var lp = ModelValidation.LoadSweep(ctx, label, b.AmbientC, b.FrequencyHz, b.Vgs, b.Vds, b.SourceZ,
                                           [o.Source2f0 ?? ValidationBench.Short], loads[1..], grid, o.PinStart, o.PinStep, o.PinMax,
                                           o.Compression, out string cnl);
        var files = new Dictionary<string, string>(StringComparer.Ordinal) { [$"{stem}.cnl"] = cnl };

        // The region of convergence: the loads whose drive-up converged to the target compression or the drive cap.
        var stop = lp["StopCode"].RealValues;
        var gamma = lp["GammaLoad"].ComplexValues;
        var converged = stop.Select(c => c is 0 or 1 ? 1.0 : 0.0).ToArray();
        double share = converged.Average();
        var failed = Enumerable.Range(0, stop.Length).Where(k => converged[k] == 0).ToList();

        var ds = new DataSet();
        foreach (var (name, cube) in lp.Cubes)
            if (!name.StartsWith("__", StringComparison.Ordinal) || name == "__Freq") ds.Add(name, cube);
        var gridAxis = lp["StopCode"].Axes[0];
        ds.Add("Converged", new DataCube([gridAxis], converged));
        var nan = new Complex(double.NaN, double.NaN);
        ds.Add("GammaLoad.converged", new DataCube([gridAxis], [.. gamma.Select((g, k) => converged[k] == 1 ? g : nan)]));
        ds.Add("GammaLoad.failed", new DataCube([gridAxis], [.. gamma.Select((g, k) => converged[k] == 1 ? nan : g)]));
        var band = new Axis("harmonic", [.. Enumerable.Range(1, loads.Length).Select(k => (double)k)]);
        ds.Add("ZLoad.extrinsic", new DataCube([band], loads));
        ds.Add("ZLoad.intrinsic", new DataCube([band], [.. Enumerable.Range(1, loads.Length).Select(k => PaClassPresets.IntrinsicLoad(cls, k, b.Ropt))]));
        string roc = $"converged at {G(100 * share)} % of the disc" +
                     (failed.Count > 0 ? $", nearest failure |ΔΓ| {G(failed.Min(k => Complex.Abs((gamma[k] - g1) / (1 - Complex.Conjugate(g1) * gamma[k]))))}" : "");

        var surface = new LoadpullSurface(lp);
        var c = ConstraintSpec.AtCompression(o.Compression);
        var mxpAt = surface.MaxPower(0, c, SurfacePlane.Gamma)?.Interpolated;
        var mxeAt = surface.MaxEfficiency(0, c, SurfacePlane.Gamma)?.Interpolated;
        // The quiescent drain current: the drive-up's first rung at the class load, where the drive is far below compression.
        double idq = lp["BiasILoad"].RealValues is { Length: > 0 } bi ? Math.Abs(bi[0]) : double.NaN;
        string Read(Complex? g, string what, out double[] values)
        {
            values = [];
            if (g is not { } gg) return $"{what}: no load reached P-{G(o.Compression)}dB";
            double M(string metric) => surface.MetricAtCoord(0, metric, gg, c, SurfacePlane.Gamma);
            double pout = M("Pout_dBm");
            if (double.IsNaN(pout)) return $"{what} did not reach P-{G(o.Compression)}dB";
            double gain = M("Gt_dB"), pae = M("PAE"), de = M("Efficiency");
            values = [pout, gain, pae, de];
            ds.Add($"{what}.Gamma", DataCube.Scalar(gg));
            ds.Add($"{what}.Summary", new DataCube([new Axis("metric", [0, 1, 2, 3], labels: ["Pout_dBm", "Gt_dB", "PAE", "Efficiency"])], [pout, gain, pae, de]));
            return $"{what} Pout {G(pout)} dBm, Gt {G(gain)} dB, DE {G(de)} %, PAE {G(pae)} % at {Zs(50 * (1 + gg) / (1 - gg))} Ω";
        }
        var lines = new List<string>
        {
            $"{label} ({G(b.FrequencyHz / 1e9)} GHz, Vgs {G(b.Vgs)} V, Vds {G(b.Vds)} V, R_opt {G(b.Ropt)} Ω, C22 {G(b.C22 * 1e15)} fF, " +
            $"P-{G(o.Compression)}dB): {Read(converged[0] == 1 ? g1 : null, "Preset", out _)} · {Read(mxpAt, "MXP", out _)} · " +
            $"{Read(mxeAt, "MXE", out _)} · {roc}",
        };
        lines.AddRange(notes.Select(n => $"{label}: {n}"));

        int h = o.MaxHarmonic;
        // The three tables a loadpull summary gives, at P-comp dB: the maximum-power load, the maximum-efficiency load and the
        // class's own load, each with the bias, the source, the input impedance the device then presents, and its performance.
        IReadOnlyList<string> Cells(Complex? g, out bool any)
        {
            any = false;
            var cells = new List<string> { G(b.FrequencyHz / 1e9), G(b.Vds), double.IsFinite(idq) ? G(idq * 1e3) : "—", Zs(b.SourceZ) };
            double M(string metric) => g is { } gg ? surface.MetricAtCoord(0, metric, gg, c, SurfacePlane.Gamma) : double.NaN;
            double zr = M("Zin_real"), zi = M("Zin_imag"), pout = M("Pout_dBm");
            any = double.IsFinite(pout);
            cells.Add(double.IsFinite(zr) && double.IsFinite(zi) && any ? Zs(new Complex(zr, zi)) : "—");
            cells.Add(g is { } z ? Zs(50 * (1 + z) / (1 - z)) : "—");
            foreach (string m in new[] { "Pout_dBm", "Efficiency", "Gt_dB", "AMPM_deg", "IRL_dB" })
                cells.Add(any && M(m) is var v && double.IsFinite(v) ? G(v) : "—");
            return cells;
        }
        string[] headers = ["Freq (GHz)", "VDD (V)", "Idq (mA)", "Zs (Ω)", "Zin (Ω)", "ZL (Ω)", "Pout (dBm)", "DE (%)", "Gt (dB)", "AM–PM (°)", "IRL (dB)"];
        var classCells = Cells(converged[0] == 1 ? g1 : null, out _).ToList();
        classCells[5] = Zs(loads[0]);
        // The VSWR between the MXP load and the class's theoretical fundamental load heads the MXP table (owner, review 5).
        string toTheory = mxpAt is { } gp ? $" · VSWR to {label} theory {G(RfCore.RfHelpers.VswrFromZ(50 * (1 + gp) / (1 - gp), loads[0]))}" : "";
        var tables = new List<ReportTable>
        {
            new($"MXP — the maximum-power load at P-{G(o.Compression)}dB{toTheory}", headers, [Cells(mxpAt, out _)]),
            new($"MXE — the maximum-efficiency load at P-{G(o.Compression)}dB", headers, [Cells(mxeAt, out _)]),
            new($"{label} — the class's own load at P-{G(o.Compression)}dB", headers, [classCells]),
        };
        // One line, the harmonic terminations every table shares (only the fundamental load moves) — owner, review 5.
        string Zh(int k, bool load) => load ? (k - 1 < loads.Length ? ModelValidation.Ohms(loads[k - 1]) : "short")
                                            : k == 2 && o.Source2f0 is { } s2 ? ModelValidation.Ohms(s2) : "short";
        var tableNotes = new List<string>
        {
            string.Join(", ", Enumerable.Range(2, Math.Min(2, h - 1)).Select(k => $"ZL_{k}f0 = {Zh(k, true)}")
                .Concat(Enumerable.Range(2, Math.Min(2, h - 1)).Select(k => $"ZS_{k}f0 = {Zh(k, false)}"))),
        };

        var conditions = new List<string>(b.Basis)
        {
            $"Class load: R_opt {G(b.Ropt)} Ω at the intrinsic plane, carried out through the extrinsic network with the output capacitance " +
            $"C22 {G(b.C22 * 1e15)} fF linearised at the bias",
            $"Load (extrinsic): {string.Join(", ", loads.Select((z, k) => $"{(k == 0 ? "f0" : $"{k + 1}f0")} {ModelValidation.Ohms(z)}"))}" +
            (loads.Length < h ? $", above {loads.Length}f0 short" : ""),
            $"Source: {ModelValidation.Terminations(b.SourceZ, [o.Source2f0 ?? ValidationBench.Short], h)}",
            $"Loadpull disc: {grid.Count} loads — the class load and {o.Rings} ring(s) × {o.Spokes} spoke(s) out to |Γ| {G(o.GammaRadius)} about it; " +
            $"each driven up from {G(o.PinStart)} dBm in {G(o.PinStep)} dB steps to {G(o.Compression)} dB compression of Gt, or to {G(o.PinMax)} dBm",
            ModelValidation.Ambient(ctx, [b.AmbientC]) + $"; solver: {ValidationBench.HbText(h)}",
        };
        bool presetFailed = converged[0] != 1;
        var mxp = surface.MaxPower(0, c, SurfacePlane.Gamma);
        var grade = presetFailed ? Grade.Red : ReportGrades.Banded(1 - share, 1 - ReportGrades.DiscGreen, 1 - ReportGrades.DiscYellow);
        if (grade == Grade.Green && mxp is null) grade = Grade.Yellow;
        string meaning = grade switch
        {
            Grade.Green => $"HB converged at the class load and across the disc around it: the model drives to P-{G(o.Compression)}dB reliably here.",
            Grade.Yellow when mxp is null => $"No load in the disc reached P-{G(o.Compression)}dB within the drive ladder — raise the drive to see compression.",
            Grade.Yellow => "HB failed at some loads in the disc (red crosses on the region-of-convergence chart): expect convergence trouble there in a design.",
            _ when presetFailed => "HB did not converge at the class's own load — the model is not usable for this class as set up.",
            _ => "HB failed across much of the disc: the model's convergence in this class is poor.",
        };
        var scores = new List<ScoreRow>
        {
            new(label, "HB convergence over the loadpull disc",
                $"{G(100 * share)} % of {grid.Count} loads" + (presetFailed ? ", not at the class load" : ""), grade, meaning),
        };
        // Converging is not amplifying: a class whose best load has no gain says the set-up — or the model at this bias — is
        // wrong, and the section's numbers are not a prediction a design can use.
        if (mxp?.Interpolated is { } best)
        {
            double gt = surface.MetricAtCoord(0, "Gt_dB", best, c, SurfacePlane.Gamma), pae = surface.MetricAtCoord(0, "PAE", best, c, SurfacePlane.Gamma);
            if (!(gt > 0) || !(pae > 0))
                scores.Add(new ScoreRow(label, "PA prediction at MXP", $"Gt {G(gt)} dB, PAE {G(pae)} %", Grade.Red,
                    $"The model does not amplify at this set-up (R_opt {G(b.Ropt)} Ω, Vgs {G(b.Vgs)} V, Vds {G(b.Vds)} V, {ModelValidation.GHz(b.FrequencyHz)} GHz): " +
                    "check the report's PA options and the model's current at this bias before using this class's results."));
        }
        var (bandTable, others) = BandNotes(label, notes);
        return new ReportSection(label, ds, lines, files)
        {
            Conditions = conditions, Scores = scores, Tables = tables, TableNotes = tableNotes, TablesSummarise = true,
            ResultTables = bandTable is null ? [] : [bandTable], ResultNotes = others,
        };
    }

    /// <summary>A class's notes with its out-of-chart harmonic loads as a table — band, the load the class needs at the
    /// extrinsic plane, the passive load used — and one sentence for the rule; the other notes as they are.</summary>
    internal static (ReportTable? Table, List<string> Others) BandNotes(string label, IEnumerable<string> notes)
    {
        var rows = new List<IReadOnlyList<string>>();
        var others = new List<string>();
        string rule = "";
        foreach (string n in notes)
        {
            var m = System.Text.RegularExpressions.Regex.Match(n, @"^band (\d+) needs (.+?) Ω at the extrinsic plane, outside the Smith chart; (.+?) Ω is used, (.+)\.$");
            if (m.Success) { rows.Add([m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value]); rule = m.Groups[4].Value; }
            else others.Add($"{label}: {n}");
        }
        if (rows.Count == 0) return (null, others);
        others.Add($"{label}: harmonic loads outside the Smith chart at the extrinsic plane, a passive load used in their place ({rule}).");
        return (new ReportTable("Harmonic loads outside the Smith chart", ["Band", "Needed at the extrinsic plane (Ω)", "Used (Ω)"], rows), others);
    }

    // ── Arithmetic ────────────────────────────────────────────────────────────

    private static double Median(IEnumerable<double> values)
    {
        var v = values.Order().ToList();
        return v.Count == 0 ? double.NaN : v[v.Count / 2];
    }

    private static string G(double v) => ModelValidation.G(v);
    private static string Zs(Complex z) => $"{G(z.Real)}{(z.Imaginary < 0 ? "−" : "+")}j{G(Math.Abs(z.Imaginary))}";
}
