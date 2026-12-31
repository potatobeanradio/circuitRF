// Bond wires against the die, the board and the bonding tool (WireSolidCheck), on the resolved solids. A 100 µm die with its pad on top, a
// lead 20 µm high beside it, both on a laminate whose top is z = 0. The wire runs along x from the die to the lead.

using System.Diagnostics;
using System.Reflection;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Assembly;
using CircuitRF.Design.Layout.Em3d;
using CircuitRF.Engine.Em3d;
using CircuitRF.Engine.Mom;
using CircuitRF.WBond;
using Xunit;
using Point3 = CircuitRF.Engine.Em3d.Point3;

namespace CircuitRF.Ui.Tests.ThreeD;

public sealed class WireSolidCheckTests
{
    private const double Um = 1e-6;

    /// <summary>What a wire through these points (µm) meets. <paramref name="lead"/> is where the lead's end is; the die ends at x = 0.</summary>
    private static IReadOnlyList<WireSolidFinding> Check(double lead, bool mould, params (double X, double Z)[] axis)
    {
        static Em3dSolid Block(string name, string material, Em3dRole role, double x0, double x1, double z0, double z1)
            => new(name, material, role, new Em3dBox(new(x0 * Um, -500 * Um, z0 * Um), new(x1 * Um, 500 * Um, z1 * Um)), 0);
        static Em3dWirePad Top(Em3dSolid s)
        {
            var b = (Em3dBox)s.Primitive;
            return new(s.Name, new PlanarPolygon([new EmPoint(b.Min.X, b.Min.Y), new EmPoint(b.Max.X, b.Min.Y), new EmPoint(b.Max.X, b.Max.Y), new EmPoint(b.Min.X, b.Max.Y)]), b.Max.Z);
        }
        var solids = new List<Em3dSolid>
        {
            Block("board", "Laminate", Em3dRole.Dielectric, -2000, 2000, -200, 0),
            Block("die", "GaAs", Em3dRole.Dielectric, -600, 0, 0, 100),
            Block("pad", "Gold", Em3dRole.Conductor, -200, -60, 100, 103),
            Block("lead", "Copper", Em3dRole.Conductor, lead, lead + 300, 0, 20),
        };
        if (mould) solids.Add(Block("mould", "Compound", Em3dRole.Dielectric, -2000, 2000, 0, 900));
        long d = 25_400;
        var process = WireBondProcess.Resolve(d, null, WireBondWorkspace.None);
        var made = Em3dWires.Resolve(new Em3dWireInput("w1", [.. axis.Select(p => new Point3(p.X * Um, 0, p.Z * Um))], Em3dSection.Hexagon, d * 1e-9, BondStyle.Wedge, BondStyle.Wedge,
                                                       process.FootLength.Nm, process.FootLength.Nm, process, 0), Top(solids[2]), Top(solids[3]));
        Assert.True(made.Ok, made.Refusal);
        solids.Add(new Em3dSolid("w1", "Gold", Em3dRole.Conductor, made.Sweep!, 1));
        return WireSolidCheck.Run([made.Report!], solids, [], [], []);
    }

    [Fact]
    public void AWireThroughTheDie_IsAnError_ThoughBothFeetAreOnTheirPads()
    {
        // The loop is where it was drawn for a pad 80 µm lower: its feet are moved up, it is not.
        var found = Assert.Single(Check(500, false, (-120, 103), (-60, 60), (300, 60), (560, 20)), f => f.IsError);
        Assert.Equal(("w1", "die"), (found.Array, found.Object));
        Assert.InRange(found.ValueM, 40 * Um, 70 * Um);
        Assert.Contains("goes through die: ", found.Text);
        Assert.Equal(found.Text, WireSolidCheck.Refusal([found]));
    }

    [Theory, InlineData(false), InlineData(true)]
    public void ASoundWire_IsClean_InAMouldToo(bool mould) => Assert.Empty(Check(500, mould, (-120, 103), (-40, 350), (300, 350), (640, 20)));

    [Fact]
    public void AFootTooNearTheDiesEdge_LeavesTheToolNoRoom()
    {
        // The foot's middle is 185.4 µm from a die 80 µm above the lead: 185.4 − 75 − 80·tan 15° is 89 µm, 86 µm across the cone.
        var found = Assert.Single(Check(100, false, (-120, 103), (-40, 350), (100, 350), (160, 20)));
        Assert.False(found.IsError);
        Assert.Equal(86 * Um, found.ValueM, 6);
        Assert.Contains("86 µm to die", found.Text);
        Assert.Contains("not an assembly house's", found.Text);
    }

    [Fact]
    public void CheckOfALayout_RunsTheWireRules_AndTheSolidsRoundThem()
    {
        string root = Path.Combine(Path.GetTempPath(), "crf-wires-" + Guid.NewGuid().ToString("N"));
        try
        {
            CopyFlipChip(root);
            string clay = Path.Combine(root, "Compare", "layout", "Compare.clay"), wbond = Path.ChangeExtension(clay, ".wBond");
            Assert.DoesNotContain("Bond wire through a solid", Cli("check", clay));

            var design = WBondIo.ReadFile(wbond);
            // IN gets a second wire that touches the first; OUT's loop is laid flat, below the top of the die.
            var beside = new Wire { DiameterNm = 25_400, Material = "Gold" };
            foreach (var p in design.Arrays[0].Wires[0].Points) beside.Points.Add(p with { Y = p.Y + 20_000 });
            design.Arrays[0].Wires.Add(beside);
            var low = design.Arrays[1].Wires[0].Points;
            for (int i = 1; i < low.Count - 1; i++) low[i] = low[i] with { Z = 110_000 };
            WBondIo.WriteFile(wbond, design);
            string said = Cli("check", clay);
            Assert.Contains("Wire-to-wire clearance", said);
            Assert.Contains("Bond wire through a solid", said);
        }
        finally { Directory.Delete(root, true); }
    }

    /// <summary>A die's pad and a board's line, in a layout, in one that places it, and in a 3D view of that: a wrong landing is one line an end, a right one none.</summary>
    [Fact]
    public void ALanding_IsHeldAgainstWhatTheFeetStandOn_AtEveryLevel()
    {
        string root = Path.Combine(Path.GetTempPath(), "crf-landing-" + Guid.NewGuid().ToString("N"));
        try
        {
            CopyFlipChip(root);
            string clay = Path.Combine(root, "Compare", "layout", "Compare.clay"), wbond = Path.ChangeExtension(clay, ".wBond");
            string cws = Directory.GetFiles(root, "*.cws").Single(), above = Path.Combine(root, "Above", "layout", "Above.clay");
            Directory.CreateDirectory(Path.GetDirectoryName(above)!);
            var inner = LayoutPersistence.LoadFromFile(clay);
            var outer = new LayoutView { DbuPerMicron = inner.DbuPerMicron, TechRef = inner.TechRef, Instances = { new LayoutInstance { CellRef = "../../Compare", RefDes = "X1" } } };
            LayoutPersistence.SaveToFile(above, outer);
            var view = new CircuitRF.Design.ThreeD.C3dDocument
                { DbuPerMicron = inner.DbuPerMicron, Instances = [new CircuitRF.Design.ThreeD.C3dInstance { Name = "U1", CellRef = "../../Above", View = CircuitRF.Design.ThreeD.C3dInstanceView.Layout }] };

            string[] Said(Action<WireArray> set)
            {
                var design = WBondIo.ReadFile(wbond);
                foreach (var a in design.Arrays) set(a);
                WBondIo.WriteFile(wbond, design);
                IReadOnlyList<WireSolidFinding>[] found =
                [
                    WireSolidCheck.OfLayout(clay, inner, null, cws, null, out _), WireSolidCheck.OfLayout(above, outer, null, cws, null, out _),
                    new CircuitRF.Design.ThreeD.C3dElaborator().Elaborate(view, Path.Combine(root, "Above", "3d", "Above.c3d"), cws).WireFaults,
                ];
                var each = found.Select(f => f.Where(w => w.Fault == WireFault.Landing)
                                                 .Select(w => $"{w.Array[(w.Array.LastIndexOfAny(['.', '/']) + 1)..]} {(w.Landing!.End ? "end" : "start")} {w.Landing.Issue}").ToArray()).ToArray();
                Assert.Equal(each[0], each[1]);
                Assert.Equal(each[0], each[2]);
                return each[0];
            }
            var (die, line) = (BondLanding.DieOrChip, BondLanding.LineOrLead);
            // Both arrays start on a line and end on the die.
            Assert.Equal(["IN end NotStated", "OUT end NotStated"], Said(a => (a.StartLanding, a.EndLanding) = (null, null)));
            Assert.Empty(Said(a => (a.StartLanding, a.EndLanding) = (line, die)));
            Assert.Equal(["IN start NotAChip", "IN end NotALine", "OUT start NotAChip", "OUT end NotALine"], Said(a => (a.StartLanding, a.EndLanding) = (die, line)));
            Assert.Equal(["IN end Thin", "OUT end Thin"], Said(a => (a.StartLanding, a.EndLanding, a.EndLandingNm) = (line, die, 30_000)));
            // From Layout in the wire editor, on the first array, set the wrong way round.
            Said(a => (a.StartLanding, a.EndLanding, a.EndLandingNm) = (die, line, null));
            var editor = new CircuitRF.Ui.WBond.WBondViewModel(WBondIo.ReadFile(wbond)) { ReadLandings = now => WireSolidCheck.LandingsOf(clay, inner, now, cws, null) };
            Assert.Equal("", editor.SetGroupLandingFromLayout(0));
            Assert.Equal((line, die), (editor.Design.Arrays[0].StartLanding, editor.Design.Arrays[0].EndLanding));
            Assert.Equal((die, line), (editor.Design.Arrays[1].StartLanding, editor.Design.Arrays[1].EndLanding));
            editor.Undo();
            Assert.Equal((die, line), (editor.Design.Arrays[0].StartLanding, editor.Design.Arrays[0].EndLanding));
        }
        finally { Directory.Delete(root, true); }
    }

    private static void CopyFlipChip(string root)
    {
        string from = Path.Combine(CircuitRF.Ui.Tests.Em3d.PalaceBackendTests.RepoRoot(), "examples", "Flip Chip");
        foreach (string f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            string to = Path.Combine(root, Path.GetRelativePath(from, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to);
        }
    }

    private static string Cli(params string[] args)
    {
        string dir = typeof(WireSolidCheckTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "CliDir").Value!;
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in args.Prepend(Path.GetFullPath(Path.Combine(dir, "CircuitRF.Cli.dll")))) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        var error = p.StandardError.ReadToEndAsync();
        string text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return text + error.GetAwaiter().GetResult();
    }

    /// <summary>A slanted loop whose points are whole nanometres has flat sides: the mesher takes no face a tenth of a nanometre out of its plane.</summary>
    [Fact]
    public void ASlantedLoop_HasFlatSides()
    {
        (long X, long Y, long Z)[] axis = [(6245500, -925000, 1157000), (6289583, -1065333, 1387458), (6333667, -1205667, 1457000), (6377750, -1346000, 1428049), (6421833, -1486333, 1361624), (6465917, -1626667, 1266910), (6510000, -1767000, 1157000)];
        static Em3dWirePad Pad(string name, long x, long y) => new(name, new PlanarPolygon([new((x - 300_000) * 1e-9, (y - 300_000) * 1e-9), new((x + 300_000) * 1e-9, (y - 300_000) * 1e-9),
            new((x + 300_000) * 1e-9, (y + 300_000) * 1e-9), new((x - 300_000) * 1e-9, (y + 300_000) * 1e-9)]), 1157e-6);
        var process = WireBondProcess.Resolve(50_800, null, WireBondWorkspace.None);
        var made = Em3dWires.Resolve(new Em3dWireInput("w", [.. axis.Select(p => new Point3(p.X * 1e-9, p.Y * 1e-9, p.Z * 1e-9))], Em3dSection.Hexagon, 50.8e-6, BondStyle.Wedge, BondStyle.Wedge,
                                                       process.FootLength.Nm, process.FootLength.Nm, process, 0), Pad("a", 6245500, -925000), Pad("b", 6510000, -1767000));
        Assert.True(made.Ok, made.Refusal);
        var rings = made.Sweep!.Rings;
        for (int i = 0; i + 1 < rings.Count; i++)
            for (int k = 0; k < rings[i].Count; k++)
            {
                Point3 a = rings[i][k], b = rings[i][(k + 1) % rings[i].Count], c = rings[i + 1][(k + 1) % rings[i].Count], d = rings[i + 1][k];
                double[] u = [b.X - a.X, b.Y - a.Y, b.Z - a.Z], v = [d.X - a.X, d.Y - a.Y, d.Z - a.Z], w = [c.X - a.X, c.Y - a.Y, c.Z - a.Z];
                double[] n = [u[1] * v[2] - u[2] * v[1], u[2] * v[0] - u[0] * v[2], u[0] * v[1] - u[1] * v[0]];
                Assert.InRange(Math.Abs(n[0] * w[0] + n[1] * w[1] + n[2] * w[2]) / Math.Sqrt(n[0] * n[0] + n[1] * n[1] + n[2] * n[2]), 0, 1e-14);
            }
    }
}
