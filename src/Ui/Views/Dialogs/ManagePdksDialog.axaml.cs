using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Platform.Storage;
using CircuitRF.Design.ProcessKits;
using CircuitRF.Design.VendorLibraries;
using CircuitRF.Ui.Messages;
using CircuitRF.Ui.Schematic;
using Material.Icons;
using Material.Icons.Avalonia;

namespace CircuitRF.Ui.Views.Dialogs;

/// <summary>
/// The management surface for a workspace's library references — PDKs and vendor part libraries
/// (brief vendorlib-1 R-vl1-4b): add, remove, reveal, validate. Shown as <b>Manage Libraries…</b>;
/// the type keeps its older name, which no reader sees.
///
/// <para><b>Why it is required rather than nice to have.</b> A kit's parts used to appear in the
/// Project Tree as ordinary cell folders. They are held in memory now, so they appear nowhere — and
/// without this dialog a workspace's dependency on a kit would be invisible until something failed to
/// resolve, with nowhere to go and repair it.</para>
///
/// <para>Every decision here lives in <see cref="PdkReferenceManager"/> and
/// <see cref="VendorLibraryRefs"/>, which are framework-free and tested. This is presentation plus the two things that genuinely need a window: a folder picker and
/// the platform's file manager.</para>
/// </summary>
public partial class ManagePdksDialog : Window
{
    /// <summary>What the caller must supply — the dialog owns no workspace state of its own.</summary>
    public sealed record Context(
        string WorkspaceRootDir,
        List<CwsPdkRef> Refs,
        IReadOnlyList<string> PlacedPartRefs,
        Action Save,
        Action<string> Reveal,
        /// <summary>Re-read every referenced kit. Called after ANY change to the reference set.</summary>
        Action Loaded,
        Action<MessageLevel, string> Report,
        /// <summary>
        /// A kit was just added or repaired: its name and the folder it was read from.
        ///
        /// <para>Reported rather than acted on HERE because the follow-up a caller wants — offering to
        /// build a technology from the kit's process data, exactly as File ▸ Import ▸ PDK does — opens
        /// dialogs of its own, and this dialog is modal. The caller collects these and acts once this
        /// one has closed, so two modals are never stacked.</para>
        /// </summary>
        Action<string, string>? KitAdded = null,
        /// <summary>The workspace's vendor-library references. Saved by <see cref="Save"/> with the kits.</summary>
        List<CwsVendorLibraryRef>? VendorRefs = null,
        /// <summary>The File/Name of every SpiceModel placed in an OPEN schematic.</summary>
        IReadOnlyList<(string File, string Name)>? PlacedVendorParts = null,
        /// <summary>
        /// Adds a vendor library from a picked folder into <see cref="VendorRefs"/> — the same confirm
        /// step and report File ▸ Add Vendor Library… uses. Null when the user cancelled.
        /// </summary>
        Func<Window, string, VendorLibraryBuild, Task<string?>>? AddVendor = null,
        /// <summary>
        /// Adds a process kit's devices from a picked folder into <see cref="VendorRefs"/>, or says why it could not.
        /// Called off the UI thread. Its technology is offered by the caller once this dialog has closed, for the reason
        /// <see cref="KitAdded"/> gives.
        /// </summary>
        Func<string, (ProcessKitAddResult? Added, string? Problem)>? AddProcessKit = null);

    /// <summary>One row: a PDK or a vendor library.</summary>
    internal sealed class LibraryRow
    {
        public PdkReferenceManager.RefStatus? Pdk    { get; init; }
        public VendorLibraryRefs.Status?      Vendor { get; init; }

        public bool    IsVendor     => Vendor is not null;
        /// <summary>A vendor-library reference whose folder is a circuitRF process kit — set when the row is built,
        /// because deciding it reads the kit's technology file.</summary>
        public bool    IsProcessKit { get; init; }
        public string  Name         => Vendor?.Name ?? Pdk!.Provider;
        public string  Kind         => IsProcessKit ? "Process kit" : IsVendor ? "Vendor library" : "PDK";
        public string? ResolvedPath => IsVendor ? Vendor!.ResolvedPath : Pdk!.ResolvedPath;
        public bool    IsExternal   => IsVendor ? Vendor!.IsExternal : Pdk!.IsExternal;

        /// <summary>The state in WORDS — a parts count when healthy, the problem otherwise.</summary>
        public string State => IsVendor
            ? !Vendor!.Exists
                ? "Missing"
                : Vendor.Parts is { } n
                    ? IsProcessKit ? PdkPartInstaller.Plural(n, "device", "devices") : PdkPartInstaller.Plural(n, "part", "parts")
                    : "Indexing…"
            : Pdk!.State switch
            {
                PdkReferenceManager.RefState.Missing => "Missing",
                PdkReferenceManager.RefState.Drifted => "Needs attention",
                _                                    => PdkPartInstaller.Plural(Pdk.PartsLoaded, "part", "parts"),
            };

        public string Line1 => $"{Name}   ·   {(IsExternal ? "outside this workspace" : "inside this workspace")}";
        public string Line2 => ResolvedPath ?? Vendor?.StoredPath ?? "";

    }

    private Context? _ctx;
    private IReadOnlyList<LibraryRow> _rows = [];

    /// <summary>Set only by <see cref="Body"/>, for a documentation figure. See its own note.</summary>
    private IReadOnlyList<PdkReferenceManager.RefStatus>? _fixedRows;

    public ManagePdksDialog()
    {
        InitializeComponent();
        RefList.ItemTemplate = RowTemplate();

        // A vendor library's index is built in the background; the row says "Indexing…" until it
        // lands, and is redrawn then rather than polled.
        VendorLibraryIndex.Built += OnIndexBuilt;
        Closed += (_, _) => VendorLibraryIndex.Built -= OnIndexBuilt;
    }

    private void OnIndexBuilt(string root) => Dispatcher.UIThread.Post(() => Refresh());

    /// <summary>Kind · name and path · state/parts.</summary>
    /// <remarks>
    /// Must tolerate a null row: when Remove shrinks the list, Avalonia recycles the removed row's
    /// container and builds this template once more with NO item while clearing it. An unguarded
    /// <c>row.Kind</c> there was an unhandled exception on the UI thread — Remove closed the app.
    /// </remarks>
    private static FuncDataTemplate<LibraryRow> RowTemplate() => new((row, _) =>
    {
        if (row is null) return new TextBlock();
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("110,*,Auto") };
        grid.Children.Add(new TextBlock
        {
            Text = row.Kind, FontSize = 11, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Top,
        });
        var name = new StackPanel { Spacing = 1 };
        name.Children.Add(new TextBlock { Text = row.Line1, FontSize = 12, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis });
        name.Children.Add(new TextBlock { Text = row.Line2, FontSize = 10, Opacity = 0.65, TextTrimming = Avalonia.Media.TextTrimming.PrefixCharacterEllipsis });
        // brief vendorlib-15 §5c: a signed library's row says who signed it, and asks about a key not yet trusted.
        if (row.IsVendor && row.ResolvedPath is { } root && VendorLibraryIndex.Latest(root)?.Signature is { } signature
            && Controls.LibrarySignatureLine.For(signature) is { } signed)
            name.Children.Add(signed);
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);
        var state = new TextBlock { Text = row.State, FontSize = 11, Margin = new Avalonia.Thickness(10, 0, 12, 0) };
        Grid.SetColumn(state, 2);
        grid.Children.Add(state);
        // Whether new workspaces reference a library is Settings ▸ Vendor Libraries' question (owner, 2026-12-13): it is
        // the user's, not this workspace's, and asked here it went unseen.
        return grid;
    });

    /// <summary>
    /// Build the dialog against <paramref name="context"/> and hand back its CONTENT, populated.
    /// </summary>
    /// <remarks>
    /// For the user-docs factory. A Window cannot be hosted inside another Window, so the figure
    /// takes the content out — the same lift the Setup Analyses figure makes, and for the same
    /// reason: a fixture that rebuilt this layout would be photographing a second implementation that
    /// drifts from the real one the moment either changes.
    /// </remarks>
    /// <param name="rows">
    /// Pre-computed reference statuses, for a figure. Supplying them skips
    /// <see cref="PdkReferenceManager.Describe"/> — which reads the FILESYSTEM, and would put the
    /// generating machine's temp path in a committed figure and change it on every run. Everything
    /// downstream (the row formatting, the detail note, the buttons, the layout) is still the
    /// dialog's own. Null takes the ordinary path.
    /// </param>
    internal static Control Body(Context context,
                                 IReadOnlyList<PdkReferenceManager.RefStatus>? rows = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        var dlg = new ManagePdksDialog { _ctx = context, _fixedRows = rows };
        dlg.Refresh(selectFirst: true);
        var body = (Control)dlg.Content!;
        dlg.Content = null;
        return body;
    }

    public static async Task ShowAsync(Window? owner, Context context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (owner is null) return;

        var dlg = new ManagePdksDialog { _ctx = context };
        dlg.Refresh(selectFirst: true);
        await dlg.ShowDialog(owner);
    }

    /// <summary>
    /// Rebuilds the list from the reference set, preserving the selected kit where it can.
    /// </summary>
    /// <param name="selectFirst">
    /// Whether to fall back to the first kit when nothing ends up selected. True only on first open,
    /// where landing on a selection is helpful. On every later rebuild it is false, because "nothing
    /// selected" is then a state the USER chose and re-selecting for them would undo it — the same
    /// reason an editor does not re-select after you click away.
    /// </param>
    private void Refresh(bool selectFirst = false)
    {
        if (_ctx is null) return;

        var was = SelectedStatus();

        var pdkRows = (_fixedRows ?? PdkReferenceManager.Describe(_ctx.WorkspaceRootDir, _ctx.Refs))
            .Select(p => new LibraryRow { Pdk = p });
        var vendorRows = VendorLibraryRefs.List(_ctx.WorkspaceRootDir, _ctx.VendorRefs ?? [])
            .Select(v => new LibraryRow
            {
                Vendor = v,
                IsProcessKit = v.Exists && v.ResolvedPath is { } root && CircuitRF.Design.ProcessKits.ProcessKits.IsKit(root),
            });
        _rows = [.. pdkRows, .. vendorRows];

        // A library with no finished index yet gets one started; its row is redrawn when it lands.
        foreach (var r in _rows.Where(r => r.IsVendor && r.Vendor!.Exists && r.Vendor.Parts is null))
            _ = VendorLibraryIndex.StartBuild(r.ResolvedPath!);

        // Re-pointing the list clears its selection and the line below sets it again; neither is the user choosing a
        // library, so OnSelectionChanged leaves the result alone while it happens and it is judged once, after.
        _refreshing = true;
        RefList.ItemsSource   = _rows;
        EmptyMessage.IsVisible = _rows.Count == 0;

        int index = was is null
            ? (selectFirst && _rows.Count > 0 ? 0 : -1)
            : IndexOfProvider(was.Name, was.IsVendor);

        // A kit that was selected and is no longer listed (it was just removed) leaves nothing
        // selected rather than jumping to a neighbour — a verdict must never appear to belong to a
        // kit the user did not pick.
        RefList.SelectedIndex = index;
        _refreshing = false;
        HideResultUnlessItIsFor(SelectedStatus());
        UpdateDetail();
    }

    /// <summary>True while <see cref="Refresh"/> rebuilds the list.</summary>
    private bool _refreshing;

    /// <summary>The library the result panel speaks for: the row selected when its action started.</summary>
    private (string Name, bool Vendor)? _resultFor;

    /// <summary>
    /// A result belongs to the library it was produced for, so it goes when another is selected. Only then: Validate
    /// on a library rebuilds the list straight after, and so does a library's index landing in the background, and
    /// clearing on every rebuild showed the result for an instant and took it away before it could be read.
    /// </summary>
    private void HideResultUnlessItIsFor(LibraryRow? row)
    {
        if (row is not null && _resultFor is { } r && r.Vendor == row.IsVendor
            && string.Equals(r.Name, row.Name, StringComparison.OrdinalIgnoreCase)) return;
        ResultPanel.IsVisible = false;
    }

    /// <summary>
    /// Clicking the empty space below the list clears the selection — the standard way to mean "none
    /// of these". Clicking an already-selected row deliberately does NOT deselect: that makes a
    /// double-click on a row toggle it off, which reads as the list losing your selection.
    /// </summary>
    private void OnListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Control c && c.FindAncestorOfType<ListBoxItem>() is null)
            RefList.SelectedIndex = -1;
    }

    private int IndexOfProvider(string name, bool vendor = false)
    {
        for (int i = 0; i < _rows.Count; i++)
            if (_rows[i].IsVendor == vendor
                && string.Equals(_rows[i].Name, name, StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }

    private LibraryRow? SelectedStatus()
    {
        int i = RefList.SelectedIndex;
        return i >= 0 && i < _rows.Count ? _rows[i] : null;
    }

    private CwsPdkRef? SelectedRef()
    {
        if (_ctx is null || SelectedStatus() is not { IsVendor: false } s) return null;
        return _ctx.Refs.FirstOrDefault(
            r => string.Equals(r.Provider, s.Name, StringComparison.OrdinalIgnoreCase));
    }

    private CwsVendorLibraryRef? SelectedVendorRef()
    {
        if (_ctx?.VendorRefs is null || SelectedStatus() is not { IsVendor: true } s) return null;
        return _ctx.VendorRefs.FirstOrDefault(
            r => string.Equals(r.Name, s.Name, StringComparison.OrdinalIgnoreCase));
    }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        // A result belongs to the kit it was produced for, so selecting another one clears it rather
        // than leaving a verdict sitting under a different kit's name.
        if (_refreshing) return;
        HideResultUnlessItIsFor(SelectedStatus());
        UpdateDetail();
    }

    private void UpdateDetail()
    {
        var s = SelectedStatus();
        bool any = s is not null;

        RemoveButton.IsEnabled   = any;
        RevealButton.IsEnabled   = any && s!.ResolvedPath is { } p && Directory.Exists(p);
        ValidateButton.IsEnabled = any;
        AsProcessKitButton.IsVisible = s?.Pdk?.ProcessKitDir is not null;

        // Said per row, because it is only true per row: a kit inside the workspace tree travels with
        // it, one outside does not. The positive case is stated too — "will this survive being shared"
        // is the question this dialog exists to answer, and silence is not an answer.
        DetailText.Text = s is null
            ? ""
            : s.IsVendor
                ? VendorDetail(s)
            : s.Pdk!.Detail.Length > 0
                ? s.Pdk.Detail
                : s.IsExternal
                    ? "This kit lives outside the workspace, so sharing the workspace does not carry " +
                      "it — a colleague will need their own copy and will repair the reference here."
                    : "This kit lives inside the workspace, so sharing the workspace carries it.";
    }

    /// <summary>The detail line for a vendor library: what is wrong, or whether sharing carries it.</summary>
    private static string VendorDetail(LibraryRow s)
    {
        if (!s.Vendor!.Exists)
            return "The library folder is not there. Add the folder again under the same name to repair the " +
                   "reference — every placed part resolves again — or remove it.";
        string share = s.IsExternal
            ? "This library lives outside the workspace, so sharing the workspace does not carry it — a " +
              "colleague will need their own copy and will repair the reference here."
            : "This library lives inside the workspace, so sharing the workspace carries it.";
        return VendorLibraryIndex.Latest(s.ResolvedPath!)?.UnreadableSentence is { } unreadable
            ? $"{unreadable} {share}"
            : share;
    }

    // ── Actions ───────────────────────────────────────────────────────────────

    private async void OnAddClick(object? sender, RoutedEventArgs e)
    {
        if (_ctx is null) return;

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title         = "Choose the kit's or the vendor library's folder",
            AllowMultiple = false,
        });

        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { Length: > 0 } path) return;

        // Classified by CONTENT, never asked (R-vl1-4b): readable .subckt parts and no kit structure
        // is a vendor library. Off the UI thread — a library is indexed to find out.
        if (_ctx.AddVendor is not null)
        {
            ShowBusy($"Reading '{Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}'…");
            (VendorLibraryRefs.FolderKind Kind, VendorLibraryBuild? Build, string? ProcessKit) kind;
            try
            {
                kind = await Task.Run(() =>
                {
                    if (CircuitRF.Design.ProcessKits.ProcessKits.FolderOf(path) is { } kit) return (VendorLibraryRefs.FolderKind.ProcessKit, null, kit);
                    var (k, build) = VendorLibraryRefs.Classify(path);
                    return (k, build, (string?)null);
                });
            }
            finally { HideBusy(); }

            if (kind.ProcessKit is { } processKit && _ctx.AddProcessKit is not null)
            {
                await AddProcessKitAsync(processKit);
                return;
            }
            if (kind.Kind == VendorLibraryRefs.FolderKind.UnreadableLibrary)
            {
                ShowResult(kind.Build!.Refusal ?? "That folder holds no readable part.", [], clean: false);
                return;
            }
            if (kind.Kind == VendorLibraryRefs.FolderKind.VendorLibrary)
            {
                ResultPanel.IsVisible = false;
                if (await _ctx.AddVendor(this, path, kind.Build!) is not { } added) return;

                _ctx.Save();
                Refresh();
                RefList.SelectedIndex = IndexOfProvider(added, vendor: true);
                ShowResult($"Added '{added}' — {kind.Build!.SummaryLines()[0]}", [.. kind.Build.SummaryLines().Skip(1)]);
                return;
            }
        }

        // Off the UI thread: adding a kit READS it, which on a real one is a few hundred
        // milliseconds of file enumeration and netlist parsing, and this dialog is what the user is
        // looking at while it happens. Awaited, so nothing else here touches _ctx.Refs meanwhile.
        ShowBusy($"Reading '{Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}'…");
        (PdkPartInstaller.InstallOutcome? outcome, string? problem) result;
        try
        {
            result = await Task.Run(() =>
            {
                var o = PdkReferenceManager.AddOrRepair(
                    _ctx.WorkspaceRootDir, _ctx.Refs, path, out string? p);
                return (o, p);
            });
        }
        finally { HideBusy(); }

        var (outcome, problem) = result;

        if (outcome is null)
        {
            // Shown as an action RESULT, not as the row detail: the row detail belongs to whatever is
            // selected and is overwritten by the next selection change, which would take the reason
            // the add failed with it.
            ShowResult(problem ?? "That folder could not be added.", [], clean: false);
            return;
        }

        _ctx.Save();
        _ctx.Loaded();

        // Reported to Messages as well as shown here, exactly like File ▸ Import ▸ PDK: this dialog
        // is dismissed and the record of what was added has to outlive it.
        _ctx.Report(MessageLevel.Info,
            $"Manage Libraries — added '{outcome.KitName}': " +
            $"{PdkPartInstaller.Plural(outcome.Items.Count, "placeable part", "placeable parts")}, " +
            $"{PdkPartInstaller.Plural(outcome.SymbolsInstalled, "symbol", "symbols")} read, " +
            $"{PdkPartInstaller.Plural(outcome.IconsFound, "icon", "icons")}.");

        foreach (var n in outcome.Notes ?? []) _ctx.Report(MessageLevel.Info,    $"Manage Libraries — {n}");
        foreach (var d in outcome.Diagnostics) _ctx.Report(MessageLevel.Warning, $"Manage Libraries — {d}");

        // Select the new kit BEFORE showing the result: changing the selection clears the result
        // panel (a verdict belongs to the row it was produced for), so showing it first would have it
        // wiped a line later.
        Refresh();
        RefList.SelectedIndex = IndexOfProvider(outcome.KitName);

        ShowResult(
            $"Added '{outcome.KitName}' — " +
            $"{PdkPartInstaller.Plural(outcome.Items.Count, "placeable part", "placeable parts")}.",
            [.. (outcome.Notes ?? []).Concat(outcome.Diagnostics)]);

        // The kit's SECOND half. Adding a reference here and importing through File ▸ Import ▸ PDK
        // put exactly the same kit into the workspace, so they must offer exactly the same things —
        // and this door offered only the parts, leaving a user who repaired or added a kit here with
        // no technology and no indication one was available.
        _ctx.KitAdded?.Invoke(outcome.KitName, path);
    }

    /// <summary>A process kit that was added as a PDK, added as what it is; the PDK reference goes.</summary>
    private async void OnAsProcessKitClick(object? sender, RoutedEventArgs e)
    {
        if (_ctx?.AddProcessKit is null || SelectedStatus()?.Pdk is not { ProcessKitDir: { } kit } pdk) return;
        AsProcessKitButton.IsEnabled = false;
        try   { await AddProcessKitAsync(kit, replaces: pdk.Provider); }
        finally { AsProcessKitButton.IsEnabled = true; }
    }

    /// <summary>Add for a process kit: its devices now, its technology offered once the dialog closes.</summary>
    /// <param name="replaces">The PDK reference the same folder was added as, dropped once the kit is in.</param>
    private async Task AddProcessKitAsync(string path, string? replaces = null)
    {
        ShowBusy($"Reading '{Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}'…");
        (ProcessKitAddResult? Added, string? Problem) result;
        try   { result = await Task.Run(() => _ctx!.AddProcessKit!(path)); }
        finally { HideBusy(); }

        if (result.Added is not { } added)
        {
            ShowResult(result.Problem ?? "That folder could not be added.", [], clean: false);
            return;
        }

        if (replaces is not null) PdkReferenceManager.Remove(_ctx!.WorkspaceRootDir, _ctx.Refs, replaces, _ctx.PlacedPartRefs);
        _ctx!.Save();
        if (replaces is not null) _ctx.Loaded();
        string devices = added.Parts == 1 ? "1 device" : $"{added.Parts} devices";
        _ctx.Report(MessageLevel.Info, $"Manage Libraries — added the process kit '{added.Name}': {devices} to place.");
        foreach (string n in added.Notes) _ctx.Report(MessageLevel.Info, $"Manage Libraries — {n}");

        Refresh();
        RefList.SelectedIndex = IndexOfProvider(added.Name, vendor: true);
        ShowResult($"Added the process kit '{added.Name}' — {devices}.", added.Notes);
    }

    private async void OnRemoveClick(object? sender, RoutedEventArgs e)
    {
        if (_ctx is null || SelectedStatus() is not { } row) return;
        if (row.IsVendor) { await RemoveVendorAsync(row); return; }
        var s = row.Pdk!;

        int placed = _ctx.PlacedPartRefs.Count(
            cr => PdkKitRegistry.TryParse(cr, out string kit, out _)
               && string.Equals(kit, s.Provider, StringComparison.OrdinalIgnoreCase));

        // Warned, and reversible: nothing is deleted from any schematic. Adding the kit back
        // resolves those parts again, which is why this needs no undo of its own.
        string message = placed > 0
            ? $"Remove the reference to '{s.Provider}'?\n\n" +
              $"{PdkPartInstaller.Plural(placed, "placed part", "placed parts")} will show as " +
              $"unresolved until it is added back. Nothing is deleted from any schematic."
            : $"Remove the reference to '{s.Provider}'?";

        var choice = await new SaveChangesDialog(message, saveLabel: "Remove", dontSaveLabel: null)
            .ShowDialog<SaveChangesResult>(this);
        if (choice != SaveChangesResult.Save) return;

        PdkReferenceManager.Remove(_ctx.WorkspaceRootDir, _ctx.Refs, s.Provider, _ctx.PlacedPartRefs);
        _ctx.Save();
        _ctx.Loaded();

        _ctx.Report(placed > 0 ? MessageLevel.Warning : MessageLevel.Info,
            placed > 0
                ? $"Manage Libraries — removed '{s.Provider}'. " +
                  $"{PdkPartInstaller.Plural(placed, "placed part is", "placed parts are")} now " +
                  $"unresolved; add the kit back to resolve them again."
                : $"Manage Libraries — removed '{s.Provider}'.");

        Refresh();
    }

    /// <summary>Remove for a vendor library: warned with the count of placed parts in OPEN schematics.</summary>
    private async Task RemoveVendorAsync(LibraryRow row)
    {
        if (_ctx?.VendorRefs is null) return;
        var files  = (_ctx.PlacedVendorParts ?? []).Select(p => p.File).ToList();
        int placed = VendorLibraryRefs.CountPlaced(files, row.Name);

        string message = placed > 0
            ? $"Remove the reference to '{row.Name}'?\n\n" +
              $"{PdkPartInstaller.Plural(placed, "placed part", "placed parts")} will show as " +
              $"unresolved until it is added back. Nothing is deleted from any schematic."
            : $"Remove the reference to '{row.Name}'?";

        var choice = await new SaveChangesDialog(message, saveLabel: "Remove", dontSaveLabel: null)
            .ShowDialog<SaveChangesResult>(this);
        if (choice != SaveChangesResult.Save) return;

        VendorLibraryRefs.Remove(_ctx.VendorRefs, row.Name, files);
        _ctx.Save();

        _ctx.Report(placed > 0 ? MessageLevel.Warning : MessageLevel.Info,
            placed > 0
                ? $"Manage Libraries — removed '{row.Name}'. " +
                  $"{PdkPartInstaller.Plural(placed, "placed part is", "placed parts are")} now " +
                  $"unresolved; add the library back to resolve them again."
                : $"Manage Libraries — removed '{row.Name}'.");

        Refresh();
    }

    /// <summary>
    /// A right-click on a library: Reveal in Finder, Validate and, after a separator, Remove &lt;name&gt; — the buttons' own
    /// actions on that row, selected first so the detail line and any result name it (owner, 2026-12-13). The same menu
    /// as Settings ▸ Technology's, and built the same way: one menu filled for the row and opened on the list.
    /// </summary>
    private void OnRefListContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if ((e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext
                is not LibraryRow row) return;
        e.Handled = true;
        RefList.SelectedItem = row;

        RowMenu.ItemsSource = new Control[]
        {
            Item(FileReveal.Label, MaterialIconKind.FolderSearchOutline, RevealButton.IsEnabled, () => OnRevealClick(null, new RoutedEventArgs())),
            Item("Validate", MaterialIconKind.CheckCircleOutline, ValidateButton.IsEnabled, () => OnValidateClick(null, new RoutedEventArgs())),
            new Separator(),
            // "_" marks a menu's access key and is swallowed, and kit names are full of them; "__" is a literal one.
            Item($"Remove {row.Name.Replace("_", "__")}", MaterialIconKind.DeleteOutline, RemoveButton.IsEnabled, () => OnRemoveClick(null, new RoutedEventArgs())),
        };
        RowMenu.Open(RefList);
    }

    /// <summary>The list's row menu, filled for the row right-clicked.</summary>
    internal ContextMenu RowMenu { get; } = new();

    private static MenuItem Item(string header, MaterialIconKind icon, bool enabled, Action act)
    {
        var item = new MenuItem
        {
            Header = header, IsEnabled = enabled,
            Icon   = new MaterialIcon { Kind = icon, Width = 16, Height = 16 },
        };
        item.Click += (_, _) => act();
        return item;
    }

    private void OnRevealClick(object? sender, RoutedEventArgs e)
    {
        if (_ctx is null || SelectedStatus()?.ResolvedPath is not { } path) return;
        _ctx.Reveal(path);
    }

    private async void OnValidateClick(object? sender, RoutedEventArgs e)
    {
        if (_ctx is null) return;
        if (SelectedVendorRef() is { } v) { await ValidateVendorAsync(v); return; }
        if (SelectedRef() is not { } r) return;

        // Same reason as Add: validating re-reads the whole kit from disk. The read is a pure
        // function of what is on disk, so it belongs on a worker thread; everything below, which
        // writes into this dialog, is back on the UI thread after the await.
        var roots  = PdkReferenceManager.LibraryRootsIn(_ctx.WorkspaceRootDir, _ctx.Refs);
        var placed = _ctx.PlacedPartRefs;
        var root   = _ctx.WorkspaceRootDir;

        ShowBusy($"Validating '{r.Provider}'…");
        PdkReferenceManager.ValidationResult result;
        try   { result = await Task.Run(() => PdkReferenceManager.Validate(root, r, placed, roots)); }
        finally { HideBusy(); }

        // The summary says what was CHECKED, not merely whether it passed — a bare "no problems found"
        // cannot be told apart from a check that did nothing.
        var verdict = Verdict(result.IsClean, result.PartsOffered);
        ShowResult(result.Summary, [.. result.Notes.Concat(result.Problems)], result.IsClean, verdict);

        _ctx.Report(verdict, $"Validate PDK — {result.Summary}");
        foreach (string line in result.Problems)
            _ctx.Report(MessageLevel.Warning, $"Validate PDK — {r.Provider}: {line}");

        // Its parts are there but were never loaded, so the list still says it needs attention: load them.
        if (result.PartsOffered > 0 && SelectedStatus()?.Pdk is { PartsLoaded: 0, State: PdkReferenceManager.RefState.Drifted })
        {
            _ctx.Loaded();
            Refresh();
        }
    }

    private async Task ValidateVendorAsync(CwsVendorLibraryRef v)
    {
        var placed = _ctx!.PlacedVendorParts ?? [];
        var root   = _ctx.WorkspaceRootDir;

        ShowBusy($"Validating '{v.Name}'…");
        VendorLibraryRefs.ValidationResult result;
        try   { result = await Task.Run(() => VendorLibraryRefs.Validate(root, v, placed)); }
        finally { HideBusy(); }

        var verdict = Verdict(result.IsClean, result.PartsIndexed);
        ShowResult(result.Summary, [.. result.Notes.Concat(result.Problems)], result.IsClean, verdict);
        _ctx.Report(verdict, $"Validate library — {result.Summary}");
        foreach (string line in result.Problems)
            _ctx.Report(MessageLevel.Warning, $"Validate library — {v.Name}: {line}");
        Refresh();
    }

    /// <summary>
    /// What a validation comes to: Success when nothing is wrong; Error when nothing works — the library could not be
    /// read, or it has problems and offers no part; Warning in between. <paramref name="parts"/> is negative when it
    /// could not be read. Files a library holds that cannot be read are NOT a warning on their own (owner, 2026-12-13):
    /// they are typically the encrypted edition for another simulator, shipped beside the plain-text one the parts come
    /// from, so the library works in full and the note under the result says what was skipped.
    /// </summary>
    internal static MessageLevel Verdict(bool clean, int parts)
        => parts < 0 || (!clean && parts == 0) ? MessageLevel.Error
         : !clean                              ? MessageLevel.Warning
         : MessageLevel.Success;

    /// <summary>
    /// Says an action is running, in the panel its result will land in. Reuses that panel rather than
    /// adding a second surface, so the row the user is already watching becomes the answer.
    /// </summary>
    private void ShowBusy(string headline)
    {
        _resultFor = SelectedStatus() is { } row ? (row.Name, row.IsVendor) : null;
        ResultHeadline.Text = headline;
        ResultHeadline.Classes.Set("problem", false);
        ResultLines.IsVisible = false;
        ResultLines.ItemsSource = null;
        ResultIcon.IsVisible = false;
        BusyBar.IsVisible = true;
        ResultPanel.IsVisible = true;
    }

    private void HideBusy() => BusyBar.IsVisible = false;

    /// <summary>
    /// Shows the outcome of an action in the dialog: a headline plus whatever detail it produced,
    /// tinted only as a SECOND cue behind the words — the state is always readable without colour.
    /// </summary>
    /// <param name="verdict">Validate's verdict, shown as the Messages panel's glyph for that level; null shows none.</param>
    private void ShowResult(string headline, IReadOnlyList<string> lines, bool clean = true, MessageLevel? verdict = null)
    {
        _resultFor = SelectedStatus() is { } row ? (row.Name, row.IsVendor) : null;
        BusyBar.IsVisible        = false;
        ResultHeadline.Text      = headline;
        ResultHeadline.Classes.Set("problem", !clean);

        ResultIcon.IsVisible = verdict is not null;
        if (verdict is { } level)
        {
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            ResultIcon.Kind       = (MaterialIconKind)Converters.MessageLevelToIconConverter.Instance.Convert(level, typeof(MaterialIconKind), null, culture);
            ResultIcon.Foreground = (Avalonia.Media.IBrush)Converters.MessageLevelToColorConverter.Instance.Convert(level, typeof(Avalonia.Media.IBrush), null, culture);
        }

        ResultLines.ItemsSource = lines.Count > 0 ? lines : null;
        ResultLines.IsVisible   = lines.Count > 0;
        ResultPanel.IsVisible   = true;
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
