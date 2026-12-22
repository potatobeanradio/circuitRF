using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using CircuitRF.Ui.Layout;
using CircuitRF.Ui.Schematic;

namespace CircuitRF.Ui.Views.Dialogs;

/// <summary>One combobox row in the New Workspace dialog's Technology picker — either a technology
/// this machine offers (<see cref="Id"/> = its <see cref="TechnologyCatalogEntry.Id"/>, shipped or
/// user-installed alike) or the synthetic "None" entry (<see cref="Id"/> = null, R-misc-12).
/// <see cref="ToString"/> is what the ComboBox displays — its own authored <c>.ctech</c> <c>Name</c>
/// for a real entry, "None" for the synthetic one.</summary>
public sealed record NewWorkspaceTechItem(string? Id, string DisplayName, string? KitDir = null, bool PicksKit = false)
{
    public override string ToString() => DisplayName;
}

/// <summary>
/// Result returned by NewWorkspaceDialog on OK.  ParentDir is the chosen parent folder;
/// Name is the validated workspace name.  The workspace folder = ParentDir/Name/ and must
/// not already exist — the dialog gates OK on this and the caller re-checks at create time.
/// TechnologyId is the chosen technology's <see cref="TechnologyCatalogEntry.Id"/>, or null for
/// "None" (docs/sonnet-briefs/brief-misc-termg-units-technologies.md §4, R-misc-11/12).
/// </summary>
public sealed record NewWorkspaceResult(string ParentDir, string Name, string? TechnologyId, string? ProcessKitDir = null);

/// <summary>
/// Custom "New Workspace" modal.  Returns NewWorkspaceResult via ShowDialog, or null on cancel.
/// Mirrors InputNameDialog's return-or-null ShowDialog contract.
/// The system folder picker is used only behind "Choose…" to pick the PARENT location;
/// the workspace folder itself is created by the caller (never by picking an existing folder).
/// </summary>
public partial class NewWorkspaceDialog : Window
{
    private string? _parentDir;
    private List<NewWorkspaceTechItem> _techItems = [];
    private NewWorkspaceTechItem? _lastTechItem;
    private string? _suggestedName;
    private bool _settingSuggested;
    private bool _userOverrodeName;

    public NewWorkspaceDialog() => InitializeComponent();

    /// <param name="technologyId">The technology to open on in place of the default: Settings ▸ Technology's
    /// Create New Workspace… on one row.</param>
    public NewWorkspaceDialog(string defaultParentDir, string? technologyId = null) : this()
    {
        _parentDir = defaultParentDir;
        UpdateSuggestedName();

        // R-misc-11: every technology this machine offers + "None", pre-selected on the default.
        // TechnologyCatalog is the SHIPPED ones plus whatever the user installed under Settings ▸
        // Technology, and DefaultId is their own choice of which — so this combo box is the one place
        // that whole feature is FOR, and `circuitrf new workspace` reads the same two through the same
        // type rather than a headless copy of them.
        var items = TechnologyCatalog.All
            .Select(e => e.IsProcessKit
                ? new NewWorkspaceTechItem(e.Id, $"Process kit: {e.Id}", e.KitDir)
                : new NewWorkspaceTechItem(e.Id, e.Name))
            .ToList();
        items.Add(new NewWorkspaceTechItem(null, "None"));
        // brief-pk-2 R-pk2-2: a process kit is referenced, not copied — the row opens a folder picker.
        items.Add(new NewWorkspaceTechItem(null, "Process kit…", PicksKit: true));
        _techItems = items;
        TechCombo.ItemsSource = items;

        string openOn = technologyId ?? TechnologyCatalog.DefaultId;
        TechCombo.SelectedItem = items.FirstOrDefault(i => string.Equals(i.Id, openOn, StringComparison.OrdinalIgnoreCase))
                              ?? items.FirstOrDefault(i => i.Id == TechnologyCatalog.DefaultId) ?? items[0];

        UpdateView();
        NameBox.Focus();
    }

    /// <summary>
    /// The dialog asking only for a name and a location — Save As Cell / View in New Workspace…, whose technology is the
    /// copied design's own. The name opens on <paramref name="suggestedName"/>, or the first free numbered form of it.
    /// The result's <see cref="NewWorkspaceResult.TechnologyId"/> is always null.
    /// </summary>
    public NewWorkspaceDialog(string? defaultParentDir, string title, string suggestedName) : this()
    {
        Title = title;
        _withoutTechnology = true;
        TechLabel.IsVisible = TechCombo.IsVisible = TechNoneHint.IsVisible = KitHint.IsVisible = false;
        _parentDir = defaultParentDir;
        _settingSuggested = true;
        try { NameBox.Text = _parentDir is null ? suggestedName : NextFreeName(_parentDir, suggestedName); }
        finally { _settingSuggested = false; }
        _userOverrodeName = true;   // a new location keeps the name rather than turning it into Untitled-Workspace-N
        UpdateView();
        NameBox.Focus();
    }

    private readonly bool _withoutTechnology;

    private static string NextFreeName(string parentDir, string name)
    {
        if (!Directory.Exists(Path.Combine(parentDir, name))) return name;
        for (int n = 2; n <= 9999; n++)
            if (!Directory.Exists(Path.Combine(parentDir, $"{name}-{n}"))) return $"{name}-{n}";
        return name;
    }

    private async void OnChooseClick(object? sender, RoutedEventArgs e)
    {
        IStorageFolder? startLocation = null;
        if (_parentDir is not null)
            startLocation = await StorageProvider.TryGetReachableFolderAsync(_parentDir);

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose where to create the workspace",
            AllowMultiple = false,
            SuggestedStartLocation = startLocation,
        });

        if (folders.Count == 0) return;
        _parentDir = folders[0].Path.LocalPath;
        if (!_userOverrodeName)
            UpdateSuggestedName();
        UpdateView();
    }

    private void OnNameChanged(object? sender, TextChangedEventArgs e)
    {
        if (!_settingSuggested)
            _userOverrodeName = true;
        UpdateView();
    }

    private async void OnTechSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var item = TechCombo.SelectedItem as NewWorkspaceTechItem;
        if (item is { PicksKit: true })
        {
            var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Choose a process kit folder",
                AllowMultiple = false,
            });
            string? kitDir = picked.Count == 0 ? null : picked[0].Path.LocalPath;
            if (kitDir is null || !UseKit(kitDir)) TechCombo.SelectedItem = _lastTechItem;
            return;
        }
        _lastTechItem = item;
        if (item?.KitDir is { } dir) ShowKitHint($"Referenced in place, never copied: {dir}");
        else ShowKitHint(null);
        TechNoneHint.IsVisible = item is { Id: null, KitDir: null };
    }

    /// <summary>
    /// Offers <paramref name="kitDir"/> as the workspace's technology — a row of its own, selected — or, when it is not a
    /// process kit, says why under the picker and returns false. What the Process kit… row does with the folder it picks.
    /// </summary>
    public bool UseKit(string kitDir)
    {
        if (CircuitRF.Design.ProcessKits.ProcessKits.Problem(kitDir) is { } problem)
        {
            ShowKitHint(problem);
            return false;
        }
        var kit = new NewWorkspaceTechItem(null, $"Process kit: {CircuitRF.Design.ProcessKits.ProcessKits.NameOf(kitDir)}", kitDir);
        // Only a kit picked by folder is replaced; the kits Settings ▸ Technology offers stay in the list.
        _techItems.RemoveAll(i => i.KitDir is not null && i.Id is null);
        _techItems.Insert(_techItems.Count - 1, kit);
        TechCombo.ItemsSource = null;
        TechCombo.ItemsSource = _techItems;
        TechCombo.SelectedItem = kit;
        return true;
    }

    private void ShowKitHint(string? text)
    {
        TechNoneHint.IsVisible = false;
        KitHint.Text = text ?? "";
        KitHint.IsVisible = text is not null;
    }

    private void OnOkClick(object? sender, RoutedEventArgs e) => TryCommit();

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Return or Key.Enter)
        {
            TryCommit();
            e.Handled = true;
        }
    }

    private void TryCommit()
    {
        var name = NameBox.Text?.Trim() ?? "";
        if (NameValidator.Validate(name) is not null) return;
        if (_parentDir is null) return;
        if (File.Exists(Path.Combine(_parentDir, ".cws"))) return;
        if (Directory.Exists(Path.Combine(_parentDir, name))) return;

        if (_withoutTechnology)
        {
            Close(new NewWorkspaceResult(_parentDir, name, null));
            return;
        }

        var item = TechCombo.SelectedItem as NewWorkspaceTechItem;
        if (item is { PicksKit: true }) return;

        Close(new NewWorkspaceResult(_parentDir, name, item?.KitDir is null ? item?.Id : null, item?.KitDir));
    }

    // Sets NameBox.Text to the next free Untitled-Workspace-N for _parentDir,
    // suppressing the OnNameChanged user-override flag during the programmatic change.
    private void UpdateSuggestedName()
    {
        if (_parentDir is null) return;
        _suggestedName = NextFreeUntitledWorkspaceName(_parentDir);
        _settingSuggested = true;
        try { NameBox.Text = _suggestedName; }
        finally { _settingSuggested = false; }
    }

    // Returns the lowest Untitled-Workspace-N (N ≥ 1) such that parentDir/name does not exist.
    private static string NextFreeUntitledWorkspaceName(string parentDir)
    {
        for (int n = 1; n <= 9999; n++)
        {
            var candidate = $"Untitled-Workspace-{n}";
            if (!Directory.Exists(Path.Combine(parentDir, candidate)))
                return candidate;
        }
        return "Untitled-Workspace";
    }

    // A name that collides with an existing folder renders "already exists" as a link that opens
    // that folder in the platform's file manager, so the user can see what is already there.
    private void ShowValidationMessage(string? message, string name, string? existingFolder)
    {
        ValidationMessage.Inlines?.Clear();
        ValidationMessage.Text      = null;
        ValidationMessage.IsVisible = message is not null;
        if (message is null) return;

        if (existingFolder is null)
        {
            ValidationMessage.Text = message;
            return;
        }

        var link = new TextBlock
        {
            Text            = "already exists",
            FontSize        = ValidationMessage.FontSize,
            TextDecorations = TextDecorations.Underline,
            Cursor          = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(link, FileReveal.Label);
        link.PointerReleased += (_, e) =>
        {
            FileReveal.Reveal(existingFolder);
            e.Handled = true;
        };

        ValidationMessage.Inlines ??= new InlineCollection();
        ValidationMessage.Inlines.Add(new Run($"A workspace folder named '{name}' "));
        ValidationMessage.Inlines.Add(new InlineUIContainer(link) { BaselineAlignment = BaselineAlignment.TextBottom });
        ValidationMessage.Inlines.Add(new Run(" here."));
    }

    private void UpdateView()
    {
        var name      = NameBox.Text?.Trim() ?? "";
        var nameError = NameValidator.Validate(name);
        var isNested  = _parentDir is not null && File.Exists(Path.Combine(_parentDir, ".cws"));

        LocationBox.Text = _parentDir ?? "";

        string? message = null;
        string? existingFolder = null;
        if (isNested)
        {
            message = "A workspace cannot be created within another workspace. Select new Location.";
        }
        else if (nameError is not null)
        {
            message = nameError;
        }
        else if (_parentDir is not null && name.Length > 0)
        {
            if (Directory.Exists(Path.Combine(_parentDir, name)))
            {
                message = $"A workspace folder named '{name}' already exists here.";
                existingFolder = Path.Combine(_parentDir, name);
            }
        }

        ShowValidationMessage(message, name, existingFolder);

        OkButton.IsEnabled = _parentDir is not null
                          && name.Length > 0
                          && message is null;

        if (_parentDir is not null && name.Length > 0 && nameError is null && !isNested)
        {
            PreviewLabel.Text      = $"Will create: {Path.Combine(_parentDir, name)}{Path.DirectorySeparatorChar}";
            PreviewLabel.IsVisible = true;
        }
        else
        {
            PreviewLabel.IsVisible = false;
        }
    }
}
