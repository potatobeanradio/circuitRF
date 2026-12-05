// ================================================================
//  DataSourceLibraryViewModel.cs  —  manages all data-source files loaded in memory
// ================================================================

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Platform.Storage;
using RfCore;
using RfCore.Data;
using RfCore.Export;
using RfCore.Loadpull;

namespace CircuitRF.Ui.DataDisplay.ViewModels;

/// <summary>One entry in the datasource combobox.</summary>
public record DataSourceItem(
    string DisplayName,
    string LogicalId,
    string AbsolutePath,
    SourceKind Kind);

public partial class DataSourceLibraryViewModel : ViewModelBase
{
    public ObservableCollection<DataSourceEntryViewModel> Entries { get; } = new();

    /// <summary>
    /// Fired after any load, reload, remove, or restore operation.
    /// Subscribers (e.g. PlotInspectorViewModel) use this to trigger
    /// path rebuilds when data changes in-place.
    /// </summary>
    public event EventHandler? LibraryChanged;

    // ---- Single-source selection (brief: single-datasource Data Display) -

    /// <summary>Returns the workspace results directory, e.g. "…/results". Null outside a workspace.</summary>
    public Func<string?>? ResultsRootProvider { get; set; }

    /// <summary>Returns absolute paths of workspace-tracked Touchstone known files.</summary>
    public Func<IReadOnlyList<string>>? KnownTouchstoneProvider { get; set; }

    /// <summary>Returns absolute paths of workspace-tracked loadpull and binary dataset known files (.spl/.lpcwave/.ds).</summary>
    public Func<IReadOnlyList<string>>? KnownLoadpullProvider { get; set; }

    /// <summary>Returns absolute paths of the Monte Carlo, yield, corner and DOE results the workspace's schematics
    /// wrote beside themselves (<see cref="CircuitRF.Design.Results.StatisticalResultFiles"/>), newest first. They are
    /// not under <c>results/</c>, so the scan of that folder never finds them.</summary>
    public Func<IReadOnlyList<string>>? KnownStatisticalResultsProvider { get; set; }

    /// <summary>Logical id persisted in .cdd (e.g. flat "ampA.npy" under results/, or abs Touchstone path).</summary>
    public string? SelectedDataSourceRef { get; private set; }

    /// <summary>Resolved absolute path for the selected datasource; null when nothing is selected or file missing.</summary>
    public string? SelectedDataSourceAbs { get; private set; }

    /// <summary>
    /// True when the selected source is a run's results file under <c>results/</c> that does not exist
    /// YET — a display written before its schematic's first Simulate (a template's, or a shipped
    /// example's, whose <c>results/</c> is never kept). That is a display waiting for a run, not a
    /// broken one, and the toolbar says so. A rooted (Touchstone) source that has gone missing is
    /// still broken: nothing regenerates it.
    /// </summary>
    public bool SelectedSourceAwaitsRun =>
        SelectedDataSourceRef is { } r
        && r != DataSourceRef.Selected
        && !Path.IsPathRooted(r)
        && IsNpyExtension(Path.GetExtension(r))
        && SelectedDataSourceAbs is { } abs
        && !File.Exists(abs);

    /// <summary>The loaded library entry for the selected datasource, or null when lazy-load hasn't happened yet.</summary>
    public DataSourceEntryViewModel? SelectedEntry { get; private set; }

    /// <summary>Available datasources for the toolbar combobox. Rebuilt by RefreshAvailableDataSources.</summary>
    public System.Collections.ObjectModel.ObservableCollection<DataSourceItem> AvailableDataSources { get; } = new();

    /// <summary>Fired after SelectDataSourceAsync completes (selection or load changed).</summary>
    public event EventHandler? SelectedDataSourceChanged;

    /// <summary>The folder of the <c>.cdd</c> this library serves — set when the display is loaded or saved; null for
    /// a display never saved. A relative source reference is looked for here first (EMB-5 R-emb5-14).</summary>
    public string? DocumentDirectory { get; set; }

    /// <summary>Resolves a logical SourceRef to an absolute path.
    /// Null/sentinel → SelectedDataSourceAbs. Rooted → as-is. Relative → beside the document when the file is there
    /// (<see cref="DocumentDirectory"/>), else under ResultsRootProvider.
    /// <para>The same rule <c>circuitrf render</c> reads a <c>.cdd</c> by (<c>CddSources.LocateFile</c>, EMB-5 R-emb5-14):
    /// <c>plot --write-cdd</c> writes a source relative to the document's own folder, so a display written anywhere
    /// but <c>results/</c> itself — <c>results/agent/</c> — used to open with every plot empty; a display this
    /// application saved names its sources relative to the results root, which stays the fallback.</para></summary>
    public string? ResolveAbs(string? sourceRef)
    {
        if (string.IsNullOrEmpty(sourceRef) || sourceRef == DataSourceRef.Selected)
            return SelectedDataSourceAbs;
        if (Path.IsPathRooted(sourceRef)) return sourceRef;
        if (DocumentDirectory is { Length: > 0 } dir && RefPath.Resolve(dir, sourceRef) is { } beside && File.Exists(beside))
            return beside;
        var root = ResultsRootProvider?.Invoke();
        return root is null ? null : RefPath.Resolve(root, sourceRef);
    }

    /// <summary>Enumerate available datasources without loading any file. Safe when there's no workspace.
    /// R-res-7 — results/ is a FLAT, shared directory (brief-results-storage-and-data-display.md §1):
    /// every schematic's own results file, plus any user-named baseline, sits directly in it as
    /// "&lt;name&gt;.npy" — there is no per-schematic subdirectory to descend into.</summary>
    public void RefreshAvailableDataSources()
    {
        AvailableDataSources.Clear();

        var root = ResultsRootProvider?.Invoke();
        if (root is not null && Directory.Exists(root))
        {
            var simItems = new List<(string logicalId, string abs, long lastWrite)>();
            foreach (var npy in Directory.EnumerateFiles(root, "*.npy"))
            {
                string name      = Path.GetFileNameWithoutExtension(npy);
                string logicalId = Path.GetFileName(npy);   // "<name>.npy", relative to results root
                long ticks;
                try { ticks = new System.IO.FileInfo(npy).LastWriteTimeUtc.Ticks; }
                catch { ticks = 0; }
                simItems.Add((logicalId, npy, ticks));
            }
            simItems.Sort((a, b) => b.lastWrite.CompareTo(a.lastWrite));
            foreach (var (logicalId, abs, _) in simItems)
            {
                string name = Path.GetFileNameWithoutExtension(logicalId);
                AvailableDataSources.Add(new DataSourceItem(name, logicalId, abs, SourceKind.Npy));
            }

            // Binary simulation datasets an export or a run's -o put in results/, by file name: a .ds and a .npy
            // of one stem are two different files.
            foreach (var ds in Directory.EnumerateFiles(root, "*.ds").OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
                AvailableDataSources.Add(new DataSourceItem(Path.GetFileName(ds), Path.GetFileName(ds), ds, SourceKind.BinaryDataset));
        }

        // Monte Carlo, yield, corner and DOE results, beside their schematics. Referred to RELATIVE to the results
        // root ("../Amp/schematic/Amp.yield.npy") like every other .npy, so a display saved over one travels with the
        // workspace.
        foreach (string abs in KnownStatisticalResultsProvider?.Invoke() ?? Array.Empty<string>())
        {
            string logicalId = root is null ? abs : Path.GetRelativePath(root, abs).Replace('\\', '/');
            AvailableDataSources.Add(new DataSourceItem(Path.GetFileNameWithoutExtension(abs), logicalId, abs, SourceKind.Npy));
        }

        // Workspace known Touchstone files, sorted by name — and any Touchstone this display already holds that the
        // workspace does not list (a .cdd that names one beside itself, EMB-5 R-emb5-14), so it reaches the source list
        // without a hand edit of the .cws KnownFiles.
        var touchstone = (KnownTouchstoneProvider?.Invoke() ?? Array.Empty<string>()).ToList();
        foreach (var e in Entries)
            if (e.FilePath is { } fp && IsSnpExtension(Path.GetExtension(fp)) && File.Exists(fp)
                && !touchstone.Contains(fp, StringComparer.OrdinalIgnoreCase))
                touchstone.Add(fp);
        foreach (var p in touchstone.OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
            AvailableDataSources.Add(new DataSourceItem(Path.GetFileName(p), p, p, SourceKind.Touchstone));

        // Workspace known loadpull files (.spl/.lpcwave) and binary datasets (.ds), sorted by name.
        var loadpull = KnownLoadpullProvider?.Invoke() ?? Array.Empty<string>();
        foreach (var p in loadpull.OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
        {
            string ext = Path.GetExtension(p);
            var kind = IsSplExtension(ext) ? SourceKind.Spl
                     : IsBinaryDatasetExtension(ext) ? SourceKind.BinaryDataset
                     : SourceKind.Lpcwave;
            AvailableDataSources.Add(new DataSourceItem(Path.GetFileName(p), p, p, kind));
        }
    }

    /// <summary>Returns the LogicalId ("&lt;name&gt;.npy") of the most-recently-written results file
    /// directly under results/, or null.</summary>
    public string? MostRecentRunRef()
    {
        var root = ResultsRootProvider?.Invoke();
        if (root is null || !Directory.Exists(root)) return null;

        string? bestId    = null;
        long    bestTicks = 0;
        foreach (var npy in Directory.EnumerateFiles(root, "*.npy"))
        {
            long ticks;
            try { ticks = new System.IO.FileInfo(npy).LastWriteTimeUtc.Ticks; }
            catch { continue; }
            if (ticks > bestTicks)
            {
                bestTicks = ticks;
                bestId    = Path.GetFileName(npy);
            }
        }
        return bestId;
    }

    /// <summary>Select by logical id: resolve, lazy-load, set SelectedEntry, fire event.</summary>
    public async Task SelectDataSourceAsync(string? logicalId)
    {
        SelectedDataSourceRef = logicalId;
        SelectedDataSourceAbs = ResolveAbs(logicalId);
        SelectedEntry         = null;

        if (SelectedDataSourceAbs is not null)
        {
            if (File.Exists(SelectedDataSourceAbs))
            {
                // Load into cache if not already present.
                await LoadFileAsync(SelectedDataSourceAbs);
                SelectedEntry = Entries.FirstOrDefault(e =>
                    string.Equals(e.FilePath, SelectedDataSourceAbs,
                                  StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                // File missing — leave SelectedEntry null; traces render <invalid>.
                AddBrokenEntry(SelectedDataSourceAbs);
                SelectedEntry = Entries.FirstOrDefault(e =>
                    string.Equals(e.FilePath, SelectedDataSourceAbs,
                                  StringComparison.OrdinalIgnoreCase));
            }
        }

        SelectedDataSourceChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- UI callbacks set from code-behind --------------------------------

    /// <summary>
    /// Called with the missing file's full path when the user requests a reload
    /// of a broken entry.  Should show a file picker and return the chosen path,
    /// or null if the user cancelled.
    /// </summary>
    public Func<string, Task<string?>>? FindMissingFileAsync { get; set; }

    /// <summary>
    /// Called when the Add Trace picker's source selector chooses "Add from file…" (R-dd-2).
    /// Should show a single-file picker and return the chosen path, or null if the user cancelled.
    /// </summary>
    public Func<Task<string?>>? AddSourceFileRequested { get; set; }

    /// <summary>Copies text to the system clipboard (set from code-behind).</summary>
    public Func<string, Task>? CopyToClipboardFunc { get; set; }

    /// <summary>
    /// Returns the directory of the currently open config file, or null if
    /// no config has been saved/loaded yet.  Set from MainWindow code-behind
    /// as a live getter over DataDisplay.CurrentConfigPath.
    /// </summary>
    public Func<string?>? GetConfigDirectoryFunc { get; set; }

    /// <summary>
    /// Command bound to the library header's import button.
    /// Set by the document container to Window.OpenFileCommand so the button
    /// opens the file picker without the view needing a Window reference.
    /// </summary>
    public ICommand? ImportCommand { get; internal set; }

    // ---- Public API -------------------------------------------------------

    /// <summary>
    /// Load a Touchstone or .npy file from disk.
    /// Touchstone extensions → TouchstoneIO; .npy → DataSetImporter.
    /// Broken-entry restore and deduplication apply to both formats.
    /// Silently ignores unrecognised extensions or unparseable files.
    /// </summary>
    public async Task LoadFileAsync(string path)
    {
        path = Path.GetFullPath(path);
        string ext = Path.GetExtension(path);

        if (IsNpyExtension(ext))
        {
            await LoadNpyAsync(path);
            return;
        }

        if (IsSplExtension(ext))
        {
            await LoadSplAsync(path);
            return;
        }

        if (IsLpcwaveExtension(ext))
        {
            await LoadLpcwaveAsync(path);
            return;
        }

        // A binary dataset, or an MDIF file (brief PK-4): both read through PlotSourceFile, the loader the CLI uses.
        if (CircuitRF.Render.DataDisplay.PlotSourceFile.IsBinaryDataset(path) || RfCore.Mdif.MdifReader.IsMdifExtension(ext))
        {
            await LoadBinaryDatasetAsync(path);
            return;
        }

        if (!IsSnpExtension(ext)) return;

        // If a broken Touchstone entry matches this path, restore it.
        var broken = Entries.FirstOrDefault(e =>
            e.Kind == SourceKind.Touchstone && e.IsBroken &&
            string.Equals(e.FilePath, path, StringComparison.OrdinalIgnoreCase));
        if (broken != null)
        {
            await RestoreBrokenEntry(broken, path);
            return;
        }

        // Skip normal duplicates
        if (Entries.Any(e => !e.IsBroken &&
                string.Equals(e.FilePath, path, StringComparison.OrdinalIgnoreCase)))
            return;

        SNP? snp;
        try { snp = await Task.Run(() => TouchstoneIO.ReadFile(path)); }
        catch { return; }

        snp.FilePath = path;
        var newEntry = new DataSourceEntryViewModel(snp, this);
        Entries.Add(newEntry);
        UpdateDisplayNames();
        LibraryChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Load a Touchstone or .npy file supplied as an <see cref="IStorageFile"/>
    /// (e.g. from a macOS Apple Event / Finder double-click).
    /// Touchstone → reads via <see cref="IStorageFile.OpenReadAsync"/> for
    /// security-scoped URL access.  .npy → uses LocalPath directly.
    /// </summary>
    public async Task LoadFileAsync(IStorageFile file)
    {
        string path = Path.GetFullPath(file.Path.LocalPath);
        string ext  = Path.GetExtension(path);

        if (IsNpyExtension(ext))
        {
            await LoadNpyAsync(path);
            return;
        }

        if (IsSplExtension(ext))
        {
            await LoadSplAsync(path);
            return;
        }

        if (IsLpcwaveExtension(ext))
        {
            await LoadLpcwaveAsync(path);
            return;
        }

        if (CircuitRF.Render.DataDisplay.PlotSourceFile.IsBinaryDataset(path) || RfCore.Mdif.MdifReader.IsMdifExtension(ext))
        {
            await LoadBinaryDatasetAsync(path);
            return;
        }

        if (!IsSnpExtension(ext)) return;

        var broken = Entries.FirstOrDefault(e =>
            e.Kind == SourceKind.Touchstone && e.IsBroken &&
            string.Equals(e.FilePath, path, StringComparison.OrdinalIgnoreCase));
        if (broken != null) { await RestoreBrokenEntry(broken, path); return; }

        if (Entries.Any(e => !e.IsBroken &&
                string.Equals(e.FilePath, path, StringComparison.OrdinalIgnoreCase)))
            return;

        SNP? snp;
        try
        {
            // Open via the storage API so macOS security-scoped URLs are handled.
            using var stream = await file.OpenReadAsync();
            // The port count MUST come from the extension: a TextReader has no filename, and
            // inference from the data alone throws for N > 2 (an .sNp row is split across several
            // physical lines). Without this an .s3p/.s4p silently failed to load here — while the
            // path-based loader above, which does pass it, worked fine.
            int? portsFromExt = TouchstoneIO.ParsePortsFromExtension(path);
            snp = await Task.Run(() =>
            {
                using var reader = new StreamReader(stream);
                return TouchstoneIO.Read(reader, portsFromExt);
            });
        }
        catch { return; }

        snp.FilePath = path;
        var newEntry2 = new DataSourceEntryViewModel(snp, this);
        Entries.Add(newEntry2);
        UpdateDisplayNames();
        LibraryChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Add a placeholder entry for a file that could not be found on disk.
    /// Routes by extension: Touchstone → SNP broken entry; .npy → .npy broken entry.
    /// Does not fire LibraryChanged — the caller is responsible for adding
    /// any associated Trace objects before PlotInspectorViewModels subscribe.
    /// </summary>
    public void AddBrokenEntry(string path)
    {
        if (Entries.Any(e => string.Equals(e.FilePath, path,
                StringComparison.OrdinalIgnoreCase)))
            return;

        DataSourceEntryViewModel entry;
        string brokenExt = Path.GetExtension(path);
        if (IsNpyExtension(brokenExt))
        {
            // Broken .npy: use SNP.CreateBroken so IsBroken returns true,
            // but store no DataSet (file is missing).
            entry = new DataSourceEntryViewModel(path, data: null, snp: SNP.CreateBroken(path), this);
        }
        else if (IsSplExtension(brokenExt))
        {
            entry = new DataSourceEntryViewModel(path, data: null, snp: SNP.CreateBroken(path), this,
                                                 SourceKind.Spl);
        }
        else if (IsLpcwaveExtension(brokenExt))
        {
            entry = new DataSourceEntryViewModel(path, data: null, snp: SNP.CreateBroken(path), this,
                                                 SourceKind.Lpcwave);
        }
        else if (IsBinaryDatasetExtension(brokenExt))
        {
            entry = new DataSourceEntryViewModel(path, data: null, snp: SNP.CreateBroken(path), this,
                                                 SourceKind.BinaryDataset);
        }
        else
        {
            var snp = SNP.CreateBroken(path);
            entry = new DataSourceEntryViewModel(snp, this);
        }

        Entries.Add(entry);
        UpdateDisplayNames();
        // No LibraryChanged: broken entries have no usable data to rebuild paths with.
    }

    /// <summary>
    /// Replace a broken entry's data with a freshly-loaded file.
    /// Routes by extension; updates the path if the user chose a different location.
    /// </summary>
    public async Task RestoreBrokenEntry(DataSourceEntryViewModel entry, string newPath)
    {
        if (entry.Kind == SourceKind.BinaryDataset)
        {
            if (!await RefreshBinaryDatasetAsync(entry, newPath)) return;
            UpdateDisplayNames();
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (entry.Kind == SourceKind.Npy)
        {
            DataSet data;
            try { data = (await Task.Run(() => DataSetImporter.Import(newPath))).DataSet; data.BindsAnalysisNamesToFlatCubes = true; }
            catch (Exception ex) { MarkRefused(entry, ex); return; }

            entry.LoadError = null;
            entry.RefreshNpy(data, newPath);
            UpdateDisplayNames();
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (entry.Kind == SourceKind.Spl)
        {
            DataSet data;
            try { data = await Task.Run(() => LoadpullFiles.Read(newPath)); }
            catch (Exception ex) { MarkRefused(entry, ex); return; }

            entry.LoadError = null;
            entry.RefreshLoadpull(data, newPath);
            UpdateDisplayNames();
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (entry.Kind == SourceKind.Lpcwave)
        {
            DataSet data;
            try { data = await Task.Run(() => LoadpullFiles.Read(newPath)); }
            catch (Exception ex) { MarkRefused(entry, ex); return; }

            entry.LoadError = null;
            entry.RefreshLoadpull(data, newPath);
            UpdateDisplayNames();
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            SNP newData;
            try { newData = await Task.Run(() => TouchstoneIO.ReadFile(newPath)); }
            catch { return; }

            entry.RefreshTouchstone(newData, newPath);
            UpdateDisplayNames();
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Reload an entry from disk, or prompt the user to find a missing file
    /// when the entry is broken.
    /// </summary>
    public async Task ReloadAsync(DataSourceEntryViewModel entry)
    {
        bool filePresent = !string.IsNullOrEmpty(entry.FilePath)
                           && File.Exists(entry.FilePath);

        // A binary dataset that is there but was refused: read it again rather than ask where it went.
        if (entry.LoadError is not null && filePresent)
        {
            await RestoreBrokenEntry(entry, entry.FilePath!);
            return;
        }

        if (entry.IsBroken || !filePresent)
        {
            // Missing file — ask the user to locate it.
            if (FindMissingFileAsync is null) return;
            string? newPath = await FindMissingFileAsync(entry.FilePath ?? "");
            if (newPath is null) return;
            await RestoreBrokenEntry(entry, newPath);
            return;
        }

        // While the display is frozen, the result this reload replaces is kept to be drawn under the new one.
        var replaced = IsFrozen ? entry.Data : null;

        if (entry.Kind == SourceKind.BinaryDataset)
        {
            if (!await RefreshBinaryDatasetAsync(entry, entry.FilePath!)) return;
            KeepFrozenRun(entry, replaced);
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (entry.Kind == SourceKind.Npy)
        {
            DataSet data;
            try { data = (await Task.Run(() => DataSetImporter.Import(entry.FilePath!))).DataSet; data.BindsAnalysisNamesToFlatCubes = true; }
            catch { return; }

            // The file on disk is the newer version now, published or not (R-to3-5).
            ForgetPublication(entry);
            entry.RefreshNpy(data, entry.FilePath!);
            KeepFrozenRun(entry, replaced);
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (entry.Kind == SourceKind.Spl)
        {
            DataSet data;
            try { data = await Task.Run(() => LoadpullFiles.Read(entry.FilePath!)); }
            catch { return; }

            entry.RefreshLoadpull(data, entry.FilePath!);
            KeepFrozenRun(entry, replaced);
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (entry.Kind == SourceKind.Lpcwave)
        {
            DataSet data;
            try { data = await Task.Run(() => LoadpullFiles.Read(entry.FilePath!)); }
            catch { return; }

            entry.RefreshLoadpull(data, entry.FilePath!);
            KeepFrozenRun(entry, replaced);
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            SNP newData;
            try { newData = await Task.Run(() => TouchstoneIO.ReadFile(entry.FilePath!)); }
            catch { return; }

            entry.RefreshTouchstone(newData, entry.FilePath!);
            KeepFrozenRun(entry, replaced);
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Reload only the entries whose source file matches one of <paramref name="changedAbsPaths"/>
    /// (used after a run regenerates .npy results). Files that don't exist are skipped (no missing-file prompt).
    /// Fires LibraryChanged per reloaded entry so open inspectors rebuild + redraw the affected traces only.</summary>
    public async Task ReloadChangedAsync(IReadOnlyCollection<string> changedAbsPaths)
    {
        if (changedAbsPaths.Count == 0) return;
        // Not a click, but the same kind of fact: this is the post-run auto-refresh, and it replaces
        // the DataSet every open trace resolves against. The reported trails show a run ending and
        // resolves failing 76 ms later with nothing in between to connect them.
        Gesture.Note("library.reloadChanged", $"{changedAbsPaths.Count} path(s)");
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in changedAbsPaths) set.Add(Path.GetFullPath(p));

        foreach (var entry in Entries.ToList())   // snapshot: ReloadAsync may mutate state
        {
            if (entry.FilePath is not string fp) continue;
            if (!set.Contains(Path.GetFullPath(fp))) continue;
            if (!File.Exists(fp)) continue;        // never trigger the FindMissingFileAsync prompt during auto-refresh
            await ReloadAsync(entry);              // in-place refresh + LibraryChanged
        }
    }

    /// <summary>
    /// The one mutator for <see cref="DataSourceEntryViewModel.Alias"/> (R-res-4) — enforces
    /// uniqueness within the library (case-insensitive) so trace labels qualified by alias are
    /// never ambiguous. Blank input falls back to the entry's own file stem. Returns false (leaving
    /// the alias unchanged) when the candidate collides with a DIFFERENT entry's alias.
    /// </summary>
    public bool TrySetAlias(DataSourceEntryViewModel entry, string proposed)
    {
        var candidate = string.IsNullOrWhiteSpace(proposed)
            ? DataSourceEntryViewModel.DefaultAlias(entry.FileName)
            : proposed.Trim();

        bool collides = Entries.Any(e =>
            !ReferenceEquals(e, entry) &&
            string.Equals(e.Alias, candidate, StringComparison.OrdinalIgnoreCase));
        if (collides) return false;

        entry.Alias = candidate;
        LibraryChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Looks up the alias of the entry whose FilePath matches <paramref name="absPath"/>,
    /// or null when there is no such entry (e.g. a trace bound to a not-yet-loaded source).</summary>
    /// <summary>
    /// True when more than one source is loaded — the input to
    /// <see cref="AppSettingsViewModel.EffectiveShowFilePrefix"/>'s "show the source prefix"
    /// convention. One definition, because two call sites previously counted this differently
    /// (one of them counting only SNP-backed entries, i.e. zero for any number of simulations).
    /// </summary>
    public bool HasMultipleSources => Entries.Count(e => !e.IsBroken) > 1;

    public string? AliasFor(string? absPath)
    {
        if (absPath is null) return null;
        return Entries.FirstOrDefault(e =>
            string.Equals(e.FilePath, absPath, StringComparison.OrdinalIgnoreCase))?.Alias;
    }

    /// <summary>Remove an entry from the library (does not delete the file).</summary>
    public void Remove(DataSourceEntryViewModel entry)
    {
        Gesture.Note("library.remove", $"{Entries.Count} source(s) before");
        ForgetPublication(entry);
        Entries.Remove(entry);
        UpdateDisplayNames();
        LibraryChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- Display name computation ----------------------------------------

    private void UpdateDisplayNames()
    {
        var groups = Entries
            .GroupBy(e => Path.GetFileName(e.FilePath ?? "").ToLowerInvariant())
            .ToList();

        foreach (var group in groups)
        {
            var items = group.ToList();

            if (items.Count == 1)
            {
                items[0].DisplayName = items[0].FileName ?? items[0].FilePath ?? "";
                continue;
            }

            var segments = items
                .Select(e => (e.FilePath ?? "")
                    .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    .Reverse()
                    .ToArray())
                .ToList();

            int maxDepth = segments.Min(s => s.Length);
            int depth    = 1;

            while (depth < maxDepth)
            {
                var suffixes = segments
                    .Select(s => string.Join("/", s.Take(depth).Reverse()))
                    .ToList();

                if (suffixes.Distinct(StringComparer.OrdinalIgnoreCase).Count()
                    == suffixes.Count)
                    break;

                depth++;
            }

            for (int i = 0; i < items.Count; i++)
                items[i].DisplayName = string.Join("/",
                    segments[i].Take(depth).Reverse());
        }
    }

    // ---- Private helpers --------------------------------------------------

    private async Task LoadNpyAsync(string path)
    {
        // Restore broken .npy entry if present.
        var broken = Entries.FirstOrDefault(e =>
            e.Kind == SourceKind.Npy && e.IsBroken &&
            string.Equals(e.FilePath, path, StringComparison.OrdinalIgnoreCase));
        if (broken != null)
        {
            await RestoreBrokenEntry(broken, path);
            return;
        }

        // Skip normal duplicates.
        if (Entries.Any(e => !e.IsBroken &&
                string.Equals(e.FilePath, path, StringComparison.OrdinalIgnoreCase)))
            return;

        DataSet data;
        try { data = (await Task.Run(() => DataSetImporter.Import(path))).DataSet; data.BindsAnalysisNamesToFlatCubes = true; }
        catch (Exception ex) { AddRefusedEntry(path, SourceKind.Npy, ex); return; }

        // A grouped run ("SP1.S") deliberately gets NO SNP — it goes through the cube path, which
        // can carry axes an SNP structurally cannot (a swept S cube is rank 4). See
        // brief-sparam-run-add-trace. Only a flat/Touchstone-shaped default-group S becomes an SNP.
        SNP? snp = null;
        if (data.Contains("S"))
        {
            try
            {
                snp = DataSetBuilder.ToSnp(data);
                snp.FilePath = path;
            }
            catch { snp = null; }
        }

        var npyEntry = new DataSourceEntryViewModel(path, data, snp, this);
        Entries.Add(npyEntry);
        UpdateDisplayNames();
        LibraryChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task LoadSplAsync(string path)
    {
        var broken = Entries.FirstOrDefault(e =>
            e.Kind == SourceKind.Spl && e.IsBroken &&
            string.Equals(e.FilePath, path, StringComparison.OrdinalIgnoreCase));
        if (broken != null)
        {
            await RestoreBrokenEntry(broken, path);
            return;
        }

        if (Entries.Any(e => !e.IsBroken &&
                string.Equals(e.FilePath, path, StringComparison.OrdinalIgnoreCase)))
            return;

        DataSet data;
        try { data = await Task.Run(() => LoadpullFiles.Read(path)); }
        catch (Exception ex) { AddRefusedEntry(path, SourceKind.Spl, ex); return; }

        var entry = new DataSourceEntryViewModel(path, data, null, this, SourceKind.Spl);
        Entries.Add(entry);
        UpdateDisplayNames();
        LibraryChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task LoadLpcwaveAsync(string path)
    {
        var broken = Entries.FirstOrDefault(e =>
            e.Kind == SourceKind.Lpcwave && e.IsBroken &&
            string.Equals(e.FilePath, path, StringComparison.OrdinalIgnoreCase));
        if (broken != null)
        {
            await RestoreBrokenEntry(broken, path);
            return;
        }

        if (Entries.Any(e => !e.IsBroken &&
                string.Equals(e.FilePath, path, StringComparison.OrdinalIgnoreCase)))
            return;

        DataSet data;
        try { data = await Task.Run(() => LoadpullFiles.Read(path)); }
        catch (Exception ex) { AddRefusedEntry(path, SourceKind.Lpcwave, ex); return; }

        var entry = new DataSourceEntryViewModel(path, data, null, this, SourceKind.Lpcwave);
        Entries.Add(entry);
        UpdateDisplayNames();
        LibraryChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// A <c>.npy</c>, <c>.spl</c> or <c>.lpcwave</c> that is there but could not be read: a BROKEN entry carrying why,
    /// as a refused binary dataset gets, so the source shows as Unreadable instead of vanishing and its traces say so.
    /// </summary>
    private void AddRefusedEntry(string path, SourceKind kind, Exception ex)
    {
        var entry = new DataSourceEntryViewModel(path, data: null, snp: SNP.CreateBroken(path), this, kind);
        entry.LoadError = RefusalSentence(ex);
        Entries.Add(entry);
        UpdateDisplayNames();
    }

    private static void MarkRefused(DataSourceEntryViewModel entry, Exception ex)
    {
        entry.LoadError = RefusalSentence(ex);
        entry.NotifyBrokenStateChanged();
    }

    /// <summary>A reader's own refusal reads as it is; anything else is a defect in the reader, so its kind is kept.</summary>
    internal static string RefusalSentence(Exception ex) =>
        ex is InvalidDataException or FormatException or IOException or UnauthorizedAccessException or NotSupportedException
            ? ex.Message
            : $"{ex.GetType().Name}: {ex.Message}";

    /// <summary>
    /// A binary simulation dataset, read through <see cref="CircuitRF.Render.DataDisplay.PlotSourceFile"/> — the
    /// loader <c>circuitrf read</c>, <c>plot</c> and <c>render --data</c> use — and never a second reader call, so
    /// the window and the CLI cannot disagree about a file. A refused file (not a grid, an unknown container
    /// version) becomes a BROKEN entry carrying the reader's sentence, rather than nothing at all.
    /// </summary>
    private async Task LoadBinaryDatasetAsync(string path)
    {
        var existing = Entries.FirstOrDefault(e =>
            string.Equals(e.FilePath, path, StringComparison.OrdinalIgnoreCase));
        if (existing is { IsBroken: true, Kind: SourceKind.BinaryDataset })
        {
            await RestoreBrokenEntry(existing, path);
            return;
        }
        if (existing is not null) return;

        var (data, _, error, notes) = await Task.Run(() => CircuitRF.Render.DataDisplay.PlotSourceFile.LoadWithNotes(path));
        var entry = data is null
            ? new DataSourceEntryViewModel(path, data: null, snp: SNP.CreateBroken(path), this, SourceKind.BinaryDataset)
            : new DataSourceEntryViewModel(path, data, snp: null, this, SourceKind.BinaryDataset);
        entry.Notes     = notes;
        entry.LoadError = data is null ? error : null;
        Entries.Add(entry);
        UpdateDisplayNames();
        if (data is not null) LibraryChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Re-reads a binary dataset entry in place — the same in-place refresh a <c>.npy</c> takes, so every
    /// trace bound to it keeps its identity. False (with the reader's sentence on the entry) when it was refused.</summary>
    private static async Task<bool> RefreshBinaryDatasetAsync(DataSourceEntryViewModel entry, string path)
    {
        var (data, _, error, notes) = await Task.Run(() => CircuitRF.Render.DataDisplay.PlotSourceFile.LoadWithNotes(path));
        if (data is null) { entry.LoadError = error; entry.NotifyBrokenStateChanged(); return false; }
        entry.Notes     = notes;
        entry.LoadError = null;
        entry.RefreshNpy(data, path);
        return true;
    }

    // ---- Test helpers (accessible to CircuitRF.Ui.Tests via InternalsVisibleTo) ----

    internal void FireLibraryChangedForTest() => LibraryChanged?.Invoke(this, EventArgs.Empty);

    // ---- Extension helpers ------------------------------------------------

    /// <summary>A Touchstone extension of any port count (<c>.s1p</c>, <c>.s20p</c>, …), <c>.snp</c> or <c>.ts</c> — the
    /// viewer's own rule, so a file the pickers offer is one this library loads.</summary>
    private static bool IsSnpExtension(string ext) =>
        string.Equals(ext, ".snp", StringComparison.OrdinalIgnoreCase) || Archive.WorkspaceArchiveScanner.IsTouchstone(ext);
    private static bool IsNpyExtension(string ext)      =>
        string.Equals(ext, ".npy",      StringComparison.OrdinalIgnoreCase);
    private static bool IsSplExtension(string ext)      =>
        string.Equals(ext, ".spl",      StringComparison.OrdinalIgnoreCase);
    /// <summary>The wave-file loadpull formats — <c>.lpcwave</c>, <c>.satwave</c>, <c>.cst</c> — which share one source kind;
    /// every one is read through <see cref="LoadpullFiles"/>.</summary>
    private static bool IsLpcwaveExtension(string ext)  =>
        LoadpullFiles.IsLoadpullExtension(ext) && !IsSplExtension(ext);
    private static bool IsBinaryDatasetExtension(string ext) =>
        string.Equals(ext, ".ds",       StringComparison.OrdinalIgnoreCase);
}
