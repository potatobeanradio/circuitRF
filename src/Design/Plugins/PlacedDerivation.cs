using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Footprints;
using CircuitRF.Design.Layout.SchematicSync;
using CircuitRF.Design.ThreeD;
using CircuitRF.Design.Workspace;
using Em3dPortKind = CircuitRF.Engine.Em3d.Em3dPortKind;
using CircuitRF.WBond;

namespace CircuitRF.Design.Plugins;

/// <summary>
/// What a placed cell asks circuitRF to make from its schematic once the cell is written (DOH-12, <c>plugins.md</c> §6.3
/// <c>derive</c>): its layout by Update Layout from Schematic, the parts it draws inside a package placed in that package's
/// frame, its wires carried from that package's frame onto the layout, and its 3D view.
/// </summary>
/// <param name="Place">Parts placed in a package's frame (<see cref="PackagePlacement"/>), as <c>new layout --place</c> takes them.</param>
/// <param name="WiresIn">The package whose frame the schematic's wBond wires are drawn in, or null: their feet are carried onto
/// the layout and stood on whatever is under them there.</param>
/// <param name="View3d">Make the cell's 3D view from its layout (New 3D View from Layout).</param>
/// <param name="Turn">Parts the layout has turned from how the schematic draws them, degrees counter-clockwise: what is connected to one is laid
/// out from it as it stands.</param>
/// <param name="At">Where parts stand on the layout, for a cell something else is drawn around: what is connected to one is laid out from it.</param>
/// <param name="InLayout"><c>frame: "layout"</c>: there is no package. The parts, wires and any staged artwork are all in the layout's own
/// frame, and what is connected to a part is laid out from it.</param>
/// <param name="Em">What the 3D view's setup says beyond what it was made with, in a <c>.cem</c>'s own fields: a value replaces the setup's, an object is
/// joined to it field by field.</param>
/// <param name="PadPorts"><c>ports3d: "pads"</c>: a board that holds a cell with a package in it has a port on each bond pad of the parts in that package. With <c>frame: "layout"</c>, on those of a die placed on the layout itself too.</param>
/// <param name="Artwork"><c>artwork: true</c>: the <c>.clay</c> staged with the cell stays under the parts of a cell with <c>at</c> too, e.g. vias under a package's pad.</param>
/// <param name="Unfed"><c>ports3d: "none"</c>: the view is there to be looked at and has no port and no setup, for a cell whose solve is another cell.</param>
/// <param name="Keep">Placed over a cell whose layout was changed by hand since it was placed, what was changed stays: with <c>changes</c> the parts and pins
/// that were moved and the metal that was drawn, with <c>drawn</c> the metal alone, with <c>nothing</c>
/// none of it. Everything else is as the plugin places it now.</param>
/// <param name="FaceDown"><c>faceDown: {"X1": "Cu pillar 75"}</c>, with <c>frame: "layout"</c>: a die mounted face down on a bump of that type under each of its
/// pads, turned over about its own y axis before the turn <c>place</c> gives it. The bumps are drawn in this layout, and the type is added to its technology.</param>
/// <param name="Ports3d">What feeds that view where the board lines end (<see cref="PackageView3d"/>), or null for a port sheet under each line.</param>
public sealed record PlacedDerive(IReadOnlyList<PackagePlacement.Request> Place, string? WiresIn, bool View3d, Em3dPortKind? Ports3d = null,
    IReadOnlyDictionary<string, double>? Turn = null, bool InLayout = false,
    IReadOnlyDictionary<string, (decimal XMm, decimal YMm)>? At = null, JsonObject? Em = null, bool PadPorts = false, bool Artwork = false, bool Unfed = false,
    IReadOnlyList<C3dObject>? Objects3d = null, IReadOnlyList<C3dVariable>? Variables3d = null, string? Keep = null,
    IReadOnlyDictionary<string, string>? FaceDown = null)
{
    public const string KeepChanges = "changes", KeepDrawn = "drawn", KeepNothing = "nothing";

    /// <summary><c>{place: ["U1=-4.445mm,-1.302mm,0", …], wiresIn: "PKG1", view3d: true}</c>. Null when absent; a
    /// malformed entry is a <paramref name="problem"/>.</summary>
    public static PlacedDerive? Parse(JsonNode? node, out string? problem)
    {
        problem = null;
        if (node is not JsonObject o) return null;
        var place = new List<PackagePlacement.Request>();
        foreach (var p in o["place"] as JsonArray ?? [])
        {
            if (p is not JsonValue v || !v.TryGetValue<string>(out var text))
            {
                problem = "derive.place: each entry is text, e.g. \"U1=-4.4mm,-1.3mm,0\".";
                return null;
            }
            if (!PackagePlacement.TryParse(text, out var r, out var bad)) { problem = $"derive.place: {bad}"; return null; }
            place.Add(r!);
        }
        string? wires = o["wiresIn"] is JsonValue w && w.TryGetValue<string>(out var wn) && wn.Length > 0 ? wn : null;
        bool view3d = o["view3d"] is JsonValue d && d.TryGetValue<bool>(out bool b) && b;
        Em3dPortKind? ports = null;
        bool pads = false, unfed = false;
        if (o["ports3d"] is { } kind)
        {
            string? said = kind is JsonValue kv && kv.TryGetValue<string>(out var word) ? word : null;
            ports = said switch { "wave" => Em3dPortKind.Wave, "wall" => Em3dPortKind.Wall, "sheet" => Em3dPortKind.Lumped, _ => null };
            (pads, unfed) = (said == "pads", said == "none");
            if (ports is null && !pads && !unfed) { problem = "derive.ports3d is \"wave\", \"wall\", \"sheet\", \"pads\" or \"none\"."; return null; }
        }
        Dictionary<string, double>? turn = null;
        foreach (var (part, by) in o["turn"] as JsonObject ?? [])
        {
            if (by is not JsonValue tv || !tv.TryGetValue(out double deg) || !double.IsFinite(deg)) { problem = "derive.turn names each part's turn in degrees, e.g. {\"U1\": 90}."; return null; }
            (turn ??= new(StringComparer.Ordinal))[part] = LayoutAngle.Normalize(deg);
        }
        Dictionary<string, (decimal, decimal)>? stands = null;
        foreach (var (part, where) in o["at"] as JsonObject ?? [])
        {
            if (where is not JsonValue av || !av.TryGetValue(out string? xy) || !PackagePlacement.TryParse($"{part}={xy}", out var r, out _)) { problem = "derive.at names where each part stands, e.g. {\"U1\": \"10mm,0mm\"}."; return null; }
            (stands ??= new(StringComparer.Ordinal))[part] = (r!.XMm, r.YMm);
        }
        string? frame = o["frame"] is JsonValue f && f.TryGetValue<string>(out var fn) ? fn : null;
        if (o["frame"] is not null && frame is not "layout") { problem = "derive.frame is \"layout\", or absent for the package's."; return null; }
        string? keep = o["keep"] is JsonValue kp && kp.TryGetValue<string>(out var kn) ? kn : null;
        if (o["keep"] is not null && keep is not (KeepChanges or KeepDrawn or KeepNothing)) { problem = "derive.keep is \"changes\", \"drawn\" or \"nothing\"."; return null; }
        Dictionary<string, string>? down = null;
        foreach (var (part, on) in o["faceDown"] as JsonObject ?? [])
        {
            if (on is not JsonValue bv || !bv.TryGetValue(out string? type) || type.Length == 0) { problem = "derive.faceDown names each part's bump type, e.g. {\"X1\": \"Cu pillar 75\"}."; return null; }
            if (frame is null) { problem = "derive.faceDown goes with \"frame\": \"layout\"."; return null; }
            (down ??= new(StringComparer.Ordinal))[part] = type;
        }
        if (o["em"] is not null and not JsonObject) { problem = "derive.em is an object of a .cem setup's fields, e.g. {\"BondWires\": \"Ribbon\"}."; return null; }
        List<C3dObject>? objects = null;
        List<C3dVariable>? variables = null;
        try
        {
            if (o["objects3d"] is JsonArray bodies) objects = [.. bodies.Select(b => C3dPersistence.DeserializeObject(b!.ToJsonString()))];
            if (o["variables3d"] is JsonArray vars) variables = C3dPersistence.DeserializeVariables(vars.ToJsonString());
        }
        catch (Exception e) when (e is JsonException or C3dReadException or NullReferenceException)
        {
            problem = $"derive.objects3d and derive.variables3d are lists of a 3D view's Objects and Variables: {e.Message}";
            return null;
        }
        return new PlacedDerive(place, frame is null ? wires : null, view3d, ports, turn, frame is not null, stands, o["em"]?.DeepClone() as JsonObject, pads, o["artwork"] is JsonValue art && art.TryGetValue(out bool drawn) && drawn, unfed, objects, variables, keep, down);
    }
}

/// <summary>
/// Runs a <see cref="PlacedDerive"/> on a cell just placed. Each step is the function the GUI's own command calls —
/// <see cref="LayoutFromSchematic.Run"/>, <see cref="SchematicFromLayout.Run"/>, <see cref="C3dHierarchy.NewFromLayout"/> —
/// so a plugin holds no copy of any of them. A step that refuses stops the ones after it and is said in the notes; what
/// was written stays, one restore point away as the rest of the placement is.
/// </summary>
public static class PlacedDerivation
{
    public static IReadOnlyList<string> Run(string cellDir, string schematicPath, PlacedDerive d, List<string> written, List<string>? shorts = null)
    {
        var notes = new List<string>();
        // the artwork staged with the cell: the parts are put on it
        string clay = CellFolder.SiblingView(Path.GetFullPath(schematicPath), ViewType.Schematic, ViewType.Layout).TargetPath;
        var artwork = (d.InLayout || d.Artwork) && File.Exists(clay) ? LayoutPersistence.LoadFromFile(clay) : null;
        // none staged, and the cell was placed before: its own ports, pins and poured ground are made again, where its parts stand now
        if (artwork is not null && !written.Contains(clay, StringComparer.OrdinalIgnoreCase))
        {
            artwork.Pins.Clear();
            artwork.Shapes.RemoveAll(s => s.Generated is not null || s is LabelShape { SchematicId.Length: > 0 });
        }
        // a replaced cell's wires are in the layout's frame already: kept, they would be carried a second time, and the new ones never seen
        if (d.WiresIn is not null || d.InLayout)
            foreach (string old in Directory.Exists(Path.GetDirectoryName(clay)) ? Directory.GetFiles(Path.GetDirectoryName(clay)!, "*.wBond") : []) File.Delete(old);
        var made = LayoutFromSchematic.Run(schematicPath, connectParts: true, emSetup: false, d.Turn is null && d.At is null && !d.InLayout ? d.Place : null);
        if (made.Refusal is null && d.InLayout)
        {
            var at = d.Place.ToDictionary(r => r.Part, StringComparer.Ordinal);
            foreach (string part in Only(made.LayoutPath, [.. at.Keys], artwork, true, (inst, layout) =>
                     {
                         var r = at[inst.SchematicId!];
                         (inst.X, inst.Y) = (LayoutUnits.NmToDbu((long)(r.XMm * 1_000_000m), layout.DbuPerMicron), LayoutUnits.NmToDbu((long)(r.YMm * 1_000_000m), layout.DbuPerMicron));
                         return r.RotationDeg;
                     }, d.FaceDown?.Keys.ToHashSet(StringComparer.Ordinal))) notes.Add($"{part} is not in the layout, so it was not placed.");
            made = LayoutFromSchematic.Run(schematicPath, connectParts: true, emSetup: false);
            if (made.Refusal is null && d.FaceDown is { } down)
                foreach (var (part, type) in down) if (BumpUnder(made.LayoutPath, part, type, written, notes) is { } no) notes.Add(no);
        }
        if (made.Refusal is null && (d.Turn is not null || d.At is not null) && !d.InLayout)
        {
            foreach (string part in Only(made.LayoutPath, [.. (d.Turn?.Keys ?? []).Union(d.At?.Keys ?? [])], artwork, false, (inst, layout) =>
                     {
                         if (d.At is not null && d.At.TryGetValue(inst.SchematicId!, out var at))
                             (inst.X, inst.Y) = (LayoutUnits.NmToDbu((long)(at.XMm * 1_000_000m), layout.DbuPerMicron), LayoutUnits.NmToDbu((long)(at.YMm * 1_000_000m), layout.DbuPerMicron));
                         return inst.RotationDegrees + (d.Turn?.GetValueOrDefault(inst.SchematicId!) ?? 0);
                     })) notes.Add($"{part} is not in the layout, so it was not turned.");
            made = LayoutFromSchematic.Run(schematicPath, connectParts: true, emSetup: false, d.Place);
        }
        if (made.Refusal is { } why) { notes.Add($"Update Layout from Schematic: {why}"); return notes; }
        written.Add(made.LayoutPath);
        foreach (var l in made.Lines.Where(l => l.Severity == SchematicLayoutPlanner.ReportSeverity.Warning))
            (l.Short && shorts is not null ? shorts : notes).Add(l.InstanceName is { Length: > 0 } who ? $"{who}: {l.Text}" : l.Text);

        if (d.Ports3d is not null && d.WiresIn is { } fed)
        {
            // the board ends where its lines do, so their ports can stand on the air box; the ground is poured again to that edge. A line put under its
            // lead takes its port with it on the run after
            if (d.Place.Count > 0) made = LayoutFromSchematic.Run(schematicPath, connectParts: true, emSetup: false, d.Place);
            if (PackageView3d.EndBoardAtLines(made.LayoutPath, fed) is { } no) { notes.Add(no); d = d with { Ports3d = null }; }
            else made = LayoutFromSchematic.Run(schematicPath, connectParts: true, emSetup: false, d.Place);
            if (made.Refusal is { } again) { notes.Add($"Update Layout from Schematic: {again}"); return notes; }
        }

        if (d.WiresIn is not null || d.InLayout)
        {
            if (made.WBondPath is not { } wb) { if (d.WiresIn is not null) notes.Add($"No wires to carry into {d.WiresIn}'s frame: the schematic has no wBond."); }
            else if (CarryWires(made.LayoutPath, wb, d.WiresIn, notes))
            {
                written.Add(wb);
                var back = SchematicFromLayout.Run(made.LayoutPath);
                if (back.Refusal is { } no) { notes.Add($"Update Schematic from Layout: {no}"); return notes; }
            }
        }

        if (d.View3d)
        {
            string name = Path.GetFileName(cellDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            string path = Path.Combine(CellFolder.SubFolderPath(cellDir, ViewType.ThreeD), name + C3dPersistence.Extension);
            var view = C3dHierarchy.NewFromLayout(cellDir, path, WorkspaceRootFinder.FindAncestorCws(cellDir), new TechnologyCache());
            if (view.Document is not { } c3d) notes.Add($"New 3D View from Layout: {view.Refusal}");
            else
            {
                if (d.Ports3d is { } kind && d.WiresIn is { } pkg) notes.AddRange(PackageView3d.Feed(c3d, made.LayoutPath, path, pkg, kind));
                else if (PackageView3d.Seat(c3d, made.LayoutPath, path, d.PadPorts, notes, d.InLayout ? d.Place.Select(r => r.Part).ToHashSet(StringComparer.Ordinal) : null) is { } unseated) notes.Add(unseated);
                foreach (var v in d.Variables3d ?? []) if (c3d.Variables.All(w => w.Name != v.Name)) c3d.Variables.Add(v);
                foreach (var b in d.Objects3d ?? [])
                    if (c3d.Objects.Any(w => w.Name == b.Name)) notes.Add($"3D view: a body named {b.Name} is there already, so the plugin's is left out.");
                    else c3d.Objects.Add(b);
                if (d.Unfed) (c3d.Ports, c3d.Setups) = ([], []);
                if (d.Em is { } em) c3d.Setups = [.. c3d.Setups.Select(s => Joined(s, em))];
                written.Add(CellCreate.WriteThreeDView(cellDir, name, c3d));
                if (!d.Unfed) notes.AddRange(view.PortsLeftOut.Select(p => $"3D view: port left out, {p}."));
            }
        }
        return notes;
    }

    /// <summary>A placed cell whose layout was changed since: brought up to its new schematic as Update Layout from Schematic does it, everything else left as it is.</summary>
    public static IReadOnlyList<string> Update(string schematicPath, List<string> written, List<string>? shorts = null)
    {
        var made = LayoutFromSchematic.Run(schematicPath, connectParts: false, emSetup: false);
        if (made.Refusal is { } why) return [$"Update Layout from Schematic: {why}"];
        written.Add(made.LayoutPath);
        foreach (var l in made.Lines.Where(l => l.Short)) shorts?.Add(l.InstanceName is { Length: > 0 } who ? $"{who}: {l.Text}" : l.Text);
        return ["The layout was changed since it was placed: updated, not written new."];
    }

    /// <summary>What a layout holds, for the next Place to tell what was changed in it.</summary>
    public static CcellPlacedLayout Digest(LayoutView layout) => new()
    {
        Parts = layout.Instances.Where(i => i.SchematicId is { Length: > 0 }).DistinctBy(i => i.SchematicId).ToDictionary(i => i.SchematicId!, Stands),
        Pins = layout.Pins.DistinctBy(p => p.Name).ToDictionary(p => p.Name, Stands),
        Tagged = layout.Shapes.Where(s => Tag(s) is not null).GroupBy(s => Tag(s)!).ToDictionary(g => g.Key, g => Short(string.Join(" ", g.Select(Drawn).Order(StringComparer.Ordinal)))),
        Shapes = [.. layout.Shapes.Where(s => Tag(s) is null).Select(Drawn)],
    };

    /// <summary>A shape's <see cref="LayoutShape.Generated"/> that begins with this was drawn by a plugin; the shapes of one tag stand for one another when the cell is placed again.</summary>
    public const string PlacedTag = "placed:";
    private static string? Tag(LayoutShape s) => s.Generated is { } g && g.StartsWith(PlacedTag, StringComparison.Ordinal) ? g : null;

    private static string Stands(LayoutInstance i) => string.Create(CultureInfo.InvariantCulture, $"{i.X} {i.Y} {i.RotationDegrees:0.###} {i.MirrorX}");
    private static string Stands(LayoutPin p) => string.Create(CultureInfo.InvariantCulture, $"{p.X} {p.Y} {p.WidthDbu} {p.OutwardDeg:0.###} {p.Layer}");
    private static string Short(string text) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..16].ToLowerInvariant();
    private static string Drawn(LayoutShape s)
    {
        var one = new LayoutView();
        one.Shapes.Add(s);
        return Short(LayoutPersistence.Serialize(one));
    }

    /// <summary>What was changed by hand in a cell's earlier layout, put into the one just placed. False where nothing was.</summary>
    /// <param name="was">The earlier layout, as it was changed.</param>
    /// <param name="placed">What it held when it was placed.</param>
    /// <param name="now">The layout just placed.</param>
    /// <param name="moved">Whether parts and pins that were moved stay where they were put.</param>
    public static bool Merge(LayoutView was, CcellPlacedLayout placed, LayoutView now, bool moved)
    {
        bool any = false;
        if (moved)
        {
            foreach (var i in was.Instances.Where(i => i.SchematicId is { Length: > 0 } id && placed.Parts.TryGetValue(id, out var at) && at != Stands(i)))
                if (now.Instances.FirstOrDefault(n => n.SchematicId == i.SchematicId) is { } same)
                {
                    (same.X, same.Y, same.RotationDegrees, same.MirrorX) = (i.X, i.Y, i.RotationDegrees, i.MirrorX);
                    if (same.OrientationLink is { } link) same.OrientationLink = link with { LayoutDeg = same.RotationDegrees, LayoutMirror = same.MirrorX };
                    any = true;
                }
            foreach (var p in was.Pins.Where(p => placed.Pins.GetValueOrDefault(p.Name) != Stands(p)))
            {
                now.Pins.RemoveAll(n => n.Name == p.Name);
                now.Pins.Add(p);
                any = true;
            }
        }
        foreach (var i in was.Instances.Where(i => i.SchematicId is not { Length: > 0 }))
        {
            now.Instances.Add(i);
            foreach (var (cell, of) in was.PCellSnapshots) now.PCellSnapshots.TryAdd(cell, of);
            any = true;
        }
        // with any shape of a tag changed, all of that tag is as it was left
        var held = Digest(was);
        foreach (string tag in placed.Tagged.Keys.Where(n => placed.Tagged[n] != held.Tagged.GetValueOrDefault(n)))
        {
            now.Shapes.RemoveAll(s => Tag(s) == tag);
            now.Shapes.AddRange(was.Shapes.Where(s => Tag(s) == tag));
            any = true;
        }
        var known = placed.Shapes.ToHashSet();
        foreach (var s in was.Shapes.Where(s => Tag(s) is null && !known.Contains(Drawn(s)))) { now.Shapes.Add(s); any = true; }
        return any;
    }

    /// <summary>A view's setup with the plugin's fields in it, read back as a setup so a field no setup has is refused here and not at the run.</summary>
    private static JsonElement Joined(JsonElement setup, JsonObject with)
    {
        var o = JsonNode.Parse(setup.GetRawText())!.AsObject();
        foreach (var (key, value) in with)
            if (value is JsonObject fields && o[key] is JsonObject into) foreach (var (k, v) in fields) into[k] = v?.DeepClone();
            else o[key] = value?.DeepClone();
        return EmSetupPersistence.ToEmbedded(EmSetupPersistence.FromEmbedded(JsonSerializer.SerializeToElement(o)));
    }

    /// <summary>Leaves only <paramref name="parts"/> in a layout just made, on <paramref name="artwork"/> when there is some, each facing the way
    /// <paramref name="pose"/> says (which may move it too), so the next update lays the rest out from them. The facing is the layout's own: the
    /// link to the schematic's is moved with it. The parts the layout does not have are returned.</summary>
    private static List<string> Only(string clayPath, HashSet<string> parts, LayoutView? artwork, bool asIs, Func<LayoutInstance, LayoutView, double> pose, IReadOnlySet<string>? faceDown = null)
    {
        var layout = LayoutPersistence.LoadFromFile(clayPath);
        var missing = parts.Where(k => layout.Instances.All(i => i.SchematicId != k)).ToList();
        if (missing.Count == parts.Count) return missing;
        // a new layout with these parts alone, not one the others were deleted from
        var fresh = new LayoutView { TechRef = layout.TechRef, DbuPerMicron = layout.DbuPerMicron, DisplayUnit = layout.DisplayUnit, SnapDbu = layout.SnapDbu, AngleMode = layout.AngleMode };
        if (artwork is not null) { fresh.Shapes.AddRange(artwork.Shapes); fresh.Pins.AddRange(artwork.Pins); }
        foreach (var (cell, of) in layout.PCellSnapshots) fresh.PCellSnapshots[cell] = of;
        fresh.Instances.AddRange(layout.Instances.Where(i => i.SchematicId is { } id && parts.Contains(id)));
        foreach (var inst in fresh.Instances)
        {
            inst.RotationDegrees = LayoutAngle.Normalize(pose(inst, fresh));
            // a pose in the layout's frame is of the part as it is; Update Layout may have mirrored it to follow the drawing
            if (asIs) inst.MirrorX = false;
            if (faceDown?.Contains(inst.SchematicId!) == true) inst.FaceDown = inst.MirrorX = true;
            if (inst.OrientationLink is { } link) inst.OrientationLink = link with { LayoutDeg = inst.RotationDegrees, LayoutMirror = inst.MirrorX };
        }
        LayoutPersistence.SaveToFile(clayPath, fresh);
        return missing;
    }

    /// <summary>A bump of <paramref name="name"/> under each pad of a part mounted face down, each on a land of its own, drawn in the layout that places it
    /// (Add Bumps… with <i>This layout, under the part</i>). The type is added to the layout's technology where it lacks it. What stopped it, or null.</summary>
    private static string? BumpUnder(string clayPath, string part, string name, List<string> written, List<string> notes)
    {
        var (layout, cache) = (LayoutPersistence.LoadFromFile(clayPath), new TechnologyCache());
        string dir = Path.GetDirectoryName(clayPath)!;
        if (layout.Instances.FirstOrDefault(i => i.SchematicId == part) is not { } die) return null;      // said already
        var host = TechnologyResolver.ResolveForDocument(layout.TechRef, clayPath, WorkspaceRootFinder.FindAncestorCws(dir), cache).Resolution;
        if (host.Tech is not { } tech || CellLayoutResolver.Resolve(die, dir, tech) is not { SourceView: { } cell, ResolvedCellDir: { } cellDir }) return $"No bumps under {part}: its layout or the board's technology was not found.";
        if (ChipCells.OwnTechnologyOfChip(die, cell, cellDir, tech) is not { } own) return $"No bumps under {part}: it is drawn in the board's own technology.";
        if (BumpTypes.Find(tech, name) is not { } type)
        {
            if (host.ResolvedPath is not { } file || !File.Exists(file)) return $"No bumps under {part}: the board's technology has no file to add {name} to.";
            tech = TechPersistence.LoadFromFile(file);
            if (BumpTypes.Install(tech, name, die.Side, ChipCells.ConductorUnder(tech, die)) is not { } made) return $"No bumps under {part}: there is no bump type {name}.";
            type = made;
            TechPersistence.SaveToFile(file, tech);
            written.Add(file);
            notes.Add($"Added bump type {name} to {Path.GetFileName(file)}.");
        }
        if (C3dHierarchy.ViewFile(cellDir, C3dInstanceView.Layout) is not { } clay) return $"No bumps under {part}: it has no layout.";
        var pads = BumpPlacer.PadsOf(cell, clay, own, BumpPlacer.MetalOf(cell, clay, own), type.DiameterDbu);
        if (pads.Where(p => !p.Fits).Select(p => p.Name).ToList() is { Count: > 0 } small) notes.Add($"{name} does not fit {small.Count} pad{(small.Count == 1 ? "" : "s")} of {part}: {string.Join(", ", small)}.");
        foreach (var bump in BumpPlacer.ShapesUnder(pads, type, die, tech, layout.DbuPerMicron)) { bump.Generated = $"{PlacedTag}bumps.{part}"; layout.Shapes.Add(bump); }
        LayoutPersistence.SaveToFile(clayPath, layout);
        return null;
    }

    /// <summary>A foot drawn higher than this over the flange was drawn on a part.</summary>
    private const long DrawnOnPartNm = 10_000;

    /// <summary>
    /// The wBond's wires, drawn in <paramref name="package"/>'s frame (x, y in nm from the body's centre), carried onto the
    /// layout with the package's placement, each foot stood on what is under it there (a lead's bond spot, a die or a
    /// capacitor placed inside, <see cref="PackageBonds.SeatAt"/>) and the loop kept as it was drawn, as high above
    /// the higher foot. Each array's plane is the package's pad. False, with a note, when the package is not in the layout.
    /// </summary>
    /// <param name="package">Null where the wires are drawn in the layout's own frame.</param>
    public static bool CarryWires(string clayPath, string wBondPath, string? package, List<string> notes)
    {
        var layout = LayoutPersistence.LoadFromFile(clayPath);
        var (tech, _) = TechnologyResolver.ResolveForDocument(layout.TechRef, clayPath, WorkspaceRootFinder.FindAncestorCws(Path.GetDirectoryName(clayPath)!), new TechnologyCache());
        var pkg = package is null ? null : PlacedPackages.Of(layout, clayPath, tech.Tech)
            .FirstOrDefault(p => p.Placement.SchematicId == package || p.Placement.RefDes == package || p.Path == package);
        if (pkg is null && package is not null) { notes.Add($"The wires are drawn in {package}'s frame, and the layout places no {package}."); return false; }
        var bonds = PackageBonds.Of(layout, clayPath, tech.Tech);
        var design = WBondIo.ReadFile(wBondPath);
        int dbu = layout.DbuPerMicron;
        int off = 0, sunk = 0;
        foreach (var array in design.Arrays)
        {
            for (int i = 0; i < array.Wires.Count; i++)
            {
                var w = array.Wires[i];
                if (w.Points.Count < 2) continue;
                var (a, b) = (w.Points[0], w.Points[^1]);
                long rise = w.Points.Max(p => p.Z) - Math.Max(a.Z, b.Z);
                Point3 Foot(Point3 p)
                {
                    var (x, y) = pkg?.At(p.X / 1e6m, p.Y / 1e6m, dbu) ?? (LayoutUnits.NmToDbu(p.X, dbu), LayoutUnits.NmToDbu(p.Y, dbu));
                    long xd = (long)Math.Round(x), yd = (long)Math.Round(y);
                    long z = bonds.SeatAt(xd, yd) is { } seat ? seat.TopNm : p.Z;
                    if (bonds.SeatAt(xd, yd) is null) { if (pkg is not null) off++; }
                    // drawn on a part, and nothing but the flange is there
                    else if (p.Z > DrawnOnPartNm && bonds.SeatAt(xd, yd)!.Value.Name == bonds.At(xd, yd)?.Name && bonds.At(xd, yd)!.IsPad) sunk++;
                    return new Point3(LayoutUnits.DbuToNm(xd, dbu), LayoutUnits.DbuToNm(yd, dbu), z);
                }
                var (fa, fb) = (Foot(a), Foot(b));
                var wire = LoopShape.CreateSeedWire(fa, fb, w.DiameterNm, w.Material,
                    Math.Max(fa.Z, fb.Z) - Math.Min(fa.Z, fb.Z) + Math.Max(rise, 0));
                wire.FootLengthNm = w.FootLengthNm;
                if (w.Points.Count > 2) Loop(w.Points, wire, fa, fb, rise, p => pkg?.At(p.X / 1e6m, p.Y / 1e6m, dbu) is { } at ? (LayoutUnits.DbuToNm((long)Math.Round(at.X), dbu), LayoutUnits.DbuToNm((long)Math.Round(at.Y), dbu)) : (p.X, p.Y));
                array.Wires[i] = wire;
            }
            if (bonds.PlaneOf(array, dbu) is { } plane) array.PlaneZNm = plane.ZNm;
        }
        if (off > 0) notes.Add(string.Create(CultureInfo.InvariantCulture, $"{off} wire feet stand on nothing in {package}: left at the height drawn."));
        if (sunk > 0) notes.Add(string.Create(CultureInfo.InvariantCulture, $"{sunk} wire feet drawn on a part land on the flange of {package}: the part has no metal there."));
        WBondIo.WriteFile(wBondPath, design);
        return true;
    }

    /// <summary>
    /// Gives <paramref name="wire"/>, a plain arch between its two feet, the loop that was drawn: each point carried as the feet are, its height over
    /// the line between them stretched so that the loop still stands <paramref name="rise"/> over the higher foot. An arch that is already that loop to
    /// a few nanometres is left as it is.
    /// </summary>
    private static void Loop(IReadOnlyList<Point3> drawn, Wire wire, Point3 fa, Point3 fb, long rise, Func<Point3, (long X, long Y)> carried)
    {
        var (a, b) = (drawn[0], drawn[^1]);
        double dx = b.X - a.X, dy = b.Y - a.Y, span = dx * dx + dy * dy;
        double[] along = [.. drawn.Select(p => span > 0 ? Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / span, 0, 1) : 0)];
        double[] over = [.. drawn.Select((p, i) => p.Z - (a.Z + (b.Z - a.Z) * along[i]))], line = [.. along.Select(s => fa.Z + (fb.Z - fa.Z) * s)];
        double top = Math.Max(fa.Z, fb.Z) + rise;
        double stretch = Math.Abs(fa.Z - a.Z - (fb.Z - b.Z)) <= 1 || rise <= 0 ? 1
            : Enumerable.Range(1, drawn.Count - 2).Where(i => over[i] > 0).Select(i => (top - line[i]) / over[i]).DefaultIfEmpty(1).Min();
        List<Point3> loop = [fa, .. Enumerable.Range(1, drawn.Count - 2).Select(i => { var (x, y) = carried(drawn[i]); return new Point3(x, y, (long)Math.Round(line[i] + stretch * over[i])); }), fb];
        const long Same = 5;
        if (loop.Count == wire.Points.Count && loop.Zip(wire.Points).All(q => Math.Abs(q.First.X - q.Second.X) <= Same && Math.Abs(q.First.Y - q.Second.Y) <= Same && Math.Abs(q.First.Z - q.Second.Z) <= Same)) return;
        wire.Points.Clear();
        wire.Points.AddRange(loop);
    }
}
