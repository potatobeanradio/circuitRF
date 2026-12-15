// brief-em3d-145 R-em3d145-15 — a 3D EM run on a host, taken up again from this computer's record of it: the run's own steps are
// repeated on the inputs as they were sent, so the mesh is reused, the solve is joined, and everything after it is as ever.

using System.Globalization;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Remote;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.ThreeD;
using CircuitRF.Engine;

namespace CircuitRF.Design.Em3d;

public static class Em3dCollect
{
    private static Dictionary<string, string> Options(RemoteRunRecord r, string kind, EmRunTarget target, PalaceDevice device, EmergeDevice emerge, int? maxCores)
        => new(r.Options)
        {
            ["kind"] = kind, ["device"] = device.ToString(), ["emerge"] = emerge.ToString(), ["cores"] = maxCores?.ToString(CultureInfo.InvariantCulture) ?? "",
            ["setupPath"] = target.SetupPath ?? "", ["embedded"] = target.EmbeddedSetup ?? "", ["touchstone"] = target.TouchstoneDestination ?? "",
            ["record"] = target.KeepRecord ? "1" : "", ["cosim"] = target.WriteCoSim ? "1" : "",
        };

    internal static RemoteRunRecord KeepDocument(RemoteRunRecord r, EmSetup setup, C3dDocument document, string path, string? cws, IReadOnlyList<string> read,
                                                 bool fromCem, string resultsRoot, EmRunTarget target, PalaceDevice device, EmergeDevice emerge, int? maxCores)
    {
        string text = C3dPersistence.Serialize(document);
        return (r with
        {
            DocumentPath = Path.GetFullPath(path), WorkspaceCws = cws is null ? null : Path.GetFullPath(cws), ResultsRoot = Path.GetFullPath(resultsRoot),
            SetupText = EmSetupPersistence.Serialize(setup), DocumentText = text,
            Options = Options(r, fromCem ? "c3d-cem" : "c3d", target, device, emerge, maxCores),
        }).Keep([path, .. cws is null ? [] : new[] { cws }, .. read], new Dictionary<string, string> { [path] = text });
    }

    internal static RemoteRunRecord KeepLayout(RemoteRunRecord r, EmSetup setup, EmLayoutSource source, string resultsRoot, EmRunTarget target,
                                               PalaceDevice device, EmergeDevice emerge, int? maxCores)
    {
        string path = Path.GetFullPath(source.AbsolutePath);
        string? cws = Workspace.WorkspaceRootFinder.FindAncestorCws(Path.GetDirectoryName(path));
        var (tech, _) = TechnologyResolver.ResolveForDocument(source.View.TechRef, path, cws, new TechnologyCache());
        string[] read =
        [
            path, .. cws is null ? [] : new[] { cws }, .. tech.ResolvedPath is { } t ? new[] { t } : [],
            .. (source.Technology?.LibraryMaterials ?? []).Select(m => m.SourcePath).OfType<string>(),
            .. LayoutFlatten.FilesRead(source.View, path),
            .. SchematicOf(path) is { } schematic ? new[] { schematic } : [],
        ];
        return (r with
        {
            DocumentPath = path, WorkspaceCws = cws, ResultsRoot = Path.GetFullPath(resultsRoot), SetupText = EmSetupPersistence.Serialize(setup),
            Options = Options(r, "layout", target, device, emerge, maxCores),
        }).Keep(read, new Dictionary<string, string> { [path] = LayoutPersistence.Serialize(source.View) });
    }

    /// <summary>The cell's schematic, whose net names the result's port lines carry.</summary>
    private static string? SchematicOf(string clayPath)
        => Cells.CellFolder.SiblingView(clayPath, Cells.ViewType.Layout, Cells.ViewType.Schematic) .TargetPath is { Length: > 0 } p && File.Exists(p) ? p : null;

    /// <summary>Takes <paramref name="record"/>'s run up again and returns its result, as Simulate would have.</summary>
    public static EmRunResult Run(RemoteRunRecord record, RunControl? control, CancellationToken ct = default, RemoteRunRequest? request = null,
                                  Func<Em3dMemoryVerdict, bool>? confirmMemory = null)
    {
        if (control is { Token: var t } && t.CanBeCanceled) ct = t;
        EmRunResult Refused(string why)
        {
            var d = EmDiagnostics.Forwarded(Em3dHostRun.Source, why);
            return new EmRunResult(EmRunStatus.Refused, null, null, null, null, null, d.Render(), [], Diagnostic: d);
        }
        string O(string key) => record.Options.GetValueOrDefault(key, "");
        string? Some(string key) => O(key) is { Length: > 0 } v ? v : null;
        try
        {
            if (record.Options.ContainsKey("key")) return HostEmRun.Collect(request ?? new RemoteRunRequest(record.Host) { Collect = record, Work = record.Work }, control, ct);
            var setup = EmSetupPersistence.Deserialize(record.SetupText);
            var target = new EmRunTarget
            {
                SetupPath = Some("setupPath"), EmbeddedSetup = Some("embedded"), TouchstoneDestination = Some("touchstone"),
                KeepRecord = O("record") == "1", WriteCoSim = O("cosim") == "1",
                Remote = request ?? new RemoteRunRequest(record.Host) { Collect = record },
            };
            var device = Enum.TryParse(O("device"), out PalaceDevice d) ? d : PalaceDevice.Cpu;
            var emerge = Enum.TryParse(O("emerge"), out EmergeDevice e) ? e : EmergeDevice.Auto;
            int? cores = int.TryParse(O("cores"), out int c) ? c : null;
            if (record.DocumentText is { } text)
                return EmRunService.RunThreeDView(setup, C3dPersistence.Deserialize(text), record.DocumentPath, record.WorkspaceCws, record.ResultsRoot, ct, control, cores, confirmMemory,
                                                  fromCem: O("kind") == "c3d-cem", device: device, emergeDevice: emerge, target: target);
            string clay = record.Reading(record.DocumentPath);
            var view = LayoutPersistence.LoadFromFile(clay);
            var (tech, _) = TechnologyResolver.ResolveForDocument(view.TechRef, clay, record.WorkspaceCws is { } w ? record.Reading(w) : null, new TechnologyCache());
            return EmRunService.Run(setup, new EmLayoutSource(clay, view, tech.Tech, view.DbuPerMicron), record.ResultsRoot, ct, control, cores, confirmMemory,
                                    device: device, emergeDevice: emerge, target: target);
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException or FormatException)
        {
            return Refused($"The run '{record.Title}' could not be taken up again: what was sent could not be read back ({x.Message}).");
        }
    }
}
