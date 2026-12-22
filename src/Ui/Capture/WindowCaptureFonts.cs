// brief-wsc — the faces a window capture's text is drawn in when it becomes outlines, and the face its frame's title is
// set in. They are the faces the window drew with: Inter is Avalonia's control font (.WithInterFont(), the same files
// tools/DocGen's FontExtractor ships beside the docs), IBM Plex Sans and DejaVu Sans are our own canvases' (SkiaFonts).

using System;
using System.Collections.Concurrent;
using System.Linq;
using Avalonia.Platform;
using CircuitRF.Render;
using SkiaSharp;

namespace CircuitRF.Ui.Capture;

public static class WindowCaptureFonts
{
    private static readonly (int Weight, string File)[] InterFaces =
    [
        (100, "Inter-Thin.ttf"), (300, "Inter-Light.ttf"), (400, "Inter-Regular.ttf"),
        (500, "Inter-Medium.ttf"), (600, "Inter-SemiBold.ttf"), (700, "Inter-Bold.ttf"),
    ];

    private static readonly ConcurrentDictionary<int, SKTypeface?> Inter = new();

    /// <summary>The frame title's face: <see cref="Diagnostics.WindowFrame"/>'s TextBlock is Inter SemiBold.</summary>
    public static SKTypeface TitleFace => InterFace(600) ?? SkiaFonts.PlexSemiBold;

    /// <summary>The face for a family the application draws with, or null for any other (the platform's is used).</summary>
    public static SKTypeface? Resolve(string family, int weight, bool italic)
    {
        switch (family)
        {
            case "Inter":
                return InterFace(weight);
            case "IBM Plex Sans":
                if (italic) return SkiaFonts.PlexItalic;
                return weight switch { <= 350 => SkiaFonts.PlexLight, < 550 => SkiaFonts.PlexRegular, < 650 => SkiaFonts.PlexSemiBold, _ => SkiaFonts.PlexBold };
            case "DejaVu Sans":
                return (weight >= 600, italic) switch
                {
                    (true, true) => SkiaFonts.DejaVuBoldOblique,
                    (true, false) => SkiaFonts.DejaVuBold,
                    (false, true) => SkiaFonts.DejaVuOblique,
                    _ => SkiaFonts.DejaVuRegular,
                };
            default:
                return null;
        }
    }

    /// <summary>Inter at the nearest weight it ships in, loaded once; null when the asset cannot be read.</summary>
    private static SKTypeface? InterFace(int weight)
    {
        int nearest = InterFaces.OrderBy(f => Math.Abs(f.Weight - weight)).First().Weight;
        return Inter.GetOrAdd(nearest, w =>
        {
            string file = InterFaces.First(f => f.Weight == w).File;
            try
            {
                using var stream = AssetLoader.Open(new Uri($"avares://Avalonia.Fonts.Inter/Assets/{file}"));
                return SKTypeface.FromStream(stream);
            }
            catch (Exception e) when (e is InvalidOperationException or System.IO.IOException or System.IO.FileNotFoundException)
            {
                return null;
            }
        });
    }
}
