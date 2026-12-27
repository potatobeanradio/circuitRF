using CircuitRF.Core.Design;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Engine.Envelope;
using Xunit;

namespace CircuitRF.Engine.Tests.Envelope;

/// <summary>A device that holds a voltage, with a supply straight on one of its pins, runs in the envelope and gives its closed form.</summary>
public sealed class EnvelopeHeldVoltageTests
{
    [Fact]
    public void AHeldVoltage_WithASupplyOnTheDevicesPin_DeliversItsClosedForm()
    {
        var (lib, tb) = new CnlReader().Read("""
            MOD_Source:S1 a 0 Fc=1 GHz Pavg=-10 Z=50 Record=0.1e-3 Carrier[1]="CW;BW=1MHz;Off=0;P=0"
            R:RIN a 0 R=50
            Vdc:VCC vcc 0 Vdc=2
            SDD:E1 out 0 a 0 vcc 0 V[1]=_v3*_v2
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
}
