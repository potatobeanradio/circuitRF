# Brief series PCM — a planar mesh that follows the drawn outline

**Goal.** Curved, angled and chamfered metal is meshed as drawn. A narrow curved line is never
severed by its own mesh. An oblique edge gets the same row of narrow edge cells a Manhattan edge gets.
A via footprint stops forcing fine cells across both of its levels. And none of this costs the
structured interior that makes today's fill cheap.

GitHub discussion 95 asks for a planar mesh made of quadrilaterals and triangles that follow the
outline, with a row of narrow cells along conductor edges, coarse cells where the current varies
slowly, refinement only where geometry or frequency needs it, and vias modelled on their outline.
The motivating designs are MMIC passives: spiral inductors with pads and power dividers with curved
lines.

## Where the product stands today

Two of the five things asked for already ship. Three do not.

| Asked for | Today | Where |
|---|---|---|
| Coarse cells where the current varies slowly, with neighbours of comparable size | **Ships.** The local grid (2:1 balance) is the product default since PMS-7. Rooftop merging covers a setup that turns it off | `PlanarLocalGrid`, `PlanarRooftopMerge`, `RESOLVED.md` §PMS-4…7 |
| Refinement only where geometry or frequency needs it | **Ships**, for Manhattan artwork. The local grid keeps a gridline only near the feature that raised it, and the pitch field sizes along and across a line separately | `PlanarMeshPitchField`, `CurrentModel` |
| Cells that follow a curved or oblique outline | **Partly.** Conformal cut cells exist and ship OFF (`PlanarBoundaryCells.Staircase`). One straight cut per cell. A cell touched by two polygons, by a hole ring or by a reflex vertex falls back to the staircase. A shallow oblique rim can decline a whole rooftop (R-cut-4, 17.3 % of a feed's width at 20 cells/λ). The far field and a port both refuse a cut cell | `PlanarCellRegion`, `RooftopSupport`, `CLAUDE.md` §3.2, §4 |
| A row of narrow cells along every conductor edge | **Manhattan edges only.** The edge fan grades an axis-parallel edge. An oblique edge is staircased, and a fan on a staircase was measured to buy nothing (the "curved-edge negative result") | `CLAUDE.md` §6 |
| Vias on their outline | **No.** A via is a rooftop in z with uniform current over its footprint, and the footprint is emitted as hard gridlines on every level | `ViaFootprintPlan`, `CLAUDE.md` §3.2 |

A staircased taper has 17–24 % worst local width error, while its total area is within 0.5–0.6 %. A
staircased mitre can sever a coarse conductor (PCAL5). Both are recorded in `src/Engine/Mom/CLAUDE.md`
§5 and `RESOLVED.md` §PCAL5.

## Why triangles were out of scope, and why that reason has expired

`docs/design/mom-engine.md` §10 and `brief-conformal-boundary-cells.md` §1 kept triangles out because
they would give back L8c's main advantage: the inner integral of every Galerkin pair is closed form,
so only the outer one is numerical. When that was written, the closed forms existed only for
rectangles.

**That is no longer true.** `PolygonIntegrals.CoresXY`, built for the cut cells, gives the same six
closed-form inner integrals (`∫∫1/R`, `∫∫ln r`, `∫∫r` and their first moments) over any simple
polygon, by reduction to a sum over its edges. A triangle is a polygon. So is a rectangle rotated to
follow an oblique edge. The fill a triangle needs is already built and tested. What remains is the
outer rule on a triangle, the near-singular outer integrand for touching pairs, and the bookkeeping.
Brief 1 measures exactly that before anything else is committed.

A cross-level pair has no `1/ρ` at all (`SingularExtraction`, MIM-3). Only same-level pairs need the
closed forms.

## The approach, and why it beats a fully unstructured mesh

**D1 — A structured interior, with a conforming band at the rim.** The interior stays what ships
today: rectangles and local-grid blocks, ordered and classified as today. Only the metal near an
oblique or curved edge is removed from the grid and re-meshed as a **conforming band**:

- **Edge rows.** Along each straight oblique segment of the outline, rows of rectangles **rotated to
  that segment**, graded exactly as the Manhattan edge fan grades (same `c₀`, same `EdgeCells`, same
  derived growth ratio). A rotated rectangle is a rectangle in its own frame, so its rooftop half is
  the familiar one: constant divergence, affine current.
- **Curved rows** on a circular arc (decided after PCM-2, `RESOLVED.md` §PCM-2): both edges flattened at one angular
  step, the straight line's own rows across, every cross-cut radial through the arc's centre. Each cell is a trapezoid
  whose cuts meet at the centre, which carries an affine, conforming current along the curve. The band's triangles cost
  13–315× the staircase on curves, and curved rows bring that back below the staircase.
- **Triangles** where segments meet (a curve, a chamfer corner, a mitre), and in the transition from
  the edge rows to the interior grid. They follow a size field taken from the interior pitch, with a
  neighbour-size ratio of at most 2, as the local grid's balance already enforces.
- **The band's inner boundary is the grid's own cell faces.** Where a band triangle meets an interior
  cell, the shared face is split into segments. That is the same construction PMS-4 already uses for
  a rooftop across a refinement step: one basis per segment, with the coarse side's half-support the
  strip the segment spans (`PlanarBasis.SegmentLo/Hi`, `PlanarLocalGrid.Supports`).

**D2 — One edge basis over three half-support kinds.** A basis lives on one shared edge between two
elements. Each half is an axis-aligned rectangle (today's rooftop half), a rotated rectangle, or a
triangle (the standard edge-to-opposite-vertex half). Every half carries unit total current across
the shared edge, an affine current density and a constant divergence pulse of ±1/area. The normal
current is continuous across the edge by construction, so a rectangle half and a triangle half pair
up with no line charge between them. This is the existing `RooftopHalf` contract widened, not
replaced.

Why this beats meshing the whole layout with triangles or general quadrilaterals, which is what a
reference integral-equation code does:

1. **The interior keeps translation-class reuse.** `PlanarPairClasses` saves 2.5× (a short line) to
   30× (a long taper) of the fill on today's grid (`HISTORY.md` §P5). An unstructured interior has no
   classes. The band is O(perimeter), so most pairs stay classifiable.
2. **The interior keeps everything built on the grid**: the AIM projection, the port feeds and their
   calibration standards, the stacked regions, the local grid, and bit-identity on Manhattan artwork.
   A layout with no oblique edge produces today's mesh and today's `.snp`, bit for bit.
3. **Rotated rectangles, not triangle pairs, along a straight edge.** A row of rotated rectangles has
   about half the unknowns of the same row cut into triangles, and it carries a uniform current along
   the edge exactly, where a triangle pair can only approximate it. General (non-parallelogram)
   quadrilaterals are not used: their divergence is not constant, which breaks the closed-form inner
   integral for no gain over a rotated rectangle plus triangles.
4. **An oblique edge is graded by the same rule as a Manhattan one.** A 45° line and a 0° line of the
   same width get the same number of edge rows at the same widths. That makes rotation a usable
   **oracle**: γ, Z₀ and α of a line must not depend on its angle. Brief 3 gates on that.
5. **Vias on their outline, chosen by the physics** (brief 7). A wall model puts the vertical current
   on the footprint's perimeter, where skin effect puts it. A footprint fan-triangulated from its
   centre gives one wall basis per outline edge and needs no hard gridlines on either level.
6. **Optional a-posteriori refinement driven by the solved current** (brief 8). A fixed a-priori
   density is how planar meshes are usually set. Here Z is complex-symmetric, so the adjoint solution
   for any S-parameter target is the forward solution of another port and costs no extra solve. A
   target-weighted error indicator is therefore cheap, and the mesh can be refined until S stops
   moving.

## The briefs, in order

| Brief | What | Kind | Depends on |
|---|---|---|---|
| `brief-pcm-1-spike-polygon-fill.md` | Fill accuracy and cost on triangle and rotated-rectangle halves, including touching pairs and mixed rectangle–triangle pairs. **Go/no-go for the basis** | Spike | — |
| `brief-pcm-2-spike-rim-band-mesh.md` | A standalone band mesher on the shipped non-Manhattan PCells: element quality, determinism, conformity with the grid, unknown counts. No solve. **Go/no-go for the mesher** | Spike | — |
| `brief-pcm-3-spike-rotation-oracle.md` | End to end on a prototype: γ, Z₀ and α of an oblique line against the same line at 0°, staircase and cut cells alongside. **Go/no-go for the series** | Spike | 1, 2 |
| `brief-pcm-4-edge-basis-and-fill.md` | The production basis and fill: half-support kinds, outer rules, touching pairs, ordering contract, translation classes, Manhattan bit-identity | Build | 3 (go) |
| `brief-pcm-5-rim-band-mesher.md` | The band in `SurfaceMesher`: edge rows, transition triangles, local-grid interface, narrow curved lines, report counters | Build | 3 (go), 4 |
| `brief-pcm-5b-band-speed-and-cost.md` | The band on drawn boards: an incremental, indexed triangulator; a local size field; arcs matched over their common range; chained near-collinear chords (spike first); sliver and end-column quality; MRadial and MKlopf measured | Build + spike | 5 |
| `brief-pcm-6-consumers.md` | Current density, mesh view, far field, DC point, AIM, multi-level and stacked regions, ports and standards, refusals | Build | 4, 5 |
| `brief-pcm-6b-band-on-layered-stacks-and-aim.md` | Part A: the band fill on the general kernel (layered stacks with MIM-8's shallow images, several levels, vias beside a band). Part B: the band in the accelerated solve (projection from polygon moments, the near correction, the bordered operator) | Build | 6 |
| `brief-pcm-7-via-walls.md` | Part A spike: a wall basis on the footprint outline against today's via and a 3D reference. Part B build, if A says go | Spike + build | 5 |
| `brief-pcm-8-adaptive-refinement.md` | Part A spike: a target-weighted indicator from the solved current. Part B build: an opt-in refine-until-S-converges loop | Spike + build | 6 |
| `brief-pcm-9-defaults-and-docs.md` | Default, panel, `.cem` key, CLI/MCP reference, user page, the every-example table, and what happens to cut cells | Build | 6 (7, 8 if built) |

Briefs 1 and 2 are independent and can run in either order. Brief 3 decides whether 4–6 are built.
Briefs 7 and 8 each stand on their own spike and can be dropped without touching the rest.

## Decisions already made

- **D1, D2** above.
- **D3 — Nothing shipped moves unless a brief says so.** The band ships behind a third value of the
  existing control, `PlanarBoundaryCells.Band`, beside `Staircase` and `Conformal`. A mesh with no
  oblique edge is bit-identical in all three. The product default is brief 9's decision, on evidence.
- **D4 — Ordering contract kept.** R-msh-2 / R-via-5 hold: all horizontal bases before all vertical
  ones, integer ordering, no set or dictionary iteration on the basis path. Band elements are ordered
  after the grid cells of their level, in a fixed generation order.
- **D5 — Ports stay on Manhattan feeds.** A port's feed window and its `EndRunHeights` stretch stay on
  the grid, exactly as rooftop merging already keeps them elementary. A port on an oblique edge is a
  named refusal, as a port on a cut cell is today. `PlanarFeedExtension` already grows a Manhattan feed.
- **D6 — Accuracy references are independent of the band.** The rotation oracle (brief 3) uses the
  same kernel on a 0° line, which is Manhattan and already validated. Kernel A's quasi-static Z₀ is a
  second reference. A short 3D cross-check is allowed for vias (brief 7) and never required elsewhere.
  Reflections are compared as complex VSWR (`RfHelpers.VswrFromGamma` / `VswrFromZ`) with |ΔS| beside
  it, as the root `CLAUDE.md` requires.
- **D7 — The triangulator is written in this repository.** The band is thin, local and mostly rows,
  so it does not need a general-purpose quality mesher. Rows are built directly. Only the gaps left
  between rows and the grid are triangulated, as a constrained triangulation of a small polygon with
  a size field, deterministic and bit-identical across platforms on `Em3dPolygonTriangulation`'s
  terms. Orientation tests use exact predicates. Brief 2 measures whether that holds up. If it does
  not, the owner decides on a package (see below).

## Considered and not taken

- **Triangles everywhere.** Gives up D1's three advantages (classes, the grid's consumers, Manhattan
  bit-identity) to mesh metal that is already meshed well.
- **Extending cut cells** (several cuts per cell, accepting nearly-swept supports). A cut cell keeps
  the grid's pitch along an oblique edge, so it gives no edge row there and cannot stop a narrow curved
  line from being severed. R-cut-4's all-or-nothing anchoring is structural to it.
- **An edge-singular basis** (a current that rises toward the edge in one cell, instead of rows of
  narrow cells). Its conductor loss diverges on a zero-thickness strip unless a thickness cutoff is
  added, and the loss figure is one of the things discussion 95 asks to improve. Edge rows get the
  resistance by resolution and use the existing surface-impedance path. It can be a later spike.

## Open for the owner

- **After brief 2:** if the in-house constrained triangulation is not robust on the PCells, whether to
  take a permissively licensed managed package for it (a constrained Delaunay library under MPL-2.0
  exists; MPL is file-level copyleft, so its files would keep their own licence inside an MIT repo).
- **After brief 3:** go or no-go for briefs 4–6, on the rotation table.
- **Brief 9:** whether `Band` becomes the product default, and whether `Conformal` (cut cells) is kept,
  hidden or retired once `Band` exists.
- **Brief 8:** whether adaptive refinement is offered at all. It multiplies run time by the number of
  passes, even when each coarse pass is cheap.

## Rules that apply throughout

- **Tests:** one per claim, named classes only. Never the full suite and never all of `Ui.Tests`. No
  new `Category=Benchmark` test and **no timing assertion**: assert counters, flags and shapes, and
  report wall time in the completion note.
- **Measure with a scratch harness**, not the benchmark tier. EM solves in gates use small fixtures, a
  few frequencies, minutes at most. One EM solve at a time on the machine, nothing built beside it, and
  a memory watchdog on the real process id.
- **No commercial tool or PDK names anywhere.** Describe methods in our own words.
- **UI work is checked visually** with `tools/UiSnapshot` (the mesh view and the EM panel), and the
  PNGs are looked at and listed in the completion note.
- Findings go in `src/Engine/Mom/RESOLVED.md` (engine) or `src/Ui/Layout/Em/RESOLVED.md` (panel),
  never `CLAUDE.md`. A phase narrative goes in `src/Engine/Mom/HISTORY.md`.
- When the band changes a rule written in `src/Engine/Mom/CLAUDE.md` (§4's "triangles/RWG out of
  scope", §6's curved-edge negative), the completion note says which line is now stale, and the owner
  updates it.
