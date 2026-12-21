using System.Text.Json.Nodes;
using CircuitRF.Design.Plugins;

namespace CircuitRF.Ui.Plugins;

/// <summary>What a schematic's instance menu asks of the workspace that holds it (brief S2L-1): start a plugin on an instance, and open
/// Settings ▸ Plugins on a listed plugin. The workspace owns permission, the session and the window; the menu owns neither.</summary>
public interface IPluginInstanceHost
{
    /// <summary>Opens <paramref name="entry"/> as Tools ▸ Plugins does, with <paramref name="context"/> as <c>hello.context</c>.</summary>
    void OpenPluginOnInstance(PluginEntry entry, JsonObject context);

    /// <summary>Settings ▸ Plugins, on the vetted entry <paramref name="pluginId"/>.</summary>
    void OpenPluginSettingsAt(string pluginId);
}
