# PCM-5 — the rim band in `SurfaceMesher`

Series overview: `brief-pcm-0-overview.md`. Built after PCM-4. Read PCM-2's section of
`src/Engine/Mom/RESOLVED.md` (the band as measured, the "oblique" tolerance, the depth rule, any
quality relaxation), `SurfaceMesher.cs`, `PlanarLocalGrid.cs`, `PlanarMeshReport.cs`, and
`src/Engine/Mom/CLAUDE.md` §3.2.

## Why

PCM-2 proved the band as geometry and PCM-4 made it solvable. This brief puts it in the mesher every
run goes through: on the tensor grid and on the local grid, on every level, with the report saying
what it did.

## Requirements

**R-pcm5-1 — Where it runs.** With `BoundaryCells = Band`, after the grid or local-grid partition is
built and before any basis is emitted, each level's band is built from PCM-2's rules. The cut-cell
pass does not run when `Band` is selected. The two never share a mesh.

**R-pcm5-2 — Local grid interface.** A local-grid block is never left partly in the band. If the band
depth reaches into a block, the block is either removed whole or split to its elementary cells first,
whichever PCM-2 measured to cost fewer unknowns. The band's inner boundary is then made of faces the
partition already has, and PMS-4's 2:1 balance still holds on what remains.

**R-pcm5-3 — Edge rows match the Manhattan fan.** Row widths come from the same per-edge `c₀` and the
same derived ratio the attractor uses (ANT-2, EFAN). The edge-attractor rule decides which oblique
edges earn rows (length ≥ 0.2 × extent across it, or both corners convex), so an oblique edge earns
rows exactly when a Manhattan edge in its place would earn a fan. `EdgeMesh = false` gives one row
whose width is the along-edge pitch.

**R-pcm5-3b — What PCM-2 settled.** Stacks span wall to wall wherever the edge across the metal is an anti-parallel
oblique edge. A concentric circular arc pair (MCurve, MRadial's arc, a curved spiral turn) is flattened at one angular
step and meshed as CURVED ROWS. Everything else is triangles. Also: a split point is placed on its segment, never
located; vertices merge by distance across neighbouring bins at 1e-9 of the extent; and every grid cell under a stack
leaves the grid. `RESOLVED.md` §PCM-2.

**R-pcm5-4 — Narrow lines.** PCM-2's wall-to-wall ribbon. The PCAL5 severance refusal becomes
unreachable on a band mesh, and that is tested. It stays in force for `Staircase` and `Conformal`.

**R-pcm5-5 — What stays on the grid.** No band element inside a port's feed window or its
`EndRunHeights` stretch (D5 of the overview). No band element inside a via footprint or within one
cell of it. Until PCM-7, a via footprint stays as hard gridlines and its cells stay grid cells. A band
region that would cross either is cut back to the grid, and the report counts the cut-backs.

**R-pcm5-6 — Stacked regions.** A stacked region's interior is grid cells by construction (PMS-3). A
band never enters it. Its rim may border a band.

**R-pcm5-7 — Report and estimate.** `PlanarMeshReport` gains band counts per level (rotated
rectangles, triangles, bases), the smallest angle, the largest neighbour ratio and the cut-backs. The
unknown estimate used for the preflight verdict (`check`, dry run, the panel's count) includes band
bases, so the verdict before a run matches the run.

**R-pcm5-8 — Cancellation and progress.** The band step reports progress and honours cancellation at
element-batch boundaries, as the via scan does since PMS-1.

## Gates

- **G1 — bit-identity on Manhattan.** Every shipped example and starter with no oblique edge meshes
  identically under `Band` and `Staircase` (same N, same cells, same bases).
- **G2 — PCM-2 reproduced.** PCM-2's table rows (N, minimum angle, neighbour ratio, area error,
  severed) reproduce through `SurfaceMesher.Mesh` on every fixture, with the local grid on and off.
  One test per claim, asserting counts and flags.
- **G3 — determinism.** The same problem meshes to the same band bit for bit, run twice in one
  process and from a fresh process (compare a hash of the element rings and the basis list).
- **G4 — never severed.** The narrow arc fixture solves on `Band` at a density where `Staircase`
  refuses with PCAL5's sentence.
- **G5 — preflight matches.** `circuitrf check` and `em --dry-run` on `MCurvePCell` report the N the
  run builds.

## Deliverables

- Code, tests, `src/Engine/Mom/RESOLVED.md` §PCM-5 with the measured counts on every planar example
  that has an oblique edge (Klopfenstein Taper, the spirals, the PCell examples).
