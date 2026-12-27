using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Engine.Envelope;
using Xunit;

namespace CircuitRF.Engine.Tests.Envelope;

/// <summary>A device that holds a voltage, with a supply straight on one of its pins, runs in the envelope and gives its closed form.</summary>
public sealed class EnvelopeHeldVoltageTests
{
    [Theory]
    [InlineData("SDD:E1 out 0 a 0 vcc 0 V[1]=_v3*_v2")]
    [InlineData("Vdc:VS a s Vdc=0\nR:RS s 0 R=1e8\nSDD:E1 out 0 vcc 0 V[1]=1e8*_v2*_c1 C[1]=VS")]   // the same, off a sensed current
    public void AHeldVoltage_WithASupplyOnTheDevicesPin_DeliversItsClosedForm(string device)
    {
        var (lib, tb) = new CnlReader().Read($"""
            MOD_Source:S1 a 0 Fc=1 GHz Pavg=-10 Z=50 Record=0.1e-3 Carrier[1]="CW;BW=1MHz;Off=0;P=0"
            R:RIN a 0 R=50
            Vdc:VCC vcc 0 Vdc=2
            {device}
            IProbe:Iout out load
            R:RL load 0 R=50
            analysis ENV1 type=env Accuracy=draft MaxHarm=3 Segments=1 Warmup=0 Stop=2e-6
            """);
        using var first = new Elaborator(lib).Elaborate(tb);
        var plan = EnvelopeRunner.Resolve(tb.Analyses.OfType<EnvelopeAnalysis>().Single(), first.ResolvedGlobals);
        var ds = EnvelopeRunner.Run(plan, () => new Elaborator(lib).Elaborate(tb));
        // -10 dBm into 50 Ohm, twice the voltage into 50 Ohm again
        Assert.Equal(-10 + 20 * Math.Log10(2), ds["Pavg_dBm"].RealValues[0], 3);
    }

    /// <summary>The current into port 1 of a block: Z = 50, 0, 0, 50 Ω takes the matched current, and 100 Ω of it into 50 Ω is 4 times the power.</summary>
    [Fact]
    public void APortCurrentOfAMultiPortBlock_IsRead()
    {
        var (lib, tb) = new CnlReader().Read("""
            MOD_Source:S1 a 0 Fc=1 GHz Pavg=-10 Z=50 Record=0.1e-3 Carrier[1]="CW;BW=1MHz;Off=0;P=0"
            Z_Port:B1 a 0 b 0 Z[1,1]=50 Z[1,2]=0 Z[2,1]=0 Z[2,2]=50
            R:RB b 0 R=50
            SDD:E1 out 0 V[1]=100*_c1 C[1]=B1 Cport[1]=1
            IProbe:Iout out load
            R:RL load 0 R=50
            analysis ENV1 type=env Accuracy=draft MaxHarm=3 Segments=1 Warmup=0 Stop=2e-6
            """);
        using var first = new Elaborator(lib).Elaborate(tb);
        var plan = EnvelopeRunner.Resolve(tb.Analyses.OfType<EnvelopeAnalysis>().Single(), first.ResolvedGlobals);
        var ds = EnvelopeRunner.Run(plan, () => new Elaborator(lib).Elaborate(tb));
        Assert.Equal(-10 + 20 * Math.Log10(2), ds["Pavg_dBm"].RealValues[0], 3);
    }
}
