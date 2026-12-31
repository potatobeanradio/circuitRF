// PCM-7 — vias on their outline (brief-pcm-7-via-walls.md, Part B). One test per claim, no solve longer than one frequency.
// Part A's measurements and the every-example table are tools/PcmBandSpike --pcm7, recorded in src/Engine/Mom/RESOLVED.md §PCM-7.

using System.Numerics;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Tests.Mom.Support;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.Mom;

public sealed class Pcm7ViaWallTests(ITestOutputHelper output)
{
    private const double F = 10e9;
    private static EmPoint P(double x, double y) => new(x * 1e-6, y * 1e-6);
    private static PlanarPolygon Rect(double x0, double y0, double x1, double y1) => new([P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1)]);

    private static readonly PlanarMeshSettings Band = new(Auto: false, CellsPerWavelength: 20, MinCellsAcrossConductor: 20)
    { BoundaryCells = PlanarBoundaryCells.Band };

    /// <summary>A 60 µm square backside via in a 130 × 100 µm Metal1 pad on 100 µm GaAs (Part A's backside fixture, no port).</summary>
    private static PlanarProblem Backside(double sigma = 4.1e7) => new(
        [new PlanarConductorLayer("Metal1", [Rect(0, -50, 130, 50)], 4.1e7, 3e-6, 100e-6)],
        GroundedSlab.GaAsStarter, F, Vias: [new PlanarVia(PlanarVia.GroundTerminal, 0, [Rect(50, -30, 110, 30)], sigma)]);

    private static PlanarMesh MeshOf(PlanarProblem p, PlanarMeshSettings? st = null) =>
        SurfaceMesher.Mesh(p, st ?? Band, PlanarEdgeReference.LocalConductorWidth).Mesh;

    /// <summary>The z-average of ∂/∂ρ (1/R) over a via of length ℓ touching the level, −1/(ρ√(ρ² + ℓ²)): the static core of
    /// the wall's mixed term, with its 1/ρ singularity. The claim is about the integration of a given radial derivative, so a
    /// closed form stands in for the fitted kernel, whose every evaluation is a DCIM sum.</summary>
    private static Complex StaticDG(double rho) => -1.0 / (rho * Math.Sqrt(rho * rho + 100e-6 * 100e-6));

    /// <summary>The wall × half term from its definition, <c>j·(1/e)∫_e ∫_h dG(ρ)·f(r′)·(r − r′)/ρ</c>, by brute force and
    /// written independently of the fill: the outer integral composite Gauss, graded toward the segment's ends and toward
    /// every support vertex on its line; the inner one in POLAR coordinates about the outer point (dA = ρ dρ dθ cancels the
    /// 1/ρ), the angle split at every vertex direction, the radius from where the ray enters the convex support to where it
    /// leaves.</summary>
    private static Complex BruteForceWallHalf(EmPoint a, EmPoint b, EmPoint[] ring, in PlanarBandCores.Half h, double ox, double oy)
    {
        double e = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
        double tx = (b.X - a.X) / e, ty = (b.Y - a.Y) / e;
        var breaks = new List<double> { 0, e };
        foreach (var v in ring)
        {
            double s = (v.X - a.X) * tx + (v.Y - a.Y) * ty, off = Math.Abs(-(v.X - a.X) * ty + (v.Y - a.Y) * tx);
            if (off < 1e-9 * e && s > 1e-9 * e && s < e * (1 - 1e-9)) breaks.Add(s);
        }
        breaks.Sort();
        var (gx, gw) = (new double[16], new double[16]);
        { var r = GaussLegendre(16); gx = r.X; gw = r.W; }
        var hh = h;
        Complex total = Complex.Zero;
        for (int k = 0; k + 1 < breaks.Count; k++)
            foreach (var (s0, s1) in Graded(breaks[k], breaks[k + 1]))
                for (int i = 0; i < gx.Length; i++)
                {
                    double sv = 0.5 * (s0 + s1) + 0.5 * (s1 - s0) * gx[i], ws = 0.5 * (s1 - s0) * gw[i];
                    double x = a.X + sv * tx, y = a.Y + sv * ty;
                    total += ws * Inner(x, y);
                }
        return Complex.ImaginaryOne * total / e;

        Complex Inner(double x, double y)
        {
            double cx = ring.Average(v => v.X) - x, cy = ring.Average(v => v.Y) - y, c0 = Math.Atan2(cy, cx);
            var th = new List<double>();
            foreach (var v in ring)
            {
                double dx = v.X - x, dy = v.Y - y;
                if (Math.Sqrt(dx * dx + dy * dy) < 1e-12) continue;
                th.Add(Math.IEEERemainder(Math.Atan2(dy, dx) - c0, 2 * Math.PI));
            }
            th.Sort();
            Complex sum = Complex.Zero;
            for (int k = 0; k + 1 < th.Count; k++)
                foreach (var (t0, t1) in Graded(th[k], th[k + 1]))
                    for (int i = 0; i < gx.Length; i++)
                    {
                        double t = c0 + 0.5 * (t0 + t1) + 0.5 * (t1 - t0) * gx[i], wt = 0.5 * (t1 - t0) * gw[i];
                        double ux = Math.Cos(t), uy = Math.Sin(t);
                        double r0 = double.PositiveInfinity, r1 = 0;
                        for (int m = 0; m < ring.Length; m++)
                        {
                            var p = ring[m]; var q = ring[(m + 1) % ring.Length];
                            double ex = q.X - p.X, ey = q.Y - p.Y, den = ux * ey - uy * ex;
                            if (Math.Abs(den) < 1e-30) continue;
                            double wx = p.X - x, wy = p.Y - y;
                            double rr = (wx * ey - wy * ex) / den, sp = (wx * uy - wy * ux) / den;
                            if (sp < -1e-12 || sp > 1 + 1e-12 || rr < -1e-15) continue;
                            r0 = Math.Min(r0, Math.Max(rr, 0)); r1 = Math.Max(r1, rr);
                        }
                        if (!(r1 > r0)) continue;
                        if (r0 < 1e-9 * (r1 - r0)) r0 = 0;
                        for (int j = 0; j < gx.Length; j++)
                        {
                            double rho = 0.5 * (r0 + r1) + 0.5 * (r1 - r0) * gx[j], wr = 0.5 * (r1 - r0) * gw[j];
                            double px = x + rho * ux, py = y + rho * uy, u = px - ox, w = py - oy;
                            double fx = hh.F0 + hh.F1 * u + hh.F2 * w, fy = hh.F3 + hh.F4 * u + hh.F5 * w;
                            // dG(ρ)·f·(r − r′)/ρ · ρ dρ dθ, with r − r′ = −ρ û
                            sum += wt * wr * StaticDG(rho) * rho * (-(ux * fx + uy * fy));
                        }
                    }
            return sum;
        }
    }

    /// <summary>[lo, hi] cut into panels graded geometrically (ratio 0.2, 10 levels) toward both ends.</summary>
    private static IEnumerable<(double, double)> Graded(double lo, double hi)
    {
        double mid = 0.5 * (lo + hi);
        var cuts = new List<double> { lo, mid, hi };
        for (int k = 1; k <= 10; k++) { double f = 0.5 * Math.Pow(0.2, k); cuts.Add(lo + f * (hi - lo)); cuts.Add(hi - f * (hi - lo)); }
        cuts.Sort();
        for (int k = 0; k + 1 < cuts.Count; k++) yield return (cuts[k], cuts[k + 1]);
    }

    private static (double[] X, double[] W) GaussLegendre(int n)
    {
        var x = new double[n]; var w = new double[n];
        for (int i = 0; i < n; i++)
        {
            double z = Math.Cos(Math.PI * (i + 0.75) / (n + 0.5)), dp;
            for (;;)
            {
                double p0 = 1, p1 = z;
                for (int k = 2; k <= n; k++) { double p2 = ((2 * k - 1) * z * p1 - (k - 1) * p0) / k; p0 = p1; p1 = p2; }
                dp = n * (z * p1 - p0) / (z * z - 1);
                double dz = p1 / dp; z -= dz;
                if (Math.Abs(dz) < 1e-15) break;
            }
            x[i] = z; w[i] = 2 / ((1 - z * z) * dp * dp);
        }
        return (x, w);
    }

    [Fact]
    public void TheWallsMixedTerm_IsItsLineIntegral()
    {
        var p = Backside();
        var mesh = MeshOf(p, Band with { MinCellsAcrossConductor = 8 });
        var cores = PlanarBandFill.BuildCores(mesh);
        int w = Enumerable.Range(0, mesh.Bases.Count).First(i => mesh.Bases[i].IsWall);
        var seg = PlanarBandFill.ViaFoot.Of(mesh, mesh.Bases[w]);
        double floor = Math.Max(cores.RhoFloorM, 1e-30);
        var (cx, cy) = seg.Centre;
        // the halves nearest the wall: its own foot triangle's, the one across its edge, and their neighbours
        var near = Enumerable.Range(0, mesh.Bases.Count)
            .Where(b => mesh.Bases[b].Direction != PlanarBasisDirection.Z)
            .SelectMany(b => new[] { 2 * b, 2 * b + 1 })
            .Where(hx => cores.Halves[hx].Support >= 0)
            .OrderBy(hx => { var s = cores.Supports[cores.Halves[hx].Support]; return Math.Abs(s.Ox - cx) + Math.Abs(s.Oy - cy); })
            .Take(8).ToList();
        double worst = 0, scale = 0;
        foreach (int hx in near)
        {
            var h = cores.Halves[hx];
            var s = cores.Supports[h.Support];
            Complex wall = PlanarBandFill.WallBandHalf(seg, cores, h, StaticDG, StaticDG, floor);
            Complex brute = BruteForceWallHalf(seg.A, seg.B, s.Ring, h, s.Ox, s.Oy);
            output.WriteLine($"half {hx} (centroid {s.Ox * 1e6:F1},{s.Oy * 1e6:F1}): wall {wall.Imaginary:E6}, brute force {brute.Imaginary:E6}");
            worst = Math.Max(worst, (wall - brute).Magnitude);
            scale = Math.Max(scale, brute.Magnitude);
        }
        worst /= scale;
        output.WriteLine($"worst difference from the brute-force line integral, of the largest entry: {worst:E2}");
        Assert.True(worst < 1e-3, $"the wall's mixed term is {worst:P3} of the largest entry from its brute-force line integral");
    }

    // ── R-pcm7-1/2 — the mesher ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void ABacksideVia_OnBand_IsFourWalls_DrawsNoGridline_AndConducts()
    {
        var p = Backside();
        var band = MeshOf(p);
        var stair = MeshOf(p, Band with { BoundaryCells = PlanarBoundaryCells.Staircase });
        var walls = band.Bases.Where(b => b.IsWall).ToList();
        Assert.Equal(4, walls.Count);
        Assert.All(walls, b => Assert.True(b.AttachesToGround && b.CellA == b.CellB));
        // ring order from the polygon's first vertex, end to start
        for (int k = 0; k < 4; k++) Assert.Equal(walls[k].EdgeEnd, walls[(k + 1) % 4].EdgeStart);
        Assert.Equal(P(50, -30), walls[0].EdgeStart);
        // walls follow every other basis
        int first = band.Bases.ToList().FindIndex(b => b.IsWall);
        Assert.All(band.Bases.Skip(first), b => Assert.True(b.IsWall));
        // the footprint's own lines are gone: x = 50 µm and x = 110 µm are lines of the solid mesh only
        Assert.Contains(stair.GridX, x => Math.Abs(x - 50e-6) < 1e-12);
        Assert.DoesNotContain(band.GridX, x => Math.Abs(x - 50e-6) < 1e-12);
        Assert.True(band.Bases.Count < stair.Bases.Count, $"band {band.Bases.Count}, staircase {stair.Bases.Count}");
        Assert.Null(PlanarBandMesh.Validate(band));
        Assert.Empty(PlanarConductors.FindSeveredConductors(p, band, []));
        output.WriteLine($"N staircase {stair.Bases.Count}, walls {band.Bases.Count}");
    }

    [Fact]
    public void WithWallsOff_ABandMesh_OfManhattanArtwork_IsTheStaircase()
    {
        var p = Backside();
        var off = MeshOf(p, Band with { ViaWalls = false });
        var stair = MeshOf(p, Band with { BoundaryCells = PlanarBoundaryCells.Staircase });
        Assert.Equal(stair.Cells, off.Cells);
        Assert.Equal(stair.Bases, off.Bases);
    }

    // ── R-pcm7-3 — which via ──────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(60, 100, true)]     // backside via: extent/ℓ 0.6, measured
    [InlineData(6, 3, true)]        // Metal1–Metal2 post: 2.0, measured
    [InlineData(40, 2.8, false)]    // a MIM via window: 14, a plate joint
    [InlineData(625, 3, false)]     // a via-joined region: ≈ 200
    public void TheRule_IsExtentOverLength(double sideUm, double lengthUm, bool wall)
    {
        var sq = Rect(0, 0, sideUm, sideUm).Outer;
        Assert.Equal(wall, PlanarViaWallPlan.Eligible(sq, lengthUm * 1e-6) is not null);
    }

    // A footprint's SHAPE (round, non-convex) is BST-3's rule: Bst3RoundAndPolygonalWallTests.

    /// <summary>A wall whose span crosses a dielectric interface takes PSV-3's split pair: prism terms per sub-span pair,
    /// weighted ℓ_aℓ_b/(ℓ_iℓ_j), each put back with the wall's panel core. The static 1/R integral is additive over z, so
    /// with one coefficient on every sub-span pair the split singular part must be the whole one — both families, for a
    /// wall with itself and with its neighbour. (End to end, the wall rows of the backside via on a stack split at 50 µm
    /// with GaAs on both sides read 1.8e-5 of the largest entry from the unsplit stack's; that fill is ~100 s in Debug.)</summary>
    [Fact]
    public void ASplitWallPairsPrisms_SumToTheWholePairs()
    {
        var mesh = MeshOf(Backside(), Band with { MinCellsAcrossConductor = 4 });
        var walls = mesh.Bases.Where(b => b.IsWall).Select(b => PlanarBandFill.ViaFoot.Of(mesh, b)).ToArray();
        var whole = new ViaZIntegral.Span(0, 100e-6);
        ViaZIntegral.Span[] subs = [new(0, 30e-6), new(30e-6, 100e-6)];
        Complex c = new(1.0, 0.25);
        double worst = 0;
        foreach (bool image in new[] { false, true })
        {
            ViaZIntegral.PrismTerm[] one = [new(whole, whole, image, 0.0, c, 1.0)];
            var split = (from a in subs from b in subs
                         select new ViaZIntegral.PrismTerm(a, b, image, 0.0, c, a.Length * b.Length / (whole.Length * whole.Length))).ToArray();
            foreach (var other in new[] { walls[0], walls[1] })
            {
                Complex w = PlanarBandFill.SingularPanel(walls[0], other, one), s = PlanarBandFill.SingularPanel(walls[0], other, split);
                output.WriteLine($"{(image ? "image" : "direct")}, {(other == walls[0] ? "self" : "neighbour")}: whole {w:E8}, split {s:E8}");
                worst = Math.Max(worst, (w - s).Magnitude / w.Magnitude);
            }
        }
        Assert.True(worst < 1e-6, $"{worst:E2}");
    }

    // ── PCM-7b — the band's rim at low frequency ─────────────────────────────────────────────────────────────────

    /// <summary>A divergence-free current carries no charge, so its xᵀZx is the vector term alone and its loop inductance is
    /// the same at 1 GHz as at 10. A small HORIZONTAL loop across the band's rim (grid cells and band elements) read −197 pH
    /// at 1 GHz on the post's mesh while the band rows took a grid cell pair's potential from their own polygon moments; the
    /// grid block's and theirs differed at quadrature level, and at 1 GHz the scalar block is ~10⁵ the vector one.
    /// <para>PCM-10 R-pcm10-1 — and no band edge puts its half on a STRIP of a grid cell (a part of the cell, +1/A_strip
    /// against the cell's own rooftop at −1/A_cell): a loop through such a cell carried a charge dipole and read −938,718 pH
    /// at 1 GHz. The mesher no longer splits a grid face its region borders, so every loop is admissible here, and flat to
    /// 1e-3.</para></summary>
    [Fact]
    public void ALoopAcrossTheBandsRim_HasTheSameInductanceAt1And10GHz()
    {
        // a 45° line on one level: a band along its oblique run, the grid elsewhere
        var line = new PlanarPolygon(PcmBandMeshes.ZLine(72, 45, 150, 150).Select(q => P(q.X, q.Y)).ToList());
        var p = new PlanarProblem([new PlanarConductorLayer("Metal1", [line], 4.1e7, 3e-6, 100e-6)], GroundedSlab.GaAsStarter, F);
        var mesh = MeshOf(p, Band with { EdgeMesh = false, MinCellsAcrossConductor = 2 });
        int n = mesh.Bases.Count;
        // no band edge's half is a strip of a GRID cell (a band element's own face may still be split: PMS-4)
        foreach (var b in mesh.Bases.Where(b => b.IsEdge))
        {
            var (ha, hb) = PlanarBasisFunctions.HalfSupports(mesh, b);
            Assert.True(ha.IsWholeCell || mesh.Cells[b.CellA].IsBand, $"a strip of grid cell {b.CellA}");
            Assert.True(hb.IsWholeCell || mesh.Cells[b.CellB].IsBand, $"a strip of grid cell {b.CellB}");
        }
        // a GRID rooftop into a cell that carries band halves: the loop through it closes through the band, so a grid cell
        // carries both a grid half and a band half — the pairs whose potential the grid block and the band rows share
        var usable = mesh.Bases.Select(_ => true).ToArray();
        var touched = new HashSet<int>();
        for (int b = 0; b < n; b++)
            if (mesh.Bases[b].IsEdge && usable[b]) { touched.Add(mesh.Bases[b].CellA); touched.Add(mesh.Bases[b].CellB); }
        var grid = Enumerable.Range(0, n).Where(i => mesh.Bases[i].Direction is PlanarBasisDirection.X or PlanarBasisDirection.Y).ToList();
        int first = grid.Where(i => touched.Contains(mesh.Bases[i].CellA) && touched.Contains(mesh.Bases[i].CellB))
                        .Concat(grid.Where(i => touched.Contains(mesh.Bases[i].CellB))).First();
        // the shortest loop through it: back from its B cell to its A cell over horizontal bases
        var x = new double[n]; x[first] = 1;
        int start = mesh.Bases[first].CellB, goal = mesh.Bases[first].CellA;
        var prev = new (int B, int From)[mesh.Cells.Count];
        Array.Fill(prev, (-1, -1));
        prev[start] = (-2, -2);
        var queue = new Queue<int>([start]);
        while (queue.Count > 0 && prev[goal].B == -1)
        {
            int u = queue.Dequeue();
            for (int b = 0; b < n; b++)
            {
                var bb = mesh.Bases[b];
                if (b == first || !usable[b] || bb.Direction == PlanarBasisDirection.Z || (bb.CellA != u && bb.CellB != u)) continue;
                int v = bb.CellA == u ? bb.CellB : bb.CellA;
                if (prev[v].B == -1) { prev[v] = (b, u); queue.Enqueue(v); }
            }
        }
        for (int v = goal; v != start; v = prev[v].From) { var (b, u) = prev[v]; x[b] += mesh.Bases[b].CellA == u ? 1 : -1; }
        var loop = Enumerable.Range(0, n).Where(b => x[b] != 0).ToArray();
        Assert.Contains(loop, b => mesh.Bases[b].IsEdge);                  // it does cross into the band
        output.WriteLine($"N {n}");

        var cores = PlanarBandFill.BuildCores(mesh);
        double L(double f)
        {
            var pair = PlanarKernelPair.Fit(GroundedSlab.GaAsStarter, f);
            var z = PlanarBandFill.FillLower(cores, pair.VectorPotential, pair.Scalar, 2 * Math.PI * f).ToDense();
            Complex v = 0;
            foreach (int i in loop) foreach (int j in loop) v += x[i] * z[i, j] * x[j];
            return v.Imaginary / (2 * Math.PI * f);
        }
        double l1 = L(1e9), l10 = L(10e9);
        output.WriteLine($"loop of {loop.Length} bases: L {l1 * 1e12:F4} pH at 1 GHz, {l10 * 1e12:F4} pH at 10 GHz");
        Assert.True(l10 > 0 && Math.Abs(l1 - l10) < 1e-3 * l10, $"{l1 * 1e12:F4} pH against {l10 * 1e12:F4} pH");
    }

    // ── the barrel and the DC resistor ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheWallsDcBarrels_InParallel_AreTheFootprints()
    {
        var p = Backside();
        var mesh = MeshOf(p);
        var loss = PlanarConductorLoss.For(p);
        var levels = PlanarLevels.From(p);
        double g = mesh.Bases.Where(b => b.IsWall).Sum(b => 1.0 / loss.BarrelAt(mesh, levels, b, 0).Real);
        double expected = 4.1e7 * 60e-6 * 60e-6 / 100e-6;          // σA/ℓ
        Assert.Equal(expected, g, expected * 1e-12);
    }

    // ── PCM-10 R-pcm10-3 — walls in the accelerated solve ─────────────────────────────────────────────────────────

    /// <summary>The accelerated solve takes a wall mesh: the bordered operator carries the walls in its dense border with
    /// the dense band fill's own entries (<c>PlanarBandFill.WallEntries</c>, which the dense wall block reads too). Before,
    /// the context refused it by name. The accuracy against the dense solve was measured in Release (`--pcm10 aimwall` and
    /// the Pad example, RESOLVED.md §PCM-10 R-pcm10-3): a fill of a wall mesh is ~50 s in Debug even at N = 159.</summary>
    [Fact]
    public void TheAcceleratedSolve_TakesAWallMesh()
    {
        var mesh = MeshOf(Backside());
        Assert.Contains(mesh.Bases, b => b.IsWall);
        var ctx = new PlanarSolveContext(mesh, [], PlanarFillSettings.Default with { Aim = PlanarAimSettings.Default },
                                         PlanarLevels.From(Backside()), 100e-6);
        Assert.Same(mesh, ctx.Mesh);
    }

    // ── §PCM review — readers of a wall mesh ──────────────────────────────────────────────────────────────────────

    /// <summary>An internal port stands on a ground via that qualifies as a wall: the mesher keeps THAT via solid (the
    /// port is resolved over its footprint's grid positions), the other via on the level is still a wall, and the port
    /// resolves. Before, the attachment walk indexed the wall's foot triangles at grid position (−1, −1).</summary>
    [Fact]
    public void AnInternalPort_OnAQualifyingGroundVia_KeepsItSolid_AndResolves()
    {
        var p = new PlanarProblem(
            [new PlanarConductorLayer("Metal1", [Rect(0, -50, 260, 50)], 4.1e7, 3e-6, 100e-6)],
            GroundedSlab.GaAsStarter, F,
            Vias: [new PlanarVia(PlanarVia.GroundTerminal, 0, [Rect(20, -30, 80, 30)], 4.1e7),
                   new PlanarVia(PlanarVia.GroundTerminal, 0, [Rect(160, -30, 220, 30)], 4.1e7)]);
        var port = new PlanarPort(1, P(50, 0), PlanarPortSide.MinX, 50.0, LayerIndex: 0, Kind: PlanarPortKind.Internal);
        var mesh = SurfaceMesher.Mesh(p, Band, PlanarEdgeReference.LocalConductorWidth, ports: [port]).Mesh;

        Assert.Equal(4, mesh.Bases.Count(b => b.IsWall));                                  // the other via only
        Assert.Equal(1, SurfaceMesher.WallViaCount(p, Band, [port]));
        var r = PlanarPorts.Resolve(mesh, port);
        Assert.NotEmpty(r.BasisIndices);
        Assert.All(r.BasisIndices, b => Assert.True(mesh.Bases[b].AttachesToGround && !mesh.Bases[b].IsWall));
    }

    /// <summary>A port at the end face of a small pad over a ground via drives that pad: the via stays solid, since a wall's
    /// region has no grid cells for the port's cut. Before, the port took the nearest metal of its row, another conductor.</summary>
    [Fact]
    public void AnEdgePort_OnAPadOverAGroundVia_DrivesThatPad()
    {
        var p = new PlanarProblem(
            [new PlanarConductorLayer("Metal1", [Rect(-25, 0, 25, 80), Rect(-43, -400, 43, -120)], 4.1e7, 3e-6, 100e-6)],
            GroundedSlab.GaAsStarter, F,
            Vias: [new PlanarVia(PlanarVia.GroundTerminal, 0, [Rect(-15, 10, 15, 70)], 4.1e7)]);
        var port = new PlanarPort(1, P(0, 0), PlanarPortSide.MinY, 50.0, LayerIndex: 0);
        var r = PlanarPorts.Resolve(SurfaceMesher.Mesh(p, Band with { MinCellsAcrossConductor = 3, LocalGrid = true }, PlanarEdgeReference.LocalConductorWidth, ports: [port]).Mesh, port);
        Assert.Equal(0, r.OuterEdgeM, 9);
        Assert.Equal(50e-6, r.WidthM, 9);
    }

    /// <summary>A band basis is an in-plane current: the current-density map reports no via current on a band mesh with
    /// no via. Before, an Edge basis fell into the vertical arm and every band element read as a via foot.</summary>
    [Fact]
    public void ABandMesh_WithNoVia_ReportsNoViaCurrent()
    {
        var p = new PlanarProblem(
            [new PlanarConductorLayer("Metal1", [new([P(0, -50), P(200, -50), P(260, 10), P(260, 50), P(0, 50)])],
                                      4.1e7, 3e-6, 100e-6)],
            GroundedSlab.GaAsStarter, F);
        var mesh = MeshOf(p);
        Assert.Contains(mesh.Bases, b => b.IsEdge);
        var x = new NumFlat.Vec<Complex>(mesh.Bases.Count);
        for (int i = 0; i < x.Count; i++) x[i] = Complex.One;
        var map = PlanarCurrentDensity.Compute(mesh, x, 1, F);
        Assert.False(map.HasVerticalCurrent);
    }

    /// <summary>Two wall footprints that TOUCH (touching is not an overlap, so both stay walls) share two vertices; each
    /// wall still takes its own footprint's area and perimeter for its barrel and DC resistor. Before, the chain looked the
    /// next edge up by its start point across the level and crossed into the other footprint.</summary>
    [Fact]
    public void TouchingWallFootprints_EachKeepTheirOwnAreaAndPerimeter()
    {
        var p = new PlanarProblem(
            [new PlanarConductorLayer("Metal1", [Rect(0, -50, 220, 50)], 4.1e7, 3e-6, 100e-6)],
            GroundedSlab.GaAsStarter, F,
            Vias: [new PlanarVia(PlanarVia.GroundTerminal, 0, [Rect(50, -30, 110, 30)], 4.1e7),
                   new PlanarVia(PlanarVia.GroundTerminal, 0, [Rect(110, -30, 170, 30)], 4.1e7)]);
        var mesh = MeshOf(p);
        var walls = mesh.Bases.Where(b => b.IsWall).ToList();
        Assert.Equal(8, walls.Count);
        foreach (var w in walls)
        {
            var (area, per) = PlanarViaWalls.FootprintOf(mesh, w);
            Assert.Equal(60e-6 * 60e-6, area, 1e-18);
            Assert.Equal(240e-6, per, 1e-15);
        }
    }
}
