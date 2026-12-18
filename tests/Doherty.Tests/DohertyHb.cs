using System.Globalization;
using System.Numerics;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Engine.HarmonicBalance;
using RfCore.Data;

namespace CircuitRF.Doherty.Tests;

/// <summary>The evaluator's one cross-check (§11.3): the same two-way, with devices that are current generators, run
/// through circuitRF's own harmonic balance. The devices are SDD current sources: a class-B main biased at threshold
/// and a class-C peaking device biased to turn on at βB, each gm·softplus(vg)·tanh(vd/0.5), so they differ from the
/// evaluator's generators only by the small knee the tanh makes and the softplus's rounding at threshold. Each drain
/// has an ideal tank at the operating frequency, so harmonics are shorted, and the inverter is a quarter-wave line at
/// f0, so it disperses as the evaluator's does. The peaking gate lags by 90°·f/f0, as a delay line at the input would.</summary>
public static class DohertyHb
{
    /// <summary>The netlist at one frequency and drive. <paramref name="p"/> is the evaluator's classic problem.</summary>
    public static string Netlist(DohertyProblem p, double f, double drive, double knee = 0.5, double soft = 0.005)
    {
        var main = p.Devices[0];
        var peak = p.Devices[1];
        var law = p.Drives[1];
        double vs = 4.0;                                         // main gate amplitude at full drive
        double gm1 = 2 * main.PeakCurrent / vs;                  // half-wave: fundamental is gm·vs/2
        double gm2 = gm1 * 1.8;
        double a2 = peak.PeakCurrent / (gm2 * DriveLaw.Fundamental(1, law.TurnOn));
        double vb = law.TurnOn * a2;
        double zt = ((StarNetwork)p.Network).Paths[0][0].Z0;
        double rl = ((StarNetwork)p.Network).Termination.R;
        string N(double v) => v.ToString("R", CultureInfo.InvariantCulture);
        return $"""
            ; two-way Doherty, current-generator devices, for the evaluator cross-check
            f0={N(p.Centre)}
            RFfreq={N(f)}
            w=2*pi*RFfreq
            Xs=0.03
            vn={N(drive)}
            ss={N(soft)}
            kn={N(knee)}
            V_1Tone:Vgm gm 0 Freq=RFfreq V={N(vs)}*vn Phase=0 Vdc=0
            V_1Tone:Vgp gp 0 Freq=RFfreq V={N(a2)}*vn Phase=-{N(law.PhaseDeg * f / p.Centre)} deg Vdc=-{N(vb)}
            SDD:M1 gm 0 dm 0 I[1,0]=_v1/1e6 I[2,0]={N(gm1)}*ss*ln(1+exp(_v1/ss))*tanh(_v2/kn)
            SDD:M2 gp 0 dp 0 I[1,0]=_v1/1e6 I[2,0]={N(gm2)}*ss*ln(1+exp(_v1/ss))*tanh(_v2/kn)
            V_1Tone:Vd sup 0 Vdc={N(main.Vdd)}
            IProbe:Idcm sup s1
            IProbe:Idcp sup s2
            L:L1 s1 dm L=Xs/w
            C:C1 dm 0 C=1/(w*Xs)
            L:L2 s2 dp L=Xs/w
            C:C2 dp 0 C=1/(w*Xs)
            TLIN:T1 dm2 n Z={N(zt)} E=90 deg F=f0
            C:Cb1 dm dm2 C=10 uF
            C:Cb2 dp n C=10 uF
            R:RL n 0 R={N(rl)}
            analysis HB1 type=hb Tone=RFfreq MaxHarm=6 FFTOverSample=8 Tol=1e-7

            """;
    }

    /// <summary>Output power and DC power at one frequency and drive, from circuitRF's harmonic balance.</summary>
    public static (double Pout, double Pdc) Run(DohertyProblem p, double f, double drive, double knee = 0.5, double soft = 0.005)
    {
        var (lib, tb) = new CnlReader().Read(Netlist(p, f, drive, knee, soft));
        var nl = new Elaborator(lib).Elaborate(tb);
        var par = HbEngine.Resolve(tb.Analyses.OfType<HarmonicBalanceAnalysis>().First(), nl.ResolvedGlobals);
        var ds = new HbEngine(nl, tb).Run(par).DataSet;
        var vn = Spectrum(ds, "V", "n")[1];
        double rl = ((StarNetwork)p.Network).Termination.R;
        double idc = Math.Abs(Spectrum(ds, "I", "Idcm")[0].Real) + Math.Abs(Spectrum(ds, "I", "Idcp")[0].Real);
        return (0.5 * vn.Magnitude * vn.Magnitude / rl, p.Devices[0].Vdd * idc);
    }

    /// <summary>Drain efficiency at <paramref name="power"/>, interpolated along a drive sweep exactly as the evaluator
    /// interpolates its own grid.</summary>
    public static double EfficiencyAtPower(DohertyProblem p, double f, IReadOnlyList<double> drives, double power, double knee = 0.5, double soft = 0.005)
    {
        var po = new double[drives.Count];
        var pd = new double[drives.Count];
        double run = 0;
        for (int i = 0; i < drives.Count; i++)
        {
            var (o, d) = Run(p, f, drives[i], knee, soft);
            run = Math.Max(run, o);
            po[i] = run + i * 1e-12 * run;
            pd[i] = d;
        }
        if (po[^1] < power) return 0;
        int j = Array.FindIndex(po, v => v >= power);
        if (j == 0) return power / pd[0];
        double w = (power - po[j - 1]) / (po[j] - po[j - 1]);
        return power / (pd[j - 1] + w * (pd[j] - pd[j - 1]));
    }

    private static Complex[] Spectrum(DataSet ds, string cube, string row)
    {
        var c = ds[cube];
        int r = Array.FindIndex(c.Axes[0].Labels!, l => string.Equals(l, row, StringComparison.OrdinalIgnoreCase));
        if (r < 0) throw new InvalidOperationException($"'{row}' is not in {cube}: {string.Join(", ", c.Axes[0].Labels!)}");
        int k = c.Axes[1].Length;
        return [.. c.ComplexValues.Skip(r * k).Take(k)];
    }
}
