using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Engine;
using Xunit;

namespace CircuitRF.Engine.Tests;

/// <summary>A node joined to the rest through 1e12 Ω that also steers a device: no residual in amperes sees it wrong by a volt.</summary>
public sealed class DcHighImpedanceNodeTests
{
    /// <summary>
    /// <c>b</c> is fed from the drain through 1e12 Ω, returns through a resistance that rises as the channel closes, and adds
    /// to the gate voltage. Pushed negative it closes the channel, its return current falls, and Newton's method walks it
    /// further down: the solve used to stop there, at no current. The channel carries 1.16 mA.
    /// </summary>
    [Fact]
    public void ANodeThatTurnsItsDeviceOff_IsFollowedBackToTheOperatingPoint()
    {
        const string Open = "1+tanh(sinh(max(-10,min(10,0.5*(_v1+_v3+1.5+0.03*_v2)))))";
        var (lib, tb) = new CnlReader().Read($"""
            Vdc:VG g 0 Vdc=-6
            Vdc:VD db 0 Vdc=15
            R:RM db d R=0.2
            R:RS s 0 R=1
            R:RB d b R=1e12
            SDD:X1 g s d s b s t 0 I[1,0]=0 I[2,0]=({Open})*(1-0.002*_v4)*tanh(_v2) I[3,0]=_v3/(1000+1000/max({Open},1e-12)) I[4,0]=_v4/5-_v2*({Open})*(1-0.002*_v4)*tanh(_v2)
            analysis DC1 type=dc
            """);
        using var nl = new Elaborator(lib).Elaborate(tb);
        var r = NonlinearDcEngine.Run(nl);
        double V(string n) => r.NodeVoltages[nl.Nodes.GetOrAssign(n) - 1];

        Assert.True(r.Converged);
        Assert.InRange(V("s"), 1.163e-3, 1.164e-3);                     // 1 Ω source resistor: volts are amperes
        Assert.InRange(V("b") - V("s"), 0, 1e-4);
    }

    /// <summary>
    /// The same node, with the resistance following a separate unknown (<c>m</c>). Here the direct solve and the steps in
    /// time both end with the channel closed and the currents balanced; only the sources brought up in settled steps arrive.
    /// </summary>
    [Fact]
    public void APointThatPassesButNeverSettles_IsReachedByRampingTheSources()
    {
        const string Open = "1+tanh(sinh(max(-10,min(10,1.5*(_v1+0.3*_v3+1.5+0.03*_v2)))))";
        var (lib, tb) = new CnlReader().Read($"""
            Vdc:VG g 0 Vdc=-2
            Vdc:VD db 0 Vdc=10
            R:RM db d R=0.2
            R:RS s 0 R=1
            R:RB d b R=1e12
            SDD:X1 g s d s b s t 0 m 0 I[1,0]=0 I[2,0]=0.1*({Open})*(1-0.002*_v4)*tanh(_v2) I[3,0]=_v3/(1000+1000/max(_v5,1e-9)) I[4,0]=_v4/5-_v2*0.1*({Open})*(1-0.002*_v4)*tanh(_v2) I[5,0]=_v5-({Open})
            analysis DC1 type=dc
            """);
        using var nl = new Elaborator(lib).Elaborate(tb);
        var r = NonlinearDcEngine.Run(nl);

        Assert.True(r.Converged);
        Assert.InRange(r.NodeVoltages[nl.Nodes.GetOrAssign("s") - 1], 0.0611, 0.0612);
    }
}
