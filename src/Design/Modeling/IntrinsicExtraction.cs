// From any data set and any extrinsic network, the INTRINSIC voltages, currents, Y-parameters and small-signal
// elements at every bias point (brief-modelcomposer-4 R-mc4-3 … R-mc4-7; overview D5, D6, D13).
//
//   1. Pads off (R-mc4-1) — S at the instrument or probe plane moves to the device plane.
//   2. Through the network (R-mc4-3) — the network solved as a 4-port by the linear engine, then
//      Y_int = Y_ba (Y_aa − Y_ext)⁻¹ Y_ab − Y_bb at every point and frequency, with its condition numbers.
//   3. Re-referencing (R-mc4-4) — the bias moved from its stated plane to the device plane (bias-path drop, pad
//      series resistance), then a DC solve of the network with the measured currents gives the intrinsic voltages:
//      [P1] eq. 6.12 for any network.
//   4. The quantities and their flatness (R-mc4-5).
//
// A capacitance table (MC-20) is the core's own: with no S or Y beside it, it gives the charge step the C11 … C22 it would
// read from S, at one quasi-static frequency (0 Hz) and perfectly flat, and no admittance. Beside S or Y, the admittance
// feeds the charges and the table is cross-checked against Im Y/ω.
//
// The result is one DataSet per data set (R-mc4-6). Later steps and the plots read only it — nothing recomputes it
// privately — and it is cached beside the import cache, keyed by everything it depends on (the data, its conditions,
// the pads, the network file and the values its variables take), so an unchanged network reopens without a solve.
// Cancellation leaves the cache untouched and returns nothing (R-mc4-7, D13).

using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using CircuitRF.Engine;
using CircuitRF.Engine.Modeling;
using RfCore.Data;
using RfCore.Export;

namespace CircuitRF.Design.Modeling;

/// <summary>Every data set's intrinsic data by name, and the one-line notes the work produced.</summary>
public sealed record IntrinsicResult(IReadOnlyDictionary<string, DataSet> Sets, IReadOnlyList<string> Notes);

public sealed class IntrinsicExtraction
{
    public const string CacheFolder = "intrinsic";

    private readonly string _cmcPath;
    private long _computations;

    public IntrinsicExtraction(string cmcPath) => _cmcPath = Path.GetFullPath(cmcPath);

    /// <summary>Data sets computed rather than read from the cache — zero on a reopen with nothing changed.</summary>
    public long Computations => Interlocked.Read(ref _computations);

    /// <summary>
    /// Every data set's intrinsic data (R-mc4-6). <paramref name="data"/> is the open document's normalised data
    /// (<see cref="CmcCache.Open"/>); <paramref name="values"/> overrides network variables (a fit's trial point) over the
    /// document's own <see cref="NetworkVariableSettings.Value"/>s.
    /// Throws <see cref="ModelingException"/> for a refused input and <see cref="OperationCanceledException"/> when
    /// cancelled; in both cases nothing is written.
    /// </summary>
    public IntrinsicResult Run(CmcDocument doc, IReadOnlyDictionary<string, NormalisedData> data,
                               IReadOnlyDictionary<string, double>? values = null, RunControl? rc = null)
    {
        string dir = Path.GetDirectoryName(_cmcPath)!;
        var padsSettings = CmcExtrinsic.Pads(doc);
        var netSettings = CmcExtrinsic.Network(doc);
        var pads = PadDeembedding.Load(padsSettings, dir);
        string? netPath = netSettings.Schematic is null ? null : DataImport.ResolveSource(dir, netSettings.Schematic);
        SixPinNetwork? network = SixPinNetwork.Of(dir, doc);
        // The document's own values (a typed or fitted Value, MC-5) first, then the caller's trial point over them.
        var docValues = netSettings.Values;
        if (values is not null || docValues.Count > 0)
        {
            var merged = new Dictionary<string, double>(docValues, StringComparer.Ordinal);
            if (values is not null) foreach (var (k, v) in values) merged[k] = v;
            values = merged;
        }
        var resolved = network?.Values(values);
        // A network with size parameters is solved at its own values alone: the document may still state one for a variable
        // since drawn as a law.
        if (network is { SizeParameters.Count: > 0 }) values = resolved;

        string shared = SharedKey(dir, padsSettings, netPath, resolved, netSettings.FlatnessBand) + network?.SizingKey;
        // MC-FAM R-mcfam-2: a document over several sizes de-embeds each point through the network at its own size, so the
        // rules are part of what an entry depends on. A one-size document's key is what it always was.
        var baseSize = DeviceSizes.Base(doc);
        bool family = DeviceSizes.IsFamily(doc, data);
        var rules = DeviceSizes.Rules(netSettings);
        var heldOut = family ? DeviceSizes.HeldOut(doc, data) : null;
        if (family)
        {
            var sb = new StringBuilder(shared).Append("\nfamily ").Append(baseSize!.Key).Append(" held ").Append(heldOut?.Key ?? "none").Append('\n');
            if (resolved is not null)
                foreach (string k in resolved.Keys.Order(StringComparer.Ordinal)) sb.Append(k).Append(':').Append(rules(k)).Append('\n');
            shared = sb.ToString();
        }
        string folder = Path.Combine(CmcCache.FolderFor(_cmcPath), CacheFolder);
        var sets = new Dictionary<string, DataSet>(StringComparer.Ordinal);
        var notes = new List<string>();
        var fresh = new Dictionary<string, DataSet>(StringComparer.Ordinal);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var blocks = new Dictionary<string, NetworkBlocks[]>(StringComparer.Ordinal);

        foreach (var set in doc.DataSets)
        {
            rc?.ThrowIfCancellationRequested();
            if (!data.TryGetValue(set.Name, out var nd)) continue;
            string key = Key(shared, doc, set, nd);
            keys.Add(key);
            string file = Path.Combine(folder, key + ".npy");
            DataSet ds;
            if (File.Exists(file) && TryRead(file) is { } cached)
                ds = cached;
            else
            {
                rc?.BeginStage($"De-embedding {set.Name}", nd.Count);
                var setNotes = new List<string>();
                ds = family
                    ? ComputeSized(doc, set, nd, pads, network, resolved, rules, baseSize!, heldOut, netSettings.FlatnessBand, setNotes, rc, blocks)
                    : Compute(set, nd, pads, network, values, netSettings.FlatnessBand, setNotes, rc, blocks);
                AttachNotes(ds, setNotes);
                Interlocked.Increment(ref _computations);
                fresh[key] = ds;
            }
            notes.AddRange(NotesOf(ds));
            sets[set.Name] = ds;
        }

        rc?.ThrowIfCancellationRequested();
        if (fresh.Count > 0) Write(folder, fresh, keys);
        return new IntrinsicResult(sets, notes);
    }

    // ── A set of a document over several sizes (MC-FAM R-mcfam-2) ─────────────

    /// <summary>The cubes that scale with the periphery: the terminal currents, the admittance and every small-signal element
    /// but τ. Divided by a point's periphery ratio they are the base core's.</summary>
    private static readonly string[] PeripheryCubes = ["Ig", "Id", "Y", .. IntrinsicQuantities.Names.Where(n => n != "Tau")];

    /// <summary>
    /// One set of a document over several sizes: its points grouped by size, each group de-embedded through the network at its
    /// size (<see cref="PinNetwork.AtSize"/>) and its periphery quantities divided by the group's periphery ratio; then
    /// the groups put back in the set's point order, with each point's ratio, fingers and unit width as cubes.
    /// </summary>
    internal static DataSet ComputeSized(CmcDocument doc, CmcDataSet set, NormalisedData data, PadDeembedding pads, SixPinNetwork? network,
                                         IReadOnlyDictionary<string, double>? resolved, Func<string, string> rules, DeviceSize baseSize,
                                         DeviceSize? heldOut, (double Lo, double Hi)? band, List<string> notes, RunControl? rc,
                                         Dictionary<string, NetworkBlocks[]>? blocks)
    {
        var sizes = data.Points.Select(p => DeviceSizes.Of(doc, set, p)!).ToArray();
        var groups = new List<(DeviceSize Size, int[] Index)>();
        for (int p = 0; p < sizes.Length; p++)
        {
            int g = groups.FindIndex(x => x.Size.Same(sizes[p]));
            if (g < 0) groups.Add((sizes[p], [p]));
            else groups[g] = (groups[g].Size, [.. groups[g].Index, p]);
        }
        var parts = new List<(int[] Index, DataSet Ds)>();
        foreach (var (size, index) in groups)
        {
            var values = resolved is null ? null : network!.AtSize(resolved, rules, size);
            // The blocks are shared between sets on one axis AT ONE SIZE: the network differs from size to size.
            var sizeBlocks = size.Same(baseSize) ? blocks : null;
            var sub = index.Length == data.Count ? data : Subset(data, index);
            var ds = Compute(set, sub, pads, network, values, band, notes, rc, sizeBlocks);
            Normalise(ds, DeviceSizes.Ratio(size, baseSize));
            parts.Add((index, ds));
        }
        var merged = parts.Count == 1 ? parts[0].Ds : MergeByPoint(parts, data);
        var point = merged["Vgs"].Axes[0];
        merged.Add(DeviceSizes.RatioCube, new DataCube([point], [.. sizes.Select(z => DeviceSizes.Ratio(z, baseSize))]));
        merged.Add(DeviceSizes.FingersCube, new DataCube([point], [.. sizes.Select(z => (double)z.Fingers)]));
        merged.Add(DeviceSizes.WidthCube, new DataCube([point], [.. sizes.Select(z => z.UnitWidth)]));
        // R-mcfam-8: the held-out size trains nothing, so every step that reads this data leaves its points out; its
        // validation (which reads the data as measured) is the family's figure of merit.
        if (heldOut is not null && sizes.Any(z => z.Same(heldOut)))
        {
            var ex = merged["Excluded"].RealValues;
            for (int p = 0; p < ex.Length; p++) if (sizes[p].Same(heldOut)) ex[p] = 1;
            merged.Add("Excluded", new DataCube([point], ex));
            notes.Add($"{set.Name}: the {heldOut} points are the held-out size; no step trains on them, and validation predicts them.");
        }
        return merged;
    }

    /// <summary>Divides the periphery cubes by <paramref name="ratio"/>; the base size (ratio 1) is left exactly as it is.</summary>
    private static void Normalise(DataSet ds, double ratio)
    {
        if (ratio == 1) return;
        foreach (string name in PeripheryCubes)
        {
            if (!ds.Contains(name)) continue;
            var c = ds[name];
            ds.Add(name, c.DataKind == DataKind.Complex
                ? new DataCube([.. c.Axes], [.. c.ComplexValues.Select(v => v / ratio)])
                : new DataCube([.. c.Axes], [.. c.RealValues.Select(v => v / ratio)]));
        }
    }

    /// <summary>The points <paramref name="index"/> of <paramref name="data"/>, in that order.</summary>
    private static NormalisedData Subset(NormalisedData data, int[] index)
    {
        Complex[]? s = null;
        if (data.S is not null)
        {
            int block = data.FrequenciesHz!.Length * data.Ports * data.Ports;
            s = new Complex[index.Length * block];
            for (int k = 0; k < index.Length; k++) Array.Copy(data.S, index[k] * block, s, k * block, block);
        }
        double[]? c = null;
        if (data.C is not null)
        {
            int block = data.Ports * data.Ports;
            c = new double[index.Length * block];
            for (int k = 0; k < index.Length; k++) Array.Copy(data.C, index[k] * block, c, k * block, block);
        }
        return new NormalisedData
        {
            Points = [.. index.Select(i => data.Points[i])], Ports = data.Ports, FrequenciesHz = data.FrequenciesHz, S = s, Z0 = data.Z0, C = c,
        };
    }

    /// <summary>The parts' cubes put back in the set's point order: a cube whose first axis is the point axis is gathered
    /// point by point; any other (the band, the trap-setting biases) is the first part's.</summary>
    private static DataSet MergeByPoint(List<(int[] Index, DataSet Ds)> parts, NormalisedData data)
    {
        var point = new Axis("point", [.. Enumerable.Range(0, data.Count).Select(i => (double)i)], labels: [.. data.Points.Select(p => p.PointId)]);
        var merged = new DataSet();
        foreach (var (name, first) in parts[0].Ds.Cubes)
        {
            if (first.Axes.Count == 0 || first.Axes[0].Name != "point" || parts.Any(p => !p.Ds.Contains(name)))
            {
                merged.Add(name, first);
                continue;
            }
            int block = first.Axes.Skip(1).Aggregate(1, (a, x) => a * x.Length);
            Axis[] axes = [point, .. first.Axes.Skip(1)];
            if (first.DataKind == DataKind.Complex)
            {
                var v = new Complex[data.Count * block];
                foreach (var (index, ds) in parts)
                {
                    var src = ds[name].ComplexValues;
                    for (int k = 0; k < index.Length; k++) Array.Copy(src, k * block, v, index[k] * block, block);
                }
                merged.Add(name, new DataCube(axes, v));
            }
            else
            {
                var v = new double[data.Count * block];
                foreach (var (index, ds) in parts)
                {
                    var src = ds[name].RealValues;
                    for (int k = 0; k < index.Length; k++) Array.Copy(src, k * block, v, index[k] * block, block);
                }
                merged.Add(name, new DataCube(axes, v));
            }
        }
        return merged;
    }

    // ── One data set, no cache ────────────────────────────────────────────────

    /// <summary>
    /// One data set's intrinsic data — the pure computation <see cref="Run"/> caches. <paramref name="blocks"/>, when
    /// given, shares the network's solve between sets on one frequency axis.
    /// </summary>
    /// <summary>Below this share of the summed admittances, a converted set's gate-side quantities are reported as noisy.</summary>
    public const double CancellationWarning = 1e-2;

    public static DataSet Compute(CmcDataSet set, NormalisedData data, PadDeembedding pads, SixPinNetwork? network,
                                  IReadOnlyDictionary<string, double>? values, (double Lo, double Hi)? band,
                                  List<string> notes, RunControl? rc = null, Dictionary<string, NetworkBlocks[]>? blocks = null)
    {
        var plane = set.Conditions.ReferencePlane ?? ReferencePlane.Probe;
        bool beforePads = plane is ReferencePlane.Instrument or ReferencePlane.Probe;
        bool throughNetwork = network is not null && plane != ReferencePlane.Intrinsic;

        var ds = new DataSet();
        var point = new Axis("point", [.. Enumerable.Range(0, data.Count).Select(i => (double)i)],
                             labels: [.. data.Points.Select(p => p.PointId)]);

        // Re-referencing (R-mc4-4).
        var padDrop = beforePads ? pads.DcDrop() : null;
        var transfer = throughNetwork ? network!.Dc(values) : DcTransfer.Identity;
        bool padNeedsCurrents = beforePads && pads.DcNeedsCurrents;
        var (vgsi, vdsi) = ReReference(set, data, padDrop, transfer, padNeedsCurrents, notes);
        ds.Add("Vgs", new DataCube([point], [.. data.Points.Select(p => p.Vgs)]));
        ds.Add("Vds", new DataCube([point], [.. data.Points.Select(p => p.Vds)]));
        ds.Add("Ig", new DataCube([point], [.. data.Points.Select(p => p.Ig)]));
        ds.Add("Id", new DataCube([point], [.. data.Points.Select(p => p.Id)]));
        ds.Add("Vgsi", new DataCube([point], vgsi));
        ds.Add("Vdsi", new DataCube([point], vdsi));
        ds.Add("Excluded", new DataCube([point], [.. data.Points.Select(p => p.Excluded ? 1.0 : 0.0)]));
        if (Setting(set, padDrop, transfer, padNeedsCurrents) is { } setting) ds.Add(SettingCube, setting);

        if (data.S is null)
        {
            if (data.C is not null) AddCapacitanceTable(set, data, ds, point, notes);
            return ds;
        }
        if (data.Ports != 2) throw new ModelingException(set.Name, $"it is a {data.Ports}-port; a FET's data is a 2-port.");

        // Pads, then the network (R-mc4-1, R-mc4-3).
        var d = beforePads ? pads.Remove(data, set.Name, rc) : data;
        double[] f = d.FrequenciesHz!;
        int nf = f.Length, np = d.Count;
        NetworkBlocks[]? nb = null;
        if (throughNetwork)
        {
            string axisKey = string.Join(",", f.Select(x => x.ToString("R", CultureInfo.InvariantCulture)));
            if (blocks is null || !blocks.TryGetValue(axisKey, out nb))
            {
                nb = network!.Blocks(f, values, rc);
                if (blocks is not null) blocks[axisKey] = nb;
            }
        }

        // R-mccg-5: pads come off the two-port AS MEASURED (they go to the probe's ground, the set's common terminal); a set
        // measured in another configuration is then converted to common source, exactly, through the indefinite admittance
        // matrix, and goes through the network as any other. How much of the gate's admittance survives that sum is reported.
        var measuredAs = set.Conditions.MeasuredAs;
        if (measuredAs == MeasuredConfiguration.CommonDrain) throw new ModelingException(set.Name, TerminalConfiguration.CommonDrainRefusal);
        double worstCancellation = 1;
        var y = new Complex[np * nf * 4];
        var cond = new double[np * nf];
        var flagged = new double[np * nf];
        var q = new double[IntrinsicQuantities.Names.Count][];
        for (int i = 0; i < q.Length; i++) q[i] = new double[np * nf];
        var anyFlagged = new bool[nf];
        for (int p = 0; p < np; p++)
        {
            rc?.ThrowIfCancellationRequested();
            for (int k = 0; k < nf; k++)
            {
                int o = (p * nf + k) * 4, c = p * nf + k;
                var yext = NetworkAlgebra.SToY(new C2(d.S![o], d.S[o + 1], d.S[o + 2], d.S[o + 3]), d.Z0);
                if (measuredAs != MeasuredConfiguration.CommonSource)
                {
                    worstCancellation = Math.Min(worstCancellation,
                        TerminalConfiguration.Cancellation(yext, measuredAs, MeasuredConfiguration.CommonSource));
                    yext = TerminalConfiguration.Convert(yext, measuredAs, MeasuredConfiguration.CommonSource);
                }
                C2 yint;
                if (nb is null) { yint = yext; cond[c] = 1; }
                else
                {
                    var r = NetworkAlgebra.Deembed(nb[k].Aa, nb[k].Ab, nb[k].Ba, nb[k].Bb, yext);
                    yint = r.YInt;
                    cond[c] = r.Condition;
                    if (r.Flagged) { flagged[c] = 1; anyFlagged[k] = true; }
                }
                (y[o], y[o + 1], y[o + 2], y[o + 3]) = (yint.A, yint.B, yint.C, yint.D);
                var values11 = IntrinsicQuantities.Of(yint, f[k]);
                for (int i = 0; i < q.Length; i++) q[i][c] = values11[i];
            }
            rc?.TickStage();
        }
        if (measuredAs != MeasuredConfiguration.CommonSource)
            notes.Add(worstCancellation < CancellationWarning
                ? $"{set.Name}: measured {TerminalConfiguration.Spelling(measuredAs)}; converted to common source for extraction. The gate's " +
                  $"admittance is as little as {worstCancellation:G2} of the admittances it is summed from, so the measurement's noise is " +
                  $"amplified up to {1 / worstCancellation:G2}× in the gate-side quantities (a gate behind a large bias resistor). " +
                  "Weigh the gate-side fits on this set accordingly; its validation is compared as measured."
                : $"{set.Name}: measured {TerminalConfiguration.Spelling(measuredAs)}; converted to common source for extraction.");
        int flaggedFreqs = anyFlagged.Count(b => b);
        if (flaggedFreqs > 0)
            notes.Add($"{set.Name}: {flaggedFreqs} of {nf} frequencies flagged (condition above {NetworkAlgebra.ConditionLimit:G3}); left out of averaging.");

        var freq = new Axis("freq", f, "Hz");
        var ports = new Axis("port", [1, 2]);
        ds.Add("Y", new DataCube([point, freq, ports, ports], y));
        ds.Add("Cond", new DataCube([point, freq], cond));
        ds.Add("Flagged", new DataCube([point, freq], flagged));
        for (int i = 0; i < q.Length; i++)
            ds.Add(IntrinsicQuantities.Names[i], new DataCube([point, freq], q[i]));

        // The flatness metric per point and quantity, over the document's band (R-mc4-5).
        var b = band ?? IntrinsicQuantities.DefaultBand(f);
        var flat = new double[np * q.Length];
        for (int p = 0; p < np; p++)
        {
            var fl = Enumerable.Range(0, nf).Select(k => flagged[p * nf + k] != 0).ToArray();
            for (int i = 0; i < q.Length; i++)
                flat[p * q.Length + i] = IntrinsicQuantities.Flatness(new ArraySegment<double>(q[i], p * nf, nf), f, b, fl);
        }
        var quantity = new Axis("quantity", [.. Enumerable.Range(0, q.Length).Select(i => (double)i)], labels: [.. IntrinsicQuantities.Names]);
        ds.Add("Flatness", new DataCube([point, quantity], flat));
        ds.Add("Band", new DataCube([new Axis("edge", [0, 1])], [b.Lo, b.Hi]));
        if (data.C is { } table) notes.Add(CapacitanceCrossCheck(set.Name, table, q, f, flagged));
        return ds;
    }

    private static readonly int IndexC11 = IntrinsicQuantities.Names.ToList().IndexOf("C11");

    /// <summary>
    /// R-mc20-3: a capacitance table as the charge step reads S — <c>C11 … C22</c> and the circuit set per point at one
    /// quasi-static frequency, 0 Hz, every point perfectly flat (weight 1). It carries no admittance, so there is no Y, Gm,
    /// Gds or Tau, and every step that needs them treats the set as having none.
    /// </summary>
    private static void AddCapacitanceTable(CmcDataSet set, NormalisedData data, DataSet ds, Axis point, List<string> notes)
    {
        int np = data.Count, nq = IntrinsicQuantities.Names.Count;
        if (data.C!.Length != np * 4) throw new ModelingException(set.Name, $"its capacitance table holds {data.C.Length} values for {np} points × 2 × 2.");
        var freq = new Axis("freq", [0.0], "Hz");
        var c = new Dictionary<string, double[]>(StringComparer.Ordinal);
        foreach (string name in (string[])["C11", "C12", "C21", "C22", "Cgs", "Cgd", "Cds", "Cm"]) c[name] = new double[np];
        for (int p = 0; p < np; p++)
        {
            double c11 = data.C[4 * p], c12 = data.C[4 * p + 1], c21 = data.C[4 * p + 2], c22 = data.C[4 * p + 3];
            (c["C11"][p], c["C12"][p], c["C21"][p], c["C22"][p]) = (c11, c12, c21, c22);
            (c["Cgs"][p], c["Cgd"][p], c["Cds"][p], c["Cm"][p]) = (c11 + c12, -c12, c22 + c12, c21 - c12);
        }
        foreach (var (name, values) in c) ds.Add(name, new DataCube([point, freq], values));
        ds.Add("Flagged", new DataCube([point, freq], new double[np]));
        var flat = new double[np * nq];
        for (int p = 0; p < np; p++)
            for (int i = 0; i < nq; i++)
                flat[p * nq + i] = c.ContainsKey(IntrinsicQuantities.Names[i]) ? 0 : double.NaN;
        var quantity = new Axis("quantity", [.. Enumerable.Range(0, nq).Select(i => (double)i)], labels: [.. IntrinsicQuantities.Names]);
        ds.Add("Flatness", new DataCube([point, quantity], flat));
        ds.Add("Band", new DataCube([new Axis("edge", [0, 1])], [0.0, 0.0]));

        string spelling = DataImport.CapacitanceTable(set) ?? "table";
        notes.Add($"{set.Name}: the charges read its capacitance {spelling}; it carries no admittance, so Gm, Gds and τ are not read from it.");
        if (spelling == "circuit set" && set.Import.Arrays?.ContainsKey("cm") != true)
            notes.Add($"{set.Name}: its circuit set has no cm; the model has no transcapacitance.");
    }

    /// <summary>
    /// R-mc20-2: the largest difference between a set's capacitance table and its <c>Im Y/ω</c>, relative to the point's
    /// largest table entry, over every point and unflagged frequency — in the form of D6's voltage cross-check.
    /// </summary>
    private static string CapacitanceCrossCheck(string name, double[] table, double[][] q, double[] f, double[] flagged)
    {
        int nf = f.Length, np = table.Length / 4;
        double worst = 0;
        for (int p = 0; p < np; p++)
        {
            double scale = 0;
            for (int i = 0; i < 4; i++) scale = Math.Max(scale, Math.Abs(table[4 * p + i]));
            if (scale == 0) continue;
            for (int k = 0; k < nf; k++)
            {
                if (flagged[p * nf + k] != 0) continue;
                for (int i = 0; i < 4; i++)
                    worst = Math.Max(worst, Math.Abs(q[IndexC11 + i][p * nf + k] - table[4 * p + i]) / scale);
            }
        }
        return $"{name}: max |ΔC| {(100 * worst).ToString("G3", CultureInfo.InvariantCulture)} % between its capacitance table and Im Y/ω.";
    }

    /// <summary>What a step that reads a set's admittance says of a set that has none: a capacitance table carries none.</summary>
    public static string NoAdmittance(DataSet? ds) =>
        ds is not null && ds.Contains("C11") && !ds.Contains("Y")
            ? "it has no intrinsic S or Y data; its capacitance table carries no admittance."
            : "it has no intrinsic S data.";

    /// <summary>The cube of a pulsed set's trap-setting biases (MC-10 R-mc10-4).</summary>
    public const string SettingCube = "Setting";

    /// <summary>The <see cref="SettingCube"/> rows and columns.</summary>
    public static readonly IReadOnlyList<string> SettingBiases = ["Quiescent", "PrePulse"], SettingColumns = ["Vgsi", "Vdsi", "Stated"];

    /// <summary>
    /// A pulsed set's quiescent bias and pre-pulse level re-referenced to intrinsic exactly as its points are (MC-10
    /// R-mc10-4): rows <c>Quiescent</c> and <c>PrePulse</c>, columns <c>Vgsi</c>, <c>Vdsi</c> and <c>Stated</c> — 1 when the
    /// condition states its drain current, 0 when it was taken as zero (the trap step refuses that for a dissipating
    /// bias). NaN for a row the set does not have; null when it has neither.
    /// </summary>
    private static DataCube? Setting(CmcDataSet set, Func<double, double, double, double, (double Vgs, double Vds)>? padDrop,
                                     DcTransfer transfer, bool padNeedsCurrents)
    {
        var c = set.Conditions;
        if (c.Quiescent is null && c.PrePulse is null) return null;
        var values = Enumerable.Repeat(double.NaN, 6).ToArray();
        void Row(int r, double vgs, double vds, double? ig, double? id)
        {
            var one = new NormalisedData { Points = [new BiasPoint(SettingBiases[r], vgs, vds, ig ?? 0, id ?? 0)] };
            var (g, d) = ReReference(set, one, padDrop, transfer, padNeedsCurrents, []);
            (values[3 * r], values[3 * r + 1], values[3 * r + 2]) = (g[0], d[0], id is null ? 0 : 1);
        }
        if (c.Quiescent is { } q) Row(0, q.Vgs, q.Vds, q.Ig, q.Id);
        if (c.PrePulse is { } pp) Row(1, pp.Vgs, pp.Vds, null, pp.Id);
        return new DataCube([new Axis("bias", [0, 1], labels: [.. SettingBiases]), new Axis("column", [0, 1, 2], labels: [.. SettingColumns])],
                            values);
    }

    /// <summary>
    /// R-mc4-4: each point's bias moved from its stated plane to the device plane, then through the network's DC map.
    /// A set at the intrinsic plane is its own answer. A set that carries intrinsic voltages of its own gets the
    /// largest difference reported, in one line.
    /// </summary>
    public static (double[] Vgs, double[] Vds) ReReference(
        CmcDataSet set, NormalisedData data, Func<double, double, double, double, (double Vgs, double Vds)>? padDrop,
        DcTransfer transfer, bool padNeedsCurrents, List<string> notes)
    {
        var c = set.Conditions;
        var plane = c.ReferencePlane ?? ReferencePlane.Probe;
        int n = data.Count;
        double[] vgs = new double[n], vds = new double[n];
        var path = plane == ReferencePlane.Instrument ? c.BiasPathOhms : null;
        bool needs = plane != ReferencePlane.Intrinsic && (transfer.NeedsCurrents || padNeedsCurrents || path is not null);
        int noIg = 0;
        for (int k = 0; k < n; k++)
        {
            var p = data.Points[k];
            if (plane == ReferencePlane.Intrinsic) { vgs[k] = p.Vgs; vds[k] = p.Vds; continue; }
            double ig = p.Ig, id = p.Id;
            if (double.IsNaN(ig)) { ig = 0; if (needs) noIg++; }
            if (double.IsNaN(id))
            {
                if (needs)
                    throw new ModelingException(set.Name, $"point {p.PointId} has no drain current, and the intrinsic voltages need it " +
                                                          "(series resistance between the stated plane and the core).");
                id = 0;
            }
            double g = p.Vgs, dd = p.Vds;
            if (path is not null)
            {
                double vs = path.Source * (ig + id);
                g = g - path.Gate * ig - vs;
                dd = dd - path.Drain * id - vs;
            }
            if (padDrop is not null) (g, dd) = padDrop(g, dd, ig, id);
            (vgs[k], vds[k]) = transfer.Apply(g, dd, ig, id);
        }
        if (noIg == n) notes.Add($"{set.Name}: no gate current in the data; taken as 0 A.");
        else if (noIg > 0)
            notes.Add(c.MeasuredAs == MeasuredConfiguration.CommonGate
                ? $"{set.Name}: {noIg} of {n} point(s) have no gate current — none stated, or Is + Id under " +
                  $"{TerminalConfiguration.GateCurrentResolution * 100:G2} % of the currents it is formed from; taken as 0 A."
                : $"{set.Name}: {noIg} of {n} point(s) have no gate current; taken as 0 A.");

        double worst = double.NaN;
        for (int k = 0; k < n; k++)
        {
            var p = data.Points[k];
            if (double.IsNaN(p.VgsIntrinsic) || double.IsNaN(p.VdsIntrinsic)) continue;
            double dv = Math.Max(Math.Abs(p.VgsIntrinsic - vgs[k]), Math.Abs(p.VdsIntrinsic - vds[k]));
            worst = double.IsNaN(worst) ? dv : Math.Max(worst, dv);
        }
        if (!double.IsNaN(worst))
            notes.Add($"{set.Name}: max |ΔV| {worst.ToString("G3", CultureInfo.InvariantCulture)} V between its intrinsic voltages and the computed ones.");
        return (vgs, vds);
    }

    // ── The cache ─────────────────────────────────────────────────────────────

    /// <summary>Bumped when what an entry holds changes: mc10-1 added the trap-setting biases, mc20-1 the capacitance tables.</summary>
    private const string KeyVersion = "mc20-1";

    private static string SharedKey(string dir, PadsSettings pads, string? netPath, IReadOnlyDictionary<string, double>? values,
                                     (double Lo, double Hi)? band)
    {
        var sb = new StringBuilder(KeyVersion).Append('\n');
        sb.Append(CmcExtrinsic.ToJson(pads).ToJsonString()).Append('\n');
        foreach (string? src in new[] { pads.Open, pads.Short, pads.Gate, pads.Drain })
            if (src is not null) sb.Append(FileHash(DataImport.ResolveSource(dir, src))).Append('\n');
        if (netPath is not null) sb.Append(FileHash(netPath)).Append('\n');
        if (values is not null)
            foreach (var (k, v) in values.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                sb.Append(k).Append('=').Append(v.ToString("R", CultureInfo.InvariantCulture)).Append('\n');
        if (band is { } b) sb.Append(b.Lo.ToString("R", CultureInfo.InvariantCulture)).Append(' ').Append(b.Hi.ToString("R", CultureInfo.InvariantCulture));
        return sb.ToString();
    }

    private static string FileHash(string path) =>
        File.Exists(path) ? Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))) : "missing";

    /// <summary>The set's own part: its conditions and exclusions as the .cmc writes them, and its data's bytes.</summary>
    private static string Key(string shared, CmcDocument doc, CmcDataSet set, NormalisedData data)
    {
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        h.AppendData(Encoding.UTF8.GetBytes(shared));
        h.AppendData(CmcFile.SetBytes(doc with { Kind = CmcKind.Active }, set));
        using (var m = new MemoryStream())
        {
            DataSetExporter.ExportNpy(data.ToDataSet(), m);
            h.AppendData(m.ToArray());
        }
        return Convert.ToHexStringLower(h.GetHashAndReset())[..32];
    }

    private static DataSet? TryRead(string file)
    {
        try { return DataSetImporter.Import(file).DataSet; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or ArgumentException)
        { return null; }   // a damaged entry is a cache that is not there; it is derived and is recomputed
    }

    /// <summary>Writes each new entry beside its final name and renames it in, then removes entries no set uses now.</summary>
    private static void Write(string folder, IReadOnlyDictionary<string, DataSet> fresh, IReadOnlySet<string> keep)
    {
        Directory.CreateDirectory(folder);
        foreach (var (key, ds) in fresh)
        {
            string target = Path.Combine(folder, key + ".npy");
            string tmp = target + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
            try
            {
                using (var fs = File.Create(tmp)) DataSetExporter.ExportNpy(ds, fs);
                File.Move(tmp, target, overwrite: true);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
        foreach (string file in Directory.EnumerateFiles(folder, "*.npy"))
            if (!keep.Contains(Path.GetFileNameWithoutExtension(file)))
                try { File.Delete(file); } catch (IOException) { }
    }

    private static void AttachNotes(DataSet ds, IReadOnlyList<string> notes)
    {
        if (notes.Count == 0) return;
        ds.Add("Notes", new DataCube([new Axis("note", [.. Enumerable.Range(0, notes.Count).Select(i => (double)i)], labels: [.. notes])],
                                     new double[notes.Count]));
    }

    private static IEnumerable<string> NotesOf(DataSet ds) =>
        ds.Contains("Notes") ? ds["Notes"].Axes[0].Labels ?? [] : [];
}
