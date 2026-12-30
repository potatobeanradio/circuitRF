using System.Text.Json.Nodes;
using CircuitRF.Design.Em3d;
using CircuitRF.Engine.Em3d;

namespace CircuitRF.Design.Plugins;

/// <summary>What a plugin that runs 3D EM asks beside the run itself: which solvers there are, and a picture of a result.</summary>
public sealed partial class PluginHostServices
{
    /// <summary>The 3D solvers, with whether each is installed and finds resonances, and the one the user prefers (Settings ▸ Solvers). It looks for each
    /// program and asks its version, so a plugin asks once, not at every update.</summary>
    private static JsonObject Solvers()
    {
        var installed = Em3dSolvers.Installed();
        return new JsonObject
        {
            ["solvers"] = new JsonArray([.. Em3dSolvers.All.Select(d => (JsonNode)new JsonObject
            {
                ["name"] = d.DisplayName, ["key"] = d.Spelling, ["installed"] = installed[d.Id], ["eigenmode"] = d.Capabilities.Problems.Contains(Em3dProblemType.Eigenmode),
            })]),
            ["preferred"] = Em3dSolvers.Preferred?.Invoke() is { } id ? Em3dSolvers.Get(id).Spelling : null,
        };
    }

    /// <summary>A document drawn by the <c>render</c> verb into the staging folder: <c>path</c>, <c>options</c> (its own, without <c>-o</c>) and <c>name</c>, a
    /// file name ending in .png or .svg.</summary>
    private JsonObject Picture(JsonObject call, CancellationToken ct)
    {
        if (verbs is null) return Error("This circuitRF cannot draw for a plugin here.");
        if (Text(call, "path") is not { } named || Document(named) is not { } path) return Error("picture names a document of the workspace or the staging folder as path.");
        if (Text(call, "name") is not { } name || Path.GetFileName(name) != name || Path.GetExtension(name) is not (".png" or ".svg")) return Error("picture's name is a file name ending in .png or .svg.");
        var options = (call["options"] as JsonArray ?? []).Select(o => (string?)o ?? "").ToList();
        if (options.Any(o => o is "-o" or "--output")) return Error("Leave out -o: the picture goes in the staging folder.");
        string file = Path.Combine(stagingDir, name);
        var run = verbs.Run(["render", path, .. options, "-o", file], null, ct);
        var messages = Diagnostics(run.Document);
        if (run.ExitCode == 0) return new JsonObject { ["picture"] = name, ["messages"] = messages };
        return Error(messages.OfType<JsonObject>().OrderByDescending(m => Text(m, "severity") == "error").Select(m => Text(m, "text")).FirstOrDefault(t => t is not null)
                     ?? $"circuitRF render failed (exit code {run.ExitCode}).", messages);
    }
}
