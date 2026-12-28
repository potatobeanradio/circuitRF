// ================================================================
//  EnvelopeTraceTemperature.cs  —  TraceTemp from an envelope run
//
//  A board trace's thermal time constant is far longer than any envelope
//  it carries, so it settles at the record's AVERAGE heat, as a bond wire
//  does (EnvelopeWireTemperature, whose header has the argument).  A
//  trace's heat at each place is a quadratic form in what its pin 1
//  carries — the voltage and current there — so at each product the
//  record's 2×2 correlation of (V1, I1) is factored and handed over as
//  one drive per column, at that product's frequency; the baseband as
//  its RMS current.  A line stepped as its delay gives its current from
//  its own branch row, and a bend from the unknown its stamp holds; any
//  other heated line (a taper) from its end voltages, through its own
//  model.  A coupled line records every pin's
//  voltage, and its strips' heat is a quadratic form in those.
// ================================================================
using System.Numerics;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Elaboration;
using RfCore.Data;

namespace CircuitRF.Engine.Envelope;

internal static class EnvelopeTraceTemperature
{
    /// <summary>One heated line as a run reads it: its pin nodes (a single line's two ends; a coupled line's near pins then its
    /// far pins), its branch row (−1: none) and the multiplier in it.</summary>
    internal sealed record Probe(string Path, int[] Pins, int Ia, double M, bool Coupled);

    /// <summary>Every heated line of <paramref name="nl"/>, read after <paramref name="lines"/> is bound.</summary>
    internal static Probe[] Rows(ElaboratedNetlist nl, EnvelopeLineDelay.Run lines)
    {
        var delayed = lines.Bound.Where(l => TraceTemperatureCubes.IsHeated(l.Original))
                           .ToDictionary(l => l.Original.InstancePath, StringComparer.Ordinal);
        var probes = new List<Probe>();
        foreach (var ec in nl.Components)
        {
            if (delayed.TryGetValue(ec.InstancePath, out var l))
                probes.Add(new Probe(ec.InstancePath, [l.Na, l.Nb], l.Ia, Math.Max(1, l.Original.Multiplicity), false));
            else if (ec.Model is ICoupledTraceHeated { Coupled: not null } c)
                probes.Add(new Probe(ec.InstancePath,
                    [.. c.StripPins.Select(p => ec.Nodes[p.Near]), .. c.StripPins.Select(p => ec.Nodes[p.Far])], -1, 1, true));
            else if (ec.Model is ITraceHeated { Trace: not null } t)
                probes.Add(new Probe(ec.InstancePath, [ec.Nodes[0], ec.Nodes.Length > 1 ? ec.Nodes[1] : 0], t.CurrentRow,
                                     Math.Max(1, ec.Multiplicity), false));
        }
        return [.. probes];
    }

    /// <summary>One step's samples per line and product: a single line's <c>{V1, V2, I1}</c> (I1 NaN where the line has no
    /// branch row), a coupled line's every pin voltage.</summary>
    internal static Complex[][] Sample(Probe[] probes, int products, Func<int, int, Complex> at)
    {
        Complex Node(int k, int n) => n > 0 ? at(k, n - 1) : Complex.Zero;
        var s = new Complex[probes.Length][];
        for (int p = 0; p < probes.Length; p++)
        {
            var pr = probes[p];
            int w = Width(pr);
            var x = s[p] = new Complex[products * w];
            for (int k = 0; k < products; k++)
            {
                for (int j = 0; j < pr.Pins.Length; j++) x[w * k + j] = Node(k, pr.Pins[j]);
                if (!pr.Coupled) x[w * k + 2] = pr.Ia >= 0 ? at(k, pr.Ia) / pr.M : new Complex(double.NaN, 0);
            }
        }
        return s;
    }

    private static int Width(Probe p) => p.Coupled ? p.Pins.Length : 3;

    /// <summary>Adds <c>TraceTemp</c> and <c>TraceTempAt</c> to <paramref name="ds"/> when <paramref name="nl"/> holds a heated
    /// line: the steady state of the record's mean heat from <paramref name="fromS"/> on.</summary>
    internal static void Add(DataSet ds, ElaboratedNetlist nl, EnvelopeRunResult r, IReadOnlyList<double> productHz, double fromS)
    {
        var lines = TraceTemperatureCubes.Instances(nl);
        if (lines.Count == 0) return;
        var used = Enumerable.Range(0, r.Time.Length).Where(i => r.Time[i] >= fromS).ToArray();
        TraceTemperatureCubes.Add(ds, TraceTemperatureCubes.Compute(nl, lines, ec =>
        {
            int w = Array.IndexOf(r.TracePaths, ec.InstancePath);
            Complex[][] steps = w < 0 ? [] : [.. used.Select(i => r.TraceSamples[i][w])];
            if (steps.Length == 0) return TraceTemperatureCubes.SolveDc(ec, null);
            return ec.Model is ICoupledTraceHeated c
                ? TraceTemperature.SolveCoupled(c, MeanCoupled(c, productHz, steps))
                : TraceTemperature.Solve(((ITraceHeated)ec.Model).Trace!, Mean((ITraceHeated)ec.Model, ec.Multiplicity, productHz, steps));
        }, true, "over the envelope record"));
    }

    /// <summary>The drive that heats a single line as <paramref name="steps"/> do on average (see the header).</summary>
    internal static TraceDrive Mean(ITraceHeated line, double m, IReadOnlyList<double> productHz, Complex[][] steps)
    {
        int n = steps.Length;
        double dc = 0, sum = 0;
        var freqs = new List<double>();
        var v1 = new List<Complex>();
        var i1 = new List<Complex>();
        for (int k = 0; k < productHz.Count; k++)
        {
            double hz = Math.Abs(productHz[k]);
            var corr = new Complex[2, 2];
            foreach (var x in steps)
            {
                Complex v = x[3 * k], i = x[3 * k + 2];
                i = double.IsNaN(i.Real) ? line.PinCurrent(hz, v, x[3 * k + 1]) : line.PinCurrentFromRow(hz, x[3 * k + 1], i);
                if (hz == 0) { sum += i.Real; dc += i.Real * i.Real; continue; }
                corr[0, 0] += v * Complex.Conjugate(v); corr[0, 1] += v * Complex.Conjugate(i);
                corr[1, 0] += i * Complex.Conjugate(v); corr[1, 1] += i * Complex.Conjugate(i);
            }
            if (hz == 0) continue;
            for (int a = 0; a < 2; a++) for (int b = 0; b < 2; b++) corr[a, b] /= n;
            foreach (var col in EnvelopeWireTemperature.Factor(corr, 2)) { freqs.Add(hz); v1.Add(col[0]); i1.Add(col[1]); }
        }
        return new TraceDrive((sum < 0 ? -1 : 1) * Math.Sqrt(dc / n), freqs, v1, i1);
    }

    /// <summary>The same for a coupled line: each strip's RMS DC current, and at each product the factored correlation of every
    /// pin's voltage (the strips' heat is a quadratic form in them).</summary>
    internal static CoupledTraceDrive MeanCoupled(ICoupledTraceHeated line, IReadOnlyList<double> productHz, Complex[][] steps)
    {
        int n = steps.Length, strips = line.StripPins.Count, w = 2 * strips;
        var sq = new double[strips];
        var sum = new double[strips];
        var freqs = new List<double>();
        var near = new List<Complex[]>();
        var far = new List<Complex[]>();
        for (int k = 0; k < productHz.Count; k++)
        {
            double hz = Math.Abs(productHz[k]);
            if (hz == 0)
            {
                foreach (var x in steps)
                {
                    var i = line.PinCurrents(0, x[(w * k)..(w * k + strips)], x[(w * k + strips)..(w * k + w)]);
                    for (int s = 0; s < strips; s++) { sum[s] += i[s].Real; sq[s] += i[s].Real * i[s].Real; }
                }
                continue;
            }
            var corr = new Complex[w, w];
            foreach (var x in steps)
                for (int a = 0; a < w; a++)
                    for (int b = 0; b < w; b++) corr[a, b] += x[w * k + a] * Complex.Conjugate(x[w * k + b]);
            for (int a = 0; a < w; a++) for (int b = 0; b < w; b++) corr[a, b] /= n;
            foreach (var col in EnvelopeWireTemperature.Factor(corr, w)) { freqs.Add(hz); near.Add(col[..strips]); far.Add(col[strips..]); }
        }
        double[] dc = [.. Enumerable.Range(0, strips).Select(s => (sum[s] < 0 ? -1 : 1) * Math.Sqrt(sq[s] / n))];
        return new CoupledTraceDrive(dc, freqs, near, far);
    }
}
