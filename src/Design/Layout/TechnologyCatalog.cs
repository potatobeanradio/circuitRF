using System.Linq;
using System.Text.Json;

namespace CircuitRF.Design.Layout;

/// <summary>Where one catalog entry's bytes live.</summary>
public enum TechnologyOrigin
{
    /// <summary>Inside the assembly — one of <see cref="ShippedTechnologies"/>.</summary>
    Shipped,

    /// <summary>A <c>.ctech</c> the user put in <see cref="TechnologyCatalog.UserDirectory"/>.</summary>
    User,

    /// <summary>
    /// A process kit the user added: a <c>.ckit</c> link in <see cref="TechnologyCatalog.UserDirectory"/> naming the kit's
    /// folder. The kit is REFERENCED, never copied — a workspace created from it designs on the kit in place, as
    /// File ▸ New Workspace's "Process kit…" row does. <see cref="TechnologyCatalogEntry.FilePath"/> is the kit's own
    /// <c>.ctech</c>, so everything that reads a catalog technology reads a kit's as it reads a user file.
    /// </summary>
    ProcessKit,
}

/// <summary>
/// One technology the New Workspace picker offers. <see cref="Id"/> is the file stem for BOTH origins
/// — it is what a <c>--tech</c> argument names, what the default preference records, and what the
/// created workspace's <c>tech/</c> file is called — so the two origins share one namespace and a
/// collision between them is refused rather than resolved (see <see cref="TechnologyCatalog.Install"/>).
/// <see cref="Name"/> is the technology's own authored name, which is what the picker DISPLAYS.
/// </summary>
public sealed record TechnologyCatalogEntry(
    string           Id,
    string           Name,
    TechnologyOrigin Origin,
    string?          ResourceName,
    string?          FilePath)
{
    /// <summary>True for a technology or process kit the user added, which are the only kinds that can be removed.</summary>
    public bool IsUserInstalled => Origin != TechnologyOrigin.Shipped;

    /// <summary>The kit's folder, for a <see cref="TechnologyOrigin.ProcessKit"/> entry; null otherwise.</summary>
    public string? KitDir { get; init; }

    /// <summary>True for a process kit, which a new workspace references rather than copies.</summary>
    public bool IsProcessKit => Origin == TechnologyOrigin.ProcessKit;
}

/// <summary>What <see cref="TechnologyCatalog.Install"/> did, or why it did nothing.</summary>
/// <param name="Entry">The installed entry, or null when <paramref name="Refusal"/> is set.</param>
/// <param name="Refusal">One sentence naming what to do instead, or null on success.</param>
public sealed record TechnologyInstallResult(TechnologyCatalogEntry? Entry, string? Refusal);

/// <summary>
/// Every technology a new workspace can be created FROM: the ones inside the assembly
/// (<see cref="ShippedTechnologies"/>) plus the ones the user installed into
/// <see cref="UserDirectory"/>, and which of them is the default.
///
/// <para><b>Why a second type rather than widening <c>ShippedTechnologies</c>.</b> That type means
/// exactly one thing — what this binary carries — and its "ship" gate test, its round-trip tests and
/// a dozen fixtures depend on that meaning. A user file appearing in <c>ShippedTechnologies.All</c>
/// would make the gate that proves circuitRF's own four technologies parse depend on what is in
/// somebody's home directory. So the catalog is the union, and the shipped list stays the shipped
/// list.</para>
///
/// <para><b>A user technology is an ordinary <c>.ctech</c> file in an ordinary folder</b>, read
/// through <see cref="TechPersistence.Deserialize"/> exactly as a workspace's own is. There is no
/// registry, no index and no manifest: the directory listing IS the list, so a technology can be put
/// there by a fab, a script or a person copying a file, and removing it is deleting it. That is the
/// same arrangement <c>ThemeResolver.UserThemesDir</c> and <c>TemplateManager.UserTemplatesDir</c>
/// already have — technologies were the one asset kind that never got the middle rung of that chain.
/// </para>
///
/// <para><b>It lives in <c>src/Design</c>, below the firewall</b>, for the reason
/// <c>ShippedTechnologies</c>' own header gives: <c>circuitrf new workspace</c> creates a workspace
/// with no display attached, and CLAUDE.md's rule for that verb is that every default is the GUI
/// dialog's. A catalog the CLI could not see would make <c>--tech</c> reject a technology the dialog
/// offers, and would make a no-<c>--tech</c> run ignore the default the user chose — a headless
/// default that differs from the dialog's is a second product.</para>
///
/// <para><b>Nothing here is cached.</b> The directory changes while the application is running — the
/// Settings tab adds and removes files in it — and a cache would need invalidating from every one of
/// those places. Each call parses a handful of small JSON files, which is what the New Workspace
/// dialog already did on every open.</para>
/// </summary>
public static class TechnologyCatalog
{
    /// <summary>
    /// The preferences key holding the id of the technology a new workspace opens on. Shared with the
    /// Settings ▸ Technology tab's writer, exactly as <c>RevisionIdentity</c>' two keys are shared
    /// with RC-4's.
    ///
    /// <para><b>This type READS the preference and never writes it.</b> <c>AppPreferencesIo</c> holds
    /// the one in-process copy of that file and writes it whole; a second writer down here would
    /// silently drop whatever the dialog had changed but not yet flushed. So the arrangement is the
    /// one <c>RevisionIdentity</c> already has — the value is read below the firewall and written by
    /// the type that owns the dialog, and the two agree by this constant.</para>
    /// </summary>
    public const string DefaultIdPreferenceKey = "default_technology_id";

    private const string Extension = ".ctech";

    /// <summary>A process kit's link file: one line of JSON, <c>{ "ProcessKit": "&lt;kit folder&gt;" }</c>, named after the kit.</summary>
    public const string KitLinkExtension = ".ckit";

    /// <summary>
    /// Where a user's own technologies live: <c>&lt;per-user state&gt;/technologies</c>. Not created
    /// here — <see cref="Install"/> creates it when there is something to put in it, so a machine
    /// where nobody has added one has no empty folder to explain.
    /// </summary>
    public static string UserDirectory => UserStateDirectory.SubDir("technologies");

    /// <summary>
    /// Shipped and user technologies together, sorted by <see cref="TechnologyCatalogEntry.Id"/> —
    /// one list, in one deterministic order, never enumeration order.
    ///
    /// <para><b>A user file that cannot be read is SKIPPED, not thrown.</b> This is on the path that
    /// opens the New Workspace dialog and the path that runs <c>new workspace</c>; a half-copied or
    /// hand-edited file in the folder must not be able to stop either. The Settings tab is where a
    /// bad file is reported, because that is where somebody is looking at it.</para>
    /// </summary>
    public static IReadOnlyList<TechnologyCatalogEntry> All
    {
        get
        {
            var list = new List<TechnologyCatalogEntry>();

            foreach (var shipped in ShippedTechnologies.All)
                list.Add(new TechnologyCatalogEntry(
                    shipped.Id, ShippedTechnologies.Load(shipped).Name,
                    TechnologyOrigin.Shipped, shipped.ResourceName, FilePath: null));

            foreach (var path in UserFiles())
            {
                if (ReadUserEntry(path) is { } entry && list.All(e => !IdEquals(e.Id, entry.Id)))
                    list.Add(entry);
            }

            // A link whose kit cannot be read is skipped as an unreadable .ctech is; KitLinkProblems says why.
            foreach (var path in UserFiles(KitLinkExtension))
            {
                if (ReadKitLink(path, out _) is { } entry && list.All(e => !IdEquals(e.Id, entry.Id)))
                    list.Add(entry);
            }

            list.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
            return list;
        }
    }

    /// <summary>The entry with this id, or null. Ids compare case-insensitively because they are file
    /// stems, and two of the three platforms circuitRF ships on do not distinguish them.</summary>
    public static TechnologyCatalogEntry? Find(string? id)
        => id is not { Length: > 0 } ? null : All.FirstOrDefault(e => IdEquals(e.Id, id));

    /// <summary>
    /// The technology a caller that says nothing gets: the user's own choice when they have made one
    /// and it still names something, otherwise <see cref="ShippedTechnologies.DefaultId"/>.
    ///
    /// <para><b>A preference naming a technology that is no longer installed FALLS BACK rather than
    /// failing</b> — removing a file must not be able to break File ▸ New Workspace, and the picker
    /// showing a different pre-selection is a visible, self-explaining state.</para>
    /// </summary>
    public static string DefaultId
    {
        get
        {
            if (PreferredDefaultId() is { } preferred && Find(preferred) is not null) return preferred;
            return ShippedTechnologies.DefaultId;
        }
    }

    /// <summary>
    /// What the preference file says, verbatim, or null when it says nothing — WITHOUT checking that
    /// it still names an installed technology. The Settings tab uses this to tell "never chosen" from
    /// "chose one that has since been removed"; everything else wants <see cref="DefaultId"/>.
    ///
    /// <para><b>Never throws.</b> A missing, truncated or wrong-shaped preferences file is an absent
    /// one — the rule <c>RevisionIdentity.FromPreferences</c> states, for the same reason: this is
    /// called on the path that creates a workspace.</para>
    /// </summary>
    public static string? PreferredDefaultId()
    {
        try
        {
            string path = UserStateDirectory.PreferencesPath;
            if (!File.Exists(path)) return null;

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (!doc.RootElement.TryGetProperty(DefaultIdPreferenceKey, out var v)) return null;
            if (v.ValueKind != JsonValueKind.String) return null;

            return v.GetString()?.Trim() is { Length: > 0 } s ? s : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>The parsed technology, from wherever this entry's bytes are.</summary>
    public static Technology Load(TechnologyCatalogEntry entry) => Load(entry, out _);

    /// <summary>
    /// As <see cref="Load(TechnologyCatalogEntry)"/>, saying in <paramref name="note"/> when a user
    /// technology's <see cref="MaterialLibraries.GenericFileName"/> was missing beside it and the built-in
    /// one was read in its place (brief-dfr26-3 R-dfr26-3-4). Installs made before the install copied that
    /// file name it and lack it; failing every import on them would punish the user for a file whose
    /// content is known. Any other missing library still refuses, as a workspace's own copy does.
    /// </summary>
    public static Technology Load(TechnologyCatalogEntry entry, out string? note)
    {
        note = null;
        if (entry.Origin == TechnologyOrigin.Shipped)
            return ShippedTechnologies.Load(new ShippedTechnologyEntry(entry.Id, entry.ResourceName!));

        string path = entry.FilePath!;
        var disk = MaterialLibraries.Disk(path);
        bool fellBack = false;
        var loader = disk with
        {
            Locate = reference =>
            {
                string located = disk.Locate(reference);
                if (!MissingGeneric(reference, located)) return located;
                fellBack = true;
                return MaterialLibraries.Shipped.Locate(reference);
            },
            Read = id => id.StartsWith(MaterialLibraries.ShippedPrefix, StringComparison.Ordinal)
                ? MaterialLibraries.Shipped.Read(id) : disk.Read(id),
            ReadInterfaces = id => id.StartsWith(MaterialLibraries.ShippedPrefix, StringComparison.Ordinal)
                ? MaterialLibraries.Shipped.ReadInterfaces!(id) : disk.ReadInterfaces?.Invoke(id),
        };
        var tech = TechPersistence.LoadFromFile(path, loader);
        if (fellBack)
            note = $"'{MaterialLibraries.ResolvePath(path, MaterialLibraries.GenericFileName)}' is missing, so "
                 + $"'{Path.GetFileName(path)}' was read with circuitRF's built-in {MaterialLibraries.GenericFileName}.";
        return tech;
    }

    /// <summary>A reference naming <see cref="MaterialLibraries.GenericFileName"/> by a bare relative name
    /// whose file is not there — the one missing library whose content is known.</summary>
    private static bool MissingGeneric(string reference, string located)
        => !Path.IsPathRooted(Core.RefPath.ToNative(reference))
        && string.Equals(Path.GetFileName(Core.RefPath.ToNative(reference)), MaterialLibraries.GenericFileName,
                         StringComparison.OrdinalIgnoreCase)
        && !File.Exists(located);

    /// <summary>True when <paramref name="ctechPath"/> sits directly in <see cref="UserDirectory"/> —
    /// where a technology is offered from, so where it must carry its libraries with it.</summary>
    public static bool IsInUserDirectory(string ctechPath)
        => string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(Path.GetFullPath(ctechPath)) ?? ""),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(UserDirectory)),
            OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The libraries a technology at <paramref name="sourcePath"/> names by a RELATIVE reference, each
    /// with the bytes it should be written with beside a copy of that technology — every path that writes
    /// a <c>.ctech</c> into <see cref="UserDirectory"/> goes through this (brief-dfr26-3 R-dfr26-3-4).
    /// A library present at the source is read from there. A missing
    /// <see cref="MaterialLibraries.GenericFileName"/> takes the built-in bytes, since that file's content
    /// is known and nothing is guessed. Any other missing library is a refusal naming it, returned in
    /// <paramref name="refusal"/> before anything is written.
    /// </summary>
    public static IReadOnlyList<(string Reference, string Json)> LibrariesToCarry(
        string sourcePath, IEnumerable<string>? references, out string? refusal)
    {
        refusal = null;
        var list = new List<(string, string)>();
        foreach (string reference in references ?? [])
        {
            if (Path.IsPathRooted(Core.RefPath.ToNative(reference))) continue;
            string from = MaterialLibraries.ResolvePath(sourcePath, reference);
            if (File.Exists(from))
                list.Add((reference, File.ReadAllText(from)));
            else if (MissingGeneric(reference, from))
                list.Add((reference, MaterialLibraries.GenericRawJson()));
            else
            {
                refusal = $"'{Path.GetFileName(sourcePath)}' names the material library '{reference}', which is not "
                        + $"at '{from}'. Put the library there, or remove it from the technology, and try again.";
                return [];
            }
        }
        return list;
    }

    /// <summary>Writes each of <paramref name="libraries"/> where <paramref name="targetPath"/>'s own
    /// reference lands, never over a file already there — that one is the user's.</summary>
    public static void WriteLibrariesBeside(string targetPath, IReadOnlyList<(string Reference, string Json)> libraries)
    {
        foreach (var (reference, json) in libraries)
        {
            string to = MaterialLibraries.ResolvePath(targetPath, reference);
            if (File.Exists(to)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.WriteAllText(to, json);
        }
    }

    /// <summary>
    /// The still-authored JSON bytes — what <see cref="Workspace.WorkspaceCreate"/> writes verbatim
    /// into the new workspace's own <c>tech/</c> folder. A user technology copies exactly as a shipped
    /// one does, so from the moment the workspace exists the two are indistinguishable, which is the
    /// property that makes a workspace portable to a machine that never had the file.
    /// </summary>
    public static string LoadRawJson(TechnologyCatalogEntry entry)
        => entry.Origin == TechnologyOrigin.Shipped
            ? ShippedTechnologies.LoadRawJson(new ShippedTechnologyEntry(entry.Id, entry.ResourceName!))
            : File.ReadAllText(entry.FilePath!);

    /// <summary>
    /// The libraries an entry's technology names by a RELATIVE reference, each with its authored bytes —
    /// what <see cref="Workspace.WorkspaceCreate"/> copies beside the technology so the copied
    /// <c>.ctech</c>'s references still resolve on disk (brief-em3d-53 R-em3d53-1c). An absolute
    /// reference is not copied: it already names one file wherever the copy lands. Throws for a named
    /// library that cannot be read, before anything is written — except a user technology's missing
    /// <see cref="MaterialLibraries.GenericFileName"/>, which takes the built-in bytes.
    /// </summary>
    public static IReadOnlyList<(string Reference, string Json)> LibraryFiles(TechnologyCatalogEntry entry)
    {
        var refs = TechPersistence.DeserializeUnresolved(LoadRawJson(entry)).MaterialLibraries ?? [];
        var list = new List<(string, string)>();
        foreach (string reference in refs)
        {
            if (Path.IsPathRooted(Core.RefPath.ToNative(reference))) continue;
            string json;
            if (entry.Origin == TechnologyOrigin.Shipped)
                json = MaterialLibraries.ShippedRawJson(Path.GetFileName(Core.RefPath.ToNative(reference)));
            else
            {
                // R-dfr26-3-4: a user technology missing its generic library takes the built-in one,
                // as Load does, so the workspace copy resolves rather than the import failing.
                string from = MaterialLibraries.ResolvePath(entry.FilePath!, reference);
                json = MissingGeneric(reference, from) ? MaterialLibraries.GenericRawJson() : File.ReadAllText(from);
            }
            list.Add((reference, json));
        }
        return list;
    }

    /// <summary>
    /// Copies <paramref name="sourcePath"/> into <see cref="UserDirectory"/> so it is offered for
    /// every new workspace from now on.
    ///
    /// <para><b>It is PARSED before it is copied.</b> A file that does not read as a technology would
    /// otherwise sit in the list and fail at the moment somebody created a workspace with it — far
    /// from the action that put it there.</para>
    ///
    /// <para><b>An id already in the catalog is a REFUSAL, never a replacement and never a second
    /// row.</b> Shadowing a shipped id is the tempting alternative and it is worse than it looks: the
    /// id is what a <c>.cws</c>, a <c>--tech</c> argument and the default preference all record, so
    /// one id meaning different bytes on two machines makes a design's own history disagree with
    /// itself. The refusal names the collision and the remedy, which is a different file name — and a
    /// user who genuinely wants to replace their own installed one removes it first, deliberately.
    /// </para>
    /// </summary>
    public static TechnologyInstallResult Install(string sourcePath)
    {
        string id = Path.GetFileNameWithoutExtension(sourcePath);
        if (id.Length == 0)
            return new TechnologyInstallResult(null, $"'{sourcePath}' has no file name to take an id from.");

        if (!string.Equals(Path.GetExtension(sourcePath), Extension, StringComparison.OrdinalIgnoreCase))
            return new TechnologyInstallResult(null,
                $"'{Path.GetFileName(sourcePath)}' is not a {Extension} file. Technologies are installed from the "
              + $"{Extension} a workspace's tech/ folder holds, or one saved from the technology editor.");

        string json;
        Technology tech;
        try
        {
            json = File.ReadAllText(sourcePath);
            tech = TechPersistence.Deserialize(json);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
                                     or InvalidDataException or FormatException)
        {
            return new TechnologyInstallResult(null,
                $"'{Path.GetFileName(sourcePath)}' could not be read as a technology: {e.Message}");
        }

        // brief-dfr26-3 R-dfr26-3-4: the libraries it names by a relative reference come with it — read
        // BEFORE anything is written, so a refusal leaves no half-installed technology behind.
        IReadOnlyList<(string Reference, string Json)> libraries;
        string? missing;
        try { libraries = LibrariesToCarry(sourcePath, tech.MaterialLibraries, out missing); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new TechnologyInstallResult(null,
                $"A material library '{Path.GetFileName(sourcePath)}' names could not be read: {e.Message}");
        }
        if (missing is not null) return new TechnologyInstallResult(null, missing);

        if (Find(id) is { } clash)
            return new TechnologyInstallResult(null, clash.IsUserInstalled
                ? $"A technology called '{id}' is already installed. Remove it first, or rename the file you are "
                + "adding — the file name is the id a workspace records, so two of them cannot share one."
                : $"'{id}' is the id of a technology circuitRF ships. Rename the file you are adding — the file "
                + "name is the id a workspace records, so a shipped one cannot be replaced in place.");

        try
        {
            Directory.CreateDirectory(UserDirectory);
            string target = Path.Combine(UserDirectory, id + Extension);

            // The SOURCE bytes, not a re-serialization: what a fab authored is what should be offered,
            // and a round trip through the writer would quietly normalise a file nobody asked us to
            // touch. ShippedTechnologies.LoadRawJson makes the same choice for the same reason.
            File.WriteAllText(target, json);

            // brief-em3d-53: the libraries it names by a relative reference come with it, or the
            // installed copy would refuse to load for want of a file left behind.
            WriteLibrariesBeside(target, libraries);

            return new TechnologyInstallResult(
                new TechnologyCatalogEntry(id, tech.Name, TechnologyOrigin.User, ResourceName: null, target),
                null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new TechnologyInstallResult(null,
                $"'{Path.GetFileName(sourcePath)}' could not be copied to {UserDirectory}: {e.Message}");
        }
    }

    /// <summary>
    /// Offers the process kit at <paramref name="kitDir"/> for every new workspace from now on, by writing a link to it
    /// in <see cref="UserDirectory"/>. The kit itself is neither copied nor changed. Its id is the kit's name (its
    /// technology file's stem), the name its devices are placed under; an id already in the catalog is refused as
    /// <see cref="Install"/> refuses one.
    /// </summary>
    public static TechnologyInstallResult InstallKit(string kitDir)
    {
        string dir = Path.GetFullPath(kitDir);
        if (ProcessKits.ProcessKits.Problem(dir) is { } problem) return new TechnologyInstallResult(null, problem);
        string id = ProcessKits.ProcessKits.NameOf(dir);
        if (Find(id) is { } clash)
            return new TechnologyInstallResult(null, clash.IsProcessKit
                ? $"The process kit '{id}' is already offered, from {clash.KitDir}. Remove it first to offer this one instead."
                : $"'{id}' is already the id of a technology here; a process kit is offered under its technology file's name, "
                + "so two of them cannot share one. Remove or rename the other one first.");
        try
        {
            Directory.CreateDirectory(UserDirectory);
            string link = Path.Combine(UserDirectory, id + KitLinkExtension);
            File.WriteAllText(link, JsonSerializer.Serialize(new Dictionary<string, string> { ["ProcessKit"] = dir }) + "\n");
            return ReadKitLink(link, out string? why) is { } entry
                ? new TechnologyInstallResult(entry, null)
                : new TechnologyInstallResult(null, why ?? $"'{dir}' could not be read as a process kit.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new TechnologyInstallResult(null, $"A link to '{dir}' could not be written in {UserDirectory}: {e.Message}");
        }
    }

    /// <summary>Each process-kit link in <see cref="UserDirectory"/> that is not offered, and why — a kit folder that was
    /// moved, deleted or is on a drive not mounted. The Settings tab lists them so they can be removed, since
    /// <see cref="All"/> skips them. <c>KitDir</c> is where the kit was, or null when the link itself cannot be read.</summary>
    public static IReadOnlyList<(string Id, string LinkPath, string? KitDir, string Problem)> KitLinkProblems()
    {
        var list = new List<(string, string, string?, string)>();
        foreach (var path in UserFiles(KitLinkExtension))
            if (ReadKitLink(path, out string? why, out string? dir) is null)
                list.Add((Path.GetFileNameWithoutExtension(path), path, dir, why ?? "It could not be read."));
        return list;
    }

    /// <summary>
    /// Deletes an installed technology's file. Returns null on success, or one sentence saying why not.
    ///
    /// <para><b>Workspaces already created are untouched</b>, because each holds its own copy — that is
    /// what <see cref="LoadRawJson"/> exists for. What is lost is the offer of it for the NEXT one.</para>
    /// </summary>
    public static string? Uninstall(string id)
    {
        // A process kit's LINK is deleted, never the kit; a link whose kit is gone is still removable.
        string link = Path.Combine(UserDirectory, id + KitLinkExtension);
        if (File.Exists(link))
        {
            try { File.Delete(link); return null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return $"'{link}' could not be deleted: {e.Message}";
            }
        }

        if (Find(id) is not { } entry)
            return $"No technology called '{id}' is installed.";

        if (!entry.IsUserInstalled)
            return $"'{id}' is one of the technologies circuitRF ships and cannot be removed.";

        try
        {
            File.Delete(entry.FilePath!);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"'{entry.FilePath}' could not be deleted: {e.Message}";
        }
    }

    // ── Reading the user directory ────────────────────────────────────────────

    private static IEnumerable<string> UserFiles(string extension = Extension)
    {
        string dir = UserDirectory;
        string[] paths;
        try
        {
            if (!Directory.Exists(dir)) return [];
            paths = Directory.GetFiles(dir, "*" + extension);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }

        Array.Sort(paths, StringComparer.OrdinalIgnoreCase);
        return paths;
    }

    private static TechnologyCatalogEntry? ReadUserEntry(string path)
    {
        try
        {
            var tech = TechPersistence.Deserialize(File.ReadAllText(path));
            return new TechnologyCatalogEntry(
                Path.GetFileNameWithoutExtension(path), tech.Name, TechnologyOrigin.User,
                ResourceName: null, path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
                                     or InvalidDataException or FormatException)
        {
            return null;
        }
    }

    private static TechnologyCatalogEntry? ReadKitLink(string path, out string? problem) => ReadKitLink(path, out problem, out _);

    private static TechnologyCatalogEntry? ReadKitLink(string path, out string? problem, out string? kitDir)
    {
        problem = kitDir = null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("ProcessKit", out var v) || v.ValueKind != JsonValueKind.String
                || v.GetString() is not { Length: > 0 } dir)
            {
                problem = $"'{Path.GetFileName(path)}' names no process kit folder";
                return null;
            }
            kitDir = dir;
            if (ProcessKits.ProcessKits.Problem(dir) is { } why) { problem = why; return null; }
            string ctech = ProcessKits.ProcessKits.TechnologyPath(dir)!;
            var tech = TechPersistence.Deserialize(File.ReadAllText(ctech));
            return new TechnologyCatalogEntry(Path.GetFileNameWithoutExtension(path), tech.Name, TechnologyOrigin.ProcessKit,
                                              ResourceName: null, ctech) { KitDir = Path.GetFullPath(dir) };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
                                     or InvalidDataException or FormatException)
        {
            problem = e.Message;
            return null;
        }
    }

    private static bool IdEquals(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
