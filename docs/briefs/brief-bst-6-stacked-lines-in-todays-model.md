# BST-6 — a stacked line in today's two-level model (spike + build)

Series overview: `brief-bst-0-overview.md`. Read:
- `src/Engine/Mom/RESOLVED.md` §BST-1 (all of it, especially §7 Findings 1–3 and the DC table in §2);
- `src/Engine/Mom/RESOLVED.md` §QSC (the quasi-static crossover and why the edge port changes there);
- `PlanarSolve.cs` around line 2410 (where `GroundedEdgePortBelowHz` is set from `QuasiStaticCrossoverHz`) and
  `VerticalRangeVerdict`;
- `PlanarPort.cs` `MeasureFeedClearance` and `PlanarFeedClearanceRefusedException`;
- `PlanarCalibration.cs` `BuildLine` and `BuildSet`;
- `PlanarSurfaceImpedance.cs` `SheetTable` (how a stack class takes several levels in parallel) and `PlanarDcSolve`;
- `Dcim.cs` around `ValidatedRhoOverLambdaAtHeights`.

## Why

BST-1 measured that a via-stacked line cannot be meshed as one sheet. Today's two-level model stays the model for every
stacked line: Metal1, the Metal1-Metal2 Post along the line, Metal2, and vertical bases on the post's footprint. The
same spike found that today's model of such a line has four faults of its own. They affect results users get now, on
Staircase and on Band alike:

| # | Fault | Measured on | What it does |
|---|---|---|---|
| 1 | A de-embedded stacked line is wrong above the quasi-static crossover | F1, 30 GHz (crossover 26.07 GHz) | \|S21\| 0.70 and S11 0.13 + 0.70j, where the raw solve and every other model read \|S21\| ≈ 0.90. **The run says nothing.** Below the crossover the de-embedded answer is consistent with the raw one |
| 2 | A stacked line whose top metal is wider than the bottom cannot be de-embedded | F1w | Refused by the feed clearance: Metal2's 2 µm rim beside the Metal1 feed is reported as "other metal 0 m away" |
| 3 | A solid post carries no current sideways | F1: R12 205.6 mΩ against 145.0 analytic with the post | The post's 16 µm × 3 µm of gold is 28 % of the line's conductance, and the model leaves it out, so DC resistance reads 40 % high. RF hardly moves (skin effect), but low-frequency loss and every DC solve through a stacked line do |
| 4 | A stacked line longer than about 1 mm is refused at 30 GHz | F1_2mm | G_A^zz is validated to ρ/λ ≤ 0.1, and a post along the line puts its own vertical bases the line's length apart: 2 mm reads 0.2 |

Fault 1 is the urgent one: a smooth, plausible, wrong S-parameter set with no note. Faults 2 and 4 are refusals that are
honest but stop ordinary MMIC artwork. Fault 3 is a model omission with a known size.

**Faults 1, 2 and 4 are coupled.** The natural fix for 1 and 2 is a calibration standard that carries the feed's own
stacked cross-section. A stacked standard has vertical bases, so fault 4's limit applies to it too. At 30 GHz that
limit is about 1 mm of standard. Part A must measure the standard lengths the ladder asks for before choosing that fix.

## Fixtures

BST-1's, in `testdata/bst/`, with no change: F1, F1_05mm, F1_2mm, F1w, F1w_05mm, F4a, F4b, and F3 for the whole
circuit. Add only what a part below names, with its geometry in that folder's `README.md`.

The harness is `tools/PcmBandSpike --bst`. Its `solve`, `dc` and `probe` modes and the analysis in §BST-1 cover every
measurement here. New harness modes go in `Bst.cs`.

## Part A — the de-embedded stacked feed above the crossover (spike, then build)

**A1. Diagnose before fixing.** The cause is not yet measured. The working hypothesis from BST-1 is that above the
crossover the edge port becomes a series gap, and on the DUT the port's neighbourhood holds Metal2 and the post. The
single-level standard reproduces neither. On F1, at 20, 24, 26, 28 and 30 GHz, report:
- the de-embedded S against the reference below, as S11 VSWR and |ΔS|;
- the same with the edge port held grounded above the crossover (`GroundedEdgePortBelowHz = ∞`, scratch build only);
- the same with Metal2 and the post pulled back from the port by 1, 2 and 4 line widths, so the feed is Metal1 only
  for that length. This is what a designer would draw;
- the grown lead's length, and what lies inside the port's feed window on each level;
- the standard lengths `BuildSet` chooses at each frequency.

**The reference** is the raw two-length γ of F1/F1_05mm, which cancels both port boxes. Build an ideal line of F1's
length from it, with Z_c from the de-embedded 1 mm line below the crossover, and compare the de-embedded S with that
line. Below the crossover the de-embedded F1 already matches it (BST-1 §2), so a step at the crossover is the fault and
nothing else.

**A2. The fix**, chosen on A1's evidence, from these candidates:
- **(a) a stacked standard.** The standard carries every level joined to the feed inside its window, and the vias that
  join them. It reproduces the port box on both port operators. It costs vertical bases in every standard, and fault
  4's limit on the standard's length;
- **(b) a grounded port on a stacked feed at every frequency**, if A1 shows the grounded operator stays right above the
  crossover there. §QSC says why the crossover exists; quote its measurement before overriding it for one class of
  port;
- **(c) a named refusal or note**, when a port's feed window holds metal on another level joined to the feed by a via
  and the sweep crosses the crossover. The note names the port and the level, and says what to draw instead (A1's
  pull-back length).

**(c) is the floor**: whatever else is built, the run must never again return this answer silently. If neither (a) nor
(b) passes A1, ship (c) alone and say so.

## Part B — the feed clearance on a stacked feed (build)

Metal joined to the feed by a via inside the feed window is part of the feed, not a neighbour. Today
`MeasureFeedClearance` counts it as other metal at 0 m.

- If Part A ships (a), the clearance excludes exactly what the stacked standard carries. Metal the standard does not
  carry is still measured as today.
- If Part A ships (b) or (c), the refusal stays, with a sentence of its own: the feed is stacked, the standard is
  single-level, and the pull-back length that would let it run. "Other metal 0 m away" is not that sentence.

## Part C — the post's lateral conduction (spike, then build)

A solid via joining two metal levels over an area carries current sideways through its own metal. Today its basis is
vertical only.

**C1. The model.** Over a solid via's footprint, the cells of the levels it joins take the via metal's lateral sheet
conductance (σ_via · h_via) in parallel with their own. That is a sheet class, which `SheetTable` already builds for
PMS-3's stacks. Measure three placements:
- all of it on the lower level;
- all of it on the upper level;
- half on each.

Only a via that joins two metal levels takes it. A via to ground has no lateral path that matters, and a wall carries
its current on the perimeter, so neither takes it. The technology has no plated or hollow flag for a via today, so the
term takes the via entry's material and height, the same assumption its vertical basis already makes.

**C2. Report:**
- the DC R per millimetre from two lengths, (R(F1) − R(F1_05mm)) / 0.5 mm, against the analytic 145.18 mΩ/mm. Two
  lengths cancel the port-to-stack transfer, which is real physics (+1.25 % on F1);
- the same on F1w;
- F4a and F4b's DC R12;
- the RF change on F1 at 1, 10, 20 and 30 GHz, as S11 VSWR and |ΔS| against today's model;
- N, which should not change.

**C3. Build** the placement C2 chooses, behind a setting. It changes the result of every existing design with a solid
post joining two levels, so `EmSnpProvenance.MeshHash` gains a term only when it acts on something, as `BandActsOn`
does. The product default is decided here, on C2's evidence, and the completion note says what moved.

## Part D — G_A^zz's range on a stacked line (spike, then build if it holds)

`ValidatedRhoOverLambdaAtHeights` = 0.1 was measured at the heights its own measurement used. A stacked line's vertical
bases all sit between two levels a few micrometres apart, high above the ground plane.

**D1.** Measure G_A^zz's scaled error at the stack's own source and observer heights (in the shipped GaAs technology,
the band between Metal1's sheet at 100 µm and Metal2's at 106 µm over 100 µm GaAs) out to ρ/λ = 0.5. Use the
measurement `Dcim.cs` documents for the existing limit, not a new one.

**D2.** If it holds there, the limit becomes a function of the heights asked about, with the measured table in
`Dcim.cs`'s comment, and F1_2mm solves at 30 GHz. If it does not hold, the refusal stays, and its sentence names the via
and its length rather than the board. Either way, report the longest stacked line that solves at 30 GHz, and the
longest standard Part A's (a) would need.

## Order

**A1 first**: it is a diagnosis of the most serious fault, it is cheap, and it decides whether D matters to A. Then A2
and B together, then C, which is independent and can move earlier. D last, unless A1 shows that (a) needs it.

## Gates

- **(A) No silent wrong answer.** F1, de-embedded across 20–30 GHz, either agrees with the two-length reference line
  within S11 VSWR 1.01 at every frequency, with no step at the crossover larger than below it, or carries a note or
  refusal naming the port. A test asserts the note or refusal on a stacked feed whose sweep crosses the crossover.
- **(B)** F1w either de-embeds and passes gate (A), or is refused with the stacked-feed sentence. A test asserts which.
- **(C)** The DC R per millimetre of F1 is within 1 % of 145.18 mΩ/mm. F1's RF change is reported. A test asserts that
  the post's footprint cells carry the via's sheet term, and that a ground via's and a wall's do not.
- **(D)** F1_2mm at 30 GHz either solves, with the measured table behind the new limit, or is refused naming the via.
- Every test: one per claim, named classes only, no `Category=Benchmark`, no timing assertion.

## Deliverables

- `src/Engine/Mom/RESOLVED.md` §BST-6: what A1 found, which fix shipped and why, C's placement and its numbers, D's
  table, and the tests that gate each.
- `src/Engine/Mom/CLAUDE.md`: if a rule written there changes (the feed clearance, the G_A^zz range, the via model), the
  completion note names the stale line, and the owner updates it.

## Considered and not taken

- **Merging the stack into one sheet.** Measured and rejected by BST-1 (Z_c 4.5 % and β 2.5 % high).
- **Treating the post as an extra meshed level** for its lateral current. The overview already rejected it: a level of
  unknowns for a term that is a sheet conductance.
- **Refusing every de-embedded run on a stacked feed.** Below the crossover the answer is right, and most MMIC sweeps
  live there.
