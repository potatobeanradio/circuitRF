// ================================================================
//  TouchstoneVersion2Tests.cs
//
//  Touchstone 2.1 read and write, and the single-ended ⇄ mixed-mode
//  conversion (MixedMode) against an ideal balun's closed form.
// ================================================================

using System;
using System.IO;
using System.Linq;
using System.Numerics;
using NumFlat;
using RfCore;
using Xunit;

namespace RfCore.Tests;

public sealed class TouchstoneVersion2Tests
{
    // A symmetric 3-port at two frequencies, written once as Touchstone 2 (Lower, [Reference], 12_21 not
    // needed) and once as its 1.x twin, whose per-port references are circuitRF's own header notes.
    private const string Lower3PortV2 =
        "! symmetric three-port\n" +
        "[Version] 2.1\n" +
        "# GHz S RI R 50\n" +
        "[Number of Ports] 3\n" +
        "[Number of Frequencies] 2\n" +
        "[Reference] 50 75\n" +          // spans two lines, as the specification allows
        "  75\n" +
        "[Matrix Format] Lower\n" +
        "[Network Data]\n" +
        "1  0.1 0.0  ! row 1\n" +
        "   0.5 -0.2   0.2 0.1\n" +
        "   0.3 0.3    0.4 -0.1   0.05 0.0\n" +
        "2  0.2 0.1  0.4 -0.3  0.3 0.2  0.2 0.4  0.1 -0.2  0.06 0.01\n" +
        "[End]\n";

    private const string Lower3PortV1 =
        "! symmetric three-port\n" +
        "!   Port 1: Z0 = <50; 0>\n" +
        "!   Port 2: Z0 = <75; 0>\n" +
        "!   Port 3: Z0 = <75; 0>\n" +
        "# GHz S RI R 50\n" +
        "1  0.1 0.0    0.5 -0.2   0.3 0.3\n" +
        "   0.5 -0.2   0.2 0.1    0.4 -0.1\n" +
        "   0.3 0.3    0.4 -0.1   0.05 0.0\n" +
        "2  0.2 0.1    0.4 -0.3   0.2 0.4\n" +
        "   0.4 -0.3   0.3 0.2    0.1 -0.2\n" +
        "   0.2 0.4    0.1 -0.2   0.06 0.01\n";

    [Fact]
    public void ALowerTriangleFileWithReferenceReadsEqualToItsVersion1Twin()
    {
        var v2 = TouchstoneIO.Read(new StringReader(Lower3PortV2));
        var v1 = TouchstoneIO.Read(new StringReader(Lower3PortV1), knownPorts: 3);

        Assert.Equal(v1.Frequencies, v2.Frequencies);
        for (int f = 0; f < v1.FrequencyCount; f++)
            for (int r = 0; r < 3; r++)
                for (int c = 0; c < 3; c++)
                    Assert.Equal(v1.Matrices[f][r, c], v2.Matrices[f][r, c]);
        Assert.Equal(v1.Z0, v2.Z0);
        Assert.Equal(v1.Z0PerPort, v2.Z0PerPort);
        Assert.Equal(new Complex(75, 0), v2.Z0PerPort![2]);
    }

    [Fact]
    public void ATwoPortWithNoiseAndPerPortReferencesSurvivesAVersion2RoundTrip()
    {
        var m1 = new Mat<Complex>(2, 2);
        m1[0, 0] = new(0.1, -0.2); m1[0, 1] = new(0.01, 0.02); m1[1, 0] = new(3.0, -1.0); m1[1, 1] = new(-0.3, 0.1);
        var m2 = new Mat<Complex>(2, 2);
        m2[0, 0] = new(0.2, -0.1); m2[0, 1] = new(0.02, 0.01); m2[1, 0] = new(2.5, -1.5); m2[1, 1] = new(-0.2, 0.2);
        var snp = new SNP([1e9, 2e9], [m1, m2], MatrixType.S, MatrixFormat.RI, new Complex(50, 0))
        {
            Z0PerPort = [new(50, 0), new(25, 0)],
        };
        snp.NoiseParameters.Add(new NoiseParameterPoint(1e9, 0.8, Complex.FromPolarCoordinates(0.4, 0.5), 0.3));

        string dir  = Directory.CreateTempSubdirectory("ts2").FullName;
        string path = Path.Combine(dir, "amp.ts");
        try
        {
            TouchstoneIO.WriteFile(snp, path, precision: "R");
            string text = File.ReadAllText(path);
            Assert.Contains("[Version] 2.1", text);
            Assert.Contains("[Two-Port Data Order] 12_21", text);
            Assert.Contains("[Reference] 50 25", text);
            Assert.Contains("[End]", text);

            var back = TouchstoneIO.ReadFile(path);
            Assert.Equal(snp.Frequencies, back.Frequencies);
            for (int f = 0; f < 2; f++)
                for (int r = 0; r < 2; r++)
                    for (int c = 0; c < 2; c++)
                        Assert.Equal(snp.Matrices[f][r, c], back.Matrices[f][r, c]);
            Assert.Equal(snp.Z0PerPort, back.Z0PerPort);
            var n = Assert.Single(back.NoiseParameters);
            Assert.Equal(0.3, n.RnNormalized, 12);
            Assert.Equal(0.4, n.GammaOpt.Magnitude, 12);
            Assert.True(TouchstoneIO.TryGetPortCount(path, out int ports, out _));
            Assert.Equal(2, ports);
        }
        finally { Directory.Delete(dir, true); }
    }

    // An ideal balun: port 1 unbalanced, ports 2 and 3 the balanced pair, lossless.
    private static Mat<Complex> Balun()
    {
        double a = Math.Sqrt(0.5);
        var s = new Mat<Complex>(3, 3);
        s[0, 1] = a;  s[0, 2] = -a;
        s[1, 0] = a;  s[1, 1] = 0.5; s[1, 2] = 0.5;
        s[2, 0] = -a; s[2, 1] = 0.5; s[2, 2] = 0.5;
        return s;
    }

    [Fact]
    public void AnIdealBalunIsAPureDifferentialThroughAndACommonModeShort()
    {
        // Order S1, D2,3, C2,3: the closed form is Sds = 1, Scs = 0, Sdd = 0, Scc = 1.
        var order = MixedMode.Parse(["S1", "D2,3", "C2,3"], 3);
        var mm = MixedMode.ToMixedMode(Balun(), order);
        double[,] expected = { { 0, 1, 0 }, { 1, 0, 0 }, { 0, 0, 1 } };
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
                Assert.True((mm[r, c] - expected[r, c]).Magnitude < 1e-12, $"[{r},{c}] = {mm[r, c]}");

        var back = MixedMode.FromMixedMode(mm, order);
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
                Assert.True((back[r, c] - Balun()[r, c]).Magnitude < 1e-12);
    }

    [Fact]
    public void ZAndYConvertWithTheirOwnTransformsAndBack()
    {
        var order = MixedMode.FromPairs(4, [(1, 3), (2, 4)]);
        var z = new Mat<Complex>(4, 4);
        for (int r = 0; r < 4; r++)
            for (int c = 0; c < 4; c++)
                z[r, c] = new Complex(10 * (r + 1) + c, r - 2 * c);
        foreach (var type in new[] { MatrixType.Z, MatrixType.Y, MatrixType.S })
        {
            var back = MixedMode.FromMixedMode(MixedMode.ToMixedMode(z, order, type), order, type);
            for (int r = 0; r < 4; r++)
                for (int c = 0; c < 4; c++)
                    Assert.True((back[r, c] - z[r, c]).Magnitude < 1e-9, $"{type} [{r},{c}]");
        }
        // Zdd of one pair is the impedance across it: Z11 − Z13 − Z31 + Z33.
        var zmm = MixedMode.ToMixedMode(z, order, MatrixType.Z);
        Assert.True((zmm[0, 0] - (z[0, 0] - z[0, 2] - z[2, 0] + z[2, 2])).Magnitude < 1e-9);
    }

    [Fact]
    public void AMixedModeFileReadsAsItsSingleEndedNetwork()
    {
        const string file =
            "[Version] 2.0\n" +
            "# GHz S RI R 50\n" +
            "[Number of Ports] 3\n" +
            "[Number of Frequencies] 1\n" +
            "[Mixed-Mode Order] S1 D2,3\n" +
            "  C2,3\n" +
            "[Network Data]\n" +
            "1   0 0  1 0  0 0\n" +
            "    1 0  0 0  0 0\n" +
            "    0 0  0 0  1 0\n" +
            "[End]\n";
        var snp = TouchstoneIO.Read(new StringReader(file));
        var want = Balun();
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
                Assert.True((snp.Matrices[0][r, c] - want[r, c]).Magnitude < 1e-12, $"[{r},{c}] = {snp.Matrices[0][r, c]}");
    }

    [Fact]
    public void ACountThatDisagreesWithTheDataIsRefused()
    {
        string bad = Lower3PortV2.Replace("[Number of Frequencies] 2", "[Number of Frequencies] 3");
        var ex = Assert.Throws<FormatException>(() => TouchstoneIO.Read(new StringReader(bad)));
        Assert.Contains("Number of Frequencies", ex.Message);
    }
}
