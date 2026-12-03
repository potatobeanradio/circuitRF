# Brief series BST — the band on via-stacked metal, round vias and films

**Goal.** The conforming band (series PCM) meshes MMIC artwork as drawn, not only single-level microstrip. Three things
keep it off that artwork today:
- a line drawn as two metal levels joined by a via layer along its whole length;
- a round or many-sided via;
- a resistive film.

Remove all three without giving up what the band and the stacked-region work already measured.

## Where the product stands today

The band ships as the product default since PCM-9. It works on single-level artwork: every shipped divider, filter and
taper meshes its curved and angled edges as drawn. A field test on GaAs MMIC layouts gets no band at all. The run log
reads:

> Boundary cells = "Band": 16 polygon(s) are not axis-aligned, but every place the band would have gone is a port's feed
> window, a via footprint, a stacked region or a film, so they are STAIRCASED there, as under "Staircase".

The mesh is identical to Staircase. In many MMIC processes almost every transmission line and spiral trace is built this
way, so on that artwork the band currently changes nothing.

| Artwork | What happens today | Why | Where |
|---|---|---|---|
| A line on lower metal + via layer + upper metal, the via along the whole line | **Staircased.** Both levels are meshed, the via is a SOLID footprint with a vertical basis per cell, and the band vetoes every footprint cell and the cell around it | The via is long and non-convex, so it is never a wall (`PlanarViaWallPlan.Eligible`: convex, ≤ 16 vertices, extent ≤ 4 × length). A narrow line is never a stacked region either (`StackedRegionMinCells` = 18 cells across, then a rim eroded off) | `SurfaceMesher.BuildBand`'s veto, `PlanarStackedRegions.Find`, `PlanarViaWalls.cs` |
| A round or polygonal via (a backside via drawn as a 32- or 64-gon) | **Solid**, so its footprint and ring veto the band | More than `MaxWallVertices` (16) vertices; or not strictly convex | `PlanarViaWalls.cs` header |
| A thin-film resistor on a level | **Staircased** where the film is | Film cells veto the band (`Film >= 0`) | `SurfaceMesher.BuildBand` |

The stacked line costs twice over. The band is off, and the line also carries two levels of horizontal unknowns plus a
vertical basis on every footprint cell. That is current which hardly flows vertically anywhere along a uniform line.

## The approach

**D1 — A via-stacked conductor is ONE conductor, on its LOWEST level, decided from the drawn geometry.** Where a via
entry's drawn region joins metal on its two levels, the stack is meshed as one sheet:
- it sits on the lowest joined level;
- it carries the joined levels' sheets in parallel;
- the upper level's metal and the via are removed over it.

This is PMS-3's model, which is already in the product (`RESOLVED.md` §PMS-3 §2):
- Keeping the lowest level measured **18× closer to the full solve at RF** than keeping the top level: 3.9e-5 against
  6.7e-4 at 1 GHz.
- Keeping the top level would put a MIM capacitor's plate at the wrong height.

What is new is that the decision is made on the **polygons, in the extractor**, not on grid cells after meshing. Two
consequences:
- It works at any width and on any outline, including a curved 15 µm line, where PMS-3's cell rule (18 cells across, a
  rim eroded off) can never apply.
- The merged conductor is an ordinary single-level polygon by the time the mesher sees it. The single-level band (PCM-5)
  applies **unchanged**, with no new basis and no new fill.

The extractor is where films are already clipped. Clipper2 is a `src/Design` dependency, not an Engine one
(`RESOLVED.md` §EM-TFR).

The two-level model is kept, as today, only at a **joint**: where metal continues on one level alone, where other metal
crosses above the stack, or where another via group shares the area. These are small, usually Manhattan, and the band
steps aside there exactly as it does now.

**D2 — Round and polygonal vias become walls** (brief 3). A finely flattened circle is re-flattened to a measured
vertex count. If the protected-edge triangulation PCM-7 shipped (not the original fan) handles a non-convex footprint,
the convexity rule is relaxed. A via joining two metal levels over a large area is a plate joint, not a wall. D1 already
covers it: it is a stacked conductor.

**D3 — A band element carries a film's sheet class** (brief 4). The film's outline becomes a constraint of the band's
rows and triangles, so every element is wholly film or wholly metal. Since EM-TFR, a Gram slot already holds two sheet
classes. D1 keeps the LOWEST level, which is the level a thin-film resistor contacts in the processes this targets.
Under D1 a film and a merged stacked arm therefore end up on the same level.

**D4 — Nothing shipped moves unless a brief says so.** Artwork with no via-stacked conductor, no qualifying round via
and no film meshes bit-identically. D1 sits behind a new engine setting, `PlanarMeshSettings.StackedConductors`
(default off in the engine, like `StackedRegions` was). Brief 5 decides the product default, on evidence. A `.cem` omits
the key at its default. `EmSnpProvenance.MeshHash` gains a term only when the merge acts on something, as `BandActsOn`
does for Band.

**D5 — The accuracy references are independent of the merge.** A STRAIGHT stacked line is Manhattan. Today's full
two-level model, with the via solid, is the validated reference for what the merge throws away, and needs no band to
compute. The curved and full-circuit fixtures add one short 3D solve each, as PCM-7 Part A did. Reflections are compared
as complex VSWR (`RfHelpers.VswrFromGamma` / `VswrFromZ`), with |ΔS| beside it and the pairwise matrix between every
pair of models.

## Why not meshing both levels with the band and vertical current between them

That is the literal way to put the band on a stacked line. It needs:
- band rows on both levels;
- a vertical basis on every band element: a rooftop in z over a triangle, a rotated rectangle and a curved-row trapezoid;
- new via × band and vertical × vertical fill blocks over polygon footprints;
- the two levels' band meshes kept identical so the vertical bases pair up.

That is twice the horizontal unknowns, plus a vertical basis per element, to carry vertical current a uniform stacked
line hardly has. PMS-3 measured the merge at 1.68–2.42× fewer unknowns on real chips, with S within 4e-4 of the full
model. **It is kept as the fallback** if brief 1's gate (a) fails, and is then the owner's decision.

## The briefs, in order

| Brief | What | Kind | Depends on |
|---|---|---|---|
| `brief-bst-1-spike-stacked-line-model.md` | The merge's model error on a straight stacked line against today's full model; band + merge on a curved line and a stacked Wilkinson against the staircase and a 3D reference; joints; which outline and which conductances the merged sheet takes. **Go/no-go for brief 2** | Spike | — |
| `brief-bst-2-stacked-conductors.md` | The merge in `PlanarExtractor`, the joints, ports on a merged level, every reader, the note that says which veto fired | Build | 1 (go) |
| `brief-bst-3-round-and-polygonal-via-walls.md` | Part A: how many wall panels a round via needs, and whether convexity is still required. Part B: re-flattening and the relaxed rule | Spike + build | — |
| `brief-bst-4-films-in-the-band.md` | Film outlines as band constraints, the film sheet class on band elements, the film veto removed | Build | — |
| `brief-bst-5-defaults-docs-and-example.md` | Product default of `StackedConductors`, panel and `.cem` key, docs, the every-example table, a stacked MMIC example, and a reply drafted for the discussion | Build | 2 (3, 4 if built) |

Briefs 3 and 4 are independent of 1–2 and of each other, and can run in any order. Each can be dropped without touching
the rest.

## Decisions already made

- **D1–D5** above.
- **The kept level is the lowest.** It is not re-opened unless brief 1 measures it wrong on a LINE. PMS-3 measured it on
  a plate.
- **Ports stay on the grid** (PCM's D5). A port on a merged stack resolves on the kept level (brief 2). A port on an
  oblique edge is still a named refusal.
- **PMS-3 is untouched.** It runs after the merge, on what remains. Whether the geometric merge makes the cell-based
  stacked regions redundant is reported in brief 2, and retiring them is the owner's call.
- **The harness is `tools/PcmBandSpike`**, with a `--bst` mode. It is not committed beyond what PCM already committed.

## Considered and not taken

- **Lowering `StackedRegionMinCells` or the rim.** Measured as a narrow window (`RESOLVED.md` §PMS-3 §4). The rim erosion
  that keeps a region away from everything outside it would erase a narrow line entirely.
- **A wall along a long via's outline.** A wall puts vertical current on the footprint's perimeter. A via along a line
  carries almost no vertical current, and what it does carry is at the ends, not along the flanks. It would add panels
  along the whole line and keep both levels.
- **Treating the via as an extra level.** The via layer between two metals is the barrel. The extractor already puts its
  cross-section on any level it passes (`AddSpan`). An extra meshed level adds unknowns for nothing D1 does not already
  capture.

## Open for the owner

- **After brief 1:** go or no-go for brief 2; if no-go, whether to build the two-level band instead.
- **Brief 5:** whether `StackedConductors` is on by default. Turning it on changes the mesh, and so the provenance hash
  and the results, of every existing design with a stacked line, on Staircase as well as Band.
- **After brief 2:** whether PMS-3's cell-based stacked regions are retired.

## Rules that apply throughout

- **Tests:** one per claim, named classes only. Never the full suite and never all of `Ui.Tests`. No new
  `Category=Benchmark` test and **no timing assertion**. Assert counters, flags and shapes, and report wall time in the
  completion note.
- **Measure with a scratch harness**, not the benchmark tier. EM solves in gates use small fixtures, a few frequencies,
  minutes at most. One EM solve at a time on the machine, nothing built beside it, and a memory watchdog on the real
  process id. A 3D reference is one short solve per fixture, watchdogged.
- **No commercial tool or PDK names anywhere.** Fixtures use the shipped generic GaAs technology
  (`mmic-GaAs_2LM_100um.ctech`: Metal1, Metal1-Metal2 Post, Metal2, Resistor, Backside Via).
- **UI work is checked visually** with `tools/UiSnapshot` (the mesh view and the EM panel), and the PNGs are looked at
  and listed in the completion note.
- Findings go in `src/Engine/Mom/RESOLVED.md` (engine), `src/Design/RESOLVED.md` (extractor) or
  `src/Ui/Layout/Em/RESOLVED.md` (panel), never `CLAUDE.md`.
- When a brief changes a rule written in `src/Engine/Mom/CLAUDE.md` (§3.2's band veto list, §4's `StackedRegions` row),
  the completion note says which line is now stale, and the owner updates it.
