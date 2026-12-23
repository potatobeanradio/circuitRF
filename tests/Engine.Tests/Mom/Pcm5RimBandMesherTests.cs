// PCM-5 — the conforming rim band in SurfaceMesher (brief-pcm-5-rim-band-mesher.md). One test per claim; the PCell
// fixtures and every shipped example are measured by the scratch harness (tools/PcmBandSpike --pcm5) and recorded in
// src/Engine/Mom/RESOLVED.md §PCM-5, and G5 (preflight = run, on MCurvePCell) is in Ui.Tests, where a drawn layout is.

using System.Numerics;
using System.Security.Cryptography;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Tests.Mom.Support;
using NumFlat;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.Mom;

public sealed class Pcm5RimBandMesherTests(ITestOutputHelper output)
{
    private static readonly GroundedSlab GaAs = GroundedSlab.GaAsStarter;

    private static PlanarMeshSettings Band(bool local = false) => new() { BoundaryCells = PlanarBoundaryCells.Band, LocalGrid = local };

    private static PlanarMeshReport Mesh(PlanarProblem p, PlanarMeshSettings s, IReadOnlyList<PlanarPort>? ports = null, RunControl? control = null)
        => SurfaceMesher.Mesh(p, s, PlanarEdgeReference.LocalConductorWidth, control, ports: ports);

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // G1 — bit-identity on Manhattan artwork
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>An L, a pad with a hole, and two levels joined by a via, on the tensor and the local grid: with no
    /// oblique edge the band never runs, and the mesh is Staircase's cell for cell and basis for basis.</summary>
    [Fact]
    public void G1_ManhattanArtwork_MeshesIdenticallyUnderBandAndStaircase()
    {
        static EmPoint P(double x, double y) => new(x * 1e-6, y * 1e-6);
        var ell = new PlanarPolygon([P(0, 0), P(600, 0), P(600, 72), P(300, 72), P(300, 300), P(228, 300), P(228, 72), P(0, 72)]);
        var holed = new PlanarPolygon([P(0, 0), P(400, 0), P(400, 400), P(0, 400)], [[P(150, 150), P(150, 250), P(250, 250), P(250, 150)]]);
        var lower = new PlanarConductorLayer("Metal1", [new PlanarPolygon([P(0, 0), P(300, 0), P(300, 120), P(0, 120)])], 4.1e7, 3e-6, 100e-6);
        var upper = new PlanarConductorLayer("Metal2", [new PlanarPolygon([P(0, 0), P(300, 0), P(300, 120), P(0, 120)])], 4.1e7, 3e-6, 103e-6);
        var problems = new[]
        {
            new PlanarProblem([new PlanarConductorLayer("Metal", [ell], 5.8e7, 4e-6)], GaAs, 20e9),
            new PlanarProblem([new PlanarConductorLayer("Metal", [holed], 5.8e7, 4e-6)], GaAs, 20e9),
            new PlanarProblem([lower, upper], GaAs, 30e9, Vias: [new PlanarVia(0, 1, [new PlanarPolygon([P(130, 40), P(170, 40), P(170, 80), P(130, 80)])], 4.1e7)]),
        };
        foreach (var problem in problems)
            foreach (bool local in new[] { false, true })
            {
                var stair = Mesh(problem, new PlanarMeshSettings { LocalGrid = local });
                var band = Mesh(problem, Band(local));
                Assert.Empty(band.BandLevels);
                Assert.Equal(stair.UnknownCount, band.UnknownCount);
                Assert.Equal(stair.Mesh.Cells, band.Mesh.Cells);
                Assert.Equal(stair.Mesh.Bases, band.Mesh.Bases);
            }
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // G2 — PCM-2's table, through SurfaceMesher.Mesh
    // ══════════════════════════════════════════════════════════════════════════════════════════

    public static TheoryData<string, int, int, int, double> Pcm2Rows => new()
    {
        // fixture, N, rotated rectangles, triangles, smallest angle. PCM-2's rows were 511 / 605 / 870 / 242 (RESOLVED.md
        // §PCM-2), PCM-5's 511 / 605 / 864 / 242. PCM-5b's incremental refinement alone moved them by −3 / +2 / +3 / 0;
        // its local size field (R-pcm5b-5) sizes the triangles from each edge's own c₀ and growth instead of the level's
        // finest, and with it the rows are 118 / 118 / 182 / 34 unknowns cheaper, same stacks (RESOLVED.md §PCM-5b).
        // PCM-10 R-pcm10-1: refinement no longer splits a grid face the region borders (a split face left the cell behind it
        // a strip), so 16 / 4 / 10 / 9 fewer unknowns, and the smallest angle is a triangle beside such a face
        { "line 15°", 377, 36, 127, 14.8 },
        { "line 30°", 483, 36, 156, 19.0 },
        { "line 45°", 672, 36, 203, 19.3 },
        { "chamfered pad", 199, 12, 41, 19.3 },
    };

    private static Pt[] Fixture(string name) => name switch
    {
        "line 15°" => PcmBandMeshes.ZLine(72, 15, 3 * 72, 10 * 72),
        "line 30°" => PcmBandMeshes.ZLine(72, 30, 3 * 72, 10 * 72),
        "line 45°" => PcmBandMeshes.ZLine(72, 45, 3 * 72, 10 * 72),
        _ => PcmBandMeshes.Ccw([new(0, 0), new(220, 0), new(300, 80), new(300, 240), new(0, 240)]),
    };

    /// <summary>PCM-2's straight-oblique rows reproduce through the mesher: the unknowns (tensor grid, as PCM-2 measured),
    /// the rows and triangles, the smallest angle, the area to round-off, and one conductor — and the same band on the
    /// local grid, which coarsens only the grid around it.</summary>
    [Theory]
    [MemberData(nameof(Pcm2Rows))]
    public void G2_Pcm2sStraightObliqueRows_ReproduceThroughTheMesher(string name, int n, int rects, int tris, double angle)
    {
        var problem = PcmBandMeshes.Problem([Fixture(name)], GaAs, 20e9);
        foreach (bool local in new[] { false, true })
        {
            var rep = Mesh(problem, Band(local));
            Assert.Null(PlanarBandMesh.Validate(rep.Mesh));
            if (!local) Assert.Equal(n, rep.UnknownCount);
            else Assert.True(rep.UnknownCount <= n);
            Assert.Equal(rects, rep.BandLevels.Sum(l => l.RotatedRectangles));
            Assert.Equal(tris, rep.BandLevels.Sum(l => l.Triangles));
            Assert.Equal(angle, rep.BandSmallestAngleDeg, 1);
            Assert.True(AreaError(problem, rep.Mesh) <= 1e-12, $"area error {AreaError(problem, rep.Mesh):E2}");
            Assert.Equal(1, Conductors(rep.Mesh));
        }
    }

    /// <summary>A narrow arc is CURVED ROWS (R-pcm5-3b): 9 rows across, 10 trapezoid columns and a column of triangles at
    /// each end (12 steps, against 16 drawn: the sagitta bound sets it), against 296 staircase unknowns. Since PCM-5b each
    /// end column is half a bulk row wide and fanned to the quality floor (R-pcm5b-10), and is a column on top of the
    /// step rule's, so the trapezoid columns are 12 and the triangles 52 where the diagonal split made 36. An arc pair drawn
    /// at two different steps is re-flattened at one and still meshed as rows, its area moving by less than the coarser
    /// edge's own flattening.</summary>
    [Fact]
    public void G2_ANarrowArc_IsMeshedAsCurvedRows()
    {
        var problem = PcmBandMeshes.Problem([Arc(60, 10, 90, 16, 16)], GaAs, 20e9);
        var rep = Mesh(problem, Band());
        Assert.Null(PlanarBandMesh.Validate(rep.Mesh));
        var lvl = Assert.Single(rep.BandLevels);
        output.WriteLine($"narrow arc: N {rep.UnknownCount}");
        Assert.Equal((1, 108, 52, 0), (lvl.ArcPairs, lvl.CurvedRowCells, lvl.Triangles, lvl.RotatedRectangles));
        // the re-flattening moves the outline by at most 5 % of the width along the outer edge (1.25e-3 measured)
        Assert.True(AreaError(problem, rep.Mesh) <= 0.05 * 10 * (65 * Math.PI / 2) / (10 * 60 * Math.PI / 2), $"area error {AreaError(problem, rep.Mesh):E2}");
        Assert.Equal(1, Conductors(rep.Mesh));

        // drawn at 16 and 9 steps: the inner edge's chords sag by r(1 − cos(Δθ/2)), which bounds the area moved
        var uneven = PcmBandMeshes.Problem([Arc(216, 72, 90, 16, 9)], GaAs, 20e9);
        var ru = Mesh(uneven, Band());
        Assert.Null(PlanarBandMesh.Validate(ru.Mesh));
        Assert.Equal(1, ru.BandLevels.Sum(l => l.ArcPairs));
        double ri = 180e-6, sag = ri * (1 - Math.Cos(0.5 * Math.PI / 2 / 9)), arcLen = ri * Math.PI / 2;
        double moved = Math.Abs(ru.Mesh.Cells.Sum(c => c.Area) - uneven.Layers[0].Polygons.Sum(p => p.Area()));
        output.WriteLine($"uneven arc: N {ru.UnknownCount}, area moved {moved * 1e12:F1} µm² against a bound of {sag * arcLen * 1e12:F1} µm²");
        Assert.True(moved <= sag * arcLen, $"area moved {moved:E3} m² past the drawn sagitta's {sag * arcLen:E3}");
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // G3 — determinism
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>The same problem meshes to the same band twice in one process: a hash of every element ring and every
    /// basis. (The fresh-process half is the harness's, RESOLVED.md §PCM-5.)</summary>
    [Fact]
    public void G3_TheSameProblem_MeshesToTheSameBand_BitForBit()
    {
        var (arc, ports) = ArcWithLeads(60, 10, 16, 300);
        foreach (var (problem, p) in new[] { (PcmBandMeshes.Problem([Fixture("line 45°")], GaAs, 20e9), (PlanarPort[]?)null), (arc, ports) })
        {
            string h1 = Hash(Mesh(problem, Band(), p).Mesh), h2 = Hash(Mesh(problem, Band(), p).Mesh);
            output.WriteLine(h1);
            Assert.Equal(h1, h2);
        }
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // G4 — never severed
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// The narrow arc (10 µm, r = 60 µm) between two Manhattan leads, meshed one cell across with no edge mesh: the
    /// staircase severs it (PCAL5's finding, the refusal's premise), and the band does not — and the band mesh fills and
    /// solves, a source in one lead driving current through the arc into the other.
    /// </summary>
    [Fact]
    public void G4_TheNarrowArc_IsSeveredByTheStaircase_AndNeverByTheBand()
    {
        var (problem, ports) = ArcWithLeads(60, 10, 16, 300);
        var coarse = new PlanarMeshSettings(Auto: false, EdgeMesh: false, MinCellsAcrossConductor: 1);

        var stair = Mesh(problem, coarse, ports);
        Assert.NotEmpty(PlanarConductors.FindSeveredConductors(problem, stair.Mesh, PlanarPorts.ResolveAll(stair.Mesh, ports)));

        var band = Mesh(problem, coarse with { BoundaryCells = PlanarBoundaryCells.Band }, ports);
        var mesh = band.Mesh;
        Assert.Null(PlanarBandMesh.Validate(mesh));
        Assert.Empty(PlanarConductors.FindSeveredConductors(problem, mesh, PlanarPorts.ResolveAll(mesh, ports)));

        // A source in the lead along −y at y ≈ −200 µm, and the current it drives into the lead along −x at x ≈ −200 µm,
        // against the same reading on a fine staircase that conducts and on the coarse one that is severed.
        double Carried(PlanarMesh m)
        {
            // every rooftop across the −y lead on the gridline nearest y = −200 µm, and across the −x lead nearest x = −200 µm
            List<int> Cut(PlanarBasisDirection d, Func<PlanarCell, double> at, Func<PlanarCell, double> across)
            {
                var on = Enumerable.Range(0, m.Bases.Count)
                    .Where(b => m.Bases[b].Direction == d && across(m.Cells[m.Bases[b].CellA]) > 55e-6 && across(m.Cells[m.Bases[b].CellA]) < 65e-6)
                    .ToList();
                double line = on.Select(b => at(m.Cells[m.Bases[b].CellA])).OrderBy(v => Math.Abs(v + 200e-6)).First();
                return on.Where(b => at(m.Cells[m.Bases[b].CellA]) == line).ToList();
            }
            var src = Cut(PlanarBasisDirection.Y, c => c.YMax, c => 0.5 * (c.XMin + c.XMax));
            var dst = Cut(PlanarBasisDirection.X, c => c.XMax, c => 0.5 * (c.YMin + c.YMax));
            double f = 10e9, w = 2 * Math.PI * f;
            var st = PlanarFillSettings.Default with { ConductorLoss = PlanarConductorLoss.For(problem) };
            var pair = PlanarKernelPair.Fit(GaAs, f);
            var system = PlanarBandMesh.HasBand(m)
                ? PlanarSystem.Build(PlanarBandFill.BuildCores(m, st), pair.VectorPotential, pair.Scalar, w)
                : PlanarSystem.Build(PlanarFill.BuildCores(m, st), pair.VectorPotential, pair.Scalar, w);
            var rhs = new Vec<Complex>(m.Bases.Count);
            foreach (int b in src) rhs[b] = 1.0;
            system.Factor();
            var I = system.Solve(rhs);
            Complex Sum(List<int> bs) { Complex t = 0; foreach (int b in bs) t += I[b]; return t; }
            return Sum(dst).Magnitude / Sum(src).Magnitude;
        }
        var fine = Mesh(problem, new PlanarMeshSettings(Auto: false, EdgeMesh: false, MinCellsAcrossConductor: 3), ports);
        Assert.Empty(PlanarConductors.FindSeveredConductors(problem, fine.Mesh, PlanarPorts.ResolveAll(fine.Mesh, ports)));
        double severed = Carried(stair.Mesh), reference = Carried(fine.Mesh), banded = Carried(mesh);
        output.WriteLine($"N staircase {stair.UnknownCount}, band {band.UnknownCount}, staircase 3 across {fine.UnknownCount}; " +
                         $"|I| far lead / source lead: severed {severed:F4}, band {banded:F4}, staircase 3 across {reference:F4}");
        Assert.True(Math.Abs(banded - reference) <= 0.25 * reference, "the band's arc does not carry the conducting staircase's current");
        Assert.True(severed < 0.1 * reference, "the severed staircase still carries current — the fixture moved");
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // R-pcm5-5 / R-pcm5-6 — what stays on the grid
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>No band element lies in a port's feed window (the chord across the port, the end run along it), and the
    /// band regions that would have are counted as cut back.</summary>
    [Fact]
    public void R5_NoBandElementEntersAPortsFeedWindow_AndTheCutBacksAreCounted()
    {
        var (problem, ports) = ArcWithLeads(60, 10, 16, 300);
        var rep = Mesh(problem, Band(), ports);
        Assert.NotEmpty(rep.BandLevels);
        Assert.True(rep.BandCutBacks > 0);
        double reach = 3 * GaAs.HeightM;
        foreach (var c in rep.Mesh.Cells.Where(c => c.IsBand))
        {
            // port 1's window: x across the lead's chord [55, 65] µm, y within the end run of y = −300 µm, and port 2's the
            // same turned through 90°
            Assert.False(c.XMax > 55e-6 && c.XMin < 65e-6 && c.YMin < -300e-6 + reach, $"band element in port 1's window at ({c.XMin:E3}, {c.YMin:E3})");
            Assert.False(c.YMax > 55e-6 && c.YMin < 65e-6 && c.XMin < -300e-6 + reach, $"band element in port 2's window at ({c.XMin:E3}, {c.YMin:E3})");
        }
        Assert.Contains(rep.Notes, n => n.Contains("cut back to the grid"));
    }

    /// <summary>A via footprint and the cell around it stay grid cells on every level (until brief PCM-7): the chamfer
    /// next to it is cut back to the grid, while the band still meshes the chamfer away from it, on both levels.</summary>
    [Fact]
    public void R5_NoBandElementWithinOneCellOfAViaFootprint()
    {
        static EmPoint P(double x, double y) => new(x * 1e-6, y * 1e-6);
        var chamfered = new PlanarPolygon([P(0, 0), P(300, 0), P(300, 80), P(260, 120), P(40, 120), P(0, 80)]);
        var lower = new PlanarConductorLayer("Metal1", [chamfered], 4.1e7, 3e-6, 100e-6);
        var upper = new PlanarConductorLayer("Metal2", [chamfered], 4.1e7, 3e-6, 103e-6);
        // a footprint near the chamfer, close enough that the chamfer's band would reach it
        var fp = new PlanarPolygon([P(240, 60), P(260, 60), P(260, 80), P(240, 80)]);
        var problem = new PlanarProblem([lower, upper], GaAs, 30e9, Vias: [new PlanarVia(0, 1, [fp], 4.1e7)]);
        var rep = Mesh(problem, Band());
        Assert.Null(PlanarBandMesh.Validate(rep.Mesh));
        Assert.Equal(2, rep.BandLevels.Count);
        Assert.True(rep.BandCutBacks >= 2, $"{rep.BandCutBacks} cut-backs");
        Assert.True(rep.ViaUnknownCount > 0);

        var gx = rep.Mesh.GridX; var gy = rep.Mesh.GridY;
        double cell = Math.Max(gx.Zip(gx.Skip(1), (a, b) => b - a).Max(), gy.Zip(gy.Skip(1), (a, b) => b - a).Max());
        foreach (var c in rep.Mesh.Cells.Where(c => c.IsBand))
            Assert.False(c.XMax > 240e-6 - cell && c.XMin < 260e-6 + cell && c.YMax > 60e-6 - cell && c.YMin < 80e-6 + cell,
                         $"band element at ({c.XMin:E3}, {c.YMin:E3}) is within a cell of the via footprint");
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // R-pcm5-2 — the local grid
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>On the local grid the band meets elementary cells only: every grid cell a band basis names is one grid
    /// position, while blocks coarsen the metal away from it.</summary>
    [Fact]
    public void R2_OnTheLocalGrid_TheBandMeetsOnlyElementaryCells()
    {
        var problem = PcmBandMeshes.Problem([Fixture("line 45°")], GaAs, 20e9);
        var rep = Mesh(problem, Band(local: true));
        Assert.Null(PlanarBandMesh.Validate(rep.Mesh));
        Assert.True(rep.Mesh.HasBlocks, "the local grid made no block on this fixture");
        foreach (var b in rep.Mesh.Bases.Where(b => b.IsEdge))
            foreach (int ci in new[] { b.CellA, b.CellB })
                Assert.False(rep.Mesh.Cells[ci].IsBlock, "a band basis names a local-grid block");
        output.WriteLine($"72 µm line at 45°, local grid: N {rep.UnknownCount} (682 on the tensor grid)");
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // R-pcm5-7 / R-pcm5-8 — the report, and cancellation
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>The report's band counts are the mesh's: elements per kind, band bases, and the unknown count (which the
    /// preflight verdict is asked of) includes them.</summary>
    [Fact]
    public void R7_TheReportCountsTheBand_AndTheUnknownsIncludeIt()
    {
        var rep = Mesh(PcmBandMeshes.Problem([Fixture("chamfered pad")], GaAs, 20e9), Band());
        var lvl = Assert.Single(rep.BandLevels);
        var shapes = rep.Mesh.Cells.Where(c => c.IsBand).Select(c => c.Shape!.Kind).ToList();
        Assert.Equal(lvl.RotatedRectangles, shapes.Count(k => k == PlanarElementKind.RotatedRectangle));
        Assert.Equal(lvl.Triangles, shapes.Count(k => k == PlanarElementKind.Triangle));
        Assert.Equal(lvl.Bases, rep.Mesh.Bases.Count(b => b.IsEdge));
        Assert.Equal(rep.Mesh.Bases.Count, rep.UnknownCount);
        Assert.Equal(rep.UnknownCount, rep.UnknownsPerLayer.Sum() + rep.ViaUnknownCount);
        Assert.False(double.IsNaN(rep.BandSmallestAngleDeg) || double.IsNaN(rep.BandLargestNeighbourRatio));
    }

    /// <summary>The band step is a stage of its own and answers a stop inside it.</summary>
    [Fact]
    public void R8_TheBandStep_AnswersCancellation()
    {
        using var cts = new CancellationTokenSource();
        var seen = new List<string>();
        var control = new RunControl
        {
            Token = cts.Token,
            Progress = new Sync(p => { seen.Add(p.Stage); if (p.Stage == "building the conforming band") cts.Cancel(); }),
        };
        Assert.ThrowsAny<OperationCanceledException>(() =>
            Mesh(PcmBandMeshes.Problem([Fixture("line 30°")], GaAs, 20e9), Band(), control: control));
        Assert.Contains("building the conforming band", seen);
    }

    // ── helpers ──────────────────────────────────────────────────────────────────────────────────

    private sealed class Sync(Action<RunProgress> on) : IProgress<RunProgress>
    {
        public void Report(RunProgress value) => on(value);
    }

    private static double AreaError(PlanarProblem problem, PlanarMesh mesh)
    {
        double want = problem.Layers.Sum(l => l.Polygons.Sum(p => p.Area()));
        return Math.Abs(mesh.Cells.Sum(c => c.Area) - want) / want;
    }

    /// <summary>Connected pieces of the basis graph.</summary>
    private static int Conductors(PlanarMesh mesh)
    {
        var parent = Enumerable.Range(0, mesh.Cells.Count).ToArray();
        int Find(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
        foreach (var b in mesh.Bases) parent[Find(b.CellA)] = Find(b.CellB);
        return Enumerable.Range(0, mesh.Cells.Count).Select(Find).Distinct().Count();
    }

    private static string Hash(PlanarMesh mesh)
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            foreach (var c in mesh.Cells)
            {
                w.Write(c.LayerIndex); w.Write(c.IX); w.Write(c.IY);
                if (c.Shape is { } s) { w.Write((int)s.Kind); foreach (var p in s.Ring) { w.Write(p.X); w.Write(p.Y); } }
                else { w.Write(c.XMin); w.Write(c.YMin); w.Write(c.XMax); w.Write(c.YMax); }
            }
            foreach (var b in mesh.Bases)
            {
                w.Write(b.LayerIndex); w.Write(b.CellA); w.Write(b.CellB); w.Write((int)b.Direction);
                if (b.EdgeStart is { } e0 && b.EdgeEnd is { } e1) { w.Write(e0.X); w.Write(e0.Y); w.Write(e1.X); w.Write(e1.Y); }
            }
        }
        return Convert.ToHexString(SHA256.HashData(ms.ToArray()));
    }

    /// <summary>PM-4 — a chain of short chords whose outermost one is stackable only while a joint's gap is kept, not the
    /// chain end's trim, had a stack running backwards: the mesher threw on this half turn, and dropped the whole band of a
    /// full coil.</summary>
    [Fact]
    public void AFinelyFlattenedTurn_WhoseChainEndsOnAShortChord_IsMeshedByTheBand()
    {
        const int n = 128;
        Pt At(int k, double off) { double a = Math.PI / 2 + k * 2 * Math.PI / n, r = 60 + 24.0 * k / n + off; return new Pt(r * Math.Cos(a), r * Math.Sin(a)); }
        var ring = Enumerable.Range(0, n / 2 + 1).Select(k => At(k, 8.5)).Concat(Enumerable.Range(0, n / 2 + 1).Reverse().Select(k => At(k, -8.5)));
        var problem = PcmBandMeshes.Problem([PcmBandMeshes.Ccw([.. ring])], GaAs, 20e9);
        var report = Mesh(problem, Band(local: true) with { MinCellsAcrossConductor = 2, EdgeCells = 1 });
        Assert.Contains(report.Mesh.Cells, c => c.IsBand);
        Assert.Null(PlanarBandMesh.Validate(report.Mesh));
        Assert.DoesNotContain(report.AllFindings, x => x.Text.Contains("could not be triangulated", StringComparison.Ordinal));
    }

    /// <summary>An arc of centre radius <paramref name="r"/> and width <paramref name="w"/> (µm) through
    /// <paramref name="deg"/>°, its outer edge flattened at <paramref name="no"/> steps and its inner at
    /// <paramref name="ni"/>, rounded to the nanometre as a drawn layout is.</summary>
    internal static Pt[] Arc(double r, double w, double deg, int no, int ni)
    {
        var outer = new List<Pt>(); var inner = new List<Pt>();
        for (int i = 0; i <= no; i++) { double a = deg * Math.PI / 180 * i / no; outer.Add(new Pt(Math.Round((r + w / 2) * Math.Cos(a), 3), Math.Round((r + w / 2) * Math.Sin(a), 3))); }
        for (int i = 0; i <= ni; i++) { double a = deg * Math.PI / 180 * i / ni; inner.Add(new Pt(Math.Round((r - w / 2) * Math.Cos(a), 3), Math.Round((r - w / 2) * Math.Sin(a), 3))); }
        inner.Reverse();
        return PcmBandMeshes.Ccw([.. outer, .. inner]);
    }

    /// <summary>The narrow arc turning from +y to −x, with a Manhattan lead <paramref name="lead"/> µm long on each end and
    /// a port at each lead's far end.</summary>
    internal static (PlanarProblem, PlanarPort[]) ArcWithLeads(double r, double w, int n, double lead)
    {
        double ro = r + w / 2, ri = r - w / 2;
        var ring = new List<Pt> { new(ri, -lead), new(ro, -lead) };
        for (int i = 0; i <= n; i++) { double a = 0.5 * Math.PI * i / n; ring.Add(new Pt(ro * Math.Cos(a), ro * Math.Sin(a))); }
        ring.Add(new Pt(-lead, ro)); ring.Add(new Pt(-lead, ri));
        for (int i = n; i >= 0; i--) { double a = 0.5 * Math.PI * i / n; ring.Add(new Pt(ri * Math.Cos(a), ri * Math.Sin(a))); }
        var clean = new List<Pt>();
        foreach (var p in ring) if (clean.Count == 0 || (clean[^1] - p).Len > 1e-9) clean.Add(p);
        var problem = PcmBandMeshes.Problem([PcmBandMeshes.Ccw([.. clean])], GaAs, 20e9);
        return (problem, [new PlanarPort(1, new EmPoint(r * 1e-6, -lead * 1e-6), PlanarPortSide.MinY, 50.0),
                          new PlanarPort(2, new EmPoint(-lead * 1e-6, r * 1e-6), PlanarPortSide.MinX, 50.0)]);
    }
}
