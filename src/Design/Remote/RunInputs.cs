// brief-em3d-146 R-em3d146-3 — the files a run reads, found once, for the run, its dry run and the tests.
//
// The copy on the host keeps the folders as they are here, below the folder all the files share. So every relative reference in
// every file still leads where it did, whoever wrote it and whichever reader follows it, and only a reference written as a full path has
// to be rewritten. That is why nothing is moved to a folder of its own, as an archive does with what lies outside the workspace.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CircuitRF.Core;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Devices.External;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.Workspace;

namespace CircuitRF.Design.Remote;

/// <summary>A process kit the run uses, and the folder it is in here.</summary>
/// <param name="Whole">A device of the kit is used, so the host needs the kit itself; otherwise only the files named from it.</param>
public sealed record RunKit(string Name, string Folder, bool Whole);

/// <summary>The files one run reads, and what each is called on the host.</summary>
public sealed partial class RunInputs
{
    /// <summary>A larger text is data, not a document that names others.</summary>
    private const long MostScanned = 8_000_000;

    private static readonly string[] NeverScanned =
        [".npy", ".mat", ".osdi", ".so", ".dll", ".dylib", ".cmodel", ".png", ".jpg", ".jpeg", ".svg", ".pdf", ".zip", ".stl", ".step", ".stp", ".gds", ".csv", ".gam", ".ts", ".wasm"];

    private sealed record Item(string Path, string? Text, bool Json);

    private readonly Dictionary<string, Item> _files = new(StringComparer.Ordinal);
    private readonly Queue<string> _toRead = new();
    private readonly Dictionary<string, string> _instead = new(StringComparer.Ordinal);       // a file → the one sent in its place
    private readonly List<(string Name, string Folder)> _kits = [];
    private readonly HashSet<string> _kitsUsed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _kitThere = new(StringComparer.Ordinal);
    private readonly string? _workspace;
    private readonly string _rid;

    /// <summary>The document the run is of.</summary>
    public string Main { get; }

    /// <summary>Why the run cannot go there: a model with no build for that computer and no source.</summary>
    public List<string> Refusals { get; } = [];

    private RunInputs(string main, string? workspace, string rid) => (Main, _workspace, _rid) = (main, workspace, rid);

    /// <summary>Every file the run of <paramref name="main"/> reads.</summary>
    /// <param name="text">The document as it is in the window; null: as it is on the disk.</param>
    /// <param name="also">What the run reads that no document names: an EM run's layout, its technology.</param>
    /// <param name="rid">The host's platform, <c>linux-x64</c>: which build of a compiled model is sent.</param>
    /// <param name="texts">Other documents as they are in the window.</param>
    /// <param name="workspace">The folder the run takes references from when the document is in no workspace.</param>
    public static RunInputs Of(string main, string? text, IEnumerable<string> also, string rid, IReadOnlyDictionary<string, string>? texts = null, string? workspace = null)
    {
        main = Path.GetFullPath(main);
        string? ws = workspace ?? WorkspaceRootFinder.WorkspaceDirOf(Path.GetDirectoryName(main));
        var inputs = new RunInputs(main, ws is null ? null : Path.GetFullPath(ws), rid);
        inputs.ReadWorkspace();
        var unsaved = texts?.ToDictionary(t => Path.GetFullPath(t.Key), t => t.Value, StringComparer.Ordinal) ?? [];
        if (text is not null) unsaved[main] = text;
        // A document may exist in the window only: a netlist made for this run, a file not saved yet.
        if (text is null) inputs.Add(main);
        else { inputs._files[main] = new(main, text, Path.GetExtension(main).ToLowerInvariant() != ".cnl" && DocumentFileRefs.IsDocument(main)); inputs._toRead.Enqueue(main); }
        foreach (string f in also) if (Directory.Exists(f)) inputs.AddCell(f); else inputs.Add(f);
        while (inputs._toRead.TryDequeue(out string? next)) inputs.Read(next, unsaved.GetValueOrDefault(next));
        return inputs;
    }

    /// <summary>One more file, and what it names.</summary>
    internal void Also(string path)
    {
        Add(path);
        while (_toRead.TryDequeue(out string? next)) Read(next, null);
    }

    /// <summary>A document that exists for this run only, and the files it names.</summary>
    internal void AlsoText(string path, string text)
    {
        _files[path = Path.GetFullPath(path)] = new(path, text, Json: true);
        Scan(text, path, true, found =>
        {
            if (Directory.Exists(found)) AddCell(found); else Add(found);
            return null;
        });
        while (_toRead.TryDequeue(out string? next)) Read(next, null);
    }

    /// <summary>Whether <paramref name="path"/> is sent, itself or what goes in its place.</summary>
    internal bool Has(string path) => _files.ContainsKey(path) || _instead.ContainsKey(path);

    private readonly List<(string From, string As)> _data = [];

    /// <summary>One more file, sent as its bytes are and not read for what it names: one made here for this run.</summary>
    /// <param name="at">Where the host's run looks for it, as that place is called here.</param>
    internal void Data(string from, string at) => _data.Add((Path.GetFullPath(from), Path.GetFullPath(at)));

    internal IReadOnlyList<RemoteFile> DataFiles => [.. _data.Select(d => new RemoteFile(NameOf(d.As), d.From))];

    // ── finding ──────────────────────────────────────────────────────────────────────────────

    private void ReadWorkspace()
    {
        if (_workspace is null) return;
        string cws = Path.Combine(_workspace, WorkspacePersistence.FileName);
        if (!File.Exists(cws)) return;
        // Sent, and not read for what it names: it names everything the workspace has.
        string text = File.ReadAllText(cws);
        _files[cws] = new(cws, text, Json: true);
        try
        {
            foreach (var r in WorkspacePersistence.LoadFromFile(cws).PdkRefs ?? [])
                if (!string.IsNullOrEmpty(r.Provider) && WorkspaceRefs.Resolve(r.Path, _workspace) is var dir && Directory.Exists(dir))
                    _kits.Add((r.Provider, Path.GetFullPath(dir).TrimEnd('\\', '/')));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or NotSupportedException or InvalidDataException) { }
    }

    private void Add(string path)
    {
        path = Path.GetFullPath(path);
        if (_files.ContainsKey(path) || _instead.ContainsKey(path)) return;
        if (OsdiBuilds.IsCompiled(path) && !Compiled(ref path)) return;
        if (!File.Exists(path) || !_files.TryAdd(path, new(path, null, false))) return;
        if (KitOf(path) is { } kit) _kitsUsed.Add(kit.Name);
        _toRead.Enqueue(path);
    }

    /// <summary>A compiled model is sent as the host's build of it, else as its source, which the host compiles.</summary>
    private bool Compiled(ref string path)
    {
        string neutral = OsdiBuilds.NeutralPath(path), built = OsdiBuilds.PlatformPath(neutral, _rid);
        string? send = File.Exists(built) ? built
                     : File.Exists(neutral) && OsdiBuilds.PlatformsOf(neutral).Contains(_rid) ? neutral
                     : new[] { ".va", ".vams" }.Select(e => Path.ChangeExtension(neutral, e)).FirstOrDefault(File.Exists);
        if (send is null)
        {
            string said = $"'{Path.GetFileName(neutral)}' is compiled for this computer only. The host needs its build for {_rid}, in a {_rid} folder beside it, " +
                          $"or its Verilog-A source, '{Path.GetFileNameWithoutExtension(neutral)}.va', beside it.";
            if (!Refusals.Contains(said)) Refusals.Add(said);
            return false;
        }
        if (send != path) _instead[path] = send;
        if (send != neutral) _instead[neutral] = send;
        path = send;
        return true;
    }

    /// <summary>A placed cell: its views, and through them the cells in it.</summary>
    private void AddCell(string dir)
    {
        foreach (string f in Directory.EnumerateFiles(dir).Concat(Directory.EnumerateDirectories(dir).SelectMany(Directory.EnumerateFiles)))
            if (Path.GetExtension(f).ToLowerInvariant() is ".ccell" or ".csch" or ".csym" or ".clay" or ".cem" or ".c3d" or ".cnl") Add(f);
    }

    private void Read(string path, string? unsaved)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == EmFieldDataRecord.Extension) { Add(FilesOfRecord(path)); return; }
        if (unsaved is null && (NeverScanned.Contains(ext) || TouchstoneName().IsMatch(ext) || new FileInfo(path).Length > MostScanned)) return;
        bool json = ext != ".cnl" && DocumentFileRefs.IsDocument(path);
        string text;
        try { text = unsaved ?? (json ? DocumentFileRefs.ReadText(path) : File.ReadAllText(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return; }
        if (!json && text.Contains('\0')) return;
        // Kept as text only when it differs from the file: what the window holds. A rewrite is made when it is sent.
        _files[path] = new(path, unsaved, json);
        Scan(text, path, json, found =>
        {
            if (Directory.Exists(found)) AddCell(found); else Add(found);
            return null;
        });
        foreach (var kit in _kits)
            if (Regex.IsMatch(text, "(?<![A-Za-z0-9_])" + Regex.Escape(kit.Name) + "(?![A-Za-z0-9_])")) { _kitsUsed.Add(kit.Name); _wholeKits.Add(kit.Name); }
    }

    private readonly HashSet<string> _wholeKits = new(StringComparer.OrdinalIgnoreCase);

    private void Add(IEnumerable<string> paths) { foreach (string p in paths) Add(p); }

    /// <summary>An EM result's own files: not the setup and the layout it was made from, which its record names too.</summary>
    private static IEnumerable<string> FilesOfRecord(string record)
    {
        try
        {
            var files = JsonNode.Parse(File.ReadAllText(record))?["Files"];
            return EmResultIntegrity.FilesOf(record, (string?)files?["Snp"] ?? "", (string?)files?["Npy"] ?? "", (string?)files?["Fields"]).Where(File.Exists);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return []; }
    }

    // ── the references in a text ─────────────────────────────────────────────────────────────

    [GeneratedRegex(@"^\.s\d+p$")] private static partial Regex TouchstoneName();
    [GeneratedRegex("\"((?:[^\"\\\\]|\\\\.)*)\"")] private static partial Regex JsonString();
    [GeneratedRegex("\"([^\"\r\n]*)\"|'([^'\r\n]*)'|([^\\s\"'=,;()\\[\\]{}<>]+)")] private static partial Regex Word();
    [GeneratedRegex(@"^\s*[.`]?(inc|include|lib)\b", RegexOptions.IgnoreCase)] private static partial Regex Include();

    /// <summary>Calls <paramref name="visit"/> with every file, or cell folder, <paramref name="text"/> names. What it returns takes the
    /// reference's place; null leaves it.</summary>
    private string Scan(string text, string document, bool json, Func<string, string?> visit)
    {
        string dir = Path.GetDirectoryName(document)!;
        var into = new StringBuilder();
        int at = 0;
        foreach (Match m in (json ? JsonString() : Word()).Matches(text))
        {
            var g = m.Groups[1].Success ? m.Groups[1] : m.Groups[2].Success ? m.Groups[2] : m.Groups[3];
            string value = g.Value;
            if (value.Length is < 3 or > 4096) continue;
            if (json && value.Contains('\\'))
                try { value = JsonSerializer.Deserialize<string>(m.Value) ?? ""; } catch (JsonException) { continue; }
            string before = value.StartsWith(VerilogAFileResolver.Prefix, StringComparison.Ordinal) ? VerilogAFileResolver.Prefix : "";
            value = value[before.Length..];
            bool plain = json || PathLike(value) || IsIncluded(text, m.Index);
            if (!plain || Resolve(value, dir, json) is not { } found || !MayRead(found) || visit(found) is not { } instead || instead == value) continue;
            into.Append(text, at, g.Index - at);
            string put = before + instead;
            into.Append(json ? JsonSerializer.Serialize(put)[1..^1] : put);
            at = g.Index + g.Length;
        }
        return at == 0 ? text : into.Append(text, at, text.Length - at).ToString();
    }

    /// <summary>A design may come from somebody else and name any path of this computer: what lies in a hidden folder outside the design's own
    /// (keys, sign-ins) is sent only when it is a kind of file designs read.</summary>
    private bool MayRead(string path)
    {
        if (new[] { _workspace, Path.GetDirectoryName(Main) }.Any(d => d is not null && (path == d || Under(path, d))) || KitOf(path) is not null) return true;
        return Directory.Exists(path) || RunPlaces.IsDesignFile(path) || !path.Split('/', '\\').Any(s => s.Length > 1 && s[0] == '.');
    }

    private static bool IsIncluded(string text, int at)
    {
        int line = at == 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1;
        return Include().IsMatch(text[line..at]);
    }

    /// <summary>A name with an extension that starts with a letter, or a full path. A number has neither.</summary>
    private static bool PathLike(string value)
    {
        if (value.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return false;
        string ext = Path.GetExtension(value);
        return ext.Length is >= 2 and <= 12 && char.IsLetter(ext[1]) || IsRooted(value);
    }

    private static bool IsRooted(string value) => value.Length > 3 && Path.IsPathRooted(value);

    private string? Resolve(string value, string dir, bool json)
    {
        try
        {
            if (value.StartsWith(ExternalCellRef.Scheme, StringComparison.OrdinalIgnoreCase)) return json ? Existing(ExternalCellRef.ResolveCellDir(value, dir), true) : null;
            if (value.Contains("://", StringComparison.Ordinal) || json && !PathLike(value) && !value.Contains('/')) return null;
            string native = RefPath.ToNative(value);
            if (IsRooted(native)) return Existing(Path.GetFullPath(native), json);
            foreach (string? from in new[] { dir, _workspace, _workspace is null ? null : Path.Combine(_workspace, DocumentFileRefs.ResultsFolder) })
                if (from is not null && Existing(Path.GetFullPath(Path.Combine(from, native)), json) is { } there) return there;
        }
        catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException) { }
        return null;
    }

    private static string? Existing(string? path, bool cells)
        => path is null ? null
         : File.Exists(path) ? path
         : OsdiBuilds.IsCompiled(path) && (OsdiBuilds.BuildsBeside(path).Count > 0 || File.Exists(Path.ChangeExtension(path, ".va"))) ? path
         : cells && Directory.Exists(path) && File.Exists(Path.Combine(path, ".ccell")) ? path : null;

    // ── kits ─────────────────────────────────────────────────────────────────────────────────

    private (string Name, string Folder)? KitOf(string path)
        => _kits.Where(k => Under(path, k.Folder)).Select(k => ((string, string)?)k).FirstOrDefault();

    private static bool Under(string path, string folder)
        => path.Length > folder.Length && path.StartsWith(folder, StringComparison.Ordinal) && path[folder.Length] is '/' or '\\';

    /// <summary>The kits the run uses. Their files are sent only once <see cref="KitIsThere"/> or <see cref="SendKit"/> has said so.</summary>
    public IReadOnlyList<RunKit> Kits => [.. _kits.Where(k => _kitsUsed.Contains(k.Name)).Select(k => new RunKit(k.Name, k.Folder, _wholeKits.Contains(k.Name)))];

    /// <summary>The host has the kit in <paramref name="folder"/>: nothing of it is sent.</summary>
    public void KitIsThere(RunKit kit, string folder) => _kitThere[kit.Folder] = folder.TrimEnd('/');

    /// <summary>The user said it may be copied there.</summary>
    public void SendKit(RunKit kit)
    {
        if (!kit.Whole) return;
        foreach (string f in Directory.EnumerateFiles(kit.Folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
            if (!Path.GetRelativePath(kit.Folder, f).Replace('\\', '/').StartsWith(".git/", StringComparison.Ordinal)) _files.TryAdd(Path.GetFullPath(f), new(Path.GetFullPath(f), null, false));
    }

    // ── what is sent ─────────────────────────────────────────────────────────────────────────

    private bool There(string path) => _kitThere.Keys.Any(k => Under(path, k));

    /// <summary>Every file that is sent, as it is called here.</summary>
    public IReadOnlyList<string> Paths => [.. _files.Keys.Where(f => !There(f)).Order(StringComparer.Ordinal)];

    /// <summary>The folder of the copy that stands for <see cref="Main"/>'s own, from the top of what is sent.</summary>
    public string MainName => NameOf(Main);

    private Dictionary<string, string>? _roots;

    /// <summary>For each drive, the folder all its files share.</summary>
    private Dictionary<string, string> Roots => _roots ??= Paths.Where(p => KitOf(p) is null).GroupBy(p => Path.GetPathRoot(p) ?? "").ToDictionary(g => g.Key,
        g => Common([.. g.Select(f => Path.GetDirectoryName(f)!).Append(g.Key == (Path.GetPathRoot(Main) ?? "") ? _workspace ?? Path.GetDirectoryName(Main)! : Path.GetDirectoryName(g.First())!)]),
        StringComparer.OrdinalIgnoreCase);

    internal static string Common(IReadOnlyList<string> folders)
    {
        string common = folders[0];
        foreach (string f in folders)
            while (f != common && !Under(f, common.TrimEnd('\\', '/')) && Path.GetDirectoryName(common) is { } up) common = up;
        return common;
    }

    /// <summary>What a file, or a folder of such files, is called below the folder the run's files are in on the host.</summary>
    public string NameOf(string path)
    {
        path = Path.GetFullPath(path);
        // A kit's files keep to a folder of their own, so the place it happens to have on this disk moves nothing else.
        if (_kits.FirstOrDefault(k => path == k.Folder || Under(path, k.Folder)) is { Folder: { } kit, Name: { } name })
            return "kits/" + string.Concat(name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_')) + path[kit.Length..].Replace('\\', '/');
        string drive = Path.GetPathRoot(path) ?? "";
        string root = Roots.GetValueOrDefault(drive) ?? drive;
        string rel = path == root ? "" : Path.GetRelativePath(root, path).Replace('\\', '/');
        string prefix = Roots.Count > 1 && drive.Length > 1 ? "drive-" + char.ToLowerInvariant(drive[0]) + "/" : "";
        return (prefix + (rel == "" ? "." : rel)).TrimEnd('/');
    }

    /// <summary>What <paramref name="path"/> is called there, in full.</summary>
    internal string ThereAs(string path, string top)
    {
        foreach (var (kit, folder) in _kitThere) if (path == kit || Under(path, kit)) return folder + path[kit.Length..].Replace('\\', '/');
        return top.TrimEnd('/') + "/" + NameOf(path);
    }

    /// <summary>The files as they are sent to <paramref name="top"/>, the folder there: each full path in them is that folder's.</summary>
    public IReadOnlyList<RemoteFile> Files(string top)
    {
        var sent = new List<RemoteFile>();
        foreach (string path in Paths)
        {
            var item = _files[path];
            string name = NameOf(path);
            if (Names(item) is not { } text) { sent.Add(new(name, path)); continue; }
            string copy = Path.GetFileName(path) == WorkspacePersistence.FileName ? Workspace(text, top)
                : Scan(text, path, item.Json, found =>
                {
                    string target = _instead.GetValueOrDefault(Path.GetFullPath(found), found);
                    bool same = target == found;
                    return Rewritten(text, found, same, top, target);
                });
            sent.Add(copy == text && item.Text is null ? new(name, path) : RemoteFile.Of(name, copy));
        }
        return sent;
    }

    /// <summary>The text of a file that may name others; null for data.</summary>
    private static string? Names(Item item)
    {
        if (item.Text is not null) return item.Text;
        string ext = Path.GetExtension(item.Path).ToLowerInvariant();
        bool document = item.Json || ext is ".cnl";
        if (!document && (NeverScanned.Contains(ext) || TouchstoneName().IsMatch(ext) || ext == EmFieldDataRecord.Extension || new FileInfo(item.Path).Length > MostScanned)) return null;
        try
        {
            string text = item.Json ? DocumentFileRefs.ReadText(item.Path) : File.ReadAllText(item.Path);
            return text.Contains('\0') ? null : text;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    private string? Rewritten(string text, string found, bool same, string top, string target)
    {
        // Only what would not lead there by itself: a full path, a path on another drive or in a kit, a build this computer alone has, and
        // a name Windows wrote with its own separators.
        bool asFullPath = !same || text.Contains(found, StringComparison.Ordinal) || text.Contains(found.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase)
                          || text.Contains(found.Replace("\\", "\\\\"), StringComparison.OrdinalIgnoreCase) || KitOf(found) is not null || Roots.Count > 1 || Path.DirectorySeparatorChar == '\\';
        return asFullPath ? ThereAs(target, top) : null;
    }

    /// <summary>The workspace file: its kits and the workspaces it refers to are where the host has them, and nothing else of it matters there.</summary>
    private string Workspace(string text, string top)
    {
        try
        {
            if (JsonNode.Parse(text) is not JsonObject cws) return text;
            foreach (string list in new[] { "PdkRefs", "ReferencedWorkspaces" })
                foreach (var entry in (cws[list] as JsonArray ?? []).OfType<JsonObject>())
                    if ((string?)entry["Path"] is { Length: > 0 } stored && WorkspaceRefs.Resolve(stored, _workspace!) is var full && Path.IsPathRooted(full))
                        entry["Path"] = ThereAs(Path.GetFullPath(full).TrimEnd('\\', '/'), top);
            if ((string?)cws["DefaultTechRef"] is { Length: > 0 } tech && WorkspaceRefs.Resolve(tech, _workspace!) is var ctech && File.Exists(ctech) && _files.ContainsKey(Path.GetFullPath(ctech)))
                cws["DefaultTechRef"] = ThereAs(Path.GetFullPath(ctech), top);
            return cws.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException) { return text; }
    }

    /// <summary>What was called what, for the way back.</summary>
    public RunPlaces Places(string top)
    {
        var pairs = new List<RunPlace>();
        foreach (var (kit, folder) in _kitThere) pairs.Add(new(kit, folder, RunPlaceKind.Kit));
        top = top.TrimEnd('/');
        pairs.AddRange(Paths.Select(p => new RunPlace(p, top + "/" + NameOf(p))));
        pairs.AddRange(_data.Select(d => new RunPlace(d.From, top + "/" + NameOf(d.As))));
        pairs.AddRange(_kits.Select(k => new RunPlace(k.Folder, top + "/" + NameOf(k.Folder), RunPlaceKind.Kit)));
        pairs.AddRange(Roots.Select(r => new RunPlace(r.Value.TrimEnd('\\', '/'), top + (Roots.Count > 1 && r.Key.Length > 1 ? "/drive-" + char.ToLowerInvariant(r.Key[0]) : ""), RunPlaceKind.Folder)));
        return new(top, pairs) { Workspace = _workspace };
    }
}

/// <summary>A file or a folder here, and what it is called on the host.</summary>
public sealed record RunPlace(string Here, string There, RunPlaceKind Kind = RunPlaceKind.File)
{
    public void Deconstruct(out string here, out string there) => (here, there) = (Here, There);
}

public enum RunPlaceKind
{
    /// <summary>A file that was sent.</summary>
    File,

    /// <summary>The folder the files sent have in common, however far up that is.</summary>
    Folder,

    Kit,

    /// <summary>A file, or the folder, the user's own command or setup puts results in.</summary>
    Output,
}

/// <summary>Turns the host's paths into this computer's. Kept with a run's record, so a run collected later finds its way too.</summary>
public sealed record RunPlaces(string Top, IReadOnlyList<RunPlace> Pairs)
{
    /// <summary>The run's workspace, where it has one.</summary>
    public string? Workspace { get; init; }

    // What the host says is never taken as far as the paths would lead: the folder all files share may be the home folder or the whole
    // disk, and the host is another computer, perhaps one other people use. So a file comes back only to where a run here writes, and one
    // is sent because the host asked for it only from the design's own folders.

    private static readonly StringComparison Same = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    private static readonly string[] Measured = [".npy", ".npz", ".mat", ".ts", ".cemr", ".spl", ".lpcwave"],
        Written = [".txt", ".csv", ".tsv", ".log", ".json", ".svg", ".png", ".pdf", ".html", ".md"],
        Models = [".cir", ".ckt", ".cmodel", ".csv", ".gam", ".inc", ".include", ".l", ".lib", ".mat", ".mdl", ".mod", ".model", ".net", ".npy", ".osdi", ".par", ".param", ".prm",
                  ".scs", ".sp", ".spi", ".spice", ".spl", ".lpcwave", ".sub", ".subckt", ".ts", ".tsv", ".txt", ".va", ".vams", ".vah", ".cnl", ".cemr", ".wasm", ".brep", ".map", ".step", ".stp", ".stl"];

    /// <summary>Whether a file's extension says it is one a design reads.</summary>
    internal static bool IsDesignFile(string path) => IsMeasured(path) || Models.Contains(Path.GetExtension(path).ToLowerInvariant()) || DocumentFileRefs.IsDocument(path);

    private static bool IsMeasured(string path)
        => Path.GetExtension(path).ToLowerInvariant() is var e && (Measured.Contains(e) || Regex.IsMatch(e, @"^\.s\d+p$"));

    private static bool Below(string path, string folder) => path.StartsWith(folder.TrimEnd('/', '\\') + Path.DirectorySeparatorChar, Same);

    private static bool Hidden(string path, string folder) => Path.GetRelativePath(folder, path).Split('/', '\\').Any(s => s.StartsWith('.'));

    /// <summary>The folder a path may be in by itself: the workspace with all below it, else exactly that of a file that was sent. Null: neither.</summary>
    private string? DesignFolder(string path, Func<string, string, bool> near)
    {
        if (Workspace is { } ws && Below(path, ws)) return ws;
        return Pairs.Where(p => p.Kind == RunPlaceKind.File).Select(p => Path.GetDirectoryName(p.Here)!).Distinct().FirstOrDefault(d => near(path, d));
    }

    private bool InKit(string path) => Pairs.Any(p => p.Kind == RunPlaceKind.Kit && Below(path, p.Here));

    /// <summary>Where a file the run wrote there is to be put here; null where a run here would have written no such file.</summary>
    public string? Destination(string name)
    {
        string there = Top + "/" + name;
        if (HereFrom(name) is not { } to) return null;
        var output = Pairs.Where(p => p.Kind == RunPlaceKind.Output && (there == p.There || there.StartsWith(p.There + "/", StringComparison.Ordinal))).MaxBy(p => p.There.Length);
        if (output is not null && there == output.There) return to;
        static bool IsResults(string folder) => Path.GetFileName(folder.TrimEnd('/', '\\')) == DocumentFileRefs.ResultsFolder;
        string? folder = output is not null ? Below(to, output.Here) ? output.Here : null
                       : InKit(to) ? null : DesignFolder(to, (p, d) => string.Equals(Path.GetDirectoryName(p), d, Same) || Below(p, Path.Combine(d, DocumentFileRefs.ResultsFolder)));
        if (folder is null || Hidden(to, folder)) return null;
        if (IsResults(folder) || Below(to, Path.Combine(folder, DocumentFileRefs.ResultsFolder))) return to;
        return IsMeasured(to) || Written.Contains(Path.GetExtension(to).ToLowerInvariant()) && !File.Exists(to) ? to : null;
    }

    /// <summary>Whether <paramref name="path"/>, a file here the host says it lacks, is one the run could be meant to read.</summary>
    public bool MaySend(string path)
    {
        if (!IsDesignFile(path)) return false;
        // A kit's file goes through the question every kit's files do.
        var kit = Pairs.FirstOrDefault(p => p.Kind == RunPlaceKind.Kit && Below(path, p.Here));
        string? folder = kit?.Here ?? DesignFolder(path, (p, d) => string.Equals(Path.GetDirectoryName(p), d, Same));
        return folder is not null && !Hidden(path, folder);
    }

    /// <summary><paramref name="text"/> from the host, with this computer's paths in it.</summary>
    public string Here(string text)
    {
        foreach (var (here, there) in Pairs.OrderByDescending(p => p.There.Length))
        {
            if (RemoteHost.OnDrive(there)) { text = FromDrive(text, here, there); continue; }
            if (!text.Contains(there, StringComparison.Ordinal)) continue;
            text = Path.DirectorySeparatorChar == '/' ? text.Replace(there, here, StringComparison.Ordinal)
                 : Regex.Replace(text, Regex.Escape(there) + "([^\\s'\"<>|*?]*)", m => here + m.Groups[1].Value.Replace('/', '\\'));
        }
        return text;
    }

    /// <summary>A Windows host writes a path with either separator, whichever way it was given it, and in either case.</summary>
    private static string FromDrive(string text, string here, string there)
    {
        string at = string.Join(@"[/\\]+", there.Split('/').Select(Regex.Escape));
        // A text that is one path may have spaces in its names; inside a sentence a space ends it.
        string rest = Regex.IsMatch(text, "^" + at + @"[^'""<>|*?\r\n]*$", RegexOptions.IgnoreCase) ? @"([^\r\n]*)" : @"([/\\][^\s'""<>|*?]*)?";
        return Regex.Replace(text, at + @"(?![\w-])" + rest, m => here + m.Groups[1].Value.Replace('\\', '/').Replace('/', Path.DirectorySeparatorChar), RegexOptions.IgnoreCase);
    }

    /// <summary>What a folder here is called there.</summary>
    public string There(string path)
    {
        path = Path.GetFullPath(path);
        var (here, there) = Pairs.Where(p => path == p.Here || path.StartsWith(p.Here.TrimEnd('/', '\\') + Path.DirectorySeparatorChar, StringComparison.Ordinal)).MaxBy(p => p.Here.Length)
                            ?? new(path, Top);
        return path == here ? there : there + "/" + Path.GetRelativePath(here, path).Replace('\\', '/');
    }

    /// <summary>Where a file the run wrote there belongs here, by its name below <see cref="Top"/>. Null: in no folder of this computer's, as
    /// when the files sent are on two drives and this one is in neither's.</summary>
    public string? HereFrom(string name)
    {
        string there = Top + "/" + name;
        if (Pairs.Where(p => there == p.There || there.StartsWith(p.There + "/", StringComparison.Ordinal)).MaxBy(p => p.There.Length) is not var (here, at)) return null;
        return Path.GetFullPath(here + there[at.Length..].Replace('/', Path.DirectorySeparatorChar));
    }
}
