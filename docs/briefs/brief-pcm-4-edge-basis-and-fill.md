# PCM-4 — the edge basis over rectangle, rotated-rectangle and triangle halves, and its fill

Series overview: `brief-pcm-0-overview.md`. Built only if PCM-3 said go. Read PCM-1's and PCM-3's
sections of `src/Engine/Mom/RESOLVED.md` first. Then `PlanarMesh.cs` (`PlanarCell`, `PlanarBasis`),
`PlanarBasisFunctions.cs`, `PlanarFill.cs`, `PlanarPairClasses.cs`, `PlanarLocalGridFill.cs` and
`src/Engine/Mom/CLAUDE.md` §3.3.

## Why

PCM-3's prototype showed the band gives the right answer. This brief makes the basis and fill
production code: on every fill path the dense solve uses, at the accuracy PCM-1 measured, with the
ordering contract, and with every Manhattan mesh bit-identical.

## Requirements

**R-pcm4-1 — Elements.** A band element is a cell with a shape: a rotated rectangle or a triangle,
held as its vertex ring in a fixed winding. Grid cells are unchanged, and a grid cell carries no
shape. How the type is spelled is the implementer's call, under three constraints. Every existing
construction of `PlanarCell` still compiles and still compares equal. `PlanarCell.Region` keeps its
cut-cell meaning. A band element is never also a cut cell.

**R-pcm4-2 — Bases.** A band basis is an edge (two vertex indices, or the segment of a grid face it
spans) with two halves. `PlanarBasis` gains an edge kind beside X/Y/Z. A basis between a grid cell and
a band element uses PMS-4's segment form (`SegmentLo/Hi`), so the grid half is the strip of the cell
the segment spans. A ground-attachment band basis is out of scope (no via on band elements until
PCM-7).

**R-pcm4-2b — The curved-row trapezoid (after PCM-2).** A fourth half-support kind: a trapezoid whose two cross-cuts
meet at the arc's centre, carrying an along-the-curve current only, f = ŝ·c·d(r, far cut). Its normal current on the
shared cut is linear in the distance from the centre, so it pairs only with another such trapezoid across a cut
through the same centre. Where a curved row meets a straight cell, the transition is a triangle layer. PCM-1's ladder
is re-run on this kind (self, shared cut, separated) before it is used.

**R-pcm4-3 — Halves.** `PlanarBasisFunctions.Halves` returns, for every basis kind, the half's support
polygon, its sign, its affine current (unit total current across the shared edge) and its divergence
pulse (sign / area). One function serves all three kinds. The grid rectangle's half is today's
`RooftopHalf`, bit for bit.

**R-pcm4-4 — Fill.** A same-level pair with at least one band half uses PCM-1's chosen path:
closed-form inner through `PolygonIntegrals.CoresXY`, PCM-1's outer rule per kind, and PCM-1's
near-singular treatment for touching pairs. A pair of two grid halves takes today's path, untouched,
so `PairCores` dispatches exactly as it does for a cut cell. Cross-level pairs take the existing smooth
quadrature on the band polygon. Both the full-wave fill and the static fill
(`PlanarStaticAim`/`PlanarDeembed.StaticCapacitance` paths, where they apply) read band halves.

**R-pcm4-5 — Translation classes.** Grid–grid pairs keep `PlanarPairClasses` unchanged. Band pairs are
filled directly at first. Then measure whether classes along a straight oblique run pay: rotated
rectangles in one row are translates of each other along the run direction. If the band's share of
fill time on PCM-3's fixtures is above 20 %, add that class (keyed on integer row and column indices
in the run's frame, never on doubles, as P5 keys the grid). Otherwise record the share and stop.

**R-pcm4-6 — Ordering.** D4 of the overview. Band elements and band bases are numbered after the grid
cells and grid bases of their level, in generation order. All horizontal bases before all vertical
ones. No set or dictionary iteration on the basis path. Assert it with the existing ordering tests
extended to a band mesh.

**R-pcm4-7 — Conductor loss.** The surface-impedance term (`PlanarSurfaceImpedance`,
`PlanarConductorPower`) integrates `f_m·f_n` over a band half's polygon. The quadrature is exact for
the affine × affine product (degree 2).

**R-pcm4-8 — The flag.** `PlanarBoundaryCells.Band` exists in the engine and is hashed when chosen
(`EmSnpProvenance.MeshHash`), exactly as `Conformal` is. Until brief 5 ships, the only band producer is
a test-side construction from PCM-2's scratch mesher, so this brief is gated on engine tests alone.

## Gates

- **G1 — bit-identity.** Every existing planar engine test passes unchanged with the band code
  compiled in. A Manhattan problem with `Band` selected gives the same Z, bit for bit, as `Staircase`.
- **G2 — fill accuracy.** One test per PCM-1 row that passed, pinning the production pair routine
  against PCM-1's independent reference at the tolerance PCM-1 recorded.
- **G3 — divergence and continuity.** For every band basis on PCM-2's fixtures, ∫ f·n̂ = 1 across its
  own edge, 0 across every other edge, and the charge sums to zero over the two halves.
- **G4 — reciprocity.** Z is complex-symmetric on a band mesh to the tolerance the grid holds today
  (the symmetric factorisation reads only the lower triangle, so an asymmetry would be silently
  dropped, not detected).
- **G5 — PCM-3 reproduced.** PCM-3's G1 and G2 rows reproduce through the production path on one
  stack and one density, as a single engine test with tolerances.

## Out of scope

The mesher in `SurfaceMesher` (PCM-5), every consumer beyond the fill (PCM-6), vias on band elements
(PCM-7), AIM on band elements (PCM-6).
