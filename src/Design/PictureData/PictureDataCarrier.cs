// Where a data block sits in an SVG and in a PDF. Both add to a FINISHED picture and change nothing already in it: taking the
// block out again leaves the bytes the renderer wrote.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CircuitRF.Design.PictureData;

public static partial class PictureDataCarrier
{
    /// <summary>The namespace of the element an SVG's block is in.</summary>
    public const string SvgNamespace = "urn:circuitrf:picture-data";

    /// <summary>The name of the attached file a PDF's block is in.</summary>
    public const string PdfFileName = "circuitrf.json";

    /// <summary>
    /// <paramref name="svg"/> with <paramref name="json"/> in a metadata element, the root's first child. Last of every pass
    /// over the text: a pass that rewrites elements has no business in here.
    /// </summary>
    public static string AddToSvg(string svg, string json)
    {
        int root = svg.IndexOf("<svg", StringComparison.Ordinal);
        int end = root < 0 ? -1 : svg.IndexOf('>', root);
        if (end < 0 || svg[end - 1] == '/') throw new InvalidDataException("the picture has no SVG root element to add its data to.");

        // System.Text.Json's default encoder escapes <, > and & and everything outside ASCII, so its output is XML text as it is.
        return string.Concat(svg.AsSpan(0, end + 1),
                             $"<metadata><data xmlns=\"{SvgNamespace}\">{json}</data></metadata>",
                             svg.AsSpan(end + 1));
    }

    /// <summary><paramref name="svg"/> without what <see cref="AddToSvg"/> put in it, for a converter that draws it.</summary>
    public static string RemoveFromSvg(string svg)
    {
        const string open = $"<metadata><data xmlns=\"{SvgNamespace}\">", close = "</data></metadata>";
        int from = svg.IndexOf(open, StringComparison.Ordinal);
        int to = from < 0 ? -1 : svg.IndexOf(close, from, StringComparison.Ordinal);
        return to < 0 ? svg : string.Concat(svg.AsSpan(0, from), svg.AsSpan(to + close.Length));
    }

    /// <summary>
    /// <paramref name="pdf"/> with <paramref name="json"/> as an attached file, by an incremental update: new objects, a new
    /// copy of the catalog that names them, and a cross-reference section that points back to the old one. Skia's PDF writer
    /// has no attachments, and this needs no PDF library. Reads only what Skia writes: a plain cross-reference table.
    /// </summary>
    public static byte[] AddToPdf(byte[] pdf, string json)
    {
        // Latin-1 maps each byte to one char, so an index into the text is an offset into the file.
        string text = Encoding.Latin1.GetString(pdf);
        int trailerAt = text.LastIndexOf("trailer", StringComparison.Ordinal);
        if (trailerAt < 0) throw new InvalidDataException("the picture is not a PDF its data can be attached to.");
        string trailer = text[trailerAt..];
        int size = Number(SizeKey().Match(trailer)), root = Number(RootKey().Match(trailer)), xref = Number(StartXref().Match(trailer));
        string info = InfoKey().Match(trailer) is { Success: true } i ? $" /Info {i.Groups[1].Value} 0 R" : "";
        string id = IdKey().Match(trailer) is { Success: true } d ? " " + d.Value : "";

        var catalog = Regex.Match(text, $@"(?:^|\n){root} 0 obj\s*<<(.*?)>>\s*endobj", RegexOptions.Singleline);
        if (!catalog.Success || catalog.Groups[1].Value.Contains("/Names", StringComparison.Ordinal))
            throw new InvalidDataException("the picture's PDF catalog is not one its data can be attached to.");

        var added = new StringBuilder();
        var offsets = new SortedDictionary<int, int>();
        void Object(int number, string body)
        {
            offsets[number] = pdf.Length + added.Length;
            added.Append(CultureInfo.InvariantCulture, $"{number} 0 obj\n{body}\nendobj\n");
        }

        if (pdf[^1] != (byte)'\n') added.Append('\n');
        int file = size, spec = size + 1;
        Object(root, $"<<{catalog.Groups[1].Value}\n/Names <</EmbeddedFiles <</Names [({PdfFileName}) {spec} 0 R]>>>>\n/AF [{spec} 0 R]>>");
        Object(file, $"<</Type /EmbeddedFile /Subtype /application#2Fjson /Length {json.Length}>>\nstream\n{json}\nendstream");
        Object(spec, $"<</Type /Filespec /F ({PdfFileName}) /UF ({PdfFileName}) /AFRelationship /Data /EF <</F {file} 0 R>>>>");

        int at = pdf.Length + added.Length;
        added.Append("xref\n0 1\n0000000000 65535 f \n");
        foreach (var (number, offset) in offsets)
            added.Append(CultureInfo.InvariantCulture, $"{number} 1\n{offset:D10} 00000 n \n");
        added.Append(CultureInfo.InvariantCulture,
                     $"trailer\n<</Size {size + 2} /Root {root} 0 R{info}{id} /Prev {xref}>>\nstartxref\n{at}\n%%EOF\n");

        // ASCII throughout but for the old catalog, which goes back as the bytes it was: so chars and bytes count alike above.
        return [.. pdf, .. Encoding.Latin1.GetBytes(added.ToString())];
    }

    private static int Number(Match m) => m.Success
        ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)
        : throw new InvalidDataException("the picture's PDF trailer is not one its data can be attached to.");

    [GeneratedRegex(@"/Size (\d+)")] private static partial Regex SizeKey();
    [GeneratedRegex(@"/Root (\d+) 0 R")] private static partial Regex RootKey();
    [GeneratedRegex(@"/Info (\d+) 0 R")] private static partial Regex InfoKey();
    [GeneratedRegex(@"/ID \[.*?\]", RegexOptions.Singleline)] private static partial Regex IdKey();
    [GeneratedRegex(@"startxref\s+(\d+)")] private static partial Regex StartXref();
}
