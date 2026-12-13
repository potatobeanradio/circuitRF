# EM3D-144 — Field plots and the mesh in the 3D view's vector picture

**Status (2026-12-13): done, R-em3d144-1…8.** Spike S-em3d144-7: **go** — parts clipped open to the kept side, as the view cuts; a ClipPlane plot and the mesh are not cut, as the view draws them. Gate 6: 100,352 field triangles → 32 bands, 41 paths, **1.02 MB** SVG, 0.8 s. Findings: `src/Render/RESOLVED.md`.

Read:
- `src/Render/Scene3D/Export/GltfExport.cs`, `Field()`: how a drawn field is cut into triangles until no edge spans more
  than `FieldSpan` (1/16) of the colour range, at most `FieldLevels` (4) levels, and coloured by its place in the range
  (`FieldColorScale.Position`, `FieldQuantity.Evaluate`, `ColorMap3D.For`). Its header explains why the value, not two
  colours, is what gets interpolated.
- `src/Ui/Viewer3D/Viewer3DViewModel.Gltf.cs`, `GltfFields()`: which layers are offered (Surfaces and Faces plots; a
  ClipPlane plot is not) and what each carries.
- `src/Render/Renderers/Em3dOutline.cs`: the outline, and its hidden-edge test. Each edge is sampled against every
  projected triangle in a 2D bucket grid. A point is hidden when it projects inside a triangle (boundary included)
  that is nearer by more than a part in ten million of the model. Also `Em3dOutlineOptions` (`Hidden`, `NonOccluding`,
  `TriangleBudget`) and `Em3dProjection` (orthographic, or perspective with `Eye` and `Focal`).
- `src/Render/Renderers/Em3dDrawingExport.cs` (`Picture`, `OutlineOptions`, `Em3dVectorPicture`) and
  `Em3dDrawing.cs` (`DrawPicture`): how a picture is built and painted.
- `src/Render/Renderers/Em3dSectionScene.cs`: `Em3dScene` and its parts.
- `src/Ui/Views/Viewer3D/Viewer3DVectorExport.cs`: `Picture`, used by Copy as Vector, Export as Vector… and Copy
  Window's *Lines* (`src/Ui/Capture/WindowCapture.cs`, `LinesOf`, which notes today that field plots are left out).
- `src/Render/Scene3D/Fields/FieldView.cs` and `FieldPlotResolver.cs`: a plot's `Transparency` (brief-em3d-142), and
  `unclipped`, which keeps a ClipPlane plot's slice from being cut by the view's own section plane.
- `src/Render/Scene3D/MeshOverlay.cs`: the mesh as the view draws it. It has two parts: `BoundaryWireframe` (the
  boundary triangles' edges, one colour per physical group, each shared edge once) and `Section` (where the clip plane
  cuts the tetrahedra, one segment per face crossed).
- `src/Ui/Viewer3D/Viewer3DViewModel.cs`: `ToolbarClip` and the solids' cut. The vector picture ignores the view's
  section plane today: with the plane on, *Lines* draws the whole model while the view shows it cut.

## Why

The 3D view's vector picture (Copy as Vector, Export as Vector…, and Copy Window with 3D views set to *Lines*) draws the
model's edges with hidden edges removed, and leaves every field plot out. A picture of a solved model for a report
therefore has to be a bitmap whenever the field is the point of it. The glTF export already writes the same surface
plots as geometry, coloured exactly as the view colours them, so the field data and the colouring exist; a flat
vector picture needs two things a 3D file does not. A glTF viewer hides what lies behind with its own depth buffer, and
an SVG has none, so the picture must work out which parts of the field are hidden. A field is also too many triangles
to write one by one: the file would run to megabytes, and viewers show hairline seams between flat triangles that
share an edge.

## What to build

Surface field plots (Surfaces and Faces, the ones `GltfFields()` offers) drawn in the vector picture as filled colour
bands, under the outline's lines, hidden where the model hides them (R-em3d144-1 to -5). Then the mesh's boundary
wireframe as lines (R-em3d144-6). Last, behind a spike, the view's section plane, ClipPlane plots and the mesh's section
edges (S-em3d144-7, R-em3d144-8). Every caller of `Viewer3DVectorExport.Picture` gets all of it: Copy as Vector, Export
as Vector…, and Copy Window's *Lines*.

### R-em3d144-1: one subdivision, shared with glTF

- Move the subdivision out of `GltfExport.Field()` into a function in `src/Render/Scene3D/Fields/` that both callers
  use. It takes a field's triangles, quantity, scale and phase, plus the span and level limits, and yields each final
  triangle's corners as positions and their places in the range (0-1, clamped as the view clamps).
- glTF keeps `FieldSpan` and `FieldLevels`. The vector picture may pass a finer span (R-em3d144-3), but not a different
  rule.
- The glTF output must not change by a byte.

### R-em3d144-2: what the model hides

- Pull the hidden-edge test's occluder set out of `Em3dOutline.Outline` into a reusable query, built once per picture
  from the same parts, the same `Em3dOutlineOptions` and the same projection. Its answer is whether a point at a
  picture position and depth is hidden. `Outline` uses it unchanged: the outline's bytes must not change.
- Project each field triangle from R-em3d144-1 with the picture's `Em3dProjection`, perspective included. Test its three
  corners and its centroid:
  - all visible: keep it;
  - all hidden: drop it;
  - mixed: split it in four and test again, up to a fixed number of levels, then decide by the centroid.
- The same tolerance as the edges, so that a field never hides behind the surface it is drawn on. A field on a trace's
  top must not vanish into the trace, nor into the substrate under it.
- A field is drawn from both sides, as the view draws it. Nothing is culled by its winding.
- Objects the view hides (`HiddenNames`) do not hide the field. Transparent objects hide it only when they hide edges
  (`NonOccluding`), so the field and the lines agree.
- Over `TriangleBudget` the outline draws hidden edges, and the field cannot be hidden correctly. In that case the field
  is **left out**, never drawn through the model, and `Em3dVectorPicture.Note` says so.

### R-em3d144-3: colour bands

- **32 bands** across the range. Each band's colour is the colour map at the band's centre, so the picture reads as a
  fine contour plot of the view's colours.
- Cut each visible projected triangle along the band boundaries, interpolating the value linearly across the projected
  triangle. Subdivide with a span of 1/32, so the error this adds under perspective stays below one band.
- Merge each band's pieces into as few shapes as possible: a union per band, per layer.
- **No seams**: an opaque plot is painted as nested fills. Band *k*'s shape is the union of everything at or above its
  lower edge, painted from the lowest band up, so neighbouring bands overlap rather than share an edge.
- A plot with a `Transparency` cannot be nested, because the overlaps would stack its alpha. It is painted as exact,
  separate bands at its alpha, and the seams this allows are accepted.
- Layers are painted in the order the view draws them.

### R-em3d144-4: in the picture

- `Em3dScene` gets the field layers: each one's band shapes, colours and alpha. `Em3dDrawing.DrawPicture` paints them
  after any region fills and before every line, so the objects' edges stay on top.
- `Viewer3DVectorExport.Picture` passes the view's surface plots at the view's current phase, as glTF does. An animated
  quantity is drawn at the phase on screen.
- Copy Window's *Lines* (`LinesOf`) stops noting that a surface field was left out. Until R-em3d144-6 and -8 land, it
  still notes the mesh and a ClipPlane plot, and each note goes when its part is drawn.
- Copy as Vector's tooltip and the user docs say that surface fields are drawn. Regenerate only the edited pages
  (`--page`), not the figures.

### R-em3d144-5: the colour bar

The colour bar is drawn by `Viewer3DOverlay`, an overlay control, so Copy Window already copies it as vector. Copy as
Vector and Export as Vector… draw no overlay. Add the bar to their chrome (`Em3dPictureChrome`) when a field is drawn:
the same range, ticks and unit the overlay shows.

### R-em3d144-6: the mesh's boundary wireframe

- When the view shows the mesh, draw `MeshOverlay.BoundaryWireframe`'s edges as lines in the group colours the view
  uses, above the field and the model's fills, with hidden parts removed. Split each edge with the same hidden-edge
  splitter the outline's feature edges go through, and the same query R-em3d144-2 builds. A mesh edge lies on the
  surface it meshes, and the tolerance that keeps a feature edge from hiding behind its own faces keeps it visible.
- Where a mesh edge coincides with a feature edge, draw both. Do not try to remove the duplicate.
- **Size:** a real mesh's boundary runs to hundreds of thousands of edges. Join the visible pieces that meet end to end
  into polylines, one path per group colour, and use a stroke thin enough that a dense mesh still reads as a mesh.
- Set a cap on edges (measure it: the largest count that writes an SVG of about 10 MB). Over it, the mesh is left out
  with a note. It is never drawn without hidden lines removed.

### S-em3d144-7: spike — the view's section plane in the vector picture

A ClipPlane plot is a slice through the volume, usually inside a solid (a substrate, a package body). The view shows it
because the solids in front are cut away by the section plane, or because they are transparent. The vector picture
honours transparency (`NonOccluding`) but not the section plane, so a slice inside a substrate would be hidden whole.
The mesh's section edges have the same dependency. Find out, in at most a day:

1. Can the outline clip every part's triangles to the kept side of the view's `ClipPlane3D` before it finds feature
   edges and builds the occluders? It would then draw the cut's outline where the plane crosses each solid, as the view
   shows it. Match whatever the view draws on the cut faces: capped or open.
2. Does the hidden-edge test hold on clipped triangles? That means no edges leaking through the cut, and no new edges
   along the plane hiding themselves.
3. What it costs on the largest example with a section on: time and triangle count, against `TriangleBudget`.

Report go or no-go in this brief's status line and in `src/Render/RESOLVED.md`, with pictures beside the GPU view's.
No-go leaves ClipPlane plots and the mesh section out, and noted.

### R-em3d144-8 (if S-em3d144-7 is go): section plane, ClipPlane plots and the mesh's section edges

- The vector picture honours the view's section plane, as the spike settled. This applies to all three callers, with or
  without a field.
- ClipPlane plots go through R-em3d144-1 to -3 unchanged: their triangles are already the slice. Like the view, the
  section plane never removes them (`unclipped`). The solids still hide them where solids are in front and opaque.
- The mesh's section edges (`MeshOverlay.Section`) are drawn on the plane, in the view's colour, with hidden parts
  removed, and under the cap from R-em3d144-6.
- `GltfFields()` keeps leaving ClipPlane plots out of the glTF. That export is not part of this brief.

## Gates

1. **glTF unchanged:** a field fixture's `.glb` is byte-identical before and after R-em3d144-1.
2. **Outline unchanged:** a model's vector picture with no field is byte-identical before and after R-em3d144-2.
3. **Hidden:** a sheet carrying a field rising linearly from 0 to 1 across it, with a box in front of its left half.
   Rasterise the SVG with Svg.Skia:
   - inside the box's projected outline there is no field colour;
   - outside it, the colours are the map's;
   - the same holds with a perspective camera.
4. **Not hidden by its own surface:** a field on the top face of a solid lying on a slab is drawn whole.
5. **Bands:** the linear field gives 32 bands in order, each sampled within a small tolerance of the map at its centre.
   An opaque plot rasterised at 4x has no background-coloured pixel inside its area.
6. **Size:** a synthetic field of about 100,000 triangles writes at most one `<path>` per band per layer. Measure the
   file size and record it in the status line. No timing assertion.
7. **Budget:** a model over `TriangleBudget` has no field in its picture and the note says why.
8. **Mesh:** a meshed box shows its boundary triangles' edges on the faces toward the viewer and none on the far faces.
   Over the cap, there is no mesh and the note says why.
9. **Section (R-em3d144-8 only):** with the section plane through a slab, the picture shows the cut outline and no edge
   from the removed half. A ClipPlane plot inside the slab is drawn and hidden nowhere the GPU view shows it.
10. **By eye:** a solved example with a surface plot, the mesh showing and (R-em3d144-8) a section on, through `tools/UiSnapshot` (`--c3d`, and `--window-capture
   --capture-3d lines`), set beside the GPU picture of the same view.

## Out of scope

- The planar layout's mesh. `LayoutRenderer.PlanarMesh.cs` draws it on the layout canvas in the canvas's own Skia pass,
  so Copy Window should already copy it as vector lines. Confirm that once, with gate 10's UiSnapshot run on a planar
  setup with its mesh showing. If it does not, the fix belongs to the capture, not to this brief.
- Smooth colour blending. SVG has no shading that viewers draw reliably, and PDF's triangle shading is not reachable
  through Skia's PDF device.
- Section views of Export Drawing…, and the `render` CLI verb's vector output.

## Order

R-em3d144-1 → gate 1, R-em3d144-2 → gates 2-4 and 7, R-em3d144-3 → gates 5-6, R-em3d144-4 and -5 → gate 10 for
surface plots, R-em3d144-6 → gate 8, S-em3d144-7 → report, R-em3d144-8 → gates 9-10. Write findings to
`src/Render/RESOLVED.md`.
