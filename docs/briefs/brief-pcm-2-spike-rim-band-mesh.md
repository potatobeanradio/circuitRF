# PCM-2 (spike) — a conforming rim band, meshed standalone

Series overview: `brief-pcm-0-overview.md`. Read it first, then `src/Engine/Mom/CLAUDE.md` §3.2 (the
mesher: edge attractor, edge fan, sizing controls), `PlanarLocalGrid.cs` (D-pms4-1…4),
`PlanarCellRegion.cs`, and `src/Engine/Em3d/Em3dPolygonTriangulation.cs` (the in-repo triangulator
and its determinism rules).

## Why

Before any basis or fill work is committed, the band has to exist as geometry. It must cover exactly
the drawn metal, meet the grid conformingly, have no element below brief 1's minimum angle, never
sever a narrow line, and come out the same on every platform. It must also be affordable, so its
element count is measured against the staircase and cut-cell meshes it would replace. This spike
builds the band as a standalone function and measures it. It solves nothing.

## What to build (scratch)

A function that takes what `SurfaceMesher` already has (the layer's polygons, the grid or local-grid
partition, the size field, the edge-fan parameters) and returns:

1. **The band region.** Every grid cell (or block) that is cut by an oblique edge, or lies within the
   band depth of one, is removed. Use the edge fan's own depth: `c₀` and the derived growth ratio over
   `EdgeCells` rows. The band region is the drawn metal over the removed cells. Its outer boundary is
   the drawn outline. Its inner boundary is a staircase of grid faces. An oblique edge is one whose
   direction is not axis-parallel to within a stated tolerance. Name the tolerance and say why.
2. **Edge rows.** For each straight oblique run of the outline, rows of rectangles rotated to it, with
   widths `c₀, c₀·r, …` exactly as the Manhattan fan produces, and lengths along the edge set by the
   along-edge pitch the size field asks for there. A polyline that approximates an arc (MCurve,
   MRadial, an octagonal spiral) is a sequence of short straight runs, each with its own rows.
3. **Gap triangles.** What is left between the rows of neighbouring runs (the wedge at a joint), and
   between the last row and the grid's staircase, is triangulated. It is a constrained triangulation
   of a small polygon, with every constraint edge kept, sized by the interior pitch, and with a
   neighbour-size ratio of at most 2. **Grid faces are constraint edges with their vertices fixed**,
   so the interface with the grid is conforming by construction.
4. **Narrow lines.** Where the metal across an oblique run is narrower than two band depths, the band
   spans it wall to wall. It is cut into `MinCellsAcrossConductor` rotated rows across, measured in the
   run's own frame. A narrow curved line becomes a ribbon of rotated rectangles and joint triangles and
   cannot be severed, however coarse the grid.

Determinism rules, on `Em3dPolygonTriangulation`'s terms: no hash ordering, fixed tie-breaks by input
index, named constants, exact orientation predicates, and the same elements bit for bit on every
platform. **Translation-invariant**: the band is anchored to the artwork. **Rotation-covariant where
the grid allows**: a straight line rotated by θ gets the same rows in its own frame.

## Fixtures

The shipped PCells that produce non-Manhattan metal, at their default parameters, on the FR-4 and
GaAs starter stacks: `MCurvePCell`, `MRadialPCell`, `MMiterPCell`, `MBendPCell` (mitred), `MTaperPCell`,
`MKlopfPCell`, and the octagonal spiral among `MmicPCells`. Add three synthetic ones, generated in
code:

- a straight line of width w at 15°, 30° and 45°, with Manhattan feeds at both ends;
- a narrow (≤ 2 cells across at the default pitch) 90° arc of 16 segments: today's severance case;
- a chamfered rectangular pad, which is discussion 95's own picture.

## What to measure

Per fixture and stack, for `Staircase`, `Conformal` (cut cells) and the band:

| Column | Meaning |
|---|---|
| N | basis count (horizontal), the number the unknown ceiling budgets |
| band elements | rotated rectangles / triangles |
| min angle | smallest triangle angle; compare with brief 1's G3 bound |
| max neighbour ratio | largest size ratio across a shared edge |
| area error | ∑ element area against the drawn area, relative |
| local width error | worst and RMS along each oblique run, measured as `CLAUDE.md` §5 measured it for the staircase (17–24 % worst today) |
| severed | whether any conductor splits into disconnected element sets |
| mesh time | wall time of the band step |

And for the rotated-line fixtures, the band's row count and row widths in the line's own frame, against
the 0° line's fan.

## Gates

- **G1 — coverage and conformity.** Area error at round-off. Every band–grid interface edge is shared
  exactly. Width error at round-off on every straight oblique run.
- **G2 — quality.** No angle below brief 1's bound. Neighbour ratio ≤ 2. Report any fixture that needs
  a relaxation, and why.
- **G3 — never severed.** The narrow arc and every PCell are connected at every mesh density tried
  (cells/λ 10, 20, 40, and three `MinCellsAcrossConductor` values).
- **G4 — robust.** No failure, no exception and no fallback on any fixture at any density. If the
  in-house constrained triangulation cannot do this, stop and report. That is the owner decision
  `brief-pcm-0-overview.md` leaves open (an outside package).
- **G5 — cost.** N for the band is reported beside the staircase and cut-cell N. No pass mark: brief 3
  judges cost against accuracy. Mesh time stays a small fraction of today's mesh time on the same
  fixture.

## Deliverables

- The tables, in `src/Engine/Mom/RESOLVED.md` §PCM-2.
- PNGs of the band on each fixture (a scratch SVG/PNG of the elements over the outline), looked at and
  listed in the note. The chamfered pad sits beside discussion 95's picture.
- The tolerance for "oblique", the band-depth rule as built, and any quality relaxation, written as
  decisions for brief 5.

## Out of scope

Bases, fill, solve, ports, vias, multi-level (each level's band is independent here; brief 6 joins
them), the UI mesh view.
