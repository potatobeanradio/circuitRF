// VPD-3 — Export Picture… and the copied pictures' data (docs/briefs/brief-vector-picture-data.md).

using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using CircuitRF.Design.Layout;
using CircuitRF.Design.PictureData;
using CircuitRF.Ui.Clipboard;
using CircuitRF.Ui.Messages;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.Theming;

namespace CircuitRF.Ui.Tests.Render;

public sealed class PictureExportTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("crf-vpd3-").FullName;
    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* best effort */ } }

    private sealed class Sink : IMessageSink
    {
        public readonly List<MessageLevel> Levels = [];
        public void Post(MessageLevel level, string text, string? filePath = null) => Levels.Add(level);
        public void Clear() => Levels.Clear();
    }

    private static readonly PictureMetadata On = new(false, false, PictureMetadata.CopyLimitBytes);

    private static JsonElement? DataOf(string svg)
        => XDocument.Parse(svg).Descendants(XName.Get("data", PictureDataCarrier.SvgNamespace)).SingleOrDefault() is { } e
            ? JsonDocument.Parse(e.Value).RootElement : null;

    private static LayoutFragment.Payload TwoShapes() => new()
    {
        DbuPerMicron = 1000,
        Shapes = { new RectShape { Layer = new(1, 0), X1 = 0, Y1 = 0, X2 = 5000, Y2 = 5000 },
                   new RectShape { Layer = new(2, 0), X1 = 90_000, Y1 = 0, X2 = 95_000, Y2 = 5000 } },
    };

    private static LayoutClipboard.ExportContext Context(LayoutFragment.Payload p, PictureMetadata? m)
        => LayoutClipboard.MakeExportContext(p, null, LayoutRenderTheme.Light, true, metadata: m);

    [Fact]
    public void TheSetting_IsOnByDefault_WithoutHiddenParametersOrStackup()
    {
        Assert.Equal(On, PictureMetadata.From(new AppPreferences(), PictureMetadata.CopyLimitBytes));
        Assert.Null(PictureMetadata.From(new AppPreferences { PictureMetadata = false, PictureStackup = true }, 1));
    }

    [Fact]
    public void ACopiedLayout_CarriesItsSelection_AndOnlyTheHeadOverTheLimit()
    {
        var data = DataOf(LayoutClipboard.TryRenderToSvg(Context(TwoShapes(), On))!.Value.Svg)!.Value;
        Assert.Equal(2, data.GetProperty("shapes").GetArrayLength());
        Assert.Contains("circuitrf.json", Encoding.Latin1.GetString(LayoutClipboard.TryRenderToPdf(Context(TwoShapes(), On))!), StringComparison.Ordinal);

        // What Windows makes its metafile from.
        string plain = LayoutClipboard.TryRenderToSvg(Context(TwoShapes(), null))!.Value.Svg;
        Assert.Equal(plain, PictureDataCarrier.RemoveFromSvg(PictureDataCarrier.AddToSvg(plain, data.GetRawText())));

        var over = DataOf(LayoutClipboard.TryRenderToSvg(Context(TwoShapes(), On with { LimitBytes = 100 }))!.Value.Svg)!.Value;
        Assert.Equal("size", over.GetProperty("omitted").GetString());
        Assert.False(over.TryGetProperty("shapes", out _));

        Assert.Null(DataOf(LayoutClipboard.TryRenderToSvg(Context(TwoShapes(), null))!.Value.Svg));
    }

    [Fact]
    public void ACopiedSchematic_CarriesItsSelection()
    {
        var r = new EditableComponent { Symbol = SymbolKind.Resistor, InstanceName = "R1" };
        string svg = SchematicClipboard.TryRenderToSvg([r], [], [], SchematicRenderTheme.Light, true, true, metadata: On)!.Value.Svg;
        Assert.Equal("R1", DataOf(svg)!.Value.GetProperty("components")[0].GetProperty("name").GetString());
    }

    /// <summary>The page is what the editor shows, the setting decides the data, and only a file over the limit warns.</summary>
    [Fact]
    public void AnExportedLayout_HoldsWhatIsInView_AndWarnsOnceOverTheLimit()
    {
        var view = new LayoutView { DbuPerMicron = 1000 };
        view.Shapes.AddRange(TwoShapes().Shapes);
        var picture = PictureExport.OfLayout("Board", view, new LayoutViewport(-1000, -1000, 0.01, 200, 100), Context(new(), null));
        string svg = Path.Combine(_root, "a.svg"), pdf = Path.Combine(_root, "a.pdf"), png = Path.Combine(_root, "a.png");

        var sink = new Sink();
        picture.Write(svg, On, sink);
        picture.Write(pdf, On, sink);
        picture.Write(png, On, sink);
        Assert.Equal([MessageLevel.Success, MessageLevel.Success, MessageLevel.Success], sink.Levels);
        Assert.Equal(1, DataOf(File.ReadAllText(svg))!.Value.GetProperty("shapes").GetArrayLength());   // the other is off the page
        Assert.Contains("circuitrf.json", Encoding.Latin1.GetString(File.ReadAllBytes(pdf)), StringComparison.Ordinal);
        Assert.Equal(0x89, File.ReadAllBytes(png)[0]);

        picture.Write(svg, null, sink = new Sink());
        Assert.Null(DataOf(File.ReadAllText(svg)));
        Assert.Equal([MessageLevel.Success], sink.Levels);

        picture.Write(svg, On with { LimitBytes = 100 }, sink = new Sink());
        Assert.Equal([MessageLevel.Success, MessageLevel.Warning], sink.Levels);
    }

    [Fact]
    public void AnExportedSchematic_CarriesHiddenParametersOnlyWhenTheSettingSaysSo()
    {
        var model = new SchematicEditModel();
        var r = new EditableComponent { Symbol = SymbolKind.Resistor, InstanceName = "R1" };
        r.Parameters.Add(new EditableParameter { Name = "Tc", Expression = "42", ShowOnSchematic = false });
        model.Components.Add(r);
        var picture = PictureExport.OfSchematic("S", model, -500, -500, 0.5, 500, 500, SchematicRenderTheme.Light, true);

        string Svg(PictureMetadata m) => Encoding.UTF8.GetString(picture.Encode(".svg", m, out _));
        Assert.DoesNotContain("Tc", Svg(On), StringComparison.Ordinal);
        Assert.Contains("\"Tc\"", DataOf(Svg(On with { HiddenParameters = true }))!.Value.GetRawText(), StringComparison.Ordinal);
    }
}
