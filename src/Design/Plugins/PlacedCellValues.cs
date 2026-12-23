using System.Text.Json.Nodes;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Revision;
using CircuitRF.Design.Schematic;

namespace CircuitRF.Design.Plugins;

/// <summary>One named value a tool asks to change in a placed cell: the value it last wrote there and the new one.
/// <paramref name="Force"/> is the designer's "use the tool's" on a conflict.</summary>
public sealed record PlacedValueChange(string Name, string Expected, string Value, bool Force = false);

/// <summary>A value found other than expected: kept, never overwritten (D-8).</summary>
public sealed record PlacedValueConflict(string Name, string Expected, string? Found, string Value);

public sealed record PlacedValuesUpdate(IReadOnlyList<string> Applied, IReadOnlyList<PlacedValueConflict> Conflicts, string? Checkpoint, string? Error);

/// <summary>
/// X7 (DOH-12, <c>plugins.md</c> §7 <c>cell</c>): a placed cell's named values — the rows of its schematic's VAR blocks —
/// read, or changed where the schematic still holds the value the tool expects there. A value found different is a
/// conflict, returned with both values and left as it is; <see cref="PlacedValueChange.Force"/> overwrites it. The
/// changes are one write, after one restore point, so one restore undoes them all. Nothing else in the drawing moves.
/// </summary>
public static class PlacedCellValues
{
    /// <summary>The cell's primary schematic, or null. <paramref name="cell"/> is its name, or its path in the workspace
    /// (<c>Folder/Cell</c>).</summary>
    public static string? SchematicOf(string workspaceDir, string cell)
    {
        if (!CircuitRF.Design.Workspace.WorkspaceTree.IsInside(Path.GetFullPath(Path.Combine(workspaceDir, cell)), workspaceDir)) return null;
        string dir = Path.Combine(workspaceDir, cell);
        if (!Directory.Exists(dir)) return null;
        var p = CellFolder.ResolvePrimary(dir, ViewType.Schematic);
        return p.ResolvedName is { } n ? Path.Combine(CellFolder.SubFolderPath(dir, ViewType.Schematic), n) : null;
    }

    /// <summary>Every VAR row of the cell's schematic (or only <paramref name="names"/>), as written.</summary>
    public static IReadOnlyDictionary<string, string> Read(string workspaceDir, string cell, IReadOnlyCollection<string>? names = null)
    {
        string path = SchematicOf(workspaceDir, cell) ?? throw new ArgumentException($"{cell} has no schematic in this workspace.");
        var (model, _, _) = SchematicPersistence.LoadFromFile(path);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in Rows(model))
            if (names is null || names.Contains(p.Name)) map[p.Name] = p.Expression ?? "";
        return map;
    }

    public static PlacedValuesUpdate Update(string workspaceDir, string cell, IReadOnlyList<PlacedValueChange> changes, string intent)
    {
        string path = SchematicOf(workspaceDir, cell) ?? throw new ArgumentException($"{cell} has no schematic in this workspace.");
        var (model, view, cellName) = SchematicPersistence.LoadFromFile(path);
        var rows = Rows(model).GroupBy(p => p.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var applied = new List<string>();
        var conflicts = new List<PlacedValueConflict>();
        foreach (var c in changes)
        {
            rows.TryGetValue(c.Name, out var row);
            string? found = row?.Expression?.Trim();
            if (row is null) { conflicts.Add(new(c.Name, c.Expected, null, c.Value)); continue; }
            if (found == c.Value.Trim()) continue;
            if (found != c.Expected.Trim() && !c.Force) { conflicts.Add(new(c.Name, c.Expected, found, c.Value)); continue; }
            row.Expression = c.Value;
            applied.Add(c.Name);
        }
        if (applied.Count == 0) return new(applied, conflicts, null, null);

        string? checkpoint = null;
        if (WorkspaceRevisionSetting.Read(WorkspaceRevisionSetting.CwsPathFor(workspaceDir)) != false
            && GitCommand.For(workspaceDir) is { } git && git.IsRepositoryRoot())
        {
            var taken = WorkspaceCheckpoints.Take(git, CheckpointOrigin.BeforeBatch, intent, attended: false);
            if (taken.Diagnostics.FirstOrDefault(d => d.Severity == CircuitRF.Diagnostics.DiagnosticSeverity.Error) is { } failed)
                return new([], conflicts, null, $"Nothing was changed: a restore point could not be taken first ({failed.Render()}).");
            checkpoint = (taken.Point ?? RestorePoints.Newest(git))?.ToString();
        }
        SchematicPersistence.SaveToFile(path, model, cellName, view.PanX, view.PanY, view.Zoom);
        return new(applied, conflicts, checkpoint, null);
    }

    private static IEnumerable<EditableParameter> Rows(SchematicEditModel model)
        => model.Components.Where(c => c.Symbol == SymbolKind.Var).SelectMany(c => c.Parameters);

    /// <summary>The <c>cell</c> host call: <c>{action: "read", cell, names?}</c> → <c>{values}</c>;
    /// <c>{action: "update", cell, changes: [{name, expected, value, force?}]}</c> → <c>{applied, conflicts:
    /// [{name, expected, found, value}], checkpoint?}</c>.</summary>
    public static JsonObject Answer(JsonObject call, string? workspaceDir, string intent)
    {
        if (workspaceDir is null) throw new ArgumentException("cell needs an open workspace.");
        string cell = (string?)call["cell"] ?? throw new ArgumentException("cell names the placed cell as cell.");
        string action = (string?)call["action"] ?? "read";
        if (action == "read")
        {
            var names = (call["names"] as JsonArray)?.Select(n => (string)n!).ToList();
            var values = new JsonObject();
            foreach (var (k, v) in Read(workspaceDir, cell, names)) values[k] = v;
            return new JsonObject { ["values"] = values };
        }
        if (action != "update") throw new ArgumentException("cell's action is read or update.");
        var changes = (call["changes"] as JsonArray ?? throw new ArgumentException("update lists its changes."))
            .Select(n => n!.AsObject())
            .Select(o => new PlacedValueChange((string)o["name"]!, (string?)o["expected"] ?? "", (string)o["value"]!, (bool?)o["force"] ?? false))
            .ToList();
        var r = Update(workspaceDir, cell, changes, intent);
        if (r.Error is { } err) throw new ArgumentException(err);
        var reply = new JsonObject
        {
            ["applied"] = new JsonArray([.. r.Applied.Select(a => (JsonNode)JsonValue.Create(a)!)]),
            ["conflicts"] = new JsonArray([.. r.Conflicts.Select(c => (JsonNode)new JsonObject
            {
                ["name"] = c.Name, ["expected"] = c.Expected, ["found"] = c.Found, ["value"] = c.Value,
            })]),
        };
        if (r.Checkpoint is { } cp) reply["checkpoint"] = cp;
        return reply;
    }
}
