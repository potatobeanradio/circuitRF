using System;
using System.Numerics;
using NumFlat;
using RfCore;
using Xunit;

namespace RfCore.Tests;

public class MixedModeSParameterTests
{
    [Theory]
    [InlineData(DifferentialPortPairing.NearFarPairs)]
    [InlineData(DifferentialPortPairing.SequentialPairs)]
    public void RoundTrip_SingleEndedToMixedModeAndBack_IsExact(DifferentialPortPairing pairing)
    {
        var s4 = new Mat<Complex>(4, 4);
        var rng = new Random(42);
        for (int i = 0; i < 4; i++)
        for (int j = 0; j < 4; j++)
            s4[i, j] = new Complex(rng.NextDouble() - 0.5, rng.NextDouble() - 0.5) * 0.4;

        var mm = RFNetwork.SingleEndedToMixedMode(s4, pairing);
        var back = RFNetwork.MixedModeToSingleEnded(mm.Full, pairing);

        for (int i = 0; i < 4; i++)
        for (int j = 0; j < 4; j++)
            Assert.True((s4[i, j] - back[i, j]).Magnitude < 1e-14);
    }

    [Fact]
    public void SymmetricCoupledLine_DecouplesExactlyIntoEvenAndOddModes()
    {
        // Symmetric coupled line in D3 port ordering: near=(0,2), far=(1,3).
        // Given arbitrary odd-mode S_o and even-mode S_e (2x2 symmetric),
        // single-ended S_self = 0.5*(S_e + S_o), S_cross = 0.5*(S_e - S_o).
        Complex s11e = new(0.12, -0.08), s21e = new(0.75, -0.35);
        Complex s11o = new(-0.05, 0.04), s21o = new(0.82, -0.20);

        Complex s11 = 0.5 * (s11e + s11o), s13 = 0.5 * (s11e - s11o);
        Complex s21 = 0.5 * (s21e + s21o), s23 = 0.5 * (s21e - s21o);

        var s4 = new Mat<Complex>(4, 4);
        // Trace 1 = (0,1), Trace 2 = (2,3)
        s4[0, 0] = s11; s4[1, 1] = s11; s4[2, 2] = s11; s4[3, 3] = s11;
        s4[0, 1] = s21; s4[1, 0] = s21; s4[2, 3] = s21; s4[3, 2] = s21;
        s4[0, 2] = s13; s4[2, 0] = s13; s4[1, 3] = s13; s4[3, 1] = s13;
        s4[0, 3] = s23; s4[3, 0] = s23; s4[1, 2] = s23; s4[2, 1] = s23;

        var mm = RFNetwork.SingleEndedToMixedMode(s4, DifferentialPortPairing.NearFarPairs);

        // Sdd == S_odd, Scc == S_even, Sdc == Scd == 0
        Assert.True((mm.Sdd[0, 0] - s11o).Magnitude < 1e-14);
        Assert.True((mm.Sdd[1, 0] - s21o).Magnitude < 1e-14);
        Assert.True((mm.Scc[0, 0] - s11e).Magnitude < 1e-14);
        Assert.True((mm.Scc[1, 0] - s21e).Magnitude < 1e-14);

        for (int i = 0; i < 2; i++)
        for (int j = 0; j < 2; j++)
        {
            Assert.True(mm.Sdc[i, j].Magnitude < 1e-14);
            Assert.True(mm.Scd[i, j].Magnitude < 1e-14);
        }
    }

    [Fact]
    public void UnitaryTransform_PreservesFrobeniusNormAndReciprocity()
    {
        var s4 = new Mat<Complex>(4, 4);
        for (int i = 0; i < 4; i++)
        for (int j = i; j < 4; j++)
        {
            var v = new Complex(0.1 * (i + 1) - 0.05 * j, -0.04 * (i + j));
            s4[i, j] = v;
            s4[j, i] = v; // reciprocal
        }

        var mm = RFNetwork.SingleEndedToMixedMode(s4);

        double normSe = 0, normMm = 0;
        for (int i = 0; i < 4; i++)
        for (int j = 0; j < 4; j++)
        {
            normSe += s4[i, j].Magnitude * s4[i, j].Magnitude;
            normMm += mm.Full[i, j].Magnitude * mm.Full[i, j].Magnitude;
            Assert.True((mm.Full[i, j] - mm.Full[j, i]).Magnitude < 1e-14);
        }
        Assert.Equal(normSe, normMm, precision: 12);
    }
}
