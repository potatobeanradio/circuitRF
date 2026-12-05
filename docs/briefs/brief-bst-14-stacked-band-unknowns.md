# BST-14 — why the two-level band raises the unknown count, and how to lower it (investigation + build)

Series overview: `brief-bst-0-overview.md`. Read:
- `src/Engine/Mom/RESOLVED.md` §BST-12 (the two-level band built), §BST-13 (on by default; the figures below), §BST-8
  (post vertical thinning, `PlanarPostThinning`), §PCM-5b (what the band costs on single-level artwork, by cause);
- `src/Engine/Mom/CLAUDE.md` §3.2 (the band: strips, stacks, curved rows, triangles, the veto) and §4
  (`PlanarMeshSettings`);
- `src/Engine/Mom/PlanarBandMesher.cs`, `PlanarBandTriangulation.cs`, `PlanarPostThinning.cs`, and `SurfaceMesher.cs`
  where `TwoLevelBand` acts (`TwoLevelBandActsOn`, the post-outline constraint).

## Why

Since BST-13 the product meshes an oblique or curved line drawn on two levels joined by a post with the conforming band
on both levels (`EmSetup.DefaultPlanarMesh.TwoLevelBand = true`). On single-level artwork the band usually LOWERS the
unknown count: curved-row examples mesh at 0.53–1.06× the staircase's N (PCM-5b). On stacked artwork it raises it.
Measured with `tools/PcmBandSpike --bst9 count <cell> <cfg>`, at the default four cells across:

| Fixture | Staircase (`today`) | Two-level band (`v2+p2`) |
|---|---|---|
| F3, the stacked Wilkinson divider | N 21,218 (level 0 11,102, level 1 9,198, verticals 918) | N 23,085 (12,004, 10,100, verticals 661 grid + 320 band) |
| F2, a stacked 90° arc | 5,415 | 7,451 (BST-12) |

Every level gains about 900 unknowns on F3, the same on both. At 23,085 unknowns a dense F3 point needs about 15.7 GB,
past a 16 GB machine; it runs only through the accelerated solve. Stacked lines are most of the transmission lines on
many MMIC processes, so this count is what a stacked design pays for the band, and lowering it is worth as much as the
band's accuracy.

Nobody has attributed the increase. Likely contributors, none measured:
- **The post's outline is an element boundary on both levels.** The post is the line inset 2 µm, so each edge of the line
  carries a boundary 2 µm inside it, and the band must place rows or triangles in that 2 µm strip on both levels.
- **Edge rows along every oblique edge.** The band's rows follow the edge with the same fan a Manhattan edge gets; the
  staircase's oblique edge has none. PCM-5b found the same on the Klopfenstein taper (2.18× N, with edge rows on its
  flanks).
- **Triangles where runs meet**: the Wilkinson's T-junctions, the ring's joins to its feeds, the resistor's film outline,
  the ground pads' 32-gon via walls. Triangles are isotropic and fill a removed region at the finest c₀ around it.
- **Row elements shorter than they need to be along the current.** A stack's rectangles and a curved row's trapezoids
  are sized from the strip's own mesh; along a run the current varies on λ_g, not on the edge fan.
- **The stacked region and the local grid.** A stacked region (PMS-3) forms only on what the band leaves, and rooftop
  merging is not applied on a local-grid mesh, so area the band takes may be area the product used to merge or to cover
  with a stacked region.
- **Band verticals.** 320 band verticals against the staircase's 918 grid verticals, before `PostVerticalsPerWavelength`
  thinning reaches them.

## Part A — attribution (counts only, no solves)

Every step here is a mesh count, seconds each. Fixtures: F2, F3, R15/R30/R45 and their `_05`, R30w, and every shipped
example whose mesh the band changes (`--bst13 examples band2` lists them: none today).

1. **Census by cause.** For each fixture, per level: unknowns on grid cells, on band rows (stacks, curved rows, chain
   stacks), on fanned joint columns, on triangles (split by what made the removed region: a joint, a post outline, a
   film, a via wall, a veto cut-back), and verticals (grid, band, thinned away). Extend `tools/PcmBandSpike --bst13
   walls` or add a `--bst14 census`. Report the same census with `TwoLevelBand` off and on, so the difference is
   attributed, not just totalled.
2. **One lever at a time, counted.** Measure N with each likely contributor removed or relaxed, through seams, not
   settings: the post outline not a constraint (`PlanarBandMesh.PostOutlinesIgnoredForTest` exists), no edge rows on a
   two-level run, triangle size field grown from a coarser c₀, row elements lengthened along the run, the stacked region
   allowed under the band. Each is a row in one table: N, band elements, triangles, smallest element.
3. **Stop and report** with the table. The owner chooses which levers go to Part B.

## Part B — candidates, measured

For each lever the owner picks, measure accuracy before anything ships. **Keep runs short**: one frequency (20 GHz)
first, on R15 and R45 and their `_05` (N 2,500–5,300, 1.5–3 min a solve on this machine), then 10 and 30 GHz only for a
candidate that survives. F2 at three frequencies for the refinement check. F3 is counted, never solved, unless the owner
asks (it needs the accelerated solve and tens of minutes a point). Time one solve before queuing a set, and say the
figure.

Possible reductions to measure (not exhaustive):
- **Merge rows along the current.** Lengthen stack rectangles and curved-row trapezoids to λ_g/CellsPerWavelength along
  the run, as `PlanarCurrentModel.TransmissionLine` does for the grid.
- **Fewer rows across a stacked line.** A 20 µm stacked line is two strips of rows (one per edge) and a 2 µm post-rim
  row on each level; test whether the post rim can share the edge row, or whether one level can carry the edge rows
  while the other takes coarser elements where the post makes the two levels one conductor.
- **Coarser triangles.** Grow the triangulation's size field from the run's bulk pitch rather than the finest c₀ beside
  it, within the quality bound that keeps neighbouring elements of comparable size.
- **Band verticals thinned like grid verticals.** Confirm `PostVerticalsPerWavelength` reaches band verticals as it
  reaches grid ones, and measure what more aggressive thinning costs.
- **Rooftop merging or a stacked region on the band's interior** where the line is wide enough.

## Part C — build

The chosen reductions, on the product default only where Part B's gates pass. Single-level band meshes, every
Manhattan mesh and every mesh the change does not reach stay bit-identical. Update `mom-engine.md`'s two-level band
paragraph (the "about 9 % more unknowns" sentence and the table) and regenerate the page.

## Part D — the accelerator's near set on a two-level band

F3 fits in memory only through the accelerated solve, and on a two-level band that solve no longer agrees with the dense
one: `Pcm6bBandAimTests.B3` reads 1.31e-3 in the current against its 1e-4 gate (1.64e-5 before BST-13), and is
skipped until this part lands. The dense side is right (`RESOLVED.md` §BST-13 §1, §5). The accelerator's near set
(`AimProjection.NearSet`) is a radius about each basis centre plus stencil overlap, so a small element 3 µm over a large
element on the other level can be FAR when its partner's centre is distant, and the grid cannot resolve a peak 3 µm wide.
Make every cross-level pair the band fill treats as near or touching (`PlanarBandFill.RuleOf`) near in the accelerator
too, or every pair whose supports overlap in plan or come within a few Δz. Measure the near-entry count and memory it
adds on F2 and F3 (counted, F3 not solved), and un-skip B3 at its 1e-4 gate. A single-level mesh and a mesh with no
band stay bit-identical.

## Gates

- **(a) Unknowns.** F3's N at or below the staircase's 21,218; F2's at or below 5,415 × 1.1. Report every fixture's N
  before and after.
- **(b) Accuracy no worse than BST-13 ships.** The rotation oracle (1 mm less 0.5 mm, raw S, against the 0° line, 4
  across) at 15° and 45°: β, α and Z_c each no further from the 0° line than BST-13's figures (`RESOLVED.md` §BST-13
  §4), within the run-to-run spread the BST-13 figures show between 1 mm − 0.5 mm and 1.5 mm − 1 mm.
- **(c) Refinement.** F2 at 4 against 6 across, S11 VSWR ≤ 1.005; F2 and F4a DC within 1 % of their 6-across meshes.
- **(d) Bit-identity** as in Part C.
- **(e) Mesh validity.** `PlanarBandMesh.Validate` passes, `PlanarConductors` finds no severed conductor, and no band
  element straddles a film or a post outline, on every fixture.
- **(f) Part D.** B3 within 1e-4 and un-skipped; every other AIM test unchanged.

## Out of scope

The accuracy of the two-level band itself (Z_c at 45° reads VSWR 1.021 against the 0° line, BST-13): a separate brief
if the owner wants it. Changes to the grid's own pitch rules.
