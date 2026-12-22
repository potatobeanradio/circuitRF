// The mesh of a run on a host, before the run is over: whether it is made, and a copy of it in the run directory here, where the 3D view
// reads it. It only reads what is there, so it needs no hold on the run and disturbs nothing that follows it.

using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Remote;
using CircuitRF.Design.Thermal;
using CircuitRF.Engine;

namespace CircuitRF.Design.Em3d;

/// <summary>A mesh on a host: the folder of the run's files it is in, its size, and the run directory here it belongs to.</summary>
public sealed record HostMeshFound(string Folder, long Length, string RunDirectory)
{
    /// <summary>Where <see cref="HostMesh.Bring"/> puts it.</summary>
    public string Path => System.IO.Path.Combine(RunDirectory, GmshGeoWriter.MeshFile);
}

public static class HostMesh
{
    /// <summary>The run directories here of what <paramref name="setup"/> runs on, for those whose mesh is a file: a planar mesh and an FDTD
    /// grid are worked out here from the setup, so there is nothing of them to bring.</summary>
    public static IReadOnlyList<string> RunDirectories(EmSetup setup, string resultsRoot)
        => setup.IsThermal ? [ThermalRunService.RunDirectory(resultsRoot, setup)]
         : !setup.Is3D ? []
         : [.. Em3dSolvers.Of(setup.Solver3D).Where(s => s.Capabilities.MeshFile).Select(s => Em3dRunService.RunDirectory(resultsRoot, setup, s.Id))];

    /// <summary>The run directories of <paramref name="record"/>'s run; none for a circuit, a planar or an openEMS run.</summary>
    public static IReadOnlyList<string> RunDirectories(RemoteRunRecord record)
    {
        if (record.SetupText.Length == 0 || record.ResultsRoot.Length == 0) return [];
        try { return RunDirectories(EmSetupPersistence.Deserialize(record.SetupText), record.ResultsRoot); }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidDataException or FormatException) { return []; }
    }

    /// <summary>The mesh of <paramref name="record"/>'s run, once it is whole; null until then.</summary>
    public static HostMeshFound? Look(RemoteRunRecord record, out SshFailure? failure, CancellationToken ct = default)
    {
        failure = null;
        var here = RunDirectories(record);
        if (here.Count == 0 || record.Folder.Length == 0) return null;
        // A run by the host's circuitRF moves its mesh in and then writes the script's hash beside it: without the hash it may be half there.
        var run = new SshSession(record.Host).Run(
            ["sh", "-c", "cd \"$1/files\" 2>/dev/null || exit 0; find . -name \"$2\" -type f 2>/dev/null | while IFS= read -r f; do d=${f%/*}; " +
                         "case $f in ./in/*) [ -f \"$d/$3\" ] || continue ;; esac; printf '%s %s\\n' $(wc -c < \"$f\") \"${d#./}\"; done",
             "mesh-look", record.Folder, GmshGeoWriter.MeshFile, PalaceRun.MeshHashFile], ct: ct);
        if ((failure = run.Connection) is not null) return null;
        foreach (string line in run.Text.Split('\n'))
        {
            if (line.Split(' ', 2) is not [var size, var folder] || !long.TryParse(size, out long length)) continue;
            string name = folder[(folder.LastIndexOf('/') + 1)..];
            if (here.FirstOrDefault(d => Path.GetFileName(d) == name || name == Em3dHostRun.Slot(d) || name == Em3dHostRun.Slot(d) + "g") is { } to) return new(folder, length, to);
        }
        return null;
    }

    /// <summary>Copies <paramref name="found"/> into its run directory here. Null, or why it could not be had.</summary>
    public static string? Bring(RemoteRunRecord record, HostMeshFound found, RunControl? control, CancellationToken ct)
    {
        var job = new RemoteJob(new RemoteLink(new SshSession(record.Host), control, null), record.Folder[..record.Folder.LastIndexOf('/')], record.Key);
        return Bring(job, found.Folder, found.RunDirectory, record.Host.Display, control, ct);
    }

    internal static string? Bring(RemoteJob job, string folder, string runDirectory, string host, RunControl? control, CancellationToken ct)
    {
        var files = job.List(folder, [GmshGeoWriter.MeshFile, GmshGeoWriter.GeoFile, GmshGeoWriter.EntitiesFile, GmshGeoWriter.GroupsFile, PalaceRun.MeshHashFile], ct);
        if (!files.Any(f => f.Relative == GmshGeoWriter.MeshFile)) return $"{host} has no mesh of this run any more";
        // Beside the run directory and then moved in: a view never reads half a mesh.
        Directory.CreateDirectory(runDirectory);
        string part = Path.Combine(runDirectory, ".mesh-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(part);
            if (job.Bring(folder, files, part, control, $"copying the mesh from {host}", ct) is { } why) return why;
            // A run meshed solve by solve has its script and hash here already, and they are the ones a later run compares with.
            bool own = files.Any(f => f.Relative == PalaceRun.MeshHashFile);
            foreach (var (name, _) in files.OrderBy(f => f.Relative == GmshGeoWriter.MeshFile ? 1 : 0))
                if (own || name == GmshGeoWriter.MeshFile) PalaceRun.MoveIn(Path.Combine(part, name), Path.Combine(runDirectory, name));
            control?.MeshMade?.Invoke(Path.Combine(runDirectory, GmshGeoWriter.MeshFile));
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e.Message; }
        finally
        {
            try { if (Directory.Exists(part)) Directory.Delete(part, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
