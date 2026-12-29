using System.Linq;
using System.Text.Json;
using CircuitRF.Design.Plugins;
using CircuitRF.Ui.Theming;
using CircuitRF.Ui.Views.Dialogs;
using Xunit;

namespace CircuitRF.Ui.Tests.Plugins;

/// <summary>Settings ▸ On Launch ▸ Action lists the installed plugins, and a chosen one that is gone is still shown as the choice.</summary>
public sealed class LaunchPluginTests
{
    private static PluginEntry[] Examples() =>
        [.. System.IO.Directory.GetDirectories(PluginTestKit.ExamplesRoot)
            .Where(d => System.IO.File.Exists(System.IO.Path.Combine(d, "plugin.json")))
            .Select(d => PluginCatalog.Read(d, PluginSource.Linked))];

    [Fact]
    public void TheList_EndsWithThePluginsThatHaveAPanelOrAWindow()
    {
        var examples = Examples();
        var rows = SettingsView.LaunchChoices(examples, null);

        Assert.Equal(SettingsView.LaunchActionRows.Select(r => r.Label), rows.Take(SettingsView.LaunchActionRows.Length).Select(r => r.Label));
        var plugins = rows.Skip(SettingsView.LaunchActionRows.Length).ToList();
        Assert.NotEmpty(plugins);
        Assert.All(plugins, p => Assert.Equal(LaunchAction.Plugin, p.Action));
        Assert.All(plugins, p => Assert.NotEqual(PluginKind.Action, examples.First(e => e.Manifest?.Id == p.PluginId).Manifest!.Kind));
        // The one already chosen is not listed twice.
        Assert.Equal(rows, SettingsView.LaunchChoices(examples, plugins[0].PluginId));
    }

    [Fact]
    public void AChosenPlugin_ThatIsUninstalled_KeepsItsLine()
    {
        var last = SettingsView.LaunchChoices([], "example.gone")[^1];
        Assert.Equal(new SettingsView.LaunchChoice("example.gone (not installed)", LaunchAction.Plugin, "example.gone"), last);
    }

    [Fact]
    public void TheChoice_IsSavedByPluginId()
    {
        string json = JsonSerializer.Serialize(new AppPreferences { LaunchAction = LaunchAction.Plugin, LaunchPlugin = "example.one" });
        var back = JsonSerializer.Deserialize<AppPreferences>(json)!;
        Assert.Equal((LaunchAction.Plugin, "example.one"), (back.LaunchAction!.Value, back.LaunchPlugin));
        Assert.DoesNotContain("launch_plugin", JsonSerializer.Serialize(new AppPreferences()));
    }
}
