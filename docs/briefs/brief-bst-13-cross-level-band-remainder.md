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

Under BST-12's gates that walk is within tolerance on a 1 mm line (0.008 dB/mm), so this brief is an accuracy
improvement, not a blocker. It reaches any band within a few µm of another level, including an airbridge and a MIM top
plate, not only a stacked line.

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
3. **The oracle again**, at 4 and 6 across, with the better candidate.

## Part B — build

The chosen candidate in the band fill, on cross-level pairs only. Same-level band entries and every grid entry are
bit-identical.

## Gates

- **(a)** Cross-level band entries within 1e-4 of the reference at the default rule, at Δz = 3, 6 and 20 µm.
- **(b)** The rotation oracle's α within 0.005 dB/mm of the 0° line at 15° and 30°, at every frequency, at 4 and 6 across
  (BST-9 measured up to 0.008), and β and Z_c no worse than before.
- **(c)** Single-level band runs and the grid fill bit-identical. A two-level run with no band, bit-identical.
- **(d)** Fill time on F2 reported. No time gate, but a slowdown beyond 1.5× is the owner's call.
