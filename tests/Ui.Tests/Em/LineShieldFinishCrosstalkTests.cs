using System.Diagnostics;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Engine.Mom.LineSolver;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.Em;

/// <summary>What the Line Calculator's field solver takes over the line and beside it: a finish, a flat shield, a second line.</summary>
public class LineShieldFinishCrosstalkTests(ITestOutputHelper output)
{
    private static readonly LineBoardDetails Bare = LineBoardDetails.Bare;

    private static LineCalcValues Of(LineCalcPart part, params (string Key, double Value)[] boxes)
    {
        var e = LineCalcElements.Of(part);
        var all = e.Physical.Concat(e.Substrate).ToDictionary(b => b.Key, b => b.Default);
        foreach (var (k, v) in boxes) all[k] = v;
        return new(all);
    }

    private static double Z(LineCalcPart part, LineBoardDetails d, params (string, double)[] boxes)
    {
        var a = LineCalcElements.Of(part).AnalyzeField(Of(part, boxes), d).Electrical;
        return a.TryGetValue("Zd", out double zd) ? zd : a["Z0"];
    }

    private static void Near(double expected, double got, double fraction) => Assert.InRange(got / expected, 1 - fraction, 1 + fraction);

    [Fact]
    public void AShield_IsAStriplinesPlane_AndFarAwayIsNotThere()
    {
        const double h = 0.5e-3, t = 35e-6;
        (string, double)[] air = [("W", 1e-3), ("H", h), ("T", t), ("Er", 1), ("TanD", 0)];
        double shielded = Z(LineCalcPart.Microstrip, Bare with { Shield = h + t }, air);
        Near(Z(LineCalcPart.Stripline, Bare, ("W", 1e-3), ("H", 2 * h + t), ("T", t), ("Er", 1), ("TanD", 0)), shielded, 2e-3);

        // Over a line with no plane under it the shield is the only plane: a grounded coplanar line upside down
        (string, double)[] cpw = [("W", 1e-3), ("G", 0.3e-3), ("H", h), ("T", t), ("Er", 1), ("TanD", 0)];
        Near(Z(LineCalcPart.GroundedCoplanar, Bare, cpw), Z(LineCalcPart.Coplanar, Bare with { Shield = h + t }, cpw), 5e-3);

        foreach (var part in new[] { LineCalcPart.Microstrip, LineCalcPart.CoupledMicrostrip, LineCalcPart.Coplanar, LineCalcPart.BroadsideMicrostrip })
            Near(Z(part, Bare), Z(part, Bare with { Shield = 0.1 }), 3e-3);
    }

    [Fact]
    public async Task TheShield_IsSwitchedApartFromTheTechnology_AndKeepsItsHeight()
    {
        var vm = new CircuitRF.Ui.LineCalc.LineCalcViewModel { Element = LineCalcElements.Of(LineCalcPart.Microstrip) };
        await vm.Settled;
        Assert.Null(vm.Section!.Problem.TopGround);
        vm.Shield = true;
        vm["Shield"].Text = "4";
        vm.Import(CircuitRF.Design.Layout.ShippedTechnologies.Load(CircuitRF.Design.Layout.ShippedTechnologies.All[0]));
        await vm.Settled;
        Assert.Equal(4 * vm["Shield"].Unit.Scale, vm.Section!.Problem.TopGround!.Y - vm.Section.Problem.SignalConductors[0].Outline[0].Y, 9);
        Assert.Contains(vm.Results, r => r.Label.StartsWith("Shield changes Z0") && r.Field.Contains('%'));
        vm.Shield = false;
        await vm.Settled;
        Assert.Null(vm.Section!.Problem.TopGround);
        Assert.DoesNotContain(vm.Results, r => r.Label.StartsWith("Shield"));
        vm.Shield = true;
        Assert.Equal("4", vm["Shield"].Text);
    }

    [Theory]
    [InlineData(LineCalcPart.Microstrip)]
    [InlineData(LineCalcPart.CoupledMicrostrip)]
    public void TheLowestShield_ChangesTheImpedanceByWhatItSays(LineCalcPart part)
    {
        var element = LineCalcElements.Of(part);
        var v = Of(part);
        var watch = Stopwatch.StartNew();
        var rows = element.ShieldRows(v, Bare with { Shield = 2e-3 });
        double lowest = rows[1].Value;
        output.WriteLine($"{part}: 2 mm {100 * rows[0].Value:F2} %, 1 % at {lowest * 1e3:F3} mm, {watch.ElapsedMilliseconds} ms");
        Assert.InRange(rows[0].Value, -0.5, 0);
        Assert.InRange(element.ShieldRows(v, Bare with { Shield = lowest })[0].Value, -0.0105, -0.0095);
        // It does not depend on the shield it is asked with
        Near(lowest, element.ShieldRows(v, Bare with { Shield = 40e-3 })[1].Value, 0.02);
    }

    [Fact]
    public void AFinish_LiesBetweenTheCopperAndItsOwnMetal()
    {
        const double w = 2 * Math.PI * 10e9, copper = 5.8e7, nickel = 1.4e6;
        var bare = RoughnessSpec.Smooth.SurfaceImpedance(copper, 35e-6, w, false);
        var solid = RoughnessSpec.Smooth.SurfaceImpedance(nickel, 200e-6, w, false);
        SurfaceFinish Plate(double t) => new([new(t, nickel)], []);
        Assert.True((Plate(1e-12).Over(bare, w) - bare).Magnitude < 1e-4 * bare.Magnitude);
        Assert.True((Plate(200e-6).Over(bare, w) - solid).Magnitude < 1e-4 * solid.Magnitude);

        // Over the line: silver costs nothing, nickel does, and the board's own loss does not move
        double Loss(LineFinish finish, LineCover cover = LineCover.Air)
        {
            var d = Bare with { Finish = finish, FinishT = LineFinishes.UsualThickness(finish), Cover = cover };
            var p = LineCalcElements.Of(LineCalcPart.Microstrip).Sweep(Of(LineCalcPart.Microstrip, ("W", 0.55e-3), ("H", 0.254e-3), ("Er", 3.66)), d, [10e9], 50).Points[0];
            output.WriteLine($"{finish} {cover}: metal {p.AlphaConductorDbPerM:F2} dB/m, dielectric {p.AlphaDielectricDbPerM:F2}, Z0 {p.ZMag:F2}");
            return p.AlphaConductorDbPerM;
        }
        double none = Loss(LineFinish.None);
        Near(none, Loss(LineFinish.ImmersionSilver), 0.02);
        Assert.InRange(Loss(LineFinish.Enig) / none, 1.5, 3.5);
        Assert.InRange(Loss(LineFinish.Hasl) / none, 1.02, 1.6);
        Assert.Equal(Loss(LineFinish.None, LineCover.SolderMask), Loss(LineFinish.Enig, LineCover.SolderMask));
    }

    [Fact]
    public void ALineAndItsNeighbour_AreACoupledPair()
    {
        double[] f = [1e9, 5e9];
        const double w = 1e-3, s = 1.5e-3;
        var board = new[] { ("W", w), ("L", 20e-3) };
        var (near, far) = LineCalcElements.Of(LineCalcPart.Microstrip).NeighbourCrosstalk(Of(LineCalcPart.Microstrip, board), Bare, w + s, f, 50);
        var pair = LineCalcElements.Of(LineCalcPart.CoupledMicrostrip).Sweep(Of(LineCalcPart.CoupledMicrostrip, [.. board, ("S", s)]), Bare, f, 50).SingleEndedSnp;
        for (int i = 0; i < f.Length; i++)
        {
            Near(pair[i][2, 0].Magnitude, near[i], 1e-3);
            Near(pair[i][3, 0].Magnitude, far[i], 1e-3);
        }
        Assert.Throws<TransmissionLineException>(() => LineCalcElements.Of(LineCalcPart.Microstrip).NeighbourCrosstalk(Of(LineCalcPart.Microstrip, board), Bare, w, f, 50));
    }

    [Theory]
    [InlineData(LineCalcPart.CoupledMicrostrip)]
    [InlineData(LineCalcPart.CoupledGroundedCoplanar)]
    [InlineData(LineCalcPart.CoupledStripline)]
    [InlineData(LineCalcPart.BroadsideMicrostrip)]
    public void APairFarFromItsNeighbour_IsThePairAlone_AndCloserTheyCouple(LineCalcPart part)
    {
        var element = LineCalcElements.Of(part);
        var v = Of(part);
        double span = 2 * element.HalfSpan(v, Bare);
        double[] f = [1e6, 3e9, 10e9];
        var watch = Stopwatch.StartNew();
        var alone = element.Sweep(v, Bare, f, 50).SingleEndedSnp;
        var beside = element.Sweep(v, Bare with { Neighbour = 20 * span }, f, 50).SingleEndedSnp;
        for (int i = 0; i < f.Length; i++)
            for (int a = 0; a < 4; a++)
                for (int b = 0; b < 4; b++)
                    Assert.True((alone[i][a, b] - beside[i][a, b]).Magnitude < 6e-3, $"{f[i]:G3} Hz S{a + 1}{b + 1}: {alone[i][a, b]} alone, {beside[i][a, b]} beside");

        var close = element.NeighbourCrosstalk(v, Bare, 1.5 * span, f, 50);
        var apart = element.NeighbourCrosstalk(v, Bare, 4 * span, f, 50);
        output.WriteLine($"{part}: near {string.Join(" ", close.Near.Select(x => $"{20 * Math.Log10(x):F1}"))}, far {string.Join(" ", close.Far.Select(x => $"{20 * Math.Log10(x):F1}"))}; apart near {string.Join(" ", apart.Near.Select(x => $"{20 * Math.Log10(x):F1}"))}; {watch.ElapsedMilliseconds} ms");
        Assert.True(close.Near[1] > 2 * apart.Near[1] && close.Near[1] < 0.3);
    }

    /// <summary>With the field shown, a change is drawn once: the outline waits for its field.</summary>
    [Fact]
    public async Task TheOutlineAndItsField_ChangeTogether()
    {
        var vm = new CircuitRF.Ui.LineCalc.LineCalcViewModel { Element = LineCalcElements.Of(LineCalcPart.Microstrip), ShowField = true };
        await vm.Settled;
        var (section, map) = (vm.Section, vm.FieldMap);
        Assert.NotNull(map);

        vm.Shield = true;
        vm.ShieldBox.Text = "1";
        Assert.Same(section, vm.Section);
        Assert.Same(map, vm.FieldMap);
        await vm.Settled;
        Assert.True(vm.Section!.HasShield);
        Assert.NotSame(map, vm.FieldMap);
    }
}
