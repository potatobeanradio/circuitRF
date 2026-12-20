// brief-pk-6 — transistor families, scaling, and their artwork. On the invented process (brief-pk-0 S1, S6: one test per
// claim).

using CircuitRF.Core.Devices.Composed;
using CircuitRF.Core.Elaboration;
using CircuitRF.Engine;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Drc;
using CircuitRF.Design.Layout.Lvs;
using CircuitRF.Design.Layout.PCells;
using CircuitRF.Design.Layout.SchematicSync;
using CircuitRF.Design.Modeling;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.VendorLibraries.ModelLibrary;
using CircuitRF.Design.Workspace;
using static CircuitRF.Ui.Tests.ProcessKits.InventedProcess;

namespace CircuitRF.Ui.Tests.ProcessKits;

public sealed class Pk6TransistorFamiliesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("crf-pk6-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    // ── The stock GaN network's pads and leads follow the finger count ───────────────────────

    /// <summary>A power bar's bond pads grow with its fingers: the GaN network's outer shell scales by them, and every rule names
    /// a variable the network has. The classic shell's pads and leads stay fixed.</summary>
    [Fact]
    public void TheGanNetwork_ScalesItsPadsAndLeads_WithTheFingers()
    {
        Dictionary<string, string?> Rules(string id)
        {
            string cmc = Path.Combine(_dir, id + ".cmc");
            var doc = StockNetworks.Choose(new CmcDocument { Kind = CmcKind.Active }, cmc, id);
            return CmcExtrinsic.Network(doc).Variables.ToDictionary(v => v.Key, v => v.Value.Scaling);
        }
        var gan = Rules("gan-two-shell");
        foreach (string v in new[] { "Lg", "Ld", "Ls", "M_feedback" }) Assert.Equal(PeripheryScaling.PerFingerInverse, gan[v]);
        foreach (string v in new[] { "Cpga", "Cpda", "Cpdga" }) Assert.Equal(PeripheryScaling.PerFinger, gan[v]);
        Assert.All(StockNetworks.Find("gan-two-shell").Scaling.Keys, v => Assert.Contains(v, gan.Keys));
        Assert.Equal(PeripheryScaling.Fixed, Rules("classic-shell")["Ld"] ?? PeripheryScaling.Fixed);
    }

    // ── R-pk6-1 — the scaling rules are chosen from fitted sizes ─────────────────────────────

    /// <summary>
    /// Three sizes of one invented device whose network follows known rules — Rg ∝ W/N, Rs ∝ 1/(N·W), Cpg ∝ N, Lg fixed —
    /// with the base document stating the wrong rule for each. The sizes 2 × 50, 4 × 50 and 4 × 100 µm separate every rule,
    /// so the data alone puts back the right one, and the choice is written into the base document.
    /// </summary>
    [Fact]
    public void Scale_ChoosesTheRuleEachVariableFollowsAcrossSizes_AndWritesIt()
    {
        string Doc(string name, int n, double wUm, bool wrongRules)
        {
            string path = Path.Combine(_dir, name, name + ".cmc");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var doc = StockNetworks.Choose(new CmcDocument { Kind = CmcKind.Active, BasePeriphery = new BasePeriphery(n, $"{wUm} um") },
                                           path, "classic-shell");
            var network = CmcExtrinsic.Network(doc);
            double nr = n / 2.0, wr = wUm / 50.0;
            var values = new Dictionary<string, double>
            {
                ["Rg"] = 3.0 * wr / nr, ["Rs"] = 1.2 / (nr * wr), ["Cpg"] = 20e-15 * nr, ["Lg"] = 40e-12,
            };
            var variables = network.Variables.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
            foreach (var (v, x) in values)
                variables[v] = variables[v] with { Value = x, Scaling = wrongRules ? PeripheryScaling.PerPeriphery : variables[v].Scaling };
            CmcFile.Write(path, CmcExtrinsic.With(doc, network with { Variables = variables }));
            return path;
        }

        string b = Doc("fet-2x50", 2, 50, wrongRules: true);
        string c = Doc("fet-4x50", 4, 50, wrongRules: false);
        string d = Doc("fet-4x100", 4, 100, wrongRules: false);

        var lines = PeripheryScalingFit.Scale(b, [c, d], dryRun: false);

        var written = CmcExtrinsic.Network(CmcFile.Read(b)).Variables;
        Assert.Equal(PeripheryScaling.PerWidthPerFingerInverse, written["Rg"].Scaling);
        Assert.Equal(PeripheryScaling.PerPeripheryInverse, written["Rs"].Scaling);
        Assert.Equal(PeripheryScaling.PerFinger, written["Cpg"].Scaling);
        Assert.Equal(PeripheryScaling.Fixed, written["Lg"].Scaling);
        Assert.Contains(lines, l => l.Kind == "variable" && l.Name == "Rg" && l.Text.Contains("RMS 0 %", StringComparison.Ordinal));
    }

    // ── R-pk6-3 / R-pk6-5 — the FET generator: within the rules, and recognised as what it is ─────────────────

    /// <summary>The generator's artwork at a size between the two fitted ones, in both source variants.</summary>
    private static PCellResult Fet(string source, int n = 4, double wUm = 75)
        => FetPCell.Generate(new Dictionary<string, PCellValue>
        {
            ["N"] = PCellValue.Int(n), ["W"] = PCellValue.Real(wUm * 1e-6), ["Source"] = PCellValue.Text(source),
        }, WithManual(), PCellLayerSelection.Default);

    [Theory]
    [InlineData("Via")]
    [InlineData("Airbridge")]
    public void TheFet_AtASizeBetweenTheFittedOnes_MeetsEveryCheckedRule(string source)
    {
        var fet = Fet(source);
        Assert.Null(fet.Diagnostics);
        var result = DrcEngine.Run([.. fet.Shapes], WithManual());
        Assert.True(result.Violations.Count == 0, string.Join("\n", result.Violations.Select(v => $"{v.RuleName} {v.Kind} {v.Marker}")));
        Assert.Equal(source == "Via", fet.Shapes.Any(s => s.Layer == BackVia));
    }

    /// <summary>LVS's device recognition reads the drawn FET as one transistor of four 75 µm fingers whose gate, drain and
    /// source are three nets — the device the schematic places.</summary>
    [Fact]
    public void TheFet_IsRecognisedWithItsFingersAndUnitWidth()
    {
        var tech = WithManual();
        string cellDir = CellFolder.CreateCellFolder(_dir, "Fet");
        string layoutDir = CellFolder.SubFolderPath(cellDir, ViewType.Layout);
        Directory.CreateDirectory(layoutDir);
        var view = new LayoutView { DbuPerMicron = Dbu };
        view.Shapes.AddRange(Fet("Via").Shapes);
        string clay = Path.Combine(layoutDir, "Fet.clay");
        LayoutPersistence.SaveToFile(clay, view);

        var netlist = LayoutRead.Read(view, clay, cellDir, tech, null, null, new LvsHierarchyContext { Recognize = true });

        var device = Assert.Single(netlist.Devices, d => d.Type.Kind == DeviceKind.Transistor);
        Assert.Equal(4.0, Assert.IsType<double>(device.Parameters["NOF"]));
        Assert.Equal(75.0, Assert.IsType<double>(device.Parameters["UGW"]), 9);
        Assert.Equal(3, device.Terminals.Select(t => t.NetIndex).Distinct().Count());
        Assert.DoesNotContain(netlist.Notes, n => n.Id is "lvs.recognize.contacts-split" or "lvs.recognize.terminal-count");
    }

    /// <summary>
    /// A workspace on a kit of the invented process, its FET-A published from a model measured at 4 × 125 µm and placed at
    /// 4 × 75 µm: Update Layout draws it with the generator its Devices entry names, the layout meets every checked rule,
    /// and LVS pairs the drawn transistor with the placed one, terminal for terminal.
    /// </summary>
    [Fact]
    public void APlacedKitFet_IsDrawnByItsGenerator_DrcCleanAndLvsClean()
    {
        string kit = Path.Combine(_dir, "Invented");
        var made = CircuitRF.Design.ProcessKits.ProcessKits.Create(kit, "Invented", "mmic-GaAs_2LM_100um");
        string cmodel = Path.Combine(made.ModelsDir, "fet-a.cmodel");
        File.Copy(Path.Combine(RepoRoot(), "examples", "Model Composer", "synthetic-gan", "gan_4x125.cmodel"), cmodel);
        var kitTech = WithManual();
        kitTech.Name = "Invented";
        TechPersistence.SaveToFile(made.CtechPath, kitTech);
        var source = ModelCellFromModel.Open(cmodel, out string? why) ?? throw new InvalidOperationException(why);
        using (var staged = ModelCellFromModel.Stage(source))
            Assert.True(ModelLibraryExport.Export(staged.CellDir, new ExportOptions
            {
                LibraryDir = kit, Category = CircuitRF.Design.ProcessKits.ProcessKits.DevicesCategory, PartNumber = "FET-A",
            }).Succeeded);

        var ws = WorkspaceCreate.Create(_dir, "ws", null, processKitDir: kit);
        string cellDir = CellFolder.CreateCellFolder(ws.WorkspaceDir, "amp");
        string schDir = Directory.CreateDirectory(CellFolder.SubFolderPath(cellDir, ViewType.Schematic)).FullName;
        string layoutDir = Directory.CreateDirectory(CellFolder.SubFolderPath(cellDir, ViewType.Layout)).FullName;
        var fet = new EditableComponent
        {
            InstanceName = "X1", Symbol = SymbolKind.Generic,
            CellRef = VendorModelRefs.RefFor("Invented", CircuitRF.Design.ProcessKits.ProcessKits.DevicesCategory + "/FET-A"),
        };
        fet.Parameters.Add(new EditableParameter { Name = "N", Expression = "4" });
        fet.Parameters.Add(new EditableParameter { Name = "W", Expression = "75", Unit = "um" });
        var model = new SchematicEditModel { SchematicDirectory = schDir };
        model.Components.Add(fet);
        var symbol = CellSymbolResolver.Resolve(fet.ExternalSymbolRef!, schDir).Symbol!;
        foreach (var (pin, name) in symbol.Pins.OrderBy(p => p.PortIndex).Zip(new[] { "g", "d", "s", "t" }))
            model.NetLabels.Add(new EditableNetLabel { X = pin.LocalX, Y = pin.LocalY, Name = name });
        string csch = Path.Combine(schDir, "amp.csch");
        SchematicPersistence.SaveToFile(csch, model);

        string clay = Path.Combine(layoutDir, "amp.clay");
        var target = new LayoutView { DbuPerMicron = Dbu };
        var plan = SchematicLayoutPlanner.Plan(model, target, schDir, ws.WorkspaceDir, layoutDir, kitTech, made.CtechPath,
                                               DiskCellResolver.Instance, targetLayoutPath: clay);
        Assert.Empty(plan.NoLayoutWarnings);
        plan.ApplyTo(target);
        LayoutPersistence.SaveToFile(clay, target);

        var placed = Assert.Single(target.Instances, i => i.SchematicId == "X1");
        var origin = Assert.IsType<PCellOrigin>(CellLayoutResolver.Resolve(placed.CellRef, layoutDir).View!.PCellOrigin);
        Assert.Equal(FetPCell.GeneratorId, origin.GeneratorId);
        Assert.Equal(75e-6, origin.Parameters["W"].AsReal(), 12);
        Assert.Equal("FET-A", origin.Parameters[FetPCell.DeviceParam].AsText());

        var flat = LayoutDesignFlatten.Flatten(target, cellDir, kitTech, null, null);
        Assert.Empty(flat.UnresolvedInstances);
        var drc = DrcEngine.Run(flat.Shapes, kitTech);
        Assert.True(drc.Violations.Count == 0, string.Join("\n", drc.Violations.Select(v => $"{v.RuleName} {v.Kind} {v.Marker}")));

        var lvs = LvsRun.Run(cellDir);
        Assert.True(!lvs.Findings.Any(f => f.Severity >= CircuitRF.Diagnostics.DiagnosticSeverity.Warning),
                    string.Join("\n", lvs.Findings.Select(f => $"{f.Severity} {f.Id} {f.Render()}")));
        Assert.Contains(lvs.Comparison.Devices, d => d.SchematicName == "X1");

        // And it simulates at that size: the core at 75/125 of the model's unit width, each pin on a 50 Ω termination.
        var bench = new SchematicEditModel { SchematicDirectory = schDir };
        bench.Components.Add(fet);
        int port = 0;
        foreach (var pin in symbol.Pins.OrderBy(p => p.PortIndex))
        {
            var term = new EditableComponent { InstanceName = $"P{++port}", Symbol = SymbolKind.Term, X = pin.LocalX, Y = pin.LocalY + 200 };
            term.Parameters.Add(new EditableParameter { Name = "Num", Expression = $"{port}" });
            term.Parameters.Add(new EditableParameter { Name = "Z", Expression = "50" });
            bench.Components.Add(term);
            bench.Components.Add(new EditableComponent { InstanceName = $"G{port}", Symbol = SymbolKind.Ground, X = pin.LocalX, Y = pin.LocalY + 400 });
        }
        var extracted = NetExtractor.Extract(bench, "tb", DiskCellResolver.Instance);
        Assert.Null(extracted.RunRefusal);
        using var elaborated = new Elaborator(extracted.Library).Elaborate(extracted.TestBench);
        var core = Assert.Single(elaborated.Components.Select(c => c.Model).OfType<ComposedCoreModel>());
        Assert.Equal(0.6, core.WidthRatio, 12);
        Assert.True(NonlinearDcEngine.Run(elaborated).Converged);
    }

    /// <summary>
    /// A kit's second model of a device (a native one beside the fitted one) is its own part, under its own name. Its
    /// part.cpart names the device it is a model of, and Update Layout draws that device's artwork for it; without that
    /// name it draws nothing, and says why rather than calling the part a missing cell.
    /// </summary>
    [Fact]
    public void ASecondModelOfADevice_NamingItsDevice_IsDrawnAsThatDevice()
    {
        string kit = Path.Combine(_dir, "Invented");
        var made = CircuitRF.Design.ProcessKits.ProcessKits.Create(kit, "Invented", "mmic-GaAs_2LM_100um");
        string cmodel = Path.Combine(made.ModelsDir, "fet-a.cmodel");
        File.Copy(Path.Combine(RepoRoot(), "examples", "Model Composer", "synthetic-gan", "gan_4x125.cmodel"), cmodel);
        var kitTech = WithManual();
        kitTech.Name = "Invented";
        TechPersistence.SaveToFile(made.CtechPath, kitTech);
        var source = ModelCellFromModel.Open(cmodel, out string? why) ?? throw new InvalidOperationException(why);
        using (var staged = ModelCellFromModel.Stage(source))
            Assert.True(ModelLibraryExport.Export(staged.CellDir, new ExportOptions
            {
                LibraryDir = kit, Category = CircuitRF.Design.ProcessKits.ProcessKits.DevicesCategory, PartNumber = "FET-A",
            }).Succeeded);

        // The second model: the same folder under another category and part name, naming FET-A as its device.
        string fitted = Path.Combine(kit, CircuitRF.Design.ProcessKits.ProcessKits.DevicesCategory, "FET-A");
        string second = Path.Combine(kit, "Other", "FET-A-2");
        foreach (string f in Directory.EnumerateFiles(fitted, "*", SearchOption.AllDirectories))
        {
            string to = Path.Combine(second, Path.GetRelativePath(fitted, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to);
        }
        string cpart = Path.Combine(second, ModelFolder.PartFileName);
        var manifest = ModelPartManifest.Read(cpart).Manifest!;
        ModelPartManifest.Write(cpart, manifest with { Part = "FET-A-2", PublishedHash = "", Device = "FET-A" });

        var ws = WorkspaceCreate.Create(_dir, "ws", null, processKitDir: kit);
        string cellDir = CellFolder.CreateCellFolder(ws.WorkspaceDir, "amp");
        string schDir = Directory.CreateDirectory(CellFolder.SubFolderPath(cellDir, ViewType.Schematic)).FullName;
        string layoutDir = Directory.CreateDirectory(CellFolder.SubFolderPath(cellDir, ViewType.Layout)).FullName;
        SchematicLayoutPlan PlanWith(string part, Technology? layoutTech = null)
        {
            var fet = new EditableComponent { InstanceName = "X1", Symbol = SymbolKind.Generic, CellRef = VendorModelRefs.RefFor("Invented", "Other/" + part) };
            fet.Parameters.Add(new EditableParameter { Name = "N", Expression = "4" });
            fet.Parameters.Add(new EditableParameter { Name = "W", Expression = "75", Unit = "um" });
            var model = new SchematicEditModel { SchematicDirectory = schDir };
            model.Components.Add(fet);
            return SchematicLayoutPlanner.Plan(model, new LayoutView { DbuPerMicron = Dbu }, schDir, ws.WorkspaceDir, layoutDir, layoutTech ?? kitTech,
                                               made.CtechPath, DiskCellResolver.Instance, targetLayoutPath: Path.Combine(layoutDir, "amp.clay"));
        }

        var plan = PlanWith("FET-A-2");
        Assert.Empty(plan.NoLayoutWarnings);
        var target = new LayoutView { DbuPerMicron = Dbu };
        plan.ApplyTo(target);
        var placed = Assert.Single(target.Instances, i => i.SchematicId == "X1");
        var origin = Assert.IsType<PCellOrigin>(CellLayoutResolver.Resolve(placed.CellRef, layoutDir).View!.PCellOrigin);
        Assert.Equal((FetPCell.GeneratorId, "FET-A"), (origin.GeneratorId, origin.Parameters[FetPCell.DeviceParam].AsText()));

        // On a layout of another technology the device is not there to draw: refused, naming both and the remedy.
        var other = WithManual();
        other.Name = "Elsewhere";
        string refused = Assert.Single(PlanWith("FET-A-2", other).NoLayoutWarnings);
        Assert.Contains("\"Invented\"", refused, StringComparison.Ordinal);
        Assert.Contains("\"Elsewhere\"", refused, StringComparison.Ordinal);
        Assert.Contains("Change Technology…", refused, StringComparison.Ordinal);

        // Back the other way: the device placed at 4 x 75 µm pushes its size onto a component that says 2 x 50 µm.
        var back = new EditableComponent { InstanceName = "X1", Symbol = SymbolKind.Generic, CellRef = VendorModelRefs.RefFor("Invented", "Other/FET-A-2") };
        back.Parameters.Add(new EditableParameter { Name = "N", Expression = "2" });
        back.Parameters.Add(new EditableParameter { Name = "W", Expression = "50", Unit = "um" });
        var schematic = new SchematicEditModel { SchematicDirectory = schDir };
        schematic.Components.Add(back);
        var pushed = CircuitRF.Ui.Layout.LayoutToSchematicGenerator.Run(target, schematic, layoutDir, kitTech);
        Assert.Equal(1, pushed.UpdatedCount);
        pushed.Command!.Execute();
        Assert.Equal(("4", "75"), (back.Parameters.Single(p => p.Name == "N").Expression, back.Parameters.Single(p => p.Name == "W").Expression));

        // Placed in the layout first, linked to nothing: Update Schematic from Layout creates the part named after the device.
        placed.SchematicId = null;
        var empty = new SchematicEditModel { SchematicDirectory = schDir };
        var created = CircuitRF.Ui.Layout.LayoutToSchematicGenerator.Run(target, empty, layoutDir, kitTech);
        Assert.Equal(1, created.CreatedCount);
        created.Command!.Execute();
        var made1 = Assert.Single(empty.Components);
        Assert.Equal(VendorModelRefs.RefFor("Invented", CircuitRF.Design.ProcessKits.ProcessKits.DevicesCategory + "/FET-A"), made1.CellRef);
        Assert.Equal("4", made1.Parameters.Single(p => p.Name == "N").Expression);

        ModelPartManifest.Write(cpart, manifest with { Part = "FET-A-2", PublishedHash = "", Device = null });
        Assert.Contains("draws no artwork", Assert.Single(PlanWith("FET-A-2").NoLayoutWarnings), StringComparison.Ordinal);
    }

    private static string RepoRoot()
    {
        string? d = AppContext.BaseDirectory;
        while (d is not null && !File.Exists(Path.Combine(d, "circuitRF.slnx"))) d = Path.GetDirectoryName(d);
        return d ?? throw new InvalidOperationException("repo root not found");
    }
}
