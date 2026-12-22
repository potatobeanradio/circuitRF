// brief-wsc — Copy Window. Everything here runs with no UI platform: a picture drawn by the test stands in for
// a recorded window, because recording a live one needs a display (tools/UiSnapshot --window-capture is that check).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Input;
using CircuitRF.Render;
using CircuitRF.Ui.Capture;
using CircuitRF.Ui.Diagnostics;
using CircuitRF.Ui.Theming;
using CircuitRF.Ui.Viewer3D;
using CircuitRF.Ui.Views.Dialogs;
using SkiaSharp;
using Xunit;

namespace CircuitRF.Ui.Tests.Capture;

public class WindowCaptureTests
{
    private const float W = 320, H = 180;
    private const string Title = "Probe Window";

    /// <summary>A stand-in for a recorded window: a filled panel and two lines of text in our own fonts.</summary>
    private static WindowCaptureDocument Document()
    {
        using var recorder = new SKPictureRecorder();
        var c = recorder.BeginRecording(new SKRect(0, 0, W, H));
        using (var fill = new SKPaint { Color = new SKColor(0x30, 0x60, 0x90) })
            c.DrawRect(new SKRect(20, 20, 160, 90), fill);
        using var ink = new SKPaint { Color = new SKColor(0x20, 0x20, 0x20), IsAntialias = true };
        using (var font = new SKFont(SkiaFonts.PlexRegular, 14))
            c.DrawText("Source impedance 50 Ω", 20, 130, font, ink);
        using (var bold = new SKFont(SkiaFonts.PlexBold, 18))
            c.DrawText("Filter response", 20, 160, bold, ink);
        return new WindowCaptureDocument(recorder.EndRecording(), W, H, Title, ColorVariant.Light, SkiaFonts.PlexSemiBold);
    }

    private static SKBitmap Raster(Action<SKCanvas> draw, SKSize size)
    {
        var bmp = new SKBitmap((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height), SKColorType.Rgba8888, SKAlphaType.Premul);
        using var c = new SKCanvas(bmp);
        c.Clear(SKColors.White);
        draw(c);
        return bmp;
    }

    private static SKBitmap RasterSvg(string svg)
    {
        using var reader = new global::Svg.Skia.SKSvg();
        using var input = new System.IO.MemoryStream(Encoding.UTF8.GetBytes(svg));
        var picture = reader.Load(input)!;
        return Raster(c => c.DrawPicture(picture), new SKSize(picture.CullRect.Right, picture.CullRect.Bottom));
    }

    /// <summary>Mean absolute difference per channel, 0-255.</summary>
    private static double MeanDifference(SKBitmap a, SKBitmap b)
    {
        Assert.Equal(a.Width, b.Width);
        Assert.Equal(a.Height, b.Height);
        long sum = 0;
        for (int y = 0; y < a.Height; y++)
            for (int x = 0; x < a.Width; x++)
            {
                SKColor p = a.GetPixel(x, y), q = b.GetPixel(x, y);
                sum += Math.Abs(p.Red - q.Red) + Math.Abs(p.Green - q.Green) + Math.Abs(p.Blue - q.Blue);
            }
        return sum / (3.0 * a.Width * a.Height);
    }

    [Fact]
    public void Svg_IsTheWindowFramedWithItsTitle()
    {
        using var doc = Document();
        string svg = doc.Svg([]);
        var size = WindowFrame.FramedSize(W, H);
        Assert.Equal(new SKSize(W + 2, H + WindowFrame.TitleBarHeight + 2), size);
        Assert.Contains($"width=\"{size.Width:0}\"", svg);
        Assert.Contains($"height=\"{size.Height:0}\"", svg);
        Assert.Contains(Title, svg);
        Assert.True(SvgLint.HasDrawingElements(svg));
    }

    [Fact]
    public void Outlines_LeaveNoTextAndNoFont_AndLookTheSame()
    {
        using var doc = Document();
        string svg = doc.Svg([]);
        Assert.Contains("<text", svg);

        var notes = new List<string>();
        string outlined = WindowCaptureDocument.Outlined(svg, WindowCaptureFonts.Resolve, notes);
        Assert.DoesNotContain("<text", outlined);
        Assert.DoesNotContain("font-family", outlined);
        Assert.Empty(notes);

        // The outlines against the recording drawn straight to pixels: a glyph in the wrong place, face or size would
        // move whole strokes, far above antialiasing's share.
        using var direct = Raster(doc.Draw, doc.Size);
        using var fromOutlines = RasterSvg(outlined);
        Assert.True(MeanDifference(direct, fromOutlines) < 1.5, $"mean difference {MeanDifference(direct, fromOutlines):0.00}");
    }

    [Fact]
    public void Pdf_TextEmbedsFonts_OutlinesHaveNone_BothTheFramedSizeInPoints()
    {
        using var doc = Document();
        var size = doc.Size;
        string box = $"/MediaBox [0 0 {size.Width:0} {size.Height:0}]";

        string text = Encoding.Latin1.GetString(doc.Pdf());
        Assert.StartsWith("%PDF-", text);
        Assert.Contains(box, text);
        Assert.Contains("/FontFile", text);

        string outlined = WindowCaptureDocument.Outlined(doc.Svg([]), WindowCaptureFonts.Resolve, []);
        string paths = Encoding.Latin1.GetString(WindowCaptureDocument.PdfFromSvg(outlined));
        Assert.StartsWith("%PDF-", paths);
        Assert.Contains(box, paths);
        Assert.DoesNotContain("/Type /Font", paths);
    }

    [Fact]
    public void Build_PutsTheChosenFormatAndAPngFallback()
    {
        using var doc = Document();
        var svgDefault = WindowCaptureSettings.DefaultFor(windows: false);
        var pdf = WindowCapture.Build(doc, svgDefault with { Format = WindowCaptureFormat.Pdf }, WindowCaptureFonts.Resolve, []);
        Assert.NotNull(pdf.Pdf);
        Assert.Null(pdf.Svg);
        Assert.Null(pdf.EmfSvg);
        Assert.Equal(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }, pdf.Png.Take(4));

        var svg = WindowCapture.Build(doc, svgDefault with { Text = WindowCaptureText.Outlines }, WindowCaptureFonts.Resolve, []);
        Assert.Null(svg.Pdf);
        Assert.Null(svg.EmfSvg);
        Assert.DoesNotContain("<text", svg.Svg);

        // EMF: only the metafile's SVG, and its text is outlines whatever the Text setting.
        var emf = WindowCapture.Build(doc, svgDefault with { Format = WindowCaptureFormat.Emf }, WindowCaptureFonts.Resolve, []);
        Assert.Null(emf.Pdf);
        Assert.Null(emf.Svg);
        Assert.Contains("<path", emf.EmfSvg);
        Assert.DoesNotContain("<text", emf.EmfSvg);

        // Bitmap: the PNG alone.
        var bitmap = WindowCapture.Build(doc, svgDefault with { Format = WindowCaptureFormat.Bitmap }, WindowCaptureFonts.Resolve, []);
        Assert.Null(bitmap.Pdf);
        Assert.Null(bitmap.Svg);
        Assert.Null(bitmap.EmfSvg);
        Assert.Equal(pdf.Png, bitmap.Png);

        using var png = SKBitmap.Decode(pdf.Png);
        Assert.Equal((int)Math.Ceiling(doc.Size.Width * WindowCaptureDocument.PngScale), png.Width);
    }

    [Fact]
    public void SaveToFile_WritesTheCopyInTheFormatItWasCopiedIn_Only()
    {
        using var doc = Document();
        var settings = WindowCaptureSettings.DefaultFor(windows: false);
        WindowCaptureSnapshot Snap(WindowCaptureFormat f)
            => WindowCaptureSnapshot.Of(WindowCapture.Build(doc, settings with { Format = f }, WindowCaptureFonts.Resolve, []),
                                        f, "lna.csch — circuitRF");

        var bitmap = Snap(WindowCaptureFormat.Bitmap);
        Assert.Equal("png", bitmap.Extension);
        Assert.Equal(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }, bitmap.Bytes()!.Take(4));

        var svg = Snap(WindowCaptureFormat.Svg);
        Assert.Equal("svg", svg.Extension);
        Assert.Contains("<svg", Encoding.UTF8.GetString(svg.Bytes()!));

        var pdf = Snap(WindowCaptureFormat.Pdf);
        Assert.Equal("pdf", pdf.Extension);
        Assert.StartsWith("%PDF-", Encoding.Latin1.GetString(pdf.Bytes()!));

        var emf = Snap(WindowCaptureFormat.Emf);
        Assert.Equal("emf", emf.Extension);
        if (!OperatingSystem.IsWindows()) Assert.Null(emf.Bytes());
        else Assert.Equal(new byte[] { 1, 0, 0, 0 }, emf.Bytes()!.Take(4));   // EMR_HEADER

        // the window's name, as it is: the picker appends the extension itself
        Assert.Equal("lna.csch — circuitRF", svg.SuggestedName);
    }

    [Fact]
    public void SaveToFile_IsNamedAfterTheFocusedDocumentsTab_ElseTheWindow()
    {
        var f = new CircuitRF.Ui.ViewModels.Dock.CircuitRfDockFactory();
        var root = f.CreateLayout();
        f.InitLayout(root);
        f.RemoveWelcomeStub();
        var doc = new CircuitRF.Ui.ViewModels.Dock.StubDocument("• amp.csch", CircuitRF.Ui.ViewModels.Dock.StubDocument.StubKind.Welcome);
        f.OpenDocument(doc);

        f.SetFocusedDockable((Dock.Model.Core.IDock)doc.Owner!, doc);
        Assert.Equal("amp.csch", WindowCaptureSnapshot.NameFor(root, "circuitRF — demo"));   // without the unsaved mark

        var messages = f.MessagesTool!;
        f.SetFocusedDockable((Dock.Model.Core.IDock)messages.Owner!, messages);   // a panel is not a document
        Assert.Equal("circuitRF — demo", WindowCaptureSnapshot.NameFor(root, "circuitRF — demo"));
        Assert.Equal("Settings", WindowCaptureSnapshot.NameFor(null, "Settings"));   // a dialog has no dock
    }

    [Fact]
    public void TextSvg_CarriesItsFaces_CutToTheGlyphsItUses()
    {
        using var doc = Document();
        string svg = WindowCapture.Build(doc, WindowCaptureSettings.DefaultFor(windows: false), WindowCaptureFonts.Resolve, []).Svg!;
        Assert.Contains("<text", svg);

        var faces = Regex.Matches(svg, @"@font-face\{font-family:""([^""]+)"";font-weight:(\d+);[^}]*base64,([A-Za-z0-9+/=]+)");
        Assert.Equal(["IBM Plex Sans 400", "IBM Plex Sans 600"],
                     faces.Select(m => $"{m.Groups[1].Value} {m.Groups[2].Value}").Order());

        // The body text's face: a character it draws keeps its outline, one nothing draws has none, and the file is a
        // fraction of the face it was cut from.
        byte[] regular = Convert.FromBase64String(faces.Single(m => m.Groups[2].Value == "400").Groups[3].Value);
        using var face = SKTypeface.FromData(SKData.CreateCopy(regular));
        Assert.NotNull(face);
        using var font = new SKFont(face, 14);
        using (var used = font.GetGlyphPath(font.GetGlyph('Ω'))) Assert.False(used is null || used.IsEmpty);
        using (var unused = font.GetGlyphPath(font.GetGlyph('Z'))) Assert.True(unused is null || unused.IsEmpty);
        using var full = SkiaFonts.PlexRegular.OpenStream();
        Assert.True(regular.Length < full.Length / 2, $"{regular.Length} of {full.Length} bytes");
    }

    [Fact]
    public void ARunInAPlatformFont_IsDrawnAsItsOutline_AndOurFontStaysText()
    {
        // Inter has no "▸", so the platform draws it in a font of its own choosing, which a viewer may not have and many viewers
        // would not take from an @font-face either: the run becomes a path, and a run in one of ours stays text with its face embedded
        // (IBM Plex Sans here: Inter loads through the UI platform's assets, which a test has not got). The bundled fallback the
        // application draws "▸" in, DejaVu Sans, is outlined as well: a viewer ignoring @font-face would look it up by name
        const string svg = """
            <svg xmlns="http://www.w3.org/2000/svg" width="80" height="20">
            <text font-family="Some Platform Font" font-size="12" x="0" y="10" fill="#123456">▸</text>
            <text font-family="IBM Plex Sans" font-size="12" x="20" y="10">Run</text>
            <text font-family="DejaVu Sans" font-size="12" x="60" y="10">▸</text>
            </svg>
            """;
        string embedded = WindowCaptureDocument.WithFonts(svg, WindowCaptureFonts.Resolve);
        var families = Regex.Matches(embedded, @"<text[^>]*font-family=""([^""]+)""").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(["IBM Plex Sans"], families);
        Assert.Matches(@"<path[^>]*fill=""#123456""[^>]* d=""M|<path[^>]* d=""M[^""]*""[^>]*fill=""#123456""", embedded);
        Assert.Contains("@font-face{font-family:\"IBM Plex Sans\"", embedded);
    }

    [Fact]
    public void CaptureScope_RestoresTheFlag_EvenWhenTheCaptureThrows()
    {
        Assert.False(UiArtworkGenerator.HeadlessCapture);
        void Capture()
        {
            using var scope = UiArtworkGenerator.CaptureScope();
            Assert.True(UiArtworkGenerator.HeadlessCapture);
            throw new InvalidOperationException("capture failed");
        }
        Assert.Throws<InvalidOperationException>(Capture);
        Assert.False(UiArtworkGenerator.HeadlessCapture);
    }

    [Theory]
    [InlineData(Key.C, PhysicalKey.C, KeyModifiers.Meta | KeyModifiers.Alt | KeyModifiers.Shift, true, true)]
    [InlineData(Key.C, PhysicalKey.C, KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift, false, true)]
    [InlineData(Key.None, PhysicalKey.C, KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift, false, true)]   // another layout
    [InlineData(Key.C, PhysicalKey.C, KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift, true, false)]      // macOS wants Cmd
    [InlineData(Key.C, PhysicalKey.C, KeyModifiers.Control | KeyModifiers.Shift, false, false)]                       // wBond's Copy as Graphic
    [InlineData(Key.C, PhysicalKey.C, KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift | KeyModifiers.Meta, false, false)]
    [InlineData(Key.V, PhysicalKey.V, KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift, false, false)]
    public void Shortcut_IsExactlyTheGesture(Key key, PhysicalKey physical, KeyModifiers modifiers, bool mac, bool expected)
        => Assert.Equal(expected, WindowCaptureShortcut.Matches(key, physical, modifiers, mac));

    [Theory]
    [InlineData(WindowCapture3D.FilledLines, true)]
    [InlineData(WindowCapture3D.Lines, false)]
    [InlineData(WindowCapture3D.Bitmap, true)]   // Bitmap is Copy Window's choice: Copy as Vector stays vector, in the default look
    public void CopyAsVector_IsFilledUnlessLinesIsChosen(WindowCapture3D threeD, bool filled)
    {
        Edges3DPreference.TestOverrideActive = true;
        try
        {
            var look = CircuitRF.Ui.Views.Viewer3D.Viewer3DVectorExport.VectorLook.ForCopy(WindowCaptureSettings.Default with { ThreeD = threeD });
            Assert.Equal(filled, look.Fills);
            Assert.False(look.Grid);
        }
        finally { Edges3DPreference.TestOverrideActive = false; Edges3DPreference.TestOverrideStore = null; }
    }

    [Fact]
    public void Settings_DefaultWhenUnset_RoundTrip_AndTheCombosMatchTheEnums()
    {
        Assert.Equal(WindowCaptureSettings.Default, WindowCaptureSettings.From(new AppPreferences()));
        Assert.Equal(new WindowCaptureSettings(WindowCaptureFormat.Svg, WindowCaptureText.Text, WindowCapture3D.FilledLines),
                     WindowCaptureSettings.From(new AppPreferences(), windows: false));
        Assert.Equal(new WindowCaptureSettings(WindowCaptureFormat.Emf, WindowCaptureText.Text, WindowCapture3D.FilledLines),
                     WindowCaptureSettings.From(new AppPreferences(), windows: true));

        // EMF forces outlines but keeps the saved Text choice for when SVG or PDF is chosen again; saved on Windows and
        // read anywhere else, it is SVG.
        var emf = new AppPreferences { WindowCaptureFormat = WindowCaptureFormat.Emf, WindowCaptureText = WindowCaptureText.Text };
        Assert.True(WindowCaptureSettings.From(emf, windows: true).Outlines);
        Assert.Equal(WindowCaptureText.Text, WindowCaptureSettings.From(emf, windows: true).Text);
        Assert.Equal(WindowCaptureFormat.Svg, WindowCaptureSettings.From(emf, windows: false).Format);

        var prefs = new AppPreferences
        {
            WindowCaptureFormat = WindowCaptureFormat.Pdf,
            WindowCaptureText = WindowCaptureText.Outlines,
            WindowCapture3D = WindowCapture3D.FilledLines,
            WindowCaptureFieldBands = 64,
        };
        var back = JsonSerializer.Deserialize<AppPreferences>(JsonSerializer.Serialize(prefs))!;
        Assert.Equal(WindowCaptureSettings.From(prefs), WindowCaptureSettings.From(back));
        Assert.Equal(64, WindowCaptureSettings.From(back).FieldBands);
        Assert.Equal(WindowCapture3D.FilledLines, WindowCaptureSettings.From(back).ThreeD);
        // a band count the combo does not offer (a hand-edited file) reads as the default
        Assert.Equal(CircuitRF.Render.Em3dFieldBands.Count, WindowCaptureSettings.From(new AppPreferences { WindowCaptureFieldBands = 7 }).FieldBands);

        // The combos are positional: row i is ordinal i.
        foreach (bool windows in new[] { true, false })
        {
            var rows = SettingsView.WindowCaptureChoices.FormatFor(windows);
            var order = SettingsView.WindowCaptureChoices.FormatOrderFor(windows);
            Assert.Equal(order.Select(f => f.ToString()), rows.Select(r => r.Length == 3 ? r[0] + r[1..].ToLowerInvariant() : r));
        }
        Assert.Equal(Enum.GetValues<WindowCaptureFormat>(), SettingsView.WindowCaptureChoices.FormatOrderFor(windows: true));
        Assert.Equal(["SVG", "PDF", "Bitmap"], SettingsView.WindowCaptureChoices.FormatFor(windows: false));
        var bitmap = new AppPreferences { WindowCaptureFormat = WindowCaptureFormat.Bitmap, WindowCapture3D = WindowCapture3D.Lines };
        Assert.Equal(WindowCaptureFormat.Bitmap, WindowCaptureSettings.From(bitmap, windows: false).Format);
        Assert.Equal(WindowCapture3D.Bitmap, WindowCaptureSettings.From(bitmap, windows: false).ThreeDDrawn);
        Assert.Equal(WindowCapture3D.Lines, WindowCaptureSettings.From(bitmap, windows: false).ThreeD);
        Assert.Equal(Enum.GetNames<WindowCaptureText>(), SettingsView.WindowCaptureChoices.Text);
        // the 3D combo has its own order, best first: each row names its value, every value has a row, and the saved numbers are fixed
        Assert.Equal(SettingsView.WindowCaptureChoices.ThreeDOrder.Select(v => v.ToString()),
                     SettingsView.WindowCaptureChoices.ThreeD.Select(r => r.Replace(" ", "")));
        Assert.Equal(Enum.GetValues<WindowCapture3D>().Order(), SettingsView.WindowCaptureChoices.ThreeDOrder.Order());
        Assert.Equal([0, 1, 2], new[] { (int)WindowCapture3D.Bitmap, (int)WindowCapture3D.Lines, (int)WindowCapture3D.FilledLines });
        Assert.Equal(WindowCapture3D.FilledLines, SettingsView.WindowCaptureChoices.ThreeDOrder[0]);
        Assert.Equal(CircuitRF.Render.Em3dFieldBands.Choices.Select(b => b.ToString()), SettingsView.WindowCaptureChoices.Bands);
    }

    [Theory]
    [InlineData("\n\t\t\tLC Filter Designer\n\t\t", "LC Filter Designer")]
    [InlineData("  a   b  ", "a b")]
    [InlineData("\n\t\t\n", "")]
    public void TextRuns_AreReadWithSvgWhiteSpaceRules(string raw, string expected)
        => Assert.Equal(expected, SvgTextOutlines.Collapse(raw));
}
