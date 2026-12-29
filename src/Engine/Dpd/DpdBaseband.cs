using System.Numerics;
using CircuitRF.Core.Design;
using CircuitRF.Engine.Envelope;
using RfCore.Data;
using RfCore.Signals;

namespace CircuitRF.Engine.Dpd;

/// <summary>
/// What a device sees round DC while the signal plays (the <c>Baseband</c> key): the baseband voltage over the baseband current at an IProbe in
/// series with its pad. It is the ratio the device meets, so another device's current through the same network is in it.
/// </summary>
public static class DpdBaseband
{
    /// <summary>The resolution the spectra are averaged to, Hz.</summary>
    private const double Resolution = 250e3;
    /// <summary>A frequency is reported where the current is within this of its strongest (dB) and explains the voltage: a coherence of 0.9.</summary>
    public const double Floor = 60, Coherence = 0.9;

    /// <summary>One place looked out from: one IProbe, or a device's several pads joined with +.</summary>
    public sealed record Place(string Name, int[] Probes);

    public static Place[] Places(string key, IReadOnlyList<string> probes, string analysis) => [.. key.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(n => new Place(n, [.. n.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p =>
            Enumerable.Range(0, probes.Count).Where(i => probes[i].Equals(p, StringComparison.OrdinalIgnoreCase) || probes[i].EndsWith("." + p, StringComparison.OrdinalIgnoreCase)).Select(i => (int?)i).FirstOrDefault()
            ?? throw new DpdRefusalException(DpdDiagnostics.BasebandNotFound(analysis, p)))]))];

    /// <summary>The voltage at each place and the current out of the device into it, round DC, one record.</summary>
    public static (Complex[] V, Complex[] I)[] Record(EnvelopeRunResult r, Place[] places, int first, int count) => [.. places.Select(p => (
        Enumerable.Range(first, count).Select(t => p.Probes.Aggregate(Complex.Zero, (s, i) => s + r.IProbeVoltage[t][i][0]) / p.Probes.Length).ToArray(),
        Enumerable.Range(first, count).Select(t => -p.Probes.Aggregate(Complex.Zero, (s, i) => s + r.IProbeCurrent[t][i][0])).ToArray()))];

    /// <summary>V/I over the frequencies above DC, NaN where the current is too small or does not explain the voltage.</summary>
    public static (double[] F, Complex[] Z) Impedance(Complex[] v, Complex[] i, double rate)
    {
        int n = 1;
        while (2 * n <= v.Length && rate / (2 * n) >= Resolution / 2) n *= 2;
        Complex vm = v.Aggregate(Complex.Zero, (s, x) => s + x) / v.Length, im = i.Aggregate(Complex.Zero, (s, x) => s + x) / i.Length;
        Complex[] v0 = [.. v.Select(x => x - vm)], i0 = [.. i.Select(x => x - im)];
        var (f, svi) = SignalMeasure.CrossWelch(v0, i0, rate, n);
        var (_, sii) = SignalMeasure.Welch(i0, rate, n);
        var (_, svv) = SignalMeasure.Welch(v0, rate, n);
        // the window spreads what is at DC over the first bin
        int[] at = [.. Enumerable.Range(0, f.Length).Where(k => f[k] > 1.5 * rate / n && f[k] < 0.49 * rate).OrderBy(k => f[k])];
        double most = at.Length == 0 ? 0 : at.Max(k => sii[k]);
        return ([.. at.Select(k => f[k])], [.. at.Select(k => sii[k] > most * Math.Pow(10, -Floor / 10) && Math.Pow(svi[k].Magnitude, 2) >= Coherence * sii[k] * svv[k]
            ? svi[k] / sii[k] : new Complex(double.NaN, double.NaN))]);
    }

    /// <summary><c>Zbb [state, probe, freq]</c>, and <c>Idc_A [state, probe]</c>: the average current into the device over the record.</summary>
    internal static void Add(DataSet ds, Axis state, Place[] places, IReadOnlyList<(Complex[] V, Complex[] I)[]> runs, double rate)
    {
        var all = runs.Select(r => r.Select(p => Impedance(p.V, p.I, rate)).ToArray()).ToArray();
        ds.Add("Zbb", new DataCube([state, new Axis("probe", [.. Enumerable.Range(0, places.Length).Select(i => (double)i)], "", [.. places.Select(p => p.Name)]), new Axis("freq", all[0][0].F, "Hz")],
            [.. all.SelectMany(r => r.SelectMany(p => p.Z))]) { Unit = "Ohm" });
        ds.Add("Idc_A", new DataCube([state, new Axis("probe", [.. Enumerable.Range(0, places.Length).Select(i => (double)i)], "", [.. places.Select(p => p.Name)])],
            [.. runs.SelectMany(r => r.Select(p => -p.I.Average(x => x.Real)))]) { Unit = "A" });
    }
}
