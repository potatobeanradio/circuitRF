namespace CircuitRF.PaDesign.Tests;

/// <summary>The solder joint under a package's flange, and what is above it.</summary>
public sealed class FlangeThermalTests
{
    private static readonly FlangeStack Stack = new() { X = 19.4e-3, Y = 8.3e-3 };

    /// <summary>Heat over the whole flange, on a heat sink no wider than it, flows straight down: each layer's rise is its thickness over its conductivity.</summary>
    [Fact]
    public void HeatOverTheWholeFlange_IsTheLayersInSeries()
    {
        var s = Stack with { SinkPast = 0, DieK = _ => 200 };
        double q = 50 / (s.X * s.Y);
        var t = new FlangeThermal(s, [new(0, 0, s.X, s.Y, 50)]).At(85);
        double solder = 85 + q * (s.SinkThick / s.SinkK + s.SolderThick / s.SolderK), flange = solder + q * s.FlangeThick / s.FlangeK;
        Assert.Equal(solder, t.SolderC, 3);
        Assert.Equal(flange, t.FlangeC, 3);
        Assert.Equal(flange + q * (s.AttachThick / s.AttachK + s.DieThick / 200), t.DieC[0], 3);
    }

    /// <summary>The heat sink temperature the solder allows puts its hottest point at the limit.</summary>
    [Fact]
    public void TheMostTheHeatSinkMayBe_PutsTheSolderAtItsLimit()
    {
        var m = new FlangeThermal(Stack, [new(-4.445e-3, 1.2e-3, 2.2e-3, 0.25e-3, 33), new(4.445e-3, 1.2e-3, 4.8e-3, 0.25e-3, 20)]);
        Assert.Equal(105, m.At(m.MostSink(105)).SolderC, 6);
        Assert.InRange(m.At(85).SolderC, 94.6, 96.4);   // 95.65 by circuitRF's 3D FEM of the same solids
    }

    /// <summary>The board's temperature goes to its lines alone, so a bench without it is the bench it was.</summary>
    [Fact]
    public void TheBoardsTemperature_GoesToItsLines()
        => Assert.Equal("  MLIN:TL1 a b W=1 mm L=2 mm TempBase=86\n  C:C1 a 0 C=1e-12", PackagedPlacement.OnBoardAt("  MLIN:TL1 a b W=1 mm L=2 mm\n  C:C1 a 0 C=1e-12", 86));
}
