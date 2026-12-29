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
/// <param name="PadPorts"><c>ports3d: "pads"</c>: a board that holds a cell with a package in it has a port on each bond pad of the parts in that package.</param>
/// <param name="Ports3d">What feeds that view where the board lines end (<see cref="PackageView3d"/>), or null for a port sheet under each line.</param>
public sealed record PlacedDerive(IReadOnlyList<PackagePlacement.Request> Place, string? WiresIn, bool View3d, Em3dPortKind? Ports3d = null,
    IReadOnlyDictionary<string, double>? Turn = null, bool InLayout = false,
    IReadOnlyDictionary<string, (decimal XMm, decimal YMm)>? At = null, JsonObject? Em = null, bool PadPorts = false)
{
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
        bool pads = false;
        if (o["ports3d"] is { } kind)
        {
            string? said = kind is JsonValue kv && kv.TryGetValue<string>(out var word) ? word : null;
            ports = said switch { "wave" => Em3dPortKind.Wave, "wall" => Em3dPortKind.Wall, _ => null };
            pads = said == "pads";
            if (ports is null && !pads) { problem = "derive.ports3d is \"wave\", \"wall\" or \"pads\"."; return null; }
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
        if (o["em"] is not null and not JsonObject) { problem = "derive.em is an object of a .cem setup's fields, e.g. {\"BondWires\": \"Ribbon\"}."; return null; }
        return new PlacedDerive(place, frame is null ? wires : null, view3d, ports, turn, frame is not null, stands, o["em"]?.DeepClone() as JsonObject, pads);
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
    public static IReadOnlyList<string> Run(string cellDir, string schematicPath, PlacedDerive d, List<string> written)
    {
        var notes = new List<string>();
        // the artwork staged with the cell: the parts are put on it
        string clay = CellFolder.SiblingView(Path.GetFullPath(schematicPath), ViewType.Schematic, ViewType.Layout).TargetPath;
        var artwork = d.InLayout && File.Exists(clay) ? LayoutPersistence.LoadFromFile(clay) : null;
        // a replaced cell's wires are in the layout's frame already: kept, they would be carried a second time, and the new ones never seen
        if (d.WiresIn is not null || d.InLayout)
            foreach (string old in Directory.Exists(Path.GetDirectoryName(clay)) ? Directory.GetFiles(Path.GetDirectoryName(clay)!, "*.wBond") : []) File.Delete(old);
        var made = LayoutFromSchematic.Run(schematicPath, connectParts: true, emSetup: false, d.Turn is null && d.At is null && !d.InLayout ? d.Place : null);
        if (made.Refusal is null && d.InLayout)
        {
            var at = d.Place.ToDictionary(r => r.Part, StringComparer.Ordinal);
            foreach (string part in Only(made.LayoutPath, [.. at.Keys], artwork, (inst, layout) =>
                     {
                         var r = at[inst.SchematicId!];
                         (inst.X, inst.Y) = (LayoutUnits.NmToDbu((long)(r.XMm * 1_000_000m), layout.DbuPerMicron), LayoutUnits.NmToDbu((long)(r.YMm * 1_000_000m), layout.DbuPerMicron));
                         return r.RotationDeg;
                     })) notes.Add($"{part} is not in the layout, so it was not placed.");
            made = LayoutFromSchematic.Run(schematicPath, connectParts: true, emSetup: false);
        }
        if (made.Refusal is null && (d.Turn is not null || d.At is not null) && !d.InLayout)
        {
            foreach (string part in Only(made.LayoutPath, [.. (d.Turn?.Keys ?? []).Union(d.At?.Keys ?? [])], null, (inst, layout) =>
                     {
                         if (d.At is not null && d.At.TryGetValue(inst.SchematicId!, out var at))
                             (inst.X, inst.Y) = (LayoutUnits.NmToDbu((long)(at.XMm * 1_000_000m), layout.DbuPerMicron), LayoutUnits.NmToDbu((long)(at.YMm * 1_000_000m), layout.DbuPerMicron));
                         return inst.RotationDegrees + (d.Turn?.GetValueOrDefault(inst.SchematicId!) ?? 0);
                     })) notes.Add($"{part} is not in the layout, so it was not turned.");
            made = LayoutFromSchematic.Run(schematicPath, connectParts: true, emSetup: false, d.Place);
        }
        if (made.Refusal is { } why) { notes.Add($"Update Layout from Schematic: {why}"); return notes; }
        written.Add(made.LayoutPath);
        notes.AddRange(made.Lines.Where(l => l.Severity == SchematicLayoutPlanner.ReportSeverity.Warning)
                                 .Select(l => l.InstanceName is { Length: > 0 } who ? $"{who}: {l.Text}" : l.Text));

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
                else if (PackageView3d.Seat(c3d, made.LayoutPath, path, d.PadPorts, notes) is { } unseated) notes.Add(unseated);
                if (d.Em is { } em) c3d.Setups = [.. c3d.Setups.Select(s => Joined(s, em))];
                written.Add(CellCreate.WriteThreeDView(cellDir, name, c3d));
                notes.AddRange(view.PortsLeftOut.Select(p => $"3D view: port left out, {p}."));
            }
        }
        return notes;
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
    private static List<string> Only(string clayPath, HashSet<string> parts, LayoutView? artwork, Func<LayoutInstance, LayoutView, double> pose)
    {
        var layout = LayoutPersistence.LoadFromFile(clayPath);
        var missing = parts.Where(k => layout.Instances.All(i => i.SchematicId != k)).ToList();
        if (missing.Count == parts.Count) return missing;
        // a new layout with these parts alone, not one the others were deleted from
        var fresh = new LayoutView { TechRef = layout.TechRef, DbuPerMicron = layout.DbuPerMicron, DisplayUnit = layout.DisplayUnit, SnapDbu = layout.SnapDbu, AngleMode = layout.AngleMode };
        if (artwork is not null) fresh.Shapes.AddRange(artwork.Shapes);
        foreach (var (cell, of) in layout.PCellSnapshots) fresh.PCellSnapshots[cell] = of;
        fresh.Instances.AddRange(layout.Instances.Where(i => i.SchematicId is { } id && parts.Contains(id)));
        foreach (var inst in fresh.Instances)
        {
            inst.RotationDegrees = LayoutAngle.Normalize(pose(inst, fresh));
            // a pose in the layout's frame is of the part as it is; Update Layout may have mirrored it to follow the drawing
            if (artwork is not null) inst.MirrorX = false;
            if (inst.OrientationLink is { } link) inst.OrientationLink = link with { LayoutDeg = inst.RotationDegrees, LayoutMirror = inst.MirrorX };
        }
        LayoutPersistence.SaveToFile(clayPath, fresh);
        return missing;
    }

    /// <summary>A foot drawn higher than this over the flange was drawn on a part.</summary>
    private const long DrawnOnPartNm = 10_000;

    /// <summary>
    /// The wBond's wires, drawn in <paramref name="package"/>'s frame (x, y in nm from the body's centre), carried onto the
    /// layout with the package's placement, each foot stood on what is under it there (a lead's bond spot, a die or a
    /// capacitor placed inside, <see cref="PackageBonds.SeatAt"/>) and the loop kept as high above the higher foot as it
    /// was drawn. Each array's plane is the package's pad. False, with a note, when the package is not in the layout.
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
                array.Wires[i] = wire;
            }
            if (bonds.PlaneOf(array, dbu) is { } plane) array.PlaneZNm = plane.ZNm;
        }
        if (off > 0) notes.Add(string.Create(CultureInfo.InvariantCulture, $"{off} wire feet stand on nothing in {package}: left at the height drawn."));
        if (sunk > 0) notes.Add(string.Create(CultureInfo.InvariantCulture, $"{sunk} wire feet drawn on a part land on the flange of {package}: the part has no metal there."));
        WBondIo.WriteFile(wBondPath, design);
        return true;
    }
}
