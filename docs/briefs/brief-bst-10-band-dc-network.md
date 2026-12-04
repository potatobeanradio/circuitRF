# BST-10 — the band's DC network on long elements (spike + build)

Series overview: `brief-bst-0-overview.md`. Read:
- `src/Engine/Mom/RESOLVED.md` §BST-9 §3 (the measurement and the diagnosis), §LF1 (the DC point), §LF2 (points below
  the fit floor take the DC answer), §PCM-6 (band bases as MIXED branches, `PlanarHalfGram`), §PMS-6 (the DC network
  taking finer nodes than the RF basis has cells);
- `src/Engine/Mom/CLAUDE.md` §3.4 (LF1) and §3.3 (the band's edge basis, strip halves);
- `src/Engine/Mom/PlanarDcSolve.cs` (`AddMixed`, `Tie`, `CellSheetResistance`, the mixed-branch assembly in `Admittance`).

## Why

The band's DC resistance on a curved or angled line is far too low, on one level as well as on two. On a 20 µm GaAs
line at 30° (BST-9's rotation fixtures, Metal1 alone) the band reads about 36 mΩ per mm of the angled run, against
the 406.5 mΩ/mm of the same line at 0°. Refining the mesh makes it worse: 48, 36, 11 and 2 mΩ/mm at 3, 4, 6 and 8 cells
across. On two levels the angled run reads 6.7 mΩ per half millimetre against 72.6. Every band run's 0 Hz point is
affected, and so is every point LF2 substitutes below the DCIM fit floor. This is the shipped product default.

The cause is measured (`RESOLVED.md` §BST-9 §3). A band row element is long and thin: 142.86 µm × 0.6–2.4 µm on the
fixture. The triangles beside it each hand it a STRIP half, a basis whose charge sits on the strip of the row that the
triangle's edge spans. That is right at RF. At DC, `PlanarDcSolve` has one node per cell, so the whole row is one
equipotential: a lossless bus along the line that every strip half connects to. A full-Galerkin solve written
independently in the harness agrees with the engine to 0.03 %, so the Gram and the lumping are not at fault. The
network's topology is.

## The fix to try first

Split each band element that carries strip halves into **atoms** along its length, at every strip half's projected
ends, with one DC node per atom. Join neighbouring atoms by the sheet's own resistance along the row, g = w/(R_s·d).
Each half's ±1 terminal is spread over the atoms its strip covers by length fraction. The harness has this as
`--bst9 dcatoms`. It reads 539 / 542 / 513 / 465 mΩ/mm at 3 / 4 / 6 / 8 cells across against 406.5. It converges from
above, as a lumped network should, but is still 14 % high at 8 across.

That is the PMS-6 precedent: the DC network takes finer nodes than the RF basis has cells. No unknown is added to the RF
solve, and the RF matrix is untouched.

## Part A — spike

Harness: `tools/PcmBandSpike --bst9 dc|dcfull|dcatoms`, Release.

1. **A DC rotation oracle, with no reference solve needed.** R_θ − R_θ,05 against R_0 − R_0,05 on BST-9's fixtures
   (`testdata/bst/R{0,15,30,45}` and `_05`), one level (`BST_MODEL=m1only`) and two. Plus an analytic oblique strip with
   no feeds, R = R_s·L/W.
2. **The atom model's formulation.** Measure:
   - spreading by length fraction against spreading by each strip's own current profile (the affine current the RF
     half carries);
   - whether a triangle half adjoining a row needs atoms of its own;
   - whether the internal conductance should carry the row's width at the atom (a trapezoid narrows).
   Pick the one that converges to the oracle fastest.
3. **Where else a strip half lands on a long cell**: a curved row (trapezoid), a chain stack, a wall's foot fan, the local
   grid's coarse rooftops (`PlanarLocalGrid.Supports`; the harness's full-Galerkin solve refuses them today). Count each on
   the shipped examples, and say which need atoms.

## Part B — build

In `PlanarDcSolve`, behind no setting: the answer it replaces is wrong, so there is nothing to keep reachable. If an
off switch is wanted for comparison, use an engine-only `PlanarSolveSettings` field with no `.cem` key, like
`PerfectConductor`.

## Gates

- **(a)** The DC rotation oracle within 1 % at 15°, 30° and 45°, at 4 and 6 cells across, on one level and on two.
  The analytic strip within 1 %.
- **(b)** Converging: the error at 6 across is no larger than at 4.
- **(c)** A Manhattan mesh is bit-identical (no band element, so no atom). Every RF entry is bit-identical, since only the
  DC network changes.
- **(d)** The shipped examples' DC points, before and after, in a table. Every one that moves is a band run, and the
  move is toward the oracle where one exists.
- LF2's continuity: on a band line, the first AC point above the fit floor and the substituted point below it now agree
  in |S21| to the same order as they do on a Manhattan line.

Tests: one per claim (`Bst10…Tests`); the rotation-oracle solves are DC only and fast.

## Deliverables

`RESOLVED.md` §BST-10 with the tables. `src/Engine/Mom/CLAUDE.md` §3.4's LF1 bullet gets one sentence on atoms. The user
doc page on the EM engine says nothing new unless a published number moved.
