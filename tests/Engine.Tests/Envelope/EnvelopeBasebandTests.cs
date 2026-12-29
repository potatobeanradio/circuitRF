using System.Numerics;
using CircuitRF.Core.Design;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Engine.Envelope;
using RfCore.Data;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.Envelope;

/// <summary>
/// A line in the baseband envelope. The k = 0 product took its C from stamps at 1 Hz and 2 Hz, where a line's Y stamp
/// goes as 1/(jωL): a 25-ohm line of 90-450° gave a slope of ~1e15 and the LU found no pivot. Such an element was then held
/// at its DC stamp for the baseband product (EnvelopeBaseband); since brief ENV-FIT a line is stepped as its delay
/// (EnvelopeLineDelay), its DC short at ω = 0 and exact across the baseband when lossless.
/// </summary>
public sealed class EnvelopeBasebandTests(ITestOutputHelper output)
{
    private static DataSet Run(string cnl, out ElaboratedNetlist nl)
    {
        var (lib, tb) = new CnlReader().Read(cnl);
        var first = new Elaborator(lib).Elaborate(tb);
        nl = first;
        var plan = EnvelopeRunner.Resolve(tb.Analyses.OfType<EnvelopeAnalysis>().Single(), first.ResolvedGlobals);
        bool used = false;
        object gate = new();
        return EnvelopeRunner.Run(plan, () => { lock (gate) { if (used) return new Elaborator(lib).Elaborate(tb); used = true; return first; } });
    }

    private static string Line(double eDeg, string extra = "") => $"""
        MOD_Source:S1 in 0 Fc=1e9 Pavg=0 Z=50 Record=0.5e-3 Carrier[1]="CW;Off=0;P=0"
        TLIN:TL1 in out Z=25 Ohm E={eDeg} deg F=1 GHz
        IProbe:Iout out o
        R:RL o 0 R=50 Ohm
        {extra}
        analysis ENV1 type=env Stop=2e-6 Accuracy=draft MaxHarm=1 Probes="in,out" Segments=1
        """;

    /// <summary>The lengths that failed run, and a CW tone through the line has the line's closed-form gain: a 25-ohm line
    /// in 50 ohm at θ = 90°·(odd) passes (1 − Γ²)²/(1 + Γ²)² with Γ = −1/3, −1.94 dB.</summary>
    [Theory]
    [InlineData(90.0)]
    [InlineData(270.0)]
    [InlineData(450.0)]
    [InlineData(810.0)]
    public void QuarterWaveMultiples_RunAndPassTheLinesGain(double eDeg)
    {
        var ds = Run(Line(eDeg), out var nl);
        double g2 = 1.0 / 9, want = 20 * Math.Log10((1 - g2) / (1 + g2));
        double gt = ds["Gt_dB"].RealValues[0];
        output.WriteLine($"E {eDeg}: Gt {gt:0.00000} dB (closed form {want:0.00000}); " + string.Join(" | ", nl.Warnings));
        Assert.True(Math.Abs(gt - want) < 1e-3, $"Gt {gt:0.0000} dB against {want:0.0000} dB");
    }

    /// <summary>Held at its DC stamp, a line in the bias path is the short it is at DC: 1 V through it into 10 ohm draws 0.1 W
    /// at every step of the run, not the open or the ringing a degenerate baseband slope would make of it.</summary>
    [Fact]
    public void ABiasFeedThroughALine_DrawsItsDcCurrent()
    {
        var ds = Run(Line(90, """
            Vdc:VB vb 0 Vdc=1
            TLIN:TB vb d Z=25 Ohm E=90 deg F=1 GHz
            R:RD d 0 R=10 Ohm
            """), out _);
        double pdc = ds["Pdc_W"].RealValues[0];
        output.WriteLine($"Pdc {pdc:R} W");
        Assert.True(Math.Abs(pdc - 0.1) < 1e-6, $"Pdc {pdc} W, not 0.1 W");
    }

    /// <summary>A line 0.4 wavelengths long at the edge of a 50 MHz baseband was named for being held at its DC value there
    /// (147 %); stepped as its delay it is not held, and nothing names it.</summary>
    [Fact]
    public void ALongLine_IsNotHeldAcrossTheBaseband()
    {
        Run(Line(2970).Replace("CW;Off=0;P=0", "NR;BW=20MHz;SCS=30kHz;Mod=64QAM;Off=0;P=0;Seed=1"), out var longNl);
        output.WriteLine("long:  " + string.Join(" | ", longNl.Notes.Concat(longNl.Warnings)));
        Assert.DoesNotContain(longNl.Warnings, w => w.Contains("'TL1'"));
        Assert.Contains(longNl.Notes, n => n.Contains("'TL1'") && n.Contains("stepped as its delay"));
    }

    /// <summary>A via in the bias path is its resistance at DC, whatever its inductance: 1 V through it into 10 ohm stays at 0.1 W. Its admittance has a
    /// slope of −L/R² at DC, on which the supply current grew without limit within a microsecond. And in the signal's path, planes, pad and
    /// all, it is what the S-parameter run has it.</summary>
    [Fact]
    public void AVia_KeepsItsDcCurrent_AndItsOwnGain()
    {
        const string via = "Drill=75e-6 Pad=150e-6 Antipad=300e-6 Plating=25e-6 H=400e-6 Er=3.4 Sigma=5.8e7 Planes=1 Tp1=80e-6 Erp1=3.4";
        const string path = $"""
            VIA:V1 in m {via}
            R:RM m g R=100 Ohm
            VIAGND:V2 g 0 {via}
            L:L1 m out L=4 nH
            """;
        var ds = Run($"""
            MOD_Source:S1 in 0 Fc=3e9 Pavg=0 Z=50 Record=0.5e-3 Carrier[1]="CW;Off=0;P=0"
            {path}
            IProbe:Iout out o
            R:RL o 0 R=50 Ohm
            Vdc:VB vb 0 Vdc=1
            VIA:VS vb d {via}
            R:RD d 0 R=10 Ohm
            analysis ENV1 type=env Stop=3e-6 Accuracy=draft MaxHarm=1 Segments=1
            """, out _);
        var (lib, tb) = new CnlReader().Read($"Term:P1 in 0 Num=1 Z=50 Ohm\n{path}\nTerm:P2 out 0 Num=2 Z=50 Ohm\nanalysis SP1 type=sparam Start=3e9 Stop=3e9 Step=1e6\n");
        var s = SParameterEngine.Run(new Elaborator(lib).Elaborate(tb), [3e9]);
        double want = 20 * Math.Log10(s["S"].ComplexValues[2].Magnitude), pdc = ds["Pdc_W"].RealValues[0], gt = ds["Gt_dB"].RealValues[0];
        output.WriteLine($"Pdc {pdc:R} W, Gt {gt:0.00000} dB against {want:0.00000} dB");
        Assert.InRange(pdc, 0.1 - 1e-4, 0.1 + 1e-4);
        Assert.InRange(gt, want - 1e-3, want + 1e-3);
    }

    /// <summary>A capacitor written as one series part decouples the baseband as the same three parts do: a supply's 10 uH lead leaves a
    /// device's current swinging at 5 MHz to the capacitor. It was an open there, and the output fell by 5 dB on the way up.</summary>
    [Fact]
    public void ASeriesRlcCapacitor_DecouplesTheBaseband_AsItsPartsDo()
    {
        double[] Out(string cap)
        {
            var i = Run($"""
                MOD_Source:S1 in 0 Fc=3e9 Pavg=20 Z=50 Record=0.5e-3 Carrier[1]="CW;Off=-2.5e6;P=0" Carrier[2]="CW;Off=2.5e6;P=0"
                Vdc:VS s 0 Vdc=10
                L:LS s d L=10 uH
                {cap}
                L:LF d dd L=5 nH
                SDD:X1 in 0 dd 0 I[1,0]=_v1/50 I[2,0]=0.02*log(1+exp(5*_v1))*tanh(_v2)
                C:CB dd o C=20 pF
                IProbe:Iout o r
                R:RL r 0 R=50 Ohm
                analysis ENV1 type=env Stop=0.6e-6 Accuracy=draft MaxHarm=2 Segments=1
                """, out _)["I"];
            int n = i.Axes[0].Length, m = i.Axes[1].Length, k = i.Axes[2].Length;
            return [.. Enumerable.Range(0, n).Select(t => i.ComplexValues[t * m * k + 1].Magnitude)];
        }
        double[] parts = Out("R:RC d c1 R=0.01 Ohm\nL:LC c1 c2 L=0.3 nH\nC:CC c2 0 C=1 uF"), one = Out("SRLC:CC d 0 R=0.01 L=0.3e-9 C=1e-6");
        double peak = parts.Max(), worst = parts.Zip(one, (a, b) => Math.Abs(a - b)).Max();
        output.WriteLine($"peak {peak:0.0000} A, worst difference {worst:0.0000} A");
        Assert.True(worst < 0.01 * peak);
    }

    /// <summary>Every lumped part, as an envelope run stamps it, is a straight line in frequency across the baseband, and the same network as the
    /// S-parameter run's from there to the carrier. A bead was held at its DC resistance, a series capacitor in a Mutual or a Match was an open.</summary>
    [Fact]
    public void EveryLumpedPart_IsItselfAcrossTheBaseband()
    {
        foreach (string part in new[]
        {
            "R:X a b R=5", "C:X a b C=1e-9", "L:X a b L=1e-6", "L:X a b L=1e-6 R=1", "L:X a b L=1e-9 R=1 C=1e-8",
            "SRLC:X a b R=0.5 L=1e-9 C=1e-8", "SRL:X a b R=0.5 L=1e-6", "SRC:X a b R=0.5 C=1e-8", "SLC:X a b L=1e-9 C=1e-8",
            "PRLC:X a b R=80 L=1e-6 C=3e-10", "PRL:X a b R=80 L=1e-6", "PRC:X a b R=80 C=1e-9", "PLC:X a b L=1e-6 C=3e-10",
            "Bead:X a b Rdc=0.1 L=1e-6 Rp=60 Cp=5e-11", "Bead:X a b L=1e-6",
            "SRLC:X a b R=0.5 L=3e-8 C=1e-8\nPRL:Y b 0 R=80 L=3e-8\nMutual:M M=2e-8 Inductor1=\"X\" Inductor2=\"Y\"",
            "Match:X a b F1=1.8 GHz F2=2.2 GHz Order=3 R1=50 Ohm R2=50 Ohm",
        })
        {
            var (lib, tb) = new CnlReader().Read($"Term:P1 a 0 Num=1 Z=50 Ohm\n{part}\nTerm:P2 b 0 Num=2 Z=50 Ohm\n");
            var nl = new Elaborator(lib).Elaborate(tb);
            double[] at = [1e5, 5e6, 2e9];
            var want = SParameterEngine.Run(nl, at)["S"].ComplexValues.ToArray();
            using var form = EnvelopeBaseband.ByImpedance(nl);
            var got = SParameterEngine.Run(nl, at)["S"].ComplexValues.ToArray();
            double same = want.Zip(got, (a, b) => (a - b).Magnitude).Max();
            double tangent = nl.Components.Where(c => c.Model is not (TermModel or MutualInductanceModel))
                .Max(c => EnvelopeTangentCheck.BasebandErrors(c, 2 * Math.PI * 1e7).Tangent);
            output.WriteLine($"{part.Split('\n')[0]}: S differs by {same:E1}, tangent off by {tangent:E1}");
            Assert.True(same < 1e-8 && tangent < EnvelopeBaseband.ExactBelow, part);
        }
    }
}
