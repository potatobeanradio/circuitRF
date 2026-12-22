using CircuitRF.Design.Cells;
using CircuitRF.Design.Revision;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.Workspace;

namespace CircuitRF.Design.Plugins;

/// <summary>How Revert to S-Parameters ended.</summary>
/// <param name="Refusal">Why nothing was done, or null. The schematic is then as it was.</param>
/// <param name="Checkpoint">The restore point taken before the change, or null when the workspace keeps no history.</param>
public sealed record PluginRevertResult(string? Refusal, RestorePoint? Checkpoint)
{
    public bool Ok => Refusal is null;
}

/// <summary>
/// <b>Revert to S-Parameters</b> (brief S2L-2 R-s2l2-5): the instance of a plugin-derived cell goes back to the part the cell replaced, on the file the
/// cell was derived from — the same swap run the other way (<see cref="InstanceSwap.RevertInFile"/>), under its own restore point. The cell stays in the
/// workspace. The GUI and a command line both call this.
/// </summary>
public static class PluginRevert
{
    /// <summary>The cell folder the instance <paramref name="instanceName"/> of <paramref name="cschPath"/> is an instance of, or null.</summary>
    public static string? CellDirOf(string cschPath, string instanceName)
    {
        var comp = SchematicPersistence.LoadFromFile(cschPath).model.Components.FirstOrDefault(c => c.InstanceName == instanceName);
        if (comp?.CellRef is not { Length: > 0 } cellRef) return null;
        return ExternalCellRef.ResolveCellDir(cellRef, Path.GetDirectoryName(Path.GetFullPath(cschPath))!, out _, out bool exists) is { } dir && exists ? dir : null;
    }

    public static PluginRevertResult Revert(string workspaceDir, string cschPath, string instanceName)
    {
        string schematic = Path.GetFullPath(cschPath);
        if (!File.Exists(schematic)) return new($"{schematic} does not exist.", null);
        string? cellDir;
        try { cellDir = CellDirOf(schematic, instanceName); }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidDataException or UnauthorizedAccessException)
        { return new($"{Path.GetFileName(schematic)} could not be read: {e.Message}", null); }
        if (cellDir is null) return new($"{instanceName} is not an instance of a cell in {Path.GetFileName(schematic)}.", null);
        if (DerivedCheck.Recorded(cellDir) is not { } derived) return new($"{Path.GetFileName(cellDir)} was not derived from a file, so there is no part to put back.", null);
        if (!InstanceSwap.CanRevert(derived)) return new($"{Path.GetFileName(cellDir)} does not record the part it replaced, so there is nothing to put back.", null);

        var (point, pointRefusal) = PluginPlacement.TakeRestorePoint(workspaceDir, $"Revert {instanceName} to S-parameters");
        if (pointRefusal is not null) return new($"Nothing was changed: {pointRefusal}", null);
        try
        {
            if (InstanceSwap.RevertInFile(schematic, instanceName, derived, workspaceDir) is { } why) return new(why, point);
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidDataException or UnauthorizedAccessException)
        { return new($"Reverting {instanceName} stopped part way: {e.Message}" + (point is null ? "" : " Restore the point taken just before it to undo what was written."), point); }
        return new(null, point);
    }
}
