// brief-wsc R-wsc-3/4 — a recorded window, framed, written out: SVG, PDF and the PNG fallback.
//
// The window is recorded ONCE into an SKPicture (WindowCapture.Record) and every format is drawn from that one recording,
// framed by WindowFrame.Draw, so the SVG, the PDF and the bitmap cannot disagree about what the window showed.
// Text as outlines is a pass over the SVG (SvgTextOutlines); a PDF with outlines is drawn FROM that outlined SVG through
// Svg.Skia (already the plugin image view's SVG reader), because Skia's PDF device embeds fonts and has no switch to draw
// glyphs as paths.
//
// No Avalonia here beyond WindowFrame's palette, so the test suite drives it with a picture of its own.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using CircuitRF.Ui.Diagnostics;
using CircuitRF.Ui.Theming;
using SkiaSharp;

namespace CircuitRF.Ui.Capture;

/// <param name="title">The window's title, in the frame drawn round it; null for a picture with no frame.</param>
public sealed class WindowCaptureDocument(SKPicture body, float width, float height, string? title, ColorVariant variant,
                                          SKTypeface titleFace) : IDisposable
{
    /// <summary>The fallback bitmap's pixels per DIP.</summary>
    public const float PngScale = 2f;

    /// <summary>The id prefix every element of a capture's SVG carries (SvgPostPass scopes ids to a document).</summary>
    public const string IdScope = "wsc";

    public float ContentWidth => width;
    public float ContentHeight => height;

    /// <summary>The framed picture's size, in points (one DIP is one point).</summary>
    public SKSize Size => title is null ? new SKSize(width, height) : WindowFrame.FramedSize(width, height);

    /// <summary>Paints the framed window onto <paramref name="canvas"/> at the origin.</summary>
    public void Draw(SKCanvas canvas)
    {
        if (title is null) canvas.DrawPicture(body);
        else WindowFrame.Titled(title).Draw(canvas, width, height, variant, titleFace, c => c.DrawPicture(body));
    }

    /// <summary>The framed window as SVG, text as text: through the docs figures' post-pass (font names normalised, ids
    /// scoped, a viewBox added). <paramref name="notes"/> gets what the lints found.</summary>
    public string Svg(List<string> notes)
    {
        var size = Size;
        string raw;
        using (var stream = new SKDynamicMemoryWStream())
        {
            using (var canvas = SKSvgCanvas.Create(new SKRect(0, 0, size.Width, size.Height), stream))
                Draw(canvas);
            using var data = stream.DetachAsData();
            raw = Encoding.UTF8.GetString(data.ToArray());
        }
        string svg = SvgPostPass.Run(raw, IdScope, out _);
        var dropped = SvgLint.DroppedPaint(svg);
        if (dropped.Count > 0) notes.Add($"{dropped.Count} shape(s) lost their paint in the SVG and may draw black.");
        return svg;
    }

    /// <summary>The SVG with every glyph an outline (<see cref="SvgTextOutlines"/>).</summary>
    public static string Outlined(string svg, Func<string, int, bool, SKTypeface?> resolve, List<string> notes)
    {
        string outlined = SvgTextOutlines.Convert(svg, resolve, out var report);
        if (report.Missing > 0) notes.Add($"{report.Missing} character(s) no font could draw were left out.");
        return outlined;
    }

    /// <summary>The SVG with the faces its text is set in embedded (<see cref="SvgFontEmbed"/>), so a viewer without the
    /// application's fonts installed still draws them. A run drawn in a fallback face because Inter lacks a glyph ("▸" falls to
    /// the bundled DejaVu Sans) is drawn as its outline, which needs no font at all: a viewer that ignores embedded fonts looks a
    /// family up by name, and one without DejaVu draws a box.</summary>
    public static string WithFonts(string svg, Func<string, int, bool, SKTypeface?> resolve)
        => SvgFontEmbed.Embed(svg, resolve, out _, f => Fallbacks.Contains(f));

    /// <summary>The bundled families text falls back to for a glyph its own face lacks (the font manager searches the
    /// application's fonts first, so "▸" comes out in DejaVu Sans).</summary>
    public static readonly IReadOnlySet<string> Fallbacks = new HashSet<string>(StringComparer.Ordinal) { "DejaVu Sans" };

    /// <summary>The framed window as a one-page PDF the window's size in points, fonts embedded.</summary>
    public byte[] Pdf() => Pdf(Size, Draw);

    /// <summary>A one-page PDF of <paramref name="outlinedSvg"/>: every glyph a path, no font in the file.</summary>
    public static byte[] PdfFromSvg(string outlinedSvg)
    {
        using var reader = new global::Svg.Skia.SKSvg();
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(outlinedSvg));
        var picture = reader.Load(input) ?? throw new InvalidOperationException("the outlined SVG could not be read back.");
        var bounds = picture.CullRect;
        return Pdf(new SKSize(bounds.Right, bounds.Bottom), c => c.DrawPicture(picture));
    }

    private static byte[] Pdf(SKSize size, Action<SKCanvas> draw)
    {
        using var stream = new MemoryStream();
        using (var document = SKDocument.CreatePdf(stream))
        {
            var canvas = document.BeginPage(size.Width, size.Height);
            draw(canvas);
            document.EndPage();
            document.Close();
        }
        return stream.ToArray();
    }

    /// <summary>The fallback bitmap: the framed window at <see cref="PngScale"/> pixels per DIP, as PNG.</summary>
    public byte[] Png()
    {
        var size = Size;
        int w = (int)Math.Ceiling(size.Width * PngScale), h = (int)Math.Ceiling(size.Height * PngScale);
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul))
                            ?? throw new InvalidOperationException($"no {w} x {h} surface for the fallback picture.");
        surface.Canvas.Clear(SKColors.Transparent);
        surface.Canvas.Scale(PngScale);
        Draw(surface.Canvas);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public void Dispose() => body.Dispose();
}
