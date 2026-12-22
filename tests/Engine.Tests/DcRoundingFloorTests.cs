using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using Xunit;

namespace CircuitRF.Engine.Tests;

/// <summary>
/// A microstrip tee is one node at DC, stamped as a 1e9 S conductance. With amperes through it, its rows sum terms near 1e10 A and
/// the nearest representable answer leaves about 1e-6 A in them: a linear bias tee was reported as not converged though every
/// Newton step had stopped at 1e-15 V. A residual at the rounding floor of its row's terms is converged.
/// </summary>
public sealed class DcRoundingFloorTests
{
    [Fact]
    public void ABiasTeeIntoALowImpedancePortConverges()
    {
        const string cnl = """
            MLIN:TL4  d  t1  W=44 mil  L=100 mil  H=0.000508  T=3.5e-05  Er=3.66  Sigma=58000000  TanD=0.0037
            MTEE:T2  t1  t2  t3  W1=44 mil  W2=44 mil  W3=86 mil  H=0.000508  T=3.5e-05  Er=3.66  Sigma=58000000  TanD=0.0037
            MLIN:TL6  t2  out  W=44 mil  L=300 mil  H=0.000508  T=3.5e-05  Er=3.66  Sigma=58000000  TanD=0.0037
            MLIN:TLB  t3  vdd  W=86 mil  L=850 mil  H=0.000508  T=3.5e-05  Er=3.66  Sigma=58000000  TanD=0.0037
            Port:P1  out  0  Num=1  Z=10 Ohm
            Vdc:V1  vdd  0  Vdc=28 V
            analysis DC1 type=dc
            """;
        var (lib, tb) = new CnlReader().Read(cnl);
        var nl = new Elaborator(lib).Elaborate(tb);
        var dc = NonlinearDcEngine.Run(nl);
        Assert.True(dc.Converged, $"residual {dc.FinalResidual:G3}");
        Assert.Equal(28.0, dc.NodeVoltages[nl.Nodes.GetOrAssign("out") - 1], 6);
    }
}
