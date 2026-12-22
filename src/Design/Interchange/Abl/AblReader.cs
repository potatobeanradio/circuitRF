// Reads an ABL design library (R-abl-10). Elements are matched by local name, whatever the namespace and prefix (D5).
// docs/design/abl-interchange.md holds what is known of the format and what is not.

using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace CircuitRF.Design.Interchange.Abl;

public static class AblReader
{
    /// <summary>Something in the file cannot be read; caught by <see cref="Read(Stream, string)"/>, which returns the sentence.</summary>
    private sealed class Refusal(string message) : Exception(message);

    private static XmlReaderSettings Settings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true, IgnoreWhitespace = true,
        IgnoreProcessingInstructions = true, CloseInput = false,
    };

    /// <summary>Whether a file is an ABL library, by its root element and nothing else (R-abl-70).</summary>
    public static bool LooksLikeAbl(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return LooksLikeAbl(stream);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    internal static bool LooksLikeAbl(Stream stream)
    {
        try
        {
            using var xml = XmlReader.Create(stream, Settings());
            return xml.MoveToContent() == XmlNodeType.Element && xml.LocalName == AblFixedStrings.RootElement;
        }
        catch (Exception e) when (e is XmlException or System.Text.DecoderFallbackException) { return false; }
    }

    public static AblRead Read(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return Read(stream, Path.GetFileName(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new AblRead(null, $"{Path.GetFileName(path)} could not be read: {e.Message}");
        }
    }

    /// <summary>Reads the stream one cell at a time; the document is never held whole.</summary>
    public static AblRead Read(Stream stream, string name)
    {
        var skipped = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var cells = new List<AblCell>();
        string library = "", version = "", source = "";
        double inches = 1;
        try
        {
            using var xml = XmlReader.Create(stream, Settings());
            if (xml.MoveToContent() != XmlNodeType.Element || xml.LocalName != AblFixedStrings.RootElement)
                return new AblRead(null, $"{name} is not an ABL library: its root element is not {AblFixedStrings.RootElement}.");
            version = xml.GetAttribute("version") ?? "";
            source = xml.GetAttribute("sourceName") ?? "";

            xml.Read();
            while (!xml.EOF)
            {
                if (xml.NodeType != XmlNodeType.Element) { xml.Read(); continue; }
                switch (xml.LocalName)
                {
                    case "Library":
                        if (library.Length > 0) return new AblRead(null, $"{name} holds more than one library; only a file with one is read.");
                        library = xml.GetAttribute("name") ?? "";
                        xml.Read();
                        break;
                    case "Cells":
                        xml.Read();
                        break;
                    case "Technology":
                        // The library's own units. The ones nested under a referenced technology are that library's.
                        if (((XElement)XNode.ReadFrom(xml)).Child("TechUnits")?.Child("SchematicUnits") is { } units)
                        {
                            string unit = units.Text("oaUserUnits") is { Length: > 0 } oa ? oa : units.Text("userUnits");
                            if (InchesPer(unit) is not { } scale)
                                return new AblRead(null, $"{name} gives its schematics in '{unit}', a unit circuitRF does not know.");
                            inches = scale;
                        }
                        break;
                    case "Cell":
                        cells.Add(ReadCell((XElement)XNode.ReadFrom(xml), () => inches, skipped));
                        break;
                    default:
                        Count(skipped, xml.LocalName);
                        xml.Skip();
                        break;
                }
            }
        }
        catch (XmlException e)
        {
            return new AblRead(null, $"{name} is not well-formed XML at line {e.LineNumber}: {e.Message}");
        }
        catch (Refusal e)
        {
            return new AblRead(null, $"{name} could not be read: {e.Message}");
        }
        if (cells.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
            return new AblRead(null, $"{name} holds two cells named '{twice.Key}'.");

        var notes = skipped.Select(kv => $"Not read: {kv.Value} {kv.Key} element(s).").ToList();
        foreach (var kind in cells.SelectMany(c => c.OtherViews).GroupBy(v => v, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            notes.Add($"Not read: {kind.Count()} {kind.Key}(s). Only schematics are imported from ABL so far.");
        return new AblRead(new AblLibrary(library, version, cells, notes) { Source = source }, null);
    }

    private static AblCell ReadCell(XElement cell, Func<double> inches, IDictionary<string, int> skipped)
    {
        string name = cell.Text("name");
        AblSchematicView? schematic = null;
        var others = new List<string>();
        foreach (var view in cell.Child("Views")?.Elements() ?? [])
            if (view.Name.LocalName == "SchematicView" && schematic is null) schematic = ReadSchematic(view, name, inches(), skipped);
            else others.Add(view.Name.LocalName);
        return new AblCell(name, schematic, others);
    }

    private static AblSchematicView ReadSchematic(XElement view, string cell, double inches, IDictionary<string, int> skipped)
    {
        var wires = new List<AblWire>();
        foreach (var shape in view.Child("Shapes")?.Elements() ?? [])
        {
            if (shape.Name.LocalName != "Wire") { Count(skipped, shape.Name.LocalName); continue; }
            var line = shape.Child("GenPolyline")?.Child("CenterLine");
            var points = Points(line?.Child("Points")?.Value ?? "", cell).Select(p => (p.X * inches, p.Y * inches)).ToList();
            if (points.Count >= 2) wires.Add(new AblWire(shape.Child("Net")?.Text("name") ?? "", points));
            if (line?.Flag("hasArcs") == true) Count(skipped, "curved wire segment, drawn straight,");
        }
        var instances = new List<AblInstance>();
        foreach (var e in view.Child("Instances")?.Elements() ?? [])
        {
            if (e.Name.LocalName != "Instance") { Count(skipped, e.Name.LocalName); continue; }
            string name = e.Text("instanceName");
            string where = $"{cell}, {name}";
            var at = e.Child("PlacementTransform");
            instances.Add(new AblInstance(
                e.Text("libraryName"), e.Text("cellName"), e.Text("viewName"), name,
                [.. (e.Child("Parameters")?.Elements() ?? []).Where(p => p.Name.LocalName == "Parameter")
                    .Select(p => new AblParameter(p.Text("name"), p.Text("value"), p.Flag("visible")))],
                [.. (e.Child("InstPins")?.Elements() ?? []).Where(p => p.Name.LocalName == "InstPin")
                    .Select(p => new AblPin(p.Text("instTermName"), (int)p.Number("instTermNumber", 0, where), p.Text("pinName"),
                                            p.Child("Net")?.Text("name") ?? ""))],
                at?.Number("x", 0, where) * inches ?? 0, at?.Number("y", 0, where) * inches ?? 0, at?.Number("angle", 0, where) ?? 0,
                at?.Number("xScale", 1, where) ?? 1, at?.Number("yScale", 1, where) ?? 1,
                at?.Flag("mirrorX") ?? false, at?.Flag("mirrorY") ?? false)
            {
                Deactivated = e.Flag("deactivated"), DeactivatedShort = e.Flag("deactivatedShort"),
                IsGround = e.Flag("isGround"), IsVariables = e.Flag("isVAR"),
            });
        }
        return new AblSchematicView(view.Text("name"), wires, instances);
    }

    /// <summary>"x,y x,y …"</summary>
    private static IEnumerable<(double X, double Y)> Points(string text, string where)
    {
        foreach (string pair in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            string[] xy = pair.Split(',');
            if (xy.Length != 2 || !TryNumber(xy[0], out double x) || !TryNumber(xy[1], out double y))
                throw new Refusal($"cell {where} has a wire point '{pair}' that is not two numbers.");
            yield return (x, y);
        }
    }

    private static bool TryNumber(string s, out double v) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && double.IsFinite(v);

    private static double? InchesPer(string unit) => unit.ToLowerInvariant() switch
    {
        "" or "inch" or "in" => 1,
        "mil" => 1e-3,
        "millimeter" or "mm" => 1 / 25.4,
        "micron" or "um" => 1 / 25400.0,
        _ => null,
    };

    private static void Count(IDictionary<string, int> counts, string key) => counts[key] = (counts.TryGetValue(key, out int n) ? n : 0) + 1;

    // ── elements by local name ────────────────────────────────────────────────────────────────

    private static XElement? Child(this XElement e, string name) => e.Elements().FirstOrDefault(c => c.Name.LocalName == name);

    private static string Text(this XElement e, string name) =>
        e.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value.Trim() ?? "";

    private static bool Flag(this XElement e, string name) => e.Text(name).Equals("true", StringComparison.OrdinalIgnoreCase);

    private static double Number(this XElement e, string name, double missing, string where)
    {
        string text = e.Text(name);
        if (text.Length == 0) return missing;
        return TryNumber(text, out double v) ? v : throw new Refusal($"{where}: {name} is '{text}', not a number.");
    }
}
