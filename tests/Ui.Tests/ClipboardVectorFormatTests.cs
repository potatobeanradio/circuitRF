using System.Linq;
using Avalonia.Input;
using CircuitRF.Ui.Clipboard;
using Xunit;

namespace CircuitRF.Ui.Tests;

/// <summary>
/// A copy's PDF and SVG go on the clipboard under the names the apps on each platform look for. Linux and
/// FreeBSD apps read MIME-type targets (<c>application/pdf</c>, <c>image/svg+xml</c>). Until 2026-11-29 a
/// copy there offered only the macOS UTIs, so no Linux app found a vector format and every paste was the
/// bitmap.
/// </summary>
public class ClipboardVectorFormatTests
{
    private static string[] Identifiers(ClipboardFormats.Platform platform)
    {
        var item = new DataTransferItem();
        ClipboardFormats.SetVector(item, [1, 2, 3], "<svg/>", platform);
        return item.Formats.Select(f => f.Identifier).ToArray();
    }

    [Fact]
    public void OnLinuxAndFreeBsd_TheVectorFormatsAreTheirMimeTypes()
        => Assert.Equal(["application/pdf", "image/svg+xml"], Identifiers(ClipboardFormats.Platform.Unix));

    [Fact]
    public void OnMacOS_TheVectorFormatsAreTheUtis()
        => Assert.Equal(["com.adobe.pdf", "public.svg-image"], Identifiers(ClipboardFormats.Platform.MacOS));

    [Fact]
    public void OnWindows_OnlyThePdfIsOffered_AsBefore()
        => Assert.Equal(["application/pdf"], Identifiers(ClipboardFormats.Platform.Windows));
}
