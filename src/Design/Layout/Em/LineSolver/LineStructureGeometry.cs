using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Mom.LineSolver;

namespace CircuitRF.Design.Layout.Em.LineSolver;

internal enum CoplanarStyle { None, Waveguide, Strips }

/// <summary>How one named library structure is stacked. Heights are taken from the matching H and Er fields.</summary>
internal sealed record LineStructureSpec(
    LineStructureKind Kind,
    string Name,
    LineStructureCategory Category,
    bool Differential,
    int Below,
    int Above,
    bool TopGround,
    bool BottomGround,
    CoplanarStyle Coplanar,
    int Coatings,
    bool Broadside = false,
    int BroadsideLayers = 0,
    bool GapDielectric = false,
    bool Cutout = false);

/// <summary>
/// Builds the cross-section of every library structure that is not one of the original twelve.
/// The solver already accepts stacked slabs, finite grounds, dielectric polygons and a missing plane.
/// </summary>
internal static class LineStructureGeometry
{
    public static IReadOnlyList<LineStructureSpec> Specs { get; } = BuildSpecs();

    public static LineStructureSpec? Find(LineStructureKind kind)
    {
        foreach (var spec in Specs)
            if (spec.Kind == kind) return spec;
        return null;
    }

    public static LineStructureInfo InfoOf(LineStructureSpec s)
    {
        int layers = s.Broadside ? s.BroadsideLayers : s.Below + s.Above;
        bool diff = s.Differential;
        return new LineStructureInfo(
            s.Kind, DisplayName(s.Name), DisplayName(s.Name), s.Category,
            diff, s.TopGround, s.Coplanar != CoplanarStyle.None || s.Cutout,
            layers >= 2, layers >= 3,
            layers >= 2, layers >= 3,
            s.Coatings > 0,
            diff ? 100.0 : 50.0,
            s.Name)
        {
            HasH4 = layers >= 4,
            HasFourthDielectric = layers >= 4,
            HasGroundStrips = s.Coplanar == CoplanarStyle.Strips,
            HasBroadsideOffset = s.Broadside,
            HasCutout = s.Cutout,
            HasGapDielectric = s.GapDielectric,
            HasSecondCoat = s.Coatings >= 2,
            HasCoatC4 = s.Coatings > 0 && (s.Coplanar != CoplanarStyle.None || s.Cutout),
            InherentCoat = s.Coatings > 0,
            GeometryKeys = KeysOf(s),
        };
    }

    public static string DisplayName(string fileName)
    {
        string name = fileName;
        bool wide = name.Contains("1E", StringComparison.Ordinal);
        bool gap = name.Contains("1R", StringComparison.Ordinal);
        name = name.Replace("1E", "", StringComparison.Ordinal).Replace("1R", "", StringComparison.Ordinal);
        string layers = "";
        foreach (var token in new[] { "2B2A", "2B1A", "1B2A", "1B1A", "3S", "2S", "3B", "2B", "1B" })
        {
            if (name.Contains(token, StringComparison.Ordinal))
            {
                layers = token switch
                {
                    "2B" => ", two layers",
                    "3B" => ", three layers",
                    "1B1A" => "",
                    "1B2A" => ", two covers",
                    "2B1A" => ", two substrates",
                    "2B2A" => ", two substrates and two covers",
                    "2S" => "",
                    "3S" => ", three layers",
                    _ => "",
                };
                name = name.Replace(token, "", StringComparison.Ordinal);
                break;
            }
        }
        name = string.Join(" ", name.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (wide) name += ", wide top";
        if (gap) name += ", gap dielectric";
        return name + layers;
    }

    private static string KeysOf(LineStructureSpec s)
    {
        var keys = new List<string>();
        int layers = s.Broadside ? s.BroadsideLayers : s.Below + s.Above;
        for (int i = 1; i <= layers; i++)
        {
            keys.Add("H" + i);
            keys.Add("Er" + i);
        }
        keys.Add("W1");
        keys.Add("W2");
        if (s.Differential && !s.Broadside) keys.Add("S1");
        if (s.Coplanar == CoplanarStyle.Strips) { keys.Add("G1"); keys.Add("G2"); }
        if (s.Coplanar != CoplanarStyle.None || s.Cutout) keys.Add("D1");
        if (s.Broadside) keys.Add("O1");
        keys.Add("T1");
        if (s.Cutout) { keys.Add("T2"); keys.Add("CGS1"); }
        if (s.GapDielectric) keys.Add("REr");
        if (s.Coatings >= 1)
        {
            keys.Add("C1");
            keys.Add("C2");
            if (s.Differential || s.Coplanar != CoplanarStyle.None) keys.Add("C3");
            if (s.Coplanar != CoplanarStyle.None || s.Cutout) keys.Add("C4");
            keys.Add("CEr");
        }
        if (s.Coatings >= 2)
        {
            keys.Add("CS1");
            keys.Add("CS2");
            if (s.Differential || s.Coplanar != CoplanarStyle.None) keys.Add("CS3");
            keys.Add("CSEr");
        }
        return string.Join(",", keys);
    }

    public static LineStructureParameters Defaults(LineStructureSpec s)
    {
        bool wideTop = s.Name.Contains("1E", StringComparison.Ordinal);
        double wBottom = wideTop ? 152.4e-6 : 177.8e-6;
        double wTop = wideTop ? 177.8e-6 : 152.4e-6;
        int layers = s.Broadside ? s.BroadsideLayers : s.Below + s.Above;
        double h1 = layers <= 1 ? 215.9e-6 : 107.95e-6;
        return new LineStructureParameters
        {
            H1 = h1, H2 = 107.95e-6, H3 = 107.95e-6, H4 = 107.95e-6,
            Er1 = 4.2, Er2 = 4.2, Er3 = 4.2, Er4 = 4.2,
            TanD1 = 0.0195, TanD2 = 0.0195, TanD3 = 0.0195, TanD4 = 0.0195,
            W1 = wBottom, W2 = wTop, T = 30.48e-6,
            S = 203.2e-6, D1 = 203.2e-6,
            G1 = 800e-6, G2 = 780e-6,
            C1 = 25.4e-6, C2 = 25.4e-6, C3 = 25.4e-6, C4 = 25.4e-6,
            CEr = 4.2, CTanD = 0.0195,
            Cs1 = 25.4e-6, Cs2 = 25.4e-6, Cs3 = 25.4e-6, CsEr = 4.2, CsTanD = 0.0195,
            REr = 4.2, RTanD = 0.0195,
            T2 = 30.48e-6, Cgs1 = 400e-6,
            ConductivitySm = 5.8e7,
        };
    }

    public static CrossSectionProblem Build(LineStructureSpec s, LineStructureParameters p)
    {
        double w1 = Math.Max(p.W1, 2e-6);
        double w2 = Math.Clamp(p.W2, 1e-6, 2.0 * w1);
        double t = Math.Max(p.T, 0.5e-6);
        double sGap = Math.Max(p.S, 2e-6);
        var face = new FaceRoughness(p.BottomRoughness, p.TopRoughness, p.SidewallRoughness);

        var layers = Layers(s, p);
        double ySig = 0.0;
        int below = s.Broadside ? 1 : s.Below;
        for (int i = 0; i < below && i < layers.Count; i++)
            ySig += layers[i].Height;

        var signals = new List<CrossSectionConductor>();
        var grounds = new List<CrossSectionConductor>();
        double halfOuter;

        if (s.Broadside)
        {
            double hBetween = layers.Count > 1 ? layers[1].Height : Math.Max(p.H2, 1e-6);
            double yTopSig = ySig + t + hBetween;
            signals.Add(new("sigBot", Trapezoid(0.0, ySig, t, w1, w2), p.ConductivitySm, face));
            signals.Add(new("sigTop", Trapezoid(p.O1, yTopSig, t, w1, w2), p.ConductivitySm, face));
            halfOuter = 0.5 * Math.Max(w1, w2) + Math.Abs(p.O1);
        }
        else if (s.Differential)
        {
            double xc = 0.5 * (w1 + sGap);
            signals.Add(new("sigP", Trapezoid(-xc, ySig, t, w1, w2), p.ConductivitySm, face));
            signals.Add(new("sigN", Trapezoid(+xc, ySig, t, w1, w2), p.ConductivitySm, face));
            halfOuter = xc + 0.5 * w1;
        }
        else
        {
            signals.Add(new("sig", Trapezoid(0.0, ySig, t, w1, w2), p.ConductivitySm, face));
            halfOuter = 0.5 * w1;
        }

        double d1 = Math.Max(p.D1, 2e-6);
        if (s.Coplanar != CoplanarStyle.None)
        {
            double gBottom = s.Coplanar == CoplanarStyle.Strips ? Math.Max(p.G1, 2e-6) : Math.Max(8.0 * (halfOuter + d1), 6.0 * Math.Max(p.H1, 1e-6));
            double gTop = s.Coplanar == CoplanarStyle.Strips ? Math.Max(p.G2, 2e-6) : gBottom;
            double xIn = halfOuter + d1;
            grounds.Add(new("gndL", Trapezoid(-(xIn + 0.5 * gBottom), ySig, t, gBottom, gTop), p.ConductivitySm, face));
            grounds.Add(new("gndR", Trapezoid(+(xIn + 0.5 * gBottom), ySig, t, gBottom, gTop), p.ConductivitySm, face));
        }

        if (s.Cutout)
        {
            double t2 = Math.Max(p.T2, 0.5e-6);
            double halfCut = 0.5 * Math.Max(p.Cgs1, 2e-6);
            double reach = halfCut + Math.Max(8.0 * halfCut, 6.0 * Math.Max(p.H1, 1e-6));
            grounds.Add(new("cutL", Rect(-reach, -t2, -halfCut, 0.0), p.ConductivitySm, face));
            grounds.Add(new("cutR", Rect(+halfCut, -t2, +reach, 0.0), p.ConductivitySm, face));
        }

        var slabs = new List<DielectricSlab>();
        double y = 0.0;
        int layerCount = s.Broadside ? Math.Min(s.BroadsideLayers, layers.Count) : layers.Count;
        for (int i = 0; i < layerCount; i++)
        {
            double h = layers[i].Height;
            // The trace thickness sits inside the dielectric above a buried trace, and on top of
            // the dielectric under a surface trace. Buried means there is a cover or a top ground.
            bool buried = s.TopGround || (!s.Broadside && s.Above > 0);
            double thick = buried && i == below - 1 ? t : 0.0;
            if (s.Broadside && (i == 0 || i == 1)) thick = t;
            slabs.Add(new(y, y + h + thick, layers[i].Material));
            y += h + thick;
        }
        if (!s.TopGround)
            slabs.Add(new(y, double.PositiveInfinity, DispersiveDielectric.Air));

        var polys = new List<DielectricPolygon>();
        if (s.GapDielectric && s.Differential && !s.Broadside)
        {
            double xc = 0.5 * (w1 + sGap);
            double xGap = Math.Max(xc - 0.5 * w1, 1e-6);
            var gapMat = new DispersiveDielectric(Math.Max(p.REr, 1.0), Math.Max(p.RTanD, 0.0), p.Dispersion, p.RefFreqHz);
            polys.Add(new("Gap", Rect(-xGap, ySig, xGap, ySig + t), gapMat, Priority: 2));
        }

        if (s.Coatings >= 1)
            AddCoat(polys, "Coat", ySig, t, halfOuter, d1, s, p, p.C1, p.C2, p.CEr, p.CTanD, 0.0);
        if (s.Coatings >= 2)
            AddCoat(polys, "Coat2", ySig, t, halfOuter, d1, s, p, p.Cs1, p.Cs2, p.CsEr, p.CsTanD, Math.Max(p.C2, 0.0));

        CrossSectionPlane? bot = s.BottomGround && !s.Cutout
            ? new CrossSectionPlane(0.0, p.ConductivitySm, p.T, p.PlaneRoughness)
            : null;
        CrossSectionPlane? top = null;
        if (s.TopGround)
        {
            double yTop = y;
            top = new CrossSectionPlane(yTop, p.ConductivitySm, p.T, p.PlaneRoughness);
        }

        return new CrossSectionProblem(
            signals, grounds, slabs, polys, bot, top,
            Math.Max(p.LineLengthM, 1e-4), Math.Max(p.Z0RefOhms, 1.0), p.EnableInternalImpedance);
    }

    private static List<(double Height, DispersiveDielectric Material)> Layers(LineStructureSpec s, LineStructureParameters p)
    {
        double[] h = [p.H1, p.H2, p.H3, p.H4];
        double[] er = [p.Er1, p.Er2, p.Er3, p.Er4];
        double[] td = [p.TanD1, p.TanD2, p.TanD3, p.TanD4];
        int n = s.Broadside ? s.BroadsideLayers : s.Below + s.Above;
        var list = new List<(double, DispersiveDielectric)>();
        for (int i = 0; i < n; i++)
        {
            int k = Math.Min(i, 3);
            list.Add((Math.Max(h[k], 1e-6), new DispersiveDielectric(Math.Max(er[k], 1.0), Math.Max(td[k], 0.0), p.Dispersion, p.RefFreqHz)));
        }
        return list;
    }

    private static void AddCoat(
        List<DielectricPolygon> polys, string name,
        double ySig, double t, double halfOuter, double d1,
        LineStructureSpec s, LineStructureParameters p,
        double c1, double c2, double er, double tanD, double lift)
    {
        if (c1 <= 1e-9 && c2 <= 1e-9) return;
        var mat = new DispersiveDielectric(Math.Max(er, 1.0), Math.Max(tanD, 0.0), p.Dispersion, p.RefFreqHz);
        double yBase = ySig + lift;
        double yTop = ySig + t + Math.Max(c2, 2e-6) + lift;
        double extent = halfOuter + (s.Coplanar != CoplanarStyle.None ? d1 + Math.Max(p.G1, 200e-6) : Math.Max(6.0 * halfOuter, 4.0 * p.H1));
        // A flat coat. The gaps are covered at the height of the coating over the copper.
        polys.Add(new(name, Rect(-extent, yBase, extent, yTop), mat, Priority: 1));
    }

    private static IReadOnlyList<EmPoint> Rect(double x0, double y0, double x1, double y1) =>
        [new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1)];

    private static IReadOnlyList<EmPoint> Trapezoid(double xc, double y0, double t, double w1, double w2) =>
        [new(xc - 0.5 * w1, y0), new(xc + 0.5 * w1, y0), new(xc + 0.5 * w2, y0 + t), new(xc - 0.5 * w2, y0 + t)];

    private static IReadOnlyList<LineStructureSpec> BuildSpecs()
    {
        var list = new List<LineStructureSpec>();
        void Add(LineStructureKind kind, string name, LineStructureCategory cat,
            bool diff, int below, int above, bool top, bool bot, CoplanarStyle cpw, int coats,
            bool broadside = false, int broadsideLayers = 0, bool gap = false, bool cutout = false)
            => list.Add(new(kind, name, cat, diff, below, above, top, bot, cpw, coats, broadside, broadsideLayers, gap, cutout));

        const LineStructureCategory SE = LineStructureCategory.SingleEnded;
        const LineStructureCategory DF = LineStructureCategory.Differential;
        const LineStructureCategory NG = LineStructureCategory.DifferentialWithoutGround;
        const LineStructureCategory SS = LineStructureCategory.SurfaceCoplanarSingle;
        const LineStructureCategory CS = LineStructureCategory.CoatedCoplanarSingle;
        const LineStructureCategory ES = LineStructureCategory.EmbeddedCoplanarSingle;
        const LineStructureCategory OS = LineStructureCategory.OffsetCoplanarSingle;
        const LineStructureCategory CD = LineStructureCategory.CoplanarDifferential;
        const LineStructureCategory KS = LineStructureCategory.CutoutSingle;
        const LineStructureCategory KD = LineStructureCategory.CutoutDifferential;
        const CoplanarStyle N = CoplanarStyle.None;
        const CoplanarStyle W = CoplanarStyle.Waveguide;
        const CoplanarStyle P = CoplanarStyle.Strips;

        Add(LineStructureKind.SurfaceMicrostrip1B, "Surface Microstrip 1B", SE, false, 1, 0, false, true, N, 0);
        Add(LineStructureKind.SurfaceMicrostrip2B, "Surface Microstrip 2B", SE, false, 2, 0, false, true, N, 0);
        Add(LineStructureKind.CoatedMicrostrip1B, "Coated Microstrip 1B", SE, false, 1, 0, false, true, N, 1);
        Add(LineStructureKind.CoatedMicrostrip2B, "Coated Microstrip 2B", SE, false, 2, 0, false, true, N, 1);
        Add(LineStructureKind.DualCoatedMicrostrip1B, "Dual Coated Microstrip 1B", SE, false, 1, 0, false, true, N, 2);
        Add(LineStructureKind.DualCoatedMicrostrip2B, "Dual Coated Microstrip 2B", SE, false, 2, 0, false, true, N, 2);
        Add(LineStructureKind.EmbeddedMicrostrip1B1A, "Embedded Microstrip 1B1A", SE, false, 1, 1, false, true, N, 0);
        Add(LineStructureKind.EmbeddedMicrostrip1B2A, "Embedded Microstrip 1B2A", SE, false, 1, 2, false, true, N, 0);
        Add(LineStructureKind.EmbeddedMicrostrip1E1B1A, "Embedded Microstrip 1E1B1A", SE, false, 1, 1, false, true, N, 0);
        Add(LineStructureKind.EmbeddedMicrostrip1E1B2A, "Embedded Microstrip 1E1B2A", SE, false, 1, 2, false, true, N, 0);
        Add(LineStructureKind.EmbeddedMicrostrip2B1A, "Embedded Microstrip 2B1A", SE, false, 2, 1, false, true, N, 0);
        Add(LineStructureKind.EmbeddedMicrostrip2B2A, "Embedded Microstrip 2B2A", SE, false, 2, 2, false, true, N, 0);
        Add(LineStructureKind.OffsetStripline1B1A, "Offset Stripline 1B1A", SE, false, 1, 1, true, true, N, 0);
        Add(LineStructureKind.OffsetStripline1B2A, "Offset Stripline 1B2A", SE, false, 1, 2, true, true, N, 0);
        Add(LineStructureKind.OffsetStripline2B1A, "Offset Stripline 2B1A", SE, false, 2, 1, true, true, N, 0);
        Add(LineStructureKind.OffsetStripline2B2A, "Offset Stripline 2B2A", SE, false, 2, 2, true, true, N, 0);

        Add(LineStructureKind.EdgeCoupledSurfaceMicrostrip1B, "Edge-Coupled Surface Microstrip 1B", DF, true, 1, 0, false, true, N, 0);
        Add(LineStructureKind.EdgeCoupledSurfaceMicrostrip2B, "Edge-Coupled Surface Microstrip 2B", DF, true, 2, 0, false, true, N, 0);
        Add(LineStructureKind.EdgeCoupledCoatedMicrostrip1B, "Edge-Coupled Coated Microstrip 1B", DF, true, 1, 0, false, true, N, 1);
        Add(LineStructureKind.EdgeCoupledCoatedMicrostrip2B, "Edge-Coupled Coated Microstrip 2B", DF, true, 2, 0, false, true, N, 1);
        Add(LineStructureKind.EdgeCoupledDualCoatedMicrostrip1B, "Edge-Coupled Dual Coated Microstrip 1B", DF, true, 1, 0, false, true, N, 2);
        Add(LineStructureKind.EdgeCoupledDualCoatedMicrostrip2B, "Edge-Coupled Dual Coated Microstrip 2B", DF, true, 2, 0, false, true, N, 2);
        Add(LineStructureKind.EdgeCoupledEmbeddedMicrostrip1B1A, "Edge-Coupled Embedded Microstrip 1B1A", DF, true, 1, 1, false, true, N, 0);
        Add(LineStructureKind.EdgeCoupledEmbeddedMicrostrip1B2A, "Edge-Coupled Embedded Microstrip 1B2A", DF, true, 1, 2, false, true, N, 0);
        Add(LineStructureKind.EdgeCoupledEmbeddedMicrostrip1E1B1A, "Edge-Coupled Embedded Microstrip 1E1B1A", DF, true, 1, 1, false, true, N, 0);
        Add(LineStructureKind.EdgeCoupledEmbeddedMicrostrip1E1B2A, "Edge-Coupled Embedded Microstrip 1E1B2A", DF, true, 1, 2, false, true, N, 0);
        Add(LineStructureKind.EdgeCoupledEmbeddedMicrostrip2B1A, "Edge-Coupled Embedded Microstrip 2B1A", DF, true, 2, 1, false, true, N, 0);
        Add(LineStructureKind.EdgeCoupledEmbeddedMicrostrip2B2A, "Edge-Coupled Embedded Microstrip 2B2A", DF, true, 2, 2, false, true, N, 0);
        Add(LineStructureKind.EdgeCoupledEmbeddedMicrostrip1B1A1R, "Edge-Coupled Embedded Microstrip 1B1A1R", DF, true, 1, 1, false, true, N, 0, gap: true);
        Add(LineStructureKind.EdgeCoupledEmbeddedMicrostrip1B2A1R, "Edge-Coupled Embedded Microstrip 1B2A1R", DF, true, 1, 2, false, true, N, 0, gap: true);
        Add(LineStructureKind.EdgeCoupledEmbeddedMicrostrip2B1A1R, "Edge-Coupled Embedded Microstrip 2B1A1R", DF, true, 2, 1, false, true, N, 0, gap: true);
        Add(LineStructureKind.EdgeCoupledEmbeddedMicrostrip2B2A1R, "Edge-Coupled Embedded Microstrip 2B2A1R", DF, true, 2, 2, false, true, N, 0, gap: true);
        Add(LineStructureKind.EdgeCoupledOffsetStripline1B1A, "Edge-Coupled Offset Stripline 1B1A", DF, true, 1, 1, true, true, N, 0);
        Add(LineStructureKind.EdgeCoupledOffsetStripline1B2A, "Edge-Coupled Offset Stripline 1B2A", DF, true, 1, 2, true, true, N, 0);
        Add(LineStructureKind.EdgeCoupledOffsetStripline2B1A, "Edge-Coupled Offset Stripline 2B1A", DF, true, 2, 1, true, true, N, 0);
        Add(LineStructureKind.EdgeCoupledOffsetStripline2B2A, "Edge-Coupled Offset Stripline 2B2A", DF, true, 2, 2, true, true, N, 0);
        Add(LineStructureKind.EdgeCoupledOffsetStripline1B1A1R, "Edge-Coupled Offset Stripline 1B1A1R", DF, true, 1, 1, true, true, N, 0, gap: true);
        Add(LineStructureKind.EdgeCoupledOffsetStripline1B2A1R, "Edge-Coupled Offset Stripline 1B2A1R", DF, true, 1, 2, true, true, N, 0, gap: true);
        Add(LineStructureKind.EdgeCoupledOffsetStripline2B1A1R, "Edge-Coupled Offset Stripline 2B1A1R", DF, true, 2, 1, true, true, N, 0, gap: true);
        Add(LineStructureKind.BroadsideStripline2S, "Broadside Stripline 2S", DF, true, 1, 0, true, true, N, 0, broadside: true, broadsideLayers: 2);
        Add(LineStructureKind.BroadsideStripline1E2S, "Broadside Stripline 1E2S", DF, true, 1, 0, true, true, N, 0, broadside: true, broadsideLayers: 2);
        Add(LineStructureKind.BroadsideStripline3S, "Broadside Stripline 3S", DF, true, 1, 1, true, true, N, 0, broadside: true, broadsideLayers: 3);
        Add(LineStructureKind.BroadsideStripline1E3S, "Broadside Stripline 1E3S", DF, true, 1, 1, true, true, N, 0, broadside: true, broadsideLayers: 3);

        Add(LineStructureKind.EdgeCoupledSurfaceWithoutGnd1B, "Edge-Coupled Surface Without Gnd 1B", NG, true, 1, 0, false, false, N, 0);
        Add(LineStructureKind.EdgeCoupledSurfaceWithoutGnd2B, "Edge-Coupled Surface Without Gnd 2B", NG, true, 2, 0, false, false, N, 0);
        Add(LineStructureKind.EdgeCoupledCoatedWithoutGnd1B, "Edge-Coupled Coated Without Gnd 1B", NG, true, 1, 0, false, false, N, 1);
        Add(LineStructureKind.EdgeCoupledCoatedWithoutGnd2B, "Edge-Coupled Coated Without Gnd 2B", NG, true, 2, 0, false, false, N, 1);
        Add(LineStructureKind.EdgeCoupledEmbeddedWithoutGnd1B1A, "Edge-Coupled Embedded Without Gnd 1B1A", NG, true, 1, 1, false, false, N, 0);
        Add(LineStructureKind.EdgeCoupledEmbeddedWithoutGnd1B2A, "Edge-Coupled Embedded Without Gnd 1B2A", NG, true, 1, 2, false, false, N, 0);
        Add(LineStructureKind.EdgeCoupledEmbeddedWithoutGnd2B1A, "Edge-Coupled Embedded Without Gnd 2B1A", NG, true, 2, 1, false, false, N, 0);
        Add(LineStructureKind.BroadsideWithoutGnd2S, "Broadside Without Gnd 2S", NG, true, 1, 0, false, false, N, 0, broadside: true, broadsideLayers: 2);

        void Cpw(LineStructureKind kind, string name, LineStructureCategory cat, bool diff, int below, int above, bool top, bool bot, CoplanarStyle style, int coats)
            => Add(kind, name, cat, diff, below, above, top, bot, style, coats);

        Cpw(LineStructureKind.SurfaceCoplanarStrips1B, "Surface Coplanar Strips 1B", SS, false, 1, 0, false, false, P, 0);
        Cpw(LineStructureKind.SurfaceCoplanarStrips2B, "Surface Coplanar Strips 2B", SS, false, 2, 0, false, false, P, 0);
        Cpw(LineStructureKind.SurfaceCoplanarStripsWithLowerGnd1B, "Surface Coplanar Strips With Lower Gnd 1B", SS, false, 1, 0, false, true, P, 0);
        Cpw(LineStructureKind.SurfaceCoplanarStripsWithLowerGnd2B, "Surface Coplanar Strips With Lower Gnd 2B", SS, false, 2, 0, false, true, P, 0);
        Cpw(LineStructureKind.SurfaceCoplanarWaveguide1B, "Surface Coplanar Waveguide 1B", SS, false, 1, 0, false, false, W, 0);
        Cpw(LineStructureKind.SurfaceCoplanarWaveguide2B, "Surface Coplanar Waveguide 2B", SS, false, 2, 0, false, false, W, 0);
        Cpw(LineStructureKind.SurfaceCoplanarWaveguideWithLowerGnd1B, "Surface Coplanar Waveguide With Lower Gnd 1B", SS, false, 1, 0, false, true, W, 0);
        Cpw(LineStructureKind.SurfaceCoplanarWaveguideWithLowerGnd2B, "Surface Coplanar Waveguide With Lower Gnd 2B", SS, false, 2, 0, false, true, W, 0);

        Cpw(LineStructureKind.CoatedCoplanarStrips1B, "Coated Coplanar Strips 1B", CS, false, 1, 0, false, false, P, 1);
        Cpw(LineStructureKind.CoatedCoplanarStrips2B, "Coated Coplanar Strips 2B", CS, false, 2, 0, false, false, P, 1);
        Cpw(LineStructureKind.CoatedCoplanarStripsWithLowerGnd1B, "Coated Coplanar Strips With Lower Gnd 1B", CS, false, 1, 0, false, true, P, 1);
        Cpw(LineStructureKind.CoatedCoplanarStripsWithLowerGnd2B, "Coated Coplanar Strips With Lower Gnd 2B", CS, false, 2, 0, false, true, P, 1);
        Cpw(LineStructureKind.DualCoatedCoplanarStripsWithLowerGnd1B, "Dual Coated Coplanar Strips With Lower Gnd 1B", CS, false, 1, 0, false, true, P, 2);
        Cpw(LineStructureKind.DualCoatedCoplanarStripsWithLowerGnd2B, "Dual Coated Coplanar Strips With Lower Gnd 2B", CS, false, 2, 0, false, true, P, 2);
        Cpw(LineStructureKind.CoatedCoplanarWaveguide1B, "Coated Coplanar Waveguide 1B", CS, false, 1, 0, false, false, W, 1);
        Cpw(LineStructureKind.CoatedCoplanarWaveguide2B, "Coated Coplanar Waveguide 2B", CS, false, 2, 0, false, false, W, 1);
        Cpw(LineStructureKind.CoatedCoplanarWaveguideWithLowerGnd1B, "Coated Coplanar Waveguide With Lower Gnd 1B", CS, false, 1, 0, false, true, W, 1);
        Cpw(LineStructureKind.CoatedCoplanarWaveguideWithLowerGnd2B, "Coated Coplanar Waveguide With Lower Gnd 2B", CS, false, 2, 0, false, true, W, 1);
        Cpw(LineStructureKind.DualCoatedCoplanarWaveguideWithLowerGnd1B, "Dual Coated Coplanar Waveguide With Lower Gnd 1B", CS, false, 1, 0, false, true, W, 2);
        Cpw(LineStructureKind.DualCoatedCoplanarWaveguideWithLowerGnd2B, "Dual Coated Coplanar Waveguide With Lower Gnd 2B", CS, false, 2, 0, false, true, W, 2);

        Cpw(LineStructureKind.EmbeddedCoplanarStrips1B1A, "Embedded Coplanar Strips 1B1A", ES, false, 1, 1, false, false, P, 0);
        Cpw(LineStructureKind.EmbeddedCoplanarStrips2B1A, "Embedded Coplanar Strips 2B1A", ES, false, 2, 1, false, false, P, 0);
        Cpw(LineStructureKind.EmbeddedCoplanarStripsWithLowerGnd1B1A, "Embedded Coplanar Strips With Lower Gnd 1B1A", ES, false, 1, 1, false, true, P, 0);
        Cpw(LineStructureKind.EmbeddedCoplanarStripsWithLowerGnd2B1A, "Embedded Coplanar Strips With Lower Gnd 2B1A", ES, false, 2, 1, false, true, P, 0);
        Cpw(LineStructureKind.EmbeddedCoplanarWaveguide1B1A, "Embedded Coplanar Waveguide 1B1A", ES, false, 1, 1, false, false, W, 0);
        Cpw(LineStructureKind.EmbeddedCoplanarWaveguide2B1A, "Embedded Coplanar Waveguide 2B1A", ES, false, 2, 1, false, false, W, 0);
        Cpw(LineStructureKind.EmbeddedCoplanarWaveguideWithLowerGnd1B1A, "Embedded Coplanar Waveguide With Lower Gnd 1B1A", ES, false, 1, 1, false, true, W, 0);
        Cpw(LineStructureKind.EmbeddedCoplanarWaveguideWithLowerGnd2B1A, "Embedded Coplanar Waveguide With Lower Gnd 2B1A", ES, false, 2, 1, false, true, W, 0);

        Cpw(LineStructureKind.OffsetCoplanarStrips1B1A, "Offset Coplanar Strips 1B1A", OS, false, 1, 1, true, true, P, 0);
        Cpw(LineStructureKind.OffsetCoplanarStrips1B2A, "Offset Coplanar Strips 1B2A", OS, false, 1, 2, true, true, P, 0);
        Cpw(LineStructureKind.OffsetCoplanarStrips2B1A, "Offset Coplanar Strips 2B1A", OS, false, 2, 1, true, true, P, 0);
        Cpw(LineStructureKind.OffsetCoplanarStrips2B2A, "Offset Coplanar Strips 2B2A", OS, false, 2, 2, true, true, P, 0);
        Cpw(LineStructureKind.OffsetCoplanarWaveguide1B1A, "Offset Coplanar Waveguide 1B1A", OS, false, 1, 1, true, true, W, 0);
        Cpw(LineStructureKind.OffsetCoplanarWaveguide1B2A, "Offset Coplanar Waveguide 1B2A", OS, false, 1, 2, true, true, W, 0);
        Cpw(LineStructureKind.OffsetCoplanarWaveguide2B1A, "Offset Coplanar Waveguide 2B1A", OS, false, 2, 1, true, true, W, 0);
        Cpw(LineStructureKind.OffsetCoplanarWaveguide2B2A, "Offset Coplanar Waveguide 2B2A", OS, false, 2, 2, true, true, W, 0);

        Cpw(LineStructureKind.DiffSurfaceCoplanarStrips1B, "Diff Surface Coplanar Strips 1B", CD, true, 1, 0, false, false, P, 0);
        Cpw(LineStructureKind.DiffSurfaceCoplanarStrips2B, "Diff Surface Coplanar Strips 2B", CD, true, 2, 0, false, false, P, 0);
        Cpw(LineStructureKind.DiffSurfaceCoplanarStripsWithLowerGnd1B, "Diff Surface Coplanar Strips With Lower Gnd 1B", CD, true, 1, 0, false, true, P, 0);
        Cpw(LineStructureKind.DiffSurfaceCoplanarStripsWithLowerGnd2B, "Diff Surface Coplanar Strips With Lower Gnd 2B", CD, true, 2, 0, false, true, P, 0);
        Cpw(LineStructureKind.DiffSurfaceCoplanarWaveguide1B, "Diff Surface Coplanar Waveguide 1B", CD, true, 1, 0, false, false, W, 0);
        Cpw(LineStructureKind.DiffSurfaceCoplanarWaveguide2B, "Diff Surface Coplanar Waveguide 2B", CD, true, 2, 0, false, false, W, 0);
        Cpw(LineStructureKind.DiffSurfaceCoplanarWaveguideWithLowerGnd1B, "Diff Surface Coplanar Waveguide With Lower Gnd 1B", CD, true, 1, 0, false, true, W, 0);
        Cpw(LineStructureKind.DiffSurfaceCoplanarWaveguideWithLowerGnd2B, "Diff Surface Coplanar Waveguide With Lower Gnd 2B", CD, true, 2, 0, false, true, W, 0);
        Cpw(LineStructureKind.DiffCoatedCoplanarStrips1B, "Diff Coated Coplanar Strips 1B", CD, true, 1, 0, false, false, P, 1);
        Cpw(LineStructureKind.DiffCoatedCoplanarStrips2B, "Diff Coated Coplanar Strips 2B", CD, true, 2, 0, false, false, P, 1);
        Cpw(LineStructureKind.DiffCoatedCoplanarStripsWithLowerGnd1B, "Diff Coated Coplanar Strips With Lower Gnd 1B", CD, true, 1, 0, false, true, P, 1);
        Cpw(LineStructureKind.DiffCoatedCoplanarStripsWithLowerGnd2B, "Diff Coated Coplanar Strips With Lower Gnd 2B", CD, true, 2, 0, false, true, P, 1);
        Cpw(LineStructureKind.DiffDualCoatedCoplanarStripsWithLowerGnd1B, "Diff Dual Coated Coplanar Strips With Lower Gnd 1B", CD, true, 1, 0, false, true, P, 2);
        Cpw(LineStructureKind.DiffDualCoatedCoplanarStripsWithLowerGnd2B, "Diff Dual Coated Coplanar Strips With Lower Gnd 2B", CD, true, 2, 0, false, true, P, 2);
        Cpw(LineStructureKind.DiffCoatedCoplanarWaveguide1B, "Diff Coated Coplanar Waveguide 1B", CD, true, 1, 0, false, false, W, 1);
        Cpw(LineStructureKind.DiffCoatedCoplanarWaveguide2B, "Diff Coated Coplanar Waveguide 2B", CD, true, 2, 0, false, false, W, 1);
        Cpw(LineStructureKind.DiffCoatedCoplanarWaveguideWithLowerGnd1B, "Diff Coated Coplanar Waveguide With Lower Gnd 1B", CD, true, 1, 0, false, true, W, 1);
        Cpw(LineStructureKind.DiffCoatedCoplanarWaveguideWithLowerGnd2B, "Diff Coated Coplanar Waveguide With Lower Gnd 2B", CD, true, 2, 0, false, true, W, 1);
        Cpw(LineStructureKind.DiffDualCoatedCoplanarWaveguideWithLowerGnd1B, "Diff Dual Coated Coplanar Waveguide With Lower Gnd 1B", CD, true, 1, 0, false, true, W, 2);
        Cpw(LineStructureKind.DiffDualCoatedCoplanarWaveguideWithLowerGnd2B, "Diff Dual Coated Coplanar Waveguide With Lower Gnd 2B", CD, true, 2, 0, false, true, W, 2);
        Cpw(LineStructureKind.DiffEmbeddedCoplanarStrips1B1A, "Diff Embedded Coplanar Strips 1B1A", CD, true, 1, 1, false, false, P, 0);
        Cpw(LineStructureKind.DiffEmbeddedCoplanarStrips2B1A, "Diff Embedded Coplanar Strips 2B1A", CD, true, 2, 1, false, false, P, 0);
        Cpw(LineStructureKind.DiffEmbeddedCoplanarStripsWithLowerGnd1B1A, "Diff Embedded Coplanar Strips With Lower Gnd 1B1A", CD, true, 1, 1, false, true, P, 0);
        Cpw(LineStructureKind.DiffEmbeddedCoplanarStripsWithLowerGnd2B1A, "Diff Embedded Coplanar Strips With Lower Gnd 2B1A", CD, true, 2, 1, false, true, P, 0);
        Cpw(LineStructureKind.DiffEmbeddedCoplanarWaveguide1B1A, "Diff Embedded Coplanar Waveguide 1B1A", CD, true, 1, 1, false, false, W, 0);
        Cpw(LineStructureKind.DiffEmbeddedCoplanarWaveguide2B1A, "Diff Embedded Coplanar Waveguide 2B1A", CD, true, 2, 1, false, false, W, 0);
        Cpw(LineStructureKind.DiffEmbeddedCoplanarWaveguideWithLowerGnd1B1A, "Diff Embedded Coplanar Waveguide With Lower Gnd 1B1A", CD, true, 1, 1, false, true, W, 0);
        Cpw(LineStructureKind.DiffEmbeddedCoplanarWaveguideWithLowerGnd2B1A, "Diff Embedded Coplanar Waveguide With Lower Gnd 2B1A", CD, true, 2, 1, false, true, W, 0);
        Cpw(LineStructureKind.DiffOffsetCoplanarStrips1B1A, "Diff Offset Coplanar Strips 1B1A", CD, true, 1, 1, true, true, P, 0);
        Cpw(LineStructureKind.DiffOffsetCoplanarStrips1B2A, "Diff Offset Coplanar Strips 1B2A", CD, true, 1, 2, true, true, P, 0);
        Cpw(LineStructureKind.DiffOffsetCoplanarStrips2B1A, "Diff Offset Coplanar Strips 2B1A", CD, true, 2, 1, true, true, P, 0);
        Cpw(LineStructureKind.DiffOffsetCoplanarStrips2B2A, "Diff Offset Coplanar Strips 2B2A", CD, true, 2, 2, true, true, P, 0);
        Cpw(LineStructureKind.DiffOffsetCoplanarWaveguide1B1A, "Diff Offset Coplanar Waveguide 1B1A", CD, true, 1, 1, true, true, W, 0);
        Cpw(LineStructureKind.DiffOffsetCoplanarWaveguide1B2A, "Diff Offset Coplanar Waveguide 1B2A", CD, true, 1, 2, true, true, W, 0);
        Cpw(LineStructureKind.DiffOffsetCoplanarWaveguide2B1A, "Diff Offset Coplanar Waveguide 2B1A", CD, true, 2, 1, true, true, W, 0);
        Cpw(LineStructureKind.DiffOffsetCoplanarWaveguide2B2A, "Diff Offset Coplanar Waveguide 2B2A", CD, true, 2, 2, true, true, W, 0);

        Add(LineStructureKind.CoatedCoplanarWithCutoutGround2B, "Coated Coplanar With Cutout Ground 2B", KS, false, 2, 0, false, false, W, 1, cutout: true);
        Add(LineStructureKind.CoatedCoplanarWithCutoutGround3B, "Coated Coplanar With Cutout Ground 3B", KS, false, 2, 1, false, false, W, 1, cutout: true);
        Add(LineStructureKind.EmbeddedCoplanarWithCutoutGround1B2A, "Embedded Coplanar With Cutout Ground 1B2A", KS, false, 1, 2, false, false, W, 0, cutout: true);
        Add(LineStructureKind.OffsetCoplanarWithCutoutGround1B2A, "Offset Coplanar With Cutout Ground 1B2A", KS, false, 1, 2, true, false, W, 0, cutout: true);
        Add(LineStructureKind.OffsetCoplanarWithCutoutGround2B1A, "Offset Coplanar With Cutout Ground 2B1A", KS, false, 2, 1, true, false, W, 0, cutout: true);
        Add(LineStructureKind.OffsetCoplanarWithCutoutGround2B2A, "Offset Coplanar With Cutout Ground 2B2A", KS, false, 2, 2, true, false, W, 0, cutout: true);
        Add(LineStructureKind.DiffCoatedCoplanarWithCutoutGround2B, "Diff Coated Coplanar With Cutout Ground 2B", KD, true, 2, 0, false, false, W, 1, cutout: true);
        Add(LineStructureKind.DiffCoatedCoplanarWithCutoutGround3B, "Diff Coated Coplanar With Cutout Ground 3B", KD, true, 2, 1, false, false, W, 1, cutout: true);
        Add(LineStructureKind.DiffEmbeddedCoplanarWithCutoutGround1B2A, "Diff Embedded Coplanar With Cutout Ground 1B2A", KD, true, 1, 2, false, false, W, 0, cutout: true);
        Add(LineStructureKind.DiffOffsetCoplanarWithCutoutGround1B2A, "Diff Offset Coplanar With Cutout Ground 1B2A", KD, true, 1, 2, true, false, W, 0, cutout: true);
        Add(LineStructureKind.DiffOffsetCoplanarWithCutoutGround2B1A, "Diff Offset Coplanar With Cutout Ground 2B1A", KD, true, 2, 1, true, false, W, 0, cutout: true);
        Add(LineStructureKind.DiffOffsetCoplanarWithCutoutGround2B2A, "Diff Offset Coplanar With Cutout Ground 2B2A", KD, true, 2, 2, true, false, W, 0, cutout: true);

        return list;
    }
}
