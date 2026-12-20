using System.Globalization;
using System.Numerics;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Engine;
using Xunit;

namespace CircuitRF.Engine.Tests.Devices;

/// <summary>
/// BONDPAD through the engine: fed at its centre it is two open MLIN stubs of L/2 in parallel, so it matches two MLINs
/// left open at their far ends, each run on by the open end's extension Δl, wired by hand. Lossless, because the open
/// end is a capacitance with no loss of its own; the two then differ only by its (βΔl)²/3 approximation.
/// </summary>
public class BondPadSParamTests
{
    private static Complex S11(string cnl, double freqHz)
    {
        var (lib, tb) = new CnlReader().Read(cnl);
        return (Complex)SParameterEngine.Run(new Elaborator(lib).Elaborate(tb), [freqHz])["S"][0, 0, 0];
    }

    private static string F(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    [Theory]
    [InlineData(5e9)]
    [InlineData(20e9)]
    public void ABondPad_IsTwoOpenStubsFromItsCentre(double f)
    {
        const double w = 100e-6, l = 120e-6, h = 100e-6, t = 3e-6, er = 12.9;
        const string sub = "H=100e-6 T=3e-6 Er=12.9 Sigma=1e15 TanD=0";
        double dl = MicrostripOpenEnd.Extension(w, h, er,
            new MicrostripLineModel(w, l / 2, h, t, er, 1e15, 0, "x").LineParameters(0.0).EeffStatic);

        var pad = S11($"""
            Port:P1 a 0 Num=1 Z=50 Ohm
            BONDPAD:B1 a W={F(w)} L={F(l)} {sub}
            """, f);
        var hand = S11($"""
            Port:P1 a 0 Num=1 Z=50 Ohm
            MLIN:H1 a e1 W={F(w)} L={F(l / 2 + dl)} {sub} OpenEnd=no
            MLIN:H2 a e2 W={F(w)} L={F(l / 2 + dl)} {sub} OpenEnd=no
            """, f);

        Assert.True((pad - hand).Magnitude < 1e-3, $"S11 at {f / 1e9} GHz: {pad} vs {hand}");
        Assert.True(pad.Phase < 0, "a pad to ground is capacitive");
    }
}
