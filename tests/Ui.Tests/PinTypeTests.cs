using System.IO;
using System.Linq;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Plugins;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.Symbol;
using CircuitRF.Render;
using CircuitRF.Ui.Clipboard;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.ViewModels;
using Symbol = CircuitRF.Design.Symbol.Symbol;

namespace CircuitRF.Ui.Tests;

/// <summary>A symbol pin's optional type, and the warning when two types meet on a net.</summary>
[Collection(CellStatGlobalsCollection.Name)]
public sealed class PinTypeTests : IDisposable
{
    private readonly string _ws = Directory.CreateTempSubdirectory("crf-pintype-").FullName;
    public void Dispose() => Directory.Delete(_ws, recursive: true);

    /// <summary>IN and OUT optical, V+ electrical, V- with no type.</summary>
    private static Symbol Shifter() => new([],
    [
        new(-200, 0, 0, "IN") { PinType = "optical" }, new(200, 0, 1, "OUT") { PinType = "Optical" },
        new(0, -200, 2, "V+") { PinType = "electrical" }, new(0, 200, 3, "V-"),
    ]);

    private string CellWith(string name, Symbol symbol)
    {
        string cell = CellFolder.CreateCellFolder(_ws, name);
        SymbolPersistence.SaveToFile(Path.Combine(CellFolder.SubFolderPath(cell, ViewType.Symbol), name + ".csym"), symbol);
        return cell;
    }

    private static string SheetPath(string cell) => Path.Combine(CellFolder.SubFolderPath(cell, ViewType.Schematic), Path.GetFileName(cell) + ".csch");

    /// <summary>Saves the parts in the cell's schematic, each net of <paramref name="nets"/> made by one label on a stub at every pin of it.</summary>
    private static string Draw(string cell, EditableComponent[] parts, params (string Net, (double X, double Y)[] At)[] nets)
    {
        var m = new SchematicEditModel();
        m.Components.AddRange(parts);
        foreach (var (net, at) in nets)
            foreach (var (x, y) in at)
            {
                var w = new EditableWire();
                w.Points.AddRange([(x, y), (x + 50, y + 50)]);
                m.Wires.Add(w);
                m.NetLabels.Add(new EditableNetLabel { Name = net, X = x, Y = y });
            }
        SchematicPersistence.SaveToFile(SheetPath(cell), m);
        return SheetPath(cell);
    }

    private static EditableComponent Shifter(string name, double x) => new() { InstanceName = name, Symbol = SymbolKind.Generic, CellRef = "../../Shifter", X = x };
    private static EditableComponent Part(string name, SymbolKind kind, double x, double y) => new() { InstanceName = name, Symbol = kind, X = x, Y = y };

    [Fact]
    public void TwoTypesOnANet_AreOneWarning_AcrossLabels_AndInASubCell()
    {
        CellWith("Shifter", Shifter());
        string sheet = CellWith("Sheet", new Symbol([], []));
        string csch = Draw(sheet, [Shifter("U1", 0), Shifter("U2", 1000), Shifter("U3", 2000)],
            ("good", [(200, 0), (800, 0), (0, 200)]),              // optical to optical, and a pin with no type
            ("bad", [(1200, 0), (0, -200), (2000, -200)]));        // U2.OUT, U1.V+ and U3.V+

        var plugin = PluginSchematic.FromFile(csch, _ws);
        string said = Assert.Single(plugin.Problems, p => p.Contains("pin types differ"));
        Assert.Equal("pin types differ on net 'bad': U1.V+ is electrical, U2.OUT is Optical.", said);
        Assert.Equal(["optical", "Optical", "electrical", null],
                     plugin.Pins.Where(p => (string)p!["instance"]! == "U1").OrderBy(p => (int)p!["pin"]!).Select(p => (string?)p!["pinType"]));

        string top = Draw(CellWith("Top", new Symbol([], [])), [new EditableComponent { InstanceName = "X1", Symbol = SymbolKind.Generic, CellRef = "../../Sheet" }]);
        Assert.Equal(["Cell 'Sheet': " + said],
                     SchematicCircuit.ExtractInWorkspace(SchematicPersistence.LoadFromFile(top).model, "Top", DiskCellResolver.Instance, top).PinTypeWarnings);
    }

    /// <summary>No built-in part is optical, so none needs a type of its own. A probe reads any net, and an unwired optical pin is not a mismatch.</summary>
    [Theory]
    [InlineData(SymbolKind.Resistor, true)]
    [InlineData(SymbolKind.Ground, true)]
    [InlineData(SymbolKind.VProbe, false)]
    public void AnOpticalPinOnABuiltInPart_IsAWarning(SymbolKind kind, bool warns)
    {
        CellWith("Shifter", Shifter());
        var part = Part("Q1", kind, 1000, 1000);
        var (_, dx, dy) = SymbolPortDefs.For(part)[0];
        string csch = Draw(CellWith("Sheet", new Symbol([], [])), [Shifter("U1", 0), part, Part("R9", SymbolKind.Resistor, 3000, 0)],
            ("n", [(-200, 0), (1000 + dx, 1000 + dy)]),
            ("m", [(0, -200), (0, 200), (3000, -200)]));           // electrical and untyped pins on a resistor
        var said = SchematicCircuit.ExtractInWorkspace(SchematicPersistence.LoadFromFile(csch).model, "Sheet", DiskCellResolver.Instance, csch).PinTypeWarnings;
        if (!warns) { Assert.Empty(said); return; }
        string one = Assert.Single(said);
        Assert.Contains("U1.IN is optical, Q1 is electrical.", one);
    }

    /// <summary>A connected optical pin takes the theme's own color, an open one the warning color, and an electrical pin neither.</summary>
    [Fact]
    public void AnOpticalPin_IsDrawnInTheThemesColor()
    {
        var pink = new Rgba(250, 0, 200);
        var theme = SchematicRenderTheme.FromTheme(new ColorTheme("t",
            new Dictionary<string, Rgba> { [ColorRole.SchematicOpticalPin] = pink }, new Dictionary<string, Rgba>()), ColorVariant.Light);
        Assert.Contains(ColorRole.SchematicOpticalPin, ColorRole.All);   // what Settings lists

        Assert.Equal((true, false), Drawn("optical", wired: true));
        Assert.Equal((false, true), Drawn("optical", wired: false));
        Assert.Equal((false, false), Drawn("electrical", wired: true));

        (bool Pink, bool Warning) Drawn(string type, bool wired)
        {
            var c = new SchematicComponent
            {
                Id = "U1", Symbol = SymbolKind.Generic, FullBbMinX = -50, FullBbMinY = -50, FullBbMaxX = 50, FullBbMaxY = 50,
                Ports = [new SchematicPortDef("IN", 0, 0, wired ? PortConnectionState.Connected : PortConnectionState.Unconnected,
                                              Optical: PinTypes.IsOptical(new SymbolPin(0, 0, 0) { PinType = type }))],
            };
            using var bmp = new SkiaSharp.SKBitmap(100, 100);
            using var canvas = new SkiaSharp.SKCanvas(bmp);
            SchematicRenderer.Draw(canvas, (100, 100), new SchematicModel { Components = [c] }, null, -12.5, -12.5, 4.0, theme, excludeGrid: true);
            var px = bmp.Pixels;
            return (px.Any(p => p == new SkiaSharp.SKColor(pink.R, pink.G, pink.B)), px.Any(p => p == theme.Warning));
        }
    }

    [Fact]
    public void AType_IsEditedUndoneCopiedAndSaved_AndASymbolWithoutOneIsWrittenAsBefore()
    {
        var sym = new EditableSymbol { UserEditable = true };
        sym.Pins.AddRange([new(-100, 0, 0), new(100, 0, 1)]);
        string before = SymbolPersistence.Serialize(sym.ToSymbol());
        Assert.DoesNotContain("PinType", before);

        var vm = new SymbolEditorViewModel(sym);
        vm.OnPointerPressed(100, 0, Avalonia.Input.KeyModifiers.None, clickCount: 1);
        var inspector = new SymbolPrimitiveInspectorViewModel();
        inspector.SetContext(vm);
        inspector.PinType = " optical ";
        Assert.Equal("optical", sym.Pins[1].PinType);
        Assert.Contains("\"optical\"", SymbolClipboard.SerializeSelection([], [sym.Pins[1]]));
        Assert.Equal("optical", SymbolPersistence.Deserialize(SymbolPersistence.Serialize(sym.ToSymbol())).Pins[1].PinType);

        vm.UndoCommand.Execute(null);
        Assert.Equal(before, SymbolPersistence.Serialize(sym.ToSymbol()));
    }
}
