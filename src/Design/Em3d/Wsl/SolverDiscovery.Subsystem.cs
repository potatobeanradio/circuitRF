// brief-em3d-26 R-em3d26-1b/1c — discovery INSIDE a Linux subsystem distribution.
//
// The same walk §7.1 gives a Linux machine, run inside each WSL 2 distribution through wsl.exe, in the
// brief's order: circuitRF's own Linux home, Spack trees, conda, then PATH from a login shell. Files are
// read through the \\wsl.localhost\ share; programs are started with `wsl.exe -d <name> --exec`, an
// argument list. The version and capability probes are the native ones, asked inside.
//
// brief-em3d-145 — the same walk over a remote host's SSH session (FindOn, CheckOn): both are an ILinuxSession, and every
// solver can be on a host where only Palace is looked for in the subsystem.

using System.Text;
using CircuitRF.Design.Em3d.Install;
using CircuitRF.Design.Em3d.Wsl;
using CircuitRF.Design.Remote;

namespace CircuitRF.Design.Em3d;

public sealed partial class SolverDiscovery
{
    /// <summary>circuitRF's own install root inside a distribution, under its home (brief-em3d-26 §3).</summary>
    public const string SubsystemSolverRoot = ".circuitrf/solvers";

    private const string SubsystemNote = "the Linux subsystem: ";

    /// <summary>
    /// The subsystem half of <see cref="Find"/>. <paramref name="named"/> is the distribution the location
    /// setting names, or null for every WSL 2 distribution in the order <c>wsl -l</c> lists them.
    /// <b>The first distribution with a VALIDATED program wins</b>; with none validated, the first found is
    /// returned, so its refusal can say which version it is.
    /// </summary>
    private SolverInstallation? FindInSubsystem(string? named, List<string> notes)
    {
        var wsl = Subsystem!;
        var state = WslDistributions.Read(wsl);
        if (!state.Ready)
        {
            notes.Add(SubsystemNote + state.Refusal);
            return null;
        }

        var candidates = named is null
            ? state.Distributions
            : state.Distributions.Where(d => string.Equals(d.Name, named, StringComparison.OrdinalIgnoreCase)).ToList();
        if (named is not null && candidates.Count == 0)
        {
            notes.Add($"the Linux subsystem distribution '{named}' chosen in Settings ▸ Solvers is not installed " +
                      $"(installed: {string.Join(", ", state.Distributions.Select(d => d.Name))})");
            return null;
        }

        SolverInstallation? first = null;
        foreach (var d in candidates)
        {
            if (d.Version < 2)
            {
                notes.Add(WslDistributions.Wsl1Refusal(d.Name));
                continue;
            }
            var found = FindIn(new WslSession(wsl, d.Name), notes);
            if (found is { Validated: true }) return found;
            first ??= found;
        }
        return first;
    }

    /// <summary>
    /// brief-em3d-145 R-em3d145-1 — this solver as <paramref name="session"/>'s host has it, checked as <see cref="Check(IReadOnlySet{SolverCapability})"/>
    /// checks this computer's. The paths, the environment variable and the location named in Settings are this computer's, so
    /// none of them is consulted: a host names a program of its own with the same environment variable, in its account's profile.
    /// </summary>
    public SolverReadiness CheckOn(SshSession session, IReadOnlySet<SolverCapability> required)
    {
        if (Remote.Hosted.HostedLine.Is(session.Host)) return AskWindows(session, required);
        var rejected = new List<string>();
        var found = FindIn(session, rejected);
        return found is null
            ? new SolverReadiness(Tool, Name, null, rejected, [], DescribeNotOnHost(session, rejected))
            : Judge(found, rejected, required, session);
    }

    /// <summary>A Windows host is asked through its own circuitRF, which looks as it does for a run started there.</summary>
    private SolverReadiness AskWindows(SshSession session, IReadOnlySet<SolverCapability> required)
    {
        string host = session.Host.Display;
        SolverReadiness No(string why) => new(Tool, Name, null, [], [], why);
        // Asked once a connection: looking starts each program to ask its version, and the Linux subsystem for Palace.
        string key = Tool + ":" + string.Join(",", required.Order());
        var asked = session.Answers.GetOrAdd(key, _ => session.Run(["solvers", Tool.ToString(), .. required.Order().Select(c => c.ToString())], timeout: TimeSpan.FromMinutes(5)).Text);
        Remote.Hosted.HostedSolver? r = null;
        try { r = System.Text.Json.JsonSerializer.Deserialize<Remote.Hosted.HostedSolver>(asked); }
        catch (System.Text.Json.JsonException) { session.Answers.TryRemove(key, out _); }
        if (r is null) return No($"{host} did not say whether it has {Name}.");
        if (r.Path is null && Tool == SolverTool.Palace)
            return No($"Palace was not found on {host}, which runs Windows: it is looked for in the Linux subsystem (WSL 2) of the account you sign in to there. " +
                      $"In that account, run 'circuitrf solver install {Install.SolverHomes.ToolId(Tool)}'." +
                      (r.Tried is { Count: > 0 } tried ? $" Tried there: {string.Join("; ", tried.Select(t => t.TrimEnd('.')))}." : ""));
        if (r is { Path: { } linux, Distribution: null } && linux.StartsWith('/') && Tool == SolverTool.Palace)
            return No($"The circuitRF on {host} is too old to run Palace for another computer. Install circuitRF {Remote.HostApp.Here} there.");
        var there = r.Path is null ? null
            : new SolverInstallation(Tool, r.Path, r.Version ?? "", r.Companion, "", SolverHowFound.Path, $"found by circuitRF on {host}" + (r.Distribution is { } d ? $" in its Linux subsystem distribution '{d}'" : ""), r.Release) { Host = session.Host };
        return new(Tool, Name, there, [], [], r.Refusal is null ? null : $"On {host}: {r.Refusal}", r.Warning);
    }

    /// <summary>The refusal for a host without this solver: which, where, where circuitRF looked, and what to read.</summary>
    private string DescribeNotOnHost(SshSession session, IReadOnlyList<string> rejected)
        => $"{Name} was not found on {session.Name}. circuitRF looked for " +
           (InstalledOnly
               ? $"its own installation there, and for {EnvironmentVariable} in your account's profile on that computer, which can name the Python {Name} is installed in. "
               : $"its own installation there, {EnvironmentVariable} in your account's profile on that computer, Spack installations, conda environments, and the PATH of a login shell. ") +
           $"Install it on {session.Name}: “{ManualInstallSection}” in the EM Setup reference ({ManualInstallPage})." +
           (rejected.Count > 0 ? $" Tried: {string.Join("; ", rejected)}." : "");

    /// <summary>One Linux system's walk, in the brief's order.</summary>
    private SolverInstallation? FindIn(ILinuxSession session, List<string> notes)
    {
        string where = session.Where;
        if (session.Home(out string? why) is not { } home)
        {
            notes.Add($"{where}: {why}");
            return null;
        }
        var names = BareCandidates();
        if (names.Count == 0) return null;

        SolverInstallation? Try(string candidate, SolverHowFound how, string text)
        {
            if (TryProbeIn(session, candidate, how, text, out var chosen, out string? reason)) return chosen;
            notes.Add($"'{candidate}' {where}: {reason}");
            return null;
        }

        // 0. A program the host's own account names, as natively: named and unusable is not silently replaced.
        if (session.LoginVariable(EnvironmentVariable)?.Trim() is { Length: > 0 } named)
            return Try(named, SolverHowFound.Environment, $"named by {EnvironmentVariable} {where}");

        // 1. circuitRF's own Linux home — a home counts only once its record exists, as natively.
        foreach (var record in SubsystemRecords(session, home, Tool))
            if (names.Contains(WslPaths.Name(record.Program), StringComparer.Ordinal)
                && Try(record.Program, SolverHowFound.Installed, $"installed by circuitRF {where} at {record.Home}") is { } installed)
                return installed;
        if (InstalledOnly) return null;

        // 2. Spack trees: the recipe's ~/opt/spack, a clone's ~/spack/opt/spack, the system /opt/spack.
        if (SpackPackage is { Length: > 0 } package)
        {
            string[] roots = [WslPaths.Combine(home, "spack", "opt", "spack"), WslPaths.Combine(home, "opt", "spack"), "/opt/spack"];
            foreach (var install in SpackInstalls.Find(package, roots, session))
                foreach (string command in names)
                {
                    string candidate = WslPaths.Combine(install.Prefix, "bin", command);
                    if (session.Exists(candidate)
                        && Try(candidate, SolverHowFound.Spack, $"found in a Spack installation {where} at {candidate}") is { } spack)
                        return spack;
                }
        }

        // 3. conda environments, under the installers' default folders. Nothing is activated.
        var environments = session.Directories([.. new[] { "miniforge3", "mambaforge", "miniconda3", "anaconda3" }
            .Select(c => WslPaths.Combine(home, c)).Append("/opt/conda").Select(c => WslPaths.Combine(c, "envs"))]);
        var programs = environments.SelectMany(env => names.Select(n => WslPaths.Combine(env, "bin", n))).ToList();
        if (programs.Count > 0)
        {
            var there = session.Existing(programs);
            foreach (string candidate in programs.Where(there.Contains))
                if (Try(candidate, SolverHowFound.Conda, $"found in a conda environment {where} at {candidate}") is { } fromConda)
                    return fromConda;
        }

        // 4. PATH, as a login shell sees it.
        foreach (string command in names)
            if (session.OnLoginPath(command) is { } path && Try(path, SolverHowFound.Path, $"found on PATH {where}") is { } onPath)
                return onPath;
        return null;
    }

    /// <summary>
    /// The version probe, asked inside the other system (R-em3d26-1c): the same arguments and the same
    /// parser as <see cref="TryProbe"/>; the installation carries the distribution or the host, and its path is Linux.
    /// </summary>
    internal bool TryProbeIn(ILinuxSession session, string linuxPath, SolverHowFound howFound, string howFoundText,
                             out SolverInstallation? installation, out string? why)
    {
        installation = null;
        why = null;
        if (!linuxPath.StartsWith('/')) { why = "that is not an absolute Linux path"; return false; }
        if (!session.Exists(linuxPath)) { why = "there is no file there"; return false; }

        // EMerge's answer says everything about it and takes seconds to give, so it is kept, as natively.
        string key = session.CacheKey + ":" + linuxPath;
        string? stamp = Tool == SolverTool.Emerge ? StampIn(session, linuxPath) : null;
        string? output = stamp is null ? null : CapabilityCache.ReadText(CacheFile, key, stamp, EmergeProbeKey);
        bool fresh = output is null;
        if (output is null)
        {
            Interlocked.Increment(ref _versionProbes);
            var run = session.Exec([linuxPath, .. _versionArguments], timeout: _versionTimeout + WslSession.ExecTimeout);
            if (run.Failure is { } failure) { why = failure; return false; }
            output = Encoding.UTF8.GetString(run.Stdout) + "\n" + Encoding.UTF8.GetString(run.Stderr);
        }

        (string Version, string? Companion, string Banner) read;
        EmergeProbe? emerge = null;
        if (Tool == SolverTool.Emerge)
        {
            if (EmergeProbe.Read(output, out why) is not { } probe) return false;
            if (fresh && stamp is not null) CapabilityCache.WriteText(CacheFile, key, stamp, EmergeProbeKey, output);
            emerge = probe;
            read = (probe.Emerge, null, probe.Banner);
        }
        else if (ParseVersion(Tool, output) is { } parsed) read = (parsed.Version, parsed.Companion, parsed.Banner);
        else
        {
            string first = FirstLine(output);
            why = first.Length == 0 ? "it started but identified itself with nothing" : $"it identified itself as '{first}', which is not {Name}";
            return false;
        }
        string? release = ValidatedVersions.FirstOrDefault(v => v.Matches(read.Version, read.Companion))?.Release;
        installation = new SolverInstallation(Tool, linuxPath, read.Version, read.Companion, read.Banner, howFound, howFoundText, release,
                                              (session as WslSession)?.Distribution, emerge) { Host = (session as SshSession)?.Host };
        return true;
    }

    /// <summary>The capability probe, inside the other system: staged in <c>~/.circuitrf/probes/</c>, run there in that
    /// folder, removed afterwards.</summary>
    private (SolverCapabilityVerdict Verdict, bool Definitive) RunPalaceProbeIn(ILinuxSession session, string palace,
                                                                               SolverCapability capability)
    {
        if (session.Home(out string? why) is not { } home)
            return (new SolverCapabilityVerdict(capability, false, $"the probe could not be staged ({why}).", false), false);
        string dir = WslPaths.Combine(home, ".circuitrf", "probes", Guid.NewGuid().ToString("N")[..12]);
        try
        {
            var mkdir = session.Exec(["mkdir", "-p", dir]);
            if (!mkdir.Ok)
                return (new SolverCapabilityVerdict(capability, false, $"the probe could not be staged ({mkdir.Failure ?? mkdir.Message}).", false), false);
            return PalaceProbe(capability,
                write: (name, text) =>
                {
                    if (session.WriteText(WslPaths.Combine(dir, name), text) is { } failure) throw new IOException(failure);
                },
                run: args =>
                {
                    var r = session.Exec([palace, .. args], cwd: dir, timeout: CapabilityTimeout + WslSession.ExecTimeout);
                    return new ProbeRun(r.ExitCode, Encoding.UTF8.GetString(r.Stdout) + "\n" + Encoding.UTF8.GetString(r.Stderr), r.Failure);
                },
                exists: relative => session.Exists(WslPaths.Combine(dir, relative)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (new SolverCapabilityVerdict(capability, false, $"the probe could not be staged ({e.Message}).", false), false);
        }
        finally
        {
            try { session.RemoveTree(dir); } catch (ArgumentException) { }
        }
    }

    /// <summary>The cache's stamp for a program inside another system: the share's view of the file, or what <c>ls</c> says of
    /// it and of the same neighbours <see cref="Stamp"/> reads natively. Null: do not cache.</summary>
    private string? StampIn(ILinuxSession session, string linuxPath)
    {
        if (session is WslSession wsl)
            try { return Stamp(wsl.ToWindows(linuxPath)); }
            catch (ArgumentException) { return null; }
        var run = session.Exec(["sh", "-c",
            "t=$(readlink -f \"$1\" 2>/dev/null) || t=$1; ls -lnLd \"$1\" \"${1%/*}\"/palace-*.bin \"${t%/*}\"/palace-*.bin \"${1%/*}\"/../lib/python3*/site-packages 2>/dev/null; true",
            "sh", linuxPath]);
        return run.Ok && run.Text.Trim() is { Length: > 0 } text ? text : null;
    }

    /// <summary>The install records of circuitRF's own homes inside another system (published only: a
    /// <c>.partial</c> or <c>.removing</c> directory is never read), newest first.</summary>
    internal static IReadOnlyList<InstallRecord> SubsystemRecords(ILinuxSession session, string home, SolverTool tool)
    {
        // On a host these are also the folders its own circuitRF installs solvers in (SolverHomes.DefaultRoots), on Linux and on a Mac.
        string[] roots = session is SshSession ? [SubsystemSolverRoot, ".local/share/circuitRF/solvers", "Library/Application Support/circuitRF/solvers", ".circuitRF/solvers"]
                                               : [SubsystemSolverRoot];
        var files = session.Directories([.. roots.Select(r => WslPaths.Combine(home, [.. r.Split('/'), SolverHomes.ToolId(tool)]))])
            .Where(d => !d.EndsWith(SolverHomes.PartialSuffix, StringComparison.Ordinal) && !d.EndsWith(SolverHomes.RemovingSuffix, StringComparison.Ordinal))
            .Select(d => WslPaths.Combine(d, SolverHomes.RecordFile)).ToList();
        return files.Count == 0 ? []
             : [.. session.ReadTexts(files).Values.Select(InstallRecord.Read).OfType<InstallRecord>().Where(r => r.Tool == tool)
                          .OrderByDescending(r => r.InstalledAt)];
    }
}
