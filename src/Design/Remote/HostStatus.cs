using System.Globalization;
using CircuitRF.Engine.Em3d;

namespace CircuitRF.Design.Remote;

/// <summary>One job in a host's queue. Another account's shows its kind, its memory and its expected time, and nothing more.</summary>
/// <param name="MemoryBytes">What it said it would need; 0 when nobody knows.</param>
/// <param name="ExpectedSeconds">How long it said it would take; 0 when nobody knows.</param>
/// <param name="StartedAt">When it got its place, by the host's clock.</param>
/// <param name="LeftUntil">When it last said it would end, by the host's clock; 0: it has not.</param>
public sealed record HostJob(int Number, bool Running, long MemoryBytes, long UsedBytes, int Cores, long ExpectedSeconds,
                             long StartedAt, long LeftUntil, string Kind, bool Mine)
{
    /// <summary>R-em3d145-21 — under 2 GB and under 5 minutes, both known.</summary>
    public bool Small => IsSmall(MemoryBytes, ExpectedSeconds);

    public static bool IsSmall(long memoryBytes, long expectedSeconds)
        => memoryBytes is > 0 and < 2_000_000_000 && expectedSeconds is > 0 and <= 300;
}

/// <summary>One finished job, as the host remembers it: no name and no path.</summary>
public sealed record HostPast(long FinishedAt, string What, double Size, int Cores, long PeakBytes, long Seconds);

/// <summary>What a host says about itself in one answer (Scripts/info.sh).</summary>
public sealed record HostStatus(RemoteHost Host)
{
    public string Home { get; init; } = "";
    public string User { get; init; } = "";
    public string System { get; init; } = "";
    public IReadOnlyList<string> Missing { get; init; } = [];
    public PhysicalCoreReading Cores { get; init; } = new(1, false, "");
    public long MemoryBytes { get; init; }
    public long AvailableBytes { get; init; }
    /// <summary>The most all jobs together may use.</summary>
    public long CapBytes { get; init; }
    public long ReserveBytes { get; init; }
    public string WorkFolder { get; init; } = "";
    public bool Writable { get; init; }
    public long DiskBytes { get; init; }
    public long DiskFreeBytes { get; init; }
    /// <summary>Whether the account's services outlive its logins.</summary>
    public bool Lingers { get; init; }
    public bool SharedQueue { get; init; }
    public string QueueFolder { get; init; } = "";
    public long Clock { get; init; }
    public HostConf Conf { get; init; } = new();
    public IReadOnlyList<HostJob> Jobs { get; init; } = [];
    public IReadOnlyList<HostPast> Past { get; init; } = [];

    public IEnumerable<HostJob> Running => Jobs.Where(j => j.Running);
    public IEnumerable<HostJob> Waiting => Jobs.Where(j => !j.Running).OrderBy(j => j.Number);

    /// <summary>A host time, by this computer's clock.</summary>
    public DateTimeOffset Here(long hostTime)
        => DateTimeOffset.FromUnixTimeSeconds(hostTime).AddSeconds(_readAt.ToUnixTimeSeconds() - Clock).ToLocalTime();

    /// <summary>Its platform, as a build's folder is named: <c>linux-x64</c>.</summary>
    public string Rid => (IsWindows ? "win-" : System.StartsWith("Darwin", StringComparison.Ordinal) ? "osx-" : "linux-") + (System.EndsWith("x86_64", StringComparison.Ordinal) ? "x64" : "arm64");

    private readonly DateTimeOffset _readAt = DateTimeOffset.Now;

    public bool IsMac => System is "Darwin arm64" or "Darwin x86_64";
    public bool IsWindows => System is "Windows arm64" or "Windows x86_64";

    /// <summary>Why no run can be sent there at all, or null: neither 64-bit Linux nor macOS, a tool missing, nowhere to put a run.</summary>
    public string? Unusable
    {
        get
        {
            string h = Host.Display;
            if (!IsMac && !IsWindows && System is not ("Linux x86_64" or "Linux aarch64" or "Linux arm64"))
                return $"{h} runs {(System.Length == 0 ? "a system circuitRF could not identify" : System)}; {RemoteHost.Systems}.";
            if (Missing.Count > 0)
                return $"{h} lacks {string.Join(", ", Missing)}, which circuitRF uses to hold a run there. Install {(Missing.Count == 1 ? "it" : "them")} " +
                       "from that system's packages (flock and setsid are in util-linux, free and ps in procps).";
            if (MemoryBytes <= 0) return $"{h} did not say how much memory it has ('free -b' gave nothing), so no run can be checked against it.";
            if (!Writable)
                return $"circuitRF cannot write to {WorkFolder} on {h}, where runs are kept. Free some space there or fix the folder's permissions, or " +
                       "name another folder: work_folder in that host's limits.";
            return null;
        }
    }

    public static HostStatus Parse(RemoteHost host, string text)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var missing = new List<string>();
        var jobs = new List<HostJob>();
        var past = new List<HostPast>();
        System.Text.StringBuilder cpu = new(), admin = new(), user = new();
        string userPath = "";
        foreach (string line in text.Split('\n'))
        {
            int space = line.IndexOf(' ');
            if (space < 0) continue;
            string key = line[..space], rest = line[(space + 1)..];
            switch (key)
            {
                case "missing": missing.Add(rest.Trim()); break;
                // The blank line between two processors is what tells them apart, and grep dropped it.
                case "cpu": cpu.Append(rest.StartsWith("processor", StringComparison.Ordinal) ? "\n" : "").Append(rest).Append('\n'); break;
                case "admin": admin.Append(rest).Append('\n'); break;
                case "user" when values.ContainsKey("user"): user.Append(rest).Append('\n'); break;
                case "file": if (rest.StartsWith("user ", StringComparison.Ordinal)) userPath = rest[5..]; break;
                case "ticket": if (Job(rest) is { } j) jobs.Add(j); break;
                case "past": if (PastJob(rest) is { } p) past.Add(p); break;
                default: values[key] = rest.Trim(); break;
            }
        }
        string V(string k) => values.GetValueOrDefault(k, "");
        var memory = Numbers(V("memory"));
        var disk = Numbers(V("disk"));
        string[] queue = V("queue").Split(' ', 2);
        int? physical = int.TryParse(V("physical"), NumberStyles.None, CultureInfo.InvariantCulture, out int told) && told > 0 ? told : PhysicalCores.ParseProcCpuinfo(cpu.ToString());
        int logical = int.TryParse(V("logical"), NumberStyles.None, CultureInfo.InvariantCulture, out int l) && l > 0 ? l : 1;
        return new HostStatus(host)
        {
            Home = V("home"), User = V("user"), System = V("system"), Missing = missing,
            Cores = physical is { } n ? new(n, true, V("physical").Length > 0 ? V("system").StartsWith("Windows", StringComparison.Ordinal) ? host.Display : $"sysctl on {host.Display}" : $"/proc/cpuinfo on {host.Display}")
                                      : new(PhysicalCores.Fallback(logical), false,
                                            $"{host.Display} does not list its physical cores, so half its {logical} logical processors were assumed"),
            MemoryBytes = At(memory, 0) * 1024, AvailableBytes = At(memory, 1) * 1024, CapBytes = At(memory, 2) * 1024, ReserveBytes = At(memory, 3) * 1024,
            WorkFolder = V("work"), Writable = V("writable") == "1",
            DiskBytes = At(disk, 0) * 1024, DiskFreeBytes = At(disk, 1) * 1024,
            Lingers = V("linger") == "yes", SharedQueue = queue[0] == "1", QueueFolder = queue.Length > 1 ? queue[1] : "",
            Clock = At(Numbers(V("clock")), 0),
            Conf = new HostConf(admin.ToString(), user.ToString(), userPath.Length > 0 ? userPath : "~/.config/circuitrf/host.conf"),
            Jobs = [.. jobs.OrderBy(j => j.Number)], Past = past,
        };
    }

    private static long[] Numbers(string text)
        => [.. text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                   .Select(t => long.TryParse(t, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long v) ? v : 0)];

    private static long At(long[] n, int i) => i < n.Length ? n[i] : 0;

    // number state mem used cores secs started left kind mine   (memory in KB)
    private static HostJob? Job(string text)
    {
        string[] f = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (f.Length < 10) return null;
        var n = Numbers(string.Join(' ', f[0], f[2], f[3], f[4], f[5], f[6], f[7]));
        return new((int)n[0], f[1] == "running", n[1] * 1024, n[2] * 1024, (int)n[3], n[4], n[5], n[6], f[8], f[9] == "1");
    }

    // finished what… size cores peak seconds   (memory in KB)
    private static HostPast? PastJob(string text)
    {
        string[] f = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (f.Length < 6) return null;
        var n = Numbers(string.Join(' ', [f[0], .. f[^4..]]));
        return new(n[0], string.Join(' ', f[1..^4]), n[1], (int)n[2], n[3] * 1024, n[4]);
    }
}
