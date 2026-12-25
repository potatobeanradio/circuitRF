# VPD — vector pictures that carry their drawing's data

**Status (2026-12-24): VPD-1 to 6 built.** `src/Design/PictureData`; `render` writes the block, with `--no-metadata`
and the 10 MB limit of VPD-3. Gates: `LayoutPictureDataTests` and
`SchematicPictureDataTests`, `ThreeDPictureDataTests`, `PictureExportTests` in `tests/Ui.Tests/Render`. Rulers are written too, since the
picture draws them.

## Why

An SVG, PDF or EMF of a layout or schematic is often the only copy of a drawing that reaches another engineer. The
picture looks exact, but nothing in it says what its shapes are, so the drawing cannot be rebuilt from it reliably.

What the files hold today, measured on shipped examples:

| | In the file | Missing |
|---|---|---|
| Layout | Closed polygons in µm (Y flipped), each with a transform onto the page | The unit, the layer (only its colour), cells |
| Schematic | Text, including shown parameter values | Everything but page coordinates; which strokes make which component |
| 3D view | Projected lines | Depth, camera, names |

- `render --window` already writes whole shapes. The window is only a mask, and a shape wholly outside it is left out.
- SVG numbers have 6 significant digits: about 0.1 µm past 10 mm. PDF numbers have about 9.

So the drawing stays exactly as it is, and the file gains one block of data beside it.

## What to build

A JSON block in the file, on by default, for a layout or schematic that is copied or exported. circuitRF opens such a
picture as an editable drawing, and anything else that reads JSON can use it too.

| Data | Default |
|---|---|
| Shapes, with GDS layer and datatype numbers | On |
| Sub-cells, grouped by cell name | On |
| Bond wires, with the height of every point | On |
| Components, instance names, wires, net labels, shown parameters | On |
| Parameters not shown on the schematic | Off |
| Stackup | Off |
| Layer names, technology name, file paths | Never |
| Anything in Copy Window | Never |

GDS numbers and cell names can identify a process to someone who knows it. The setting that turns the block off is for
that case.

## Rules for every phase

- **The drawing does not change.** The block is added after the picture is complete. Apart from the block, the file's
  bytes are what they were.
- **Schematic wires stay filled outlines.** `SchematicRenderer.DrawWire` fills a wire's outline on purpose: some
  viewers paint a stroked path in the previous element's colour (`src/Render/RESOLVED.md`). A wire's centreline goes in
  the block and nowhere else. No attributes, groups or invisible elements are added to the drawing.
- **All or nothing.** A block over the size limit is left out whole. A partial one would rebuild a wrong drawing.
- **Documentation figures and Copy Window never carry a block**, whatever the settings.

## VPD-1 — the block, and a layout's data

**R-vpd1-1 — Where it lives.** The builder and the SVG and PDF writers go below the UI firewall, so `render` and the
application share them.

- SVG: a `<metadata>` element under the root, in a circuitRF namespace, as plain JSON. It is added last, after the font
  repair and the outline-text pass.
- PDF: an attached file, `circuitrf.json`, added by an incremental update to the finished PDF. A trial added 680 bytes,
  rendered identically and was read back by a PDF library. No new dependency. Skia's PDF metadata has no attachment
  field.

**R-vpd1-2 — The head.** A marker with a version, the kind (`layout` or `schematic`), the unit, and the transform from
page to drawing.

**R-vpd1-3 — Shapes.** Integer database coordinates, with `DbuPerMicron`. Arcs, paths and holes keep the form the
`.clay` has. Each shape carries `layer` and `datatype`: the numbers GDSII export writes for that layer.

**R-vpd1-4 — Cells.** Each cell is written once under its name, with its shapes, and placed by instance records (origin,
rotation, mirror, magnification, array), nested as drawn. Two different cells with one name are numbered. A
generated cell drops the key its folder name ends in: `MLIN`, not `MLIN_2fbfa302d4f9`. No folder or
path is written.

**R-vpd1-5 — What counts as visible.** Layers that are drawn, and shapes and instances that touch the page. Each is
written whole, never clipped. An instance that touches the page brings its whole cell, less the hidden layers.

**R-vpd1-6 — Not the clipboard fragment.** `LayoutFragment` is the model to follow, but it carries the technology name,
layer definitions and cell folders. Build the block from a list of allowed fields rather than by removing fields from
the fragment, so a field added there later cannot leak.

**R-vpd1-7 — Stackup, when asked for.** Entry names, thicknesses and materials, in a section of its own.

**Gate.** A layout with a rotated array of a nested cell: read back from the SVG and from the PDF, every coordinate is
equal. One test that the block has no path, layer name, technology name or stackup by default.

## VPD-2 — a schematic's data

**R-vpd2-1 — Records.** Components (type, instance name, position, rotation, mirror, disabled state), wire centrelines,
net labels, junction dots and text. Each component also has its pins at their points on the page, so the wiring reads
without knowing circuitRF's symbols. A cell instance carries the cell's name, not its path, and the cell's symbol and pins
are written once.

**R-vpd2-2 — Parameters.** Those shown on the schematic. For the rest, each component records how many that
differ from the default were left out. A
rebuilt part would otherwise take default values silently and simulate differently. The setting writes them in full.

**R-vpd2-3 — Analyses, variables and technology references** are not on the page, so they are not written.

**Gate.** The Two Tone example, read back, extracts to the same nets. One test that hidden parameters are counted and
not named.

## VPD-3 — Copy, export and settings

**R-vpd3-1 — Copy.** Copy in the layout and schematic editors puts the block in the PDF and SVG it already writes. It
holds the selection. circuitRF's own clipboard format is unchanged and still wins when pasting into circuitRF.

**R-vpd3-2 — Export.** Layouts and schematics have no picture export in the application today. Add
**File ▸ Export ▸ Picture…** (SVG, PDF or PNG) and **Export Picture…** on both canvases' right-click menus, drawing what
the editor shows, bond wires included. A bond wire's height is not in a plan view, so the block
holds each wire that reaches the page as a line in three dimensions, in nanometres, with its diameter, metal, cross-section and
bonds (`bondWires`). `render` does not draw a layout's bond wires, so its block has none. Every picture of a layout or schematic that is copied elsewhere, such as the matching, chain and
railRF windows' diagrams, follows the same setting. `render` writes the block too, and `--no-metadata`
leaves it out.

**R-vpd3-3 — Size limit.** Shipped layouts take 100 to 300 bytes a shape.

| | Limit | Over it |
|---|---|---|
| Copy | 1 MB, roughly 4,000 shapes | No message |
| Export and `render` | 10 MB, roughly 40,000 shapes | One warning, giving the limit |

In both cases the file still gets the head of the block, marked as left out for size. Opening that picture later can
then say why there is nothing to rebuild. The build stops as soon as it passes the limit, so copying a large board is
not slower.

**R-vpd3-4 — Settings.** A **Metadata** group on the Copy / Image Export page with three checkboxes: **Include metadata** (on), **Hidden parameters**
(off), **Stackup** (off). The last two are greyed out while the first is off. It covers Copy and every picture export, and
not Copy Window. Tooltip on the first: "Adds the drawing's shapes, GDS layer numbers, cell names and components to copied
and exported pictures, so the drawing can be rebuilt from them. Turn off for smaller files, or to share only the picture."

**Gate.** A copy over the limit has the head and no shapes, and posts nothing; an export over it posts one warning. Look
at the Settings group in both themes.

## VPD-4 — getting the drawing back

**R-vpd4-1 — One reader** for SVG, PDF and, after VPD-5, EMF. A PDF may have been rewritten by another program, so its
objects can be compressed or renumbered. The reader looks for the attachment by name rather than by position.

**R-vpd4-2 — Ways in.** **File ▸ Import ▸ Drawing from Picture…**, a paste when the clipboard holds a picture with a
block and no circuitRF format, and `convert picture.svg -o <target>`. A file without a block is refused, naming the
image trace as the alternative.

**R-vpd4-3 — Documents.** The import also accepts a saved presentation or word-processor document that is a ZIP archive:
list the pictures in it that have a block, and let the user choose. Whether a given program keeps a pasted picture's bytes
is up to that program and has not been measured. With none found, say that the document holds no picture with drawing data.

**R-vpd4-4 — What it makes.** A layout goes through the same layer mapping as a GDSII import. Sub-cells become cells
under their own names, and an existing cell is never overwritten. A schematic opens as a new schematic, and a cell it
names is linked if the workspace has it. One message gives the hidden-parameter count and any cells not found.

**R-vpd4-5 — The file is untrusted.** Check the marker and version, limit the size read before and after
decompression, limit cell nesting, and refuse a cell that contains itself. Nothing in the block is used as a path.

**R-vpd4-6 — Bond wires** come back as the layout's `.wBond`. A paste adds them to the wires already there, exactly
where they were drawn: the paste pitch of an ordinary wire paste would take them off their bond pads.

**Gate.** The VPD-1 layout and the VPD-2 schematic, exported and imported, equal the originals. One test for a cell that
contains itself.

## VPD-5 — EMF

- **R-vpd5-1** On Windows, Copy puts the block in the metafile too, as one comment record (tag `CRFP`) before the end record. It is
  added to the finished metafile, so no drawing record changes. Only the header's byte and record counts do.
- **R-vpd5-2** If it cannot be added, the metafile goes out without it. Copy Window's metafile never has one.
- **R-vpd5-3** Import, Paste and `convert` read it back from an `.emf`, from a document that holds one, and from the clipboard.

Checked on Windows 11 with a layout, a schematic, a 3D view and a 1 MB block: adding the block to a metafile changed no pixel in
GDI or GDI+, and a program that pasted it kept the block. Not checked in an office program. Test:
`PictureExportTests.AMetafile_CarriesTheData_AndKeepsItsRecords`.

## VPD-6 — 3D

A 3D picture carries the camera, the scale and the kind by default, which is enough to measure in the view plane. The
objects themselves go in only with **Stackup** on, because their heights and thicknesses are the stackup. Without them
the picture cannot be rebuilt as a model, and the import says so.

- **R-vpd6-1 Head.** `kind` is `3d`. Each view has its name, `toward`, `right`, `up` and `pageToPlane`, an `eye` and `focal`
  in perspective, and its clip plane. Lengths are µm. `objectsLeftOut` says the objects were withheld.
- **R-vpd6-2 Objects**, with Stackup on: boxes, prisms, cylinders, spheres, ellipsoids, wires (axis, rings, diameter),
  polyhedra, meshes and flat sheets, by name, in construction order, with the electrical values of the materials they use.
- **R-vpd6-3 What is in.** An object is written whole when the view shows it and its bounding box reaches the page and the
  kept side of the clip plane. One behind another is written, as a layout's covered shapes are. Hidden ones are not.
- **R-vpd6-4 Not in the data:** ports, the air box, setups and curved sheets. Ports and curved sheets are counted, so the
  import can say they are missing.
- **R-vpd6-5 Where.** Copy as Vector, Export as Vector…, Export Drawing…. `render` writes the head only. Copy Window: never.
- **R-vpd6-6 Back in.** Import makes a cell with a 3D view and adds missing materials to the technology; Paste into a 3D
  view adds the objects; `convert` does the import. Wires and balls come back as faceted solids, as Flatten makes them.

Tests: `ThreeDPictureDataTests`.

## Not proposed

- Data in a PNG or in any other bitmap.
- Data hidden in the drawing itself, such as invisible elements, to survive a program that redraws the picture.
- Rebuilding a picture that has no block. The image trace is for that.

## Decisions

Work goes ahead on the default unless changed.

| Question | Default |
|---|---|
| Compress the block | No, so that any reader can use it |
| `render` writes the block | Yes, with `--no-metadata` to leave it out |

Agreed: the 1 MB and 10 MB limits, and **Include metadata** on by default.

Order: VPD-1, 2, 3, 4, then 5 and 6.
