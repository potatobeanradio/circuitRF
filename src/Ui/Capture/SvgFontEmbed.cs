// brief-wsc — the application's fonts carried inside a window capture's text-mode SVG.
//
// An SVG names its fonts and leaves finding them to the viewer, so a capture pasted where the application's fonts are not
// installed comes out in whatever font the viewer substitutes. Each face the capture's text uses is embedded as an
// @font-face rule, holding only the glyphs that face draws (TrueTypeSubset), under the family, weight and style the
// text asks for, so the text stays text and every viewer that reads @font-face draws it in the right face.
//
// Framework-free (System.Xml.Linq and SkiaSharp), so the test suite runs it with no UI platform. Faces come from the
// caller. A family the caller does not resolve is the platform's: a glyph the window's font lacks ("▸" is not in Inter) is
// drawn by a font the platform picks, which the reader may not have. Such a run is set in the first of the caller's
// substitutes that has every one of its characters, and embedded with the rest; Skia writes each glyph's x, so the run keeps
// its place. A run no substitute covers is left to the viewer.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using SkiaSharp;

namespace CircuitRF.Ui.Capture;

public static class SvgFontEmbed
{
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";

    /// <summary>What one pass embedded.</summary>
    /// <param name="Faces">Faces embedded.</param>
    /// <param name="Bytes">Font bytes embedded, before base64.</param>
    public readonly record struct Report(int Faces, long Bytes);

    /// <summary><paramref name="svg"/> with an @font-face rule for every face of ours its text is set in.</summary>
    /// <param name="resolve">The face for a family, a CSS weight (100-900) and italic; null means "not one of ours".</param>
    /// <param name="substitutes">Families of ours, in order, to set a run in when its own family is not one of ours.</param>
    public static string Embed(string svg, Func<string, int, bool, SKTypeface?> resolve, out Report report,
                               IReadOnlyList<string>? substitutes = null)
    {
        var doc = XDocument.Parse(svg, LoadOptions.PreserveWhitespace);
        var uses = new Dictionary<(string Family, int Weight, bool Italic), HashSet<int>>();
        foreach (var text in doc.Descendants(Svg + "text"))
        {
            string family = SvgTextOutlines.FirstFamily((string?)text.Attribute("font-family"));
            if (family.Length == 0) continue;
            int weight = SvgTextOutlines.Weight((string?)text.Attribute("font-weight"));
            bool italic = ((string?)text.Attribute("font-style")) is "italic" or "oblique";
            if (resolve(family, weight, italic) is null && Substitute(text.Value, weight, italic, resolve, substitutes) is { } sub)
            {
                text.SetAttributeValue("font-family", sub);
                family = sub;
            }
            var key = (family, weight, italic);
            if (!uses.TryGetValue(key, out var set)) uses[key] = set = [];
            foreach (var rune in SvgTextOutlines.Collapse(text.Value).EnumerateRunes()) set.Add(rune.Value);
        }

        var css = new StringBuilder();
        int faces = 0;
        long bytes = 0;
        foreach (var ((family, weight, italic), codepoints) in uses.OrderBy(u => u.Key.Family, StringComparer.Ordinal)
                                                                     .ThenBy(u => u.Key.Weight).ThenBy(u => u.Key.Italic))
        {
            var face = resolve(family, weight, italic);
            if (face is null) continue;
            byte[]? data = FontBytes(face);
            if (data is null) continue;

            using var font = new SKFont(face);
            var glyphs = codepoints.Select(c => font.GetGlyph(c)).Where(g => g != 0);
            byte[]? subset = TrueTypeSubset.Subset(data, glyphs);
            if (subset is null) continue;

            css.Append("@font-face{font-family:\"").Append(family.Replace("\"", "")).Append("\";font-weight:")
               .Append(weight.ToString(CultureInfo.InvariantCulture)).Append(";font-style:")
               .Append(italic ? "italic" : "normal").Append(";src:url(data:font/ttf;base64,")
               .Append(Convert.ToBase64String(subset)).Append(") format(\"truetype\");}");
            faces++;
            bytes += subset.Length;
        }

        report = new Report(faces, bytes);
        if (faces == 0) return svg;

        doc.Root!.AddFirst(new XElement(Svg + "style", new XAttribute("type", "text/css"), css.ToString()));
        var sb = new StringBuilder();
        using (var w = System.Xml.XmlWriter.Create(sb, new System.Xml.XmlWriterSettings
               { OmitXmlDeclaration = true, Indent = false, NewLineHandling = System.Xml.NewLineHandling.None }))
            doc.Save(w);
        return sb.ToString();
    }

    /// <summary>The first of <paramref name="substitutes"/> whose face has every character of <paramref name="value"/>.</summary>
    private static string? Substitute(string value, int weight, bool italic, Func<string, int, bool, SKTypeface?> resolve,
                                      IReadOnlyList<string>? substitutes)
    {
        var runes = SvgTextOutlines.Collapse(value).EnumerateRunes().Where(r => !Rune.IsWhiteSpace(r)).Select(r => r.Value).ToList();
        if (runes.Count == 0 || substitutes is null) return null;
        foreach (var family in substitutes)
        {
            if (resolve(family, weight, italic) is not { } face) continue;
            using var font = new SKFont(face);
            if (runes.All(c => font.GetGlyph(c) != 0)) return family;
        }
        return null;
    }

    /// <summary>The font file a face was loaded from; null for a face in a collection or one with no stream.</summary>
    private static byte[]? FontBytes(SKTypeface face)
    {
        using var stream = face.OpenStream(out int index);
        if (stream is null || index != 0 || stream.Length <= 0) return null;
        var data = new byte[stream.Length];
        return stream.Read(data, data.Length) == data.Length ? data : null;
    }
}
