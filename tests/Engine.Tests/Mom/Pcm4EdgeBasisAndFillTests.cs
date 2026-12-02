// PCM-4 — the edge basis over grid, rotated-rectangle, triangle and curved-row halves, and its fill
// (docs/briefs/brief-pcm-4-edge-basis-and-fill.md). The band meshes come from PCM-2's scratch mesher on the shipped grid
// (Support/PcmBandMeshes.cs), except the curved-row arc, which is built directly.

using System.Numerics;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Tests.Mom.Support;
using NumFlat;

namespace CircuitRF.Engine.Tests.Mom;

public sealed class Pcm4EdgeBasisAndFillTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly GroundedSlab GaAs = GroundedSlab.GaAsStarter;
    private const double F = 10e9;
    private static double Omega => 2 * Math.PI * F;

    private static readonly Lazy<PcmBandMeshes.BandMesh> Line45 = new(() =>
        PcmBandMeshes.Build([PcmBandMeshes.ZLine(72, 45, 400, 2160)], GaAs, 30e9));

    private static readonly Lazy<PcmBandMeshes.BandMesh> Line30Short = new(() =>
        PcmBandMeshes.Build([PcmBandMeshes.ZLine(72, 30, 200, 600)], GaAs, 30e9));

    private static readonly Lazy<PcmBandMeshes.BandMesh> Pad = new(() =>
        PcmBandMeshes.Build([PcmBandMeshes.ChamferedPad(300, 90)], GaAs, 30e9));

    private static readonly Lazy<PlanarMesh> Arc = new(() =>
        PcmBandMeshes.CurvedRowArc(216e-6, 72e-6, 4, 90, 9, 120e-6, 2));

    private static IEnumerable<(string Name, PlanarMesh Mesh)> Fixtures()
    {
        yield return ("line 45°", Line45.Value.Mesh);
        yield return ("line 30°, short", Line30Short.Value.Mesh);
        yield return ("chamfered pad", Pad.Value.Mesh);
        yield return ("curved-row arc", Arc.Value);
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // The meshes are well formed: R-pcm4-1 / R-pcm4-6
    // ══════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public void EveryFixture_IsAWellFormedBandMesh_InTheOrderingContract()
    {
        foreach (var (name, mesh) in Fixtures())
        {
            Assert.True(PlanarBandMesh.HasBand(mesh), name);
            Assert.True(PlanarBandMesh.Validate(mesh) is null, $"{name}: {PlanarBandMesh.Validate(mesh)}");
            // the grid part keeps R-msh-2's (LayerIndex, IY, IX) order, compared as integers
            var grid = mesh.Cells.TakeWhile(c => !c.IsBand).ToList();
            for (int i = 1; i < grid.Count; i++)
                Assert.True((grid[i - 1].IY, grid[i - 1].IX).CompareTo((grid[i].IY, grid[i].IX)) < 0, name);
        }
        var arc = Arc.Value;
        Assert.Contains(arc.Cells, c => c.Shape?.Kind == PlanarElementKind.CurvedRowTrapezoid);
        Assert.Contains(arc.Cells, c => c.Shape?.Kind == PlanarElementKind.Triangle);
        Assert.Contains(Line45.Value.Mesh.Cells, c => c.Shape?.Kind == PlanarElementKind.RotatedRectangle);
    }

    [Fact]
    public void AMisOrderedBandMesh_IsRefused_ByTheContract()
    {
        var mesh = Pad.Value.Mesh;
        // move the first band basis in front of the grid's last one
        int first = mesh.Bases.ToList().FindIndex(b => b.IsEdge);
        var bases = mesh.Bases.ToList();
        (bases[first - 1], bases[first]) = (bases[first], bases[first - 1]);
        var bad = mesh with { Bases = bases };
        Assert.NotNull(PlanarBandMesh.OrderingViolation(bad));
        Assert.Throws<ArgumentException>(() => PlanarBandFill.BuildCores(bad));
    }

    [Fact]
    public void ARectangleFacingACurvedRow_DoesNotConform_AndIsRefused()
    {
        // R-pcm4-2b: a trapezoid's normal current rises along its cut, a rectangle's is flat. Joining them directly is a
        // line charge on the shared cut, so the mesh is refused; the arc fixture's triangle layer is the conforming joint.
        var c = new EmPoint(0, 216e-6);
        EmPoint P(double th, double r) => new(c.X + r * Math.Sin(th), c.Y - r * Math.Cos(th));
        double r0 = 180e-6, r1 = 252e-6, d = 0.1;
        var rect = PcmBandMeshes.Element(PlanarElementKind.RotatedRectangle,
            [new(-50e-6, c.Y - r1), new(0, c.Y - r1), new(0, c.Y - r0), new(-50e-6, c.Y - r0)]);
        var trap = PcmBandMeshes.Element(PlanarElementKind.CurvedRowTrapezoid, [P(0, r0), P(0, r1), P(d, r1), P(d, r0)], c);
        var mesh = new PlanarMesh([rect, trap],
            [new PlanarBasis(0, 0, 1, PlanarBasisDirection.Edge) { EdgeStart = P(0, r0), EdgeEnd = P(0, r1) }],
            ["Metal"], [], []);
        double r = PlanarBandMesh.ConformityResidual(mesh, mesh.Bases[0]);
        Assert.True(r > 0.1, $"mismatch {r:G3}");
        Assert.Contains("does not conform", PlanarBandMesh.Validate(mesh));
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // G1 — bit-identity on Manhattan artwork
    // ══════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public void G1_AManhattanProblemWithBandSelected_IsTheStaircaseMeshAndZ_BitForBit()
    {
        var ring = new EmPoint[] { new(0, 0), new(600e-6, 0), new(600e-6, 72e-6), new(300e-6, 72e-6),
                                   new(300e-6, 300e-6), new(228e-6, 300e-6), new(228e-6, 72e-6), new(0, 72e-6) };
        var problem = new PlanarProblem([new PlanarConductorLayer("Metal", [new PlanarPolygon(ring)], 5.8e7, 4e-6)], GaAs, 10e9);
        var stair = SurfaceMesher.Mesh(problem, new PlanarMeshSettings { BoundaryCells = PlanarBoundaryCells.Staircase }).Mesh;
        var band  = SurfaceMesher.Mesh(problem, new PlanarMeshSettings { BoundaryCells = PlanarBoundaryCells.Band }).Mesh;

        Assert.False(PlanarBandMesh.HasBand(band));
        Assert.Equal(stair.Cells, band.Cells);
        Assert.Equal(stair.Bases, band.Bases);

        var st = PlanarFillSettings.Default with { ConductorLoss = PlanarConductorLoss.For(problem) };
        var pair = PlanarKernelPair.Fit(GaAs, F);
        var za = PlanarFill.FillLower(PlanarFill.BuildCores(stair, st), pair.VectorPotential, pair.Scalar, Omega).ToDense();
        var zb = PlanarFill.FillLower(PlanarFill.BuildCores(band, st), pair.VectorPotential, pair.Scalar, Omega).ToDense();
        AssertBitIdentical(za, zb);
    }

    [Fact]
    public void G1_OnABandMesh_TheGridBlockIsTodaysFill_BitForBit()
    {
        var bm = Pad.Value;
        var st = PlanarFillSettings.Default with { ConductorLoss = PlanarConductorLoss.For(PcmBandMeshes.Problem([PcmBandMeshes.ChamferedPad(300, 90)], GaAs, 30e9)) };
        var cores = PlanarBandFill.BuildCores(bm.Mesh, st);
        var pair = PlanarKernelPair.Fit(GaAs, F);
        var z = PlanarBandFill.FillLower(cores, pair.VectorPotential, pair.Scalar, Omega);
        var g = PlanarFill.FillLower(PlanarFill.BuildCores(cores.GridMesh, st), pair.VectorPotential, pair.Scalar, Omega);
        int ng = cores.GridBasisCount;
        Assert.True(ng > 0 && ng < bm.Mesh.Bases.Count);
        for (int j = 0; j < ng; j++)
            for (int i = j; i < ng; i++)
            {
                Assert.Equal(BitConverter.DoubleToInt64Bits(g.Lower(i, j).Real), BitConverter.DoubleToInt64Bits(z.Lower(i, j).Real));
                Assert.Equal(BitConverter.DoubleToInt64Bits(g.Lower(i, j).Imaginary), BitConverter.DoubleToInt64Bits(z.Lower(i, j).Imaginary));
            }
    }

    [Fact]
    public void TodaysFillAndSweep_RefuseABandMesh_ByName()
    {
        var mesh = Pad.Value.Mesh;
        var ex = Assert.Throws<PlanarBandRefusedException>(() => PlanarFill.BuildCores(mesh));
        Assert.Contains("Staircase", ex.Message);
        // PCM-6 — the sweep's context fills a band mesh with PlanarBandFill; what it still refuses is the accelerated solve.
        Assert.NotNull(new PlanarSolveContext(mesh, []).Mesh);
        Assert.Throws<PlanarBandRefusedException>(() => new PlanarSolveContext(mesh, [],
            PlanarFillSettings.Default with { Aim = new PlanarAimSettings() }, slabHeightM: 100e-6));
    }

    private static void AssertBitIdentical(Mat<Complex> a, Mat<Complex> b)
    {
        Assert.Equal(a.RowCount, b.RowCount);
        for (int i = 0; i < a.RowCount; i++)
            for (int j = 0; j < a.ColCount; j++)
            {
                Assert.Equal(BitConverter.DoubleToInt64Bits(a[i, j].Real), BitConverter.DoubleToInt64Bits(b[i, j].Real));
                Assert.Equal(BitConverter.DoubleToInt64Bits(a[i, j].Imaginary), BitConverter.DoubleToInt64Bits(b[i, j].Imaginary));
            }
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // G3 — divergence and continuity
    // ══════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public void G3_EveryBandHalf_CarriesOneAmpereAcrossItsOwnEdge_NoneAcrossAnyOther_AndTheChargeCancels()
    {
        int checkedBases = 0;
        foreach (var (name, mesh) in Fixtures())
            for (int i = 0; i < mesh.Bases.Count; i++)
            {
                var b = mesh.Bases[i];
                if (!b.IsEdge) continue;
                var (ha, hb) = PlanarBasisFunctions.HalfSupports(mesh, b);
                var (e0, e1) = PlanarBandMesh.SharedEdge(mesh, b);
                foreach (var (h, outward) in new[] { (ha, +1.0), (hb, -1.0) })
                {
                    // outward flux through each edge of the support; the shared edge carries +1 out of A, −1 out of B
                    var r = h.Ring;
                    for (int k = 0; k < r.Count; k++)
                    {
                        var p = r[k]; var q = r[(k + 1) % r.Count];
                        double flux = EdgeFlux(h.Current, p, q);
                        bool own = OnSegment(e0, e1, p) && OnSegment(e0, e1, q);
                        double want = own ? outward : 0.0;
                        Assert.True(Math.Abs(flux - want) < 1e-9, $"{name} basis {i}: flux {flux:G6} through edge {k}, want {want}");
                    }
                    Assert.Equal(h.Sign, h.Current.Divergence * h.Area, 9);
                }
                Assert.Equal(0.0, ha.Divergence * ha.Area + hb.Divergence * hb.Area, 12);
                Assert.True(PlanarBandMesh.ConformityResidual(mesh, b) < 1e-9, $"{name} basis {i}");
                checkedBases++;
            }
        Assert.True(checkedBases > 500, $"{checkedBases}");
    }

    /// <summary>∫ f·n̂ dℓ outward of a CCW ring's edge p → q; f·n̂ is affine along it, so the midpoint is exact.</summary>
    private static double EdgeFlux(PlanarAffineCurrent f, EmPoint p, EmPoint q)
    {
        double dx = q.X - p.X, dy = q.Y - p.Y;
        var (fx, fy) = f.At(0.5 * (p.X + q.X), 0.5 * (p.Y + q.Y));
        return fx * dy - fy * dx;
    }

    private static bool OnSegment(EmPoint a, EmPoint b, EmPoint p)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, len = Math.Sqrt(dx * dx + dy * dy);
        double cross = dx * (p.Y - a.Y) - dy * (p.X - a.X);
        double t = dx * (p.X - a.X) + dy * (p.Y - a.Y);
        return Math.Abs(cross) <= 1e-9 * len * len && t >= -1e-9 * len * len && t <= len * len * (1 + 1e-9);
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // G4 — reciprocity, measured with the roles swapped
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// The fill stores each entry once, so Z is symmetric by storage and an asymmetry would be dropped, not seen. So every
    /// sampled entry is integrated afresh both ways round — the row basis's halves outer, then the column's — and the two
    /// must agree to the fill's own accuracy. The same instrument on grid–grid pairs gives the figure the grid's
    /// integration holds, and the band must hold it too. The stored entry must also be the row-outer one.
    /// </summary>
    [Fact]
    public void G4_EveryBandEntry_IsReciprocal_ToTheToleranceTheGridHolds()
    {
        var bm = Pad.Value;
        var problem = PcmBandMeshes.Problem([PcmBandMeshes.ChamferedPad(300, 90)], GaAs, 30e9);
        var st = PlanarFillSettings.Default with { ConductorLoss = PlanarConductorLoss.For(problem) };
        var cores = PlanarBandFill.BuildCores(bm.Mesh, st);
        var pair = PlanarKernelPair.Fit(GaAs, F);
        var z = PlanarBandFill.FillLower(cores, pair.VectorPotential, pair.Scalar, Omega);
        int n = bm.Mesh.Bases.Count, ng = cores.GridBasisCount;
        double scale = 0;
        for (int i = 0; i < n; i++) scale = Math.Max(scale, z.Lower(i, i).Magnitude);

        double Asym(int i, int j)
            => (PlanarBandFill.EntryAt(cores, i, j, pair.VectorPotential, pair.Scalar, Omega)
              - PlanarBandFill.EntryAt(cores, j, i, pair.VectorPotential, pair.Scalar, Omega)).Magnitude / scale;

        double band = 0, grid = 0, stored = 0;
        var rnd = new Random(4);
        for (int k = 0; k < 20; k++)
        {
            int i = ng + rnd.Next(n - ng), j = rnd.Next(i + 1);
            band = Math.Max(band, Asym(i, j));
            var fresh = PlanarBandFill.EntryAt(cores, i, j, pair.VectorPotential, pair.Scalar, Omega);
            stored = Math.Max(stored, (fresh - z.Lower(i, j)).Magnitude / scale);
            int gi = rnd.Next(ng), gj = rnd.Next(ng);
            grid = Math.Max(grid, Asym(Math.Max(gi, gj), Math.Min(gi, gj)));
        }
        output.WriteLine($"N {n} (grid {ng}); |Z_mn − Z_nm| / max|Z_ii|: band {band:E2}, grid {grid:E2}; stored vs fresh {stored:E2}");
        Assert.True(band <= Math.Max(grid, 1.1e-5), $"band asymmetry {band:E2} against the grid's {grid:E2}");
        Assert.True(stored < 1e-6, $"the stored entry is not the row-outer integral: {stored:E2}");
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // R-pcm4-7 — conductor loss reads band halves, exactly
    // ══════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public void ThePolygonGram_IsTheGridsOwnClosedForm_OnGridBases_AndSymmetricOnBandOnes()
    {
        var bm = Pad.Value;
        var cores = PlanarBandFill.BuildCores(bm.Mesh);
        var gram = cores.GridCores.Gram;
        int ng = cores.GridBasisCount, checkedSlots = 0;
        for (int i = 0; i < ng; i++)
            for (int k = gram.RowPtr[i]; k < gram.RowPtr[i + 1]; k++)
            {
                int j = gram.ColIdx[k];
                double want = gram.Value[k];
                double got = PlanarBandFill.GramEntry(cores, Math.Max(i, j), Math.Min(i, j));
                Assert.True(Math.Abs(got - want) <= 1e-12 * Math.Abs(want) + 1e-3, $"grid Gram ({i},{j}): {got} vs {want}");
                checkedSlots++;
            }
        Assert.True(checkedSlots > 100);

        int n = bm.Mesh.Bases.Count;
        for (int i = ng; i < n; i++)
        {
            double self = PlanarBandFill.GramEntry(cores, i, i);
            Assert.True(self > 0, $"band basis {i} has ⟨f, f⟩ = {self}");
            for (int j = ng; j < i; j++)
                Assert.Equal(PlanarBandFill.GramEntry(cores, i, j), PlanarBandFill.GramEntry(cores, j, i), 9);
        }
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // G5 — PCM-3's rotation oracle through the production path
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// RESOLVED.md §PCM-3 G1/G2 on one stack (GaAs, 72 µm) and one density (product defaults at 30 GHz), at 10 GHz: the
    /// 45° line meshed with the band and the 0° line meshed by the grid, each filled and factored by the production code,
    /// a delta gap 200 µm into the left feed, β and R′ fitted from the cut currents along the oblique section. PCM-3's
    /// prototype read β/k₀ 2.9000 (0°) and 2.8977 (45° band), R′ 0.255 Ω/mm for both.
    /// </summary>
    [Fact]
    public void G5_TheRotationOracle_HoldsThroughTheProductionFill()
    {
        const double W = 72, Feed = 400, L = 2160;
        var (b0, r0, n0) = LineGamma(0, W, Feed, L);
        var (b45, r45, n45) = LineGamma(45, W, Feed, L);
        double dB = Math.Abs(b45 - b0) / b0, dR = Math.Abs(r45 - r0) / r0;
        output.WriteLine($"0°: N {n0}, β/k₀ {b0:F4}, R′ {r0:F4} Ω/mm;  45° band: N {n45}, β/k₀ {b45:F4}, R′ {r45:F4} Ω/mm;  " +
                         $"|Δβ|/β {dB:P3}, |ΔR′|/R′ {dR:P2}");
        Assert.True(dB <= 0.005, $"|Δβ|/β = {dB:P3} (G1 of PCM-3: ≤ 0.5 %)");
        Assert.True(dR <= 0.02, $"|ΔR′|/R′ = {dR:P2} (G2 of PCM-3: ≤ 2 %)");
        Assert.True(Math.Abs(b0 - 2.9000) / 2.9000 < 2e-3 && Math.Abs(b45 - 2.8977) / 2.8977 < 2e-3,
                    "PCM-3's own β rows are not reproduced");
        Assert.True(Math.Abs(r0 - 0.255) / 0.255 < 0.02 && Math.Abs(r45 - 0.255) / 0.255 < 0.02,
                    "PCM-3's own R′ rows are not reproduced");
    }

    private (double BetaOverK0, double RPrimeOhmPerMm, int N) LineGamma(double deg, double w, double feed, double len)
    {
        var ring = PcmBandMeshes.ZLine(w, deg, feed, len);
        var problem = PcmBandMeshes.Problem([ring], GaAs, 30e9);
        var st = PlanarFillSettings.Default with { ConductorLoss = PlanarConductorLoss.For(problem) };
        var bm = deg == 45 ? Line45.Value : PcmBandMeshes.Build([ring], GaAs, 30e9);
        var mesh = bm.Mesh;
        var pair = PlanarKernelPair.Fit(GaAs, F);
        var system = PlanarBandMesh.HasBand(mesh)
            ? PlanarSystem.Build(PlanarBandFill.BuildCores(mesh, st), pair.VectorPotential, pair.Scalar, Omega)
            : PlanarSystem.Build(PlanarFill.BuildCores(mesh, st), pair.VectorPotential, pair.Scalar, Omega);

        // the gap: the vertical gridline in the left feed nearest 200 µm, every x-rooftop across the line there
        double half = 0.5 * w * 1e-6;
        var xs = new List<(int B, double X)>();
        for (int b = 0; b < mesh.Bases.Count; b++)
        {
            var bb = mesh.Bases[b];
            if (bb.Direction != PlanarBasisDirection.X) continue;
            var c = mesh.Cells[bb.CellA];
            if (c.YMin >= -half - 1e-12 && c.YMax <= half + 1e-12 && c.XMax < feed * 1e-6) xs.Add((b, c.XMax));
        }
        double gapX = xs.Select(t => t.X).OrderBy(x => Math.Abs(x - 200e-6)).First();
        var rhs = new Vec<Complex>(mesh.Bases.Count);
        foreach (var (b, x) in xs) if (x == gapX) rhs[b] = 1.0;
        system.Factor();
        var I = system.Solve(rhs);

        // the cuts across the oblique section, more than 2W from either bend
        double th = deg * Math.PI / 180;
        var start = new EmPoint(feed * 1e-6, 0);
        var dir = new EmPoint(Math.Cos(th), Math.Sin(th));
        double margin = 2 * w * 1e-6, sectionLen = len * 1e-6;
        var cuts = new List<(double S, List<int> Bases)>();
        if (deg == 0)
        {
            var faces = new SortedDictionary<double, List<int>>();
            for (int b = 0; b < mesh.Bases.Count; b++)
            {
                var bb = mesh.Bases[b];
                if (bb.Direction != PlanarBasisDirection.X) continue;
                double x = mesh.Cells[bb.CellA].XMax;
                (faces.TryGetValue(x, out var l) ? l : faces[x] = []).Add(b);
            }
            foreach (var (x, l) in faces)
            {
                double s = x - start.X;
                if (s > margin && s < sectionLen - margin) cuts.Add((s, l));
            }
        }
        else
            foreach (var (mid, l) in bm.StackCuts)
            {
                double s = (mid.X - start.X) * dir.X + (mid.Y - start.Y) * dir.Y;
                if (s > margin && s < sectionLen - margin) cuts.Add((s, l));
            }
        cuts.Sort((a, b) => a.S.CompareTo(b.S));
        var sArr = cuts.Select(c => c.S).ToArray();
        var iArr = cuts.Select(c => c.Bases.Aggregate(Complex.Zero, (acc, b) => acc + I[b])).ToArray();
        double k0 = Omega / 299792458.0;
        var (gamma, resid) = PcmStandingWave.Fit(sArr, iArr, 2.9 * k0);
        Assert.True(resid < 5e-3, $"{deg}°: fit residual {resid:E2}");

        // R′ = Re Z_s·∫|J|² dA / ∫|I|² ds between the first and last cut; every element there carries whole halves
        var nrm = new EmPoint(-dir.Y, dir.X);
        double s0 = sArr[0], s1 = sArr[^1];
        var onCell = new Dictionary<int, List<(PlanarBasisHalf H, Complex C)>>();
        for (int b = 0; b < mesh.Bases.Count; b++)
        {
            var (ha, hb) = PlanarBasisFunctions.HalfSupports(mesh, mesh.Bases[b]);
            foreach (var h in new[] { ha, hb })
            {
                var c = mesh.Cells[h.CellIndex];
                double ds = (c.CentroidX - start.X) * dir.X + (c.CentroidY - start.Y) * dir.Y;
                double dn = (c.CentroidX - start.X) * nrm.X + (c.CentroidY - start.Y) * nrm.Y;
                if (ds <= s0 || ds >= s1 || Math.Abs(dn) >= half) continue;
                Assert.True(h.IsWholeCell, "a strip inside the measured section");
                (onCell.TryGetValue(h.CellIndex, out var l) ? l : onCell[h.CellIndex] = []).Add((h, I[b]));
            }
        }
        double j2 = 0;
        foreach (var (_, l) in onCell)
        {
            var r = l[0].H.Ring;
            for (int t = 1; t + 1 < r.Count; t++)
            {
                var p0 = r[0]; var p1 = r[t]; var p2 = r[t + 1];
                double area = 0.5 * ((p1.X - p0.X) * (p2.Y - p0.Y) - (p2.X - p0.X) * (p1.Y - p0.Y));
                foreach (var (x, y) in new[] { (0.5 * (p0.X + p1.X), 0.5 * (p0.Y + p1.Y)), (0.5 * (p1.X + p2.X), 0.5 * (p1.Y + p2.Y)), (0.5 * (p2.X + p0.X), 0.5 * (p2.Y + p0.Y)) })
                {
                    Complex jx = 0, jy = 0;
                    foreach (var (h, cI) in l) { var (fx, fy) = h.Current.At(x, y); jx += cI * fx; jy += cI * fy; }
                    j2 += area / 3 * (jx.Magnitude * jx.Magnitude + jy.Magnitude * jy.Magnitude);
                }
            }
        }
        double i2 = 0;
        for (int k = 0; k + 1 < sArr.Length; k++)
            i2 += 0.5 * (iArr[k].Magnitude * iArr[k].Magnitude + iArr[k + 1].Magnitude * iArr[k + 1].Magnitude) * (sArr[k + 1] - sArr[k]);
        double rPrime = PlanarSurfaceImpedance.Sheet(PcmBandMeshes.Sigma, 4e-6, Omega).Real * j2 / i2 / 1000;
        return (gamma.Imaginary / k0, rPrime, mesh.Bases.Count);
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // R-pcm4-4 — the static fill reads band halves
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// The static charge solve on a band mesh factors the band's P — grid cells and band elements as pulses — and its
    /// grid block is today's P bit for bit. (The physical half, the static rotation oracle — a straight line turned
    /// through 45° holds its capacitance to 0.035 % on the band and moves 3.0 % on the staircase — is a measurement in
    /// RESOLVED.md §PCM-4: at the shipped edge mesh it costs 25 s in a Debug build, which no routine test may.)
    /// </summary>
    [Fact]
    public void TheStaticPotential_OnABandMesh_KeepsTodaysGridBlock_AndChargesTheBand()
    {
        var bm = Pad.Value;
        var stat = PlanarKernelTerms.StaticScalar(GaAs);
        var cores = PlanarBandFill.BuildCores(bm.Mesh);
        var p = PlanarBandFill.ScalarPotentialMatrix(cores, stat);
        var g = PlanarFill.ScalarPotentialMatrix(PlanarFill.BuildCores(cores.GridMesh), stat);
        int mg = cores.GridCellCount, m = bm.Mesh.Cells.Count;
        for (int i = 0; i < mg; i++)
            for (int j = 0; j < mg; j++)
            {
                Assert.Equal(BitConverter.DoubleToInt64Bits(g[i, j].Real), BitConverter.DoubleToInt64Bits(p[i, j].Real));
                Assert.Equal(BitConverter.DoubleToInt64Bits(g[i, j].Imaginary), BitConverter.DoubleToInt64Bits(p[i, j].Imaginary));
            }
        for (int i = mg; i < m; i++)
            for (int j = 0; j < m; j++) Assert.Equal(p[i, j], p[j, i]);

        // every cell at 1 V: the charge is positive everywhere, the band's included, and the solve uses the band's P
        var q = PlanarDeembed.StaticChargeComplex(bm.Mesh, stat);
        Assert.Equal(m, q.Length);
        Assert.All(q, x => Assert.True(x.Real > 0));
    }
}
