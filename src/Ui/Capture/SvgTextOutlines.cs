// brief-wsc R-wsc-4 — text as outlines in an SVG Skia's SVG device wrote.
//
// SkiaSharp's SKSvgCanvas has no "convert text to paths" flag, so this is a pass over the document instead. Skia's device
// writes each glyph run as one <text> carrying the run's family, weight, style and size, an x for every character (and a
// y, once or per character), and the characters themselves. Each character is looked up in the same face the run names,
// its glyph's outline taken at that position, and the run replaced by ONE <path> holding every outline, with the run's
// paint and transform kept. Nothing about layout is re-done: the positions are the ones Skia laid the text out at.
//
// Framework-free (System.Xml.Linq and SkiaSharp), so the test suite runs it with no UI platform. Faces come from the
// caller (WindowCaptureFonts in the application), so this file knows no font file.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using SkiaSharp;

namespace CircuitRF.Ui.Capture;

public static class SvgTextOutlines
{
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";

    /// <summary>Attributes that describe text and mean nothing on a path.</summary>
    private static readonly HashSet<string> TextOnly =
    [
        "x", "y", "dx", "dy", "font-family", "font-size", "font-weight", "font-style", "font-stretch", "font-variant",
        "text-anchor", "letter-spacing", "word-spacing", "dominant-baseline", "alignment-baseline", "textLength",
        "lengthAdjust", "rotate", "writing-mode", "text-decoration",
    ];

    /// <summary>What one conversion did.</summary>
    /// <param name="Runs">Text elements replaced.</param>
    /// <param name="Glyphs">Glyph outlines written.</param>
    /// <param name="Missing">Characters no face could draw, left out.</param>
    public readonly record struct Report(int Runs, int Glyphs, int Missing);

    /// <summary>
    /// <paramref name="svg"/> with every <c>&lt;text&gt;</c> replaced by its glyphs' outlines.
    /// </summary>
    /// <param name="resolve">The face for a family, a CSS weight (100-900) and italic; null means "not one of ours",
    /// and the platform's match for the family is used.</param>
    public static string Convert(string svg, Func<string, int, bool, SKTypeface?> resolve, out Report report)
    {
        var doc = XDocument.Parse(svg, LoadOptions.PreserveWhitespace);
        int runs = 0, glyphs = 0, missing = 0;
        var faces = new Dictionary<(string, int, bool), SKTypeface>();

        foreach (var text in doc.Descendants(Svg + "text").ToList())
        {
            runs++;
            var (g, m) = Outline(text, resolve, faces);
            glyphs += g;
            missing += m;
        }

        // The faces are the caller's (shared, cached) or the platform's: none is disposed here.
        report = new Report(runs, glyphs, missing);

        var sb = new StringBuilder();
        using (var w = System.Xml.XmlWriter.Create(sb, new System.Xml.XmlWriterSettings
               { OmitXmlDeclaration = true, Indent = false, NewLineHandling = System.Xml.NewLineHandling.None }))
            doc.Save(w);
        return sb.ToString();
    }

    /// <summary>Replaces one <c>&lt;text&gt;</c> by its glyphs' outlines (or removes it, when nothing in it draws).</summary>
    /// <returns>The glyph outlines written, and the characters no face could draw.</returns>
    internal static (int Glyphs, int Missing) Outline(XElement text, Func<string, int, bool, SKTypeface?> resolve,
                                                      Dictionary<(string, int, bool), SKTypeface> faces)
    {
        int glyphs = 0, missing = 0;
        string family = FirstFamily((string?)text.Attribute("font-family"));
        int weight = Weight((string?)text.Attribute("font-weight"));
        bool italic = ((string?)text.Attribute("font-style")) is "italic" or "oblique";
        float size = Num((string?)text.Attribute("font-size"), 16f);

        if (!faces.TryGetValue((family, weight, italic), out var face))
            faces[(family, weight, italic)] = face = resolve(family, weight, italic) ?? Platform(family, weight, italic);

        var xs = Numbers((string?)text.Attribute("x"));
        var ys = Numbers((string?)text.Attribute("y"));
        string chars = Collapse(text.Value);

        using var font = new SKFont(face, size) { Subpixel = true };
        using var path = new SKPath();
        int i = 0;
        float penX = xs.Count > 0 ? xs[0] : 0;
        foreach (var rune in chars.EnumerateRunes())
        {
            float x = i < xs.Count ? xs[i] : penX;
            float y = i < ys.Count ? ys[i] : ys.Count > 0 ? ys[^1] : 0;
            i++;

            var (glyphFont, glyph) = Glyph(font, face, rune.Value, size);
            try
            {
                if (glyph == 0)
                {
                    if (!Rune.IsWhiteSpace(rune)) missing++;
                    penX = x + font.MeasureText(rune.ToString());
                    continue;
                }
                using var outline = glyphFont.GetGlyphPath(glyph);
                if (outline is { IsEmpty: false })
                {
                    path.AddPath(outline, x, y);
                    glyphs++;
                }
                penX = x + glyphFont.GetGlyphWidths([glyph])[0];
            }
            finally
            {
                if (!ReferenceEquals(glyphFont, font)) glyphFont.Dispose();
            }
        }

        if (path.IsEmpty) { text.Remove(); return (glyphs, missing); }

        var replacement = new XElement(Svg + "path");
        foreach (var a in text.Attributes())
            if (!a.IsNamespaceDeclaration && !TextOnly.Contains(a.Name.LocalName) && a.Name.LocalName != "space")
                replacement.SetAttributeValue(a.Name, a.Value);
        replacement.SetAttributeValue("d", path.ToSvgPathData());
        text.ReplaceWith(replacement);
        return (glyphs, missing);
    }

    /// <summary>The run's own face when it has the character; otherwise the platform's face for it, so a character the
    /// application's fonts lack draws as the screen drew it rather than vanishing.</summary>
    private static (SKFont Font, ushort Glyph) Glyph(SKFont font, SKTypeface face, int codepoint, float size)
    {
        ushort g = font.GetGlyph(codepoint);
        if (g != 0) return (font, g);
        var other = SKFontManager.Default.MatchCharacter(face.FamilyName, face.FontStyle, null, codepoint);
        if (other is null) return (font, 0);
        var otherFont = new SKFont(other, size) { Subpixel = true };
        return (otherFont, otherFont.GetGlyph(codepoint));
    }

    private static SKTypeface Platform(string family, int weight, bool italic)
        => SKTypeface.FromFamilyName(family, (SKFontStyleWeight)weight, SKFontStyleWidth.Normal,
                                     italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright)
           ?? SKTypeface.Default;

    /// <summary>
    /// SVG's default white-space handling, which is how a viewer reads a run: newlines dropped, tabs as spaces, ends
    /// trimmed, runs of spaces as one. Skia's writer indents the characters inside each &lt;text&gt;, and its x list
    /// counts only what is left after this.
    /// </summary>
    internal static string Collapse(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            if (c is '\n' or '\r') continue;
            char k = c == '\t' ? ' ' : c;
            if (k == ' ' && (sb.Length == 0 || sb[^1] == ' ')) continue;
            sb.Append(k);
        }
        if (sb.Length > 0 && sb[^1] == ' ') sb.Length--;
        return sb.ToString();
    }

    /// <summary>The first family of a CSS family list, unquoted.</summary>
    internal static string FirstFamily(string? list)
        => (list ?? "").Split(',').Select(f => f.Trim().Trim('\'', '"')).FirstOrDefault(f => f.Length > 0) ?? "";

    internal static int Weight(string? value) => value switch
    {
        null or "" or "normal" => 400,
        "bold" => 700,
        "lighter" => 300,
        "bolder" => 700,
        _ => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int w) ? Math.Clamp(w, 100, 900) : 400,
    };

    private static float Num(string? value, float fallback)
        => float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : fallback;

    internal static List<float> Numbers(string? list)
    {
        var result = new List<float>();
        if (string.IsNullOrWhiteSpace(list)) return result;
        foreach (var part in list.Split([',', ' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
            if (float.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out float v)) result.Add(v);
        return result;
    }
}
