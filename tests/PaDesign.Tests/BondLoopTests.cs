using CircuitRF.WBond;

namespace CircuitRF.PaDesign.Tests;

public class BondLoopTests
{
    /// <summary>The wire a design is solved with is the wire the layout draws between the same feet at the same height.</summary>
    [Theory]
    [InlineData(100_000, 100_000, 2_100_000)]     // die to capacitor
    [InlineData(100_000, 792_000, 1_292_000)]     // die to lead
    public void TheDesignedWire_IsTheOneTheLayoutDraws(long z0, long z1, long top)
    {
        Point3 a = new(0, 0, z0), b = new(120_000, 2_690_000, z1);
        var drawn = LoopShape.CreateSeedWire(a, b, 50_800, "Gold", top - Math.Min(z0, z1)).Points;
        var designed = BondLoop.Arch((a.X, a.Y, a.Z), (b.X, b.Y, b.Z), top);
        Assert.Equal(drawn.Count, designed.Length);
        for (int i = 0; i < drawn.Count; i++)
        {
            Assert.InRange(designed[i].X - drawn[i].X, -2, 2);
            Assert.InRange(designed[i].Y - drawn[i].Y, -2, 2);
            Assert.InRange(designed[i].Z - drawn[i].Z, -2, 2);
        }
    }
}
