using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CircuitRF.Render.DataDisplay;

/// <summary>
/// What a person changed on a plot something else draws again, a plugin's (its legend, a label, a colour, a scale), as the difference between the plot's
/// configuration when it was drawn and now, so the next one can be drawn with the same changes. It reads the
/// configuration a Data Display saves, so anything Plot Properties can change is kept with no list of settings here.
/// </summary>
public static class PlotEdits
{
    /// <summary>What is not the person's to keep: where the panel puts the plot, its window (kept by its own rule), and the
    /// markers, which are carried over themselves.</summary>
    private static readonly string[] NotEdits =
        [nameof(PlotContainerConfig.Left), nameof(PlotContainerConfig.Top), nameof(PlotContainerConfig.Width), nameof(PlotContainerConfig.Height),
         nameof(PlotContainerConfig.ZIndex), nameof(PlotContainerConfig.Axes)];

    public static JsonNode Of(PlotContainerConfig plot)
    {
        var node = JsonSerializer.SerializeToNode(plot, DataDisplayJson.Options)!.AsObject();
        foreach (string key in NotEdits) node.Remove(key);
        if (node[nameof(PlotContainerConfig.Traces)] is JsonArray traces)
            foreach (var t in traces.OfType<JsonObject>()) t.Remove(nameof(TraceConfig.Markers));
        return node;
    }

    /// <summary><paramref name="drawn"/>, the plugin's new plot, with what changed from <paramref name="was"/> to <paramref name="now"/>.</summary>
    public static PlotContainerConfig Apply(PlotContainerConfig drawn, JsonNode was, JsonNode now)
        => Merge(JsonSerializer.SerializeToNode(drawn, DataDisplayJson.Options), was, now)!.Deserialize<PlotContainerConfig>(DataDisplayJson.Options)!;

    private static JsonNode? Merge(JsonNode? drawn, JsonNode? was, JsonNode? now)
    {
        if (JsonNode.DeepEquals(was, now)) return drawn?.DeepClone();
        if (now is JsonObject n && was is JsonObject w && drawn is JsonObject d)
        {
            var merged = new JsonObject();
            foreach (string key in d.Select(p => p.Key).Union(n.Select(p => p.Key)))
            {
                bool changed = !JsonNode.DeepEquals(w[key], n[key]);
                if (changed && !n.ContainsKey(key)) continue;        // back to its default, which is not written
                if (changed || d.ContainsKey(key)) merged[key] = Merge(d[key], w[key], n[key]);
            }
            return merged;
        }
        if (now is JsonArray na && was is JsonArray wa && drawn is JsonArray da && da.Any(x => x is JsonObject))
            // the traces, one by one; a list the person made longer or shorter is the plugin's again
            return na.Count != wa.Count || da.Count != wa.Count ? da.DeepClone()
                 : new JsonArray([.. da.Select((x, i) => Merge(x, wa[i], na[i]))]);
        return now?.DeepClone();
    }
}
