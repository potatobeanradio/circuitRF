using System.Globalization;
using System.Numerics;
using CircuitRF.Core;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Core.Devices.External;
using CircuitRF.Core.Elaboration;
using CircuitRF.Diagnostics;
using CircuitRF.Engine.Em3d;
using CircuitRF.Engine.HarmonicBalance;
using RfCore.Data;

namespace CircuitRF.Engine;

/// <summary>
/// Device limits and model ranges, checked on a converged solution (never inside Newton): one pass after each DC, HB,
/// transient and envelope point, beside <see cref="WireTemperatureCubes"/>.
///
/// <para><b>What it reads.</b> Each analysis puts the voltages of <see cref="Nodes"/> on a time grid — DC one sample, HB its
/// spectrum synthesised at least 16 samples a cycle of the top harmonic, transient every accepted step, envelope every step's
/// carrier period — and hands them over in blocks (<see cref="Add"/>). Voltages are node differences. A pin's current is the
/// conduction current the cell's nonlinear devices draw through it: their port currents summed at the pin's net (KCL), or at
/// the device nets a chain of the cell's resistors and inductors joins it to. <c>Pdiss</c> is Σ v·i over the devices' ports
/// (thermal ports out), averaged; <c>Tj</c> the device's own temperature plus the rise on its thermal node, if it has one.
/// Each composed core's samples are also checked against its training domain (<see cref="ComposedCoreModel.DomainExcursion"/>).</para>
///
/// <para><b>What it writes.</b> <c>LimitPeak</c> and <c>LimitMargin</c> on the axis <c>limit</c>, labelled
/// <c>&lt;instance&gt;:&lt;key&gt;</c>, only when the netlist has limits, so every other DataSet is unchanged; NaN at a point
/// that did not converge. A limit exceeded and a model run outside its data are warned once per run per instance and key,
/// through the netlist's keyed channel, the first sweep point winning. A netlist with neither limits nor a composed core
/// with a domain costs nothing: <see cref="For"/> is null.</para>
/// </summary>
public sealed class LimitCheck
{
    public const string PeakCube = "LimitPeak", MarginCube = "LimitMargin", AxisName = "limit";

    /// <summary>A sample farther outside a training domain than this fraction of its extent counts as outside.</summary>
    public const double DomainTolerance = 0.01;

    private sealed class Device
    {
        public required ElaboratedComponent Ec;
        public required int[] Plus, Minus;       // per port: row of its node, −1 for ground
        public required bool[] Electrical;       // per port: counts toward Pdiss
        public int Thermal = -1;                 // row of its thermal node, −1 for none
        public double DeviceC;
    }

    private sealed class Inst
    {
        public required LimitedInstance L;
        public required Device[] Devices;
        public required int[][] PinNets;         // per pin: the device nets its current is summed at
        public required double[] Peak;           // per limit (Pdiss: the weighted sum)
        public bool NeedsDevices;
        public bool Refused;
    }

    private sealed class CoreCheck
    {
        public required ComposedCoreModel Core;
        public required string Path;
        public required int[] Plus, Minus;
        // Per part (0 the currents, 1 the charges), per input: the farthest past each edge, and the weight of samples outside.
        public required double[][] Hi, Lo;
        public double[] Outside = new double[2];
    }

    private static readonly DomainPart[] Parts = [DomainPart.Currents, DomainPart.Charges];

    /// <summary>The parts a sample is checked against: both in a waveform; the currents alone at a DC operating point,
    /// which no charge enters.</summary>
    private DomainPart _checked = DomainPart.Both;

    private readonly ElaboratedNetlist _nl;
    private readonly Inst[] _inst;
    private readonly CoreCheck[] _cores;
    private readonly Dictionary<int, int> _row = [];
    private double _weight;

    /// <summary>The nodes a run samples, in the order <see cref="Add"/> takes their rows.</summary>
    public int[] Nodes { get; }

    /// <summary>The checker for <paramref name="nl"/>, or null when it has no limits and no composed core with a domain.</summary>
    public static LimitCheck? For(ElaboratedNetlist nl)
        => nl.Limited.Count > 0 || nl.Components.Any(c => c.Model is ComposedCoreModel { HasDomain: true }) ? new LimitCheck(nl) : null;

    /// <summary>The nodes a run records for <paramref name="nl"/>; empty when nothing is checked.</summary>
    public static int[] Rows(ElaboratedNetlist nl) => For(nl)?.Nodes ?? [];

    private LimitCheck(ElaboratedNetlist nl)
    {
        _nl = nl;
        var nodes = new List<int>();
        int Row(int node)
        {
            if (node <= 0) return -1;
            if (!_row.TryGetValue(node, out int r)) { r = _row[node] = nodes.Count; nodes.Add(node); }
            return r;
        }
        Device Dev(ElaboratedComponent ec)
        {
            int P = ec.Model.PortCount;
            var d = new Device
            {
                Ec = ec, Plus = new int[P], Minus = new int[P], Electrical = new bool[P],
                DeviceC = Temperature.ResolveDeviceC(ec.Parameters, nl.AmbientC),
            };
            var thermal = ec.Model is ExternalDeviceModel ed
                ? ed.Descriptor.Nodes.Where(n => n.QuantityKind == NodeQuantityKind.Thermal).Select(n => n.Index).ToHashSet()
                : [];
            for (int p = 0; p < P; p++)
            {
                d.Plus[p] = Row(Node(ec, 2 * p));
                d.Minus[p] = Row(Node(ec, 2 * p + 1));
                d.Electrical[p] = ec.Model is ComposedCoreModel ? p < 2 : !thermal.Contains(p);
            }
            if (ec.Model is ComposedCoreModel { HasThermalNode: true } cc) d.Thermal = d.Plus[cc.ThermalPort];
            else if (thermal.Count > 0) d.Thermal = d.Plus[thermal.Min()];
            return d;
        }

        _inst = [.. nl.Limited.Select(l =>
        {
            string under = l.Path + ".";
            var devices = nl.Components.Where(c => c.IsNonlinear && c.InstancePath.StartsWith(under, StringComparison.Ordinal))
                                       .Select(Dev).ToArray();
            foreach (int n in l.Nodes) Row(n);
            return new Inst
            {
                L = l, Devices = devices,
                PinNets = [.. l.Nodes.Select(n => PinNets(nl, l, n, devices))],
                Peak = [.. l.Limits.Select(x => x.Quantity == LimitQuantity.Power ? 0.0 : x.IsMax ? double.NegativeInfinity : double.PositiveInfinity)],
                NeedsDevices = l.Limits.Any(x => x.Quantity != LimitQuantity.Voltage),
            };
        })];

        _cores = [.. nl.Components.Where(c => c.Model is ComposedCoreModel { HasDomain: true }).Select(ec =>
        {
            var core = (ComposedCoreModel)ec.Model;
            var d = Dev(ec);
            int w = core.DomainInputs.Count;
            return new CoreCheck
            {
                Core = core, Path = core.Label.Length > 0 ? core.Label : ec.InstancePath, Plus = d.Plus, Minus = d.Minus,
                Hi = [[.. Enumerable.Repeat(double.NegativeInfinity, w)], [.. Enumerable.Repeat(double.NegativeInfinity, w)]],
                Lo = [[.. Enumerable.Repeat(double.PositiveInfinity, w)], [.. Enumerable.Repeat(double.PositiveInfinity, w)]],
            };
        })];
        Nodes = [.. nodes];
    }

    private static int Node(ElaboratedComponent ec, int k) => ec.Nodes.Length > k ? ec.Nodes[k] : 0;

    /// <summary>
    /// The nets a pin's conduction current is summed at: the pin's own when a device of the cell touches it, else every device
    /// net a chain of the cell's own resistors and inductors reaches from it (an extrinsic Rd, a lead inductance), stopping at
    /// ground, at the other pins and at the first device net.
    /// </summary>
    private static int[] PinNets(ElaboratedNetlist nl, LimitedInstance l, int pin, Device[] devices)
    {
        var deviceNets = devices.SelectMany(d => d.Ec.Nodes).Where(n => n > 0).ToHashSet();
        if (pin <= 0 || deviceNets.Contains(pin)) return pin > 0 ? [pin] : [];
        string under = l.Path + ".";
        var series = nl.Components.Where(c => c.Model is ResistorModel or InductorModel && c.Nodes.Length == 2
                                              && c.InstancePath.StartsWith(under, StringComparison.Ordinal)).ToArray();
        var found = new List<int>();
        var seen = new HashSet<int> { pin };
        var queue = new Queue<int>([pin]);
        while (queue.Count > 0)
        {
            int n = queue.Dequeue();
            foreach (var c in series)
            {
                int other = c.Nodes[0] == n ? c.Nodes[1] : c.Nodes[1] == n ? c.Nodes[0] : -1;
                if (other <= 0 || l.Nodes.Contains(other) || !seen.Add(other)) continue;
                if (deviceNets.Contains(other)) found.Add(other); else queue.Enqueue(other);
            }
        }
        return [.. found];
    }

    // ── samples ──────────────────────────────────────────────────────────────

    /// <summary>A DC operating point: node <c>i + 1</c>'s voltage at <paramref name="nodeVoltages"/>[i].</summary>
    public LimitCheck AddDc(double[] nodeVoltages)
    {
        _checked = DomainPart.Currents;
        return Add([.. Nodes.Select(n => new[] { n - 1 < nodeVoltages.Length ? nodeVoltages[n - 1] : 0.0 })], 1);
    }

    /// <summary>
    /// One spectrum per node on a time grid: <paramref name="at"/>(node, m) is product m's phasor, <paramref name="synthesize"/>
    /// fills the samples from it (product 0 made real first).
    /// </summary>
    public LimitCheck AddSpectrum(int products, Func<int, int, Complex> at, int samples, Action<Complex[], double[]> synthesize)
    {
        var v = new double[Nodes.Length][];
        var x = new Complex[products];
        for (int r = 0; r < Nodes.Length; r++)
        {
            for (int m = 0; m < products; m++) x[m] = at(Nodes[r], m);
            x[0] = new Complex(x[0].Real, 0);
            synthesize(x, v[r] = new double[samples]);
        }
        return Add(v, samples);
    }

    /// <summary>The grid a one-tone spectrum of harmonics 0…<paramref name="k"/> is synthesised on: at least 128 samples and 16
    /// a cycle of the top harmonic, where a component at harmonic k reads low by at most 1 − cos(πk/N).</summary>
    public static int OneToneSamples(int k) => Math.Max(128, HbFft.GridSize(k, 4));

    /// <summary>The one-tone synthesis (<see cref="HbFft.Inverse"/>).</summary>
    public static Action<Complex[], double[]> OneTone(int k) => (x, t) => HbFft.Inverse(x, k, t);

    /// <summary>A transient record: <paramref name="v"/>[step][row] at <paramref name="time"/>[step], each step weighted by
    /// the time it stands for (half of each interval beside it), so <c>Pdiss</c> is a time average.</summary>
    public LimitCheck AddRecord(double[] time, double[][] v)
    {
        int n = time.Length;
        if (n == 0) return this;
        var w = new double[n];
        for (int k = 0; k < n; k++)
            w[k] = n == 1 ? 1.0 : 0.5 * (time[Math.Min(k + 1, n - 1)] - time[Math.Max(k - 1, 0)]);
        return Add([.. Enumerable.Range(0, Nodes.Length).Select(r => v.Select(s => s[r]).ToArray())], n, w);
    }

    /// <summary>
    /// One block of samples: <paramref name="v"/>[row][t] for each of <see cref="Nodes"/>, weighted by
    /// <paramref name="weights"/> (equal when null) in the averages and the share of samples outside a domain.
    /// </summary>
    public LimitCheck Add(double[][] v, int count, double[]? weights = null)
    {
        double V(int row, int t) => row < 0 ? 0.0 : v[row][t];
        double W(int t) => weights?[t] ?? 1.0;
        for (int t = 0; t < count; t++) _weight += W(t);

        foreach (var inst in _inst)
        {
            var lim = inst.L.Limits;
            for (int k = 0; k < lim.Count; k++)
                if (lim[k].Quantity == LimitQuantity.Voltage)
                {
                    int a = RowOf(inst.L.Nodes[lim[k].PinA]), b = RowOf(inst.L.Nodes[lim[k].PinB]);
                    for (int t = 0; t < count; t++) Extreme(inst, k, V(a, t) - V(b, t));
                }
            if (!inst.NeedsDevices || inst.Refused) continue;

            var current = new double[inst.L.Pins.Count, count];
            var power = new double[count];
            var tj = new double[count];
            Array.Fill(tj, double.NegativeInfinity);
            foreach (var d in inst.Devices)
            {
                int P = d.Plus.Length;
                var pv = new double[count][];
                for (int t = 0; t < count; t++)
                {
                    pv[t] = new double[P];
                    for (int p = 0; p < P; p++) pv[t][p] = V(d.Plus[p], t) - V(d.Minus[p], t);
                }
                IReadOnlyList<NonlinearResult> res;
                try { using (ChargeReading.NotRead()) res = d.Ec.EvaluateBatch(pv); }
                catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
                {
                    inst.Refused = true;
                    _nl.AddWarningOnce($"limits.not-checked:{inst.L.Path}",
                        NotChecked($"{inst.L.Path} ({inst.L.Cell})", $"its device {d.Ec.InstancePath} did not evaluate at the solution ({ex.Message})").Render());
                    break;
                }
                for (int t = 0; t < count; t++)
                {
                    var i = res[t].I;
                    for (int p = 0; p < P; p++)
                    {
                        if (d.Electrical[p]) power[t] += pv[t][p] * i[p];
                        for (int pin = 0; pin < inst.PinNets.Length; pin++)
                            foreach (int n in inst.PinNets[pin])
                                current[pin, t] += i[p] * ((Node(d.Ec, 2 * p) == n ? 1 : 0) - (Node(d.Ec, 2 * p + 1) == n ? 1 : 0));
                    }
                    tj[t] = Math.Max(tj[t], d.DeviceC + (d.Thermal >= 0 ? V(d.Thermal, t) : 0.0));
                }
            }
            if (inst.Refused) continue;
            for (int k = 0; k < lim.Count; k++)
                for (int t = 0; t < count; t++)
                    switch (lim[k].Quantity)
                    {
                        case LimitQuantity.Current:     Extreme(inst, k, current[lim[k].PinA, t]); break;
                        case LimitQuantity.Temperature: Extreme(inst, k, tj[t]); break;
                        case LimitQuantity.Power:       inst.Peak[k] += W(t) * power[t]; break;
                    }
        }

        Span<double> pvs = stackalloc double[16];
        foreach (var c in _cores)
        {
            int P = c.Plus.Length, w = c.Hi[0].Length;
            var x = new double[Math.Max(w, 8)];
            for (int t = 0; t < count; t++)
            {
                for (int p = 0; p < P; p++) pvs[p] = V(c.Plus[p], t) - V(c.Minus[p], t);
                var outside = c.Core.DomainExcursion(pvs[..P], x, DomainTolerance, _checked);
                for (int j = 0; j < 2; j++)
                {
                    if ((outside & Parts[j]) == 0) continue;
                    var bounds = c.Core.DomainBounds(Parts[j]);
                    c.Outside[j] += W(t);
                    for (int k = 0; k < w; k++)
                    {
                        c.Hi[j][k] = Math.Max(c.Hi[j][k], x[k] - bounds[k].Hi);
                        c.Lo[j][k] = Math.Min(c.Lo[j][k], x[k] - bounds[k].Lo);
                    }
                }
            }
        }
        return this;
    }

    private int RowOf(int node) => node > 0 ? _row[node] : -1;

    private static void Extreme(Inst inst, int k, double value)
        => inst.Peak[k] = inst.L.Limits[k].IsMax ? Math.Max(inst.Peak[k], value) : Math.Min(inst.Peak[k], value);

    // ── the result ───────────────────────────────────────────────────────────

    /// <summary>
    /// Adds the two cubes (when the netlist has limits) and raises the warnings. <paramref name="analysis"/> names the run
    /// (<c>HB</c>, <c>transient 'T1'</c>); <paramref name="span"/> what the share of samples outside a domain is of
    /// (<c>the period</c>, <c>the record</c>), empty for one operating point.
    /// </summary>
    public void Finish(DataSet ds, bool converged, string analysis, string span)
    {
        // ponytail: the sweep point is the drive text the sweep puts on the wBond-named WireThermal session; give that field a
        // neutral name when it gets a third user.
        string where = _nl.WireThermal?.Drive is { } d ? $"at {d}" : "at this point";
        var labels = new List<string>();
        var peaks = new List<double>();
        var margins = new List<double>();
        foreach (var inst in _inst)
            for (int k = 0; k < inst.L.Limits.Count; k++)
            {
                var lim = inst.L.Limits[k];
                double peak = !converged || _weight == 0 || inst.Refused && lim.Quantity != LimitQuantity.Voltage ? double.NaN
                            : lim.Quantity == LimitQuantity.Power ? inst.Peak[k] / _weight : inst.Peak[k];
                double margin = lim.IsMax ? lim.Value - peak : peak - lim.Value;
                labels.Add($"{inst.L.Path}:{lim.Key}");
                peaks.Add(peak);
                margins.Add(margin);
                if (margin < 0)
                    _nl.AddWarningOnce($"limits.exceeded:{inst.L.Path}:{lim.Key}",
                        Exceeded($"{inst.L.Path} ({inst.L.Cell})", lim, peak, margin, analysis, where).Render());
            }

        if (converged)
            foreach (var c in _cores)
                for (int j = 0; j < 2; j++)
                {
                    if (c.Outside[j] <= 0) continue;
                    var names = c.Core.DomainInputs;
                    var bounds = c.Core.DomainBounds(Parts[j]);
                    string Range(IReadOnlyList<(double Lo, double Hi)> b, int k) =>
                        $"{Pretty(names[k])} {Value(b[k].Lo, InputUnit(names[k]))} to {Value(b[k].Hi, InputUnit(names[k]))}";
                    var over = new List<int>();
                    var reach = new List<string>();
                    // the inputs that went past their range, each with its range and its worst value; vgs and vds when only
                    // the polygon was left
                    for (int k = 0; k < names.Count; k++)
                    {
                        if (double.IsInfinity(bounds[k].Lo)) continue;
                        double span1 = DomainTolerance * (bounds[k].Hi - bounds[k].Lo);
                        double worst = c.Hi[j][k] > span1 ? bounds[k].Hi + c.Hi[j][k] : c.Lo[j][k] < -span1 ? bounds[k].Lo + c.Lo[j][k] : double.NaN;
                        if (double.IsNaN(worst)) continue;
                        over.Add(k);
                        reach.Add($"{Pretty(names[k])} {Value(worst, InputUnit(names[k]))}");
                    }
                    if (over.Count == 0) over.AddRange([0, 1]);
                    string share = span.Length == 0 ? "" :
                        $" for {(100 * c.Outside[j] / _weight).ToString("G2", CultureInfo.InvariantCulture)} % of {span}";
                    string who = $"{c.Path} ({Path.GetFileName(c.Core.Loaded.Path)})";
                    string ranges = string.Join(", ", over.Select(k => Range(bounds, k)));
                    // A model whose currents and charges were trained on different data says which part left its data, and
                    // the other part's range beside it: the currents of DC I–V, the charges of S-parameters, often narrower.
                    var other = c.Core.DomainBounds(Parts[1 - j]);
                    bool named = c.Core.DomainParts == DomainPart.Both && over.Any(k => other[k] != bounds[k]);
                    string reached = reach.Count > 0 ? string.Join(" and ", reach) : "outside its (vgs, vds) polygon";
                    var warning = named
                        ? OutsidePartDomain(who, j == 0 ? "currents" : "charges", ranges, j == 0 ? "charges" : "currents",
                                            string.Join(", ", over.Select(k => Range(other, k))), analysis, reached, share, where)
                        : OutsideDomain(who, ranges, analysis, reached, share, where);
                    _nl.AddWarningOnce($"limits.outside-domain:{c.Path}:{(named ? Parts[j].ToString() : "")}", warning.Render());
                }

        if (labels.Count == 0) return;
        var axis = new Axis(AxisName, [.. Enumerable.Range(0, labels.Count).Select(i => (double)i)], "", [.. labels]);
        ds.Add(PeakCube, new DataCube([axis], [.. peaks]));
        ds.Add(MarginCube, new DataCube([new Axis(AxisName, axis.Values, "", [.. labels])], [.. margins]));
    }

    private static string Pretty(string input) => input switch { "vgs" => "Vgs", "vds" => "Vds", _ => input };
    private static string InputUnit(string input) => input is ComposedCoreProgram.T or ComposedCoreProgram.Tamb ? "°C" : "V";

    /// <summary>A value with its unit, in engineering notation (°C plain).</summary>
    public static string Value(double v, string unit)
        => unit == "°C" ? $"{v.ToString("0.###", CultureInfo.InvariantCulture)} °C" : Em3dStaticResult.Eng(v, unit);

    // ── the warnings ─────────────────────────────────────────────────────────

    public static Diagnostic Exceeded(string who, DeviceLimit lim, double peak, double margin, string analysis, string where)
        => Diagnostic.Create("limits.exceeded", DiagnosticSeverity.Warning,
            "{who}: {quantity} reaches {peak}; its limit {key} is {limit} (margin {margin}), in {analysis} {where}.",
            ("who", who), ("quantity", lim.Name), ("peak", Value(peak, lim.Unit)), ("key", lim.Key),
            ("limit", Value(lim.Value, lim.Unit)), ("margin", Value(margin, lim.Unit)), ("analysis", analysis), ("where", where));

    public static Diagnostic OutsideDomain(string who, string over, string analysis, string reach, string share, string where)
        => Diagnostic.Create("limits.outside-domain", DiagnosticSeverity.Warning,
            "{who} is characterised over {over}; {analysis} reaches {reach}{share} {where}. Outside its data the model is " +
            "continued in a straight line.",
            ("who", who), ("over", over), ("analysis", analysis), ("reach", reach), ("share", share), ("where", where));

    public static Diagnostic OutsidePartDomain(string who, string part, string over, string otherPart, string otherOver,
                                               string analysis, string reach, string share, string where)
        => Diagnostic.Create("limits.outside-domain", DiagnosticSeverity.Warning,
            "{who}: its {part} are characterised over {over} (its {other} over {otherOver}); {analysis} reaches {reach}{share} " +
            "{where}. Outside their data they are continued in a straight line.",
            ("who", who), ("part", part), ("over", over), ("other", otherPart), ("otherOver", otherOver), ("analysis", analysis),
            ("reach", reach), ("share", share), ("where", where));

    public static Diagnostic NotChecked(string who, string why)
        => Diagnostic.Create("limits.not-checked", DiagnosticSeverity.Warning,
            "{who}: device limits are not checked — {why}.", ("who", who), ("why", why));

    // ── the CLI summary ──────────────────────────────────────────────────────

    /// <summary>
    /// One line from a run's <c>LimitMargin</c> and <c>LimitPeak</c> (over every sweep point): how many limits were exceeded
    /// anywhere and the worst, or that all held and the least margin. Null when the result has no limits.
    /// </summary>
    public static string? Summary(DataCube? margin, DataCube? peakCube)
    {
        if (margin is null || peakCube is null) return null;
        var peak = peakCube.RealValues;
        var m = margin.RealValues;
        var labels = margin.Axes[^1].Labels ?? [];
        int nl = labels.Length, points = nl == 0 ? 0 : m.Length / nl;
        int worst = -1, exceeded = 0;
        for (int j = 0; j < nl; j++)
        {
            bool over = false;
            for (int p = 0; p < points; p++)
            {
                int i = p * nl + j;
                if (double.IsNaN(m[i])) continue;
                over |= m[i] < 0;
                if (worst < 0 || m[i] < m[worst]) worst = i;
            }
            if (over) exceeded++;
        }
        if (worst < 0) return $"limits: {nl} not checked (no converged point)";
        string label = labels[worst % nl];
        string key = label[(label.LastIndexOf(':') + 1)..];
        string unit = char.ToUpperInvariant(key[0]) switch { 'V' => "V", 'I' => "A", 'P' => "W", _ => "°C" };
        bool isMax = key.EndsWith("max", StringComparison.OrdinalIgnoreCase);
        double limit = isMax ? peak[worst] + m[worst] : peak[worst] - m[worst];
        string at = "";
        int rest = worst / nl;
        for (int a = margin.Axes.Count - 2; a >= 0; a--)
        {
            var ax = margin.Axes[a];
            int idx = rest % ax.Values.Length;
            rest /= ax.Values.Length;
            string v = ax.Labels is { } l ? l[idx] : $"{ax.Values[idx].ToString("G4", CultureInfo.InvariantCulture)} {ax.Unit}".Trim();
            at = $" {ax.Name} = {v}" + (at.Length > 0 ? "," + at : "");
        }
        string place = at.Length > 0 ? " at" + at : "";
        string who = label[..label.LastIndexOf(':')] + " " + key;
        return exceeded > 0
            ? $"limits: {exceeded} of {nl} exceeded; worst {who} {Value(peak[worst], unit)} against {Value(limit, unit)} " +
              $"(margin {Value(m[worst], unit)}){place}"
            : $"limits: {nl} checked, all within; least margin {who} {Value(m[worst], unit)}{place}";
    }
}
