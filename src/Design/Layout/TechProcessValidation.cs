using CircuitRF.Design.VendorLibraries.ModelLibrary;
using System.Globalization;
using System.Text.Json.Nodes;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Diagnostics;

namespace CircuitRF.Design.Layout;

/// <summary>
/// A path into a technology, as <see cref="Technology.Sources"/> keys are written (brief-pk-1 R-pk1-1): property
/// names separated by dots, each optionally followed by <c>[name]</c> selecting the list element whose
/// <c>Name</c> is that text. Resolved against the technology's own JSON, so every field the file can hold is
/// addressable with no per-type code, and a field added later is too.
/// </summary>
public static class TechSourcePaths
{
    public enum Outcome { Resolved, Malformed, Unresolved, UnnamedList }

    /// <summary>The technology as its file states it, for <see cref="Resolve"/>.</summary>
    public static JsonNode Document(Technology tech) => JsonNode.Parse(TechPersistence.Serialize(tech))!;

    /// <summary>Splits a path into (property, selector) segments; false for a malformed one.</summary>
    public static bool TryParse(string path, out List<(string Property, string? Selector)> segments)
    {
        segments = [];
        int i = 0;
        while (i < path.Length)
        {
            int start = i;
            while (i < path.Length && path[i] != '.' && path[i] != '[') i++;
            string property = path[start..i];
            if (property.Length == 0) return false;
            string? selector = null;
            if (i < path.Length && path[i] == '[')
            {
                int close = path.IndexOf(']', i + 1);
                if (close < 0) return false;
                selector = path[(i + 1)..close];
                if (selector.Length == 0) return false;
                i = close + 1;
            }
            segments.Add((property, selector));
            if (i == path.Length) break;
            if (path[i] != '.' || i == path.Length - 1) return false;
            i++;
        }
        return segments.Count > 0;
    }

    /// <summary>Walks <paramref name="path"/> from <paramref name="root"/>. Property names match case-insensitively
    /// (as the reader does); a selector matches an element's <c>Name</c> exactly.</summary>
    public static Outcome Resolve(JsonNode root, string path, out JsonNode? node)
    {
        node = null;
        if (!TryParse(path, out var segments)) return Outcome.Malformed;
        JsonNode? current = root;
        foreach (var (property, selector) in segments)
        {
            if (current is not JsonObject obj) return Outcome.Unresolved;
            current = Property(obj, property);
            if (current is null) return Outcome.Unresolved;
            if (selector is null) continue;
            if (current is not JsonArray array) return Outcome.Unresolved;
            bool anyNamed = false;
            JsonNode? match = null;
            foreach (var element in array)
            {
                if (element is not JsonObject e || Property(e, "Name") is not JsonValue nameValue) continue;
                anyNamed = true;
                if (nameValue.TryGetValue<string>(out var name) && name == selector) { match = e; break; }
            }
            if (match is null) return anyNamed || array.Count == 0 ? Outcome.Unresolved : Outcome.UnnamedList;
            current = match;
        }
        node = current;
        return Outcome.Resolved;
    }

    private static JsonNode? Property(JsonObject obj, string name)
    {
        foreach (var (key, value) in obj)
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase)) return value;
        return null;
    }

    /// <summary>The source of <paramref name="path"/>: its own entry, else the nearest enclosing path's.</summary>
    public static string? SourceOf(IReadOnlyDictionary<string, string>? sources, string path)
    {
        if (sources is null || sources.Count == 0) return null;
        string p = path;
        while (true)
        {
            foreach (var (key, value) in sources)
                if (string.Equals(key, p, StringComparison.OrdinalIgnoreCase)) return value;
            int cut = LastSeparator(p);
            if (cut <= 0) return null;
            p = p[..cut];
        }
    }

    private static int LastSeparator(string p)
    {
        // The last '.' or '[' outside a selector: "A[x.y].B" → before ".B"; "A[x.y]" → before "[x.y]".
        int depth = 0;
        for (int i = p.Length - 1; i >= 0; i--)
        {
            char c = p[i];
            if (c == ']') depth++;
            else if (c == '[') { depth--; if (depth == 0) return i; }
            else if (c == '.' && depth == 0) return i;
        }
        return -1;
    }

    /// <summary>
    /// The values a process kit is built from, by path, with their values as text (R-pk1-3): layer keys; each
    /// stackup entry's thickness, and its permittivity and loss or conductivity; each material's electrical
    /// properties; each DRC rule's value; each stated value; each device parameter's default and range.
    /// </summary>
    public static IReadOnlyList<(string Path, string Value)> ProcessValues(Technology tech)
    {
        var list = new List<(string, string)>();
        static string N(double v) => v.ToString("G6", CultureInfo.InvariantCulture);
        foreach (var l in tech.Layers)
            list.Add(($"Layers[{l.Name}].Key", $"{l.Key.Layer}/{l.Key.Datatype}"));
        foreach (var e in tech.Stackup.Layers)
        {
            string p = $"Stackup.Layers[{e.Name}]";
            list.Add(($"{p}.ThicknessDbu", e.ThicknessDbu.ToString(CultureInfo.InvariantCulture)));
            if (e.Kind == StackupKind.Dielectric) { list.Add(($"{p}.Epsr", N(e.Epsr))); list.Add(($"{p}.TanD", N(e.TanD))); }
            else list.Add(($"{p}.SigmaSm", N(e.SigmaSm)));
        }
        foreach (var m in tech.Materials)
        {
            string p = $"Materials[{m.Name}]";
            if (m.Epsr is { } er) list.Add(($"{p}.Epsr", N(er)));
            if (m.TanD is { } td) list.Add(($"{p}.TanD", N(td)));
            if (m.Sigma20 is { } s) list.Add(($"{p}.Sigma20", N(s)));
        }
        foreach (var r in tech.DrcRules)
            list.Add(($"DrcRules[{r.Name}].ValueDbu", r.ValueDbu.ToString(CultureInfo.InvariantCulture)));
        foreach (var s in tech.Stated ?? [])
            list.Add(($"Stated[{s.Name}].Value", $"{N(s.Value)} {s.Unit}"));
        foreach (var d in tech.Devices ?? [])
            foreach (var q in d.Parameters ?? [])
            {
                string p = $"Devices[{d.Name}].Parameters[{q.Name}]";
                list.Add(($"{p}.Default", N(q.Default)));
                if (q.Min is { } mn) list.Add(($"{p}.Min", N(mn)));
                if (q.Max is { } mx) list.Add(($"{p}.Max", N(mx)));
            }
        return list;
    }
}

/// <summary>
/// The checks on a technology's process fields (brief-pk-1 R-pk1-2), called from
/// <see cref="TechValidation.Analyze(Technology, string?)"/>. One problem per fault.
/// </summary>
internal static class TechProcessValidation
{
    private const double Epsilon0 = 8.8541878128e-12;
    private static double DbuToMetres(long dbu) => dbu / (LayoutUnits.DefaultDbuPerMicron * 1e6);
    private static string N(double v) => v.ToString("G4", CultureInfo.InvariantCulture);

    public static void Validate(Technology tech, string? ctechPath, List<TechProblem> problems)
    {
        if (!TechProcess.IsProcess(tech)) return;
        ValidateSources(tech, problems);
        ValidateStated(tech, problems);
        ValidateUncheckedRules(tech, problems);
        ValidateDevices(tech, ctechPath, problems);
        problems.Add(Summary(tech, ctechPath));
    }

    private static TechProblem P(TechProblemArea area, string id, DiagnosticSeverity severity, string message)
        => new(area, message, Id: id, Severity: severity);

    // ── Sources ─────────────────────────────────────────────────────────────────────────────

    private static void ValidateSources(Technology tech, List<TechProblem> problems)
    {
        if (tech.Sources is not { Count: > 0 } sources) return;
        var root = TechSourcePaths.Document(tech);
        foreach (var key in sources.Keys)
        {
            var outcome = TechSourcePaths.Resolve(root, key, out _);
            var area = AreaOfPath(key);
            switch (outcome)
            {
                case TechSourcePaths.Outcome.Malformed:
                    problems.Add(P(area, TechValidation.Ids.SourceUnresolved, DiagnosticSeverity.Error,
                        $"Sources: \"{key}\" is not a path. Write property names separated by dots, selecting a list " +
                        "element by its Name in brackets: Stackup.Layers[SiN].ThicknessDbu."));
                    break;
                case TechSourcePaths.Outcome.Unresolved:
                    problems.Add(P(area, TechValidation.Ids.SourceUnresolved, DiagnosticSeverity.Error,
                        $"Sources: \"{key}\" names no value in this technology. Check the property names and that each " +
                        "bracketed name is the element's Name exactly."));
                    break;
                case TechSourcePaths.Outcome.UnnamedList:
                    problems.Add(P(area, TechValidation.Ids.SourceUnnamedList, DiagnosticSeverity.Error,
                        $"Sources: \"{key}\" selects by name in a list whose elements have no Name, so it cannot say which " +
                        "element it means. Source the list as a whole (stop the path before the brackets)."));
                    break;
            }
        }
    }

    private static TechProblemArea AreaOfPath(string path)
    {
        string root = path.Split('.', '[')[0];
        return root.ToLowerInvariant() switch
        {
            "layers" => TechProblemArea.Layers,
            "drcrules" or "uncheckedrules" or "devicerules" or "lvstolerances" => TechProblemArea.Drc,
            "materials" => TechProblemArea.Materials,
            "bumps" => TechProblemArea.Bumps,
            _ => TechProblemArea.Stackup,
        };
    }

    // ── Stated ──────────────────────────────────────────────────────────────────────────────

    private static readonly Dictionary<string, (string[] Units, double[] Scale)> StatedUnits = new(StringComparer.Ordinal)
    {
        ["CapacitanceDensity"] = (["pF/mm2", "fF/um2", "nF/mm2", "F/m2"], [1e-6, 1e-3, 1e-3, 1]),
        ["SheetResistance"]    = (["Ohm/sq", "ohm/sq", "Ω/sq", "mOhm/sq"], [1, 1, 1, 1e-3]),
        ["Thickness"]          = (["m", "mm", "um", "µm", "nm", "A", "Å", "mil"], [1, 1e-3, 1e-6, 1e-6, 1e-9, 1e-10, 1e-10, 25.4e-6]),
    };

    private static readonly Dictionary<string, double> DefaultTolerance = new(StringComparer.Ordinal)
    {
        ["CapacitanceDensity"] = 0.02, ["SheetResistance"] = 0.10, ["Thickness"] = 0.01,
    };

    private static void ValidateStated(Technology tech, List<TechProblem> problems)
    {
        if (tech.Stated is not { Count: > 0 } stated) return;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in stated)
        {
            string label = $"Stated[{s.Name}]";
            void Bad(string why) => problems.Add(P(TechProblemArea.Stackup, TechValidation.Ids.StatedUnresolved,
                DiagnosticSeverity.Error, $"{label}: {why}"));

            if (!seen.Add(s.Name)) { Bad("the name is used twice; each stated value needs its own."); continue; }
            if (!StatedUnits.TryGetValue(s.Quantity, out var units))
            { Bad($"\"{s.Quantity}\" is not a quantity. Use one of {string.Join(", ", StatedValue.Quantities)}."); continue; }
            int u = Array.IndexOf(units.Units, s.Unit);
            if (u < 0) { Bad($"\"{s.Unit}\" is not a unit of {s.Quantity}. Use one of {string.Join(", ", units.Units)}."); continue; }
            if (!double.IsFinite(s.Value) || s.Value <= 0) { Bad("the value must be a positive number."); continue; }
            if (s.Tolerance is { } t && (!double.IsFinite(t) || t <= 0)) { Bad("the tolerance must be a positive fraction (0.02 for 2 %)."); continue; }

            var (derived, from, why) = Derive(tech, s);
            if (derived is null) { Bad(why!); continue; }

            double statedSi = s.Value * units.Scale[u];
            double rel = Math.Abs(derived.Value - statedSi) / statedSi;
            double tol = s.Tolerance ?? DefaultTolerance[s.Quantity];
            if (rel > tol)
                problems.Add(P(TechProblemArea.Stackup, TechValidation.Ids.StatedDisagrees, DiagnosticSeverity.Warning,
                    $"{label}: the document states {N(s.Value)} {s.Unit} for {s.Of}; the technology gives " +
                    $"{N(derived.Value / units.Scale[u])} {s.Unit} ({from}) — {N(rel * 100)} % apart, beyond the " +
                    $"{N(tol * 100)} % tolerated. Correct whichever value is wrong and record why in Sources."));
        }
    }

    /// <summary>The value the technology itself gives for <paramref name="s"/>, in SI, and the fields it came from.</summary>
    private static (double? Value, string From, string? Why) Derive(Technology tech, StatedValue s)
    {
        var entry = tech.Stackup.Layers.FirstOrDefault(l => l.Name == s.Of);
        var film = entry is null ? FilmOf(tech, s.Of) : null;
        if (entry is null && film is null)
            return (null, "", $"\"{s.Of}\" names no stackup entry and no film's drawing layer.");

        string ep = entry is null ? "" : $"Stackup.Layers[{entry.Name}]";
        switch (s.Quantity)
        {
            case "CapacitanceDensity":
                if (entry is not { Kind: StackupKind.Dielectric })
                    return (null, "", $"a capacitance density is of a dielectric, and \"{s.Of}\" is not a dielectric stackup entry.");
                if (entry.ThicknessDbu <= 0 || entry.Epsr <= 0)
                    return (null, "", $"{ep} needs a positive thickness and permittivity to derive a capacitance density.");
                double t = DbuToMetres(entry.ThicknessDbu);
                return (Epsilon0 * entry.Epsr / t, $"ε₀·εr/t with εr {N(entry.Epsr)} and t {N(t * 1e6)} µm from {ep}", null);

            case "SheetResistance":
                if (entry is { Kind: StackupKind.Conductor })
                {
                    if (entry.ThicknessDbu <= 0 || entry.SigmaSm <= 0)
                        return (null, "", $"{ep} needs a positive thickness and conductivity to derive a sheet resistance.");
                    double tc = DbuToMetres(entry.ThicknessDbu);
                    return (1 / (entry.SigmaSm * tc), $"1/(σ·t) with σ {N(entry.SigmaSm)} S/m and t {N(tc * 1e6)} µm from {ep}", null);
                }
                if (film is not null)
                    return film.SheetResistanceOhmPerSq > 0
                        ? (film.SheetResistanceOhmPerSq, $"the film's own sheet resistance on layer {s.Of}", null)
                        : (null, "", $"the film on layer {s.Of} states no sheet resistance.");
                return (null, "", $"a sheet resistance is of a conductor or a film, and \"{s.Of}\" is neither.");

            case "Thickness":
                if (entry is not null)
                    return entry.ThicknessDbu > 0
                        ? (DbuToMetres(entry.ThicknessDbu), $"{ep}.ThicknessDbu", null)
                        : (null, "", $"{ep} has no thickness yet.");
                return film!.ThicknessDbu is { } ft and > 0
                    ? (DbuToMetres(ft), $"the film's thickness on layer {s.Of}", null)
                    : (null, "", $"the film on layer {s.Of} states no thickness.");
        }
        return (null, "", "unknown quantity.");
    }

    private static StackupFilm? FilmOf(Technology tech, string layerName)
    {
        var def = tech.Layers.FirstOrDefault(l => l.Name == layerName);
        if (def is null) return null;
        foreach (var e in tech.Stackup.Layers)
            foreach (var f in e.Films ?? [])
                if (f.Layer == def.Key) return f;
        return null;
    }

    // ── Unchecked rules ─────────────────────────────────────────────────────────────────────

    private static void ValidateUncheckedRules(Technology tech, List<TechProblem> problems)
    {
        if (tech.UncheckedRules is not { Count: > 0 } rules) return;
        var layerNames = new HashSet<string>(tech.Layers.Select(l => l.Name), StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in rules)
        {
            string label = $"UncheckedRules[{r.Name}]";
            if (!seen.Add(r.Name))
                problems.Add(P(TechProblemArea.Drc, TechValidation.Ids.UncheckedRuleInvalid, DiagnosticSeverity.Error,
                    $"{label}: the name is used twice."));
            if (!UncheckedRule.Reasons.Contains(r.Reason, StringComparer.Ordinal))
                problems.Add(P(TechProblemArea.Drc, TechValidation.Ids.UncheckedRuleInvalid, DiagnosticSeverity.Error,
                    $"{label}: \"{r.Reason}\" is not a reason. Use one of {string.Join(", ", UncheckedRule.Reasons)}."));
            var unknown = (r.Layers ?? []).Where(n => !layerNames.Contains(n)).ToList();
            if (unknown.Count > 0)
                problems.Add(P(TechProblemArea.Drc, TechValidation.Ids.UncheckedRuleUnknownLayer, DiagnosticSeverity.Warning,
                    $"{label} names {string.Join(", ", unknown.Select(n => $"\"{n}\""))}, which the layer table does not have."));
        }
    }

    // ── Devices ─────────────────────────────────────────────────────────────────────────────

    private static void ValidateDevices(Technology tech, string? ctechPath, List<TechProblem> problems)
    {
        if (tech.Devices is not { Count: > 0 } devices) return;
        string? folder = ctechPath is null ? null : Path.GetDirectoryName(Path.GetFullPath(ctechPath));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var d in devices)
        {
            string label = $"Devices[{d.Name}]";
            void Add(string id, DiagnosticSeverity sev, string msg) => problems.Add(P(TechProblemArea.Stackup, id, sev, $"{label}: {msg}"));

            if (!seen.Add(d.Name)) Add(TechValidation.Ids.DeviceDuplicate, DiagnosticSeverity.Error, "the name is used twice.");
            if (!ProcessDevice.Kinds.Contains(d.Kind, StringComparer.Ordinal))
                Add(TechValidation.Ids.DeviceInvalid, DiagnosticSeverity.Error,
                    $"\"{d.Kind}\" is not a device kind. Use one of {string.Join(", ", ProcessDevice.Kinds)}.");
            if (d.Terminals.Count == 0)
                Add(TechValidation.Ids.DeviceInvalid, DiagnosticSeverity.Error, "it declares no terminals.");

            var parameters = new Dictionary<string, ProcessDeviceParameter>(StringComparer.Ordinal);
            foreach (var q in d.Parameters ?? [])
            {
                if (!parameters.TryAdd(q.Name, q))
                { Add(TechValidation.Ids.DeviceInvalid, DiagnosticSeverity.Error, $"parameter \"{q.Name}\" is declared twice."); continue; }
                if (RangeProblem(q) is { } why) Add(TechValidation.Ids.DeviceParameterRange, DiagnosticSeverity.Error, $"parameter {q.Name}: {why}");
            }
            int sizeIndex = 0;
            foreach (var size in d.ValidatedSizes ?? [])
            {
                sizeIndex++;
                foreach (var (name, value) in size)
                {
                    if (!parameters.TryGetValue(name, out var q))
                        Add(TechValidation.Ids.DeviceParameterRange, DiagnosticSeverity.Error,
                            $"validated size {sizeIndex} names \"{name}\", which is not one of its parameters.");
                    else if (OutsideRange(q, value) is { } why)
                        Add(TechValidation.Ids.DeviceParameterRange, DiagnosticSeverity.Error,
                            $"validated size {sizeIndex} sets {name} = {N(value)}, {why}");
                }
            }

            if (d.Model is { Length: > 0 } model && folder is not null)
            {
                string full = Path.IsPathRooted(model) ? model : Path.Combine(folder, model);
                if (!File.Exists(full))
                    Add(TechValidation.Ids.DeviceModelMissing, DiagnosticSeverity.Error, $"its model \"{model}\" does not exist.");
                else
                {
                    try
                    {
                        var cm = CmodelFile.Read(full);
                        if (d.Kind is "Fet" or "SwitchFet")
                        {
                            int expected = 3 + (cm.Thermal is null ? 0 : 1);
                            if (d.Terminals.Count != expected)
                                Add(TechValidation.Ids.DeviceModelTerminals, DiagnosticSeverity.Error,
                                    $"it declares {d.Terminals.Count} terminals and its model \"{model}\" has {expected} " +
                                    $"(gate, drain, source{(cm.Thermal is null ? "" : ", thermal")}).");
                        }
                    }
                    catch (Exception ex)
                    {
                        Add(TechValidation.Ids.DeviceModelMissing, DiagnosticSeverity.Error, $"its model \"{model}\" does not load: {ex.Message}");
                    }
                }
            }

            if (d.Artwork is { } art)
            {
                foreach (var (role, name) in new[] { ("Gate", art.Gate), ("Ohmic", art.Ohmic), ("Active", art.Active), ("Marker", art.Marker ?? ""),
                                                        ("GateTab", art.GateTab ?? ""), ("GateCover", art.GateCover ?? "") })
                    if ((role is not ("Marker" or "GateTab" or "GateCover") || name.Length > 0)
                        && !tech.Layers.Any(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase)))
                        Add(TechValidation.Ids.DeviceInvalid, DiagnosticSeverity.Error,
                            name.Length == 0 ? $"its artwork names no {role} layer." : $"its artwork's {role} layer \"{name}\" is not in the layer table.");
                foreach (var (what, v) in new[] { ("GateLength", art.GateLength), ("ContactWidth", art.ContactWidth), ("ContactGap", art.ContactGap) })
                    if (v is { } x && !(x > 0))
                        Add(TechValidation.Ids.DeviceInvalid, DiagnosticSeverity.Error, $"its artwork's {what} is {N(x)} µm; a dimension is positive.");
                if (art.Source is { } src && !ProcessDeviceArtwork.SourceKinds.Contains(src, StringComparer.Ordinal))
                    Add(TechValidation.Ids.DeviceInvalid, DiagnosticSeverity.Error,
                        $"its artwork's Source \"{src}\" is not one of {string.Join(", ", ProcessDeviceArtwork.SourceKinds)}.");
                if (art.Topology is { } topo && !ProcessDeviceArtwork.Topologies.Contains(topo, StringComparer.Ordinal))
                    Add(TechValidation.Ids.DeviceInvalid, DiagnosticSeverity.Error,
                        $"its artwork's Topology \"{topo}\" is not one of {string.Join(", ", ProcessDeviceArtwork.Topologies)}.");
            }

            if (folder is not null)
                foreach (var data in (d.FitData ?? []).Concat(d.ValidationData ?? []))
                {
                    string full = Path.IsPathRooted(data) ? data : Path.Combine(folder, data);
                    if (!File.Exists(full) && !Directory.Exists(full))
                        Add(TechValidation.Ids.DeviceDataMissing, DiagnosticSeverity.Warning,
                            $"its measurement path \"{data}\" does not exist here (it may be on another machine).");
                }
        }
    }

    private static string? RangeProblem(ProcessDeviceParameter q)
    {
        if (q.Step is { } st && (!double.IsFinite(st) || st <= 0)) return "Step must be a positive number.";
        if (q.Min is { } mn && q.Max is { } mx && mn > mx) return $"Min {N(mn)} is above Max {N(mx)}.";
        return OutsideRange(q, q.Default) is { } why ? $"the default {N(q.Default)} is {why}" : null;
    }

    internal static string? OutsideRange(ProcessDeviceParameter q, double v)
    {
        if (q.Min is { } mn && v < mn) return $"below the validated minimum {N(mn)}.";
        if (q.Max is { } mx && v > mx) return $"above the validated maximum {N(mx)}.";
        if (q.Step is { } st && st > 0)
        {
            double k = (v - (q.Min ?? 0)) / st;
            if (Math.Abs(k - Math.Round(k)) > 1e-9) return $"not on the step of {N(st)} from {N(q.Min ?? 0)}.";
        }
        return null;
    }

    // ── The summary (S3) ────────────────────────────────────────────────────────────────────

    /// <summary>The devices the kit's own library holds a runnable part for: a model folder with its netlist, named
    /// after the device or naming it in <c>Device</c>. Such a part is the device's model, fitted or written as a
    /// netlist, whether or not the entry also names a <c>.cmodel</c>.</summary>
    private static HashSet<string> DevicesWithAPart(string? ctechPath)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (ctechPath is null || Path.GetDirectoryName(Path.GetFullPath(ctechPath)) is not { } kit) return names;
        foreach (string dir in ModelFolder.Under(kit))
            if (ModelPartManifest.Read(Path.Combine(dir, ModelFolder.PartFileName)).Manifest is { } part
                && File.Exists(ModelFolder.NetlistPath(dir, part.Part)))
                names.Add(part.Device is { Length: > 0 } d ? d : part.Part);
        return names;
    }

    private static TechProblem Summary(Technology tech, string? ctechPath)
    {
        var parts = DevicesWithAPart(ctechPath);
        var unchecked_ = tech.UncheckedRules ?? [];
        var byReason = unchecked_.GroupBy(r => r.Reason).Select(g => $"{g.Count()} {g.Key}");
        var devices = tech.Devices ?? [];
        var values = TechSourcePaths.ProcessValues(tech);
        int sourced = values.Count(v => TechSourcePaths.SourceOf(tech.Sources, v.Path) is not null);
        // By NAME: a manual's fixed rule is a minimum and a maximum under its one rule number (brief-pk-3).
        int checkedRules = tech.DrcRules.Select(r => r.Name).Distinct(StringComparer.Ordinal).Count();
        string rules = unchecked_.Count == 0
            ? $"{checkedRules} design rules checked, none kept unchecked"
            : $"{checkedRules} design rules checked, {unchecked_.Count} NOT checked ({string.Join(", ", byReason)})";
        return P(TechProblemArea.Stackup, TechValidation.Ids.ProcessSummary, DiagnosticSeverity.Info,
            $"Process: {rules}; {devices.Count} devices, {devices.Count(d => d.Model is { Length: > 0 } || parts.Contains(d.Name))} with a model, " +
            $"{devices.Count(d => d.Layout is { Length: > 0 })} with a layout; " +
            $"{sourced} of {values.Count} process values have a source (explain --sources lists the rest).");
    }
}
