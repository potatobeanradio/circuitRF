// Bond wires against the die, the board and the bonding tool (WireSolidCheck), on the resolved solids. A 100 µm die with its pad on top, a
// lead 20 µm high beside it, both on a laminate whose top is z = 0. The wire runs along x from the die to the lead.

using System.Diagnostics;
using System.Reflection;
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
            string from = Path.Combine(CircuitRF.Ui.Tests.Em3d.PalaceBackendTests.RepoRoot(), "examples", "Flip Chip");
            foreach (string f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                string to = Path.Combine(root, Path.GetRelativePath(from, f));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(f, to);
            }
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
}
