using System.Globalization;
using System.Text.Json.Nodes;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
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
/// <param name="Ports3d">What feeds that view where the board lines end (<see cref="PackageView3d"/>), or null for a port sheet under each line.</param>
public sealed record PlacedDerive(IReadOnlyList<PackagePlacement.Request> Place, string? WiresIn, bool View3d, Em3dPortKind? Ports3d = null)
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
        if (o["ports3d"] is { } kind)
        {
            ports = kind is JsonValue kv && kv.TryGetValue<string>(out var said) ? said switch { "wave" => Em3dPortKind.Wave, "wall" => Em3dPortKind.Wall, _ => null } : null;
            if (ports is null) { problem = "derive.ports3d is \"wave\" or \"wall\"."; return null; }
        }
        return new PlacedDerive(place, wires, view3d, ports);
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
        var made = LayoutFromSchematic.Run(schematicPath, connectParts: true, emSetup: false, d.Place);
        if (made.Refusal is { } why) { notes.Add($"Update Layout from Schematic: {why}"); return notes; }
        written.Add(made.LayoutPath);
        notes.AddRange(made.Lines.Where(l => l.Severity == SchematicLayoutPlanner.ReportSeverity.Warning)
                                 .Select(l => l.InstanceName is { Length: > 0 } who ? $"{who}: {l.Text}" : l.Text));

        if (d.Ports3d is not null && d.WiresIn is { } fed)
        {
            // the board ends where its lines do, so their ports can stand on the air box; the ground is poured again to that edge
            if (PackageView3d.EndBoardAtLines(made.LayoutPath, fed) is { } no) { notes.Add(no); d = d with { Ports3d = null }; }
            else made = LayoutFromSchematic.Run(schematicPath, connectParts: true, emSetup: false, d.Place);
            if (made.Refusal is { } again) { notes.Add($"Update Layout from Schematic: {again}"); return notes; }
        }

        if (d.WiresIn is { } package)
        {
            if (made.WBondPath is not { } wb) notes.Add($"No wires to carry into {package}'s frame: the schematic has no wBond.");
            else if (CarryWires(made.LayoutPath, wb, package, notes))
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
                written.Add(CellCreate.WriteThreeDView(cellDir, name, c3d));
                notes.AddRange(view.PortsLeftOut.Select(p => $"3D view: port left out, {p}."));
            }
        }
        return notes;
    }

    /// <summary>A foot drawn higher than this over the flange was drawn on a part.</summary>
    private const long DrawnOnPartNm = 10_000;

    /// <summary>
    /// The wBond's wires, drawn in <paramref name="package"/>'s frame (x, y in nm from the body's centre), carried onto the
    /// layout with the package's placement, each foot stood on what is under it there (a lead's bond spot, a die or a
    /// capacitor placed inside, <see cref="PackageBonds.SeatAt"/>) and the loop kept as high above the higher foot as it
    /// was drawn. Each array's plane is the package's pad. False, with a note, when the package is not in the layout.
    /// </summary>
    public static bool CarryWires(string clayPath, string wBondPath, string package, List<string> notes)
    {
        var layout = LayoutPersistence.LoadFromFile(clayPath);
        var (tech, _) = TechnologyResolver.ResolveForDocument(layout.TechRef, clayPath, WorkspaceRootFinder.FindAncestorCws(Path.GetDirectoryName(clayPath)!), new TechnologyCache());
        var pkg = PlacedPackages.Of(layout, clayPath, tech.Tech)
            .FirstOrDefault(p => p.Placement.SchematicId == package || p.Placement.RefDes == package || p.Path == package);
        if (pkg is null) { notes.Add($"The wires are drawn in {package}'s frame, and the layout places no {package}."); return false; }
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
                    var (x, y) = pkg.At(p.X / 1e6m, p.Y / 1e6m, dbu);
                    long xd = (long)Math.Round(x), yd = (long)Math.Round(y);
                    long z = bonds.SeatAt(xd, yd) is { } seat ? seat.TopNm : p.Z;
                    if (bonds.SeatAt(xd, yd) is null) off++;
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
