using System.Numerics;
using CircuitRF.Doherty;
using Xunit;

namespace CircuitRF.Doherty.Tests;

/// <summary>The benches that ask the placed board what its dies see round DC.</summary>
public class BasebandBenchTests
{
    private const string Bench = """
        define A_pkg (IN_M IN_P OUT_M OUT_P)
          parameters F=2e9 Heat=1
          A_die_main:XM1 gm dm F=F Heat=Heat
          A_die_peak:XP1 gp1 dp1 F=F Heat=Heat
          A_die_peak:XP2 gp2 dp2 F=F Heat=Heat
          MLIN:TLDM d1 OUT_M W=7 mm L=5 mm
        end A_pkg
        define A_board (RF OUT)
          parameters F=2e9
          A_pkg:XP a b c d F=F Heat=0
        end A_board
        RFfreq=2e9
        V_1Tone:SRC src 0 Freq=RFfreq V=10 Phase=0 deg Vdc=0
        R:RSRC src rf R=50
        A_board:X1 rf out F=RFfreq
        analysis HB1 type=hb Tone=RFfreq
        analysis DPD1 type=dpd Envelope=ENV1
        """;

    [Fact]
    public void TheDiesPads_ComeOutToPorts_ThroughEveryCellAboveThem()
    {
        string cnl = BasebandBench.Network(Bench, "A_pkg", devices: false, 1e6, 1e9, 11);
        Assert.DoesNotContain("_die_", cnl);
        Assert.Contains("define A_pkg (IN_M IN_P OUT_M OUT_P bb1 bb2 bb3 bb4)", cnl);
        Assert.Contains("A_pkg:XP a b c d bb1 bb2 bb3 bb4 F=F", cnl);
        Assert.Contains("A_board:X1 rf out bb1 bb2 bb3 bb4 F=RFfreq", cnl);
        // the peaking device's two drain pads are one port
        Assert.Contains("R:RBB2_1 dp1 bb2", cnl);
        Assert.Contains("R:RBB2_2 dp2 bb2", cnl);
        Assert.DoesNotContain("V_1Tone", cnl);
        // the lead is probed at the package's side of its line; a lead with no line at its pin
        string inPlace = BasebandBench.Network(Bench, "A_pkg", devices: true, 1e6, 1e9, 11);
        Assert.Contains("R:RBB5_1 d1 bb5", inPlace);
        Assert.Contains("R:RBB6_1 OUT_P bb6", inPlace);
    }

    [Fact]
    public void TheProbedBench_HasAProbeOnEveryDrain_AndNamesThemToTheDpd()
    {
        string cnl = BasebandBench.Probed(Bench);
        Assert.Contains("IProbe:IBDP2 dp2 bbDP2", cnl);
        Assert.Contains("A_die_peak:XP2 gp2 bbDP2 F=F", cnl);
        Assert.Contains("Baseband=\"IBDM1,IBDP1+IBDP2\"", cnl);
        Assert.Contains("HB1.V(\"X1.XP.bbDM1\"", BasebandBench.TwoTone(Bench, "A_pkg", 5, [1e6, 1e7]));
    }

    [Fact]
    public void ThePlacedDpdBench_IsDvrInAmplitudeZones()
    {
        var p = DohertyHb.Feedback(0.04);
        var wanted = InputDesign.WantedLag(p, [2e9], Evaluator.Linspace(0.04, 1, 10), new InputGoal());
        var split = Splitter.Fit(SplitterKind.Wilkinson, p.Centre, 1, [2e9], wanted).Design;
        var cells = Placement.Cells(new PlaceSpec { Name = "DA", Problem = p, Frequencies = [2e9], Drives = [1.0], Splitter = split, Dpd = new DpdBench(43) { Carrier = new(100) } });
        Assert.Contains(cells, c => c.Cnl.Contains("Model=DVR") && c.Cnl.Contains("K=10 M=4"));
        // the carrier is the design's, with a record of a few symbols and a rate that holds two neighbours each side; 20 MHz is what it was
        Assert.Contains(cells, c => c.Cnl.Contains("BW=100MHz;SCS=30kHz;Mod=64QAM;Symbols=3;") && c.Cnl.Contains("Rate=552960000"));
        Assert.Equal((122.88e6, 0.5e-3, 18.36, 98.28), (new NrCarrier(20).RateHz, new NrCarrier(20).RecordS, new NrCarrier(20).OccupiedMHz, Math.Round(new NrCarrier(100).OccupiedMHz, 9)));
    }

    [Fact]
    public void Open_IsTheImpedanceWithTheOtherPortsOpen()
    {
        // 100 Ω from each port to a common 1 Ω to ground: Z = [[101, 1], [1, 101]]
        double d = 151 * 151 - 1;
        Complex s11 = (51.0 * 151 - 1) / d, s21 = 100 / d;
        Assert.All(BasebandBench.Open(new[,] { { s11, s21 }, { s21, s11 } }), z => Assert.Equal(101, z, 1e-6));
    }
}
