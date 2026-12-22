# Brief series BST — the band on via-stacked metal, round vias and films

**Goal.** The conforming band (series PCM) meshes MMIC artwork as drawn, not only single-level microstrip. Three things
keep it off that artwork today:
- a line drawn as two metal levels joined by a via layer along its whole length;
- a round or many-sided via;
- a resistive film.

Remove all three without giving up what the band and the stacked-region work already measured.

## Status after BST-1 (2026-12-03)

**BST-1 measured D1 as a no-go, and brief 2 is not built.** One sheet on the lowest level, carrying the joined levels in
parallel, puts a 20 µm GaAs stacked line's Z_c 4.5 % and β 2.5 % high against today's two-level model. That model
converges to S11 VSWR 1.0002 under a refinement step; the merge reads 1.06–1.10. No outline, via-metal term or
equivalent width closes it. A 20 µm line on 100 µm GaAs is mostly fringe field, and two levels 6 µm apart keep part of
it in the gap. PMS-3's "18× closer" was measured on a plate, where the field under the plate dominates. On the curved
line the merged band was further from a 3D reference than today's staircase. Detail: `src/Engine/Mom/RESOLVED.md`
§BST-1.

What follows from it:
- **Stacked lines stay on today's two-level model, staircased.** The two-level band (below) would give them the band
  at the full model's accuracy. It is estimated at about 7,550 unknowns on BST-1's arc against today's 5,415. It
  removes a staircase error measured at S11 VSWR 1.02–1.04 there. **Deferred** until a design shows that error
  matters.
- **BST-1 also found four faults in today's model of a stacked line**, independent of the band. Brief 6 fixes them,
  and it comes first:
  - a de-embedded run above the quasi-static crossover is silently wrong;
  - a wider top metal is refused by the feed clearance;
  - a solid post carries no lateral current (DC R 40 % high);
  - a line over about 1 mm is refused at 30 GHz.
- **Briefs 3 and 4 are unaffected.** On BST-1's stacked Wilkinson every 32-gon backside via failed only the vertex
  count, which is brief 3's subject. Together, 3 and 4 give the band everything on MMIC artwork except the stacked
  lines.
- **Brief 5 shrinks** to the docs, the example and the discussion reply for briefs 3, 4 and 6. There is no
  `StackedConductors` default to decide. The reply says plainly that stacked lines stay staircased, and why.

## Status after BST-5 (2026-12-03)

Briefs 1, 3, 4, 5 and 6 have landed. The band now meshes round backside vias (3) and films (4) on MMIC artwork. Stacked
lines stay on the two-level model, staircased, and that model is corrected (6). **Of the three things the discussion
asked for, the one it ranked first is not done.** Building the stacked example for brief 5 found two more things that
stop an ordinary GaAs MMIC layout whatever the boundary-cell model (`RESOLVED.md` §BST-5 §3):
- **Ground vias far apart are refused above about 10.6 GHz.** A 20 GHz divider's backside vias are about 2.8 mm apart,
  past G_A^zz's validated ρ/λ 0.1 for a via through the whole substrate. Brief 7.
- **A stacked divider is about 4× the unknowns of the same divider on one level** (24,145 against 6,196, ~17 GB a
  point). Brief 8.

The example was not shipped (owner's decision). **The reply to the discussion waits until briefs 7 and 8 have landed.**

## Status after BST-7 (2026-12-04)

**Ground vias far apart are no longer refused.** The fit is wrong out there for a via through the substrate, but by a
part in 10⁶ of the block, and S did not move (`RESOLVED.md` §BST-7). The owner chose to take the direct kernel for the
via pairs past their range rather than widen the limit. It costs about 10 s a pair a frequency point, whatever N is.
The stacked divider now meshes and estimates at 30 GHz; its size (24,145 unknowns, 7.8 GB a point) is brief 8.

## Status after BST-8 (2026-12-04)

**A stacked line carries fewer unknowns, and a multi-level accelerated run is asked about rather than refused**
(`RESOLVED.md` §BST-8). A solid post keeps its vertical current at its ends, bends, joints, ports and beside a stacked
region, and once every λ_g/15 between (product default, `PostVerticalsPerWavelength`). S moves by a VSWR of at most 1.003
at 30 GHz and the fill gets faster. A multi-level mesh now takes the accelerated solve's ceiling; past the machine by the
operator's estimate, or when that estimate is only a lower bound, Simulate asks (Simulate Anyway / `--force`).

**The stacked divider still does not run on a 16 GB machine.** F3 drops from 24,145 to 21,218 unknowns (about 16 GB a
point dense), and accelerated at 20 GHz it passed 9 GB in two attempts before the watchdog stopped it, against an
estimate of at least 5.3 GB. Such a run now warns before it starts.

**This closes the series as briefed.** What it leaves:
- **Stacked lines are still staircased.** The two-level band (above) is the one thing the discussion ranked first.
  BST-8 removed most of the post's vertical unknowns, which was half its cost, so it is now brief 9
  (`brief-bst-9-two-level-band.md`).
- **A stacked divider needs more memory than a 16 GB machine has**, dense or accelerated. Reducing it further would be a
  new brief (the accelerated near field, which is what does not fit).
- **The reply to the discussion** is due now, and is not posted without the owner's approval.

## Status after BST-13 (2026-12-04)

**The two-level band is ON by default** (owner decision, on gates loosened from BST-13's; `RESOLVED.md` §BST-13). The
cross-level entries now match a reference to 8e-8, the 45° run meshes the same way at every length, and β is within
0.9 % of the 0° line at 15° and 0.3 % at 45° (the staircase: 0.9–1.2 % high). Z_c is no closer than the staircase's
(VSWR up to 1.015 at 15°, 1.021 at 45°). On the stacked Wilkinson (F3) every line is now banded, but N rises 21,218 →
23,085. **Next: BST-14**, which attributes that increase and looks for reductions, and fixes the accelerated solve's near set on a
two-level band (`Pcm6bBandAimTests.B3` reads 1.31e-3 and is skipped until then).

## Status after BST-12 (2026-12-04)

**The two-level band is built and ships OFF** (`"TwoLevelBand": true` in a `.cem`; `RESOLVED.md` §BST-12). At the
default 4 cells across on 15° and 30° it passes every oracle figure (β within 0.40 %, α within 0.009 dB/mm and closer
than the staircase, Z_c within VSWR 1.011), DC on two levels is within 0.12 %, and F2 converges 4→6 across to S11 VSWR
1.004 at 1.38× the staircase's N. It fails gate (a) at 6 across (α up to +0.029 dB/mm at 30 GHz) and at 45° (β up to
+1.9 %), and both grow with frequency, which is the brief's condition for doing **BST-13 before the default**. BST-13
also needs the 45° mesher inconsistency (1 mm stacks, 0.5 mm triangles).

**Order from here: 13, then turn the default on if its oracle passes at 4 and 6 across, then the reply.**

## Status after BST-9 Part A (2026-12-04)

**The two-level band works where it reaches, and four things stop it shipping** (`RESOLVED.md` §BST-9). With vertical
bases on band elements where BST-8 keeps a post's verticals (V2), a 20 µm stacked line at 15° and 30° keeps β within
0.42 % of the same line at 0°, against about 1.1 % for the staircase. α is within 0.008 dB/mm against 0.0135, and Z_c
within VSWR 1.011, which is what the shipped single-level band reads on the same oracle. On F2 the band converges and
the staircase does not, at 1.27× the unknowns. BST-9's own gate (a) asked for PCM-3's single-level figures, which this
oracle cannot resolve, so the gates move to what a designer sees (brief 12). What stops it:
- **The band's DC network shorts long elements**, on one level too: a shipped defect. Brief 10.
- **Band triangulations can overlap** where the band meets a stacked region's edge, so F2 does not build with PMS-3 on.
  Brief 11.
- **At 45° PMS-3 takes the whole run**, and the band never reaches it. Brief 12's spike.
- **The band's cross-level entries are not converged** at 6 µm level spacing, the likely source of α's walk with
  frequency. Within brief 12's tolerance on a 1 mm line, so brief 13 is an improvement, not a blocker.

**Order from here: 10 and 11 (independent, either order), then 12, then 13 if 12's oracle asks for it, then the reply.**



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

**D1 — REJECTED by BST-1's measurement; kept here as the record of what was tried.** **A via-stacked conductor is ONE
conductor, on its LOWEST level, decided from the drawn geometry.** Where a via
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

**D4 — Nothing shipped moves unless a brief says so.** (Its `StackedConductors` setting went with D1. Brief 6's via
term carries its own setting and hash term on the same terms.) Artwork with no via-stacked conductor, no qualifying round via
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

**Brief 1's gate (a) failed, and this is now deferred** (Status, above). The case against it changed: it is no longer
"twice the unknowns for what the merge gets almost free", since the merge does not hold. It is now "about 1.4× today's
unknowns, to remove a 1.02–1.04 VSWR staircase error on a curve".

## The briefs, in order

| Brief | What | Kind | Depends on |
|---|---|---|---|
| `brief-bst-1-spike-stacked-line-model.md` | The merge's model error on a straight stacked line against today's full model; band + merge on a curved line and a stacked Wilkinson against the staircase and a 3D reference; joints; which outline and which conductances the merged sheet takes. **Go/no-go for brief 2** | Spike | — |
| `brief-bst-2-stacked-conductors.md` | The merge in `PlanarExtractor`, the joints, ports on a merged level, every reader, the note that says which veto fired. **Not built: BST-1 was a no-go** | Build | 1 (go) |
| `brief-bst-6-stacked-lines-in-todays-model.md` | The four faults BST-1 found in today's two-level model of a stacked line: a de-embedded stacked feed above the crossover, the feed clearance on a wider top metal, the post's lateral conduction, and G_A^zz's range on a long line. **Next** | Spike + build | 1 |
| `brief-bst-3-round-and-polygonal-via-walls.md` | Part A: how many wall panels a round via needs, and whether convexity is still required. Part B: re-flattening and the relaxed rule | Spike + build | — |
| `brief-bst-4-films-in-the-band.md` | Film outlines as band constraints, the film sheet class on band elements, the film veto removed | Build | — |
| `brief-bst-5-defaults-docs-and-example.md` | Docs, the every-example table, a stacked MMIC example, and a reply drafted for the discussion. Its `StackedConductors` default, panel and `.cem` key went with brief 2. **Landed without the example** (owner), and with the reply held back | Build | 6 (3, 4 if built) |
| `brief-bst-7-ground-vias-far-apart.md` | Backside vias ~2 mm apart at 20–30 GHz: measure G_A^zz's fit out there, then widen the limit by class or take the direct kernel only for the span pairs that need it | Spike + build | 6 |
| `brief-bst-8-stacked-line-unknowns.md` | The stacked line's unknown count: the transmission-line mesh, fewer vertical unknowns along a uniform post, interior merge with two-level edges, the accelerator's memory path | Spike + build | 6 (7 for F3's solve) |
| `brief-bst-9-two-level-band.md` | The band on both levels of a stacked line, the post kept: the veto lifted over a post, the post outline as a band constraint, vertical bases where BST-8 keeps them (on grid cells only, or on band elements too). Measured by the rotation oracle. **Part A measured; its Part B is now brief 12** | Spike | 8 |
| `brief-bst-10-band-dc-network.md` | The band's DC network: split a long element into atoms at its strip halves' ends, so a row is no longer a lossless bus. A shipped defect, one level or two | Spike + build | — |
| `brief-bst-11-band-triangulation-overlap.md` | Two band triangulations overlapping where the band meets a stacked region's edge; a validator that refuses it before the fill | Spike + build | — |
| `brief-bst-12-two-level-band-build.md` | The two-level band (V2) built, with gates in dB/mm and VSWR; the band against PMS-3 at 45°; V2's fill time | Spike + build | 9, 10, 11 |
| `brief-bst-13-cross-level-band-remainder.md` | The band's cross-level vector entries at close level spacing: a closed-form direct term or Δz-sized panels | Spike + build | 12 (or 9) |
| `brief-bst-14-stacked-band-unknowns.md` | Why the two-level band raises a stacked design's unknown count (F3 +9 %), attributed by cause from mesh counts, then the reductions the owner picks, measured on short runs; and the accelerator's near set on a two-level band (`Pcm6bBandAimTests.B3`, skipped until then) | Investigation + build | 13 |
| `brief-bst-15-band-low-frequency.md` | The two-level band on a curved stacked turn reads a spurious series reactance growing as 1/f below a few GHz, where the staircase is flat: attributed (charge conservation first), then fixed against the staircase and a 3D reference | Spike + build | 13 |

**Order from here: 7, then 8, then the reply.** (Was: 6, then 3 and 4 in either order, then 5; all landed.) Briefs 3 and 4 are independent of 1, 2 and 6 and of each
other. Each can be dropped without touching the rest.

## Decisions already made

- **D2, D3 and D5** above. D1 was rejected by measurement (brief 1), and D4's setting went with it.
- **The kept level is the lowest.** It is not re-opened unless brief 1 measures it wrong on a LINE. PMS-3 measured it on
  a plate. (Brief 1 measured every single-sheet merge wrong on a line, whichever level was kept, so the question is
  closed with D1.)
- **Ports stay on the grid** (PCM's D5). A port on a merged stack resolves on the kept level (brief 2). A port on an
  oblique edge is still a named refusal.
- **PMS-3 is untouched.** It stays as it is. On BST-1's arc it cost S11 VSWR ≤ 1.002 against the true two-level model,
  and saved 1,274 unknowns and 65 % of the time. It keeps a two-level rim at every edge, which is where a merge's
  error lives.
- **The harness is `tools/PcmBandSpike`**, with a `--bst` mode. It was committed with brief 1's results, together with
  the internal seam `PlanarBandMesh.StackedBandElementsForSpike` it sets, which is off and set by nothing in the
  product. Remove the seam if the two-level band is never built.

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

- **After brief 1 (answered):** no-go for brief 2. The two-level band is deferred, not built, and brief 6 comes first.
- **Brief 6:** the product default of the post's lateral conduction term. It changes the result of every design with a
  solid post joining two levels.
- **Later:** whether a design ever makes the staircase error on a stacked curve matter enough to build the two-level
  band.
- **After brief 7:** widen the range by class, take the direct kernel where needed, or both.
- **After brief 8:** which candidates are built, and their product defaults; and, if F3 then runs on a 16 GB machine,
  whether the stacked example ships.
- **Ask for a real layout** (or a cut-down one) when the reply goes out: every number here comes from our own
  stand-in.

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
