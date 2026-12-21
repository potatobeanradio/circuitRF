using System.Text.Json.Nodes;
using CircuitRF.Design.Em3d;
using CircuitRF.Design.Remote;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.Workspace;
using CircuitRF.Engine;
using RfCore.Data;
using RfCore.Export;

namespace CircuitRF.Design.Circuit;

/// <summary>What of a circuit is run on a host.</summary>
/// <param name="NetlistPath">Where the netlist is, or would be: the workspace's folder for a schematic's.</param>
/// <param name="NetlistText">The netlist as it is now; null: the file's.</param>
/// <param name="SourcePath">The schematic it was extracted from.</param>
public sealed record HostCircuit(string NetlistPath, string? NetlistText, string? SourcePath)
{
    public IReadOnlyList<string> Analyses { get; init; } = [];
    public IReadOnlyList<(string Name, string Expr)> Sets { get; init; } = [];
    public bool? Em { get; init; }
    public int? EmMaxSolves { get; init; }

    /// <summary>What the messages call it.</summary>
    public string Title { get; init; } = "";

    /// <summary>For a run collected later: the workspace that takes it up, and what its results file is called.</summary>
    public string? WorkspaceCws { get; init; }
    public string ResultsKey { get; init; } = "";
    public string? ResultsFile { get; init; }

    /// <summary>simulate, optimize or yield: a design has one run of each on a host at a time.</summary>
    public string Verb { get; init; } = "simulate";

    /// <summary>The run's name in its own record: the document it is of.</summary>
    public string Key => (SourcePath ?? NetlistPath) + "." + Verb;
}

/// <summary>
/// brief-em3d-146 M1 — <see cref="CircuitEvaluation.Execute(RunPlan, RunControl?, Action{string}?)"/> on another computer: the same
/// result, from that computer's own <c>circuitrf simulate</c>. What the run wrote beside its cubes is put where a run here would
/// have put it; the cubes are the caller's to write, as they are after a run here.
/// </summary>
public static class HostCircuitRun
{
    /// <summary>The files the run reads.</summary>
    /// <param name="em">Some analysis runs by EM: its layouts, technology and EM views are read too.</param>
    public static RunInputs Inputs(HostCircuit what, bool em, string rid, IEnumerable<string>? more = null)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(what.NetlistPath))!;
        var also = new List<string>(more ?? []);
        // A netlist written by hand may leave its technology to the workspace it lies in; an extracted one has every value in it.
        if (em || what.NetlistText is null)
        {
            var bench = em ? null : PreparedCircuit.FromFile(what.NetlistPath, dir).Tb;
            if (SchematicTechnology.Resolve(dir, bench?.Technology) is { Error: null, Path: { } tech }) also.Add(tech);
        }
        if (em && what.SourcePath is { } source && File.Exists(source))
        {
            also.Add(source);
            // <cell>/schematic/<cell>.csch
            if (Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(source))) is { } cell && File.Exists(Path.Combine(cell, ".ccell"))) also.Add(cell);
        }
        return RunInputs.Of(what.NetlistPath, what.NetlistText, also, rid, workspace: WorkspaceRootFinder.WorkspaceDirOf(dir) ?? dir);
    }

    /// <summary>The run, or null when the user, asked, would rather have it here.</summary>
    /// <param name="plan">The run as it was planned here: what it would need, and whether it solves EM.</param>
    public static RunResult? Execute(RemoteRunRequest request, HostCircuit what, RunPlan? plan, RunControl? control)
    {
        var call = new JsonObject { ["analysis"] = "simulate", ["path"] = Path.GetFullPath(what.NetlistPath), ["output"] = HostServe.Own + "/run.npy", ["result"] = "summary" };
        if (what.Analyses.Count > 0) call["name"] = what.Analyses[0];
        if (what.Sets.Count > 0) call["set"] = new JsonArray([.. what.Sets.Select(s => (JsonNode)$"{s.Name}={s.Expr}")]);
        if (what.Em is { } em) call["em"] = em ? "on" : "off";
        if (plan?.HasEm == true && what.SourcePath is { } source && File.Exists(source)) call["source"] = Path.GetFullPath(source);
        // The solves were counted and agreed to before this.
        if (plan?.HasEm == true || what.EmMaxSolves is not null) call["emMaxSolves"] = what.EmMaxSolves ?? 100_000;
        var estimate = plan is null ? null : CircuitRunEstimate.Of(plan);
        var answer = HostServe.Run(request, new HostCall(what.Key, what.Title, "circuit", rid => Inputs(what, plan?.HasEm == true, rid), call)
        {
            Needs = "run simulate",
            // brief VCK-3 R-vck3-7: a run that names VACASK is refused before anything is sent to a host that has none
            Check = plan?.NamesVacask == true ? (session, _, _) => VacaskMissing(session) : null,
            Ask = new("circuit", Words(plan), estimate?.Points ?? 0, 1, estimate?.MemoryBytes ?? 0),
            // The host's solved EM results are its own: they are kept there by geometry, as they are here.
            Called = what.SourcePath,
            Record = r => r with
            {
                WorkspaceCws = what.WorkspaceCws, DocumentText = what.NetlistText, ResultsRoot = Path.GetDirectoryName(Path.GetFullPath(what.NetlistPath))!,
                Options = new Dictionary<string, string>(r.Options) { ["label"] = what.Title, ["results"] = what.ResultsKey, ["file"] = what.ResultsFile ?? "" },
            },
            Skip = f => ("/" + f).Contains("/em-cache/", StringComparison.Ordinal) || ("/" + f).Contains($"/{Snp2leModels.CacheFolder}/", StringComparison.Ordinal),
        }, control, control?.Token ?? CancellationToken.None);
        request.NotRun = answer is { Refusal: not null, Started: false };
        return Result(answer);
    }

    /// <summary>The sentence refusing a run that needs VACASK on <paramref name="session"/>'s host when it has none, found by the same
    /// discovery as here; null when it has one.</summary>
    public static string? VacaskMissing(CircuitRF.Design.Remote.SshSession session)
    {
        var ready = SolverDiscovery.Vacask.CheckOn(session, SolverDiscovery.CapabilitiesFor(SolverTool.Vacask));
        return ready.Proceeds ? null
            : $"Solver=vacask, and VACASK was not found on {session.Name}. {ready.Refusal} Install it there with circuitrf solver install vacask, or run this on this computer. Nothing was sent.";
    }

    /// <summary>R-em3d146-7: the result of a run sent earlier, as that run would have returned it.</summary>
    public static RunResult Collect(RemoteRunRequest request, RunControl? control)
    {
        var record = request.Collect!;
        var result = Result(HostServe.Collect(request, null, control, control?.Token ?? CancellationToken.None))!;
        string? now = null;
        if (record.DocumentText is not null)
            try { now = SchematicCircuit.CnlTextAndFilesOf(record.DocumentPath).Text; }
            catch (Exception e) when (e is IOException or InvalidOperationException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException) { }
        return record.DocumentText is null || now == record.DocumentText ? result
             : result.WithLeadingNotes([$"'{record.Title}' has changed since this run was sent on {record.Started.ToLocalTime():yyyy-MM-dd HH:mm}: the result is of the design as it was then."]);
    }

    /// <summary>What kind of run it is in the host's record of finished jobs: its analyses' types, and nothing of the design.</summary>
    private static string Words(RunPlan? plan)
        => plan is null ? "circuit" : "circuit " + string.Join(" ", plan.Kinds.Distinct().Order(StringComparer.Ordinal));

    /// <summary>The answer as a run here would have returned it, its files published. Null: the user chose this computer.</summary>
    public static RunResult? Result(HostAnswer answer)
    {
        try
        {
            if (answer.RunHere) return null;
            if (answer.Cancelled) return new(RunStatus.Cancelled, "Cancelled.", [], [.. answer.Warnings], null, [.. answer.Notes]);
            if (answer.Refusal is { } refusal) return new(RunStatus.EngineError, refusal, [], [.. answer.Warnings], null, [.. answer.Notes]);
            var report = CircuitRunReport.From(answer.Document?["result"]?["simulate"]);
            string run = HostServe.Own + "/run.npy";
            var file = answer.Files.FirstOrDefault(f => f.Name == run);
            DataSet? data = file.Copy is { } npy ? DataSetImporter.Import(npy).DataSet : null;
            if (report is null)
            {
                string said = string.Join(" ", answer.Said.Where(d => d.Severity == "error").Select(d => d.Text));
                return new(RunStatus.EngineError, said.Length > 0 ? said : "The host's circuitRF gave no account of the run.", [], [.. answer.Warnings], null, [.. answer.Notes]);
            }
            var left = new List<string>();
            (answer with { Files = [.. answer.Files.Where(f => !f.Name.StartsWith(HostServe.Own + "/", StringComparison.Ordinal))] }).Publish(left.Add);
            var result = report.ToResult(data, answer.Places.Here);
            return result.WithWarnings([.. answer.Warnings, .. left]).WithLeadingNotes(answer.Notes);
        }
        finally { answer.Clear(); }
    }
}
