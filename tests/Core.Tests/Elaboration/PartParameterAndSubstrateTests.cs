using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;

namespace CircuitRF.Core.Tests.Elaboration;

/// <summary>What a placed part makes of its own declaration: a size stated at its default, and a line with no substrate.</summary>
public class PartParameterAndSubstrateTests
{
    private static ElaboratedNetlist Elaborate(string cnl)
    {
        var (lib, tb) = new CnlReader().Read(cnl);
        return new Elaborator(lib).Elaborate(tb);
    }

    /// <summary>A parameter stated equal to its default gives the answer leaving it out gives, also where the attribute
    /// using it has a unit of its own.</summary>
    [Theory]
    [InlineData("W=50 um")]
    [InlineData("W=50e-6")]
    public void StatingTheDefault_ChangesNothing(string stated)
    {
        var nl = Elaborate($"""
            part:X1 a 0
            part:X2 b 0 {stated}
            define part (p n)
              parameters W=50 um
              R:R1 p n R=(W+2e-6)*1e3 kOhm
            end part
            """);
        double[] r = [.. nl.Components.Where(c => c.ComponentType == "R").Select(c => c.Parameters["R"].AsReal())];
        Assert.Equal(2, r.Length);
        Assert.Equal(r[0], r[1]);
    }

    /// <summary>A part carries no technology, so a line inside one that states no substrate is named.</summary>
    [Theory]
    [InlineData("", true)]
    [InlineData(" H=100 um Er=10", false)]
    public void ALineInAPart_WithoutASubstrate_IsNamed(string substrate, bool warned)
    {
        var nl = Elaborate($"""
            part:X1 a 0
            define part (p n)
              MLIN:TL1 p n W=20 um L=200 um{substrate}
            end part
            """);
        Assert.Equal(warned, nl.Warnings.Any(w => w.Contains("states no substrate", StringComparison.Ordinal)));
    }
}
