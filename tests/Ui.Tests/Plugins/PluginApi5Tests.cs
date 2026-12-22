using System.Text.Json.Nodes;
using Avalonia;
using CircuitRF.Design.Plugins;
using CircuitRF.Design.Workspace;
using CircuitRF.Ui.Plugins;
using Xunit;

namespace CircuitRF.Ui.Tests.Plugins;

/// <summary>What apiVersion 5 added, where a plugin's menu item is listed, and the size its window opens at.</summary>
public sealed class PluginApi5Tests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("crf-api5-").FullName;
    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* best effort */ } }

    [Fact]
    public void APluginIsOnTheToolsMenuOrInItsSubmenu_NeverBoth()
    {
        var hello = PluginTestKit.Example("hello");
        var (tools, sub) = PluginsMenu.Split([hello], _ => false);
        Assert.Empty(tools);
        Assert.Equal([hello], sub);
        (tools, sub) = PluginsMenu.Split([hello], id => id == hello.Manifest!.Id);
        Assert.Equal([hello], tools);
        Assert.Empty(sub);
    }

    [Theory]
    [InlineData(1600, 1000, true)]    // inside the workspace window
    [InlineData(700, 500, false)]     // which is too small to work in: the panel keeps a comfortable size
    public void APanelOpensInsideTheWorkspaceWindow_ButNotTooSmall(double width, double height, bool inside)
    {
        var size = PluginWindow.OpenSize(new Size(1900, 1200), new Size(width, height), new Size(2560, 1400), 900);
        Assert.Equal(inside, size.Width < width && size.Height < height);
        Assert.True(size is { Width: >= 1000, Height: >= 650 }, size.ToString());
    }

    /// <summary>A technology the workspace does not have is copied into its tech folder, once.</summary>
    [Fact]
    public void ATechnologyFromElsewhereIsBroughtIntoTheWorkspace()
    {
        string ws = Path.Combine(_root, "ws"), other = Path.Combine(_root, "die.ctech");
        Directory.CreateDirectory(ws);
        WorkspacePersistence.SaveToFile(Path.Combine(ws, ".cws"), new CwsFile());
        CircuitRF.Design.Layout.TechPersistence.SaveToFile(other, ShippedTechnologies.Load("mmic-GaAs_2LM_100um"));
        Assert.Contains("mmic-GaAs_2LM_100um", PluginTechnologies.Choices(ws));
        foreach (string text in new[] { other, other, "pcb-2layer_RO4350B_20mil_1oz" })
        {
            var (path, refusal) = PluginTechnologies.Bring(text, null, ws);
            Assert.Null(refusal);
            Assert.Equal(Path.Combine(ws, "tech"), Path.GetDirectoryName(path));
        }
        Assert.Equal(2, Directory.GetFiles(Path.Combine(ws, "tech"), "*.ctech").Length);
        Assert.Contains("nowhere", PluginTechnologies.Bring("nowhere", null, ws).Refusal);
    }

    [Fact]
    public void Ports3dIsWaveOrWall()
    {
        Assert.Equal(CircuitRF.Engine.Em3d.Em3dPortKind.Wall, PlacedDerive.Parse(JsonNode.Parse("""{"wiresIn":"PKG1","view3d":true,"ports3d":"wall"}"""), out var ok)!.Ports3d);
        Assert.Null(ok);
        Assert.Null(PlacedDerive.Parse(JsonNode.Parse("""{"ports3d":"coax"}"""), out var why));
        Assert.Contains("wave", why);
    }
}
