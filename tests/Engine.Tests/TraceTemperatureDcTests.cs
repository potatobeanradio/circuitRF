using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using Xunit;

namespace CircuitRF.Engine.Tests;

/// <summary>brief DOH-9 — a microstrip line stating Kth reports its temperature after a DC run.</summary>
public sealed class TraceTemperatureDcTests
{
    /// <summary>0.5 mm of 35 µm copper on a 0.5 mm board of k = 0.6 W/(m·K) over an 85 °C plate, 4.2 A: the rise recorded with
    /// the board-only conductance of ThermalConductancePerM; the 3D thermal solver's fixed-heat line reads 5 % below it.</summary>
    [Fact]
    public void A_HalfMillimetreLine_At4p2A_RisesByItsRecordedValue()
    {
        var (lib, tb) = new CnlReader().Read("""
            Idc:I1 a 0 Idc=4.2
            MLIN:TL1 a 0 W=0.5 mm L=30 mm H=0.5 mm T=35 um Er=3.5 Sigma=5.8e7 TanD=0 Kth=0.6 TempBase=85
            analysis DC1 type=dc
            """);
        using var nl = new Elaborator(lib).Elaborate(tb);
        var ds = DcResultPacker.Pack(NonlinearDcEngine.Run(nl), nl);
        Assert.Equal(19.880, ds[TraceTemperatureCubes.Cube].RealValues[0] - 85, 3);
    }
}
