# BST-8 — the unknown count of a stacked line (spike + build)

Series overview: `brief-bst-0-overview.md`. Read:
- `src/Engine/Mom/RESOLVED.md` §BST-1 (all of it: the merge that failed and why, §5's F3 census, §6's alternatives),
  §BST-5 §3 (F3's count at the product mesh) and §BST-6 §3 (the post sheet);
- `src/Engine/Mom/RESOLVED.md` §PMS-3 (stacked regions: a rim kept two-level, the interior merged, measured on plates);
- `PlanarMeshSettings.cs` `PlanarCurrentModel` (the transmission-line mesh and where it declines) and
  `PlanarMeshPitchField`'s header;
- `src/Engine/Mom/CLAUDE.md` on the AIM accelerator's bordered system (P12) and the ceiling not applied to a multi-level
  mesh.

## Why

A line drawn on two metal levels with a post along it is meshed as drawn: both levels, and a vertical unknown in every
cell of the post's footprint. That is the right model (BST-1 measured the one-sheet merge 4.5 % off in Z_c) and an
expensive one. On BST-1's stacked Wilkinson (F3), at the product mesh:

| | Metal1 | Metal2 | vertical | total | dense memory a point |
|---|---|---|---|---|---|
| F3 | 11,102 | 9,198 | 3,821 | **24,145** | ~17 GB |
| F3, 3 cells across | 7,926 | 6,630 | 2,735 | 17,315 | ~9.1 GB |
| the same divider on Metal1 alone (shipped `MMIC Wilkinson`) | | | | 6,196 | |

So a stacked divider costs about 4× the same divider drawn on one level, and a 20 GHz MMIC part no larger than 2 × 2 mm
is past a 16 GB machine. Two causes, separable:
- **The cell size.** The narrowest metal (the divider's 70.7 Ω arms, 23.9 µm) sets a 6 µm pitch across the whole
  tensor grid, and it is paid on two levels. The mesher's own note names the lever: tell it what the metal is (the
  transmission-line mesh), and the width and the wavelength act separately.
- **The vertical unknowns.** A uniform stacked line carries almost no vertical current along its length; it flows
  between the levels at the ends, at joints and where the line bends. 3,821 vertical unknowns buy little of the answer,
  and each one is a dense row and column.

## Fixtures

`testdata/bst/`: F1, F1_2mm, F2 (with its 3D reference), F3 (N only, unless a candidate brings it under ~10,000), F4a and
F4b (a joint each), and BST-7's F5 if it has landed. Add only what a part below names, with its geometry in the README.

## Part A — candidates, measured against today's two-level model (spike)

The reference is today's model at the product mesh, refined one step (BST-1's own convergence check, which moved S11 by
VSWR 1.0002 on F1). Each candidate is measured on F1, F2 and F4a/F4b: N, DC R12, and S at 10, 20 and 30 GHz (S11/S22 as
complex VSWR with |ΔS| beside it, and the pairwise matrix between candidates); on F3, N and memory only.

- **C1 — the transmission-line mesh on a stacked line.** `PlanarCurrentModel.TransmissionLine` as it ships: does it
  apply on two levels, where does it decline, and what does it do to N and S? It is a user setting, so this is
  measurement, not a build, unless it declines on stacked artwork for a reason that can be removed.
- **C2 — fewer vertical unknowns along a uniform post.** Keep a vertical basis on every footprint cell within a set
  distance of the post's ends, of a joint (F4a/F4b) and of a bend, and on every k-th cell along the run between them;
  the horizontal mesh is untouched. Measure S and DC against k (1, 2, 4, 8, all-but-the-ends) and the distance kept.
  A coarser basis spanning several cells (one z-rooftop over a strip of footprint) is the alternative if dropping
  cells loses the post's current distribution.
- **C3 — merge the interior, keep the edges two-level.** BST-1 §6's untried alternative: PMS-3's model decided on the
  line's polygons, the band's or the grid's edge rows on both levels and the interior on one sheet. On a 20 µm line at 4
  across there is little interior; measure where it starts to pay (line width against N saved) before building it.
- **C4 — memory instead of N.** The AIM accelerator's bordered system already runs a multi-level mesh with vias (P12),
  under the dense ceiling. Measure F3's memory and time under it, and what applying the accelerated ceiling to a
  multi-level mesh would take. That ceiling is an owner decision already open in `src/Engine/Mom/CLAUDE.md`; this
  supplies the evidence for it.

**Gate (a), per candidate:** S within VSWR 1.01 of the reference at every frequency on F1, F2, F4a and F4b, and DC R12
within 1 %. **Gate (b):** F3's dense memory a point under 8 GB at the product mesh with the candidate on. Report every
candidate against both gates, and combinations of the ones that pass (C1 + C2 most likely).

**Go/no-go, owner's decision after A:** which candidates are built, and whether any becomes a product default.

## Part B — build what A chose

- **R-bst8-1.** The chosen candidates behind settings with the engine default off, as `StackedRegions` and `PostSheet`
  were; the product default is the owner's, recorded in the write-up.
- **R-bst8-2.** The mesh summary and the dry run count what was saved (vertical unknowns kept and dropped, or the
  merged area), in the existing one-line summary, with no new text under the readout.
- **R-bst8-3.** A `.cem` omits each key at its product default; `EmSnpProvenance.MeshHash` carries a term only where the
  candidate acts on the problem (PCM-9's `BandActsOn` rule), so a design with no stacked line keeps its hash.
- **R-bst8-4.** A layout with no metal-to-metal post meshes bit-identically.

## Gates

1. Part A's tables are in RESOLVED, with the go/no-go recorded as the owner's decision.
2. The built candidates meet gate (a) on every fixture, in a named test class (`Bst8…Tests`), one test per claim, no
   timing assertion.
3. F3's dry run reports the new N and memory; if gate (b) is met, F3 solves at 20 GHz (after BST-7) and the result is
   recorded beside the circuit model's.
4. Panel rows (if any) are checked with `tools/UiSnapshot` and the PNGs listed in the completion note.

## Deliverables

`src/Engine/Mom/RESOLVED.md` §BST-8, the tests, the setting(s) through `.cem`, CLI (`--mesh`), `explain` and the
em-setup reference, and `mom-engine.md`'s "Lines on two levels" section updated with what the setting saves, regenerated
with DocGen `--page`.

**If gate (b) is met with BST-7 landed**, the stacked MMIC Wilkinson example that BST-5 skipped becomes possible: say so
in the completion note with its N and run time, and the owner decides whether it ships.
