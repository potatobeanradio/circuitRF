using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using Xunit;

namespace CircuitRF.Core.Tests.Elaboration;

/// <summary>
/// A cell the netlist defines under the name of a built-in component — a schematic cell called Amp — is placed as that cell.
/// The elaborator used to ask whether a name was a built-in before it asked whether the netlist defined it, so the instance
/// became the built-in behavioural amplifier on the same nets and the cell's contents were never read.
/// </summary>
public sealed class CellNamedLikeAPrimitiveTests
{
    [Fact]
    public void ADefinedCell_WinsOverTheBuiltInOfItsName()
    {
        const string netlist = """
            define Amp (IN OUT VG VD)
              R:R1 IN OUT R=50 Ohm
            end Amp
            Amp:X1  a  b  g  d
            Port:P1  a  0  Num=1  Z=50 Ohm
            Port:P2  b  0  Num=2  Z=50 Ohm
            """;
        var (lib, tb) = new CnlReader().Read(netlist, "tb");
        using var nl = new Elaborator(lib).Elaborate(tb);
        var parts = nl.Components.Where(c => c.InstancePath.StartsWith("X1", StringComparison.Ordinal)).ToList();
        Assert.Equal("R", Assert.Single(parts).ComponentType);
    }
}
