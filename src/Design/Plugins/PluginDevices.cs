using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;

namespace CircuitRF.Design.Plugins;

/// <summary>
/// X8 (DOH-6b), the <c>device</c> parameter kind (<c>plugins.md</c> §3.1): a transistor to design with, picked from what
/// the workspace can place — a composed model (<c>.cmodel</c>), a device cell (a cell whose schematic places one), or a
/// device of a process kit the workspace references. The plugin receives one shape whichever it was: the model file,
/// the pins, the names of the intrinsic nodes inside it, and the size parameters with their defaults and limits, so a
/// tool can scale and probe a device without reading a kit or a cell itself.
/// </summary>
public static class PluginDevices
{
    /// <summary>What separates a kit device's name from its kit's in the picker: "FET-A : ExampleGaAs", the device
    /// first because it is the part that differs between rows (as a substrate is "conductor : technology").</summary>
    public const string KitSeparator = " : ";

    /// <summary>The devices a picker offers: every <c>.cmodel</c> and device cell in the workspace, relative to it, then
    /// every device of each process kit it references.</summary>
    public static IReadOnlyList<string> Choices(string? workspaceDir)
    {
        if (workspaceDir is null) return [];
        workspaceDir = Path.GetFullPath(workspaceDir);
        string Rel(string p) => Path.GetRelativePath(workspaceDir, p).Replace('\\', '/');
        var kitDirs = ProcessKits.ProcessKits.ReferencedBy(workspaceDir);
        // A kit inside the workspace offers its devices once, as kit devices, not again as models and cells; a device
        // cell's own model is offered as the cell.
        bool InKit(string full) => kitDirs.Any(k => full.StartsWith(k.TrimEnd('/', '\\') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        var cellDirs = PluginParams.CellChoices(workspaceDir).Select(c => Path.GetFullPath(c, workspaceDir))
            .Where(c => !InKit(c) && DeviceCell(c) is not null).ToList();
        bool InCell(string full) => cellDirs.Any(c => full.StartsWith(c + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        var models = PluginParams.Enumerate(workspaceDir, "*.cmodel", 5).Select(Path.GetFullPath).Where(m => !InKit(m) && !InCell(m))
            .Select(Rel).OrderBy(p => p, StringComparer.OrdinalIgnoreCase);
        var cells = cellDirs.Select(Rel);
        var kits = new List<string>();
        foreach (string kit in kitDirs)
            foreach (var d in KitDevices(kit).Where(d => !IsOutlineOnly(kit, d))) kits.Add(d.Name + KitSeparator + ProcessKits.ProcessKits.NameOf(kit));
        return [.. models, .. cells, .. kits];
    }

    /// <summary>The value the plugin receives for <paramref name="t"/>: a kit device ("name : kit"), a device cell's
    /// folder or a <c>.cmodel</c>, relative to the workspace or absolute; empty is none, sent as null.</summary>
    public static (JsonNode? Node, string? Error) Resolve(string t, PluginParamContext ctx)
    {
        if (t.Length == 0) return (null, null);                         // none: the plugin receives null
        int sep = t.IndexOf(KitSeparator, StringComparison.Ordinal);
        if (sep > 0) return Kit(t[..sep].Trim(), t[(sep + KitSeparator.Length)..].Trim(), ctx);
        string full = Path.GetFullPath(t, ctx.WorkspaceDir ?? Directory.GetCurrentDirectory());
        if (Directory.Exists(full))
        {
            if (DeviceCell(full) is not { } cell) return (null, $"{t} is not a device cell: its schematic places no composed model.");
            return (Cell(full, cell, "cell"), null);
        }
        if (!File.Exists(full)) return (null, $"{t} does not exist.");
        if (!full.EndsWith(".cmodel", StringComparison.OrdinalIgnoreCase)) return (null, $"{Path.GetFileName(full)} is not a .cmodel, a device cell or a kit device.");
        var (o, error) = Model(full);
        if (o is null) return (null, error);
        o["source"] = "model";
        o["name"] = Path.GetFileNameWithoutExtension(full);
        o["path"] = full;
        return (o, null);
    }

    /// <summary>The model file's terminals, base size and intrinsic nodes, as a <c>ComposedFET</c> places it: N fingers
    /// of unit width W, the base periphery its defaults.</summary>
    private static (JsonObject? Node, string? Error) Model(string file)
    {
        ComposedModel m;
        try { m = CmodelFile.Read(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or CmodelFormatException)
        { return (null, $"{Path.GetFileName(file)} could not be read ({e.Message})."); }
        double w = CmodelFile.UnitWidthMetres(m.BasePeriphery.UnitWidth) ?? double.NaN;
        return (new JsonObject
        {
            ["model"] = file,
            ["token"] = "ComposedFET",
            ["terminals"] = Strings(m.Terminals),
            ["intrinsic"] = Strings(Intrinsic(m)),
            ["size"] = new JsonArray(
                Size("N", "N", "", m.BasePeriphery.Fingers, 1, null, 1, "Fingers"),
                Size("W", "W", "um", Math.Round(w * 1e6, 6), null, null, null, "Unit gate width")),
            ["base"] = new JsonObject { ["fingers"] = m.BasePeriphery.Fingers, ["unitWidth"] = w },
        }, null);
    }

    /// <summary>The nets inside a placed composed model at its current generator: gate, drain, source, and the thermal
    /// node of a self-heating one — <c>V(X1.gi)</c> probes the first (<see cref="ComposedNetworkTemplate.IntrinsicNets"/>).</summary>
    private static IEnumerable<string> Intrinsic(ComposedModel m)
        => m.Thermal is null ? ComposedNetworkTemplate.IntrinsicNets : [.. ComposedNetworkTemplate.IntrinsicNets, ComposedNetworkTemplate.ThermalNet];

    private static JsonObject Size(string name, string instance, string unit, double def, double? min, double? max, double? step, string? description)
    {
        var o = new JsonObject { ["name"] = name, ["instance"] = instance, ["unit"] = unit, ["default"] = def };
        if (min is { } a) o["min"] = a;
        if (max is { } b) o["max"] = b;
        if (step is { } s) o["step"] = s;
        if (description is { Length: > 0 }) o["description"] = description;
        return o;
    }

    private static JsonArray Strings(IEnumerable<string> s) => new([.. s.Select(x => (JsonNode)JsonValue.Create(x)!)]);

    /// <summary>A device cell's model and pins: the first <c>ComposedFET</c> its primary schematic places, its <c>File</c>
    /// relative to the cell, and its <c>Pin</c>s in number order. Null when the cell places none.</summary>
    private static (string Model, List<string> Pins, Dictionary<string, string> Bound)? DeviceCell(string cellDir)
    {
        if (!File.Exists(Path.Combine(cellDir, CellFolder.CcellFileName))) return null;
        var primary = CellFolder.ResolvePrimary(cellDir, ViewType.Schematic);
        if (primary.ResolvedName is not { } name) return null;
        JsonNode? doc;
        try { doc = JsonNode.Parse(File.ReadAllText(Path.Combine(CellFolder.SubFolderPath(cellDir, ViewType.Schematic), name))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
        if (doc?["Components"] is not JsonArray comps) return null;
        static Dictionary<string, string> Params(JsonNode c)
            => (c["Parameters"] as JsonArray ?? []).OfType<JsonObject>()
               .Where(p => p["Name"] is JsonValue && p["Expression"] is JsonValue)
               .GroupBy(p => (string)p["Name"]!).ToDictionary(g => g.Key, g => (string)g.First()["Expression"]!);
        var fet = comps.OfType<JsonObject>().FirstOrDefault(c => (string?)c["Symbol"] == "ComposedFET");
        if (fet is null) return null;
        var fp = Params(fet);
        if (!fp.TryGetValue("File", out string? file) || file.Trim().Trim('"').Length == 0) return null;
        var pins = comps.OfType<JsonObject>().Where(c => (string?)c["Symbol"] == "Pin").Select(Params)
            .OrderBy(p => p.TryGetValue("Num", out var n) && int.TryParse(n, NumberStyles.Integer, CultureInfo.InvariantCulture, out int k) ? k : int.MaxValue)
            .Select(p => p.TryGetValue("Name", out var n) ? n : "").ToList();
        fp.Remove("File");
        return (Path.GetFullPath(file.Trim().Trim('"'), cellDir), pins, fp);
    }

    /// <summary>A device cell as the plugin receives it: its model's shape, the cell's own pins and the cell's parameters
    /// as its size parameters, each naming the model parameter it is bound to when the schematic binds it by name.</summary>
    private static JsonObject Cell(string cellDir, (string Model, List<string> Pins, Dictionary<string, string> Bound) cell, string source)
    {
        var (o, _) = File.Exists(cell.Model) ? Model(cell.Model) : (null, null);
        o ??= new JsonObject { ["model"] = cell.Model, ["token"] = "ComposedFET", ["intrinsic"] = Strings(ComposedNetworkTemplate.IntrinsicNets) };
        o["source"] = source;
        o["name"] = Path.GetFileName(cellDir.TrimEnd('/', '\\'));
        o["path"] = cellDir;
        o["terminals"] = Strings(cell.Pins);
        var size = new JsonArray();
        CcellFile? ccell = null;
        try { ccell = CellPersistence.LoadFromFile(Path.Combine(cellDir, CellFolder.CcellFileName)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        foreach (var p in ccell?.Parameters ?? [])
        {
            // The cell's parameters that set the model's size: those the schematic passes to its N or W by name.
            string? binds = cell.Bound.FirstOrDefault(b => b.Key is "N" or "W" && b.Value.Trim() == p.Name).Key;
            if (binds is null) continue;
            var s = new JsonObject { ["name"] = p.Name, ["instance"] = binds, ["unit"] = p.Unit, ["default"] = p.DefaultExpression };
            if (double.TryParse(p.DefaultExpression, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) s["default"] = v;
            if (p.Description is { Length: > 0 } d) s["description"] = d;
            size.Add(s);
        }
        if (size.Count > 0) o["size"] = size;
        return o;
    }

    /// <summary>A transistor with artwork and neither a model nor a part of its own: what the technology draws any
    /// <c>.cmodel</c> with, not a device to design on.</summary>
    private static bool IsOutlineOnly(string kitDir, ProcessDevice d)
        => d is { Kind: "Fet", Layout.Length: > 0 } && string.IsNullOrEmpty(d.Model)
        && !Directory.Exists(Path.Combine(kitDir, ProcessKits.ProcessKits.DevicesCategory, d.Name));

    private static IReadOnlyList<ProcessDevice> KitDevices(string kitDir)
    {
        if (ProcessKits.ProcessKits.TechnologyPath(kitDir) is not { } tech) return [];
        try { return TechPersistence.LoadFromFile(tech).Devices ?? []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { return []; }
    }

    /// <summary>A kit device: what its technology states — kind, terminals, size parameters with their limits, the sizes
    /// validated, the model — and, where the kit carries its device cell, that cell's pins.</summary>
    private static (JsonNode?, string?) Kit(string device, string kit, PluginParamContext ctx)
    {
        if (ctx.WorkspaceDir is null) return (null, "there is no workspace to take a kit from.");
        var kits = ProcessKits.ProcessKits.ReferencedBy(ctx.WorkspaceDir);
        string? dir = kits.FirstOrDefault(k => string.Equals(ProcessKits.ProcessKits.NameOf(k), kit, StringComparison.OrdinalIgnoreCase));
        if (dir is null) return (null, kits.Count == 0 ? "the workspace references no process kit." : $"the workspace references no kit {kit}.");
        var d = KitDevices(dir).FirstOrDefault(x => string.Equals(x.Name, device, StringComparison.Ordinal));
        if (d is null) return (null, $"{kit} has no device {device}.");
        string? model = d.Model is { Length: > 0 } m ? Path.GetFullPath(m, dir) : null;
        var (o, _) = model is not null && File.Exists(model) ? Model(model) : (null, null);
        o ??= new JsonObject { ["model"] = model };
        string cellDir = Path.Combine(dir, ProcessKits.ProcessKits.DevicesCategory, d.Name);
        o["source"] = "kit";
        o["name"] = d.Name;
        o["kit"] = ProcessKits.ProcessKits.NameOf(dir);
        o["path"] = Directory.Exists(cellDir) ? cellDir : dir;
        o["kind"] = d.Kind;
        o["terminals"] = Strings(d.Terminals);
        if (d.Parameters is { Count: > 0 } ps)
            o["size"] = new JsonArray([.. ps.Select(p => (JsonNode)Size(p.Name, p.Instance ?? p.Name, p.Unit ?? "", p.Default, p.Min, p.Max, p.Step, p.Description))]);
        if (d.ValidatedSizes is { Count: > 0 } vs)
            o["validated"] = new JsonArray([.. vs.Select(v => (JsonNode)new JsonObject([.. v.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))]))]);
        return (o, null);
    }
}
