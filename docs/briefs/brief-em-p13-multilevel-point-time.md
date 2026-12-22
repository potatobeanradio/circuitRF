# Brief P13 — why a multi-level planar point is slow, and what to do about it

Series: `brief-em-perf-series.md`. Independent of P1–P12. This is an investigation first: Part A
measures and decides, and Part B builds only what Part A supports.

**Done 2026-12-22.** A point of the spiral takes 1.1 s without edge cells and 3.0 s with one, after a first point of 4 and 18 s. The coil's sweep converges and
its step at the crossover is 1.3e-3; on a lossy board the step is still 5e-3 to 1e-2. `src/Engine/Mom/RESOLVED.md` §P13.

## Why

A small part drawn on two metals with a bridge fills far more slowly than a line of the same size
drawn on one. Measured in Release, alone on a 10-core machine (4 performance, 6 efficiency cores), on a general
2.5-turn square spiral with a crossover, drawn on the shipped two-metal GaAs technology:

| Part | Unknowns | Time per frequency |
|---|---:|---:|
| The spiral, no edge cells | 1,472 | 8 s |
| The same with one edge cell | 5,793 | 24 s |
| For scale: a single-level line (`RESOLVED.md`, CAP-2) | 8,716 | fill 1.5–2.6 s |

- `SurfaceMesher` estimates the second row's factor at about 3 s, so the rest is almost all fill, of the part and of
  its de-embedding standards.
- The answers are not in question here. This brief is about time only.

**Target:** the first row under 3 s a point and the second under 8 s, with S unchanged to round-off.
These are goals to test, not promises; Part A may show that a different figure is the right one.

## What is already known

- **The single-level fill evaluates its remainder once per translation class** (`ClassRemainders`,
  `ClassPulseRemainders`, P5). **The multi-level fill evaluates it once per pair**:
  `LevelPotentialEntry` and `HorizontalVectorEntry` call `PairRemainder` directly, four times per
  vector entry.
- **The shallow-image closed form is also per pair** unless `ShareShallowImages` is on. It is off by
  default.
- PMS-5 §2.5 found the same two terms on another two-level block and left them: "class-caching the
  shallow-image and remainder terms for block pairs is the lever if this binds". It binds here.
- Four switches ship off by default: `SimdFactor`, `WallDerivativeTable`, `ReuseViaWeights`,
  `ShareShallowImages`. Each moves S by round-off.

**Where one point goes** (5,793 unknowns, 122 busy-thread samples in Release, so read these as rough shares):

| Work | Share |
|---|---:|
| Remainder quadrature, scalar and vector together | 61 % |
| Factor and back-substitution | 20 % |
| Other fill (pair cores, panel integrals) | 16 % |
| Via and mixed arms | 2 % |
| Shallow-image closed form | 1 % |

The scalar and vector remainders could not be told apart in this profile, because the compiler inlines the
vector entry. Part A item 2 needs counters, not stacks. This part has no thin film. With one between the metals the
shallow-image term should be much larger, so Part A needs that fixture too.

**What the four switches do today, all on together:** the first row drops from 8 to 3 s a point and the second from 24 to
16 s, and S moves by 4e-10. So they already help a good deal, and the remainder is what is left.

## Part A — measure and decide

1. **Fixtures.** The square spiral above, with and without edge cells, and the same spiral with a thin film between
   the metals. Keep the P-series' FR-4 line as the control.
2. **Split one point's time** by arm: vector remainder, scalar remainder, shallow images, via and
   mixed arms, factor, back-substitution, and the calibration standards. Report seconds, not only
   shares. Say which part of the wall clock has fewer than all cores busy.
3. **Count the reuse available.** For each arm: pairs, distinct translation classes, and distinct
   (class, level pair) keys on each fixture, on the local grid and on the tensor grid. Block keys are
   known to dedupe less well than elementary ones. If classes are more than about half of the pairs,
   caching by class will not reach the target, and the brief should say so and stop.
4. **The four switches.** Time each alone and all together on every fixture. Decide which should be on
   by default. Weigh the stale-result stamp each one carries, and the memory `ReuseViaWeights` holds.
5. **The unknown count.** Edge cells are needed: on a 2.5-turn square coil, peak Q reads 33.4 without them and
   26.2 with one per edge. Three give 26.3. One takes 5,793 unknowns against three's 7,160 and 1,472 for none, and
   asking for two gives as many unknowns as one, because the mesher adds grading cells of its own. So one edge cell
   is worth about a fifth of the unknowns. Confirm it on the other fixtures and report the time it would save. Do
   not change the default here.

## Part B — build what Part A supports

In order of expected gain, each behind its own measurement:

- **B1. Class-evaluated remainders in the multi-level fill**, keyed on (class, level pair), read by both
  `LevelPotentialEntry` and `HorizontalVectorEntry`. The seven-sum form P4 and P5 use is the model.
- **B2. The defaults** from A4.
- **B3. The remainder's node counts on level pairs**, only if B1 leaves the remainder leading. Judge it
  against the fill's own 5e-6 gate.

## Part C — the sweep solves nearly every point

The square spiral from 20 to 32 GHz in 1 GHz steps solved 12 of its 13 requested frequencies and reported "did not
converge".

- **S has a step at the crossover.** |S21| falls by about 0.01 between 26 and 27 GHz, where its neighbours move by about
  half that or less. The same spiral on uncalibrated ports is smooth through the same range, so the step comes from
  the calibration and not from the fill. The frequency is `PlanarCalibration.QuasiStaticCrossoverHz`, 26.07 GHz here:
  below it the line constant is quasi-static and the ports are ground-referenced; above it the constant is measured
  and the ports are series gaps.
- **The step is not the whole story.** The smooth, uncalibrated sweep still solved 11 of 13 points and stopped at a
  disagreement of 0.0016 against a tolerance of 0.001. Find out why the sampler cannot settle on a smooth response.
- Find out which of the two changes makes the step, and which side is right, by running each side's
  method across the boundary on a uniform line and on the coil.
- Then choose: remove the step at its source, or tell the sampler where the method changes so it fits
  each side on its own. Hiding the step by blending the two is not an answer.

This is worth as much as the fill on a wide sweep.

## Rules

- **Measure a Release build.** A Debug build of the engine is 4 to 12 times slower and shifts the shares
  between fill and factor, so its profile misleads. Record the build with every number.
- One solve at a time on the machine, with nothing else running.
- No new timing tests. The routine gate is a counter: remainder evaluations per fill.
- No mesh change, no loosened gate, no native dependency.

## Gates

- S within 1e-9 of today's on every fixture for B1; bit-identical wherever the arithmetic is unchanged.
- The multi-level digests P3 pinned either hold or are re-taken with the reason written down.
- Remainder evaluations per fill equal the class count, not the pair count.
- Before-and-after seconds for every fixture in `src/Engine/Mom/HISTORY.md`; the narrative in
  `src/Engine/Mom/RESOLVED.md`.
- Part C: the coil's sweep converges within its tolerance and the step at the crossover is under 0.002.
