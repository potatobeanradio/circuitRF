using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.VendorLibraries;
using CircuitRF.Design.VendorLibraries.ModelLibrary;
using CircuitRF.Design.Workspace;

namespace CircuitRF.Design.ProcessKits;

// ──────────────────────────────────────────────────────────────────────────────
//  ProcessKits — a semiconductor process as a folder (brief-pk-2-process-kit-folder.md).
//
//      <kit>/
//        <name>.ctech      the process: layers, stackup, rules, Sources, Stated, UncheckedRules, Devices
//        models/           the .cmodel files the Devices entries name
//        fits/             the Model Composer .cmc documents that produced them
//        Devices/<name>/   each device published as a library part (`export part … --library <kit>
//                          --category Devices --part <name>`), which is what a schematic places
//
//  A WORKSPACE REFERENCES A KIT; IT NEVER COPIES ONE (R-pk2-2, decision A). Its default technology is the
//  kit's own .ctech, and the kit folder is one of its part libraries under the kit's name — the
//  vendor-library reference, unchanged, so a placed device is `vendormodel://<kit>/Devices/<name>` and
//  resolves by NAME. A device is refitted after a design starts; a copied .ctech would go on naming
//  models it no longer describes, and every copy of a fixed rule would stay unfixed.
//
//  ONE function for each operation, called by File ▸ New ▸ Process Kit, New Workspace and `circuitrf new`
//  (root CLAUDE.md: an operation that lives only in a view model is not a capability).
// ──────────────────────────────────────────────────────────────────────────────

/// <summary>What a created process kit is, in paths.</summary>
public sealed record ProcessKitCreateResult(string KitDir, string CtechPath, string ModelsDir, string FitsDir);

/// <summary>What adding a process kit to a workspace did.</summary>
/// <param name="Name">The kit's name, which is also the part library its devices are placed from.</param>
/// <param name="TechnologyPath">The kit's <c>.ctech</c>.</param>
/// <param name="Parts">The published devices the workspace can now place; 0 when the kit has none yet.</param>
/// <param name="TechnologyChanged">Whether the workspace's default technology was re-pointed at the kit's.</param>
/// <param name="Notes">What the caller should tell the user.</param>
public sealed record ProcessKitAddResult(string Name, string TechnologyPath, int Parts, bool TechnologyChanged, IReadOnlyList<string> Notes);

/// <summary>A placed kit device whose parameter is outside the range its process validates.</summary>
/// <param name="Instance">The schematic instance.</param>
/// <param name="Message">The sentence, naming the parameter, its value and the validated range.</param>
public sealed record ProcessDeviceFinding(string Instance, string Message);

public static class ProcessKits
{
    /// <summary>The kit's fitted models.</summary>
    public const string ModelsFolder = "models";

    /// <summary>The Model Composer documents the models were fitted with.</summary>
    public const string FitsFolder = "fits";

    /// <summary>The category a device is published under, so a placed device is <c>Devices/&lt;name&gt;</c> in the kit.</summary>
    public const string DevicesCategory = "Devices";

    /// <summary>A technology file's extension.</summary>
    public const string TechExtension = ".ctech";

    /// <summary>The <c>startFrom</c> that asks for an empty technology.</summary>
    public const string StartFromNone = "none";

    // ── What a kit is (R-pk2-1) ──────────────────────────────────────────────────────────────────

    /// <summary>The one <c>.ctech</c> directly in <paramref name="dir"/>, or null when there is none or more than one.</summary>
    public static string? TechnologyPath(string dir)
    {
        if (!Directory.Exists(dir)) return null;
        var found = Directory.GetFiles(dir, "*" + TechExtension, SearchOption.TopDirectoryOnly);
        return found.Length == 1 ? Path.GetFullPath(found[0]) : null;
    }

    /// <summary>The kit's name: its technology file's stem. The name its devices are placed under.</summary>
    public static string NameOf(string kitDir)
        => Path.GetFileNameWithoutExtension(TechnologyPath(kitDir) ?? kitDir.TrimEnd('/', '\\'));

    /// <summary>
    /// Is <paramref name="dir"/> a process kit — exactly one <c>.ctech</c>, which either carries process fields
    /// (<see cref="TechProcess.IsProcess"/>) or sits beside the <c>models/</c> and <c>fits/</c> folders
    /// <see cref="Create"/> makes. The one rule, used everywhere a kit is recognised.
    /// </summary>
    public static bool IsKit(string dir) => Problem(dir) is null;

    /// <summary>
    /// The process kit <paramref name="dir"/> is, or the one that is all it holds — what unzipping leaves when the zip is named after the
    /// kit and holds the kit's folder. Null when it is neither. A folder with anything of its own beside the kit is not a wrapper.
    /// </summary>
    public static string? FolderOf(string dir)
    {
        if (IsKit(dir)) return dir;
        try
        {
            if (!Directory.Exists(dir) || Directory.EnumerateFiles(dir).Any(f => !Path.GetFileName(f).StartsWith('.'))) return null;
            var inside = Directory.EnumerateDirectories(dir)
                .Where(d => !Path.GetFileName(d).StartsWith('.') && !Workspace.ReservedFolders.IsReserved(d)).Take(2).ToList();
            return inside.Count == 1 && IsKit(inside[0]) ? inside[0] : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Why <paramref name="dir"/> is not a process kit, or null when it is.</summary>
    public static string? Problem(string dir)
    {
        if (!Directory.Exists(dir)) return $"'{dir}' is not a folder.";
        var techs = Directory.GetFiles(dir, "*" + TechExtension, SearchOption.TopDirectoryOnly);
        if (techs.Length == 0) return $"'{dir}' holds no technology file ({TechExtension}), so it is not a process kit.";
        if (techs.Length > 1)
            return $"'{dir}' holds {techs.Length} technology files ({string.Join(", ", techs.Select(Path.GetFileName))}); a process kit holds one.";
        if (Directory.Exists(Path.Combine(dir, ModelsFolder)) && Directory.Exists(Path.Combine(dir, FitsFolder))) return null;
        try
        {
            return TechProcess.IsProcess(TechPersistence.LoadFromFile(techs[0])) ? null
                : $"'{dir}' holds a technology with no process description (Devices or Sources) and no {ModelsFolder}/ and {FitsFolder}/ folders, so it is not a process kit.";
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            return $"'{Path.GetFileName(techs[0])}' could not be read ({ex.Message}).";
        }
    }

    /// <summary>
    /// Every process kit the workspace at <paramref name="workspaceRoot"/> references, as full paths in <c>.cws</c> order: each
    /// part library that is a kit, then the folder of a default technology that is one. A kit lives outside the workspace that
    /// uses it (decision A), so anything the kit carries beside its technology — its PCell generators — is found through this.
    /// Empty for a workspace with no <c>.cws</c> or one this build cannot read.
    /// </summary>
    public static IReadOnlyList<string> ReferencedBy(string workspaceRoot)
    {
        var found = new List<string>();
        CwsFile cws;
        try { cws = WorkspacePersistence.LoadFromFile(Path.Combine(workspaceRoot, WorkspacePersistence.FileName)); }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException) { return found; }

        void Add(string? dir)
        {
            if (dir is null) return;
            try
            {
                dir = Path.GetFullPath(dir);
                if (IsKit(dir) && !found.Contains(dir, StringComparer.OrdinalIgnoreCase)) found.Add(dir);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }
        }

        foreach (var r in cws.VendorLibraries ?? [])
            Add(WorkspaceRefs.ResolveExternalRef(r.Path, workspaceRoot));
        if (cws.DefaultTechRef is { Length: > 0 } tech)
            try { Add(Path.GetDirectoryName(WorkspaceRefs.ResolveExternalRef(tech, workspaceRoot) ?? CircuitRF.Core.RefPath.Resolve(workspaceRoot, tech))); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }
        return found;
    }

    // ── Creating one (R-pk2-1) ───────────────────────────────────────────────────────────────────

    /// <summary>
    /// Creates a process kit in <paramref name="kitDir"/>: <c>&lt;name&gt;.ctech</c>, <c>models/</c> and <c>fits/</c>.
    /// The technology is the shipped (or installed) entry <paramref name="startFrom"/> names — its own bytes with the name
    /// changed, and the material libraries it names beside it, as New Workspace copies one — or an empty technology for
    /// <see cref="StartFromNone"/>. Null is the catalog's default.
    /// </summary>
    /// <exception cref="IOException">The folder is already a process kit, or holds anything at all.</exception>
    /// <exception cref="ArgumentException">The name cannot name a kit, or <paramref name="startFrom"/> names no technology.</exception>
    public static ProcessKitCreateResult Create(string kitDir, string name, string? startFrom = null)
    {
        kitDir = Path.GetFullPath(kitDir);
        name = (name ?? "").Trim();
        if (NameValidator.Validate(name) is { } bad) throw new ArgumentException($"'{name}' cannot name a process kit: {bad}", nameof(name));
        if (VendorLibraryRefs.NameProblem(name) is { } badLib) throw new ArgumentException(badLib, nameof(name));

        if (Directory.Exists(kitDir))
        {
            if (IsKit(kitDir)) throw new IOException($"'{kitDir}' is already a process kit ({NameOf(kitDir)}).");
            var inside = Directory.EnumerateFileSystemEntries(kitDir).Select(Path.GetFileName).Take(6).ToList();
            if (inside.Count > 0)
                throw new IOException($"'{kitDir}' is not empty and is not a process kit — it holds "
                    + string.Join(", ", inside.Take(5)) + (inside.Count > 5 ? ", …" : "") + ". Choose an empty folder.");
        }

        // Resolved before anything is written, so an unknown id leaves no half-made kit behind.
        bool none = string.Equals(startFrom, StartFromNone, StringComparison.OrdinalIgnoreCase);
        var entry = none ? null : WorkspaceCreate.ResolveTechnology(startFrom is { Length: > 0 } s ? s : WorkspaceCreate.DefaultTechnologyId);
        var libraries = entry is null ? [] : TechnologyCatalog.LibraryFiles(entry);

        Directory.CreateDirectory(kitDir);
        string models = Directory.CreateDirectory(Path.Combine(kitDir, ModelsFolder)).FullName;
        string fits = Directory.CreateDirectory(Path.Combine(kitDir, FitsFolder)).FullName;
        string techPath = Path.Combine(kitDir, name + TechExtension);
        if (entry is null)
            File.WriteAllText(techPath, TechPersistence.Serialize(new Technology { Name = name }));
        else
        {
            File.WriteAllText(techPath, WithName(TechnologyCatalog.LoadRawJson(entry), name));
            WorkspaceCreate.WriteMaterialLibraries(techPath, libraries);
        }
        return new ProcessKitCreateResult(kitDir, techPath, models, fits);
    }

    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// <paramref name="json"/> (a <c>.ctech</c>) with its top-level <c>Name</c> set to <paramref name="name"/>. The one value
    /// is replaced in place, so every other byte is the original's — the reasoning <see cref="WorkspaceCreate"/>'s display
    /// unit takes; a file whose first <c>Name</c> is not the top-level one is re-serialized instead.
    /// </summary>
    internal static string WithName(string json, string name)
    {
        if (JsonNode.Parse(json) is not JsonObject root) return json;
        var first = new Regex(@"(""Name""\s*:\s*)""(?:[^""\\]|\\.)*""", RegexOptions.CultureInvariant).Match(json);
        if (first.Success)
        {
            string replaced = json[..first.Index] + first.Groups[1].Value + JsonSerializer.Serialize(name, Relaxed)
                            + json[(first.Index + first.Length)..];
            if (JsonNode.Parse(replaced) is JsonObject check && check["Name"]?.GetValue<string>() == name) return replaced;
        }
        root["Name"] = name;
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    // ── A workspace on a kit (R-pk2-2) ───────────────────────────────────────────────────────────

    /// <summary>
    /// Points <paramref name="cws"/> at the kit: its default technology becomes the kit's <c>.ctech</c> (stored relative
    /// inside the workspace, absolute outside it — <see cref="WorkspaceRefs.ToStoredRef"/>), and the kit becomes a part
    /// library named <see cref="NameOf"/> once it holds a published device. A kit with none yet is noted, not refused: its
    /// passives work from the technology alone (R-pk2-4), and adding the kit again after publishing adds the library.
    /// Returns the kit's <c>.ctech</c>.
    /// </summary>
    public static string ApplyTo(CwsFile cws, string workspaceDir, string kitDir, out IReadOnlyList<string> notes)
    {
        var added = AddTo(cws, workspaceDir, kitDir, useTechnology: true);
        notes = added.Notes;
        return added.TechnologyPath;
    }

    /// <summary>How a workspace's default technology stands against a kit's, which decides whether adding the kit has
    /// anything to ask.</summary>
    public enum TechnologyState
    {
        /// <summary>The workspace has no default technology, or one that no longer resolves: taking the kit's changes the
        /// meaning of nothing.</summary>
        None,
        /// <summary>The default already is the kit's <c>.ctech</c>.</summary>
        Same,
        /// <summary>The default is another technology, which layouts may already follow.</summary>
        Different,
    }

    /// <summary>Where <paramref name="cws"/>'s default technology stands against the kit at <paramref name="kitDir"/>.</summary>
    public static TechnologyState TechnologyStateOf(CwsFile cws, string workspaceDir, string kitDir)
    {
        if (cws.DefaultTechRef is not { Length: > 0 } stored || TechnologyPath(kitDir) is not { } kitTech) return TechnologyState.None;
        try
        {
            string current = WorkspaceRefs.ResolveExternalRef(stored, workspaceDir) ?? CircuitRF.Core.RefPath.Resolve(workspaceDir, stored);
            if (!File.Exists(current)) return TechnologyState.None;
            return string.Equals(Path.GetFullPath(current), Path.GetFullPath(kitTech), StringComparison.OrdinalIgnoreCase)
                ? TechnologyState.Same
                : TechnologyState.Different;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return TechnologyState.None; }
    }

    /// <summary>
    /// Adds the kit at <paramref name="kitDir"/> to a workspace that already exists — the same two halves New Workspace
    /// gives one created on a kit: its published devices as a part library under <see cref="NameOf"/>, and, when
    /// <paramref name="useTechnology"/>, its <c>.ctech</c> as the default technology. Keeping the current technology is a
    /// real choice, not a failure: the devices still place and simulate, and only layouts draw on another process. Every
    /// door that takes a folder — Manage Libraries ▸ Add, File ▸ Import ▸ PDK, Add Vendor Library and
    /// <c>circuitrf import pdk</c> — calls this, so a kit added late is the same workspace as one created on it.
    /// </summary>
    public static ProcessKitAddResult AddTo(CwsFile cws, string workspaceDir, string kitDir, bool useTechnology)
    {
        kitDir = Path.GetFullPath(kitDir);
        if (Problem(kitDir) is { } why) throw new ArgumentException(why, nameof(kitDir));
        string techPath = TechnologyPath(kitDir)!;
        var said = new List<string>();
        bool technologyChanged = false;
        if (useTechnology && TechnologyStateOf(cws, workspaceDir, kitDir) != TechnologyState.Same)
        {
            cws.DefaultTechRef = WorkspaceRefs.ToStoredRef(techPath, workspaceDir);
            technologyChanged = true;
        }

        string name = NameOf(kitDir);
        var refs = cws.VendorLibraries ?? [];
        var build = VendorLibraryRefs.AddOrRepair(workspaceDir, refs, kitDir, name, out _);
        if (build is null)
            said.Add($"The process kit '{name}' has no published device yet, so it adds no parts — only its technology. "
                   + "Publish a device (export part <model> --library <kit> --category Devices --part <device>) and add the kit again.");
        else
            cws.VendorLibraries = refs;
        return new ProcessKitAddResult(name, techPath, build?.Entries.Count ?? 0, technologyChanged, said);
    }

    /// <summary>
    /// After a part-library reference changed — the kit moved and was added again under its name — re-points a default
    /// technology that no longer resolves at the kit that now holds a technology of the same file name. Returns true when
    /// it changed anything. A default that still resolves is the workspace's own choice and is never touched.
    /// </summary>
    public static bool Follow(CwsFile cws, string workspaceDir)
    {
        if (cws.DefaultTechRef is not { Length: > 0 } stored || cws.VendorLibraries is not { Count: > 0 } refs) return false;
        string wanted;
        try
        {
            string resolved = WorkspaceRefs.ResolveExternalRef(stored, workspaceDir) ?? CircuitRF.Core.RefPath.Resolve(workspaceDir, stored);
            if (File.Exists(resolved)) return false;
            wanted = Path.GetFileName(resolved);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }

        foreach (var r in refs)
        {
            if (WorkspaceRefs.ResolveExternalRef(r.Path, workspaceDir) is not { } root || !IsKit(root)) continue;
            string tech = TechnologyPath(root)!;
            if (!string.Equals(Path.GetFileName(tech), wanted, StringComparison.OrdinalIgnoreCase)) continue;
            cws.DefaultTechRef = WorkspaceRefs.ToStoredRef(tech, workspaceDir);
            return true;
        }
        return false;
    }

    // ── A placed device inside its validated range (R-pk2-3) ─────────────────────────────────────

    /// <summary>
    /// Every placed kit device whose parameter is outside the range or step its kit's <c>Devices</c> entry validates. A
    /// device is a placed model part (<c>vendormodel://&lt;library&gt;/…/&lt;device&gt;</c>) of a library that is a process
    /// kit; the parameter checked is <see cref="ProcessDeviceParameter.Instance"/> (or its <c>Name</c>). Only a value
    /// written as a plain number is checked: an expression is the design's, resolved at elaboration. A library that does
    /// not resolve is reported by the part's own resolution, not here.
    /// </summary>
    public static IReadOnlyList<ProcessDeviceFinding> InstanceProblems(IEnumerable<EditableComponent> components, string schematicDir)
    {
        var findings = new List<ProcessDeviceFinding>();
        string? wsRoot = WorkspaceRootFinder.WorkspaceDirOf(schematicDir);
        if (wsRoot is null) return findings;
        var techs = new Dictionary<string, Technology?>(StringComparer.OrdinalIgnoreCase);

        foreach (var comp in components)
        {
            if (!VendorModelRefs.TryParse(comp.CellRef, out string library, out string rel, out _)) continue;
            if (!techs.TryGetValue(library, out var tech))
            {
                tech = null;
                if (VendorLibraryRefs.ResolveLibraryRoot(wsRoot, library, out _) is { } root && IsKit(root))
                    try { tech = TechPersistence.LoadFromFile(TechnologyPath(root)!); }
                    catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException) { tech = null; }
                techs[library] = tech;
            }
            string deviceName = rel.Split('/')[^1];
            if (tech?.Devices?.FirstOrDefault(d => string.Equals(d.Name, deviceName, StringComparison.OrdinalIgnoreCase)) is not { } device)
                continue;

            string who = comp.InstanceName is { Length: > 0 } n ? n : comp.Id;
            foreach (var p in device.Parameters ?? [])
            {
                string param = p.Instance is { Length: > 0 } i ? i : p.Name;
                var placed = comp.Parameters.FirstOrDefault(x => string.Equals(x.Name, param, StringComparison.OrdinalIgnoreCase));
                if (placed is null || !double.TryParse(placed.Expression?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                    continue;
                if (TechProcessValidation.OutsideRange(p, v) is { } why)
                    findings.Add(new ProcessDeviceFinding(who,
                        $"{who} ({library} {device.Name}): {param} = {v.ToString("G6", CultureInfo.InvariantCulture)} is {why} "
                        + $"The process validates {param} over {Range(p)}; a value outside it is an extrapolation of the model."));
            }
        }
        return findings;
    }

    /// <summary>
    /// The process device a placed model part is, when it is one: <c>vendormodel://&lt;library&gt;/…/&lt;device&gt;</c> of a
    /// library that is a process kit whose <c>Devices</c> has an entry of that name. Null for any other reference, and for
    /// a library or technology that does not resolve (the part's own resolution reports that).
    /// </summary>
    public static ProcessDevice? DeviceOf(string? cellRef, string? workspaceRoot) => DeviceOf(cellRef, workspaceRoot, out _);

    /// <inheritdoc cref="DeviceOf(string?, string?)"/>
    /// <param name="kitTechnology">The name of the technology the device belongs to — its kit's; null when none was found.</param>
    public static ProcessDevice? DeviceOf(string? cellRef, string? workspaceRoot, out string? kitTechnology)
    {
        kitTechnology = null;
        if (workspaceRoot is null || !VendorModelRefs.TryParse(cellRef, out string library, out string rel, out _)) return null;
        if (VendorLibraryRefs.ResolveLibraryRoot(workspaceRoot, library, out _) is not { } root || !IsKit(root)) return null;
        Technology tech;
        try { tech = TechPersistence.LoadFromFile(TechnologyPath(root)!); }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException) { return null; }
        // The part's own name, unless its part.cpart names the device it is a model of: a kit's second model of a device
        // (a native one beside the fitted one) draws that device's artwork.
        string deviceName = rel.Split('/')[^1];
        string cpart = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar), ModelFolder.PartFileName);
        if (File.Exists(cpart) && ModelPartManifest.Read(cpart).Manifest?.Device is { Length: > 0 } named) deviceName = named.Trim();
        var device = tech.Devices?.FirstOrDefault(d => string.Equals(d.Name, deviceName, StringComparison.OrdinalIgnoreCase));
        if (device is not null) kitTechnology = tech.Name;
        return device;
    }

    /// <summary>
    /// The part a process kit's device drawn by <paramref name="generatorId"/> is placed as — <see cref="DeviceOf(string?, string?)"/>
    /// read in reverse: the <c>vendormodel://</c> reference of a model part in one of the workspace's part libraries that is a kit
    /// whose <c>Devices</c> entry names this generator as its <c>Layout</c>. The part named after the device wins over a second model
    /// of it. Null when no kit of the workspace draws the generator, or the device has no part.
    /// <para>Read by Update Schematic from Layout: a device placed in a layout first carries only its generator id, and, for a
    /// generator several devices share (the transistor cell), the <paramref name="deviceName"/> its parameters name. A shared
    /// generator with no device named is ambiguous and answers null.</para>
    /// </summary>
    public static string? PartRefForLayout(string? generatorId, string? deviceName, string? workspaceRoot)
    {
        if (string.IsNullOrEmpty(generatorId) || workspaceRoot is null) return null;
        CwsFile cws;
        try { cws = WorkspacePersistence.LoadFromFile(Path.Combine(workspaceRoot, WorkspacePersistence.FileName)); }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException) { return null; }

        foreach (var lib in cws.VendorLibraries ?? [])
        {
            if (lib.Name is not { Length: > 0 } library
                || VendorLibraryRefs.ResolveLibraryRoot(workspaceRoot, library, out _) is not { } root || !IsKit(root)) continue;
            Technology tech;
            try { tech = TechPersistence.LoadFromFile(TechnologyPath(root)!); }
            catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException) { continue; }
            var drawn = (tech.Devices ?? []).Where(d => string.Equals(d.Layout, generatorId, StringComparison.Ordinal)
                && (deviceName is not { Length: > 0 } || string.Equals(d.Name, deviceName, StringComparison.OrdinalIgnoreCase))).ToList();
            if (drawn.Count != 1) continue;
            var device = drawn[0];

            List<string> parts;
            try
            {
                parts = Directory.EnumerateFiles(root, ModelFolder.PartFileName, SearchOption.AllDirectories)
                                 .Select(f => Path.GetRelativePath(root, Path.GetDirectoryName(f)!).Replace('\\', '/'))
                                 .Order(StringComparer.Ordinal).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }

            // Each candidate is checked through DeviceOf, so the answer is exactly a part that resolves back to this device.
            foreach (string rel in parts.OrderBy(r => string.Equals(r.Split('/')[^1], device.Name, StringComparison.OrdinalIgnoreCase) ? 0 : 1))
            {
                string cellRef = VendorModelRefs.RefFor(library, rel);
                if (DeviceOf(cellRef, workspaceRoot) is { } back && string.Equals(back.Name, device.Name, StringComparison.OrdinalIgnoreCase))
                    return cellRef;
            }
        }
        return null;
    }

    private static string Range(ProcessDeviceParameter p)
    {
        static string F(double x) => x.ToString("G6", CultureInfo.InvariantCulture);
        string span = (p.Min, p.Max) switch
        {
            ({ } a, { } b) => $"{F(a)} to {F(b)}",
            ({ } a, null)  => $"{F(a)} and above",
            (null, { } b)  => $"up to {F(b)}",
            _              => "any value",
        };
        return p.Step is { } st ? $"{span} in steps of {F(st)}" : span;
    }
}
