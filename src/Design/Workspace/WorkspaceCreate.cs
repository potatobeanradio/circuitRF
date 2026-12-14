using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Revision;

namespace CircuitRF.Design.Workspace;

// ──────────────────────────────────────────────────────────────────────────────
//  WorkspaceCreate — making a workspace, once.
//
//  brief-automation-3-authoring-verbs.md R-aut3-1: `circuitrf new workspace` and File ▸ New
//  Workspace call THIS, and after this file there is exactly one implementation. An operation that
//  exists only inside a view model is not a capability (R-aut-2), and the failure the whole brief
//  exists to prevent is a headless verb that re-implements what the view model does: the two diverge
//  silently, and the first symptom is a workspace created headlessly that the GUI treats as subtly
//  malformed.
//
//  WHAT IS HERE AND WHAT IS NOT (R-aut3-2). `WorkspaceViewModel.NewWorkspace` is a dialog, a
//  dirty-work prompt, then four operations. Only the four are here — create the directory, build a
//  CwsFile, optionally copy a shipped technology's own bytes into tech/ and point DefaultTechRef at
//  it, save the .cws atomically. The dialog, the prompt, and everything the view model does AFTER
//  the save — cache resets, tree refresh, dock layout, launch action — are shell concerns and stay
//  in the shell.
//
//  THE TECHNOLOGY COPY IS PART OF THE CAPABILITY, NOT THE DIALOG (R-aut3-4). The chosen entry's own
//  RAW BYTES are written; they are not re-serialized through TechPersistence on the way, which would
//  produce a different file for no gain (R-misc-8's own reasoning: the shipped bytes ARE already
//  exactly what should land on disk).
// ──────────────────────────────────────────────────────────────────────────────

/// <summary>What a created workspace is, in paths — which is what a headless caller's next step
/// needs, since the usual next step is to read or rewrite one of them.</summary>
/// <param name="WorkspaceDir">The workspace folder.</param>
/// <param name="CwsPath">Its <c>.cws</c>.</param>
/// <param name="TechPath">The copied technology, or null when none was chosen (a perfectly valid
/// workspace that resolves to the fallback palette — <c>pcell-contract.md</c> §5's own supported
/// no-technology state).</param>
public sealed record WorkspaceCreateResult(string WorkspaceDir, string CwsPath, string? TechPath);

public static class WorkspaceCreate
{
    /// <summary>
    /// The technology a caller that says nothing gets — <see cref="TechnologyCatalog.DefaultId"/>,
    /// which is what the New Workspace dialog's combobox opens pre-selected on.
    ///
    /// <para>R-aut3-3: the headless default IS the GUI's default. A headless default that differs
    /// from the dialog's is a second product. <b>It stopped being a <c>const</c> when the default
    /// became something the user chooses</b> (Settings ▸ Technology): a constant folded at compile
    /// time would have gone on naming the shipped one in every caller that read it, silently.</para>
    /// </summary>
    public static string DefaultTechnologyId => TechnologyCatalog.DefaultId;

    /// <summary>
    /// R-sl2-13's rule, in one place: the refusal sentence for creating into a directory that cannot
    /// be written, or null when it can. Three GUI sites and the <c>new workspace</c> verb share it —
    /// the directory is named because "somewhere you picked" is not something a caller can act on.
    /// </summary>
    public static string? UnwritableParentRefusal(string? parentDir, string whatWasBeingCreated)
        => WorkspaceWritability.IsReadOnly(parentDir)
            ? $"{whatWasBeingCreated} — '{parentDir}' is read-only on this machine. Choose a location you can write to."
            : null;

    /// <summary>
    /// R-aut3-5: resolves a technology id — shipped or user-installed — or throws naming the ones
    /// that exist.
    ///
    /// <para>Not a fallback to the default. A caller that asked for a specific process and silently
    /// got another has a wrong design and no way to know.</para>
    /// </summary>
    public static TechnologyCatalogEntry ResolveTechnology(string id)
        => TechnologyCatalog.Find(id)
           ?? throw new ArgumentException(
               $"No technology named '{id}'. The available technologies are: "
               + string.Join(", ", TechnologyCatalog.All.Select(e => e.Id)) + ".",
               nameof(id));

    /// <summary>
    /// A catalog technology copied into an EXISTING workspace's <c>tech/</c>, with the material libraries it names — the
    /// copy <see cref="Create"/> makes, for a workspace that was made with none (3D editor bugs round 2: a 3D design with
    /// no technology is given one from its Choose a Technology dialog). A file already there under that name is the
    /// workspace's own and is never overwritten: its path is returned as it is.
    /// </summary>
    public static string InstallTechnology(string workspaceDir, string technologyId)
    {
        var entry = ResolveTechnology(technologyId);
        string existing = Path.Combine(workspaceDir, "tech", entry.Id + ".ctech");
        if (File.Exists(existing)) return existing;
        return CopyTechnology(workspaceDir, entry, TechnologyCatalog.LibraryFiles(entry));
    }

    /// <summary>The entry's own raw bytes into <c>tech/</c>, and each library it names where the copy's reference says.
    /// A <paramref name="displayUnit"/> replaces the copy's <c>DefaultDisplayUnit</c> and nothing else.</summary>
    private static string CopyTechnology(string workspaceDir, TechnologyCatalogEntry entry,
                                         IReadOnlyList<(string Reference, string Json)> libraries, LayoutUnit? displayUnit = null)
    {
        var techDir = Path.Combine(workspaceDir, "tech");
        Directory.CreateDirectory(techDir);
        string techPath = Path.Combine(techDir, entry.Id + ".ctech");
        string raw = TechnologyCatalog.LoadRawJson(entry);
        File.WriteAllText(techPath, displayUnit is { } u ? WithDisplayUnit(raw, u) : raw);
        WriteMaterialLibraries(techPath, libraries);
        return techPath;
    }

    /// <summary>
    /// Each library a copied technology names, written where the copy's own reference says, so the copy resolves from disk
    /// exactly as the original did. From here on it is the copy's own file: a later release's library never reaches it
    /// (R-em3d53-8d). A file already there is left alone. Shared with <c>ProcessKits.Create</c>, which copies a technology
    /// into a kit rather than a workspace.
    /// </summary>
    internal static void WriteMaterialLibraries(string techPath, IReadOnlyList<(string Reference, string Json)> libraries)
    {
        foreach (var (reference, json) in libraries)
        {
            string libPath = MaterialLibraries.ResolvePath(techPath, reference);
            Directory.CreateDirectory(Path.GetDirectoryName(libPath)!);
            if (!File.Exists(libPath)) File.WriteAllText(libPath, json);
        }
    }

    private static readonly Regex DisplayUnitProperty =
        new(@"(""DefaultDisplayUnit""\s*:\s*)""[^""]*""", RegexOptions.CultureInvariant);

    /// <summary>
    /// <paramref name="json"/> (a <c>.ctech</c>) with its <c>DefaultDisplayUnit</c> set to
    /// <paramref name="unit"/>. The one value is replaced in place, so every other byte of the copy is
    /// the shipped file's own; a technology that states no unit gains the property, re-serialized.
    /// </summary>
    internal static string WithDisplayUnit(string json, LayoutUnit unit)
    {
        if (JsonNode.Parse(json) is not JsonObject root) return json;
        if (root.ContainsKey("DefaultDisplayUnit") && DisplayUnitProperty.IsMatch(json))
            return DisplayUnitProperty.Replace(json, $"$1\"{unit}\"", 1);
        root["DefaultDisplayUnit"] = unit.ToString();
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>
    /// Creates the workspace: the directory, the optional technology copy, and the <c>.cws</c>.
    /// </summary>
    /// <param name="technologyId">
    /// A <see cref="TechnologyCatalog"/> id — shipped or user-installed — or null for a workspace
    /// with no technology. Unknown ids throw (R-aut3-5).
    /// </param>
    /// <param name="displayUnit">
    /// brief-dfr22-1 R-dfr22-1-3: the length unit the copied technology is written with — the GUI's
    /// preferred length unit, the CLI's <c>--length-unit</c> — or null for the technology's own. A
    /// preference is an ARGUMENT here: nothing below the firewall reads one. Ignored with no technology.
    /// </param>
    /// <exception cref="IOException">
    /// R-aut3-6: the target already exists. <see cref="WorkspaceLock"/>'s own header explains what is
    /// at stake when two things believe they own one <c>.cws</c> — so this neither overwrites nor
    /// merges, and the guard is here rather than only in each caller's pre-flight so that no route
    /// into workspace creation can skip it.
    /// </exception>
    /// <param name="vendorLibraries">
    /// Vendor libraries to reference from the start (brief vendorlib-1 R-vl1-4c): the GUI passes the
    /// user's own list (each entry ticked Use in new workspaces), the CLI passes only what
    /// <c>--vendor-library</c> names. A preference is an ARGUMENT here, never read from a preferences
    /// file. Nothing is read from the libraries — the reference is written, and the index is built
    /// when the workspace opens. A name given twice keeps its first path, and a folder given twice — or the process kit
    /// the workspace is created on, which <see cref="ProcessKits.ProcessKits.ApplyTo"/> adds under its own name — is
    /// referenced once: two names for one folder listed every part twice.
    /// </param>
    /// <param name="processKitDir">
    /// brief-pk-2 R-pk2-2: a process kit to design on, in place of <paramref name="technologyId"/> (which must then be
    /// null). The kit is REFERENCED, never copied: the workspace's default technology is the kit's own <c>.ctech</c> and
    /// the kit's published devices are a part library under the kit's name (<see cref="ProcessKits.ProcessKits.ApplyTo"/>).
    /// </param>
    /// <summary>A folder's full path without a trailing separator, for comparing two references to it; null if it is not
    /// a usable path.</summary>
    private static string? FullFolder(string path)
    {
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    public static WorkspaceCreateResult Create(string parentDir, string name, string? technologyId,
                                               LayoutUnit? displayUnit = null,
                                               IReadOnlyList<(string Name, string Path)>? vendorLibraries = null,
                                               string? processKitDir = null)
    {
        string workspaceDir = Path.Combine(parentDir, name);
        if (Directory.Exists(workspaceDir))
            throw new IOException($"A folder named '{name}' already exists at that location.");
        if (processKitDir is not null && technologyId is { Length: > 0 })
            throw new ArgumentException("A workspace on a process kit takes the kit's technology; name a technology or a kit, not both.");
        string? kitProblem = processKitDir is null ? null : ProcessKits.ProcessKits.Problem(processKitDir);
        if (kitProblem is not null) throw new ArgumentException(kitProblem, nameof(processKitDir));

        // Resolved BEFORE anything is created: an unknown id must not leave a half-made workspace
        // behind, and the four steps below have no rollback (the same reasoning R-sl2-13's
        // unwritable-parent refusal is placed on).
        var entry = technologyId is { Length: > 0 } id ? ResolveTechnology(id) : null;
        // A process kit offered by Settings ▸ Technology is designed on in place, exactly as one named by folder.
        if (entry is { IsProcessKit: true, KitDir: { } offeredKit })
        {
            if (ProcessKits.ProcessKits.Problem(offeredKit) is { } offeredProblem) throw new ArgumentException(offeredProblem, nameof(technologyId));
            (processKitDir, entry) = (offeredKit, null);
        }
        // brief-em3d-53 R-em3d53-1c: the libraries the technology names are read here too, for the same
        // reason — one that cannot be read must refuse before a folder exists.
        var libraries = entry is null ? [] : TechnologyCatalog.LibraryFiles(entry);

        string cwsPath = Path.Combine(workspaceDir, ".cws");
        Directory.CreateDirectory(workspaceDir);

        var cws = new CwsFile();
        string? techPath = null;
        if (entry is not null)
        {
            techPath = CopyTechnology(workspaceDir, entry, libraries, displayUnit);
            cws.DefaultTechRef = Path.GetRelativePath(workspaceDir, techPath);
        }

        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (processKitDir is not null && FullFolder(processKitDir) is { } kitFolder) folders.Add(kitFolder);
        foreach (var (libName, libPath) in vendorLibraries ?? [])
        {
            if (string.IsNullOrWhiteSpace(libName) || string.IsNullOrWhiteSpace(libPath)) continue;
            cws.VendorLibraries ??= [];
            if (cws.VendorLibraries.Any(r => string.Equals(r.Name, libName, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (FullFolder(libPath) is { } folder && !folders.Add(folder)) continue;
            cws.VendorLibraries.Add(new CwsVendorLibraryRef
            {
                Name = libName.Trim(),
                Path = WorkspaceRefs.ToStoredRef(libPath, workspaceDir),
            });
        }

        if (processKitDir is not null)
            techPath = ProcessKits.ProcessKits.ApplyTo(cws, workspaceDir, processKitDir, out _);

        WorkspacePersistence.SaveToFileAtomic(cwsPath, cws);

        // RC-3 R-rc3-11: the .gitignore and .gitattributes are written HERE, whether or not this
        // workspace ever becomes a repository. This is the one function both File > New Workspace and
        // `circuitrf new workspace` call, so writing them here means a headlessly-created workspace is
        // not a second, subtly different product. Both files are inert until there is a repository and
        // correct the moment there is — and they are NOT a substitute for R-rc3-11a's other half:
        // every workspace that already exists was created before this line, and gets them when it
        // first gains a repository instead.
        WorkspacePolicyFiles.Ensure(workspaceDir);

        return new WorkspaceCreateResult(workspaceDir, cwsPath, techPath);
    }
}
