# BST-9 — the band on both levels of a via-stacked line (spike + build)

Series overview: `brief-bst-0-overview.md`. Read:
- `src/Engine/Mom/RESOLVED.md` §BST-1 (all of it: why one sheet cannot stand in for two levels, §3's 3D comparison on F2,
  §6's alternatives), §BST-6 (the post sheet: the post's lateral conduction), §BST-8 (which vertical bases a post needs);
- `src/Engine/Mom/RESOLVED.md` §PCM-3 (the rotation oracle), §PCM-6b (the band on the general kernel: several levels and
  vias beside the band, `ViaBand`'s two terms), §PCM-7/§PCM-10 (walls: vertical current on band edges, `WallFeet`) and
  §BST-4 (a film's outline as a band constraint, `PlanarBandFilms.cs`);
- `src/Engine/Mom/CLAUDE.md` §3.2 (the band's veto) and §3.3 (the band fill, the via z-integral, `PrismCore`).

## Why

On MMIC processes a transmission line is commonly drawn on two metal levels with a via layer along its whole length.
The band, the product's boundary-cell model since PCM-9, does nothing on such a line: every post footprint and the cell
around it is vetoed, so a curved or angled stacked line is staircased. A field test on GaAs MMIC layouts reported the
band's own note on every line: "every place the band would have gone is … a via footprint … so they are STAIRCASED".

What that costs is measured. On BST-1's 20 µm stacked arc (F2) the staircase moves S11 by VSWR 1.005–1.013 under one
mesh refinement and is not converging there. On a single-level 72 µm line PCM-3 measured the staircase 4–8 % off in β
and R′ at 15–45°, and the band within 0.1 %.

BST-1 tried the cheap route: merge the two levels into one sheet and give it the single-level band. **The merge is the
impedance error.** One sheet on the lower level puts a 20 µm line's Z_c 4.5 % and β 2.5 % high against the two-level
model. The line is mostly fringing field, part of it held in the 6 µm between the levels, and no outline, width or via
term on one sheet puts it back. The two-level model itself converges to VSWR 1.0002. So the fix is not a better merge:
**keep both levels and the post, as today, and give both levels the band.** The impedance is then the two-level
model's, and the staircase error goes with the band.

Two things made this look expensive when BST-1 deferred it, and both have moved:
- **Vertical current on band elements.** A solid post has a vertical basis on every footprint cell, and a band element
  has none. BST-8 measured that a post needs vertical bases only at its ends and bends, at joints, ports and stacked
  regions, and one every λ_g/15 between (`PlanarPostThinning`). On a band, most elements carry none.
- **The count.** BST-1 estimated the two-level band at ~7,550 unknowns on F2 against today's 5,415. That was before
  BST-8 removed most of the post's verticals.

## Fixtures

`testdata/bst/`: F1 (straight, 1 mm), F2 (the arc, with its 3D reference `results/F2 Ref.palace.s2p`), F4a (a joint), F3
(N and the dry run only). **Add** a rotated stacked line: F1's cross-section drawn at 15°, 30° and 45°, the same length,
its ports on axis-parallel feed stubs as PCM-3 placed them (a port on an oblique edge is a refusal). Geometry in the
README.

## The reference

**The rotation oracle, as PCM-3 used it.** A straight stacked line at 0° is Manhattan: today's two-level model meshes it
with no band and no staircase, and it is converged (BST-1: VSWR 1.0002 under refinement). The same line at 15°, 30° and
45° must have the same β, α and Z_c. That is a reference with no 3D solve and no port-model difference in it, and it
measures exactly what the band is for. Extract β, α and Z_c as BST-1 and PCM-3 did.

F2 against 3D ranks the models; it does not measure them (BST-1 §3: the 3D port and sidewall fill differ). Report the
column, as BST-1 did. Every comparison is complex VSWR (`RfHelpers.VswrFromGamma`), max |ΔS| beside it, and the
pairwise matrix between every model.

## Part A — spike: does a two-level band hold, and where do its verticals go?

Harness: `tools/PcmBandSpike` with a `--bst9` mode. Release, one solve at a time under the RSS and swap-growth watchdog,
30 GHz first. Count before solving.

What the band needs on a stacked line, as a prototype:
1. **The veto lifted over a post footprint.** Today `SurfaceMesher.BuildBand` vetoes every solid via footprint and the
   cell around it. On a metal-to-metal post (not a ground via, not a wall, not a PMS-3 stacked interior) it no longer
   does. Port feed windows and stacked interiors keep their veto.
2. **The same elements on both levels inside the post.** A vertical basis joins a cell on one level to the cell on the
   other with the same footprint. Make the post's outline a band constraint, as BST-4 made a film's outline one, and
   mesh the region inside it once for both levels. Outside it (the rim between the post's inset and the line's edge, a
   wider top metal) each level meshes its own band.
3. **Vertical bases only where BST-8 keeps them.** Two candidates:

| | what | new fill |
|---|---|---|
| **V1** | verticals only on GRID cells under the post; a band element carries none | none |
| **V2** | verticals at BST-8's kept positions, on whatever element sits there, band or grid | the vertical basis on a polygon footprint |

For the spike, V2 may fill a band element's vertical basis with the rectangle of the same area and centroid. Its
divergence pulse is the element's own (±1/A, which `PlanarBandElements` already defines); only the ẑẑ and ẑ-horizontal
integrals take the stand-in shape. Report how far that stand-in moves S on a Manhattan post, where the rectangle is
exact.

Measure, for today's staircase, V1 and V2:
- **β, α, Z_c at 15°, 30°, 45° against 0°**, 10 / 20 / 30 GHz, at 4 and 6 cells across;
- **F2:** S against today's staircase at 4 and 6 across, against the band at 6 across (self-convergence), and the 3D
  column;
- **F4a:** S and DC R12, against today's model;
- **N, vertical count, fill and factor time** on F1 (rotated), F2 and F4a; **N and the dry run** on F3.

Expect V1 to fail where an arc runs longer than about λ_g/15 with no grid cell under it (BST-8: keeping only the ends of
a 1 mm line read VSWR 1.018 at 30 GHz). Measure it anyway: if it holds at 20 GHz, it is the build with no new fill.

### Gates

- **(a) the rotation oracle.** The two-level band at 15–45° within 0.5 % of 0° in β and Z_c, and α within 2 %, at every
  frequency; today's staircase alongside it for the comparison.
- **(b) convergence on F2.** The band at 4 across within S11 VSWR 1.005 of the band at 6 across, and closer to it than
  today's staircase at 4 is to the staircase at 6.
- **(c) nothing else moves.** A Manhattan stacked line (F1 at 0°) meshes bit-identically. A layout with no metal-to-metal
  post meshes bit-identically. DC R within 1 % of today's model on F2 and F4a.
- **(d) cost.** N on F2 no more than 1.5× today's 5,415. Report fill time; no time gate.

**Go/no-go for Part B is the owner's decision**, from Part A's tables. Write them to `RESOLVED.md` §BST-9 first.

## Part B — build (after a go)

**Superseded by `brief-bst-12-two-level-band-build.md`** (2026-12-04), after Part A (`RESOLVED.md` §BST-9). The list below is
repeated there.

The candidate the owner chooses, with:
- **The vertical basis on a polygon footprint** (if V2): its ẑẑ self and near terms over polygon prisms, the closed-form
  split of `ViaZIntegral` extended from rectangles to convex polygons (`PolygonIntegrals` holds the in-plane cores);
  ẑ-horizontal against grid rooftops and band halves (`ViaBand`'s two terms, from a polygon foot); the far field
  (`RooftopSpectrum.OfVertical` on a polygon foot, `PlanarPolygonSpectrum`); the current density map; the DC solve's
  vertical branch on a band element; the accelerated solve's dense border, which already carries walls (R-pcm10-3).
  Each gets its own gate against a reference that is not itself: a rectangle foot against today's via block to 1e-12,
  a triangle against forced-high quadrature, as PCM-4 and PCM-10 gated theirs.
- **D4, as every BST brief:** an engine setting, default off, so every earlier number is reproducible; the product
  default decided on Part A's evidence; the `.cem` omits the key at the product default; `EmSnpProvenance.MeshHash`
  carries a term only where a metal-to-metal post meets an oblique edge, as `BandActsOn` decides for Band. A layout with
  no such post meshes bit-identically.
- **The band's note** stops calling a stacked line staircased, and says what it did instead.
- **Remove the BST-1 seam** `PlanarBandMesh.StackedBandElementsForSpike` (and its `InternalsVisibleTo` line), since the
  merge it served is not built.

Gates for Part B: Part A's (a)–(c) as tests, one per claim (`Bst9…Tests`); (a) and F2's solves in
`Category=Benchmark`. A UiSnapshot of the mesh on F2 and of the panel's summary row, looked at.

## Deliverables

- `RESOLVED.md` §BST-9: Part A's tables and the owner's decision; Part B's record.
- The fixtures and README entries; the `--bst9` harness mode.
- Docs: `mom-engine.md` "Lines on two levels" says what the band now does on a stacked line, with the rotation-oracle
  figures; the band-limits bullet updated; DocGen `--page` for each page edited.
- The series overview's status.

## Considered and not taken

- **A better merge.** BST-1 tried the kept level, the outline, an equivalent width and the via metal's conductance;
  none closed both Z_c and β, and the best equivalent width moved the answer the wrong way. A one-sheet model cannot
  hold the field between the levels.
- **A merge with two-level edge rows.** BST-1 §3 found the merge's error at the edges, and PMS-3 keeps a two-level rim
  for that reason. On a narrow line meshed 4 across there is almost no interior left to merge, and BST-8's version of it
  (stacked regions down to the port) failed its accuracy gate.
- **A finer staircase on stacked curves.** Staircase error is not monotone in cell size (`src/Engine/Mom/CLAUDE.md` §5),
  and F2's staircase is still moving at 6 across. It buys unknowns, not convergence.

## Risks, said before the work starts

- **V2's fill is new singular machinery.** The via z-integral is a closed-form split over rectangles; a polygon prism
  needs that split again, and its self term is where an error would hide. The spike's rectangle stand-in will not show
  that error. If V1 fails gate (a), Part B is the larger build.
- **The rim outside the post.** Where the post is inset (2 µm on every BST fixture) the two levels' band elements differ
  in the rim, and only the region inside the post is shared. If the band cannot conform at the post's outline on both
  levels at once, the shared region has to be the whole line, which needs the post drawn to the line's edge or the rim
  merged into it.
- **The count.** Two levels of band rows cost more than one level of staircase. If (d) fails, the answer is the band
  where the line is oblique and the staircase where it is Manhattan, which the band already does by construction;
  measure before adding anything.
