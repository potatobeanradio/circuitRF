using System.Numerics;
using CircuitRF.Core.Devices;

namespace CircuitRF.Engine.Tests.Devices;

/// <summary>
/// A spiral is a network of its sides (<see cref="SpiralNetwork"/>). It has to keep the inductance the sides add up to,
/// resonate more than once where one π cannot, and never give out more power than it takes in.
/// </summary>
public class SpiralNetworkTests
{
    public static TheoryData<string> Coils => new() { "SPIRAL", "OSPIRAL", "RSPIRAL" };

    [Theory]
    [MemberData(nameof(Coils))]
    public void ManyTurns_KeepTheInductance_ResonateAgain_AndStayPassive(string type)
    {
        var coil = (SpiralInductorModel)(type == "RSPIRAL"
            ? ComponentModelFactory.TryCreate(type, P(("Sides", 21), ("Len1", 120e-6), ("Len2", 260e-6), ("Len3", 260e-6), ("LenN", 60e-6), ("W", 10e-6), ("S", 6e-6)))
            : ComponentModelFactory.TryCreate(type, P(("N", 5), ("W", 10e-6), ("S", 6e-6), ("Din", 100e-6))))!;

        double low = 2 * Math.PI * 50e6;
        Assert.Equal(coil.Inductance, (-1 / coil.Admittance(low).Y12).Imaginary / low, coil.Inductance * 0.01);

        int resonances = 0;
        double before = -1;
        for (double f = 1e9; f <= 100e9; f += 0.25e9)
        {
            var (y11, y12, y22) = coil.Admittance(2 * Math.PI * f);
            // Passive: the conductance matrix has no negative eigenvalue.
            double g11 = y11.Real, g22 = y22.Real, g12 = y12.Real;
            double least = (g11 + g22) / 2 - Math.Sqrt((g11 - g22) * (g11 - g22) / 4 + g12 * g12);
            Assert.True(least > -1e-9 * (Math.Abs(g11) + Math.Abs(g22) + Complex.Abs(y12)), $"{type} gives out power at {f / 1e9:F2} GHz: {least:G3} S");
            double b = Math.Sign(y12.Imaginary) * -1.0;
            if (b != before && f > 1e9) resonances++;
            before = b;
        }
        Assert.True(resonances >= 2, $"{type} changed sign {resonances} time(s)");
    }

    private static Dictionary<string, CircuitRF.Core.Expressions.Value> P(params (string Name, double Value)[] p)
        => p.ToDictionary(x => x.Name, x => new CircuitRF.Core.Expressions.Value(x.Value));
}
