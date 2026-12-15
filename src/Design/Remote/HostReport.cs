using System.Globalization;

namespace CircuitRF.Design.Remote;

/// <summary>What a host is doing, in the words every place that shows it uses: the command line and Settings.</summary>
public static class HostReport
{
    private static string Size(long bytes) => Em3d.MachineMemory.Format(bytes);

    public static string Machine(HostStatus s)
        => $"{s.Cores.Count} core{(s.Cores.Count == 1 ? "" : "s")}, {Size(s.MemoryBytes)} of memory, {Size(Math.Max(0, s.MemoryBytes - s.AvailableBytes))} in use. " +
           $"Runs may use {Size(s.CapBytes)}{(s.DiskFreeBytes > 0 ? $"; {Size(s.DiskFreeBytes)} free on the disk they are kept on" : "")}.";

    /// <summary>When a job sent now would start, as far as anybody knows.</summary>
    public static HostForecast Now(HostStatus s) => HostForecast.For(s, new HostAsk("", "", 0, 1, 0));

    public static string Queue(HostStatus s)
    {
        int running = s.Running.Count(), waiting = s.Waiting.Count();
        string closed = s.Conf.Accepts ? "" : " It takes no new runs now (accept = no).";
        if (running + waiting == 0) return "Nothing is running." + closed;
        var f = Now(s);
        return $"{running} running, {waiting} waiting." + (s.Conf.Accepts
            ? f.Start.Unknown ? " When a job sent now would start is unknown." : f.Now ? " A job sent now would start at once." : $" A job sent now would start in {f.Start}."
            : closed);
    }

    /// <summary>One line for each job, running ones first.</summary>
    public static IReadOnlyList<string> Jobs(HostStatus s)
    {
        int place = 0;
        return [.. s.Running.Select(j => Running(s, j)), .. s.Waiting.Select(j => Waiting(j, ++place))];
    }

    private static string Who(HostJob j) => j.Mine ? "" : ", another account's";

    private static string Memory(HostJob j) => j.MemoryBytes > 0 ? Size(Math.Max(j.MemoryBytes, j.UsedBytes)) : j.UsedBytes > 0 ? $"{Size(j.UsedBytes)} so far" : "memory unknown";

    private static string Running(HostStatus s, HostJob j)
    {
        double elapsed = Math.Max(0, s.Clock - j.StartedAt);
        long end = j.LeftUntil > 0 ? j.LeftUntil : j.ExpectedSeconds > 0 ? j.StartedAt + j.ExpectedSeconds : 0;
        string left = end == 0 ? "time left unknown" : end <= s.Clock ? "past the time it gave" : $"about {HostTime.Words(end - s.Clock)} left";
        return $"Running: {j.Kind}{Who(j)}, {Memory(j)}, started {s.Here(j.StartedAt).ToString("HH:mm", CultureInfo.InvariantCulture)} ({HostTime.Words(elapsed)} ago), {left}";
    }

    private static string Waiting(HostJob j, int place)
        => $"Waiting {place}: {j.Kind}{Who(j)}, {Memory(j)}, {(j.ExpectedSeconds > 0 ? $"about {HostTime.Words(j.ExpectedSeconds)}" : "length unknown")}";
}
