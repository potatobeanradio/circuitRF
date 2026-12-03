# BST-1 — spike: a via-stacked line as one conductor

Series overview: `brief-bst-0-overview.md`. Read:
- `src/Engine/Mom/RESOLVED.md` §PMS-3 (all of it, especially §2 on the kept level and §3 on the DC rim error),
  §PCM-7 Part A (the 3D-reference method) and §PCM-9 §3 (the every-example table);
- `PlanarExtractor.cs` around `AddSpan` and the MIM-1 region grouping;
- `PlanarStackedRegions.cs`.

## Why

A line drawn on lower metal + via layer + upper metal is staircased today, and carries two levels of unknowns plus a
vertical basis per footprint cell (overview, first table). D1 proposes meshing it as one sheet on its lowest level. This
spike measures what that model costs in accuracy and what it buys, before anything is built.

## Fixtures

All on the shipped generic GaAs technology (`examples/MMIC Wilkinson/tech/mmic-GaAs_2LM_100um.ctech`), committed under
`testdata/bst/` with a `README.md` stating each fixture's geometry.

- **F1 — a straight stacked line.** 20 µm wide, 1 mm long. Metal1 and Metal2 on the same outline, and the
  Metal1-Metal2 Post along the line inset by the technology's enclosure. Two ports. Manhattan, so no band is involved.
- **F1w — the same with Metal2 wider than Metal1** by the enclosure on each side, as some processes draw it.
- **F2 — a 90° arc of F1's cross-section**, radius 0.35 mm (the MCURVE of the Wilkinson example), with a straight lead at
  each end.
- **F3 — a stacked Wilkinson.** The `MMIC Wilkinson` example's cell with every line stacked as F1, the TFR on Metal1
  across the ring's gap as shipped, and a ground pad beside each port carrying a round backside via (60 µm, drawn as a
  32-gon).
- **F4 — joints.** F1 with two variants:
  - (a) a Metal2-only pad continuing off one end;
  - (b) a Metal2 line crossing over the stack, where the stack drops to Metal1 only for the crossing, as a two-level
    spiral's underpass is drawn.

The merged model can be emulated in the harness by building the merged `PlanarProblem` by hand:
- the lower level carries the stack's outline;
- a per-cell parallel sheet class, as PMS-3's `PlanarCell.Stack` does;
- the upper level and the via are removed over it.

No production code is needed. If emulation turns out to need an engine hook, add it behind an `internal` seam and say
so.

## Measurements

**A — the merge's model error, on F1 and F1w (no band, no 3D).** Today's full model (both levels, the via solid) is the
reference. Measure it at the shipping mesh and at one refinement step (Min cells across 4 → 6), so its own convergence
is known. Against it, the merged model, with:
- (i) the merged outline = the lower level's;
- (ii) the merged outline = the union of the two levels';
- (iii) the via's own metal added to the parallel sheet's conductance (its σ times its height, over the post's width
  fraction) or not.

Report at 1, 10, 20 and 30 GHz:
- γ (β and α separately) and Z_c, from the de-embedded line;
- the complex VSWR of S11 and |ΔS|;
- N.

Report at 0 Hz: R12 from `PlanarDcSolve` against the analytic parallel conductance of the two levels (and the via metal,
for (iii)).

**B — the band on a merged curve (F2).** Compare:
- full staircase at the shipping mesh;
- full staircase refined one step;
- merged staircase;
- merged band;
- one short 3D solve (one at a time, three frequencies, watchdogged).

Report the pairwise VSWR matrix of S11 and S22 and |ΔS| between all five, N, and solve wall time. The band's report must
show band elements on the arc and no "STAIRCASED" note for it.

**C — the whole circuit (F3).** Merged band against full staircase and one 3D solve: S at 10, 20, 30 GHz, isolation
|S23|, N, and wall time. Count how many of F3's vias fail each wall criterion (vertices, convexity, extent, clearance),
for brief 3.

**D — joints (F4).** With today's two-level model kept over a joint margin of 1, 2 and 3 cells where metal continues on
one level only:
- DC R12 against the full model, as PMS-3 §3 measured its rim;
- S at 20 GHz.

Report whether the error closes with margin width or with mesh density.

## Gates

- **(a) The model.** On F1, at every frequency, the merged model's difference from the full model is no larger than the
  full model's own change under one refinement step, and the S11 VSWR between them is ≤ 1.02. If (a) fails for every
  variant, **stop**. The merge is not built, and the completion note sets out the two-level band as the alternative with
  its unknown-count estimate.
- **(b) The band on it.** On F2, the merged band is at least as close to the 3D reference as the full staircase, by S11
  VSWR, at each frequency.
- **(c) The cost.** N on F3 falls by a reported amount, and the arc is meshed by the band.
- **(d) DC.** The merged model's DC R12 on F1 is within 1 % of the analytic parallel conductance for the chosen variant.
  On F4 the joint error is reported with the margin that keeps it under PMS-3's accepted ~3 %.

## Deliverables

`src/Engine/Mom/RESOLVED.md` §BST-1, with the go/no-go line first and then:
- the chosen outline rule (i) or (ii);
- whether the via metal enters the sheet (iii);
- the joint margin;
- the tables.

Fixtures in `testdata/bst/`. The 3D reference S-parameters are committed beside the fixtures as fixed data, with how
they were produced.
