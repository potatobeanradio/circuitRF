using System.Numerics;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Elaboration;
using RfCore.Data;

namespace CircuitRF.Engine;

/// <summary>Every heated line's hottest place at one point, in the <c>trace</c> axis' order.</summary>
public sealed record TraceTemperaturePoint(string[] Labels, double[] TempC, double[] AtM)
{
    /// <summary>Each line's temperature along it, <see cref="TraceTemperatureResult.AlongC"/>; NaN at a point with none.</summary>
    public double[][] AlongC { get; init; } = [];
}

/// <summary>
/// brief DOH-9 R-doh9-2 — <c>TraceTemp</c> (°C) and <c>TraceTempAt</c> (metres from pin 1) on the axis <c>trace</c>, labelled by
/// instance path: each microstrip line part with its board's thermal conductivity (<c>Kth</c>), at its hottest place (a coupled
/// line's hottest strip),
/// from the currents a converged run found in it. The DC, harmonic-balance and loadpull builders call this one place, as they
/// call <see cref="WireTemperatureCubes"/> for <c>WireTemp</c>. Both cubes are absent when no line states <c>Kth</c>, so every
/// other run's DataSet is unchanged. NaN where the circuit did not converge, or where no steady state exists (runaway); a
/// warning says which.
/// </summary>
public static class TraceTemperatureCubes
{
    public const string Cube = "TraceTemp";
    public const string AtCube = "TraceTempAt";
    public const string AlongCube = "TraceTempAlong";
    public const string AxisName = "trace";

    /// <summary>The netlist's heated lines, in netlist order: single lines and coupled ones.</summary>
    public static IReadOnlyList<ElaboratedComponent> Instances(ElaboratedNetlist netlist)
        => [.. netlist.Components.Where(IsHeated)];

    /// <summary>Whether <paramref name="ec"/> reports a trace temperature.</summary>
    public static bool IsHeated(ElaboratedComponent ec)
        => ec.Model is ITraceHeated { Trace: not null } or ICoupledTraceHeated { Coupled: not null };

    /// <summary>
    /// One point. <paramref name="solve"/> gives a line's hottest place; it is asked only at a converged point.
    /// <paramref name="where"/> names a point in a warning ("at the operating point").
    /// </summary>
    public static TraceTemperaturePoint Compute(ElaboratedNetlist netlist, IReadOnlyList<ElaboratedComponent> lines,
                                                Func<ElaboratedComponent, TraceTemperatureResult> solve, bool converged, string where)
    {
        var labels = new string[lines.Count];
        var temps = new double[lines.Count];
        var at = new double[lines.Count];
        var along = new double[lines.Count][];
        for (int k = 0; k < lines.Count; k++)
        {
            var ec = lines[k];
            labels[k] = ec.InstancePath;
            temps[k] = at[k] = double.NaN;
            along[k] = [.. Enumerable.Repeat(double.NaN, TraceTemperatureResult.Places)];
            if (!converged)
            {
                netlist.AddWarningOnce($"tracetemp-circuit:{ec.InstancePath}",
                    $"{ec.ComponentType} '{ec.InstancePath}': TraceTemp is NaN {where} because the circuit solve did not converge there.");
                continue;
            }
            var r = solve(ec);
            temps[k] = r.PeakC;
            at[k] = r.AtM;
            if (r.AlongC.Length == TraceTemperatureResult.Places) along[k] = r.AlongC;
            if (!r.Solved)
                netlist.AddWarningOnce($"tracetemp:{ec.InstancePath}",
                    $"{ec.ComponentType} '{ec.InstancePath}': no steady state {where} (thermal runaway, {r.HeatWPerM:G3} W/m at " +
                    $"{r.AtM * 1e3:0.###} mm from pin 1). TraceTemp is NaN there.");
        }
        return new TraceTemperaturePoint(labels, temps, at) { AlongC = along };
    }

    /// <summary>A line's hottest place at DC: <paramref name="dcA"/> is each strip's current (one for a single line).</summary>
    public static TraceTemperatureResult SolveDc(ElaboratedComponent ec, IReadOnlyList<double>? dcA)
    {
        dcA ??= [];
        return ec.Model switch
        {
            ITraceHeated { Trace: { } t } => TraceTemperature.Solve(t, TraceDrive.Dc(dcA.Count > 0 ? dcA[0] : 0.0)),
            ICoupledTraceHeated c => TraceTemperature.SolveCoupled(c, new CoupledTraceDrive(dcA, [], [], [])),
            _ => throw new ArgumentException($"{ec.InstancePath} reports no trace temperature.", nameof(ec)),
        };
    }

    /// <summary>A line's hottest place from the full solution at each frequency: its pins' voltages, and the currents the part's
    /// own stamp relates to them. A frequency of 0 is the DC term (its real part); a negative one (a mixing product) is read at
    /// its magnitude. <paramref name="dcA"/>, when given, is each strip's DC current instead.</summary>
    public static TraceTemperatureResult FromSolution(ElaboratedComponent ec, IReadOnlyList<double> frequenciesHz,
                                                      Func<int, Complex[]> solution, IReadOnlyList<double>? dcA = null)
    {
        Complex[] pins(int f)
        {
            var x = solution(f);
            return [.. ec.Nodes.Select(n => n > 0 && n - 1 < x.Length ? x[n - 1] : Complex.Zero)];
        }
        if (ec.Model is ICoupledTraceHeated coupled)
        {
            var map = coupled.StripPins;
            var dc = dcA?.ToArray() ?? new double[map.Count];
            var freqs = new List<double>();
            var near = new List<Complex[]>();
            var far = new List<Complex[]>();
            for (int f = 0; f < frequenciesHz.Count; f++)
            {
                double hz = Math.Abs(frequenciesHz[f]);
                if (hz == 0 && dcA is not null) continue;
                var v = pins(f);
                Complex[] nv = [.. map.Select(p => v[p.Near])], fv = [.. map.Select(p => v[p.Far])];
                if (hz == 0) { dc = [.. coupled.PinCurrents(0, nv, fv).Select(i => i.Real)]; continue; }
                freqs.Add(hz);
                near.Add(nv);
                far.Add(fv);
            }
            return TraceTemperature.SolveCoupled(coupled, new CoupledTraceDrive(dc, freqs, near, far));
        }

        var line = (ITraceHeated)ec.Model;
        double dc1 = dcA is { Count: > 0 } ? dcA[0] : 0.0;
        var fs = new List<double>();
        var v1 = new List<Complex>();
        var i1 = new List<Complex>();
        for (int f = 0; f < frequenciesHz.Count; f++)
        {
            double hz = Math.Abs(frequenciesHz[f]);
            if (hz == 0 && dcA is not null) continue;
            var v = pins(f);
            Complex va = v[0], vb = v.Length > 1 ? v[1] : Complex.Zero;
            var i = line.CurrentRow is var row && row >= 0 && solution(f) is var x && row < x.Length
                ? line.PinCurrentFromRow(hz, vb, x[row]) : line.PinCurrent(hz, va, vb);
            if (hz == 0) { dc1 = i.Real; continue; }
            fs.Add(hz);
            v1.Add(va);
            i1.Add(i);
        }
        return TraceTemperature.Solve(line.Trace!, new TraceDrive(dc1, fs, v1, i1));
    }

    /// <summary>Adds the two cubes for one point: <c>[trace]</c>.</summary>
    public static void Add(DataSet ds, TraceTemperaturePoint point)
    {
        ds.Add(Cube, new DataCube([Axis(point.Labels)], point.TempC) { Unit = "°C" });
        ds.Add(AtCube, new DataCube([Axis(point.Labels)], point.AtM) { Unit = "m" });
    }

    /// <summary>Adds <c>TraceTempAlong</c>, <c>[trace, place]</c>: every heated line's temperature from pin 1 (place 0) to its far end (place 1).</summary>
    public static void AddAlong(DataSet ds, TraceTemperaturePoint point)
        => ds.Add(AlongCube, new DataCube([Axis(point.Labels), WireTemperatureCubes.PlaceAxis(TraceTemperatureResult.Places)], [.. point.AlongC.SelectMany(t => t)]) { Unit = "°C" });

    /// <summary>The <c>trace</c> axis.</summary>
    public static Axis Axis(string[] labels)
        => new(AxisName, [.. Enumerable.Range(0, labels.Length).Select(i => (double)i)], "", labels);
}
