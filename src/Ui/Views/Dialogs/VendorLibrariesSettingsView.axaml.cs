using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CircuitRF.Design.VendorLibraries;
using CircuitRF.Design.Workspace;
using CircuitRF.Ui.Messages;
using CircuitRF.Ui.Schematic;
using Material.Icons;
using Material.Icons.Avalonia;

namespace CircuitRF.Ui.Views.Dialogs;

/// <summary>One row of Settings ▸ Vendor Libraries: a library this user keeps.</summary>
public sealed class VendorLibraryRowModel
{
    public required string Name               { get; init; }
    public required string Path               { get; init; }
    public required bool   UseInNewWorkspaces { get; init; }

    public bool   Exists   => Directory.Exists(Path);
    public string Subtitle => Exists ? Path : "Not found · " + Path;

    public override string ToString() => Name;
}

/// <summary>
/// Settings ▸ Vendor Libraries (owner, 2026-12-13): the vendor part libraries this user keeps (<see cref="UserVendorLibraries"/>)
/// and which of them File ▸ New Workspace references. Per-user, as Technology is — nothing here is stored with a workspace,
/// and File ▸ Manage Libraries is one workspace's own list. Every change is written at once, as Technology's are.
/// </summary>
public partial class VendorLibrariesSettingsView : UserControl
{
    private bool _syncing;

    /// <summary>The library the result shown speaks for; it goes when another is selected.</summary>
    private string? _resultFor;

    public VendorLibrariesSettingsView()
    {
        InitializeComponent();
        RevealButton.Content = FileReveal.Label;
        Loaded += (_, _) => Load();

        // A library with no finished index gets one started; its part count is shown when it lands.
        VendorLibraryIndex.Built += OnIndexBuilt;
        DetachedFromVisualTree += (_, _) => VendorLibraryIndex.Built -= OnIndexBuilt;
    }

    private void OnIndexBuilt(string root) => Dispatcher.UIThread.Post(ShowDetail);

    public void Load()
    {
        string? keep = (LibList.SelectedItem as VendorLibraryRowModel)?.Name;
        var rows = UserVendorLibraries.Listed()
            .Select(l => new VendorLibraryRowModel { Name = l.Name, Path = l.Path, UseInNewWorkspaces = l.UseInNewWorkspaces })
            .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        LibList.ItemsSource = rows;
        EmptyText.IsVisible = rows.Count == 0;
        LibList.SelectedItem = rows.FirstOrDefault(r => string.Equals(r.Name, keep, StringComparison.OrdinalIgnoreCase))
                            ?? rows.FirstOrDefault();
        ShowDetail();
    }

    private VendorLibraryRowModel? Selected => LibList.SelectedItem as VendorLibraryRowModel;

    private void Select(string name)
        => LibList.SelectedItem = (LibList.ItemsSource as IEnumerable<VendorLibraryRowModel>)?
               .FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)) ?? LibList.SelectedItem;

    // ── The right-hand pane ──────────────────────────────────────────────────

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e) => ShowDetail();

    private void ShowDetail()
    {
        var row = Selected;
        RemoveButton.IsEnabled   = row is not null;
        ValidateButton.IsEnabled = row is { Exists: true };
        RevealButton.IsEnabled   = row is { Exists: true };
        UseCheck.IsEnabled       = row is not null;
        if (!string.Equals(_resultFor, row?.Name, StringComparison.OrdinalIgnoreCase)) ResultRow.IsVisible = false;

        _syncing = true;
        UseCheck.IsChecked = row?.UseInNewWorkspaces == true;
        _syncing = false;

        if (row is null)
        {
            DetailName.Text      = LibList.ItemCount == 0 ? "" : "No library selected.";
            DetailGrid.IsVisible = false;
            UseCheck.IsVisible   = false;
            return;
        }

        DetailGrid.IsVisible = UseCheck.IsVisible = true;
        DetailName.Text      = row.Name;
        DetailFolder.Text    = row.Path;

        if (!row.Exists) { DetailParts.Text = "—  the folder is not there."; return; }
        if (VendorLibraryIndex.Latest(row.Path) is { } build)
        {
            string parts = build.Entries.Count == 1 ? "1 part" : $"{build.Entries.Count:N0} parts";
            DetailParts.Text = build.EncryptedFiles > 0
                ? $"{parts}  ·  {build.EncryptedFiles:N0} files are encrypted for another simulator and are not read"
                : parts;
        }
        else
        {
            DetailParts.Text = "Indexing…";
            _ = VendorLibraryIndex.StartBuild(row.Path);
        }
    }

    private void Status(string? text)
    {
        StatusText.Text      = text ?? "";
        StatusText.IsVisible = text is { Length: > 0 };
    }

    // ── New workspaces ───────────────────────────────────────────────────────

    private void OnUseChanged(object? sender, RoutedEventArgs e)
    {
        if (_syncing || Selected is not { } row) return;
        SetUse(row, UseCheck.IsChecked == true);
    }

    private void SetUse(VendorLibraryRowModel row, bool use)
    {
        UserVendorLibraries.SetUseInNewWorkspaces(row.Name, use);
        Load();
        Status(use ? $"{row.Name} will be included as a reference in new workspaces."
                   : $"{row.Name} will not be included in new workspaces. Workspaces that already include it keep it.");
    }

    // ── The row menu ─────────────────────────────────────────────────────────

    /// <summary>
    /// A right-click on a library: Include as Reference in New Workspace, Reveal in Finder, Validate and Remove &lt;name&gt; — the
    /// page's own actions on that row, selected first. Built as Technology's and Manage Libraries' are: one menu, filled
    /// for the row and opened on the list.
    /// </summary>
    private void OnLibListContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if ((e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext
                is not VendorLibraryRowModel row) return;
        e.Handled = true;
        LibList.SelectedItem = row;

        // The on/off state is the glyph, as the Smith chart's Show Admittance Grid draws it: a menu's own check box
        // leaves the icon slot empty while unchecked.
        var use = Item("Include as Reference in New Workspace",
                       row.UseInNewWorkspaces ? MaterialIconKind.CheckboxOutline : MaterialIconKind.CheckboxBlankOutline,
                       true, () => SetUse(row, !row.UseInNewWorkspaces));

        RowMenu.ItemsSource = new Control[]
        {
            use,
            Item(FileReveal.Label, MaterialIconKind.FolderSearchOutline, row.Exists, () => OnRevealClick(null, new RoutedEventArgs())),
            Item("Validate", MaterialIconKind.CheckCircleOutline, row.Exists, () => OnValidateClick(null, new RoutedEventArgs())),
            new Separator(),
            // "_" marks a menu's access key and is swallowed; "__" is a literal one.
            Item($"Remove {row.Name.Replace("_", "__")}", MaterialIconKind.DeleteOutline, true, () => OnRemoveClick(null, new RoutedEventArgs())),
        };
        RowMenu.Open(LibList);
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

    // ── Add ──────────────────────────────────────────────────────────────────

    private async void OnAddClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        var picked = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Add a vendor library folder", AllowMultiple = false,
        });
        if (picked.Count == 0) return;
        await AddAsync(picked[0].Path.LocalPath);
    }

    /// <summary>Reads <paramref name="folder"/> and keeps it in the list, under its folder's name. A process kit is sent to
    /// Technology, which offers it with its technology; a folder already listed is selected, not added twice.</summary>
    internal async Task AddAsync(string folder)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (CircuitRF.Design.ProcessKits.ProcessKits.IsKit(full))
        {
            Status($"{Path.GetFileName(full)} is a process kit. Add it on the Technology page with Add Process Kit…, "
                 + "which offers its technology as well as its devices.");
            return;
        }
        if (UserVendorLibraries.All().FirstOrDefault(l => SameFolder(l.Path, full)) is { } known)
        {
            Load();
            Select(known.Name);
            Status($"{known.Name} is already listed.");
            return;
        }

        BusyBar.IsVisible = true;
        Status($"Reading {Path.GetFileName(full)}…");
        VendorLibraryBuild build;
        try     { build = await Task.Run(() => VendorLibraryIndex.Build(full)); }
        finally { BusyBar.IsVisible = false; }
        if (build.Refusal is { } refusal) { Status(refusal); return; }
        VendorLibraryIndex.Remember(build);

        var taken = UserVendorLibraries.All().Select(l => l.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string name = VendorLibraryRefs.DefaultName(full);
        for (int n = 2; taken.Contains(name); n++) name = $"{VendorLibraryRefs.DefaultName(full)} {n}";

        UserVendorLibraries.Remember(name, build.Root);
        Load();
        Select(name);
        Status($"Added {name}: {(build.Entries.Count == 1 ? "1 part" : $"{build.Entries.Count:N0} parts")}. "
             + "Tick Include as reference in new workspace to include it in every workspace you create, or add it to one "
             + "in File ▸ Manage Libraries.");
    }

    private static bool SameFolder(string a, string b)
    {
        try
        {
            return string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
                                 Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    // ── Remove, Reveal ───────────────────────────────────────────────────────

    /// <summary>Asks first, as Technology's and Manage Libraries' Remove do (owner, 2026-12-13): it changes no workspace and
    /// deletes nothing, but a library that was included in new workspaces stops being, and finding the folder again to
    /// add it back is the user's job.</summary>
    private async void OnRemoveClick(object? sender, RoutedEventArgs e)
    {
        if (Selected is not { } row || TopLevel.GetTopLevel(this) is not Window owner) return;
        string message = $"Remove '{row.Name}' from your vendor libraries?\n\n"
                       + (row.UseInNewWorkspaces ? "New workspaces will no longer include it. " : "")
                       + "Workspaces that already include it keep it, and its folder is not touched.";
        if (await new SaveChangesDialog(message, saveLabel: "Remove", dontSaveLabel: null, title: "Remove Vendor Library")
                .ShowDialog<SaveChangesResult>(owner) != SaveChangesResult.Save)
            return;
        UserVendorLibraries.Forget(row.Name);
        Load();
        Status($"{row.Name} is no longer listed, so no new workspace includes it. Workspaces that already include it "
             + "keep it, and its folder is unchanged.");
    }

    private void OnRevealClick(object? sender, RoutedEventArgs e)
    {
        if (Selected is { Exists: true } row) FileReveal.Reveal(row.Path, ex => Status(ex.Message));
    }

    // ── Validate ─────────────────────────────────────────────────────────────

    private async void OnValidateClick(object? sender, RoutedEventArgs e)
    {
        if (Selected is not { Exists: true } row) return;
        _resultFor = row.Name;
        ResultRow.IsVisible = false;
        BusyBar.IsVisible   = true;

        // No workspace is open here, so no placed part is checked: what is asked is whether the library reads.
        var reference = new CwsVendorLibraryRef { Name = row.Name, Path = row.Path };
        string root   = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(row.Path)) ?? row.Path;
        VendorLibraryRefs.ValidationResult result;
        try     { result = await Task.Run(() => VendorLibraryRefs.Validate(root, reference, [])); }
        finally { BusyBar.IsVisible = false; }

        if (!string.Equals(Selected?.Name, row.Name, StringComparison.OrdinalIgnoreCase)) return;   // moved on meanwhile

        var verdict = ManagePdksDialog.Verdict(result.IsClean, result.PartsIndexed);
        var culture = CultureInfo.InvariantCulture;
        ResultIcon.Kind       = (MaterialIconKind)Converters.MessageLevelToIconConverter.Instance.Convert(verdict, typeof(MaterialIconKind), null, culture);
        ResultIcon.Foreground = (Avalonia.Media.IBrush)Converters.MessageLevelToColorConverter.Instance.Convert(verdict, typeof(Avalonia.Media.IBrush), null, culture);
        // The summary's placed-part count is about a workspace, and there is none here.
        ResultHeadline.Text   = result.PartsIndexed < 0
            ? result.Summary
            : $"{row.Name}: {(result.PartsIndexed == 1 ? "1 part" : $"{result.PartsIndexed:N0} parts")} indexed"
            + (result.FilesUnreadable > 0 ? $", {result.FilesUnreadable:N0} files not read" : "")
            + (result.IsClean ? " — no problems found." : $" — {(result.Problems.Count == 1 ? "1 problem" : $"{result.Problems.Count} problems")}.");
        var lines = result.Notes.Concat(result.Problems).ToList();
        ResultLines.ItemsSource = lines;
        ResultLines.IsVisible   = lines.Count > 0;
        ResultRow.IsVisible     = true;
        ShowDetail();
    }
}
