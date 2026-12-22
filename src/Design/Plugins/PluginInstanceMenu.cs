namespace CircuitRF.Design.Plugins;

/// <summary>What a row of the instance menu does when chosen.</summary>
public enum PluginInstanceItemKind
{
    /// <summary>Run the plugin on the instance.</summary>
    Run,
    /// <summary>A vetted plugin that is not installed: the row is disabled and carries the way to get it.</summary>
    NeedsInstall,
    /// <summary>Open Settings ▸ Plugins at the vetted entry <see cref="PluginInstanceItem.IndexId"/>.</summary>
    Manage,
}

/// <summary>One row the schematic's instance menu shows after circuitRF's own (brief S2L-1 R-s2l1-3, R-s2l1-4).</summary>
public sealed record PluginInstanceItem(
    PluginInstanceItemKind Kind, string Header, bool Enabled, string? Tooltip, PluginEntry? Plugin = null, string? IndexId = null);

/// <summary>
/// The rows a right-click on an instance of <paramref name="componentType"/> adds to its menu: one per installed plugin claiming the
/// type, by its <c>label</c> (with the plugin's name too when more than one claims it); and, for a type no installed plugin claims
/// but a vetted entry does, that offer disabled with how to get it and a last row that opens Settings ▸ Plugins there. No plugin
/// and no entry is no rows at all. Pure: the caller reads the installed plugins, the vetted list and the instance's check.
/// </summary>
public static class PluginInstanceMenu
{
    /// <summary>The tooltip of a vetted entry's disabled row: <c>Install the snp2le plugin to convert to lumped elements</c>, the label
    /// lower-cased and without its ellipsis.</summary>
    public static string InstallTip(string pluginName, string label)
        => $"Install the {pluginName} plugin to {label.Trim().TrimEnd('…', '.').Trim().ToLowerInvariant()}";

    /// <param name="refusal">circuitRF's own reason the instance may not be given to a plugin (<see cref="PluginInstanceTarget"/>), or
    /// null. It disables every Run row, as its tooltip.</param>
    /// <param name="unavailable">Why an installed plugin cannot run here (dimmed in Tools ▸ Plugins), or null.</param>
    public static IReadOnlyList<PluginInstanceItem> Items(
        string componentType, IReadOnlyList<PluginEntry> installed, PluginIndex index, string? refusal,
        Func<PluginEntry, string?>? unavailable = null)
    {
        var claims = new List<(PluginEntry Entry, PluginInstanceContext Context)>();
        foreach (var e in installed)
            if (e.Manifest is { } m)
                foreach (var c in m.InstanceContexts)
                    if (c.Claims(componentType)) claims.Add((e, c));

        var rows = new List<PluginInstanceItem>();
        if (claims.Count > 0)
        {
            int plugins = claims.Select(c => c.Entry.Manifest!.Id).Distinct(StringComparer.Ordinal).Count();
            foreach (var (entry, context) in claims)
            {
                string? why = refusal ?? (unavailable?.Invoke(entry) is { } u ? $"{entry.DisplayName} {u}." : null);
                string header = plugins == 1 ? context.Label : $"{context.Label} — {entry.DisplayName}";
                rows.Add(new PluginInstanceItem(PluginInstanceItemKind.Run, header, why is null, why ?? entry.Manifest!.Summary ?? entry.DisplayName, entry));
            }
            return rows;
        }

        var installedIds = installed.Where(e => e.Manifest is not null).Select(e => e.Manifest!.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var listed in index.Plugins)
        {
            if (installedIds.Contains(listed.Id)) continue;
            foreach (var context in listed.Contexts.Where(c => c.Claims(componentType)))
            {
                rows.Add(new PluginInstanceItem(PluginInstanceItemKind.NeedsInstall, context.Label, false, InstallTip(listed.Name, context.Label), IndexId: listed.Id));
                rows.Add(new PluginInstanceItem(PluginInstanceItemKind.Manage, $"Get {listed.Name}…", true,
                    "Settings ▸ Plugins, at this plugin.", IndexId: listed.Id));
            }
        }
        return rows;
    }
}
