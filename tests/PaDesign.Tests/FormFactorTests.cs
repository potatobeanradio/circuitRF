using System.Text.Json.Nodes;
using CircuitRF.Core.Packages;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Plugins;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.Workspace;
using CircuitRF.PaDesign.Plugin;

namespace CircuitRF.PaDesign.Tests;

/// <summary>The form factor's starting values, and the starts it places: a leadless package, and a module on a laminate.</summary>
public sealed class FormFactorTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("crf-form-").FullName;
    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* best effort */ } }

    internal static JsonObject Manifest()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "PaDesignerPlugin", "plugin.json"))) dir = dir.Parent;
        return (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(dir!.FullName, "src", "PaDesignerPlugin", "plugin.json")))!;
    }

    private static IEnumerable<JsonObject> Params(JsonNode? n) => n switch
    {
        JsonObject o when o["name"] is not null && o["kind"] is not null => [o, .. o.SelectMany(kv => Params(kv.Value))],
        JsonObject o => o.SelectMany(kv => Params(kv.Value)),
        JsonArray a => a.SelectMany(Params),
        _ => [],
    };

    /// <summary>What a form factor takes for "not set by the designer" is what a new design has, and what it writes is a choice the panel offers.</summary>
    [Fact]
    public void EveryValueItWrites_IsOneThePanelTakes_AndItsNewDesignIsTheManifests()
    {
        var byName = Params(Manifest()).GroupBy(p => (string)p["name"]!).ToDictionary(g => g.Key, g => g.First());
        foreach (var (name, fresh, values) in FormFactor.All)
        {
            var p = byName[name];
            if (p["options"] is not JsonArray options) continue;
            Assert.Equal((string?)p["default"], (string?)fresh);
            if (name == "package") { Assert.All(values, v => Assert.NotNull(PackageBodies.Find((string)v!))); continue; }
            Assert.All(values.Append(fresh), v => Assert.Contains((string)v!, options.Select(o => (string)o!)));
        }
    }

    [Fact]
    public void PickingOne_FillsInDefaults_AndKeepsWhatTheDesignerSet()
    {
        var p = new JsonObject { ["form"] = FormFactor.Module, ["package"] = "none", ["stages"] = "final only", ["process"] = "Typed" };
        var (set, said) = (new JsonObject(), new JsonArray());
        Assert.True(FormFactor.Apply(new JsonObject { ["params"] = p }, set, said));
        Assert.Equal(("LGA-10x6-26", "with driver", "Typed"), ((string?)p["package"], (string?)set["stages"], (string?)p["process"]));
        Assert.Contains("Kept yours: Process", said[0]!.ToJsonString());
    }

    /// <summary>A plastic package's and a module's wires start at 1 mil, a flanged package's stay at the new design's 2 mil; the panel's own tables are taken for untouched.</summary>
    [Theory]
    [InlineData(FormFactor.Discrete, 2)]
    [InlineData(FormFactor.Dfn, 1)]
    [InlineData(FormFactor.Module, 1)]
    public void ItsWires_StartAtItsDiameter(string form, double mil)
    {
        var byName = Params(Manifest()).GroupBy(p => (string)p["name"]!).ToDictionary(g => g.Key, g => g.First());
        string[] tables = ["wires", "inParts", "gate2f0"];
        var p = new JsonObject { ["form"] = form };
        foreach (string t in tables)
        {
            string[] columns = [.. byName[t]["columns"]!.AsArray().Select(c => (string)c!["name"]!)];
            p[t] = new JsonArray([.. byName[t]["default"]!.AsArray().Select(r => (JsonNode)new JsonObject(r!.AsArray().Select((c, i) =>
                KeyValuePair.Create<string, JsonNode?>(columns[i], c is JsonValue v && v.TryGetValue(out string? q) && q!.StartsWith("0 ") ? new JsonObject { ["value"] = 0.0, ["unit"] = q[2..], ["text"] = q } : c!.DeepClone()))))]);
        }
        FormFactor.Apply(new JsonObject { ["params"] = p }, [], []);
        Assert.All(tables.SelectMany(t => p[t]!.AsArray()), r => Assert.Equal(mil, (double)r!["dia"]!));
        FormFactor.Table(p);
    }

    /// <summary>A damper with its L and C left at 0 gets values as they are sold, resonant at the centre with the board's lines; what is typed is kept.</summary>
    [Fact]
    public void ADampersCoilAndCapacitor_AreWorkedOut_WhereTheyAreZero()
    {
        foreach (double f in new[] { 0.9e9, 2.14e9, 3.5e9, 5.5e9 }) Assert.InRange(new GateDamper(1, 2, 62, 0, 0).At(f, 1.6e-9, 0, 0).Resonance(1.6e-9) / f, 0.94, 1.06);
        Assert.Equal((8.2e-9, 1e-12), new GateDamper(1, 2, 62, 0, 0).At(2.14e9, 0, 8.2e-9, 1e-12) is var d ? (d.L, d.C) : default);
    }

    /// <summary>A goal missed by no more than its margin is near, not failed outright.</summary>
    [Theory]
    [InlineData(59.7, 60, 1, false, true)]
    [InlineData(58.9, 60, 1, false, false)]
    [InlineData(57.46, 57.5, 0.5, true, false)]
    [InlineData(57.0, 57.5, 0.5, false, true)]
    public void AFigure_IsMet_Near_OrMissed(double value, double goal, double near, bool met, bool isNear)
    {
        var f = ReportStep.Against(value, goal, near, "%", "x");
        Assert.Equal((met, isNear), ((bool)f["met"]!, f["near"] is not null));
    }

    /// <summary>The loadlines' two drives: the last with the peaking device still off, and the one nearest 0.5 dB under the most power, before the power falls again.</summary>
    [Fact]
    public void TheLoadlinesDrives_AreBeforeThePeakingTurnsOn_AndJustUnderFullPower()
        => Assert.Equal((1, 4), Loadlines.Drives([10, 40, 100, 200, 445, 500, 450], [0, 0.1, 0.5, 3, 7, 9, 10]));

    /// <summary>The result slide's DPD rows stand under the frequency DPD was run at, with a dash at the others, and all dashes before any run.</summary>
    [Fact]
    public void DpdsRows_AreAtTheirOwnFrequency_AndADashElsewhere()
    {
        var runs = new System.Text.Json.Nodes.JsonArray(System.Text.Json.Nodes.JsonNode.Parse("""{"f": 2140000000, "states": [{"acpr1": -31.6, "evm": 5.5}, {"de": 59.4, "acpr1": -49.8, "evm": 2.5}]}"""));
        double[] fs = [2.11e9, 2.1398e9, 2.17e9];
        var rows = ReportStep.DpdRows(runs, fs);
        Assert.Equal(["Drain efficiency with DPD", "-", "59.4 %", "-"], rows[0]);
        Assert.Equal(["Gain with DPD", "-", "-", "-"], rows[1]);
        Assert.Equal("-31.6 → -49.8 dBc", rows[2][2]);
        Assert.All(ReportStep.DpdRows(null, fs), r => Assert.All(r[1..], v => Assert.Equal("-", v)));
        var refused = new JsonArray(new JsonObject { ["f"] = fs[0], ["why"] = "the signal peaks at 48.9 dBm (40.8 dBm average + 8.1 dB), and the most this amplifier gives is 48.8 dBm." });
        Assert.Equal("peak too low", ReportStep.DpdRows(null, fs, null, refused).Single(r => r[0].StartsWith("ACLR", StringComparison.Ordinal))[1]);
        // run with its peaks held: a row says how far
        var held = new JsonArray(new JsonObject { ["f"] = fs[2], ["short"] = 0.6 });
        Assert.Equal("0.6 dB short", ReportStep.DpdRows(held, fs)[0][3]);
    }

    /// <summary>A plot's limits clear its curves above and below, and where a curve crosses the plot's left edge between two points of the sweep.</summary>
    [Fact]
    public void APlotsLimits_ClearItsCurves_AndWhereTheyEnter()
    {
        var (low, high) = ReportStep.Padded([([1, 9, 100], [20, 40, 70])], 4);
        Assert.InRange(low, 20, 30 - 40 / 8.0);
        Assert.InRange(high, 70 + 40 / 8.0, 80);
    }

    /// <summary>Asked of a device matched in its package and on a board, not of a module or an MMIC; the report says which, and the result.</summary>
    [Theory]
    [InlineData(FormFactor.Discrete, true, "FAIL")]
    [InlineData(FormFactor.Dfn, true, "FAIL")]
    [InlineData(FormFactor.Module, false, "Not required")]
    [InlineData(FormFactor.Mmic, false, "Not required")]
    public void EachPathsStability_IsRequiredByFormFactor_AndTheReportSaysSo(string form, bool required, string said)
    {
        var p = new JsonObject { ["form"] = form, ["pathStable"] = true };
        FormFactor.Apply(new JsonObject { ["params"] = p }, [], []);
        Assert.Equal(required, (bool)p["pathStable"]!);
        Assert.Contains(required ? "\"yes\",\"yes\"" : "\"no\",\"no\"", FormFactor.Table(p).ToJsonString());
        var figure = ReportStep.PathFigure(required, 8, true);
        Assert.Equal((said, required ? (bool?)false : null), ((string)figure["value"]!, (bool?)figure["met"]));
    }

    /// <summary>A path short of unconditional stability by under 3 dB of input loss is a near miss, but only when the whole amplifier is stable.</summary>
    [Theory]
    [InlineData(0, false, "PASS", true, false)]
    [InlineData(2.9, true, "2.9 dB", false, true)]
    [InlineData(2.9, false, "FAIL", false, false)]
    [InlineData(3.1, true, "FAIL", false, false)]
    [InlineData(double.PositiveInfinity, true, "FAIL", false, false)]
    public void APathNearlyStable_IsNear_OnlyWithAStableAmplifier(double needs, bool whole, string said, bool met, bool near)
    {
        var figure = ReportStep.PathFigure(true, needs, whole);
        Assert.Equal((said, met, near), ((string)figure["value"]!, (bool)figure["met"]!, (bool)figure["near"]!));
    }

    /// <summary>Within the input loss that is allowed it is met, but only when the whole amplifier is stable without it.</summary>
    [Theory]
    [InlineData(1.7, true, "1.7 dB", true)]
    [InlineData(1.7, false, "FAIL", false)]
    [InlineData(3.2, true, "FAIL", false)]
    [InlineData(0, true, "PASS", true)]
    public void APathWithinTheInputLossAllowed_IsMet(double needs, bool whole, string said, bool met)
    {
        var figure = ReportStep.PathFigure(true, needs, whole, 3);
        // on a quick solve a pass is no proof, and a miss stays one
        var quick = ReportStep.PathFigure(true, needs, whole, 3, "Quick solve: stability not confirmed");
        Assert.NotEqual(true, (bool?)quick["met"]);
        Assert.Equal((bool?)figure["met"] == false, (bool?)quick["met"] == false);
        Assert.Equal("quick solve: not confirmed", (string?)quick["goal"]);
        Assert.Equal((said, met), ((string)figure["value"]!, (bool)figure["met"]!));
    }

    /// <summary>The module's artwork is drawn on the shipped laminate's layers by number.</summary>
    [Fact]
    public void TheModulesLayers_AreTheShippedLaminates()
    {
        var tech = ShippedTechnologies.Load(Laminate.Shipped);
        string Name(int[]? k) => tech.Layers.Single(l => l.Key.Layer == k![0]).Name;
        var on = Laminate.Own;
        Assert.Equal(("Metal 1", "Metal 4", "Outline"), (Name(on.Top), Name(on.Bottom), Name(on.Edge)));
        Assert.Equal(["Metal 2", "Metal 3", "Via 1-2", "Via 2-3", "Via 3-4", "Bar Via 1-2", "Bar Via 2-3", "Bar Via 3-4"], on.Inner.Concat(on.Vias).Concat(on.Bars).Select(Name));
    }

    /// <summary>The product cell placed in a workspace: its parts where the plan put them, the inputs on one side and the outputs across from them.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheProduct_IsLaidOutFromItsPlan(bool laminate)
    {
        const double x = 4e-3, depth = 0.9e-3;
        double land = laminate ? 1.7e-3 : 3e-3, gate = laminate ? 0.2e-3 : -3e-3;
        string[] leads = laminate ? ["G1", "D1", "G2", "D2"] : ["1", "2", "3", "4", "5", "6", "7", "8"];
        var roles = laminate ? null : PackageRoles.Of([.. PackageInside.Of("DFN-7x10-10")!.InnerEnds.Select((e, i) => (e.Name, i < 4 ? "left" : "right", e.YMm * 1e-3))], "auto", out _);
        double s = laminate ? 1.4e-3 : -x;     // where the main device is
        var ends = new Dictionary<string, (double, double, double, double)>
            { ["D1"] = (s, land, 1e-3, 0.4e-3), ["D2"] = (-s, land, 1e-3, 0.4e-3), ["G1"] = (s, gate, 1e-3, 0.4e-3), ["G2"] = (-s, gate, 1e-3, 0.4e-3) };
        double dieY = laminate ? 1e-3 : 1.35e-3;
        var spec = PackagedPlacementTests.Spec([null, null], Arrangement.SeriesWires) with
        {
            Package = new PackageFrame(laminate ? "LGA-10x6-26" : "DFN-7x10-10", leads, laminate ? "S" : "9", ends, laminate ? 0 : LeadTop("DFN-7x10-10"), new Dictionary<string, double>()) { Roles = roles, Laminate = laminate },
            Parts = [new("main die", s, dieY, 0.6e-3, depth), new("peaking die", -s, dieY, 0.8e-3, depth)], LineLength = 1e-3,
        };
        string ws = Path.Combine(_root, "ws");
        Directory.CreateDirectory(ws);
        WorkspacePersistence.SaveToFile(Path.Combine(ws, ".cws"), new CwsFile());
        var manifest = PluginManifestReader.Read(Manifest().ToJsonString()).Manifest!;
        foreach (var c in PackagedPlacement.Cells(spec).Where(c => c.Role is "die" or "product"))
        {
            var files = new List<string> { Path.Combine(_root, c.Name + ".cnl") };
            File.WriteAllText(files[0], c.Cnl);
            foreach (var (name, text) in c.Files) { files.Add(Path.Combine(_root, name)); File.WriteAllText(files[^1], text); }
            var derive = c.Derive is null ? null : JsonNode.Parse(c.Derive)!.AsObject();
            derive?.Remove("view3d");
            var placed = PluginPlacement.Place(new PluginPlacementRequest(ws, manifest, new PluginPlacedCell(c.Name, files)
            {
                Technology = c.Role == "die" ? "mmic-GaAs_2LM_100um" : laminate ? Laminate.Shipped : ShippedTechnologies.DefaultId, Derive = PlacedDerive.Parse(derive, out _),
                Arrange = PlacedArrangement.Parse(c.Arrange is null ? null : JsonNode.Parse(c.Arrange), out _),
            }, []) { RestorePoint = false });
            Assert.True(placed.Outcome == PluginPlacementOutcome.Placed, string.Join(" ", placed.Refusals));
            if (c.Role == "product") Assert.True(File.Exists(Path.Combine(ws, c.Name, CellFolder.LayoutSubFolder, c.Name + ".clay")), string.Join("\n", placed.Notes));
        }
        string prod = PackagedPlacement.Product(spec);
        var layout = LayoutPersistence.LoadFromFile(Path.Combine(ws, prod, CellFolder.LayoutSubFolder, prod + ".clay"));
        LayoutInstance Part(string id) => layout.Instances.Single(i => i.SchematicId == id);
        var (main, peak, inp, outp) = (Part("XM1"), Part("XP1"), Part("TLGM"), Part("TLDM"));
        if (laminate)
        {
            Assert.Equal((1_000_000, -1_400_000, 1_400_000), (main.X, main.Y, peak.Y));           // the main device is the lower one, RF from left to right
            Assert.Equal((0, 1_900_000), (inp.X, outp.X));
            Assert.All(new[] { inp, outp }, l => Assert.Equal(main.Y, l.Y));
        }
        else
        {
            Assert.True(main.Y == peak.Y && main.X < peak.X, $"side by side: {main.X},{main.Y} {peak.X},{peak.Y}");      // turned: the inputs below, the outputs above
            Assert.True(inp.Y < main.Y && main.Y < outp.Y, $"{inp.Y} {main.Y} {outp.Y}");
            Assert.All(new[] { inp, outp }, l => Assert.InRange(l.X - main.X, -1000, 1000));
            // the wires that are simulated are the wires that are drawn: the die's metal, 6 um, is all that lies between them
            var written = PackagedPlacementTests.Heights(PackagedPlacement.Cells(spec).Single(c => c.Role == "product").Cnl);
            var drawn = PackagedPlacementTests.Heights(SchematicCircuit.CnlTextOf(Path.Combine(ws, prod, CellFolder.SchematicSubFolder, prod + ".csch"), ws));
            Assert.Equal(written.Keys.Order(), drawn.Keys.Order());
            foreach (var (name, w) in written)
                foreach (var (u, v) in new[] { (w.Start, drawn[name].Start), (w.End, drawn[name].End), (w.Top, drawn[name].Top) })
                    Assert.True(Math.Abs(u - v) < 10, $"{name}: written {w}, drawn {drawn[name]}");
        }
    }

    private static double LeadTop(string package) => (double)PackageCall.Answer(new JsonObject { ["name"] = package })["inside"]!["leadTop"]!;

    /// <summary>A leadless package's pins are level with its pad; a flanged one's leads stand over the flange.</summary>
    [Fact]
    public void LeadsAreLevelWithThePad_WhereThereAreNoLeads()
    {
        Assert.All(new[] { "DFN-7x10-10", "DFN-6x5-8", "QFN-6x6-20", "LGA-10x6-26" }, p => Assert.Equal(0, LeadTop(p), 9));
        Assert.All(new[] { "TO-248-4-2", "TO-248-6-2" }, p => Assert.InRange(LeadTop(p), 0.1e-3, 1.5e-3));
    }

    /// <summary>At its centre the lumped splitter is the Wilkinson and its line: the same split, lag, match and isolation, at any lag.</summary>
    [Theory]
    [InlineData(-170)]
    [InlineData(-66)]
    [InlineData(0)]
    [InlineData(120)]
    public void TheLumpedSplitter_IsTheWilkinsonAtItsCentre(double lag)
    {
        var line = new SplitterDesign { Centre = 2.1e9, PowerRatio = 2.4, LineDeg = lag };
        var lumped = line with { Kind = SplitterKind.Lumped, Gates = (2.9, 1.4) };
        var (a, b) = (Splitter.S(line, 2.1e9), Splitter.S(lumped, 2.1e9));
        Assert.Equal(a[1, 0].Magnitude, b[1, 0].Magnitude, 6);
        Assert.Equal(a[2, 0].Magnitude, b[2, 0].Magnitude, 6);
        Assert.InRange(Math.Abs(Math.IEEERemainder(Splitter.Lag(line, 2.1e9) - Splitter.Lag(lumped, 2.1e9), 360)), 0, 1e-4);
        foreach (var s in new[] { b[0, 0], b[1, 1], b[2, 2], b[2, 1] }) Assert.InRange(s.Magnitude, 0, 1e-6);
        Assert.All(Splitter.Parts(lumped), p => Assert.True(p.Value > 0 && (p.Kind != 'L' || p.Value < 100e-9), p.ToString()));
    }

    [Fact]
    public void AChoiceIsNarrowedByPattern_AndKeepsTheOneChosen()
        => Assert.Equal(["none", "DFN-2x2-8", "TO-248-6-2"], PluginParams.Offered(["none", "DFN-2x2-8", "QFN-4x4-20", "TO-248-6-2"], ["none", "DFN*"], "TO-248-6-2"));
}
