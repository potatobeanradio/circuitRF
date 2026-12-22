using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CircuitRF.Diagnostics;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Schematic;

namespace CircuitRF.Design.Workspace;

/// <summary>How much of a cell <see cref="NewWorkspaceFromCell"/> carries.</summary>
public enum NewWorkspaceScope
{
    /// <summary>Every view of the cell: the whole folder, its nested cells excepted unless a view places them.</summary>
    Cell,

    /// <summary>The one view file, with the cell's <c>.ccell</c>.</summary>
    View,
}

/// <summary>What <see cref="NewWorkspaceFromCell.Create"/> made.</summary>
/// <param name="WorkspaceDir">The new workspace's folder.</param>
/// <param name="CwsPath">Its <c>.cws</c>.</param>
/// <param name="DocumentPath">The copy of the view the gesture started from, to open there; null for a cell with no
/// view.</param>
/// <param name="Copies">Every file written into the new workspace apart from its <c>.cws</c> and policy files: where it
/// came from and where it landed, both absolute.</param>
/// <param name="References">Each kit, vendor library, referenced workspace or library folder the new workspace names
/// rather than carries, as a sentence.</param>
public sealed record NewWorkspaceFromCellResult(
    string WorkspaceDir, string CwsPath, string? DocumentPath,
    IReadOnlyList<(string Source, string Copy)> Copies, IReadOnlyList<string> References)
{
    /// <summary>The landed half of <see cref="Copies"/>.</summary>
    public IReadOnlyList<string> CopiedFiles => [.. Copies.Select(c => c.Copy)];
}

/// <summary>
/// The document tab's <b>Save As Cell in New Workspace…</b> and <b>Save As View in New Workspace…</b>: a new workspace
/// holding one cell (or one of its views) and exactly the files needed to open and run it there, so the design can be
/// handed to someone else on its own.
///
/// <para><b>What travels.</b> The cell's <c>.ccell</c> and its views (or the one view); every sub-cell a copied view
/// places, transitively, with the views that placement reads (a schematic reads a sub-cell's symbol and schematic, a
/// layout its layout, a 3D view its 3D view or layout); every file a copied document names by path
/// (<see cref="DocumentFileRefs"/> — a Touchstone, an underlay, a 3D view's layout link); the technology each layout and
/// 3D view resolves, with the material libraries (<c>.cmat</c>) it names; a layout's wire-bond design
/// (<c>.wBond</c> of the same name); and the <c>.cem</c> of the same name as a layout that points at that layout.
/// Nothing else — not the workspace's other cells, its results or its Data Displays.</para>
///
/// <para><b>Offsets are kept.</b> A file inside the source workspace lands at the same workspace-relative path in the
/// new one, so every relative reference between copied files (a <c>CellRef</c>, a <c>.cem</c>'s workspace-relative
/// <c>LayoutRef</c>, a <c>TechRef</c>) resolves unchanged and needs no rewrite. A file outside the source workspace is
/// copied in — a technology or material library to <c>tech/</c>, anything else to <c>external/</c> — and the documents
/// naming it are re-pointed, from the SOURCE document's own resolution, since a relative reference read from the new
/// location would not reach it.</para>
///
/// <para><b>Kits, vendor libraries, referenced workspaces and library folders are REFERENCED, never copied</b>: the new
/// <c>.cws</c> carries the entries the copied views use, pointed at the same folders. A file the copy needs from inside
/// one of those folders (a process kit's technology, a library model) stays where it is and is named by an absolute
/// path, as an outside reference always is (<see cref="WorkspaceRefs.ToStoredRef"/>).</para>
///
/// <para>Below the UI firewall so a headless caller makes the same workspace the menu makes.</para>
/// </summary>
public static class NewWorkspaceFromCell
{
    /// <summary>Where a file from outside the source workspace lands, unless it is a technology or material library.</summary>
    public const string ExternalFolder = "external";

    private static readonly StringComparer Paths = DocumentFileRefs.PathComparer;

    private static readonly Regex NamedLibraryRef =
        new(@"(pdk|vendorlib|vendormodel)://([^/""\\]+)/", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The cell folder <paramref name="viewPath"/> belongs to — the folder above its view sub-folder — or null
    /// when it is not a cell view (<c>.csch</c>, <c>.csym</c>, <c>.clay</c>, <c>.c3d</c> in a cell folder).</summary>
    public static string? CellDirOf(string? viewPath)
    {
        if (viewPath is not { Length: > 0 }) return null;
        string full = Path.GetFullPath(viewPath);
        if (ViewTypeOf(full) is not { } view) return null;
        string? sub = Path.GetDirectoryName(full);
        if (sub is null || !string.Equals(Path.GetFileName(sub), CellFolder.SubFolderName(view), StringComparison.OrdinalIgnoreCase))
            return null;
        string? cell = Path.GetDirectoryName(sub);
        return cell is not null && File.Exists(Path.Combine(cell, CellFolder.CcellFileName)) ? cell : null;
    }

    /// <summary>True when the menu items apply: a saved cell view inside a workspace.</summary>
    public static bool Applies(string? viewPath)
        => CellDirOf(viewPath) is { } cell && WorkspaceRootFinder.WorkspaceDirOf(cell) is not null;

    /// <summary>
    /// Creates <paramref name="parentDir"/>/<paramref name="name"/> holding <paramref name="viewPath"/>'s cell (or that
    /// view alone) and everything it needs. Refuses — before anything is written — a view that belongs to no cell or no
    /// workspace, a destination that exists, and a destination inside the source workspace.
    /// </summary>
    public static NewWorkspaceFromCellResult Create(string viewPath, NewWorkspaceScope scope, string parentDir, string name)
    {
        string view = Path.GetFullPath(viewPath);
        string cellDir = CellDirOf(view)
            ?? throw new ArgumentException(NewWorkspaceFromCellDiagnostics.NotACellView(Path.GetFileName(view)).Render(), nameof(viewPath));
        return Make(cellDir, view, scope, parentDir, name);
    }

    /// <summary>
    /// The whole cell at <paramref name="cellDir"/> — the Project Tree's cell row, where no view was right-clicked. The
    /// document to open is the cell's primary schematic, else its layout, its 3D view or its symbol; null when it has no
    /// view at all.
    /// </summary>
    public static NewWorkspaceFromCellResult CreateFromCell(string cellDir, string parentDir, string name)
    {
        string cell = Path.GetFullPath(cellDir);
        if (!File.Exists(Path.Combine(cell, CellFolder.CcellFileName)))
            throw new ArgumentException(NewWorkspaceFromCellDiagnostics.NotACell(Path.GetFileName(cell)).Render(), nameof(cellDir));
        string? open = null;
        foreach (var v in new[] { ViewType.Schematic, ViewType.Layout, ViewType.ThreeD, ViewType.Symbol })
        {
            var pr = CellFolder.ResolvePrimary(cell, v);
            string sub = CellFolder.SubFolderPath(cell, v);
            open = pr.ResolvedName is { } n && pr.State is PrimaryState.SoleFile or PrimaryState.NamedPresent
                ? Path.Combine(sub, n)
                : Directory.Exists(sub) ? Directory.EnumerateFiles(sub, "*" + CellFolder.ViewExtension(v)).Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault() : null;
            if (open is not null) break;
        }
        return Make(cell, open, NewWorkspaceScope.Cell, parentDir, name);
    }

    private static NewWorkspaceFromCellResult Make(string cellDir, string? view, NewWorkspaceScope scope, string parentDir, string name)
    {
        string sourceWs = WorkspaceRootFinder.WorkspaceDirOf(cellDir)
            ?? throw new ArgumentException(NewWorkspaceFromCellDiagnostics.NoWorkspace(Path.GetFileName(cellDir)).Render(), nameof(cellDir));
        string destWs = Path.GetFullPath(Path.Combine(parentDir, name));
        if (Directory.Exists(destWs) || File.Exists(destWs))
            throw new IOException(NewWorkspaceFromCellDiagnostics.Exists(name).Render());
        if (!WorkspaceRootFinder.IsOutside(destWs, sourceWs))
            throw new ArgumentException(NewWorkspaceFromCellDiagnostics.InsideSource().Render());

        string sourceCws = Path.Combine(sourceWs, ".cws");
        CwsFile source;
        try { source = WorkspacePersistence.LoadFromFile(sourceCws); }
        catch { source = new CwsFile(); }

        var plan = new Planner(sourceWs, sourceCws, source).Init();
        if (scope == NewWorkspaceScope.Cell) plan.AddWholeCell(cellDir);
        else { plan.AddFile(Path.Combine(cellDir, CellFolder.CcellFileName)); plan.AddFile(view!); }
        plan.Run();

        // ── Where each file lands ─────────────────────────────────────────
        var map = new Dictionary<string, string>(Paths);
        var taken = new HashSet<string>(Paths);
        foreach (var file in plan.Files)
        {
            if (plan.KeptRootOf(file) is not null) continue;   // inside a kit/library: named, not copied
            string dest;
            if (!WorkspaceRootFinder.IsOutside(file, sourceWs))
                dest = Path.Combine(destWs, Path.GetRelativePath(sourceWs, file));
            else
            {
                string ext = Path.GetExtension(file);
                bool tech = ext.Equals(".ctech", StringComparison.OrdinalIgnoreCase) || ext.Equals(".cmat", StringComparison.OrdinalIgnoreCase);
                dest = FreeName(Path.Combine(destWs, tech ? "tech" : ExternalFolder), Path.GetFileName(file), taken);
            }
            map[file] = Path.GetFullPath(dest);
            taken.Add(map[file]);
        }

        // ── The workspace, then the files ─────────────────────────────────
        var created = WorkspaceCreate.Create(parentDir, name, technologyId: null);
        try
        {
            var cws = WorkspacePersistence.LoadFromFile(created.CwsPath);
            var references = plan.WriteReferencesInto(cws, destWs, map);
            WorkspacePersistence.SaveToFileAtomic(created.CwsPath, cws);
            WorkspaceRootFinder.InvalidateCache();

            foreach (var (from, to) in map)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(from, to, overwrite: false);
            }

            foreach (var (from, to) in map)
            {
                if (!IsJsonDocument(from)) continue;
                string? text = RepointFileRefs(from, to, sourceWs, destWs, map, plan);
                text = RepointOutsideCellRefs(text ?? DocumentFileRefs.ReadText(to), from, to, sourceWs) ?? text;
                if (text is not null) AtomicFile.RewriteText(to, text);
            }

            string? openPath = view is null ? null
                : map.TryGetValue(view, out var v) ? v : Path.Combine(destWs, Path.GetRelativePath(sourceWs, view));
            return new NewWorkspaceFromCellResult(destWs, created.CwsPath, openPath, [.. map.Select(kv => (kv.Key, kv.Value))], references);
        }
        catch
        {
            // Nothing half-made is left behind: the folder did not exist before this call.
            try { Directory.Delete(destWs, recursive: true); } catch { }
            WorkspaceRootFinder.InvalidateCache();
            throw;
        }
    }

    // ── Re-pointing ───────────────────────────────────────────────────────────

    /// <summary>The copy's text with every file reference that no longer resolves from its new place re-pointed, or null
    /// when none needs it. Read from the SOURCE document, whose references resolve where they were written.</summary>
    private static string? RepointFileRefs(
        string from, string to, string sourceWs, string destWs, Dictionary<string, string> map, Planner plan)
    {
        bool docMirrored = !WorkspaceRootFinder.IsOutside(from, sourceWs);
        string destDocDir = Path.GetDirectoryName(to)!;
        string? text = DocumentFileRefs.Rewrite(from, sourceWs, (abs, refBase) =>
        {
            bool targetMirrored = !WorkspaceRootFinder.IsOutside(abs, sourceWs) && map.ContainsKey(abs);
            if (docMirrored && targetMirrored) return null;               // same offsets on both sides: resolves as it was
            if (map.TryGetValue(abs, out var landed))
            {
                string baseDir = refBase switch
                {
                    RefBase.Workspace => destWs,
                    RefBase.Results   => Path.Combine(destWs, DocumentFileRefs.ResultsFolder),
                    _                 => destDocDir,
                };
                return Path.GetRelativePath(baseDir, landed).Replace('\\', '/');
            }
            // Left where it is (a kit, a library, a file inside one): only an absolute path reaches it from anywhere.
            return plan.KeptRootOf(abs) is not null || WorkspaceRootFinder.IsOutside(abs, sourceWs) ? abs : null;
        });
        if (text is null) return null;

        // The walk counts a reference handed back unchanged (an absolute path that was already absolute) as a change;
        // a copy whose content did not change keeps its original bytes.
        try
        {
            return JsonNode.DeepEquals(JsonNode.Parse(text), JsonNode.Parse(DocumentFileRefs.ReadText(from))) ? null : text;
        }
        catch { return text; }
    }

    /// <summary>A relative <c>CellRef</c> naming a cell OUTSIDE the source workspace (a library folder's) is re-written
    /// from the copy's new place; a <c>ws://</c> or <c>pdk://</c> one is a name and travels as it is.</summary>
    private static string? RepointOutsideCellRefs(string text, string from, string to, string sourceWs)
    {
        bool changed = false;
        if (CellRefArrayOf(from) is not { } arrayName) return null;
        JsonNode? root;
        try { root = JsonNode.Parse(text); }
        catch { return null; }
        if (root?[arrayName] is not JsonArray items) return null;

        string fromDir = Path.GetDirectoryName(from)!, toDir = Path.GetDirectoryName(to)!;
        foreach (var item in items)
        {
            if (item?["CellRef"]?.GetValue<string?>() is not { Length: > 0 } cellRef) continue;
            if (PdkKitRegistry.IsKitRef(cellRef) || ExternalCellRef.IsExternalRef(cellRef)) continue;
            if (ExternalCellRef.ResolveCellDir(cellRef, fromDir) is not { } target || !Directory.Exists(target)) continue;
            if (!WorkspaceRootFinder.IsOutside(target, sourceWs)) continue;
            string rewritten = ExternalCellRef.MakeCellRef(toDir, target).Replace('\\', '/');
            if (string.Equals(rewritten, cellRef, StringComparison.Ordinal)) continue;
            item["CellRef"] = rewritten;
            changed = true;
        }
        return changed ? root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) : null;
    }

    // ── The plan ──────────────────────────────────────────────────────────────

    private sealed class Planner(string sourceWs, string sourceCws, CwsFile cws)
    {
        private readonly List<string> _files = [];
        private readonly HashSet<string> _seen = new(Paths);
        private readonly Queue<string> _queue = new();
        private readonly HashSet<string> _cellViewsSeen = new(Paths);

        private readonly HashSet<string> _kits = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _libraries = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _aliases = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _libraryRefs = new(StringComparer.OrdinalIgnoreCase);
        private bool _needsDefaultTech, _needsDefaultAssembly;

        /// <summary>Folders the new workspace names rather than carries, each with what names it in the <c>.cws</c>.</summary>
        private readonly List<(string Root, Action Use)> _keptRoots = [];

        public IReadOnlyList<string> Files => _files;

        public Planner Init()
        {
            void Keep(string? dir, Action use)
            {
                // A folder holding the source workspace itself is not a library of it: everything would be "kept".
                if (dir is null || !WorkspaceRootFinder.IsOutside(sourceWs, dir)) return;
                _keptRoots.Add((dir, use));
            }
            foreach (var k in cws.PdkRefs ?? [])
            { string p = k.Provider; Keep(ResolveStored(k.Path), () => _kits.Add(p)); }
            foreach (var l in cws.VendorLibraries ?? [])
            { string n = l.Name; Keep(ResolveStored(l.Path), () => _libraries.Add(n)); }
            foreach (var a in cws.ReferencedWorkspaces ?? [])
            { string alias = a.Alias; Keep(ResolveStored(a.Path) is { } p ? Path.GetDirectoryName(p) : null, () => _aliases.Add(alias)); }
            foreach (var r in cws.LibraryRefs ?? [])
            { string stored = r; Keep(ResolveStored(r) is { } p ? (Directory.Exists(p) ? p : Path.GetDirectoryName(p)) : null, () => _libraryRefs.Add(stored)); }
            // Deepest first, so a library nested inside another's folder is the one named.
            _keptRoots.Sort((a, b) => b.Root.Length.CompareTo(a.Root.Length));
            return this;
        }

        private string? ResolveStored(string stored)
        {
            if (stored is not { Length: > 0 }) return null;
            try
            {
                string? abs = WorkspaceRefs.ResolveExternalRef(stored, sourceWs);
                return abs is null ? null : Path.GetFullPath(abs);
            }
            catch { return null; }
        }

        /// <summary>The kit, library or referenced workspace folder <paramref name="file"/> lies in, or null.</summary>
        public string? KeptRootOf(string file)
        {
            foreach (var (root, _) in _keptRoots)
                if (!WorkspaceRootFinder.IsOutside(file, root)) return root;
            return null;
        }

        private void UseKeptRoot(string file)
        {
            foreach (var (root, use) in _keptRoots)
                if (!WorkspaceRootFinder.IsOutside(file, root)) { use(); return; }
        }

        public void AddFile(string path)
        {
            string full;
            try { full = Path.GetFullPath(path); }
            catch { return; }
            if (!File.Exists(full) || !_seen.Add(full)) return;
            _files.Add(full);
            _queue.Enqueue(full);
        }

        /// <summary>Every file of the cell folder except hidden ones (its <c>.ccell</c> aside) and nested cell folders,
        /// which travel only when a view places them.</summary>
        public void AddWholeCell(string cellDir)
        {
            AddFile(Path.Combine(cellDir, CellFolder.CcellFileName));
            AddTree(cellDir);

            void AddTree(string dir)
            {
                foreach (var f in Directory.EnumerateFiles(dir))
                    if (!Path.GetFileName(f).StartsWith('.')) AddFile(f);
                foreach (var d in Directory.EnumerateDirectories(dir))
                {
                    if (Path.GetFileName(d).StartsWith('.')) continue;
                    if (File.Exists(Path.Combine(d, CellFolder.CcellFileName))) continue;
                    AddTree(d);
                }
            }
        }

        /// <summary>A placed sub-cell: its <c>.ccell</c> and the primary of each view the placement reads — every file of
        /// that view when the cell names no primary among several.</summary>
        private void AddSubCell(string cellDir, params ViewType[] views)
        {
            AddFile(Path.Combine(cellDir, CellFolder.CcellFileName));
            foreach (var view in views)
            {
                if (!_cellViewsSeen.Add(cellDir + "|" + view)) continue;
                var primary = CellFolder.ResolvePrimary(cellDir, view);
                string sub = CellFolder.SubFolderPath(cellDir, view);
                if (primary.State is PrimaryState.SoleFile or PrimaryState.NamedPresent && primary.ResolvedName is { } n)
                    AddFile(Path.Combine(sub, n));
                else if (Directory.Exists(sub))
                    foreach (var f in Directory.EnumerateFiles(sub, "*" + CellFolder.ViewExtension(view)))
                        AddFile(f);
            }
        }

        public void Run()
        {
            bool techQueued = false, assemblyQueued = false;
            while (true)
            {
                Drain();
                // A layout or 3D view with no TechRef of its own draws on the workspace default, and a wire-bond design
                // with no AssemblyRef checks against the workspace's assembly rules: each travels once something uses it.
                bool more = false;
                if (_needsDefaultTech && !techQueued)
                {
                    techQueued = more = true;
                    if (ResolveStored(cws.DefaultTechRef ?? "") is { } tech) AddFile(tech);
                }
                if (_needsDefaultAssembly && !assemblyQueued)
                {
                    assemblyQueued = more = true;
                    if (ResolveStored(cws.DefaultAssemblyRef ?? "") is { } wasm) AddFile(wasm);
                }
                if (!more) return;
            }
        }

        private void Drain()
        {
            while (_queue.Count > 0)
            {
                string file = _queue.Dequeue();
                UseKeptRoot(file);
                if (KeptRootOf(file) is not null) continue;   // a kit's or library's own files are its business
                if (!IsJsonDocument(file)) continue;

                string text;
                try { text = DocumentFileRefs.ReadText(file); }
                catch { continue; }

                foreach (Match m in NamedLibraryRef.Matches(text))
                {
                    string scheme = m.Groups[1].Value.ToLowerInvariant(), name = m.Groups[2].Value;
                    if (scheme == "pdk") _kits.Add(name); else _libraries.Add(name);
                }

                foreach (var referenced in DocumentFileRefs.Find(file, sourceWs))
                    AddFile(referenced);

                string ext = Path.GetExtension(file).ToLowerInvariant();
                switch (ext)
                {
                    case ".clay":
                        if (!HasProperty(text, "TechRef")) _needsDefaultTech = true;
                        AddLayoutCompanions(file);
                        break;
                    case ".c3d":
                        if (!HasProperty(text, "TechRef")) _needsDefaultTech = true;
                        break;
                    case ".ctech":
                        foreach (var lib in MaterialLibraries.ReferencesOf(file)) AddFile(lib);
                        break;
                    case ".wbond":
                        if (!HasProperty(text, "AssemblyRef")) _needsDefaultAssembly = true;
                        break;
                }

                if (CellRefArrayOf(file) is { } arrayName) AddPlacedCells(file, text, arrayName, ext);
            }
        }

        private static bool HasProperty(string json, string name)
        {
            try { return JsonNode.Parse(json)?[name]?.GetValue<string?>() is { Length: > 0 }; }
            catch { return false; }
        }

        /// <summary>The wire-bond design of the same name, and the <c>.cem</c> of the same name in the cell's
        /// <c>em/</c> that points at this layout.</summary>
        private void AddLayoutCompanions(string clay)
        {
            string stem = Path.GetFileNameWithoutExtension(clay);
            string dir = Path.GetDirectoryName(clay)!;
            AddFile(Path.Combine(dir, stem + WBondCell.FileExtension));

            if (Path.GetDirectoryName(dir) is not { } cellDir) return;
            string cem = Path.Combine(cellDir, "em", stem + ".cem");
            if (!File.Exists(cem)) return;
            try
            {
                string? layoutRef = EmSetupPersistence.LoadFromFile(cem).LayoutRef;
                if (layoutRef is { Length: > 0 }
                    && EmSetupResolver.ResolveLayoutPath(cem, layoutRef, sourceCws) is { } target
                    && Paths.Equals(Path.GetFullPath(target), clay))
                    AddFile(cem);
            }
            catch { /* an unreadable setup is not carried */ }
        }

        private void AddPlacedCells(string doc, string text, string arrayName, string ext)
        {
            JsonNode? root;
            try { root = JsonNode.Parse(text); }
            catch { return; }
            if (root?[arrayName] is not JsonArray items) return;

            string docDir = Path.GetDirectoryName(doc)!;
            foreach (var item in items)
            {
                if (item?["CellRef"]?.GetValue<string?>() is not { Length: > 0 } cellRef) continue;
                if (PdkKitRegistry.TryParse(cellRef, out string kit, out _)) { _kits.Add(kit); continue; }
                if (ExternalCellRef.TryParse(cellRef, out string alias, out _)) { _aliases.Add(alias); continue; }
                if (ExternalCellRef.ResolveCellDir(cellRef, docDir) is not { } target) continue;
                string abs = Path.GetFullPath(target);
                if (!Directory.Exists(abs)) continue;       // a file-shaped reference (a placed .hzn) was found by Find
                if (WorkspaceRootFinder.IsOutside(abs, sourceWs) || KeptRootOf(abs) is not null)
                {
                    UseKeptRoot(abs);                       // a library folder's cell: named, not carried
                    continue;
                }

                string? view = item["View"]?.GetValue<string?>();
                switch (ext)
                {
                    case ".csch":
                        AddSubCell(abs, ViewType.Symbol, ViewType.Schematic);
                        break;
                    case ".clay":
                        AddSubCell(abs, ViewType.Layout);
                        break;
                    case ".c3d":
                        AddSubCell(abs, string.Equals(view, "Layout", StringComparison.OrdinalIgnoreCase) ? ViewType.Layout : ViewType.ThreeD);
                        break;
                }
            }
        }

        /// <summary>Writes the default technology and assembly rules, and the entries for every kit, library and
        /// referenced workspace the copy uses, into the new <c>.cws</c>. Returns one sentence per named reference.</summary>
        public IReadOnlyList<string> WriteReferencesInto(CwsFile target, string destWs, Dictionary<string, string> map)
        {
            var said = new List<string>();

            string? Restore(string? stored)
            {
                if (ResolveStored(stored ?? "") is not { } abs) return null;
                return map.TryGetValue(abs, out var landed) ? WorkspaceRefs.ToStoredRef(landed, destWs) : abs;
            }

            if (_needsDefaultTech) target.DefaultTechRef = Restore(cws.DefaultTechRef);
            if (_needsDefaultAssembly) target.DefaultAssemblyRef = Restore(cws.DefaultAssemblyRef);

            foreach (var k in cws.PdkRefs ?? [])
            {
                if (!_kits.Contains(k.Provider) || ResolveStored(k.Path) is not { } dir) continue;
                (target.PdkRefs ??= []).Add(new CwsPdkRef
                {
                    Path = dir, Provider = k.Provider, TranslationVersion = k.TranslationVersion, Settings = k.Settings?.DeepClone(),
                });
                said.Add($"PDK '{k.Provider}': {dir}");
            }
            foreach (var l in cws.VendorLibraries ?? [])
            {
                if (!_libraries.Contains(l.Name) || ResolveStored(l.Path) is not { } dir) continue;
                (target.VendorLibraries ??= []).Add(new CwsVendorLibraryRef { Name = l.Name, Path = dir });
                said.Add($"Library '{l.Name}': {dir}");
            }
            foreach (var a in cws.ReferencedWorkspaces ?? [])
            {
                if (!_aliases.Contains(a.Alias) || ResolveStored(a.Path) is not { } p) continue;
                (target.ReferencedWorkspaces ??= []).Add(new CwsWorkspaceRef
                {
                    Alias = a.Alias, Path = p, CellsOnly = a.CellsOnly, Editable = a.Editable,
                });
                said.Add($"Workspace '{a.Alias}': {Path.GetDirectoryName(p)}");
            }
            foreach (var r in cws.LibraryRefs ?? [])
            {
                if (!_libraryRefs.Contains(r) || ResolveStored(r) is not { } p) continue;
                target.LibraryRefs.Add(p);
                said.Add($"Library folder: {p}");
            }
            // A kit's or library's own technology stays in its folder; say so when it is the default.
            if (target.DefaultTechRef is { } t && Path.IsPathRooted(t)) said.Add($"Technology: {t}");
            return said;
        }
    }

    // ── Small helpers ─────────────────────────────────────────────────────────

    private static ViewType? ViewTypeOf(string path)
    {
        string ext = Path.GetExtension(path);
        foreach (var t in new[] { ViewType.Schematic, ViewType.Symbol, ViewType.Layout, ViewType.ThreeD })
            if (string.Equals(ext, CellFolder.ViewExtension(t), StringComparison.OrdinalIgnoreCase)) return t;
        return null;
    }

    /// <summary>The array a document's placed cells are in, or null for a document that places none.</summary>
    private static string? CellRefArrayOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".csch" => "Components",
        ".clay" => "Instances",
        ".c3d"  => "Instances",
        _       => null,
    };

    private static bool IsJsonDocument(string path)
        => DocumentFileRefs.IsDocument(path)
           || string.Equals(Path.GetExtension(path), WBondCell.FileExtension, StringComparison.OrdinalIgnoreCase);

    private static string FreeName(string dir, string fileName, HashSet<string> taken)
    {
        string stem = Path.GetFileNameWithoutExtension(fileName), ext = Path.GetExtension(fileName);
        for (int n = 0; ; n++)
        {
            string candidate = Path.GetFullPath(Path.Combine(dir, n == 0 ? fileName : $"{stem}_{n}{ext}"));
            if (!taken.Contains(candidate)) return candidate;
        }
    }
}

/// <summary>Save As Cell / View in New Workspace…'s refusals, as coded diagnostics. Each is raised before anything is
/// written.</summary>
public static class NewWorkspaceFromCellDiagnostics
{
    public static Diagnostic NotACellView(string file) => Diagnostic.Create(
        "workspace.from-cell.not-a-view", DiagnosticSeverity.Error,
        "'{file}' is not a view of a cell.", ("file", file));

    public static Diagnostic NotACell(string folder) => Diagnostic.Create(
        "workspace.from-cell.not-a-cell", DiagnosticSeverity.Error,
        "'{folder}' is not a cell.", ("folder", folder));

    public static Diagnostic NoWorkspace(string cell) => Diagnostic.Create(
        "workspace.from-cell.no-workspace", DiagnosticSeverity.Error,
        "'{cell}' belongs to no workspace.", ("cell", cell));

    public static Diagnostic Exists(string name) => Diagnostic.Create(
        "workspace.from-cell.exists", DiagnosticSeverity.Error,
        "A folder named '{name}' already exists at that location.", ("name", name));

    public static Diagnostic InsideSource() => new(
        "workspace.from-cell.inside-source", DiagnosticSeverity.Error,
        "The new workspace cannot be inside the workspace it is copied from. Choose another location.");
}
