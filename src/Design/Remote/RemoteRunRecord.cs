using System.Text.Json;
using System.Text.Json.Serialization;
using CircuitRF.Design.Cells;

namespace CircuitRF.Design.Remote;

/// <summary>What is still owed to a run on its host once this computer is done with it.</summary>
public enum RemoteDebt { None, Remove }

/// <summary>
/// brief-em3d-145 R-em3d145-15 — this computer's record of one run on a host, in the per-user state: where it is, what it was
/// started from, as it was then, and which options it ran with. It is what lets a restarted circuitRF take the run up again,
/// and it is gone when the run's results are here.
/// </summary>
public sealed record RemoteRunRecord(string Key, RemoteHost Host, RemoteWork Work, string Title, DateTimeOffset Started)
{
    /// <summary>The run's folder on the host.</summary>
    public string Folder { get; init; } = "";

    /// <summary>The document it was started from, and the setup inside it; the workspace it lies in, if any.</summary>
    public string DocumentPath { get; init; } = "";
    public string? WorkspaceCws { get; init; }
    public string ResultsRoot { get; init; } = "";

    /// <summary>The setup and the document as they were sent.</summary>
    public string SetupText { get; init; } = "";
    public string? DocumentText { get; init; }

    /// <summary>What else the run was told: each kind of work reads its own.</summary>
    public IReadOnlyDictionary<string, string> Options { get; init; } = new Dictionary<string, string>();

    /// <summary>The folder every copied file's path is relative to, as it was here.</summary>
    public string FilesRoot { get; init; } = "";
    /// <summary>Each file the run read, relative to <see cref="FilesRoot"/>, with the hash of what was sent.</summary>
    public IReadOnlyDictionary<string, string> Files { get; init; } = new Dictionary<string, string>();

    public RemoteDebt Debt { get; init; }

    [JsonIgnore]
    public string Directory => DirectoryOf(Key);

    /// <summary>Where the copies of the files it read are.</summary>
    [JsonIgnore]
    public string CopiesDirectory => Path.Combine(Directory, "files");

    public static string Root => Path.Combine(UserStateDirectory.SubDir("remote"), "runs");

    private static string DirectoryOf(string key) => Path.Combine(Root, key);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static RemoteRunRecord? Load(string key)
    {
        string f = Path.Combine(DirectoryOf(key), "run.json");
        try { return File.Exists(f) ? JsonSerializer.Deserialize<RemoteRunRecord>(File.ReadAllText(f), Json) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { return null; }
    }

    /// <summary>Every run this computer has on a host, oldest first.</summary>
    public static IReadOnlyList<RemoteRunRecord> All()
    {
        try
        {
            return !System.IO.Directory.Exists(Root) ? []
                 : [.. System.IO.Directory.EnumerateDirectories(Root).Select(d => Load(Path.GetFileName(d))).OfType<RemoteRunRecord>().OrderBy(r => r.Started)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Keeps the record, with a copy of every file in <paramref name="files"/> as it is now, or as <paramref name="unsaved"/>
    /// has it: what was sent is what was on the screen.</summary>
    public RemoteRunRecord Keep(IReadOnlyList<string> files, IReadOnlyDictionary<string, string>? unsaved = null)
    {
        Forget();
        System.IO.Directory.CreateDirectory(Directory);
        var full = files.Where(File.Exists).Select(Path.GetFullPath).Distinct(StringComparer.Ordinal).ToList();
        // Laid out from their common folder, so every relative reference between them still leads to the copy.
        string root = full.Count == 0 ? "" : Common(full.Select(f => Path.GetDirectoryName(f)!));
        var kept = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string f in full)
        {
            string rel = Path.GetRelativePath(root, f);
            if (Path.IsPathRooted(rel)) continue;        // on another drive: it is reached by its full path, and stays where it is
            string to = Path.Combine(CopiesDirectory, rel);
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            if (unsaved?.FirstOrDefault(u => Path.GetFullPath(u.Key) == f).Value is { } text) File.WriteAllText(to, text);
            else File.Copy(f, to, overwrite: true);
            kept[rel.Replace('\\', '/')] = HashOf(to)!;
        }
        var record = this with { FilesRoot = root, Files = kept };
        record.Write();
        return record;
    }

    private static string Common(IEnumerable<string> folders)
    {
        string? common = null;
        foreach (string f in folders)
        {
            common ??= f;
            while (!(f + Path.DirectorySeparatorChar).StartsWith(common.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                if (Path.GetDirectoryName(common) is { } up) common = up;
                else return common;
        }
        return common!;
    }

    private static string? HashOf(string file)
    {
        try { return RemoteFileHash(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static string RemoteFileHash(string file) => new RemoteFile("", file).Hash();

    /// <summary>The copy of a file the run read, or the file itself when it was not copied.</summary>
    public string CopyOf(string path)
    {
        string rel = Path.GetRelativePath(FilesRoot, Path.GetFullPath(path)).Replace('\\', '/');
        return Files.ContainsKey(rel) ? Path.Combine(CopiesDirectory, rel.Replace('/', Path.DirectorySeparatorChar)) : path;
    }

    /// <summary>What <see cref="CopyOf"/> gives, the other way round.</summary>
    public string OriginalOf(string path)
    {
        string rel = Path.GetRelativePath(CopiesDirectory, Path.GetFullPath(path)).Replace('\\', '/');
        return Files.ContainsKey(rel) ? Path.GetFullPath(Path.Combine(FilesRoot, rel.Replace('/', Path.DirectorySeparatorChar))) : path;
    }

    private bool? _unchanged;

    /// <summary>Where to read a file from to have it as it was sent: the file itself while nothing the run read has changed.</summary>
    public string Reading(string path) => (_unchanged ??= FilesUnchanged) ? path : CopyOf(path);

    /// <summary>Whether every file the run read is still what it was.</summary>
    private bool FilesUnchanged => Files.All(f => HashOf(Path.Combine(FilesRoot, f.Key.Replace('/', Path.DirectorySeparatorChar))) == f.Value);

    public void Write()
    {
        System.IO.Directory.CreateDirectory(Directory);
        AtomicFile.WriteAllText(Path.Combine(Directory, "run.json"), JsonSerializer.Serialize(this, Json));
    }

    /// <summary>The run is over and its results are here, or nobody wants them.</summary>
    public void Forget()
    {
        try { if (System.IO.Directory.Exists(Directory)) System.IO.Directory.Delete(Directory, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // ── who is following it ──────────────────────────────────────────────────────────────────

    /// <summary>
    /// Makes the caller the one circuitRF on this computer that follows the run <paramref name="key"/>, until what it returns is
    /// disposed or the process ends. Null when another is: two of them would each bring the results back and remove the run.
    /// </summary>
    public static IDisposable? Hold(string key)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Root);
            return new FileStream(Path.Combine(Root, key + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Whether a circuitRF on this computer is following the run now.</summary>
    [JsonIgnore]
    public bool Followed
    {
        get { using var hold = Hold(Key); return hold is null; }
    }

    // ── what is still owed ───────────────────────────────────────────────────────────────────

    private static readonly HashSet<string> Paying = [];

    /// <summary>
    /// A Stop pressed while the host was out of reach is kept in the record and delivered when it can be reached again, by this
    /// process or the next one (R-em3d145-18).
    /// </summary>
    public static void DeliverStops(Action<string>? say = null)
    {
        foreach (var record in All().Where(r => r.Debt == RemoteDebt.Remove))
        {
            lock (Paying) if (!Paying.Add(record.Key)) continue;
            _ = Task.Run(() =>
            {
                try
                {
                    var session = new SshSession(record.Host);
                    for (int i = 0; Load(record.Key) is { Debt: RemoteDebt.Remove }; i++)
                    {
                        // A run started again meanwhile is its own now, and is not stopped by the old one's order.
                        using var hold = Hold(record.Key);
                        if (hold is null) { Thread.Sleep(1000); continue; }
                        if (Load(record.Key) is not { Debt: RemoteDebt.Remove }) return;
                        if (session.Script("lost.sh", [record.Folder]).Connection is null)
                        {
                            if (Load(record.Key) is { Debt: RemoteDebt.Remove }) record.Forget();
                            say?.Invoke($"'{record.Title}' was stopped on {record.Host.Display}.");
                            return;
                        }
                        Thread.Sleep(RemoteLink.Pace[Math.Min(i, RemoteLink.Pace.Count - 1)]);
                    }
                }
                finally { lock (Paying) Paying.Remove(record.Key); }
            });
        }
    }
}
