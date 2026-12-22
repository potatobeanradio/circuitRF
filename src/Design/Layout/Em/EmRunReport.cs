// brief-em3d-146 M2 — what an EM run returned and its result files do not say, for the computer that asked for it. The numbers are in
// the files; this is the status, the sentences, which file is which, and what the panel draws over the artwork.

using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using CircuitRF.Diagnostics;
using CircuitRF.Design.Remote;
using CircuitRF.Engine.Mom;
using RfCore.Data;
using RfCore.Export;

namespace CircuitRF.Design.Layout.Em;

internal sealed record EmRunReport
{
    /// <summary>Beside the run's files, below <see cref="HostServe.Own"/>.</summary>
    internal const string FileName = HostServe.Own + "/em.json", PicturesFileName = HostServe.Own + "/em-drawn.json";

    public EmRunStatus Status { get; init; }
    public EmAnalysisKind Kind { get; init; }
    public string KernelName { get; init; } = "";
    public string? Error { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public IReadOnlyList<string> Notes { get; init; } = [];
    public IReadOnlyList<string> Errors { get; init; } = [];
    public string? NpyPath { get; init; }
    public string? SnpPath { get; init; }
    public string? RecordPath { get; init; }
    public int? SolvedPoints { get; init; }
    public IReadOnlyList<EmRunOutput>? Outputs { get; init; }
    public EmCoSimResult? CoSim { get; init; }
    public IReadOnlyList<EmCoSimPort>? Ports { get; init; }
    public IReadOnlyList<EmCoSimPart>? Portless { get; init; }

    /// <summary>What is drawn over the artwork. Kept in a file of its own: without it the result is whole.</summary>
    private sealed record Drawn(PlanarMeshReport? Mesh, PlanarCurrentDensityMap? Current, IReadOnlyList<PlanarPortResolution>? Ports, EmMeshReport? CrossSection);

    private sealed class ComplexJson : JsonConverter<Complex>
    {
        public override Complex Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            var v = JsonSerializer.Deserialize<double[]>(ref reader, options)!;
            return new(v[0], v[1]);
        }
        public override void Write(Utf8JsonWriter writer, Complex value, JsonSerializerOptions options)
            => JsonSerializer.Serialize(writer, new[] { value.Real, value.Imaginary }, options);
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        IncludeFields = true, IgnoreReadOnlyProperties = true, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new JsonStringEnumConverter(), new ComplexJson() }, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Written by a circuitRF that was sent the run, in the folder it was started in. Nothing is written otherwise.</summary>
    public static void KeepForCaller(EmRunResult r)
    {
        if (Environment.GetEnvironmentVariable(RemoteSettings.Hosted) is not { Length: > 0 }) return;
        var report = new EmRunReport
        {
            Status = r.Status, Kind = r.Kind, KernelName = r.KernelName, Error = r.Error, Warnings = r.Warnings, Notes = r.Notes ?? [],
            Errors = r.Errors ?? [], NpyPath = r.NpyPath, SnpPath = r.SnpPath, RecordPath = r.RecordPath, Outputs = r.Outputs, CoSim = r.CoSim, SolvedPoints = r.SolvedPoints,
            Ports = r.ResultPorts is null ? null : [.. r.ResultPorts], Portless = (r.ResultPorts as EmCoSimPortList)?.Portless,
        };
        Directory.CreateDirectory(HostServe.Own);
        File.WriteAllText(FileName, JsonSerializer.Serialize(report, Json));
        if (r.PlanarMesh is null && r.CurrentDensity is null && r.PlanarPorts is null && r.MeshReport is null) return;
        try { File.WriteAllText(PicturesFileName, JsonSerializer.Serialize(new Drawn(r.PlanarMesh, r.CurrentDensity, r.PlanarPorts, r.MeshReport), Json)); }
        catch (Exception e) when (e is NotSupportedException or JsonException or InvalidOperationException) { File.Delete(PicturesFileName); }
    }

    /// <summary>The report that came back, with this computer's paths in it. An older circuitRF writes none: what it says in its answer is
    /// read instead.</summary>
    public static EmRunReport Of(HostAnswer answer)
    {
        if (answer.Files.FirstOrDefault(f => f.Name == FileName).Copy is { } copy)
            try { return JsonNode.Parse(File.ReadAllText(copy)) is { } node && Here(node, answer.Places).Deserialize<EmRunReport>(Json) is { } report ? report : Spoken(answer); }
            catch (JsonException) { }
        return Spoken(answer);
    }

    private static EmRunReport Spoken(HostAnswer answer)
    {
        string Last(string severity) => answer.Said.LastOrDefault(d => d.Severity == severity).Text ?? "";
        IReadOnlyList<string> All(string severity) => [.. answer.Said.Where(d => d.Severity == severity).Select(d => d.Text)];
        var outputs = (answer.Document?["outputs"] as JsonArray ?? [])
            .Select(o => new EmRunOutput((string?)o?["kind"] ?? "", answer.Places.Here((string?)o?["path"] ?? ""))).ToList();
        string? One(string kind) => outputs.Where(o => o.Kind == kind).Select(o => o.Path).LastOrDefault();
        bool ok = answer.ExitCode == 0;
        return new()
        {
            Status = ok ? EmRunStatus.Ok : answer.ExitCode == 130 ? EmRunStatus.Cancelled : EmRunStatus.EngineError, Error = ok ? null : Last("error"),
            Warnings = All("warning"), Notes = All("info"), Errors = ok ? All("error") : [],
            NpyPath = One("npy"), SnpPath = One("touchstone"), RecordPath = One("record"), Outputs = outputs.Count(o => o.Kind == "npy") > 1 ? outputs : null,
        };
    }

    internal static JsonNode Here(JsonNode node, RunPlaces places) => node switch
    {
        JsonObject o => new JsonObject(o.Select(p => KeyValuePair.Create(p.Key, p.Value is null ? null : Here(p.Value, places)))),
        JsonArray a => new JsonArray([.. a.Select(i => i is null ? null : Here(i, places))]),
        JsonValue v when v.TryGetValue(out string? s) => places.Here(s),
        _ => node.DeepClone(),
    };

    /// <summary>The result a run here would have returned, once its files are where they belong.</summary>
    public EmRunResult ToResult(HostAnswer answer)
    {
        Drawn? drawn = null;
        if (answer.Files.FirstOrDefault(f => f.Name == PicturesFileName).Copy is { } copy && File.Exists(copy))
            try { drawn = JsonSerializer.Deserialize<Drawn>(File.ReadAllText(copy), Json); }
            catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException or ArgumentException) { }
        Diagnostic? d = Status == EmRunStatus.Ok ? null : Status == EmRunStatus.Cancelled ? EmDiagnostics.Cancelled() : EmDiagnostics.Forwarded("remote-host", Error ?? "");
        string? npy = NpyPath ?? Outputs?.FirstOrDefault(o => o.Kind == "npy")?.Path;
        DataSet? data = Status == EmRunStatus.Ok && npy is not null && File.Exists(npy) ? DataSetImporter.Import(npy).DataSet : null;
        return new(Status, data, null, drawn?.CrossSection, NpyPath, SnpPath, d?.Render(), [.. answer.Warnings, .. Warnings.Except(answer.Warnings)], Kind, KernelName, drawn?.Mesh, null,
                   [.. answer.Notes, .. Notes], Errors, drawn?.Current, drawn?.Ports, d, Outputs)
        {
            CoSim = CoSim, SolvedPoints = SolvedPoints, RecordPath = RecordPath, ResultPorts = Ports is null ? null : Portless is { } p ? new EmCoSimPortList(Ports, p) : Ports,
        };
    }
}
