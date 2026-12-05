using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using CircuitRF.Design.ProcessKits;
using CircuitRF.Ui.Layout;

namespace CircuitRF.Ui.Views.Dialogs;

/// <summary>What New Process Kit was asked for: the kit folder (<c>ParentDir/Name</c>), its name, and the technology it
/// starts from — a catalog id, or <see cref="ProcessKits.StartFromNone"/>.</summary>
public sealed record NewProcessKitResult(string ParentDir, string Name, string StartFrom)
{
    public string KitDir => Path.Combine(ParentDir, Name);
}

/// <summary>
/// File ▸ New ▸ Process Kit (brief-pk-2 R-pk2-1): a name, a parent folder picked with the folder button, and the
/// technology to start from. The kit folder is <c>&lt;parent&gt;/&lt;name&gt;</c>; whether it may be created there is
/// <see cref="ProcessKits"/>' own rule, shown before OK rather than refused after it.
/// </summary>
public partial class NewProcessKitDialog : Window
{
    private string? _parentDir;

    public NewProcessKitDialog() => InitializeComponent();

    public NewProcessKitDialog(string? defaultParentDir) : this()
    {
        _parentDir = defaultParentDir;
        // Every technology this machine offers, then None; pre-selected on the shipped GaAs MMIC technology when it is
        // there — the nearest start for a compound-semiconductor process — else the catalog's default.
        var items = TechnologyCatalog.All.Select(e => new NewWorkspaceTechItem(e.Id, e.Name)).ToList();
        items.Add(new NewWorkspaceTechItem(ProcessKits.StartFromNone, "None (an empty technology)"));
        StartCombo.ItemsSource = items;
        StartCombo.SelectedItem = items.FirstOrDefault(i => i.Id == "mmic-GaAs_2LM_100um")
                               ?? items.FirstOrDefault(i => i.Id == TechnologyCatalog.DefaultId) ?? items[0];
        Update();
        NameBox.Focus();
    }

    private async void OnChooseClick(object? sender, RoutedEventArgs e)
    {
        IStorageFolder? start = _parentDir is null ? null : await StorageProvider.TryGetReachableFolderAsync(_parentDir);
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose where to create the process kit",
            AllowMultiple = false,
            SuggestedStartLocation = start,
        });
        if (picked.Count == 0) return;
        _parentDir = picked[0].Path.LocalPath;
        Update();
    }

    private void OnChanged(object? sender, TextChangedEventArgs e) => Update();

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);

    private void OnOkClick(object? sender, RoutedEventArgs e)
    {
        if (Problem() is not null || _parentDir is null) return;
        string start = (StartCombo.SelectedItem as NewWorkspaceTechItem)?.Id ?? ProcessKits.StartFromNone;
        Close(new NewProcessKitResult(_parentDir, NameBox.Text!.Trim(), start));
    }

    /// <summary>Why OK is unavailable, or null when the kit can be created.</summary>
    private string? Problem()
    {
        string name = NameBox.Text?.Trim() ?? "";
        if (name.Length == 0) return "Name the process.";
        if (CircuitRF.Design.Cells.NameValidator.Validate(name) is { } bad) return bad;
        if (_parentDir is null) return "Choose where to create it.";
        string kit = Path.Combine(_parentDir, name);
        if (Directory.Exists(kit) && Directory.EnumerateFileSystemEntries(kit).Any())
            return $"'{kit}' already exists and is not empty.";
        return null;
    }

    private void Update()
    {
        LocationBox.Text = _parentDir ?? "";
        string? problem = Problem();
        OkButton.IsEnabled = problem is null;
        StatusLabel.Text = problem ?? $"Will create {Path.Combine(_parentDir!, NameBox.Text!.Trim())}{Path.DirectorySeparatorChar} "
                                    + $"with {NameBox.Text!.Trim()}.ctech, models/ and fits/.";
    }
}
