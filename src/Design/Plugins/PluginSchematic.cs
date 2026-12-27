using System.Text.Json.Nodes;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Schematic;

namespace CircuitRF.Design.Plugins;

/// <summary>
/// One schematic's connections as the <c>schematic</c> host call gives them (<c>plugins.md</c> §7): the netlist a run of it reads,
/// and the net on every pin of its top level. A copy, so a plugin cannot change the drawing through it.
/// </summary>
/// <param name="Path">The schematic's file; null for one never saved.</param>
/// <param name="Base">The folder the netlist's relative file names are relative to.</param>
/// <param name="Pins">One entry a pin: <c>{instance, type, pin, net, pinType}</c>. <c>type</c> is a part's netlist name or a cell's name, null for a
/// drawing-only symbol; <c>pin</c> counts from 1; <c>pinType</c> is the symbol pin's own, null for none.</param>
/// <param name="Problems">What the extraction could not take as drawn.</param>
public sealed record PluginSchematic(string? Path, string? Base, string Cnl, JsonArray Pins, IReadOnlyList<string> Problems)
{
    /// <summary>The snapshot of an extraction already made: the window's, which holds the edits not yet saved.</summary>
    public static PluginSchematic Of(SchematicEditModel model, NetExtractor.ExtractionResult extracted, IReadOnlyList<string> problems, string? path, string name)
    {
        var types = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var c in model.Components)
            types[c.InstanceName] = c.CellRef is { } cell ? System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(cell.Replace('\\', '/')))
                                  : PluginInstanceTarget.TypeOf(model, c.InstanceName);
        return new PluginSchematic(path, SchematicCircuit.ReferenceBaseOfDirectory(model.SchematicDirectory, model.HostWorkspaceRoot),
            SchematicCircuit.CnlTextOf(extracted, name),
            new JsonArray([.. extracted.PinNets.Select(p => (JsonNode)new JsonObject
            {
                ["instance"] = p.Instance, ["type"] = types.GetValueOrDefault(p.Instance), ["pin"] = p.PortIndex + 1, ["net"] = p.Net, ["pinType"] = p.Type,
            })]),
            [.. problems, .. extracted.HostCellChoices.Where(c => c.IsWarning).Select(c => c.Text), .. extracted.PinTypeWarnings]);
    }

    /// <summary>The schematic as last saved, where no window is asked.</summary>
    public static PluginSchematic FromFile(string path, string? workspaceDir)
    {
        var (model, _, _) = SchematicPersistence.LoadFromFile(path);
        model.HostWorkspaceRoot = workspaceDir;
        string name = System.IO.Path.GetFileNameWithoutExtension(path);
        var extracted = SchematicCircuit.ExtractInWorkspace(model, name, DiskCellResolver.Instance, path);
        return Of(model, extracted, extracted.Conflicts, path, name);
    }

    /// <summary>The <c>.csch</c> a path names: itself, or a cell folder's primary schematic. Null for anything else.</summary>
    public static string? FileOf(string path)
    {
        if (!Directory.Exists(path)) return System.IO.Path.GetExtension(path).Equals(".csch", StringComparison.OrdinalIgnoreCase) ? path : null;
        return CellFolder.ResolvePrimary(path, ViewType.Schematic).ResolvedName is { } n
            ? System.IO.Path.Combine(CellFolder.SubFolderPath(path, ViewType.Schematic), n) : null;
    }
}
