using System.Numerics;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Elaboration;
using CircuitRF.WBond.Thermal;
using RfCore.Data;

namespace CircuitRF.Engine;

/// <summary>One wBond's array currents at one point: the DC current per array, and each array's peak phasor at every non-DC
/// frequency the run carries (<c>Phasors[f][k]</c>).</summary>
public sealed record WBondArrayCurrents(double[] DcA, IReadOnlyList<double> FrequenciesHz, IReadOnlyList<Complex[]> Phasors)
{
    /// <summary>DC only — a DC run's currents.</summary>
    public static WBondArrayCurrents Dc(double[] dc) => new(dc, [], []);
}

/// <summary>Every wBond array's temperature at one point, in the <c>wire array</c> axis' order.</summary>
public sealed record WireTemperaturePoint(string[] Labels, double[] TempC, double[] State)
{
    /// <summary>Every wire of the solved arrays, <c>&lt;instance path&gt;:&lt;array&gt;/&lt;n&gt;</c>, n from 1, and its temperature from its input end to
    /// its output end, equally spaced; NaN where there is no steady one.</summary>
    public IReadOnlyList<(string Label, double[] C)> Along { get; init; } = [];
}

/// <summary>
/// brief-wbond-wire-temperature R-wbt-4 — the <c>WireTemp</c> cube and its state twin, from the currents a converged run
/// found in its wBond instances. Every DC, harmonic-balance and loadpull builder calls this one place, so they cannot disagree
/// about the axis, the labels, the states or the warnings.
///
/// <para><b>Both cubes are present whenever the netlist holds a wBond and absent otherwise</b> (D5), so every other run's
/// DataSet is byte-identical. <c>WireTemp</c> is real, °C, on the axis <c>wire array</c> labelled
/// <c>&lt;instance path&gt;:&lt;array&gt;</c> — the <c>{path}:{n}</c> spelling the <c>I</c> cube's pin currents use.</para>
///
/// <para><b><c>WireTempState</c> is NOT <c>__</c>-prefixed</b>, though it is metadata, and that is deliberate:
/// <c>DataSet.StackSweepAxis</c> passes a <c>__</c> cube through a sweep UNSTACKED — the first point's copy stands for every
/// point — so a swept run would have reported point 0's states (solved, say) beside a later point's NaN. It is a per-point
/// result like <c>Converged</c>, and is named like one. 0 = fixed, 1 = solved, 2 = no steady state, 3 = the circuit did not
/// converge.</para>
/// </summary>
public static class WireTemperatureCubes
{
    public const string Cube = "WireTemp";
    public const string StateCube = "WireTempState";
    public const string AlongCube = "WireTempAlong";
    public const string AxisName = "wire array";

    /// <summary>The netlist's wBond instances, in netlist order.</summary>
    public static IReadOnlyList<(string Path, WBondModel Model)> Instances(ElaboratedNetlist netlist)
        => [.. netlist.Components.Where(c => c.Model is WBondModel).Select(c => (c.InstancePath, (WBondModel)c.Model))];

    /// <summary>Whether any instance solves its temperature — the only case in which a run needs its currents at all.</summary>
    public static bool AnySolved(IReadOnlyList<(string Path, WBondModel Model)> instances)
        => instances.Any(i => i.Model.ThermalSpec.Solved);

    /// <summary>
    /// One point. <paramref name="currents"/> is asked only for a solved-mode instance at a converged point.
    /// <paramref name="where"/> is how a warning names a point with no sweep drive ("at the operating point").
    /// <paramref name="session"/> (else the netlist's own) carries warm starts and the last converged point from one sweep
    /// point to the next; a runaway warns once per instance and array per run, through the netlist's keyed channel.
    /// </summary>
    public static WireTemperaturePoint Compute(ElaboratedNetlist netlist, IReadOnlyList<(string Path, WBondModel Model)> instances,
                                               Func<string, WBondModel, WBondArrayCurrents> currents, bool circuitConverged,
                                               string where, WireThermalSession? session = null)
    {
        session ??= netlist.WireThermal;
        var labels = new List<string>();
        var temps = new List<double>();
        var states = new List<double>();
        var along = new List<(string, double[])>();
        foreach (var (path, model) in instances)
        {
            var thermal = model.Thermal;
            WireArrayTemperature[] result;
            if (thermal.Spec.Solved && circuitConverged)
            {
                var c = currents(path, model);
                result = WBondWireTemperature.Compute(thermal, c.DcA, c.FrequenciesHz, c.Phasors, true,
                                                      k => session?.Warm(Key(path, thermal.ArrayNames[k])));
            }
            else
            {
                result = WBondWireTemperature.Compute(thermal, new double[thermal.ArrayCount], [], [], circuitConverged);
                // State 3 is said beside the NaN, once per instance per run. The circuit's own non-convergence
                // message names nodes and residuals, not the wBond, and a WireTemp of NaN beside a state of 3 with
                // nothing saying why reads as the temperature solve having failed.
                if (thermal.Spec.Solved && !circuitConverged)
                    netlist.AddWarningOnce($"wiretemp-circuit:{path}",
                        $"wBond '{path}': WireTemp is NaN {(session?.Drive is { } d ? $"at {d}" : where)} because the " +
                        "circuit solve did not converge there, so the current in its wires is not known " +
                        "(WireTempState 3). See the non-convergence message for where the circuit is unsettled.");
            }

            foreach (var t in result)
            {
                string key = Key(path, t.Array);
                labels.Add(key);
                temps.Add(t.WireTempC);
                states.Add((double)t.State);
                if (thermal.Spec.Solved)
                {
                    int k = Array.IndexOf(thermal.ArrayNames, t.Array), n = thermal.ArrayOfWire.Count(a => a == k);
                    for (int i = 0; i < n; i++)
                        along.Add(($"{key}/{i + 1}", t.State == WireTempState.Solved && t.Outcome?.Solution is { } wires ? wires.State.T[i]
                            : [.. Enumerable.Repeat(double.NaN, 2 * WireConductiveBalance.Elements + 1)]));
                }
                if (t.State == WireTempState.Solved && t.Outcome?.Solution is { } s)
                    session?.Record(key, s);
                else if (t.State == WireTempState.NoSteadyState)
                    netlist.AddWarningOnce($"wiretemp:{key}",
                        WBondWireTemperature.NoSteadyStateWarning(path, t, session?.Drive, where, session?.LastConverged(key)));
            }
        }
        return new WireTemperaturePoint([.. labels], [.. temps], [.. states]) { Along = along };
    }

    /// <summary>Adds the two cubes for one point: <c>[wire array]</c>.</summary>
    public static void Add(DataSet ds, WireTemperaturePoint point)
    {
        var axis = ArrayAxis(point.Labels);
        ds.Add(Cube, new DataCube([axis], point.TempC) { Unit = "°C" });
        ds.Add(StateCube, new DataCube([ArrayAxis(point.Labels)], point.State));
    }

    /// <summary>Adds <c>WireTempAlong</c>, <c>[wire, place]</c>, when any array's temperature is solved: every wire from its input end (place 0) to
    /// its output end (place 1), the profile <c>WireTemp</c> is the hottest point of.</summary>
    public static void AddAlong(DataSet ds, WireTemperaturePoint point)
    {
        if (point.Along.Count == 0) return;
        string[] wires = [.. point.Along.Select(w => w.Label)];
        ds.Add(AlongCube, new DataCube([new Axis("wire", [.. Enumerable.Range(0, wires.Length).Select(i => (double)i)], "", wires), PlaceAxis(point.Along[0].C.Length)],
                                       [.. point.Along.SelectMany(w => w.C)]) { Unit = "°C" });
    }

    /// <summary>The <c>place</c> axis: 0 at the first end, 1 at the other.</summary>
    public static Axis PlaceAxis(int n) => new("place", [.. Enumerable.Range(0, n).Select(i => (double)i / (n - 1))], "");

    /// <summary>The <c>wire array</c> axis.</summary>
    public static Axis ArrayAxis(string[] labels)
        => new(AxisName, [.. Enumerable.Range(0, labels.Length).Select(i => (double)i)], "", labels);

    private static string Key(string path, string array) => $"{path}:{array}";

    /// <summary>
    /// R-wbt-4a — a wBond's array currents read out of a full solution vector at each frequency, at the branch rows its last
    /// <c>Stamp</c> was given (<see cref="WBondModel.ArrayBranchIndices"/>) — exactly as an IProbe's or an SnP pin's current is
    /// read. <paramref name="solution"/>(m) is the solution at frequency index m: the single-tone back-solver's, or the two- and
    /// multi-tone full-network solve over the mixing lattice; that solve IS the stamp's own equation
    /// <c>V_in − V_out = Z_arr·I</c>, so this is the current <c>Z_arr⁻¹·(V_in − V_out)</c> would give, without a second
    /// factorisation. With capacitance on, the branch is the series current between the end shunts — the wires' current, which
    /// is what heats them. A frequency of 0 is the DC term; a negative one (a mixing product) is read at its magnitude.
    /// </summary>
    public static WBondArrayCurrents FromBranchRows(WBondModel model, IReadOnlyList<double> frequenciesHz, Func<int, Complex[]> solution)
    {
        int m = model.ArrayCount;
        var dc = new double[m];
        var freqs = new List<double>();
        var phasors = new List<Complex[]>();
        for (int f = 0; f < frequenciesHz.Count; f++)
        {
            var x = solution(f);
            var i = new Complex[m];
            for (int k = 0; k < m; k++)
            {
                int row = model.ArrayBranchIndices[k];
                i[k] = row >= 0 && row < x.Length ? x[row] : Complex.Zero;
            }
            double hz = Math.Abs(frequenciesHz[f]);
            if (hz == 0) for (int k = 0; k < m; k++) dc[k] = i[k].Real;
            else { freqs.Add(hz); phasors.Add(i); }
        }
        return new WBondArrayCurrents(dc, freqs, phasors);
    }
}
