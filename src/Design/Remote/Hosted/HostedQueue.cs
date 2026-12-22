// The limits and the queue of a Windows host: lib.sh's half of the work, with the same files in the same places, so a run there is listed,
// estimated and shown by the same code as any other.

using System.Globalization;

namespace CircuitRF.Design.Remote.Hosted;

/// <summary>One ticket's line: state mem used cores secs started left kind.</summary>
internal sealed record HostedTicket(int Number, string State, long Memory, long Used, int Cores, long Seconds, long Started, long Left, string Kind, bool Mine)
{
    /// <summary>Small enough to run beside a large one.</summary>
    public static bool IsSmall(long memory, long seconds) => memory is > 0 and < 1953125 && seconds is > 0 and <= 300;

    public string Line => string.Create(CultureInfo.InvariantCulture, $"{State} {Memory} {Used} {Cores} {Seconds} {Started} {Left} {Kind}");

    public static HostedTicket? Read(string path, bool mine)
    {
        string[] f = HostedFiles.Read(path).Split(' ');
        long N(int i) => i < f.Length && long.TryParse(f[i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long v) ? v : 0;
        return f.Length < 8 || !int.TryParse(Path.GetFileNameWithoutExtension(path), out int n) ? null : new(n, f[0], N(1), N(2), (int)N(3), N(4), N(5), N(6), f[7], mine);
    }
}

internal static class HostedQueue
{
    public static string Own => HostedSystem.Home + "/.circuitrf";
    public static string UserConf => HostedSystem.Home + "/.config/circuitrf/host.conf";
    private static string Shared_ => HostedSystem.Slashed(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)) + "/circuitrf";
    public static string AdminConf => Shared_ + "/host.conf";

    /// <summary>The queue an administrator made for everybody, else this account's own.</summary>
    public static (string Folder, bool Shared) Folder()
    {
        string all = Shared_ + "/queue";
        if (OperatingSystem.IsWindows() && Directory.Exists(all) && Writable(all)) return (all, true);
        Directory.CreateDirectory(Own + "/queue");
        return (Own + "/queue", false);
    }

    private static bool? _writable;

    /// <summary>One this account cannot write in would be waited for without end (<see cref="Locked"/>).</summary>
    private static bool Writable(string folder)
    {
        if (_writable is { } known) return known;
        string probe = $"{folder}/.probe{Environment.ProcessId}";
        try { File.WriteAllText(probe, ""); File.Delete(probe); _writable = true; }
        catch (UnauthorizedAccessException) { _writable = false; }
        catch (IOException) { return true; }
        return _writable.Value;
    }

    public static HostConf Conf() => new(HostedFiles.Read(AdminConf), HostedFiles.Read(UserConf), UserConf);

    public static string WorkFolder(HostConf conf) => Expand(conf.Value("work_folder"));

    public static string Expand(string path) => HostedSystem.Slashed(path is "~" || path.StartsWith("~/", StringComparison.Ordinal) ? HostedSystem.Home + path[1..] : path);

    private static long Kb(double gb) => (long)(gb * 976562.5);

    /// <summary>What is always left for the person at that computer.</summary>
    public static long Reserve(HostConf c, long total) => c.Number("memory_reserve_gb", -1) is >= 0 and var g ? Kb(g) : Math.Max(total / 10, 1953125);

    /// <summary>The most all jobs together may use.</summary>
    public static long Cap(HostConf c, long total)
    {
        long cap = total - Reserve(c, total);
        if (c.Number("max_memory_gb", -1) is >= 0 and var g) cap = Math.Min(cap, Kb(g));
        return Math.Max(cap, 0);
    }

    public static long? Most(HostConf c) => c.Number("max_memory_gb", -1) is >= 0 and var g ? Kb(g) : null;

    /// <summary>Runs <paramref name="act"/> with the queue to itself.</summary>
    public static T Locked<T>(Func<string, T> act)
    {
        string folder = Folder().Folder;
        for (; ; Thread.Sleep(20))
            if (HostedFiles.Hold(folder + "/.lock") is { } hold) { using (hold) return act(folder); }
    }

    /// <summary>The tickets in the queue's order. One whose run is gone is taken away.</summary>
    public static List<HostedTicket> Tickets(string folder)
    {
        var all = new List<HostedTicket>();
        foreach (string t in Directory.GetFiles(folder, "*.ticket"))
        {
            string hold = Path.ChangeExtension(t, ".lock");
            if (!HostedFiles.Held(hold)) { HostedFiles.Remove(t); HostedFiles.Remove(hold); continue; }
            if (HostedTicket.Read(t, File.Exists(Own + "/mine-" + Path.GetFileNameWithoutExtension(t))) is { } read) all.Add(read);
        }
        return [.. all.OrderBy(t => t.Number)];
    }

    /// <summary>With the queue locked: whether the turn of <paramref name="me"/> has come, and how many wait before it.</summary>
    public static bool MayStart(HostedTicket me, IReadOnlyList<HostedTicket> all, HostConf conf, long total, long available, out int ahead)
    {
        bool small = HostedTicket.IsSmall(me.Memory, me.Seconds);
        var running = all.Where(t => t.State == "running").ToList();
        var before = all.Where(t => t.State != "running" && t.Number < me.Number).ToList();
        ahead = before.Count;
        int smalls = running.Count(t => HostedTicket.IsSmall(t.Memory, t.Seconds)), large = running.Count - smalls;
        if (large >= Math.Max(1, (int)conf.Number("max_jobs", 1)) || ahead > 0)
            if (!small || before.Any(t => HostedTicket.IsSmall(t.Memory, t.Seconds)) || smalls >= (int)conf.Number("max_small_jobs", 2)) return false;
        // A run whose memory nobody knows runs alone.
        if (me.Memory == 0 || running.Any(t => t.Memory == 0)) return running.Count == 0;
        int most = (int)conf.Number("max_cores", 0);
        if (most > 0 && running.Count > 0 && running.Sum(t => t.Cores) + me.Cores > most) return false;
        long declared = running.Sum(t => Math.Max(t.Memory, t.Used)), growth = declared - running.Sum(t => t.Used);
        return declared + me.Memory <= Cap(conf, total) && me.Memory + growth + Reserve(conf, total) <= available;
    }
}
