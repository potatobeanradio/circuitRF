// PCM-5b — the band's speed, cost and quality on drawn boards (brief-pcm-5b-band-speed-and-cost.md). One test per claim;
// every shipped example is measured by the scratch harness (tools/PcmBandSpike --pcm5 examples), one setup at a time, and
// recorded in src/Engine/Mom/RESOLVED.md §PCM-5b. No timing assertion: the triangulator's work is COUNTED.

using System.Numerics;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Tests.Mom.Support;
using NumFlat;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.Mom;

public sealed class Pcm5bBandSpeedAndCostTests(ITestOutputHelper output)
{
    private static readonly GroundedSlab GaAs = GroundedSlab.GaAsStarter;

    private static PlanarMeshSettings Band(bool local = false) => new() { BoundaryCells = PlanarBoundaryCells.Band, LocalGrid = local };

    private static PlanarMeshReport Mesh(PlanarProblem p, PlanarMeshSettings s, IReadOnlyList<PlanarPort>? ports = null)
        => SurfaceMesher.Mesh(p, s, PlanarEdgeReference.LocalConductorWidth, ports: ports);

    /// <summary>A taper from 72 µm to 24 µm over <paramref name="lengthUm"/>: two long oblique edges too close together
    /// for rows of their own, so the whole band between them is triangles and grows with the length.</summary>
    private static Pt[] Taper(double lengthUm) =>
        PcmBandMeshes.Ccw([new(0, -36), new(lengthUm, -12), new(lengthUm, 12), new(0, 36)]);

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // G4 / R-pcm5b-3 — the triangulator's work is linear in its insertions
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// The same taper at 1×, 2× and 4× its length: refinement inserts proportionally more points, and the triangles it
    /// examines per insertion and the subsegments an encroachment test reads stay flat — an incremental queue and one bin's
    /// subsegments, not a rescan of everything per pass.
    /// <para>PCM-10 — per TEST, not per insertion: with the grid faces protected (R-pcm10-1) an insertion beside one is tested
    /// and declined more often, 0.52 tests per insertion at 600 µm and 1.03 / 1.11 at 1,200 / 2,400 µm, while a test reads
    /// 21.9 / 25.2 / 23.1 subsegments.</para>
    /// </summary>
    [Fact]
    public void G4_TheTriangulatorsWork_GrowsLinearlyInItsInsertions()
    {
        var rows = new List<(double L, long Ins, double TriPerIns, double ConPerTest)>();
        foreach (double len in new[] { 600.0, 1200, 2400 })
        {
            var rep = Mesh(PcmBandMeshes.Problem([Taper(len)], GaAs, 20e9), Band());
            Assert.Null(PlanarBandMesh.Validate(rep.Mesh));
            var lvl = Assert.Single(rep.BandLevels);
            rows.Add((len, lvl.RefinementInsertions, (double)lvl.TrianglesExamined / lvl.RefinementInsertions,
                      (double)lvl.ConstraintsExamined / lvl.EncroachmentTests));
            output.WriteLine($"L {len} µm: N {rep.UnknownCount}, triangles {lvl.Triangles}, insertions {lvl.RefinementInsertions}, " +
                             $"triangles examined {lvl.TrianglesExamined} ({rows[^1].TriPerIns:F1}/insertion), " +
                             $"subsegments read {lvl.ConstraintsExamined} by {lvl.EncroachmentTests} tests ({rows[^1].ConPerTest:F1}/test)");
        }
        Assert.True(rows[2].Ins >= 3 * rows[0].Ins, "the fixture did not grow");
        Assert.True(rows[2].TriPerIns <= 1.25 * rows[0].TriPerIns, "triangles examined per insertion grew with the length");
        Assert.True(rows[2].ConPerTest <= 1.25 * rows[0].ConPerTest, "subsegments read per test grew with the length");
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // R-pcm5b-7 — a smooth tapered flank carries the edge mesh's rows along its whole length
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// An exponential taper 72 → 24 µm over 2.4 mm, each flank drawn as 48 short chords, edge mesh on: the flank is ONE
    /// conductor edge to the edge-attractor rule, so it earns the fan; its chords are chained, so one row set runs along
    /// the whole flank as rotated rectangles with fanned joint columns, and the rectangles' first row is the fan's edge
    /// row — a small fraction of the width, as along a Manhattan edge — rather than triangles at the bulk size.
    /// </summary>
    [Fact]
    public void ChainedFlank_CarriesTheEdgeRowsAlongTheTaper()
    {
        const int Chords = 48;
        double L = 2400, w0 = 72, w1 = 24, k = Math.Log(w0 / w1) / L;
        var top = new List<Pt>(); var bottom = new List<Pt>();
        for (int i = 0; i <= Chords; i++)
        {
            double x = L * i / Chords, h = 0.5 * w0 * Math.Exp(-k * x);
            top.Add(new Pt(x, Math.Round(h, 3))); bottom.Add(new Pt(x, -Math.Round(h, 3)));
        }
        bottom.Reverse();
        var problem = PcmBandMeshes.Problem([PcmBandMeshes.Ccw([.. top, .. bottom])], GaAs, 20e9);
        var rep = Mesh(problem, Band());
        Assert.Null(PlanarBandMesh.Validate(rep.Mesh));
        var rects = rep.Mesh.Cells.Where(c => c.Shape is { Kind: PlanarElementKind.RotatedRectangle }).Select(c => c.Shape!).ToList();
        output.WriteLine($"N {rep.UnknownCount}, rectangles {rects.Count} in {rects.Select(r => r.Run).Distinct().Count()} stacks, " +
                         $"rows {rects.Max(r => r.Row) + 1}, triangles {rep.BandLevels.Sum(l => l.Triangles)}");
        Assert.True(rects.Count > 0, "no rows along the flank");
        Assert.True(rects.Max(r => r.Row) >= 1, "one row only: the fan is missing");
        // the rows cover most of each flank: the stacks' along extent, summed, against the two flanks' length
        double covered = rects.Where(r => r.Row == 0).Sum(r => Math.Sqrt(Math.Pow(r.Ring[1].X - r.Ring[0].X, 2) + Math.Pow(r.Ring[1].Y - r.Ring[0].Y, 2)));
        Assert.True(covered >= 0.6 * 2 * L * 1e-6, $"rows cover {covered * 1e6:F0} µm of {2 * L:F0} µm of flank");
        // and the first row is an edge row: thinner than a tenth of the narrowest width
        double firstRow = rects.Where(r => r.Row == 0).Min(r => Math.Sqrt(Math.Pow(r.Ring[3].X - r.Ring[0].X, 2) + Math.Pow(r.Ring[3].Y - r.Ring[0].Y, 2)));
        Assert.True(firstRow < 0.1 * w1 * 1e-6, $"first row {firstRow * 1e6:F2} µm");
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // G6 — accuracy is not given away: PCM-3's rotation rows through the production mesher and fill
    // ══════════════════════════════════════════════════════════════════════════════════════════

    private const double F = 10e9;
    private static double Omega => 2 * Math.PI * F;
    private static readonly Lazy<(double Beta, double R, int N)> Line0 = new(() => LineGamma(0));

    /// <summary>
    /// The 72 µm GaAs line turned through 15°, 30° and 45° and meshed by <see cref="SurfaceMesher"/> with the band, against
    /// the same line at 0° meshed by the grid, each filled and factored by the production code at 10 GHz: β and R′ fitted
    /// from the cut currents along the oblique section hold to 0.1 % of the 0° line, as PCM-3's prototype did.
    /// </summary>
    [Theory]
    [InlineData(15.0)]
    [InlineData(30.0)]
    [InlineData(45.0)]
    public void G6_TheRotationRows_HoldThroughTheProductionMesher(double deg)
    {
        var (b0, r0, n0) = Line0.Value;
        var (b, r, n) = LineGamma(deg);
        double dB = Math.Abs(b - b0) / b0, dR = Math.Abs(r - r0) / r0;
        output.WriteLine($"0°: N {n0}, β/k₀ {b0:F5}, R′ {r0:F5} Ω/mm;  {deg}° band: N {n}, β/k₀ {b:F5}, R′ {r:F5} Ω/mm;  " +
                         $"|Δβ|/β {dB:P3}, |ΔR′|/R′ {dR:P3}");
        Assert.True(dB <= 1e-3, $"|Δβ|/β = {dB:P3}");
        Assert.True(dR <= 1e-3, $"|ΔR′|/R′ = {dR:P3}");
    }

    private static (double BetaOverK0, double RPrimeOhmPerMm, int N) LineGamma(double deg)
    {
        const double w = 72, feed = 400, len = 2160;
        var ring = PcmBandMeshes.ZLine(w, deg, feed, len);
        var problem = PcmBandMeshes.Problem([ring], GaAs, 30e9);
        var mesh = Mesh(problem, Band()).Mesh;
        Assert.Null(PlanarBandMesh.Validate(mesh));
        var st = PlanarFillSettings.Default with { ConductorLoss = PlanarConductorLoss.For(problem) };
        var pair = PlanarKernelPair.Fit(GaAs, F);
        var system = PlanarBandMesh.HasBand(mesh)
            ? PlanarSystem.Build(PlanarBandFill.BuildCores(mesh, st), pair.VectorPotential, pair.Scalar, Omega)
            : PlanarSystem.Build(PlanarFill.BuildCores(mesh, st), pair.VectorPotential, pair.Scalar, Omega);

        // the gap: the vertical gridline in the left feed nearest 200 µm, every x-rooftop across the line there
        double half = 0.5 * w * 1e-6;
        var xs = new List<(int B, double X)>();
        for (int bi = 0; bi < mesh.Bases.Count; bi++)
        {
            var bb = mesh.Bases[bi];
            if (bb.Direction != PlanarBasisDirection.X) continue;
            var c = mesh.Cells[bb.CellA];
            if (c.YMin >= -half - 1e-12 && c.YMax <= half + 1e-12 && c.XMax < feed * 1e-6) xs.Add((bi, c.XMax));
        }
        double gapX = xs.Select(t => t.X).OrderBy(x => Math.Abs(x - 200e-6)).First();
        var rhs = new Vec<Complex>(mesh.Bases.Count);
        foreach (var (bi, x) in xs) if (x == gapX) rhs[bi] = 1.0;
        system.Factor();
        var I = system.Solve(rhs);

        // the cuts across the oblique section, more than 2W from either bend: on the grid every x face, on the band every
        // along-cut of the stack (the bases between rectangles one along-step apart)
        double th = deg * Math.PI / 180;
        var start = new EmPoint(feed * 1e-6, 0);
        var dir = new EmPoint(Math.Cos(th), Math.Sin(th));
        double margin = 2 * w * 1e-6, sectionLen = len * 1e-6;
        var byCut = new SortedDictionary<long, (double S, List<int> Bases)>();
        for (int bi = 0; bi < mesh.Bases.Count; bi++)
        {
            var bb = mesh.Bases[bi];
            double s;
            if (deg == 0)
            {
                if (bb.Direction != PlanarBasisDirection.X) continue;
                s = mesh.Cells[bb.CellA].XMax - start.X;
            }
            else
            {
                if (!bb.IsEdge) continue;
                var sa = mesh.Cells[bb.CellA].Shape; var sb = mesh.Cells[bb.CellB].Shape;
                if (sa is not { Kind: PlanarElementKind.RotatedRectangle } || sb is not { Kind: PlanarElementKind.RotatedRectangle }
                    || sa.Run != sb.Run || Math.Abs(sa.Along - sb.Along) != 1) continue;
                var e0 = bb.EdgeStart!.Value; var e1 = bb.EdgeEnd!.Value;
                s = (0.5 * (e0.X + e1.X) - start.X) * dir.X + (0.5 * (e0.Y + e1.Y) - start.Y) * dir.Y;
            }
            if (!(s > margin && s < sectionLen - margin)) continue;
            long key = (long)Math.Round(s * 1e9);
            if (!byCut.TryGetValue(key, out var entry)) byCut[key] = entry = (s, []);
            entry.Bases.Add(bi);
        }
        var sArr = byCut.Values.Select(c => c.S).ToArray();
        var iArr = byCut.Values.Select(c => c.Bases.Aggregate(Complex.Zero, (acc, bi) => acc + I[bi])).ToArray();
        double k0 = Omega / 299792458.0;
        var (gamma, resid) = PcmStandingWave.Fit(sArr, iArr, 2.9 * k0);
        Assert.True(resid < 5e-3, $"{deg}°: fit residual {resid:E2}");

        // R′ = Re Z_s·∫|J|² dA / ∫|I|² ds between the first and last cut
        var nrm = new EmPoint(-dir.Y, dir.X);
        double s0 = sArr[0], s1 = sArr[^1];
        var onCell = new Dictionary<int, List<(PlanarBasisHalf H, Complex C)>>();
        for (int bi = 0; bi < mesh.Bases.Count; bi++)
        {
            var (ha, hb) = PlanarBasisFunctions.HalfSupports(mesh, mesh.Bases[bi]);
            foreach (var h in new[] { ha, hb })
            {
                var c = mesh.Cells[h.CellIndex];
                double ds = (c.CentroidX - start.X) * dir.X + (c.CentroidY - start.Y) * dir.Y;
                double dn = (c.CentroidX - start.X) * nrm.X + (c.CentroidY - start.Y) * nrm.Y;
                if (ds <= s0 || ds >= s1 || Math.Abs(dn) >= half) continue;
                (onCell.TryGetValue(h.CellIndex, out var l) ? l : onCell[h.CellIndex] = []).Add((h, I[bi]));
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
}
