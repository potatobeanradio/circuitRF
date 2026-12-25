// Settings ▸ Copy / Image Export ▸ Metadata (docs/briefs/brief-vector-picture-data.md VPD-3): what the data block of a copied
// or exported SVG or PDF holds, and how large it may be. The block itself is CircuitRF.Design.PictureData's.

using System;
using CircuitRF.Design.PictureData;
using CircuitRF.Ui.Theming;

namespace CircuitRF.Ui.Clipboard;

/// <param name="LimitBytes">Over it the picture says its data was left out, and has none.</param>
internal sealed record PictureMetadata(bool HiddenParameters, bool Stackup, int LimitBytes)
{
    /// <summary>A copy waits for its data and is often pasted into a document that keeps every byte, so it carries less.</summary>
    public const int CopyLimitBytes = 1_000_000;

    /// <summary>What a copy carries, or null when the setting is off. Read on each call, as <see cref="ClipboardRenderPolicy"/> is.</summary>
    public static PictureMetadata? ForCopy() => From(AppPreferencesIo.Load(), CopyLimitBytes);

    /// <summary>What an exported file carries, or null when the setting is off.</summary>
    public static PictureMetadata? ForFile() => From(AppPreferencesIo.Load(), PictureDataBlock.FileLimitBytes);

    internal static PictureMetadata? From(AppPreferences prefs, int limitBytes) => prefs.PictureMetadata ?? true
        ? new(prefs.PictureHiddenParameters ?? false, prefs.PictureStackup ?? false, limitBytes)
        : null;

    /// <summary>A copy's SVG with its data. A failure costs the data and never the picture.</summary>
    public string AddTo(string svg, Func<PictureMetadata, PictureDataBlock> build)
    {
        try { return PictureDataCarrier.AddToSvg(svg, build(this).Json); }
        catch (Exception) { return svg; }
    }

    /// <summary><see cref="AddTo(string, Func{PictureMetadata, PictureDataBlock})"/> for a PDF.</summary>
    public byte[] AddTo(byte[] pdf, Func<PictureMetadata, PictureDataBlock> build)
    {
        try { return PictureDataCarrier.AddToPdf(pdf, build(this).Json); }
        catch (Exception) { return pdf; }
    }
}
