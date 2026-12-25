using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.Input;

namespace CircuitRF.Ui.Layout;

/// <summary>The Bumps tab: the technology's bump, pillar and ball types (docs/design/flip-chip.md §3), on the technology's undo.</summary>
public sealed partial class TechEditorViewModel
{
    public const int BumpsTabIndex = 5;

    public ObservableCollection<BumpRowViewModel> Bumps { get; } = [];
    public string BumpsTabHeader => TabHeader("Bumps", TechProblemArea.Bumps);

    /// <summary>The built-in types this technology does not have yet.</summary>
    public IReadOnlyList<string> BumpTypesToAdd => [.. BumpTypes.Offered(Working).Where(b => !Working.Bumps.Contains(b)).Select(b => b.Name)];

    private void RebuildBumps()
    {
        Bumps.Clear();
        foreach (var b in Working.Bumps) Bumps.Add(new BumpRowViewModel(b, this));
    }

    [RelayCommand]
    private void AddBumpType(string? name)
    {
        var before = SnapshotJson();
        if (name is not null && BumpTypes.Install(Working, name) is not null) CommitEdit(before, $"Add bump type {name}");
    }

    internal void RemoveBump(TechBump bump)
    {
        var before = SnapshotJson();
        Working.Bumps.Remove(bump);
        CommitEdit(before, $"Remove bump type {bump.Name}");
    }
}
