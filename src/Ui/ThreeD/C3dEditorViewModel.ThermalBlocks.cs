// brief-em3d-76 — the editor's side of effective blocks and symmetry planes. A block is a thermal place like a mesh region
// (drawn with the same box gesture, listed, edited in Properties, deleted) that is made DISABLED; its row says what enabling
// it would replace and the tensor it would carry, computed by the lowering a run does. A symmetry plane is declared on the
// face the modelled half was cut on (right-click it ▸ Symmetry Plane), which must lie on the model's own extent.

using System.Globalization;
using CircuitRF.Design.Thermal;
using CircuitRF.Design.ThreeD;
using CircuitRF.Engine.Em3d;
using CircuitRF.Render.Scene3D;
using CircuitRF.Render.Scene3D.Edit;

namespace CircuitRF.Ui.ThreeD;

public sealed partial class C3dEditorViewModel
{
    /// <summary>A symmetry plane's tree row is named this, then its axis.</summary>
    public const string SymmetryRowPrefix = "symmetry:";

    private static string SymmetryRowName(C3dAxis axis) => SymmetryRowPrefix + axis;

    /// <summary>R-em3d76-2 — what block <paramref name="b"/> replaces and carries when enabled, or why it cannot.</summary>
    public string EffectiveBlockSummary(C3dEffectiveBlock b)
    {
        if (Elaboration is not { Ok: true, Technology: { } tech } e) return "The model does not elaborate, so the block cannot be measured.";
        var low = ThermalEffectiveBlocks.Lower(Document, e, b, tech, int.MaxValue, out string? why);
        if (low is null) return why!;
        int partly = ThermalEffectiveBlocks.ViasReachingOut(Document, e, [b], new HashSet<string>(low.Removed, StringComparer.Ordinal)).Count;
        return $"k_xy {G(low.Mixture.KXy)}, k_z {G(low.Mixture.KZ)} W/(m·K) over {low.Vias} via(s), replacing {low.Removed.Count} solid(s)" +
               (b.Enabled ? "" : " — when enabled") +
               (partly > 0 ? $"; {partly} via(s) run past its top or bottom and stay meshed (Fit Height to Vias)" : "");
        static string G(double v) => v.ToString("G4", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Sets block <paramref name="name"/>'s height to hold whole every via under it (<see cref="ThermalEffectiveBlocks.ViaHeight"/>),
    /// keeping its footprint: one undo entry. A block replaces a via only when it holds the whole via. Null, or why not.
    /// </summary>
    public string? FitEffectiveBlockToVias(string name)
    {
        if (Document.EffectiveBlocks.FirstOrDefault(x => x.Name == name) is not { } b) return $"This 3D view has no effective block named '{name}'.";
        if (Elaboration is not { Ok: true } e) return "The model does not elaborate, so the vias under the block cannot be found.";
        if (ThermalEffectiveBlocks.ViaHeight(Document, e, b, out string? why) is not { } fit) return why;
        if (fit.MinZ == b.Min.Z && fit.SizeZ == b.Size.Z) { StatusMessage = $"Effective block '{name}' already holds the vias under it whole."; return null; }
        return EditNames($"Fit {name} to its vias", (doc, _) =>
        {
            if (doc.EffectiveBlocks.FirstOrDefault(x => x.Name == name) is not { } copy) return $"This 3D view has no effective block named '{name}'.";
            foreach (var (path, value) in new[] { ("Min[2]", fit.MinZ), ("Size[2]", fit.SizeZ) })
            {
                if (C3dBindings.Find(copy, path) is not { } f) return $"'{name}' has no {path}.";
                C3dBindings.SetExpr(f.Owner, f.Spec, f.Component, null);     // a bound height gives way to the fitted one
                C3dBindings.SetNumber(f.Owner, f.Spec, f.Component, value);
            }
            return null;
        });
    }

    /// <summary>
    /// Close Gaps Between Blocks — every enabled block's sides moved out to meet a neighbouring block or the board's edge when
    /// they stop short of it by up to a millimetre (<see cref="ThermalEffectiveBlocks.ClosedGaps"/>): one undo entry. Null, or why
    /// not.
    /// </summary>
    public string? CloseEffectiveBlockGaps()
    {
        if (Elaboration is not { Ok: true } e) return "The model does not elaborate, so the board under the blocks cannot be found.";
        var moves = ThermalEffectiveBlocks.ClosedGaps(Document, e);
        if (moves.Count == 0)
        {
            StatusMessage = "No enabled effective block stops short of another or of the board's edge by 1 mm or less.";
            return null;
        }
        string? refusal = EditNames(moves.Count == 1 ? $"Close gaps of {moves[0].Name}" : $"Close gaps between {moves.Count} blocks", (doc, _) =>
        {
            foreach (var m in moves)
            {
                if (doc.EffectiveBlocks.FirstOrDefault(x => x.Name == m.Name) is not { } copy) return $"This 3D view has no effective block named '{m.Name}'.";
                foreach (var (path, value) in new[] { ("Min[0]", m.Min.X), ("Min[1]", m.Min.Y), ("Size[0]", m.Size.X), ("Size[1]", m.Size.Y) })
                {
                    if (C3dBindings.Find(copy, path) is not { } f) return $"'{m.Name}' has no {path}.";
                    C3dBindings.SetExpr(f.Owner, f.Spec, f.Component, null);     // a bound side gives way to the closed one
                    C3dBindings.SetNumber(f.Owner, f.Spec, f.Component, value);
                }
            }
            return null;
        });
        if (refusal is null)
            StatusMessage = $"Closed the gaps of {string.Join(", ", moves.Select(m => $"'{m.Name}'"))}; the largest side moved " +
                            $"{(moves.Max(m => m.LargestM) * 1e6).ToString("G4", CultureInfo.InvariantCulture)} µm.";
        return refusal;
    }

    /// <summary>
    /// R-em3d76-4a — the symmetry plane face <paramref name="face"/> of scene object <paramref name="id"/> would declare: its
    /// normal axis and coordinate, when the face is flat, axis-aligned and on the model's extent; else null with why.
    /// </summary>
    public (C3dSymmetryPlane? Plane, string? Why) SymmetryOfFace(uint id, int face)
    {
        if (Viewer.Scene.Object(id) is not { } o || face < 0) return (null, "There is no face under the cursor.");
        var (_, normal) = Scene3DFaces.AreaAndNormal(Viewer.Scene, o.Id, face);
        if (normal is not { } n) return (null, "A symmetry plane is flat: this face is curved.");
        int axis = Math.Abs(n.X) > 0.999f ? 0 : Math.Abs(n.Y) > 0.999f ? 1 : Math.Abs(n.Z) > 0.999f ? 2 : -1;
        if (axis < 0) return (null, "A symmetry plane is normal to x, y or z: this face is oblique.");
        var tris = Scene3DFaces.Triangles(Viewer.Scene, o.Id, face);
        if (tris.Count == 0) return (null, "The face has no triangles.");
        var p = Viewer.Scene.ToWorld(tris[0].A);
        double at = axis switch { 0 => p.X, 1 => p.Y, _ => p.Z };
        if (Elaboration is not { Ok: true } e || C3dThermal.SymmetryExtent(e) is null) return (null, "The model does not elaborate.");
        // brief-em3d-90 — the one rule (src/Design), which check and the Inspector's At field ask too
        if (C3dThermal.SymmetryPlaneRefusal(e, (C3dAxis)axis, at, Document.DbuPerMicron, out double end) is { } why) return (null, why);
        long dbu = (long)Math.Round(end / C3dLowering.Metres(1, Document.DbuPerMicron), MidpointRounding.AwayFromZero);
        return (new C3dSymmetryPlane { Axis = (C3dAxis)axis, At = dbu }, null);
    }

    /// <summary>
    /// brief-em3d-90 R-em3d90-4 — the Inspector's At: the plane normal to <paramref name="axis"/> moved to <paramref name="text"/>
    /// (a length in the display unit, or an expression bound to it), as ONE undo entry. A value off the model's extent is
    /// refused with the rule's own sentence (C3dThermal.SymmetryPlaneRefusal), and the document is left as it was.
    /// </summary>
    public string? SetSymmetryPlaneAt(C3dAxis axis, string text)
    {
        text = text.Trim();
        if (text.Length == 0) return "Type a length or an expression.";
        if (Elaboration is not { Ok: true } e) return "The model does not elaborate, so the plane cannot be checked against its extent.";
        string name = SymmetryItemName(axis);
        return EditNames($"Symmetry plane {axis} at {text}", (doc, _) =>
        {
            if (doc.SymmetryPlanes.FirstOrDefault(p => p.Axis == axis) is not { } plane) return $"There is no symmetry plane normal to {axis}.";
            if (WriteField(doc, plane, name, nameof(C3dSymmetryPlane.At), text, "At") is { } why) return why;
            var res = C3dResolver.Resolve(doc, Cell);
            if (res.FieldErrors.FirstOrDefault(x => x.Item == name) is { } err) return err.Message;
            return C3dThermal.SymmetryPlaneRefusal(e, axis, plane.At * C3dLowering.Metres(1, doc.DbuPerMicron), doc.DbuPerMicron, out double _unused);
        });
    }

    /// <summary>The name a symmetry plane's fields resolve under (C3dBindings.ItemsOf): <c>symmetry X</c>.</summary>
    public static string SymmetryItemName(C3dAxis axis) => $"symmetry {axis}";

    /// <summary>Declares the symmetry plane on a face, or removes it when that plane is already declared. One undo entry.</summary>
    public string? ToggleSymmetryPlane(uint id, int face)
    {
        var (plane, why) = SymmetryOfFace(id, face);
        if (plane is null) return why;
        if (Document.SymmetryPlanes.Any(p => p.Axis == plane.Axis && p.At == plane.At)) { ClearSymmetryPlane(plane.Axis); return null; }
        ChangeRecords($"Symmetry plane {plane.Axis}", d =>
        {
            d.SymmetryPlanes.RemoveAll(p => p.Axis == plane.Axis);
            d.SymmetryPlanes.Add(plane);
        });
        StatusMessage = $"Symmetry plane {plane.Axis}: the modelled part is 1/{1 << Document.SymmetryPlanes.Count} of the device. Its face stays " +
                        "insulated; give sources the modelled part's power, and multiply by SymmetryFactor in a measure for the whole device.";
        return null;
    }

    /// <summary>Removes the symmetry plane normal to <paramref name="axis"/>. One undo entry.</summary>
    public void ClearSymmetryPlane(C3dAxis axis)
        => ChangeRecords($"Remove the symmetry plane {axis}", d => d.SymmetryPlanes.RemoveAll(p => p.Axis == axis));
}
