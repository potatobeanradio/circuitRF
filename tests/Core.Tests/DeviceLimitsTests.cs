using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using Xunit;

namespace CircuitRF.Core.Tests;

/// <summary>The <c>limits</c> line: its keys, its refusals, and its round trip through the writer.</summary>
public class DeviceLimitsTests
{
    private static readonly string[] Npn = ["c", "b", "e"];

    private const string Cell = """
        define npn (c b e)
          parameters Nx=2
          BJT_NPN:Q1 c b e Is=1e-16 Bf=100
          limits Vce_max=4 V Vbe_min=-1.5 V Ic_max=6m*Nx A Pdiss_max=150 mW Tj_max=150
        end

        """;

    [Fact]
    public void TheKeysParse()
    {
        var vce = DeviceLimits.Parse("X1", "npn", "Vce_max", Npn, 4);
        Assert.Equal((LimitQuantity.Voltage, 0, 2, true), (vce.Quantity, vce.PinA, vce.PinB, vce.IsMax));
        var veb = DeviceLimits.Parse("X1", "npn", "Veb_max", Npn, 1.5);
        Assert.Equal((2, 1), (veb.PinA, veb.PinB));
        var ic = DeviceLimits.Parse("X1", "npn", "IC_MIN", Npn, -1);
        Assert.Equal((LimitQuantity.Current, 0, false), (ic.Quantity, ic.PinA, ic.IsMax));
        Assert.Equal(LimitQuantity.Power, DeviceLimits.Parse("X1", "npn", "Pdiss_max", Npn, 0.1).Quantity);
        Assert.Equal(LimitQuantity.Temperature, DeviceLimits.Parse("X1", "npn", "Tj_max", Npn, 150).Quantity);
        Assert.Equal("Vca", DeviceLimits.Parse("X1", "diode", "Vca_max", ["a", "c"], 1).Name);
    }

    [Theory]
    [InlineData("Vcx_max", "a pin")]
    [InlineData("Vce", "is not a device limit")]
    [InlineData("Foo_max", "is not a device limit")]
    [InlineData("Tj_min", "take only _max")]
    [InlineData("Pdiss_min", "take only _max")]
    public void ABadKey_IsRefusedByName(string key, string says)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => DeviceLimits.Parse("X1", "npn", key, Npn, 1));
        Assert.Contains(key, ex.Message);
        Assert.Contains(says, ex.Message);
    }

    [Fact]
    public void AnAmbiguousPinSplit_IsRefused()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => DeviceLimits.Parse("X1", "c", "Vabb_max", ["a", "ab", "b", "bb"], 1));
        Assert.Contains("a–bb or ab–b", ex.Message);
    }

    [Fact]
    public void AMinNotBelowItsMax_IsRefused()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            DeviceLimits.Resolve("X1", "npn", Npn, [("Vce_max", 4.0), ("Vce_min", 4.0)]));
        Assert.Contains("Vce_min=4 is not below Vce_max=4", ex.Message);
    }

    [Fact]
    public void TheLimits_AreEvaluatedInTheCellScope_AndAnInstanceOverridesKeyByKey()
    {
        var (lib, tb) = new CnlReader().Read(Cell + """
            Vdc:VCC vcc 0 Vdc=3
            npn:X1 vcc vcc 0 Nx=3
            limits X1 Vce_max=3.3 V
            """);
        using var nl = new Elaborator(lib).Elaborate(tb);
        var x1 = Assert.Single(nl.Limited);
        Assert.Equal(["c", "b", "e"], x1.Pins);
        Assert.Equal(3.3, x1.Limits.Single(l => l.Key == "Vce_max").Value, 12);
        Assert.Equal(0.018, x1.Limits.Single(l => l.Key == "Ic_max").Value, 12);
        Assert.Equal(0.15, x1.Limits.Single(l => l.Key == "Pdiss_max").Value, 12);
        Assert.Equal(150, x1.Limits.Single(l => l.Key == "Tj_max").Value, 12);
    }

    [Fact]
    public void AnOverrideNamingNoCell_OrABarePrimitive_IsRefused()
    {
        var (lib, tb) = new CnlReader().Read(Cell + "npn:X1 c b 0\nR:R1 c 0 R=1k\nlimits X9 Vce_max=1 V\n");
        Assert.Contains("names no cell instance", Assert.Throws<InvalidOperationException>(() => new Elaborator(lib).Elaborate(tb)).Message);
        (lib, tb) = new CnlReader().Read(Cell + "npn:X1 c b 0\nR:R1 c 0 R=1k\nlimits R1 Vce_max=1 V\n");
        Assert.Contains("wrap the device in a define", Assert.Throws<InvalidOperationException>(() => new Elaborator(lib).Elaborate(tb)).Message);
    }

    [Fact]
    public void ALimitsLine_RoundTripsThroughTheWriter_InsideADefineAndAtTopLevel()
    {
        var (lib, tb) = new CnlReader().Read(Cell + "npn:X1 c b 0\nlimits X1 Vce_max=3.3 V Tj_max=125\n");
        string text = CnlWriter.Write(tb, lib);
        Assert.Contains("  limits Vce_max=4 V Vbe_min=-1.5 V Ic_max=6m*Nx A Pdiss_max=150 mW Tj_max=150", text);
        Assert.Contains("limits X1 Vce_max=3.3 V Tj_max=125", text);
        var (lib2, tb2) = new CnlReader().Read(text);
        Assert.Equal(CnlWriter.Write(tb, lib), CnlWriter.Write(tb2, lib2));
        Assert.Equal(5, lib2.Cells.Single().Limits.Count);
    }

    [Fact]
    public void AVariableNamedLimits_IsStillAVariable_AndABadToken_IsRefusedAtRead()
    {
        var (_, tb) = new CnlReader().Read("limits = 3\nR:R1 a 0 R=limits\n");
        Assert.Contains(tb.GlobalVariables, v => v.Name == "limits");
        Assert.Throws<CnlReadException>(() => new CnlReader().Read("define d (a c)\n  limits Vca_max\nend\n"));
    }
}
