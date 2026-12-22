// The current constituents, Id and Ig, from DC or pulsed I–V, and the optional DC/RF dispersion
// (brief-modelcomposer-7 R-mc7-1 … R-mc7-5; overview D4, D6, D13).
//
//   1. The training points are the intrinsic points of the chosen I–V sets (MC-4 R-mc4-4), excluded points removed. One
//      quiescent point unless traps are modelled; a mix is refused naming what differs. With traps (MC-10 R-mc10-4) each
//      point is mapped to its trap state, and the enabled states are inputs of Id (never of Ig). At two or more ambient temperatures T
//      is an input (MC-9 R-mc9-1): each point at its chuck temperature, a DC point at its junction temperature
//      Tamb + Rth·P when self-heating is modelled, a point pulsed from a dissipating quiescent bias at Tamb + Rth·Pq.
//   2. The gate current is split into its two branches (GateSplit), and the channel current is the drain terminal's plus
//      the gate–drain branch, which leaves through the drain.
//   3. Each current is an ANN (MC-6 value training), a table (re-gridded through an ANN or an RBF, then MC-2's spline) or
//      an equation (a template or the user's own, its parameters fitted by the optimizer registry's algorithms).
//   4. The training domain's hull becomes each table or ANN's Domain, and G_x its extrapolation conductance (MC-2).
//   5. Optionally IdRF ([P1] eq. 6.52): derivative training on the intrinsic RF Gm and Gds, anchored to IdDC.
//   6. With self-heating or traps, an ANN Id (and a table's re-gridding network) trains by MC-6's combined mode: the I–V
//      values at each point's Tj and trap state, and the RF Gm/Gds as its derivatives with Tj and the trap states frozen at
//      each S point's DC values ([X03] §IV-C, [X10] §VI) — so one function gives both the DC and the RF output conductance
//      of [P1] eq. 6.69. With traps an equation template gains saturating trap terms, the DC I–V is a target or held out,
//      and its error is reported apart; dispersion (step 5) and drain–source exchange are refused.
//
// The result goes to the .cmc's Steps.Current; arrays to <name>.cmc-cache/current/. Cancelled, nothing is written.

using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Core.Devices.Composed.Traps;
using CircuitRF.Engine;
using CircuitRF.Engine.Modeling;
using CircuitRF.Engine.Modeling.Ann;
using CircuitRF.Engine.Optimization;
using RfCore.Data;
using RfCore.Export;

namespace CircuitRF.Design.Modeling;

/// <summary>A fitted current step: what the document records, the arrays its tables and networks name, and the settings
/// it was fitted with.</summary>
public sealed record CurrentFitResult(CurrentFitSettings Settings, CurrentFitRecord Record,
                                      IReadOnlyDictionary<string, DataCube> Arrays);

public static class CurrentFit
{
    public const string StepName = "Current";
    public const string CacheFolder = "current";

    private static readonly IReadOnlyList<string> Inputs = EquationFit.VoltageInputs;
    private static readonly IReadOnlyList<string> InputsWithT = [ComposedCoreProgram.Vgs, ComposedCoreProgram.Vds, ComposedCoreProgram.T];

    // ── The document ──────────────────────────────────────────────────────────

    /// <summary>The step's settings in <paramref name="doc"/>, or the defaults.</summary>
    public static CurrentFitSettings Settings(CmcDocument doc) =>
        Step(doc)?["Settings"] is { } s ? CurrentFitSettings.Parse(s, $"Steps.{StepName}.Settings") : CurrentFitSettings.Default;

    /// <summary>The step's recorded result, or null when it has not been run.</summary>
    public static CurrentFitRecord? Record(CmcDocument doc) =>
        Step(doc)?["Result"] is { } r ? CurrentFitRecord.Parse(r, $"Steps.{StepName}.Result") : null;

    /// <summary>
    /// The last fit in one line (MC-15 R-mc15-1): <c>Id: ANN 2×8 · held-out 0.8 % · domain 412 pts</c> — the drain current's
    /// method, its held-out error (the training error when nothing was held out) and the points it saw. Null before a fit.
    /// </summary>
    public static string? Summary(CmcDocument doc)
    {
        if (Record(doc) is not { } r) return null;
        var hidden = Settings(doc).Id.Hidden;
        var parts = new List<string> { $"Id: {MethodText(r.Id.Method, hidden)}" };
        if (r.Errors.TryGetValue("Id", out var e))
        {
            parts.Add(e.HeldOutCount > 0 ? $"held-out {G(100 * e.HeldOutRelative)} %" : $"training {G(100 * e.TrainRelative)} %");
            parts.Add($"domain {e.TrainCount + e.HeldOutCount} pts");
        }
        string line = string.Join(" · ", parts);
        return UnderFit(r.Id.Method, hidden, e) is { } advice ? $"{line}. {advice}" : line;
    }

    /// <summary>The held-out error, relative to Id's range, above which a large ANN fit is said to under-fit (MC-30 D3).</summary>
    public const double UnderFitError = 0.02;

    /// <summary>The training points above which an under-fit is the network's size rather than the data's noise (MC-30 D3).
    /// The shipped examples hold 50 and 638, at 1.6 % and 1.1 %, so neither trips it.</summary>
    public const int UnderFitPoints = 2000;

    /// <summary>
    /// One sentence naming the next network size up, when an ANN Id's held-out error exceeds <see cref="UnderFitError"/> over
    /// more than <see cref="UnderFitPoints"/> training points: <c>2×8 under-fits 24,000 points: try 2×16, or a Table.</c>
    /// The defaults stay as they are — growing them would change every existing document's next fit.
    /// </summary>
    internal static string? UnderFit(string method, IReadOnlyList<int> hidden, FitErrorRecord? e)
    {
        if (method != Constituent.AnnMethod || hidden.Count == 0 || e is null
            || e.HeldOutCount == 0 || e.HeldOutRelative <= UnderFitError || e.TrainCount <= UnderFitPoints)
            return null;
        string Size(IEnumerable<int> h) { var l = h.ToList(); return l.All(w => w == l[0]) ? $"{l.Count}×{l[0]}" : string.Join("-", l); }
        return string.Create(CultureInfo.InvariantCulture,
            $"{Size(hidden)} under-fits {e.TrainCount:N0} points: try {Size(hidden.Select(w => 2 * w))}, or a Table.");
    }

    /// <summary>A fitted constituent's method as the summary line names it: an ANN with its layers (<c>ANN 2×8</c>, or each
    /// layer's width when they differ), anything else by name.</summary>
    internal static string MethodText(string method, IReadOnlyList<int> hidden) =>
        method != Constituent.AnnMethod || hidden.Count == 0 ? method
        : hidden.All(h => h == hidden[0]) ? $"ANN {hidden.Count}×{hidden[0]}"
        : $"ANN {string.Join("-", hidden)}";

    /// <summary>The block's keys checked and parsed — <see cref="CmcFile.Validate"/>'s call.</summary>
    public static void Validate(CmcDocument doc)
    {
        if (Step(doc) is not { } o) return;
        CmcExtrinsic.Only(o, $"Steps.{StepName}", ["Network", "Settings", "Result", CmcStamps.DataKey]);
        Settings(doc);
        Record(doc);
    }

    /// <summary>The document with <paramref name="settings"/> as the step's settings; a recorded result is kept.</summary>
    public static CmcDocument WithSettings(CmcDocument doc, CurrentFitSettings settings)
    {
        var steps = StepsCopy(doc);
        var o = steps[StepName] as JsonObject ?? new JsonObject();
        steps[StepName] = o;
        o["Settings"] = settings.ToJson();
        return doc with { Steps = steps };
    }

    /// <summary>The document with <paramref name="result"/> recorded, through the network it was computed with (R-mc7-5).</summary>
    public static CmcDocument Apply(CmcDocument doc, CurrentFitResult result)
    {
        var steps = StepsCopy(doc);
        steps[StepName] = new JsonObject
        {
            ["Network"] = NetworkFit.Digest(CmcExtrinsic.Network(doc)),
            ["Settings"] = result.Settings.ToJson(),
            ["Result"] = result.Record.ToJson(),
        };
        return doc with { Steps = steps };
    }

    private static JsonObject? Step(CmcDocument doc) =>
        doc.Steps is JsonObject s && s[StepName] is { } n ? CmcExtrinsic.Obj(n, $"Steps.{StepName}") : null;

    private static JsonObject StepsCopy(CmcDocument doc) =>
        doc.Steps is JsonObject s ? (JsonObject)JsonNode.Parse(s.ToJsonString())! : new JsonObject();

    /// <summary>
    /// Reads the <c>.cmc</c>, fits with its settings, writes the arrays and the document — what the window and the
    /// <c>model</c> verb both call. Cancelled, nothing is written.
    /// </summary>
    public static CurrentFitResult FitFile(string cmcPath, RunControl? rc = null)
    {
        var doc = CmcFile.Read(cmcPath);
        var data = new CmcCache(cmcPath).Open(doc, rc).Data;
        var intrinsic = new IntrinsicExtraction(cmcPath).Run(doc, data, rc: rc);
        var result = Run(doc, data, intrinsic, Settings(doc), rc);
        rc?.ThrowIfCancellationRequested();
        WriteArrays(cmcPath, CacheFolder, result.Record.Arrays, result.Arrays);
        CmcFile.Write(cmcPath, CmcStamps.Stamp(Apply(doc, result), StepName, CmcStamps.DataDigest(cmcPath, doc), cmcPath));
        return result;
    }

    /// <summary>The recorded step and its arrays from the cache; null when there is no record, or its arrays are not in the
    /// cache (derived data: run the step again).</summary>
    public static CurrentFitResult? Load(string cmcPath, CmcDocument doc)
    {
        if (Record(doc) is not { } record) return null;
        return ReadArrays(cmcPath, CacheFolder, record.Arrays) is { } arrays ? new CurrentFitResult(Settings(doc), record, arrays) : null;
    }

    /// <summary>Whether the record's arrays are in the cache: a record whose arrays are gone is a fit that has to be run again,
    /// and the rail must not tick it. A file check only — reading it is <see cref="Load"/>'s.</summary>
    public static bool HasArrays(string cmcPath, CmcDocument doc) =>
        Record(doc) is { } record && ArraysPresent(cmcPath, CacheFolder, record.Arrays);

    internal static bool ArraysPresent(string cmcPath, string folder, string key) =>
        key.Length == 0 || File.Exists(Path.Combine(CmcCache.FolderFor(cmcPath), folder, key + ".npy"));

    /// <summary>A step's arrays from <c>&lt;name&gt;.cmc-cache/&lt;folder&gt;/&lt;key&gt;.npy</c>; empty for an empty key, null when the
    /// file is missing or unreadable (derived data: run the step again).</summary>
    internal static Dictionary<string, DataCube>? ReadArrays(string cmcPath, string folder, string key)
    {
        var arrays = new Dictionary<string, DataCube>(StringComparer.Ordinal);
        if (key.Length == 0) return arrays;
        string file = Path.Combine(CmcCache.FolderFor(cmcPath), folder, key + ".npy");
        if (!File.Exists(file)) return null;
        try
        {
            var ds = DataSetImporter.Import(file).DataSet;
            foreach (var (name, cube) in ds.Cubes) arrays[name] = cube;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or ArgumentException)
        { return null; }
        return arrays;
    }

    /// <summary>The content key of a result's arrays: what the record names and the cache file is called.</summary>
    internal static string ArraysKey(IReadOnlyDictionary<string, DataCube> arrays, out byte[] bytes)
    {
        var ds = new DataSet();
        foreach (var (name, cube) in arrays.OrderBy(kv => kv.Key, StringComparer.Ordinal)) ds.Add(name, cube);
        using var m = new MemoryStream();
        DataSetExporter.ExportNpy(ds, m);
        bytes = m.ToArray();
        return Convert.ToHexStringLower(SHA256.HashData(bytes))[..32];
    }

    /// <summary>A step's arrays written as one grouped <c>.npy</c> named by <paramref name="key"/>, by a temporary file and a
    /// rename; the folder's other entries are removed.</summary>
    internal static void WriteArrays(string cmcPath, string cacheFolder, string key, IReadOnlyDictionary<string, DataCube> arrays)
    {
        string folder = Path.Combine(CmcCache.FolderFor(cmcPath), cacheFolder);
        if (key.Length == 0) return;
        ArraysKey(arrays, out var bytes);
        Directory.CreateDirectory(folder);
        string target = Path.Combine(folder, key + ".npy");
        string tmp = target + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, target, overwrite: true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
        foreach (string file in Directory.EnumerateFiles(folder, "*.npy"))
            if (Path.GetFileNameWithoutExtension(file) != key)
                try { File.Delete(file); } catch (IOException) { }
    }

    // ── The fit ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Fits the current constituents (R-mc7-1 … R-mc7-5). <paramref name="data"/> is the open document's normalised data
    /// and <paramref name="intrinsic"/> its intrinsic data (<see cref="IntrinsicExtraction"/>). Throws
    /// <see cref="ModelingException"/> for a refusal and <see cref="OperationCanceledException"/> when cancelled.
    /// </summary>
    public static CurrentFitResult Run(CmcDocument doc, IReadOnlyDictionary<string, NormalisedData> data,
                                       IntrinsicResult intrinsic, CurrentFitSettings settings, RunControl? rc = null)
    {
        rc?.ThrowIfCancellationRequested();
        var report = new List<string>();
        if (TrapFit.Modelled(doc))
        {
            // R-mc10-5: the trap states carry the DC/RF difference; and they follow the forward device, which has no image.
            if (settings.Dispersion is not null)
                throw new ModelingException("Current", "dispersion and traps are not combined: with traps the DC/RF difference follows from the trap states.");
            if (settings.Symmetry == DrainSourceSymmetry.Exchange)
                throw new ModelingException("Current", "drain–source exchange is not defined for a model with traps.");
        }
        var heating = ThermalFit.Heating(doc);
        var iv = Gather(doc, data, intrinsic, settings, report, heating);
        var arrays = new Dictionary<string, DataCube>(StringComparer.Ordinal);
        var gx = new Dictionary<string, double>(StringComparer.Ordinal);
        var errors = new Dictionary<string, FitErrorRecord>(StringComparer.Ordinal);

        // Id (R-mc7-2): relative weighting with a floor.
        double idMax = iv.Id.Max(Math.Abs);
        double[] idW = [.. iv.Id.Select(y => Weight(y, settings.IdFloor * idMax))];
        AnnDerivativeData? rf = null;
        if (iv.SelfHeated && TrapFit.Settings(doc) is { Modelled: true, Shifted: true })
            // MC-19 R-mc19-3: under a shift coupling the RF/DC difference in gm and gds is what the trap step fits the strengths
            // to; trained into Id₀ it would be read as neither.
            report.Add("Id: trap-free under the shift coupling; the RF Gm and Gds fit the trap strengths, not Id.");
        else if (iv.SelfHeated || iv.Trapped)
        {
            if (settings.Id.Method != CurrentMethod.Equation) rf = RfDerivatives(doc, data, intrinsic, settings, heating, iv, report);
            else report.Add($"Id: an Equation trains on I–V values only; the RF Gm and Gds are not used.");
        }
        // MC-FAM R-mcfam-7: the on-state slope at Vds = 0 the S sees, as a derivative target of Id.
        var onState = settings.SConductance ? OnStateConductance(doc, data, intrinsic, iv, report) : null;
        double rfWeight = 1.0;
        if (onState is not null && settings.Id.Method != CurrentMethod.Equation) (rf, rfWeight) = WithOnState(rf, onState, iv.Id.Length);
        // With Exchange, Id is zero at vds = 0 by construction: its image steps there by twice whatever it is not.
        ConstituentZero? idZero = settings.Symmetry == DrainSourceSymmetry.Exchange ? new(ComposedCoreProgram.Vds, 0.0) : null;
        var idFit = FitPayloads("Id", settings.Id,
            [new("Id", iv.Id, idW, Own(0, 1), Zero: idZero)], iv, settings, report, rc, rf, onState, rfWeight);
        var idConstituent = idFit.Constituent;

        // Ig: log-magnitude weighting, each branch on its own split target.
        Constituent igConstituent;
        PayloadFit? igFit = null;
        if (iv.Ig.Length == 0)
        {
            igConstituent = Constituent.GateEquations("0", "0", Inputs);
            report.Add("no gate current in the data; Ig is zero.");
        }
        else
        {
            // A table or network fits u = asinh(Ig/I0) unweighted — an equal error in u is an equal ratio in Ig above I0;
            // an equation, whose form already spans the decades, fits Ig itself weighted by 1/max(|Ig|, I0)².
            double igMax = Math.Max(iv.Ig.Max(Math.Abs), 1e-300);
            double floor = settings.IgFloor * igMax;
            bool transformed = settings.Ig.Method != CurrentMethod.Equation;
            double[] W(double[] y) => [.. y.Select(v => transformed ? 1.0 : Weight(v, floor))];
            igFit = FitPayloads("Ig", settings.Ig,
                [new("IgGs", iv.IgGs, W(iv.IgGs), Own(1, 0), transformed ? floor : null),
                 new("IgGd", iv.IgGd, W(iv.IgGd), Own(1, -1), transformed ? floor : null)],
                iv.ForGate, settings, report, rc);
            igConstituent = igFit.Constituent;
        }

        var edges = new List<string>();
        foreach (var f in igFit is null ? [idFit] : new[] { idFit, igFit })
            foreach (var p in f.Payloads)
            {
                foreach (var (k, v) in p.Arrays) arrays[k] = v;
                if (p.Gx is { } g) gx[p.Name] = g;
                if (p.Edges is { } e) edges.Add($"{p.Name} {e}");
                errors[p.Name] = p.Error;
            }

        // The report (R-mc7-5): the fitted Gm and Gds against the data's own DC derivatives.
        var conductance = Conductances(iv, idFit.Payloads[0].Eval, report);
        if (DeviceSizes.IsFamily(doc, data)) SizeAgreement(doc, intrinsic, iv, idFit.Payloads[0].Eval, report);
        ValidationRecord? dcIv = null;
        if (iv.Trapped && iv.DcX.Length > 0)
        {
            // R-mc10-5: the DC I–V at its DC trap states, reported apart from the training error whether it trained or not.
            var f = idFit.Payloads[0].Eval;
            double sq = 0;
            for (int k = 0; k < iv.DcX.Length; k++) sq += Math.Pow(f(iv.DcX[k]).F - iv.DcId[k], 2);
            double rms = Math.Sqrt(sq / iv.DcX.Length), range = iv.DcId.Max() - iv.DcId.Min();
            dcIv = new ValidationRecord(iv.DcX.Length, rms, range > 0 ? rms / range : 0);
            bool held = TrapFit.Settings(doc).DcIv == DcIvUse.Validation;
            report.Add($"Id: DC I–V error {G(100 * dcIv.Relative)} % of its range over {dcIv.Count} point(s) ({(held ? "validation" : "trained on")}).");
        }
        SymmetryRecord? symmetry = settings.Symmetry == DrainSourceSymmetry.Exchange
            ? Jumps(iv, idFit.Payloads[0].Eval, igFit?.Payloads[0].Eval, igFit?.Payloads[1].Eval)
            : null;

        // DC/RF dispersion (R-mc7-4).
        Constituent? idRf = null;
        double? eq649 = null;
        (double, double)? reference = null;
        if (settings.Dispersion is { } disp)
        {
            var dsp = Dispersion(doc, intrinsic, settings, disp, iv, idFit.Payloads[0].Eval, report, rc);
            idRf = dsp.Constituent;
            foreach (var (k, v) in dsp.Payload.Arrays) arrays[k] = v;
            gx["IdRF"] = dsp.Payload.Gx!.Value;
            if (dsp.Payload.Edges is { } e) edges.Add($"IdRF {e}");
            errors["IdRF"] = dsp.Payload.Error;
            eq649 = dsp.Eq649;
            reference = dsp.Reference;
        }

        NegativeEdgeGm(iv.X, idFit.Payloads[0].Eval, settings.Extrapolation, report);

        // R-mc29-4: the law, and where each current's data stops — a quiet edge is one the model continues flat.
        if (edges.Count > 0)
            report.Add($"Extrapolation (local, ten times the edge's own conductance, capped at G_x): {string.Join("; ", edges)}.");

        string key = arrays.Count > 0 ? ArraysKey(arrays, out _) : "";
        var record = new CurrentFitRecord
        {
            Id = idConstituent, Ig = igConstituent, IdRF = idRf, Gx = gx, Tau = settings.Dispersion?.Tau, Arrays = key,
            Errors = errors, Conductance = conductance, Symmetry = symmetry, Eq649 = eq649, Reference = reference,
            Traps = iv.Traps?.Block, DcIv = dcIv, Report = report,
        };
        return new CurrentFitResult(settings, record, arrays);
    }

    /// <summary>
    /// The gate current's points when it takes trap states (<see cref="CurrentFitSettings.GateStates"/>): each point with a
    /// gate current and a trap state, the named states appended in the model's order. A gate trap that holds back forward
    /// conduction makes the pulsed gate current depend on the quiescent gate voltage, which only the state can tell apart.
    /// </summary>
    private static IvPoints GateWithStates(CurrentFitSettings settings, TrapMapping traps, IvPoints gate, int[] gateIdx,
                                           List<double[]?> phi, int first, List<KeyValuePair<string, (double, double)>> box,
                                           double[] gs, double[] gd, List<double?> ig)
    {
        foreach (string name in settings.GateStates)
            if (!traps.States.Contains(name))
                throw new ModelingException("Current",
                    $"GateStates names '{name}', which is not a trained trap state; the states are {string.Join(", ", traps.States)}.");
        if (settings.Ig.Method == CurrentMethod.Equation)
            throw new ModelingException("Current", "GateStates needs an ANN or Table Ig: an equation's form has no trap state in it.");
        if (settings.Symmetry == DrainSourceSymmetry.Exchange)
            throw new ModelingException("Current", "GateStates and Symmetry Exchange cannot be combined: the image maps the voltages, not a gate trap.");
        var states = traps.States.Where(settings.GateStates.Contains).ToArray();
        int[] column = [.. states.Select(n => first + traps.States.ToList().IndexOf(n))];
        var keep = gateIdx.Where(k => phi[k] is not null).ToArray();
        if (keep.Length < 4) throw new ModelingException("Current", $"{keep.Length} gate-current point(s) with a trap state; a fit needs at least 4.");
        double[][] xg = [.. keep.Select(k => (double[])[.. phi[k]!.Take(first), .. column.Select(c => phi[k]![c])])];
        var gateBox = box.Where(b => b.Key == ComposedCoreProgram.T || states.Contains(b.Key)).ToList();
        return new IvPoints
        {
            X = xg, Id = [], Ig = [.. keep.Select(k => ig[k]!.Value)], IgGs = [.. keep.Select(k => gs[k])],
            IgGd = [.. keep.Select(k => gd[k])], ForGate = null!, Domain = Hull(xg) with { Box = gateBox },
            TemperatureC = gate.TemperatureC, Inputs = [.. gate.Inputs, .. states], HasT = gate.HasT,
            Ambient = [.. keep.Select(k => gate.Ambient[Array.IndexOf(gateIdx, k)])], SelfHeated = gate.SelfHeated,
        };
    }

    /// <summary>The gate current's points without a trap input: every point with a gate current, as before. Pulsed sets at
    /// several trap levels then reach one Ig, which is right when the gate current does not depend on the traps; the report
    /// says so, since a gate trap makes it an average.</summary>
    private static IvPoints GateWithoutStates(IvPoints gate, int[] gateIdx, List<double[]?> phi, List<CmcDataSet> chosen,
                                              List<string> report)
    {
        if (chosen.Count(s => s.Kind == DataSetKind.PulsedIv) >= 2 && gateIdx.Any(k => phi[k] is not null))
            report.Add("Ig takes no trap state and trains on every pulsed set's gate current; if it depends on the quiescent gate " +
                       "voltage, name the gate-lag state in GateStates.");
        return gate;
    }

    private static double Weight(double y, double floor)
    {
        double m = Math.Max(Math.Abs(y), floor);
        return m > 0 ? 1.0 / (m * m) : 1.0;
    }

    /// <summary>A current's own branch voltage, <c>a·vgs + b·vds</c> (MC-2's G_x term); padded with zeros over any further
    /// input by <see cref="OwnOver"/>.</summary>
    private static double[] Own(double vgs, double vds) => [vgs, vds];

    private static double[] OwnOver(double[] own, int inputs) => [.. own, .. new double[inputs - own.Length]];

    // ── Training points (R-mc7-1) ─────────────────────────────────────────────

    /// <summary>The intrinsic points one fit trains on, and the domain they span.</summary>
    internal sealed class IvPoints
    {
        public required double[][] X { get; init; }
        public required double[] Id { get; init; }
        public required double[] Ig { get; init; }
        public required double[] IgGs { get; init; }
        public required double[] IgGd { get; init; }
        /// <summary>The points that carry a gate current, by index into the gate arrays — the Ig fit's own points.</summary>
        public required IvPoints ForGate { get; init; }
        public required TrainingDomain Domain { get; init; }
        /// <summary>The lowest temperature in the data (the only one at one temperature), °C.</summary>
        public double TemperatureC { get; init; } = 25;
        /// <summary><c>vgs, vds</c>, and <c>T</c> at two or more temperatures — each row of <see cref="X"/> is one value of each.</summary>
        public IReadOnlyList<string> Inputs { get; init; } = EquationFit.VoltageInputs;
        /// <summary>Each point's ambient (chuck) temperature, °C.</summary>
        public double[] Ambient { get; init; } = [];
        /// <summary>Whether the DC points sit at their junction temperatures (self-heating modelled).</summary>
        public bool SelfHeated { get; init; }
        /// <summary>Each row of <see cref="X"/>'s data set and point index there — what the window's plots group the measured
        /// families by (MC-15). Empty for the gate's own points.</summary>
        public (string Set, int Point)[] Origin { get; init; } = [];
        /// <summary>How these points' gate currents were shared between the two branches; null for the gate's own points.</summary>
        public GateBranches? Branches { get; init; }

        /// <summary>Whether T is an input.</summary>
        public bool HasT { get; init; }

        /// <summary>The trap states the points were mapped to (MC-10), or null without traps. Then each row of
        /// <see cref="X"/> ends with the enabled states' values, and <see cref="Inputs"/> with their names.</summary>
        public TrapMapping? Traps { get; init; }

        public bool Trapped => Traps is not null;

        /// <summary>The DC points at their DC trap states (MC-10), whether they trained or were held out — what the DC I–V
        /// error is reported over; empty without traps.</summary>
        public double[][] DcX { get; init; } = [];
        public double[] DcId { get; init; } = [];

        /// <summary>A point of this fit's inputs at a bias: at <paramref name="t"/> when T is an input. Not with traps.</summary>
        public double[] At(double vgs, double vds, double t) => HasT ? [vgs, vds, t] : [vgs, vds];

        /// <summary>The middle of the temperature span, °C.</summary>
        public double MidT => Domain.Box.FirstOrDefault(b => b.Key == ComposedCoreProgram.T) is { Key: not null } b
            ? 0.5 * (b.Value.Lo + b.Value.Hi) : TemperatureC;
    }

    /// <summary>The I–V sets the current step trains on: those it names, or every DcIv, PulsedIv and SimulatedTables set.</summary>
    internal static List<CmcDataSet> ChosenIv(CmcDocument doc, CurrentFitSettings settings) =>
        settings.DataSets.Count > 0
            ? [.. settings.DataSets.Select(n => doc.DataSets.FirstOrDefault(s => s.Name == n)
                                               ?? throw new ModelingException(n, "the current step names it, and the document has no such data set."))]
            : doc.DataSets.Where(s => s.Kind is DataSetKind.DcIv or DataSetKind.PulsedIv or DataSetKind.SimulatedTables).ToList();

    /// <summary>
    /// The training points. With traps modelled (MC-10 R-mc10-4) and <paramref name="withTraps"/>, every point is mapped to
    /// its trap state, which <c>Id</c> takes as further inputs: a pulsed point beyond its trap-setting bias under TrapState
    /// auto is left out of Id, and so are the DC points when the DC I–V is held out as validation. The gate current takes
    /// no trap input (D10) unless GateStates names one, and then trains on the points with a trap state; without, it
    /// trains on every usable point.
    /// </summary>
    /// <param name="temperatures">The temperatures the fit saw, for a caller gathering fewer sets than it did — the window's
    /// plots gather one set at a time, and a set at one ambient would otherwise make <c>T</c> no input and leave every DC
    /// point at the ambient rather than at its junction temperature, so the model was drawn unheated against heated data.
    /// Null is the gathered sets' own.</param>
    internal static IvPoints Gather(CmcDocument doc, IReadOnlyDictionary<string, NormalisedData> data, IntrinsicResult intrinsic,
                                    CurrentFitSettings settings, List<string> report, ThermalHeating? heating = null,
                                    bool withTraps = true, IReadOnlyList<double>? temperatures = null)
    {
        heating ??= ThermalHeating.None;
        var chosen = ChosenIv(doc, settings);
        if (chosen.Count == 0)
            throw new ModelingException("Current", "there is no I–V data set (DcIv, PulsedIv or SimulatedTables) to fit the currents to.");
        var trapSettings = withTraps ? TrapFit.Settings(doc) : TrapFitSettings.Default;
        if (trapSettings is { Modelled: true, Shifted: true })
        {
            // MC-19 R-mc19-5: under a shift coupling Id is the trap-free current at DC, so pulsed I–V beside DC trains nothing.
            trapSettings = TrapFitSettings.Default;
            var dc = chosen.Where(s => s.Kind is not (DataSetKind.PulsedIv or DataSetKind.PulsedSParams)).ToList();
            if (dc.Count > 0 && dc.Count < chosen.Count)
            {
                report.Add($"Id is trap-free under the shift coupling: {string.Join(", ", chosen.Except(dc).Select(s => s.Name))} left out.");
                chosen = dc;
            }
        }
        TrapMapping? traps = null;
        if (trapSettings.Modelled)
        {
            traps = TrapFit.Map(doc, data, intrinsic, trapSettings, chosen, "pulsed I–V");
            report.AddRange(traps.Report);
        }
        else
        {
            // No traps: one trap state per fit, and DC holds the states at their own equilibrium at every bias — the state
            // a trap-free model describes. Pulsed sets beside DC are left out, as the shift coupling leaves them, rather
            // than refused: choosing no traps is choosing the DC model.
            var dc = chosen.Where(s => s.Kind is not (DataSetKind.PulsedIv or DataSetKind.PulsedSParams)).ToList();
            if (dc.Count > 0 && dc.Count < chosen.Count)
            {
                report.Add($"No traps are modelled, so Id is trained on the DC data: {string.Join(", ", chosen.Except(dc).Select(s => s.Name))} left out.");
                chosen = dc;
            }
            TrapCondition(chosen, "Current");
        }
        var temps = temperatures ?? Temperatures(chosen, data);
        double t = temps.Count > 0 ? temps[0] : 25.0;
        bool hasT = temps.Count >= 2;
        bool selfHeating = hasT && heating.SelfHeating;
        if (selfHeating && heating.Rth is null && chosen.Any(s => s.Kind == DataSetKind.DcIv))
            throw new ModelingException("Current",
                "self-heating puts each DC point at its junction temperature, which needs Rth; run the thermal step or type Rth.");

        var x = new List<double[]>();
        var ambient = new List<double>();
        var id = new List<double>();
        var ig = new List<double?>();
        var phi = new List<double[]?>();     // a point's trap states; null when it does not train Id
        var dcX = new List<double[]>();
        var dcAt = new List<int>();          // where each DC point sits among the gathered points
        var origin = new List<(string Set, int Point)>();
        var forSplit = new List<GateBranches.Point>();
        int noId = 0, reverse = 0;
        foreach (var set in chosen)
        {
            if (!intrinsic.Sets.TryGetValue(set.Name, out var ds))
                throw new ModelingException(set.Name, "it has no intrinsic data; de-embed it first.");
            double[] vgs = ds["Vgsi"].RealValues, vds = ds["Vdsi"].RealValues, igs = ds["Ig"].RealValues,
                     ids = ds["Id"].RealValues, ex = ds["Excluded"].RealValues;
            var points = data.TryGetValue(set.Name, out var d) && d.Points.Count == vgs.Length ? d.Points : null;

            // What T means for this set (R-mc9-1): its chuck temperature; a DC point's junction temperature with
            // self-heating; a pulse from a dissipating quiescent bias starts Rth·Pq above the chuck once Rth is known.
            bool dc = set.Kind == DataSetKind.DcIv;
            double? pq = QuiescentPower(set);
            if (hasT && pq is > 0 && heating.Rth is null)
                report.Add($"{set.Name} pulses from a dissipating quiescent bias; its T is the chuck temperature until Rth is known.");
            for (int k = 0; k < vgs.Length; k++)
            {
                if (ex[k] != 0 || !double.IsFinite(vgs[k]) || !double.IsFinite(vds[k])) continue;
                if (double.IsNaN(ids[k])) { noId++; continue; }
                if (settings.Symmetry == DrainSourceSymmetry.Exchange && vds[k] < 0) { reverse++; continue; }
                double tAmb = AmbientOf(set, points?[k]);
                double tk = tAmb;
                if (hasT && dc && selfHeating)
                    tk = tAmb + heating.RthAt(tAmb) * Power(vgs[k], vds[k], double.IsNaN(igs[k]) ? 0 : igs[k], ids[k]);
                else if (hasT && pq is > 0 && heating.Rth is not null)
                    tk = tAmb + heating.RthAt(tAmb) * pq.Value;
                double[] xk = hasT ? [vgs[k], vds[k], tk] : [vgs[k], vds[k]];
                x.Add(xk);
                origin.Add((set.Name, k));
                ambient.Add(tAmb);
                id.Add(ids[k]);
                ig.Add(double.IsNaN(igs[k]) ? null : igs[k]);
                forSplit.Add(BranchPoint(set.Name, vgs[k], vds[k], igs[k], ids[k], tAmb));
                if (traps is null) continue;
                var state = traps.At(set.Name, k);
                bool dcPoint = set.Kind is not (DataSetKind.PulsedIv or DataSetKind.PulsedSParams);
                if (dcPoint && state is not null) { dcX.Add([.. xk, .. state]); dcAt.Add(x.Count - 1); }
                phi.Add(state is null || dcPoint && trapSettings.DcIv == DcIvUse.Validation ? null : [.. xk, .. state]);
            }
        }
        if (hasT && !selfHeating && chosen.Any(s => s.Kind == DataSetKind.DcIv))
            report.Add("DC points are at their ambient temperature: their self-heating is embedded statically.");
        if (noId > 0) report.Add($"{noId} point(s) without a drain current left out.");
        if (reverse > 0) report.Add($"{reverse} point(s) at vds < 0 left out: with Exchange the fit reads vds ≥ 0.");
        if (x.Count < 4) throw new ModelingException("Current", $"{x.Count} usable I–V point(s); a current fit needs at least 4.");

        // The gate split, then the channel current: the drain terminal carries Id − IgGd.
        int n = x.Count;
        var gs = new double[n];
        var gd = new double[n];
        var branches = GateBranches.Of(settings.GateSplit, forSplit, settings.Symmetry == DrainSourceSymmetry.Exchange, report);
        for (int k = 0; k < n; k++)
        {
            double g = ig[k] ?? 0.0;
            gd[k] = branches.Drain(g, x[k][1], ambient[k]);
            gs[k] = g - gd[k];
        }
        double[] channel = [.. Enumerable.Range(0, n).Select(k => id[k] + gd[k])];

        var gateIdx = Enumerable.Range(0, n).Where(k => ig[k] is not null).ToArray();
        if (gateIdx.Length > 0 && gateIdx.Length < n) report.Add($"{n - gateIdx.Length} point(s) without a gate current left out of Ig.");
        // With Exchange the drain current is zero at vds = 0 by construction (ZeroAt), read at every point's own vgs: the
        // domain spans that line, so the held point is the network itself wherever a point trained, not its continuation.
        var domain = Hull(settings.Symmetry == DrainSourceSymmetry.Exchange
            ? [.. x, .. x.Select(p => { var q = (double[])p.Clone(); q[1] = 0.0; return q; })]
            : x);
        if (hasT) domain = domain with { Box = [new(ComposedCoreProgram.T, (x.Min(p => p[2]), x.Max(p => p[2])))] };
        var inputs = hasT ? InputsWithT : Inputs;
        var gate = new IvPoints
        {
            X = [.. gateIdx.Select(k => x[k])], Id = [.. gateIdx.Select(k => channel[k])], Ig = [.. gateIdx.Select(k => ig[k]!.Value)],
            IgGs = [.. gateIdx.Select(k => gs[k])], IgGd = [.. gateIdx.Select(k => gd[k])],
            ForGate = null!, Domain = domain, TemperatureC = t, Inputs = inputs, HasT = hasT,
            Ambient = [.. gateIdx.Select(k => ambient[k])], SelfHeated = selfHeating,
        };
        if (settings.GateStates.Count > 0 && withTraps && traps is null)
            throw new ModelingException("Current",
                "GateStates gives the gate current trap states, which needs trained traps (Traps: CaptureEmission or Custom, " +
                "the Trained coupling); remove GateStates or train the traps.");
        if (traps is null)
            return new IvPoints
            {
                X = [.. x], Id = channel, Ig = gate.Ig, IgGs = gate.IgGs, IgGd = gate.IgGd, ForGate = gate,
                Domain = domain, TemperatureC = t, Inputs = inputs, HasT = hasT, Ambient = [.. ambient], SelfHeated = selfHeating,
                Origin = [.. origin], Branches = branches,
            };

        // With traps the drain current trains on the points that have a trap state, each with the states appended; the DC
        // points' targets are their channel currents, in the order they were gathered.
        var train = Enumerable.Range(0, n).Where(k => phi[k] is not null).ToArray();
        if (train.Length < 4) throw new ModelingException("Current", $"{train.Length} I–V point(s) with a trap state; a current fit needs at least 4.");
        var xTrap = train.Select(k => phi[k]!).ToArray();
        int first = inputs.Count;
        var box = domain.Box.ToList();
        for (int j = 0; j < traps.States.Count; j++)
        {
            var column = xTrap.Select(p => p[first + j]).Concat(dcX.Select(p => p[first + j])).ToArray();
            double lo = column.Min(), hi = column.Max();
            if (!(hi > lo)) (lo, hi) = (lo - 0.5, hi + 0.5);
            box.Add(new(traps.States[j], (lo, hi)));
        }
        var forGate = settings.GateStates.Count > 0 ? GateWithStates(settings, traps, gate, gateIdx, phi, first, box, gs, gd, ig)
                                                    : GateWithoutStates(gate, gateIdx, phi, chosen, report);
        return new IvPoints
        {
            X = xTrap, Id = [.. train.Select(k => channel[k])], Ig = forGate.Ig, IgGs = forGate.IgGs, IgGd = forGate.IgGd, ForGate = forGate,
            Domain = Hull(xTrap) with { Box = box }, TemperatureC = t, Inputs = [.. inputs, .. traps.States], HasT = hasT,
            Ambient = [.. train.Select(k => ambient[k])], SelfHeated = selfHeating, Traps = traps, DcX = [.. dcX], DcId = [.. dcAt.Select(k => channel[k])],
            Origin = [.. train.Select(k => origin[k])], Branches = branches,
        };
    }

    /// <summary>An I–V point as the gate split reads it.</summary>
    internal static GateBranches.Point BranchPoint(string set, double vgs, double vds, double ig, double id, double ambient)
        => new(set, vgs, vds, double.IsNaN(ig) ? 0 : ig, id, ambient);

    /// <summary>The share of a gate current <paramref name="ig"/> the gate–drain branch carries, by the sign and one-branch rules.</summary>
    internal static double GateDrainBranch(double ig, double vds, GateSplit split) => split switch
    {
        GateSplit.GateSource => 0.0,
        GateSplit.GateDrain  => ig,
        _ => (ig >= 0) == (vds >= 0) ? 0.0 : ig,
    };

    /// <summary>
    /// The isothermal channel current of the named pulsed sets (MC-9 R-mc9-3): Id over (vgs, vds, T), each point at its
    /// chuck temperature, by <paramref name="method"/> and the current step's other settings — what the Rth search inverts.
    /// </summary>
    internal static Func<double[], (double F, double Dg, double Dd)> IsothermalId(
        CmcDocument doc, IReadOnlyDictionary<string, NormalisedData> data, IntrinsicResult intrinsic, IReadOnlyList<string> sets,
        CurrentConstituentSettings method, List<string> report, RunControl? rc)
    {
        var settings = Settings(doc) with { DataSets = sets, Id = method, Dispersion = null };
        var own = new List<string>();
        var iv = Gather(doc, data, intrinsic, settings, own, ThermalHeating.None, withTraps: false);
        if (!iv.HasT) throw new ModelingException(ThermalFit.StepName, "the isothermal Id needs pulsed I–V at two or more chuck temperatures.");
        double idMax = iv.Id.Max(Math.Abs);
        double[] w = [.. iv.Id.Select(y => Weight(y, settings.IdFloor * idMax))];
        var fit = FitPayloads("Id", method, [new("Id", iv.Id, w, Own(0, 1))], iv, settings, own, rc);
        var e = fit.Payloads[0].Error;
        report.Add($"isothermal Id: held-out error {G(100 * e.HeldOutRelative)} % of its range over {e.HeldOutCount} point(s).");
        return fit.Payloads[0].Eval;
    }

    /// <summary>The intrinsic power a bias dissipates, in its terminal form <c>ig·vgs + id·vds</c> ([P1] eq. 6.67) — what
    /// the core injects into its thermal node.</summary>
    internal static double Power(double vgs, double vds, double ig, double id) => ig * vgs + id * vds;

    /// <summary>A point's ambient temperature: its own, else its set's, else 25 °C.</summary>
    internal static double AmbientOf(CmcDataSet set, BiasPoint? point) =>
        point is { AmbientC: var a } && double.IsFinite(a) ? a : set.Conditions.AmbientC ?? 25.0;

    /// <summary>The power a pulsed set's quiescent bias dissipates, when its currents are stated; null otherwise.</summary>
    internal static double? QuiescentPower(CmcDataSet set) =>
        set.Kind is DataSetKind.PulsedIv or DataSetKind.PulsedSParams && set.Conditions.Quiescent is { Id: { } id } q
            ? id * q.Vds + (q.Ig ?? 0) * q.Vgs
            : null;

    /// <summary>
    /// One temperature and one quiescent point across the chosen sets, or a refusal naming the condition that differs.
    /// Returns the temperature, °C (25 when none is stated).
    /// </summary>
    internal static double OneCondition(IReadOnlyList<CmcDataSet> sets, IReadOnlyDictionary<string, NormalisedData> data, string step)
    {
        var temps = Temperatures(sets, data);
        if (temps.Count > 1)
        {
            var at = temps.Select(t => sets.First(s => SetTemperatures(s, data).Any(x => Math.Abs(x - t) <= TemperatureTolerance)).Name).ToList();
            throw new ModelingException(step,
                $"the data differs in AmbientC ({G(temps[0])} °C in {at[0]}, {G(temps[^1])} °C in {at[^1]}); one temperature per fit here.");
        }
        TrapCondition(sets, step);
        return temps.Count > 0 ? temps[0] : 25.0;
    }

    /// <summary>Two temperatures within this are one, °C.</summary>
    internal const double TemperatureTolerance = 0.01;

    /// <summary>The distinct ambient temperatures of the sets' points (each set's own, and any a point states), ascending.</summary>
    internal static IReadOnlyList<double> Temperatures(IEnumerable<CmcDataSet> sets, IReadOnlyDictionary<string, NormalisedData> data)
    {
        var distinct = new List<double>();
        foreach (double t in sets.SelectMany(s => SetTemperatures(s, data)).Order())
            if (distinct.Count == 0 || t - distinct[^1] > TemperatureTolerance) distinct.Add(t);
        return distinct;
    }

    private static IEnumerable<double> SetTemperatures(CmcDataSet s, IReadOnlyDictionary<string, NormalisedData> data)
    {
        if (s.Conditions.AmbientC is { } a) yield return a;
        if (data.TryGetValue(s.Name, out var d))
            foreach (var p in d.Points) if (!p.Excluded && double.IsFinite(p.AmbientC)) yield return p.AmbientC;
    }

    /// <summary>One trap state across the chosen sets — not pulsed and pulsed together, nor two quiescent points or
    /// pre-pulses — or a refusal naming the condition that differs (MC-10 handles the mixes).</summary>
    internal static void TrapCondition(IReadOnlyList<CmcDataSet> sets, string step)
    {
        var pulsed = sets.Where(s => s.Kind is DataSetKind.PulsedIv or DataSetKind.PulsedSParams).ToList();
        if (pulsed.Count > 0 && pulsed.Count < sets.Count)
            throw new ModelingException(step,
                $"the data differs in Quiescent ({sets.First(s => !pulsed.Contains(s)).Name} is not pulsed, {pulsed[0].Name} is); " +
                "one trap state per fit until traps are modelled.");
        for (int k = 1; k < pulsed.Count; k++)
        {
            var a = pulsed[0].Conditions; var b = pulsed[k].Conditions;
            bool same = (a.Quiescent, b.Quiescent) switch
            {
                (null, null) => true,
                ({ } qa, { } qb) => Math.Abs(qa.Vgs - qb.Vgs) <= 1e-3 && Math.Abs(qa.Vds - qb.Vds) <= 1e-3,
                _ => false,
            };
            if (!same)
                throw new ModelingException(step,
                    $"the data differs in Quiescent ({pulsed[0].Name} and {pulsed[k].Name}); one quiescent point per fit until traps are modelled.");
            if ((a.PrePulse is null) != (b.PrePulse is null)
                || a.PrePulse is { } pa && b.PrePulse is { } pb && (Math.Abs(pa.Vgs - pb.Vgs) > 1e-3 || Math.Abs(pa.Vds - pb.Vds) > 1e-3))
                throw new ModelingException(step,
                    $"the data differs in PrePulse ({pulsed[0].Name} and {pulsed[k].Name}); one trap state per fit until traps are modelled.");
        }
    }

    /// <summary>The convex hull of the points, as a training domain (R-mc7-3); refused when it encloses no area.</summary>
    internal static TrainingDomain Hull(IReadOnlyList<double[]> x)
    {
        var hull = DataHygiene.Coverage([new NormalisedData { Points = [.. x.Select((p, k) => new BiasPoint($"{k}", p[0], p[1], 0, 0))] }]);
        double area = 0;
        for (int k = 0; k < hull.Count; k++)
            area += hull[k].Vgs * hull[(k + 1) % hull.Count].Vds - hull[(k + 1) % hull.Count].Vgs * hull[k].Vds;
        double gSpan = x.Max(p => p[0]) - x.Min(p => p[0]), dSpan = x.Max(p => p[1]) - x.Min(p => p[1]);
        if (hull.Count < 3 || !(Math.Abs(area) > 1e-9 * gSpan * dSpan) || gSpan <= 0 || dSpan <= 0)
            throw new ModelingException("Current", "the points span no area in (vgs, vds); a fit needs both voltages to vary.");
        return new TrainingDomain(hull, []);
    }

    // ── The methods (R-mc7-2) ─────────────────────────────────────────────────

    /// <summary>One payload's targets: a name (Id, IgGs, IgGd), a target and a weight per point, its own branch, and the
    /// scale of an <see cref="OutputTransform.Asinh"/> output when the payload is fitted in <c>u = asinh(Y/scale)</c>.</summary>
    /// <remarks><see cref="Zero"/>: the payload is fitted as itself less itself with that input held (<see cref="ConstituentZero"/>),
    /// so the constituent is zero along that line by construction — an ANN only.</remarks>
    private sealed record Target(string Name, double[] Y, double[] W, double[] Own, double? Transform = null,
                                 ConstituentZero? Zero = null)
    {
        public double[] U => Transform is { } s ? [.. Y.Select(y => Math.Asinh(y / s))] : Y;

        public RuntimeEvaluator Output(RuntimeEvaluator u) => Transform is { } s ? new AsinhOutput(u, s) : u;
    }

    /// <summary>A fitted payload: its function of a point of the fit's inputs (value and gradient by vgs and vds, extrapolated
    /// as the runtime will), arrays, G_x, error.</summary>
    private sealed record Payload(string Name, Func<double[], (double F, double Dg, double Dd)> Eval,
                                  IReadOnlyList<KeyValuePair<string, DataCube>> Arrays, double? Gx, FitErrorRecord Error,
                                  string? Edges = null);

    private sealed record PayloadFit(Constituent Constituent, IReadOnlyList<Payload> Payloads);

    /// <summary>One constituent's payloads by its method. <paramref name="rf"/> are derivative targets an ANN trains on beside
    /// the values (MC-6's combined mode) — the RF Gm/Gds of a self-heating Id.</summary>
    private static PayloadFit FitPayloads(string constituent, CurrentConstituentSettings s, IReadOnlyList<Target> targets,
                                          IvPoints iv, CurrentFitSettings settings, List<string> report, RunControl? rc,
                                          AnnDerivativeData? rf = null, OnStateTargets? onState = null, double rfWeight = 1.0)
    {
        if (s.Method == CurrentMethod.Equation) return FitEquation(constituent, s, targets, iv, settings, report, rc, onState);

        var payloads = new List<Payload>();
        foreach (var t in targets)
        {
            rc?.ThrowIfCancellationRequested();
            payloads.Add(s.Method == CurrentMethod.ANN ? FitAnn(t, s, iv, settings, report, rc, rf, rfWeight) : FitTable(t, s, iv, settings, report, rc, rf, rfWeight));
        }
        string method = s.Method == CurrentMethod.ANN ? Constituent.AnnMethod : Constituent.TableMethod;
        Constituent c = targets.Count == 1
            ? s.Method == CurrentMethod.ANN ? Constituent.Ann(targets[0].Name, iv.Inputs, iv.Domain, s.Activation)
                                            : Constituent.Table(targets[0].Name, iv.Inputs, iv.Domain, s.Smoothing)
            : Constituent.Gate(method, targets[0].Name, targets[1].Name, iv.Inputs, iv.Domain) with
              {
                  Smoothing = s.Method == CurrentMethod.Table ? s.Smoothing : null,
                  Activation = s.Method == CurrentMethod.ANN ? s.Activation : null,
              };
        if (targets[0].Transform is { } scale) c = c with { Transform = new OutputTransform(OutputTransform.Asinh, scale) };
        if (ZeroOf(targets[0], s) is { } zero) c = c with { ZeroAt = zero };
        return new PayloadFit(c, payloads);
    }

    /// <summary>The trainer's settings. Parallel: its blocks are summed in a fixed order, so the weights are the serial ones.</summary>
    private static AnnTrainingSettings AnnSettings(IReadOnlyList<int> hidden, AnnActivation activation, int iterations,
                                                   CurrentFitSettings s, double heldOut) =>
        new() { Hidden = hidden, Activation = activation, MaxIterations = iterations, Restarts = s.Restarts, Seed = s.Seed,
                HeldOutFraction = heldOut, Parallel = true };

    /// <summary>The line a payload is zeroed along: its target's, for an ANN whose output is the current itself (a transformed
    /// output's difference is not linear in the network). Null otherwise.</summary>
    private static ConstituentZero? ZeroOf(Target t, CurrentConstituentSettings s)
        => t.Zero is { } z && s.Method == CurrentMethod.ANN && t.Transform is null ? z : null;

    private static Payload FitAnn(Target t, CurrentConstituentSettings s, IvPoints iv, CurrentFitSettings settings,
                                  List<string> report, RunControl? rc, AnnDerivativeData? rf = null, double rfWeight = 1.0)
    {
        var (held, trainX, trainU, trainW) = Training(t, iv, settings);
        rc?.BeginStage($"Training {t.Name}");
        var zero = ZeroOf(t, s);
        int zeroInput = zero is null ? -1 : iv.Inputs.ToList().IndexOf(zero.Input);
        var floor = t.Name == "Id" && t.Transform is null && settings.ConductanceFloor && !iv.Trapped ? FloorPoints(iv, t.Y) : null;
        var probe = floor ?? (t.Name == "Id" && t.Transform is null && !iv.Trapped ? FloorPoints(iv, t.Y) : null);
        var trained = AnnTrainer.Train(new AnnTrainingProblem(iv.Inputs.Count)
                                       {
                                           Values = new AnnValueData(trainX, trainU, trainW),
                                           Derivatives = t.Transform is null ? rf : null,
                                           DerivativeWeight = rfWeight,
                                           ZeroAt = zero is null ? null : new AnnZero(zeroInput, zero.Value),
                                           Bounds = floor,
                                           BoundWeight = FloorWeight,
                                       },
                                       AnnSettings(s.Hidden, s.Activation, s.MaxIterations, settings, 0.0) with { FinishSteps = s.FinishSteps }, rc);
        foreach (string w in trained.Warnings) report.Add($"{t.Name}: {w}");
        if (rf is not null && trained.Derivatives is { } e)
            report.Add($"{t.Name}: RF Gm/Gds at the frozen {(iv.SelfHeated && iv.Trapped ? "junction temperature and trap states" : iv.SelfHeated ? "junction temperature" : "trap states")}, RMS error {G(100 * e.TrainRelative)} % of their range.");
        if (zero is not null) report.Add($"{t.Name}: zero at {zero.Input} = {G(zero.Value)} V by construction (trained as f − f({zero.Input} = {G(zero.Value)})).");
        var f = t.Output(trained.Network);
        var own = OwnOver(t.Own, iv.Inputs.Count);
        double gx = Gx(f, iv.X, own, t.Name, iv.Inputs);
        var eval = Guided(f, iv.Domain, iv.Inputs, gx, own);
        if (zero is not null) eval = Zeroed(eval, zeroInput, zero.Value);
        if (floor is not null) report.Add(FloorLine(t.Name, floor, eval));
        else if (probe is not null && UnheldLine(t.Name, probe, eval) is { } unheld) report.Add(unheld);
        return new Payload(t.Name, eval, [.. trained.Arrays(t.Name)], gx, Error(eval, iv.X, t.Y, held), Edges(f, iv.X, own, gx));
    }

    /// <summary>The floor's weight beside the values' (1): a notch costs far more than any value error at this weight. At the
    /// trainer's default of 100 (the charge bounds') a switch family's DC error doubled.</summary>
    internal const double FloorWeight = 1.0;

    /// <summary>How many candidate points <see cref="FloorPoints"/> spreads over the hull's bounding box.</summary>
    internal const int FloorCandidates = 4096;

    /// <summary>The floor holds where the dissipated power <c>vds·Id</c> is at most this fraction of the data's largest: there
    /// self-heating cannot turn gm or gds negative, while at high power it can, and the measured current then does.</summary>
    internal const double FloorPower = 0.1;

    /// <summary>
    /// The points gm and gds are held at or above zero at (<see cref="CurrentFitSettings.ConductanceFloor"/>): a Halton
    /// sequence over the hull's bounding box — every point at its own gate and drain voltage, so a notch between two measured
    /// lines, however narrow, holds some of them — kept inside the hull where the nearest measured point dissipates under
    /// <see cref="FloorPower"/> of the data's largest power. At reverse drain voltage (vds &lt; 0) only gds is held: a rising
    /// gate drives a more negative current there, so gm is negative by nature, while the channel's current still rises with
    /// its drain voltage. A gds below zero just under vds = 0 — inside the data, where the forward-gate points reach — gives
    /// the circuit a second DC solution at Vds = 0, tens of milliamps off on a line measured at none. A uniform grid as coarse
    /// as the charge bounds' would miss a notch narrower than its step; one fine enough would outnumber the data. Null when no
    /// point qualifies.
    /// </summary>
    internal static AnnBoundData? FloorPoints(IvPoints iv, double[] id)
    {
        int d = iv.Inputs.Count;
        var poly = iv.Domain.Polygon;
        var lo = new double[d];
        var hi = new double[d];
        lo[0] = poly.Min(p => p.Vgs); hi[0] = poly.Max(p => p.Vgs);
        lo[1] = poly.Min(p => p.Vds); hi[1] = poly.Max(p => p.Vds);
        for (int i = 2; i < d; i++) (lo[i], hi[i]) = iv.Domain.Box.First(b => b.Key == iv.Inputs[i]).Value;
        if (!(hi[0] > lo[0]) || !(hi[1] > lo[1])) return null;

        var span = new double[d];
        for (int i = 0; i < d; i++) span[i] = hi[i] > lo[i] ? hi[i] - lo[i] : 1.0;
        double pMax = 0.0;
        for (int k = 0; k < iv.X.Length; k++) pMax = Math.Max(pMax, Math.Abs(iv.X[k][1] * id[k]));
        double pLimit = FloorPower * pMax;

        int[] primes = [2, 3, 5, 7, 11, 13];
        var x = new List<double[]>();
        var gmHeld = new List<bool>();
        for (int n = 1; n <= FloorCandidates; n++)
        {
            var p = new double[d];
            for (int i = 0; i < d; i++) p[i] = lo[i] + (hi[i] - lo[i]) * Halton(n, primes[i % primes.Length]);
            if (!ChargeFit.Inside(poly, (p[0], p[1]))) continue;
            int near = 0;
            double best = double.PositiveInfinity;
            for (int k = 0; k < iv.X.Length; k++)
            {
                double r = 0.0;
                for (int i = 0; i < d; i++) { double u = (iv.X[k][i] - p[i]) / span[i]; r += u * u; }
                if (r < best) { best = r; near = k; }
            }
            if (Math.Abs(iv.X[near][1] * id[near]) > pLimit) continue;
            x.Add(p);
            gmHeld.Add(p[1] >= 0);
        }
        return x.Count == 0 ? null
            : new AnnBoundData(x, [0, 1], [[1.0, 0.0], [0.0, 1.0]], [.. x.Select((_, k) => new[] { gmHeld[k] ? 0.0 : Unbounded, 0.0 })]);
    }

    /// <summary>A lower bound that never binds: gm's at reverse drain voltage.</summary>
    internal const double Unbounded = -1e30;

    /// <summary>The radical inverse of <paramref name="n"/> in base <paramref name="b"/>: the Halton sequence's coordinate.</summary>
    private static double Halton(int n, int b)
    {
        double f = 1.0, r = 0.0;
        for (; n > 0; n /= b) { f /= b; r += f * (n % b); }
        return r;
    }

    /// <summary>Where the floor was held, and any of those points the fitted current (as the runtime evaluates it) still has
    /// gm or gds below zero at, by more than a thousandth of the largest there.</summary>
    private static string FloorLine(string name, AnnBoundData floor, Func<double[], (double F, double Dg, double Dd)> eval)
    {
        string where = $"{floor.X.Count} point(s) of the hull under {G(100 * FloorPower)} % of the data's largest power (gds alone at reverse drain voltage)";
        var crossed = Crossed(floor, eval);
        return $"{name}: gm and gds held at or above 0 at {where}" +
               (crossed.Count == 0 ? "." : $"; {string.Join("; ", crossed.Select(c => c.Replace(" below at ", " still below at ", StringComparison.Ordinal)))}.");
    }

    /// <summary>With no floor: the same points' gm (at forward drain voltage) and gds where the trained current is below zero,
    /// as a warning — a training error of a fraction of a percent says nothing about a notch between the lines, and a negative
    /// gds just under vds = 0 is a second DC solution the circuit can find. Null when there is none.</summary>
    internal static string? UnheldLine(string name, AnnBoundData points, Func<double[], (double F, double Dg, double Dd)> eval)
    {
        var crossed = Crossed(points, eval);
        return crossed.Count == 0 ? null
            : $"{name}, trained without ConductanceFloor, at {points.X.Count} point(s) between the measured lines inside the data: " +
              $"{string.Join("; ", crossed)}. A negative conductance there can give the circuit a second DC solution, far from the " +
              "measurement, that this step's training error does not show: set ConductanceFloor, or fit again with another Seed and " +
              "compare the validation's DC lines.";
    }

    private static List<string> Crossed(AnnBoundData points, Func<double[], (double F, double Dg, double Dd)> eval)
    {
        var at = points.X.Select(p => eval(p)).ToArray();
        var crossed = new List<string>();
        // Each where it is held: gm not in reverse (its bound there is Unbounded).
        foreach (var (label, pick, column) in new (string, Func<(double F, double Dg, double Dd), double>, int)[]
                 { ("gm", r => r.Dg, 0), ("gds", r => r.Dd, 1) })
        {
            var idx = Enumerable.Range(0, at.Length).Where(k => points.Lower[k][column] > Unbounded).ToArray();
            if (idx.Length == 0) continue;
            var g = idx.Select(k => pick(at[k])).ToArray();
            double tol = 1e-3 * g.Max(Math.Abs);
            int below = g.Count(v => v < -tol);
            if (below == 0) continue;
            int worst = idx[Array.IndexOf(g, g.Min())];
            crossed.Add($"{label} below 0 at {below} of them, down to {G(pick(at[worst]))} S at vgs {G(points.X[worst][0])} V, vds {G(points.X[worst][1])} V");
        }
        return crossed;
    }

    /// <summary>The held-out split, and the training points' coordinates, targets (in the payload's own domain) and weights.
    /// Every method holds out the same points, so the errors compare.</summary>
    private static (bool[] Held, double[][] X, double[] U, double[] W) Training(Target t, IvPoints iv, CurrentFitSettings settings)
    {
        var held = Split(iv.X, t.Y, settings);
        var u = t.U;
        return (held, [.. iv.X.Where((_, k) => !held[k])], [.. u.Where((_, k) => !held[k])], [.. t.W.Where((_, k) => !held[k])]);
    }

    private static Payload FitTable(Target t, CurrentConstituentSettings s, IvPoints iv, CurrentFitSettings settings,
                                    List<string> report, RunControl? rc, AnnDerivativeData? rf = null, double rfWeight = 1.0)
    {
        if (t.Zero is { } z)
            report.Add($"{t.Name}: a table is not zeroed at {z.Input} = {G(z.Value)} V; with Exchange its image steps there by twice its value (the symmetry record). An ANN is zeroed by construction.");
        // Points already on a complete grid are the table (MC-30 D1): no re-grid, no Regrid setting consulted. A grid with
        // holes falls through to the re-grid, and says which sites broke it.
        if (DataGrid.Detect(iv.X) is { } grid)
        {
            if (grid.Complete) return FitTableOnGrid(t, s, iv, grid, settings, report);
            report.Add(grid.HolesSentence(t.Name, iv.Inputs));
        }

        var (held, trainX, trainU, trainW) = Training(t, iv, settings);

        // The function the grid is sampled from, in the payload's own domain: a network trained on the training points
        // (held-out ones never seen), or a radial-basis interpolant through the points. The grid covers the hull's
        // bounding box, so some sites lie outside the hull: there the network is continued LINEARLY (C¹, no G_x term).
        // The G_x term grows with the square of the distance — amps a few volts out — and a spline through it rings
        // back into the cells inside the hull (measured: 7.7 % held-out error, against 1.5 % for the network itself);
        // the runtime adds G_x outside the domain on its own.
        // With T an input (MC-9) the grid gains a temperature axis, and with traps (MC-10) an axis per trap state, spline in
        // each; the radial-basis interpolant is two-dimensional, so such a table re-grids through a network — trained, for a
        // self-heating or trapped Id, on the RF conductances too (MC-6's combined mode).
        int d = iv.Inputs.Count;
        Func<double[], double> source;
        if (s.Regrid == RegridSource.ANN)
        {
            rc?.BeginStage($"Training {t.Name} for its table");
            var trained = AnnTrainer.Train(new AnnTrainingProblem(d)
                                           {
                                               Values = new AnnValueData(trainX, trainU, trainW),
                                               Derivatives = t.Transform is null ? rf : null,
                                               DerivativeWeight = rfWeight,
                                           },
                                           AnnSettings(s.Hidden, s.Activation, s.MaxIterations, settings, 0.0) with { FinishSteps = s.FinishSteps }, rc);
            var linear = new GuidedExtrapolation(trained.Network, iv.Domain, iv.Inputs, 0.0, null);
            source = p =>
            {
                Span<double> g = stackalloc double[RuntimeEvaluator.MaxInputs];
                return linear.Evaluate(p, g[..p.Length]);
            };
        }
        else if (d > 2)
            throw new ModelingException(t.Name, "a table with T or a trap state as an input re-grids through an ANN; the RBF interpolant is two-dimensional.");
        else
        {
            rc?.BeginStage($"Building the RBF interpolant for {t.Name}");
            var rbf = Regrid.RbfWithinLimit([.. trainX.Select(p => (p[0], p[1]))], trainU, rc);
            source = p => rbf(p[0], p[1]);
        }

        rc?.BeginStage($"Re-gridding {t.Name}");
        var poly = iv.Domain.Polygon;
        var siteList = new List<double[]>
        {
            Regrid.Axis(poly.Min(p => p.Vgs), poly.Max(p => p.Vgs), s.GridStep),
            Regrid.Axis(poly.Min(p => p.Vds), poly.Max(p => p.Vds), s.GridStep),
        };
        foreach (string input in iv.Inputs.Skip(2))
        {
            var (lo, hi) = iv.Domain.Box.First(b => b.Key == input).Value;
            siteList.Add(Regrid.Axis(lo, hi, input == ComposedCoreProgram.T ? s.TemperatureStep : s.TrapStep));
        }
        IReadOnlyList<double[]> sites = siteList;
        double[] values = Grid(source, sites);
        var coefficients = TensorSplineFit.Fit(sites, values, s.Smoothing);
        var arrays = ComposedArrays.Table(t.Name, iv.Inputs, sites, values, coefficients).ToList();

        if (s.GridStep / 2 > settings.SmallestSwing)
            report.Add($"{t.Name}: table step {G(s.GridStep)} V: low-level IM below ~{G(s.GridStep / 2)} V swing unreliable.");
        var f = t.Output(new TableEvaluator(sites, coefficients));
        var own = OwnOver(t.Own, d);
        double gx = Gx(f, iv.X, own, t.Name, iv.Inputs);
        var eval = Guided(f, iv.Domain, iv.Inputs, gx, own);
        return new Payload(t.Name, eval, arrays, gx, Error(eval, iv.X, t.Y, held), Edges(f, iv.X, own, gx));
    }

    /// <summary>
    /// A table on the data's own grid (MC-30 D1): the samples themselves, splined, with whole grid lines along vgs held out so
    /// the training points stay a grid and the held-out error still measures what the table does between lines.
    /// </summary>
    private static Payload FitTableOnGrid(Target t, CurrentConstituentSettings s, IvPoints iv, DataGrid grid,
                                          CurrentFitSettings settings, List<string> report)
    {
        var held = grid.HeldOutLines(settings.HeldOutFraction, out var heldLine);
        // The first axis without its held-out lines, and each kept line's new index.
        var keep = Enumerable.Range(0, heldLine.Length).Where(i => !heldLine[i]).ToArray();
        var remap = new int[heldLine.Length];
        for (int k = 0; k < keep.Length; k++) remap[keep[k]] = k;
        var sites = grid.Sites.ToArray();
        sites[0] = [.. keep.Select(i => grid.Sites[0][i])];

        var u = t.U;
        var values = new double[sites.Aggregate(1, (a, x) => a * x.Length)];
        for (int k = 0; k < iv.X.Length; k++)
        {
            if (held[k]) continue;
            int f = remap[grid.Index[k][0]];
            for (int a = 1; a < sites.Length; a++) f = f * sites[a].Length + grid.Index[k][a];
            values[f] = u[k];
        }
        var coefficients = TensorSplineFit.Fit(sites, values, s.Smoothing);
        var arrays = ComposedArrays.Table(t.Name, iv.Inputs, sites, values, coefficients).ToList();

        int heldCount = heldLine.Count(h => h);
        report.Add($"{t.Name}: Table on the data's own {grid.Shape} grid" +
                   (heldCount > 0 ? $", {heldCount} {iv.Inputs[0]} line(s) held out." : "."));
        double step = Enumerable.Range(0, Math.Min(2, sites.Length))
                                .Max(a => sites[a].Zip(sites[a].Skip(1), (p, q) => q - p).Max());
        if (step / 2 > settings.SmallestSwing)
            report.Add($"{t.Name}: table step {G(step)} V: low-level IM below ~{G(step / 2)} V swing unreliable.");

        var f2 = t.Output(new TableEvaluator(sites, coefficients));
        var own = OwnOver(t.Own, iv.Inputs.Count);
        double gx = Gx(f2, iv.X, own, t.Name, iv.Inputs);
        var eval = Guided(f2, iv.Domain, iv.Inputs, gx, own);
        return new Payload(t.Name, eval, arrays, gx, Error(eval, iv.X, t.Y, held), Edges(f2, iv.X, own, gx));
    }

    /// <summary><paramref name="f"/> at every site of the grid, row-major, the last axis fastest.</summary>
    private static double[] Grid(Func<double[], double> f, IReadOnlyList<double[]> sites)
    {
        int total = sites.Aggregate(1, (a, x) => a * x.Length);
        var values = new double[total];
        var p = new double[sites.Count];
        for (int flat = 0; flat < total; flat++)
        {
            int rest = flat;
            for (int k = sites.Count - 1; k >= 0; k--)
            {
                p[k] = sites[k][rest % sites[k].Length];
                rest /= sites[k].Length;
            }
            values[flat] = f(p);
        }
        return values;
    }

    private static PayloadFit FitEquation(string constituent, CurrentConstituentSettings s, IReadOnlyList<Target> targets,
                                          IvPoints iv, CurrentFitSettings settings, List<string> report, RunControl? rc,
                                          OnStateTargets? onState = null)
    {
        bool gate = targets.Count == 2;
        // A drain–source symmetric device has one gate junction at each end, the same junction: one diode, fitted to the
        // total gate current (how it divides between the ends is not measured), with a reverse leakage of its own.
        bool shared = gate && settings.Symmetry == DrainSourceSymmetry.Exchange && s.Template == CurrentTemplates.Diode;
        string[] expressions;
        IReadOnlyList<TemplateParameter> parameters;
        if (s.Template is { } name)
        {
            var tpl = CurrentTemplates.Find(name);
            if (tpl is null || tpl.IsGate != gate)
                throw new ModelingException(constituent,
                    $"'{name}' is not a template here; the templates are {string.Join(", ", CurrentTemplates.Names(gate))}.");
            expressions = gate ? [tpl.IgGs!, tpl.IgGd!] : [tpl.Id!];
            parameters = tpl.Parameters(new TemplateData([.. iv.X.Select(p => p[0])], [.. iv.X.Select(p => p[1])],
                                                         gate ? iv.Ig : iv.Id, iv.TemperatureC));
            var coefficients = s.TemperatureCoefficients ?? (iv.HasT && tpl.Scale is { } scale ? [scale] : []);
            if (coefficients.Count > 0)
            {
                (expressions, parameters) = WithTemperatureCoefficients(constituent, expressions, parameters, coefficients, iv);
                if (s.TemperatureCoefficients is null)
                    report.Add($"{constituent}: {tpl.Scale} is linear in T, the {name} template's default for data at more than one temperature.");
            }
            if (!gate && iv.Traps is { } traps)
                (expressions, parameters) = WithTrapTerms(name, expressions[0], parameters, traps);
            if (shared) (expressions, parameters) = SharedDiode(expressions, parameters);
            else if (gate)    // the two branches share one list, so each branch's own parameters are named for it
            {
                expressions = [Rename(expressions[0], "Gs", parameters), Rename(expressions[1], "Gd", parameters)];
                parameters = [.. parameters.Where(p => !p.Lock).SelectMany(p => new[] { p with { Name = p.Name + "Gs" }, p with { Name = p.Name + "Gd" } }),
                              .. parameters.Where(p => p.Lock)];
            }
        }
        else
        {
            expressions = gate
                ? [s.IgGs ?? throw new ModelingException(constituent, "an Ig equation names a template or both IgGs and IgGd."),
                   s.IgGd ?? throw new ModelingException(constituent, "an Ig equation names a template or both IgGs and IgGd.")]
                : [s.Expression ?? throw new ModelingException(constituent, "an Id equation names a template or an Expression.")];
            parameters = [];
            if (s.TemperatureCoefficients is { Count: > 0 })
                throw new ModelingException(constituent, "temperature coefficients apply to a template; write T into your own expression.");
        }
        parameters = Overrides(constituent, parameters, s.Parameters);

        var held = Split(iv.X, targets[0].Y, settings);
        double[]? total = null, totalW = null;
        if (shared)
        {
            total = iv.Ig;
            totalW = SharedWeights(total, settings);
        }
        var terms = shared
            ? [new EquationTerm($"({expressions[0]})+({expressions[1]})", [.. iv.X.Where((_, k) => !held[k])],
                                [.. total!.Where((_, k) => !held[k])], [.. totalW!.Where((_, k) => !held[k])])]
            : targets.Select((t, i) => new EquationTerm(expressions[i],
                [.. iv.X.Where((_, k) => !held[k])], [.. t.Y.Where((_, k) => !held[k])], [.. t.W.Where((_, k) => !held[k])])).ToList();
        if (onState is not null && targets.Count == 1)
        {
            // One DC point per bias: the term's cost is its own weighted mean, so its share is its biases over the DC points.
            int trained = held.Count(h => !h);
            terms.Add(new EquationTerm(expressions[0], [.. onState.X], [.. onState.Gds],
                                       [.. Enumerable.Repeat(1.0, onState.X.Count)], Derivative: 1,
                                       Share: (double)onState.X.Count / Math.Max(trained, 1)));
        }
        rc?.BeginStage($"Fitting {constituent}", 0, "evaluation(s)");
        var fit = shared
            ? FitShared(terms, parameters, iv.X, total!, s.Algorithm, settings.Seed, constituent, rc, iv.Inputs)
            : EquationFit.Fit(terms, parameters, s.Algorithm, settings.Seed, constituent, rc, iv.Inputs);

        // Shared, each branch is judged by the total it is half of: the split targets are an assumption the fit does not make.
        FitErrorRecord? totalError = shared
            ? Error(EquationFit.Function($"({expressions[0]})+({expressions[1]})", fit.Values, constituent, iv.Inputs), iv.X, total!, held)
            : null;
        var payloads = targets.Select((t, i) =>
        {
            var f = EquationFit.Function(expressions[i], fit.Values, constituent, iv.Inputs);
            return new Payload(t.Name, f, [], null, totalError ?? Error(f, iv.X, t.Y, held));
        }).ToList();
        if (shared)
            report.Add($"{constituent}: one diode at both ends of the gate (drain–source exchange), fitted to the total gate current weighted against {G(100 * Math.Max(settings.IgFloor, SharedIgFloor))} % of the largest; " +
                       $"Is {G(fit.Values.First(v => v.Key == "Is").Value)} A, N {G(fit.Values.First(v => v.Key == "N").Value)}, reverse breakdown {G(fit.Values.First(v => v.Key == BreakdownCurrent).Value)} A·exp(−v/{G(fit.Values.First(v => v.Key == BreakdownVoltage).Value)} V) per junction.");
        var pairs = fit.Values.Select(kv => (kv.Key, kv.Value)).ToArray();
        var c = gate ? Constituent.GateEquations(expressions[0], expressions[1], iv.Inputs, pairs)
                     : Constituent.Equation(expressions[0], iv.Inputs, pairs);
        return new PayloadFit(c, payloads);
    }

    /// <summary>
    /// The reverse current of each gate junction when one diode serves both ends (exchange symmetry):
    /// <c>−Ibv·(exp(−v/Vbv) − 1)</c>, the onset of breakdown. A switch's gate data rises by decades over the last volts of
    /// reverse bias it reaches. Under drive, the RF peaks carry the junction further; the rectified current through the
    /// gate-bias resistor pulls the gate toward pinch-off, and an off switch leaks. Without the term a diode can follow the
    /// reverse current only by flattening (N at its bound) until it no longer conducts forward at all, and the model's
    /// isolation holds at drive levels where the device's collapses.
    /// </summary>
    internal const string BreakdownCurrent = "Ibv", BreakdownVoltage = "Vbv";

    /// <summary>The Diode template's two branches made one diode with a reverse breakdown of its own (<see cref="BreakdownCurrent"/>),
    /// N bounded by <see cref="SharedNMax"/>: the gate of a drain–source symmetric device, fitted to the total gate current.</summary>
    internal static (string[] Expressions, IReadOnlyList<TemplateParameter> Parameters) SharedDiode(
        string[] expressions, IReadOnlyList<TemplateParameter> parameters) =>
        ([$"{expressions[0]}-{BreakdownCurrent}*(exp(-vgs/{BreakdownVoltage})-1)", $"{expressions[1]}-{BreakdownCurrent}*(exp(-(vgs-vds)/{BreakdownVoltage})-1)"],
         [.. parameters.Select(p => p.Name == "N" ? p with { Max = Math.Min(p.Max, SharedNMax) } : p),
          new(BreakdownCurrent, 1e-12, 1e-18, 1e-3), new(BreakdownVoltage, 1.0, 0.1, 20)]);

    /// <summary>
    /// The shared diode fitted from the template's start and again from <see cref="ForwardStart"/> and
    /// <see cref="ReverseStart"/> by <see cref="RestartAlgorithm"/>, the lower cost kept. From a fixed start the search can
    /// stop where the diode never conducts: the pinch-off leakage costs nearly as little there as the forward points do in
    /// the right basin, and which one a run ends in depends on the start and the seed.
    /// </summary>
    internal static EquationFitResult FitShared(IReadOnlyList<EquationTerm> terms, IReadOnlyList<TemplateParameter> parameters,
                                                double[][] x, double[] ig, string algorithm, ulong seed, string constituent,
                                                RunControl? rc, IReadOnlyList<string> inputs)
    {
        var fit = EquationFit.Fit(terms, parameters, algorithm, seed, constituent, rc, inputs);
        double vt = parameters.FirstOrDefault(p => p.Name == "Vt")?.Start ?? 0.025692579120652998;
        var start = ForwardStart(x, ig, vt);
        var reverse = ReverseStart(x, ig);
        if (start is null && reverse is null) return fit;
        double? At(string name) => name switch
        {
            "Is" => start?.Is, "N" => start?.N, BreakdownCurrent => reverse?.Ib, BreakdownVoltage => reverse?.Vb, _ => null,
        };
        var restarted = parameters.Select(p => !p.Lock && At(p.Name) is { } v ? p with { Start = Math.Clamp(v, p.Min, p.Max) } : p).ToList();
        var again = EquationFit.Fit(terms, restarted, RestartAlgorithm, seed, constituent, rc, inputs);
        return again.Cost < fit.Cost ? again : fit;
    }

    /// <summary>A shared diode's start read off the points within a decade of the largest forward gate current: ln(Ig)
    /// against the more forward junction voltage, N from the slope (1 to <see cref="ForwardStartNMax"/>, 2 when the points do
    /// not give one), Is per junction through their centroid. Null when no point conducts forward.</summary>
    internal static (double Is, double N)? ForwardStart(double[][] x, double[] ig, double vt)
    {
        double top = ig.Where(double.IsFinite).DefaultIfEmpty(0).Max();
        if (top <= 0) return null;
        var pts = ig.Select((i, k) => (V: Math.Max(x[k][0], x[k][0] - x[k][1]), I: i)).Where(p => p.I >= 0.1 * top && p.V > 0).ToList();
        if (pts.Count == 0) return null;
        double mx = pts.Average(p => p.V), my = pts.Average(p => Math.Log(p.I));
        double sxx = pts.Sum(p => (p.V - mx) * (p.V - mx)), sxy = pts.Sum(p => (p.V - mx) * (Math.Log(p.I) - my));
        double n = pts.Count >= 3 && sxx > 0 && sxy > 0 ? Math.Clamp(sxx / (sxy * vt), 1, ForwardStartNMax) : 2;
        return (0.5 * Math.Exp(my - mx / (n * vt)), n);
    }

    /// <summary>The search from the data-derived start: a local one. On one switch's gate CMA-ES stopped where the diode does
    /// not conduct from every start, the data's included, while Levenberg–Marquardt reached the conducting diode from all of
    /// them at a fifth less cost.</summary>
    internal const string RestartAlgorithm = "lm";

    /// <summary>The breakdown's start read off the most reverse-biased points, those within a decade of the largest reverse
    /// gate current: ln|Ig| against the more reverse junction voltage gives Vbv, and Ibv passes through their centroid. Null
    /// when fewer than three points reverse-conduct or their current does not rise with the reverse voltage.</summary>
    internal static (double Ib, double Vb)? ReverseStart(double[][] x, double[] ig)
    {
        double bottom = ig.Where(double.IsFinite).DefaultIfEmpty(0).Min();
        if (bottom >= 0) return null;
        var pts = ig.Select((i, k) => (V: -Math.Min(x[k][0], x[k][0] - x[k][1]), I: -i))
                    .Where(p => p.I >= -0.1 * bottom && p.V > 0).ToList();
        if (pts.Count < 3) return null;
        double mx = pts.Average(p => p.V), my = pts.Average(p => Math.Log(p.I));
        double sxx = pts.Sum(p => (p.V - mx) * (p.V - mx)), sxy = pts.Sum(p => (p.V - mx) * (Math.Log(p.I) - my));
        if (sxx <= 0 || sxy <= 0) return null;
        double vb = Math.Clamp(sxx / sxy, 0.1, 20);
        return (Math.Exp(my - mx / vb), vb);
    }

    /// <summary>The forward start's largest N: kept off <see cref="SharedNMax"/>, since a search started at a bound stopped
    /// where the diode does not conduct as often as the template's own start did.</summary>
    internal const double ForwardStartNMax = 3;

    /// <summary>The shared diode's weights: 1/max(|Ig|, floor)², the floor at least <see cref="SharedIgFloor"/> of the largest.</summary>
    internal static double[] SharedWeights(double[] ig, CurrentFitSettings settings)
    {
        double floor = Math.Max(settings.IgFloor, SharedIgFloor) * Math.Max(ig.Max(Math.Abs), 1e-300);
        return [.. ig.Select(v => Weight(v, floor))];
    }

    /// <summary>The least floor the shared diode's gate currents are weighted against, as a fraction of the largest. Below
    /// it a switch's gate current is pinch-off leakage of either sign, a thousand points or more against a dozen forward
    /// ones: weighted relatively, they decide the fit, and the diode found differs from one seed to the next.</summary>
    internal const double SharedIgFloor = 0.05;

    /// <summary>The shared diode's largest ideality factor. Above it the search finds a second basin, N at its bound and a
    /// diode that never conducts, whose cost the pinch-off leakage makes nearly equal to the right one's.</summary>
    internal const double SharedNMax = 4;


    /// <summary>The name of the reference temperature of a template's temperature coefficients.</summary>
    internal const string Tnom = "Tnom";

    /// <summary>
    /// A template's named parameters made linear in temperature (R-mc9-1): each <c>p</c> becomes
    /// <c>(p + p_T·(T − Tnom))</c>, <c>p_T</c> a free parameter starting at 0 and bounded by the parameter's own range
    /// over the data's temperature span, <c>Tnom</c> the data's lowest temperature, locked.
    /// </summary>
    private static (string[] Expressions, IReadOnlyList<TemplateParameter> Parameters) WithTemperatureCoefficients(
        string constituent, string[] expressions, IReadOnlyList<TemplateParameter> parameters, IReadOnlyList<string> names, IvPoints iv)
    {
        if (!iv.HasT)
            throw new ModelingException(constituent, "the data is at one temperature, so there is no temperature coefficient to fit.");
        var (lo, hi) = iv.Domain.Box.First(b => b.Key == ComposedCoreProgram.T).Value;
        double span = Math.Max(hi - lo, 1.0);
        var list = parameters.ToList();
        foreach (string name in names)
        {
            var p = list.FirstOrDefault(x => x.Name == name)
                    ?? throw new ModelingException(constituent, $"'{name}' is not a parameter of the template; its parameters are {string.Join(", ", parameters.Select(x => x.Name))}.");
            double reach = (p.Max - p.Min) / span;
            if (!(reach > 0) || !double.IsFinite(reach)) reach = Math.Max(Math.Abs(p.Start), 1e-12) / span;
            list.Add(new TemplateParameter(name + "_T", 0.0, -reach, reach));
            expressions = [.. expressions.Select(e => System.Text.RegularExpressions.Regex.Replace(
                e, $@"\b{name}\b", $"({name}+{name}_T*(T-{Tnom}))"))];
        }
        list.Add(new TemplateParameter(Tnom, iv.TemperatureC, iv.TemperatureC, iv.TemperatureC, Lock: true));
        return (expressions, list);
    }

    /// <summary>
    /// A drain-current template with the trap terms of R-mc10-5, each zero at DC by construction (<c>phi = v</c>) and each
    /// saturating, as [G19] eqs. 8, A.1, A.8 and [L26] eq. 33 find them: a threshold shift per enabled state, in the
    /// direction its capture moves it — <c>vgs → vgs − a1·tanh((vgs − phi1)/c1) − a2·tanh((phi2 − vds)/c2)</c> for
    /// gate-lag and drain-lag ([P21]'s back-gate view), and likewise <c>a3</c>, <c>a4</c> for a <c>Custom</c> model's
    /// further states — and, on the first drain-like state, a knee term on the template's knee parameter,
    /// <c>α → α·(1 + ak·tanh((phi2 − vds)/ck))</c>. The amplitudes start at zero — the trap-free fit — and the widths at 5 V.
    /// </summary>
    private static (string[] Expressions, IReadOnlyList<TemplateParameter> Parameters) WithTrapTerms(
        string template, string expression, IReadOnlyList<TemplateParameter> parameters, TrapMapping traps)
    {
        var list = parameters.ToList();
        string shift = "vgs";
        string? drainLike = null;
        for (int k = 0; k < traps.States.Count; k++)
        {
            string state = traps.States[k];
            string n = state.StartsWith("phi", StringComparison.Ordinal) ? state[3..] : (k + 1).ToString(CultureInfo.InvariantCulture);
            bool gateLike = traps.Dynamics.CaptureSign(k) < 0;
            shift += gateLike ? $"-a{n}*tanh((vgs-{state})/c{n})" : $"-a{n}*tanh(({state}-vds)/c{n})";
            list.Add(new($"a{n}", 0, -2, 2));
            list.Add(new($"c{n}", 5, 0.05, 50));
            if (!gateLike) drainLike ??= state;
        }
        expression = System.Text.RegularExpressions.Regex.Replace(expression, @"\bvgs\b", $"({shift})");
        string knee = template == CurrentTemplates.CurticeCubic ? "Gamma" : "Alpha";
        if (drainLike is not null && list.Any(p => p.Name == knee))
        {
            expression = System.Text.RegularExpressions.Regex.Replace(expression, $@"\b{knee}\b", $"({knee}*(1+ak*tanh(({drainLike}-vds)/ck)))");
            list.Add(new("ak", 0, -0.9, 0.9));
            list.Add(new("ck", 5, 0.05, 50));
        }
        return ([expression], list);
    }

    /// <summary>A template's free parameters renamed with a branch suffix in its expression.</summary>
    private static string Rename(string expression, string suffix, IReadOnlyList<TemplateParameter> parameters)
    {
        foreach (var p in parameters.Where(p => !p.Lock))
            expression = System.Text.RegularExpressions.Regex.Replace(expression, $@"\b{p.Name}\b", p.Name + suffix);
        return expression;
    }

    /// <summary>The document's per-parameter settings over the template's: a start, bounds, a lock. A parameter the template
    /// does not have is the user's own and must state all three numbers.</summary>
    internal static IReadOnlyList<TemplateParameter> Overrides(string constituent, IReadOnlyList<TemplateParameter> template,
                                                              IReadOnlyDictionary<string, EquationParameterSettings> overrides)
    {
        var list = template.ToList();
        foreach (var (name, o) in overrides)
        {
            int i = list.FindIndex(p => p.Name == name);
            if (i < 0)
            {
                if (o.Value is not { } v || (!o.Lock && (o.Min is null || o.Max is null)))
                    throw new ModelingException(constituent, $"parameter {name} needs a Value, and a Min and Max unless locked.");
                list.Add(new TemplateParameter(name, v, o.Min ?? v, o.Max ?? v, o.Lock));
                continue;
            }
            var p = list[i];
            list[i] = new TemplateParameter(name, o.Value ?? p.Start, o.Min ?? p.Min, o.Max ?? p.Max, o.Lock || p.Lock);
        }
        foreach (var p in list)
            if (!p.Lock && !(p.Min < p.Max && p.Start >= p.Min && p.Start <= p.Max))
                throw new ModelingException(constituent, $"parameter {p.Name} starts at {G(p.Start)}, outside [{G(p.Min)}, {G(p.Max)}].");
        return list;
    }

    /// <summary>The held-out points of a table or equation fit, by <see cref="HeldOutSplit"/> — spread over the domain.</summary>
    private static bool[] Split(double[][] x, double[] y, CurrentFitSettings s)
    {
        int d = x[0].Length;
        var lo = new double[d]; var hi = new double[d];
        for (int i = 0; i < d; i++) { lo[i] = x.Min(p => p[i]); hi[i] = x.Max(p => p[i]); }
        double[][] hat = [.. x.Select(p => Enumerable.Range(0, d).Select(i => Norm(p[i], lo[i], hi[i])).ToArray())];
        return HeldOutSplit.Select(hat, [.. y.Select(v => new[] { v })], s.HeldOutFraction, SplitMix64.Mix(s.Seed));
    }

    /// <summary>
    /// Review 7: the fitted Id's gm at the top of each drain-voltage line of the data (each line's highest-vgs point, a
    /// line being the points within 2 % of the vds range of each other, at one temperature). A measured gm that only falls
    /// toward zero there can come out of the fit just below it, and beyond the data a negative gm carried on reverses the
    /// drain current — a second DC operating point a solve can settle on. Said, with what the model does about it.
    /// </summary>
    internal static void NegativeEdgeGm(IReadOnlyList<double[]> x, Func<double[], (double F, double Dg, double Dd)> id,
                                        ExtrapolationMode mode, List<string> report)
    {
        if (x.Count == 0) return;
        double lo = x.Min(p => p[1]), hi = x.Max(p => p[1]), bin = 0.02 * Math.Max(hi - lo, 1e-3);
        var tops = x.GroupBy(p => (Math.Round((p[1] - lo) / bin), p.Length > 2 ? Math.Round(p[2], 1) : 0.0))
                    .Select(g => g.MaxBy(p => p[0])!).ToList();
        var negative = tops.Select(p => (P: p, Gm: id(p).Dg)).Where(t => t.Gm < 0).ToList();
        if (negative.Count == 0) return;
        var worst = negative.MinBy(t => t.Gm);
        string at = $"vgs {G(worst.P[0])} V, vds {G(worst.P[1])} V";
        report.Add($"Id's gm is negative at the top of {negative.Count} of the data's {tops.Count} drain-voltage lines, down to " +
                   $"{G(worst.Gm)} S at {at}. " +
                   (mode == ExtrapolationMode.Tangent
                       ? "Beyond the data the model continues it flat (Tangent)."
                       : "Beyond the data the model continues it falling, and the drain current can reverse there, giving a DC " +
                         "solve a second operating point; Extrapolation Tangent continues it flat."));
    }

    private static double Norm(double v, double lo, double hi) => hi > lo ? 2 * (v - lo) / (hi - lo) - 1 : 0;

    private static FitErrorRecord Error(Func<double[], (double F, double Dg, double Dd)> f, double[][] x, double[] y, bool[] held)
    {
        var train = new List<double>(); var hold = new List<double>();
        for (int k = 0; k < x.Length; k++) (held[k] ? hold : train).Add(f(x[k]).F - y[k]);
        static double Rms(List<double> r) => r.Count == 0 ? 0 : Math.Sqrt(r.Sum(e => e * e) / r.Count);
        double range = y.Max() - y.Min();
        double scale = range > 0 ? range : 1;
        return new FitErrorRecord(train.Count, Rms(train), Rms(train) / scale, hold.Count, Rms(hold), Rms(hold) / scale);
    }

    /// <summary>
    /// MC-2's default G_x: ten times the largest own-branch conductance over the training points, never zero. A point
    /// where that conductance is not finite (issue 67: a re-gridded, transformed gate current overflowed at forward gate)
    /// is refused here, naming the branch and the point: <c>Math.Max</c> would carry it into G_x, and the record holding it
    /// could then not be saved, since JSON has no infinity.
    /// </summary>
    internal static double Gx(RuntimeEvaluator f, IEnumerable<double[]> x, double[] own, string branch, IReadOnlyList<string> inputs)
    {
        Span<double> g = stackalloc double[RuntimeEvaluator.MaxInputs];
        double largest = 0;
        foreach (var p in x)
        {
            f.Evaluate(p, g[..p.Length]);
            double conductance = Math.Abs(g[0] * own[0] + g[1] * own[1]);
            if (!double.IsFinite(conductance))
                throw new ModelingException(branch,
                    $"the fitted current's conductance is {(double.IsNaN(conductance) ? "not a number" : "infinite")} at the training point "
                    + string.Join(", ", p.Select((v, i) => $"{(i < inputs.Count ? inputs[i] : $"x{i}")} = {G(v)}"))
                    + ", so no G_x can be set from it. The fit overflows there; it cannot be saved as it stands.");
            largest = Math.Max(largest, conductance);
        }
        return GuidedExtrapolation.DefaultGx(Math.Max(largest, 1e-12));
    }

    /// <summary>
    /// The local law's added conductance at the data's lowest and highest <c>vgs</c> (R-mc29-4): the largest over the
    /// points on each edge, as <c>2e-09 S at −6 V, 4.9 S at 1 V</c>.
    /// </summary>
    private static string Edges(RuntimeEvaluator f, IReadOnlyList<double[]> x, double[] own, double gx)
    {
        double lo = x.Min(p => p[0]), hi = x.Max(p => p[0]), tol = 1e-9 * Math.Max(hi - lo, 1);
        double At(double vgs)
        {
            Span<double> g = stackalloc double[RuntimeEvaluator.MaxInputs];
            double worst = 0;
            foreach (var p in x)
            {
                if (Math.Abs(p[0] - vgs) > tol) continue;
                f.Evaluate(p, g[..p.Length]);
                double gOwn = 0;
                for (int k = 0; k < p.Length; k++) gOwn += g[k] * own[k];
                worst = Math.Max(worst, GuidedExtrapolation.LocalConductance(gOwn, gx));
            }
            return worst;
        }
        static string V(double v) => G(v).Replace("-", "−", StringComparison.Ordinal);
        return $"{G(At(lo))} S at {V(lo)} V, {G(At(hi))} S at {V(hi)} V";
    }

    /// <summary>A continued payload less itself with input <paramref name="k"/> held at <paramref name="at"/> — ZeroAt, in the
    /// order the core applies it (after the continuation).</summary>
    private static Func<double[], (double F, double Dg, double Dd)> Zeroed(Func<double[], (double F, double Dg, double Dd)> eval,
                                                                          int k, double at)
        => p =>
        {
            var a = eval(p);
            var q = (double[])p.Clone();
            q[k] = at;
            var b = eval(q);
            return (a.F - b.F, k == 0 ? a.Dg : a.Dg - b.Dg, k == 1 ? a.Dd : a.Dd - b.Dd);
        };

    private static Func<double[], (double F, double Dg, double Dd)> Guided(RuntimeEvaluator f, TrainingDomain domain,
                                                                           IReadOnlyList<string> inputs, double gx, double[] own)
    {
        var guided = new GuidedExtrapolation(f, domain, inputs, gx, own, ExtrapolationMode.Local);
        return p =>
        {
            Span<double> g = stackalloc double[RuntimeEvaluator.MaxInputs];
            double v = guided.Evaluate(p, g[..p.Length]);
            return (v, g[0], g[1]);
        };
    }

    // ── The report (R-mc7-3, R-mc7-5) ─────────────────────────────────────────

    /// <summary>The fitted Id's Gm and Gds against the data's DC derivatives at every point — each temperature's points on
    /// their own. Not with self-heating: a self-heated DC derivative includes the heating that the isothermal Gds does not.</summary>
    /// <summary>
    /// MC-FAM R-mcfam-5: over several sizes the currents arrive divided by each point's periphery ratio, so one base core
    /// trains on all of them; this says how each size's points sit against it — its RMS error and its mean, against the fit's
    /// own RMS — and names any size beyond the fit's residual: a size whose currents do not scale with N·W as the others do.
    /// </summary>
    private static void SizeAgreement(CmcDocument doc, IntrinsicResult intrinsic, IvPoints iv,
                                      Func<double[], (double F, double Dg, double Dd)> f, List<string> report)
    {
        if (iv.Origin.Length != iv.X.Length || iv.X.Length == 0) return;
        var b = DeviceSizes.Base(doc);
        var sizesBySet = new Dictionary<string, DeviceSize[]>(StringComparer.Ordinal);
        var bySize = new Dictionary<string, (DeviceSize Size, List<double> R)>(StringComparer.Ordinal);
        var scaleOf = new Dictionary<string, (DeviceSize Size, double Fy, double Ff)>(StringComparer.Ordinal);
        double sq = 0;
        for (int k = 0; k < iv.X.Length; k++)
        {
            var (set, point) = iv.Origin[k];
            if (!sizesBySet.TryGetValue(set, out var sizes))
            {
                var ds = intrinsic.Sets[set];
                sizesBySet[set] = sizes = DeviceSizes.SizesOf(ds, ds["Vgsi"].RealValues.Length, b);
            }
            double fk = f(iv.X[k]).F, r = fk - iv.Id[k];
            sq += r * r;
            var z = sizes[point];
            if (!bySize.TryGetValue(z.Key, out var e)) bySize[z.Key] = e = (z, []);
            e.R.Add(r);
            var (_, fy, ff) = scaleOf.TryGetValue(z.Key, out var acc) ? acc : (z, 0.0, 0.0);
            scaleOf[z.Key] = (z, fy + fk * iv.Id[k], ff + fk * fk);
        }
        if (bySize.Count < 2) return;
        double rms = Math.Sqrt(sq / iv.X.Length);
        var parts = new List<string>();
        var beyond = new List<string>();
        foreach (var (_, (z, r)) in bySize.OrderBy(kv => kv.Value.Size.Periphery))
        {
            double own = Math.Sqrt(r.Sum(x => x * x) / r.Count), mean = r.Average();
            parts.Add($"{z} {G(own)} A (mean {G(mean)} A, {r.Count} point(s))");
            if (own > 2 * rms || Math.Abs(mean) > rms) beyond.Add(z.ToString());
        }
        report.Add($"Id across sizes, at the base periphery (each size's currents divided by its ratio): fit RMS {G(rms)} A; " +
                   string.Join("; ", parts) + ".");
        report.Add(beyond.Count == 0
            ? "Every size agrees within the fit's residual."
            : $"{string.Join(", ", beyond)} disagree{(beyond.Count == 1 ? "s" : "")} beyond the fit's residual: " +
              "its currents do not scale with N·W as the others' do.");
        if (b is not null && WidthOffsetHint(b, [.. scaleOf.Values.Where(v => v.Ff > 0).Select(v => (v.Size, v.Fy / v.Ff))]) is { } hint)
            report.Add(hint);
    }

    /// <summary>
    /// The width offset ΔW the sizes' currents follow (<see cref="BasePeriphery.WidthOffset"/>), as a sentence, or null when
    /// the data has one unit width only or ΔW would change nothing material. <paramref name="scales"/> holds each size's
    /// least-squares scale of the fit to its own currents, at the base periphery under the ratio in use: a size whose
    /// fingers conduct beyond their drawn width reads above 1 when it is narrower than W0, below 1 when wider. The ΔW
    /// returned is the one under which those scales are flattest, by the RMS of their logarithms.
    /// </summary>
    internal static string? WidthOffsetHint(DeviceSize b, IReadOnlyList<(DeviceSize Size, double Scale)> scales)
    {
        var usable = scales.Where(s => s.Scale > 0 && double.IsFinite(s.Scale)).ToList();
        if (usable.Select(s => Math.Round(s.Size.UnitWidth * 1e9)).Distinct().Count() < 2) return null;
        double w0 = b.UnitWidth, dw0 = b.WidthOffset;
        double Ratio(DeviceSize z, double dw) => PeripheryScaling.CoreFactor(z.Fingers, b.Fingers, z.UnitWidth / w0, dw / w0);
        double Spread(double dw)
        {
            // The scale a size would read under dw: its data over the ratio dw gives, against the ratio in use.
            var logs = usable.Select(s => Math.Log(s.Scale * Ratio(s.Size, dw0) / Ratio(s.Size, dw))).ToList();
            double mean = logs.Average();
            return Math.Sqrt(logs.Sum(x => (x - mean) * (x - mean)) / logs.Count);
        }
        double lo = -0.45 * w0, hi = 1.0 * w0, best = dw0, bestSpread = Spread(dw0);
        for (int i = 0; i <= 2900; i++)
        {
            double dw = lo + (hi - lo) * i / 2900;
            double s = Spread(dw);
            if (s < bestSpread) (best, bestSpread) = (dw, s);
        }
        double now = Spread(dw0);
        if (Math.Abs(best - dw0) < 0.01 * w0 || bestSpread > 0.7 * now) return null;
        static string Um(double m) => (m * 1e6).ToString("G3", CultureInfo.InvariantCulture);
        return $"The sizes' currents follow a width offset: ΔW ≈ {Um(best)} µm (BasePeriphery.WidthOffset) brings each size's " +
               $"current to within {(Math.Exp(bestSpread) - 1).ToString("P1", CultureInfo.InvariantCulture)} RMS of the others, " +
               $"against {(Math.Exp(now) - 1).ToString("P1", CultureInfo.InvariantCulture)} at the {Um(dw0)} µm in use; " +
               "set it and fit again. The largest sizes' own self-heating lowers their currents too: an offset that also " +
               "absorbs it reads too large.";
    }

    private static ConductanceRecord? Conductances(IvPoints iv, Func<double[], (double F, double Dg, double Dd)> f, List<string> report)
    {
        if (iv.SelfHeated || iv.Trapped)
        {
            report.Add(iv.Trapped
                ? "Id: Gm and Gds are not compared with the DC data's own slopes, which include the trap states' response."
                : "Id: Gm and Gds are not compared with the DC data's own slopes, which include its self-heating.");
            return null;
        }
        if (iv.X.Length < 7) return null;
        var data = new (double Dx, double Dy)[iv.X.Length];
        var groups = iv.HasT
            ? Enumerable.Range(0, iv.X.Length).GroupBy(k => Math.Round(iv.Ambient[k] / TemperatureTolerance)).Select(g => g.ToArray())
            : [Enumerable.Range(0, iv.X.Length).ToArray()];
        foreach (var idx in groups)
        {
            if (idx.Length < 7) { foreach (int k in idx) data[k] = (double.NaN, double.NaN); continue; }
            var local = LocalGradients.Of([.. idx.Select(k => (iv.X[k][0], iv.X[k][1]))], [.. idx.Select(k => iv.Id[k])]);
            for (int j = 0; j < idx.Length; j++) data[idx[j]] = local[j];
        }
        double sgm = 0, sgds = 0, rgm = 0, rgds = 0;
        int n = 0;
        for (int k = 0; k < iv.X.Length; k++)
        {
            var (dg, dd) = data[k];
            if (!double.IsFinite(dg) || !double.IsFinite(dd)) continue;
            var m = f(iv.X[k]);
            sgm += (m.Dg - dg) * (m.Dg - dg); sgds += (m.Dd - dd) * (m.Dd - dd);
            rgm += dg * dg; rgds += dd * dd;
            n++;
        }
        if (n == 0) return null;
        double gm = Math.Sqrt(sgm / n), gds = Math.Sqrt(sgds / n);
        return new ConductanceRecord(gm, rgm > 0 ? gm / Math.Sqrt(rgm / n) : 0, gds, rgds > 0 ? gds / Math.Sqrt(rgds / n) : 0);
    }

    /// <summary>With Exchange, the jumps at vds = 0 over the domain's vgs: Id's value and vds-slope, and the gate–source branch.</summary>
    private static SymmetryRecord Jumps(IvPoints iv, Func<double[], (double F, double Dg, double Dd)> id,
                                        Func<double[], (double F, double Dg, double Dd)>? igGs,
                                        Func<double[], (double F, double Dg, double Dd)>? igGd)
    {
        double lo = iv.Domain.Polygon.Min(p => p.Vgs), hi = iv.Domain.Polygon.Max(p => p.Vgs);
        double value = 0, slope = 0, gate = 0;
        for (int k = 0; k <= 100; k++)
        {
            var at = iv.At(lo + (hi - lo) * k / 100.0, 0, iv.MidT);
            var m = id(at);
            value = Math.Max(value, Math.Abs(2 * m.F));
            slope = Math.Max(slope, Math.Abs(m.Dg));
            if (igGs is not null && igGd is not null) gate = Math.Max(gate, Math.Abs(igGs(at).F - igGd(at).F));
        }
        return new SymmetryRecord(value, slope, gate);
    }

    // ── DC/RF dispersion (R-mc7-4) ────────────────────────────────────────────

    private sealed record DispersionFit(Constituent Constituent, Payload Payload, double? Eq649, (double, double) Reference);

    private static DispersionFit Dispersion(CmcDocument doc, IntrinsicResult intrinsic, CurrentFitSettings settings,
                                            DispersionFitSettings disp, IvPoints iv,
                                            Func<double[], (double F, double Dg, double Dd)> idDc,
                                            List<string> report, RunControl? rc)
    {
        var sets = disp.DataSets.Count > 0
            ? [.. disp.DataSets.Select(n => doc.DataSets.FirstOrDefault(s => s.Name == n)
                                           ?? throw new ModelingException(n, "the dispersion names it, and the document has no such data set."))]
            : doc.DataSets.Where(s => s.Kind is DataSetKind.SParams or DataSetKind.PulsedSParams).ToList();

        var x = new List<double[]>();
        var targets = new List<double[]>();
        foreach (var set in sets)
        {
            if (!intrinsic.Sets.TryGetValue(set.Name, out var ds) || !ds.Contains("Gm"))
                throw new ModelingException(set.Name, $"the dispersion reads its RF Gm and Gds, and {IntrinsicExtraction.NoAdmittance(ds)}");
            double[] f = ds["Gm"].Axes[1].Values, band = ds["Band"].RealValues;
            double[] gm = ds["Gm"].RealValues, gds = ds["Gds"].RealValues, flagged = ds["Flagged"].RealValues;
            double[] vgs = ds["Vgsi"].RealValues, vds = ds["Vdsi"].RealValues, ex = ds["Excluded"].RealValues;
            int nf = f.Length;
            for (int p = 0; p < vgs.Length; p++)
            {
                if (ex[p] != 0) continue;
                if (settings.Symmetry == DrainSourceSymmetry.Exchange && vds[p] < 0) continue;
                double sg = 0, sd = 0; int c = 0;
                for (int k = 0; k < nf; k++)
                {
                    if (f[k] < band[0] || f[k] > band[1] || flagged[p * nf + k] != 0) continue;
                    sg += gm[p * nf + k]; sd += gds[p * nf + k]; c++;
                }
                if (c == 0) continue;
                x.Add([vgs[p], vds[p]]);
                targets.Add([sg / c, sd / c]);
            }
        }
        if (x.Count < 4)
            throw new ModelingException("Dispersion", $"{x.Count} S-parameter point(s) with RF conductances; IdRF needs at least 4.");

        var domain = Hull(x);
        (double Vgs, double Vds) reference = disp.Reference ?? Middle(x);
        // IdRF is a function of the voltages; with T an input of IdDC it is anchored at the S data's temperature.
        double tS = sets.Select(s => s.Conditions.AmbientC).FirstOrDefault(a => a is not null) ?? iv.TemperatureC;
        double anchor = idDc(iv.At(reference.Vgs, reference.Vds, tS)).F;

        rc?.BeginStage("Training IdRF");
        var trained = AnnTrainer.Train(new AnnTrainingProblem(2)
        {
            Derivatives = new AnnDerivativeData(x, [0, 1], targets),
            Anchor = new AnnAnchor([reference.Vgs, reference.Vds], anchor),
        }, AnnSettings(disp.Hidden, AnnActivation.Tanh, CurrentConstituentSettings.DefaultMaxIterations, settings,
                       settings.HeldOutFraction), rc);
        foreach (string w in trained.Warnings) report.Add($"IdRF: {w}");
        double gx = Gx(trained.Network, x, Own(0, 1), "IdRF", Inputs);
        var e = trained.Derivatives!;
        var rfEval = Guided(trained.Network, domain, Inputs, gx, Own(0, 1));
        var payload = new Payload("IdRF", p => rfEval([p[0], p[1]]), [.. trained.Arrays("IdRF")], gx,
                                  new FitErrorRecord(e.TrainCount, e.TrainRms, e.TrainRelative, e.HeldOutCount, e.HeldOutRms, e.HeldOutRelative),
                                  Edges(trained.Network, x, Own(0, 1), gx));

        // [P1] eq. 6.49: RF conductances come from one current only if ∂Gm/∂vds = ∂Gds/∂vgs. Differencing measured
        // conductances to test that directly is too noisy on any realistic grid (it reported 86 % on exactly
        // conservative data), so the residual is the part of the RF conductances the least-squares current IdRF cannot
        // carry — zero when 6.49 holds, and what [P1] §6.4.2 says the adjoint fit trades off: RMS |∇IdRF − (Gm, Gds)|
        // relative to RMS |(Gm, Gds)| over every S point.
        double miss = 0, size = 0;
        Span<double> grad = stackalloc double[2];
        for (int k = 0; k < x.Count; k++)
        {
            trained.Network.Evaluate(x[k], grad);
            miss += Math.Pow(grad[0] - targets[k][0], 2) + Math.Pow(grad[1] - targets[k][1], 2);
            size += targets[k][0] * targets[k][0] + targets[k][1] * targets[k][1];
        }
        double? eq649 = size > 0 ? Math.Sqrt(miss / size) : null;
        if (eq649 is { } r649) report.Add($"IdRF: eq. 6.49 residual {G(100 * r649)} %.");
        return new DispersionFit(Constituent.Ann("IdRF", Inputs, domain), payload, eq649, reference);
    }

    /// <summary>
    /// The RF conductances a self-heating or trapped Id trains on (R-mc9-1, R-mc10-5): at every S point of the document's
    /// CW S-parameter sets and simulated tables, <c>Gm</c> and <c>Gds</c> averaged over the flatness band, as derivatives at the point's inputs
    /// with the slow states FROZEN at their DC values — <c>Tj = Tamb + Rth·P</c> from its DC currents, and each trap state at
    /// its DC state — because the S stimulus is far above the thermal and trap corners ([X10] §VI). Null when there are none.
    /// </summary>
    private static AnnDerivativeData? RfDerivatives(CmcDocument doc, IReadOnlyDictionary<string, NormalisedData> data,
                                                    IntrinsicResult intrinsic, CurrentFitSettings settings, ThermalHeating heating,
                                                    IvPoints iv, List<string> report)
    {
        if (iv.SelfHeated && heating.Rth is null) return null;
        var x = new List<double[]>();
        var targets = new List<double[]>();
        foreach (var set in doc.DataSets.Where(s => s.Kind == DataSetKind.SParams
                                                    || s.Kind == DataSetKind.SimulatedTables && s.Conditions.Quiescent is null))
        {
            if (!intrinsic.Sets.TryGetValue(set.Name, out var ds) || !ds.Contains("Gm")) continue;
            double[] f = ds["Gm"].Axes[1].Values, band = ds["Band"].RealValues;
            double[] gm = ds["Gm"].RealValues, gds = ds["Gds"].RealValues, flagged = ds["Flagged"].RealValues;
            double[] vgs = ds["Vgsi"].RealValues, vds = ds["Vdsi"].RealValues, ex = ds["Excluded"].RealValues;
            double[] ig = ds["Ig"].RealValues, id = ds["Id"].RealValues;
            var points = data.TryGetValue(set.Name, out var d) && d.Points.Count == vgs.Length ? d.Points : null;
            int nf = f.Length;
            for (int p = 0; p < vgs.Length; p++)
            {
                if (ex[p] != 0 || double.IsNaN(id[p])) continue;
                if (settings.Symmetry == DrainSourceSymmetry.Exchange && vds[p] < 0) continue;
                double sg = 0, sd = 0; int c = 0;
                for (int k = 0; k < nf; k++)
                {
                    if (f[k] < band[0] || f[k] > band[1] || flagged[p * nf + k] != 0) continue;
                    sg += gm[p * nf + k]; sd += gds[p * nf + k]; c++;
                }
                if (c == 0) continue;
                double tAmb = AmbientOf(set, points?[p]);
                double tj = iv.SelfHeated ? tAmb + heating.RthAt(tAmb) * Power(vgs[p], vds[p], double.IsNaN(ig[p]) ? 0 : ig[p], id[p]) : tAmb;
                double[] xp = iv.HasT ? [vgs[p], vds[p], tj] : [vgs[p], vds[p]];
                if (iv.Traps is { } traps)
                    xp = [.. xp, .. Enumerable.Range(0, traps.States.Count).Select(k => traps.Dynamics.DcValue(k, vgs[p], vds[p], tj))];
                x.Add(xp);
                targets.Add([sg / c, sd / c]);
            }
        }
        if (x.Count == 0) return null;
        string at = iv.SelfHeated && iv.Trapped ? "junction temperatures and DC trap states"
                  : iv.SelfHeated ? "junction temperatures" : "DC trap states";
        report.Add($"Id: trained on the I–V values and on the RF Gm/Gds of {x.Count} S point(s) at their {at}.");
        return new AnnDerivativeData(x, [0, 1], targets);
    }

    /// <summary>MC-FAM R-mcfam-7's targets: each on-state bias at Vds = 0, as the fit's inputs, and its drain–source
    /// conductance.</summary>
    internal sealed record OnStateTargets(IReadOnlyList<double[]> X, IReadOnlyList<double> Gds);

    /// <summary>Vds within this of zero is the S's on-state bias (volts).</summary>
    internal const double OnStateVds = 0.02;

    /// <summary>
    /// R-mcfam-7: every S point of the document's S-parameter sets at Vds = 0 with the channel on — its drain conductance
    /// above its drain susceptance at the lowest frequency the extraction did not flag — gives that frequency's <c>Gds</c>
    /// (Re Y22 of the intrinsic two-port, divided by the point's periphery ratio in a family, as every intrinsic quantity
    /// is). Null, and said, when no point qualifies.
    /// </summary>
    private static OnStateTargets? OnStateConductance(CmcDocument doc, IReadOnlyDictionary<string, NormalisedData> data,
                                                      IntrinsicResult intrinsic, IvPoints iv, List<string> report)
    {
        var x = new List<double[]>();
        var gds = new List<double>();
        foreach (var set in doc.DataSets.Where(s => s.Kind is DataSetKind.SParams or DataSetKind.PulsedSParams))
        {
            if (!intrinsic.Sets.TryGetValue(set.Name, out var ds) || !ds.Contains("Gds")) continue;
            double[] f = ds["Gds"].Axes[1].Values;
            double[] g = ds["Gds"].RealValues, c22 = ds["C22"].RealValues, flagged = ds["Flagged"].RealValues;
            double[] vgs = ds["Vgsi"].RealValues, vds = ds["Vdsi"].RealValues, ex = ds["Excluded"].RealValues;
            var points = data.TryGetValue(set.Name, out var d) && d.Points.Count == vgs.Length ? d.Points : null;
            int nf = f.Length;
            for (int p = 0; p < vgs.Length; p++)
            {
                if (ex[p] != 0 || !double.IsFinite(vgs[p]) || !(Math.Abs(vds[p]) <= OnStateVds)) continue;
                int k = Enumerable.Range(0, nf).Where(i => flagged[p * nf + i] == 0 && double.IsFinite(g[p * nf + i]))
                                  .DefaultIfEmpty(-1).First();
                if (k < 0) continue;
                double gk = g[p * nf + k], bk = 2 * Math.PI * f[k] * Math.Abs(c22[p * nf + k]);
                if (!(gk > bk)) continue;
                double[] xp = iv.HasT ? [vgs[p], vds[p], AmbientOf(set, points?[p])] : [vgs[p], vds[p]];
                if (iv.Traps is { } traps)
                    xp = [.. xp, .. Enumerable.Range(0, traps.States.Count).Select(j => traps.Dynamics.DcValue(j, vgs[p], vds[p], xp.Length > 2 ? xp[2] : iv.TemperatureC))];
                x.Add(xp);
                gds.Add(gk);
            }
        }
        if (x.Count == 0)
        {
            report.Add("Id: SConductance is on, but no S point sits at Vds = 0 with the channel on; Id trains on the I–V alone.");
            return null;
        }
        double gMin = gds.Min(), gMax = gds.Max();
        report.Add($"Id: trained on the on-state conductance of {x.Count} S point(s) at Vds = 0, as its slope by vds there " +
                   $"(Gds {G(gMin)} to {G(gMax)} S, R {G(1 / gMax)} to {G(1 / gMin)} Ω), each weighted as one DC point.");
        return new OnStateTargets(x, gds);
    }

    /// <summary>
    /// The on-state targets as a network's derivative data, beside the RF Gm/Gds when it has those: the slope by vds only,
    /// the gm component unweighted — and the derivative term's weight. The trainer gives the whole derivative term one
    /// weight beside the whole value term, so m targets added as they come would carry as much as every DC point together
    /// (with seven sizes' DC behind it, a family's Id trained to its conductances and gave up its currents). Each target
    /// is one DC point instead: the term is weighted 1 + m/n with the RF rows (keeping theirs at 1), m/n without, and an
    /// on-state row weighs S/n beside RF rows whose weights sum to S.
    /// </summary>
    internal static (AnnDerivativeData Data, double Weight) WithOnState(AnnDerivativeData? rf, OnStateTargets on, int dcPoints)
    {
        var x = new List<double[]>(rf?.X ?? []);
        var targets = new List<double[]>(rf?.Targets ?? []);
        var weights = new List<double[]>(rf?.Weights ?? [.. Enumerable.Repeat(new[] { 1.0, 1.0 }, x.Count)]);
        int m = on.X.Count, n = Math.Max(dcPoints, 1);
        double rfSum = weights.Sum(w => w.Sum());
        double row = rfSum > 0 ? rfSum / n : 1.0;
        for (int k = 0; k < m; k++)
        {
            x.Add([.. on.X[k]]);
            targets.Add([0, on.Gds[k]]);
            weights.Add([0, row]);
        }
        return (new AnnDerivativeData(x, [0, 1], targets, weights), (rfSum > 0 ? 1.0 : 0.0) + (double)m / n);
    }

    /// <summary>The point nearest the middle of the points' span.</summary>
    internal static (double, double) Middle(IReadOnlyList<double[]> x)
    {
        double gLo = x.Min(p => p[0]), gHi = x.Max(p => p[0]), dLo = x.Min(p => p[1]), dHi = x.Max(p => p[1]);
        var best = x.MinBy(p => Math.Pow(Norm(p[0], gLo, gHi), 2) + Math.Pow(Norm(p[1], dLo, dHi), 2))!;
        return (best[0], best[1]);
    }

    private static string G(double v) => v.ToString("G3", CultureInfo.InvariantCulture);
}
