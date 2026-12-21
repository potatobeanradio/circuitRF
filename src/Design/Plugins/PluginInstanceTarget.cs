using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using CircuitRF.Core;
using CircuitRF.Core.Design;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Expressions;
using CircuitRF.Design.Schematic;
using RfCore;

namespace CircuitRF.Design.Plugins;

/// <summary>
/// What a plugin offered from a schematic instance is told, and whether circuitRF lets it start (brief S2L-1 R-s2l1-2, R-s2l1-5,
/// <c>plugins.md</c> §6.2). One function builds both — <c>hello.context</c> for a window's right-click and for
/// <c>circuitRF plugin run --instance</c> — so the plugin is handed the same facts from either, and the refusals are circuitRF's
/// own: they hold for every plugin that claims the instance's type, whatever the plugin would have done.
/// </summary>
public static class PluginInstanceTarget
{
    /// <summary>The answer: the <c>context</c> to send, or the reason the instance is refused (the menu item's tooltip, and the headless
    /// run's refusal). Exactly one is set.</summary>
    public sealed record Result(JsonObject? Context, string? Refusal, string? ComponentType)
    {
        public bool Ok => Context is not null;
    }

    /// <summary>Splits <c>&lt;schematic&gt;#&lt;instance&gt;</c> at its last <c>#</c>; false when either half is empty.</summary>
    public static bool TrySplit(string spec, out string schematic, out string instance)
    {
        schematic = instance = "";
        int hash = spec.LastIndexOf('#');
        if (hash <= 0 || hash == spec.Length - 1) return false;
        schematic = spec[..hash];
        instance = spec[(hash + 1)..];
        return true;
    }

    /// <summary>The instance <paramref name="instanceName"/> of the schematic file <paramref name="cschPath"/>.</summary>
    public static Result FromFile(string cschPath, string instanceName, string? workspaceDir)
    {
        string full = Path.GetFullPath(cschPath);
        if (!File.Exists(full)) return new Result(null, $"{full} does not exist.", null);
        SchematicEditModel model;
        try { model = SchematicPersistence.LoadFromFile(full).model; model.HostWorkspaceRoot = workspaceDir; }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidDataException or UnauthorizedAccessException)
        { return new Result(null, $"{Path.GetFileName(full)} could not be read: {ex.Message}", null); }
        return From(model, full, instanceName, workspaceDir);
    }

    /// <summary>The component type an instance of the open schematic is, by its name, or null when there is none — what the menu asks first,
    /// because it costs nothing and decides whether the rest is worth doing.</summary>
    public static string? TypeOf(SchematicEditModel model, string instanceName)
        => model.Components.FirstOrDefault(c => c.InstanceName == instanceName) is { } c && c.CellRef is null && c.Symbol != SymbolKind.Unknown
            ? ComponentTypeRegistry.EngineReference(c.Symbol) : null;

    /// <summary>The instance in an already-loaded schematic: the same checks and the same context as <see cref="FromFile"/>.</summary>
    /// <param name="schematicPath">Where the schematic is, absolute — what a relative file reference resolves against.</param>
    public static Result From(SchematicEditModel model, string schematicPath, string instanceName, string? workspaceDir)
    {
        string file = Path.GetFileName(schematicPath);
        var comp = model.Components.FirstOrDefault(c => c.InstanceName == instanceName);
        if (comp is null) return new Result(null, $"{file} has no instance named {instanceName}.", null);
        string? type = TypeOf(model, instanceName);
        if (type is null) return new Result(null, $"{instanceName} is not a built-in part; a plugin is offered built-in instances.", null);

        // Checks that need nothing but what is drawn
        if (type == ComponentModelFactory.DeembedTypeName)
            return new Result(null, $"{instanceName} is a de-embedding block: it undoes the network in its file and has none of its own to convert.", type);
        if (type == "SnP" && comp.Parameters.Any(p => SnpPerturbation.TryParseName(p.Name, out _, out _, out _)))
            return new Result(null, $"{instanceName} states S-parameter entry offsets (SdB_i_j, Sdeg_i_j), so its network is not the one in its file; remove them to convert the file.", type);

        var written = new JsonObject();
        foreach (var p in comp.Parameters)
            written[p.Name] = p.Unit.Length == 0 ? p.Expression : $"{p.Expression} {p.Unit}";

        // Then what the elaborator makes of it, which is what resolves the file and the pin the plugin is told about
        ElaboratedNetlist nl;
        try
        {
            var (lib, tb) = SchematicCircuit.FromSchematic(model, Path.GetFileNameWithoutExtension(schematicPath), Path.GetDirectoryName(schematicPath));
            nl = new Elaborator(lib).Elaborate(tb);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { return new Result(null, $"{file} could not be elaborated, so {instanceName} cannot be resolved: {ex.Message}", type); }
        var ec = nl.Components.FirstOrDefault(c => c.InstancePath == instanceName);
        if (ec is null) return new Result(null, $"{instanceName} is not in the circuit {file} elaborates to (it may be disabled).", type);

        var resolved = new JsonObject();
        foreach (var (name, v) in ec.Parameters.OrderBy(kv => kv.Key, StringComparer.Ordinal)) resolved[name] = Json(v);

        var instance = new JsonObject
        {
            ["schematic"] = schematicPath, ["path"] = ec.InstancePath, ["name"] = instanceName, ["type"] = type,
            ["parameters"] = written, ["resolved"] = resolved,
        };

        if (ec.Model is SnpModel snp)
        {
            SNP data;
            try { data = TouchstoneCache.Get(snp.FilePath); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or UnauthorizedAccessException or ArgumentException)
            { return new Result(null, $"{instanceName}'s file {FileLabel(snp.FilePath)} cannot be read: {ex.Message}", type); }

            // An S-parameter file with gain is not a network a lumped element can stand for. The test is the block's own passivity
            // contract; the number in the sentence is the measured one.
            if (snp.ActivityFor(ec, []) != Activity.Passive)
            {
                double[] sig = RFNetwork.Passivity(data);
                int at = Array.IndexOf(sig, sig.Max());
                return new Result(null, string.Create(CultureInfo.InvariantCulture,
                    $"{FileLabel(snp.FilePath)} is active: σ_max = {sig[at]:G4} at {data.Frequencies[at] / 1e9:G6} GHz, and a lumped network of passive elements cannot stand for gain."), type);
            }

            var z0 = data.Z0PerPort is { Length: > 0 } per ? per : Enumerable.Repeat(data.Z0, data.Ports).ToArray();
            instance["snp"] = new JsonObject
            {
                ["file"] = snp.FilePath,
                ["ports"] = snp.PortCount,
                ["z0"] = new JsonArray([.. z0.Select(z => (JsonNode)new JsonObject { ["re"] = z.Real, ["im"] = z.Imaginary })]),
                // the net the reference pin is on; null is global ground
                ["referenceNet"] = ec.ReferenceNode > 0 ? nl.Nodes.NameOf(ec.ReferenceNode) : null,
            };
        }

        var context = new JsonObject();
        if (workspaceDir is not null) context["workspace"] = workspaceDir;
        context["path"] = schematicPath;
        context["instance"] = instance;
        return new Result(context, null, type);
    }

    private static string FileLabel(string path) => string.IsNullOrWhiteSpace(path) ? "(no file)" : Path.GetFileName(path);

    private static JsonNode? Json(Value v) => v.Kind switch
    {
        ValueKind.Real => JsonValue.Create(v.AsReal()),
        ValueKind.Complex => new JsonObject { ["re"] = v.AsComplex().Real, ["im"] = v.AsComplex().Imaginary },
        ValueKind.Bool => JsonValue.Create(v.AsBool()),
        _ => JsonValue.Create(v.ToString()),
    };
}
