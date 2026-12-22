using CircuitRF.WBond.Mom;

namespace CircuitRF.WBond.Tests;

/// <summary>An array may return in a plane of its own, a package's pad or flange, at another height than the board's ground.</summary>
public class ArrayPlaneTests
{
    /// <summary>Over a plane at h, below the board's here, an array is the same wires lowered by h over the plane at 0: inductance,
    /// capacitance and the wires' 3D MoM alike. The plane is in the file.</summary>
    [Fact]
    public void OverAPlaneAtH_AnArrayIsItselfLowered()
    {
        const long h = -640_000;
        var raised = TestDesigns.PowerAmplifier(wireCount: 6, arrayCount: 2, pointsPerWire: 5);
        var lowered = WBondIo.Read(WBondIo.Write(raised));
        foreach (var array in raised.Arrays) array.PlaneZNm = h;
        foreach (var wire in raised.AllWires())
            for (int i = 0; i < wire.Points.Count; i++) wire.Points[i] = wire.Points[i] with { Z = wire.Points[i].Z + h };
        raised = WBondIo.Read(WBondIo.Write(raised));

        var (l1, l2) = (InductanceMatrix.Fill(WireMesh.Build(raised)), InductanceMatrix.Fill(WireMesh.Build(lowered)));
        for (int i = 0; i < l1.Order; i++)
            for (int j = 0; j < l1.Order; j++) Assert.Equal(l2[i, j], l1[i, j], 1e-18);
        var (c1, c2) = (CapacitanceReduction.Create(raised, false)!, CapacitanceReduction.Create(lowered, false)!);
        for (int i = 0; i < 2; i++)
            for (int j = 0; j < 2; j++) Assert.Equal(c2.Maxwell(i, j), c1.Maxwell(i, j), 1e-21);
        var (m1, m2) = (MomAssembly.Build(WireMomMesh.Build(raised)), MomAssembly.Build(WireMomMesh.Build(lowered)));
        Assert.Equal(m2.KTilde, m1.KTilde);
        Assert.Equal(m2.H, m1.H);
    }
}
