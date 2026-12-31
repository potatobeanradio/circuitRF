namespace CircuitRF.PaDesign.Tests;

/// <summary>The bench that looks at one path of the board between its 50 Ω lines.</summary>
public sealed class PathStabilityTests
{
    private const string Board = """
        define A_board (RF RFOUT VGM)
          parameters F=2e9
          MTEE:TEE mn cn pn W1=7 mm
          MLIN:TPN4 pn4 pn W=1.36 mm
          C:COUT c2 co C=3E-11
          MLIN:TLO co RFOUT W=1 mm
          C:CGM in_m qm C=3E-11
          MLIN:TLRM qm um W=1 mm
          C:CGP in_p qp C=3E-11
          MLIN:TLRP qp up W=1 mm
        end A_board
        define A_boardamp (RF OUT VG)
          A_board:XB RF OUT vg F=F
        end A_boardamp
        Vg_main=-3
        Vg_peak=-6
        V_1Tone:SRC src 0 Freq=1e9 V=1
        A_boardamp:X1 rf out vgm F=2e9
        analysis HB1 type=hb
        """;

    /// <summary>The ports take the match's side of each 50 Ω line, the peaking path's output where it joins the main, and the other path leaves the node only when it is to.</summary>
    [Fact]
    public void ThePorts_StandOnThe50OhmLines_AndThePeakingPathsOutputWhereItJoinsTheMain()
    {
        string cut = PathStability.Bench(Board, 1, false, -10, -3, 1e7, 4e9, 11), on = PathStability.Bench(Board, 0, true, -3, -6, 1e7, 4e9, 11);
        Assert.Contains("C:CGP in_p PLANEIN C=", cut);
        Assert.Contains("MLIN:TLRP qp up", cut);
        Assert.Contains("C:CGM in_m qm C=", cut);
        Assert.Contains("C:COUT c2 co C=", cut);
        Assert.Contains("MTEE:TEE mn cn cut W1=7 mm\n  C:CPLANE pn PLANEOUT ", cut);
        Assert.Contains("C:COUT c2 PLANEOUT C=", on);
        Assert.Contains(("TPN4@TEE", "Peaking output"), PathStability.Planes(Board));
        Assert.Contains("MTEE:TEE mn cn pn", on);
        Assert.Contains("A_board:XB RF OUT vg PLANEIN PLANEOUT F=F", on);
        Assert.Contains("Vg_main=-10\nVg_peak=-3\n", cut);
        Assert.DoesNotContain("V_1Tone", cut);

        // a damper in the gate's line meets the 50 Ω line with two parts, and both come off it
        string damped = PathStability.Bench(Board.Replace("C:CGM in_m qm C=3E-11", "C:CGM in_m md1 C=3E-11\n  MLIN:TLDM2 md1 qm W=1 mm\n  MLIN:TLDM4 qm md5 W=1 mm"), 0, true, -3, -6, 1e7, 4e9, 11);
        Assert.Contains("TLDM2 md1 PLANEIN", damped);
        Assert.Contains("TLDM4 PLANEIN md5", damped);
        Assert.Contains("MLIN:TLRM qm um", damped);
    }
}
