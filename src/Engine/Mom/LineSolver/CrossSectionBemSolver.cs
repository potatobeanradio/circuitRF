using System.Numerics;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Devices.Planar;
using NumFlat;
using RfCore;
using RfCore.Data;

namespace CircuitRF.Engine.Mom.LineSolver;

/// <summary>A closed, simple 2D polygon conductor (trapezoidal or general) with per-face roughness.</summary>
/// <param name="Finish">What is plated over its top and sides, inside <paramref name="Outline"/>; null for bare metal.</param>
public sealed record CrossSectionConductor(
    string Name,
    IReadOnlyList<EmPoint> Outline,
    double SigmaSm,
    FaceRoughness? Roughness = null,
    SurfaceFinish? Finish = null)
{
    public FaceRoughness EffectiveRoughness => Roughness ?? FaceRoughness.Smooth;

    /// <summary>The conductivity of the whole outline at DC, its finish included.</summary>
    internal double MeanSigma => Finish is { } f && SigmaSm > 0 && double.IsFinite(SigmaSm) ? f.MeanSigma(SigmaSm, Outline) : SigmaSm;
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

/// <summary>Per-frequency modal and RLGC readout returned by <see cref="CrossSectionBemSolver"/>. For a pair every per-length
/// number is the odd mode's, except the ones named Even.</summary>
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
    double  AlphaEvenDbPerM,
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
    IReadOnlyList<string>         Notes)
{
    /// <summary>The line's S-parameters at 0 Hz: each strip's resistance in series, the ground's return included, and no shunt.</summary>
    public required Mat<Complex> DcS { get; init; }

    /// <summary><see cref="SingleEndedSnp"/> with a first point at 0 Hz, for a file a DC or a harmonic balance run reads.</summary>
    public SNP SnpFromDc()
    {
        int n = Points.Count;
        return new SNP([0, .. Points.Select(p => p.FreqHz)], [DcS, .. Enumerable.Range(0, n).Select(i => SingleEndedSnp[i])],
            MatrixType.S, MatrixFormat.RI, SingleEndedSnp.Z0);
    }
}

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
/// <summary>
/// Everything <see cref="CrossSectionBemSolver.Prepare"/> computes that does not depend on the line
/// length or the reference impedance: the mesh, the [C(f)] knots, the per-face Wheeler derivatives
/// and the PEEC filaments. <see cref="CrossSectionBemSolver.Evaluate"/> turns it into a sweep, and a
/// length change needs nothing but that second step.
/// </summary>
public sealed class CrossSectionFields
{
    internal CrossSectionFields(
        CrossSectionProblem problem, bool dispersive, double bandMinHz, double bandMaxHz,
        double[] knotFreqs, Mat<Complex>[] knotC, Mat<double> c0, Mat<double> lExt,
        IReadOnlyList<CrossSectionBemSolver.FaceLossEntry> lossFaces, Mat<double> rdc,
        double minThickness, InternalImpedance2D? peec, IReadOnlyList<EmSegment> previewSegments,
        double staticZ0, double staticZDiff, double staticZOdd, double staticZEven, double staticEeff,
        double asymmetryResidual, int bemSegmentCount, int bemMatrixFills, int iterativeKnots,
        IReadOnlyList<string> notes)
    {
        Problem = problem; Dispersive = dispersive; BandMinHz = bandMinHz; BandMaxHz = bandMaxHz;
        KnotFreqs = knotFreqs; KnotC = knotC; C0 = c0; LExt = lExt; LossFaces = lossFaces; Rdc = rdc;
        MinThickness = minThickness; Peec = peec; PreviewSegments = previewSegments;
        StaticZ0 = staticZ0; StaticZDiff = staticZDiff; StaticZOdd = staticZOdd; StaticZEven = staticZEven;
        StaticEeff = staticEeff; AsymmetryResidual = asymmetryResidual; BemSegmentCount = bemSegmentCount;
        BemMatrixFills = bemMatrixFills; IterativeKnots = iterativeKnots; Notes = notes;
    }

    public CrossSectionProblem Problem { get; }
    /// <summary>True when a dielectric's ε or tan δ moves with frequency, so the knots span the band.</summary>
    public bool Dispersive { get; }
    public double BandMinHz { get; }
    public double BandMaxHz { get; }
    internal double[] KnotFreqs { get; }
    internal Mat<Complex>[] KnotC { get; }
    internal Mat<double> C0 { get; }
    internal Mat<double> LExt { get; }
    internal IReadOnlyList<CrossSectionBemSolver.FaceLossEntry> LossFaces { get; }
    internal Mat<double> Rdc { get; }
    internal double MinThickness { get; }
    internal InternalImpedance2D? Peec { get; }
    public IReadOnlyList<EmSegment> PreviewSegments { get; }
    public double StaticZ0 { get; }
    public double StaticZDiff { get; }
    public double StaticZOdd { get; }
    public double StaticZEven { get; }
    public double StaticEeff { get; }
    public double AsymmetryResidual { get; }
    public int BemSegmentCount { get; }
    public int BemMatrixFills { get; }
    /// <summary>Dispersion knots solved by GMRES on the middle knot's factorisation rather than their own.</summary>
    public int IterativeKnots { get; }
    public IReadOnlyList<string> Notes { get; }

    /// <summary>Whether <see cref="CrossSectionBemSolver.Evaluate"/> can answer <paramref name="freqsHz"/> from these fields.</summary>
    public bool Covers(double[] freqsHz)
    {
        if (!Dispersive) return true;
        foreach (var f in freqsHz)
            if (f < BandMinHz * 0.999 || f > BandMaxHz * 1.001) return false;
        return true;
    }
}

/// <summary>The lossless impedance from <see cref="CrossSectionBemSolver.QuickImpedance"/>.</summary>
public sealed record CrossSectionStaticResult(
    double Z0, double ZDiff, double ZOdd, double ZEven, double Eeff, int BemSegmentCount, int BemMatrixFills);

/// <summary>
/// The electrostatic potential and |E| on a regular grid, from
/// <see cref="CrossSectionBemSolver.ComputeFieldMap"/>. <see cref="EScale"/> is the 98.5th percentile
/// of |E|, so a colour map from 0 to it shows the field rather than the one grid point that landed on
/// a segment. <see cref="InMetal"/> marks the points in or on a conductor or beyond a plane, where the 0 is the metal's and says nothing
/// of the field beside it.
/// </summary>
public sealed record CrossSectionFieldMap(
    double XMin, double XMax, double YMin, double YMax, int Nx, int Ny,
    double[] Potential, double[] EMagnitude, bool[] InMetal, double EScale,
    double PotentialMax, double PotentialMin, string Excitation)
{
    /// <summary>The field's two components at each point; their scale is that of <see cref="EMagnitude"/>.</summary>
    public double[] Fx { get; init; } = [];
    public double[] Fy { get; init; } = [];

    /// <summary>The field is H, not E: every "E" here is then |H|, in a scale of its own.</summary>
    public bool Magnetic { get; init; }
}

/// <summary>One mode of a cross-section at one frequency, from <see cref="CrossSectionBemSolver.ModesAt"/>.</summary>
/// <param name="Z0">√(L/C), real.</param>
/// <param name="Zc">√(Z/Y), every loss included.</param>
/// <param name="GammaPerM">α + jβ.</param>
/// <param name="ConductorNpPerM">The metal's part of α.</param>
public readonly record struct LineMode(double Z0, Complex Zc, Complex GammaPerM, double ConductorNpPerM, double Eeff);

public static class CrossSectionBemSolver
{
    private enum FaceRole { Bottom, Top, Sidewall }

    internal sealed record FaceLossEntry(
        string Name,
        Mat<double> DLdn,
        double SigmaSm,
        double ThicknessM,
        RoughnessSpec Roughness,
        bool OneSidedPlane,
        SurfaceFinish? Finish = null)
    {
        /// <summary>Ω per square at ω. Under a finish the roughness counts against the skin depth of what carries the current.</summary>
        public Complex SurfaceImpedance(double omegaRadS)
        {
            if (Finish is null) return Roughness.SurfaceImpedance(SigmaSm, ThicknessM, omegaRadS, OneSidedPlane);
            var z = Finish.Over(RoughnessSpec.Smooth.SurfaceImpedance(SigmaSm, ThicknessM, omegaRadS, OneSidedPlane), omegaRadS);
            return z * Roughness.Factor(omegaRadS * EmConstants.Mu0 / (2 * z.Real * z.Real), omegaRadS);
        }
    }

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

    /// <summary>For numbers and pictures that follow the mouse: several times faster, and within 0.3 % in impedance on ordinary lines.</summary>
    public static EmMeshSettings DraftMeshSettings { get; } = DefaultMeshSettings with
        { EdgeCells = 2, EdgeGrowthRatio = 2, EdgeFractionOfWidth = 0.08, MinCellsAcrossWidth = 4, TruncationTailCells = 6 };

    public static LineFieldSweepResult Solve(
        CrossSectionProblem problem,
        double[] freqsHz,
        EmMeshSettings? meshSettings = null,
        CancellationToken ct = default)
    {
        var fields = Prepare(problem, freqsHz, meshSettings, ct);
        return Evaluate(fields, freqsHz, problem.LengthMeters, problem.ReferenceZ0, ct);
    }

    /// <summary>
    /// The length-independent half of <see cref="Solve"/>: the mesh, [C₀], the [C(f)] knots across
    /// the band of <paramref name="freqsHz"/>, the per-face Wheeler derivatives and the PEEC filaments.
    /// <see cref="Evaluate"/> turns it into a sweep for any length, reference impedance and any
    /// frequency list the fields <see cref="CrossSectionFields.Covers">cover</see>.
    /// </summary>
    public static CrossSectionFields Prepare(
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

        // ── 1. Build 2D boundary mesh (geometry is frequency-independent) ─────────────────────
        double fRef = freqsHz[freqsHz.Length / 2] > 0 ? freqsHz[freqsHz.Length / 2] : 1e9;
        var baseMesh = BuildMesh(problem, settings, fRef, notes);
        var geometric = AssembleGeometric(baseMesh.Segments, problem.BottomGround, problem.TopGround, hasParallelPlanes, ct);

        // ── 2. Air-filled [C₀] and external inductance [L_ext] = µ₀ε₀[C₀]⁻¹ ──────────────────
        var c0 = AirCapacitance(baseMesh, geometric); fills++;
        var lExt = Scale(MulticonductorLine.Invert(c0), EmConstants.Mu0 * EmConstants.Eps0);

        // ── 3. Frequency-dependent [C(f)] (1 solve if constant, log-knot spline if dispersive) ──
        bool anyDispersive = IsDispersive(problem);
        double fMin = freqsHz.Where(f => f > 0).DefaultIfEmpty(1e3).Min();
        double fMax = freqsHz.Where(f => f > 0).DefaultIfEmpty(1e9).Max();

        double[] knotFreqs;
        if (!anyDispersive) knotFreqs = [fRef];
        else if (fMax / Math.Max(fMin, 1.0) < 1.0001) knotFreqs = [fMin];
        else knotFreqs = LogSpace(fMin, fMax, fMax / Math.Max(fMin, 1.0) > 10.0 ? 9 : 5);

        var knotC = SolveKnots(baseMesh, geometric, problem, knotFreqs, anyDispersive,
                               out int knotFills, out int iterativeKnots, ct);
        fills += knotFills;

        var cStatic = InterpolateC(knotFreqs, knotC, fRef);
        double asymmetry = ModalDecomposition.AsymmetryResidual(cStatic);

        // ── 4. Per-face Wheeler ∂[L]/∂n (once, frequency-independent) ─────────────────────────
        var lossFaces = ExtractPerFaceWheeler(problem, baseMesh, lExt, hasParallelPlanes, ref fills, ct);

        // ── 5. DC resistance + optional 2D filamentary PEEC for low-frequency internal impedance ──
        int nSig = problem.SignalConductors.Count;
        var rdc = new Mat<double>(nSig, nSig);
        double minThickness = double.MaxValue;
        double maxWheelerHz = 0.0;

        for (int i = 0; i < nSig; i++)
        {
            double sigma = problem.SignalConductors[i].MeanSigma;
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
                [.. problem.SignalConductors.Select(c => c with { SigmaSm = c.MeanSigma })],
                [.. problem.GroundConductors.Select(c => c with { SigmaSm = c.MeanSigma })],
                problem.BottomGround, problem.TopGround)
            : null;

        // ── 6. Static modal summary (at reference frequency, lossless) ────────────────────────
        var (staticZ0, staticZDiff, staticZOdd, staticZEven, staticEeff) =
            ComputeStaticSummary(cStatic, c0, lExt, nSig);

        notes.Add($"BEM segments: {baseMesh.Segments.Count}; matrix factorisations: {fills}"
                + (iterativeKnots > 0 ? $"; {iterativeKnots} dispersion knot(s) solved iteratively on one factorisation" : "")
                + $"; Green's function: {(hasParallelPlanes ? "exact parallel-plate" : problem.BottomGround is not null ? "exact ground image" : "free space")}.");
        if (peec is not null)
            notes.Add($"2D filamentary PEEC internal impedance active below Wheeler crossover ({maxWheelerHz / 1e6:0.##} MHz).");

        return new CrossSectionFields(
            problem, anyDispersive, fMin, fMax, knotFreqs, knotC, c0, lExt, lossFaces, rdc,
            minThickness, peec, baseMesh.Segments,
            staticZ0, staticZDiff, staticZOdd, staticZEven, staticEeff, asymmetry,
            baseMesh.Segments.Count, fills, iterativeKnots, notes);
    }

    /// <summary>
    /// The length-dependent half of <see cref="Solve"/>: RLGC, modal Z, α_c, α_d and the 2N-port and
    /// mixed-mode S-parameters at every frequency, from fields <see cref="Prepare"/> computed once.
    /// </summary>
    public static LineFieldSweepResult Evaluate(
        CrossSectionFields fields,
        double[] freqsHz,
        double lengthMeters,
        double referenceZ0,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(freqsHz);
        if (freqsHz.Length == 0) throw new ArgumentException("empty");

        var problem = fields.Problem;
        var knotFreqs = fields.KnotFreqs;
        var knotC = fields.KnotC;

        int nSig = problem.SignalConductors.Count;
        int nf = freqsHz.Length;
        int np = 2 * nSig;
        var z0PerPort = Enumerable.Repeat(new Complex(referenceZ0, 0.0), np).ToArray();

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

            var (rMat, lTotal, deltaM) = SeriesAt(fields, omega);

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

                var s2 = SingleLineS(zc, gamma, lengthMeters, z0PerPort);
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
                    eeff, eeff, eeff, rp, lp, gp, cp, ac, ad, atot, atot, deltaM, delay,
                    s2[0, 0], s2[1, 0], s2[0, 0], s2[1, 0], Complex.Zero));
            }
            else
            {
                var (sMat, modeSummary) = MulticonductorPoint(
                    cMat, cReal, lTotal, rMat, gMat, omega, lengthMeters, z0PerPort);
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
                    modeSummary.AlphaEvenDbPerM,
                    deltaM,
                    modeSummary.DelaySPerM,
                    sMat[0, 0],
                    sMat[1, 0],
                    sdd11,
                    sdd21,
                    scc21));
            }
        }

        // Metal that shares a face with other metal leaves the system singular
        if (points.Any(p => !(p.ZMag > 0) || !double.IsFinite(p.ZMag) || !double.IsFinite(p.AlphaTotalDbPerM)))
            throw new CircuitRF.Core.Devices.ParameterRefusalException(CircuitRF.Diagnostics.Diagnostic.Create("line-field.no-answer",
                CircuitRF.Diagnostics.DiagnosticSeverity.Error, "This cross-section has no solution: two conductors touch or nearly touch."));

        // ── Package into standard circuitRF SNP & DataSet ─────────────────────────────────────
        var seSnp = new SNP((double[])freqsHz.Clone(), sMats, MatrixType.S, MatrixFormat.RI, new Complex(referenceZ0, 0.0));
        SNP? mmSnp = mmMats is not null
            ? new SNP((double[])freqsHz.Clone(), mmMats, MatrixType.S, MatrixFormat.RI, new Complex(referenceZ0, 0.0))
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

        return new LineFieldSweepResult(
            points, seSnp, mmSnp, ds, fields.PreviewSegments,
            fields.StaticZ0, fields.StaticZDiff, fields.StaticZOdd, fields.StaticZEven, fields.StaticEeff,
            fields.AsymmetryResidual, fields.BemSegmentCount, fields.BemMatrixFills, fields.Notes)
            { DcS = DcS(fields, lengthMeters, referenceZ0) };
    }

    /// <summary>S at 0 Hz from the resistance the solve settles to at low frequency: S11 = R (R + 2 Z0)⁻¹ and S21 = 2 Z0 (R + 2 Z0)⁻¹.</summary>
    private static Mat<Complex> DcS(CrossSectionFields fields, double lengthMeters, double z0)
    {
        int n = fields.Problem.SignalConductors.Count;
        var sum = Scale(SeriesAt(fields, 2 * Math.PI).R, lengthMeters);   // 1 Hz: far below any skin effect
        for (int i = 0; i < n; i++) sum[i, i] += 2 * z0;
        var inverse = MulticonductorLine.Invert(sum);
        var s = new Mat<Complex>(2 * n, 2 * n);
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                double through = 2 * z0 * inverse[i, j], back = (i == j ? 1 : 0) - through;
                s[2 * i, 2 * j] = s[2 * i + 1, 2 * j + 1] = back;
                s[2 * i, 2 * j + 1] = s[2 * i + 1, 2 * j] = through;
            }
        return s;
    }

    /// <summary>[R] and [L] per metre at ω, the metal's internal impedance included, and the skin depth.</summary>
    private static (Mat<double> R, Mat<double> L, double SkinDepthM) SeriesAt(CrossSectionFields fields, double omega)
    {
        var (lExt, rdc, peec, minThickness) = (fields.LExt, fields.Rdc, fields.Peec, fields.MinThickness);
        int nSig = fields.Problem.SignalConductors.Count;
        double primarySigma = fields.Problem.SignalConductors[0].SigmaSm;

        // High-frequency per-face complex Wheeler impedance (R_w + jω L_int_w).
        var (rWheeler, lIntWheeler) = EvaluateWheelerImpedance(fields.LossFaces, nSig, omega);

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
        return (rMat, lTotal, deltaM);
    }

    /// <summary>
    /// The modes alone at one frequency, for a caller that forms its own network: a pair's even and odd, or one line's mode
    /// twice. At 0 Hz the lossless static line. <see cref="Evaluate"/>'s numbers without its S-parameters.
    /// </summary>
    public static (LineMode Even, LineMode Odd) ModesAt(CrossSectionFields fields, double freqHz)
    {
        ArgumentNullException.ThrowIfNull(fields);
        int n = fields.Problem.SignalConductors.Count;
        bool still = !(freqHz > 0);
        double omega = 2.0 * Math.PI * freqHz;
        var c = InterpolateC(fields.KnotFreqs, fields.KnotC, still ? 1e9 : freqHz);
        var (r, l) = (fields.Rdc, fields.LExt);
        if (!still) (r, l, _) = SeriesAt(fields, omega);
        if (n == 1) { var one = Of(l[0, 0], r[0, 0], c[0, 0]); return (one, one); }
        var inverse = MulticonductorLine.Invert(l);
        return (Pair(+1), Pair(-1));

        LineMode Pair(int sign)
        {
            var (lm, rm, cm) = PairTerms(c, inverse, r, sign);
            return Of(lm, rm, cm);
        }

        LineMode Of(double lm, double rm, Complex cm)
        {
            double z0 = Math.Sqrt(lm / cm.Real), eeff = lm * cm.Real * EmConstants.C0 * EmConstants.C0;
            if (still) return new(z0, z0, Complex.Zero, 0, eeff);
            var series = new Complex(rm, omega * lm);
            var shunt = Complex.ImaginaryOne * omega * cm;
            var gamma = MulticonductorLine.PrincipalSqrt(series * shunt);
            return new(z0, MulticonductorLine.PrincipalSqrt(series / shunt), gamma,
                MulticonductorLine.PrincipalSqrt(series * new Complex(0, omega * cm.Real)).Real,
                Math.Pow(EmConstants.C0 * gamma.Imaginary / omega, 2));
        }
    }

    /// <summary>The two modes of a pair whose strips differ, as <see cref="MulticonductorLine"/> forms them; at 0 Hz lossless, with
    /// no propagation.</summary>
    public static (Mat<double> Ti, IReadOnlyList<double> CurrentScale, Complex[] Zc, Complex[] GammaPerM) GeneralModesAt(CrossSectionFields fields, double freqHz)
    {
        ArgumentNullException.ThrowIfNull(fields);
        bool still = !(freqHz > 0);
        double omega = 2.0 * Math.PI * (still ? 1e9 : freqHz);
        var c = InterpolateC(fields.KnotFreqs, fields.KnotC, still ? 1e9 : freqHz);
        var (r, l) = (new Mat<double>(c.RowCount, c.RowCount), fields.LExt);
        if (still)
        {
            var lossless = new Mat<Complex>(c.RowCount, c.RowCount);
            for (int i = 0; i < c.RowCount; i++)
                for (int j = 0; j < c.RowCount; j++) lossless[i, j] = c[i, j].Real;
            c = lossless;
        }
        else (r, l, _) = SeriesAt(fields, omega);
        var modes = MulticonductorLine.Decompose(c, fields.C0, l);
        var at = MulticonductorLine.EvaluateAt(r, l, c, modes, omega);
        return (modes.Ti, modes.CurrentScale, [.. at.Z.Zip(at.Y, (z, y) => MulticonductorLine.PrincipalSqrt(z / y))],
            [.. at.Z.Zip(at.Y, (z, y) => still ? Complex.Zero : MulticonductorLine.PrincipalSqrt(z * y))]);
    }

    /// <summary>One mode's L, R and complex C per metre from a pair's matrices, <paramref name="sign"/> +1 for even and −1 for odd.</summary>
    private static (double L, double R, Complex C) PairTerms(Mat<Complex> c, Mat<double> inverseL, Mat<double> r, int sign) =>
        (1.0 / (0.5 * (inverseL[0, 0] + inverseL[1, 1]) + sign * 0.5 * (inverseL[0, 1] + inverseL[1, 0])),
         0.5 * (r[0, 0] + r[1, 1]) + sign * 0.5 * (r[0, 1] + r[1, 0]),
         0.5 * (c[0, 0] + c[1, 1]) + sign * 0.5 * (c[0, 1] + c[1, 0]));

    /// <summary>
    /// The lossless impedance at one frequency from [C₀] and [C(f)] alone — two factorisations and
    /// none of the conductor-loss extraction. Z0 for a single line; Zdiff, Zodd and Zeven for a pair.
    /// It differs from the full solve's |Zc| by the internal inductance and R; callers that need the
    /// full answer correct by one full evaluation (see the service's Goal Seek).
    /// </summary>
    public static CrossSectionStaticResult QuickImpedance(
        CrossSectionProblem problem,
        double freqHz,
        EmMeshSettings? meshSettings = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(problem);
        if (problem.SignalConductors.Count == 0) throw new ArgumentException("empty");
        double f = freqHz > 0 ? freqHz : 1e9;
        bool hasParallelPlanes = problem.BottomGround is not null && problem.TopGround is not null;
        var mesh = BuildMesh(problem, meshSettings ?? DefaultMeshSettings, f, []);
        var geometric = AssembleGeometric(mesh.Segments, problem.BottomGround, problem.TopGround, hasParallelPlanes, ct);
        var c0 = AirCapacitance(mesh, geometric);
        var lExt = Scale(MulticonductorLine.Invert(c0), EmConstants.Mu0 * EmConstants.Eps0);
        ct.ThrowIfCancellationRequested();
        var c = SolveKnots(mesh, geometric, problem, [f], IsDispersive(problem), out _, out _, ct)[0];
        var (z0, zDiff, zOdd, zEven, eeff) = ComputeStaticSummary(c, c0, lExt, problem.SignalConductors.Count);
        return new CrossSectionStaticResult(z0, zDiff, zOdd, zEven, eeff, mesh.Segments.Count, 2);
    }

    /// <summary>
    /// The electrostatic potential and |E| on an <paramref name="nx"/> × <paramref name="ny"/> grid over
    /// the given window, from the solved segment charges at <paramref name="freqHz"/>, using the same
    /// kernels the solve used. A single line is driven at 1 V; a pair in its odd mode (+1 V / −1 V).
    /// </summary>
    /// <param name="magnetic">H in place of E, with the current on the metal's surface as it is at RF. A_z is then in proportion to
    /// the potential of the same metal in air, so H is that field turned by 90°, for a current that comes out of the page.</param>
    /// <param name="drive">Each signal conductor's voltage; null for the usual one.</param>
    /// <param name="potential">False leaves <see cref="CrossSectionFieldMap.Potential"/> empty, in a fraction of the time.</param>
    public static CrossSectionFieldMap ComputeFieldMap(
        CrossSectionProblem problem,
        double freqHz,
        double xMin, double xMax, double yMin, double yMax,
        int nx, int ny,
        EmMeshSettings? meshSettings = null,
        CancellationToken ct = default,
        bool magnetic = false,
        IReadOnlyList<double>? drive = null,
        bool potential = true)
    {
        ArgumentNullException.ThrowIfNull(problem);
        if (problem.SignalConductors.Count == 0) throw new ArgumentException("empty");
        if (magnetic) problem = problem with { Slabs = [.. problem.Slabs.Select(s => s with { Material = DispersiveDielectric.Air })], DielectricPolygons = [] };
        nx = Math.Clamp(nx, 2, 1024);
        ny = Math.Clamp(ny, 2, 1024);
        double f = freqHz > 0 ? freqHz : 1e9;
        bool hasParallelPlanes = problem.BottomGround is not null && problem.TopGround is not null;
        double yBot = problem.BottomGround?.Y ?? 0.0;
        double yTop = problem.TopGround?.Y ?? 0.0;
        var singlePlane = !hasParallelPlanes && (problem.BottomGround ?? problem.TopGround) is { } one ? new EmGroundPlane(one.Y, one.SigmaSm) : null;

        var mesh = BuildMesh(problem, meshSettings ?? DefaultMeshSettings, f, []);
        var segs = mesh.Segments;
        int n = segs.Count;
        var geometric = AssembleGeometric(segs, problem.BottomGround, problem.TopGround, hasParallelPlanes, ct);
        var lu = BuildSystem(geometric, segs).Lu();

        int m = mesh.SignalCount;
        var volts = new double[m];
        volts[0] = 1.0;
        if (m >= 2) volts[1] = -1.0;
        if (drive is not null) for (int i = 0; i < m; i++) volts[i] = drive[i];
        var rhs = new Vec<Complex>(n);
        for (int i = 0; i < n; i++)
            if (segs[i].Kind == EmSegmentKind.Conductor && segs[i].ConductorIndex < m)
                rhs[i] = volts[segs[i].ConductorIndex];
        var sol = new Vec<Complex>(n);
        lu.Solve(rhs, sol);
        var q = new double[n];
        for (int i = 0; i < n; i++) q[i] = sol[i].Real;

        var kernel = new FieldMapKernel(segs, q, singlePlane, yBot, yTop, hasParallelPlanes);
        double[] pot = potential ? new double[nx * ny] : [];
        var emag = new double[nx * ny];
        var (fx, fy) = (new double[nx * ny], new double[nx * ny]);
        var inMetal = new bool[nx * ny];
        var metals = problem.SignalConductors.Concat(problem.GroundConductors)
            .Select(c => (c.Outline, Box: Polygon2D.Bounds(c.Outline))).ToArray();
        double onEdge = 1e-6 * Math.Min(xMax - xMin, yMax - yMin) / Math.Max(nx, ny);
        bool Metal(EmPoint p) => metals.Any(c =>
            p.X >= c.Box.Item1 - onEdge && p.X <= c.Box.Item3 + onEdge && p.Y >= c.Box.Item2 - onEdge && p.Y <= c.Box.Item4 + onEdge
            && (PointInPolygon(c.Outline, p)
                || Enumerable.Range(0, c.Outline.Count).Any(i => DistanceToSegment(p, c.Outline[i], c.Outline[(i + 1) % c.Outline.Count]) <= onEdge)));
        Parallel.For(0, ny, new ParallelOptions { CancellationToken = ct }, row =>
        {
            double y = ny == 1 ? yMin : yMin + (yMax - yMin) * row / (ny - 1);
            for (int col = 0; col < nx; col++)
            {
                double x = nx == 1 ? xMin : xMin + (xMax - xMin) * col / (nx - 1);
                var p = new EmPoint(x, y);
                double phi = 0.0, ex = 0.0, ey = 0.0;
                bool outside = hasParallelPlanes ? y <= yBot || y >= yTop : singlePlane is not null && (problem.TopGround is null ? y <= singlePlane.Y : y >= singlePlane.Y);
                if (!outside)
                {
                    (ex, ey) = kernel.FieldAt(x, y);
                    for (int j = 0; potential && j < n; j++)
                        phi += q[j] * (hasParallelPlanes ? ParallelPlateGreen2D.Potential(segs[j].A, segs[j].B, p, yBot, yTop)
                                                         : Kernel2D.PotentialWithImage(segs[j].A, segs[j].B, p, singlePlane));
                }
                int k = row * nx + col;
                if (potential) pot[k] = phi;
                inMetal[k] = outside || Metal(p);
                double e = Math.Sqrt(ex * ex + ey * ey);
                if (!double.IsFinite(e)) continue;
                emag[k] = e;
                (fx[k], fy[k]) = magnetic ? (-ey, ex) : (ex, ey);
            }
        });

        // A grid point that lands on a charged segment reads the log singularity; colour by a high
        // percentile so one such point does not wash the whole map out.
        var sorted = emag.Where(double.IsFinite).OrderBy(v => v).ToArray();
        double eScale = sorted.Length == 0 ? 1.0 : Math.Max(sorted[(int)Math.Floor(0.985 * (sorted.Length - 1))], 1e-30);

        string excitation = drive is not null ? string.Join(", ", volts.Select(v => v.ToString(System.Globalization.CultureInfo.InvariantCulture) + " V")) : m >= 2 ? "odd mode, +1 V / −1 V" : "1 V on the signal";
        return new CrossSectionFieldMap(xMin, xMax, yMin, yMax, nx, ny, pot, emag, inMetal, eScale, volts.Max(), volts.Min(), excitation)
            { Fx = fx, Fy = fy, Magnetic = magnetic };
    }

    private static bool IsDispersive(CrossSectionProblem problem) =>
        problem.Slabs.Any(s => s.Material.IsFrequencyDependent)
        || problem.DielectricPolygons.Any(p => p.Material.IsFrequencyDependent);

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
            if (dyTop > tol) hRef = Math.Min(hRef, dyTop);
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
        // With no ground below, the board's underside is an interface to air like its top. Left out, the lowest slab
        // continues downwards without end.
        if (problem.BottomGround is null && problem.Slabs.Count > 0 && double.IsFinite(problem.Slabs[0].YBottom)
            && !(problem.TopGround is { } roof && Math.Abs(problem.Slabs[0].YBottom - roof.Y) <= tol))
            interfaceYs.Insert(0, problem.Slabs[0].YBottom);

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
        // Between two planes the field dies away over their distance, however close one of them is to the metal
        if (problem is { BottomGround: { } under, TopGround: { } over }) truncation = Math.Max(truncation, Math.Min(4 * (over.Y - under.Y), settings.TruncationHeights * (y0 - under.Y)));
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

    private static double DistanceToSegment(EmPoint p, EmPoint a, EmPoint b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy;
        double t = l2 > 0 ? Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / l2, 0, 1) : 0;
        return Math.Sqrt(Math.Pow(p.X - a.X - t * dx, 2) + Math.Pow(p.Y - a.Y - t * dy, 2));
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

    // ── BEM linear system (single image, parallel plates, V=0 grounds) ────────────────────────
    //
    // The influence coefficients depend on geometry only: a conductor row holds potential
    // coefficients, an interface row the normal field. Only the interface contrast K_i(f) and the
    // conductor-side ε change with frequency, so the geometric matrix is assembled ONCE per mesh and
    // every knot's system is rebuilt from it by scaling interface rows.

    private static double[] AssembleGeometric(
        IReadOnlyList<EmSegment> segs,
        CrossSectionPlane? bottomGround,
        CrossSectionPlane? topGround,
        bool hasParallelPlanes,
        CancellationToken ct)
    {
        int n = segs.Count;
        var g = new double[n * n];
        // One plane, under the line or over it: its image is the same
        EmGroundPlane? singlePlane = !hasParallelPlanes && (bottomGround ?? topGround) is { } one ? new EmGroundPlane(one.Y, one.SigmaSm) : null;
        double yBot = bottomGround?.Y ?? 0.0;
        double yTop = topGround?.Y ?? 0.0;

        Parallel.For(0, n, new ParallelOptions { CancellationToken = ct }, i =>
        {
            var si = segs[i];
            var mid = si.Mid;
            int row = i * n;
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
                    g[row + j] = p;
                }
            }
            else
            {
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
                    g[row + j] = e.Dot(si.Normal);
                }
            }
        });
        return g;
    }

    /// <summary>The interface-row scale −2ε₀K_i, or zero on a conductor row.</summary>
    private static Complex[] InterfaceScale(IReadOnlyList<EmSegment> segs)
    {
        var k2 = new Complex[segs.Count];
        for (int i = 0; i < segs.Count; i++)
            if (segs[i].Kind != EmSegmentKind.Conductor) k2[i] = -2.0 * EmConstants.Eps0 * segs[i].K;
        return k2;
    }

    private static Mat<Complex> BuildSystem(double[] g, IReadOnlyList<EmSegment> segs)
    {
        int n = segs.Count;
        var k2 = InterfaceScale(segs);
        var a = new Mat<Complex>(n, n);
        for (int i = 0; i < n; i++)
        {
            int row = i * n;
            if (segs[i].Kind == EmSegmentKind.Conductor)
                for (int j = 0; j < n; j++) a[i, j] = g[row + j];
            else
            {
                for (int j = 0; j < n; j++) a[i, j] = k2[i] * g[row + j];
                a[i, i] += Complex.One;
            }
        }
        return a;
    }

    private static Vec<Complex> ExcitationRhs(IReadOnlyList<EmSegment> segs, int excited)
    {
        var rhs = new Vec<Complex>(segs.Count);
        for (int i = 0; i < segs.Count; i++)
            if (segs[i].Kind == EmSegmentKind.Conductor && segs[i].ConductorIndex == excited)
                rhs[i] = Complex.One;
        return rhs;
    }

    /// <summary>Signal conductors are 0..m−1; grounded conductors stay at V = 0 on every RHS.</summary>
    private static void AccumulateC(IReadOnlyList<EmSegment> segs, int m, int excited, Vec<Complex> sigma, Mat<Complex> c)
    {
        for (int i = 0; i < segs.Count; i++)
        {
            var si = segs[i];
            if (si.Kind != EmSegmentKind.Conductor || si.ConductorIndex >= m) continue;
            c[si.ConductorIndex, excited] += si.EpsOutside * sigma[i] * si.Length;
        }
    }

    private static Mat<Complex> SolveDirect(double[] g, IReadOnlyList<EmSegment> segs, int m)
    {
        var lu = BuildSystem(g, segs).Lu();
        var c = new Mat<Complex>(m, m);
        for (int excited = 0; excited < m; excited++)
            AccumulateC(segs, m, excited, lu.Solve(ExcitationRhs(segs, excited)), c);
        return c;
    }

    /// <summary>
    /// [C] of a conductor-only mesh with ε = 1 outside (air [C₀], Wheeler recessions): the system is
    /// real, so it takes a real factorisation at roughly half the cost of the complex one.
    /// </summary>
    private static Mat<double> SolveConductorOnlyReal(double[] g, int[] rows, IReadOnlyList<EmSegment> segs, int m)
    {
        int n = rows.Length;
        int stride = (int)Math.Round(Math.Sqrt(g.Length));
        var a = new Mat<double>(n, n);
        for (int i = 0; i < n; i++)
        {
            int row = rows[i] * stride;
            for (int j = 0; j < n; j++) a[i, j] = g[row + rows[j]];
        }
        var lu = a.Lu();
        var c = new Mat<double>(m, m);
        for (int excited = 0; excited < m; excited++)
        {
            var rhs = new Vec<double>(n);
            for (int i = 0; i < n; i++)
                if (segs[rows[i]].ConductorIndex == excited) rhs[i] = 1.0;
            var sigma = lu.Solve(rhs);
            for (int i = 0; i < n; i++)
            {
                var si = segs[rows[i]];
                if (si.ConductorIndex < m) c[si.ConductorIndex, excited] += sigma[i] * si.Length;
            }
        }
        return c;
    }

    /// <summary>Air-filled [C₀]: the conductor rows and columns of the dielectric mesh's own geometric matrix.</summary>
    private static Mat<double> AirCapacitance(CrossSectionMesh mesh, double[] g)
    {
        var rows = Enumerable.Range(0, mesh.Segments.Count)
                             .Where(i => mesh.Segments[i].Kind == EmSegmentKind.Conductor).ToArray();
        return SolveConductorOnlyReal(g, rows, mesh.Segments, mesh.SignalCount);
    }

    /// <summary>
    /// [C(f)] at every knot. One direct factorisation at the middle knot; every other knot is solved by
    /// GMRES preconditioned with it, since the knots differ only by the dielectric contrast and that
    /// factorisation is an excellent approximate inverse. A knot GMRES does not converge on falls back
    /// to its own direct factorisation, so the answer never depends on the iteration converging.
    /// </summary>
    private static Mat<Complex>[] SolveKnots(
        CrossSectionMesh baseMesh,
        double[] g,
        CrossSectionProblem problem,
        double[] knotFreqs,
        bool rematerialize,
        out int fills,
        out int iterative,
        CancellationToken ct)
    {
        int nk = knotFreqs.Length;
        int m = baseMesh.SignalCount;
        var meshes = new CrossSectionMesh[nk];
        for (int k = 0; k < nk; k++)
            meshes[k] = rematerialize ? ReMaterializeMesh(baseMesh, problem, knotFreqs[k]) : baseMesh;

        var result = new Mat<Complex>[nk];
        int k0 = nk / 2;
        var lu0 = BuildSystem(g, meshes[k0].Segments).Lu();
        var luLock = new object();
        Vec<Complex> Precondition(Vec<Complex> v)
        {
            var dst = new Vec<Complex>(v.Count);
            lock (luLock) lu0.Solve(v, dst);
            return dst;
        }

        result[k0] = new Mat<Complex>(m, m);
        for (int excited = 0; excited < m; excited++)
            AccumulateC(meshes[k0].Segments, m, excited, Precondition(ExcitationRhs(meshes[k0].Segments, excited)), result[k0]);

        int directFills = 1, iterated = 0;
        Parallel.For(0, nk, new ParallelOptions { CancellationToken = ct }, k =>
        {
            if (k == k0) return;
            var segs = meshes[k].Segments;
            var k2 = InterfaceScale(segs);
            var c = new Mat<Complex>(m, m);
            for (int excited = 0; excited < m; excited++)
            {
                if (!TryGmres(g, segs, k2, Precondition, ExcitationRhs(segs, excited), out var sigma))
                {
                    result[k] = SolveDirect(g, segs, m);
                    Interlocked.Increment(ref directFills);
                    return;
                }
                AccumulateC(segs, m, excited, sigma, c);
            }
            result[k] = c;
            Interlocked.Increment(ref iterated);
        });

        fills = directFills;
        iterative = iterated;
        return result;
    }

    private static void MultiplySystem(double[] g, IReadOnlyList<EmSegment> segs, Complex[] k2, Complex[] x, Complex[] y)
    {
        int n = x.Length;
        for (int i = 0; i < n; i++)
        {
            int row = i * n;
            double re = 0.0, im = 0.0;
            for (int j = 0; j < n; j++)
            {
                double a = g[row + j];
                re += a * x[j].Real;
                im += a * x[j].Imaginary;
            }
            var s = new Complex(re, im);
            y[i] = segs[i].Kind == EmSegmentKind.Conductor ? s : k2[i] * s + x[i];
        }
    }

    /// <summary>
    /// Left-preconditioned restarted GMRES. Convergence is judged on the PRECONDITIONED residual,
    /// which is in charge units: conductor rows (volts × ~10¹¹) and interface rows (charge) differ by
    /// many orders of magnitude, and an unpreconditioned residual would ignore the interface rows.
    /// </summary>
    internal static bool TryGmres(
        double[] g,
        IReadOnlyList<EmSegment> segs,
        Complex[] k2,
        Func<Vec<Complex>, Vec<Complex>> precondition,
        Vec<Complex> b,
        out Vec<Complex> solution,
        double tolerance = 1e-11,
        int restart = 30,
        int maxIterations = 120)
    {
        int n = b.Count;
        var tmp = new Complex[n];
        var av = new Complex[n];

        Complex[] Apply(Complex[] v)
        {
            MultiplySystem(g, segs, k2, v, av);
            var vec = new Vec<Complex>(n);
            for (int i = 0; i < n; i++) vec[i] = av[i];
            var r = precondition(vec);
            var w = new Complex[n];
            for (int i = 0; i < n; i++) w[i] = r[i];
            return w;
        }

        static double Norm(Complex[] v)
        {
            double s = 0.0;
            foreach (var c in v) s += c.Real * c.Real + c.Imaginary * c.Imaginary;
            return Math.Sqrt(s);
        }

        var mb = precondition(b);
        var x = new Complex[n];
        for (int i = 0; i < n; i++) x[i] = mb[i];
        double bNorm = 0.0;
        for (int i = 0; i < n; i++) bNorm += mb[i].Real * mb[i].Real + mb[i].Imaginary * mb[i].Imaginary;
        bNorm = Math.Sqrt(bNorm);
        solution = mb;
        if (bNorm == 0.0) return true;

        int iterations = 0;
        while (iterations < maxIterations)
        {
            // r = M⁻¹b − M⁻¹A x
            var max = Apply(x);
            var r = new Complex[n];
            for (int i = 0; i < n; i++) r[i] = mb[i] - max[i];
            double beta = Norm(r);
            if (beta <= tolerance * bNorm) break;

            var basis = new List<Complex[]>(restart + 1);
            var h = new Complex[restart + 1, restart];
            var cs = new double[restart];
            var sn = new Complex[restart];
            var gv = new Complex[restart + 1];
            gv[0] = beta;
            var v0 = new Complex[n];
            for (int i = 0; i < n; i++) v0[i] = r[i] / beta;
            basis.Add(v0);

            int used = 0;
            bool converged = false;
            for (int j = 0; j < restart && iterations < maxIterations; j++, iterations++)
            {
                var w = Apply(basis[j]);
                for (int i = 0; i <= j; i++)
                {
                    Complex dot = Complex.Zero;
                    var vi = basis[i];
                    for (int t = 0; t < n; t++) dot += Complex.Conjugate(vi[t]) * w[t];
                    h[i, j] = dot;
                    for (int t = 0; t < n; t++) w[t] -= dot * vi[t];
                }
                double hn = Norm(w);
                h[j + 1, j] = hn;

                for (int i = 0; i < j; i++)
                {
                    var hi = h[i, j];
                    var hi1 = h[i + 1, j];
                    h[i, j] = cs[i] * hi + sn[i] * hi1;
                    h[i + 1, j] = -Complex.Conjugate(sn[i]) * hi + cs[i] * hi1;
                }
                var a = h[j, j];
                double den = Math.Sqrt(a.Magnitude * a.Magnitude + hn * hn);
                if (den == 0.0) { used = j; converged = true; break; }
                if (a.Magnitude == 0.0) { cs[j] = 0.0; sn[j] = Complex.One; }
                else { cs[j] = a.Magnitude / den; sn[j] = a / a.Magnitude * hn / den; }
                h[j, j] = cs[j] * a + sn[j] * hn;
                h[j + 1, j] = Complex.Zero;
                gv[j + 1] = -Complex.Conjugate(sn[j]) * gv[j];
                gv[j] = cs[j] * gv[j];
                used = j + 1;

                if (gv[j + 1].Magnitude <= tolerance * bNorm || hn == 0.0) { converged = true; iterations++; break; }
                var next = new Complex[n];
                for (int t = 0; t < n; t++) next[t] = w[t] / hn;
                basis.Add(next);
            }

            var y = new Complex[used];
            for (int i = used - 1; i >= 0; i--)
            {
                var s = gv[i];
                for (int k = i + 1; k < used; k++) s -= h[i, k] * y[k];
                y[i] = s / h[i, i];
            }
            for (int i = 0; i < used; i++)
            {
                var vi = basis[i];
                for (int t = 0; t < n; t++) x[t] += y[i] * vi[t];
            }
            if (converged) break;
        }

        // Verify on the true preconditioned residual rather than trusting the recurrence.
        var check = Apply(x);
        for (int i = 0; i < n; i++) tmp[i] = mb[i] - check[i];
        var outVec = new Vec<Complex>(n);
        for (int i = 0; i < n; i++) outVec[i] = x[i];
        solution = outVec;
        return Norm(tmp) <= 10.0 * tolerance * bNorm;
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
        var jobs = new List<Func<FaceLossEntry>>();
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

            if (rough.IsUniform && cond.Finish is null)
            {
                var rec = new List<IReadOnlyList<EmPoint>>(allOutlines);
                rec[k] = OffsetPolygonFaces(allOutlines[k], delta, null);
                jobs.Add(() => { var dLdn = ComputeRecessedDerivative(rec, baseMesh, problem.BottomGround, problem.TopGround,
                                                     hasParallelPlanes, lExt, delta);
                return new FaceLossEntry($"conductor:{cond.Name}", dLdn, cond.SigmaSm, tCond, rough.Bottom, false); });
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
                    jobs.Add(() => { var dLdn = ComputeRecessedDerivative(rec, baseMesh, problem.BottomGround, problem.TopGround,
                                                         hasParallelPlanes, lExt, delta);
                    return new FaceLossEntry($"conductor:{cond.Name}:{suffix}", dLdn, cond.SigmaSm, tCond, rSpec, false,
                                             role == FaceRole.Bottom ? null : cond.Finish); });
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

            foreach (FaceRole? role in gc.Finish is null ? new FaceRole?[] { null } : [FaceRole.Bottom, FaceRole.Top, FaceRole.Sidewall])
            {
                var rec = new List<IReadOnlyList<EmPoint>>(allOutlines);
                rec[idx] = OffsetPolygonFaces(allOutlines[idx], delta, role);
                jobs.Add(() => { var dLdn = ComputeRecessedDerivative(rec, baseMesh, problem.BottomGround, problem.TopGround,
                                                     hasParallelPlanes, lExt, delta);
                return new FaceLossEntry($"ground:{gc.Name}", dLdn, gc.SigmaSm, tGnd, gc.EffectiveRoughness.Top, false,
                                         role == FaceRole.Bottom ? null : gc.Finish); });
            }
        }

        // (c) Bottom infinite ground plane (move DOWN by delta).
        if (problem.BottomGround is { } bg && bg.SigmaSm > 0 && !double.IsPositiveInfinity(bg.SigmaSm))
        {
            var shiftedBot = bg with { Y = bg.Y - delta };
            jobs.Add(() => { var dLdn = ComputeRecessedDerivative(allOutlines, baseMesh, shiftedBot, problem.TopGround,
                                                 hasParallelPlanes, lExt, delta);
            return new FaceLossEntry("ground:bottom", dLdn, bg.SigmaSm, bg.ThicknessM, bg.EffectiveRoughness, true); });
        }

        // (d) Top infinite ground plane (move UP by delta).
        if (problem.TopGround is { } tg && tg.SigmaSm > 0 && !double.IsPositiveInfinity(tg.SigmaSm))
        {
            var shiftedTop = tg with { Y = tg.Y + delta };
            jobs.Add(() => { var dLdn = ComputeRecessedDerivative(allOutlines, baseMesh, problem.BottomGround, shiftedTop,
                                                 hasParallelPlanes, lExt, delta);
            return new FaceLossEntry("ground:top", dLdn, tg.SigmaSm, tg.ThicknessM, tg.EffectiveRoughness, true); });
        }

        // Each recession is an independent conductor-only solve.
        var faces = new FaceLossEntry[jobs.Count];
        Parallel.For(0, jobs.Count, new ParallelOptions { CancellationToken = ct }, i => faces[i] = jobs[i]());
        fills += jobs.Count;
        return [.. faces];
    }

    private static Mat<double> ComputeRecessedDerivative(
        IReadOnlyList<IReadOnlyList<EmPoint>> outlines,
        CrossSectionMesh baseMesh,
        CrossSectionPlane? bottomGround,
        CrossSectionPlane? topGround,
        bool hasParallelPlanes,
        Mat<double> lBase,
        double delta)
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

        var g = AssembleGeometric(segs, bottomGround, topGround, hasParallelPlanes, CancellationToken.None);
        var recC0 = SolveConductorOnlyReal(g, Enumerable.Range(0, segs.Count).ToArray(), segs, baseMesh.SignalCount);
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
            Complex zs = f.SurfaceImpedance(omegaRadS);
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
        double  AlphaEvenDbPerM,
        double  DelaySPerM);

    private static (Mat<Complex> SMat, ModalSummary Summary) MulticonductorPoint(
        Mat<Complex> cMat, Mat<double> cReal, Mat<double> lMat, Mat<double> rMat, Mat<double> gMat,
        double omega, double lengthM, Complex[] z0PerPort)
    {
        int n = cReal.RowCount;
        var cSym = SymmetrizeReal(cReal);
        var lSym = SymmetrizeReal(lMat);
        var rSym = SymmetrizeReal(rMat);
        if (n > 2) return (ChainS(rSym, lSym, cMat, omega, lengthM, z0PerPort[0].Real), PairSummary(cMat, lSym, rSym, omega));

        // Reuse RfCore.MulticonductorLine's exact GEVD & Route-A modal evaluation so Zc/Gamma/Block
        // share one normalization with RlgcToSparams.
        var modes = MulticonductorLine.Decompose(cMat, cSym, lSym, 0.0);
        var pt = MulticonductorLine.EvaluateAt(rSym, lSym, cMat, modes, omega);

        var xSelf = new Complex[n];
        var xCross = new Complex[n];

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

        return (sMat, PairSummary(cMat, lSym, rSym, omega));
    }

    /// <summary>
    /// S of any number of conductors with nothing left out. Lossless modes, which <see cref="MulticonductorPoint"/> uses for a pair, are
    /// arbitrary where they travel alike (any lines between two planes), and the loss that couples them would be dropped. The chain matrix
    /// of a short piece is its series, squared up to the length.
    /// </summary>
    internal static Mat<Complex> ChainS(Mat<double> r, Mat<double> l, Mat<Complex> c, double omega, double lengthM, double z0)
    {
        int n = r.RowCount;
        var (z, y, one) = (new Mat<Complex>(n, n), new Mat<Complex>(n, n), new Mat<Complex>(n, n));
        double size = 0;
        for (int i = 0; i < n; i++)
        {
            one[i, i] = 1;
            for (int j = 0; j < n; j++)
            {
                z[i, j] = new Complex(r[i, j], omega * l[i, j]) / z0;
                y[i, j] = Complex.ImaginaryOne * omega * 0.5 * (c[i, j] + c[j, i]) * z0;
                size = Math.Max(size, n * Math.Max(z[i, j].Magnitude, y[i, j].Magnitude));
            }
        }
        int halvings = Math.Max(0, (int)Math.Ceiling(Math.Log2(size * lengthM / 0.01)));
        double piece = lengthM / Math.Pow(2, halvings);
        var (series, shunt) = (z * (Complex)piece, y * (Complex)piece);
        var (zy, yz) = (series * shunt, shunt * series);
        // cosh and sinh to the sixth order in 0.01
        var a = one + zy * (Complex)0.5 + zy * zy * (Complex)(1.0 / 24);
        var d = one + yz * (Complex)0.5 + yz * yz * (Complex)(1.0 / 24);
        var b = series + zy * series * (Complex)(1.0 / 6) + zy * zy * series * (Complex)(1.0 / 120);
        var g = shunt + yz * shunt * (Complex)(1.0 / 6) + yz * yz * shunt * (Complex)(1.0 / 120);
        for (int i = 0; i < halvings; i++) (a, b, g, d) = (a * a + b * g, a * b + b * d, g * a + d * g, g * b + d * d);

        var inverse = (a + b + g + d).Inverse();
        var (through, back) = (inverse * (Complex)2, inverse * (b + d - a - g));
        var s = new Mat<Complex>(2 * n, 2 * n);
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                // A uniform line is reciprocal and the same from either end
                s[2 * i, 2 * j] = s[2 * i + 1, 2 * j + 1] = 0.5 * (back[i, j] + back[j, i]);
                s[2 * i, 2 * j + 1] = s[2 * i + 1, 2 * j] = 0.5 * (through[i, j] + through[j, i]);
            }
        return s;
    }

    /// <summary>
    /// A pair's even and odd modes. Strips that are not alike (one over the other on an open board) have no even and odd mode;
    /// they are described by the symmetric average, as <see cref="CircuitRF.Core.Devices.Coupled.BroadsideCoupledPair"/>
    /// describes them: the two strips' own terms of [C] and [L]⁻¹ are replaced by their mean. Strips that are alike are unchanged.
    /// </summary>
    private static ModalSummary PairSummary(Mat<Complex> c, Mat<double> l, Mat<double> r, double omega)
    {
        var inverse = MulticonductorLine.Invert(l);
        (Complex Z, Complex Gamma, double R, double L, Complex C, double Conductor, double Dielectric, double Total, double Eeff, double Delay) Mode(int sign)
        {
            var (lm, rm, cm) = PairTerms(c, inverse, r, sign);
            var series = new Complex(rm, omega * lm);
            var shunt = Complex.ImaginaryOne * omega * cm;
            var gamma = MulticonductorLine.PrincipalSqrt(series * shunt);
            double velocity = omega > 0 && gamma.Imaginary > 0 ? omega / gamma.Imaginary : EmConstants.C0;
            return (shunt == Complex.Zero ? Complex.Zero : MulticonductorLine.PrincipalSqrt(series / shunt), gamma, rm, lm, cm,
                MulticonductorLine.PrincipalSqrt(series * new Complex(0, omega * cm.Real)).Real * RlgcToSparams.NeperToDb,
                MulticonductorLine.PrincipalSqrt(new Complex(0, omega * lm) * shunt).Real * RlgcToSparams.NeperToDb,
                gamma.Real * RlgcToSparams.NeperToDb,
                Math.Pow(EmConstants.C0 / Math.Max(velocity, 1.0), 2.0), 1.0 / Math.Max(velocity, 1.0));
        }

        var (even, odd) = (Mode(+1), Mode(-1));
        return new ModalSummary(2.0 * odd.Z, odd.Gamma, 2.0 * odd.Z.Magnitude, odd.Z.Magnitude, even.Z.Magnitude, 0.5 * even.Z.Magnitude,
            odd.Eeff, even.Eeff, 2.0 * odd.R, 2.0 * odd.L, -0.5 * omega * odd.C.Imaginary, 0.5 * odd.C.Real,
            odd.Conductor, odd.Dielectric, odd.Total, even.Total, odd.Delay);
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

        // A pair takes its strips' symmetric average, as ModesAt does. In one dielectric throughout the two modes are equally fast, so an
        // eigenvector basis is arbitrary there and gave odd and even numbers that belonged to neither.
        if (nSig == 2)
        {
            var (inverse, none) = (MulticonductorLine.Invert(lExt), new Mat<double>(2, 2));
            var (le, _, ce) = PairTerms(cComplex, inverse, none, +1);
            var (lo, _, co) = PairTerms(cComplex, inverse, none, -1);
            double odd = Math.Sqrt(lo / co.Real), even = Math.Sqrt(le / ce.Real);
            return (2.0 * odd, 2.0 * odd, odd, even, lo * co.Real * EmConstants.C0 * EmConstants.C0);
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
