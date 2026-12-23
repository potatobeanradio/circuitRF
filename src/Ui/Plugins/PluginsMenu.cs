using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using CircuitRF.Design.Plugins;

namespace CircuitRF.Ui.Plugins;

/// <summary>
/// Tools ▸ Plugins, built from the catalogue (brief-plg-1 §6) — one rule for both surfaces, the in-window menu and
/// macOS's native one, so they cannot drift. Plugins are grouped under their manifest's <c>menu</c>; one that cannot
/// run here is listed dimmed with the reason as its tooltip. Building it reads manifests only.
/// </summary>
public static class PluginsMenu
{
    public const string Empty = "No plugins installed";
    /// <summary>Every installed plugin is on the Tools menu itself.</summary>
    public const string AllInTools = "All are on the Tools menu";

    /// <summary>The last row of Tools ▸ Plugins: opens Settings ▸ Plugins (brief-plg-6 §4).</summary>
    public const string Manage = "Manage Plugins…";

    /// <summary>
    /// The catalogue as the two places show it: a plugin set to <b>Show in Tools menu</b> is on the Tools menu itself, every other in Tools ▸
    /// Plugins, and none in both.
    /// </summary>
    public static (IReadOnlyList<PluginEntry> Tools, IReadOnlyList<PluginEntry> Submenu) Split(IReadOnlyList<PluginEntry> entries, Func<string, bool> inTools)
    {
        var tools = entries.Where(e => e.Manifest?.Id is { } id && inTools(id)).ToList();
        return (tools, entries.Except(tools).ToList());
    }

    /// <summary>Puts <paramref name="entries"/> just above <paramref name="plugins"/> on its own menu, in place of what
    /// <paramref name="placed"/> holds from last time.</summary>
    public static void FillTools(ItemsControl tools, MenuItem plugins, IReadOnlyList<PluginEntry> entries, Action<PluginEntry> open, List<Control> placed)
    {
        foreach (var old in placed) tools.Items.Remove(old);
        placed.Clear();
        int at = tools.Items.IndexOf(plugins);
        foreach (var e in entries)
        {
            var item = Row(e, open);
            item.Icon = new Material.Icons.Avalonia.MaterialIcon { Kind = Material.Icons.MaterialIconKind.PuzzleOutline, Width = 16, Height = 16 };
            tools.Items.Insert(at++, item);
            placed.Add(item);
        }
    }

    /// <summary>The same on the native bar.</summary>
    public static void FillTools(NativeMenu tools, NativeMenuItem plugins, IReadOnlyList<PluginEntry> entries, Action<PluginEntry> open, List<NativeMenuItemBase> placed)
    {
        foreach (var old in placed) tools.Items.Remove(old);
        placed.Clear();
        int at = tools.Items.IndexOf(plugins);
        foreach (var e in entries)
        {
            var item = NativeRow(e, open);
            tools.Items.Insert(at++, item);
            placed.Add(item);
        }
    }

    private static MenuItem Row(PluginEntry e, Action<PluginEntry> open)
    {
        var item = new MenuItem { Header = e.DisplayName, IsEnabled = PluginHost.UnavailableReason(e) is null };
        ToolTip.SetTip(item, Tip(e));
        item.Click += (_, _) => open(e);
        return item;
    }

    private static NativeMenuItem NativeRow(PluginEntry e, Action<PluginEntry> open)
    {
        var item = new NativeMenuItem(e.DisplayName) { IsEnabled = PluginHost.UnavailableReason(e) is null, ToolTip = Tip(e) };
        item.Click += (_, _) => open(e);
        return item;
    }

    /// <summary>The rows, grouped: (group or null for the top level, entries).</summary>
    public static IReadOnlyList<(string? Group, IReadOnlyList<PluginEntry> Entries)> Groups(IReadOnlyList<PluginEntry> entries)
        => entries
            .GroupBy(e => string.IsNullOrWhiteSpace(e.Manifest?.Menu) ? null : e.Manifest!.Menu!.Trim())
            .OrderBy(g => g.Key is null ? 1 : 0).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, (IReadOnlyList<PluginEntry>)g.ToList()))
            .ToList();

    /// <summary>A <c>window</c> plugin's note: circuitRF starts it, and it draws itself (brief-plg-4 §3).</summary>
    public const string OwnWindowNote = "Opens its own window.";

    /// <summary>The tooltip a row shows: why it is dimmed, else its summary — and, for a <c>window</c> plugin, that it
    /// opens its own window.</summary>
    public static string Tip(PluginEntry e)
    {
        if (PluginHost.UnavailableReason(e) is { } why) return $"{e.DisplayName} {why}.";
        string tip = e.Manifest?.Summary ?? e.DisplayName;
        return e.Manifest?.Kind == PluginKind.Window ? $"{tip}\n{OwnWindowNote}" : tip;
    }

    /// <summary>Refills an in-window submenu. Its <c>Items</c> are replaced; the item itself is kept.</summary>
    public static void Fill(MenuItem target, IReadOnlyList<PluginEntry> entries, Action<PluginEntry> open, Action? manage = null, string empty = Empty)
    {
        target.Items.Clear();
        if (manage is not null)
        {
            // Filled first, then moved to the end, so every return below still leaves it there.
            var item = new MenuItem { Header = Manage };
            ToolTip.SetTip(item, "Install, update, allow and remove plugins — Settings ▸ Plugins.");
            item.Click += (_, _) => manage();
            FillRows(target, entries, open, empty);
            target.Items.Add(new Separator());
            target.Items.Add(item);
            return;
        }
        FillRows(target, entries, open, empty);
    }

    private static void FillRows(MenuItem target, IReadOnlyList<PluginEntry> entries, Action<PluginEntry> open, string empty)
    {
        if (entries.Count == 0) { target.Items.Add(new MenuItem { Header = empty, IsEnabled = false }); return; }

        foreach (var (group, rows) in Groups(entries))
        {
            ItemCollection into = target.Items;
            if (group is not null)
            {
                var sub = new MenuItem { Header = group };
                target.Items.Add(sub);
                into = sub.Items;
            }
            foreach (var e in rows) into.Add(Row(e, open));
        }
    }

    /// <summary>Refills a native submenu. Only its <c>Items</c> change — a window's <c>NativeMenu</c> objects are fixed
    /// for its lifetime (<c>src/Ui/CLAUDE.md</c>).</summary>
    public static void Fill(NativeMenu target, IReadOnlyList<PluginEntry> entries, Action<PluginEntry> open, Action? manage = null, string empty = Empty)
    {
        target.Items.Clear();
        FillRows(target, entries, open, empty);
        if (manage is null) return;
        var item = new NativeMenuItem(Manage);
        item.Click += (_, _) => manage();
        target.Items.Add(new NativeMenuItemSeparator());
        target.Items.Add(item);
    }

    private static void FillRows(NativeMenu target, IReadOnlyList<PluginEntry> entries, Action<PluginEntry> open, string empty)
    {
        if (entries.Count == 0) { target.Items.Add(new NativeMenuItem(empty) { IsEnabled = false }); return; }

        foreach (var (group, rows) in Groups(entries))
        {
            var into = target;
            if (group is not null)
            {
                into = new NativeMenu();
                target.Items.Add(new NativeMenuItem(group) { Menu = into });
            }
            foreach (var e in rows) into.Items.Add(NativeRow(e, open));
        }
    }
}
