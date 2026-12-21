using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using CircuitRF.Design.Plugins;

namespace CircuitRF.Ui.Plugins;

/// <summary>The controls of <see cref="PluginInstanceMenu"/>'s rows (brief S2L-1): a separator, then one menu item each. The schematic's instance
/// menu adds them, and <c>tools/UiSnapshot</c> draws the same ones, so the picture is the menu's own.</summary>
public static class PluginInstanceRows
{
    public static IReadOnlyList<Control> Create(IReadOnlyList<PluginInstanceItem> rows, Action<PluginEntry> run, Action<string> manage)
    {
        if (rows.Count == 0) return [];
        var controls = new List<Control> { new Separator() };
        foreach (var row in rows)
        {
            var item = new MenuItem { Header = row.Header, IsEnabled = row.Enabled };
            if (row.Tooltip is not null) { ToolTip.SetTip(item, row.Tooltip); ToolTip.SetShowOnDisabled(item, true); }
            var r = row;
            if (row.Kind == PluginInstanceItemKind.Run && row.Enabled) item.Click += (_, _) => run(r.Plugin!);
            else if (row.Kind == PluginInstanceItemKind.Manage) item.Click += (_, _) => manage(r.IndexId!);
            controls.Add(item);
        }
        return controls;
    }
}
