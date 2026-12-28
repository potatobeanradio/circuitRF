// ================================================================
//  DpdCwSweep.cs  —  the PA's static AM-AM from a harmonic-balance power sweep (design decision D29)
//
//  The drive of a dpd run needs the PA's gain against instantaneous power. A full modulated envelope run gives it, and costs
//  as much as a learning iteration. A CW tone at Fc gives the static curve in seconds: the MOD_Source is a tone of its Pavg
//  in harmonic balance, so each point is one HB solve, warm-started from the last. The sweep climbs until it has covered
//  what is asked (the compression, or the target's peaks) and stops. What it leaves out is memory (bias modulation,
//  dispersion across the signal): the no-DPD run that follows is the check, and corrects the drive once if it is off.
// ================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using CircuitRF.Core.Design;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Elaboration;
using CircuitRF.Engine.HarmonicBalance;

namespace CircuitRF.Engine.Dpd;

/// <summary>The static AM-AM / AM-PM: instantaneous input power (dBm), gain (dB) and phase (deg), rising in power.</summary>
internal sealed record DpdCwCurve(double[] PinDbm, double[] GainDb, double[] PhaseDeg)
{
    /// <summary>The input (dBm) at which the output first reaches <paramref name="poutDbm"/>; the top of the sweep when it does not.</summary>
    public double PinFor(double poutDbm)
    {
        for (int i = 1; i < PinDbm.Length; i++)
        {
            double a = PinDbm[i - 1] + GainDb[i - 1], b = PinDbm[i] + GainDb[i];
            if (b >= poutDbm) return b > a ? PinDbm[i - 1] + Math.Clamp((poutDbm - a) / (b - a), 0, 1) * (PinDbm[i] - PinDbm[i - 1]) : PinDbm[i];
        }
        return PinDbm[^1];
    }

    /// <summary>The record <paramref name="x"/> (sqrt(W)) through the curve, memoryless; held at the ends of the sweep.</summary>
    public Complex[] Apply(Complex[] x)
    {
        var y = new Complex[x.Length];
        for (int i = 0; i < x.Length; i++)
        {
            double m = x[i].Magnitude;
            if (m <= 0) continue;
            double p = 20 * Math.Log10(m) + 30, g, ph;
            int k = Array.BinarySearch(PinDbm, p); if (k < 0) k = ~k;
            if (k == 0) (g, ph) = (GainDb[0], PhaseDeg[0]);
            else if (k >= PinDbm.Length) (g, ph) = (GainDb[^1] + PinDbm[^1] - p, PhaseDeg[^1]);        // saturated: output held
            else
            {
                double t = (p - PinDbm[k - 1]) / (PinDbm[k] - PinDbm[k - 1]);
                (g, ph) = (GainDb[k - 1] + t * (GainDb[k] - GainDb[k - 1]), PhaseDeg[k - 1] + t * (PhaseDeg[k] - PhaseDeg[k - 1]));
            }
            y[i] = x[i] * Complex.FromPolarCoordinates(Math.Pow(10, g / 20), ph * Math.PI / 180);
        }
        return y;
    }
}

internal static class DpdCwSweep
{
    private const double StepDb = 1, SpanDb = 60;

    /// <summary>
    /// Sweeps <paramref name="src"/> from <paramref name="startDbm"/> up in 1 dB steps and stops at the first point where
    /// <paramref name="enough"/> (input powers, gains so far) is true. Null when it never is, or too few points converge.
    /// </summary>
    public static DpdCwCurve? Run(ElaboratedNetlist nl, ModSourceModel src, string output, int harmonics, int rfPoints, double startDbm,
                                  Func<IReadOnlyList<double>, IReadOnlyList<double>, bool> enough, RunControl? control)
    {
        var tb = new TestBench("dpd-cw");
        var hba = new HarmonicBalanceAnalysis("dpd-cw")
        {
            ToneExpr = src.FcHz.ToString("R", CultureInfo.InvariantCulture),
            MaxHarmonicExpr = Math.Max(3, harmonics).ToString(CultureInfo.InvariantCulture),
            FFTOverSampleExpr = Math.Max(1, rfPoints / HbFft.GridSize(Math.Max(3, harmonics), 1)).ToString(CultureInfo.InvariantCulture),
        };
        var p = HbEngine.Resolve(hba, nl.ResolvedGlobals, nl.GlobalsWithExplicitUnit);
        var pin = new List<double>(); var gain = new List<double>(); var ph = new List<double>();
        Complex[,]? seed = null;
        int failed = 0;
        for (double d = 0; d <= SpanDb; d += StepDb)
        {
            control?.Token.ThrowIfCancellationRequested();
            src.UseSignal(src.Signal, startDbm + d);
            HbRunResult r;
            try { r = new HbEngine(nl, tb, AnalysisSettings.Default, control: control).Run(p, seed); }
            catch (Exception ex) when (ex is InvalidOperationException or ArithmeticException) { if (++failed > 2) break; seed = null; continue; }
            if (!r.Converged) { if (++failed > 2) break; seed = null; continue; }
            seed = r.InterfaceV;
            if (Output(r, output) is not { } o || !(o.Pw > 0)) return null;
            pin.Add(startDbm + d); gain.Add(10 * Math.Log10(o.Pw) + 30 - (startDbm + d));
            double a = o.V.Phase * 180 / Math.PI;                             // unwrapped from point to point
            if (ph.Count > 0) a += 360 * Math.Round((ph[^1] - a) / 360);
            ph.Add(a);
            if (enough(pin, gain)) return new DpdCwCurve([.. pin], [.. gain], [.. ph]);
        }
        return null;
    }

    /// <summary>Node B's fundamental: its voltage and delivered power (an IProbe's 0.5 Re V I*, a net's |V|^2 / 100).</summary>
    private static (double Pw, Complex V)? Output(HbRunResult r, string output)
    {
        bool Is(string n) => n.Equals(output, StringComparison.OrdinalIgnoreCase) || n.EndsWith("." + output, StringComparison.OrdinalIgnoreCase);
        var v = r.DataSet["V"];
        if (r.DataSet.Contains("Pprobe_fund_W"))
        {
            var pw = r.DataSet["Pprobe_fund_W"]; var names = pw.Axes[0].Labels ?? [];
            int i = output.Length == 0 ? (names.Length == 1 ? 0 : -1) : Array.FindIndex(names, n => Is(n));
            if (i >= 0)
            {
                var cur = r.DataSet["I"]; int j = Array.FindIndex(cur.Axes[0].Labels ?? [], n => n.Equals(names[i], StringComparison.OrdinalIgnoreCase));
                // the phase of the probe's current is the phase of its voltage but for the load's own angle, which is constant
                return (pw.RealValues[i], j >= 0 ? cur.ComplexValues[j * cur.Axes[1].Length + 1] : Complex.One);
            }
        }
        int k = Array.FindIndex(v.Axes[0].Labels ?? [], n => n.Equals(output, StringComparison.OrdinalIgnoreCase));
        if (k < 0) return null;
        var c = v.ComplexValues[k * v.Axes[1].Length + 1];
        return ((c.Real * c.Real + c.Imaginary * c.Imaginary) / 100, c);
    }
}
