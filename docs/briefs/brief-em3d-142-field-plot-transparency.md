# Brief 142 — A field plot has no transparency of its own

**Tag:** `R-em3d142-n`
**Area:** `src/Design/ThreeD/C3dFieldPlots.cs` (`C3dFieldPlot`), `src/Render/Scene3D/Fields/FieldView.cs` (`FieldUniforms`),
`src/Render/Scene3D/Scene3DFramePlan.cs` (the field draws at ~604 and ~842, `IsDrawn`/`FieldShowsThrough` at ~253),
`src/Ui/Viewer3D/Shaders/scene.wgsl` (`fs_field`, `field_alpha`, struct `FB`) and its generated `.metal`/`.hlsl`/`.spv`,
`src/Ui/Viewer3D/Viewer3DViewModel.Plot.cs` (the layer blocks, ~494; `FieldCovered`, ~350),
`src/Render/Scene3D/Look/RealisticPicture.cs` (the CPU `fs_field`, ~696), `src/Ui/ThreeD/C3dPropertiesViewModel.FieldPlot.cs`
and the field plot's page in `src/Ui/Views/ThreeD/C3dPropertiesView.axaml` (~700).
Findings go in `src/Ui/Viewer3D/RESOLVED.md` (rendering) and `src/Ui/RESOLVED.md` (the panel).

## The gap

A field plot is drawn opaque, and the surfaces it paints are not drawn at all (`FieldCovered`), so nothing behind or under a
temperature or E-field plot can be seen. An object has a Transparency (0–95 %, a slider in Properties, saved in the `.c3d`,
previewed live while dragging). A face image has its own. A field plot has none. A field test asked for exactly that: to see
through a plot a little, at the user's discretion.

The only see-through field today is the realistic view's: its Look has one **Field opacity** for every plot
(`RealisticLook.FieldOpacity`, drawn through `Scene3DPipeline.FieldBlend`, alpha from the Look block's `lk1.w` in
`field_alpha()`). It is one value for all plots, and the editing view never reads it.

## What already exists to build on

- **One shader source.** `scene.wgsl` is the only hand-written shader. `tools/ShaderGen` (naga, see its README) generates
  `scene.metal`, `scene.hlsl` and `scene.spv` from it, each stamped with the WGSL's hash, and
  `Viewer3DFrameGateTests` fails when a generated file is stale. A shader change is one edit and one `shadergen` run, and it
  compiles for all three back ends on this machine; only Metal can be *drawn* here.
- **A blended field pass.** `Scene3DPipeline.FieldBlend` (src-alpha, 1 − src-alpha; depth tested, depth written) and the
  realistic view's handling of `FieldShowsThrough` (covered surfaces drawn, the field tied over them by
  `Scene3DDepthTie.Field`).
- **The panel pattern.** `C3dPropertiesViewModel.FaceImages.cs` with `C3dEditorViewModel.FaceImages.cs`: the slider previews
  without writing (`PreviewFaceImageTransparency`), release writes one undo entry, the box takes an exact percent
  (`C3dTransparency.InRange`/`OutOfRange`), **Default** clears it.
- **A cheap redraw.** A field plot's colours are a uniform block per drawn plot (`FieldUniforms`, up to
  `FieldUniforms.MaxLayers` = 4); a phase step rewrites the block and never the geometry (`FieldGeometryBuilds` stays put,
  `FieldRevalues` counts).

## Decisions made

**D1. Per plot, saved, in the plot's record.** `C3dFieldPlot.Transparency`, an `int?` percent, null and omitted when 0, the
same range as an object's (`C3dTransparency.Max`). It is display state: `SerializeForRun` already drops the field plots, so it
never makes a result stale.

**D2. The alpha rides the plot's own uniform block.** `FB` gains one `vec4` (x = the plot's alpha, the rest reserved), so
`FieldUniforms.Floats` becomes 12 + 4·MaxStops and every offset after `FieldAt` moves with it (they are derived from the
constants already). `field_alpha()` takes the layer and returns the plot's alpha times the Look's
(`(1 − plot) · (1 − lk1.w)`): the realistic view's Field opacity still applies, on top.

**D3. See-through is decided per frame, from what is drawn.** When any drawn plot is below full opacity, the frame draws the
field through `FieldBlend` and draws the covered surfaces, exactly as the realistic view does when its Look blends
(`FieldShowsThrough` becomes "realistic and the Look blends, or any drawn plot is translucent"). At 0 % on every plot nothing
changes: same pipeline, same hidden surfaces, identical pixels.

**D4. A drag rewrites the uniform only.** Previewing a transparency must not cut, gather or re-tessellate anything.

## Requirements

- **R-em3d142-1 The record.** `C3dFieldPlot.Transparency` (D1), read and written by `C3dPersistence`, documented in
  `docs/design/c3d-format.md`'s field plot table and `reference 3d-view`. A value outside 0–`C3dTransparency.Max` is refused by
  `check` with `C3dTransparency.OutOfRange`'s sentence, never clamped silently.
- **R-em3d142-2 The uniform and the shader.** D2 in `FieldUniforms.Write` (one more argument, the alpha), the WGSL `FB`
  struct and `field_alpha(layer)`, then `shadergen` for all three outputs. `Viewer3DFrameGateTests`' hash check passes.
- **R-em3d142-3 The frame.** D3 in `Scene3DFramePlan`: the editing view's field draw (~604) picks `FieldBlend` when its plot is
  translucent, and `IsDrawn` keeps the covered surfaces when any drawn plot is. Blended plots draw after every opaque draw
  and in the existing layer order (the focused plot last).
- **R-em3d142-4 The CPU picture.** `RealisticPicture`'s `fs_field` applies the same per-layer alpha, so `circuitrf render
  --field`, UiSnapshot and every headless picture show what the GPU shows. This is also how the result is checked for the two
  back ends that cannot be drawn on this machine.
- **R-em3d142-5 The panel.** A **Transparency** row on the field plot's page, after its colour-range rows: slider, box and
  **Default**, exactly as the face image's (`FaceImageTransparency*`), and the same keys on the slider (release, capture lost,
  key up) commit it. Dragging previews through the uniform alone (D4); release writes one undo entry through the plot's
  existing records edit (`ChangePlots`). A preview whose plot is no longer shown ends without writing.
- **R-em3d142-6 Everywhere a plot is listed.** The plot's tree row tooltip and `explain` on a `.c3d` state a non-zero
  transparency. Nothing else about the plot changes: its range, legend and percentile read the values, not the colours.
- **R-em3d142-7 Docs.** The field plot paragraph of `docs/user/src/reference/drawing-in-3d.md` (and `em-3d.md`'s view section,
  if it lists a plot's properties) gains the row, in the same few words as an object's Transparency. Regenerate the edited
  page.

## Gates

1. **Round trip.** A plot at 40 % saves, reopens at 40 %; 0 is omitted from the file; 96 is refused by `check`.
2. **Nothing moves at 0 %.** With every plot opaque, the frame plan's draw list and the CPU picture are byte-identical to
   before the change (a field on a die, temperature on all faces).
3. **It shows through.** A temperature plot on all faces at 50 % over an object of one known colour: the CPU picture's pixel
   there is the blend of the field colour and the object's, within the rasteriser's rounding; at 0 % it is the field colour.
4. **Per plot.** Two plots drawn, one at 0 % and one at 60 %: only the second blends, and the covered surfaces are drawn.
5. **A drag is a uniform.** Dragging the slider through ten values builds no field geometry (`FieldGeometryBuilds` unchanged,
   no `FieldRevalues` either) and writes nothing; release writes one undo entry; undo restores the old value.
6. **The realistic view multiplies.** Look Field opacity 50 % and a plot at 50 %: alpha 0.25 in the CPU picture.
7. **Shaders current.** `shadergen --check` exits 0; the Metal back end draws a translucent plot (UiSnapshot `--c3d`, looked
   at). D3D11 and Vulkan are compiled, not drawn: say so in the completion note, and list the one check to run on each VM
   before release (open a `.c3d` with a plot at 50 % and look).

## Out of scope

- Transparency per face of a plot, or a transparency that varies with the value (an alpha ramp).
- Raising `C3dTransparency.Max` to 100.
- The Data Display's plots.
