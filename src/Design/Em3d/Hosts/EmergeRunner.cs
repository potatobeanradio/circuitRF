// brief-em3d-145 R-em3d145-27…30 — EMerge here or on a host. The driver is this circuitRF's own and goes with the run. It meshes
// there, reports its mesh and waits for the memory check's answer, which is made here against the host's memory and sent back as a
// line on its standard input.

using System.Globalization;
using System.Text;
using CircuitRF.Design.Layout.Em3d;
using CircuitRF.Design.Remote;
using CircuitRF.Engine;
using CircuitRF.Engine.Em3d;

namespace CircuitRF.Design.Em3d;

internal interface IEmergeRunner
{
    /// <summary>The memory the run is judged against, and whose it is when that is not this computer's.</summary>
    Em3dMemoryScope? Memory { get; }

    PalaceRun.ProcessRun Solve(string runDir, long? gpuFrom, bool meshOnly, RunControl? control, CancellationToken ct,
                               EmergeStageTracker tracker, long physicalBytes, ProcessLimits? limits);

    /// <summary>The mesh is counted and judged: what the host's queue is told of the run from here on.</summary>
    void Sized(long unknowns, long memoryBytes) { }

    /// <summary>The run saved fields that are still on another computer.</summary>
    bool FieldsPending(string runDir) => false;

    /// <summary>Brings the saved fields over, once the results are written. Nothing to do for a run here.</summary>
    PalaceFieldCopy BringFields(string runDir, RunControl? control, CancellationToken ct) => PalaceFieldCopy.None;
}

internal sealed class NativeEmergeRunner(string python, int? maxCores) : IEmergeRunner
{
    public Em3dMemoryScope? Memory => Em3dMemoryScope.Hosted;

    public PalaceRun.ProcessRun Solve(string runDir, long? gpuFrom, bool meshOnly, RunControl? control, CancellationToken ct,
                                      EmergeStageTracker tracker, long physicalBytes, ProcessLimits? limits)
        => EmergeRun.Solve(EmergeRun.StartInfo(python, runDir, EmergeThreads.Environment(maxCores, PhysicalCores.Count, Environment.ProcessorCount), gpuFrom, meshOnly, ask: true),
                           control, ct, tracker, physicalBytes, limits);
}

/// <param name="inputs">The files the driver reads, by name: itself, the problem and the solids' B-reps.</param>
/// <param name="kind">What the run's time may be compared with, in the host's history.</param>
internal sealed class SshEmergeRunner(Em3dHostRun host, SolverInstallation emerge, IReadOnlyList<string> inputs, int? maxCores, string kind) : IEmergeRunner
{
    private readonly Dictionary<string, (string Slot, IReadOnlyList<(string Relative, long Length)> Files)> _fields = new(StringComparer.Ordinal);
    private RemoteJob? _job;
    private int _cores = 1;

    public Em3dMemoryScope? Memory => host.Memory;

    private HostAsk Ask(double size = 0, long memory = 0) => new("emerge", kind, size, _cores, memory);

    public PalaceRun.ProcessRun Solve(string runDir, long? gpuFrom, bool meshOnly, RunControl? control, CancellationToken ct,
                                      EmergeStageTracker tracker, long physicalBytes, ProcessLimits? limits)
    {
        var there = host.Session.Cores();
        _cores = EmergeThreads.Count(maxCores, there.Count, there.Count);
        // It is sized by its mesh, which it makes there: until then the queue is told what such runs have needed on that host.
        host.AsksLater = true;
        var job = _job = host.Job(Ask());
        string slot = Em3dHostRun.Slot(runDir) + (gpuFrom is null ? "" : "g");
        var psi = EmergeRun.StartInfo(emerge.Path, runDir, EmergeThreads.Environment(maxCores, there.Count, there.Count), gpuFrom, meshOnly, ask: true);
        var step = new RemoteStep(slot, "The solve", [emerge.Path, .. psi.ArgumentList], slot, [.. inputs.Select(n => new RemoteFile(n, Path.Combine(runDir, n)))])
        {
            Environment = EmergeRun.Variables(EmergeThreads.Environment(maxCores, there.Count, there.Count)), Clear = ["PYTHON*", "VIRTUAL_ENV"], Counts = true,
        };
        tracker.Begin();
        int answers = 0;
        // Numbered, so a run taken up again, which reads everything the driver said from the start, gives no answer twice.
        tracker.Input = new Lines(text => job.Post("say " + text, $"say-{step.Name}-{++answers}"));
        var ran = host.Run(job, step, "EMerge", Path.Combine(runDir, EmergeResults.LogFile), control, ct, tracker.Line);
        if (ran.Cancelled || ran.Stopped is not null || ran.ExitCode != 0) return ran;

        control?.BeginStage($"copying the results from {host.Host}");
        var all = job.List(slot, ["."], ct).Select(f => (Relative: f.Relative.StartsWith("./", StringComparison.Ordinal) ? f.Relative[2..] : f.Relative, f.Length))
                     .Where(f => !inputs.Contains(f.Relative) && f.Relative != GmshGeoWriter.MeshFile).ToList();
        host.MeshIn(runDir, job, slot);
        string fields = PalaceConfigWriter.OutputDirectory + "/";
        if (job.Bring(slot, [.. all.Where(f => !f.Relative.StartsWith(fields, StringComparison.Ordinal))], runDir, control, $"copying the results from {host.Host}", ct) is { } why)
            return ran with { ExitCode = -1, Stopped = new ProcessStop(ProcessStopReason.Host, 0, 0, false) { Words = $"EMerge finished on {host.Host}, but its results could not be copied back ({why}). {host.Kept()}" } };
        if (all.Where(f => f.Relative.StartsWith(fields, StringComparison.Ordinal)).ToList() is { Count: > 0 } saved) _fields[runDir] = (slot, saved);
        return ran;
    }

    public void Sized(long unknowns, long memoryBytes)
    {
        host.Answered();
        if (_job is { } job) job.Post(RemoteJob.NeedOrder(host.Expected(Ask(unknowns, memoryBytes))));
    }

    public bool FieldsPending(string runDir) => _fields.ContainsKey(runDir);

    public PalaceFieldCopy BringFields(string runDir, RunControl? control, CancellationToken ct)
        => _fields.Remove(runDir, out var f) ? host.BringFields(_job!, [(f.Slot, runDir, f.Files)], () => TarStream.Remove(runDir, [PalaceConfigWriter.OutputDirectory]), control, ct) : PalaceFieldCopy.None;

    /// <summary>A program's standard input, on a host: each line is an order to its supervisor.</summary>
    private sealed class Lines(Action<string> say) : TextWriter
    {
        public override Encoding Encoding => Encoding.UTF8;
        public override void Write(char value) => Write(value.ToString());
        public override void Write(string? value) { if (value?.TrimEnd('\n') is { Length: > 0 } line) say(line); }
    }
}
