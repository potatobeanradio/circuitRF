using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Engine.Envelope;
using Xunit;

namespace CircuitRF.Engine.Tests.Envelope;

/// <summary><c>Envelope=auto</c> runs carriers far apart as one envelope, and leaves them the lattice where one envelope cannot hold them.</summary>
public sealed class EnvelopeAutoModeTests
{
    [Theory]
    [InlineData(200, "Stop=100e-6", "", "single")]
    [InlineData(200, "Stop=1e-3", "", "auto")]                                      // 7.9 million steps would not fit in memory
    [InlineData(200, "Stop=100e-6 Step=2e-9", "", "auto")]                          // a step stated for the carriers' own envelopes
    [InlineData(700, "Stop=20e-6", "", "auto")]                                     // 2f1 - f2 is below DC
    [InlineData(200, "Stop=100e-6", "P1Tone:LO lo 0 Num=2 Z=50 Ohm P=0 Freq=1.5 GHz\nR:RLO lo 0 R=50 Ohm", "auto")]
    public void CarriersFarApart_AreOneEnvelope_UnlessItCannotHoldThem(double halfMhz, string run, string more, string mode)
    {
        var (lib, tb) = new CnlReader().Read($"""
            MOD_Source:S1 in 0 Fc=2 GHz Pavg=0 Z=50 Ohm Record=0.5e-3 Carrier[1]="CW;BW=20MHz;Off=-{halfMhz}MHz;P=0" Carrier[2]="CW;BW=20MHz;Off={halfMhz}MHz;P=0"
            R:RL in 0 R=50 Ohm
            {more}
            analysis ENV1 type=env MaxHarm=3 {run}
            """);
        using var nl = new Elaborator(lib).Elaborate(tb);
        Assert.Equal(mode, EnvelopeRunner.Settled(EnvelopeRunner.Resolve(tb.Analyses.OfType<EnvelopeAnalysis>().Single(), nl.ResolvedGlobals), nl).Mode);
    }
}
