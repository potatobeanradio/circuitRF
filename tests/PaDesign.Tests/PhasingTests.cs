using System.Numerics;
using CircuitRF.PaDesign.Plugin;
using Xunit;

namespace CircuitRF.PaDesign.Tests;

/// <summary>The phase from a channel to the combining node, on lines whose phase is their length.</summary>
public class PhasingTests
{
    /// <summary>S-parameters, 50 Ω, of a lossless line of <paramref name="z0"/> Ω and <paramref name="deg"/> degrees.</summary>
    private static Complex[,] Line(double z0, double deg)
    {
        double t = deg * Math.PI / 180;
        Complex a = Math.Cos(t), b = Complex.ImaginaryOne * z0 * Math.Sin(t) / 50, c = Complex.ImaginaryOne * Math.Sin(t) / z0 * 50, sum = 2 * a + b + c;
        return new[,] { { (b - c) / sum, 2 / sum }, { 2 / sum, (b - c) / sum } };
    }

    /// <summary>A line matched at both ends delays by its length, by S21 and by the voltages and currents at its ends; the two agree on the channel's voltage.</summary>
    [Theory]
    [InlineData(80)]
    [InlineData(170)]
    [InlineData(260)]
    public void AMatchedLine_DelaysByItsLength(double deg)
    {
        double[] f = [.. Enumerable.Range(0, 41).Select(i => 0.8 + 0.01 * i)];
        Complex turn = Complex.FromPolarCoordinates(1, -deg * Math.PI / 180);
        var got = Phasing.Of(f, [.. f.Select(x => Line(12, deg * x))], (36, 3, 36 * turn, 3 * turn));
        Assert.Equal(-deg, got.At, 3);
        Assert.Equal(12, got.R.Channel, 6);
        Assert.Equal(12, got.R.Node, 6);
        Assert.Equal(0, Math.IEEERemainder(got.Volts + deg, 360), 6);
        Assert.Equal(0, Math.IEEERemainder(got.Amps + deg, 360), 6);
        Assert.True(got.S[0] > got.S[^1]);
    }

    /// <summary>Always a combiner that exists, however far off it the paths are.</summary>
    [Theory]
    [InlineData(-97, -4, "Classic Doherty, 90/0", 7, 4)]
    [InlineData(-145, -191, "Doherty, 90/180", 55, 11)]
    [InlineData(-84, -352, "Classic Doherty, 90/0", -6, -8)]
    [InlineData(-262, -190, "Doherty, 270/180", -8, 10)]
    [InlineData(-172, -95, "Inverted Doherty, 180/90", -8, 5)]
    public void TheCombinersKind_IsTheNearestDohertyType(double main, double peaking, string name, double mainOver, double peakingOver)
    {
        var k = Phasing.Classify(main, peaking);
        Assert.Equal(name, k.Name);
        Assert.Equal(mainOver, k.MainOver, 9);
        Assert.Equal(peakingOver, k.PeakingOver, 9);
    }

    /// <summary>A flat 20 MHz carrier 40 dB over a flat floor: 1 MHz outside it holds a twentieth of the carrier, 40 dB down.</summary>
    [Fact]
    public void EmissionInOneMegahertz_IsTheSpectrumsShareOfTheOutput()
    {
        double[] f = [.. Enumerable.Range(0, 6000).Select(i => -60 + 0.02 * i + 0.01)];
        double[] db = [.. f.Select(x => Math.Abs(x) < 10 ? 0.0 : -40.0)];
        Assert.Equal(49 - 10 * Math.Log10(20 + 100e-4) - 40, Emissions.Dbm(f, db, 49, 14, 1), 6);
    }
}
