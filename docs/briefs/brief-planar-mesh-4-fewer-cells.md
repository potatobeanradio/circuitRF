# Brief PM-4 — planar meshes: turns that must not join, and the same accuracy from fewer cells

Separate from `brief-em-p13-multilevel-point-time.md` (time at a given mesh) and `brief-thick-planar-metal.md`
(what the metal model leaves out). If thick metal gets a "go", edge cells matter less on thick levels: settle that
first, or keep this brief to Part 0 and the round-metal item.

## Part 0 — a defect to fix first: a turn joined to the next one's post, with no warning

A general 3.5-turn octagonal spiral with a crossover, band on, no edge cells, on the shipped two-metal GaAs technology:

| Cells across | Unknowns | L at 2 GHz | Turns the current goes round |
|---:|---:|---:|---:|
| 2 | 2,267 | 2,419 pH | 2.5 |
| 3 | 4,295 | 2,380 pH | 2.5 |
| 4 | 7,431 | 3,582 pH | 3.5 |

- **Where.** At the crossover's inner post. A grid cell of the next turn shares an edge with a triangle of the post's
  pad, and gets a rooftop. The two are drawn about 3 µm apart at a corner, and the thickness correction narrows that.
- **Why the guard misses it.** `RemoveJoinsAcrossGaps` was written for two grid cells. Here one side is a triangle of the
  post's outline.
- **Why nothing warns.** `PlanarMeshConnectivity.Check` asks whether the two pieces meet within a cell's size, and so close
  a gap probably passes that test. Confirm it.

**Fix:** apply the same rule to every horizontal basis, whatever shape its two cells have, and make the check follow the
metal rather than the distance. **Gate:** the spiral above keeps 3.5 turns at 2, 3 and 4 across, L agrees within 3 %
between 3 and 4, and restoring the old rule makes the check warn. A test walks the shortest path through the bases from
the port to the inner post, which is how this was found.

## Why

A general 2.5-turn square spiral with a crossover, on the same technology, 3 cells across, local grid with band:

| Edge cells | Cells | Unknowns | Peak Q |
|---|---:|---:|---:|
| none | 873 | 1,472 | 33.4 |
| 1 | 3,095 | 5,793 | 26.2 |
| 3 | — | 7,160 | 26.3 |

Edge cells are needed, and they cost four times the unknowns. In the mesh with one:

- **26 % of the cells are under 2.5 µm on both sides, and cover 2.2 % of the metal.** Of those 811 cells, 501 are at
  the bridge and its two posts and 310 are elsewhere. Without edge cells there are 20.
- **Asking for 1 or 2 edge cells gives as many unknowns.** Growth from the finest cell to the bulk pitch adds cells
  the setting does not count.

## Part A — measure

1. **Where the unknowns are.** For the square spiral, a round spiral and a plain line, count the unknowns at the
   bridge and posts, the corners, the straight edges and the interior.
2. **What each group buys.** Coarsen one group at a time and report the move in L, R and Q, with |ΔS| and VSWR against
   the full mesh. A group that moves Q by less than 0.5 % is a candidate.
3. **The bands that fall back.** On round outlines at 2 cells across, a band region can fail to triangulate and is left
   as steps. The constrained segments reported are about 1e-6 µm long, which suggests points that should have been
   merged. Build a round spiral that shows it.

## Part B — build only what Part A supports

- **Bridges and posts:** stop two levels' edge fans from crossing over a post, or cap the fan there at the post's own
  size.
- **Corners:** where two fans cross, grade toward the corner once instead of making their full product.
- **Growth:** let the fan reach the bulk pitch in fewer steps, and make the setting count every graded cell, or say in
  the notes how many were added.
- **Round metal:** merge points closer than the snap distance before triangulating, so bands stop falling back.

## Gates

- **Square spiral with one edge cell: at most 3,500 unknowns**, peak Q within 1 % and L within 0.3 % of today's.
- **Round spiral at 2 across:** no band falls back.
- Edge cells off: every existing mesh is bit-identical.
- Existing line and loss goldens hold within their tolerances. A golden that moves is explained, not re-blessed.

These counts are goals to test. If Part A shows the cells are earning their keep, write that down and stop.

## On completion

Findings go in `src/Engine/Mom/RESOLVED.md`. Update the *Edge cells* text in `em-setup.md` if what the number means
changes.
