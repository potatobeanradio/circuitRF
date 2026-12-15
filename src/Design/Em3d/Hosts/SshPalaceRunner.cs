// brief-em3d-145 R-em3d145-6 — Palace on a remote host, behind the same seam as the Linux subsystem's runner and in the same
// order: the mesh and configuration go, the CSVs and palace.json come back, the results are published, and only then do the saved
// fields come over, in MB.

using System.Numerics;
using System.Text;
using CircuitRF.Design.Em3d.Wsl;
using CircuitRF.Design.Remote;
using CircuitRF.Engine;
using CircuitRF.Engine.Em3d;

namespace CircuitRF.Design.Em3d;

/// <summary>Palace on a remote host.</summary>
internal sealed class SshPalaceRunner(Em3dHostRun host, SolverInstallation palace, string? mpirun, string mpiHow, IReadOnlyList<string> fieldDirectories) : IPalaceRunner
{
    private static readonly Dictionary<string, string> OneThread = new() { ["OMP_NUM_THREADS"] = "1" };

    private readonly Dictionary<string, IReadOnlyList<(string Relative, long Length)>> _fields = new(StringComparer.Ordinal);

    public string? MpiLauncher => mpirun;

    public PhysicalCoreReading Cores => host.Session.Cores();

    /// <summary>What the run would ask of the host, as far as it is known. Set by the leg once the mesh is counted.</summary>
    public HostAsk Ask { get; set; } = new("palace", "palace " + palace.DescribeVersion(), 0, 1, 0);

    private (RemoteJob Job, string Slot, string Inputs) Ready(string runDir, RunControl? control, CancellationToken ct)
    {
        var job = host.Job(Ask);
        string slot = Em3dHostRun.Slot(runDir);
        string inputs = job.Put(slot, [new RemoteFile(GmshGeoWriter.MeshFile, Path.Combine(runDir, GmshGeoWriter.MeshFile))], host.CollectOnly, control, ct);
        return (job, slot, inputs);
    }

    public PalaceStep Solve(string runDir, string configJson, string program, int processes, RunControl? control, CancellationToken ct, out string? note,
                            PalaceStageTracker? tracker, long physicalBytes, ProcessLimits? limits = null)
    {
        note = null;
        File.WriteAllText(Path.Combine(runDir, PalaceConfigWriter.ConfigFile), configJson, new UTF8Encoding(false));
        // R-em3d7-4e — nothing from an earlier run may be read as this one's.
        string post = Path.Combine(runDir, PalaceConfigWriter.OutputDirectory);
        if (Directory.Exists(post)) Directory.Delete(post, recursive: true);

        var (job, slot, inputs) = Ready(runDir, control, ct);
        job.Need(Ask, ct);
        if (processes > 1 && mpirun is null) note = $"Palace ran as one process: {processes} were asked for, and {mpiHow}.";
        var (exe, args) = PalaceRun.PalaceCommand(program, processes, processes > 1 ? mpirun : null);
        if (tracker is not null) tracker.Begin();
        else control?.BeginStage($"solving (Palace on {host.Host})", 0, "lines");
        var step = new RemoteStep(slot + "solve", "The solve", [exe, .. args], slot, [RemoteFile.Of(PalaceConfigWriter.ConfigFile, configJson)])
        {
            Inputs = inputs, Environment = OneThread, Fresh = [PalaceConfigWriter.OutputDirectory], Counts = true,
        };
        string log = Path.Combine(runDir, PalaceRun.PalaceLogFile);
        var run = host.Run(job, step, "Palace", log, control, ct, tracker is null ? null : tracker.Line);
        if (run.Cancelled) return new(false, true, false, null);
        if (run.Stopped is { } stopped) return new(false, false, false, null) { Stopped = stopped, PeakResidentBytes = run.PeakResident };
        if (run.ExitCode != 0)
            return new(false, false, false,
                (PalaceRun.KilledSentence(run.ExitCode, run.Tail, host.Status.MemoryBytes, wsl: false) is { } killed
                    ? $"On {host.Host}: {killed} "
                    : $"Palace failed on {host.Host} (exit code {run.ExitCode}). Its own words: {PalaceRun.Quote(run.Tail, "rror")} ") +
                $"The full log is {log}.");

        control?.BeginStage($"copying the results from {host.Host}");
        var all = job.List(slot, [PalaceConfigWriter.OutputDirectory], ct);
        string prefix = PalaceConfigWriter.OutputDirectory + "/";
        var wanted = WslPalaceRunner.CopyOut(all.Select(f => f.Relative[prefix.Length..]), fieldDirectories).Select(f => prefix + f).ToHashSet(StringComparer.Ordinal);
        if (job.Bring(slot, [.. all.Where(f => wanted.Contains(f.Relative))], runDir, control, $"copying the results from {host.Host}", ct) is { } why)
            return new(false, false, false, $"Palace finished on {host.Host}, but its results could not be copied back ({why}).");
        var fields = all.Where(f => TarStream.UnderAny(f.Relative, [.. fieldDirectories.Select(d => prefix + d)])).ToList();
        if (fields.Count > 0) _fields[runDir] = fields;
        return PalaceStep.Done() with { PeakResidentBytes = run.PeakResident, PeakFootprintBytes = run.PeakFootprint };
    }

    public bool FieldsPending(string runDir) => _fields.ContainsKey(runDir);

    public PalaceFieldCopy BringFields(string runDir, RunControl? control, CancellationToken ct)
    {
        if (!_fields.Remove(runDir, out var files)) return PalaceFieldCopy.None;
        return host.BringFields(host.Job(Ask), [(Em3dHostRun.Slot(runDir), runDir, files)],
                                () => TarStream.Remove(runDir, [.. fieldDirectories.Select(d => PalaceConfigWriter.OutputDirectory + "/" + d)]), control, ct);
    }

    private PalaceRun.ProcessRun Small(string runDir, string dir, string name, string label, string program, CancellationToken ct, Action<string>? onLine)
    {
        var (job, slot, inputs) = Ready(runDir, null, ct);
        string config = File.ReadAllText(Path.Combine(dir, PalaceConfigWriter.ConfigFile));
        bool bare = program.EndsWith(".bin", StringComparison.Ordinal);
        var step = new RemoteStep(slot + name + RemoteJob.Hash([config])[..6], label,
                                  bare ? [program, PalaceConfigWriter.ConfigFile] : [program, "--serial", PalaceConfigWriter.ConfigFile],
                                  slot + "/" + Path.GetFileName(dir), [RemoteFile.Of(PalaceConfigWriter.ConfigFile, config)])
        { Inputs = inputs, Environment = OneThread };
        return host.Run(job, step, "Palace", Path.Combine(dir, PalaceRun.PalaceLogFile), null, ct, onLine);
    }

    public IReadOnlyList<PalaceWaveMode>? SecondModes(string runDir, string configJson, string program, double topHz, IReadOnlyList<int> wavePorts,
                                                      CancellationToken ct, out string? note)
        => PalaceRun.SecondModes(runDir, configJson, topHz, wavePorts, out note,
                                 (dir, watch) => Small(runDir, dir, "mode2", "The second-mode check", program, ct, watch.OnLine));

    public IReadOnlyList<Complex>? FaceModes(string runDir, string configJson, string program, int attribute, int count, double fHz,
                                             CancellationToken ct, out string? note)
        => PalaceRun.FaceModes(runDir, configJson, attribute, count, fHz, out note,
                               dir => Small(runDir, dir, "face", "The port face's mode solve", program, ct, null));

    public void Dispose() { }
}
