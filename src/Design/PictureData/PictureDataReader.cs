// VPD-4 — finding the data block in a picture and checking it (docs/briefs/brief-vector-picture-data.md).
//
// THE FILE IS UNTRUSTED. It came from somewhere else, and may have been rewritten on the way or made by hand. Every size is
// limited before it is read and again after it is decompressed; the block is parsed into PictureDrawing and nothing in it is
// ever used as a path; and a drawing whose numbers or cells make no sense is refused whole, here, so the importers after this
// can take it as it is.

using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Symbol;

namespace CircuitRF.Design.PictureData;

/// <summary>A picture that has a data block. <paramref name="Name"/> tells it from the others in the same file.</summary>
public sealed record PictureWithData(string Name, PictureDrawing Drawing)
{
    /// <summary>What is in it, for a choice between pictures: <c>schematic, 12 parts</c>.</summary>
    public string Summary => Drawing.IsLayout
        ? $"layout, {Drawing.Shapes.Count} shapes, {Drawing.Instances.Count} cells"
        : Drawing.IsThreeD ? $"3D view, {Drawing.Objects.Count} objects"
        : $"schematic, {Drawing.Components.Count} parts";
}

/// <param name="Pictures">Every picture with a drawing to rebuild; more than one only for a document that holds several.</param>
/// <param name="Refusal">Why there are none; null when there are.</param>
public sealed record PictureDataRead(IReadOnlyList<PictureWithData> Pictures, string? Refusal)
{
    internal static PictureDataRead No(string why) => new([], why);
}

public static partial class PictureDataReader
{
    /// <summary>The largest file read, and the largest a compressed one may become.</summary>
    private const long FileBytes = 200_000_000;
    private const int MaxEntries = 20_000;
    /// <summary>No drawing reaches this in database units, and sums and products of a few of it stay exact.</summary>
    private const long MaxCoordinate = 1_000_000_000_000;

    private enum Carrier { None, Svg, Pdf, Emf, Zip }

    /// <summary>True for a file that could hold a block, by its content: an SVG, a PDF, an EMF, or a document saved as a ZIP archive.</summary>
    public static bool CouldHold(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            var head = new byte[4096];
            return CarrierOf(head.AsSpan(0, file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false))) != Carrier.None;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static Carrier CarrierOf(ReadOnlySpan<byte> bytes)
    {
        var head = bytes[..Math.Min(bytes.Length, 4096)];
        if (head.StartsWith("PK\x03\x04"u8)) return Carrier.Zip;
        if (PictureDataCarrier.IsEmf(head)) return Carrier.Emf;
        if (head.IndexOf("%PDF-"u8) is >= 0 and < 1024) return Carrier.Pdf;
        return head.IndexOf("<svg"u8) >= 0 ? Carrier.Svg : Carrier.None;
    }

    public static PictureDataRead ReadFile(string path)
    {
        try
        {
            if (new FileInfo(path).Length > FileBytes) return PictureDataRead.No($"The file is over {FileBytes / 1_000_000} MB.");
            return Read(File.ReadAllBytes(path), Path.GetFileNameWithoutExtension(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return PictureDataRead.No(ex.Message); }
    }

    /// <param name="name">What to call the picture; a document's pictures have names of their own.</param>
    public static PictureDataRead Read(byte[] bytes, string name)
    {
        var carrier = CarrierOf(bytes);
        var blocks = new List<(string Name, string Json)>();
        try
        {
            if (carrier == Carrier.None) return PictureDataRead.No("This is not an SVG, a PDF, an EMF, or a document saved as a ZIP archive.");
            blocks.AddRange(carrier == Carrier.Zip ? FromZip(bytes) : FromPicture(carrier, bytes).Select(j => (name, j)));
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or IOException)
        {
            return PictureDataRead.No($"The file could not be read: {ex.Message}");
        }

        if (blocks.Count == 0)
            return PictureDataRead.No(carrier == Carrier.Zip
                ? "The document holds no picture with drawing data."
                : "The picture has no drawing data. Design ▸ Create ▸ Layout from Image… traces one that has none.");

        // One name each, so that a choice between them means one of them.
        var pictures = new List<PictureWithData>();
        string? refusal = null;
        var names = new PictureCellNames();
        // A document often keeps one picture in two forms, with one block between them.
        foreach (var (at, json) in blocks.DistinctBy(b => b.Json))
        {
            var (drawing, why) = Parse(json);
            if (drawing is null) refusal ??= why;
            else pictures.Add(new(names.Unique(at), drawing));
        }
        return pictures.Count > 0 ? new(pictures, null) : PictureDataRead.No(refusal!);
    }

    private static List<string> FromPicture(Carrier carrier, byte[] bytes) => carrier switch
    {
        Carrier.Svg => FromSvg(bytes),
        Carrier.Pdf => FromPdf(bytes),
        _           => PictureDataCarrier.FromEmf(bytes),
    };

    // ── the block ─────────────────────────────────────────────────────────────

    /// <summary>The drawing in a block, or why it cannot be used.</summary>
    internal static (PictureDrawing? Drawing, string? Refusal) Parse(string json)
    {
        const string damaged = "The picture's drawing data is damaged";
        if (json.Length > 2 * PictureDataBlock.FileLimitBytes) return (null, "The picture's drawing data is too large.");
        PictureDrawing? d;
        try { d = JsonSerializer.Deserialize<PictureDrawing>(json, PictureDataBlock.JsonOpts); }
        catch (Exception ex) when (ex is JsonException or NotSupportedException) { return (null, damaged + "."); }

        if (d?.Format != PictureDataBlock.Format) return (null, damaged + ".");
        if (d.Version > PictureDataBlock.Version) return (null, "The picture's drawing data was written by a newer circuitRF.");
        if (d.Omitted is not null) return (null, "The picture says its drawing data was too large and was left out.");
        if (d.Kind is not ("layout" or "schematic" or "3d")) return (null, $"The picture is of a {d.Kind}, which cannot be rebuilt.");
        if (new object?[] { d.Cells, d.Shapes, d.Instances, d.Rulers, d.BondWires, d.Components, d.Wires, d.NetLabels, d.Junctions, d.Graphics, d.Views, d.Objects, d.Materials }
            .Any(list => list is null)) return (null, damaged + ".");
        if (d.IsThreeD && d is { ObjectsLeftOut: true, Objects: [] })
            return (null, "The picture shows a 3D view and has no 3D objects. Settings ▸ Copy / Image Export ▸ Stackup adds them when it is made.");
        string? wrong = d.IsLayout ? CheckLayout(d) : d.IsThreeD ? CheckThreeD(d) : CheckSchematic(d);
        return wrong is null ? (d, null) : (null, $"{damaged}: {wrong}.");
    }

    private static bool Fits(long? v) => v is null or (>= -MaxCoordinate and <= MaxCoordinate);
    private static bool Fits(long[]? xy) => xy is null || xy.All(v => Fits((long?)v));
    private static bool Finite(double v) => Math.Abs(v) <= MaxCoordinate;   // false for NaN

    private static string? CheckLayout(PictureDrawing d)
    {
        if (d.DbuPerMicron is < 1 or > 1_000_000) return "its unit";
        var cells = new Dictionary<string, PictureCell>(StringComparer.Ordinal);
        foreach (var c in d.Cells)
        {
            if (c?.Name is null || !cells.TryAdd(c.Name, c)) return "two cells with one name";
            if (c.DbuPerMicron is < 1 or > 1_000_000) return "a cell's unit";
            if (CheckContents(c.Shapes, c.Instances) is { } wrong) return wrong;
            if (!GoodWires(c.BondWires)) return "a bond wire";
        }
        if (CheckContents(d.Shapes, d.Instances) is { } top) return top;
        if (d.Rulers.Any(r => r is null || !Fits(r.X1) || !Fits(r.Y1) || !Fits(r.X2) || !Fits(r.Y2))) return "a ruler";
        if (!GoodWires(d.BondWires)) return "a bond wire";

        // Depth first, each cell once. On the way down and met again is a cell inside itself.
        var depth = new Dictionary<string, int>(StringComparer.Ordinal);
        string? Walk(string name, HashSet<string> above)
        {
            if (depth.ContainsKey(name) || !cells.TryGetValue(name, out var cell)) return null;
            if (!above.Add(name)) return $"the cell {name} contains itself";
            if (above.Count > CellHierarchy.MaxDepth) return $"cells are more than {CellHierarchy.MaxDepth} deep";
            int below = 0;
            foreach (string child in cell.Instances.Select(i => i.Cell).Distinct())
            {
                if (Walk(child, above) is { } wrong) return wrong;
                below = Math.Max(below, depth.GetValueOrDefault(child));
            }
            above.Remove(name);
            depth[name] = below + 1;
            return depth[name] > CellHierarchy.MaxDepth ? $"cells are more than {CellHierarchy.MaxDepth} deep" : null;
        }
        return cells.Keys.Select(n => Walk(n, new(StringComparer.Ordinal))).FirstOrDefault(w => w is not null);
    }

    private static bool GoodWires(List<PictureWireArray>? arrays)
        => arrays is not null && !arrays.Any(a => a?.Wires is null || a.Name is null || !Fits(a.PlaneZNm) || !Fits(a.FootLengthNm) || !Fits(a.StartLandingNm) || !Fits(a.EndLandingNm)
                                                  || a.Wires.Any(w => w?.XyzNm is null || w.Material is null || w.XyzNm.Length < 6 || w.XyzNm.Length % 3 != 0
                                                                      || !Fits(w.XyzNm) || w.DiameterNm is <= 0 or > MaxCoordinate || !Fits(w.FootLengthNm)));

    private static string? CheckContents(List<PictureShape> shapes, List<PictureInstance> instances)
    {
        if (shapes is null || instances is null) return "a cell";
        foreach (var s in shapes)
        {
            if (s is null) return "a shape";
            bool good = s.Type switch
            {
                "rect" or "rrect" => s is { X1: not null, Y1: not null, X2: not null, Y2: not null },
                "circle"          => s is { X: not null, Y: not null, Radius: >= 0 },
                "poly"            => s.Xy is { Length: >= 6 },
                "curve"           => s.Xy is { Length: >= 4 },   // two arcs close
                "path"            => s is { Xy.Length: >= 4, Width: >= 0 },
                "via"             => s is { X: not null, Y: not null, Pad: >= 0, Drill: >= 0 },
                "label"           => s is { X: not null, Y: not null, Text: not null, Height: >= 0 },
                _                 => false,
            };
            if (!good || s.Xy is { } xy && (xy.Length % 2 != 0 || !Fits(xy))
                || s.Holes is { } holes && holes.Any(h => h is null || h.Length < 6 || h.Length % 2 != 0 || !Fits(h))
                || !Fits(s.X1) || !Fits(s.Y1) || !Fits(s.X2) || !Fits(s.Y2) || !Fits(s.X) || !Fits(s.Y) || !Fits(s.Radius)
                || !Fits(s.Width) || !Fits(s.Pad) || !Fits(s.Drill) || !Fits(s.Height) || !Fits(s.StrokeWidth)
                || !Finite(s.Rotation ?? 0) || !Finite(s.PortDirection ?? 0)
                || s.Layer < 0 || s.Datatype < 0
                // A closed outline has an edge for every vertex; an open one may leave out the last.
                || s.Edges is { } e && (s.Xy is null || e.Count > s.Xy.Length / 2 || e.Count < s.Xy.Length / 2 - (s.Type == "path" ? 1 : 0)
                    || e.Any(x => x is null || !Finite(x.Bulge ?? 0) || !Fits(x.C1X) || !Fits(x.C1Y) || !Fits(x.C2X) || !Fits(x.C2Y))))
                return $"a {(s.Type is { Length: > 0 and < 12 } t ? t : "shape")}";
        }
        foreach (var i in instances)
            if (i?.Cell is null || !Fits(i.X) || !Fits(i.Y) || !Finite(i.Rotation) || !(i.Mag is > 0 and < 1e6) || !Fits(i.PitchX) || !Fits(i.PitchY)
                || i.Rows is < 1 or > 100_000 || i.Cols is < 1 or > 100_000 || (long)i.Rows * i.Cols > 1_000_000)
                return "a placement";
        return null;
    }

    private static string? CheckSchematic(PictureDrawing d)
    {
        static bool Pins(List<PicturePin>? pins) => pins is not null && pins.All(p => p?.Name is not null && Finite(p.X) && Finite(p.Y));

        if (!(d.GridSize is > 0 and < 1e6)) return "its grid";
        if (d.Components.Any(c => c?.Name is null || c.Type is null || !Finite(c.X) || !Finite(c.Y) || c.Rotation is not (0 or 90 or 180 or 270)
                                  || !Pins(c.Pins) || c.Parameters is null || c.Parameters.Any(p => p?.Name is null || p.Value is null)
                                  || c.LabelOffsets is { } o && (o.Length % 2 != 0 || o.Length > 1000 || !o.All(Finite))))
            return "a component";
        if (d.Wires.Any(w => w?.Xy is not { Length: >= 4 } xy || xy.Length % 2 != 0 || !xy.All(Finite))) return "a wire";
        if (d.NetLabels.Any(l => l?.Name is null || !Finite(l.X) || !Finite(l.Y) || !Finite(l.AtX ?? 0) || !Finite(l.AtY ?? 0)
                                 || l.Wire is { } i && (i < 0 || i >= d.Wires.Count))) return "a net label";
        if (d.Junctions.Any(j => j is not { Length: 2 } || !j.All(Finite))) return "a junction";
        if (d.Graphics.Any(g => g?.Shape is null || !Drawable(g.Shape))) return "a graphic";
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in d.Cells)
        {
            if (c?.Name is null || !names.Add(c.Name)) return "two cells with one name";
            if (!Pins(c.Pins) || c.Symbol is { } s && !s.All(p => p is not null && Drawable(p))) return "a cell's symbol";
        }
        return null;
    }

    /// <summary>The views are not checked: nothing is rebuilt from them.</summary>
    private static string? CheckThreeD(PictureDrawing d)
    {
        // A kilometre, in micrometres.
        const double far = 1e9;
        static bool Near(double v) => Math.Abs(v) <= far;   // false for NaN
        static bool Size(double? v) => v is > 0 and <= far;
        static bool Points(double[]? p, int each, int least) => p is not null && p.Length % each == 0 && p.Length / each >= least && p.All(Near);
        static bool Point(double[]? p) => p?.Length == 3 && p.All(Near);
        static bool Holes(List<double[]>? holes, int each) => holes is null || holes.All(h => Points(h, each, 3));
        static bool Indices(int[]? ring, double[] xyz) => ring is { Length: >= 3 } && ring.All(i => i >= 0 && i < xyz.Length / 3);
        static bool Text(string? s) => s is { Length: <= 1000 };

        if (d.DbuPerMicron is < 1 or > 1_000_000) return "its unit";
        foreach (var o in d.Objects)
        {
            if (o is null || !Text(o.Name) || !Text(o.Material)) return "an object";
            bool good = o.Type switch
            {
                "box"        => Point(o.Min) && Point(o.Max) && o.Min!.Zip(o.Max!).All(p => p.First < p.Second),
                "prism"      => Points(o.Xy, 2, 3) && Holes(o.Holes, 2) && o is { Z0: { } a, Z1: { } b } && Near(a) && Near(b) && a < b,
                "cylinder"   => Point(o.From) && Point(o.To) && Size(o.Radius) && !o.From!.SequenceEqual(o.To!),
                "sphere"     => Point(o.Center) && Size(o.Radius)
                                && (o.Z0 is null && o.Z1 is null || o is { Z0: { } a, Z1: { } b } && Near(a) && Near(b) && a < b),
                "ellipsoid"  => Point(o.Center) && Point(o.SemiAxes) && o.SemiAxes!.All(a => a > 0) && Point(o.U) && Point(o.V),
                "wire"       => Points(o.Xyz, 3, 2) && Size(o.Diameter) && o.Rings?.Count == o.Xyz!.Length / 3
                                && o.Rings.All(r => Points(r, 3, 3) && r.Length == o.Rings[0].Length),
                "polyhedron" => Points(o.Xyz, 3, 4) && o.Faces is { Count: >= 4 } && o.Faces.All(f => f is { Length: > 0 } && f.All(r => Indices(r, o.Xyz!))),
                "mesh"       => Points(o.Xyz, 3, 4) && o.Triangles is { Length: >= 12 } && o.Triangles.Length % 3 == 0 && Indices(o.Triangles, o.Xyz!),
                "sheet"      => Points(o.Xyz, 3, 3) && Holes(o.Holes, 3) && (o.Thickness is null || Size(o.Thickness)),
                _            => false,
            };
            if (!good) return $"a {(o.Type is { Length: > 0 and < 12 } t ? t : "3D object")}";
        }
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in d.Materials)
            if (m is null || !Text(m.Name) || !names.Add(m.Name)
                || new[] { m.Epsr, m.TanD, m.Mur, m.SigmaSm }.Concat(m.EpsrTensor ?? []).Any(v => !double.IsFinite(v) || v < 0)
                || m.EpsrTensor is { Length: not 3 }) return "a material";
        return null;
    }

    private static bool Drawable(SymbolPrimitive p)
    {
        try { return SymbolGeometry.BboxOf(p) is var b && Finite(b.MinX) && Finite(b.MinY) && Finite(b.MaxX) && Finite(b.MaxY); }
        catch (Exception) { return false; }   // a list or a string it should have is missing
    }

    // ── SVG ───────────────────────────────────────────────────────────────────

    /// <summary>By the element's own name and namespace, so a program that rewrote the file around it changes nothing.</summary>
    private static List<string> FromSvg(byte[] bytes)
    {
        var found = new List<string>();
        using var xml = XmlReader.Create(new MemoryStream(bytes), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersFromEntities = 1024, MaxCharactersInDocument = FileBytes,
        });
        while (!xml.EOF)
        {
            if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "data" && xml.NamespaceURI == PictureDataCarrier.SvgNamespace)
                found.Add(xml.ReadElementContentAsString());   // stands on what follows it
            else xml.Read();
        }
        return found;
    }

    // ── a document that is a ZIP archive ──────────────────────────────────────

    private static List<(string, string)> FromZip(byte[] bytes)
    {
        var found = new List<(string, string)>();
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        if (zip.Entries.Count > MaxEntries) throw new InvalidDataException("it holds too many files");
        long left = FileBytes;
        foreach (var entry in zip.Entries)
        {
            // By content, as a file on disk is: a document names its pictures as it likes.
            var head = new byte[4096];
            int n;
            using (var peek = entry.Open()) n = peek.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            var carrier = CarrierOf(head.AsSpan(0, n));
            if (carrier is Carrier.None or Carrier.Zip) continue;

            using var from = entry.Open();
            byte[] picture = ReadLimited(from, left);
            left -= picture.Length;
            string name = Path.GetFileNameWithoutExtension(entry.Name);
            try { found.AddRange(FromPicture(carrier, picture).Select(j => (name, j))); }
            catch (Exception ex) when (ex is XmlException or InvalidDataException) { /* one bad picture is not the document's */ }
        }
        return found;
    }

    /// <summary>What a compressed stream says its size is cannot be believed, so what comes out is counted.</summary>
    private static byte[] ReadLimited(Stream from, long limit)
    {
        var to = new MemoryStream();
        var buffer = new byte[81920];
        for (int n; (n = from.Read(buffer)) > 0; to.Write(buffer, 0, n))
            if (to.Length + n > limit) throw new InvalidDataException("it is too large when decompressed");
        return to.ToArray();
    }

    // ── PDF ───────────────────────────────────────────────────────────────────

    /// <summary>
    /// The attached files named <see cref="PictureDataCarrier.PdfFileName"/>. The objects are found by scanning rather than by
    /// the file's cross-reference table: a program that saved the PDF again has renumbered them, and may have packed them into
    /// compressed object streams. A later copy of an object replaces an earlier one, as an update to a PDF means it to.
    /// </summary>
    private static List<string> FromPdf(byte[] bytes)
    {
        string text = Encoding.Latin1.GetString(bytes);   // a byte is a char, so an index is an offset
        var objects = new Dictionary<int, string>();      // each object up to its stream
        var streams = new Dictionary<int, int>();         // where an object's stream starts
        foreach (Match m in ObjectStart().Matches(text))
        {
            if (!int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int number)) continue;
            int from = m.Index + m.Length, end = text.IndexOf("endobj", from, StringComparison.Ordinal);
            if (end < 0) end = text.Length;
            var stream = StreamStart().Match(text, from, end - from);
            objects[number] = text[from..(stream.Success ? stream.Index : end)];
            if (stream.Success) streams[number] = stream.Index + stream.Length; else streams.Remove(number);
        }

        long left = FileBytes;
        byte[]? Data(int number)
        {
            if (!streams.TryGetValue(number, out int at)) return null;
            string dictionary = objects[number];
            // A stated length may be wrong, or an object of its own; the word that ends the stream is always there.
            int end = LengthKey().Match(dictionary) is { Success: true } l
                      && int.TryParse(l.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int length)
                      && length <= text.Length - at && text.AsSpan(at + length).TrimStart("\r\n ").StartsWith("endstream")
                ? at + length : text.IndexOf("endstream", at, StringComparison.Ordinal);
            if (end < 0) return null;
            byte[] data = bytes[at..end];
            if (dictionary.Contains("/Filter", StringComparison.Ordinal))
            {
                if (!FlateOnly().IsMatch(dictionary) || dictionary.Contains("/Predictor", StringComparison.Ordinal)) return null;
                using var inflate = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
                try { data = ReadLimited(inflate, left); }
                catch (InvalidDataException) { return null; }
            }
            left -= data.Length;
            return data;
        }

        foreach (int number in streams.Keys.Where(n => objects[n].Contains("/ObjStm", StringComparison.Ordinal)).ToList())
        {
            if (Data(number) is not { } data || FirstKey().Match(objects[number]) is not { Success: true } f) continue;
            string packed = Encoding.Latin1.GetString(data);
            if (!int.TryParse(f.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int first) || first > packed.Length) continue;
            int[] index = [.. packed[..first].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                              .Select(t => int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out int v) ? v : -1)];
            for (int i = 0; i + 1 < index.Length; i += 2)
            {
                long from = first + (long)index[i + 1], to = i + 3 < index.Length ? first + (long)index[i + 3] : packed.Length;
                if (index[i] >= 0 && index[i + 1] >= 0 && from <= to && to <= packed.Length) objects.TryAdd(index[i], packed[(int)from..(int)to]);
            }
        }

        var found = new List<string>();
        var taken = new HashSet<int>();
        foreach (string spec in objects.Values)
        {
            if (!spec.Contains("/EF", StringComparison.Ordinal) || !NameKey().Matches(spec).Any(m => PdfText(spec, m.Index + m.Length) == PictureDataCarrier.PdfFileName)) continue;
            string files = EmbeddedKey().Match(spec) is { Success: true } e
                ? e.Groups[1].Success ? e.Groups[1].Value : objects.GetValueOrDefault(int.Parse(e.Groups[2].Value, CultureInfo.InvariantCulture), "")
                : "";
            if (FileReference().Match(files) is not { Success: true } r
                || !int.TryParse(r.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int file) || !taken.Add(file)) continue;
            if (Data(file) is { } json) found.Add(Encoding.UTF8.GetString(json));
        }
        return found;
    }

    /// <summary>The string at <paramref name="at"/>: (text) with escapes or &lt;hex&gt;, in either of the two encodings a name may have.</summary>
    private static string PdfText(string pdf, int at)
    {
        var bytes = new List<byte>();
        if (at < pdf.Length && pdf[at] == '<')
        {
            int end = pdf.IndexOf('>', at);
            string hex = end < 0 ? "" : Regex.Replace(pdf[(at + 1)..end], @"\s", "");
            if (hex.Length % 2 == 1) hex += "0";
            try { bytes.AddRange(Convert.FromHexString(hex)); } catch (FormatException) { return ""; }
        }
        else if (at < pdf.Length && pdf[at] == '(')
        {
            // No name looked for here has a bracket in it, so the first bare one ends the string.
            for (int i = at + 1; i < pdf.Length && pdf[i] != ')' && bytes.Count < 256; i++)
            {
                if (pdf[i] != '\\' || i + 1 == pdf.Length) { bytes.Add((byte)pdf[i]); continue; }
                int digits = 0, value = 0;
                while (digits < 3 && i + 1 < pdf.Length && pdf[i + 1] is >= '0' and <= '7') { value = value * 8 + (pdf[++i] - '0'); digits++; }
                bytes.Add(digits > 0 ? (byte)value : (byte)pdf[++i]);
            }
        }
        byte[] all = [.. bytes];
        return all is [0xFE, 0xFF, ..] ? Encoding.BigEndianUnicode.GetString(all, 2, all.Length - 2) : Encoding.Latin1.GetString(all);
    }

    [GeneratedRegex(@"(?<![0-9])(\d{1,9})\s+\d{1,5}\s+obj\b")] private static partial Regex ObjectStart();
    [GeneratedRegex(@"\bstream\r?\n")] private static partial Regex StreamStart();
    [GeneratedRegex(@"/Length\s+(\d{1,9})\b(?!\s+\d+\s+R)")] private static partial Regex LengthKey();
    [GeneratedRegex(@"/Filter\s*(?:/FlateDecode\b|\[\s*/FlateDecode\s*\])")] private static partial Regex FlateOnly();
    [GeneratedRegex(@"/First\s+(\d{1,9})")] private static partial Regex FirstKey();
    [GeneratedRegex(@"/U?F\s*(?=[(<](?!<))")] private static partial Regex NameKey();
    [GeneratedRegex(@"/EF\s*(?:<<([^>]*)>>|(\d{1,9})\s+\d+\s+R)")] private static partial Regex EmbeddedKey();
    [GeneratedRegex(@"/U?F\s+(\d{1,9})\s+\d+\s+R")] private static partial Regex FileReference();
}
