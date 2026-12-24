using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CircuitRF.Design.ProcessKits;
using CircuitRF.Design.VendorLibraries;
using CircuitRF.Design.VendorLibraries.ModelLibrary;
using CircuitRF.Ui.Messages;
using CircuitRF.Ui.Schematic;
using CommunityToolkit.Mvvm.Input;

namespace CircuitRF.Ui.ViewModels;

/// <summary>
/// Vendor part libraries (brief vendorlib-1): File ▸ Add Vendor Library…, the vendor half of Manage
/// Libraries, and what a workspace open does with the libraries it references.
///
/// <para><b>Every rule lives in <see cref="VendorLibraryRefs"/>.</b> This is the folder picker, the
/// confirm step, the Messages lines and the per-user list — the shell around the one function
/// <c>circuitrf import library</c> also calls.</para>
/// </summary>
public partial class WorkspaceViewModel
{
    /// <summary>
    /// File ▸ Add Vendor Library… — pick the library's folder, index it, confirm the name, and
    /// reference it from this workspace's <c>.cws</c>. Workspace-gated, like Manage Libraries.
    /// </summary>
    [RelayCommand(CanExecute = nameof(HasWorkspaceOpen))]
    private async Task AddVendorLibrary(Window? owner)
    {
        var window = ResolveOwner(owner);
        if (window is null || CurrentWorkspacePath is null) return;

        var folders = await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title         = "Add Vendor Library — choose the library's folder",
            AllowMultiple = false,
        });
        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { Length: > 0 } folder) return;

        // Classified BEFORE the confirm step, by the rule Manage Libraries ▸ Add uses, so this door takes any of the
        // three kinds: a process kit or a PDK goes where File ▸ Import ▸ PDK sends it, and a library is indexed here
        // (Classify builds the index it decides with) — off the UI thread.
        var (kind, classified) = await Task.Run(() => VendorLibraryRefs.Classify(folder));
        if (kind is VendorLibraryRefs.FolderKind.ProcessKit or VendorLibraryRefs.FolderKind.Kit)
        {
            await ImportPdkFolderAsync(window, folder);
            return;
        }
        var build = classified!;
        if (build.Refusal is { } refusal)
        {
            Messages.Warning($"Add Vendor Library — '{folder}' was not added. {refusal}");
            await Views.Dialogs.TextConfirmDialog.AskAsync(window, "Add Vendor Library",
                "This folder cannot be added", refusal, confirmLabel: null);
            return;
        }

        string cwsPath = CurrentWorkspacePath;
        var cws  = TryLoadCws(cwsPath);
        var refs = cws.VendorLibraries ?? [];
        if (await AddVendorLibraryFromAsync(window, folder, build, refs) is null) return;

        cws.VendorLibraries = refs;
        SaveVendorReferences(cwsPath, refs);
    }

    /// <summary>
    /// The confirm step and the add, into <paramref name="refs"/> — shared by File ▸ Add Vendor
    /// Library… and Manage Libraries' Add, which save the list themselves. Returns the name added
    /// under, or null when the user cancelled or the add was refused.
    /// </summary>
    private async Task<string?> AddVendorLibraryFromAsync(
        Window owner, string folder, VendorLibraryBuild build, List<CwsVendorLibraryRef> refs)
    {
        if (CurrentWorkspacePath is null) return null;
        string wsRoot = Path.GetDirectoryName(CurrentWorkspacePath)!;

        string? name = await Views.Dialogs.AddVendorLibraryDialog.AskAsync(
            owner, folder, VendorLibraryRefs.DefaultName(folder), build.SummaryLines(), build.Signature);
        if (name is null) return null;

        var added = await Task.Run(() => VendorLibraryRefs.AddOrRepair(wsRoot, refs, folder, name, out string? p)
                                         is { } b ? (b, (string?)null) : (null, p));
        if (added.Item1 is not { } done)
        {
            Messages.Warning($"Add Vendor Library — '{name}' was not added. {added.Item2}");
            return null;
        }

        UserVendorLibraries.Remember(name, done.Root);

        // ONE line to Messages, with the unreadable-file sentence when there is one — never a line per
        // file or per part.
        var lines = done.SummaryLines();
        Messages.Info($"Add Vendor Library — added '{name}': {string.Join(" ", lines)}");
        return name;
    }

    /// <summary>
    /// The devices half of adding a process kit, into <paramref name="refs"/>: <see cref="ProcessKits.AddTo"/> with the
    /// technology left alone, because whether the kit's replaces the workspace's is asked afterwards
    /// (<see cref="OfferProcessKitTechnologyAsync"/>) and Manage Libraries cannot ask it from inside its own modal.
    /// Posts nothing: it runs off the UI thread. Returns the problem instead of a result when the folder is no kit.
    /// </summary>
    private (ProcessKitAddResult? Added, string? Problem) AddProcessKitParts(string wsRoot, string kitDir, List<CwsVendorLibraryRef> refs)
    {
        try
        {
            return (ProcessKits.AddTo(new CwsFile { VendorLibraries = refs }, wsRoot, kitDir, useTechnology: false), null);
        }
        catch (ArgumentException ex) { return (null, ex.Message); }
    }

    /// <summary>The Messages line for a process kit just added.</summary>
    private void ReportProcessKitAdded(string door, ProcessKitAddResult added)
    {
        Messages.Info($"{door} — added the process kit '{added.Name}': "
                    + (added.Parts == 1 ? "1 device" : $"{added.Parts} devices") + " to place.");
        foreach (string n in added.Notes) Messages.Info($"{door} — {n}");
    }

    /// <summary>
    /// A process kit into the open workspace from File ▸ Import ▸ PDK or Add Vendor Library — the same two halves New
    /// Workspace gives a workspace created on the kit: its devices, then its technology, offered.
    /// </summary>
    private async Task AddProcessKitAsync(Window window, string kitDir)
    {
        if (CurrentWorkspacePath is not { } cwsPath) return;
        string wsRoot = Path.GetDirectoryName(cwsPath)!;
        var refs = TryLoadCws(cwsPath).VendorLibraries ?? [];

        var (added, problem) = await Task.Run(() => AddProcessKitParts(wsRoot, kitDir, refs));
        if (added is null)
        {
            Messages.Warning($"Add Process Kit — '{kitDir}' was not added. {problem}");
            return;
        }
        SaveVendorReferences(cwsPath, refs);
        RefreshAfterReferenceChange();
        ReportProcessKitAdded("Add Process Kit", added);
        OfferKitForNewWorkspaces(kitDir);
        await OfferProcessKitTechnologyAsync(window, kitDir);
    }

    /// <summary>Lists a kit just added in Settings ▸ Technologies, as Add Process Kit… there does, unless it is listed already.</summary>
    internal void OfferKitForNewWorkspaces(string kitDir)
    {
        string dir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(kitDir));
        if (TechnologyCatalog.Find(ProcessKits.NameOf(dir)) is { KitDir: { } listed }
            && string.Equals(Path.TrimEndingDirectorySeparator(listed), dir, StringComparison.OrdinalIgnoreCase)) return;
        var result = TechnologyCatalog.InstallKit(dir);
        Messages.Info(result.Entry is { } entry
            ? $"Add Process Kit — Settings ▸ Technologies now lists '{entry.Id}', and File ▸ New Workspace offers it."
            : $"Add Process Kit — Settings ▸ Technologies is unchanged. {result.Refusal}");
    }

    /// <summary>
    /// A zipped process kit unpacked where the user keeps it, for the import to go on with. Not a process kit: false, and nothing was
    /// asked or unpacked. No folder with true: the user stopped, or was told why it cannot be unpacked.
    /// </summary>
    private async Task<(bool IsProcessKit, string? Folder)> UnpackProcessKitAsync(Window window, string archive)
    {
        const string title = "Import Process Kit";
        IReadOnlyList<ProcessKitInArchive> kits;
        try { kits = await Task.Run(() => ProcessKitArchive.Find(archive)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return (false, null); }   // the PDK's unpacking says why
        if (kits.Count == 0) return (false, null);
        if (kits.Count > 1)
        {
            await Views.Dialogs.TextConfirmDialog.AskAsync(window, title, "This archive holds several process kits",
                $"{string.Join(", ", kits.Select(k => k.Name))}\n\nUnzip it, then import each kit's folder.", confirmLabel: null);
            return (true, null);
        }

        var kit = kits[0];
        if (!await Views.Dialogs.TextConfirmDialog.AskAsync(window, title, $"'{kit.Name}' is a process kit",
                "Choose where to unzip it. Workspaces use it from that folder, so pick one you will keep.", "Choose Folder…"))
            return (true, null);
        var picked = await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose where to unzip the process kit", AllowMultiple = false,
            SuggestedStartLocation = await window.StorageProvider.TryGetReachableFolderAsync(Path.GetDirectoryName(archive)),
        });
        if (picked.Count == 0 || picked[0].TryGetLocalPath() is not { Length: > 0 } parent) return (true, null);

        string destination = Path.Combine(parent, kit.FolderName);
        bool overwrite = false;
        if (ProcessKitArchive.HasContent(destination))
        {
            if (!ProcessKits.IsKit(destination))
            {
                await Views.Dialogs.TextConfirmDialog.AskAsync(window, title, $"'{kit.FolderName}' already exists there",
                    $"{destination} is not a process kit, so it is left alone. Choose another folder.", confirmLabel: null);
                return (true, null);
            }
            var answer = await new Views.Dialogs.SaveChangesDialog(
                $"The process kit '{kit.FolderName}' is already in that folder.\n\nReplace it with the one in the archive? Anything edited in it is lost.",
                saveLabel: "Replace", dontSaveLabel: "Use Existing", cancelLabel: "Cancel", title: title)
                .ShowDialog<Views.Dialogs.SaveChangesResult>(window);
            if (answer == Views.Dialogs.SaveChangesResult.DontSave) return (true, destination);
            if (answer != Views.Dialogs.SaveChangesResult.Save) return (true, null);
            overwrite = true;
        }

        var live = Messages.BeginProgress($"Add Process Kit — unzipping {Path.GetFileName(archive)}…");
        live.Update($"Add Process Kit — unzipping {Path.GetFileName(archive)}…", indeterminate: true);
        try
        {
            string dir = await Task.Run(() => ProcessKitArchive.Extract(archive, kit, parent, overwrite));
            live.Complete(MessageLevel.Info, $"Add Process Kit — unzipped to {dir}.");
            return (true, dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            live.Complete(MessageLevel.Error, $"Add Process Kit — the archive could not be unzipped: {ex.Message}");
            return (true, null);
        }
    }

    /// <summary>
    /// The technology half of adding a process kit. Nothing is asked when the workspace has no technology (taking the
    /// kit's changes the meaning of nothing) or already uses the kit's; when it uses another, the user chooses, and a
    /// change then goes through the same blast-radius confirmation and the same write as Set as Workspace Default.
    /// Keeping the current technology is an ordinary answer: the devices still place and simulate.
    /// </summary>
    private async Task OfferProcessKitTechnologyAsync(Window window, string kitDir)
    {
        if (CurrentWorkspacePath is not { } cwsPath || ProcessKits.TechnologyPath(kitDir) is not { } techPath) return;
        string wsRoot = Path.GetDirectoryName(cwsPath)!;
        string name   = ProcessKits.NameOf(kitDir);

        var state = ProcessKits.TechnologyStateOf(TryLoadCws(cwsPath), wsRoot, kitDir);
        if (state == ProcessKits.TechnologyState.Same) return;
        if (state == ProcessKits.TechnologyState.Different)
        {
            var answer = await new Views.Dialogs.SaveChangesDialog(
                $"The process kit '{name}' carries its own technology.\n\n"
              + "Use it as this workspace's technology? Layouts that follow the workspace's technology are then drawn "
              + "and checked with the kit's layers and rules. Keep the current one and the kit's devices still place "
              + "and simulate.",
                saveLabel:     "Use Kit Technology",
                dontSaveLabel: null,
                cancelLabel:   "Keep Current",
                title:         "Add Process Kit").ShowDialog<Views.Dialogs.SaveChangesResult>(window);
            if (answer != Views.Dialogs.SaveChangesResult.Save) return;
            if (!await ConfirmWorkspaceDefaultTechChangeAsync(wsRoot, techPath)) return;
        }

        ApplyWorkspaceDefaultTech(wsRoot, techPath, WorkspaceRefs.ToStoredRef(techPath, wsRoot));
        Messages.Info($"Add Process Kit — the workspace's technology is now the process kit's, '{Path.GetFileName(techPath)}'.");
    }

    /// <summary>Writes the vendor list straight through, as a kit reference is — a library the user
    /// just added must survive closing the workspace without saving a document.</summary>
    private void SaveVendorReferences(string cwsPath, List<CwsVendorLibraryRef> refs)
    {
        try
        {
            var latest = TryLoadCws(cwsPath);
            latest.VendorLibraries = refs.Count == 0 ? null : refs;
            // brief-pk-2 R-pk2-8: a process kit added again after it moved takes the workspace's technology with it.
            if (CircuitRF.Design.ProcessKits.ProcessKits.Follow(latest, Path.GetDirectoryName(cwsPath)!))
                Messages.Info($"The workspace's technology now resolves to {latest.DefaultTechRef}, in the process kit's new folder.");
            if (!WorkspacePersistence.SaveToFileAtomic(cwsPath, latest))
                Messages.Info(
                    $"'{Path.GetFileName(Path.GetDirectoryName(cwsPath))}' is read-only on this machine, so " +
                    "this library change applies to the open session only and will not be there next time.");
        }
        catch (Exception ex)
        {
            Messages.Warning($"Vendor library — the change could not be recorded: {ex.Message}");
        }
        PublishVendorLibraries();
    }

    /// <summary>
    /// Hands the palette this workspace's vendor libraries — each name with the folder it resolves to
    /// — and the Add Vendor Library… command its Type menu ends with (brief vendorlib-2). Called on
    /// open, after any change to the list, and whenever the palette tool is re-created.
    /// </summary>
    private void PublishVendorLibraries()
    {
        if (_factory.PaletteTool is not { } palette) return;
        EnsureVendorIndexSubscription();

        palette.AddVendorLibraryCommand = AddVendorLibraryCommand;

        var libs = new List<(string Name, string? Root)>();
        if (CurrentWorkspacePath is { } cwsPath && Path.GetDirectoryName(cwsPath) is { } wsRoot)
            foreach (var r in TryLoadCws(cwsPath).VendorLibraries ?? [])
                libs.Add((r.Name, VendorLibraryRefs.ResolveLibraryRoot(wsRoot, r.Name, out _)));
        palette.SetVendorLibraries(libs);
    }

    private bool _vendorIndexSubscribed;

    /// <summary>
    /// A finished index build reaches the palette (its menu, counts and list) and the open schematics
    /// (a placed part's value caption comes from the index). <see cref="VendorLibraryIndex.Built"/> is
    /// raised on a pool thread, hence the post.
    /// </summary>
    private void EnsureVendorIndexSubscription()
    {
        if (_vendorIndexSubscribed) return;
        _vendorIndexSubscribed = true;
        VendorLibraryIndex.Built += _ => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _factory.PaletteTool?.RefreshVendorIndexes();
            RebuildOpenSchematics();
        });
    }

    /// <summary>The File/Name of every vendor part placed in a schematic that is currently OPEN — a SpiceModel's, and a
    /// placed library model's <c>vendormodel://</c> reference with an empty Name (what Validate reads a model as) —
    /// what Remove warns with and Validate checks (the same open-documents scope the kit path uses).</summary>
    private IReadOnlyList<(string File, string Name)> PlacedVendorParts()
    {
        var models = _openDocsByPath.Values.OfType<SchematicDocument>()
            .Concat(_scratchDocs)
            .Select(d => d.ViewModel.EditModel);

        var components = models.SelectMany(m => m.Components).ToList();
        return [.. components
                         .Where(c => c.Symbol == SymbolKind.SpiceModel)
                         .Select(c => (File: Param(c, SpiceModelSymbolProvider.FileParameter),
                                       Name: Param(c, SpiceModelSymbolProvider.NameParameter)))
                         .Where(p => VendorLibraryRefs.IsVendorRef(p.File))
                         .Concat(components.Where(c => c.CellRef is { } r && VendorModelRefs.IsRef(r))
                                           .Select(c => (File: c.CellRef!, Name: "")))
                         .Distinct()];

        static string Param(EditableComponent c, string name)
            => (c.Parameters.FirstOrDefault(p => p.Name == name)?.Expression ?? "").Trim();
    }

    /// <summary>
    /// What a workspace open does with its vendor libraries (R-vl1-2e, R-vl1-4d): every library's
    /// index is STARTED on a background thread and nothing waits for it; a library whose folder is
    /// missing posts ONE line — per library, never per part — with a Repair action when this user's
    /// own list knows that name at a folder that exists.
    /// </summary>
    private void RestoreVendorLibraries(string? wsRoot)
    {
        if (wsRoot is null || CurrentWorkspacePath is null) return;

        foreach (var r in TryLoadCws(CurrentWorkspacePath).VendorLibraries ?? [])
        {
            if (VendorLibraryRefs.ResolveLibraryRoot(wsRoot, r.Name, out string? why) is { } root)
            {
                _ = VendorLibraryIndex.StartBuild(root);
                continue;
            }

            string text = $"Vendor library '{r.Name}': {why} Parts placed from it show as unresolved until " +
                          "it is repaired.";
            if (UserVendorLibraries.ExistingPathFor(r.Name) is { } known)
            {
                string name = r.Name;
                Messages.PostAction(MessageLevel.Warning, text + $" You last had it at '{known}'.", "Repair",
                    () => { RepairVendorLibrary(name, known); return Task.CompletedTask; });
            }
            else
            {
                Messages.Warning(text + " Repair it in File ▸ Manage Libraries….");
            }
        }
        PublishVendorLibraries();
    }

    /// <summary>The Repair action: <see cref="VendorLibraryRefs.AddOrRepair"/> with the folder the
    /// per-user list knows, under the same name — so every placed part resolves again.</summary>
    private void RepairVendorLibrary(string name, string folder)
    {
        if (CurrentWorkspacePath is null) return;
        string cwsPath = CurrentWorkspacePath;
        var refs = TryLoadCws(cwsPath).VendorLibraries ?? [];
        if (VendorLibraryRefs.AddOrRepair(Path.GetDirectoryName(cwsPath), refs, folder, name, out string? problem) is null)
        {
            Messages.Warning($"Vendor library '{name}' could not be repaired: {problem}");
            return;
        }
        SaveVendorReferences(cwsPath, refs);
        Messages.Info($"Vendor library '{name}' repaired: it now resolves to '{folder}'.");
        RefreshAfterReferenceChange();
    }
}
