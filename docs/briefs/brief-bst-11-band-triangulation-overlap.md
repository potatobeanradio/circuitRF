# BST-11 — overlapping band triangles where removed regions meet (spike + build)

Series overview: `brief-bst-0-overview.md`. Read:
- `src/Engine/Mom/RESOLVED.md` §BST-9 §5 (the finding), §PCM-5b (the band's triangulation and refinement), §PCM-10
  R-pcm10-1 (protected grid faces);
- `src/Engine/Mom/CLAUDE.md` §3.2 (the band, and the trap that `PlanarBandMesh.Validate` cannot see a missing basis);
- `src/Engine/Mom/PlanarBandMesher.cs` (the per-region triangulation and the basis specs built from it) and
  `PlanarBandTriangulation.cs` (`Insert`, `SplitSegment`, the snap).

## Why

With BST-9's two-level band on, F2 (the 20 µm stacked arc) builds a mesh with three edge bases whose shared edge is not
an edge of both their elements. Every DC and RF solve then throws in `PlanarBasisFunctions.HalfSupports`. At
(445.8, 108.0) µm, on both levels, the triangles on one side of the diagonal between two rotated stacks' corners
overlap a 0.29 µm² sliver on the other side. A vertex 0.1 µm off that diagonal lies on one triangulation's side of it
and inside the other's triangles. The band triangulates each removed region separately, so two triangulations
covering the same metal are never compared.

Nothing caught it before the solve: `PlanarBandMesh.Validate` passed. It appears only where the band meets a PMS-3
stacked region's edge, which BST-9 reached for the first time. Whether a shipped single-level layout can reach it, with
a stacked region (a MIM plate) beside an oblique band run, has not been checked.

## Part A — spike

Harness: `tools/PcmBandSpike --bst9 edgecheck <cell> <cfg>`, which builds every basis's halves and lists the ones that
throw.

1. **Find the cause.** Dump each removed region's constraint segments and the two triangulations around the failing
   vertex. Establish whether:
   - two regions share metal they should not (`CompAt` on a grid cell against the stacks' exact outlines);
   - a constraint segment passes within the snap distance of another region's vertex;
   - or a split point is placed off its segment.
2. **Reach.** Run the check over every shipped example and the BST fixtures, at the product mesh and at 6 across, with
   PMS-3 on. Report every throwing basis.

## Part B — build

- The fix the cause calls for. If it is two regions overlapping, one triangulation over their union or a clip of each to
  its own exact outline. If it is a near-collinear vertex, snap it onto the segment within the band's µm tolerance
  (PCM-2) before triangulating.
- **A validator that catches it before the fill.** `PlanarBandMesh.Validate`, or a check beside it, must refuse three
  things by name:
  - an edge basis whose shared edge is not a side of a triangle support;
  - an edge basis whose shared edge lies on no face of a grid cell;
  - band elements whose total area differs from the removed metal's.
  If a refusal still fires, it goes back to the staircase for that region, as a failed triangulation already does, with
  the region counted in the report.

## Gates

- **(a)** F2 with BST-9's two-level band and PMS-3 on: 0 throwing bases at 4 and 6 across.
- **(b)** Every shipped example: 0 throwing bases. Any example whose mesh changes is listed with its N before and after.
- **(c)** A layout the fix does not reach meshes bit-identically.

Tests: the F2 case as a mesh-only test (no solve), and the validator refusing a hand-built overlapping pair.
