# PCM-1 (spike) — the fill on triangle and rotated-rectangle halves

Series overview: `brief-pcm-0-overview.md`. Read it first, then `src/Engine/Mom/CLAUDE.md` §3.3 (the
fill), `PolygonIntegrals.cs` (header derivation), `RooftopSupport.cs`, and `HISTORY.md` §L8c and the
"Conformal cut cells" section (lines 4307–5047).

## Why

The series rests on one claim: a triangle half and a rotated-rectangle half can be filled to the
accuracy a rectangle half is filled to today, at a cost that keeps the band affordable. The closed-form
inner integrals exist (`PolygonIntegrals.CoresXY`). What has never been measured on these shapes is
the rest of the pair:

- the **outer rule** on a triangle and on a rotated rectangle;
- the **touching pairs** (self, shared edge, shared vertex), where the outer integrand inherits the
  inner closed form's log-type behaviour along the source's edges;
- the **mixed pair**, a rectangle half against a triangle half, in both outer/inner roles (P4 learned
  that the two roles agree only to the rule's accuracy, not to 1e-12);
- the **smooth remainder** (DCIM images minus the extracted singular terms) on a triangle.

This spike measures all four and decides whether brief 4 can be written as an extension of L8c or
needs a different fill. It ships no production code.

## What to build (scratch, under `tools/` or a test-only helper)

1. **The three half-support kinds** as a throwaway type: axis-aligned rectangle (reuse
   `RooftopHalf`), rotated rectangle, and triangle. Each has its free vertex or far face, a sign, a
   shared edge, an affine current with unit total current across that edge, and a ±1/area divergence
   pulse. Check by quadrature that ∫ f·n̂ dℓ = 1 across the shared edge and 0 across every other edge
   of the half.
2. **A Galerkin pair routine** for the static kernel (`1/R`) and the in-plane `ln ρ` term, written the
   L8c way: closed-form inner through `PolygonIntegrals.CoresXY`, Gauss outer. Outer rules: a
   symmetric rule on the triangle at a few degrees (3, 6, 12, 16 points or similar); on a rotated
   rectangle, today's tensor Gauss rule mapped to its frame.
3. **Near-singular outer integrals.** For self, edge-adjacent and vertex-adjacent pairs, try two
   treatments and measure both: (a) splitting the outer element into sub-triangles about the shared
   vertex or edge, with a radial map that cancels the endpoint behaviour; (b) the `sinh` substitution
   the cut-cell 4-D quadrature already uses (`(x − x₀) = |d|·sinh w`, `CLAUDE.md` §6).
4. **An independent reference** for each pair: the full 4-D integral by brute-force adaptive
   quadrature with the singularity subtracted analytically, converged to 1e-10 relative. It must not
   call `PolygonIntegrals`. A second implementation agreeing with the first proves nothing.

## What to measure

A ladder per configuration, in the shape `PolygonIntegralTests` and `RectangleIntegralTests` already
use:

| Configuration | Separations (in element sizes) |
|---|---|
| triangle–triangle: self, shared edge, shared vertex | 0 |
| triangle–triangle, coplanar | 0.1, 0.5, 1, 2, 5 |
| rotated rectangle–rotated rectangle (15°, 30°, 45°): self, shared edge | 0, 0.1, 1, 5 |
| rectangle–triangle across a shared edge, both roles | 0, 0.1, 1 |
| rectangle–triangle where the rectangle face is split into 2 and 3 segments (PMS-4's step) | 0 |
| sliver triangle (minimum angle 10°, 20°, 30°) self and edge pairs | 0 |

Report, per row: relative error of each of the seven P4 primitives against the reference, at each
outer-rule degree, for both near-singular treatments, and the wall time per pair against a rectangle
pair of the same size through today's path (median of many, scratch harness).

Then one smooth-remainder check: the real DCIM remainder of the GaAs starter stack on a
triangle–triangle pair at 0.5 and 5 element sizes, against a high-order product rule.

## Gates (this spike passes when all three hold)

- **G1 — accuracy.** For every row, some rule reaches the error envelope the rectangle path holds today
  (the tolerances already asserted in `RectangleIntegralTests` / `PolygonIntegralTests`). Name the
  cheapest rule that does, per row.
- **G2 — touching pairs.** The self and edge-adjacent triangle pairs reach G1 with one of the two
  near-singular treatments, at no more than 4× the cost of a rectangle self pair.
- **G3 — slivers.** State the minimum angle below which G1 fails. Brief 2's mesher quality bound is
  set from this number, not guessed.

If G1 or G2 fails, stop and report: the series then needs a different fill, and the owner decides.

## Deliverables

- The tables above, in `src/Engine/Mom/RESOLVED.md` §PCM-1, with the chosen outer rules and the chosen
  near-singular treatment.
- The minimum-angle bound for brief 2.
- A per-pair cost ratio (triangle / rectangle), so brief 3 can estimate the fill cost of a band.
- Scratch code stays out of `src/`. A test that pins a result, if any, is one class with one test per
  claim.

## Out of scope

Basis ordering, the mesher, ports, the full-wave solve, cross-level pairs (no `1/ρ`; plain quadrature
is already right for them).
