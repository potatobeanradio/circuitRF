// brief-wsc — Copy Window: the three Settings ▸ General ▸ Window Capture choices.
//
// Each enum is stored in preferences.json as its ORDINAL and the Settings combobox that sets it is a positional array
// (SettingsView.WindowCaptureChoices), so a member is APPENDED, never inserted.

using System;
using CircuitRF.Ui.Theming;

namespace CircuitRF.Ui.Capture;

/// <summary>The vector format a window capture is put on the clipboard in.</summary>
public enum WindowCaptureFormat
{
    Svg,
    Pdf,

    /// <summary>Windows only, and its default: an enhanced metafile, what office applications there paste as a vector
    /// picture. GDI+ draws a metafile's text in an INSTALLED font and the application's fonts are not installed, so an EMF
    /// capture's text is always outlines, whatever the Text choice.</summary>
    Emf,
}

/// <summary>How a window capture's text is written.</summary>
public enum WindowCaptureText
{
    /// <summary>Text stays text: searchable and editable, in the application's fonts.</summary>
    Text,

    /// <summary>Every glyph a filled outline: looks the same everywhere, references no font, cannot be edited as text.</summary>
    Outlines,
}

/// <summary>How a 3D view inside a captured window is drawn.</summary>
public enum WindowCapture3D
{
    /// <summary>What the screen shows — shading, transparency, field plots, mesh — as an embedded picture.</summary>
    Picture,

    /// <summary>The view as lines (silhouettes and sharp edges, hidden edges removed), its field plots as colour bands and its mesh
    /// as lines (brief-em3d-144): all vector.</summary>
    Lines,
}

/// <summary>The three choices together, as one capture reads them.</summary>
/// <remarks><see cref="Text"/> is the saved choice and is kept while EMF is chosen, so choosing SVG or PDF again brings
/// it back; <see cref="Outlines"/> is what a capture does.</remarks>
public sealed record WindowCaptureSettings(WindowCaptureFormat Format, WindowCaptureText Text, WindowCapture3D ThreeD)
{
    /// <summary>Whether EMF is offered and is the default. The platform's answer; tools/UiSnapshot sets it to show the
    /// Windows form of the Settings group on another platform.</summary>
    public static bool OnWindows { get; set; } = OperatingSystem.IsWindows();

    public static WindowCaptureSettings Default => DefaultFor(OnWindows);

    public static WindowCaptureSettings DefaultFor(bool windows)
        => new(windows ? WindowCaptureFormat.Emf : WindowCaptureFormat.Svg, WindowCaptureText.Text, WindowCapture3D.Picture);

    /// <summary>Whether the capture's text is drawn as outlines: chosen, or forced by EMF.</summary>
    public bool Outlines => Text == WindowCaptureText.Outlines || Format == WindowCaptureFormat.Emf;

    public static WindowCaptureSettings From(AppPreferences prefs) => From(prefs, OnWindows);

    /// <summary>The saved choices; EMF saved on Windows reads as SVG anywhere else.</summary>
    public static WindowCaptureSettings From(AppPreferences prefs, bool windows)
    {
        var fallback = DefaultFor(windows);
        var format = prefs.WindowCaptureFormat ?? fallback.Format;
        if (format == WindowCaptureFormat.Emf && !windows) format = WindowCaptureFormat.Svg;
        return new(format, prefs.WindowCaptureText ?? fallback.Text, prefs.WindowCapture3D ?? fallback.ThreeD);
    }

    /// <summary>The settings as they are saved now.</summary>
    public static WindowCaptureSettings Current() => From(AppPreferencesIo.Load());
}
