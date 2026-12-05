// BST-10 — the band's DC network on long elements (docs/briefs/brief-bst-10-band-dc-network.md). One test per claim, DC
// only; the shipped examples' before/after table, the two-level spike numbers and LF2's continuity are measured, in
// src/Engine/Mom/RESOLVED.md §BST-10.

using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Tests.Mom.Support;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.Mom;

[Collection(Bst13SeamCollection.Name)]   // TheResistanceOfAnObliqueRun sets a process-wide mesher seam
public sealed class Bst10BandDcNetworkTests(ITestOutputHelper output)
{
    private const double W = 20, Feed = 350, Sigma = 4.1e7, T = 3e-6;

    private static EmPoint M(double x, double y) => new(x * 1e-6, y * 1e-6);

    /// <summary>A W µm line: a feed along +x, <paramref name="len"/> µm at θ, a feed along +x — every vertex on the 1 nm
    /// grid, as a drawn .clay's is. That rounding matters: with exactly anti-parallel sides the band runs one stack wall to
    /// wall and hands out no strips, while rounded sides take rows from each edge and triangles between them, which is
    /// what every drawn oblique line gets and what shorted.</summary>
    private static (PlanarProblem Problem, PlanarPort[] Ports) Line(double deg, double len, double feed = Feed)
    {
        double th = deg * Math.PI / 180;
        var ring = PcmBandMeshes.ZLine(W, deg, feed, len);
        var layer = new PlanarConductorLayer("Metal1", [new PlanarPolygon(ring.Select(p => M(Math.Round(p.X, 3), Math.Round(p.Y, 3))).ToList())], Sigma, T, 100e-6);
        var upper = new PlanarConductorLayer("Metal2", [], Sigma, T, 106e-6);
        var stack = new LayerStack(Termination.Pec,
            [new MediumLayer(100e-6, new EmMaterial(12.9, 0.0006)), new MediumLayer(6e-6, new EmMaterial(1, 0))], Termination.Air);
        var problem = new PlanarProblem([layer, upper], GroundedSlab.GaAsStarter, 30e9, null, stack);
        PlanarPort[] ports =
        [
            new(1, new EmPoint(0, 0), PlanarPortSide.MinX, 50.0),
            new(2, M(Math.Round(2 * feed + len * Math.Cos(th), 3), Math.Round(len * Math.Sin(th), 3)), PlanarPortSide.MaxX, 50.0),
        ];
        return (problem, ports);
    }

    /// <summary>The product's mesh (EmSetupModel.DefaultPlanarMesh): the local grid's coarse cells are what the band's
    /// triangles hand strips to.</summary>
    private static PlanarMeshSettings Band(int across) => PlanarMeshSettings.Default with
    {
        Auto = false, BoundaryCells = PlanarBoundaryCells.Band, MinCellsAcrossConductor = across,
        RooftopMerging = true, StackedRegions = true, LocalGrid = true,
    };

    private static double R12(PlanarProblem problem, PlanarMesh mesh, PlanarPort[] ports, bool atoms)
        => -1 / PlanarDcSolve.Solve(problem, mesh, PlanarPorts.ResolveAll(mesh, ports), bandAtoms: atoms).Y[0, 1].Real;

    /// <summary>Gate (a) — the resistance 500 µm of oblique line adds is Rs·500/W within 1 % at 15°, 30° and 45°, at 4
    /// and 6 cells across; and on at least one of those meshes the one-node-per-cell network was more than 10 % off,
    /// so the comparison is not vacuous. On BST-12's mesh form: since BST-13 A.3 these nearly parallel (rounded) sides mesh
    /// wall to wall as a stack, which hands out no strips and never had the defect, so the triangulated form that did is
    /// kept through <see cref="PlanarBandMesher.NearParallelWallsOffForTest"/>.</summary>
    [Fact]
    public void TheResistanceOfAnObliqueRun_IsRsLengthOverWidth()
    {
        PlanarBandMesher.NearParallelWallsOffForTest = true;
        try { ResistanceOfAnObliqueRun(); }
        finally { PlanarBandMesher.NearParallelWallsOffForTest = false; }
    }

    private void ResistanceOfAnObliqueRun()
    {
        double exact = 1 / (Sigma * T) * 500 / W;
        double worstOld = 0;
        foreach (int across in new[] { 4, 6 })
            foreach (double deg in new[] { 15.0, 30.0, 45.0 })
            {
                double[] Diff(bool atoms)
                {
                    var r = new double[2];
                    for (int k = 0; k < 2; k++)
                    {
                        var (problem, ports) = Line(deg, k == 0 ? 500 : 1000);
                        var mesh = new PlanarKernel().Mesh(problem, Band(across), ports: ports).Mesh;
                        Assert.Contains(mesh.Cells, c => c.IsBand);
                        r[k] = R12(problem, mesh, ports, atoms);
                    }
                    return r;
                }
                var now = Diff(true);
                var old = Diff(false);
                double e = (now[1] - now[0]) / exact - 1, eOld = (old[1] - old[0]) / exact - 1;
                worstOld = Math.Max(worstOld, Math.Abs(eOld));
                output.WriteLine($"{deg}°, {across} across: ΔR {(now[1] - now[0]) * 1e3:F3} mΩ against {exact * 1e3:F3} " +
                                 $"({e:P2}); one node per cell {eOld:P2}");
                Assert.True(Math.Abs(e) < 0.01, $"{deg}°, {across} across: {e:P2}");
            }
        Assert.True(worstOld > 0.10, $"the one-node-per-cell network was never more than 10 % off ({worstOld:P2})");
    }

    /// <summary>Gate (c) — a Manhattan line has no band, so its DC network is the pre-BST-10 one bit for bit.</summary>
    [Fact]
    public void AManhattanLine_HasTheSameDcNetwork()
    {
        var (problem, ports) = Line(0, 1000);
        var mesh = new PlanarKernel().Mesh(problem, Band(4), ports: ports).Mesh;
        Assert.DoesNotContain(mesh.Cells, c => c.IsBand);
        var resolved = PlanarPorts.ResolveAll(mesh, ports);
        var a = PlanarDcSolve.Solve(problem, mesh, resolved, bandAtoms: true).Y;
        var b = PlanarDcSolve.Solve(problem, mesh, resolved, bandAtoms: false).Y;
        for (int i = 0; i < 2; i++) for (int j = 0; j < 2; j++) Assert.Equal(b[i, j], a[i, j]);
    }

    /// <summary>Gate (c) — the atoms are the DC point's alone: nothing in the engine but the DC solve names them, so no RF
    /// entry can move. A source scan, because a sweep that compared the AC point both ways would fill the band twice to
    /// show a call graph.</summary>
    [Fact]
    public void TheAtoms_AreReadByTheDcSolveAlone()
    {
        string mom = Path.Combine(RepoRoot(), "src", "Engine");
        var readers = Directory.EnumerateFiles(mom, "*.cs", SearchOption.AllDirectories)
            .Where(f => System.Text.RegularExpressions.Regex.IsMatch(StripComments(File.ReadAllText(f)), @"\bPlanarDcAtoms\b|\bQuadHalfOnPiece\b"))
            .Select(f => Path.GetFileName(f)).Order().ToArray();
        Assert.Equal(new[] { "PlanarBasisFunctions.cs", "PlanarDcAtoms.cs", "PlanarDcSolve.cs" }, readers);
        Assert.DoesNotMatch(@"\bQuadHalfOnPiece\(", StripComments(File.ReadAllText(Path.Combine(mom, "Mom", "PlanarBasisFunctions.cs")))
            .Replace("internal static PlanarBasisHalf QuadHalfOnPiece(", ""));
    }

    private static string RepoRoot([System.Runtime.CompilerServices.CallerFilePath] string here = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", ".."));

    private static string StripComments(string src)
        => System.Text.RegularExpressions.Regex.Replace(src, @"//[^\n]*|/\*.*?\*/", "", System.Text.RegularExpressions.RegexOptions.Singleline);
}
