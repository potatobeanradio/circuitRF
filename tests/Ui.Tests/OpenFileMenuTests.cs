using System;
using System.IO;
using System.Runtime.CompilerServices;
using CircuitRF.Design.Layout.Interchange;
using CircuitRF.Ui.ViewModels;
using Xunit;

namespace CircuitRF.Ui.Tests;

/// <summary>
/// File ▸ Open File…: any file, and circuitRF works out what it is. A circuitRF document opens through
/// <c>OpenDocumentByPath</c>, the same as a file-manager double-click; everything else is routed by
/// <see cref="WorkspaceViewModel.RouteFor"/>, decided from the file alone.
/// </summary>
public sealed class OpenFileMenuTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "crf-openany-" + Guid.NewGuid().ToString("N")[..12]);

    public OpenFileMenuTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best-effort */ }
    }

    private string File_(string name, string text = "x")
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>Every route, by extension and — for a file whose name says nothing — by content.</summary>
    [Fact]
    public void AFileThatIsNotADocument_IsRoutedByWhatItIs()
    {
        Assert.Equal((WorkspaceViewModel.OpenRoute.Touchstone, (InterchangeFormat?)null), WorkspaceViewModel.RouteFor(File_("amp.s2p")));
        Assert.Equal((WorkspaceViewModel.OpenRoute.Import, InterchangeFormat.Gdsii),        WorkspaceViewModel.RouteFor(File_("chip.gds")));
        Assert.Equal((WorkspaceViewModel.OpenRoute.Import, InterchangeFormat.Dxf),          WorkspaceViewModel.RouteFor(File_("outline.dxf")));
        Assert.Equal((WorkspaceViewModel.OpenRoute.Import, InterchangeFormat.Board),        WorkspaceViewModel.RouteFor(File_("board.kicad_pcb")));
        Assert.Equal((WorkspaceViewModel.OpenRoute.Step, InterchangeFormat.Step),           WorkspaceViewModel.RouteFor(File_("housing.step")));
        // No extension: STEP says so on its first line.
        Assert.Equal((WorkspaceViewModel.OpenRoute.Step, InterchangeFormat.Step),
                     WorkspaceViewModel.RouteFor(File_("housing", "ISO-10303-21;\nHEADER;\nENDSEC;\n")));
        Assert.Equal((WorkspaceViewModel.OpenRoute.Data, (InterchangeFormat?)null),         WorkspaceViewModel.RouteFor(File_("pa.spl")));
        Assert.Equal((WorkspaceViewModel.OpenRoute.Picture, (InterchangeFormat?)null),      WorkspaceViewModel.RouteFor(File_("plot.png")));
        Assert.Equal((WorkspaceViewModel.OpenRoute.Unknown, (InterchangeFormat?)null),      WorkspaceViewModel.RouteFor(File_("notes.xyz", "hello")));
    }

    /// <summary>Both File menus carry the entry, and the menu form of the dispatcher hands an unregistered
    /// type on instead of dropping it — a file-manager open still drops one, since only the registered types
    /// can arrive that way.</summary>
    [Fact]
    public void BothFileMenusCarryOpenFile_AndTheMenuDispatcherDropsNothing()
    {
        string window = RepoFile("src/Ui/Views/WorkspaceWindow.axaml");
        // The native item and the in-window item.
        Assert.Equal(2, window.Split("OpenFileFromMenuCommand").Length - 1);
        Assert.Contains("OpenFileFromMenuCommand", RepoFile("src/Ui/Views/Shared/TornOffFileMenuView.axaml"));

        string app = RepoFile("src/Ui/App.axaml.cs").ReplaceLineEndings("\n");
        Assert.Contains("default:\n                    if (fromMenu) documents.Add(path);", app);
        Assert.Contains("Action<string> open = fromMenu ? vm.OpenAnyFile : p => vm.OpenDocumentByPath(p);", app);
    }

    /// <summary>Ctrl/⌘+O stays Open Workspace… — opening a workspace is what users do most — on the key
    /// bindings that fire it, the native item that shows it on macOS and the in-window items that show it
    /// elsewhere. Open File… carries no shortcut.</summary>
    [Fact]
    public void CtrlO_IsOpenWorkspace()
    {
        string window = RepoFile("src/Ui/Views/WorkspaceWindow.axaml");
        foreach (string g in new[] { "Ctrl+O", "Meta+O" })
            Assert.Matches($"<KeyBinding Gesture=\"{System.Text.RegularExpressions.Regex.Escape(g)}\"\\s+Command=\"\\{{Binding OpenWorkspaceCommand\\}}\"", window);
        Assert.Matches("Header=\"Open Workspace…\"[^>]*Gesture=\"Meta\\+O\"", window);
        Assert.Matches("Header=\"Open _Workspace…\"[^>]*InputGesture=\"Ctrl\\+O\"", window);
        Assert.DoesNotMatch("Header=\"Open (_)?File…\"[^>]*Gesture=", window);

        string torn = RepoFile("src/Ui/Views/Shared/TornOffFileMenuView.axaml");
        Assert.Matches("Header=\"Open _Workspace…\"[^>]*InputGesture=\"Ctrl\\+O\"", torn);
        Assert.DoesNotMatch("Header=\"Open _File…\"[^>]*Gesture=", torn);
    }

    /// <summary>The two kinds the project tree opened and a path did not.</summary>
    [Fact]
    public void AChainBudgetAndAMaterialLibrary_OpenByPath()
    {
        string vm = RepoFile("src/Ui/ViewModels/WorkspaceViewModel.cs");
        Assert.Contains("case \".cchain\":", vm);
        Assert.Contains("case \".cmat\":", vm);
    }

    private static string RepoFile(string relativePath, [CallerFilePath] string here = "")
    {
        var dir = Path.GetDirectoryName(here);
        while (dir is not null && !File.Exists(Path.Combine(dir, "CLAUDE.md")))
            dir = Path.GetDirectoryName(dir);
        Assert.True(dir is not null, "Could not locate the repo root.");
        return File.ReadAllText(Path.Combine(dir!, relativePath));
    }
}
