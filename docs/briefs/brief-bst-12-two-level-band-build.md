# BST-12 — the two-level band on a via-stacked line, built (spike + build)

Series overview: `brief-bst-0-overview.md`. Supersedes Part B of `brief-bst-9-two-level-band.md`. Read:
- `src/Engine/Mom/RESOLVED.md` §BST-9 (all of it), §BST-8 (which verticals a post keeps), §PMS-3 (stacked regions);
- `brief-bst-9-two-level-band.md` (the fixtures, the rotation oracle, the Part B build list repeated below);
- `src/Engine/Mom/CLAUDE.md` §3.2 (the band's veto), §3.3 (the band fill, the via z-integral, `ViaBand`).

Depends on BST-10 (the band's DC network) and BST-11 (overlapping triangles). Without BST-10 the DC gate cannot be
met. Without BST-11, F2 does not build with stacked regions on.

## Why

A line drawn on two metal levels joined by a via along its length is still staircased. BST-9's spike lifted the band's
veto over a metal-to-metal post. It joined the two levels' band elements by vertical bases where BST-8 keeps a post's
verticals (V2). Measured against the same line at 0° (BST-9 §2), at 15° and 30°:
- **β within 0.42 %, against 0.94–1.22 % for the staircase.**
- **α off by at most 0.008 dB/mm, against 0.0135 dB/mm for the staircase.** In relative terms that is +8.8 % against
  −14.5 %, on a line whose loss is 0.03–0.10 dB/mm.
- **Z_c within VSWR 1.0108.** The staircase reaches 1.0136, and the shipped single-level band reads 1.0112 on the same
  oracle.

On F2 the band converges where the staircase does not: from 4 to 6 cells across it moves VSWR 1.0020–1.0044, against
1.0077–1.0179. It costs 1.27× the product's unknowns. On F3, the stacked divider, it takes 21,218 unknowns down to
15,612.

BST-9's gate (a) asked for PCM-3's single-level figures (Z_c 0.5 %, α 2 %). This oracle cannot resolve Z_c to 0.5 %:
the band that already ships reads 1.1 % on it. A relative α gate on a line this short also turns 0.008 dB/mm into
9 %. This brief's gates are in what a designer sees (dB per mm, VSWR), and are set where the shipped band already sits.

Two things in BST-9 are not covered by the build list and are this brief's spike:
- **At 45° nothing is banded.** PMS-3 makes the whole oblique run one stacked region, and a stacked interior keeps its
  veto. The band and PMS-3's merge compete for the same metal.
- **V2's 73 band verticals on a 1 mm line made the fill 3.4× slower** than V1 at the same N.

## Part A — spike

Harness: `tools/PcmBandSpike --bst9`, with the seam BST-9 left in place (`PlanarBandMesh.TwoLevelBandForSpike`).

1. **The band against PMS-3.** Measure each rule at 45° on the rotation oracle, and on F2 and F3 (N, the dry run, and F2's
   S against its own 6-across mesh):
   - **P1:** a stacked region does not form within the band's reach of an oblique edge; the band takes the line and
     PMS-3 keeps the Manhattan interiors.
   - **P2:** PMS-3 runs after the band, on what the band left.
   - **P3:** PMS-3 is off on a level pair where the two-level band acts.
   PMS-3's own measured saving on Manhattan plates (`RESOLVED.md` §PMS-3) must survive on the examples that have them.
2. **V2's fill time.** Find where the band verticals' time goes: the polygon prism self and near terms, or ẑ-horizontal
   against every band half. Take translation classes or the grid's tabulated path where they apply. Report fill time per
   point against V1 on R30 and F2.
3. **The post outline as a band constraint** (BST-9 brief, item 2). Measure whether a post inset from the line's edge,
   or a wider top metal, leaves a band element straddling the post's outline, on a fixture drawn that way. Make the
   outline a constraint, as BST-4 did for a film, only if one does.

## Part B — build

The rule Part A picks, plus BST-9's Part B list for V2:
- The vertical basis on a polygon footprint: its ẑẑ self and near terms over polygon prisms (the spike's
  `PlanarBandVerticals.cs` is the starting point). Also ẑ-horizontal against grid rooftops and band halves (`ViaBand`'s
  two terms, from a polygon foot), the far field (`RooftopSpectrum.OfVertical` on a polygon foot), the current density
  map, the DC solve's vertical branch on a band element, and the accelerated solve's dense border. Each is gated
  against a reference that is not itself: a rectangle foot against today's via block to 1e-12, and a triangle against
  forced-high quadrature.
- **D4:** an engine setting, default off, so every earlier number is reproducible. The product default is decided on
  this brief's gates. The `.cem` omits the key at the product default. `EmSnpProvenance.MeshHash` gains a term only
  where a metal-to-metal post meets an oblique edge. A layout with no such post meshes bit-identically.
- The band's note stops calling a stacked line staircased and says what it did.
- Remove the BST-1 seam `PlanarBandMesh.StackedBandElementsForSpike` and its `InternalsVisibleTo` line. Remove BST-9's
  `TwoLevelBandForSpike` once the setting replaces it.

## Gates

On BST-9's rotation fixtures and F2, against the same line at 0° (today's model, Manhattan):
- **(a) rotation oracle**, at 15°, 30° and 45°, 10 / 20 / 30 GHz, at 4 and 6 cells across:
  - β within 0.5 %;
  - α within 0.01 dB/mm, and closer than the staircase;
  - Z_c within VSWR 1.012, the shipped single-level band's own worst on this oracle (1.0112), rounded up.
  Report the staircase alongside.
- **(b) convergence on F2**, PMS-3 as Part A decides: the band at 4 across within S11 VSWR 1.005 of the band at 6, and
  closer to it than the staircase at 4 is to the staircase at 6. With PMS-3 off this was 1.0020–1.0044.
- **(c) nothing else moves.** A Manhattan stacked line and a layout with no metal-to-metal post mesh bit-identically.
  DC from BST-10's rotation oracle within 1 % on two levels. F2's and F4a's DC within 1 % of their own 6-across meshes.
- **(d) cost.** N on F2 at most 1.5× today's 5,415. Fill time a point reported against V1's.
- F2's 3D column reported, as BST-1 did. It ranks the models, it does not measure them.

Every comparison is complex VSWR (`RfHelpers.VswrFromGamma`), max |ΔS| beside it, and the pairwise matrix. Tests one per
claim (`Bst12…Tests`); the oracle and F2's solves in `Category=Benchmark`. A UiSnapshot of F2's mesh and of the panel's
summary row, looked at.

If (a) fails on α or Z_c at 6 across while passing at 4, or the miss grows with frequency, do BST-13 before shipping the
default.

## Deliverables

- `RESOLVED.md` §BST-12.
- Docs: `mom-engine.md`'s "Lines on two levels" says what the band now does on a stacked line, with the oracle's figures.
  The band-limits bullet is updated. DocGen `--page` for each page edited.
- The series overview's status.
