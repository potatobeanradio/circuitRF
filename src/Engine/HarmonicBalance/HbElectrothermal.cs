using System.Globalization;
using System.Numerics;
using CircuitRF.Core;
using CircuitRF.Core.Design;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Core.Devices.External;
using CircuitRF.Core.Elaboration;
using CircuitRF.Diagnostics;
using RfCore.Data;
using RfCore.Export;

namespace CircuitRF.Engine.HarmonicBalance;

/// <summary>
/// The electrothermal loop's request, from an HB directive's <c>ThermalDevices</c>, <c>Rth</c>, <c>ThermalTol</c>,
/// <c>ThermalMaxIter</c> and <c>ThermalDamping</c>. <see cref="Rth"/> is the matrix as written; a file's (<see cref="RthFile"/>)
/// is read at run time, against the design's own folder, by source (<see cref="Sources"/>).
/// </summary>
public sealed record HbElectrothermalRequest(
    string Analysis, string[] Devices, double[,]? Rth, string? RthFile, string[]? Sources,
    double Tol, int MaxIter, double Damping);

/// <summary>A refusal of the electrothermal loop's keys, carrying its <see cref="Diagnostic"/>.</summary>
public sealed class HbElectrothermalException(Diagnostic diagnostic) : InvalidOperationException(diagnostic.Render())
{
    public Diagnostic Diagnostic { get; } = diagnostic;
}

/// <summary>
/// The electrothermal loop around single-tone harmonic balance (docs/user/src/reference/thermal.md#electrothermal-loop): an
/// outer fixed point T ← T + α(G(T) − T), G_i = T_base,i + Σ_j R̃_ij·P_j, each iteration a warm-started HB solve of the design
/// re-elaborated with each device at its own temperature plus its rise (<see cref="Elaborator.DeviceRiseC"/>). P_i is the
/// device's time-averaged dissipation at the converged point; R̃ is Rth with the diagonal of a device that heats itself in
/// its own model set to 0 (its own thermal node already carries that rise).
/// </summary>
public static class HbElectrothermal
{
    internal const double SelfRiseFloorK = 1e-6;

    /// <summary>The request a directive states, or null for none; every malformed key refused by name.</summary>
    internal static HbElectrothermalRequest? Request(HarmonicBalanceAnalysis hba, int tones, Func<string, double, double> num)
    {
        if (hba.ThermalDevices.Trim().Length == 0) return null;
        string a = hba.Name;
        if (tones > 1) throw new HbElectrothermalException(HbElectrothermalDiagnostics.MultiTone(a));

        double Setting(string key, string expr, double dflt, Func<double, bool> ok, string rule)
        {
            if (expr.Trim().Length == 0) return dflt;
            double v = num(expr, double.NaN);
            if (!double.IsFinite(v) || !ok(v)) throw new HbElectrothermalException(HbElectrothermalDiagnostics.BadSetting(a, key, expr.Trim(), rule));
            return v;
        }
        double tol = Setting("ThermalTol", hba.ThermalTolExpr, 0.1, v => v > 0, "above 0 K");
        int maxIter = (int)Setting("ThermalMaxIter", hba.ThermalMaxIterExpr, 20, v => v >= 1 && v == Math.Round(v), "a whole number of at least 1");
        double damping = Setting("ThermalDamping", hba.ThermalDampingExpr, 1, v => v > 0 && v <= 1, "in (0, 1]");

        string[] tokens = hba.ThermalDevices.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        string rth = hba.ThermalRthExpr.Trim().Trim('"');
        if (rth.EndsWith(".npy", StringComparison.OrdinalIgnoreCase))
        {
            var pairs = tokens.Select(t => t.Split('=', 2)).ToArray();
            if (pairs.Any(p => p.Length != 2 || p[0].Length == 0 || p[1].Length == 0))
                throw new HbElectrothermalException(HbElectrothermalDiagnostics.RthFile(a, rth,
                    "with a thermal result, ThermalDevices names each device with its heat source, as device=source pairs (X1=F1 X2=F2)."));
            return new(a, [.. pairs.Select(p => p[0])], null, rth, [.. pairs.Select(p => p[1])], tol, maxIter, damping);
        }

        int n = tokens.Length;
        var rows = rth.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                      .Select(r => r.Split([' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries).Select(x => num(x, double.NaN)).ToArray())
                      .ToArray();
        double[,] m = new double[n, n];
        if (rows.Length == 1 && rows[0].Length == n)
            for (int i = 0; i < n; i++) m[i, i] = rows[0][i];
        else if (rows.Length == n && rows.All(r => r.Length == n))
            for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) m[i, j] = rows[i][j];
        else
            throw new HbElectrothermalException(HbElectrothermalDiagnostics.RthShape(a, n,
                rows.Length == 0 ? "empty" : $"{rows.Length} row(s) of {string.Join("/", rows.Select(r => r.Length).Distinct())}"));
        Check(a, m);
        return new(a, tokens, m, null, null, tol, maxIter, damping);
    }

    private static void Check(string analysis, double[,] m)
    {
        for (int i = 0; i < m.GetLength(0); i++)
            for (int j = 0; j < m.GetLength(1); j++)
                if (!double.IsFinite(m[i, j]) || (i == j ? m[i, j] <= 0 : m[i, j] < 0))
                    throw new HbElectrothermalException(HbElectrothermalDiagnostics.RthInvalid(analysis, i + 1, j + 1,
                        m[i, j].ToString("G6", CultureInfo.InvariantCulture)));
    }

    /// <summary>The request's matrix in °C/W: as written, or read from its thermal result (the <c>smallsignal</c> group's
    /// <c>Rth</c>, by source name, divided by <c>Rth:Symmetry</c>). A relative file is read against <paramref name="baseDir"/>.</summary>
    public static double[,] Matrix(HbElectrothermalRequest r, string? baseDir)
    {
        if (r.Rth is not null) return r.Rth;
        string path = Path.IsPathRooted(r.RthFile!) || baseDir is null ? r.RthFile! : Path.Combine(baseDir, r.RthFile!);
        HbElectrothermalException Refuse(string why) => new(HbElectrothermalDiagnostics.RthFile(r.Analysis, r.RthFile!, why));
        DataSet ds;
        try { ds = DataSetImporter.Import(path).DataSet; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        { throw Refuse(ex.Message); }
        const string group = "smallsignal";
        if (!ds.ContainsGroup(group) || !ds.CubesIn(group).TryGetValue("Rth", out var cube) || cube.Rank != 2)
            throw Refuse("it holds no Rth matrix; run the thermal setup with an Rth request.");
        if (!ds.CubesIn(group).TryGetValue("Rth:Symmetry", out var sym) || sym.RealValues is not [var s] || !(s >= 1))
            throw Refuse("it does not say what symmetry its Rth was modelled under (Rth:Symmetry); re-run the thermal setup.");
        string[] names = cube.Axes[1].Labels ?? [];
        int[] at = [.. r.Sources!.Select(src => Array.IndexOf(names, src))];
        if (Array.IndexOf(at, -1) is int miss and >= 0)
            throw Refuse($"it has no heat source '{r.Sources![miss]}'; it holds {string.Join(", ", names)}.");
        var flat = cube.RealValues;
        int n = at.Length, w = names.Length;
        var m = new double[n, n];
        for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) m[i, j] = flat[at[i] * w + at[j]] / s;
        Check(r.Analysis, m);
        return m;
    }

    /// <summary>Whether <paramref name="ec"/> sits at or under <paramref name="path"/>.</summary>
    private static bool Under(ElaboratedComponent ec, string path)
        => ec.InstancePath == path || ec.InstancePath.StartsWith(path + ".", StringComparison.Ordinal);

    /// <summary>The nonlinear components each device path holds.</summary>
    private static List<ElaboratedComponent>[] Parts(string[] devices, ElaboratedNetlist nl)
        => [.. devices.Select(d => nl.NonlinearComponents.Select(i => nl.Components[i]).Where(ec => Under(ec, d)).ToList())];

    /// <summary>The request's refusals against a design — what <c>check</c> asks and the run asks first. Null when it can run.</summary>
    public static Diagnostic? Validate(HbElectrothermalRequest r, ElaboratedNetlist nl, string? baseDir)
    {
        try { Matrix(r, baseDir); }
        catch (HbElectrothermalException ex) { return ex.Diagnostic; }
        var parts = Parts(r.Devices, nl);
        for (int i = 0; i < r.Devices.Length; i++)
        {
            if (!nl.Components.Any(ec => Under(ec, r.Devices[i]))) return HbElectrothermalDiagnostics.UnknownDevice(r.Analysis, r.Devices[i]);
            if (parts[i].Count == 0) return HbElectrothermalDiagnostics.NoDissipation(r.Analysis, r.Devices[i]);
            foreach (var ec in parts[i])
                if (WiredAbsolutePin(ec, nl) is { } net) return HbElectrothermalDiagnostics.WiredThermalPin(r.Analysis, ec.InstancePath, net);
        }
        return null;
    }

    /// <summary>The net of an absolute-temperature (convention-A) thermal pin of <paramref name="ec"/> that the design wires to
    /// its own network, or null: the pin's net reaches another component than a hold, and the device's own network does not
    /// hold it.</summary>
    private static string? WiredAbsolutePin(ElaboratedComponent ec, ElaboratedNetlist nl)
    {
        if (ec.Model is not ExternalDeviceModel ed) return null;
        var pins = ed.Descriptor.Nodes.Where(n => n.External && n.QuantityKind == NodeQuantityKind.Thermal)
                     .Select(n => ec.Nodes.Length > 2 * n.Index ? ec.Nodes[2 * n.Index] : 0).Where(net => net > 0).ToList();
        if (pins.Count == 0) return null;
        Dictionary<int, double> held;
        try { held = ExternalThermalPaths.HeldByDevice(ec, ed, ec.Evaluate(new PortVoltages(new double[ec.Model.PortCount]), ControlCurrents.Empty).Dg); }
        catch { return null; }   // refused the point: nothing learned, so nothing refused
        foreach (int net in pins)
        {
            if (held.TryGetValue(net, out double g) && g > 1.0 / Temperature.ImplausibleThermalResistanceCPerW) continue;
            if (nl.Components.Any(c => !ReferenceEquals(c, ec) && !IsHold(c) && c.Nodes.Contains(net)))
                return net < nl.Nodes.Count ? nl.Nodes.NameOf(net) : $"node {net}";
        }
        return null;
    }

    private static bool IsHold(ElaboratedComponent c) => c.InstancePath.StartsWith("__ambient__", StringComparison.Ordinal);

    /// <summary>
    /// Each device's time-averaged dissipation, W, at a converged single-tone point: over its nonlinear parts' electrical
    /// ports, V₀I₀ + ½ Σ_k Re(V_k·conj I_k) on peak phasors. State ports (a composed core's trap, dispersion and thermal
    /// ports) and thermal nodes are skipped; a linear part's dissipation is not counted.
    /// </summary>
    internal static double[] Power(string[] devices, ElaboratedNetlist nl, Complex[,] v, int[] ifNodes,
                                   IReadOnlyDictionary<string, Complex[]> portCurrents)
    {
        int k1 = v.GetLength(1);
        Complex V(int node, int k) => Array.IndexOf(ifNodes, node) is int i and >= 0 ? v[i, k] : Complex.Zero;
        var power = new double[devices.Length];
        var parts = Parts(devices, nl);
        for (int d = 0; d < devices.Length; d++)
            foreach (var ec in parts[d])
            {
                var skip = new HashSet<int>(ec.Model.StatePorts);
                if (ec.Model is ExternalDeviceModel ed)
                    foreach (var n in ed.Descriptor.Nodes.Where(n => n.QuantityKind == NodeQuantityKind.Thermal)) skip.Add(n.Index);
                for (int p = 0; p < ec.Model.PortCount; p++)
                {
                    if (skip.Contains(p) || !portCurrents.TryGetValue($"{ec.InstancePath}:{ec.Model.PortCurrentName(p)}", out var i)) continue;
                    int np = ec.Nodes.Length > 2 * p ? ec.Nodes[2 * p] : 0, nm = ec.Nodes.Length > 2 * p + 1 ? ec.Nodes[2 * p + 1] : 0;
                    for (int k = 0; k < Math.Min(k1, i.Length); k++)
                        power[d] += (k == 0 ? 1.0 : 0.5) * (Complex.Conjugate(i[k]) * (V(np, k) - V(nm, k))).Real;
                }
            }
        return power;
    }

    /// <summary>Each device's own thermal node's DC rise, K: a composed core's thermal port, a compiled model's thermal nodes
    /// (the largest; a pin the host holds is not a rise). 0 for a device with none — the measure of whether it heats itself.</summary>
    internal static double[] SelfRise(string[] devices, ElaboratedNetlist nl, Complex[,] v, int[] ifNodes)
    {
        double Dc(int node) => Array.IndexOf(ifNodes, node) is int i and >= 0 ? v[i, 0].Real : 0.0;
        var held = nl.Components.Where(IsHold).Select(c => c.Nodes[0]).ToHashSet();
        var rise = new double[devices.Length];
        var parts = Parts(devices, nl);
        for (int d = 0; d < devices.Length; d++)
            foreach (var ec in parts[d])
            {
                IEnumerable<int> nodes = ec.Model switch
                {
                    ComposedCoreModel { ThermalPort: >= 0 } core => [ec.Nodes[2 * core.ThermalPort]],
                    ExternalDeviceModel ed => ed.Descriptor.Nodes.Where(n => n.QuantityKind == NodeQuantityKind.Thermal)
                                                .Select(n => ec.Nodes.Length > 2 * n.Index ? ec.Nodes[2 * n.Index] : 0),
                    _ => [],
                };
                foreach (int node in nodes.Where(x => x > 0 && !held.Contains(x)))
                    if (Math.Abs(Dc(node)) > Math.Abs(rise[d])) rise[d] = Dc(node);
            }
        return rise;
    }

    /// <summary>Each device's temperature without the loop, °C: its first nonlinear part's own (<c>Temp</c>, else ambient +
    /// <c>Dtemp</c>, else the ambient) — the boundary the Rth matrix is solved against.</summary>
    internal static double[] BaseC(string[] devices, ElaboratedNetlist nl)
        => [.. Parts(devices, nl).Select(p => Temperature.ResolveDeviceC(p[0].Parameters, nl.AmbientC))];

    /// <summary>The run's cubes: <c>DeviceTemp</c> and <c>DevicePdiss</c> on the axis <c>device</c>, <c>ThermalIter</c> and
    /// <c>ThermalResidual</c>.</summary>
    internal static void AddCubes(DataSet ds, string[] devices, double[] tempC, double[] powerW, int iterations, double residualK)
    {
        var axis = new Axis("device", [.. Enumerable.Range(0, devices.Length).Select(i => (double)i)], "", devices);
        ds.Add("DeviceTemp", new DataCube([axis], tempC) { Unit = "°C" });
        ds.Add("DevicePdiss", new DataCube([axis], powerW) { Unit = "W" });
        ds.Add("ThermalIter", DataCube.Scalar(iterations));
        ds.Add("ThermalResidual", new DataCube([], [residualK]) { Unit = "K" });
    }
}

public sealed partial class HbEngine
{
    /// <summary>The devices whose dissipation and own thermal rise a single-tone run reports (<see cref="HbRunResult.DevicePowerW"/>),
    /// or null; set by the electrothermal loop on the engines it runs.</summary>
    private string[]? _powerDevices;

    /// <summary>The electrothermal loop (<see cref="HbElectrothermal"/>) — <see cref="Run"/> hands a request here.</summary>
    private HbRunResult RunElectrothermal(HbAnalysisParams p, HbElectrothermalRequest et, Complex[,]? warmStart)
    {
        if (HbElectrothermal.Validate(et, _netlist, _baseDir) is { } refusal) throw new HbElectrothermalException(refusal);
        var r = HbElectrothermal.Matrix(et, _baseDir);
        string[] dev = et.Devices;
        int n = dev.Length;
        double[] tBase = HbElectrothermal.BaseC(dev, _netlist);
        double[] mount = (double[])tBase.Clone();

        // Iterations run without the small-signal sweep and noise; the final run at the converged temperatures carries them.
        var pLoop = p with { Electrothermal = null, SsFreqsHz = null, Noise = null };
        bool fullDiffers = p.HasSsSweep || p.Noise is not null;

        HbEngine engine = this;
        _powerDevices = dev;
        var run = Run(pLoop, warmStart);
        ElaboratedNetlist nl;

        // Iteration 0 is isothermal: a device whose own thermal node rose there heats itself in its own model, so its
        // diagonal is not added again.
        double[] selfRise = run.DeviceSelfRiseK!;
        var rt = (double[,])r.Clone();
        for (int i = 0; i < n; i++)
            if (Math.Abs(selfRise[i]) > HbElectrothermal.SelfRiseFloorK)
            {
                rt[i, i] = 0;
                _netlist.AddNoteOnce($"hb.electrothermal.self-heating-diagonal:{dev[i]}",
                    HbElectrothermalDiagnostics.SelfHeatingDiagonal(dev[i], r[i, i]).Render());
            }

        int iter = 0;
        double residual = double.PositiveInfinity;
        bool converged = false, failed = false, runaway = false;
        double[] Target(double[] pw)
        {
            var g = (double[])tBase.Clone();
            for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) g[i] += rt[i, j] * pw[j];
            return g;
        }
        while (true)
        {
            if (!run.Converged) { failed = true; break; }
            var g = Target(run.DevicePowerW!);
            residual = Enumerable.Range(0, n).Max(i => Math.Abs(g[i] - mount[i]));
            if (Enumerable.Range(0, n).Any(i => !(g[i] + run.DeviceSelfRiseK![i] < Temperature.ImplausibleJunctionTemperatureC)))
            {
                int worst = Enumerable.Range(0, n).MaxBy(i => double.IsNaN(g[i]) ? double.PositiveInfinity : g[i] + run.DeviceSelfRiseK![i]);
                _netlist.AddWarningOnce("hb.electrothermal.runaway",
                    HbElectrothermalDiagnostics.Runaway(dev[worst], Temperature.ImplausibleJunctionTemperatureC).Render());
                runaway = true;
                break;
            }
            if (residual < et.Tol) { converged = true; break; }
            if (iter == et.MaxIter) break;
            for (int i = 0; i < n; i++) mount[i] += et.Damping * (g[i] - mount[i]);
            iter++;
            (engine, run, nl) = Heated(pLoop, dev, tBase, mount, run.InterfaceV);
        }

        if (converged && fullDiffers)
        {
            (engine, run, nl) = Heated(p with { Electrothermal = null }, dev, tBase, mount, run.InterfaceV);
            if (run.Converged)
                residual = Enumerable.Range(0, n).Max(i => Math.Abs(Target(run.DevicePowerW!)[i] - mount[i]));
        }
        if (!converged && !failed && !runaway)
            _netlist.AddWarningOnce(HbElectrothermalDiagnostics.NotConvergedKey,
                HbElectrothermalDiagnostics.NotConverged(iter, residual, et.Tol).Render());
        if (failed)
            _netlist.AddWarningOnce("hb.electrothermal.hb-failed", HbElectrothermalDiagnostics.HbFailed(iter).Render());

        double[] power = run.DevicePowerW ?? new double[n];
        double[] temp = failed || runaway
            ? [.. Enumerable.Repeat(double.NaN, n)]
            : [.. Enumerable.Range(0, n).Select(i => mount[i] + run.DeviceSelfRiseK![i])];
        HbElectrothermal.AddCubes(run.DataSet, dev, temp, power, iter, residual);
        if (!failed && !runaway)
            _netlist.AddNoteOnce("hb.electrothermal.summary",
                HbElectrothermalDiagnostics.Summary(iter, residual, dev, temp, power, et.RthFile).Render());

        if (!ReferenceEquals(engine, this)) LastLinearizedPoint = engine.LastLinearizedPoint;
        _powerDevices = null;
        return run;
    }

    /// <summary>One HB solve of the design re-elaborated with each device at its own temperature plus its rise.</summary>
    private (HbEngine Engine, HbRunResult Run, ElaboratedNetlist Netlist) Heated(
        HbAnalysisParams p, string[] dev, double[] tBase, double[] mount, Complex[,]? warm)
    {
        var rise = new Dictionary<string, double>(StringComparer.Ordinal);
        for (int i = 0; i < dev.Length; i++) rise[dev[i]] = mount[i] - tBase[i];
        var nl = new Elaborator(_lib is null ? [] : [_lib])
            { BaseDirectory = _baseDir, DeviceRiseC = rise }.Elaborate(_tb);
        var engine = new HbEngine(nl, _tb, _settings, _wspCache, _lib, _baseDir, _control)
            { ExtraInterfaceNodes = ExtraInterfaceNodes, _powerDevices = dev };
        var run = engine.Run(p, warm);
        _netlist.MergeDiagnosticsFrom(nl);
        return (engine, run, nl);
    }
}
