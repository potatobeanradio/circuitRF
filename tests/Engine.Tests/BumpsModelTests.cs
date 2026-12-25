using System.Numerics;
using CircuitRF.Core.Devices;
using CircuitRF.Engine.Tests.Composed;
using RfCore;
using Xunit;

namespace CircuitRF.Engine.Tests;

/// <summary>BUMPS against 3D solves of rows of bumps between lines that end under their centers (docs/design/flip-chip.md §6.3).</summary>
public class BumpsModelTests
{
    private const string Gsg = "S:0,0;G:-{0},0;G:{0},0";

    /// <summary>Ground, signal, ground: the L and C a solve says the joint adds, against the part's, as two-ports in 100 Ω at 3000/diameter-in-µm GHz.</summary>
    /// <param name="d">Diameter; height, pitch and line width are in diameters. L in pH, C in fF.</param>
    [Theory]
    [InlineData(25, 1.8, 2.0, 1.1, 3.1596, 1.3992)]
    [InlineData(75, 0.4, 2.0, 1.1, -5.2459, 0.8733)]
    [InlineData(75, 0.8, 2.0, 1.1, -4.1939, 1.7852)]
    [InlineData(300, 0.7333, 1.3333, 1.1, -15.7174, 14.4253)]
    [InlineData(75, 0.8, 3.5, 1.1, -3.7524, 0.9838)]
    [InlineData(75, 1.4, 2.5, 0.6, -12.6756, 3.1877)]
    [InlineData(75, 1.4, 2.5, 2.0, 17.8464, 3.4753)]
    public void AgreesWithTheSolves(double d, double h, double pitch, double w, double solvedL, double solvedC)
    {
        var bumps = new BumpsModel(BumpMap.Parse(string.Format(System.Globalization.CultureInfo.InvariantCulture, Gsg, pitch * d), out _)!,
                                   new BumpGeometry(d * 1e-6, h * d * 1e-6, double.PositiveInfinity, 0, double.PositiveInfinity, 1, null), w * d * 1e-6, 1);
        double loop = bumps.Inductance(0, 0) - 2 * bumps.Inductance(0, 1) + bumps.Inductance(1, 1), omega = 2 * Math.PI * 3e12 / d;
        var (s11, s21) = Joint(loop, bumps.Capacitance(0, 1));
        var (r11, r21) = Joint(solvedL * 1e-12, solvedC * 1e-15);
        Assert.InRange(RfHelpers.VswrFromGamma(s11, r11), 1, 1.015);
        Assert.True(Math.Max((s11 - r11).Magnitude, (s21 - r21).Magnitude) < 0.007);

        (Complex, Complex) Joint(double l, double c)
        {
            Complex z = new(0, omega * l / 100), y = new(0, omega * c * 100 / 2), a = 1 + z * y, sum = 2 * a + z + y * (2 + z * y);
            return ((z - y * (2 + z * y)) / sum, 2 / sum);
        }
    }

    /// <summary>As stamped: the same joint in a netlist reflects what its L and C say, with the return through its own ground bumps; two signals
    /// side by side; and the warning outside the solved range.</summary>
    [Fact]
    public void AsAPart()
    {
        double[] f = [40e9];
        var one = ComposedFetEquivalenceTests.Sp("""
            Port:T1 a 0 Num=1 Z=100 Ohm
            Port:T2 d g Num=2 Z=100 Ohm
            BUMPS:BS1 d a g 0 Map="RF:0,0;GND:-150,0;GND:150,0" Diameter=75 um Height=60 um
            """, f);
        Complex s11 = one.ComplexValues![0];
        Assert.InRange(RfHelpers.VswrFromGamma(s11, new Complex(-0.0005, -0.0280)), 1, 1.002);

        var pair = new BumpsModel(BumpMap.Parse("G:-225,0;A:-75,0;B:75,0;H:225,0", out _)!, new BumpGeometry(75e-6, 60e-6, double.PositiveInfinity, 0, double.PositiveInfinity, 1, null), null, 1);
        // Each signal with the ground beside it for its return.
        double Loop(int s, int g, int t, int r) => (pair.Inductance(s, t) - pair.Inductance(s, r) - pair.Inductance(g, t) + pair.Inductance(g, r)) * 1e12;
        Assert.Equal(-5.55, Loop(1, 0, 1, 0), 0.9);   // 0.2 Ω of 100 at 40 GHz
        // The lines a pair of signals stands in place of couple too, and that is not modelled: solved -0.3 pH, here +0.8. What it is worth as crosstalk:
        Assert.True(2 * Math.PI * 40e9 * Math.Abs(Loop(1, 0, 2, 3) + 0.305) * 1e-12 / 200 < 0.0015);
        Assert.Contains("pitch", Assert.Single(Warned("A:0,0;B:400,0")), StringComparison.Ordinal);
        Assert.Empty(Warned("A:0,0;B:150,0"));

        static string[] Warned(string map)
        {
            var nl = ComposedFetEquivalenceTests.Elaborate($"Port:T1 a 0 Num=1 Z=50 Ohm\nBUMPS:BS1 a 0 b 0 Map=\"{map}\" Diameter=75 um Height=60 um\nR:R1 b 0 R=50 Ohm");
            SParameterEngine.Run(nl, [1e9]);
            return [.. nl.Warnings.Where(w => w.Contains("extrapolated", StringComparison.Ordinal))];
        }
    }
}
