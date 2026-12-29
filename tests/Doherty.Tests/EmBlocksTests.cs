namespace CircuitRF.Doherty.Tests;

/// <summary>The bench on 3D results: which net each solved port is put on.</summary>
public sealed class EmBlocksTests
{
    private const string Bench = """
        define Die (G D S)
          C:C1 G D C=1 pF
        end Die
        define Prod (IN1 OUT1)
          parameters Vg=-3 V
          MLIN:TL1 IN1 g W=4 mm L=1 mm
          Die:XM1 g d 0
          MLIN:TL2 d OUT1 W=4 mm L=1 mm
        end Prod
        define DA_board (RF OUT)
          C:C1 RF a C=10 pF Footprint=smt:0603
          MLIN:TI a in W=2 mm L=5 mm
          Prod:XP in o
          MLIN:TO o b W=5 mm L=5 mm
          C:C2 b OUT C=20 pF Footprint=smt:0603
        end DA_board
        DA_board:X1 1 2
        """;

    private static string Line(string cnl, string start) => cnl.Split('\n').Single(l => l.TrimStart().StartsWith(start, StringComparison.Ordinal)).Trim();

    [Fact]
    public void EachSolvedPort_IsOnItsPinOrPad_AndEachChipOnAPortOfItsOwn()
    {
        string split = EmBlocks.On(Bench, "Prod", "DA_board", new Dictionary<string, (string, IReadOnlyList<string>)>
        {
            ["package"] = ("p.s4p", ["P1", "P2", "XM1.D", "XM1.G"]), ["input"] = ("i.s3p", ["P1", "P2", "C1"]), ["output"] = ("o.s3p", ["P1", "P2", "C2"]),
        });
        Assert.Equal("SnP:EMP IN1 OUT1 d g NumPorts=4 File=\"p.s4p\"", Line(split, "SnP:EMP"));
        Assert.Equal("SnP:EMI RF in at_c1 NumPorts=3 File=\"i.s3p\"", Line(split, "SnP:EMI"));
        Assert.Equal("SnP:EMO OUT o at_c2 NumPorts=3 File=\"o.s3p\"", Line(split, "SnP:EMO"));
        Assert.Equal("C:C2 at_c2 0 C=20 pF", Line(split, "C:C2"));
        Assert.DoesNotContain("MLIN", split, StringComparison.Ordinal);

        string whole = EmBlocks.On(Bench, "Prod", "DA_board", new Dictionary<string, (string, IReadOnlyList<string>)> { ["whole"] = ("b.s6p", ["P1", "P2", "C1", "C2", "XP/XM1.G", "XP/XM1.D"]) });
        Assert.Equal("SnP:EMB RF OUT at_c1 at_c2 xp_g xp_d NumPorts=6 File=\"b.s6p\"", Line(whole, "SnP:EMB"));
        Assert.Equal("Prod:XP xp_g xp_d", Line(whole, "Prod:XP"));
        Assert.DoesNotContain("MLIN", whole, StringComparison.Ordinal);
    }

    /// <summary>A pair of loops resized beside the solved block has the inductances asked for, seen from the block's ports.</summary>
    [Fact]
    public void Resized_GivesTheLoopsTheirNewInductances()
    {
        const double L1 = 1.1e-9, L2 = 0.75e-9, M = 0.26e-9, By1 = 0.85, By2 = 1.2;
        string cnl = EmBlocks.Resized("define P (O)\n  SnP:EMP d O c NumPorts=3 File=\"p.s3p\"\nend P", ["XM1.D", "P1", "CSM.T"], [new("XM1.D", "P1", "CSM.T", L1, L2, M)], [By1, By2]);
        double Y(string name, string from, string to)
        {
            Assert.StartsWith($"L:EML0{name} {from} em0{name} L=", Line(cnl, "L:EML0" + name), StringComparison.Ordinal);
            Assert.Equal($"R:EMR0{name} em0{name} {to} R=0.01", Line(cnl, "R:EMR0" + name));
            return 1 / double.Parse(Line(cnl, "L:EML0" + name).Split("L=")[1], System.Globalization.CultureInfo.InvariantCulture);
        }
        double s = Y("S", "d", "O"), p = Y("P", "d", "c"), x = Y("X", "O", "c"), det = L1 * L2 - M * M;
        // the block's own inverse inductances and the added ones, turned back into a loop matrix
        double y11 = L2 / det + s + x, y22 = L1 / det + p + x, y12 = -M / det - x, d = y11 * y22 - y12 * y12;
        Assert.Equal(L1 * By1, y22 / d, 1e-15);
        Assert.Equal(L2 * By2, y11 / d, 1e-15);
        Assert.Equal(M * Math.Sqrt(By1 * By2), -y12 / d, 1e-15);
    }
}
