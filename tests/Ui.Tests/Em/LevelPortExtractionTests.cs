// LVP-1 — an internal port whose label names a Return level is a port between the metal on two levels. One test per claim,
// on testdata/em-lvp/level-port: the gap cell's port 3 stands on the M2 pad over the M1 pad. Each test edits a copy of the
// loaded layout in memory and asks Preflight — the call `check` and the panel make — so nothing solves and nothing is written.

using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em3d;
using CircuitRF.Engine.Mom;
using CircuitRF.Ui.Layout.Em;

namespace CircuitRF.Ui.Tests.Em;

public sealed class LevelPortExtractionTests
{
    private static string Ws(string fixture = "level-port")
    {
        string dir = AppContext.BaseDirectory;
        while (dir is { Length: > 0 } && !File.Exists(Path.Combine(dir, "circuitRF.slnx")))
            dir = Path.GetDirectoryName(dir) ?? "";
        Assert.False(string.IsNullOrEmpty(dir), "could not locate the repository root");
        return Path.Combine(dir, "testdata", "em-lvp", fixture);
    }

    /// <summary>The gap cell's planar setup and its layout source, with <paramref name="edit"/> applied to port 3's label.</summary>
    private static (EmSetup Setup, EmLayoutSource Source) Gap(Action<LabelShape>? edit = null, Action<LayoutView>? view = null)
    {
        string cem = Path.Combine(Ws(), "gap", "em", "planar.cem");
        var setup = EmSetupPersistence.LoadFromFile(cem);
        var source = EmSetupResolver.Resolve(cem, setup.LayoutRef, Path.Combine(Ws(), ".cws"), new TechnologyCache()).Source!;
        edit?.Invoke(source.View.Shapes.OfType<LabelShape>().Single(l => l.IsPort && l.Text == "3"));
        view?.Invoke(source.View);
        return (setup, source);
    }

    private static IReadOnlyList<PlanarPort> Ports(EmSetup setup, EmLayoutSource source)
    {
        var geometry = EmGeometry.ForSetup(setup, source);
        var planar = PlanarExtractor.Extract(geometry.Shapes, source.Technology!, source.DbuPerMicron, setup.ExpandFrequencies().Max(),
                                             setup.ToExtractionSettings(setup.LayoutRef), geometry.GeneratorIds);
        Assert.True(planar.Ok, planar.Refusal);
        var labels = EmComponentPorts.Collect(source, setup);
        var r = EmPortExtraction.Extract(labels.Shapes, planar.Problem!, source.DbuPerMicron, labels.Z0For(setup),
                                         source.View.DisplayUnit, EmPortExtraction.DefaultGroundPathWidthM(source.Technology),
                                         source.Technology);
        Assert.True(r.Ok, r.Refusal);
        var names = planar.Problem!.Layers.Select(l => l.Name).ToList();
        var p3 = r.Ports.Single(p => p.Number == 3);
        Assert.Equal(("M2", "M1"), (names[p3.LayerIndex!.Value], names[p3.NegativeLayerIndex!.Value]));
        return r.Ports;
    }

    [Fact]
    public void ALabelStatingAReturnLevel_IsAPortBetweenTheTwoLevels_PlusOnItsOwn()
    {
        var (setup, source) = Gap();
        var pre = EmRunService.Preflight(setup, source);
        Assert.True(pre.Ok, pre.Refusal);

        var p3 = Ports(setup, source).Single(p => p.Number == 3);
        Assert.True(p3.IsBetweenLevels);
        Assert.Equal(PlanarPortKind.Internal, p3.Kind);
        Assert.Equal(+1.0, p3.IncidenceSign);      // + on M2, the upper level
    }

    [Fact]
    public void WithoutAReturnLevel_ThePathToThePlaneThroughTheM1Pad_IsRefused_NamingTheRemedy()
    {
        var (setup, source) = Gap(l => l.PortReturnLevel = null);
        var pre = EmRunService.Preflight(setup, source);
        Assert.Contains("would pass through that metal without connecting to it", pre.Refusal);
        Assert.Contains("set the port's Return to 'M1'", pre.Refusal);
    }

    [Theory]
    [InlineData("Nowhere", "which is not one of this EM setup's conductor levels")]
    [InlineData("M2", "returns through the same level")]
    public void AReturnLevelThatCannotBeThePortsOtherTerminal_IsRefusedByName(string level, string expected)
    {
        var (setup, source) = Gap(l => l.PortReturnLevel = level);
        Assert.Contains(expected, EmRunService.Preflight(setup, source).Refusal);
    }

    [Fact]
    public void AnEdgePortStatingAReturnLevel_IsNotReadAsOne_AndSaysSo()
    {
        var (setup, source) = Gap(view: v =>
        {
            var p2 = v.Shapes.OfType<LabelShape>().Single(l => l.IsPort && l.Text == "2");
            p2.PortReturnLevel = "M1";
        });
        var pre = EmRunService.Preflight(setup, source);
        Assert.True(pre.Ok, pre.Refusal);
        Assert.Contains(pre.Findings, f => f.Text.Contains("which only an internal port", StringComparison.Ordinal));
    }

    [Fact]
    public void TheResultFile_NamesBothLevels_AndTheRecordReadsItBackAsAGapPort()
    {
        var (setup, source) = Gap();
        var ports = Ports(setup, source);
        var labels = source.View.Shapes.OfType<LabelShape>().Where(l => l.IsPort).OrderBy(l => l.Text).ToList();
        var lines = EmSnpProvenance.PortMap(["M1", "M2"], ports, labels, source.DbuPerMicron, LayoutUnit.Um);
        Assert.Contains(lines, l => l.EndsWith("internal, between levels 'M2' (+) and 'M1' (-), 50 Ohm", StringComparison.Ordinal));

        // The port hash moves with the negative level and with nothing else a two-cut port carries.
        var p3 = ports.Single(p => p.Number == 3);
        Assert.NotEqual(EmSnpProvenance.PortHash(ports),
                        EmSnpProvenance.PortHash([.. ports.Select(p => p.Number == 3 ? p with { NegativeLayerIndex = 2 } : p)]));
        Assert.Equal(EmSnpProvenance.PortHash([p3 with { Reference = PlanarPortReference.GroundPlane, NegativeLayerIndex = 7 }]),
                     EmSnpProvenance.PortHash([p3 with { Reference = PlanarPortReference.GroundPlane, NegativeLayerIndex = null }]));
    }

    [Fact]
    public void ADrawnViaToThePlane_ThroughMetalOnAnotherAnalysisLevel_IsRefused()
    {
        // D4: a ground via is a ground attachment and joins nothing on its way down, so one crossing the M1 pad would
        // carry its current through that metal without touching it. Refused by name; the audit found no such via in any
        // shipped or test setup.
        var (setup, source) = Gap(view: v =>
        {
            var key = new LayerKey(9, 0);
            v.Shapes.Add(new RectShape { Layer = key, X1 = 1100 * v.DbuPerMicron, Y1 = -50 * v.DbuPerMicron,
                                         X2 = 1200 * v.DbuPerMicron, Y2 = 50 * v.DbuPerMicron });
        });
        var tech = source.Technology!;
        tech.Layers.Add(new LayerDef { Key = new LayerKey(9, 0), Name = "GroundVia" });
        tech.Stackup.Layers.Add(new StackupLayer
        {
            Kind = StackupKind.Via, Name = "GroundVia", SigmaSm = 5.8e7, DrawingLayers = [new LayerKey(9, 0)],
            SpanFromLayer = "M2", SpanToLayer = "Ground",
        });
        var pre = EmRunService.Preflight(setup, source);
        Assert.Contains("to the ground plane", pre.Refusal);
        Assert.Contains("passes through metal on 'M1'", pre.Refusal);
    }

    [Fact]
    public void A3DSetup_ReadsTheLabelsReturn_AndRefusesATableThatDisagreesWithIt()
    {
        string cem = Path.Combine(Ws(), "gap", "em", "emerge.cem");
        (EmSetup, EmLayoutSource) Load(string? tableReturn, string? labelReturn)
        {
            var setup = EmSetupPersistence.LoadFromFile(cem);
            setup.Ports3D = [.. setup.Ports3D.Where(p => p.Port != 3), new EmPort3D(3, Return: tableReturn)];
            var source = EmSetupResolver.Resolve(cem, setup.LayoutRef, Path.Combine(Ws(), ".cws"), new TechnologyCache()).Source!;
            source.View.Shapes.OfType<LabelShape>().Single(l => l.IsPort && l.Text == "3").PortReturnLevel = labelReturn;
            return (setup, source);
        }

        var (s1, src1) = Load(tableReturn: null, labelReturn: "M1");
        var fromLabel = Em3dGenerator.Generate(s1, src1, src1.Technology!);
        Assert.True(fromLabel.Ok, fromLabel.Refusal);
        Assert.Contains(fromLabel.Notes, n => n.Contains("as port 3's layout label states", StringComparison.Ordinal));

        var (s2, src2) = Load(tableReturn: "Ground", labelReturn: "M1");
        var disagree = Em3dGenerator.Generate(s2, src2, src2.Technology!);
        Assert.Contains("'M1'", disagree.Refusal);
        Assert.Contains("'Ground'", disagree.Refusal);
    }

    // ── LVP-2 — testdata/em-lvp/chain: the same cell with M2 between the pads (now on M3 and M1) ─────────────────

    private static (EmSetup Setup, EmLayoutSource Source) Chain(Action<LayoutView>? view = null)
    {
        string cem = Path.Combine(Ws("chain"), "gap", "em", "planar.cem");
        var setup = EmSetupPersistence.LoadFromFile(cem);
        var source = EmSetupResolver.Resolve(cem, setup.LayoutRef, Path.Combine(Ws("chain"), ".cws"), new TechnologyCache()).Source!;
        view?.Invoke(source.View);
        return (setup, source);
    }

    [Fact]
    public void BetweenLevelsWithALevelBetween_IsAPortBetweenTheTwo()
    {
        var (setup, source) = Chain();
        var pre = EmRunService.Preflight(setup, source);
        Assert.True(pre.Ok, pre.Refusal);
        Assert.Contains(pre.Findings, f => f.Text.Contains("INTERNAL port between two levels", StringComparison.Ordinal));
    }

    [Fact]
    public void MetalOnTheLevelBetween_WhereTheBuiltViaPasses_IsRefusedNamingThatLevel()
    {
        var (setup, source) = Chain(v =>
        {
            var square = v.Shapes.OfType<RectShape>().Single(r => r.Layer == new LayerKey(2, 0));
            (square.Y1, square.Y2) = (-100 * v.DbuPerMicron, 100 * v.DbuPerMicron);
        });
        var refusal = EmRunService.Preflight(setup, source).Refusal;
        Assert.Contains("'M2' has metal where the 150 µm via", refusal);
    }

    [Fact]
    public void ADrawnViaThatStopsAtTheLevelBetween_IsRefusedNamingTheMissingGap()
    {
        var (setup, source) = Chain(v => v.Shapes.Add(new RectShape
        {
            Layer = new LayerKey(9, 0), X1 = 1075 * v.DbuPerMicron, Y1 = -75 * v.DbuPerMicron,
            X2 = 1225 * v.DbuPerMicron, Y2 = 75 * v.DbuPerMicron,
        }));
        var tech = source.Technology!;
        tech.Layers.Add(new LayerDef { Key = new LayerKey(9, 0), Name = "Upper via" });
        tech.Stackup.Layers.Add(new StackupLayer
        {
            Kind = StackupKind.Via, Name = "Upper via", SigmaSm = 5.8e7, DrawingLayers = [new LayerKey(9, 0)],
            SpanFromLayer = "M2", SpanToLayer = "M3",
        });
        var refusal = EmRunService.Preflight(setup, source).Refusal;
        Assert.Contains("does not reach the whole way: nothing joins 'M1' to 'M2'", refusal);
    }
}
