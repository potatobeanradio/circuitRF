using System.Globalization;
using CircuitRF.Design.Cells;

namespace CircuitRF.Design.Remote;

/// <summary>One setting of a host, for every place that lists them: the file itself, Settings, the command line, the page.</summary>
/// <param name="Shown">The default, in words.</param>
/// <param name="Whole">Whether it counts whole things.</param>
public sealed record HostKey(string Name, string Shown, string Meaning, bool Whole = false, bool YesNo = false, bool Path = false);

/// <summary>
/// brief-em3d-145 R-em3d145-12 — the host's own limits: what the administrator's <c>/etc/circuitrf/host.conf</c> says, then the
/// account's <c>~/.config/circuitrf/host.conf</c>. They belong to the machine, so they are kept on it, as plain
/// <c>key = value</c> lines its supervisor reads whenever it needs one. A host needs no file at all.
/// </summary>
public sealed class HostConf
{
    public const string AdminPath = "/etc/circuitrf/host.conf";

    public static IReadOnlyList<HostKey> Keys { get; } =
    [
        new("unattended_days", "3", "Stops a job nobody has connected to for this many days. 0: never. Time in the queue does not count."),
        new("keep_results_days", "7", "Deletes a finished job's folder after this many days. 0: never."),
        new("max_jobs", "1", "Jobs solving at once.", Whole: true),
        new("max_small_jobs", "2", "Small jobs that may run beside those: under 2 GB and under 5 minutes. 0: none.", Whole: true),
        new("max_memory_gb", "all", "The most memory all jobs together may use."),
        new("memory_reserve_gb", "a tenth of the memory, at least 2", "Memory always left for the person at that computer."),
        new("max_cores", "all", "The most cores all jobs together may use.", Whole: true),
        new("accept", "yes", "no: finishes what is there and takes nothing new, for maintenance.", YesNo: true),
        new("work_folder", "~/.circuitrf/runs", "Where jobs are kept while they run. A folder on a larger disk, for field results.", Path: true),
        new("circuitrf", "the one found there", "The circuitRF that does the runs it solves itself: the program's path. Empty: the installed one is found.", Path: true),
        new("kits_folder", "none", "A folder holding process kits, each in a folder of its own name. A run uses the kit there instead of a copy sent from here.", Path: true),
    ];

    public static HostKey? Key(string name) => Keys.FirstOrDefault(k => k.Name == name);

    /// <summary>The administrator's values, then the account's, as they are written.</summary>
    public IReadOnlyDictionary<string, string> Admin { get; }
    public IReadOnlyDictionary<string, string> User { get; }

    /// <summary>The account's file, as it is.</summary>
    public string UserText { get; }

    public string UserPath { get; }

    /// <summary>What is wrong in either file: an unknown key, a value that is not one. Each leaves its default.</summary>
    public IReadOnlyList<string> Problems { get; }

    public HostConf(string adminText = "", string userText = "", string userPath = "~/.config/circuitrf/host.conf")
    {
        var problems = new List<string>();
        Admin = Read(adminText, AdminPath, problems);
        User = Read(userText, userPath, problems);
        (UserText, UserPath, Problems) = (userText, userPath, problems);
    }

    private static Dictionary<string, string> Read(string text, string file, List<string> problems)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            int eq = line.IndexOf('=');
            string key = eq < 0 ? line : line[..eq].Trim(), value = eq < 0 ? "" : line[(eq + 1)..].Trim();
            if (eq < 0) problems.Add($"{file}: '{line}' is not 'key = value'.");
            else if (Key(key) is not { } known) problems.Add($"{file}: '{key}' is not a setting circuitRF knows.");
            else if (value.Length == 0) continue;
            else if (Refusal(known, value) is { } why) problems.Add($"{file}: {why} The default is used: {known.Shown}.");
            else values[key] = value;
        }
        return values;
    }

    /// <summary>Why <paramref name="value"/> cannot be <paramref name="key"/>'s, or null. "all", where that is the default, is a value.</summary>
    public static string? Refusal(HostKey key, string value)
    {
        if (key.YesNo) return value is "yes" or "no" ? null : $"{key.Name} is yes or no, not '{value}'.";
        if (key.Path) return RemoteHost.Rooted(value) || value.StartsWith("~/", StringComparison.Ordinal) ? null : $"{key.Name} is a full path, not '{value}'.";
        if (key.Shown == "all" && value == "all") return null;
        bool number = double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double v) && v >= 0;
        if (!number) return $"{key.Name} is a number, not '{value}'.";
        if (key.Whole && v != Math.Floor(v)) return $"{key.Name} is a whole number, not '{value}'.";
        return key.Name == "max_jobs" && v < 1 ? "max_jobs is at least 1. To take no new jobs, set accept = no." : null;
    }

    public bool Locked(string key) => Admin.ContainsKey(key);

    /// <summary>What applies: the administrator's value, then the account's, then the default in words.</summary>
    public string Value(string key) => Admin.GetValueOrDefault(key) ?? User.GetValueOrDefault(key) ?? Key(key)!.Shown;

    public double Number(string key, double otherwise)
        => (Admin.GetValueOrDefault(key) ?? User.GetValueOrDefault(key)) is { } v &&
           double.TryParse(v, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double n) ? n : otherwise;

    public bool Accepts => Value("accept") != "no";

    /// <summary>
    /// The account's file with <paramref name="changes"/> made: each key's line replaced where it stands, a new one at the
    /// end, an empty value removed, every comment kept. Null with the reason when one cannot be made.
    /// </summary>
    public string? With(IEnumerable<KeyValuePair<string, string>> changes, out string? refusal)
    {
        refusal = null;
        var lines = UserText.Replace("\r", "").TrimEnd('\n').Split('\n').ToList();
        if (lines is [""]) lines.Clear();
        foreach (var (key, raw) in changes)
        {
            string value = raw.Trim();
            if (Key(key) is not { } known)
            {
                refusal = $"'{key}' is not a setting of a host. The settings are: {string.Join(", ", Keys.Select(k => k.Name))}.";
                return null;
            }
            if (Locked(key))
            {
                refusal = $"{key} is set by that computer's administrator, in {AdminPath}, and cannot be changed from here.";
                return null;
            }
            if (value.Length > 0 && (refusal = value.Any(char.IsControl) ? $"{key} is one line." : Refusal(known, value)) is not null) return null;
            bool Is(string line) => !line.TrimStart().StartsWith('#') && line.IndexOf('=') is > 0 and var i && line[..i].Trim() == key;
            int at = lines.FindIndex(Is);
            lines.RemoveAll(Is);
            if (value.Length > 0) lines.Insert(at >= 0 ? at : lines.Count, $"{key} = {value}");
        }
        return lines.Count == 0 ? "" : string.Join('\n', lines) + "\n";
    }

    /// <summary>
    /// R-em3d145-13 — changes a host's own limits, in the account's file there (<paramref name="session"/> null: on this
    /// computer). The reason nothing was changed, or null. It applies to jobs already there, whose supervisors read the file.
    /// </summary>
    public string? Change(SshSession? session, IEnumerable<KeyValuePair<string, string>> changes)
    {
        if (With(changes, out string? refusal) is not { } text) return refusal;
        if (session is not null) return session.WriteText(UserPath, text);
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(UserPath)!);
            AtomicFile.WriteAllText(UserPath, text);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e.Message; }
    }
}
