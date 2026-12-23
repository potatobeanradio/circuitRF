// The planar run's conductor-thickness correction (PlanarThicknessCorrection, opt-in through the .cem's
// ConductorThicknessCorrection) and the technology's conductor roughness (StackupLayer.RoughnessRmsM)
// reaching the EM kernels and the microstrip circuit models.

using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Schematic;
using CircuitRF.Engine.Mom;
using CircuitRF.Ui.Layout;
using Xunit;

namespace CircuitRF.Ui.Tests.Em;

public sealed class ConductorThicknessAndRoughnessTests
{
    private const int Dbu = LayoutUnits.DefaultDbuPerMicron;
    private static readonly LayerKey TopCopper = new(1, 0);
    private static long Um(double um) => (long)Math.Round(um * Dbu);
    private static EmPoint P(double xUm, double yUm) => new(xUm * 1e-6, yUm * 1e-6);

    private static PlanarPolygon Rect(double x0, double y0, double x1, double y1) =>
        new([P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1)]);

    // ── calibration ──────────────────────────────────────────────────────────────────────────────

    /// <summary>A plain microstrip: 35 µm copper on 1.6 mm FR-4, the strip's band from h to h + t.</summary>
    private static (PlanarThicknessCalibration Cal, double H, double T) Fr4Line(double wUm)
    {
        const double h = 1.6e-3, t = 35e-6;
        var regions = PlanarThicknessCorrection.RegionsFor([(0.0, h, new EmMaterial(4.4, 0.02))], 0, 0, h);
        var (cal, refusal) = PlanarThicknessCorrection.Calibrate(regions, h, h + t, h, wUm * 1e-6);
        Assert.True(cal is not null, refusal);
        return (cal!, h, t);
    }

    [Fact]
    public void TheCalibration_WidensTheSheet_ByAboutWhatTheClosedFormThicknessCorrectionSays()
    {
        var (cal, h, t) = Fr4Line(3000);
        Assert.True(cal.Z0SheetDrawn > cal.Z0Thick, "a zero-thickness sheet must read Z0 HIGHER than the thick strip");
        Assert.InRange(cal.Z0Thick, 45, 55);                                     // a ~50 Ω line

        // Hammerstad-Jensen's own effective-width offset is the independent reference: same physics,
        // closed form. The 2-D solve must land in its neighbourhood, not on it.
        HammerstadJensen.ThicknessCorrectedWidths(3e-3 / h, t / h, 4.4, out double u1, out _);
        double hj = (u1 - 3e-3 / h) * h;
        Assert.InRange(cal.DeltaWM / hj, 0.6, 1.6);
        Assert.InRange(cal.DeltaWM, 0.5 * t, 4 * t);
    }

    [Fact]
    public void TheCalibration_IsTheThicknessesOwnEffect_SoNoThicknessMeansNoCorrection()
    {
        var regions = PlanarThicknessCorrection.RegionsFor([(0.0, 1.6e-3, new EmMaterial(4.4, 0.02))], 0, 0, 1.6e-3);
        var (cal, refusal) = PlanarThicknessCorrection.Calibrate(regions, 1.6e-3, 1.6e-3, 1.6e-3, 3e-3);
        Assert.Null(cal);
        Assert.NotNull(refusal);
    }

    /// <summary>A sheet at the TOP of its band is calibrated in the planar run's medium, which fills the band from below: the
    /// offset is the thickness's, in the neighbourhood of the sheet-at-the-bottom one. In the strip's own surroundings it
    /// comes out several times too wide.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheCalibration_OfASheetAtTheTop_IsTakenInTheRunsOwnMedium(bool film)
    {
        const double u = 1e-6, h = 100 * u, t = 2 * u, w = 20 * u;
        var body = new EmMaterial(10, 0.001);
        (double, double, EmMaterial)[] stack = film ? [(0, h, body), (h + t, h + t + 0.2 * u, new EmMaterial(7, 0.001))] : [(0, h, body)];
        var regions = PlanarThicknessCorrection.RegionsFor(stack, 0, 0, h + 2 * t);
        var (cal, refusal) = PlanarThicknessCorrection.Calibrate(regions, h, h + t, h + t, w);
        Assert.True(cal is not null, refusal);
        HammerstadJensen.ThicknessCorrectedWidths(w / h, t / h, 10, out double u1, out _);
        Assert.InRange(cal!.DeltaWM / ((u1 - w / h) * h), 0.4, 1.6);
    }

    // ── growing the outlines ─────────────────────────────────────────────────────────────────────

    /// <summary>ΔW is an isolated strip's; a pair of edges across a gap needs less, so it never takes more than half a gap. Two
    /// conductors and the turns of one are the same question, and a curved gap reads as a straight one.</summary>
    [Fact]
    public void TheOffset_IsHeldToHalfTheNarrowestGap()
    {
        var a = Rect(0, 0, 1000, 100);
        Assert.Equal(20e-6, PlanarThicknessCorrection.HeldToGaps([a, Rect(0, 150, 1000, 250)], 20e-6), 12);   // 50 µm apart
        Assert.InRange(PlanarThicknessCorrection.HeldToGaps([a, Rect(0, 125, 1000, 225)], 20e-6), 12.2e-6, 12.5e-6);
        var u = new PlanarPolygon([P(0, 0), P(1000, 0), P(1000, 100), P(100, 100), P(100, 125), P(1000, 125), P(1000, 225), P(0, 225)]);
        Assert.InRange(PlanarThicknessCorrection.HeldToGaps([u], 20e-6), 12.2e-6, 12.5e-6);

        // Two turns of a round coil, 25 µm apart, as one conductor.
        EmPoint At(double k, double r) => P(r * Math.Cos(Math.PI * k / 90), r * Math.Sin(Math.PI * k / 90));
        double R(double k) => 300 + 125 * k / 180;
        var coil = new PlanarPolygon([.. Enumerable.Range(0, 361).Select(k => At(k, R(k) - 50)), .. Enumerable.Range(0, 361).Reverse().Select(k => At(k, R(k) + 50))]);
        double held = PlanarThicknessCorrection.HeldToGaps([coil], 24.9e-6);
        Assert.InRange(held, 11e-6, 12.6e-6);
        var (grown, decline, _) = PlanarThicknessCorrection.Grow([coil], held, []);
        Assert.Null(decline);
        Assert.Single(grown!);
    }

    /// <summary>A capacitor's top plate keeps its drawn area over the bottom one, and the strap that leaves it still widens.</summary>
    [Fact]
    public void OverAThinFilm_NothingIsAdded_AndTheStrapStillWidens()
    {
        var top = new PlanarPolygon([P(0, 0), P(50, 0), P(50, 20), P(100, 20), P(100, 30), P(50, 30), P(50, 50), P(0, 50)]);
        var (grown, _, _) = PlanarThicknessCorrection.Grow([top], 1.8e-6, []);
        var held = Assert.Single(PlanarThicknessCorrection.HeldOver([top], grown!, [Rect(-5, -5, 55, 55)])!);
        Assert.Equal(0, held.Bounds().MinX, 9);
        Assert.Equal(50e-6, held.Bounds().MaxY, 9);
        Assert.True(held.Contains(80e-6, 30.5e-6) && !held.Contains(48e-6, 50.5e-6));
        Assert.Null(PlanarThicknessCorrection.HeldOver([top], grown!, [Rect(200, 0, 250, 50)]));
    }

    [Fact]
    public void ATightGap_HoldsTheOffset_AndTheRunSaysSo()
    {
        var shapes = PortedLine(3000, 20000);
        shapes.Add(new RectShape { Layer = TopCopper, X1 = Um(5000), Y1 = Um(1540), X2 = Um(15000), Y2 = Um(3000) });   // 40 µm from the line
        var x = PlanarExtractor.Extract(shapes, StarterTechnologies.Pcb2Layer(), Dbu, 5e9,
                                        EmExtractionSettings.Default with { ConductorThicknessCorrection = true });
        Assert.True(x.Ok, x.Refusal);
        var line = Assert.Single(x.Problem!.Layers).Polygons.First(p => p.Bounds().MinY < 0).Bounds();
        Assert.InRange(line.MaxY - line.MinY - 3000e-6, 19e-6, 20.1e-6);
        Assert.Contains(x.Notes, n => n.Contains("held to half the narrowest gap", StringComparison.Ordinal));
    }

    [Fact]
    public void Growing_WidensALine_AndHoldsBothPortEdgesWhereTheyAreDrawn()
    {
        var line = Rect(0, -400, 5000, 400);
        var (grown, decline, held) = PlanarThicknessCorrection.Grow([line], 30e-6, [P(0, 0), P(5000, 0)]);
        Assert.Null(decline);
        Assert.Equal(2, held);
        var (x0, y0, x1, y1) = Assert.Single(grown!).Bounds();
        Assert.Equal(0, x0, 9);
        Assert.Equal(5000e-6, x1, 9);                                            // length unchanged
        Assert.Equal(-415e-6, y0, 9);                                            // ΔW/2 = 15 µm per side
        Assert.Equal(415e-6, y1, 9);
    }

    [Fact]
    public void Growing_WithNoPorts_GrowsEveryEdge()
    {
        var (grown, _, held) = PlanarThicknessCorrection.Grow([Rect(0, 0, 1000, 500)], 20e-6, []);
        Assert.Equal(0, held);
        var (x0, y0, x1, y1) = Assert.Single(grown!).Bounds();
        Assert.Equal(-10e-6, x0, 9);
        Assert.Equal(1010e-6, x1, 9);
        Assert.Equal(-10e-6, y0, 9);
        Assert.Equal(510e-6, y1, 9);
    }

    [Fact]
    public void Growing_IsDeclined_WhenItWouldJoinTwoConductors()
    {
        // 20 µm apart, ΔW = 30 µm: they would touch, shorting two nets.
        var (grown, decline, _) = PlanarThicknessCorrection.Grow(
            [Rect(0, 0, 1000, 500), Rect(0, 520, 1000, 1000)], 30e-6, []);
        Assert.Null(grown);
        Assert.Contains("closer than", decline);
    }

    [Fact]
    public void Growing_IsDeclined_WhenItWouldCloseASlotInsideOneConductor()
    {
        // A U whose slot is 20 µm wide; ΔW = 30 µm would close it into a hole.
        var u = new PlanarPolygon([P(0, 0), P(1000, 0), P(1000, 1000), P(510, 1000), P(510, 200),
                                   P(490, 200), P(490, 1000), P(0, 1000)]);
        var (grown, decline, _) = PlanarThicknessCorrection.Grow([u], 30e-6, []);
        Assert.Null(grown);
        Assert.Contains("slot or hole", decline);
    }

    [Fact]
    public void Growing_ACurvedOutline_IsNotMistakenForAClosedGap()
    {
        // A flattened quarter ring (radii 300 / 1000 µm, 32 chords per arc): every edge is short and
        // half of them are concave, which a careless closing test reads as filled area.
        var ring = new List<EmPoint>();
        for (int i = 0; i <= 32; i++) { double a = i * Math.PI / 64; ring.Add(P(1000 * Math.Cos(a), 1000 * Math.Sin(a))); }
        for (int i = 32; i >= 0; i--) { double a = i * Math.PI / 64; ring.Add(P(300 * Math.Cos(a), 300 * Math.Sin(a))); }
        var (grown, decline, _) = PlanarThicknessCorrection.Grow([new PlanarPolygon(ring)], 30e-6, []);
        Assert.Null(decline);
        Assert.True(Assert.Single(grown!).Area() > new PlanarPolygon(ring).Area());
    }

    [Fact]
    public void TheReferenceWidth_IsThePortWidth_WhenThereArePorts()
    {
        var line = Rect(0, -400, 5000, 400);
        Assert.Equal(800e-6, PlanarThicknessCorrection.ReferenceWidth([line], [P(0, 0)], out bool fromPorts), 12);
        Assert.True(fromPorts);
        // 2·area/perimeter: 690 µm for a 5 mm × 800 µm strip — the ends count against it.
        Assert.InRange(PlanarThicknessCorrection.ReferenceWidth([line], [], out fromPorts), 650e-6, 800e-6);
        Assert.False(fromPorts);
    }

    // ── through the extractor ────────────────────────────────────────────────────────────────────

    private static List<LayoutShape> PortedLine(double wUm, double lUm) =>
    [
        new RectShape  { Layer = TopCopper, X1 = 0, Y1 = Um(-wUm / 2), X2 = Um(lUm), Y2 = Um(wUm / 2) },
        new LabelShape { Layer = TopCopper, X = 0,       Y = 0, Text = "1", Height = Um(500), IsPort = true },
        new LabelShape { Layer = TopCopper, X = Um(lUm), Y = 0, Text = "2", Height = Um(500), IsPort = true },
    ];

    [Fact]
    public void OffByDefault_TheArtworkReachesTheKernelExactlyAsDrawn()
    {
        var shapes = PortedLine(3000, 20000);
        var a = PlanarExtractor.Extract(shapes, StarterTechnologies.Pcb2Layer(), Dbu, 5e9);
        var b = PlanarExtractor.Extract(shapes, StarterTechnologies.Pcb2Layer(), Dbu, 5e9,
                                        EmExtractionSettings.Default with { ConductorThicknessCorrection = false });
        Assert.True(a.Ok, a.Refusal);
        Assert.Equal(EmSnpProvenance.GeometryHash(a.Problem!), EmSnpProvenance.GeometryHash(b.Problem!));
        var (_, y0, _, y1) = Assert.Single(Assert.Single(a.Problem!.Layers).Polygons).Bounds();
        Assert.Equal(3000e-6, y1 - y0, 9);
        Assert.DoesNotContain(a.Notes, n => n.StartsWith("Conductor thickness", StringComparison.Ordinal));
    }

    [Fact]
    public void On_TheLineIsWidenedByItsSheetEquivalentWidth_PortEdgesHeld_AndTheRunSaysSo()
    {
        var x = PlanarExtractor.Extract(PortedLine(3000, 20000), StarterTechnologies.Pcb2Layer(), Dbu, 5e9,
                                        EmExtractionSettings.Default with { ConductorThicknessCorrection = true });
        Assert.True(x.Ok, x.Refusal);
        var (x0, y0, x1, y1) = Assert.Single(Assert.Single(x.Problem!.Layers).Polygons).Bounds();
        Assert.Equal(0, x0, 9);
        Assert.Equal(20000e-6, x1, 9);                                           // reference planes did not move
        Assert.InRange((y1 - y0) - 3000e-6, 10e-6, 150e-6);                      // ΔW, tens of µm for 35 µm copper
        var note = Assert.Single(x.Notes, n => n.StartsWith("Conductor thickness", StringComparison.Ordinal));
        Assert.Contains("2 port edge(s) held", note);
        Assert.Contains("the port width", note);
    }

    [Fact]
    public void ANewSetup_TurnsItOn_WhileAFileThatDoesNotSayStaysOff()
    {
        var created = EmSetup.CreateNew("line", "line.clay");
        Assert.True(created.ConductorThicknessCorrection);
        Assert.True(EmSetupPersistence.Deserialize(EmSetupPersistence.Serialize(created)).ConductorThicknessCorrection);

        var unsaid = EmSetupPersistence.Serialize(new EmSetup { Name = "line", LayoutRef = "line.clay" });
        Assert.DoesNotContain("ConductorThicknessCorrection", unsaid);
        Assert.False(EmSetupPersistence.Deserialize(unsaid).ConductorThicknessCorrection);
    }

    // ── roughness ────────────────────────────────────────────────────────────────────────────────

    private static Technology RoughPcb(double roughnessM)
    {
        var tech = StarterTechnologies.Pcb2Layer();
        foreach (var l in tech.Stackup.Layers)
            if (l.Kind == StackupKind.Conductor) l.RoughnessRmsM = roughnessM;
        return tech;
    }

    [Fact]
    public void Roughness_RoundTripsThroughTheCtech_AndASmoothTechnologyWritesNoKey()
    {
        var smoothJson = TechPersistence.Serialize(StarterTechnologies.Pcb2Layer());
        Assert.DoesNotContain("RoughnessRmsM", smoothJson);

        var back = TechPersistence.Deserialize(TechPersistence.Serialize(RoughPcb(1.2e-6)));
        Assert.All(back.Stackup.Layers.Where(l => l.Kind == StackupKind.Conductor),
                   l => Assert.Equal(1.2e-6, l.RoughnessRmsM));
    }

    [Fact]
    public void Roughness_ReachesThePlanarLevel_AndTheReturnPlane()
    {
        var x = PlanarExtractor.Extract(PortedLine(3000, 20000), RoughPcb(1.2e-6), Dbu, 5e9);
        Assert.True(x.Ok, x.Refusal);
        Assert.Equal(1.2e-6, Assert.Single(x.Problem!.Layers).RoughnessRmsM);
        var floor = x.Problem!.MediumStack?.Bottom ?? x.Problem!.Slab.Floor;
        Assert.Equal(TerminationKind.SurfaceImpedance, floor.Kind);
        Assert.Equal(1.2e-6, floor.RoughnessRmsM);
        Assert.NotEqual(EmSnpProvenance.GeometryHash(x.Problem!),
            EmSnpProvenance.GeometryHash(PlanarExtractor.Extract(PortedLine(3000, 20000), StarterTechnologies.Pcb2Layer(), Dbu, 5e9).Problem!));
    }

    [Fact]
    public void Roughness_ReachesTheMicrostripCircuitModels_OnlyWhenTheTechnologyStatesIt()
    {
        var rough = MicrostripSubstrateInjection.BuildOverrides(RoughPcb(1.2e-6), out _);
        Assert.Equal("1.2E-06", Assert.Single(rough, o => o.Name == "Roughness").Expression);

        var smooth = MicrostripSubstrateInjection.BuildOverrides(StarterTechnologies.Pcb2Layer(), out _);
        Assert.DoesNotContain(smooth, o => o.Name == "Roughness");
    }

    [Fact]
    public void TheCemOption_RoundTrips_AndIsOmittedWhenOff()
    {
        var setup = new EmSetup { Name = "t", LayoutRef = "x.clay" };
        Assert.DoesNotContain("ConductorThicknessCorrection", EmSetupPersistence.Serialize(setup));
        setup.ConductorThicknessCorrection = true;
        var back = EmSetupPersistence.Deserialize(EmSetupPersistence.Serialize(setup));
        Assert.True(back.ConductorThicknessCorrection);
        Assert.True(back.ToExtractionSettings().ConductorThicknessCorrection);
        Assert.Contains("ConductorThicknessCorrection", back.PlanarOnlyFieldsSet());
    }

    // ── thick metal: current on both faces and the side walls, per layer ──

    [Fact]
    public void ThickMetal_RoundTripsByLayer_AndASetupWithoutItWritesNoKey()
    {
        var setup = new EmSetup { Name = "t", LayoutRef = "x.clay" };
        Assert.DoesNotContain("ThickMetal", EmSetupPersistence.Serialize(setup));
        setup.ThickMetalLayers.Add("Top Copper");
        var back = EmSetupPersistence.Deserialize(EmSetupPersistence.Serialize(setup));
        Assert.Equal(["Top Copper"], back.ThickMetalLayers);
        Assert.Equal(["Top Copper"], back.ToExtractionSettings().ThickMetalLayerNames!);
    }

    [Fact]
    public void ThickMetal_ReachesTheLevel_ItsOutlineIsNotGrown_AndTheHashMoves()
    {
        var grown = EmExtractionSettings.Default with { ConductorThicknessCorrection = true };
        var sheet = PlanarExtractor.Extract(PortedLine(3000, 20000), StarterTechnologies.Pcb2Layer(), Dbu, 5e9);
        string layer = Assert.Single(sheet.Problem!.Layers).Name;
        var x = PlanarExtractor.Extract(PortedLine(3000, 20000), StarterTechnologies.Pcb2Layer(), Dbu, 5e9,
                                        grown with { ThickMetalLayerNames = [layer] });
        Assert.True(x.Ok, x.Refusal);
        var level = Assert.Single(x.Problem!.Layers);
        Assert.Equal(level.ThicknessM, level.Faces!.BelowM + level.Faces.AboveM, 12);
        var (_, y0, _, y1) = Assert.Single(level.Polygons).Bounds();
        Assert.Equal(3000e-6, y1 - y0, 9);
        Assert.Contains(x.Notes, n => n.StartsWith("Thick metal", StringComparison.Ordinal) && n.Contains("not grown", StringComparison.Ordinal));
        Assert.NotEqual(EmSnpProvenance.GeometryHash(sheet.Problem!), EmSnpProvenance.GeometryHash(x.Problem!));
    }

    /// <summary>A narrow line gets the suggestion, a wide one does not, and a ticked level is not told again.</summary>
    [Fact]
    public void ThickMetal_IsSuggested_ForNarrowMetalOnly()
    {
        IEnumerable<string> Notes(double wUm, string[]? thick = null) => PlanarExtractor.Extract(PortedLine(wUm, 20000),
            StarterTechnologies.Pcb2Layer(), Dbu, 5e9, EmExtractionSettings.Default with { ThickMetalLayerNames = thick }).Notes;
        static bool Said(IEnumerable<string> notes) => notes.Any(n => n.Contains("under Thick metal", StringComparison.Ordinal));
        string layer = Assert.Single(PlanarExtractor.Extract(PortedLine(100, 20000), StarterTechnologies.Pcb2Layer(), Dbu, 5e9).Problem!.Layers).Name;
        Assert.True(Said(Notes(100)));
        Assert.False(Said(Notes(3000)));
        Assert.False(Said(Notes(100, [layer])));
    }

    /// <summary>Automatic: on in a new setup and absent from an older file; it takes narrow metal, leaves wide metal alone, and steps aside
    /// where a run would refuse thick metal.</summary>
    [Fact]
    public void ThickMetal_Automatic_TakesNarrowMetalOnly()
    {
        var made = EmSetup.CreateNew("t", "x.clay");
        Assert.True(EmSetupPersistence.Deserialize(EmSetupPersistence.Serialize(made)).ToExtractionSettings().AutoThickMetal);
        Assert.False(new EmSetup { Name = "t", LayoutRef = "x.clay" }.ToExtractionSettings().AutoThickMetal);
        made.AcceleratedSolve = true;
        Assert.False(made.ToExtractionSettings().AutoThickMetal);
        bool Thick(double wUm, double lengthUm) => PlanarExtractor.Extract(PortedLine(wUm, lengthUm), StarterTechnologies.Pcb2Layer(), Dbu, 5e9,
            EmExtractionSettings.Default with { AutoThickMetal = true }).Problem!.HasThickMetal;
        Assert.True(Thick(100, 20000));
        Assert.True(Thick(300, 20000));               // 8.6 thicknesses: a sheet reads this line's loss 15 % low
        Assert.False(Thick(3000, 20000));
        Assert.False(Thick(100, 400000));             // a board's routing is too long to pay for it
    }

    /// <summary>What a run refuses or ignores, check says first: the accelerated solve, and a level name the stackup lacks.</summary>
    [Fact]
    public void ThickMetal_PreflightRefusesWhatTheRunRefuses_AndNamesAnUnknownLevel()
    {
        var view = new LayoutView { DbuPerMicron = Dbu };
        view.Shapes.AddRange(PortedLine(1000, 8000));
        EmPreflightResult Pre(bool accelerated, params string[] levels)
        {
            var setup = PlanarRunTests.NewSetup();
            setup.PlanarMesh = setup.PlanarMesh with { EdgeMesh = true, EdgeCells = 1 };
            setup.AcceleratedSolve = accelerated;
            setup.ThickMetalLayers.AddRange(levels);
            return EmRunService.Preflight(setup, PlanarRunTests.Source(view));
        }
        Assert.Null(Pre(false, "Top Copper (1 oz)").Refusal);
        Assert.Contains("ccelerated", Pre(true, "Top Copper (1 oz)").Refusal);
        Assert.Contains(Pre(false, "Top Copper").Findings, f => f.IsWarning && f.Text.Contains("'Top Copper', which is not a conductor", StringComparison.Ordinal));
    }

    /// <summary>One tight gap between wide lines is not a narrow level; two narrow lines beside each other are.</summary>
    [Fact]
    public void MostlyNarrow_IsAShareOfTheMetal()
    {
        static PlanarPolygon Box(double x0, double y0, double x1, double y1) => new([new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1)]);
        Assert.False(PlanarThicknessCorrection.MostlyNarrow([Box(0, 0, 10e-3, 3e-3), Box(0, 3.1e-3, 10e-3, 6e-3)], 175e-6));
        Assert.True(PlanarThicknessCorrection.MostlyNarrow([Box(0, 0, 10e-3, 0.2e-3), Box(0, 0.3e-3, 10e-3, 0.5e-3)], 175e-6));   // the gap
        Assert.Equal(0.5, PlanarThicknessCorrection.CoveredShare([Box(0, 0, 2e-3, 1e-3)], [Box(1e-3, 0, 3e-3, 1e-3)]), 6);
    }
}
