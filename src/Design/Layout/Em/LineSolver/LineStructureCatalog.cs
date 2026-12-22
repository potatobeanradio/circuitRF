using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Devices.Planar;
using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Mom.LineSolver;

namespace CircuitRF.Design.Layout.Em.LineSolver;

/// <summary>
/// Registry of the 12 canonical PCB transmission-line structures, their sensible 50 Ω / 100 Ω
/// defaults, exact trapezoidal + conformal solder-mask geometry builders, and closed-form baselines.
/// </summary>
public static class LineStructureCatalog
{
    public static IReadOnlyList<LineStructureInfo> All { get; } =
    [
        new(LineStructureKind.SurfaceMicrostrip, "Surface Microstrip", "Microstrip",
            LineStructureCategory.SingleEnded, false, false, false, false, false, false, false, false, 50.0,
            "Single trapezoidal trace over a reference plane in air.")
        { GeometryKeys = "H1,Er1,W1,W2,T1" },
        new(LineStructureKind.CoatedMicrostrip, "Coated Microstrip", "Coated MS",
            LineStructureCategory.SingleEnded, false, false, false, false, false, false, false, true, 50.0,
            "Single trapezoidal trace with conformal solder mask (C1, C2, C3).")
        { GeometryKeys = "H1,Er1,W1,W2,T1,C1,C2,C3,CEr" },
        new(LineStructureKind.EmbeddedMicrostrip, "Embedded Microstrip", "Embedded MS",
            LineStructureCategory.SingleEnded, false, false, false, true, false, true, false, false, 50.0,
            "Single trace buried below a dielectric cover layer H2 above a ground plane.")
        { GeometryKeys = "H1,Er1,H2,Er2,W1,W2,T1" },
        new(LineStructureKind.EdgeCoupledSurfaceMicrostrip, "Edge-Coupled Microstrip", "Diff MS",
            LineStructureCategory.Differential, true, false, false, false, false, false, false, false, 100.0,
            "Symmetric differential microstrip pair over a reference plane.")
        { GeometryKeys = "H1,Er1,W1,W2,S1,T1" },
        new(LineStructureKind.EdgeCoupledCoatedMicrostrip, "Edge-Coupled Coated Microstrip", "Coated Diff MS",
            LineStructureCategory.Differential, true, false, false, false, false, false, false, true, 100.0,
            "Symmetric differential microstrip pair with conformal solder mask (C1, C2, C3).")
        { GeometryKeys = "H1,Er1,W1,W2,S1,T1,C1,C2,C3,CEr" },
        new(LineStructureKind.CentredStripline, "Centred Stripline", "Stripline",
            LineStructureCategory.SingleEnded, false, true, false, false, false, false, false, false, 50.0,
            "Single trace centred symmetrically between lower and upper ground planes (H1 = H2).")
        { GeometryKeys = "H1,Er1,H2,Er2,W1,W2,T1" },
        new(LineStructureKind.OffsetStripline, "Offset Stripline", "Offset SL",
            LineStructureCategory.SingleEnded, false, true, false, true, false, false, false, false, 50.0,
            "Single trace asymmetrically positioned (H1, H2) between dual ground planes.")
        { GeometryKeys = "H1,Er1,H2,Er2,W1,W2,T1" },
        new(LineStructureKind.DualDielectricStripline, "Dual-Dielectric Stripline", "Dual-Er SL",
            LineStructureCategory.SingleEnded, false, true, false, true, false, true, false, false, 50.0,
            "Single stripline between core (H1, Er1) and prepreg (H2, Er2) dielectrics.")
        { GeometryKeys = "H1,Er1,H2,Er2,W1,W2,T1" },
        new(LineStructureKind.EdgeCoupledOffsetStripline, "Edge-Coupled Offset Stripline", "Diff SL",
            LineStructureCategory.Differential, true, true, false, true, false, true, false, false, 100.0,
            "Symmetric differential stripline pair between dual ground planes and core/prepreg dielectrics.")
        { GeometryKeys = "H1,Er1,H2,Er2,W1,W2,S1,T1" },
        new(LineStructureKind.BroadsideCoupledStripline, "Broadside-Coupled Stripline", "Broadside SL",
            LineStructureCategory.Differential, true, true, false, true, true, true, true, false, 100.0,
            "Vertically stacked differential pair between dual ground planes (H1, H2, H3).")
        { GeometryKeys = "H1,Er1,H2,Er2,H3,Er3,W1,W2,O1,T1" },
        new(LineStructureKind.CoatedCpwg, "Grounded CPW (CPWG)", "CPWG",
            LineStructureCategory.CoatedCoplanarSingle, false, false, true, false, false, false, false, true, 50.0,
            "Single trace flanked by coplanar ground pours (gap D1) over a reference plane with solder mask.")
        { GeometryKeys = "H1,Er1,W1,W2,D1,T1" },
        new(LineStructureKind.EdgeCoupledCpwg, "Edge-Coupled CPWG", "Diff CPWG",
            LineStructureCategory.CoplanarDifferential, true, false, true, false, false, false, false, true, 100.0,
            "Differential pair flanked by coplanar ground pours (gap D1) over a reference plane with solder mask.")
        { GeometryKeys = "H1,Er1,W1,W2,S1,D1,T1" },
        .. LineStructureGeometry.Specs.Select(LineStructureGeometry.InfoOf),
    ];

    public static LineStructureInfo Info(LineStructureKind kind)
    {
        foreach (var info in All)
            if (info.Kind == kind) return info;
        return All[0];
    }

    public static LineStructureParameters DefaultParameters(LineStructureKind kind) => kind switch
    {
        LineStructureKind.SurfaceMicrostrip => new LineStructureParameters
        {
            H1 = 127e-6, Er1 = 3.66, TanD1 = 0.004, W1 = 270e-6, W2 = 250e-6, T = 35e-6,
        },
        LineStructureKind.CoatedMicrostrip => new LineStructureParameters
        {
            H1 = 127e-6, Er1 = 3.66, TanD1 = 0.004, W1 = 245e-6, W2 = 225e-6, T = 35e-6,
            C1 = 25e-6, C2 = 18e-6, C3 = 20e-6, CEr = 3.40, CTanD = 0.022,
        },
        LineStructureKind.EmbeddedMicrostrip => new LineStructureParameters
        {
            H1 = 127e-6, H2 = 127e-6, Er1 = 3.66, TanD1 = 0.004, Er2 = 3.66, TanD2 = 0.004,
            W1 = 210e-6, W2 = 190e-6, T = 35e-6,
        },
        LineStructureKind.EdgeCoupledSurfaceMicrostrip => new LineStructureParameters
        {
            H1 = 127e-6, Er1 = 3.66, TanD1 = 0.004, W1 = 205e-6, W2 = 185e-6, S = 150e-6, T = 35e-6,
        },
        LineStructureKind.EdgeCoupledCoatedMicrostrip => new LineStructureParameters
        {
            H1 = 100e-6, Er1 = 3.66, TanD1 = 0.004, W1 = 140e-6, W2 = 125e-6, S = 140e-6, T = 35e-6,
            C1 = 25e-6, C2 = 18e-6, C3 = 20e-6, CEr = 3.40, CTanD = 0.022,
        },
        LineStructureKind.CentredStripline => new LineStructureParameters
        {
            H1 = 200e-6, H2 = 200e-6, Er1 = 3.66, TanD1 = 0.004, W1 = 185e-6, W2 = 165e-6, T = 35e-6,
        },
        LineStructureKind.OffsetStripline => new LineStructureParameters
        {
            H1 = 150e-6, H2 = 250e-6, Er1 = 3.66, TanD1 = 0.004, W1 = 175e-6, W2 = 155e-6, T = 35e-6,
        },
        LineStructureKind.DualDielectricStripline => new LineStructureParameters
        {
            H1 = 150e-6, H2 = 220e-6, Er1 = 3.48, TanD1 = 0.0037, Er2 = 3.85, TanD2 = 0.009,
            W1 = 165e-6, W2 = 145e-6, T = 35e-6,
        },
        LineStructureKind.EdgeCoupledOffsetStripline => new LineStructureParameters
        {
            H1 = 150e-6, H2 = 200e-6, Er1 = 3.50, TanD1 = 0.004, Er2 = 3.70, TanD2 = 0.006,
            W1 = 135e-6, W2 = 120e-6, S = 140e-6, T = 35e-6,
        },
        LineStructureKind.BroadsideCoupledStripline => new LineStructureParameters
        {
            H1 = 150e-6, H2 = 100e-6, H3 = 150e-6,
            Er1 = 3.66, TanD1 = 0.004, Er2 = 3.50, TanD2 = 0.004, Er3 = 3.66, TanD3 = 0.004,
            W1 = 115e-6, W2 = 105e-6, T = 18e-6,
        },
        LineStructureKind.CoatedCpwg => new LineStructureParameters
        {
            H1 = 254e-6, Er1 = 3.48, TanD1 = 0.0037, W1 = 350e-6, W2 = 330e-6, D1 = 150e-6, T = 35e-6,
            C1 = 22e-6, C2 = 15e-6, C3 = 18e-6, CEr = 3.40, CTanD = 0.022,
        },
        LineStructureKind.EdgeCoupledCpwg => new LineStructureParameters
        {
            H1 = 200e-6, Er1 = 3.48, TanD1 = 0.0037, W1 = 200e-6, W2 = 185e-6, S = 140e-6, D1 = 180e-6, T = 35e-6,
            C1 = 22e-6, C2 = 15e-6, C3 = 18e-6, CEr = 3.40, CTanD = 0.022,
        },
        _ when LineStructureGeometry.Find(kind) is { } spec => LineStructureGeometry.Defaults(spec),
        _ => new LineStructureParameters(),
    };

    /// <summary>
    /// Build an exact 2D <see cref="CrossSectionProblem"/> for any canonical structure.
    /// </summary>
    public static CrossSectionProblem BuildProblem(LineStructureKind kind, LineStructureParameters p)
    {
        double h1 = Math.Max(p.H1, 1e-6);
        double h2 = Math.Max(p.H2, 1e-6);
        double h3 = Math.Max(p.H3, 1e-6);
        double w1 = Math.Max(p.W1, 2e-6);
        double w2 = Math.Clamp(p.W2, 1e-6, 2.0 * w1);
        double t  = Math.Max(p.T, 0.5e-6);
        double s  = Math.Max(p.S, 2e-6);
        double d1 = Math.Max(p.D1, 2e-6);

        var dSub1 = new DispersiveDielectric(Math.Max(p.Er1, 1.0), Math.Max(p.TanD1, 0.0), p.Dispersion, p.RefFreqHz);
        var dSub2 = new DispersiveDielectric(Math.Max(p.Er2, 1.0), Math.Max(p.TanD2, 0.0), p.Dispersion, p.RefFreqHz);
        var dSub3 = new DispersiveDielectric(Math.Max(p.Er3, 1.0), Math.Max(p.TanD3, 0.0), p.Dispersion, p.RefFreqHz);
        var dMask = new DispersiveDielectric(Math.Max(p.CEr, 1.0), Math.Max(p.CTanD, 0.0), p.Dispersion, p.RefFreqHz);
        var air   = DispersiveDielectric.Air;

        var faceRough = new FaceRoughness(p.BottomRoughness, p.TopRoughness, p.SidewallRoughness);
        var planeBot  = new CrossSectionPlane(0.0, p.ConductivitySm, p.T, p.PlaneRoughness);

        var signals = new List<CrossSectionConductor>();
        var grounds = new List<CrossSectionConductor>();
        var slabs   = new List<DielectricSlab>();
        var dPolys  = new List<DielectricPolygon>();
        CrossSectionPlane? planeTop = null;

        switch (kind)
        {
            case LineStructureKind.SurfaceMicrostrip:
                signals.Add(new("sig", Trapezoid(0.0, h1, t, w1, w2), p.ConductivitySm, faceRough));
                slabs.Add(new(0.0, h1, dSub1));
                slabs.Add(new(h1, double.PositiveInfinity, air));
                break;

            case LineStructureKind.CoatedMicrostrip:
                signals.Add(new("sig", Trapezoid(0.0, h1, t, w1, w2), p.ConductivitySm, faceRough));
                slabs.Add(new(0.0, h1, dSub1));
                slabs.Add(new(h1, double.PositiveInfinity, air));
                if (HasCoating(p))
                    AddSingleTraceMask(dPolys, h1, t, w1, w2, p.C1, p.C2, p.C3, Math.Max(10.0 * h1, 6.0 * w1), dMask);
                break;

            case LineStructureKind.EmbeddedMicrostrip:
                signals.Add(new("sig", Trapezoid(0.0, h1, t, w1, w2), p.ConductivitySm, faceRough));
                slabs.Add(new(0.0, h1, dSub1));
                slabs.Add(new(h1, h1 + t + h2, dSub2));
                slabs.Add(new(h1 + t + h2, double.PositiveInfinity, air));
                break;

            case LineStructureKind.EdgeCoupledSurfaceMicrostrip:
            {
                double xc = 0.5 * (w1 + s);
                signals.Add(new("sigP", Trapezoid(-xc, h1, t, w1, w2), p.ConductivitySm, faceRough));
                signals.Add(new("sigN", Trapezoid(+xc, h1, t, w1, w2), p.ConductivitySm, faceRough));
                slabs.Add(new(0.0, h1, dSub1));
                slabs.Add(new(h1, double.PositiveInfinity, air));
                break;
            }

            case LineStructureKind.EdgeCoupledCoatedMicrostrip:
            {
                double xc = 0.5 * (w1 + s);
                signals.Add(new("sigP", Trapezoid(-xc, h1, t, w1, w2), p.ConductivitySm, faceRough));
                signals.Add(new("sigN", Trapezoid(+xc, h1, t, w1, w2), p.ConductivitySm, faceRough));
                slabs.Add(new(0.0, h1, dSub1));
                slabs.Add(new(h1, double.PositiveInfinity, air));
                if (HasCoating(p))
                    AddCoupledTraceMask(dPolys, h1, t, w1, w2, s, p.C1, p.C2, p.C3,
                        Math.Max(10.0 * h1, 5.0 * (2 * w1 + s)), dMask);
                break;
            }

            case LineStructureKind.CentredStripline:
            {
                double yTop = 2.0 * h1 + t;
                signals.Add(new("sig", Trapezoid(0.0, h1, t, w1, w2), p.ConductivitySm, faceRough));
                slabs.Add(new(0.0, yTop, dSub1));
                planeTop = new CrossSectionPlane(yTop, p.ConductivitySm, p.T, p.PlaneRoughness);
                break;
            }

            case LineStructureKind.OffsetStripline:
            {
                double yTop = h1 + t + h2;
                signals.Add(new("sig", Trapezoid(0.0, h1, t, w1, w2), p.ConductivitySm, faceRough));
                slabs.Add(new(0.0, yTop, dSub1));
                planeTop = new CrossSectionPlane(yTop, p.ConductivitySm, p.T, p.PlaneRoughness);
                break;
            }

            case LineStructureKind.DualDielectricStripline:
            {
                double yTop = h1 + t + h2;
                signals.Add(new("sig", Trapezoid(0.0, h1, t, w1, w2), p.ConductivitySm, faceRough));
                slabs.Add(new(0.0, h1, dSub1));
                slabs.Add(new(h1, yTop, dSub2));
                planeTop = new CrossSectionPlane(yTop, p.ConductivitySm, p.T, p.PlaneRoughness);
                break;
            }

            case LineStructureKind.EdgeCoupledOffsetStripline:
            {
                double yTop = h1 + t + h2;
                double xc = 0.5 * (w1 + s);
                signals.Add(new("sigP", Trapezoid(-xc, h1, t, w1, w2), p.ConductivitySm, faceRough));
                signals.Add(new("sigN", Trapezoid(+xc, h1, t, w1, w2), p.ConductivitySm, faceRough));
                slabs.Add(new(0.0, h1, dSub1));
                slabs.Add(new(h1, yTop, dSub2));
                planeTop = new CrossSectionPlane(yTop, p.ConductivitySm, p.T, p.PlaneRoughness);
                break;
            }

            case LineStructureKind.BroadsideCoupledStripline:
            {
                double y2 = h1 + t + h2;
                double yTop = y2 + t + h3;
                signals.Add(new("sigBot", Trapezoid(0.0, h1, t, w1, w2), p.ConductivitySm, faceRough));
                signals.Add(new("sigTop", Trapezoid(0.0, y2, t, w1, w2), p.ConductivitySm, faceRough));
                slabs.Add(new(0.0, h1 + t, dSub1));
                slabs.Add(new(h1 + t, y2, dSub2));
                slabs.Add(new(y2, yTop, dSub3));
                planeTop = new CrossSectionPlane(yTop, p.ConductivitySm, p.T, p.PlaneRoughness);
                break;
            }

            case LineStructureKind.CoatedCpwg:
            {
                double gW = Math.Max(8.0 * (w1 + d1), 6.0 * h1);
                signals.Add(new("sig", Trapezoid(0.0, h1, t, w1, w2), p.ConductivitySm, faceRough));
                grounds.Add(new("gndL", Rect(-0.5 * w1 - d1 - gW, h1, -0.5 * w1 - d1, h1 + t), p.ConductivitySm, faceRough));
                grounds.Add(new("gndR", Rect(+0.5 * w1 + d1, h1, +0.5 * w1 + d1 + gW, h1 + t), p.ConductivitySm, faceRough));
                slabs.Add(new(0.0, h1, dSub1));
                slabs.Add(new(h1, double.PositiveInfinity, air));
                if (HasCoating(p))
                    AddCpwgMask(dPolys, h1, t, 0.5 * w1, d1, gW, p.C1, p.C2, dMask);
                break;
            }

            default:
                if (LineStructureGeometry.Find(kind) is { } spec)
                    return LineStructureGeometry.Build(spec, p);
                goto case LineStructureKind.SurfaceMicrostrip;

            case LineStructureKind.EdgeCoupledCpwg:
            {
                double xc = 0.5 * (w1 + s);
                double outerSig = xc + 0.5 * w1;
                double gW = Math.Max(8.0 * (outerSig + d1), 6.0 * h1);
                signals.Add(new("sigP", Trapezoid(-xc, h1, t, w1, w2), p.ConductivitySm, faceRough));
                signals.Add(new("sigN", Trapezoid(+xc, h1, t, w1, w2), p.ConductivitySm, faceRough));
                grounds.Add(new("gndL", Rect(-outerSig - d1 - gW, h1, -outerSig - d1, h1 + t), p.ConductivitySm, faceRough));
                grounds.Add(new("gndR", Rect(+outerSig + d1, h1, +outerSig + d1 + gW, h1 + t), p.ConductivitySm, faceRough));
                slabs.Add(new(0.0, h1, dSub1));
                slabs.Add(new(h1, double.PositiveInfinity, air));
                if (HasCoating(p))
                    AddCpwgMask(dPolys, h1, t, outerSig, d1, gW, p.C1, p.C2, dMask);
                break;
            }
        }

        return new CrossSectionProblem(
            SignalConductors: signals,
            GroundConductors: grounds,
            Slabs: slabs,
            DielectricPolygons: dPolys,
            BottomGround: planeBot,
            TopGround: planeTop,
            LengthMeters: Math.Max(p.LineLengthM, 1e-4),
            ReferenceZ0: Math.Max(p.Z0RefOhms, 1.0),
            UseInternalImpedance2D: p.EnableInternalImpedance);
    }

    /// <summary>
    /// Closed-form static Z0 / Zdiff baseline where an analytical formula exists in CircuitRF.Core.
    /// Returns null for structures with solder mask, dual dielectrics, or strong trapezoidal etch
    /// where only the 2D field solver is authoritative.
    /// </summary>
    public static (double? ZOhms, string? FormulaName) ClosedFormBaseline(LineStructureKind kind, LineStructureParameters p)
    {
        double wAvg = 0.5 * (p.W1 + p.W2);
        var quiet = new MicrostripValidityReporter("LineFieldSolver");

        switch (kind)
        {
            case LineStructureKind.SurfaceMicrostrip:
            {
                var (z0, _) = HammerstadJensen.Compute(wAvg, p.H1, p.T, p.Er1, quiet);
                return (z0, "Hammerstad-Jensen");
            }
            case LineStructureKind.CentredStripline:
                return (Stripline.Z0Air(wAvg, p.H1, p.H1, p.T) / Math.Sqrt(p.Er1), "Cohn Stripline");
            case LineStructureKind.OffsetStripline:
                return (Stripline.Z0Air(wAvg, p.H1, p.H2, p.T) / Math.Sqrt(p.Er1), "Offset Stripline");
            case LineStructureKind.EdgeCoupledSurfaceMicrostrip:
            {
                var modes = KirschningJansenCoupled.Compute(p.RefFreqHz, wAvg, p.S, p.H1, p.T, p.Er1, quiet);
                return (2.0 * modes.Zo, "Kirschning-Jansen Coupled");
            }
            case LineStructureKind.CoatedCpwg when p.C1 <= 1e-9 && p.C2 <= 1e-9:
            {
                var cpw = GroundedCoplanar.Static(wAvg, p.D1, p.H1, p.T, p.Er1, quiet);
                return (cpw.Z0, "Wadell CPWG");
            }
            default:
                return (null, null);
        }
    }

    // ── Polygon builders (CCW orientation) ────────────────────────────────────────────────────

    private static IReadOnlyList<EmPoint> Rect(double x0, double y0, double x1, double y1) =>
        [new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1)];

    private static IReadOnlyList<EmPoint> Trapezoid(double xc, double y0, double t, double w1, double w2) =>
        [new(xc - 0.5 * w1, y0), new(xc + 0.5 * w1, y0), new(xc + 0.5 * w2, y0 + t), new(xc - 0.5 * w2, y0 + t)];

    private static bool HasCoating(LineStructureParameters p)
        => p.C1 > 1e-9 || p.C2 > 1e-9 || p.C3 > 1e-9;

    private static void AddSingleTraceMask(
        List<DielectricPolygon> polys,
        double h1, double t, double w1, double w2,
        double c1, double c2, double c3, double extent,
        DispersiveDielectric mat)
    {
        if (c1 <= 1e-9 && c2 <= 1e-9) return;
        double ySub = h1 + Math.Max(c1, 2e-6);
        double yTop = h1 + t + Math.Max(c2, 2e-6);
        double side = Math.Max(c3, 4e-6);
        double xFoot = 0.5 * w1 + side;
        double xShoulder = 0.5 * w2 + 0.55 * side;
        double ext = Math.Max(extent, xFoot + 4.0 * side);

        var outline = new EmPoint[]
        {
            new(-ext, h1),
            new(+ext, h1),
            new(+ext, ySub),
            new(+xFoot, ySub),
            new(+xShoulder, yTop),
            new(-xShoulder, yTop),
            new(-xFoot, ySub),
            new(-ext, ySub),
        };
        polys.Add(new DielectricPolygon("SolderMask", outline, mat, Priority: 1));
    }

    private static void AddCoupledTraceMask(
        List<DielectricPolygon> polys,
        double h1, double t, double w1, double w2, double s,
        double c1, double c2, double c3, double extent,
        DispersiveDielectric mat)
    {
        if (c1 <= 1e-9 && c2 <= 1e-9) return;
        double xc = 0.5 * (w1 + s);
        double ySub = h1 + Math.Max(c1, 2e-6);
        double yTop = h1 + t + Math.Max(c2, 2e-6);
        double side = Math.Max(c3, 4e-6);

        double xOuterFoot = xc + 0.5 * w1 + side;
        double xOuterTop  = xc + 0.5 * w2 + 0.55 * side;
        double ext = Math.Max(extent, xOuterFoot + 4.0 * side);

        // The coating bridges the pair at one height. A dip between the traces reads as a
        // trench cut into the mask, and is not drawn.
        var outline = new EmPoint[]
        {
            new(-ext, h1),
            new(+ext, h1),
            new(+ext, ySub),
            new(+xOuterFoot, ySub),
            new(+xOuterTop, yTop),
            new(-xOuterTop, yTop),
            new(-xOuterFoot, ySub),
            new(-ext, ySub),
        };
        polys.Add(new DielectricPolygon("SolderMask", outline, mat, Priority: 1));
    }

    private static void AddCpwgMask(
        List<DielectricPolygon> polys,
        double h1, double t, double halfSignalExtent, double d1, double gW,
        double c1, double c2,
        DispersiveDielectric mat)
    {
        double yTop = h1 + Math.Max(t + Math.Max(c2, 2e-6), Math.Max(c1, 2e-6));
        double xExt = halfSignalExtent + d1 + gW;

        // One flat coat over the pours, the gaps and the traces. Notches in the gaps are trenches.
        var outline = new EmPoint[]
        {
            new(-xExt, h1),
            new(+xExt, h1),
            new(+xExt, yTop),
            new(-xExt, yTop),
        };
        polys.Add(new DielectricPolygon("SolderMask", outline, mat, Priority: 1));
    }
}
