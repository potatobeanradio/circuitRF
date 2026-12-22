using System.Globalization;
using CircuitRF.Core.Design;
using CircuitRF.Core.Netlist;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Schematic;

namespace CircuitRF.Design.Plugins;

/// <summary>A staged netlist drawn as the cell's schematic (DOH-12, <c>plugins.md</c> §6.3): what a plugin places when it
/// writes a <c>.cnl</c> and no <c>.csch</c>.</summary>
/// <param name="Schematic">The drawing, or null when it was refused.</param>
/// <param name="Symbol">A block's box symbol, one pin per port in the define's order; null for a circuit with no ports.</param>
/// <param name="Parameters">A block's declared parameters, for its <c>.ccell</c>.</param>
public sealed record PlacedNetlistDrawing(
    SchematicEditModel? Schematic,
    CircuitRF.Design.Symbol.Symbol? Symbol,
    IReadOnlyList<ParameterDeclaration> Parameters,
    IReadOnlyList<string> Refusals);

/// <summary>
/// Draws a staged <c>.cnl</c> with <see cref="NetlistSchematic.Build"/>, the function <c>netlist --to-schematic</c> and a
/// plugin's schematic view call. Two shapes:
/// <list type="bullet">
/// <item><b>A block</b>: nothing at the top level and one <c>define</c> named as the cell. Its body is drawn, a <c>Pin</c>
/// per port (labelled with the port's net, numbered in the define's order), a box symbol with as many pins, and its
/// <c>parameters</c> go into the cell's <c>.ccell</c>. Other definitions in the file are cells already in the workspace.</item>
/// <item><b>A circuit</b>: the top level drawn, each instance of a defined cell drawn as that workspace cell's instance.</item>
/// </list>
/// So a plugin places a hierarchy by placing its cells leaves first, each file stating the definitions it uses.
/// </summary>
public static class PlacedNetlist
{
    /// <param name="stagedName">The name the plugin gave the cell, which its <c>define</c> carries: the person may have placed it under
    /// another, and the block is still that cell's.</param>
    /// <param name="note">A line of text for the sheet, above the drawing, or null.</param>
    public static PlacedNetlistDrawing Draw(string cnlPath, string cellName, string workspaceDir, string schematicDir, string? stagedName = null, string? note = null)
    {
        var (lib, tb) = CnlReader.ReadFile(Path.GetFullPath(cnlPath));
        var own = lib.Cells.FirstOrDefault(c => c.Name.Equals(cellName, StringComparison.Ordinal))
                  ?? (stagedName is null ? null : lib.Cells.FirstOrDefault(c => c.Name.Equals(stagedName, StringComparison.Ordinal)));
        return Noted(Draw(lib, tb, own, cellName, workspaceDir, schematicDir), note);
    }

    /// <summary>The one block a <c>.cnl</c> holds, drawn as placing it would, or null when the file is a circuit or several blocks: a
    /// schematic view of a cell not placed yet.</summary>
    public static PlacedNetlistDrawing? DrawBlock(string cnlPath, string? note)
    {
        string full = Path.GetFullPath(cnlPath), dir = Path.GetDirectoryName(full)!;
        var (lib, tb) = CnlReader.ReadFile(full);
        return tb.Instances.Count == 0 && lib.Cells.Count == 1 ? Noted(Draw(lib, tb, lib.Cells[0], lib.Cells[0].Name, dir, dir), note) : null;
    }

    private static PlacedNetlistDrawing Noted(PlacedNetlistDrawing drawing, string? note)
    {
        if (note is not null && drawing.Schematic is { Components.Count: > 0 } sheet)
        {
            double left = sheet.Components.Min(c => c.X), top = sheet.Components.Min(c => c.Y);
            // readable with the whole sheet in view, whatever its size
            double height = Math.Max(EditableText.DefaultFontSize, (sheet.Components.Max(c => c.X) - left) / 60);
            sheet.CanvasObjects.Add(new EditableText { Text = note, X = left, Y = top - 600 - 1.5 * height, FontSize = height });
        }
        return drawing;
    }

    private static PlacedNetlistDrawing Draw(Library lib, TestBench tb, Cell? own, string cellName, string workspaceDir, string schematicDir)
    {
        bool block = tb.Instances.Count == 0 && own is not null;
        if (!block) return Drawn(lib, tb, workspaceDir, schematicDir, null, []);

        var body = new TestBench(cellName);
        body.Instances.AddRange(own!.Instances);
        body.GlobalVariables.AddRange(own.Variables);
        var others = new Library(lib.Name);
        others.Cells.AddRange(lib.Cells.Where(c => !ReferenceEquals(c, own)));
        return Drawn(others, body, workspaceDir, schematicDir, own, own.Ports);
    }

    private static PlacedNetlistDrawing Drawn(Library lib, TestBench tb, string workspaceDir, string schematicDir, Cell? own, IReadOnlyList<string> ports)
    {
        var drawn = NetlistSchematic.Build(lib, tb, schematicDir, existingCells: EmCoSimNetlist.ExistingCells(lib, workspaceDir, schematicDir));
        if (drawn.Schematic is not { } model) return new(null, null, [], drawn.Refusals);
        if (own is null) return new(model, null, [], []);

        double minX = model.Components.Count > 0 ? model.Components.Min(c => c.X) : 0;
        double minY = model.Components.Count > 0 ? model.Components.Min(c => c.Y) : 0;
        double x = Math.Floor((minX - 1500) / 200) * 200, y0 = Math.Floor(minY / 200) * 200;
        var (_, dx, dy) = SymbolPortDefs.For(SymbolKind.Pin)[0];
        for (int i = 0; i < ports.Count; i++)
        {
            double y = y0 + i * 400;
            // named as a Pin placed by hand is, so Update Layout gives each its layout pin and port label
            var pin = new EditableComponent { InstanceName = "PIN" + (i + 1).ToString(CultureInfo.InvariantCulture), Symbol = SymbolKind.Pin, X = x, Y = y, Rotation = SymbolRotation.R0 };
            pin.Parameters.Add(new EditableParameter { Name = "Num", Expression = (i + 1).ToString(CultureInfo.InvariantCulture) });
            pin.Parameters.Add(new EditableParameter { Name = "Name", Expression = ports[i], ShowOnSchematic = false });
            model.Components.Add(pin);
            model.NetLabels.Add(new EditableNetLabel { X = x + dx, Y = y + dy, Name = ports[i] });
        }
        return new(model, BoxSymbol(tb.Name, ports), own.Parameters, []);
    }

    /// <summary>A box symbol whose pins are named as the ports, so a layout pin named as the Pin matches its symbol pin by name.</summary>
    internal static CircuitRF.Design.Symbol.Symbol BoxSymbol(string name, IReadOnlyList<string> ports)
    {
        var symbol = AutoSymbolGenerator.Generate(name, ports.Count);
        foreach (var sp in symbol.Pins) if (sp.PortIndex >= 0 && sp.PortIndex < ports.Count) sp.Name = ports[sp.PortIndex];
        return symbol;
    }

    /// <summary>Writes a block's declared parameters into its cell's <c>.ccell</c>.</summary>
    public static void WriteParameters(string cellDir, IReadOnlyList<ParameterDeclaration> parameters)
    {
        if (parameters.Count == 0) return;
        string path = Path.Combine(cellDir, CellFolder.CcellFileName);
        var cell = CellPersistence.LoadFromFile(path);
        foreach (var p in parameters)
        {
            cell.Parameters.RemoveAll(q => q.Name.Equals(p.Name, StringComparison.Ordinal));
            cell.Parameters.Add(new CcellParameter { Name = p.Name, DefaultExpression = p.DefaultExpression ?? "", Unit = p.Unit ?? "" });
        }
        CellPersistence.SaveToFile(path, cell);
    }
}
