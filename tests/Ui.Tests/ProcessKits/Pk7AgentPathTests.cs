// brief-pk-7 — what an agent building a process kit stalled on, each fixed in the product. On invented data (brief-pk-0
// S1, S6: one test per claim).

using System.Globalization;
using CircuitRF.Design.Circuit;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Drc;
using CircuitRF.Design.Layout.PCells;
using CircuitRF.Design.Layout.SchematicSync;
using CircuitRF.Design.Modeling;
using CircuitRF.Design.VendorLibraries.ModelLibrary;
using CircuitRF.Ui.Tests.ModelComposer;

namespace CircuitRF.Ui.Tests.ProcessKits;

public sealed class Pk7AgentPathTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("crf-pk7-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private const string Header =
        "! Frequency: 10 GHz\n" +
        "! Char.Impedances = Source: 50 + 0j Ohm   Load: 50 + 0j Ohm\n" +
        "! Load Impedances (Polar) = F0: 0.500<40.0(deg)\n" +
        "! Source Impedances (Polar) = F0: 0.650<60.0(deg)\n" +
        "! Reference Plane = DUT\n";

    private CmcDataSet SweepSet(string source) => new()
    {
        Name = "lp",
        Kind = DataSetKind.LargeSignal,
        Sources = [Path.GetFileName(source)],
        Conditions = new DataConditions { LargeSignal = new LargeSignalConditions { Measurement = LargeSignalMeasurement.PowerSweep } },
        Import = new ImportSettings { Format = ModelCommands.FormatOf(source) ?? "" },
    };

    /// <summary>
    /// A power sweep delivered as an MDIF block in a <c>.mdf</c> file is a loadpull source, not a multi-bias one, and a
    /// validation-only set is read at import: a file the validation could not read is refused then, not accepted until later.
    /// </summary>
    [Fact]
    public void APowerSweepInAnMdfFile_ImportsAsLoadpull_AndAnUnreadableOneIsRefusedAtImport()
    {
        string good = Path.Combine(_dir, "sweep.mdf");
        File.WriteAllText(good, Header + "BEGIN powersweep\n% Pin_dBm(real) Pout_dBm(real) Gain_dB(real) PAEff(real)\n" +
                                "-10 2 12 5\n-5 7 12 15\n0 11 11 30\nEND\n");
        Assert.Equal(ImportSettings.Loadpull, ModelCommands.FormatOf(good));

        string cmc = Path.Combine(_dir, "fet.cmc");
        var lines = ModelCommands.DryRun(cmc, SweepSet(good));
        Assert.Contains(lines, l => l.Text.Contains("it reads, and states its reference plane as 'DUT'", StringComparison.Ordinal));

        string bad = Path.Combine(_dir, "broken.sat");
        File.WriteAllText(bad, Header + "-10 2 12 5\n");
        var ex = Assert.Throws<ModelingException>(() => ModelCommands.DryRun(cmc, SweepSet(bad)));
        Assert.Contains("not a readable loadpull file", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A power sweep measured through a lossy pad each side and compared as if at the device: the small-signal gain misses by
    /// decibels, and the comparison says where to look — the plane of the terminations — not only that it missed.
    /// </summary>
    [Fact]
    public void ASmallSignalGainMissOfDecibels_PointsAtThePlaneOfTheTerminations()
    {
        string cmc = ExportFixture.Document();
        string dir = Path.GetDirectoryName(cmc)!;
        string R(double v) => v.ToString("R", CultureInfo.InvariantCulture);
        double s11 = 100.0 / 200, s21 = 100.0 / 200;   // 100 Ω in series: decibels each side
        File.WriteAllLines(Path.Combine(dir, "pad.s2p"),
            ["# GHz S RI R 50", .. new[] { 0.1, 50.0 }.Select(f => $"{R(f)} {R(s11)} 0 {R(s21)} 0 {R(s21)} 0 {R(s11)} 0")]);
        string pad = Path.Combine(dir, "pad.s2p");
        var cond = new LargeSignalConditions
        {
            Measurement = LargeSignalMeasurement.PowerSweep, FrequencyHz = 2e9, Vgs = -0.6, Vds = 6,
            SourceZ = 25, LoadZ = new System.Numerics.Complex(40, 10),
        };
        double[] pin = [-15, -10];
        var truth = CircuitEvaluation.Evaluate(
            PreparedCircuit.FromText(ValidationBench.PowerSweep("pwr", ExportFixture.Truth("gx", "dx"), 25, cond, pin, 5, (pad, pad)), dir, dir),
            new CircuitEvaluationRequest { Measurements = false });
        var (pout, _, _, _, _) = ModelValidation.Powers(truth.Results.First(r => r.Data.Contains("V")).Data, 1);
        File.WriteAllLines(Path.Combine(dir, "pwr.csv"), ["Pin,Pout", .. pin.Select((p, k) => $"{R(p)},{R(ModelValidation.Dbm(pout[k]))}")]);

        var doc = CmcFile.Read(cmc);
        CmcFile.Write(cmc, doc with
        {
            DataSets = [.. doc.DataSets, new CmcDataSet
            {
                Name = "pwr", Kind = DataSetKind.LargeSignal, Sources = ["pwr.csv"],
                Conditions = new DataConditions { AmbientC = 25, ReferencePlane = ReferencePlane.Device, LargeSignal = cond },
                Import = new ImportSettings { Format = ImportSettings.Csv, Columns = [new("Pin", "pin", "dBm"), new("Pout", "pout", "dBm")] },
            }],
        });

        var item = Assert.Single(ModelValidation.RunFile(cmc, settings: ValidationSettings.Default with { DataSets = ["pwr"] }).Items);
        Assert.False(item.Passed, item.Line);
        Assert.Contains(item.Conditions, c => c.Contains("another plane", StringComparison.Ordinal) && c.Contains("ReferencePlane probe", StringComparison.Ordinal));
    }

    /// <summary>Output power at compression has a tolerance of its own, unset by default (graded then by PowerDb).</summary>
    [Fact]
    public void CompressionDb_ParsesAsItsOwnTolerance_AndRoundTrips()
    {
        var set = ValidationSettings.Parse(System.Text.Json.Nodes.JsonNode.Parse("""{"Tolerances": {"CompressionDb": 0.25}}""")!, "Validate");
        Assert.Equal(0.25, set.Tolerances.CompressionDb);
        Assert.Equal(0.5, set.Tolerances.PowerDb);
        Assert.Contains("\"CompressionDb\": 0.25", set.ToJson().ToJsonString(new() { WriteIndented = true }), StringComparison.Ordinal);
        Assert.Null(ValidationSettings.Default.Tolerances.CompressionDb);
    }

    /// <summary>A transistor whose contacts are too narrow for a post is drawn with them widened, and the note says by how
    /// much in micrometres.</summary>
    [Fact]
    public void TheFetGenerator_SaysHowItWidenedTheContacts_InMicrometres()
    {
        var tech = InventedProcess.WithManual();
        tech.Devices!.First(d => d.Name == "FET-A").Artwork!.ContactWidth = 0.5;
        var fet = FetPCell.Generate(new Dictionary<string, PCellValue> { ["N"] = PCellValue.Int(2), ["W"] = PCellValue.Real(50e-6) },
                                    tech, PCellLayerSelection.Default);
        Assert.Contains(fet.Diagnostics ?? [], d => System.Text.RegularExpressions.Regex.IsMatch(d, @"widened from 0\.5 to \d+(\.\d+)? µm"));
    }

    /// <summary>Publishing a .cmc whose model was exported elsewhere (a kit's models/ folder) is refused with the way through:
    /// publish that .cmodel.</summary>
    [Fact]
    public void PublishingACmcExportedElsewhere_NamesTheCmodelRoute()
    {
        string cmc = Path.Combine(_dir, "fet-2x50.cmc");
        string? why = ModelCellFromModel.BlockedReason(new CmcDocument { Kind = CmcKind.Active }, cmc);
        Assert.Contains("publish the .cmodel it was exported to", why, StringComparison.Ordinal);
    }

    /// <summary>
    /// An ohmic level under the first metal, joined to it by a contact via listed before the metal-to-metal post: the bridge
    /// is still the post going UP from the capacitor's bottom plate. Taking the contact left the process with no bridge, and
    /// the capacitor, spiral and transistor were drawn on the shipped process's layer numbers.
    /// </summary>
    [Fact]
    public void AContactViaUnderTheFirstMetal_IsNotTakenForTheBridge()
    {
        var tech = InventedProcess.Base();
        var layers = tech.Stackup.Layers;
        int metal1 = layers.FindIndex(l => l.Name == "Metal1");
        layers.Insert(metal1 + 1, new StackupLayer { Kind = StackupKind.Conductor, Name = "Ohmic level", ThicknessDbu = 300, DrawingLayers = [InventedProcess.Ohmic] });
        int post = layers.FindIndex(l => l.Name == "Metal1-Metal2 Post");
        layers.Insert(post, new StackupLayer { Kind = StackupKind.Via, Name = "Contact", SpanFromLayer = "Ohmic level", SpanToLayer = "Metal1", DrawingLayers = [new(34, 0)] });

        var stack = MmicStackResolver.Resolve(tech);
        Assert.Equal("Metal1", stack.BaseMetal?.Name);
        Assert.Equal("Metal2", stack.BridgeMetal?.Name);
        Assert.Equal("Metal1-Metal2 Post", stack.BridgeVia?.Name);
    }

    /// <summary>A placed part's value written with a spaced unit ("50 um") reaches the layout generator as the circuit reads it.</summary>
    [Fact]
    public void ASpacedUnitInAPartsValue_ResolvesForTheArtwork()
    {
        var scope = new CircuitRF.Core.Expressions.Scope("global");
        var evaluator = new CircuitRF.Core.Expressions.Evaluator();
        Assert.True(SchematicLayoutPlanner.TryResolveSiValue("50 um", null, scope, evaluator, out double w, out string? error), error);
        Assert.Equal(50e-6, w, 1e-15);
    }

    /// <summary>A rule written as a region with no Layer is told what Layer is for, not only that (0,0) is unknown.</summary>
    [Fact]
    public void ARegionRuleWithNoLayer_IsToldLayerMarksItsViolations()
    {
        var tech = InventedProcess.Base();
        tech.DrcRules.Add(new DrcRule { Name = "R.1", Kind = DrcRuleKind.MinWidth, RegionA = "and(1/0, 2/0)", ValueDbu = 1000 });
        var problems = TechValidation.Analyze(tech);
        Assert.Contains(problems, p => p.Message.Contains("\"R.1\"", StringComparison.Ordinal)
                                    && p.Message.Contains("the layer its violations are marked on", StringComparison.Ordinal));
    }

    /// <summary>An exclusion naming no point excludes nothing, and explain says so with the form a point's id takes.</summary>
    [Fact]
    public void AnExclusionNamingNoPoint_IsReported_NotCountedAsExcluded()
    {
        string cmc = ExportFixture.Document();
        var doc = CmcFile.Read(cmc);
        CmcFile.Write(cmc, doc with { DataSets = [doc.DataSets[0] with { Exclusions = [new PointExclusion("bias#999999", "hot")] }] });
        var line = Assert.Single(ModelCommands.Explain(cmc), l => l.Kind == "dataSet");
        Assert.Contains("0 excluded, 1 exclusion(s) naming no point", line.Text, StringComparison.Ordinal);
    }

    /// <summary>
    /// The capacitor and the transistor take the technology's enclosure and bridge-width rules: the posts and the MIM via sit
    /// inside their metals by the rules, and every bridge-metal strap is at least the bridge metal's width.
    /// </summary>
    [Fact]
    public void TheGenerators_MeetTheEnclosureAndBridgeWidthRules()
    {
        var tech = InventedProcess.Base();
        var I = InventedProcess.Metal1; var P = InventedProcess.Post; var B = InventedProcess.Metal2;
        string K(LayerKey k) => $"{k.Layer}/{k.Datatype}";
        tech.DrcRules.AddRange([
            new DrcRule { Name = "E1", Kind = DrcRuleKind.MinEnclosure, Layer = I, RegionA = K(I), RegionB = K(P), ValueDbu = 1000 },
            new DrcRule { Name = "E2", Kind = DrcRuleKind.MinEnclosure, Layer = B, RegionA = K(B), RegionB = K(P), ValueDbu = 500 },
            new DrcRule { Name = "W2", Kind = DrcRuleKind.MinWidth, Layer = B, ValueDbu = 6000 },
        ]);
        foreach (var (id, p) in new (string, Dictionary<string, PCellValue>)[]
                 {
                     ("MIMCAP", new() { ["W"] = PCellValue.Real(30e-6), ["L"] = PCellValue.Real(30e-6) }),
                     ("FET", new() { ["N"] = PCellValue.Int(2), ["W"] = PCellValue.Real(50e-6), ["Source"] = PCellValue.Text("Airbridge") }),
                 })
        {
            Assert.True(PCellRegistry.TryGet(id, out var generate));
            var art = generate(p, tech, PCellLayerSelection.Default);
            var broken = DrcEngine.Run(art.Shapes, tech).Violations.Where(v => v.RuleName is "E1" or "E2" or "W2").ToList();
            Assert.True(broken.Count == 0, $"{id}: " + string.Join("; ", broken.Select(v => $"{v.RuleName} at {v.Marker}")));
        }
    }

    /// <summary>The technology reference says what each stackup field an agent writing a process has to choose does, and the
    /// rule the MMIC generators take their layers by.</summary>
    [Fact]
    public void TheTechnologyReference_DescribesEachStackupField()
    {
        string page = CircuitRF.Cli.DocumentSchema.Render(CircuitRF.Cli.DocumentSchema.Find("technology")!, tables: false);
        foreach (string said in new[] { "SheetAt (Bottom", "a film's At", "PresentWithLayer names", "OpenWithLayer is", "Conformal true",
                                        "a conductor's own Epsr", "by a via going UP", "its Layer is still required",
                                        "BridgeWithLayer names" })
            Assert.Contains(said, page, StringComparison.Ordinal);
    }

    /// <summary>A constant written in a compound unit is told how a compound one is stated: in SI with no Unit.</summary>
    [Fact]
    public void AConstantInACompoundUnit_IsToldToStateItInSI()
    {
        var tech = InventedProcess.Base();
        tech.Constants.Add(new TechConstant { Name = "Density", Expression = "0.3e-3", Unit = "F/m2" });
        Assert.Contains(TechValidation.Analyze(tech), p => p.Message.Contains("\"Density\"", StringComparison.Ordinal)
                                                       && p.Message.Contains("written as its SI value with no Unit", StringComparison.Ordinal));
    }
}
