// VPD-6 — a 3D picture's objects as a 3D view again. They become a 3D clipboard fragment, so names, resolution and materials are
// settled by the 3D editor's own paste (C3dFragment) whether they go into a view that is open or into a new cell.

using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.ThreeD;
using CircuitRF.Engine.Em3d;

namespace CircuitRF.Design.PictureData;

public static class PictureThreeDImport
{
    /// <summary>Writes <paramref name="drawing"/> under <paramref name="parentDir"/> as the 3D view of a new cell, named
    /// <paramref name="name"/> or, when that is taken, with _2, _3 … after it.</summary>
    public static PictureImportResult Import(PictureDrawing drawing, string parentDir, string name, Technology? tech, string? workspaceRootDir)
    {
        var (fragment, notes, warnings) = ToFragment(drawing, tech);
        string cellName = PictureLayoutImport.NewNames([name], parentDir)[0];
        string cellDir = CellCreate.Create(parentDir, cellName, CellViews.None).CellDir;

        var doc = CellCreate.NewThreeDView(cellDir, tech);
        doc.DbuPerMicron = drawing.DbuPerMicron;
        if (Enum.TryParse<LayoutUnit>(drawing.DisplayUnit, out var unit)) doc.DisplayUnit = unit;
        string path = CellCreate.WriteThreeDView(cellDir, cellName, doc);
        var context = new C3dPasteContext(path, workspaceRootDir, C3dCell.Of(path), null);
        var pasted = C3dFragment.Apply(doc, tech, context, fragment, C3dFragment.Plan(doc, tech, context, fragment).Defaults());
        C3dPersistence.SaveToFile(path, doc);
        return new(cellDir, path, [cellDir], [], notes, warnings) { MaterialsToAdd = pasted.MaterialsToCreate };
    }

    /// <summary><paramref name="drawing"/>'s objects as what Copy in a 3D view puts on the clipboard.</summary>
    /// <param name="tech">The technology they are going to. A material it has is its own, and one with other values is said.</param>
    public static (C3dFragment.Payload Fragment, IReadOnlyList<string> Notes, IReadOnlyList<string> Warnings) ToFragment(PictureDrawing drawing, Technology? tech)
    {
        var notes = new List<string>();
        var warnings = new List<string>();
        var content = new C3dDocument { DbuPerMicron = drawing.DbuPerMicron };
        double per = C3dLowering.Metres(1, drawing.DbuPerMicron);
        int rounded = 0, faceted = 0, wires = 0, angled = 0;
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var record in drawing.Objects)
        {
            C3dObject? made = record.Type == "sheet" ? SheetOf(record, per, ref rounded) : C3dHierarchy.FromSolid(SolidOf(record), per, ref rounded, ref faceted);
            if (made is null) { angled++; continue; }
            if (record.Type == "wire") wires++;
            made.Name = NameOf(record.Name, used);
            made.Material = record.Material;
            content.Objects.Add(made);
        }

        var missing = new List<TechMaterial>();
        foreach (var m in drawing.Materials)
        {
            var values = new Em3dMaterial(m.Name, m.Epsr, m.EpsrTensor, m.TanD, m.Mur, m.SigmaSm);
            if (tech?.FindMaterial(m.Name) is not { } here) missing.Add(C3dHierarchy.MaterialOf(m.Name, values));
            else if (C3dElaborator.MaterialValues(here, EmSetup.DefaultOperatingTempC) is var mine && !C3dHierarchy.SameValues(mine, values))
                notes.Add($"The material '{m.Name}' is this technology's: {C3dHierarchy.Describe(mine)}. The picture's is {C3dHierarchy.Describe(values)}.");
        }

        if (wires > 0) notes.Add($"{wires} bond wire(s) came back as solids.");
        if (faceted > wires) notes.Add($"{faceted - wires} curved solid(s) came back with flat facets.");
        if (rounded > 0) notes.Add($"{rounded} coordinate(s) were rounded to the 3D view's grid.");
        if (angled > 0) warnings.Add($"{angled} sheet(s) left out: they lie in none of the drawing planes.");
        if (drawing.CurvedSheetsLeftOut > 0) warnings.Add($"{drawing.CurvedSheetsLeftOut} curved sheet(s) in the drawing were not in the picture's data.");
        if (drawing.PortsLeftOut > 0) warnings.Add($"{drawing.PortsLeftOut} port(s) are not in the picture's data: draw them again.");
        return (new()
        {
            Marker = C3dFragment.Marker, DbuPerMicron = drawing.DbuPerMicron, Content = C3dPersistence.Serialize(content),
            Materials = missing.Count > 0 ? MaterialLibraryPersistence.Serialize(missing) : null,
        }, notes, warnings);
    }

    /// <summary>A legal object name nothing in <paramref name="used"/> has. One inside a placed cell is written U1/pad.</summary>
    private static string NameOf(string name, HashSet<string> used)
    {
        string legal = name.Replace("/", "_").Replace("[", "_").Replace("]", "").Replace(",", "_").Trim();
        if (NameValidator.Validate(legal) is not null) legal = "object";
        string candidate = legal;
        for (int n = 2; !used.Add(candidate); n++) candidate = $"{legal}_{n}";
        return candidate;
    }

    // ── records back to primitives: ThreeDPictureData's Of the other way ──────

    private static Point3 P(double[] um, int at = 0) => new(um[at] * 1e-6, um[at + 1] * 1e-6, um[at + 2] * 1e-6);
    private static Point3 Direction(double[] v) => new(v[0], v[1], v[2]);
    private static List<Point3> Points(double[] xyz) => [.. Enumerable.Range(0, xyz.Length / 3).Select(i => P(xyz, 3 * i))];
    private static List<Point2> Flat(double[] xy) => [.. Enumerable.Range(0, xy.Length / 2).Select(i => new Point2(xy[2 * i] * 1e-6, xy[2 * i + 1] * 1e-6))];

    private static Em3dSolid SolidOf(PictureObject r)
    {
        double M(double? um) => um!.Value * 1e-6;
        Em3dPrimitive p = r.Type switch
        {
            "box"        => new Em3dBox(P(r.Min!), P(r.Max!)),
            "prism"      => new Em3dExtrudedPolygon(Flat(r.Xy!), [.. (r.Holes ?? []).Select(h => (IReadOnlyList<Point2>)Flat(h))], M(r.Z0), M(r.Z1)),
            "cylinder"   => new Em3dCylinder(P(r.From!), P(r.To!), M(r.Radius)),
            "sphere"     => r.Z0 is null ? new Em3dSphere(P(r.Center!), M(r.Radius)) : new Em3dTruncatedSphere(P(r.Center!), M(r.Radius), M(r.Z0), M(r.Z1)),
            "ellipsoid"  => new Em3dEllipsoid(P(r.Center!), M(r.SemiAxes![0]), M(r.SemiAxes[1]), M(r.SemiAxes[2]), Direction(r.U!), Direction(r.V!)),
            "wire"       => new Em3dSweep(Points(r.Xyz!), PictureLayoutImport.Word<Em3dSection>(r.CrossSection), M(r.Diameter),
                                          [.. r.Rings!.Select(ring => (IReadOnlyList<Point3>)Points(ring))]),
            "polyhedron" => new Em3dPolyhedron(Points(r.Xyz!), [.. r.Faces!.Select((f, i) => new Em3dFace(f[0], [.. f.Skip(1)], $"face{i}"))]),
            "mesh"       => new Em3dPolyhedron(Points(r.Xyz!), [.. r.Triangles!.Chunk(3).Select((t, i) => new Em3dFace(t, [], $"t{i}"))]),
            _            => throw new InvalidDataException($"'{r.Type}' is not a solid."),   // PictureDataReader lets none through
        };
        return new(r.Name, r.Material, PictureLayoutImport.Word<Em3dRole>(r.Role), p, 0);
    }

    /// <summary>The sheet, in the drawing plane its points lie in; null when they lie in none.</summary>
    private static C3dSheet? SheetOf(PictureObject r, double per, ref int rounded)
    {
        double[][] rings = [r.Xyz!, .. r.Holes ?? []];
        // The plane's normal axis: the one along which nothing varies, and the two in the plane in its frame's order.
        foreach (var (n, u, v) in new[] { (2, 0, 1), (1, 0, 2), (0, 1, 2) })
        {
            double at = r.Xyz![n];
            if (rings.Any(ring => Enumerable.Range(0, ring.Length / 3).Any(i => Math.Abs(ring[3 * i + n] - at) > 2e-6))) continue;
            List<Point2> Ring(double[] xyz) => [.. Enumerable.Range(0, xyz.Length / 3).Select(i => new Point2(xyz[3 * i + u] * 1e-6, xyz[3 * i + v] * 1e-6))];
            static Point3 Axis(int k) => new(k == 0 ? 1 : 0, k == 1 ? 1 : 0, k == 2 ? 1 : 0);
            double m = at * 1e-6;
            var sheet = new Em3dSheet(r.Name, r.Material, Ring(r.Xyz), [.. (r.Holes ?? []).Select(h => (IReadOnlyList<Point2>)Ring(h))],
                                      n == 2 ? m : 0, (r.Thickness ?? 0) * 1e-6, 0)
            {
                Frame = n == 2 ? null : new Em3dPlaneFrame(n == 1 ? new(0, m, 0) : new(m, 0, 0), Axis(u), Axis(v)),
            };
            return C3dHierarchy.FromSheet(sheet, per, ref rounded);
        }
        return null;
    }
}
