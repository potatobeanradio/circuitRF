using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Engine.HarmonicBalance;
using Xunit;

namespace CircuitRF.Engine.Tests;

/// <summary>brief DOH-9 — a microstrip line stating Kth reports its temperature after a DC run.</summary>
public sealed class TraceTemperatureDcTests
{
    /// <summary>0.5 mm of 35 µm copper on a 0.5 mm board of k = 0.6 W/(m·K) over an 85 °C plate, 4.2 A: the rise recorded with
    /// the board-only conductance of ThermalConductancePerM; the 3D thermal solver's fixed-heat line reads 5 % below it.</summary>
    [Fact]
    public void A_HalfMillimetreLine_At4p2A_RisesByItsRecordedValue()
    {
        var (lib, tb) = new CnlReader().Read("""
            Idc:I1 a 0 Idc=4.2
            MLIN:TL1 a 0 W=0.5 mm L=30 mm H=0.5 mm T=35 um Er=3.5 Sigma=5.8e7 TanD=0 Kth=0.6 TempBase=85
            analysis DC1 type=dc
            """);
        using var nl = new Elaborator(lib).Elaborate(tb);
        var ds = DcResultPacker.Pack(NonlinearDcEngine.Run(nl), nl);
        Assert.Equal(19.880, ds[TraceTemperatureCubes.Cube].RealValues[0] - 85, 3);
    }

    private const string Board = "H=0.508 mm T=35 um Er=3.66 Sigma=5.8e7 TanD=0 Kth=0.69 TempBase=100";

    /// <summary>A bend's rise over its line's at the same small DC current: the 3D thermal solver driving the current through each
    /// shape reads 0.950 at a square corner, 1.051 at a half chamfer and 0.998 on a curve of R = W.</summary>
    [Theory]
    [InlineData("MBEND:B b 0 W=1.12 mm Angle=90 deg", 0.950)]
    [InlineData("MMITER:B b 0 W=1.12 mm Angle=90 deg M=0.5", 1.051)]
    [InlineData("MCURVE:B b 0 W=1.12 mm Angle=90 deg Radius=1.12 mm", 0.998)]
    [InlineData("MCURVE:B b 0 W=1.12 mm Angle=90 deg Radius=60 mm", 1.000)]   // so gentle that it is the line
    public void A_BendAtDc_RisesAsTheThreeDSolverHasIt_AgainstItsLine(string bend, double ratio)
    {
        var (lib, tb) = new CnlReader().Read($"""
            Idc:I1 a 0 Idc=2
            MLIN:TL1 a b W=1.12 mm L=20 mm {Board}
            {bend} {Board}
            analysis DC1 type=dc
            """);
        using var nl = new Elaborator(lib).Elaborate(tb);
        var ds = DcResultPacker.Pack(NonlinearDcEngine.Run(nl), nl);
        var t = ds[TraceTemperatureCubes.Cube];
        Assert.Equal(["TL1", "B"], t.Axes[0].Labels!);
        Assert.Equal(ratio, (t.RealValues[1] - 100) / (t.RealValues[0] - 100), 0.01);
    }

    /// <summary>The same in harmonic balance at 2.14 GHz, each bend against a piece of line: the heat map of the edge-crowded current put
    /// on the 3D thermal solver reads 0.999 at a square corner and 1.098 at a half chamfer (1.007 and 1.109 from the plan solve it came
    /// from). A bend that states no Kth reports nothing.</summary>
    [Fact]
    public void AnRfBend_RisesFromItsOwnCurrent_AndOneWithoutKthReportsNothing()
    {
        var (lib, tb) = new CnlReader().Read($"""
            V_1Tone:Vs s 0 Vdc=0 Freq=2.14e9 V=60 Phase=0
            R:Rs s a R=50
            IProbe:P0 a a1
            MLIN:TL1 a1 b W=1.12 mm L=0.1 mm {Board}
            IProbe:P1 b b1
            MBEND:B1 b1 c W=1.12 mm Angle=90 deg {Board}
            IProbe:P2 c c1
            MMITER:B2 c1 d W=1.12 mm Angle=90 deg M=0.5 {Board}
            MBEND:B3 d e W=1.12 mm Angle=90 deg H=0.508 mm T=35 um Er=3.66 Sigma=5.8e7 TanD=0
            R:RL e 0 R=50
            SDD:D1 e 0 Ports=1 I[1,0]=1e-9*_v1^3
            analysis HB1 type=hb Tone=2.14e9 MaxHarm=2
            """);
        using var nl = new Elaborator(lib).Elaborate(tb);
        var ds = new HbEngine(nl, tb).Run(HbEngine.Resolve(tb.Analyses.OfType<HarmonicBalanceAnalysis>().First(), nl.ResolvedGlobals)).DataSet;
        var t = ds[TraceTemperatureCubes.Cube];
        Assert.Equal(["TL1", "B1", "B2"], t.Axes[0].Labels!);
        // each rise per ampere squared: the corners' own reactance leaves a small standing wave
        double rise(int k) => (t.RealValues[k] - 100) / Math.Pow(ds["I"].ComplexValues[Array.IndexOf(ds["I"].Axes[0].Labels!, $"P{k}") * 3 + 1].Magnitude, 2);
        Assert.Equal(1.00, rise(1) / rise(0), 0.02);
        Assert.Equal(1.10, rise(2) / rise(0), 0.02);
    }
}
