# PCM-10 — what the conforming-mesh series left open

Series overview: `brief-pcm-0-overview.md`. After PCM-9 (Band is the product default; via walls are on under it). Read
`src/Engine/Mom/CLAUDE.md` §3.2–3.4, §7, and `src/Engine/Mom/RESOLVED.md` §PCM-7 Part B §5–6, §PCM-7b, §PCM-9 §3–5 and
§PCM review. The harness is `tools/PcmBandSpike` (`--pcm7`, `--pcm9`); the every-example check is `--pcm9 examples`.

## Why

Band now meshes every planar setup with an oblique edge or a qualifying via, so what it still gets wrong reaches users
by default. One item is a known error in the band fill. The rest are refusals a user can hit on ordinary artwork, one
place where the pre-run check and the run can disagree, and four measured differences nobody has traced.

Items are in priority order. Each is its own commit. Stop and report after any item whose gate fails.

## R-pcm10-1 — the partial-face strip residue (correctness; first)

Where a band edge covers only part of a grid cell's face, the band half on that cell lives on a STRIP of it, while the
grid rooftop's charge covers the whole cell. A divergence-free loop through such a cell is then not frequency-flat: on
the 45° line at 2 cells across, a 4-basis loop reads −938,718 pH at 1 GHz and −9,326 pH at 10 GHz. Measured effect on
S today: ≤ 6e-4 on a transparent 45° line; about 0.03 in S22 on the Hairpin's stopband at 1.8 GHz.

The first fix (3482903e2: put a strip half's charge over its whole cell) cured the loop and was reverted. It moved the
Klopfenstein taper's band |S11| from 0.04 to 0.6 above cut-off, PatchBench from VSWR 1.24 to 4.02 against the
staircase, and the Hairpin's passband |ΔS| from 0.55 to 0.93. It also took a wall loop 45 pH below solid, past the
via's internal-inductance bound μ₀ℓ/8π = 25.4 pH. RESOLVED §PCM-7b §3 keeps its code description.

- **Part A — why the reverted fix broke the taper, before trying anything else.** Re-apply 3482903e2's code on a
  scratch copy and find what it did on the taper's flank. Candidates, none ruled out: a cell holding strips from
  several band halves (each now spreading ±1 over the same cell); a strip whose cell also carries a grid rooftop's
  charge on the band side (double-counting); the chain stacks' joint columns; or the accelerator's projection moments.
  Bisect with the five readers it changed (band rows, `EntryAt`, `BandEntryFill`, via/wall × band, `ProjectionMoments`)
  one at a time. Record the cause.
- **Part B — the fix.** Either in the basis (charge where the grid puts it, done right per Part A), or in the mesher
  (every band face that meets the grid lands on a whole grid-cell face, so no strip exists). Part A decides which.

**Gates.**
- The 2-across 4-basis loop is frequency-flat to 1e-3 between 1 and 10 GHz.
- The six-example check is unchanged within its own convergence: Klopfenstein, PatchBench, Hairpin, Pad, TSV, Lumped LC,
  each at its current Band-vs-Staircase VSWR / |ΔS| (§PCM-9 §3). Any move needs a stated physical reason and a
  refinement ladder showing Band moving toward its own converged answer.
- The wall loop stays within the 25.4 pH bound of solid.
- Staircase is bit-identical.

## R-pcm10-2 — the pre-run check and the run agree when a band run steps aside

With the accelerated solve on and wall vias in the mesh, a port whose feed-clearance check fails makes the run step
aside to the staircase, which has no walls. The pre-run check refuses the accelerated solve because of the walls; the
run might then solve accelerated on the staircase. Trace which comes first in `PlanarKernel.Solve`, and make the
pre-run check and the run give one answer through one function (as `SurfaceMesher.UsesAcceleratedCeiling` did for
the ceiling). Gate: one test that builds that case and asserts the pre-run check's verdict equals the run's.

## R-pcm10-3 — walls in the accelerated solve

`WallAcceleratedRefusal` refuses any accelerated run with walls, so a large via-bearing board must give up either the
accelerator or Band. Walls are vertical bases; P12's bordered operator (`PlanarBorderedAimOperator`) already carries
grid vias as a dense border. Put wall bases in that border, with the wall × horizontal near entries taken from
`PlanarWallFill` the way `BandEntryFill` takes the band's. Remove the refusal from the run and the pre-run check
together. Gates:
- accelerated against dense on the backside fixture and on the Pad example: |ΔI| inside R-emp-16's bound and
  |ΔS| ≤ 1e-4;
- the refusal sentence is gone from both places;
- Staircase and wall-free meshes are bit-identical.

## R-pcm10-4 — walls on a stacked region's rim (R-pcm7-5, not built)

A stacked region's rim vias are plate joints and stay solid by PCM-7's rule. Measure first whether walls there change
N or S on PMS fixture S and the MMIC stage example. Build only if they do (N down ≥ 10 % or a via-R error like PCM-7's
Part A); otherwise record the measurement and close the item.

## R-pcm10-5 — the radiation pattern with vertical current (spike first)

The far field refuses every vertical basis, grid vias and walls alike. That rules out a probe-fed patch, and any patch
with a ground via. A z-directed current excites the TM line
as a series voltage source and needs its own element factor and transform (`CLAUDE.md` §3.6).
- **Part A:** derive it and gate it against a closed-form oracle: a short vertical dipole over a grounded slab, both the
  pattern and the radiated power, against the lossless power balance (R-ant-3).
- **Part B,** only if Part A passes: lift the refusal for grid vias and walls together. Gates: the probe-fed patch's
  lossless power balance to the same residual as an edge-fed one; Manhattan via-free patterns bit-identical.

## R-pcm10-6 — four measured differences nobody has traced (investigate; fix only what is found)

Each gets a short RESOLVED entry: the cause, or what was ruled out and how.
1. **Planar loop inductance reads 5–8 % below the 3D reference, with no via in the loop** (PCM-7 Part A's control
   fixture). Check the ground return first: CL7's plane resistance and inductance, and the loop's own image. Then check
   the 3D reference's port and mesh.
2. **Production wall L sits above Part A's projection**: by 1–2 % on the backside fixture and by ~2.8 pH (~6 %) on the
   fence. Compare the foot triangles and the footprint interior between the two.
3. **Band in the accelerated solve on the patch: 3.2e-6 against the grid's 3.1e-7** (PCM-6b). Find which band entries
   carry it.
4. **R′ 0.84 % on the MMIC rotation**, the same on one slab (PCM-6b), suspected to be the instrument. Confirm or find
   the term.

## Not in this brief

Adaptive refinement. PCM-8 was a no-go, and whether to offer it at all is an open decision (RESOLVED §PCM-8 §4–5 says
what a second attempt would need).

## Rules

Targeted test classes only; read the TRX, never re-run to find a failure. One test per claim, ≤ ~5 s Debug, at most one
frequency per solve, no timing or Benchmark tests. One solve at a time under a memory watchdog; no build beside a
solve. No run longer than ~10 minutes. Findings go in `RESOLVED.md` §PCM-10.

## Deliverables

`src/Engine/Mom/RESOLVED.md` §PCM-10, one subsection per item, each with its gate numbers. If a refusal changes, update
`docs/user/src/reference/mom-engine.md`'s limits list and regenerate that one page.
