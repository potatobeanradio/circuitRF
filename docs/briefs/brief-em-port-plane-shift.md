# Brief PPS — move a planar port's reference plane

Independent of other series. From discussion #137.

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

**D1 — One signed distance per port, in the `.cem`.** `PortPlaneShifts`: a list of `{ "Port": 1, "Um": 1000 }`, absent
when no port states one, so every existing file round-trips unchanged. Positive moves the plane into the metal, away
from the drawn edge: the feed comes off the answer. Negative adds that much of the same line. It is a setting of the
port, like `PortZ0s`, and never written on the layout's label.

**D2 — Only a calibrated edge port takes one.** An Uncalibrated, Internal or Internal delta gap port, a component port,
a run with port de-embedding off, and the cross-section kernel have no measured line at the port. A stated shift there
is a refusal before the solve, naming the port and what to change. It is never ignored.

**D3 — The metal the plane crosses must be the port's own line.** The arithmetic takes off a uniform line. Before the
solve, check the drawn metal from the edge to the new plane:

| Found between the edge and the plane | Result |
|---|---|
| Same width, nothing new beside it | Nothing said |
| The width changes, the line ends or turns, or another line joins | Refused, with the distance at which it happens |
| Other metal comes closer than the calibration's clearance | Warning, with that distance |

The third row is discussion #137's own case. The feed is a plain microstrip up to the patch edge, then runs between the
two inset slots, where its Z0 and εeff are different. The run should say how much of the shift is past the patch edge.
Use the clearance rule the calibration already applies; do not write a second one.

**D4 — A calibration group moves together.** Its rows are modes, which have one length. Members with unequal shifts are
refused through `CommonPeelLength`, naming both ports and both distances.

**D5 — The result says where its planes are.** Each shifted port's plane goes in the run's notes, the Touchstone header
and the port's line on the layout (`PlanarReferencePlanes` draws it now). The shift is part of the stale-result stamp and
of `EmCellCache.KeyOf`: two results that differ only by a shift must not share a cache entry.

**D6 — Schematic use.** In an EM cell, the pin stays at the drawn edge while S is reported at the shifted plane, so a
schematic using both would lose the feed. A run through `Model=EM` or `model=em` therefore ignores no shift silently: it
is refused, naming the port, unless the shift is zero. The shift is for reading a result, from a `.cem` run.

## UI

One column in the planar port list, after Z0: **Plane shift**, in the layout's display unit, blank for none. Tooltip:
"Move the reference plane into the line." It is disabled, not hidden, on a port D2 rules out. The dashed plane on the
layout follows the box as it is typed.

CLI: nothing new. `em` reads the `.cem`; `explain` and `em --dry-run` print each shifted plane.

## Order of work

1. Setup model, persistence, `check`, the stamp and the cache key.
2. `peelM` plus the shift, D2 and D4's refusals.
3. D3's check, against the drawn polygons.
4. The port list's column, the layout marker, the header and notes.
5. User docs: `mom-engine.md` "Where the reference plane sits", `em-setup.md` "Ports", and the file format reference.

## Gates

Keep to these; all but the last reuse one small FR-4 line, a few points each.

1. **No shift stated:** S is identical, bit for bit, and the `.cem` re-serialises byte-identically.
2. **A line of length L shifted by d at port 1** equals the line of length L − d. State |ΔS| and the complex VSWR at each
   port (`RfHelpers.VswrFromGamma`), as in the root `CLAUDE.md`.
3. **Shift then un-shift:** +d on one port and −d on a line drawn d shorter give the same S.
4. **A coupled pair in one group** shifted equally equals the shorter pair; unequal shifts are refused.
5. **A shift on each port kind D2 names** is refused before any fill.
6. **An inset-fed patch:** shifting to the patch edge says nothing; shifting to the inset's end warns with the distance
   past the edge. Compare S11 at the inset's end with an internal port drawn there, and record the difference. This is a
   measurement, not a pass mark.

## Open questions for the owner

- **D3, second row:** refuse, or warn and answer anyway?
- **D6:** refuse in an EM cell, or solve the cell at the drawn edge and drop the shift with a note?
- **Negative shifts:** offer them from the start, or positive only until someone asks?
