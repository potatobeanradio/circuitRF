using System.Linq;
using CircuitRF.WBond;
using Xunit;

namespace CircuitRF.WBond.Tests;

/// <summary>What the ends of an array stand on (<see cref="WireArray.StartLanding"/>).</summary>
public class LandingTests
{
    private static WireArray Row(string name, params (double X, double Z)[] mm)
    {
        var a = new WireArray { Name = name };
        for (int i = 0; i < 4; i++)
        {
            var w = new Wire { DiameterNm = 50_800, Material = "Gold" };
            foreach (var (x, z) in mm) w.Points.Add(new Point3((long)(x * 1e6), (long)((i - 1.5) * 157_000), (long)(z * 1e6)));
            a.Wires.Add(w);
        }
        return a;
    }

    /// <summary>A gate row and a low drain row, each from one die's pads to a chip's, all 0.1 mm over the plane.</summary>
    private static WBondDesign Coupon(BondLanding? landing) => new()
    {
        IncludeCapacitance = false,
        Arrays =
        [
            Row("G", (11.78, .103), (11.286, .439), (10.793, .543), (10.298, .499), (9.805, .399), (9.311, .269), (8.817, .103)),
            Row("S", (12.4, .103), (12.631667, .410277), (12.863333, .503), (13.095, .464398), (13.326667, .375832), (13.558333, .249546), (13.79, .103)),
        ],
    };

    private static double[] L(WBondDesign d)
    {
        var z = ImpedanceReduction.Create(d).ArrayImpedance(2e9);
        return [.. z.Select(v => v.Imaginary / (4e9 * System.Math.PI) * 1e12)];
    }

    /// <summary>
    /// Two electromagnetic solvers give 1087 to 1106 pH for the gate row, 547 to 552 for the drain row and 10.6 between them, both counted away from the die;
    /// the wires alone are 16 % short of the second and read nothing for the third.
    /// </summary>
    [Fact]
    public void OnADie_TheLoopClosesThroughItsThickness()
    {
        var open = L(Coupon(null));
        Assert.InRange(open[3], 455, 475);
        Assert.InRange(open[1], -1, 0);

        var d = Coupon(null);
        foreach (var a in d.Arrays) (a.StartLanding, a.EndLanding) = (BondLanding.DieOrChip, BondLanding.DieOrChip);
        var closed = L(d);
        Assert.InRange(closed[0], 1087, 1106);
        Assert.InRange(closed[3], 545, 555);
        Assert.InRange(closed[1], 9.4, 11.2);
        Assert.Equal(open.Length, closed.Length);
        Assert.Equal(ImpedanceReduction.Create(Coupon(null)).ArrayImpedance(2e9)[0].Real, ImpedanceReduction.Create(d).ArrayImpedance(2e9)[0].Real, 3);    // no metal, no loss

        // the drag path keeps up with it: the matrix after a move is the one built afresh
        var mesh = WireMesh.Build(d);
        var live = IncrementalFill.Create(mesh);
        var w = d.Arrays[1].Wires[2];
        for (int i = 0; i < w.Points.Count; i++) w.Points[i] = w.Points[i] with { Z = w.Points[i].Z + 40_000 };
        live.MoveWire(6);
        Assert.Equal(InductanceMatrix.Fill(WireMesh.Build(d)).Values, live.Matrix.Values);
    }

    [Fact]
    public void NotStated_ChangesNoByteAndNoNumber()
    {
        var plain = Coupon(null);
        string text = WBondIo.Write(plain);
        Assert.DoesNotContain("Landing", text);
        Assert.Equal(4, plain.LandingNotes().Count);

        var stated = Coupon(null);
        foreach (var a in stated.Arrays) (a.StartLanding, a.EndLanding, a.StartLandingNm) = (BondLanding.LineOrLead, BondLanding.DieOrChip, null);
        stated.GroundPlane.Enabled = false;                        // nothing to go down to
        plain.GroundPlane.Enabled = false;
        Assert.Equal(L(plain), L(stated));
        Assert.Empty(stated.LandingNotes());

        var back = WBondIo.Read(WBondIo.Write(stated));
        Assert.Equal(WBondIo.Write(stated), WBondIo.Write(back));
        Assert.Equal((BondLanding.LineOrLead, BondLanding.DieOrChip), (back.Arrays[1].StartLanding, back.Arrays[1].EndLanding));
    }
}
