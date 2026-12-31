using System.Text.Json.Nodes;

namespace CircuitRF.Design.Plugins;

public sealed partial class PluginHostServices
{
    /// <summary>A cell's layout compared with its schematic by the <c>lvs</c> verb: its errors, warnings and waived findings, and how many of each kind.</summary>
    private JsonObject Lvs(JsonObject call, CancellationToken ct)
    {
        if (verbs is null) return Error("This circuitRF cannot compare a layout for a plugin here.");
        if (Text(call, "path") is not { } named || Document(named) is not { } cell) return Error("lvs names a cell folder of the workspace as path.");
        var run = verbs.Run(["lvs", cell], null, ct);
        // a verb that found errors exits 1 and has its result all the same
        if (((run.Document?["result"]?["lvs"] ?? run.Document?["result"])?["cells"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault() is not { } found || (bool?)found["compared"] != true)
            return Error(Diagnostics(run.Document).OfType<JsonObject>().Select(m => Text(m, "text")).FirstOrDefault(t => t is not null) ?? $"{Path.GetFileName(cell)} has no schematic and layout to compare.");
        JsonObject Kinds(string severity) => new((found["findings"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(f => (bool?)f["waived"] != true && (string?)f["severity"] == severity).GroupBy(f => (string?)f["id"] ?? "")
            .Select(g => KeyValuePair.Create(g.Key, (JsonNode?)g.Count())));
        return new JsonObject
        {
            ["errors"] = (int)found["errors"]!, ["warnings"] = (int)found["warnings"]!, ["waived"] = (int)found["waived"]!,
            ["errorKinds"] = Kinds("error"), ["warningKinds"] = Kinds("warning"),
        };
    }
}
