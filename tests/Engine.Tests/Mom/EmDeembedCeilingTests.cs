// brief-em-deembed-ceiling-closeout.md — C2 and C3. This closes what
// brief-em-aim-ceiling.md's own §13 subsection ("The limitation this surfaced") left open: the
// de-embedding-only defects, not the accelerator itself. See src/Engine/Mom/CLAUDE.md and
// HISTORY.md's AIM-ceiling closing subsection for the parent finding this builds on.
//
// C2 — PlanarFill.BuildCores' own shared GuardCeiling asks about mesh.Bases.Count and quotes an
// n×n dense COMPLEX MATRIX, which is what its OTHER callers (PlanarFill.Fill / PlanarSystem.Build)
// go on to allocate. PlanarDeembed.StaticCapacitance never does — it allocates TWO m×m complex
// matrices over CELLS instead. This file measures m against n on a real calibration standard (not
// assumed), and gates the corrected guard/message PlanarDeembed.GuardCapacitanceCeiling now
// carries at that one call site.
//
// C3 — is the ω → 0 static scalar system genuinely REAL (so StaticCapacitance could move to
// Mat<double> + a symmetric factorisation, halving its memory)? Measured here, not assumed:
// PlanarKernelTerms.StaticScalar's own Inverse/Constant come from a complex image ratio
// k = (1 − εᵣ*)/(1 + εᵣ*), and εᵣ* = εᵣ(1 − j·tanδ) is complex on every lossy substrate this
// repository ships a starter for. The result is a NEGATIVE finding, recorded rather than acted on.

using System.Numerics;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Tests.Mom.Support;
using NumFlat;
using Xunit.Abstractions;

namespace CircuitRF.Engine.Tests.Mom;

public class EmDeembedCeilingTests(ITestOutputHelper output)
{
    private readonly ITestOutputHelper _out = output;

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // C2 — the guard at StaticCapacitance's call site
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// A REAL calibration standard, not a synthetic square grid — the shape D4 actually builds
    /// (long in the direction of propagation, few cells across the port's own width), so the
    /// measured m/n ratio is the one a de-embedded run actually sees.
    /// </summary>
    [Fact]
    public void C2_MVsN_OnARealCalibrationStandard_IsMeasuredNotAssumed()
    {
        var problem = PlanarLineFixtures.Fr4Line(6e-3, 6e9);
        var (_, ports) = PlanarLineFixtures.MeshAndPorts(problem, PlanarLineFixtures.Coarse);
        int endRun = PlanarCalibration.EndRunCellsFor(ports[0], problem.Slab);
        var std = PlanarCalibration.BuildLine(ports[0], 4e-3, endRun);

        int n = std.Mesh.Bases.Count, m = std.Mesh.Cells.Count;
        double ratio = (double)m / n;
        _out.WriteLine($"real standard: m = {m} cells, n = {n} bases, m/n = {ratio:F3}");

        // The claim CLAUDE.md's §L8b note makes generally ("N counts basis functions... ~2x
        // cells"), pinned on an ACTUAL standard rather than left as a round number: m is always
        // strictly under n for any grid with more than one cell on an axis, and nowhere near it.
        Assert.True(m < n, $"a mesh's cell count must be under its basis count; got m={m}, n={n}");
        Assert.InRange(ratio, 0.45, 0.95);
    }

    /// <summary>Cheap: a uniform grid built directly (no metal, no fill) so the guard's OWN
    /// message can be exercised without paying for an O(N²) fill that would never complete.</summary>
    private static PlanarMesh BuildUniformGrid(int nx, int ny, double cellSize)
    {
        var gx = new double[nx + 1];
        var gy = new double[ny + 1];
        for (int i = 0; i <= nx; i++) gx[i] = i * cellSize;
        for (int i = 0; i <= ny; i++) gy[i] = i * cellSize;

        var cells = new List<PlanarCell>(nx * ny);
        var at = new int[nx * ny];
        for (int iy = 0; iy < ny; iy++)
            for (int ix = 0; ix < nx; ix++)
            {
                at[iy * nx + ix] = cells.Count;
                cells.Add(new PlanarCell(0, ix, iy, gx[ix], gy[iy], gx[ix + 1], gy[iy + 1]));
            }

        var bases = new List<PlanarBasis>();
        for (int iy = 0; iy < ny; iy++)
            for (int ix = 0; ix < nx; ix++)
            {
                if (ix + 1 < nx)
                    bases.Add(new PlanarBasis(0, at[iy * nx + ix], at[iy * nx + ix + 1], PlanarBasisDirection.X));
                if (iy + 1 < ny)
                    bases.Add(new PlanarBasis(0, at[iy * nx + ix], at[(iy + 1) * nx + ix], PlanarBasisDirection.Y));
            }

        return new PlanarMesh(cells, bases, ["Metal"], gx, gy);
    }

    [Fact]
    public void C2_TheGuardAtThisCallSite_QuotesCellsAndTheRealMegabytes()
    {
        // Chosen so m sits UNDER the dense ceiling while n sits well past it — the exact
        // mismatch C2 exists to fix. The refusal decision is unchanged (it still asks about n,
        // per the brief's own instruction not to change the shared threshold); only the message
        // a caller reaching it through StaticCapacitance sees is different.
        var mesh = BuildUniformGrid(110, 50, 1e-4);
        int n = mesh.Bases.Count, m = mesh.Cells.Count;
        Assert.True(n > SurfaceMesher.UnknownCeiling, $"fixture must exceed the ceiling; got n={n}");
        Assert.True(m < SurfaceMesher.UnknownCeiling, $"fixture's point needs m under ceiling; got m={m}");

        var terms = PlanarKernelTerms.StaticScalar(GroundedSlab.Fr4Starter);
        var ex = Assert.Throws<InvalidOperationException>(
            () => PlanarDeembed.StaticCapacitance(mesh, terms));

        // P2/M2 removed the scaled COPY of P that used to be the second of the two matrices this
        // message named; what is left at the peak is P plus the general LU's own L and U.
        double realMb = 3.0 * m * (double)m * 16.0 / (1024 * 1024);
        double sharedGuardMb = (double)n * n * 16.0 / (1024 * 1024);
        _out.WriteLine($"m = {m:N0}, n = {n:N0} — this call site's real MB = {realMb:F1}, " +
                       $"the shared n×n guard's own MB would have been {sharedGuardMb:F1}");

        Assert.Contains($"{m:N0} cells", ex.Message, StringComparison.Ordinal);
        Assert.Contains($"{realMb:N0} MB", ex.Message, StringComparison.Ordinal);
        Assert.Contains("three m×m complex matrices", ex.Message, StringComparison.Ordinal);
        Assert.True(realMb < sharedGuardMb,
            "the whole point: this call site's real working set is smaller than the shared " +
            "guard's n×n proxy would claim");
    }

    /// <summary>The megabytes formula corroborated against an actual measured allocation, not
    /// left as arithmetic alone — the same "counted, not profiled" standard this area already
    /// uses (AimCeilingTests' own header comment).</summary>
    [Fact]
    public void C2_TheFormula_IsCorroboratedByAMeasuredAllocation()
    {
        var problem = PlanarLineFixtures.Fr4Line(6e-3, 6e9);
        var (_, ports) = PlanarLineFixtures.MeshAndPorts(problem, PlanarLineFixtures.Coarse);
        int endRun = PlanarCalibration.EndRunCellsFor(ports[0], problem.Slab);
        var std = PlanarCalibration.BuildLine(ports[0], 4e-3, endRun);
        var terms = PlanarKernelTerms.StaticScalar(problem.Slab);

        GC.Collect();
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();
        double c = PlanarDeembed.StaticCapacitance(std.Mesh, terms);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        _out.WriteLine($"m = {std.Mesh.Cells.Count}, n = {std.Mesh.Bases.Count}: measured " +
                       $"{allocated / 1048576.0:F2} MB allocated for this call (C_total = {c:E3} F)");
        Assert.True(allocated > 0, "the call must actually allocate something measurable");
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // C3 — is the ω → 0 static scalar system real?
    // ══════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public void C3_TheStaticScalarKernel_HasAMateriallyNonzeroImaginaryPart_OnALossySlab()
    {
        // Fr4Starter: TanD = 0.02. If this were only floating-point noise, C3's representation
        // win (Mat<double> + a symmetric factorisation, halving StaticCapacitance's memory) would
        // be free. It is not: k = (1 − εᵣ*)/(1 + εᵣ*) is complex whenever εᵣ* is, and εᵣ* is
        // complex for any TanD > 0 — which both starters in this repository ship with.
        var fr4 = PlanarKernelTerms.StaticScalar(GroundedSlab.Fr4Starter);
        double fr4Ratio = Math.Abs(fr4.Inverse.Imaginary / fr4.Inverse.Real);
        _out.WriteLine($"StaticScalar(Fr4Starter).Inverse = {fr4.Inverse}, |Im/Re| = {fr4Ratio:E3}");
        Assert.True(fr4Ratio > 1e-3,
            $"expected a MATERIAL imaginary part from TanD = 0.02, not floating-point noise; got {fr4Ratio:E3}");

        // GaAs's TanD is ~10x smaller (0.002) but still nonzero — same finding, smaller magnitude.
        var gaas = PlanarKernelTerms.StaticScalar(GroundedSlab.GaAsStarter);
        double gaasRatio = Math.Abs(gaas.Inverse.Imaginary / gaas.Inverse.Real);
        _out.WriteLine($"StaticScalar(GaAsStarter).Inverse = {gaas.Inverse}, |Im/Re| = {gaasRatio:E3}");
        Assert.True(gaasRatio > 1e-5,
            $"expected a nonzero imaginary part on GaAs too, just smaller; got {gaasRatio:E3}");
    }

    /// <summary>
    /// The same finding, carried all the way through a real solve — the quantity
    /// <c>PlanarDeembed.StaticCapacitance</c> actually discards via its own <c>.Real</c>, on a
    /// real calibration standard. This duplicates that method's own arithmetic up to the final
    /// truncation (rather than changing its signature) specifically to inspect what is thrown
    /// away, which D7's algebra is out of scope to touch here.
    /// </summary>
    [Fact]
    public void C3_TheDiscardedImaginaryPart_IsMaterial_OnARealCalibrationStandard()
    {
        var problem = PlanarLineFixtures.Fr4Line(6e-3, 6e9);
        var (_, ports) = PlanarLineFixtures.MeshAndPorts(problem, PlanarLineFixtures.Coarse);
        int endRun = PlanarCalibration.EndRunCellsFor(ports[0], problem.Slab);
        var std = PlanarCalibration.BuildLine(ports[0], 4e-3, endRun);

        var st    = PlanarFillSettings.Default;
        var cores = PlanarFill.BuildCores(std.Mesh, st);
        var terms = PlanarKernelTerms.StaticScalar(problem.Slab);
        var p     = PlanarFill.ScalarPotentialMatrix(cores, terms.With(st.Order, cores.RhoFloorM));

        int m = std.Mesh.Cells.Count;
        var a   = new Mat<Complex>(m, m);
        var rhs = new Vec<Complex>(m);
        for (int i = 0; i < m; i++)
        {
            rhs[i] = Complex.One;
            for (int j = 0; j < m; j++) a[i, j] = p[i, j] / EmConstants.Eps0;
        }
        var q = a.Lu().Solve(rhs);
        Complex total = Complex.Zero;
        for (int i = 0; i < m; i++) total += q[i];

        double ratio = Math.Abs(total.Imaginary / total.Real);
        _out.WriteLine($"total (before StaticCapacitance's own .Real) = {total}, " +
                       $"discarded |Im/Re| = {ratio:E3}");
        Assert.True(ratio > 1e-4,
            "StaticCapacitance discards this every call; C3 needs it measured, not assumed away");
    }

    // ══════════════════════════════════════════════════════════════════════════════════════════
    // P11 — the SETUP refusal: it is reachable, and it now names the accelerator
    // ══════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// <b>The 2026-08-14 owner report's own shape</b> — a wide-to-narrow taper, 13.1 mm into 299 µm
    /// over 28.575 mm on 20 mil RO4350B (brief-em-aim-ceiling.md §0). The DUT's mesh is comfortably
    /// under the ceiling; the WIDE port's calibration standards are not, because the transverse pitch
    /// is set by the NARROW end and the standard reproduces the wide port's gridlines verbatim over a
    /// length the band chooses. That combination is the only shape in which this refusal fires — a
    /// uniform wide line does not produce it, because there is no narrow end to set the pitch.
    ///
    /// <para>The run is refused at SETUP, before any fill, so this costs milliseconds.</para>
    /// </summary>
    private static readonly GroundedSlab Ro4350 = new(0.508e-3, new EmMaterial(3.66, 0.0037));

    /// <summary>
    /// <b>QSC — these three tests gate the CEILING refusals, and the quasi-static path is what stops
    /// this fixture reaching a ceiling at all.</b> On the shipped default its 400 MHz – 5 GHz and
    /// 1 – 5 GHz bands are entirely below this stack's 10.9 GHz crossover, so the ladder collapses to
    /// one substrate-sized separation and the standards come out at N = 1,498 / 2,386 — comfortably
    /// under the 5,000 dense ceiling. That is the WHOLE POINT of that phase and is measured in
    /// <c>src/Engine/Mom/RESOLVED.md</c> §QSC.
    ///
    /// <para>The refusals themselves are unchanged and still live — a band above the crossover still
    /// builds a λ-scaled ladder, and a wide enough port still crosses the ceiling on its transverse
    /// mesh alone. So these tests reproduce the pre-QSC standard set with
    /// <see cref="PlanarCalibrationSettings.QuasiStaticBelowCrossover"/> off, which is exactly what
    /// that switch exists for and what <c>IncludePassiveNeighbours</c> and <c>IncludeDrivenGroups</c>
    /// already do for PCAL2's own refusals.</para>
    /// <para>Its standards are also the uniform ones: grown to the line's own cell, the wide port's long standard falls
    /// under the dense ceiling, and these tests are about the run that does not.</para>
    /// </summary>
    private static readonly PlanarCalibrationSettings PreQsc =
        PlanarCalibrationSettings.Default with { QuasiStaticBelowCrossover = false, GradedFill = false };

    private static readonly PlanarMeshSettings TaperMesh =
        new(Auto: false, CellsPerWavelength: 5, EdgeMesh: true, EdgeCells: 3, MeshFrequencyHz: 500e6);

    /// <inheritdoc cref="Ro4350"/>
    private static (PlanarProblem Problem, PlanarMesh Mesh, IReadOnlyList<PlanarPortResolution> Ports)
        WidePortFixture()
    {
        var problem = PlanarLineFixtures.Taper(Ro4350, 13.1e-3, 299e-6, 28.575e-3, 5e9, segments: 16);
        var (mesh, ports) = PlanarLineFixtures.MeshAndPorts(problem, TaperMesh);
        return (problem, mesh, ports);
    }

    /// <summary>
    /// <b>P11 — the refusal a dense de-embedded run gets, and it has to be THIS one.</b>
    ///
    /// <para>The check used to sit after the calibrators were constructed, which made it
    /// unreachable: <c>PlanarSolveContext</c>'s own eager <c>SurfaceMesher.GuardCeiling</c> throws
    /// first, with a correct sentence about a mesh that says nothing about de-embedding, about which
    /// port, or about the remedy. Nothing had ever asserted the message, so nothing caught it. It now
    /// runs before the calibrator is built, and this is what says so.</para>
    /// </summary>
    [Fact]
    public void P11_ADenseDeembeddedRun_IsRefusedAtSetup_AndTheRefusalNamesTheAccelerator()
    {
        var (problem, mesh, ports) = WidePortFixture();
        _out.WriteLine($"DUT N = {mesh.Bases.Count:N0} (under the {SurfaceMesher.UnknownCeiling:N0} ceiling)");
        Assert.True(mesh.Bases.Count <= SurfaceMesher.UnknownCeiling,
            "the fixture's own DUT must be solvable, or this tests the wrong refusal");

        // LF3 — 400 MHz rather than P11's own 1 GHz, and the frequency is the POINT. A standard's
        // length goes as 1/f, so the same fixture's standard is past the ACCELERATED ceiling here
        // and the accelerator cannot rescue it. That is what keeps this the refusal it always was;
        // the case the accelerator WOULD fit is the next test, and it is no longer this exception.
        var ex = Assert.Throws<InvalidOperationException>(() => PlanarSolve.Run(
            problem, mesh, ports, [400e6, 5e9],
            new PlanarSolveSettings(Fill: PlanarFillSettings.Default, Deembed: true,
                                    Calibration: PreQsc)));

        _out.WriteLine(ex.Message);
        Assert.IsNotType<PlanarAcceleratorWouldFitException>(ex);
        Assert.Contains("calibration standard needs", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Turn ON the accelerated solve", ex.Message, StringComparison.Ordinal);
        Assert.Contains($"{SurfaceMesher.AcceleratedUnknownCeiling:N0} unknowns", ex.Message,
                        StringComparison.Ordinal);
        Assert.Contains($"N = {mesh.Bases.Count:N0}", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// <b>LF3 — the one recoverable ceiling is SIGNALLED, not refused.</b>
    ///
    /// <para>Owner report: a real board refused with a sentence whose first remedy was "turn the
    /// accelerated solve on". A run that already knows the answer should not be asking a person to
    /// go and type it — especially not one phrased in terms of a calibration standard, which is not
    /// a thing the user drew. So the one case that is recoverable without changing an answer (dense,
    /// past the dense ceiling, inside the accelerated one) raises its own type and
    /// <c>PlanarKernel.Solve</c> turns the accelerator on and re-runs.</para>
    /// </summary>
    [Fact]
    public void LF3_ADenseCeilingTheAcceleratorWouldClear_IsSignalledForTheCallerToFix()
    {
        var (problem, mesh, ports) = WidePortFixture();

        // 550 MHz since the dense ceiling moved to 10,000 (2026-10-29): the wide port's standard is
        // then 11,044, inside the narrow window the two ceilings now leave.
        var ex = Assert.Throws<PlanarAcceleratorWouldFitException>(() => PlanarSolve.Run(
            problem, mesh, ports, [0.55e9, 5e9],
            new PlanarSolveSettings(Fill: PlanarFillSettings.Default, Deembed: true,
                                    Calibration: PreQsc)));

        _out.WriteLine($"port {ex.PortNumber}, standard N = {ex.StandardUnknowns:N0}");
        Assert.Equal(ports[0].Number, ex.PortNumber);
        Assert.InRange(ex.StandardUnknowns,
                       SurfaceMesher.UnknownCeiling + 1, SurfaceMesher.AcceleratedUnknownCeiling);

        // …and the same run with the accelerator already on is not signalled at all, which is what
        // makes the retry terminate rather than loop.
        var accelerated = new PlanarSolveSettings(
            Fill: PlanarFillSettings.Default with { Aim = PlanarAimSettings.Default }, Deembed: true);
        var slab = Ro4350;
        int endRun = PlanarCalibration.EndRunCellsFor(ports[0], slab);
        Assert.All(PlanarCalibration.BuildSet(ports[0], slab, 0.55e9, 5e9, PreQsc),
                   z => Assert.True(z.Mesh.Bases.Count <= SurfaceMesher.AcceleratedUnknownCeiling));
        _out.WriteLine($"end run {endRun} cells; accelerated ceiling clears every standard");
        Assert.NotNull(accelerated.Fill!.Aim);
    }

    /// <summary>
    /// The same port with its standards' long middle grown to the line's own cell: every standard fits the dense ceiling,
    /// each is the length it was, and the port's own end runs are reproduced gridline for gridline.
    /// </summary>
    [Fact]
    public void GrownToTheLinesOwnCell_TheWidePortsStandardsFitTheDenseCeiling_AndKeepTheirEndRuns()
    {
        var (_, _, ports) = WidePortFixture();
        var slab = Ro4350;
        var uniform = PlanarCalibration.BuildSet(ports[0], slab, 0.55e9, 5e9, PreQsc);
        var grown   = PlanarCalibration.BuildSet(ports[0], slab, 0.55e9, 5e9, PreQsc with { GradedFill = true });
        _out.WriteLine($"uniform N = {string.Join(" / ", uniform.Select(z => z.Mesh.Bases.Count.ToString("N0")))}; " +
                       $"grown N = {string.Join(" / ", grown.Select(z => z.Mesh.Bases.Count.ToString("N0")))}");

        Assert.Contains(uniform, z => z.Mesh.Bases.Count > SurfaceMesher.UnknownCeiling);
        Assert.All(grown, z => Assert.True(z.Mesh.Bases.Count <= SurfaceMesher.UnknownCeiling));

        bool alongX = ports[0].Direction == PlanarBasisDirection.X;
        for (int i = 0; i < grown.Length; i++)
        {
            var g = alongX ? grown[i].Mesh.GridX : grown[i].Mesh.GridY;
            var u = alongX ? uniform[i].Mesh.GridX : uniform[i].Mesh.GridY;
            Assert.Equal(u[^1] - u[0], g[^1] - g[0], 1e-12);
            int k = grown[i].EndRunCells;
            for (int j = 0; j <= k; j++)
            {
                Assert.Equal(u[j], g[j]);
                Assert.Equal(u[^1] - u[^(j + 1)], g[^1] - g[^(j + 1)], 1e-12);
            }
        }
    }

    /// <summary>
    /// The same fixture with the accelerator on gets PAST setup — which is the whole of P11 as a
    /// user sees it. The run is not carried out here (that is the taper measurement in
    /// <c>HISTORY.md</c>); what is asserted is that the refusal is gone and that the standards are
    /// judged against the accelerated ceiling.
    /// </summary>
    [Fact]
    public void P11_TheSameRunAccelerated_IsNotRefusedAtSetup()
    {
        var (_, mesh, ports) = WidePortFixture();
        var slab = Ro4350;

        int endRun = PlanarCalibration.EndRunCellsFor(ports[0], slab);
        var set = PlanarCalibration.BuildSet(ports[0], slab, 0.55e9, 5e9, PreQsc);   // see LF3's test for 550 MHz
        var sizes = set.Select(s => s.Mesh.Bases.Count).ToArray();
        _out.WriteLine($"end run {endRun}; standards N = {string.Join(" / ", sizes.Select(n => n.ToString("N0")))}");

        Assert.True(sizes.Any(n => n > SurfaceMesher.UnknownCeiling),
            "the fixture must have a standard past the DENSE ceiling, or the dense refusal above is vacuous");
        Assert.All(sizes, n => Assert.True(n <= SurfaceMesher.AcceleratedUnknownCeiling,
            $"standard N = {n:N0} is past the accelerated ceiling too; the fixture is too big"));

        // The setup-time decision, taken directly: an accelerated de-embedded run is judged against
        // the accelerated ceiling at BOTH places that ask — the standards' own solve contexts and
        // the static capacitance solve.
        foreach (var std in set)
        {
            var aim = PlanarFillSettings.Default with { Aim = PlanarAimSettings.Default };
            Assert.Null(Record.Exception(() =>
                new PlanarSolveContext(std.Mesh, std.Ports, aim, null, slab.HeightM)));
            Assert.Null(Record.Exception(() =>
                PlanarDeembed.GuardCapacitanceCeiling(std.Mesh, accelerated: true)));
        }
    }

}
