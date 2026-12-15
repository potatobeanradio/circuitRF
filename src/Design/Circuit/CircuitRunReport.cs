using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using RfCore.Data;

namespace CircuitRF.Design.Circuit;

/// <summary>
/// brief-em3d-146 R-em3d146-1 — what a run says beside its cubes, as <c>circuitrf simulate --json</c> writes it and a window that
/// sent the run to another computer reads it: with the result file, it is the <see cref="RunResult"/> Simulate would have had here.
/// </summary>
public sealed record CircuitRunReport
{
    public RunStatus Status { get; init; }
    public string Message { get; init; } = "";
    public string Summary { get; init; } = "";
    /// <summary>The analyses that produced results, in run order: the result file's groups.</summary>
    public IReadOnlyList<string> Results { get; init; } = [];
    public IReadOnlyList<string> Lines { get; init; } = [];
    public IReadOnlyList<string> Notes { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public IReadOnlyList<string> Errors { get; init; } = [];
    public IReadOnlyList<AnalysisConvergence> Convergence { get; init; } = [];
    public IReadOnlyList<FieldsArtifact> Fields { get; init; } = [];
    public IReadOnlyList<PlainSnpFieldsBlock> PlainSnpFieldsBlocks { get; init; } = [];
    public IReadOnlyList<RunFileWriter> FileWriters { get; init; } = [];

    private static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter() }, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public static CircuitRunReport Of(RunPlan plan, RunResult r) => new()
    {
        Status = r.Status, Message = r.StatusMessage, Summary = r.Summary, Results = [.. r.Results.Select(x => x.Name)], Lines = plan.Lines,
        Notes = r.Notes, Warnings = r.Warnings, Errors = r.Errors, Convergence = r.Convergence, Fields = r.Fields,
        PlainSnpFieldsBlocks = r.PlainSnpFieldsBlocks, FileWriters = r.FileWriters,
    };

    public JsonObject ToJson() => (JsonObject)JsonSerializer.SerializeToNode(this, Json)!;

    public static CircuitRunReport? From(JsonNode? json)
    {
        try { return json?.Deserialize<CircuitRunReport>(Json); }
        catch (JsonException) { return null; }
    }

    /// <summary>The run's result, its cubes read back from <paramref name="grouped"/>. Every text and path goes through
    /// <paramref name="here"/>, which turns another computer's paths into this one's.</summary>
    public RunResult ToResult(DataSet? grouped, Func<string, string>? here = null)
    {
        string T(string s) => here is null ? s : here(s);
        var results = new List<AnalysisResult>();
        foreach (string name in Results)
        {
            if (grouped is null || !grouped.ContainsGroup(name)) continue;
            var own = new DataSet();
            foreach (var (cube, value) in grouped.CubesIn(name)) own.Add(cube, value);
            results.Add(new(name, own));
        }
        return new(Status, T(Message), results, [.. Warnings.Select(T)], grouped, [.. Notes.Select(T)],
                   [.. Convergence.Select(c => c with { Detail = c.Detail is null ? null : T(c.Detail) })], null,
                   [.. Fields.Select(f => f with { C3dPath = f.C3dPath is null ? null : T(f.C3dPath), Folder = T(f.Folder) })])
        {
            Errors = [.. Errors.Select(T)], Summary = T(Summary),
            PlainSnpFieldsBlocks = [.. PlainSnpFieldsBlocks.Select(b => b with { SnpPath = T(b.SnpPath) })],
            FileWriters = [.. FileWriters.Select(w => new RunFileWriter(T(w.Error), T(w.Sentence), T(w.DocumentPath)))],
        };
    }
}
