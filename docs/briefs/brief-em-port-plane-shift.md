# Brief PPS — move a planar port's reference plane, and show a 3D port's

Independent of other series. Two parts that share no code and can be done in either order:

- **Part A** — a planar port's reference plane can be moved into its line. From discussion #137.
- **Part B** — a 3D wave or wall port's de-embedding distance is drawn as an arrow while the port is selected.

Every decision below is settled except the look of Part B's arrow, which **the owner approves before it is finished** (B5).

# Part A — the planar port

## Why

A calibrated planar port reports S at the drawn metal edge. Nothing in a planar setup moves that plane, so the
impedance at a point along the feed (a patch's inset, a matching network's input, a device's pad) needs a second step
outside the EM setup. A 3D wave port already has the setting (`Ports3D` `OffsetUm`); the planar port does not.

**Today's route,** which stays valid: solve or model the feed length as its own two-port and take it off with a
[Deembed](../user/src/reference/components.md) block in the test bench.

## What is already there

- `PlanarFeedExtension.Peel` removes a uniform section from each port, in the port's own Zc, before renormalisation:
  S_ij · e^(γ_i·ℓ_i + γ_j·ℓ_j). It exists to take off the feed lead the run grows. Both de-embedding paths in
  `PlanarSolve` call it (`Peeled` and `DeembedGroupsAt`) with one length per port, `peelM`.
- γ and Zc are the ones the calibration measured for that port's cross-section, at every solved frequency.
- `PlanarPortBoxes` carries the same length as `Peel`, so the far field's excitation follows it.
- `CommonPeelLength` already requires one length for a whole calibration group.

So a shift is an addition to `peelM`. There is no new field solve and no new calibration.

## Decisions

**D1 — One distance per port, inward only, in the `.cem`.** `PortPlaneShifts`: a list of `{ "Port": 1, "Um": 1000 }`,
absent when no port states one, so every existing file round-trips unchanged. It moves the plane into the metal, away
from the drawn edge: the feed comes off the answer. A negative distance is refused by the box, by `check` and by a run,
with "The plane moves into the line only." It is a setting of the port, like `PortZ0s`, and never written on the layout's
label.

**D2 — Only a calibrated edge port takes one.** An Uncalibrated, Internal or Internal delta gap port, a component port,
a run with port de-embedding off, and the cross-section kernel have no measured line at the port. A stated shift there
is a refusal before the solve, naming the port and what to change. It is never ignored.

**D3 — The metal the plane crosses must be the port's own line.** The arithmetic takes off a uniform line. Before the
solve, check the drawn metal from the edge to the new plane:

| Found between the edge and the plane | Result |
|---|---|
| Same width, nothing new beside it | Nothing said |
| The width changes, the line turns, or another line joins | Warning, with the distance at which it happens; the run answers |
| Other metal comes closer than the calibration's clearance | Warning, with that distance; the run answers |
| The metal ends before the plane | Refused: there is no line there to take off |

A warning says that the answer past that point takes off the port's own line, not the metal that is drawn. It goes in the
run's notes and the Touchstone header, so it stays with the file. The third row is discussion #137's own case. The feed is a plain microstrip up to the patch edge, then runs between the
two inset slots, where its Z0 and εeff are different. The run should say how much of the shift is past the patch edge.
Use the clearance rule the calibration already applies; do not write a second one.

**D4 — A calibration group moves together.** Its rows are modes, which have one length. Members with unequal shifts are
refused through `CommonPeelLength`, naming both ports and both distances.

**D5 — The result says where its planes are.** Each shifted port's plane goes in the run's notes, the Touchstone header
and the port's line on the layout (`PlanarReferencePlanes` draws it now). The shift is part of the stale-result stamp and
of `EmCellCache.KeyOf`: two results that differ only by a shift must not share a cache entry.

**D6 — Schematic use.** In an EM cell, the pin stays at the drawn edge while S is reported at the shifted plane, so a
schematic using both would lose the feed. A run through `Model=EM` or `model=em` with a shifted port is refused before
anything is solved, naming the port and its distance and saying to clear it. The shift is for reading a result, from a
`.cem` run.

## UI

One column in the planar port list, after Z0: **Plane shift**, in the layout's display unit, blank for none. Tooltip:
"Moves the reference plane into the line." It is disabled, not hidden, on a port D2 rules out. The dashed plane on the
layout follows the box as it is typed.

CLI: nothing new. `em` reads the `.cem`; `explain` and `em --dry-run` print each shifted plane.

## Order of work, Part A

1. Setup model, persistence, `check`, the stamp and the cache key.
2. `peelM` plus the shift, D2 and D4's refusals.
3. D3's check, against the drawn polygons.
4. The port list's column, the layout marker, the header and notes.
5. User docs: `mom-engine.md` "Where the reference plane sits", `em-setup.md` "Ports", and the file format reference.

## Gates, Part A

Keep to these; all but the last reuse one small FR-4 line, a few points each.

1. **No shift stated:** S is identical, bit for bit, and the `.cem` re-serialises byte-identically.
2. **A line of length L shifted by d at port 1** equals the line of length L − d. State |ΔS| and the complex VSWR at each
   port (`RfHelpers.VswrFromGamma`), as in the root `CLAUDE.md`.
3. **A coupled pair in one group** shifted equally equals the shorter pair; unequal shifts are refused.
4. **Refused before any fill:** a shift on each port kind D2 names, a negative shift, a plane past the end of the metal, and a
   shifted port in an EM cell.
5. **An inset-fed patch:** shifting to the patch edge says nothing; shifting to the inset's end warns with the distance
   past the edge. Compare S11 at the inset's end with an internal port drawn there, and record the difference. This is a
   measurement, not a pass mark.

# Part B — a de-embedding arrow on 3D wave and wall ports

## Why

A 3D port's **De-embed** box moves its reference plane, and nothing in the view shows where the plane went. A wrong sign, a
wrong unit or a distance past the end of the line is invisible until the phase of the result looks wrong.

## What is already there

- `C3dPort.DeembedUm`, set by `C3dEditorViewModel.SetPortDeembed`. Only **wave** and **wall** ports take one; a lumped and a
  Floquet port refuse it (`C3dPorts`).
- The lowered port carries it: `Em3dPort.ReferencePlane` has `Origin`, `Normal` (unit, into the structure) and `ShiftM`. The arrow
  is that vector. Do not work out a second direction from the port's plane.
- Unlike Part A, a 3D distance may be negative (out of the structure). That stays.
- Today's port arrow (`Scene3DBuilder.PortArrow`) shows **polarity**: − to + in the port's own face. The new one is along the
  face's normal, so the two are at right angles.
- Selection: `C3dEditorViewModel.SelectedPorts()`, and the tree's selected Port and Terminal rows, as `PortsOnTop` reads both.
  The selected ports' sheets are drawn through `Viewer3DDrawOverlay.Ports`.
- The SVG/PDF picture is built from the `Em3dProblem` (`Viewer3DVectorExport` → `Em3dDrawingExport.Picture`, and `Sheet` for the
  drawing dialog). Its ports come from `Em3dPortFills.Build`. **It does not know what is selected**, so the arrows have to be
  handed to it.

## Decisions

**B1 — Which ports.** Wave and wall ports with a distance other than 0. A wall port is included because the same box moves
its plane, and a calibrated run applies it.

**B2 — When.** Only while the port is selected, in the view or in the tree. With several ports selected, every one that has a
distance shows its arrow, and one without shows nothing. Selecting a terminal counts as selecting its port. A hidden port
shows none.

**B3 — What it is.** One arrow per port record, however many modes or terminals the port has, since they move together. It
starts at the centre of the port's face (for a wall port, at the centre of its own line's end) and ends on the moved plane.
**Its length is the distance, to scale, always.** The head shrinks with a short arrow and stops growing on a long one. It
follows the De-embed box and a port being moved, as they change.

**B4 — One geometry, two painters.** One function below the firewall returns the arrow's points and label for an `Em3dPort`; the
viewport and the vector picture both draw from it. In the view it is over the geometry, as a selected port's sheet is, and the
export matches: it is not hidden by the metal in front of it.

**Export.** SVG and PDF, from the viewport and from the drawing dialog, carry the arrows of the ports selected when the export
starts. With no port selected the file is byte-identical to today's. The arrow is vector, never a bitmap.

**B5 — The look is the owner's to approve.** It must read as a relative of the port arrow and not be mistaken for it. Starting
proposal, all of it open to change:

| | Port arrow (today) | De-embedding arrow (proposed) |
|---|---|---|
| Colour | The port colour | The port colour |
| Shaft | Thin, solid | Heavier, dashed |
| Head | Open, two barbs | Filled |
| At the tip | Nothing | The port's outline, dashed, on the moved plane |
| Label | The port's number | The distance, in the view's unit: `5 mm` |

Keep the colour, widths, dash, head size and label in one place as named constants, so a change is one edit.

> **Stop here for approval.** Once the arrow draws in the view and in one export, send the owner pictures and wait: a wave port
> on a guide, a wall port on a line, two ports selected at once, a very short and a very long distance, light and dark, the view
> beside its SVG. Expect changes. Do the docs and their figure after approval, not before.

**B6 — A wall port with Calibrate wall ports off.** The run then reports the raw S at the gap and does not apply the distance. The
arrow still shows the port's setting, which belongs to the view and not to one setup. The run's existing note about raw
S-parameters should also name the ports whose De-embed distance was not applied.

## Order of work, Part B

1. The shared geometry and the viewport overlay.
2. The vector picture and the drawing dialog, given the selected ports.
3. Pictures to the owner, and the changes that come back.
4. B6's note; user docs: `em-setup.md` where De-embed is described (wave and wall), with one figure.

## Gates, Part B

1. **Geometry:** for a wave port and a wall port, the arrow runs from the face along `ReferencePlane.Normal` by `ShiftM`; a negative
   distance points outward; a distance of 0, a lumped port and a Floquet port give none.
2. **Selection:** none selected gives no arrow; two selected, one with a distance, gives one; both with a distance, two.
3. **Export:** the SVG holds the arrow only when the port is selected, and is byte-identical to the one before this brief when
   nothing is selected.
4. **By eye:** `tools/UiSnapshot` pictures, inspected before they go to the owner.
