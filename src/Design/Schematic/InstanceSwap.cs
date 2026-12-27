using CircuitRF.Design.Cells;
using CircuitRF.Design.Symbol;
using CircuitRF.Design.Workspace;

namespace CircuitRF.Design.Schematic;

// `CircuitRF.Design.Symbol` is a namespace and a type; the alias goes inside the namespace declaration (src/Design/RESOLVED.md).
using Symbol = global::CircuitRF.Design.Symbol.Symbol;

/// <summary>
/// Putting a cell where a part was, and the part back where the cell was (brief S2L-2 R-s2l2-1, R-s2l2-5): one function the GUI and the
/// command line both call. A connection in a schematic is geometry, so a swap keeps every net by keeping every pin where it was: the cell's
/// symbol is <see cref="DeriveSymbol"/>ed from the part's own, the new instance takes the old one's position, rotation, mirror and name, and
/// pin k of one is pin k of the other. Nothing here takes a restore point; the caller does, once, around the whole change.
/// </summary>
public static class InstanceSwap
{
    /// <summary>The number of pins <paramref name="comp"/> has: what a cell replacing it must have ports for.</summary>
    public static int PinCount(EditableComponent comp)
        => comp.DrawnSymbol() is { } symbol ? symbol.Pins.Count : comp.EffectivePortCount;

    /// <summary>
    /// The symbol a cell takes when it replaces <paramref name="comp"/>: the same outline and the same pins at the same places in the same order,
    /// each pin named as the cell's port it is, <paramref name="portNames"/> in port order. Null when the instance has no symbol of its own to
    /// derive from; the caller has checked <paramref name="portNames"/> against <see cref="PinCount"/>.
    /// </summary>
    public static Symbol? DeriveSymbol(EditableComponent comp, IReadOnlyList<string> portNames)
    {
        if (comp.DrawnSymbol() is not { } drawn || drawn.Pins.Count != portNames.Count) return null;
        var pins = drawn.Pins.OrderBy(p => p.PortIndex)
            .Select(p => new SymbolPin(p.LocalX, p.LocalY, p.PortIndex, portNames[Math.Clamp(p.PortIndex, 0, portNames.Count - 1)]) { NameAlign = p.NameAlign, PinType = p.PinType })
            .ToList();
        return new Symbol(drawn.Primitives, pins, pins.Count);
    }

    /// <summary>
    /// In <paramref name="model"/>, the instance <paramref name="instanceName"/> becomes an instance of the cell at <paramref name="cellRef"/>
    /// (as a schematic stores one), at the same place, rotation and mirror, with the same name. Returns the refusal, or null.
    /// </summary>
    public static string? ReplaceWithCell(SchematicEditModel model, string instanceName, string cellRef)
    {
        int at = model.Components.FindIndex(c => c.InstanceName == instanceName);
        if (at < 0) return $"There is no instance named {instanceName}.";
        var old = model.Components[at];
        model.Components[at] = new EditableComponent
        {
            InstanceName = old.InstanceName, Symbol = SymbolKind.Generic, CellRef = cellRef,
            X = old.X, Y = old.Y, Rotation = old.Rotation, MirrorX = old.MirrorX, Disable = old.Disable,
            ShowTypeLabel = true, ShowInstanceName = old.ShowInstanceName,
        };
        return null;
    }

    /// <summary>The refusal of <see cref="ReplaceInFile"/> or null; the schematic at <paramref name="cschPath"/> is rewritten with the swap done.</summary>
    public static string? ReplaceInFile(string cschPath, string instanceName, string cellDir)
    {
        var (model, view, cellName) = SchematicPersistence.LoadFromFile(cschPath);
        string cellRef = ExternalCellRef.MakeCellRef(Path.GetDirectoryName(Path.GetFullPath(cschPath))!, Path.GetFullPath(cellDir));
        if (ReplaceWithCell(model, instanceName, cellRef) is { } why) return why;
        SchematicPersistence.SaveToFile(cschPath, model, cellName, view.PanX, view.PanY, view.Zoom);
        return null;
    }

    /// <summary>The component type a derived cell replaced, as <see cref="CcellDerivedFrom.ReplacedType"/> spells it, that Revert can put back.</summary>
    public static bool CanRevert(CcellDerivedFrom derived)
        => derived.ReplacedType is "SnP" && derived.ReplacedParameters is { Count: > 0 };

    /// <summary>
    /// The swap run the other way (R-s2l2-5): in <paramref name="model"/>, the cell instance <paramref name="instanceName"/> becomes the part the
    /// cell replaced, rebuilt from <paramref name="derived"/>'s recorded parameters, its file relative to <paramref name="referenceBase"/>, the folder a
    /// run of the schematic resolves a part's file from (<see cref="SchematicCircuit.ReferenceBaseOf"/>). Returns the refusal, or null.
    /// </summary>
    public static string? RevertToPart(SchematicEditModel model, string instanceName, CcellDerivedFrom derived, string workspaceDir, string referenceBase)
    {
        if (!CanRevert(derived)) return "The cell does not record the part it replaced, so there is nothing to put back.";
        int at = model.Components.FindIndex(c => c.InstanceName == instanceName && c.CellRef is not null);
        if (at < 0) return $"{instanceName} is not an instance of a cell.";
        var cell = model.Components[at];
        var part = new EditableComponent
        {
            InstanceName = cell.InstanceName, Symbol = SymbolKind.Snp,
            X = cell.X, Y = cell.Y, Rotation = cell.Rotation, MirrorX = cell.MirrorX, Disable = cell.Disable,
            ShowTypeLabel = true, ShowInstanceName = cell.ShowInstanceName,
        };
        string file = Path.IsPathRooted(derived.File) ? derived.File : Path.GetFullPath(Path.Combine(workspaceDir, derived.File));
        foreach (var p in derived.ReplacedParameters!)
        {
            string expression = p.Name == "File" ? CircuitRF.Core.RefPath.ToStored(Path.GetRelativePath(referenceBase, file)) : p.Expression;
            part.Parameters.Add(new EditableParameter { Name = p.Name, Expression = expression, Unit = p.Unit, ShowOnSchematic = p.Name == "File" });
        }
        model.Components[at] = part;
        return null;
    }

    /// <summary>The refusal or null; the schematic at <paramref name="cschPath"/> is rewritten with the part put back.</summary>
    public static string? RevertInFile(string cschPath, string instanceName, CcellDerivedFrom derived, string workspaceDir)
    {
        var (model, view, cellName) = SchematicPersistence.LoadFromFile(cschPath);
        if (RevertToPart(model, instanceName, derived, workspaceDir, SchematicCircuit.ReferenceBaseOf(cschPath, workspaceDir)!) is { } why) return why;
        SchematicPersistence.SaveToFile(cschPath, model, cellName, view.PanX, view.PanY, view.Zoom);
        return null;
    }
}
