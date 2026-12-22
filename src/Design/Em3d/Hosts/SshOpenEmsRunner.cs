// brief-em3d-145 R-em3d145-31…33 — openEMS on a host. Every port's run is ordered at once, so the host goes from one to the next by
// itself. Its probes are streamed into the files the local watch reads, so the same test decides here when a port is done; where a
// local run writes ABORT, this one sends that order.

using System.Diagnostics;
using CircuitRF.Design.Layout.Em3d;
using CircuitRF.Design.Remote;
using CircuitRF.Engine;

namespace CircuitRF.Design.Em3d;

/// <summary>One port's openEMS run, wherever it is.</summary>
internal interface IOpenEmsRunner
{
    /// <param name="probes">The files it writes as it goes that are read here while it does.</param>
    /// <param name="onStarted">It has its place and has begun.</param>
    PalaceRun.ProcessRun Run(int index, ProcessStartInfo start, string logPath, IReadOnlyList<string> probes, RunControl? control, CancellationToken ct,
                             Action<string> onLine, Action onTick, Action onStarted);

    /// <summary>Ends port <paramref name="index"/>'s run as openEMS's own graceful stop.</summary>
    void Abort(int index);
}

internal sealed class SshOpenEmsRunner(Em3dHostRun host, SolverInstallation openEms, CsxcadLowering lowering, string runDir, int? maxCores, HostAsk ask) : IOpenEmsRunner
{
    /// <summary>
    /// What a port's run does first, on the host: its folder gets its own model file and the solids' files, and each is checked against what
    /// circuitRF wrote. openEMS skips a file it cannot read and still exits 0, so this is the last thing before it is started (R-em3d145-32).
    /// </summary>
    private const string Prepare =
        "program=$1 from=$2 port=$3 model=$4; shift 4\n" +
        "for f in \"$from\"/with/*; do [ -f \"$f\" ] || continue; ln -f \"$f\" . 2>/dev/null || cp -f \"$f\" . || exit 96; done\n" +
        "cp -f \"$from/$port.xml\" \"$model\" || exit 96\n" +
        "sums() { if command -v sha256sum >/dev/null 2>&1; then sha256sum \"$@\"; else shasum -a 256 \"$@\"; fi; }\n" +
        "sums -c \"$from/$port.sha256\" >&2 || exit 96\n" +
        "exec \"$program\" \"$model\" \"$@\"\n";

    private const int Damaged = 96;

    private readonly string _slot = Em3dHostRun.Slot(runDir);
    private readonly List<(string Slot, string Directory, IReadOnlyList<(string Relative, long Length)> Files)> _fields = [];
    private RemoteJob? _job;
    private string _inputs = "";

    private string Name(int index) => _slot + OpenEmsRun.PortDirectory(lowering.Ports[index]);

    private RemoteStep Step(int index, IReadOnlyList<string> arguments)
        => new(Name(index), lowering.Ports.Count == 1 ? "The solve" : $"Port {index + 1} of {lowering.Ports.Count}",
               ["sh", "-c", Prepare, "sh", openEms.Path, "../" + _slot, OpenEmsRun.PortDirectory(lowering.Ports[index]), .. arguments], Name(index), [])
        { Inputs = _inputs, Counts = true };

    /// <summary>The models and the solids' files, once, with what each should hash to.</summary>
    private IReadOnlyList<RemoteFile> Files()
    {
        var kernels = lowering.KernelFiles ?? [];
        var files = new List<RemoteFile>(kernels.Select(k => new RemoteFile("with/" + k.FileName, null, k.Bytes)));
        for (int k = 0; k < lowering.Ports.Count; k++)
        {
            string port = OpenEmsRun.PortDirectory(lowering.Ports[k]);
            var model = RemoteFile.Of(port + ".xml", lowering.PortFiles[k]);
            files.Add(model);
            files.Add(RemoteFile.Of(port + ".sha256", string.Concat(kernels.Select(f => $"{f.Sha256}  {f.FileName}\n").Append($"{model.Hash()}  {CsxcadWriter.ModelFile}\n"))));
        }
        return files;
    }

    public PalaceRun.ProcessRun Run(int index, ProcessStartInfo start, string logPath, IReadOnlyList<string> probes, RunControl? control, CancellationToken ct,
                                    Action<string> onLine, Action onTick, Action onStarted)
    {
        string solving = control?.Stage ?? "";
        long steps = lowering.MaxTimeSteps;
        var job = host.Job(ask);
        if (_job is null)
        {
            _inputs = job.Put(_slot, Files(), host.CollectOnly, control, ct);
            _job = job;
            if (solving.Length > 0) control?.BeginStage(solving, steps, "steps");
        }
        var arguments = start.ArgumentList.ToList();
        // openEMS finds its own best thread count, unless somebody limited it.
        if (maxCores is null && host.Status.Conf.Number("max_cores", 0) is >= 1) arguments.Add("--numThreads=" + host.Session.Cores().Count);
        string slot = Name(index), dir = Path.GetDirectoryName(logPath)!;
        var ran = host.Run(job, Step(index, arguments), "openEMS", logPath, control, ct, onLine, onTick, [.. probes.Select(p => (slot + "/" + p, Path.Combine(dir, p)))], onStarted,
                           [.. Enumerable.Range(index + 1, lowering.Ports.Count - index - 1).Select(k => Step(k, arguments))]);
        if (ran.ExitCode == Damaged && !ran.Cancelled && ran.Stopped is null)
            return Because(ran, $"The model did not arrive on {host.Host} as circuitRF wrote it ({(ran.Tail.LastOrDefault(l => l.Contains(':')) ?? "a file is missing").Trim()}). " +
                                "openEMS would solve without the part it cannot read and say nothing, so it was not started.");
        if (ran.Cancelled || ran.Stopped is not null || ran.ExitCode != 0) return ran;

        // What the results are made from comes now; the saved fields, which only the 3D view's plots read, come last.
        var sent = new HashSet<string>([CsxcadWriter.ModelFile, OpenEmsRun.AbortFile, .. (lowering.KernelFiles ?? []).Select(k => k.FileName), .. probes], StringComparer.Ordinal);
        var all = job.List(slot, ["."], ct).Select(f => (Relative: f.Relative.StartsWith("./", StringComparison.Ordinal) ? f.Relative[2..] : f.Relative, f.Length))
                     .Where(f => !sent.Contains(f.Relative)).ToLookup(f => IsField(f.Relative));
        string label = $"copying the results from {host.Host}";
        if (job.Bring(slot, [.. all[false]], dir, control, label, ct) is { } why)
            return Because(ran, $"openEMS finished on {host.Host}, but its results could not be copied back ({why}). {host.Kept()}");
        if (all[true].Any()) _fields.Add((slot, dir, [.. all[true]]));
        return ran;
    }

    private static bool IsField(string name) => name.StartsWith("efield", StringComparison.Ordinal) || name.StartsWith("hfield", StringComparison.Ordinal);

    private static PalaceRun.ProcessRun Because(PalaceRun.ProcessRun ran, string words)
        => ran with { ExitCode = -1, Stopped = new ProcessStop(ProcessStopReason.Host, 0, 0, false) { Words = words } };

    public void Abort(int index) => _job?.Post("abort " + Name(index));

    /// <summary>Brings every port's saved fields, once the results are written.</summary>
    public void BringFields(string? written, Em3dRunService.RunLog log, RunControl? control, CancellationToken ct)
    {
        if (_fields.Count == 0) return;
        if (written is not null) log.Notes.Add($"The results are written to {written}; the saved fields come next.");
        var copied = host.BringFields(_job!, _fields, () =>
        {
            foreach (var (_, to, files) in _fields)
                foreach (var (name, _) in files) File.Delete(Path.Combine(to, name));
        }, control, ct);
        if (copied.Note is not null) log.Notes.Add(copied.Note);
        if (copied.Warning is not null) log.Warnings.Add(copied.Warning);
        _fields.Clear();
    }
}
