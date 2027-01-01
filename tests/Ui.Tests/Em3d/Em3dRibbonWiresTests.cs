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

    /// <summary>A loop that goes straight up off its ball before it turns is a ribbon and a sheet as any other.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public void ALoopThatRisesStraightUpIsARibbonToo(bool rows)
    {
        static Em3dSolid Riser(string name, double y)
        {
            double[] x = [0, 0.05e-3, 0.05e-3, 0.15e-3, 0.6e-3, 0.7e-3], z = [0, 0, 0.2e-3, 0.3e-3, 0, 0];
            var path = x.Select((v, i) => new Point3(v, y, z[i] + D / 2)).ToList();
            var rings = path.Select(p => (IReadOnlyList<Point3>)[.. Enumerable.Range(0, 6).Select(k => new Point3(p.X, p.Y + D / 2 * Math.Cos(k * Math.PI / 3), p.Z + D / 2 * Math.Sin(k * Math.PI / 3)))]).ToList();
            return new Em3dSolid(name, "Gold", Em3dRole.Conductor, new Em3dSweep(path, Em3dSection.Hexagon, D, rings), 0);
        }
        var made = Em3dRibbonWires.Apply(Problem(Riser("wire/A/1", 0), Riser("wire/A/2", 0.1e-3)), out _, rows);

        Assert.Empty(made.Solids);
        Assert.Equal(rows ? 3 : 2, made.Sheets.Count);      // a row: the riser, the turn and the way down
        double top = made.Sheets.Max(sh => sh.Outline.Max(q => sh.Frame!.World(q.X, q.Y, 0).Z));
        Assert.InRange(top, 0.3e-3, 0.4e-3);
        // the riser stands upright, as wide as the rest of the ribbon
        if (!rows)
        {
            double pad = 0.5 * D - 0.5 * D * Math.Sin(Math.PI / 3), half = Em3dRibbonWires.Width(D, 0.1e-3) / 2;
            var world = made.Sheets[0].Outline.Select(q => made.Sheets[0].Frame!.World(q.X, q.Y, 0)).ToList();
            Assert.Contains(world, q => Math.Abs(q.Z - pad) < 1e-9 && Math.Abs(q.X - 0.05e-3 - half) < 1e-9);
        }
        Assert.Equal(2, made.WireLinks.Count);
    }

    /// <summary>At 0 Hz a wire that is not meshed is a resistor of its own length between its feet; one out of its plane stays a solid.</summary>
    [Fact]
    public void WiresAreResistorsBetweenTheirFeet_AtZeroHertz()
    {
        var made = Em3dRibbonWires.AsLinks(Problem(Wire("A", 0), Wire("B", 0.2e-3), Wire("C", 0.4e-3, 0.1e-3)));
        Assert.Equal(["A", "B"], made.WireLinks.Select(l => l.Name));
        Assert.All(made.WireLinks, l => Assert.InRange(l.Ohms, 1e-4, 1));
        Assert.Equal("C", Assert.Single(made.Solids, s => s.Primitive is Em3dSweep).Name);
    }

    [Fact]
    public void ATetrahedronInOnePlaneIsFlat_AndAThinOneIsNot()
    {
        double[] nodes = [0, 0, 0, 30, 0, 0, 10, 0, 25, 20, 0, 5, 10, 0.05, 10];
        Assert.True(CircuitRF.Design.Em3d.Em3dDcLowering.IsFlat(nodes, [0, 1, 2, 3]));
        Assert.False(CircuitRF.Design.Em3d.Em3dDcLowering.IsFlat(nodes, [0, 1, 2, 4]));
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

    /// <summary>A row is one strip of sheets that carries the row's own inductance and reaches past its outer wires; a wire of another row between two of them
    /// splits it there, and the sheets end at their wires on that side.</summary>
    [Fact]
    public void ARowIsOneSheetAStep_SplitWhereAnotherRowsWirePasses()
    {
        var four = new[] { 0, 0.2e-3, 0.4e-3, 0.6e-3 }.Select((y, i) => Wire($"wire/A/{i + 1}", y)).ToArray();
        var made = Em3dRibbonWires.Apply(Problem(four), out _, rows: true);
        Assert.Empty(made.Solids);
        Assert.Equal(4, made.Sheets.Count);
        // the wires' resistance and own inductance on the sheet's width, whatever that is
        static double Wide(Em3dSheet x) { var b = x.WorldBounds(); return b.Y1 - b.Y0; }
        Assert.All(made.Sheets, s => Assert.Equal(Wide(s) / 4, s.Wires!.ShareM, 9));
        Assert.All(made.Sheets, s => Assert.Equal(2e-7 * Wide(s) / 4 * Math.Log(0.2e-3 / (Math.PI * D)), s.Wires!.InductanceH, 15));
        Assert.True(made.Sheets.Max(s => s.WorldBounds().Y1) > 0.6e-3 + 10e-6);
        Assert.Equal(4, made.WireLinks.Count);

        // a lower loop between the second and the third
        var low = Wire("wire/B/1", 0.3e-3) is var w && w.Primitive is Em3dSweep s0 ? w with { Primitive = s0 with { Path = [.. s0.Path.Select(q => q with { Z = D / 2 + (q.Z - D / 2) / 2 })] } } : w;
        made = Em3dRibbonWires.Apply(Problem([.. four, low]), out _, rows: true);
        Assert.Equal(8, made.Sheets.Count(s => s.Wires is not null));
        Assert.All(made.Sheets.Where(s => s.Wires is not null), s => Assert.Equal(Wide(s) / 2, s.Wires!.ShareM, 9));
        Assert.DoesNotContain(made.Sheets.Where(s => s.Wires is not null), s => s.WorldBounds() is var b && b.Y0 < 0.3e-3 && b.Y1 > 0.3e-3);
    }

    [Fact]
    public void ThinFilmsAreLeftOutWhenAsked_AndAWallNearMetalIsSaidToBeNear()
    {
        static Em3dSolid Box(string name, Em3dRole role, double z0, double z1) => new(name, name, role, new Em3dBox(new Point3(0, 0, z0), new Point3(1e-3, 1e-3, z1)), 0);
        var problem = Problem(Box("Film", Em3dRole.Dielectric, 1e-4, 1.01e-4), Box("Body", Em3dRole.Dielectric, 0, 1e-4), Box("Gold", Em3dRole.Conductor, 1.01e-4, 1.02e-4));
        var notes = new List<string>();
        Assert.Equal(["Body", "Gold"], CircuitRF.Design.Layout.Em3d.Em3dGenerator.WithoutFilms(problem, new EmSetup { Name = "s", LeaveOutFilmsUm = 5 }, notes).Solids.Select(s => s.Name));
        Assert.Single(notes);
        Assert.Same(problem, CircuitRF.Design.Layout.Em3d.Em3dGenerator.WithoutFilms(problem, new EmSetup { Name = "s" }, notes));

        // 1.1 mm to the nearest wall: an eighth of a wavelength is 37 mm at 1 GHz, 0.37 mm at 100
        Assert.Equal(1.101e-3, CircuitRF.Design.Em3d.EmergeLoweringRules.NearFace(problem)!.Value, 9);
        Assert.Null(CircuitRF.Design.Em3d.EmergeLoweringRules.NearFace(problem with { Frequency = new Em3dFrequency(1e11, 1e11, 1, Em3dSweepKind.Linear) }));
    }

    /// <summary>Without its wires a driven run is of another circuit: only an eigenmode run leaves them out.</summary>
    [Fact]
    public void OnlyAnEigenmodeRunLeavesTheWiresOut()
    {
        var problem = Problem(Wire("wire/A/1", 0));
        foreach (var (type, solids) in new[] { (Em3dProblemType.Driven, 1), (Em3dProblemType.Eigenmode, 0) })
        {
            var notes = new List<string>();
            var setup = new EmSetup { Name = "s", Solver3D = Em3dSolverChoice.One(Em3dSolverId.Emerge), Problem3D = type, BondWires = Em3dBondWires.None };
            Assert.Equal(solids, CircuitRF.Design.Layout.Em3d.Em3dGenerator.BondWires(problem, setup, notes).Solids.Count);
            Assert.Single(notes);
        }
    }

    [Fact]
    public void ASetupKeepsRibbonAndSaysNothingOfRound()
    {
        Assert.DoesNotContain("BondWires", EmSetupPersistence.Serialize(new EmSetup { Name = "s" }));
        Assert.Equal(Em3dBondWires.Ribbon, EmSetupPersistence.Deserialize(EmSetupPersistence.Serialize(new EmSetup { Name = "s", BondWires = Em3dBondWires.Ribbon })).BondWires);
    }
}
