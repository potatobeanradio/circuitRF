// VPD-1 — the data block an SVG or PDF of a layout carries (docs/briefs/brief-vector-picture-data.md).

using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CircuitRF.Cli;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.PictureData;
using CircuitRF.WBond;

namespace CircuitRF.Ui.Tests.Render;

[Collection(LayoutTextOutlineTypefaceCollection.Name)]
public sealed class LayoutPictureDataTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crf-vpd-" + Guid.NewGuid().ToString("N")[..12]);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* best effort */ } }

    private static readonly LayerKey Metal = new(17, 3), Hidden = new(63, 0);

    private static readonly Technology Tech = new()
    {
        Name = "SecretProcess",
        Layers = [new LayerDef { Key = Metal, Name = "SecretMetal" }, new LayerDef { Key = Hidden, Name = "SecretMask", Visible = false }],
        Stackup = new Stackup { Layers = [new StackupLayer { Kind = StackupKind.Conductor, Name = "SecretEntry", ThicknessDbu = 4321, DrawingLayers = [Metal] }] },
    };

    /// <summary>Board places a rotated, mirrored 2 x 3 array of Outer, which places Inner at 30 degrees.</summary>
    private (string Clay, LayoutView View) Board()
    {
        string Save(string cell, LayoutView view)
        {
            string dir = CellFolder.CreateCellFolder(_root, cell);
            string clay = Path.Combine(CellFolder.SubFolderPath(dir, ViewType.Layout), cell + ".clay");
            Directory.CreateDirectory(Path.GetDirectoryName(clay)!);
            LayoutPersistence.SaveToFile(clay, view);
            return clay;
        }

        var inner = new LayoutView { DbuPerMicron = 1000 };
        inner.Shapes.Add(new PathShape { Layer = Metal, Xy = [0, 0, 123_457, 0, 123_457, 7], Width = 1001, End = PathEndStyle.Round,
            Edges = [new LayoutEdge { Kind = EdgeKind.Arc, Bulge = 0.25 }, new LayoutEdge()] });
        inner.Shapes.Add(new RectShape { Layer = Hidden, X1 = 5, Y1 = 5, X2 = 9, Y2 = 9 });
        Save("Inner", inner);

        var outer = new LayoutView { DbuPerMicron = 1000 };
        outer.Shapes.Add(new PolygonShape { Layer = Metal, Xy = [0, 0, 50_001, 0, 50_001, 50_003, 0, 50_003], Holes = [[10, 10, 20, 10, 20, 21]] });
        outer.Instances.Add(new LayoutInstance { CellRef = "../../Inner", X = 11, Y = -13, RotationDegrees = 30 });
        Save("Outer", outer);

        var board = new LayoutView { DbuPerMicron = 1000 };
        // Past 10 mm, where an SVG path's six digits no longer hold a nanometre.
        board.Shapes.Add(new RectShape { Layer = Metal, X1 = 0, Y1 = 0, X2 = 27_442_123, Y2 = 12_209_997, Net = "SecretNet" });
        board.Shapes.Add(new RectShape { Layer = Metal, X1 = 90_000_000, Y1 = 0, X2 = 90_000_100, Y2 = 100 });
        board.Shapes.Add(new LabelShape { Layer = Metal, X = 5, Y = 6, Text = "a<b & \"µ\"", Height = 400_000 });
        board.Instances.Add(new LayoutInstance { CellRef = "../../Outer", X = 1_000_001, Y = 2_000_003, RotationDegrees = 90, MirrorX = true,
            Rows = 2, Cols = 3, PitchX = 300_000, PitchY = 400_000 });
        return (Save("Board", board), board);
    }

    private PictureDataBlock Block(bool stackup = false, int limit = PictureDataBlock.FileLimitBytes)
    {
        var (clay, view) = Board();
        // A window over the board's lower left part: the big rectangle and the array reach in, the far square does not.
        return LayoutPictureData.Build(view, Tech, CellHierarchy.BaseDirOfDocument(clay), new LayoutViewport(0, 0, 1e-4, 300, 300),
                                       includeStackup: stackup, limitBytes: limit);
    }

    [Fact]
    public void WhatThePageShows_IsWrittenWholeAndExactly_WithItsCells()
    {
        var root = JsonDocument.Parse(Block().Json).RootElement;

        var shapes = root.GetProperty("shapes").EnumerateArray().ToList();
        Assert.Equal(["rect", "label"], shapes.Select(s => s.GetProperty("type").GetString()));
        Assert.Equal((17, 3, 27_442_123L, 12_209_997L), (shapes[0].GetProperty("layer").GetInt32(), shapes[0].GetProperty("datatype").GetInt32(),
                                                         shapes[0].GetProperty("x2").GetInt64(), shapes[0].GetProperty("y2").GetInt64()));
        Assert.Equal("a<b & \"µ\"", shapes[1].GetProperty("text").GetString());

        var array = Assert.Single(root.GetProperty("instances").EnumerateArray()).Deserialize<PictureInstance>(CamelCase)!;
        Assert.Equal(("Outer", 1_000_001L, 2_000_003L, 90.0, true, 2, 3, 300_000L, 400_000L),
                     (array.Cell, array.X, array.Y, array.Rotation, array.MirrorX, array.Rows, array.Cols, array.PitchX, array.PitchY));

        var cells = root.GetProperty("cells").EnumerateArray().ToDictionary(c => c.GetProperty("name").GetString()!);
        Assert.Equal(["Inner", "Outer"], cells.Keys.Order());
        var poly = Assert.Single(cells["Outer"].GetProperty("shapes").EnumerateArray()).Deserialize<PictureShape>(CamelCase)!;
        Assert.Equal([0, 0, 50_001, 0, 50_001, 50_003, 0, 50_003], poly.Xy!);
        Assert.Equal([10, 10, 20, 10, 20, 21], Assert.Single(poly.Holes!));
        Assert.Equal(30.0, Assert.Single(cells["Outer"].GetProperty("instances").EnumerateArray()).GetProperty("rotation").GetDouble());
        // The hidden layer's rectangle is not among them.
        var path = Assert.Single(cells["Inner"].GetProperty("shapes").EnumerateArray()).Deserialize<PictureShape>(CamelCase)!;
        Assert.Equal([0, 0, 123_457, 0, 123_457, 7], path.Xy!);
        Assert.Equal((1001L, "round", 0.25), (path.Width!.Value, path.End!, path.Edges![0].Bulge!.Value));
    }

    [Fact]
    public void NoNameOrPathOrStackupIsWritten_UnlessTheStackupIsAskedFor()
    {
        string plain = Block().Json;
        Assert.DoesNotContain("Secret", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("stackup", plain, StringComparison.Ordinal);
        Assert.DoesNotContain(Path.GetFileName(_root), plain, StringComparison.Ordinal);
        Assert.DoesNotContain("..", plain, StringComparison.Ordinal);

        Assert.Equal(4321, Assert.Single(JsonDocument.Parse(Block(stackup: true).Json).RootElement.GetProperty("stackup").EnumerateArray())
                                 .GetProperty("thickness").GetInt64());
    }

    /// <summary>Two different generated cells of one generator: named after it, told apart, and no parameter key.</summary>
    [Fact]
    public void AGeneratedCell_IsNamedAfterItsGenerator()
    {
        var view = new LayoutView { DbuPerMicron = 1000 };
        foreach (string key in new[] { "2fbfa302d4f9", "05bc9cf5031d" })
        {
            string dir = CellFolder.CreateCellFolder(Path.Combine(_root, ".generated-cells"), "MLIN_" + key);
            string clay = Path.Combine(CellFolder.SubFolderPath(dir, ViewType.Layout), "MLIN_" + key + ".clay");
            Directory.CreateDirectory(Path.GetDirectoryName(clay)!);
            LayoutPersistence.SaveToFile(clay, new LayoutView { DbuPerMicron = 1000 });
            view.Instances.Add(new LayoutInstance { CellRef = "../../.generated-cells/MLIN_" + key });
        }
        string json = LayoutPictureData.Build(view, Tech, Path.Combine(_root, "Board", "layout"), new LayoutViewport(0, 0, 1e-4, 300, 300)).Json;
        Assert.Equal(["MLIN", "MLIN_2"], JsonDocument.Parse(json).RootElement.GetProperty("cells").EnumerateArray().Select(c => c.GetProperty("name").GetString()));
    }

    /// <summary>A wire's heights are nowhere in the picture, so every point goes in with all three coordinates.</summary>
    [Fact]
    public void ABondWireOnThePage_IsWrittenInThreeDimensions_AndOneOffItIsNot()
    {
        static Wire Bond(long x, params (long, long)[] yz)
        {
            var wire = new Wire { DiameterNm = 25_400, Material = "Gold", EndBond = BondStyle.Ball };
            wire.Points.AddRange(yz.Select(p => new Point3(x, p.Item1, p.Item2)));
            return wire;
        }
        var design = new WBondDesign();
        design.Arrays.Add(new WireArray { Name = "RF_IN", PlaneZNm = 743_000,
                                          Wires = { Bond(1_000_001, (0, 743_000), (250_003, 1_100_007), (500_000, 50_000)), Bond(900_000_000, (0, 0), (9, 9)) } });

        // The page is of a cell that the layout with the wires in it places 1 mm to the right.
        string json = LayoutPictureData.Build(new LayoutView { DbuPerMicron = 1000 }, Tech, _root, new LayoutViewport(0, 0, 1e-4, 300, 300),
                                              wires: new(design, (x, y) => (x - 1_000_000, y))).Json;
        var array = Assert.Single(JsonDocument.Parse(json).RootElement.GetProperty("bondWires").Deserialize<List<PictureWireArray>>(CamelCase)!);
        var written = Assert.Single(array.Wires);
        Assert.Equal(("RF_IN", 743_000L, 25_400L, "Gold", "ball"), (array.Name, array.PlaneZNm!.Value, written.DiameterNm, written.Material, written.EndBond));
        Assert.Equal([1, 0, 743_000, 1, 250_003, 1_100_007, 1, 500_000, 50_000], written.XyzNm);
    }

    /// <summary>
    /// Exported, read back and imported beside the cells it was made from: its own data is then what it was exported with, under
    /// new names, and the cells already there are as they were.
    /// </summary>
    [Fact]
    public void ALayoutWithBondWires_ExportedAndImported_IsTheSameDrawing()
    {
        var (clay, view) = Board();
        var wires = new WBondDesign();
        wires.Arrays.Add(new WireArray { Name = "RF_IN", PlaneZNm = 743_000, Wires = { new Wire { DiameterNm = 25_400, Material = "Gold", CrossSection = WireCrossSection.Round,
            StartBond = BondStyle.Ball, FootLengthNm = 60_000, Points = { new(1, 2, 743_000), new(250_003, 9, 1_100_007), new(500_000, 5, 50_000) } } } });
        view.Rulers.Add(new RulerAnnotation { X1 = 1, Y1 = 2, X2 = 30_001, Y2 = 4, Caption = "gap" });
        var vp = new LayoutViewport(0, 0, 1e-4, 300, 300);
        WBondIo.WriteFile(Path.Combine(_root, "Inner", "layout", "Inner.wBond"), wires);   // a placed cell's own come too
        string exported = LayoutPictureData.Build(view, Tech, CellHierarchy.BaseDirOfDocument(clay), vp, wires: new(wires)).Json;
        string inner = Path.Combine(_root, "Inner", "layout", "Inner.clay"), before = File.ReadAllText(inner);

        var read = PictureDataReader.Read(Encoding.UTF8.GetBytes(PictureDataCarrier.AddToSvg("<svg xmlns=\"http://www.w3.org/2000/svg\"></svg>", exported)), "a");
        var made = PictureLayoutImport.Import(Assert.Single(read.Pictures).Drawing, _root, "Board", Tech);

        Assert.Equal(["Board_2", "Inner_2", "Outer_2"], made.CreatedCellDirs.Select(Path.GetFileName).Order());
        Assert.Empty(made.Warnings);
        Assert.Equal(before, File.ReadAllText(inner));
        string again = LayoutPictureData.Build(LayoutPersistence.LoadFromFile(made.ViewPath!), Tech, CellHierarchy.BaseDirOfDocument(made.ViewPath!), vp,
                                               wires: new(WBondIo.ReadFile(WBondCell.FindFor(made.ViewPath)!))).Json;
        Assert.Equal(exported, again.Replace("Inner_2", "Inner", StringComparison.Ordinal).Replace("Outer_2", "Outer", StringComparison.Ordinal));
    }

    /// <summary>Pasted, the drawing's cells are made first and its own contents are what a copy would have held; no cell is left for the drawing itself.</summary>
    [Fact]
    public void Pasted_TheCellsAreMadeAndTheContentsAreAFragment()
    {
        var drawing = PictureDataReader.Parse(Block().Json).Drawing!;
        var (fragment, made) = PictureLayoutImport.ToFragment(drawing, _root, Tech);
        Assert.Equal(["Inner_2", "Outer_2"], made.CreatedCellDirs.Select(Path.GetFileName).Order());
        Assert.False(Path.Exists(Path.Combine(_root, "Pasted")));
        Assert.Equal((drawing.Shapes.Count, drawing.Instances.Count), (fragment!.Shapes.Count, fragment.Instances.Count));
        Assert.All(fragment.InstanceCellDirs, dir => Assert.True(Directory.Exists(dir)));
    }

    /// <summary>What a file made by hand could do: a cell inside itself, an array past counting, a point off the end of a list.</summary>
    [Theory]
    [InlineData("\"cells\":[{\"name\":\"A\",\"shapes\":[],\"instances\":[{\"cell\":\"B\"}]},{\"name\":\"B\",\"shapes\":[],\"instances\":[{\"cell\":\"A\"}]}]", "contains itself")]
    [InlineData("\"instances\":[{\"cell\":\"A\",\"rows\":99999,\"cols\":99999}]", "a placement")]
    [InlineData("\"shapes\":[{\"type\":\"poly\",\"xy\":[0,0,1,1,2]}]", "a poly")]
    [InlineData("\"bondWires\":[{\"name\":\"W\",\"wires\":[{\"xyzNm\":[0,0,0,1],\"diameterNm\":5,\"material\":\"Gold\"}]}]", "a bond wire")]
    [InlineData("\"shapes\":null", "damaged")]
    public void ADrawingThatMakesNoSense_IsRefusedWhole(string body, string why)
    {
        var (drawing, refusal) = PictureDataReader.Parse($"{{\"format\":\"circuitrf/picture-data\",\"version\":1,\"kind\":\"layout\",\"dbuPerMicron\":1000,{body}}}");
        Assert.Null(drawing);
        Assert.Contains(why, refusal, StringComparison.Ordinal);
    }

    /// <summary>A PDF another program saved again: its objects renumbered and packed into a compressed stream, and the name in hex.</summary>
    [Fact]
    public void ThePdfsData_IsFoundAfterThePdfWasRewritten()
    {
        string json = Block().Json;
        static byte[] Deflate(string s)
        {
            var to = new MemoryStream();
            using (var z = new System.IO.Compression.ZLibStream(to, System.IO.Compression.CompressionLevel.Fastest)) z.Write(Encoding.Latin1.GetBytes(s));
            return to.ToArray();
        }
        var pdf = new MemoryStream();
        void Stream(int number, string dictionary, byte[] data)
        {
            pdf.Write(Encoding.Latin1.GetBytes($"{number} 0 obj\n<<{dictionary}/Filter/FlateDecode/Length {data.Length}>>\nstream\r\n"));
            pdf.Write(data);
            pdf.Write("\r\nendstream\nendobj\n"u8);
        }
        string name = "FEFF" + string.Concat(PictureDataCarrier.PdfFileName.Select(c => $"{(int)c:X4}"));
        string catalog = "<</Type/Catalog>>", spec = $"<</Type/Filespec/UF<{name}>/EF 14 0 R>>", files = "<</F 21 0 R>>";
        string index = $"12 0 13 {catalog.Length + 1} 14 {catalog.Length + spec.Length + 2} ";
        pdf.Write("%PDF-1.7\n"u8);
        Stream(20, $"/Type/ObjStm/N 3/First {index.Length}", Deflate(index + string.Join(' ', catalog, spec, files)));
        Stream(21, "/Type/EmbeddedFile", Deflate(json));
        var drawing = Assert.Single(PictureDataReader.Read(pdf.ToArray(), "a").Pictures).Drawing;
        Assert.Equal(["Inner", "Outer"], drawing.Cells.Select(c => c.Name).Order());
    }

    [Fact]
    public void OverTheLimit_NothingButTheHeadIsWritten_AndItSaysSo()
    {
        var block = Block(limit: 1500);
        var root = JsonDocument.Parse(block.Json).RootElement;
        Assert.True(block.Omitted);
        Assert.Equal("size", root.GetProperty("omitted").GetString());
        Assert.False(root.TryGetProperty("shapes", out _) || root.TryGetProperty("cells", out _));
    }

    /// <summary>The verb's SVG and PDF carry one block between them, and without it each is the file --no-metadata writes.</summary>
    [Fact]
    public void TheSvgAndThePdf_CarryTheBlock_AndThePictureIsUntouched()
    {
        string clay = Board().Clay;
        byte[] Render(string name, params string[] more)
        {
            JsonRun.Reset();
            string path = Path.Combine(_root, name);
            Assert.Equal(0, CliEntry.Run(["render", clay, "-o", path, .. more]));
            return File.ReadAllBytes(path);
        }

        string svg = Encoding.UTF8.GetString(Render("a.svg")), plain = Encoding.UTF8.GetString(Render("b.svg", "--no-metadata"));
        string fromSvg = XDocument.Parse(svg).Descendants(XName.Get("data", PictureDataCarrier.SvgNamespace)).Single().Value;
        Assert.Contains("\"Outer\"", fromSvg, StringComparison.Ordinal);
        // Skia numbers its clip paths per process (cl_3, cl_4, …), so the two renders differ there and only there.
        static string Ids(string s) => Regex.Replace(s, "cl_[0-9a-f]+", "cl");
        Assert.Equal(Ids(plain), Ids(svg.Remove(svg.IndexOf("<metadata>", StringComparison.Ordinal),
                                                svg.IndexOf("</metadata>", StringComparison.Ordinal) + 11 - svg.IndexOf("<metadata>", StringComparison.Ordinal))));

        byte[] pdf = Render("a.pdf"), bare = Render("b.pdf", "--no-metadata");
        Assert.True(pdf.AsSpan().StartsWith(bare), "the PDF's own bytes changed");
        Assert.Equal(fromSvg, AttachedFile(Encoding.Latin1.GetString(pdf)));
    }

    /// <summary>Follows the file's own cross-reference section to the attachment, as a reader does.</summary>
    private static string AttachedFile(string pdf)
    {
        static int Last(string text, string pattern) => int.Parse(Regex.Matches(text, pattern).Last().Groups[1].Value);
        string xref = pdf[Last(pdf, @"startxref\s+(\d+)")..];
        var offsets = Regex.Matches(xref, @"(?:^|\n)(\d+) 1\n(\d{10}) 00000 [nf]").ToDictionary(m => int.Parse(m.Groups[1].Value), m => int.Parse(m.Groups[2].Value));
        string Object(int n)
        {
            string at = pdf[offsets[n]..];
            Assert.StartsWith($"{n} 0 obj", at, StringComparison.Ordinal);
            return at[..at.IndexOf("\nendobj", StringComparison.Ordinal)];
        }

        string catalog = Object(Last(xref, @"/Root (\d+)"));
        Assert.Contains("/Pages", catalog, StringComparison.Ordinal);
        string spec = Object(Last(catalog, @"\(circuitrf\.json\) (\d+) 0 R"));
        string file = Object(Last(spec, @"/EF <</F (\d+)"));
        string data = file[(file.IndexOf("stream\n", StringComparison.Ordinal) + 7)..file.LastIndexOf("\nendstream", StringComparison.Ordinal)];
        Assert.Equal(Last(file, @"/Length (\d+)"), data.Length);
        return data;
    }

    private static readonly JsonSerializerOptions CamelCase = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
}
