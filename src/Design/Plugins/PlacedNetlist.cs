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
    public static PlacedNetlistDrawing Draw(string cnlPath, string cellName, string workspaceDir, string schematicDir)
    {
        var (lib, tb) = CnlReader.ReadFile(Path.GetFullPath(cnlPath));
        var own = lib.Cells.FirstOrDefault(c => c.Name.Equals(cellName, StringComparison.Ordinal));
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
        // the box's pins are named as the ports, so a layout pin named as the Pin matches its symbol pin by name
        var symbol = AutoSymbolGenerator.Generate(own.Name, ports.Count);
        foreach (var sp in symbol.Pins) if (sp.PortIndex >= 0 && sp.PortIndex < ports.Count) sp.Name = ports[sp.PortIndex];
        return new(model, symbol, own.Parameters, []);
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
