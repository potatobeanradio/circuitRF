using CircuitRF.Design.Layout.Em;
using CircuitRF.Engine.Em3d;

namespace CircuitRF.Ui.Tests.Em3d;

/// <summary>Bond wires as upright ribbons: the width that keeps the inductance, a ribbon that stands on its pads, and what stays round.</summary>
public class Em3dRibbonWiresTests
{
    private const double D = 50.8e-6;

    private static Em3dSolid Wire(string name, double y, double sideways = 0)
    {
        double[] x = [0, 0.1e-3, 0.4e-3, 1.0e-3, 1.6e-3, 1.9e-3, 2.0e-3], z = [0, 0, 0.3e-3, 0.4e-3, 0.3e-3, 0, 0];
        var path = x.Select((v, i) => new Point3(v, y + (i == 3 ? sideways : 0), z[i] + D / 2)).ToList();
        var rings = path.Select(p => (IReadOnlyList<Point3>)[.. Enumerable.Range(0, 6).Select(k => new Point3(p.X, p.Y + D / 2 * Math.Cos(k * Math.PI / 3), p.Z + D / 2 * Math.Sin(k * Math.PI / 3)))]).ToList();
        return new Em3dSolid(name, "Gold", Em3dRole.Conductor, new Em3dSweep(path, Em3dSection.Hexagon, D, rings), 0);
    }

    private static Em3dProblem Problem(params Em3dSolid[] solids)
    {
        var a = Em3dBoundaryKind.Absorbing;
        return new Em3dProblem(solids, [], [new Em3dMaterial("Gold", 1, null, 0, 1, 4.1e7)], [], new Em3dAirBox(new Point3(-1e-2, -1e-2, -1e-3), new Point3(1e-2, 1e-2, 1e-2), new Em3dFaces(a, a, a, a, a, a)),
                               new Em3dFrequency(1e9, 1e9, 1, Em3dSweepKind.Linear), 25);
    }

    [Fact]
    public void TheWidthIsFourRadiiAloneAndNarrowerInARow()
    {
        Assert.Equal(2 * D, Em3dRibbonWires.Width(D, double.PositiveInfinity), 12);
        Assert.Equal(2 * D, Em3dRibbonWires.Width(D, 1), 9);
        // a strip row and a wire row at the same pitch store the same energy where sinh(πc/p)/2 = πa/p
        double p = 100e-6, c = Em3dRibbonWires.Width(D, p) / 2;
        Assert.Equal(Math.PI * D / 2 / p, Math.Sinh(Math.PI * c / p) / 2, 9);
    }

    [Fact]
    public void ARowBecomesSheetsOnItsPads_AndAWireOutOfItsPlaneStaysRound()
    {
        var made = Em3dRibbonWires.Apply(Problem(Wire("wire/A/1", 0), Wire("wire/A/2", 0.1e-3), Wire("wire/A/3", 0.2e-3), Wire("wire/B/1", 1e-3, sideways: 0.05e-3)), out string? note);

        Assert.Equal(["wire/B/1"], made.Solids.Select(s => s.Name));
        Assert.Equal(["wire/A/1", "wire/A/2", "wire/A/3"], made.Sheets.Select(s => s.Name));
        Assert.Contains("3 bond wire(s)", note);
        var middle = made.Sheets[1];
        var world = middle.Outline.Select(q => middle.Frame!.World(q.X, q.Y, 0)).ToList();
        double pad = 0.5 * D - 0.5 * D * Math.Sin(Math.PI / 3);
        Assert.Equal(pad, world.Min(q => q.Z), 9);
        Assert.All(world, q => Assert.Equal(0.1e-3, q.Y, 9));
        // both feet lie along their pads
        Assert.Equal(4, world.Count(q => Math.Abs(q.Z - pad) < 1e-9));
        // the round wire's resistance at 0 Hz, whatever the ribbon's metal is made for its loss
        double sigma = made.Materials.Single(m => m.Name == middle.Material).SigmaSm;
        Assert.Equal(1, middle.ThicknessM * Em3dRibbonWires.Width(D, 0.1e-3) * sigma / (Math.PI * D * D / 4 * 4.1e7), 9);
    }

    /// <summary>A gate row and a drain row across the die are one region, so their mutual inductance is meshed; the other amplifier has its own; one drawn wins.</summary>
    [Fact]
    public void RowsAcrossADieShareOneMeshRegion()
    {
        var gate = Wire("wire/G2/1", 0);
        var drain = Wire("wire/D2/1", 0) is var w && w.Primitive is Em3dSweep s ? w with { Primitive = s with { Path = [.. s.Path.Select(p => p with { X = p.X + 2.3e-3 })], Rings = [.. s.Rings.Select(r => (IReadOnlyList<Point3>)[.. r.Select(p => p with { X = p.X + 2.3e-3 })])] } } : w;
        var problem = Problem(gate, drain, Wire("wire/other/1", 5e-3));
        var made = Em3dRibbonWires.Apply(problem, out _).MeshRegions;
        Assert.Equal(2, made.Count);
        Assert.True(made[0].Min.X < 0 && made[0].Max.X > 4.3e-3 && made[0].Max.Z > 0.4e-3 + D);
        var drawn = new Em3dMeshRegion("mine", new Point3(1e-3, -1e-4, 0), new Point3(2e-3, 1e-4, 1e-3), 1e-4, null);
        Assert.Equal(["mine", "Bond wires 2"], Em3dRibbonWires.Apply(problem with { MeshRegions = [drawn] }, out _).MeshRegions.Select(r => r.Name));
    }

    [Fact]
    public void ASetupKeepsRibbonAndSaysNothingOfRound()
    {
        Assert.DoesNotContain("BondWires", EmSetupPersistence.Serialize(new EmSetup { Name = "s" }));
        Assert.Equal(Em3dBondWires.Ribbon, EmSetupPersistence.Deserialize(EmSetupPersistence.Serialize(new EmSetup { Name = "s", BondWires = Em3dBondWires.Ribbon })).BondWires);
    }
}
