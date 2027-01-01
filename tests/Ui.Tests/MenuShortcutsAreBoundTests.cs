using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace CircuitRF.Ui.Tests;

/// <summary>
/// A <c>MenuItem</c>'s <c>InputGesture</c> only displays a shortcut; a <c>KeyBinding</c> on the window fires it.
/// A menu item with the first and not the second advertises a key that does nothing on Windows and Linux.
/// </summary>
public sealed class MenuShortcutsAreBoundTests
{
    /// <summary>Shortcuts the focused editor, or Copy Window's own handler, answers instead of the window.</summary>
    private static readonly string[] HandledElsewhere =
    [
        "Ctrl+X", "Ctrl+C", "Ctrl+V", "Ctrl+Alt+Shift+C",                   // clipboard; WindowCaptureShortcut
        "Ctrl+A", "Ctrl+D", "Ctrl+G", "Ctrl+Shift+G",                       // the 3D editor
        "Ctrl+OemCloseBrackets", "Ctrl+OemOpenBrackets",                    // push into / pop out, per editor
    ];

    [Fact]
    public void EveryCtrlShortcutInTheWindowMenu_HasAKeyBinding()
    {
        string window = RepoFile("src/Ui/Views/WorkspaceWindow.axaml");
        var bound = Regex.Matches(window, "<KeyBinding Gesture=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToHashSet();
        var shown = Regex.Matches(window, "\\bInputGesture=\"(Ctrl\\+[^\"]+)\"").Select(m => m.Groups[1].Value).ToHashSet();

        Assert.Contains("Ctrl+D0", shown);
        Assert.Empty(shown.Except(bound).Except(HandledElsewhere));
        Assert.Contains("Ctrl+NumPad0", bound);
    }

    /// <summary>A torn-off document window has none of the shell's bindings, so it adds its own.</summary>
    [Fact]
    public void ATornOffDocumentWindow_BindsZoomToFit()
    {
        string vm = RepoFile("src/Ui/ViewModels/WorkspaceViewModel.cs");
        string wire = vm[vm.IndexOf("private void WireWindowUndo(", System.StringComparison.Ordinal)..];
        Assert.Matches(@"Key\.D0, Key\.NumPad0[\s\S]{0,300}KeyModifiers\.Control\), Command = ZoomToFitCommand", wire);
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
