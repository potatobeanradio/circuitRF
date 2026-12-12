using System.Globalization;
using System.Numerics;
using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using RfCore.Data;

namespace CircuitRF.Engine.Tests.Linear;

/// <summary>
/// The white noise sources <c>Inoise</c> (a current in parallel) and <c>Vnoise</c> (a voltage in series), against the
/// closed forms of a source on a matched thru: a shunt noise current at the input gives <c>F = 1 + I²·Rs/(4kT₀)</c>, a
/// series noise voltage <c>F = 1 + V²/(4kT₀·Rs)</c>. Each density below makes <c>F = 2</c>, 3.0103 dB.
/// </summary>
public sealed class NoiseSourcePartsTests
{
    private const double Rs = 50, T0 = NoiseMetrics.T0;
    private static readonly double FourKT0 = 4 * NoiseMetrics.Boltzmann * T0;
    private static string N(double x) => x.ToString("R", CultureInfo.InvariantCulture);

    private static DataSet Run(string body)
    {
        var (lib, tb) = new CnlReader().Read(body + "\nanalysis SP1 type=sparam start=1 stop=10 npts=3 Unit=GHz Noise=yes\n");
        var nl = new Elaborator(lib).Elaborate(tb);
        var spa = tb.Analyses.OfType<SParameterAnalysis>().First();
        return SParameterEngine.RunWithStats(nl, spa.Expand(nl.ResolvedGlobals), AnalysisSettings.Default.WithNoise(spa.Noise)).Item1;
    }

    [Fact]
    public void Inoise_InShunt_IsACurrentOfItsDensity()
    {
        var ds = Run($"""
            Port:P1  p 0  Num=1 Z=50 Ohm
            Port:P2  p 0  Num=2 Z=50 Ohm
            Inoise:N1  p 0  I={N(Math.Sqrt(FourKT0 / Rs))}
            """);
        Assert.All(ds["NF"].RealValues, nf => Assert.Equal(10 * Math.Log10(2), nf, 9));
    }

    /// <summary>A short to the signal (S21 = 1, S11 = 0, at every frequency) and a voltage of its density to the noise.</summary>
    [Fact]
    public void Vnoise_InSeries_IsAShortAndAVoltageOfItsDensity()
    {
        var ds = Run($"""
            Port:P1  p1 0  Num=1 Z=50 Ohm
            Port:P2  p2 0  Num=2 Z=50 Ohm
            Vnoise:N1  p1 p2  V={N(Math.Sqrt(FourKT0 * Rs))}
            """);
        var s = ds["S"];
        for (int k = 0; k < 3; k++)
        {
            Assert.True(Complex.Abs((Complex)s[k, 1, 0] - 1) < 1e-9, $"S21 {(Complex)s[k, 1, 0]}");
            Assert.True(Complex.Abs((Complex)s[k, 0, 0]) < 1e-9, $"S11 {(Complex)s[k, 0, 0]}");
        }
        Assert.All(ds["NF"].RealValues, nf => Assert.Equal(10 * Math.Log10(2), nf, 9));
    }

    [Fact]
    public void ANegativeDensity_IsRefused()
    {
        var e = Assert.ThrowsAny<Exception>(() => Run("""
            Port:P1  p 0  Num=1 Z=50 Ohm
            Port:P2  p 0  Num=2 Z=50 Ohm
            Inoise:N1  p 0  I=-1e-12
            """));
        Assert.Contains("rms noise density", e.ToString());
    }
}
