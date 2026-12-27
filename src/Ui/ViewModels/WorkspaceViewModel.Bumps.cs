using System.IO;
using System.Linq;
using CircuitRF.Design.Layout.Footprints;
using CircuitRF.Ui.Commands.Layout;
using CircuitRF.Ui.Layout;
using CircuitRF.Ui.Views.Dialogs;
using CommunityToolkit.Mvvm.Input;

namespace CircuitRF.Ui.ViewModels;

/// <summary>Add Bumps…: which cell and which type is asked, the bumps are one undo step in that cell, and a type its technology lacks is added
/// to the technology (docs/design/flip-chip.md §4.1).</summary>
public partial class WorkspaceViewModel
{
    /// <summary>Design ▸ Add Bumps…, on the selected die, else on the active layout.</summary>
    [RelayCommand(CanExecute = nameof(IsLayoutDocumentActive))]
    private async Task AddBumps()
    {
        if (ResolveActiveDocumentForCommands() is not LayoutDocument { ActiveViewModel: { } vm }) return;
        var selected = vm.SingleSelectedInstance;
        if (selected is not null && !vm.CanAddBumps(vm.Model.Instances.IndexOf(selected)))
        {
            Messages.Warning("The selected part is not a die or a package.");
            return;
        }
        await AddBumpsAsync(vm, selected);
    }

    private async Task AddBumpsAsync(LayoutEditorViewModel vm, LayoutInstance? die)
    {
        if (ResolveOwner(null) is not { } owner || PlanBumps(vm, die) is not { } plan) return;
        if (await AddBumpsDialog.AskAsync(owner, plan) is { } choice) DrawBumps(vm, die, plan, choice);
    }

    /// <summary>What can be drawn and where, or null, with the reason posted, when there is nothing to ask.</summary>
    internal AddBumpsPlan? PlanBumps(LayoutEditorViewModel vm, LayoutInstance? die)
    {
        if (vm.CurrentLayoutPath is not { Length: > 0 } hostPath || vm.Technology is not { } host)
        {
            Messages.Error(vm.Technology is null ? "Add Bumps: this layout has no technology." : "Add Bumps: save the layout first.");
            return null;
        }
        string? Refusal(string clay, string? tech) => ReadOnlyPathReason(clay) ?? (tech is null ? "It has no technology file." : ReadOnlyPathReason(tech));
        var here = new BumpHome(die is null ? Path.GetFileNameWithoutExtension(hostPath) : "This layout, under the part", host, Refusal(hostPath, vm.ResolvedTechPath),
                                die is null ? null : ChipCells.ConductorUnder(host, die)?.Name);
        if (die is null) return new AddBumpsPlan(vm.Model, hostPath, [here]);

        if (LayoutHierarchyResolver.ResolvePrimaryPath(die.CellRef, vm.InstanceBaseDir) is not { } clay
            || CellLayoutResolver.Resolve(die, vm.InstanceBaseDir, host) is not { SourceView: { } cell, ResolvedCellDir: { } dir }
            || ChipCells.OwnTechnologyOfChip(die, cell, dir, host) is not { } own) return null;
        var inDie = new BumpHome(Path.GetFileName(dir), own, Refusal(clay, ResolveTechFor(cell.TechRef, clay).ResolvedPath));
        return new AddBumpsPlan(cell, clay, [inDie, here], die.FaceDown ? PlacementSide.Top : PlacementSide.Bottom,
                                pad => BumpPlacer.IsBumpedUnder(pad, die, vm.Model, host));
    }

    internal void DrawBumps(LayoutEditorViewModel vm, LayoutInstance? die, AddBumpsPlan plan, AddBumpsDialog.Choice choice)
    {
        bool inDie = die is not null && ReferenceEquals(choice.Home, plan.Homes[0]);
        string? clay = inDie ? LayoutHierarchyResolver.ResolvePrimaryPath(die!.CellRef, vm.InstanceBaseDir) : vm.CurrentLayoutPath;
        if (clay is null) return;
        var target = inDie ? GetOrCreateLayoutSession(clay) : vm;
        if (target.ResolvedTechPath is not { } techPath) return;
        // A type lies on the pads' metal in a die, and on the copper that faces the die in the layout under it.
        var metal = die is null || inDie ? plan.MetalFor(choice.Home, choice.Type, choice.On)?.Name : choice.Home.Surface;
        if (BumpTypeIn(techPath, choice.Type.Name, die is null || inDie ? PlacementSide.Top : die.Side, metal) is not { } added) return;
        var (tech, type) = added;

        var shapes = die is null || inDie ? BumpPlacer.Shapes(choice.Pads, type, target.Model.DbuPerMicron)
                                          : BumpPlacer.ShapesUnder(choice.Pads, type, die, tech, target.Model.DbuPerMicron);
        // Undone from either layout, and shown by this one before the die is saved. A layout that cannot be edited keeps no entry of it.
        if (inDie && plan.Homes[^1].Refusal is not null)
        {
            target.AddShapes(shapes, "Add Bumps");
            CellLayoutResolver.SetLive(clay, target.Model);
        }
        else if (inDie)
            vm.Execute(new ShapesInCellCommand(() => GetOrCreateLayoutSession(clay), shapes, "Add Bumps",
                                               () => CellLayoutResolver.SetLive(clay, GetOrCreateLayoutSession(clay).Model),
                                               () => Messages.Info($"The bumps are not in {Path.GetFileNameWithoutExtension(clay)} any more.", clay)));
        else target.AddShapes(shapes, "Add Bumps");
        string done = $"{AddBumpsPlan.Summary(choice.Pads)} {type.Name}, in {Path.GetFileNameWithoutExtension(clay)}";
        if (choice.Pads.Any(p => p is { Fits: true, Coat: not null })) Messages.Warning(done, clay); else Messages.Success(done, clay);
    }

    /// <summary>A bump type of a technology file, added to it when it lacks it: in its editor when that is open, else in the file, which is
    /// where a layout that places the die reads it.</summary>
    private (Technology Tech, TechBump Type)? BumpTypeIn(string techPath, string name, PlacementSide side, string? metal)
    {
        try
        {
            var open = OpenDocumentAnywhere(techPath) as TechDocument;
            if (_techCache.Get(techPath) is { } now && BumpTypes.Find(now, name) is { } have) return (now, have);
            var tech = open is not null ? TechPersistence.Deserialize(TechPersistence.Serialize(open.ViewModel.Working)) : TechPersistence.LoadFromFile(techPath);
            if (BumpTypes.Install(tech, name, side, tech.Stackup.Layers.FirstOrDefault(l => l.Name == metal)) is not { } type)
            {
                Messages.Error($"Add Bumps: {Path.GetFileName(techPath)} has no metal to build on.");
                return null;
            }
            if (open is not null)
            {
                bool clean = !open.ViewModel.IsDirty;
                open.ViewModel.ReplaceWorkingAsEdit(tech, $"Add bump type {name}");
                FlushPendingTechLive();
                if (clean) open.ViewModel.SaveCommand.Execute(null);
                else Messages.Warning($"Save {Path.GetFileName(techPath)}: it now holds the bump type {name}.", techPath);
            }
            else
            {
                TechPersistence.SaveToFile(techPath, tech);
                _techCache.Invalidate(techPath);
                Messages.Info($"Added bump type {name} to the technology", techPath);
            }
            return (tech, type);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Messages.Error($"Add Bumps: {Path.GetFileName(techPath)} could not be changed ({ex.Message}).");
            return null;
        }
    }
}
