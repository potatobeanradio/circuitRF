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

/// <summary><c>placed.arrange</c> (<c>plugins.md</c> §6.3): how the cell's schematic is laid out. <see cref="Rows"/> are instance and
/// port names left to right, the first row on top; <see cref="Sides"/> are the ports on the box symbol's left, right, top and
/// bottom, or null for the default box.</summary>
public sealed record PlacedArrangement(IReadOnlyList<IReadOnlyList<string>> Rows, IReadOnlyList<IReadOnlyList<string>>? Sides)
{
    /// <summary>Nets joined by a net label on each pin rather than wired.</summary>
    public IReadOnlyList<string> Labels { get; init; } = [];

    /// <summary>Reads <c>{"rows": [["IN", "X1"], …], "pins": {"left": […], "right": […], "top": […], "bottom": […]}}</c>.</summary>
    public static PlacedArrangement? Parse(System.Text.Json.Nodes.JsonNode? node, out string? problem)
    {
        problem = null;
        if (node is null) return null;
        const string shape = "arrange is {\"rows\": [[names]], \"pins\": {\"left\": [ports], \"right\": …, \"top\": …, \"bottom\": …}, \"labels\": [nets]}.";
        List<string>? Names(System.Text.Json.Nodes.JsonNode? n)
            => n is not System.Text.Json.Nodes.JsonArray a || a.Any(e => e is not System.Text.Json.Nodes.JsonValue v || !v.TryGetValue<string>(out _)) ? null : [.. a.Select(e => e!.GetValue<string>())];
        if (node is not System.Text.Json.Nodes.JsonObject o) { problem = shape; return null; }
        var rows = new List<IReadOnlyList<string>>();
        if (o["rows"] is { } rn)
        {
            if (rn is not System.Text.Json.Nodes.JsonArray ra) { problem = shape; return null; }
            foreach (var r in ra) { if (Names(r) is not { } row) { problem = shape; return null; } rows.Add(row); }
        }
        List<IReadOnlyList<string>>? sides = null;
        if (o["pins"] is { } pn)
        {
            if (pn is not System.Text.Json.Nodes.JsonObject po) { problem = shape; return null; }
            sides = [];
            foreach (string side in new[] { "left", "right", "top", "bottom" })
            {
                if (po[side] is null) { sides.Add([]); continue; }
                if (Names(po[side]) is not { } named) { problem = shape; return null; }
                sides.Add(named);
            }
        }
        if (o["labels"] is not null && Names(o["labels"]) is null) { problem = shape; return null; }
        return new PlacedArrangement(rows, sides) { Labels = Names(o["labels"]) ?? [] };
    }
}

/// <summary>
/// Draws a staged <c>.cnl</c> with <see cref="NetlistSchematic.Build"/>, the function <c>netlist --to-schematic</c> and a
/// plugin's schematic view call. Two shapes:
/// <list type="bullet">
/// <item><b>A block</b>: nothing at the top level and one <c>define</c> named as the cell. Its body is drawn, a <c>Pin</c>
/// per port (wired to the port's net, numbered in the define's order), a box symbol with as many pins, and its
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
    public static PlacedNetlistDrawing Draw(string cnlPath, string cellName, string workspaceDir, string schematicDir, string? stagedName = null, string? note = null, PlacedArrangement? arrange = null)
    {
        string full = Path.GetFullPath(cnlPath), dir = Path.GetDirectoryName(full)!;
        var (lib, tb) = new CnlReader().Read(Located(File.ReadAllText(full), dir, workspaceDir), "tb", dir);
        var own = lib.Cells.FirstOrDefault(c => c.Name.Equals(cellName, StringComparison.Ordinal))
                  ?? (stagedName is null ? null : lib.Cells.FirstOrDefault(c => c.Name.Equals(stagedName, StringComparison.Ordinal)));
        return Noted(Draw(lib, tb, own, cellName, workspaceDir, schematicDir, arrange), note);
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

    private static PlacedNetlistDrawing Draw(Library lib, TestBench tb, Cell? own, string cellName, string workspaceDir, string schematicDir, PlacedArrangement? arrange = null)
    {
        bool block = tb.Instances.Count == 0 && own is not null;
        if (!block) return Drawn(lib, tb, workspaceDir, schematicDir, null, [], arrange);

        var body = new TestBench(cellName);
        body.Instances.AddRange(own!.Instances);
        body.GlobalVariables.AddRange(own.Variables);
        var others = new Library(lib.Name);
        others.Cells.AddRange(lib.Cells.Where(c => !ReferenceEquals(c, own)));
        return Drawn(others, body, workspaceDir, schematicDir, own, own.Ports, arrange);
    }

    private static PlacedNetlistDrawing Drawn(Library lib, TestBench tb, string workspaceDir, string schematicDir, Cell? own, IReadOnlyList<string> ports, PlacedArrangement? arrange)
    {
        // Each port is a Pin on the drawing, placed and wired with the parts.
        var made = new Dictionary<string, ExactPart>(StringComparer.Ordinal);
        var pins = NetlistSchematic.AddPorts(tb, made, ports);
        var pinOf = ports.Zip(pins).ToDictionary(p => p.First, p => p.Second, StringComparer.Ordinal);
        var taken = tb.Instances.Select(i => i.InstanceName).ToHashSet(StringComparer.Ordinal);
        var rows = arrange?.Rows.Select(r => (IReadOnlyList<string>)[.. r.Select(n => taken.Contains(n) ? n : pinOf.GetValueOrDefault(n, n))]).ToList();
        var exact = own is null && rows is null ? null
            : new ExactPlacement { AutoRoute = true, Parts = made, Rows = rows ?? [], PathEnds = [.. pins.Take(2)],
                // a port's Pin shows its name, which is its net's
                QuietNets = ports.ToHashSet(StringComparer.Ordinal), LabelNets = (arrange?.Labels ?? []).ToHashSet(StringComparer.Ordinal),
                TopNets = (arrange?.Sides?[2] ?? []).ToHashSet(StringComparer.Ordinal) };
        var drawn = NetlistSchematic.Build(lib, tb, schematicDir, exact: exact, existingCells: EmCoSimNetlist.ExistingCells(lib, workspaceDir, schematicDir));
        if (drawn.Schematic is not { } model) return new(null, null, [], drawn.Refusals);
        if (own is null) return new(model, null, [], []);

        return new(model, BoxSymbol(tb.Name, ports, arrange?.Sides), own.Parameters, []);
    }

    /// <summary>A staged netlist's text with each relative <c>File</c> the staging folder does not hold and the workspace does named whole: a
    /// relative path of a plugin's netlist is a file it staged, or else one of the workspace, as when it simulates one.</summary>
    internal static string Located(string text, string stagingDir, string workspaceDir)
        => System.Text.RegularExpressions.Regex.Replace(text, "\\bFile=\"([^\"\r\n]+)\"", m =>
        {
            string named = m.Groups[1].Value;
            return Path.IsPathRooted(named) || File.Exists(Path.Combine(stagingDir, named)) || Path.GetFullPath(Path.Combine(workspaceDir, named)) is var whole && !File.Exists(whole)
                ? m.Value : $"File=\"{whole.Replace('\\', '/')}\"";
        });

    /// <summary>A netlist's text with each quoted whole path of a file in the workspace named from <paramref name="cellDir"/> instead, so a
    /// workspace that is moved keeps its files.</summary>
    internal static string FromCell(string text, string workspaceDir, string cellDir)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceDir)).Replace('\\', '/');
        return System.Text.RegularExpressions.Regex.Replace(text, "\"(" + System.Text.RegularExpressions.Regex.Escape(root) + "/[^\"\r\n]+)\"",
            m => "\"" + Path.GetRelativePath(Path.GetFullPath(cellDir), m.Groups[1].Value).Replace('\\', '/') + "\"");
    }

    /// <summary>A box symbol whose pins are named as the ports, so a layout pin named as the Pin matches its symbol pin by name.</summary>
    /// <param name="sides">The ports on the left, right, top and bottom, or null for the default box. A port no side names goes left.</param>
    internal static CircuitRF.Design.Symbol.Symbol BoxSymbol(string name, IReadOnlyList<string> ports, IReadOnlyList<IReadOnlyList<string>>? sides = null)
    {
        List<List<int>>? at = null;
        if (sides is { Count: 4 })
        {
            at = [.. sides.Select(s => s.Select(n => Enumerable.Range(0, ports.Count).FirstOrDefault(i => ports[i] == n, -1) + 1).Where(i => i > 0).ToList())];
            at[0].AddRange(Enumerable.Range(1, ports.Count).Where(i => !at.Any(s => s.Contains(i))));
        }
        var symbol = AutoSymbolGenerator.Generate(name, ports.Count, at);
        foreach (var sp in symbol.Pins) if (sp.PortIndex >= 0 && sp.PortIndex < ports.Count) sp.Name = ports[sp.PortIndex];
        return symbol;
    }

    /// <summary>Writes a block's declared parameters into its cell's <c>.ccell</c>, and takes out those the netlist it was placed from before
    /// declared and this one does not. A parameter the designer added is in neither, and stays.</summary>
    /// <param name="before">The text of the netlist the cell was last placed from, or null for a first placement.</param>
    public static void WriteParameters(string cellDir, IReadOnlyList<ParameterDeclaration> parameters, string? before = null, string? block = null)
    {
        var gone = before is null || block is null ? [] : Declared(before, block).Except(parameters.Select(p => p.Name), StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        if (parameters.Count == 0 && gone.Count == 0) return;
        string path = Path.Combine(cellDir, CellFolder.CcellFileName);
        var cell = CellPersistence.LoadFromFile(path);
        cell.Parameters.RemoveAll(q => gone.Contains(q.Name));
        foreach (var p in parameters)
        {
            cell.Parameters.RemoveAll(q => q.Name.Equals(p.Name, StringComparison.Ordinal));
            cell.Parameters.Add(new CcellParameter { Name = p.Name, DefaultExpression = p.DefaultExpression ?? "", Unit = p.Unit ?? "" });
        }
        CellPersistence.SaveToFile(path, cell);
    }

    private static IEnumerable<string> Declared(string cnl, string block)
        => System.Text.RegularExpressions.Regex.Match(cnl, $@"(?ms)^define {System.Text.RegularExpressions.Regex.Escape(block)}\b.*?^end {System.Text.RegularExpressions.Regex.Escape(block)}\b")
            .Value.Split('\n').Where(l => l.TrimStart().StartsWith("parameters ", StringComparison.Ordinal))
            .SelectMany(l => System.Text.RegularExpressions.Regex.Matches(l, @"(?<=\s)(\w+)=").Select(m => m.Groups[1].Value));
}
