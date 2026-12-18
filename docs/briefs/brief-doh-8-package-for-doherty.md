# DOH-8 — what the package needs for a Doherty

**Status: done 2026-12-18, except R-doh8-4's item 5 (four workarounds, below).** Series overview: `brief-doh-0-overview.md`. Needs DOH-7. Its scope is DOH-7's list of
failures plus R-doh8-1 to R-doh8-3. Coordinate with `docs/design/package-library.md` §9, whose steps overlap.

Read: `docs/design/doherty-designer.md` §8.10; `docs/design/package-library.md` §5, §7, §9, §10; `src/Core/Devices/PackageModel.cs`,
`src/Core/Packages/PackageTypes.cs`; DOH-7's report.

## Why

The tool takes the package's leads as locked segments (§8.10). Three things about them are not yet good enough for a combiner design:
the main's and the peaking device's drain leads sit side by side and their coupling is not modelled; the estimates of L and C are
known to read low against 3D; and the free area inside the package, which limits Cshunt and the decoupling parts, is not known.

## What to build

**R-doh8-1. Coupling between leads.** Mutual inductance and capacitance between neighbouring leads, estimated from the same dimension
table as the self values, in `PackageModel`'s stamp and its lumped network. `M[j,k]` and `Cm[j,k]` override them. Check against a 3D
solution of CER-780S-4 and TO-248-4, lead to lead.

**R-doh8-2. EM corrections of the lead model** (`package-library.md` §5): per type, factors from one 3D solve at default dimensions,
stored with the type, with the range they hold for. Outside it, the component says so. Start with the cutout types of §15 question 12.

**R-doh8-3. The inside and its free area.** The package's inside as a layout (`package-library.md` §4): flange, inner lead ends, cavity
or mold outline. It reports the free area left once dies are placed, so the tool can grey an arrangement that does not fit (§8.10).

**R-doh8-4. DOH-7's failures**, fixed. A test only for one that could return in silence.

## Gate

Checked once, numbers in the findings. **One permanent test**: the coupling estimate on one type, against stored 3D values (no solve in the test).

- Lead-to-lead S-parameters of CER-780S-4 and TO-248-4, the component against a 3D solve at 1, 2 and 3 GHz: complex VSWR between the two
  reflections and |ΔS| on the transmission, both reported. Targets set from the first solve and written here.
- DOH-7's workspace passes every step with no workaround.

## Added by DOH-7

- R-doh8-4 now names its list: the five items under "For DOH-8" in `brief-doh-7-spike-two-die-package.md`'s Findings.
- A whole-package 3D run is about 1.2 M unknowns (21 GB direct): plan the lead-model solves of R-doh8-2 on the package alone or a
  region round it, not the board.

## Findings

**Coupling (R-doh8-1).** `PackageType.Couplings` holds M and Cm for each pair of neighbouring leads on one side; `PackageModel` stamps
the mutual between the two lead branches and Cm split between the outer ends and the inner ends, and its lumped network carries a `K`
element (the SPICE deck writes `K` lines). `M[j,k]` and `Cm[j,k]` override one pair, either order, 0 removes it; negative values and
M² ≥ LjLk are refused. No blanket `M`: lower-case `m` is the device multiplier and one letter's case apart is too easy to mistype.
The first estimate (2D coupled lines) read M at 3.4× (CER-780S-4) and 12× (TO-248-4) the 3D value: these leads are 0.8 to 2.6 mm
long at 8.89 mm pitch, so they couple as short loops, not lines. M is now the mutual of the two lead-and-image loops; Cm stays the
coupled-line estimate.

**3D reference.** Each package alone, its leads and body, eight lumped ports (each lead's outer face and inner end) returning to the
flange or slug and a plane level with the underside; Palace, driven, 1/2/3 GHz, order 2, iterative solver, no refinement pass.

| | tetrahedra | unknowns | time | peak |
|---|---|---|---|---|
| CER-780S-4 (edge refinement 0.3, 3 mm padding) | 91,747 | 605,862 | 6 min 14 s | 7.6 GB |
| TO-248-4 (edge refinement 0.4, 2.5 mm padding, 5 cores) | 98,959 | 658,734 | 7 min 2 s | 8.3 GB |

Coarse: no adaptive pass, so the values carry perhaps a few percent; M between non-neighbours reads ±0.3 pH, the noise level.
Extracted at 1 GHz (stored in `testdata/packages/lead-coupling-3d.json`, with 2 and 3 GHz):

| | L (nH) | C (pF) | M (pH) | Cm (fF) | Cm across (fF) |
|---|---|---|---|---|---|
| CER-780S-4, 3D | 0.3407 | 2.693 | 1.44 | 13.29 | 11.06 |
| CER-780S-4, estimate | 0.2892 | 2.248 | 0.70 | 6.85 | – |
| TO-248-4, 3D | 0.3254 | 0.7033 | 1.06 | 6.68 | 1.35 |
| TO-248-4, estimate | 0.1665 | 0.5067 | 0.46 | 3.79 | – |

**Corrections (R-doh8-2).** `PackageCorrections`: factors = 3D at 1 GHz over the estimate, held to 3 GHz, shared with the `-2` type
of the same leads. CER-780S-4 L ×1.178, C ×1.198, M ×2.046, Cm ×1.940; TO-248-4 L ×1.954, C ×1.388, M ×2.288, Cm ×1.766. Above 3 GHz
the component warns once per run (`package.correction.range`). Every other type is the estimate alone; `reference packages <type>`
says which. The TO-248 lead read 49 % low, not the 20 to 25 % `package-library.md` had said.

**Gate: the component against 3D, lead to lead** (8 ports, 50 Ω; worst complex VSWR between the reflections; |ΔS| on the through
transmission, then on a neighbour's):

| | 1 GHz | 2 GHz | 3 GHz |
|---|---|---|---|
| CER-780S-4, corrected | 1.013; 0.0022, 0.0002 | 1.065; 0.0085, 0.0006 | 1.183; 0.019, 0.0010 |
| CER-780S-4, raw estimate | 1.152; 0.066, 0.0009 | 1.365; 0.098, 0.0014 | 1.686; 0.107, 0.0018 |
| TO-248-4, corrected | 1.009; 0.0014, 0.0001 | 1.036; 0.0042, 0.0004 | 1.084; 0.010, 0.0009 |
| TO-248-4, raw estimate | 1.047; 0.041, 0.0005 | 1.109; 0.082, 0.0012 | 1.199; 0.121, 0.0021 |
| TO-248-4, corrected, coupling removed | 1.010; 0.0019, 0.0011 | 1.037; 0.0056, 0.0024 | 1.086; 0.012, 0.0039 |

Targets, from these: corrected, VSWR ≤ 1.02 at 1 GHz, ≤ 1.07 at 2 GHz, ≤ 1.2 at 3 GHz; |ΔS| ≤ 0.003 / 0.01 / 0.02 on the through
and ≤ 0.001 on a neighbour's transmission to 3 GHz. Both types meet them. What remains at 3 GHz is the lead as a lumped pi against a
distributed line (βl about 0.5 rad on the ceramic lead): L read from the 3D falls 5 % from 1 to 3 GHz and C rises 2 %. The coupling
terms are small (k 0.3 to 0.4 %, Cm 0.5 to 1 % of C) and halve the neighbour |ΔS|. The across-package coupling is not modelled; on
the CER-780S-4 it is the largest left (|S| 0.0016 to 0.0031).

**Inside (R-doh8-3).** `PackageInside` (src/Core/Packages): the attach area (a ceramic type's window; a molded type's slug or pad),
each lead's inner end and the outline. `Room(parts)` takes rectangles in the package's frame and returns the area used and free and
each misfit with its reason ("0.3 mm past the edge of the window", "on lead D1's inner end", "overlaps peak", "no pad or flange to
stand on"), with 0.1 mm clearance. CER-780S-4-2: 16.8 × 4.2 mm, 70.6 mm². `reference packages` lists it. Not built: reading a
layout's placed parts into it, and the inside as a layout document; the tool's die plan can call it directly.

**DOH-7's failures (R-doh8-4).**

1. `new layout --from-schematic` now writes the `.wBond` sidecar: `WBondCellSeeding` moved to `src/Design/Layout/SchematicSync`
   and `LayoutFromSchematic` calls it, as the GUI did. The CLI does not save the schematic's link to it; the GUI's own save does.
2. The video lands are opened (shrunk 0.1 mm and grown back, mitred): the acute tip is cut square and every right angle stays.
   `check` on the regenerated DOH-7 layout: the two Top Copper Min Width errors are gone. Land pattern version 2.
3. A foot on a pad's edge is on the pad (`Em3dWires.OnOrInside`, 0.5 nm). Test: `PackageWireTests.AFootOnAPadsEdgeIsOnThePad`.
4. Already done in 7e3941860 (a die read as a leaf in hierarchical LVS). Checked, not redone.
5. **Not done.** The four workarounds remain, so the second gate (DOH-7's workspace with no workaround) is not met. `check` on the
   regenerated layout: 8 errors, all "terminal for port N names layout pin 'IN_M', which the primary layout does not have".

Tests: `PackageCouplingTests` (Core.Tests, the one permanent test: corrected CER-780S-4 within 1 % of the stored 3D, the raw estimate
between 0.4 and 1.0 of it); `PackageWireTests.ThePackageIsItsLeadsToTheSimulation` now builds the coupling into its hand-made
equivalent; one pad-edge test. Run: Ui.Tests `Packages.*`, WBond placement, LVS assembly, SPICE deck, Authoring CLI classes;
Firewall.Tests (one moved message allowed).

## For DOH-10

- Lead values of CER-780S-4(-2) and TO-248-4(-2) are corrected to 3D; other types are the estimate and read low (L by 15 to 50 %).
- `PackageInside.Of(type).Room(rects)` is the free-area check the die plan greys with.
- The four DOH-7 workarounds are still open, and DOH-12 (Place) needs the first one. What is missing, each precisely:
  1. **Headless placement**: no `src/Design` function places a cell instance in a `.clay` at a position in a package's frame (DOH-7
     wrote six placements into the `.clay` by script). Wanted: one function, called by the layout editor's place and by a CLI noun,
     taking the package instance, the cell and (x, y, rotation) in the package frame.
  2. **Update Schematic from Layout** is `WorkspaceViewModel.UpdateSchematicFromLayout` (src/Ui). It needs extracting to `src/Design`
     like `LayoutFromSchematic`, then a CLI spelling.
  3. **Layout pins and port labels**: Update Layout draws none for the schematic's pins, so the cell's terminals name pins the layout
     lacks (the 8 `check` errors above), and a 3D view from that layout has no ports at its edges.
  4. **A 3D view from a layout has no setup**: `new view3d --from-layout` makes none; a driven setup over the design's band was added by
     hand.

