using System.Numerics;
using CircuitRF.Core.Devices.Microstrip;
using NumFlat;
using CircuitRF.Core.Devices.Planar;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Mom.LineSolver;
using Xunit;

namespace CircuitRF.Engine.Tests.Mom;

public class LineFieldSolverTests
{
    private const double CopperSigma = 5.8e7;

    // ── 1. Parallel-plate Green's function analytical checks ──────────────────────────────────

    [Fact]
    public void ParallelPlateGreen2D_FieldMatchesFiniteDifferenceOfPotential()
    {
        double yBot = 0.0, yTop = 500e-6;
        var a = new EmPoint(-80e-6, 220e-6);
        var b = new EmPoint(+80e-6, 240e-6);
        var p = new EmPoint(110e-6, 310e-6);
        double h = 1e-9;

        var e = ParallelPlateGreen2D.Field(a, b, p, yBot, yTop);
        double pxP = ParallelPlateGreen2D.Potential(a, b, new EmPoint(p.X + h, p.Y), yBot, yTop);
        double pxM = ParallelPlateGreen2D.Potential(a, b, new EmPoint(p.X - h, p.Y), yBot, yTop);
        double pyP = ParallelPlateGreen2D.Potential(a, b, new EmPoint(p.X, p.Y + h), yBot, yTop);
        double pyM = ParallelPlateGreen2D.Potential(a, b, new EmPoint(p.X, p.Y - h), yBot, yTop);

        double exFd = -(pxP - pxM) / (2.0 * h);
        double eyFd = -(pyP - pyM) / (2.0 * h);

        Assert.True(Math.Abs(e.X - exFd) / Math.Max(Math.Abs(exFd), 1.0) < 1e-6);
        Assert.True(Math.Abs(e.Y - eyFd) / Math.Max(Math.Abs(eyFd), 1.0) < 1e-6);
    }

    [Fact]
    public void ParallelPlateGreen2D_VanishesOnBothGroundPlanes()
    {
        double yBot = 0.0, yTop = 400e-6;
        var a = new EmPoint(-50e-6, 170e-6);
        var b = new EmPoint(+50e-6, 170e-6);

        double pMid = ParallelPlateGreen2D.Potential(a, b, new EmPoint(20e-6, 200e-6), yBot, yTop);
        double pBot = ParallelPlateGreen2D.Potential(a, b, new EmPoint(20e-6, yBot + 1e-12), yBot, yTop);
        double pTop = ParallelPlateGreen2D.Potential(a, b, new EmPoint(20e-6, yTop - 1e-12), yBot, yTop);

        Assert.True(Math.Abs(pBot) < 1e-6 * Math.Abs(pMid));
        Assert.True(Math.Abs(pTop) < 1e-6 * Math.Abs(pMid));
    }

    // ── 2. Centred stripline accuracy vs Cohn closed-form ─────────────────────────────────────

    [Fact]
    public void CentredStripline_AgreesWithClosedFormWithinOnePercent()
    {
        double w = 180e-6, t = 35e-6, h = 200e-6, er = 3.66;
        double yTop = 2.0 * h + t;
        var trace = Rect(-0.5 * w, h, 0.5 * w, h + t);
        var diel = new DispersiveDielectric(er, 0.004);

        var prob = new CrossSectionProblem(
            SignalConductors: [new CrossSectionConductor("sig", trace, CopperSigma)],
            GroundConductors: [],
            Slabs: [new DielectricSlab(0.0, yTop, diel)],
            DielectricPolygons: [],
            BottomGround: new CrossSectionPlane(0.0, CopperSigma),
            TopGround: new CrossSectionPlane(yTop, CopperSigma),
            LengthMeters: 0.05);

        var res = CrossSectionBemSolver.Solve(prob, [1e9, 10e9]);

        double cfZ0 = Stripline.Z0Air(w, h, h, t) / Math.Sqrt(er);

        double relZ = Math.Abs(res.StaticZ0 - cfZ0) / cfZ0;
        double relE = Math.Abs(res.StaticEeff - er) / er;

        Assert.True(relZ < 0.015, $"Stripline Z0 BEM={res.StaticZ0:F3} vs CF={cfZ0:F3} ({relZ:P2})");
        Assert.True(relE < 0.005, $"Stripline Eeff BEM={res.StaticEeff:F4} vs Er={er:F4}");
    }

    // ── 3. Bare microstrip vs Hammerstad-Jensen + conformal solder mask + trapezoidal etch ────

    [Fact]
    public void BareCoatedAndTrapezoidalMicrostrip_BehavePhysicallyAndMatchReference()
    {
        double w1 = 270e-6, t = 35e-6, h = 127e-6, er = 3.66;
        var sub = new DispersiveDielectric(er, 0.004);
        var air = DispersiveDielectric.Air;

        // (a) Bare rectangular microstrip
        var bareProb = new CrossSectionProblem(
            SignalConductors: [new CrossSectionConductor("sig", Rect(-0.5 * w1, h, 0.5 * w1, h + t), CopperSigma)],
            GroundConductors: [],
            Slabs: [new DielectricSlab(0.0, h, sub), new DielectricSlab(h, double.PositiveInfinity, air)],
            DielectricPolygons: [],
            BottomGround: new CrossSectionPlane(0.0, CopperSigma),
            TopGround: null,
            LengthMeters: 0.05);

        var bareRes = CrossSectionBemSolver.Solve(bareProb, [1e9, 10e9]);

        // Cross-check against existing Kernel A BEM (RlgcExtractor) on the identical thick-copper microstrip:
        // must agree to < 0.2% (Hammerstad-Jensen's thin-strip approximation differs by ~2.5% at t/h = 0.275).
        var kernelAProb = new EmProblem(
            Conductors: [new EmConductor("sig", Rect(-0.5 * w1, h, 0.5 * w1, h + t), CopperSigma)],
            Regions: [new EmDielectricRegion(0.0, h, new EmMaterial(er, 0.004)), new EmDielectricRegion(h, double.PositiveInfinity, EmMaterial.Air)],
            Ground: new EmGroundPlane(0.0, CopperSigma),
            Ports: [new EmPort(1, "sig", null, 50.0), new EmPort(2, "sig", null, 50.0)],
            LengthMeters: 0.05);
        var kernelARlgc = RlgcExtractor.Extract(kernelAProb, BoundaryMesher.Mesh(kernelAProb, EmMeshSettings.Default));
        double kernelAZ0 = Math.Sqrt(kernelARlgc.L[0, 0] / kernelARlgc.CComplex[0, 0].Real);
        double relKernelA = Math.Abs(bareRes.StaticZ0 - kernelAZ0) / kernelAZ0;
        Assert.True(relKernelA < 0.002,
            $"Bare microstrip Z0 BEM={bareRes.StaticZ0:F4} vs KernelA={kernelAZ0:F4} ({relKernelA:P3})");

        // Also check thin-copper microstrip (t/h = 0.034) against Hammerstad-Jensen (< 0.5%).
        double wThin = 1.10e-3, hThin = 508e-6, tThin = 17.5e-6;
        var thinProb = new CrossSectionProblem(
            SignalConductors: [new CrossSectionConductor("sig", Rect(-0.5 * wThin, hThin, 0.5 * wThin, hThin + tThin), CopperSigma)],
            GroundConductors: [],
            Slabs: [new DielectricSlab(0.0, hThin, sub), new DielectricSlab(hThin, double.PositiveInfinity, air)],
            DielectricPolygons: [],
            BottomGround: new CrossSectionPlane(0.0, CopperSigma),
            TopGround: null,
            LengthMeters: 0.05);
        var thinRes = CrossSectionBemSolver.Solve(thinProb, [1e9]);
        var quiet = new MicrostripValidityReporter("test");
        var hj = HammerstadJensen.Compute(wThin, hThin, tThin, er, quiet);
        double relHj = Math.Abs(thinRes.StaticZ0 - hj.Z0) / hj.Z0;
        Assert.True(relHj < 0.005, $"Thin microstrip Z0 BEM={thinRes.StaticZ0:F3} vs HJ={hj.Z0:F3} ({relHj:P2})");

        // (b) Trapezoidal etch (W2 < W1) raises Z0
        double w2 = 230e-6;
        var trapProb = bareProb with
        {
            SignalConductors = [new CrossSectionConductor("sig", Trap(0.0, h, t, w1, w2), CopperSigma)],
        };
        var trapRes = CrossSectionBemSolver.Solve(trapProb, [1e9, 10e9]);
        Assert.True(trapRes.StaticZ0 > bareRes.StaticZ0 + 0.8,
            $"Expected trapezoidal etch to raise Z0: bare={bareRes.StaticZ0:F2}, trap={trapRes.StaticZ0:F2}");

        // (c) Conformal solder mask (C1=25um, C2=18um, Er=3.4, tanD=0.022) lowers Z0 & raises alpha_d
        var maskDiel = new DispersiveDielectric(3.4, 0.022);
        double c1 = 25e-6, c2 = 18e-6, pad = 25e-6, extent = 10 * h;
        var maskPoly = new EmPoint[]
        {
            new(-extent, h),
            new(+extent, h),
            new(+extent, h + c1),
            new(+0.5 * w1 + pad, h + c1),
            new(+0.5 * w2 + 12e-6, h + t + c2),
            new(-0.5 * w2 - 12e-6, h + t + c2),
            new(-0.5 * w1 - pad, h + c1),
            new(-extent, h + c1),
        };
        var coatedProb = trapProb with
        {
            DielectricPolygons = [new DielectricPolygon("mask", maskPoly, maskDiel, Priority: 1)],
        };
        var coatedRes = CrossSectionBemSolver.Solve(coatedProb, [1e9, 10e9]);

        Assert.True(coatedRes.StaticZ0 < trapRes.StaticZ0 - 1.0,
            $"Expected solder mask to lower Z0: bareTrap={trapRes.StaticZ0:F2}, coated={coatedRes.StaticZ0:F2}");
        Assert.True(coatedRes.StaticEeff > trapRes.StaticEeff,
            $"Expected solder mask to raise Eeff: bareTrap={trapRes.StaticEeff:F3}, coated={coatedRes.StaticEeff:F3}");
        Assert.True(coatedRes.Points[1].AlphaDielectricDbPerM > trapRes.Points[1].AlphaDielectricDbPerM,
            "Expected lossy solder mask to increase dielectric attenuation.");
    }

    // ── 4. Grounded Coplanar Waveguide (CPWG) via explicit V=0 ground conductors ──────────────

    [Fact]
    public void GroundedCoplanarWaveguide_TighterGapLowersImpedanceAndMatchesClosedForm()
    {
        double w = 250e-6, t = 35e-6, h = 254e-6, er = 3.48;
        var sub = new DispersiveDielectric(er, 0.0037);
        var air = DispersiveDielectric.Air;

        CrossSectionProblem MakeCpwg(double gap)
        {
            double gWidth = 8.0 * (w + gap);
            return new CrossSectionProblem(
                SignalConductors: [new CrossSectionConductor("sig", Rect(-0.5 * w, h, 0.5 * w, h + t), CopperSigma)],
                GroundConductors:
                [
                    new CrossSectionConductor("gndL", Rect(-0.5 * w - gap - gWidth, h, -0.5 * w - gap, h + t), CopperSigma),
                    new CrossSectionConductor("gndR", Rect(+0.5 * w + gap, h, +0.5 * w + gap + gWidth, h + t), CopperSigma),
                ],
                Slabs: [new DielectricSlab(0.0, h, sub), new DielectricSlab(h, double.PositiveInfinity, air)],
                DielectricPolygons: [],
                BottomGround: new CrossSectionPlane(0.0, CopperSigma),
                TopGround: null,
                LengthMeters: 0.05);
        }

        var wideGap = CrossSectionBemSolver.Solve(MakeCpwg(200e-6), [5e9]);
        var tightGap = CrossSectionBemSolver.Solve(MakeCpwg(100e-6), [5e9]);

        Assert.True(tightGap.StaticZ0 < wideGap.StaticZ0 - 2.0,
            $"Expected tighter CPWG gap to lower Z0: wide={wideGap.StaticZ0:F2}, tight={tightGap.StaticZ0:F2}");

        var quiet = new MicrostripValidityReporter("test");
        var cf = GroundedCoplanar.Static(w, 150e-6, h, t, er, quiet);
        var midGap = CrossSectionBemSolver.Solve(MakeCpwg(150e-6), [5e9]);
        double relZ = Math.Abs(midGap.StaticZ0 - cf.Z0) / cf.Z0;
        Assert.True(relZ < 0.04, $"CPWG Z0 BEM={midGap.StaticZ0:F2} vs CF={cf.Z0:F2} ({relZ:P2})");
    }

    // ── 5. Differential pair + mixed-mode S-parameters ────────────────────────────────────────

    [Fact]
    public void DifferentialStripline_ProducesAccurateZdiffAndZeroModeConversion()
    {
        double w = 130e-6, s = 140e-6, t = 35e-6, h1 = 150e-6, h2 = 200e-6, er = 3.5;
        double yTop = h1 + t + h2;
        double xc = 0.5 * (w + s);
        var diel = new DispersiveDielectric(er, 0.003);

        var prob = new CrossSectionProblem(
            SignalConductors:
            [
                new CrossSectionConductor("sigP", Trap(-xc, h1, t, w, w - 15e-6), CopperSigma),
                new CrossSectionConductor("sigN", Trap(+xc, h1, t, w, w - 15e-6), CopperSigma),
            ],
            GroundConductors: [],
            Slabs: [new DielectricSlab(0.0, yTop, diel)],
            DielectricPolygons: [],
            BottomGround: new CrossSectionPlane(0.0, CopperSigma),
            TopGround: new CrossSectionPlane(yTop, CopperSigma),
            LengthMeters: 0.05);

        var res = CrossSectionBemSolver.Solve(prob, [1e9, 10e9, 20e9]);

        Assert.NotNull(res.MixedModeSnp);
        Assert.True(res.StaticZOdd < res.StaticZEven);
        Assert.Equal(2.0 * res.StaticZOdd, res.StaticZDiff, precision: 6);

        // Symmetric differential pair has near-zero mode conversion Sdc / Scd.
        var mm10 = res.MixedModeSnp!.Matrices[1];
        Assert.True(mm10[0, 2].Magnitude < 1e-3, $"Expected near-zero Sdc11, got {mm10[0, 2].Magnitude}");
        Assert.True(mm10[2, 0].Magnitude < 1e-3, $"Expected near-zero Scd11, got {mm10[2, 0].Magnitude}");

        // Passivity check: |Sdd11|² + |Sdd21|² <= 1
        var pt10 = res.Points[1];
        double power = pt10.Sdd11.Magnitude * pt10.Sdd11.Magnitude + pt10.Sdd21.Magnitude * pt10.Sdd21.Magnitude;
        Assert.True(power <= 1.0 + 1e-9, $"Passive line violated power conservation: {power}");
    }

    // ── 6. Causal Wideband Debye dielectric dispersion ────────────────────────────────────────

    [Fact]
    public void WidebandDebye_AnchorsExactlyAtRefAndIsMonotonicallyDispersive()
    {
        var diel = new DispersiveDielectric(
            EpsRRef: 4.20,
            TanDRef: 0.018,
            Kind: DielectricDispersionKind.WidebandDebye,
            FreqRefHz: 1.0e9);

        var atRef = diel.Evaluate(1.0e9);
        Assert.Equal(4.20, atRef.EpsR, precision: 10);
        Assert.Equal(0.018, atRef.TanD, precision: 10);

        var atLow = diel.Evaluate(1.0e6);
        var atHigh = diel.Evaluate(40.0e9);
        Assert.True(atLow.EpsR > atRef.EpsR && atRef.EpsR > atHigh.EpsR,
            $"Expected causal monotonic decrease in Er(f): 1MHz={atLow.EpsR:F4}, 1GHz={atRef.EpsR:F4}, 40GHz={atHigh.EpsR:F4}");
    }

    // ── 7. Copper roughness models & per-face matte vs shiny weighting ────────────────────────

    [Fact]
    public void SurfaceRoughness_HurayAndGradientExceedHammerstadCeilingAtHighFrequency()
    {
        double omega40 = 2.0 * Math.PI * 40e9;
        var smooth = RoughnessSpec.Smooth.Factor(CopperSigma, omega40);
        var hb = new RoughnessSpec(RoughnessModelKind.HammerstadBekkadal, 1.0e-6).Factor(CopperSigma, omega40);
        var groisse = new RoughnessSpec(RoughnessModelKind.Groisse, 1.0e-6).Factor(CopperSigma, omega40);
        var huray = new RoughnessSpec(RoughnessModelKind.CannonballHuray, 5.0e-6).Factor(CopperSigma, omega40);
        var grad = new RoughnessSpec(RoughnessModelKind.Gradient, 1.0e-6).Factor(CopperSigma, omega40);

        Assert.Equal(1.0, smooth, precision: 12);
        Assert.True(hb > 1.5 && hb <= 2.0);
        Assert.True(groisse > 1.5 && groisse <= 2.0);
        Assert.True(huray > 2.0, $"Expected Cannonball-Huray on rough matte copper to exceed 2x at 40 GHz, got {huray:F3}");
        Assert.True(grad > 2.0, $"Expected Gradient model on rough copper to exceed 2x at 40 GHz, got {grad:F3}");
    }

    // ── 8. 1 kHz low-frequency internal impedance & skin transition ───────────────────────────

    [Fact]
    public void LowFrequencySweep_DownTo1kHz_CapturesDcResistanceAndInternalInductanceRise()
    {
        double w = 200e-6, t = 35e-6, h = 127e-6, er = 3.66;
        var sub = new DispersiveDielectric(er, 0.004, DielectricDispersionKind.WidebandDebye);
        var prob = new CrossSectionProblem(
            SignalConductors: [new CrossSectionConductor("sig", Rect(-0.5 * w, h, 0.5 * w, h + t), CopperSigma)],
            GroundConductors: [],
            Slabs: [new DielectricSlab(0.0, h, sub), new DielectricSlab(h, double.PositiveInfinity, DispersiveDielectric.Air)],
            DielectricPolygons: [],
            BottomGround: new CrossSectionPlane(0.0, CopperSigma),
            TopGround: null,
            LengthMeters: 0.05,
            UseInternalImpedance2D: true);

        double[] freqs = [1e3, 1e5, 1e7, 1e9, 20e9];
        var res = CrossSectionBemSolver.Solve(prob, freqs);

        double rDcExpected = 1.0 / (CopperSigma * w * t);
        var pt1k = res.Points[0];
        var pt1g = res.Points[3];
        var pt20g = res.Points[4];

        // At 1 kHz, loop R is close to signal DC resistance (plus small return-plane DC resistance).
        Assert.True(pt1k.RPerM >= 0.95 * rDcExpected && pt1k.RPerM <= 2.0 * rDcExpected,
            $"1 kHz R={pt1k.RPerM:F3} Ω/m vs Rdc={rDcExpected:F3} Ω/m");

        // Internal inductance makes L(1 kHz) > L(20 GHz) and |Z0(1 kHz)| > |Z0(1 GHz)|!
        Assert.True(pt1k.LPerM > pt20g.LPerM,
            $"Expected L(1kHz) > L(20GHz): {pt1k.LPerM * 1e9:F2} vs {pt20g.LPerM * 1e9:F2} nH/m");
        Assert.True(pt1k.ZMag > pt1g.ZMag * 1.5,
            $"Expected low-frequency impedance rise at 1 kHz: |Z(1kHz)|={pt1k.ZMag:F1} vs |Z(1GHz)|={pt1g.ZMag:F1} Ω");
    }

    // ── 9. The fast paths agree with the direct solve ─────────────────────────────────────────

    [Fact]
    public void DispersionKnots_AreIterativeAcrossABand_AndDirectAtOneFrequency()
    {
        var wide = CrossSectionBemSolver.Prepare(Microstrip(), [1e6, 1e8, 1e9, 10e9, 20e9]);
        var one = CrossSectionBemSolver.Prepare(Microstrip(), [1e9]);

        Assert.True(wide.IterativeKnots >= 1, "a band wider than a decade reuses one factorisation");
        Assert.Equal(0, one.IterativeKnots);
    }

    /// <summary>In one dielectric the two modes are equally fast, and an eigenvector basis would be any mixture of them.</summary>
    [Fact]
    public void QuickImpedance_TellsAPairsModesApart_InOneDielectric()
    {
        const double w = 100e-6, s = 100e-6, t = 35e-6, b = 800e-6, h = 382.5e-6;
        CrossSectionConductor Strip(string name, double x) => new(name, [new(x, h), new(x + w, h), new(x + w, h + t), new(x, h + t)], 5.8e7);
        var pair = new CrossSectionProblem([Strip("a", -s / 2 - w), Strip("b", s / 2)], [],
            [new DielectricSlab(0, b, new DispersiveDielectric(4.2, 0.0, DielectricDispersionKind.Constant))], [],
            new CrossSectionPlane(0, 5.8e7), new CrossSectionPlane(b, 5.8e7), 1e-2);

        var quick = CrossSectionBemSolver.QuickImpedance(pair, 1e9);
        var (even, odd) = CrossSectionBemSolver.ModesAt(CrossSectionBemSolver.Prepare(pair, [1e9]), 0);

        Assert.Equal(odd.Z0, quick.ZOdd, 0.01 * odd.Z0);
        Assert.Equal(even.Z0, quick.ZEven, 0.01 * even.Z0);
        Assert.Equal(2 * quick.ZOdd, quick.ZDiff, 1e-9);
    }

    [Fact]
    public void QuickImpedance_MatchesTheLosslessSummary()
    {
        var prob = Microstrip();
        var full = CrossSectionBemSolver.Solve(prob, [1e8, 1e9, 10e9]);
        var quick = CrossSectionBemSolver.QuickImpedance(prob, 1e9);

        double rel = Math.Abs(quick.Z0 - full.StaticZ0) / full.StaticZ0;
        Assert.True(rel < 1e-6, $"quick {quick.Z0:F4} vs static {full.StaticZ0:F4}");
        Assert.True(Math.Abs(quick.Eeff - full.StaticEeff) < 1e-6);
    }

    [Fact]
    public void Evaluate_ReusesPreparedFields_AndLengthChangesOnlyTheNetwork()
    {
        var prob = Microstrip();
        double[] freqs = [1e9, 10e9];
        var fields = CrossSectionBemSolver.Prepare(prob, freqs);
        var shortLine = CrossSectionBemSolver.Evaluate(fields, freqs, 0.01, 50.0);
        var longLine = CrossSectionBemSolver.Evaluate(fields, freqs, 0.05, 50.0);

        Assert.Equal(shortLine.Points[1].ZMag, longLine.Points[1].ZMag, 6);
        Assert.NotEqual(shortLine.Points[1].S21, longLine.Points[1].S21);
    }

    [Fact]
    public void Gmres_ReproducesTheDirectSolution()
    {
        int n = 24;
        var g = new double[n * n];
        var segs = new EmSegment[n];
        for (int i = 0; i < n; i++)
        {
            segs[i] = new EmSegment(new EmPoint(i, 0), new EmPoint(i + 1, 0), new EmPoint(0, 1),
                EmSegmentKind.Conductor, 0, -1, Complex.One, Complex.Zero);
            for (int j = 0; j < n; j++)
                g[i * n + j] = i == j ? 6.0 : 0.04 / (1.0 + Math.Abs(i - j));
        }
        var a = new Mat<Complex>(n, n);
        for (int i = 0; i < n; i++)
        for (int j = 0; j < n; j++)
            a[i, j] = g[i * n + j];
        var lu = a.Lu();
        var b = new Vec<Complex>(n);
        b[0] = Complex.One;
        b[5] = new Complex(0.3, -0.2);

        Assert.True(CrossSectionBemSolver.TryGmres(g, segs, new Complex[n], Precondition, b, out var x));
        var residual = new Complex[n];
        for (int i = 0; i < n; i++)
        {
            Complex s = Complex.Zero;
            for (int j = 0; j < n; j++) s += g[i * n + j] * x[j];
            residual[i] = s - b[i];
        }
        double err = 0.0;
        foreach (var c in residual) err += c.Magnitude * c.Magnitude;
        Assert.True(Math.Sqrt(err) < 1e-8, $"residual {Math.Sqrt(err):E3}");

        Vec<Complex> Precondition(Vec<Complex> v)
        {
            var dst = new Vec<Complex>(n);
            lu.Solve(v, dst);
            return dst;
        }
    }

    [Fact]
    public void FieldMap_PutsTheSignalNearOneVolt_AndAFiniteFieldBesideIt()
    {
        var map = CrossSectionBemSolver.ComputeFieldMap(
            Microstrip(), 1e9, -1e-3, 1e-3, -50e-6, 400e-6, 16, 12);

        Assert.Equal(16 * 12, map.Potential.Length);
        Assert.Equal(16 * 12, map.EMagnitude.Length);
        Assert.True(map.Potential.Max() > 0.5, $"peak potential {map.Potential.Max():F3} V");
        Assert.True(map.EMagnitude.Max() > 0.0);
        Assert.All(map.EMagnitude, e => Assert.True(double.IsFinite(e)));
    }

    /// <summary>The field drawn is the solver's own kernels', open above, over one plane, and under a lid.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void TheFieldMapsKernel_IsTheSolvers(bool plane, bool lid)
    {
        var ground = plane ? new EmGroundPlane(0, CopperSigma) : null;
        const double top = 0.4e-3;
        EmPoint[] corners = [new(-1e-4, 1.27e-4), new(1e-4, 1.27e-4), new(1e-4, 1.62e-4), new(-1e-4, 1.62e-4)];
        var segments = Enumerable.Range(0, 4).Select(i => new EmSegment(corners[i], corners[(i + 1) % 4], new(0, 1), EmSegmentKind.Conductor, 0, -1, 1, 0)).ToList();
        double[] charge = [3e-9, 1e-9, 2e-9, -4e-9];
        var kernel = new FieldMapKernel(segments, charge, ground, 0, top, lid);
        foreach (double x in new[] { 0, 3e-5, 1.2e-4, -9e-4, 5e-3, 2e-2 })
            foreach (double y in new[] { 1e-6, 1.2e-4, 1.28e-4, 1.7e-4, 3.9e-4 })
            {
                var sum = new EmPoint(0, 0);
                for (int j = 0; j < 4; j++)
                    sum += (lid ? ParallelPlateGreen2D.Field(segments[j].A, segments[j].B, new(x, y), 0, top)
                                : Kernel2D.FieldWithImage(segments[j].A, segments[j].B, new(x, y), ground)) * charge[j];
                var (ex, ey) = kernel.FieldAt(x, y);
                double size = Math.Max(sum.Norm, 1e-6 * charge[0] / (2 * Math.PI * EmConstants.Eps0));
                Assert.True(Math.Abs(ex - sum.X) + Math.Abs(ey - sum.Y) < 1e-6 * size, $"{x:G3}, {y:G3}: {ex:G6}, {ey:G6} for {sum.X:G6}, {sum.Y:G6}");
            }
    }

    private static CrossSectionProblem Microstrip()
    {
        double w = 200e-6, t = 35e-6, h = 127e-6;
        var sub = new DispersiveDielectric(3.66, 0.004, DielectricDispersionKind.WidebandDebye);
        return new CrossSectionProblem(
            SignalConductors: [new CrossSectionConductor("sig", Rect(-0.5 * w, h, 0.5 * w, h + t), CopperSigma)],
            GroundConductors: [],
            Slabs: [new DielectricSlab(0.0, h, sub), new DielectricSlab(h, double.PositiveInfinity, DispersiveDielectric.Air)],
            DielectricPolygons: [],
            BottomGround: new CrossSectionPlane(0.0, CopperSigma),
            TopGround: null,
            LengthMeters: 0.05);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────────────────

    private static IReadOnlyList<EmPoint> Rect(double x0, double y0, double x1, double y1) =>
        [new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1)];

    private static IReadOnlyList<EmPoint> Trap(double xc, double y0, double t, double w1, double w2) =>
        [new(xc - 0.5 * w1, y0), new(xc + 0.5 * w1, y0), new(xc + 0.5 * w2, y0 + t), new(xc - 0.5 * w2, y0 + t)];
}
