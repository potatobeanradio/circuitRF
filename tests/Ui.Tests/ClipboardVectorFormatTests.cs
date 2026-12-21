using System;
using System.IO;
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

    /// <summary>
    /// Every copy that offers a vector picture also writes the Windows clipboard itself on Windows, where
    /// <c>WindowsClipboard.SetClipboard</c> adds the <c>CF_ENHMETAFILE</c> PowerPoint and Word paste as
    /// vector. Avalonia's clipboard cannot carry it. The symbol editor's copy went through Avalonia alone
    /// until 2026-11-29, so on Windows it pasted into PowerPoint as a bitmap. Read from the source because
    /// the Windows clipboard cannot be driven from a test on another OS.
    /// </summary>
    [Fact]
    public void EveryVectorCopy_WritesTheWindowsClipboardItselfOnWindows()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "circuitRF.slnx"))) dir = dir.Parent;
        Assert.NotNull(dir);
        string ui = Path.Combine(dir!.FullName, "src", "Ui");

        var writers = Directory.GetFiles(ui, "*.cs", SearchOption.AllDirectories)
            .Where(f => File.ReadAllText(f).Contains("ClipboardFormats.SetVector(", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(writers);
        foreach (string f in writers)
            // SetWindowCapture is the window capture's own one-session writer: the metafile, then the bitmap.
            Assert.True(File.ReadAllText(f) is var text && (text.Contains("WindowsClipboard.SetClipboard(", StringComparison.Ordinal)
                                                            || text.Contains("WindowsClipboard.SetWindowCapture(", StringComparison.Ordinal)),
                $"{Path.GetRelativePath(dir.FullName, f)} puts a vector picture on the clipboard but never calls "
                + "WindowsClipboard, so on Windows it carries no EMF and PowerPoint pastes a bitmap.");
    }
}
