// VPD-2 — the data block an SVG or PDF of a schematic carries (docs/briefs/brief-vector-picture-data.md).

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using CircuitRF.Cli;
using CircuitRF.Design.PictureData;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.Symbol;

namespace CircuitRF.Ui.Tests.Render;

public sealed class SchematicPictureDataTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("crf-vpd2-").FullName;
    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* best effort */ } }

    private static readonly JsonSerializerOptions Read = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private static JsonElement Block(SchematicEditModel model, bool includeHidden = false)
    {
        var (drawn, _) = model.BuildRenderModel();
        return JsonDocument.Parse(SchematicPictureData.Build(model, drawn, -10_000, -10_000, 0.05, 1000, 1000, includeHidden).Json).RootElement;
    }

    /// <summary>The Two Tone example rendered by the verb, rebuilt from nothing but its SVG: every pin is on the net it was on.</summary>
    [Fact]
    public void AShippedSchematic_RebuiltFromItsPicture_HasTheSameNets()
    {
        string dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "circuitRF.slnx"))) dir = Path.GetDirectoryName(dir)!;
        string csch = Path.Combine(dir, "examples", "Harmonic Balance", "TwoTone", "schematic", "TwoTone.csch");
        string svg = Path.Combine(_root, "a.svg");
        JsonRun.Reset();
        Assert.Equal(0, CliEntry.Run(["render", csch, "-o", svg]));
        var block = JsonDocument.Parse(XDocument.Load(svg).Descendants(XName.Get("data", PictureDataCarrier.SvgNamespace)).Single().Value).RootElement;

        var original = SchematicPersistence.LoadFromFile(csch).model;
        // The transistor is a cell: the block has its name, and the import finds the cell itself by the name.
        string workspace = Path.Combine(dir, "examples", "Harmonic Balance");
        var made = PictureSchematicImport.Import(Assert.Single(PictureDataReader.ReadFile(svg).Pictures).Drawing, _root, "TwoTone", workspace);
        Assert.Equal([Path.Combine(_root, "TwoTone")], made.CreatedCellDirs);
        var rebuilt = SchematicPersistence.LoadFromFile(made.ViewPath!).model;

        static string[] Nets(SchematicEditModel m) => [.. NetExtractor.Extract(m).PinNets.GroupBy(p => p.Net)
            .Select(g => string.Join(" ", g.Select(p => $"{p.Instance}.{p.PortIndex}").Order())).Order()];
        Assert.True(Nets(original).Length > 5);
        Assert.Equal(Nets(original), Nets(rebuilt));
        static string Shown(SchematicEditModel m) => string.Join('\n', m.Components.Select(c => $"{c.InstanceName} {c.Symbol} {c.X},{c.Y} {c.Rotation} {c.MirrorX} "
            + string.Join(" ", c.LabelParameters().Where(p => p.Expression.Length > 0).Select(p => $"{p.Name}={p.Expression}{p.Unit}"))));
        Assert.Equal(Shown(original), Shown(rebuilt));

        // The pins in the block are where the wires end, so the wiring reads without circuitRF's symbols.
        var r = original.Components.First(c => c.PortCount == 2);
        var pin = block.GetProperty("components").Deserialize<List<PictureComponent>>(Read)!.Single(c => c.Name == r.InstanceName).Pins[1];
        Assert.Equal(r.GetPortWorldCoord(1), (pin.X, pin.Y));
    }

    /// <summary>A cell the workspace does not have is made with the picture's symbol, so the wire is still on its pin.</summary>
    [Fact]
    public void ACellThatIsNotHere_IsMadeWithItsSymbol()
    {
        var drawing = new PictureDrawing
        {
            Kind = "schematic", GridSize = 100, Wires = [new PictureWire { Xy = [0, 0, 500, 0] }],
            Components = [new PictureComponent { Name = "X1", Type = "Cell", Cell = "../Amp", X = 600, HiddenParameters = 2 }],
            Cells = [new PictureCell { Name = "../Amp", Pins = [new PicturePin { Name = "IN", X = -100 }], Symbol = [new RectPrimitive { W = 100, H = 100 }] }],
        };
        var made = PictureSchematicImport.Import(drawing, _root, "Top", _root);
        Assert.Equal([".._Amp", "Top"], made.CreatedCellDirs.Select(Path.GetFileName).Order());
        Assert.Equal(2, made.Warnings.Count);
        var model = SchematicPersistence.LoadFromFile(made.ViewPath!).model;
        Assert.Contains(NetExtractor.Extract(model).PinNets, p => p.Instance == "X1");

        var pasted = new SchematicEditModel { SchematicDirectory = Path.GetDirectoryName(made.ViewPath) };
        new CircuitRF.Ui.ViewModels.SchematicViewModel(pasted).PastePictureDrawing(drawing);
        Assert.Equal((1, 1), (pasted.Components.Count, pasted.Wires.Count));
    }

    [Fact]
    public void HiddenParameters_AreCountedAndNotNamed_UnlessAskedFor()
    {
        var model = new SchematicEditModel();
        var r = new EditableComponent { Symbol = SymbolKind.Resistor, InstanceName = "R1" };
        r.Parameters.Add(new EditableParameter { Name = "R", Expression = "75", Unit = "Ohm" });
        r.Parameters.Add(new EditableParameter { Name = "Secret", Expression = "42", ShowOnSchematic = false });
        r.Parameters.Add(new EditableParameter { Name = "Library", Expression = "/Users/someone/kit/parts.lib", ShowOnSchematic = false });
        model.Components.Add(r);
        model.TechRef = "../tech/SecretProcess.ctech";

        string plain = Block(model).GetRawText();
        Assert.Contains("\"75\"", plain, StringComparison.Ordinal);
        Assert.Contains("\"hiddenParameters\":2", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("Secret", plain, StringComparison.Ordinal);

        string full = Block(model, includeHidden: true).GetRawText();
        Assert.Contains("\"Secret\",\"value\":\"42\"", full, StringComparison.Ordinal);
        Assert.Contains("\"parts.lib\"", full, StringComparison.Ordinal);
        Assert.DoesNotContain("someone", full, StringComparison.Ordinal);
        Assert.DoesNotContain("SecretProcess", full, StringComparison.Ordinal);
    }
}
