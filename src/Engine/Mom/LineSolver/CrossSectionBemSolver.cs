using System.Numerics;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Devices.Planar;
using NumFlat;
using RfCore;
using RfCore.Data;

namespace CircuitRF.Engine.Mom.LineSolver;

/// <summary>A closed, simple 2D polygon conductor (trapezoidal or general) with per-face roughness.</summary>
public sealed record CrossSectionConductor(
    string Name,
    IReadOnlyList<EmPoint> Outline,
    double SigmaSm,
    FaceRoughness? Roughness = null)
{
    public FaceRoughness EffectiveRoughness => Roughness ?? FaceRoughness.Smooth;
}

/// <summary>An infinite horizontal PEC/lossy reference plane at <c>y = Y</c>.</summary>
public sealed record CrossSectionPlane(
    double Y,
    double SigmaSm,
    double ThicknessM = 35e-6,
    RoughnessSpec? Roughness = null)
{
    public RoughnessSpec EffectiveRoughness => Roughness ?? RoughnessSpec.Smooth;
}

/// <summary>A laterally infinite horizontal dielectric slab with optional causal dispersion.</summary>
public sealed record DielectricSlab(double YBottom, double YTop, DispersiveDielectric Material);

/// <summary>
/// A finite 2D polygonal dielectric body (such as conformal solder mask <c>C1/C2/C3</c> wrapping
/// etched traces). Higher <see cref="Priority"/> overrides lower priority and background slabs.
/// </summary>
public sealed record DielectricPolygon(
    string Name,
    IReadOnlyList<EmPoint> Outline,
    DispersiveDielectric Material,
    int Priority = 1);

/// <summary>
/// Neutral SI cross-section specification consumed by <see cref="CrossSectionBemSolver"/>.
/// Supports microstrip, coated/conformal microstrip, embedded microstrip, centred/offset/dual
/// stripline, edge-coupled and broadside-coupled pairs, and grounded coplanar waveguide (CPWG).
/// </summary>
public sealed record CrossSectionProblem(
    IReadOnlyList<CrossSectionConductor> SignalConductors,
    IReadOnlyList<CrossSectionConductor> GroundConductors,
    IReadOnlyList<DielectricSlab>        Slabs,
    IReadOnlyList<DielectricPolygon>     DielectricPolygons,
    CrossSectionPlane?                   BottomGround,
    CrossSectionPlane?                   TopGround,
    double                               LengthMeters,
    double                               ReferenceZ0 = 50.0,
    bool                                 UseInternalImpedance2D = true);

/// <summary>Per-frequency modal and RLGC readout returned by <see cref="CrossSectionBemSolver"/>.</summary>
public sealed record LineFieldPoint(
    double  FreqHz,
    Complex Zc,
    double  ZMag,
    double  ZOdd,
    double  ZEven,
    double  ZDiff,
    double  ZComm,
    double  Eeff,
    double  EeffOdd,
    double  EeffEven,
    double  RPerM,
    double  LPerM,
    double  GPerM,
    double  CPerM,
    double  AlphaConductorDbPerM,
    double  AlphaDielectricDbPerM,
    double  AlphaTotalDbPerM,
    double  SkinDepthM,
    double  DelaySPerM,
    Complex S11,
    Complex S21,
    Complex Sdd11,
    Complex Sdd21,
    Complex Scc21);

/// <summary>Complete output of a cross-section field-solver run.</summary>
public sealed record LineFieldSweepResult(
    IReadOnlyList<LineFieldPoint> Points,
    SNP                           SingleEndedSnp,
    SNP?                          MixedModeSnp,
    DataSet                       DataSet,
    IReadOnlyList<EmSegment>      PreviewSegments,
    double                        StaticZ0,
    double                        StaticZDiff,
    double                        StaticZOdd,
    double                        StaticZEven,
    double                        StaticEeff,
    double                        AsymmetryResidual,
    int                           BemSegmentCount,
    int                           BemMatrixFills,
    IReadOnlyList<string>         Notes);

/// <summary>
/// High-accuracy 2D BEM cross-section field solver extending circuitRF's Kernel A formulation with:
/// <list type="bullet">
///   <item>Exact parallel-plate Green's function (<see cref="ParallelPlateGreen2D"/>) for top + bottom ground planes.</item>
///   <item>Explicit <c>V = 0</c> grounded reference conductors for coplanar ground pours (CPWG).</item>
///   <item>Conformal polygonal dielectric boundaries (<see cref="DielectricPolygon"/>) for solder mask.</item>
///   <item>Per-face Wheeler <c>∂[L]/∂n</c> (matte bottom, shiny top, sidewalls, planes, coplanar grounds).</item>
///   <item>Causal roughness models (<see cref="RoughnessSpec"/>) and causal dielectric dispersion (<see cref="DispersiveDielectric"/>).</item>
///   <item>2D filamentary PEEC internal impedance (<see cref="InternalImpedance2D"/>) down to 1 kHz.</item>
/// </list>
/// </summary>
public static class CrossSectionBemSolver
{
    private enum FaceRole { Bottom, Top, Sidewall }

    private sealed record FaceLossEntry(
        string Name,
        Mat<double> DLdn,
        double SigmaSm,
        double ThicknessM,
        RoughnessSpec Roughness,
        bool OneSidedPlane);

    private sealed record CrossSectionMesh(
        IReadOnlyList<EmSegment> Segments,
        int SignalCount,
        int TotalConductorCount,
        IReadOnlyList<IReadOnlyList<EmPoint>> SignalOutlines,
        IReadOnlyList<IReadOnlyList<EmPoint>> GroundOutlines,
        ConductorMeshTemplate Template,
        double MinCellLength,
        double TruncationHalfExtent);

    /// <summary>Default mesh settings tuned for interactive &lt; 0.3% PCB impedance accuracy.</summary>
    public static EmMeshSettings DefaultMeshSettings { get; } = new()
    {
        EdgeFractionOfWidth = 0.04,
        EdgeGrowthRatio     = 1.45,
        EdgeCells           = 4,
        MinCellsAcrossWidth = 6,
        TruncationHeights   = 14.0,
        TruncationTailCells = 10,
    };

    public static LineFieldSweepResult Solve(
        CrossSectionProblem problem,
        double[] freqsHz,
        EmMeshSettings? meshSettings = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(freqsHz);
        if (problem.SignalConductors.Count == 0 || freqsHz.Length == 0)
            throw new ArgumentException("empty");

        var settings = meshSettings ?? DefaultMeshSettings;
        var notes = new List<string>();
        int fills = 0;

        bool hasParallelPlanes = problem.BottomGround is not null && problem.TopGround is not null;
        double yBot = problem.BottomGround?.Y ?? 0.0;
        double yTop = problem.TopGround?.Y ?? 0.0;

        // ── 1. Build 2D boundary mesh (geometry is frequency-independent) ─────────────────────
        double fRef = freqsHz[freqsHz.Length / 2] > 0 ? freqsHz[freqsHz.Length / 2] : 1e9;
        var baseMesh = BuildMesh(problem, settings, fRef, notes);

        // ── 2. Air-filled [C₀] and external inductance [L_ext] = µ₀ε₀[C₀]⁻¹ ──────────────────
        var airMesh = AirFilledMesh(baseMesh);
        var c0Cx = SolveCapacitance(airMesh, problem.BottomGround, problem.TopGround, hasParallelPlanes); fills++;
        var c0 = RealPart(c0Cx);
        var lExt = Scale(MulticonductorLine.Invert(c0), EmConstants.Mu0 * EmConstants.Eps0);

        // ── 3. Frequency-dependent [C(f)] via BEM (1 solve if constant, log-knot spline if dispersive) ──
        bool anyDispersive = problem.Slabs.Any(s => s.Material.IsFrequencyDependent)
                          || problem.DielectricPolygons.Any(p => p.Material.IsFrequencyDependent);

        double[] knotFreqs;
        Mat<Complex>[] knotC;
        if (!anyDispersive)
        {
            knotFreqs = [fRef];
            knotC = [SolveCapacitance(baseMesh, problem.BottomGround, problem.TopGround, hasParallelPlanes)];
            fills++;
        }
        else
        {
            double fMin = freqsHz.Where(f => f > 0).DefaultIfEmpty(1e3).Min();
            double fMax = freqsHz.Where(f => f > 0).DefaultIfEmpty(1e9).Max();
            int nKnots = fMax / Math.Max(fMin, 1.0) > 10.0 ? 9 : 5;
            knotFreqs = LogSpace(fMin, fMax, nKnots);
            knotC = new Mat<Complex>[nKnots];
            for (int k = 0; k < nKnots; k++)
            {
                ct.ThrowIfCancellationRequested();
                var km = ReMaterializeMesh(baseMesh, problem, knotFreqs[k]);
                knotC[k] = SolveCapacitance(km, problem.BottomGround, problem.TopGround, hasParallelPlanes);
                fills++;
            }
        }

        var cStatic = InterpolateC(knotFreqs, knotC, fRef);
        double asymmetry = ModalDecomposition.AsymmetryResidual(cStatic);

        // ── 4. Per-face Wheeler ∂[L]/∂n (once, frequency-independent) ─────────────────────────
        var lossFaces = ExtractPerFaceWheeler(
            problem, baseMesh, lExt, hasParallelPlanes, ref fills, ct);

        // ── 5. DC resistance + optional 2D filamentary PEEC for low-frequency internal impedance ──
        int nSig = problem.SignalConductors.Count;
        var rdc = new Mat<double>(nSig, nSig);
        double minThickness = double.MaxValue;
        double maxWheelerHz = 0.0;

        for (int i = 0; i < nSig; i++)
        {
            double sigma = problem.SignalConductors[i].SigmaSm;
            var poly = baseMesh.SignalOutlines[i];
            var (x0, y0, x1, y1) = Polygon2D.Bounds(poly);
            double t = Math.Max(Math.Min(x1 - x0, y1 - y0), 1e-12);
            minThickness = Math.Min(minThickness, t);
            maxWheelerHz = Math.Max(maxWheelerHz, BoundaryMesher.WheelerCrossoverHz(t, sigma));

            if (sigma > 0 && !double.IsPositiveInfinity(sigma))
            {
                double area = Polygon2D.Area(poly);
                if (area > 0) rdc[i, i] = 1.0 / (sigma * area);
            }
        }

        InternalImpedance2D? peec = problem.UseInternalImpedance2D
            ? InternalImpedance2D.Build(
                problem.SignalConductors, problem.GroundConductors,
                problem.BottomGround, problem.TopGround)
            : null;

        // ── 6. Static modal summary (at reference frequency, lossless) ────────────────────────
        var (staticZ0, staticZDiff, staticZOdd, staticZEven, staticEeff) =
            ComputeStaticSummary(cStatic, c0, lExt, nSig);

        // ── 7. Evaluate full frequency sweep: RLGC, modal Z, α_c, α_d, 2N-port S & mixed-mode ──
        int nf = freqsHz.Length;
        int np = 2 * nSig;
        var z0PerPort = Enumerable.Repeat(new Complex(problem.ReferenceZ0, 0.0), np).ToArray();

        var points = new List<LineFieldPoint>(nf);
        var sMats = new Mat<Complex>[nf];
        var mmMats = nSig == 2 ? new Mat<Complex>[nf] : null;

        var zcArr = new Complex[nf];
        var gammaArr = new Complex[nf];
        var eeffArr = new double[nf];
        var attenArr = new double[nf];
        var attenCArr = new double[nf];
        var attenDArr = new double[nf];
        var rArr = new double[nf];
        var lArr = new double[nf];
        var gArr = new double[nf];
        var cArr = new double[nf];

        double primarySigma = problem.SignalConductors[0].SigmaSm;

        for (int i = 0; i < nf; i++)
        {
            ct.ThrowIfCancellationRequested();
            double f = freqsHz[i];
            double omega = 2.0 * Math.PI * f;

            var cMat = InterpolateC(knotFreqs, knotC, f);
            var cReal = RealPart(cMat);
            var gMat = new Mat<double>(nSig, nSig);
            for (int r = 0; r < nSig; r++)
            for (int c = 0; c < nSig; c++)
                gMat[r, c] = -omega * cMat[r, c].Imaginary;

            // High-frequency per-face complex Wheeler impedance (R_w + jω L_int_w).
            var (rWheeler, lIntWheeler) = EvaluateWheelerImpedance(lossFaces, nSig, omega);

            // Blend low-frequency 2D filamentary PEEC seamlessly into high-frequency per-face Wheeler.
            Mat<double> rMat;
            Mat<double> lTotal;
            double deltaM = primarySigma > 0 && !double.IsPositiveInfinity(primarySigma) && omega > 0
                ? PlanarSurfaceImpedance.SkinDepthM(primarySigma, omega)
                : 0.0;

            if (peec is not null && omega > 0 && deltaM > 0)
            {
                // Smooth C² Hermite transition in ln(t / δ) across t/δ ∈ [1.2, 6.0].
                // Below t/δ ≈ 1.2 (δ ≈ t): pure 2D PEEC (exact DC + proximity + internal inductance).
                // Above t/δ ≈ 6.0 (δ ≪ t): pure per-face Wheeler with roughness (captures surface roughness accurately).
                double ratio = minThickness / deltaM;
                double wHf = SmoothStep(Math.Log(1.2), Math.Log(6.0), Math.Log(Math.Max(ratio, 1e-6)));

                if (wHf >= 0.9999)
                {
                    rMat = AddDiagonalFloor(rWheeler, rdc);
                    lTotal = Add(lExt, lIntWheeler);
                }
                else
                {
                    var (rPeec, lIntPeec) = peec.Evaluate(omega);
                    // Preserve rough-surface multiplier on the skin component even in the transition band.
                    var rHf = AddDiagonalFloor(rWheeler, rdc);
                    rMat = Blend(rPeec, rHf, wHf);
                    var lIntBlend = Blend(lIntPeec, lIntWheeler, wHf);
                    lTotal = Add(lExt, lIntBlend);
                }
            }
            else
            {
                rMat = AddDiagonalFloor(rWheeler, rdc);
                lTotal = Add(lExt, lIntWheeler);
            }

            // Build 2N-port S-parameters and modal metrics.
            if (nSig == 1)
            {
                double rp = rMat[0, 0];
                double lp = lTotal[0, 0];
                double gp = gMat[0, 0];
                double cp = cReal[0, 0];

                var zSer = new Complex(rp, omega * lp);
                var ySh = new Complex(gp, omega * cp);
                var gamma = MulticonductorLine.PrincipalSqrt(zSer * ySh);
                var zc = ySh == Complex.Zero ? Complex.Zero : MulticonductorLine.PrincipalSqrt(zSer / ySh);

                // Separate conductor and dielectric attenuation cleanly (sum == total).
                var gammaCOnly = MulticonductorLine.PrincipalSqrt(zSer * new Complex(0.0, omega * cp));
                var gammaDOnly = MulticonductorLine.PrincipalSqrt(new Complex(0.0, omega * lp) * ySh);
                double ac = gammaCOnly.Real * RlgcToSparams.NeperToDb;
                double ad = gammaDOnly.Real * RlgcToSparams.NeperToDb;
                double atot = gamma.Real * RlgcToSparams.NeperToDb;

                double phaseVel = omega > 0 && gamma.Imaginary > 0 ? omega / gamma.Imaginary : EmConstants.C0;
                double eeff = Math.Pow(EmConstants.C0 / Math.Max(phaseVel, 1.0), 2.0);
                double delay = 1.0 / Math.Max(phaseVel, 1.0);

                var s2 = SingleLineS(zc, gamma, problem.LengthMeters, z0PerPort);
                sMats[i] = s2;

                zcArr[i] = zc;
                gammaArr[i] = gamma;
                eeffArr[i] = eeff;
                attenArr[i] = atot;
                attenCArr[i] = ac;
                attenDArr[i] = ad;
                rArr[i] = rp;
                lArr[i] = lp;
                gArr[i] = gp;
                cArr[i] = cp;

                points.Add(new LineFieldPoint(
                    f, zc, zc.Magnitude, zc.Magnitude, zc.Magnitude, zc.Magnitude, zc.Magnitude,
                    eeff, eeff, eeff, rp, lp, gp, cp, ac, ad, atot, deltaM, delay,
                    s2[0, 0], s2[1, 0], s2[0, 0], s2[1, 0], Complex.Zero));
            }
            else
            {
                var (sMat, modeSummary) = MulticonductorPoint(
                    cMat, cReal, lTotal, rMat, gMat, omega, problem.LengthMeters, z0PerPort);
                sMats[i] = sMat;

                Complex sdd11 = Complex.Zero, sdd21 = Complex.Zero, scc21 = Complex.Zero;
                if (nSig == 2 && mmMats is not null)
                {
                    var mm = RFNetwork.SingleEndedToMixedMode(sMat, DifferentialPortPairing.NearFarPairs);
                    mmMats[i] = mm.Full;
                    sdd11 = mm.Sdd[0, 0];
                    sdd21 = mm.Sdd[1, 0];
                    scc21 = mm.Scc[1, 0];
                }

                zcArr[i] = modeSummary.ZDiffComplex;
                gammaArr[i] = modeSummary.GammaOdd;
                eeffArr[i] = modeSummary.EeffOdd;
                attenArr[i] = modeSummary.AlphaTotalDbPerM;
                attenCArr[i] = modeSummary.AlphaConductorDbPerM;
                attenDArr[i] = modeSummary.AlphaDielectricDbPerM;
                rArr[i] = modeSummary.RDiffPerM;
                lArr[i] = modeSummary.LDiffPerM;
                gArr[i] = modeSummary.GDiffPerM;
                cArr[i] = modeSummary.CDiffPerM;

                points.Add(new LineFieldPoint(
                    f,
                    modeSummary.ZDiffComplex,
                    modeSummary.ZDiff,
                    modeSummary.ZOdd,
                    modeSummary.ZEven,
                    modeSummary.ZDiff,
                    modeSummary.ZComm,
                    modeSummary.EeffOdd,
                    modeSummary.EeffOdd,
                    modeSummary.EeffEven,
                    modeSummary.RDiffPerM,
                    modeSummary.LDiffPerM,
                    modeSummary.GDiffPerM,
                    modeSummary.CDiffPerM,
                    modeSummary.AlphaConductorDbPerM,
                    modeSummary.AlphaDielectricDbPerM,
                    modeSummary.AlphaTotalDbPerM,
                    deltaM,
                    modeSummary.DelaySPerM,
                    sMat[0, 0],
                    sMat[1, 0],
                    sdd11,
                    sdd21,
                    scc21));
            }
        }

        // ── 8. Package into standard circuitRF SNP & DataSet ──────────────────────────────────
        var seSnp = new SNP((double[])freqsHz.Clone(), sMats, MatrixType.S, MatrixFormat.RI, new Complex(problem.ReferenceZ0, 0.0));
        SNP? mmSnp = mmMats is not null
            ? new SNP((double[])freqsHz.Clone(), mmMats, MatrixType.S, MatrixFormat.RI, new Complex(problem.ReferenceZ0, 0.0))
            : null;

        var ds = DataSetBuilder.FromSnp(seSnp);
        ds.Add("Z0", DataSetBuilder.BuildZ0Cube(z0PerPort));
        Axis[] Ax() => [new Axis("freq", (double[])freqsHz.Clone(), "Hz")];

        ds.AddToGroup("tline", "Zc",             new DataCube(Ax(), zcArr));
        ds.AddToGroup("tline", "Gamma",          new DataCube(Ax(), gammaArr));
        ds.AddToGroup("tline", "Eeff",           new DataCube(Ax(), eeffArr));
        ds.AddToGroup("tline", "AttenDbPerM",    new DataCube(Ax(), attenArr));
        ds.AddToGroup("tline", "AlphaCondDbPerM", new DataCube(Ax(), attenCArr));
        ds.AddToGroup("tline", "AlphaDielDbPerM", new DataCube(Ax(), attenDArr));
        ds.AddToGroup("tline", "Rpul",           new DataCube(Ax(), rArr));
        ds.AddToGroup("tline", "Lpul",           new DataCube(Ax(), lArr));
        ds.AddToGroup("tline", "Gpul",           new DataCube(Ax(), gArr));
        ds.AddToGroup("tline", "Cpul",           new DataCube(Ax(), cArr));

        notes.Add($"BEM segments: {baseMesh.Segments.Count}; matrix fills: {fills}; Green's function: {(hasParallelPlanes ? "exact parallel-plate" : problem.BottomGround is not null ? "exact ground image" : "free space")}.");
        if (peec is not null)
            notes.Add($"2D filamentary PEEC internal impedance active below Wheeler crossover ({maxWheelerHz / 1e6:0.##} MHz).");

        return new LineFieldSweepResult(
            points, seSnp, mmSnp, ds, baseMesh.Segments,
            staticZ0, staticZDiff, staticZOdd, staticZEven, staticEeff,
            asymmetry, baseMesh.Segments.Count, fills, notes);
    }

    // ── Meshing (conductors + V=0 grounds + horizontal slabs + conformal polygons) ────────────

    private static CrossSectionMesh BuildMesh(
        CrossSectionProblem problem, EmMeshSettings settings, double freqHz, List<string> notes)
    {
        var sigOutlines = problem.SignalConductors.Select(c => Polygon2D.AsCcw(c.Outline)).ToList();
        var gndOutlines = problem.GroundConductors.Select(c => Polygon2D.AsCcw(c.Outline)).ToList();
        var allOutlines = new List<IReadOnlyList<EmPoint>>(sigOutlines.Count + gndOutlines.Count);
        allOutlines.AddRange(sigOutlines);
        allOutlines.AddRange(gndOutlines);

        var (x0, y0, x1, y1) = BoundaryMesher.UnionBounds(allOutlines);
        double scale = Math.Max(Math.Max(x1 - x0, y1 - y0), 1e-12);
        double tol = 1e-9 * scale;

        double hRef = scale;
        if (problem.BottomGround is not null)
        {
            double dyBot = y0 - problem.BottomGround.Y;
            if (dyBot > tol) hRef = dyBot;
        }
        if (problem.TopGround is not null)
        {
            double dyTop = problem.TopGround.Y - y1;
            if (dyTop > tol) hRef = problem.BottomGround is not null ? Math.Min(hRef, dyTop) : dyTop;
        }

        // Collect all horizontal interface Y coordinates from background slabs.
        var interfaceYs = new List<double>();
        for (int i = 0; i + 1 < problem.Slabs.Count; i++)
        {
            double iy = problem.Slabs[i].YTop;
            if (double.IsInfinity(iy)) continue;
            if (problem.BottomGround is not null && Math.Abs(iy - problem.BottomGround.Y) <= tol) continue;
            if (problem.TopGround is not null && Math.Abs(iy - problem.TopGround.Y) <= tol) continue;
            interfaceYs.Add(iy);
        }

        // Collect all conformal dielectric polygon vertices as extra attractors.
        var polyOutlines = problem.DielectricPolygons
            .Select(p => (Poly: p, Outline: Polygon2D.AsCcw(p.Outline)))
            .ToList();

        // 1. Conductor perimeter segments (signals: 0..nSig-1, grounds: nSig..total-1).
        var template = BuildConductorTemplate(allOutlines, settings, interfaceYs, tol);
        var segments = new List<EmSegment>(256);

        var epsProbe = (EmPoint mid, EmPoint outward) =>
            EpsAtPoint(problem, polyOutlines, mid + outward * (10.0 * tol), freqHz);

        for (int c = 0; c < allOutlines.Count; c++)
        {
            var poly = allOutlines[c];
            var frs = template.EdgeFractions[c];
            for (int e = 0; e < poly.Count; e++)
            {
                var a = poly[e];
                var b = poly[(e + 1) % poly.Count];
                var d = b - a;
                double len = d.Norm;
                if (len <= 0) continue;
                var outward = (d * (1.0 / len)).RightNormal;

                double prev = 0.0;
                foreach (double f in frs[e])
                {
                    var pa = a + d * prev;
                    var pb = a + d * f;
                    prev = f;
                    if ((pb - pa).Norm <= tol) continue;
                    var mid = new EmPoint(0.5 * (pa.X + pb.X), 0.5 * (pa.Y + pb.Y));
                    segments.Add(new EmSegment(pa, pb, outward, EmSegmentKind.Conductor,
                                               c, -1, epsProbe(mid, outward), Complex.Zero));
                }
            }
        }

        // 2. Horizontal slab interfaces (clipped against conductors AND split at conformal polygon boundaries).
        double truncation = settings.TruncationHeights * hRef;
        double featureMin = allOutlines.Select(BoundaryMesher.EdgeReference).DefaultIfEmpty(scale).Min();
        double ifaceC0 = settings.EdgeFractionOfWidth * featureMin;
        double growth = Math.Max(settings.EdgeGrowthRatio - 1.0, 1e-6);
        double hNear = hRef / Math.Max(1, settings.MinCellsAcrossWidth);
        double nearExtent = 2.0 * hRef;
        double tailSlope = BoundaryMesher.GeometricSlopeFor(
            hNear, Math.Max(truncation - nearExtent, hNear), settings.TruncationTailCells);

        var attractorsX = new List<double>();
        foreach (var o in allOutlines)
        {
            var (cx0, _, cx1, _) = Polygon2D.Bounds(o);
            attractorsX.Add(cx0);
            attractorsX.Add(cx1);
        }
        foreach (var (_, o) in polyOutlines)
            foreach (var pt in o)
                attractorsX.Add(pt.X);

        int ifaceIdx = 0;
        foreach (double iy in interfaceYs)
        {
            AddHorizontalInterfaceSegments(
                problem, polyOutlines, allOutlines, segments, iy,
                x0 - truncation, x1 + truncation, attractorsX,
                ifaceC0, growth, hNear, nearExtent, tailSlope, tol, freqHz, ifaceIdx++);
        }

        // 3. Conformal dielectric polygon boundaries (non-horizontal + stepped interfaces).
        var conductorCorners = new List<EmPoint>();
        foreach (var o in allOutlines) conductorCorners.AddRange(o);

        foreach (var (_, outline) in polyOutlines)
        {
            AddConformalPolygonBoundarySegments(
                problem, polyOutlines, allOutlines, conductorCorners, segments,
                outline, ifaceC0, growth, hNear, tol, freqHz, ifaceIdx++);
        }

        double minCell = segments.Count > 0 ? segments.Min(s => s.Length) : 0.0;
        return new CrossSectionMesh(
            segments, sigOutlines.Count, allOutlines.Count,
            sigOutlines, gndOutlines, template, minCell, truncation);
    }

    private static CrossSectionMesh ReMaterializeMesh(
        CrossSectionMesh baseMesh, CrossSectionProblem problem, double freqHz)
    {
        var polyOutlines = problem.DielectricPolygons
            .Select(p => (Poly: p, Outline: Polygon2D.AsCcw(p.Outline)))
            .ToList();
        double tol = Math.Max(baseMesh.MinCellLength * 1e-4, 1e-11);

        var updated = new List<EmSegment>(baseMesh.Segments.Count);
        foreach (var s in baseMesh.Segments)
        {
            var mid = s.Mid;
            if (s.Kind == EmSegmentKind.Conductor)
            {
                var eps = EpsAtPoint(problem, polyOutlines, mid + s.Normal * tol, freqHz);
                updated.Add(s with { EpsOutside = eps });
            }
            else
            {
                var eps1 = EpsAtPoint(problem, polyOutlines, mid - s.Normal * tol, freqHz);
                var eps2 = EpsAtPoint(problem, polyOutlines, mid + s.Normal * tol, freqHz);
                var k = (eps1 + eps2) == Complex.Zero ? Complex.Zero : (eps1 - eps2) / (eps1 + eps2);
                updated.Add(s with { K = k });
            }
        }
        return baseMesh with { Segments = updated };
    }

    private static Complex EpsAtPoint(
        CrossSectionProblem problem,
        IReadOnlyList<(DielectricPolygon Poly, IReadOnlyList<EmPoint> Outline)> polys,
        EmPoint pt,
        double freqHz)
    {
        // Highest-priority containing dielectric polygon wins.
        DielectricPolygon? winner = null;
        foreach (var (poly, outline) in polys)
        {
            if (winner is not null && poly.Priority <= winner.Priority) continue;
            if (PointInPolygon(outline, pt))
                winner = poly;
        }
        if (winner is not null)
            return winner.Material.Evaluate(freqHz).EpsComplex;

        // Fall back to horizontal background slab.
        for (int i = 0; i < problem.Slabs.Count; i++)
        {
            var r = problem.Slabs[i];
            bool last = i == problem.Slabs.Count - 1;
            if (pt.Y >= r.YBottom && (pt.Y < r.YTop || (last && pt.Y <= r.YTop)))
                return r.Material.Evaluate(freqHz).EpsComplex;
        }
        return Complex.One;
    }

    private static void AddHorizontalInterfaceSegments(
        CrossSectionProblem problem,
        IReadOnlyList<(DielectricPolygon Poly, IReadOnlyList<EmPoint> Outline)> polys,
        IReadOnlyList<IReadOnlyList<EmPoint>> conductorOutlines,
        List<EmSegment> segments,
        double y, double xLo, double xHi,
        IReadOnlyList<double> attractors,
        double c0, double growth, double hNear, double nearExtent, double tailSlope,
        double tol, double freqHz, int interfaceIndex)
    {
        // Exclude conductor footprints (R-mom-9).
        var excluded = new List<(double X0, double X1)>();
        foreach (var o in conductorOutlines)
            excluded.AddRange(Polygon2D.HorizontalFootprint(o, y, tol));
        excluded.Sort((p, q) => p.X0.CompareTo(q.X0));

        var merged = new List<(double X0, double X1)>();
        foreach (var s in excluded)
        {
            if (merged.Count > 0 && s.X0 <= merged[^1].X1 + tol)
                merged[^1] = (merged[^1].X0, Math.Max(merged[^1].X1, s.X1));
            else merged.Add(s);
        }

        // Collect break points where conformal polygons intersect y so no segment straddles two media.
        var breaks = new List<double>();
        foreach (var (_, outline) in polys)
        {
            foreach (var (px0, px1) in Polygon2D.HorizontalFootprint(outline, y, tol))
            {
                if (px0 > xLo + tol && px0 < xHi - tol) breaks.Add(px0);
                if (px1 > xLo + tol && px1 < xHi - tol) breaks.Add(px1);
            }
            for (int e = 0; e < outline.Count; e++)
            {
                var a = outline[e];
                var b = outline[(e + 1) % outline.Count];
                if (Math.Abs(a.Y - y) <= tol && a.X > xLo + tol && a.X < xHi - tol) breaks.Add(a.X);
                if (Math.Abs(b.Y - y) <= tol && b.X > xLo + tol && b.X < xHi - tol) breaks.Add(b.X);
            }
        }
        breaks.Sort();

        var allowed = new List<(double X0, double X1)>();
        double cursor = xLo;
        foreach (var s in merged)
        {
            double a = Math.Max(s.X0, xLo);
            double b = Math.Min(s.X1, xHi);
            if (b <= cursor) continue;
            if (a > cursor) allowed.Add((cursor, a));
            cursor = Math.Max(cursor, b);
        }
        if (cursor < xHi) allowed.Add((cursor, xHi));

        // Split allowed intervals at polygon break points.
        var splitAllowed = new List<(double X0, double X1)>();
        foreach (var (a, b) in allowed)
        {
            double cur = a;
            foreach (double bx in breaks)
            {
                if (bx > cur + 10.0 * tol && bx < b - 10.0 * tol)
                {
                    splitAllowed.Add((cur, bx));
                    cur = bx;
                }
            }
            if (b - cur > tol) splitAllowed.Add((cur, b));
        }

        var att = new List<double>(attractors);
        foreach (var s in merged) { att.Add(s.X0); att.Add(s.X1); }

        double IfaceSize(double x)
        {
            double d = double.MaxValue;
            for (int i = 0; i < att.Count; i++) d = Math.Min(d, Math.Abs(x - att[i]));
            double near = c0 + growth * d;
            double cap = hNear + tailSlope * Math.Max(0.0, d - nearExtent);
            return Math.Max(Math.Min(near, cap), 1e-18);
        }

        var up = new EmPoint(0, 1);
        foreach (var (p, q) in splitAllowed)
        {
            double len = q - p;
            if (len <= tol) continue;

            // Check permittivity contrast at the midpoint of this sub-interval.
            double xm = 0.5 * (p + q);
            var eps1 = EpsAtPoint(problem, polys, new EmPoint(xm, y - 10.0 * tol), freqHz);
            var eps2 = EpsAtPoint(problem, polys, new EmPoint(xm, y + 10.0 * tol), freqHz);
            var k = (eps1 + eps2) == Complex.Zero ? Complex.Zero : (eps1 - eps2) / (eps1 + eps2);
            if (k.Magnitude < 1e-12) continue;

            bool attractorInside = att.Any(x => x > p + tol && x < q - tol);
            var fr = BoundaryMesher.PartitionFractions(len, s => IfaceSize(p + s), minCells: 2, cutOvershoot: attractorInside);
            double prev = 0.0;
            foreach (double f in fr)
            {
                var a = new EmPoint(p + prev * len, y);
                var b = new EmPoint(p + f * len, y);
                prev = f;
                if (b.X - a.X <= tol) continue;
                segments.Add(new EmSegment(a, b, up, EmSegmentKind.DielectricInterface,
                                           -1, interfaceIndex, Complex.One, k));
            }
        }
    }

    private static void AddConformalPolygonBoundarySegments(
        CrossSectionProblem problem,
        IReadOnlyList<(DielectricPolygon Poly, IReadOnlyList<EmPoint> Outline)> polys,
        IReadOnlyList<IReadOnlyList<EmPoint>> conductorOutlines,
        IReadOnlyList<EmPoint> conductorCorners,
        List<EmSegment> segments,
        IReadOnlyList<EmPoint> polyOutline,
        double c0, double growth, double hMax, double tol, double freqHz, int interfaceIndex)
    {
        for (int e = 0; e < polyOutline.Count; e++)
        {
            var a = polyOutline[e];
            var b = polyOutline[(e + 1) % polyOutline.Count];
            var d = b - a;
            double len = d.Norm;
            if (len <= 10.0 * tol) continue;

            // Skip edges lying directly on an exact ground plane (image already enforces φ = 0).
            if (problem.BottomGround is not null
                && Math.Abs(a.Y - problem.BottomGround.Y) <= 10.0 * tol
                && Math.Abs(b.Y - problem.BottomGround.Y) <= 10.0 * tol)
                continue;
            if (problem.TopGround is not null
                && Math.Abs(a.Y - problem.TopGround.Y) <= 10.0 * tol
                && Math.Abs(b.Y - problem.TopGround.Y) <= 10.0 * tol)
                continue;

            // Skip horizontal edges that coincide with a horizontal slab interface (already handled above).
            bool onSlab = false;
            if (Math.Abs(a.Y - b.Y) <= 10.0 * tol)
            {
                for (int s = 0; s + 1 < problem.Slabs.Count; s++)
                    if (Math.Abs(a.Y - problem.Slabs[s].YTop) <= 10.0 * tol) { onSlab = true; break; }
            }
            if (onSlab) continue;

            var u = d * (1.0 / len);
            var outward = u.RightNormal; // points from inside polygon into outside

            double EdgeSize(double s)
            {
                var pt = a + u * s;
                double dist = Math.Min(s, len - s);
                for (int k = 0; k < conductorCorners.Count; k++)
                    dist = Math.Min(dist, (pt - conductorCorners[k]).Norm);
                return Math.Max(Math.Min(c0 + growth * dist, hMax), 1e-18);
            }

            var fr = BoundaryMesher.PartitionFractions(len, EdgeSize, minCells: 2, cutOvershoot: false);
            double prev = 0.0;
            foreach (double f in fr)
            {
                var pa = a + d * prev;
                var pb = a + d * f;
                prev = f;
                if ((pb - pa).Norm <= tol) continue;

                var mid = new EmPoint(0.5 * (pa.X + pb.X), 0.5 * (pa.Y + pb.Y));

                // Exclude any sub-segment lying inside or on a conductor perimeter.
                bool onOrInCond = false;
                foreach (var co in conductorOutlines)
                {
                    if (IsOnOrInsideConductor(co, mid, 5.0 * tol)) { onOrInCond = true; break; }
                }
                if (onOrInCond) continue;

                // Probe both sides using EpsAtPoint so K sign is guaranteed consistent with `outward`.
                var eps1 = EpsAtPoint(problem, polys, mid - outward * (10.0 * tol), freqHz);
                var eps2 = EpsAtPoint(problem, polys, mid + outward * (10.0 * tol), freqHz);
                var k = (eps1 + eps2) == Complex.Zero ? Complex.Zero : (eps1 - eps2) / (eps1 + eps2);
                if (k.Magnitude < 1e-12) continue;

                segments.Add(new EmSegment(pa, pb, outward, EmSegmentKind.DielectricInterface,
                                           -1, interfaceIndex, Complex.One, k));
            }
        }
    }

    private static bool IsOnOrInsideConductor(IReadOnlyList<EmPoint> poly, EmPoint pt, double tol)
    {
        if (PointInPolygon(poly, pt)) return true;
        for (int i = 0; i < poly.Count; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Count];
            var ab = b - a;
            double len2 = ab.Dot(ab);
            double t = len2 > 0 ? Math.Clamp((pt - a).Dot(ab) / len2, 0.0, 1.0) : 0.0;
            var closest = a + ab * t;
            if ((pt - closest).Norm <= tol) return true;
        }
        return false;
    }

    private static bool PointInPolygon(IReadOnlyList<EmPoint> poly, EmPoint p)
    {
        bool inside = false;
        int n = poly.Count;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            var a = poly[i];
            var b = poly[j];
            bool straddles = (a.Y > p.Y) != (b.Y > p.Y);
            if (!straddles) continue;
            double xInt = a.X + (p.Y - a.Y) * (b.X - a.X) / (b.Y - a.Y);
            if (p.X < xInt) inside = !inside;
        }
        return inside;
    }

    private static ConductorMeshTemplate BuildConductorTemplate(
        IReadOnlyList<IReadOnlyList<EmPoint>> outlines,
        EmMeshSettings settings,
        IReadOnlyList<double> interfaceYs,
        double tol)
    {
        double growth = Math.Max(settings.EdgeGrowthRatio - 1.0, 1e-6);
        var all = new List<IReadOnlyList<double[]>>(outlines.Count);

        foreach (var poly in outlines)
        {
            var (cx0, _, cx1, _) = Polygon2D.Bounds(poly);
            double wRef = Math.Max(cx1 - cx0, 1e-12);
            double hMax = wRef / Math.Max(1, settings.MinCellsAcrossWidth);
            double eRef = BoundaryMesher.EdgeReference(poly);

            var edges = new List<double[]>(poly.Count);
            for (int e = 0; e < poly.Count; e++)
            {
                var a = poly[e];
                var b = poly[(e + 1) % poly.Count];
                double len = (b - a).Norm;
                if (len <= 0) { edges.Add([1.0]); continue; }

                double c0 = Math.Min(settings.EdgeFractionOfWidth * eRef,
                                     len / (2.0 * Math.Max(1, settings.EdgeCells)));
                c0 = Math.Max(c0, len * 1e-6);

                var fr = BoundaryMesher.PartitionFractions(
                    len, s => Math.Min(hMax, c0 + growth * Math.Min(s, len - s)), minCells: 2);

                // Force breaks at horizontal slab crossings.
                var forced = new List<double>();
                double dy = b.Y - a.Y;
                if (Math.Abs(dy) > 0)
                {
                    foreach (double iy in interfaceYs)
                    {
                        double t = (iy - a.Y) / dy;
                        if (t > 1e-9 && t < 1.0 - 1e-9) forced.Add(t);
                    }
                }
                if (forced.Count > 0)
                {
                    var merged = new List<double>(fr);
                    merged.AddRange(forced);
                    merged.Sort();
                    var clean = new List<double>(merged.Count);
                    double relTol = Math.Max(tol / Math.Max(len, tol), 1e-9);
                    foreach (double v in merged)
                    {
                        if (v <= 0) continue;
                        if (clean.Count > 0 && v - clean[^1] <= relTol) continue;
                        clean.Add(Math.Min(v, 1.0));
                    }
                    if (clean.Count == 0 || clean[^1] < 1.0) clean.Add(1.0);
                    clean[^1] = 1.0;
                    fr = [.. clean];
                }
                edges.Add(fr);
            }
            all.Add(edges);
        }
        return new ConductorMeshTemplate(all);
    }

    // ── BEM Linear System Solve (supports single image, parallel plates, and V=0 grounds) ─────

    private static Mat<Complex> SolveCapacitance(
        CrossSectionMesh mesh,
        CrossSectionPlane? bottomGround,
        CrossSectionPlane? topGround,
        bool hasParallelPlanes)
    {
        var segs = mesh.Segments;
        int n = segs.Count;
        int m = mesh.SignalCount;
        var a = new Mat<Complex>(n, n);

        EmGroundPlane? singlePlane = !hasParallelPlanes && bottomGround is not null
            ? new EmGroundPlane(bottomGround.Y, bottomGround.SigmaSm)
            : null;
        double yBot = bottomGround?.Y ?? 0.0;
        double yTop = topGround?.Y ?? 0.0;

        for (int i = 0; i < n; i++)
        {
            var si = segs[i];
            var mid = si.Mid;

            if (si.Kind == EmSegmentKind.Conductor)
            {
                for (int j = 0; j < n; j++)
                {
                    var sj = segs[j];
                    double p;
                    if (hasParallelPlanes)
                        p = ParallelPlateGreen2D.Potential(sj.A, sj.B, mid, yBot, yTop, isSelf: i == j);
                    else
                    {
                        p = i == j ? Kernel2D.SelfPotential(sj.Length) : Kernel2D.Potential(sj.A, sj.B, mid);
                        if (singlePlane is not null)
                            p -= Kernel2D.Potential(Kernel2D.Mirror(sj.A, singlePlane.Y),
                                                    Kernel2D.Mirror(sj.B, singlePlane.Y), mid);
                    }
                    a[i, j] = p;
                }
            }
            else
            {
                Complex k2 = -2.0 * EmConstants.Eps0 * si.K;
                for (int j = 0; j < n; j++)
                {
                    var sj = segs[j];
                    EmPoint e;
                    if (hasParallelPlanes)
                        e = ParallelPlateGreen2D.Field(sj.A, sj.B, mid, yBot, yTop, isSelf: i == j);
                    else
                    {
                        e = i == j ? default : Kernel2D.Field(sj.A, sj.B, mid);
                        if (singlePlane is not null)
                            e -= Kernel2D.Field(Kernel2D.Mirror(sj.A, singlePlane.Y),
                                                Kernel2D.Mirror(sj.B, singlePlane.Y), mid);
                    }
                    a[i, j] = k2 * e.Dot(si.Normal);
                    if (i == j) a[i, j] += Complex.One;
                }
            }
        }

        var lu = a.Lu();
        var c = new Mat<Complex>(m, m);

        // Signal conductors are indices 0..m-1. Grounded conductors (m..TotalConductorCount-1)
        // stay at V = 0 on every RHS (Dirichlet reference).
        for (int excited = 0; excited < m; excited++)
        {
            var rhs = new Vec<Complex>(n);
            for (int i = 0; i < n; i++)
                rhs[i] = segs[i].Kind == EmSegmentKind.Conductor && segs[i].ConductorIndex == excited
                    ? Complex.One
                    : Complex.Zero;

            var sigma = lu.Solve(rhs);

            for (int i = 0; i < n; i++)
            {
                var si = segs[i];
                if (si.Kind != EmSegmentKind.Conductor || si.ConductorIndex >= m) continue;
                c[si.ConductorIndex, excited] += si.EpsOutside * sigma[i] * si.Length;
            }
        }

        return c;
    }

    private static CrossSectionMesh AirFilledMesh(CrossSectionMesh mesh)
    {
        var kept = new List<EmSegment>(mesh.Segments.Count);
        foreach (var s in mesh.Segments)
            if (s.Kind == EmSegmentKind.Conductor)
                kept.Add(s with { EpsOutside = Complex.One });
        return mesh with { Segments = kept };
    }

    // ── Per-face Wheeler ∂[L]/∂n (bottom matte, top shiny, sidewalls, planes, coplanar grounds) ──

    private static List<FaceLossEntry> ExtractPerFaceWheeler(
        CrossSectionProblem problem,
        CrossSectionMesh baseMesh,
        Mat<double> lExt,
        bool hasParallelPlanes,
        ref int fills,
        CancellationToken ct)
    {
        var faces = new List<FaceLossEntry>();
        var allOutlines = new List<IReadOnlyList<EmPoint>>(baseMesh.SignalOutlines.Count + baseMesh.GroundOutlines.Count);
        allOutlines.AddRange(baseMesh.SignalOutlines);
        allOutlines.AddRange(baseMesh.GroundOutlines);

        double smallest = double.MaxValue;
        foreach (var o in allOutlines)
        {
            var (x0, y0, x1, y1) = Polygon2D.Bounds(o);
            smallest = Math.Min(smallest, Math.Min(x1 - x0, y1 - y0));
        }
        double delta = Math.Min(smallest * RlgcExtractor.DefaultRecessionFraction,
                                baseMesh.MinCellLength > 0 ? 0.5 * baseMesh.MinCellLength : smallest * 0.01);

        // (a) Signal conductors: split into bottom / top / sidewall faces when per-face roughness differs,
        // or one uniform recession when all faces share the same roughness.
        for (int k = 0; k < problem.SignalConductors.Count; k++)
        {
            ct.ThrowIfCancellationRequested();
            var cond = problem.SignalConductors[k];
            if (double.IsPositiveInfinity(cond.SigmaSm) || !(cond.SigmaSm > 0)) continue;

            var (_, cy0, _, cy1) = Polygon2D.Bounds(baseMesh.SignalOutlines[k]);
            double tCond = Math.Max(cy1 - cy0, 1e-9);
            var rough = cond.EffectiveRoughness;

            if (rough.IsUniform)
            {
                var rec = new List<IReadOnlyList<EmPoint>>(allOutlines);
                rec[k] = OffsetPolygonFaces(allOutlines[k], delta, null);
                var dLdn = ComputeRecessedDerivative(rec, baseMesh, problem.BottomGround, problem.TopGround,
                                                     hasParallelPlanes, lExt, delta, ref fills);
                faces.Add(new FaceLossEntry($"conductor:{cond.Name}", dLdn, cond.SigmaSm, tCond, rough.Bottom, false));
            }
            else
            {
                foreach (var (role, rSpec, suffix) in new[]
                {
                    (FaceRole.Bottom,   rough.Bottom,   "bottom"),
                    (FaceRole.Top,      rough.Top,      "top"),
                    (FaceRole.Sidewall, rough.Sidewall, "side"),
                })
                {
                    var rec = new List<IReadOnlyList<EmPoint>>(allOutlines);
                    rec[k] = OffsetPolygonFaces(allOutlines[k], delta, role);
                    var dLdn = ComputeRecessedDerivative(rec, baseMesh, problem.BottomGround, problem.TopGround,
                                                         hasParallelPlanes, lExt, delta, ref fills);
                    faces.Add(new FaceLossEntry($"conductor:{cond.Name}:{suffix}", dLdn, cond.SigmaSm, tCond, rSpec, false));
                }
            }
        }

        // (b) Explicit coplanar / finite ground conductors.
        for (int g = 0; g < problem.GroundConductors.Count; g++)
        {
            ct.ThrowIfCancellationRequested();
            var gc = problem.GroundConductors[g];
            if (double.IsPositiveInfinity(gc.SigmaSm) || !(gc.SigmaSm > 0)) continue;

            int idx = problem.SignalConductors.Count + g;
            var (_, gy0, _, gy1) = Polygon2D.Bounds(allOutlines[idx]);
            double tGnd = Math.Max(gy1 - gy0, 1e-9);

            var rec = new List<IReadOnlyList<EmPoint>>(allOutlines);
            rec[idx] = OffsetPolygonFaces(allOutlines[idx], delta, null);
            var dLdn = ComputeRecessedDerivative(rec, baseMesh, problem.BottomGround, problem.TopGround,
                                                 hasParallelPlanes, lExt, delta, ref fills);
            faces.Add(new FaceLossEntry($"ground:{gc.Name}", dLdn, gc.SigmaSm, tGnd, gc.EffectiveRoughness.Top, false));
        }

        // (c) Bottom infinite ground plane (move DOWN by delta).
        if (problem.BottomGround is { } bg && bg.SigmaSm > 0 && !double.IsPositiveInfinity(bg.SigmaSm))
        {
            var shiftedBot = bg with { Y = bg.Y - delta };
            var dLdn = ComputeRecessedDerivative(allOutlines, baseMesh, shiftedBot, problem.TopGround,
                                                 hasParallelPlanes, lExt, delta, ref fills);
            faces.Add(new FaceLossEntry("ground:bottom", dLdn, bg.SigmaSm, bg.ThicknessM, bg.EffectiveRoughness, true));
        }

        // (d) Top infinite ground plane (move UP by delta).
        if (problem.TopGround is { } tg && tg.SigmaSm > 0 && !double.IsPositiveInfinity(tg.SigmaSm))
        {
            var shiftedTop = tg with { Y = tg.Y + delta };
            var dLdn = ComputeRecessedDerivative(allOutlines, baseMesh, problem.BottomGround, shiftedTop,
                                                 hasParallelPlanes, lExt, delta, ref fills);
            faces.Add(new FaceLossEntry("ground:top", dLdn, tg.SigmaSm, tg.ThicknessM, tg.EffectiveRoughness, true));
        }

        return faces;
    }

    private static Mat<double> ComputeRecessedDerivative(
        IReadOnlyList<IReadOnlyList<EmPoint>> outlines,
        CrossSectionMesh baseMesh,
        CrossSectionPlane? bottomGround,
        CrossSectionPlane? topGround,
        bool hasParallelPlanes,
        Mat<double> lBase,
        double delta,
        ref int fills)
    {
        var segs = new List<EmSegment>(baseMesh.Segments.Count);
        for (int c = 0; c < outlines.Count; c++)
        {
            var poly = outlines[c];
            var frs = baseMesh.Template.EdgeFractions[c];
            for (int e = 0; e < poly.Count; e++)
            {
                var a = poly[e];
                var b = poly[(e + 1) % poly.Count];
                var d = b - a;
                double len = d.Norm;
                if (len <= 0) continue;
                var outward = (d * (1.0 / len)).RightNormal;
                double prev = 0.0;
                foreach (double f in frs[e])
                {
                    var pa = a + d * prev;
                    var pb = a + d * f;
                    prev = f;
                    if ((pb - pa).Norm <= 0) continue;
                    segs.Add(new EmSegment(pa, pb, outward, EmSegmentKind.Conductor, c, -1, Complex.One, Complex.Zero));
                }
            }
        }

        var recMesh = baseMesh with { Segments = segs };
        var recC0 = RealPart(SolveCapacitance(recMesh, bottomGround, topGround, hasParallelPlanes)); fills++;
        var recL = Scale(MulticonductorLine.Invert(recC0), EmConstants.Mu0 * EmConstants.Eps0);

        var dLdn = new Mat<double>(lBase.RowCount, lBase.ColCount);
        for (int i = 0; i < lBase.RowCount; i++)
        for (int j = 0; j < lBase.ColCount; j++)
            dLdn[i, j] = (recL[i, j] - lBase[i, j]) / delta;
        return dLdn;
    }

    /// <summary>
    /// Recedes either all edges of a CCW polygon (<paramref name="onlyRole"/> == null) or only edges
    /// matching <paramref name="onlyRole"/> (bottom, top, or sidewall) inward by <paramref name="delta"/>.
    /// </summary>
    private static IReadOnlyList<EmPoint> OffsetPolygonFaces(
        IReadOnlyList<EmPoint> ccw, double delta, FaceRole? onlyRole)
    {
        if (onlyRole is null)
            return Polygon2D.OffsetInward(ccw, delta);

        int n = ccw.Count;
        var shiftedA = new EmPoint[n];
        var shiftedB = new EmPoint[n];

        for (int i = 0; i < n; i++)
        {
            var a = ccw[i];
            var b = ccw[(i + 1) % n];
            var d = b - a;
            double len = d.Norm;
            var inward = len > 0 ? (d * (1.0 / len)).LeftNormal : default;
            var outward = inward * -1.0;

            FaceRole role = outward.Y < -0.7 ? FaceRole.Bottom
                          : outward.Y > +0.7 ? FaceRole.Top
                          : FaceRole.Sidewall;

            double shift = role == onlyRole.Value ? delta : 0.0;
            shiftedA[i] = a + inward * shift;
            shiftedB[i] = b + inward * shift;
        }

        // Intersect consecutive shifted edge lines to obtain the receded vertices.
        var res = new EmPoint[n];
        for (int i = 0; i < n; i++)
        {
            int prev = (i - 1 + n) % n;
            res[i] = IntersectLines(shiftedA[prev], shiftedB[prev], shiftedA[i], shiftedB[i], ccw[i]);
        }
        return res;
    }

    private static EmPoint IntersectLines(EmPoint p1, EmPoint p2, EmPoint p3, EmPoint p4, EmPoint fallback)
    {
        double d1x = p2.X - p1.X, d1y = p2.Y - p1.Y;
        double d2x = p4.X - p3.X, d2y = p4.Y - p3.Y;
        double denom = d1x * d2y - d1y * d2x;
        if (Math.Abs(denom) < 1e-24) return fallback;
        double t = ((p3.X - p1.X) * d2y - (p3.Y - p1.Y) * d2x) / denom;
        return new EmPoint(p1.X + t * d1x, p1.Y + t * d1y);
    }

    private static (Mat<double> R, Mat<double> LInt) EvaluateWheelerImpedance(
        IReadOnlyList<FaceLossEntry> faces, int n, double omegaRadS)
    {
        var r = new Mat<double>(n, n);
        var lInt = new Mat<double>(n, n);
        if (!(omegaRadS > 0.0)) return (r, lInt);

        foreach (var f in faces)
        {
            // Complex causal surface impedance with roughness (R_s + j X_s).
            Complex zs = f.Roughness.SurfaceImpedance(f.SigmaSm, f.ThicknessM, omegaRadS, f.OneSidedPlane);
            double rCoeff = zs.Real / EmConstants.Mu0;
            double lCoeff = zs.Imaginary / (omegaRadS * EmConstants.Mu0);

            for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                r[i, j] += rCoeff * f.DLdn[i, j];
                lInt[i, j] += lCoeff * f.DLdn[i, j];
            }
        }
        return (r, lInt);
    }

    // ── Modal & S-parameter evaluation ────────────────────────────────────────────────────────

    private sealed record ModalSummary(
        Complex ZDiffComplex,
        Complex GammaOdd,
        double  ZDiff,
        double  ZOdd,
        double  ZEven,
        double  ZComm,
        double  EeffOdd,
        double  EeffEven,
        double  RDiffPerM,
        double  LDiffPerM,
        double  GDiffPerM,
        double  CDiffPerM,
        double  AlphaConductorDbPerM,
        double  AlphaDielectricDbPerM,
        double  AlphaTotalDbPerM,
        double  DelaySPerM);

    private static (Mat<Complex> SMat, ModalSummary Summary) MulticonductorPoint(
        Mat<Complex> cMat, Mat<double> cReal, Mat<double> lMat, Mat<double> rMat, Mat<double> gMat,
        double omega, double lengthM, Complex[] z0PerPort)
    {
        int n = cReal.RowCount;
        var cSym = SymmetrizeReal(cReal);
        var lSym = SymmetrizeReal(lMat);
        var rSym = SymmetrizeReal(rMat);

        // Reuse RfCore.MulticonductorLine's exact GEVD & Route-A modal evaluation so Zc/Gamma/Block
        // share one normalization with RlgcToSparams.
        var modes = MulticonductorLine.Decompose(cMat, cSym, lSym, 0.0);
        var pt = MulticonductorLine.EvaluateAt(rSym, lSym, cMat, modes, omega);

        var xSelf = new Complex[n];
        var xCross = new Complex[n];
        var zcM = new Complex[n];
        var gM = new Complex[n];
        var acM = new double[n];
        var adM = new double[n];
        var atM = new double[n];
        var rMod = new double[n];
        var lMod = new double[n];
        var gMod = new double[n];
        var cMod = new double[n];
        var eeffM = new double[n];
        var delayM = new double[n];

        for (int m = 0; m < n; m++)
        {
            var zSer = pt.Z[m];
            var ySh = pt.Y[m];
            var gamma = MulticonductorLine.PrincipalSqrt(zSer * ySh);
            var zc = ySh == Complex.Zero ? Complex.Zero : MulticonductorLine.PrincipalSqrt(zSer / ySh);

            var gl = gamma * lengthM;
            var sinh = Complex.Sinh(gl);
            xSelf[m] = zc * Complex.Cosh(gl) / sinh;
            xCross[m] = zc / sinh;

            double rm = pt.RPerM[m];
            double lm = modes.LPerM[m];
            double cm = modes.CComplexPerM[m].Real;
            double gm = -omega * modes.CComplexPerM[m].Imaginary;

            var gCOnly = MulticonductorLine.PrincipalSqrt(zSer * new Complex(0.0, omega * cm));
            var gDOnly = MulticonductorLine.PrincipalSqrt(new Complex(0.0, omega * lm) * ySh);

            zcM[m] = zc;
            gM[m] = gamma;
            acM[m] = gCOnly.Real * RlgcToSparams.NeperToDb;
            adM[m] = gDOnly.Real * RlgcToSparams.NeperToDb;
            atM[m] = gamma.Real * RlgcToSparams.NeperToDb;
            rMod[m] = rm;
            lMod[m] = lm;
            gMod[m] = gm;
            cMod[m] = cm;

            double vp = omega > 0 && gamma.Imaginary > 0 ? omega / gamma.Imaginary : EmConstants.C0;
            eeffM[m] = Math.Pow(EmConstants.C0 / Math.Max(vp, 1.0), 2.0);
            delayM[m] = 1.0 / Math.Max(vp, 1.0);
        }

        // Assemble 2N-port Z matrix using exact structural reciprocity (R-gen-2).
        var self = MulticonductorLine.Block(modes.Tv, modes.CurrentScale, xSelf);
        var cross = MulticonductorLine.Block(modes.Tv, modes.CurrentScale, xCross);
        int np = 2 * n;
        var zMat = new Mat<Complex>(np, np);
        for (int a = 0; a < n; a++)
        for (int b = 0; b < n; b++)
        {
            zMat[2 * a,     2 * b]     = self[a, b];
            zMat[2 * a + 1, 2 * b + 1] = self[a, b];
            zMat[2 * a,     2 * b + 1] = cross[a, b];
            zMat[2 * a + 1, 2 * b]     = cross[a, b];
        }
        var sMat = RFNetwork.ZToS(zMat, z0PerPort);

        int evenIdx = 0, oddIdx = n > 1 ? 1 : 0;
        if (modes.TryIdentifyEvenOdd(out int ev, out int od)) { evenIdx = ev; oddIdx = od; }

        Complex zOddCx = zcM[oddIdx];
        Complex zEvenCx = zcM[evenIdx];
        Complex zDiffCx = 2.0 * zOddCx;

        var summary = new ModalSummary(
            zDiffCx,
            gM[oddIdx],
            zDiffCx.Magnitude,
            zOddCx.Magnitude,
            zEvenCx.Magnitude,
            0.5 * zEvenCx.Magnitude,
            eeffM[oddIdx],
            eeffM[evenIdx],
            2.0 * rMod[oddIdx],
            2.0 * lMod[oddIdx],
            0.5 * gMod[oddIdx],
            0.5 * cMod[oddIdx],
            acM[oddIdx],
            adM[oddIdx],
            atM[oddIdx],
            delayM[oddIdx]);

        return (sMat, summary);
    }

    private static (double Z0, double ZDiff, double ZOdd, double ZEven, double Eeff) ComputeStaticSummary(
        Mat<Complex> cComplex, Mat<double> c0, Mat<double> lExt, int nSig)
    {
        if (nSig == 1)
        {
            double c = cComplex[0, 0].Real;
            double l = lExt[0, 0];
            double z0 = c > 0 ? Math.Sqrt(l / c) : 0.0;
            double eeff = c0[0, 0] > 0 ? c / c0[0, 0] : 1.0;
            return (z0, z0, z0, z0, eeff);
        }

        var stub = new RlgcModel(
            Enumerable.Range(0, nSig).Select(i => $"c{i}").ToArray(),
            cComplex, c0, lExt, 1.0, [], new Mat<double>(nSig, nSig), 0.0, 0, 0.0, []);
        var modes = ModalDecomposition.DecomposeGeneral(stub);
        int evenIdx = 0, oddIdx = 1;
        if (modes.TryIdentifyEvenOdd(out int ev, out int od)) { evenIdx = ev; oddIdx = od; }

        double zOdd = modes.Z0(oddIdx);
        double zEven = modes.Z0(evenIdx);
        double zDiff = 2.0 * zOdd;
        return (zDiff, zDiff, zOdd, zEven, modes.Eeff[oddIdx]);
    }

    private static Mat<Complex> SingleLineS(Complex zc, Complex gamma, double lengthM, Complex[] z0PerPort)
    {
        var gl = gamma * lengthM;
        var sinh = Complex.Sinh(gl);
        var z11 = zc * Complex.Cosh(gl) / sinh;
        var z12 = zc / sinh;
        var zMat = new Mat<Complex>(2, 2);
        zMat[0, 0] = z11; zMat[1, 1] = z11;
        zMat[0, 1] = z12; zMat[1, 0] = z12;
        return RFNetwork.ZToS(zMat, z0PerPort);
    }

    // ── Numeric utilities ─────────────────────────────────────────────────────────────────────

    private static double[] LogSpace(double fMin, double fMax, int count)
    {
        var arr = new double[count];
        double a = Math.Log(Math.Max(fMin, 1.0));
        double b = Math.Log(Math.Max(fMax, fMin * 1.0001));
        for (int i = 0; i < count; i++)
            arr[i] = Math.Exp(a + (b - a) * i / (count - 1));
        return arr;
    }

    private static Mat<Complex> InterpolateC(double[] knotFreqs, Mat<Complex>[] knotC, double freqHz)
    {
        if (knotFreqs.Length == 1 || freqHz <= knotFreqs[0]) return knotC[0];
        if (freqHz >= knotFreqs[^1]) return knotC[^1];

        double lf = Math.Log(freqHz);
        for (int i = 0; i + 1 < knotFreqs.Length; i++)
        {
            if (freqHz >= knotFreqs[i] && freqHz <= knotFreqs[i + 1])
            {
                double t = (lf - Math.Log(knotFreqs[i])) / (Math.Log(knotFreqs[i + 1]) - Math.Log(knotFreqs[i]));
                int n = knotC[i].RowCount;
                var res = new Mat<Complex>(n, n);
                for (int r = 0; r < n; r++)
                for (int c = 0; c < n; c++)
                    res[r, c] = knotC[i][r, c] * (1.0 - t) + knotC[i + 1][r, c] * t;
                return res;
            }
        }
        return knotC[^1];
    }

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        double t = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }

    private static Mat<double> AddDiagonalFloor(Mat<double> skin, Mat<double> rdc)
    {
        int n = skin.RowCount;
        var r = new Mat<double>(n, n);
        for (int i = 0; i < n; i++)
        for (int j = 0; j < n; j++)
            r[i, j] = i == j ? Math.Sqrt(rdc[i, i] * rdc[i, i] + skin[i, i] * skin[i, i]) : skin[i, j];
        return r;
    }

    private static Mat<double> Add(Mat<double> a, Mat<double> b)
    {
        int n = a.RowCount;
        var r = new Mat<double>(n, n);
        for (int i = 0; i < n; i++)
        for (int j = 0; j < n; j++)
            r[i, j] = a[i, j] + b[i, j];
        return r;
    }

    private static Mat<double> Blend(Mat<double> a, Mat<double> b, double t)
    {
        int n = a.RowCount;
        var r = new Mat<double>(n, n);
        for (int i = 0; i < n; i++)
        for (int j = 0; j < n; j++)
            r[i, j] = a[i, j] * (1.0 - t) + b[i, j] * t;
        return r;
    }

    private static Mat<double> SymmetrizeReal(Mat<double> a)
    {
        int n = a.RowCount;
        var r = new Mat<double>(n, n);
        for (int i = 0; i < n; i++)
        for (int j = 0; j < n; j++)
            r[i, j] = 0.5 * (a[i, j] + a[j, i]);
        return r;
    }

    private static Mat<double> RealPart(Mat<Complex> a)
    {
        var r = new Mat<double>(a.RowCount, a.ColCount);
        for (int i = 0; i < a.RowCount; i++)
        for (int j = 0; j < a.ColCount; j++)
            r[i, j] = a[i, j].Real;
        return r;
    }

    private static Mat<double> Scale(Mat<double> a, double s)
    {
        var r = new Mat<double>(a.RowCount, a.ColCount);
        for (int i = 0; i < a.RowCount; i++)
        for (int j = 0; j < a.ColCount; j++)
            r[i, j] = a[i, j] * s;
        return r;
    }
}
