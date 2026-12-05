# BST-13 — the band's cross-level entries at close level spacing (spike + build)

Series overview: `brief-bst-0-overview.md`. Read:
- `src/Engine/Mom/RESOLVED.md` §BST-9 §4 (the measurement), §PCM-6b (the band on several levels, `BandPairings`), §MIM-8
  (shallow images over polygons, `PolygonIntegrals.InverseAtComplexOffset`);
- `src/Engine/Mom/CLAUDE.md` §3.3 (the fill's remainder rule and the singular pieces it extracts);
- `src/Engine/Mom/PlanarBandFill.cs` (`RemainderMoments`, `RemainderPulse`, `RemainderNodes`) and
  `PlanarBandFillLevels.cs` (`BandPairings.Resolve`).

## Why

On a stacked line the two levels are about 6 µm apart, and a band row element is up to 143 µm long. The vector kernel's
cross-level direct term, 1/√(ρ² + Δz²), varies over a few µm. `BandPairings` takes that term whole into the tabulated
remainder, which the band integrates by a product Gauss rule on each support. The scalar kernel's shallow images get
MIM-8's closed form over polygons; this term does not.

BST-9 measured the result on R30_05 at 30 GHz:
- Doubling the remainder rule (8/4/2 → 16/8/4) moves the band's cross-level vector entries by up to 18 % of their class's
  largest. Doubling again moves them a further 3.8 %.
- The grid's cross-level entries move by 1e-8 to 1e-10 under the same change: a grid cell is about the size of Δz.

In a solve, the doubled rule moved α at 30 GHz from +13.1 % to +9.8 % against the 0° line, and moved β and Z_c at
10 GHz the other way. That is a set of entries not yet converged. It is the likeliest source of the α walk with
frequency BST-9 measured (−4.7 % at 10 GHz to +8.8–13 % at 30 GHz, the same under V1 and V2).

**This brief now blocks the two-level band's default.** BST-12 built `PlanarMeshSettings.TwoLevelBand` and ships it off
(`RESOLVED.md` §BST-12 §4). At 4 across on 15° and 30° every oracle figure passes, but:
- at 6 across α reads high and grows with frequency: +0.003 / +0.013 / +0.029 dB/mm at 10 / 20 / 30 GHz, while the 0°
  line holds its α at both meshes;
- at 45° (1.5 mm less 1 mm, both meshed as long rotated-rectangle stacks) β reads +0.37 / +1.07 / +1.86 %;
- at 45° the 1 mm and 1.5 mm runs mesh as stacks and the 0.5 mm run as triangles, so the oracle's usual 1 mm less
  0.5 mm difference mixes two meshes (β +4.3 %).

The cross-level remainder is the likeliest cause of the first two: both grow with frequency, and long elements 6 µm
apart are where the product rule is worst. The fix reaches any band within a few µm of another level, including an
airbridge and a MIM top plate, not only a stacked line.

## Part A — spike

Harness: `tools/PcmBandSpike --bst9 quadcheck <cell> <cfg> [GHz]` with `BST_QLO`/`BST_QHI` (the rule pair to compare), and
`BST_REM` for a solve.

1. **The reference.** Fill a cross-level band pair by forced-high adaptive quadrature until it stops moving, for a row,
   a triangle and a strip half, at Δz = 3, 6 and 20 µm. Report the default rule's error on each.
2. **Two candidates:**
   - **Closed form:** take the cross-level vector kernel's direct term out of the remainder and integrate it over the
     polygon pair, with `PolygonIntegrals.InverseAtComplexOffset` at a real offset Δz for the inner integral, as MIM-8
     does for the scalar kernel's images.
   - **Panelling:** split the remainder's outer rule on a near cross-level pair into panels no longer than ~Δz along
     the long axis.
   Measure accuracy against (1) and fill time on R30 and F2.
3. **The 45° mesh.** Find why `PlanarBandMesher` forms stacks on R45 and R45_15 but triangles on R45_05 (with or without
   the post outline: `tools/PcmBandSpike --bst12 where <cell> v2+p2`), and make every length of a straight oblique run
   mesh the same way. Stacks are cheaper (R45_15 is N 4,068 against R45_05's 6,815), so prefer them unless they are the
   less accurate form.
4. **The oracle again**, at 4 and 6 across, at 15°, 30° and 45°, with the better candidate. If 45° still misses after
   the remainder is converged, stop and report: the cause is then the stack form itself, and that is a brief of its own
   (BST-14), not more scope here.

## Part B — build

The chosen candidate in the band fill, on cross-level pairs only. Same-level band entries and every grid entry are
bit-identical. The 45° mesh fix from A.3, with every mesh it does not reach bit-identical.

## Part C — the default

If gates (a), (b) and (e) pass, set `EmSetup.DefaultPlanarMesh` `TwoLevelBand = true`, with the measured figures in its
comment. The `.cem` then omits the key at `true` and writes `false`; a saved `.cem` that never named it changes mesh,
which `EmSnpProvenance.MeshHash` already reports where the band acts. Update `mom-engine.md`'s band-limits bullet
("On such artwork Band and Staircase give the same mesh…") and the "two-level band" paragraph under Lines on two levels,
and regenerate the page. If a gate fails, the default stays off and the report says which.

## Gates

- **(a)** Cross-level band entries within 1e-4 of the reference at the default rule, at Δz = 3, 6 and 20 µm.
- **(b)** The rotation oracle at 15°, 30° and 45°, at 10, 20 and 30 GHz, at 4 and 6 across: α within 0.005 dB/mm of
  the 0° line and closer than the staircase, β within 0.5 %, Z_c within VSWR 1.012, and no figure that grows with
  frequency past those. 45° on the 1 mm less 0.5 mm difference, once A.3 makes the two meshes the same form.
- **(c)** Single-level band runs and the grid fill bit-identical. A two-level run with no band, bit-identical.
- **(d)** Fill time on F2 reported. No time gate, but a slowdown beyond 1.5× is the owner's call.
- **(e)** F2 at 4 across within S11 VSWR 1.005 of F2 at 6 across (BST-12 measured 1.004), N within 1.5 × 5,415, and
  F2's and F4a's DC within 1 % of their 6-across meshes, all with the fix in.
- **Out of scope, recorded:** where the top metal is wider than the bottom (R30w), few element pairs inside the post are
  joined (13 at 4 across). It is a coverage limit, not an error this brief measures; Part C's report says whether it
  should hold the default back.
