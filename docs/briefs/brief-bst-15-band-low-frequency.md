# BST-15 — the band reads a curved stacked turn wrong at low frequency (investigation + fix)

Series overview: `brief-bst-0-overview.md`. Read:
- `src/Engine/Mom/RESOLVED.md` §"A round turn drawn as a stacked line failed the band" (the four mesher defects fixed just
  before this brief, and what the band now builds on such a turn), §BST-12 and §BST-13 (the two-level band, and the
  frequencies its gates were measured at), §BST-10 (the band's DC network), §BST-14 Part D (the shallow-image moment's
  rule order);
- `src/Engine/Mom/CLAUDE.md` §3.2 (the band) and §4 (`PlanarMeshSettings`);
- `src/Engine/Mom/PlanarBandMesher.cs` (`MakeBlock`: the post cut angles and the facet subdivision along chords),
  `PlanarBandPosts.cs` (`OnBlockRow`, `PostCutAngles`), `PlanarBandFillLevels.cs` (`FillMultiLevelLower`, the
  shallow-image terms, the band verticals), `tests/Engine.Tests/Mom/RoundStackedTurnBandTests.cs` (the turn's shape).

## Why

A round spiral inductor drawn the way a process kit's cell draws one (a regular polygon on two metal levels a fraction of
a micron apart, joined by a via ring along the turn, fed by stacked lines) now meshes with the two-level band and solves.
Above a few GHz its answer is right. Below that it is not:

- The series reactance (−1/Y₁₂) carries an extra **positive** term that grows roughly as **1/f**: the apparent inductance
  is several times the true value at 1 GHz and converges on an EMerge solve of the same artwork from roughly 8 GHz up.
- **The staircase mesh of the same artwork is flat** at 1-3 GHz and agrees with the EMerge solve there. So the error is the band's, not the kernel's or the ports' (both runs used the same uncalibrated edge
  ports).
- A positive reactance growing as 1/f is a negative series capacitance, which no structure has. It is the signature of an
  error in the **scalar-potential (charge) term**, which scales as 1/ω and dominates at low frequency.

Every BST-12/13 gate was measured at 10-30 GHz, so nothing measured the two-level band at low frequency. Before the mesher
fixes, this geometry did not mesh at all, so there is no older band answer to compare against. **The fixes themselves are
a suspect**: a facet split at points on its chord, or a block cut at the post's angles, can leave a junction where the
basis functions on either side do not match, and a basis that does not conserve current deposits a spurious charge, which
reads exactly as this.

## Part A — attribution (each step a mesh count or a short solve at 1-3 GHz)

Build a **neutral fixture** in `tests/Engine.Tests` (support class beside `RoundStackedTurnBandTests`): that test's turn
with a straight stacked feed on each end and an uncalibrated edge port at each feed's far end, on the shipped generic
GaAs technology's two metal levels with the level gap set by the fixture (no process-kit artwork, dimensions or values).
First confirm it reproduces the 1/f term (band against staircase at 1, 2, 3 and 10 GHz). If it does not, find the
difference from the kit case before going on; do not continue on a fixture that does not show the defect.

Then, one change at a time, each a row in one table (apparent L at 1/2/3/10 GHz, the band against the staircase as complex
VSWR on S11 and S22, and |ΔS21|):

1. **Charge conservation of the mesh.** For every basis, the two halves' divergence integrals are equal and opposite;
   every edge between two band elements is shared whole (no hanging vertex where a subdivided facet meets an undivided
   neighbour, on either level, and none between a band element and a grid cell). Report every basis that fails and where.
   This is the first suspect and the cheapest check: if it finds one, fix it and re-measure before anything below.
2. **One level.** The same turn on one level only (no lower metal, no via ring): band against staircase.
3. **The gap.** The two-level turn at three level gaps (the close one, 1 µm, 3 µm). An error that grows as the gap closes
   points at the close-level scalar terms (the shallow-image moment, BST-14 Part D's rule order, the band's own G_q
   between levels).
4. **No subdivision.** The turn with the facet subdivision along chords switched off by a test seam (the cell/separation
   gate relaxed for the measurement only), then with the post cut angles off too (uniform cuts, as before the fix).
5. **Straight stacked line.** BST-13's 15° stacked line at 1 GHz: if the error is there too, it is the two-level band in
   general, not the round turn.
6. **The band verticals.** The turn with the post's band verticals thinned to the minimum and with every one kept.

**Stop and report** with the table and the cause. The owner chooses the fix.

## Part B — the fix

Whatever Part A attributes it to. Gates:

- On the neutral fixture, the band's apparent L at 1, 2 and 3 GHz agrees with the staircase's to 3 %, and S11/S22 with
  the staircase's to VSWR 1.02 at every frequency from 1 to 20 GHz.
- One short EMerge solve of the fixture (a handful of frequencies, watchdogged) as the 3D reference: the band within VSWR
  1.10 of it on S11/S22 from 1 to 20 GHz, reported beside |ΔS21|, with the pairwise matrix of band, staircase and EMerge.
- A regression test at 1 GHz on the neutral fixture that fails before the fix.
- `RoundStackedTurnBandTests`, `Pcm5RimBandMesherTests`, `Pcm5bBandSpeedAndCostTests`, `Pcm6*`, `Pcm7ViaWallTests` and
  `Bst10`-`Bst13` green, run by class.
- If the cause is in the fill rather than the mesh, the BST-12/13 fixtures re-measured at 1 GHz and the figures added to
  RESOLVED, since their gates never covered it.

## Rules

As the series overview's: one test per claim, named classes only, no Benchmark tests and no timing assertions; one EM
solve at a time with a memory watchdog on the whole process tree; findings in `src/Engine/Mom/RESOLVED.md`; no process
kit artwork, dimensions or measured values in any fixture, test or text.
