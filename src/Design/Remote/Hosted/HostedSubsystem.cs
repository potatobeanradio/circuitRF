// What a run on a Windows host has going in its Linux subsystem. Ending a Windows program does not end the Linux ones it started, and neither
// their memory nor their numbers are among the Windows ones: the run writes down where each of its solves is, and the supervisor, which is
// another process, looks there for what to stop and what to count.

using CircuitRF.Design.Em3d.Wsl;

namespace CircuitRF.Design.Remote.Hosted;

internal static class HostedSubsystem
{
    /// <summary>The folder a run keeps its notes in, as its supervisor tells it. Absent, nobody supervises the run and nothing is noted.</summary>
    public const string Variable = "CIRCUITRF_HOST_SUBSYSTEM";

    private static readonly TimeSpan Look = TimeSpan.FromSeconds(10);

    public static string Folder(string step) => step + "/subsystem";

    /// <summary>Notes a solve about to start, until the result is disposed.</summary>
    /// <param name="pidFile">Where its process group's number will be (<see cref="WslProcessGroup"/>).</param>
    /// <param name="folder">Its scratch folder in the distribution, which goes with it.</param>
    public static IDisposable? Note(string distribution, string pidFile, string folder)
    {
        if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } notes) return null;
        Directory.CreateDirectory(notes);
        string file = $"{notes}/{Guid.NewGuid():N}";
        HostedFiles.Put(file, $"{distribution}\n{pidFile}\n{folder}");
        return new Over(file);
    }

    private sealed class Over(string file) : IDisposable { public void Dispose() => HostedFiles.Remove(file); }

    private static IEnumerable<(string File, WslSession Session, string PidFile, string Folder)> Noted(string step)
    {
        if (!Directory.Exists(Folder(step))) yield break;
        foreach (string f in Directory.GetFiles(Folder(step)))
            if (HostedFiles.Read(f).Split('\n') is [var distribution, var pidFile, var folder])
                yield return (f, new(new WslExe(), distribution), pidFile, folder);
    }

    /// <summary>Stops what a step that has ended left there.</summary>
    public static void Stop(string step)
    {
        foreach (var (file, session, pidFile, folder) in Noted(step).ToList())
        {
            WslProcessGroup.Stop(session, pidFile);
            session.RemoveTree(folder);
            HostedFiles.Remove(file);
        }
    }

    /// <summary>The memory in KB that a step's solves hold there now. The wrapper starts a session of its own, so its number is the session's.</summary>
    public static long UsedKb(string step)
    {
        long sum = 0;
        foreach (var (_, session, pidFile, _) in Noted(step).ToList())
            if (WslProcessGroup.ReadGroup(session, pidFile) is { } id
                && session.Exec(["ps", "-o", "rss=", "-s", id.ToString(System.Globalization.CultureInfo.InvariantCulture)], timeout: Look) is { Ok: true } ps)
                foreach (string l in ps.Text.Split('\n')) if (long.TryParse(l.Trim(), out long kb)) sum += kb;
        return sum;
    }
}
