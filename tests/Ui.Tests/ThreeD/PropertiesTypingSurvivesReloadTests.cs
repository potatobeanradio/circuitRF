// ================================================================
//  PropertiesTypingSurvivesReloadTests.cs — a field of a .c3d's Properties panel typed in and not yet committed survives the
//  reload that adopting the previous edit's scene performs. A heat source's corner was committed, the next field typed,
//  and the reload rebuilt every field from the document: the typing vanished. And a heat source's power naming no variable
//  is said under the field, not first by Simulate. A bond wire's point rows, loop height and span, and a polygon's outline points, the same.
// ================================================================

using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.ThreeD;
using CircuitRF.Design.Workspace;
using CircuitRF.Engine.Em3d;
using CircuitRF.Ui.ThreeD;
using CircuitRF.Ui.Viewer3D;
using Xunit;

namespace CircuitRF.Ui.Tests.ThreeD;

[Collection(CircuitRF.Ui.Tests.Viewer3D.Viewer3DCollection.Name)]
public sealed class PropertiesTypingSurvivesReloadTests : IDisposable
{
    private const long Um = 1000;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "crf-typing-" + Guid.NewGuid().ToString("N")[..12]);
    private readonly List<C3dEditorViewModel> _open = [];
    private readonly System.Collections.Concurrent.ConcurrentQueue<Action> _posted = new();

    public PropertiesTypingSurvivesReloadTests()
    {
        Snap3DPreference.TestOverrideActive = true;
        Lod3DPreference.TestOverrideActive = true;
    }

    public void Dispose()
    {
        foreach (var vm in _open) vm.Dispose();
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
    }

    [Fact]
    public void TheNextFieldTyped_WhileThePreviousEditsSceneIsAdopted_KeepsItsText()
    {
        var vm = OpenOnHeatSource("Pdiss");
        var p = vm.Properties;
        var u = p.Fields.Single(f => f.Path == "Sheet.Rect.Min[0]");
        u.Text = "-50";
        p.CommitField(u);                                                  // the corner committed: its scene rebuilds
        p.Fields.Single(f => f.Path == "Sheet.Rect.Min[1]").Text = "-60";  // the next field typed meanwhile
        p.ThermalFields.Single(f => f.Key == "Power").Text = "2";
        Settle(vm);                                                        // adopted: the panel reloads
        Assert.Equal("-60", p.Fields.Single(f => f.Path == "Sheet.Rect.Min[1]").Text);
        Assert.Equal("2", p.ThermalFields.Single(f => f.Key == "Power").Text);
        Assert.Equal(-50 * Um, vm.Document.HeatSources.Single().Sheet!.Rect!.Min.U);

        p.CommitField(p.Fields.Single(f => f.Path == "Sheet.Rect.Min[1]"));   // and it commits as typed
        p.CommitThermalField(p.ThermalFields.Single(f => f.Key == "Power"));
        Assert.Equal(-60 * Um, vm.Document.HeatSources.Single().Sheet!.Rect!.Min.V);
        Assert.Equal("2", vm.Document.HeatSources.Single().Power);
    }

    [Fact]
    public void APowerNamingNoVariable_IsSaidUnderTheField()
    {
        Assert.Equal("", OpenOnHeatSource("Pdiss").Properties.ThermalFields.Single(f => f.Key == "Power").Note);
        Assert.Contains("'P', which is no variable", OpenOnHeatSource("P").Properties.ThermalFields.Single(f => f.Key == "Power").Note);
    }

    [Fact]
    public void ABondWiresNextEntryTyped_WhileThePreviousEditsSceneIsAdopted_KeepsItsText()
    {
        var vm = Open(new C3dDocument
        {
            DisplayUnit = LayoutUnit.Um, SnapDbu = 1 * Um,
            Objects =
            [
                new C3dBox { Name = "die", Material = "Fill", Min = new(0, 0, 0), Size = new(100 * Um, 60 * Um, 20 * Um) },
                new C3dBox { Name = "lead", Material = "Fill", Min = new(600 * Um, 0, 0), Size = new(100 * Um, 60 * Um, 20 * Um) },
                new C3dWire
                {
                    Name = "w1", Material = "Fill",
                    Points = [new(50 * Um, 20 * Um, 20 * Um), new(350 * Um, 20 * Um, 200 * Um), new(650 * Um, 20 * Um, 20 * Um)],
                },
            ],
        }, "w1");
        var p = vm.Properties;
        p.WirePoints[1].ZField.Text = "210.0004";
        p.CommitWirePoint(p.WirePoints[1]);          // its write reloads the panel before the commit returns
        p.WirePoints[1].XField.Text = "360";         // the next coordinate typed meanwhile
        string span = p.WireSpan + "1";
        p.WireSpan = span;
        Settle(vm);
        Assert.Equal("360", p.WirePoints[1].XField.Text);
        Assert.Equal(span, p.WireSpan);
        Assert.Equal("210", p.WirePoints[1].ZField.Text);   // the committed one shows what is stored, not the text it was typed as
    }

    [Fact]
    public void APolygonsNextPointTyped_WhileThePreviousEditsSceneIsAdopted_KeepsItsText()
    {
        var vm = Open(new C3dDocument
        {
            DisplayUnit = LayoutUnit.Um, SnapDbu = 1 * Um,
            Objects =
            [
                new C3dSheet
                {
                    Name = "poly", Material = "Fill", Plane = C3dPlane.XY, Offset = 0,
                    Outline = [new(0, 0), new(500 * Um, 0), new(700 * Um, 300 * Um), new(0, 400 * Um)],
                },
            ],
        }, "poly");
        var p = vm.Properties;
        C3dOutlinePointRow Row(int i) => p.OutlinePoints.OfType<C3dOutlinePointRow>().Single(r => r.Index == i);
        Row(1).X = "510";
        p.CommitOutlinePoint(Row(1));               // its write reloads the panel before the commit returns
        Row(2).Y = "320";                           // the next point typed meanwhile
        Settle(vm);
        Assert.Equal("320", Row(2).Y);
        Assert.Equal("510", Row(1).X);              // the committed one, as stored
        p.CommitOutlinePoint(Row(2));
        Assert.Equal(320 * Um, ((C3dSheet)vm.Document.Objects.Single()).Outline[2].V);
    }

    // ── helpers ─────────────────────────────────────────────────────────────────────────────

    private C3dEditorViewModel OpenOnHeatSource(string power)
    {
        var doc = new C3dDocument
        {
            Objects =
            [
                new C3dBox { Name = "sub", Material = "Fill", Min = new C3dPoint3(0, 0, 0), Size = new C3dPoint3(1000 * Um, 1000 * Um, 100 * Um) },
            ],
            Variables = [new C3dVariable { Name = "Pdiss", Expression = "1" }],
            HeatSources =
            [
                new C3dHeatSource
                {
                    Name = "fet", Power = power,
                    Sheet = new C3dHeatSheet { Plane = C3dPlane.XY, Offset = 100 * Um, Rect = new C3dRect { Min = new C3dPoint2(400 * Um, 400 * Um), Size = new C3dPoint2(200 * Um, 200 * Um) } },
                },
            ],
            Setups = [EmSetupPersistence.ToEmbedded(new EmSetup { Name = "T1", Problem3D = Em3dProblemType.Thermal, Thermal = new CemThermal() })],
        };
        var vm = Open(doc, "fet");
        Assert.True(vm.Properties.IsThermalPlace);
        return vm;
    }

    private C3dEditorViewModel Open(C3dDocument doc, string row)
    {
        string ws = Path.Combine(_root, "ws" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(ws);
        TechPersistence.SaveToFile(Path.Combine(ws, "tech.ctech"), new Technology { Name = "tech", Materials = [new TechMaterial { Name = "Fill", Epsr = 2 }] });
        WorkspacePersistence.SaveToFile(Path.Combine(ws, ".cws"), new CwsFile { DefaultTechRef = "tech.ctech" });
        string dir = Path.Combine(ws, "Cell", "3d");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "Cell.c3d");
        C3dPersistence.SaveToFile(path, doc);
        var fake = new PatchRecordingBackend();
        var vm = new C3dEditorViewModel(path, C3dPersistence.LoadFromFile(path), () => fake, () => Path.Combine(ws, ".cws"), _posted.Enqueue);
        _open.Add(vm);
        vm.RestoreActiveSetup(null);
        vm.Viewer.Resized(400, 300);
        vm.Viewer.Session.EnsureBackend();
        vm.Start();
        Settle(vm);
        vm.SelectedTreeItem = vm.Tree.SelectMany(g => g.Items).Single(i => i.Name == row);
        return vm;
    }

    private void Settle(C3dEditorViewModel vm)
        => Assert.True(SpinWait.SpinUntil(() =>
        {
            while (_posted.TryDequeue(out var a)) a();
            return vm.AdoptedGeneration == vm.Viewer.Source.Requested;
        }, TimeSpan.FromSeconds(60)), "the scene never settled");
}
