using System.Text.Json.Nodes;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.PCells;

namespace CircuitRF.Design.Plugins;

public sealed partial class PluginHostServices
{
    /// <summary>What circuitRF's part generators draw: each part's bounding box and pins in a technology, so that a plugin that
    /// plans an area plans it on the artwork a placed part gets and not on a formula of its own. Nothing is written.</summary>
    private JsonObject Outline(JsonObject call)
    {
        if (Text(call, "technology") is not { } text) return Error("outline names its technology, as a technology parameter's ref.");
        if (PluginTechnologies.Load(text, workspaceDir).Tech is not { } tech) return Error($"{text} is not a technology circuitRF can read.");
        if (call["parts"] is not JsonArray { Count: > 0 } parts) return Error("outline lists its parts: [{part, params}].");
        const double m = 1e-6 / LayoutUnits.DefaultDbuPerMicron;
        var found = new JsonArray();
        foreach (var node in parts)
        {
            if (node is not JsonObject part || Text(part, "part") is not { } id) return Error("Each of outline's parts names its part.");
            // a part the technology draws with a cell of its own, as Update Layout from Schematic does
            string draws = tech.PartLayouts?.GetValueOrDefault(id) ?? id;
            if (!PCellRegistry.TryGet(draws, out var generate)) return Error($"{id} is not a part with a layout.");
            var values = new Dictionary<string, PCellValue>(PCellRegistry.DeclaredDefaults(draws) ?? new Dictionary<string, PCellValue>(), StringComparer.Ordinal);
            foreach (var (key, v) in part["params"] as JsonObject ?? [])
            {
                if (Text(part["params"]!.AsObject(), key) is { } s) values[key] = PCellValue.Text(s);
                else if (PluginValueFormat.TryNumber(v, out double d))
                    values[key] = values.TryGetValue(key, out var was) && was.Kind == PCellValueKind.Int ? PCellValue.Int((long)Math.Round(d)) : PCellValue.Real(d);
                else return Error($"{id}'s {key} is a number in base SI, or a text.");
            }
            var drawn = generate(values, tech, Text(part, "layer") is { } layer ? new PCellLayerSelection(layer, null) : PCellLayerSelection.Default);
            var box = drawn.Shapes.Select(LayoutGeometry.BboxOf).Aggregate((a, b) => a.Union(b));
            found.Add(new JsonObject
            {
                ["part"] = id, ["x1"] = box.MinX * m, ["y1"] = box.MinY * m, ["x2"] = box.MaxX * m, ["y2"] = box.MaxY * m,
                ["pins"] = new JsonArray([.. drawn.Pins.Select(p => (JsonNode)new JsonObject
                    { ["name"] = p.Name, ["x"] = p.X * m, ["y"] = p.Y * m, ["width"] = p.WidthDbu * m, ["direction"] = p.OutwardDirectionDeg,
                      ["layer"] = tech.Layers.FirstOrDefault(l => l.Key == p.Layer)?.Name })]),
                ["notes"] = new JsonArray([.. (drawn.Diagnostics ?? []).Select(n => (JsonNode)JsonValue.Create(n)!)]),
            });
        }
        return new JsonObject { ["parts"] = found };
    }
}
