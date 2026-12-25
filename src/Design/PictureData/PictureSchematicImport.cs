// VPD-4 — a schematic picture's drawing as a schematic again. The block says what the page showed, so what it did not show (the
// analyses, the hidden parameters unless they were asked for) is not here to bring back, and the count of it is said.

using System.Globalization;
using CircuitRF.Core;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.Symbol;
using CircuitRF.Design.Workspace;

namespace CircuitRF.Design.PictureData;

public static class PictureSchematicImport
{
    /// <summary>Writes <paramref name="drawing"/> as the schematic of a new cell named <paramref name="name"/>, or name_2 … when that is taken.</summary>
    /// <param name="workspaceRoot">Where the cells it places are looked for.</param>
    public static PictureImportResult Import(PictureDrawing drawing, string parentDir, string name, string workspaceRoot)
    {
        string cellName = PictureLayoutImport.NewNames([name], parentDir)[0];
        string cellDir = CellFolder.CreateCellFolder(parentDir, cellName);
        var (model, made) = ToModel(drawing, CellFolder.SubFolderPath(cellDir, ViewType.Schematic), workspaceRoot, parentDir);
        string path = CellCreate.WriteSchematicView(cellDir, cellName, cellName, model);
        return made with { CellDir = cellDir, ViewPath = path, CreatedCellDirs = [cellDir, .. made.CreatedCellDirs] };
    }

    /// <summary>
    /// The schematic itself. A cell it places is the workspace's cell of that name; one the workspace does not have is made in
    /// <paramref name="cellsDir"/> with the symbol the picture shows and nothing in it, so the wiring to its pins is kept. With
    /// no <paramref name="cellsDir"/> none is made and the components stay unresolved.
    /// </summary>
    public static (SchematicEditModel Model, PictureImportResult Made) ToModel(PictureDrawing drawing, string? schematicDir, string? workspaceRoot, string? cellsDir)
    {
        var notes = new List<string>();
        var warnings = new List<string>();
        var created = new List<string>();
        var dirOf = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var cell in drawing.Cells)
        {
            if (workspaceRoot is not null && CellLookup.Find(workspaceRoot, cell.Name) is [var found, ..])
            {
                dirOf[cell.Name] = found;
                if (!SamePins(found, cell.Pins))
                    warnings.Add($"The pins of '{cell.Name}' in this workspace differ from the picture's: check its wiring.");
            }
            else if (cellsDir is not null)
            {
                string newName = PictureLayoutImport.NewNames([cell.Name], cellsDir)[0];
                string dir = CellFolder.CreateCellFolder(cellsDir, newName);
                CellCreate.WriteSymbolView(dir, newName, new CircuitRF.Design.Symbol.Symbol(cell.Symbol ?? [],
                    [.. cell.Pins.Select((p, i) => new SymbolPin { LocalX = p.X, LocalY = p.Y, PortIndex = i + 1, Name = p.Name })]));
                dirOf[cell.Name] = dir;
                created.Add(dir);
            }
        }
        if (created.Count > 0)
            warnings.Add($"Not in this workspace, so made with a symbol and no contents: {string.Join(", ", created.Select(Path.GetFileName))}.");
        else if (drawing.Cells.Where(c => !dirOf.ContainsKey(c.Name)).Select(c => c.Name).ToList() is { Count: > 0 } absent)
            warnings.Add($"Not in this workspace: {string.Join(", ", absent)}.");

        var model = new SchematicEditModel { GridSize = drawing.GridSize, SchematicDirectory = schematicDir };
        var unknown = new List<string>();
        foreach (var c in drawing.Components) model.Components.Add(ComponentOf(c, unknown));
        if (unknown.Count > 0) warnings.Add($"Not parts this circuitRF has: {string.Join(", ", unknown.Distinct())}.");

        foreach (var w in drawing.Wires)
        {
            var wire = new EditableWire();
            for (int i = 0; i < w.Xy.Length; i += 2) wire.Points.Add((w.Xy[i], w.Xy[i + 1]));
            model.Wires.Add(wire);
        }
        foreach (var l in drawing.NetLabels)
        {
            var label = new EditableNetLabel { Name = l.Name, X = l.X, Y = l.Y };
            if (l.Wire is { } at)
            {
                label.AnchorToWire(model.Wires[at], l.AtX ?? l.X, l.AtY ?? l.Y);
                (label.OffsetX, label.OffsetY) = (label.OffsetX + l.X - label.X, label.OffsetY + l.Y - label.Y);
                (label.X, label.Y) = (l.X, l.Y);
            }
            model.NetLabels.Add(label);
        }
        foreach (var g in drawing.Graphics)
            if (GraphicOf(g) is { } o) { o.ZOrder = model.CanvasObjects.Count; model.CanvasObjects.Add(o); }

        // Most junctions follow from the wires. The others are crossings somebody joined, which only the dot says.
        var (drawn, _) = model.BuildRenderModel();
        foreach (var j in drawing.Junctions)
            if (!drawn.ConnectionDots.Any(d => Math.Abs(d.X - j[0]) < 1e-6 && Math.Abs(d.Y - j[1]) < 1e-6))
                model.Dots.Add(new EditableDot { X = j[0], Y = j[1] });

        int hidden = drawing.Components.Sum(c => c.HiddenParameters ?? 0);
        if (hidden > 0) warnings.Add($"{hidden} parameter(s) the schematic did not show are not in the picture; those parts have the default value.");
        PictureLayoutImport.LeftOut(drawing, warnings, notes);
        return (model, new(null, null, created, [], notes, warnings));

        EditableComponent ComponentOf(PictureComponent c, List<string> unknownTypes)
        {
            var part = new EditableComponent
            {
                InstanceName = c.Name, X = c.X, Y = c.Y, MirrorX = c.MirrorX,
                Rotation = c.Rotation switch { 90 => SymbolRotation.R90, 180 => SymbolRotation.R180, 270 => SymbolRotation.R270, _ => SymbolRotation.R0 },
                Disable = PictureLayoutImport.Word<DisableState>(c.Disabled),
                ShowTypeLabel = c.ShowType ?? true, ShowInstanceName = c.ShowName ?? true,
            };
            var stated = c.Parameters.Select(p => new EditableParameter
                { Name = p.Name, Expression = p.Value, Unit = p.Unit ?? "", ShowOnSchematic = p.Shown ?? true }).ToList();
            if (c.Cell is { } cell)
            {
                part.Symbol = SymbolKind.Generic;
                // With nowhere to point, the name alone: a reference that does not resolve, not a path out of the file.
                part.CellRef = dirOf.TryGetValue(cell, out string? dir)
                    ? schematicDir is null ? dir : ExternalCellRef.MakeCellRef(schematicDir, dir)
                    : GdsiiName(cell);
                part.Parameters.AddRange(stated);
            }
            else
            {
                if (Enum.TryParse<SymbolKind>(c.Type, out var kind) && Enum.IsDefined(kind) && kind.ToString() == c.Type) part.Symbol = kind;
                else { part.Symbol = SymbolKind.Unknown; part.UnknownSymbolRawName = c.Type; unknownTypes.Add(c.Type); }

                // The picture's in its order, which is the order they are drawn in, then what else a new part has. Those are not
                // on the page, so they are not shown here.
                part.Parameters.AddRange(stated);
                foreach (var d in ComponentTypeRegistry.DefaultParameters(part.Symbol, c.Pins.Count))
                    if (stated.Find(p => p.Name == d.Name) is { } given) given.Dimension = d.Dimension;
                    else part.Parameters.Add(new EditableParameter { Name = d.Name, Expression = d.Expression, Unit = d.Unit, Dimension = d.Dimension,
                                                                     ShowOnSchematic = d.ShowOnSchematic && d.Expression.Length == 0 });
            }
            for (int i = 0; i < c.LabelOffsets?.Length; i += 2) part.LabelOffsets.Add((c.LabelOffsets[i], c.LabelOffsets[i + 1]));
            for (int i = 0; i < c.Pins.Count; i++) if (c.Pins[i].Detached == true) part.DetachedPorts.Add(i);
            return part;
        }
    }

    private static string GdsiiName(string cell) => Layout.Interchange.GdsiiStructureNaming.NameCellsForImport([cell])[cell];

    /// <summary>Whether the cell's own symbol has the picture's pins where the picture has them.</summary>
    private static bool SamePins(string cellDir, List<PicturePin> pins)
    {
        if (CellFolder.ResolvePrimary(cellDir, ViewType.Symbol).ResolvedName is not { } file) return true;   // a symbol drawn from its schematic
        try
        {
            var symbol = SymbolPersistence.LoadFromFile(Path.Combine(CellFolder.SubFolderPath(cellDir, ViewType.Symbol), file));
            return symbol.Pins.Count == pins.Count
                && pins.All(p => symbol.Pins.Any(q => Math.Abs(q.LocalX - p.X) < 1e-6 && Math.Abs(q.LocalY - p.Y) < 1e-6));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException) { return true; }
    }

    private static EditableCanvasObject? GraphicOf(PictureGraphic g)
    {
        static uint? Argb(string? c) => c is ['#', ..] && uint.TryParse(c.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint v) ? v : null;
        if (g.Shape is TextPrimitive text) return EditableText.FromPrimitive(text);
        var shape = g.Shape switch
        {
            RectPrimitive r   => new EditablePrimitive { Shape = PrimitiveShape.Rect, X = r.Cx, Y = r.Cy, Width = r.W, Height = r.H },
            CirclePrimitive c => new EditablePrimitive { Shape = PrimitiveShape.Circle, X = c.Cx, Y = c.Cy, Width = 2 * c.R, Height = 2 * c.R },
            LinePrimitive l   => new EditablePrimitive { Shape = PrimitiveShape.Line, P1X = l.X1, P1Y = l.Y1, P2X = l.X2, P2Y = l.Y2 },
            _                 => null,
        };
        if (shape is null) return null;
        (shape.ColorArgb, shape.FillArgb, shape.Dashed) = (Argb(g.Argb), Argb(g.FillArgb), g.Dashed ?? false);
        shape.LineWidth = g.LineWidth ?? shape.LineWidth;
        shape.Arrowheads = g.Arrowheads ?? ArrowheadStyle.None;
        return shape;
    }
}
