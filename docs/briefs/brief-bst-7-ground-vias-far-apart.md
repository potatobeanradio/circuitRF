# BST-7 — ground vias far apart: an MMIC with backside vias at 20–30 GHz (spike + build)

Series overview: `brief-bst-0-overview.md`. Read:
- `src/Engine/Mom/RESOLVED.md` §BST-5 §3 (the measurement that found this) and §BST-6 §4 (the short-post class, and the
  out-of-class row that failed);
- `Dcim.cs` around `ValidatedRhoOverLambdaAtHeights`, `ValidatedRhoOverLambdaForBand` and their comments (L9c's table);
- `PlanarSolve.VerticalRangeVerdict` and `VerticalBandExtents`;
- `PlanarFill.cs` around line 2830 (the ẑẑ block, `ViaZIntegral.AveragedTerms` against `AveragedTermsDirect`) and
  `src/Engine/Mom/HISTORY.md` §M2 (R-zz-3: the direct table, its convergence in `VerticalTableSamples`, its cost, and the
  one layout where the fit read 4.53e-7 against the converged direct block).

## Why

A GaAs MMIC has ground pads with backside vias beside its ports. On a 20 GHz Wilkinson the ports are about 2 mm apart, and
so are the vias. The planar kernel refuses that layout above about **10.6 GHz**:

> This structure's vertical (via) current spans 2827.168 µm between its most distant VIA FOOTPRINT cells, which at 30 GHz
> is ρ/λ = 0.283 … The L9c interior/cross-region fit is validated to ρ/λ ≤ 0.1.

The limit is on G_A^zz's fitted kernel, not on the mesh. A backside via runs the whole substrate, from the ground plane
to the signal level, which is exactly where L9c measured the fit as hardest (1.3e-3 at ρ/λ 0.1, 14× worse at ρ/λ 1, on
100 µm GaAs). BST-6 widened the limit to 0.5 for short posts high above the plane, and its out-of-class row (a 40 µm via
band ending at the substrate's top) failed by 300×. A backside via is further out of that class still.

This blocks an ordinary GaAs MMIC layout with ground pads, whatever the boundary-cell model. The run can be made to go
today by turning on the **direct vertical (via) kernel** (`DirectVerticalKernel`), which tabulates the ẑẑ block from
direct Sommerfeld integration and skips the refusal. M2 measured it at 15–45 % more per frequency point **per via span**,
on an FR-4 board with two vias. Nobody has measured it on an MMIC with posts and backside vias, and nothing in the run
suggests it to a user except the refusal's last sentence.

## Fixtures

- **F3** (`testdata/bst/F3`, unchanged): the stacked Wilkinson, three ground pads with 32-gon backside vias, 2,827 µm
  between the farthest via footprints. 24,145 unknowns at the product mesh, so it is used for N, ρ/λ and the kernel
  comparison of Part A, and solved only if Part A says it must be.
- **F5** (new, in `testdata/bst/` with its geometry in the README): **F1_2mm** with a 120 µm Metal1 ground pad and a 60 µm
  32-gon backside via 250 µm off the line's centre-line beside each port. Same via spans as F3, about 2 mm between the
  vias, at F1_2mm's N. The routine fixture for every solve here.
- **F5p**: F5 with Metal2 and the post removed (a plain Metal1 line with the same pads). It separates the backside vias'
  own range from the posts'.

## Part A — is the fit wrong out there? (spike)

Measure, do not assume. M2's one comparison found the fit 4.53e-7 from the converged direct block at ρ/λ 0.617, where the
refusal had said it could not be trusted. L9c's table says the opposite for a via through 100 µm of GaAs.

- **A1 — the kernel alone.** `Dcim.FitAtHeights` against `SommerfeldIntegral.EvaluateInterior`, as BST-6 §4 did, for the
  spans F3 carries: backside via with itself (0–100 µm), post with itself (100–106 µm), and backside via with post. Scaled
  error |ΔG|·4πR over 0.1 < ρ/λ ≤ 0.5, and at 1, at 10 / 20 / 30 GHz.
- **A2 — the block.** On F5 and F5p, the ẑẑ block filled from the fit against the direct block at converged
  `VerticalTableSamples` (M2's oracle construction: compare against the CONVERGED table, never a fresh one), as the
  relative Frobenius difference per span pair.
- **A3 — the answer.** F5 and F5p solved at 10, 20 and 30 GHz, raw and de-embedded, fit against direct: S11 and S22 as
  complex VSWR (`RfHelpers.VswrFromGamma`), |ΔS| beside it, and the pairwise matrix. The fit run needs a scratch seam that
  skips the refusal; it must not ship.
- **A4 — the cost.** Direct-table time and memory per span pair per frequency on F5 and on F3 (table only, no solve), at
  the sample count A2 converges at. F3's wall clock for one point, fit against direct, if A3 leaves the question open.

**Go/no-go, owner's decision after A:**
- **(a) Widen the limit by class**, if A1–A3 show the fit holds for a backside via on this kind of stack to some ρ/λ, as
  BST-6 did for short posts. A function of the heights in `Dcim`, measured on at least the shipped GaAs stack, a thinner
  GaAs stack and the RFIC silicon stack, with an out-of-class row that fails.
- **(b) Direct only where it is needed**, if the fit does not hold. The ẑẑ tables are built per span pair already, so the
  run takes `AveragedTermsDirect` for exactly the span pairs whose separation passes that pair's validated range, keeps
  the fit for the rest, and says so in a note naming the pairs and their cost. No refusal while the direct table is
  affordable; a refusal naming the cost when it is not.
- **(c) Both**, (a) where measured and (b) beyond it.

## Part B — build what A chose

- **R-bst7-1.** The chosen rule in `PlanarSolve.VerticalRangeVerdict` and the fill. A layout inside today's 0.1 is
  untouched: bit-identical fill, the same notes.
- **R-bst7-2.** Under (b), the note says which via spans took the direct kernel and what it cost, and the dry run's
  estimate includes that cost. `DirectVerticalKernel` stays as the switch that forces direct for every span pair.
- **R-bst7-3.** The refusal, where one is left, names what still exceeds the range and the remedy that applies (a lower
  sweep top, the direct kernel, vias closer together), in that order of cost to the user.
- **R-bst7-4.** No result that solves today changes: a layout inside the range fills as before, and one past it was
  refused. So `EmSnpProvenance.MeshHash` needs no new term. The write-up says so, with any exception A finds.

## Gates

1. A1–A4's tables are in RESOLVED, with the go/no-go recorded as the owner's decision.
2. **F5 solves at 30 GHz** with no setting changed, de-embedded, and its S is within the A3 tolerance of the all-direct
   run.
3. A layout inside 0.1 (`MultiLevelPortTests`' routine fixtures) fills bit-identically.
4. `circuitrf em --dry-run` on F3 is no longer refused at 30 GHz, and its estimate includes the direct tables' cost (if
   (b)).
5. One test per claim in a named class (`Bst7…Tests`); no timing assertion.

## Deliverables

`src/Engine/Mom/RESOLVED.md` §BST-7, the F5/F5p fixtures with their README rows, the tests, and the user page
(`mom-engine.md`'s via-range row in the refusals table and the "Lines on two levels" range bullet) regenerated with
DocGen `--page`.
