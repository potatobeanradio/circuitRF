# Package 3D bodies, board cutouts, and bond wires to package leads

**Status: written 2026-12-17, not started.** Four parts, built in order. C needs A, and B for its cutout types; D stands alone.

| Part | Delivers |
|---|---|
| A | A placed package shows its body, leads and pad in the 3D view |
| B | A land pattern with a board opening for the 15 cutout types, and openings that work in 3D, pour, DRC and Gerber |
| C | wBond wires land on a package's leads and pad, in the layout, LVS and 3D |
| D | Parts drawn inside a package are no longer flagged by Update Layout and LVS |

Read:
- `docs/design/package-library.md` §4.1 (mounting), §5.1 (the Package component), §7 (slug thickness).
- `src/Core/Packages/`: `PackageTypes` (all 35 types: leads, pad, body size, L and C estimates), `SmtPackage` (the 20 surface types).
- `src/Design/Layout/Footprints/PackageLandPattern.cs`, `FootprintRef.cs`; `src/Design/Layout/PCells/FootprintGeneratorResolver.cs`.
- `src/Design/ThreeD/C3dElaborator.cs`: `ChildLayoutCached` (a placed layout lowered once and cached) and `Layout(…)` (its solids put
  in the problem). `C3dModelled.cs`: objects drawn but left out of a solve.
- `src/Design/Layout/Em3d/Em3dLayoutSolids.cs`: the board-outline block and `BoardRegions`. `Em3dGenerator.BoardOutlineLayers`.
- `src/Design/Layout/PCells/GroundPourPlanner.cs`: `OutlineBox`, and the test-pad clearance, which finds a placed cell by its generator id.

## Why

A QFN placed from a schematic and opened in 3D shows its lands on the board and nothing else. A 3D view places the **layout**, live, and a
layout gives 3D only its copper, vias, dielectrics and wires. Nothing in it says a part has a body. It is not specific to QFN: all 20
surface types do the same.

The other 15 types (TO-248, TO-288, OM-1230, straight-lead TO-270 and TO-272, ceramic) have no land pattern, so Update Layout skips them.
They need a hole through the board, and **an opening drawn on the outline layer does not work today**. Measured on a 2-layer board:

- an opening inside a closed board outline is ignored: the shapes are unioned, and the laminate comes out whole;
- an opening with no outline round it is read as board: the laminate grows to cover it.

Only an outline drawn as line strokes, with the opening also drawn as strokes, gives a hole.

## Part A. Package bodies in 3D

**R-pkg-1. One dimension table.** Add `PackageBody` to `src/Core/Packages`: the dimensions in the appendix, one row per type. The L and C
estimates read it too, replacing the constants inside `PackageTypes` (`insideMm`, `leadZMm`, `slugMm` …), so a body and its estimate cannot
disagree. A leadless row needs only a lead thickness; its contacts and pad are already in `SmtPackage`. The estimates must not change.

**R-pkg-2. The body as solids.** `PackageSolids.Of(type)` in `src/Design` returns named solids in the package's own frame, z = 0 at its
underside, pin 1 as the land pattern has it. Four families: leadless, leaded, overmold, ceramic. Solids are named for the pins
(`1`, `G1`, `S`) plus `body`, `frame`, `lid`, `cavity`. Order them body, frame, lid, cavity, then metal, so the later one wins the shared volume.

**R-pkg-3. Drawn from the layout, not stored.** When a 3D view places a layout, each package land pattern in it, at any depth, adds its
body at that placement, named `U1/PKG1/body`. The package is found by its cell's generator id, so moving it, changing its type or reopening
an existing view all follow with no command. Add it in `ChildLayoutCached`, so it is cached with the layout.
- A placement's rotation, mirror, array and board side all apply. On the bottom side the body hangs below the board.
- The leads' underside sits on the copper's top. A surface package's underside does too; a cutout package's is `lead_z` lower.
- A magnified placement draws no body and says so.

**R-pkg-4. Materials come with the body.** Mold compound, copper, copper-tungsten, alumina and air, with the values of the shipped generic
library, registered under a source of their own. A technology without them must not refuse or change. Flatten already offers to add missing
materials; check that it does here.

**R-pkg-5. Shown, not solved, unless asked.** A layout instance in a 3D view gets **Package bodies: Shown / In solve / Hidden**, default Shown.
- *Shown* uses the not-modelled path: drawn and pickable, absent from every EM and thermal run and from the air box. A layout solved today
  must give the same problem afterwards.
- *In solve* puts them in. The result then contains the leads, so the Package in the schematic must have `L` and `C` at 0; say it once, briefly.
- A component port or a cut that names the same package, with *In solve*, is a refusal naming both.
- A `.cem` run on a layout has no such choice and stays without bodies.

**Gate A**
1. A QFN-4x4-20 on a 2-layer board, in an existing 3D view that is only reopened: body, 20 leads and pad appear. Look at the picture.
2. Every type's solids measure the overall length, width and height of the table, and each lead overlaps its own land (surface types).
3. Rotated 90°, mirrored, on the bottom, and in a 2 × 1 array: lead 1 over land 1 each time.
4. The EM problem of that view with bodies Shown equals the one from before this brief. With In solve it has the extra solids.
5. A technology with no mold compound draws it.

## Part B. Cutout land patterns

**R-pkg-6. An opening is a hole.** On the board-outline layers:
- a closed region lying wholly inside another is an opening, by nesting depth. Today it changes nothing there, so no existing board reads
  differently. The drilled fabrication targets keep their present rule;
- an opening that comes from a package's land pattern is an opening **whether or not an outline is drawn**, and is never the board.

Write it once, as one function over a layout returning its board regions and openings, and have each reader use it: `Em3dLayoutSolids`,
`GroundPourPlanner.OutlineBox` (which takes the outline layers' bounding box, so a lone opening would shrink the pour to itself),
`LayoutCrop`, `EmSolveRegion`, `PlanarExtractor`, `ReviewLayers`, `GerberImportPlanes`, `DxfBoardReading`, and the rail mesher.
For each, either use it or record why it need not.

Copper, vias and the ground pour stop at an opening: the pour keeps 0.25 mm away, and DRC reports copper inside one.
A planar EM run cannot represent a hole in its dielectric. It says so when a package opening is in the region it solves.

**R-pkg-7. The land pattern.** The 15 types join the same reference system as the surface ones (`smt:TO-248-4@N`), with the same picker, density
levels, layer roles and generated cells.
- **Opening**: the larger of body and flange in each direction, plus `Clear` per side (default 0.15 mm). Its corners get reliefs for a 1 mm
  router bit, which must not reach a land; check TO-288-6-2, whose video leads are nearest.
- **Lands**: one per lead, from 0.2 mm outside the opening to the lead's end plus the density's toe, and as wide as the lead plus its side
  allowance. A video lead's land follows its bend.
- Mask, paste, silkscreen with a pin 1 mark, and courtyard, as the surface types.
- Pins are named and ordered as `PackageType.Leads`. **The flange `S` has no land and no pin.**

**R-pkg-8. The flange is grounded by the carrier.** So for these types the land pattern has one pin fewer than the component, which the
pin-count check, Update Layout, the ground vias and LVS must all accept. `S` on ground is correct and silent. `S` on any other net is a
warning: the board cannot connect it.

**R-pkg-9. Placement.** Update Layout places the land pattern, and "no land pattern yet" goes away, from the dialog too. It reports the carrier
pocket in one line: depth = `lead_z` − solder − copper − board. When that is zero or less, the board is too thick for the flange to reach
the carrier: a warning naming both thicknesses.

**R-pkg-10. The 3D view** shows the body through the opening, leads on the copper (R-pkg-3). The carrier is not drawn.

**Gate B**
1. All 15 types: no land overlaps the opening or another land; each lead's end lies on its own land; pin k is lead k.
2. TO-248-4 on a 4-layer board, with and without an outline drawn: in both, the laminate and every plane have the hole. Look at the picture and a
   cross-section.
3. Update Layout with gate and drain lines: lines reach the lands, no via under the flange, the pour stops at the opening, and DRC and LVS are clean.
4. Gerber export writes the opening on the profile layer as a closed contour, and reading the files back gives the same hole.
5. Shipped example boards: 3D solids, pour and crop unchanged.

## Part C. Bond wires to package leads

In the schematic a wBond already connects: its pins wire to the package's inside pins. In the layout nothing states where a lead's bond spot is.
A wire's foot joins whatever copper lies under it, at any height (`AssemblyRead`, `Em3dWires`), so a foot on a package lead would find the
**board's land** beneath: the lead's outside pin, with the lead's inductance left out. Where no land is beneath, it finds nothing.

**R-pkg-11. Bond spots.** Every lead, and the pad or flange, has one: the region of its top a wire can land on, its height, and its inside pin
(`1i`, `G1i`, `Si`). They come from the same dimension table as the body: the part of the lead inside the body, the shelf where a ceramic has one,
and the pad's or slug's top. They are a property of the placed package, not copper on a layer, so no copper reader (DRC, Gerber, planar EM,
pour) sees them.

**R-pkg-12. The layout editor.** Bond spots are drawn as thin outlines on a placed package. A foot drawn or dragged near one snaps to it and takes
its height; the foot's readout names the pin (*PKG1 G1i*). Heights are stored in wBond's own convention (`WBondLayerHeights`). On a cutout package
the slug's top lies below the board's copper, so a height can be negative; that must be accepted.

**R-pkg-13. LVS.** A foot on a bond spot joins that **inside** pin, and never the land under it. The inside pins become terminals only for the
packages a wire lands on, so a package with no wires compares as it does now.

**R-pkg-14. 3D.** The foot lands on the body's own lead or pad solid, for a layout's wBond and for a wire drawn in the 3D view. This needs no
second way to land: the bodies from Part A are conductor pieces to choose from.
- With bodies *Shown*, a solve refuses a wire that ends on one, as it does for any not-modelled pad, and says to choose *In solve*.
- With bodies *In solve*, wires, leads and pad are one solved structure.

**R-pkg-15. The wires' ground.** wBond computes inductance and capacitance over the board's ground plane. Inside a package the return is the pad or
flange, at a different height. When every foot of an array is on one package or inside its pad, use the pad's top as the plane, and say
which plane is used in the array's readout. Read `wbond.md` §5.4 first: if this cannot be a per-array choice, report it before building it.

**Gate C**
1. **Schematic**: a wBond from `1i` of a DFN-4x4-8 to a capacitor, and back out through `7i`: S-parameters equal the same circuit with the package
   replaced by its lead inductances and capacitances.
2. **Layout and LVS**, for DFN-4x4-8, SOIC-8-EP, TO-248-4 and CER-780S-4: a wire from lead to lead, one from lead to pad, and one from lead to
   the pad of a die cell. LVS is clean. Moving one foot to the neighbouring lead is reported with both pin names.
3. **The trap**: a foot on lead 1's bond spot, directly above land 1, is on `1i`. Wired to the outside pin in the schematic, LVS reports a mismatch.
4. **3D**: the same wires end on the lead's top surface with no gap or overlap, checked on numbers and on a picture. A die placed on the pad as its
   own instance bonds to a lead. *In solve* runs; *Shown* refuses by name.
5. Moving, rotating or mirroring the package moves its bond spots. A wire left behind is reported as on nothing.
6. A layout with wires and no package gives identical LVS and 3D results to before.

## Part D. Parts inside a package

**R-pkg-16. What is inside.** Starting from a package's inside pins, every part reached through nets is inside it, without crossing the package
or passing through ground. A part that also connects to the board's side of a package is an error in the drawing: name the part and
the net.

**R-pkg-17.** Update Layout places none of them and says one line, *3 parts inside PKG1 are not on the board*, instead of a warning each. LVS
leaves them out and reports the same line as information. Simulation is unchanged. **A wBond is the exception**: its wires are in the layout, so it is
pushed there and compared as now (Part C), and so is a part a wire lands on when its cell is placed in the layout.

**Gate D**: two inductors, a capacitor and a die cell inside a DFN: no warnings, LVS clean, same S-parameters. The same capacitor moved to the
outside pins is a board part again.

## Out of scope

Dimensions as parameters; a layout of the package's inside, so a die placed in the board's layout is drawn in 3D at the board's height and
not on the pad (place it in the 3D view instead); the carrier, bolts and solder; coupling between leads; a symbol or 3D body for
an imported footprint; chip parts' bodies (0402 and the like), though R-pkg-3 is where they would go.

## Decisions for the owner

Each has a default, so none blocks Part A.

1. **Bodies in a solve**: off by default (R-pkg-5)?
2. **Clearance**: 0.15 mm per side, and reliefs for a 1 mm bit?
3. **Slug thickness**: 1.0 mm for TO-248, TO-288 and OM-1230?

## Working rules

Findings go in the `RESOLVED.md` beside the code. Run the targeted test classes only. Look at a rendered picture of every type in 3D and of every
new land pattern. Update the Package and footprint help pages with each part.

## Appendix. Typical dimensions, mm

`*` = assumed: no outline drawing states it. Leads are symmetric about the centre unless listed.

**Overmold.** Lead underside at `lead_z`, entering the body by `lead_in`; `lead_wi` is the width over the innermost `lead_shelf`.

| Type | body l × w × h | slug l × w × t | `lead_w` | `lead_wi` | `lead_p` | `lead_t` | `lead_z` | `lead_in` | `span` | `foot_l` |
|---|---|---|---|---|---|---|---|---|---|---|
| TO-248-4 | 20.6 × 9.9 × 3.8 | 19.4 × 8.3 × 1 | 3.8 | 6.35 | 8.89 | 0.25 | 1.55 | 0.8 | 16 | – |
| OM-1230-4 | 32.3 × 10 × 3.8 | 31.3 × 8.5 × 1 | 11.3 | 12.7 | 14.12 | 0.25 | 1.55 | 0.8 | 19.5 | – |
| TO-248-4-2 | 20.6 × 9.9 × 3.8 | 19.4 × 8.3 × 1 | 3.8 | 6.35 | 8.89 | 0.25 | 1.55 | 0.8 | 16 | – |
| TO-248-6-2 | 20.6 × 9.9 × 3.8 | 19.4 × 8.3 × 1 | 2.5 | 4.2 | 5.85 | 0.25 | 1.55 | 0.8 | 16 | – |
| OM-1230-4-2 | 32.3 × 10 × 3.8 | 31.3 × 8.5 × 1 | 11.3 | 12.7 | 14.12 | 0.25 | 1.55 | 0.8 | 19.5 | – |
| TO-288-6-2 | 25.4 × 9.8 × 3 | 24.4 × 8.3 × 1 | 2 | 3.35 | 6.7 | 0.25 | 1.55 | 0.8 | 15.8 | – |
| TO-270WB-16 | 17.5 × 9 × 2.6 | 15.3 × 6.9 × 0.5 | – | – | – | 0.23 | 1.05 | 0.7 | 14.1 | – |
| TO-270WB-16-gull | 17.5 × 9 × 2.6 | 15.3 × 6.9 × 0.5 | – | – | – | 0.23 | 1.05 | 0.7 | 11 | 0.55 |
| TO-272WB-16 | 23.6 × 9 × 2.6 | 15.3 × 6.9 × 0.5 | – | – | – | 0.23 | 1.05 | 0.7 | 14.1 | – |
| TO-270WB-14-gull | 17.5 × 9 × 2.6 | 15.3 × 6.9 × 0.5 | – | – | – | 0.23 | 1.05 | 0.7 | 11 | 0.55 |

Assumed in all: `slug_t`, `lead_in`, `lead_wi`, and `lead_shelf` = 0.6 where `lead_wi` is given.
Video leads (TO-248-4-2, TO-248-6-2, OM-1230-4-2) leave the body's ends and bend to the output side: width 1.0, entering by 0.7*, between y = 1.75 and 4.5
at the body, bend at y = 4.1, centred at x = ±12.13 (±17.98* on OM-1230-4-2). TO-288-6-2 has straight ones, 1.5 wide at x = ±10.75.

Wide-body leads: inputs 1.0 wide at 0 and ±5.69, 0.35 wide at ±1.37, ±2.39, ±3.41, ±4.43; outputs 5.8 at 0, 0.35 at ±3.81, 1.0 at ±5.69.
TO-270WB-14-gull: 12 inputs 0.4* wide at 1.02 pitch; 2 outputs 4.55 wide at ±2.805.
TO-272WB-16 bolt slots: centre ±10.29, radius 1.65, open 3.3 wide to the end.

**Ceramic.** Flange, then a 0.55 high alumina frame, the lead on it, then the lid. Frame wall and lid thickness are assumed, as is the 1.1 shelf at `lead_wi`.

| Type | flange l × w × t | frame l × w | `wall` | `height` | `lid_t` | `lead_w` | `lead_wi` | `lead_p` | `lead_t` | `span` | `slot_x` | `slot_r` | `slot_open` |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| CER-360S-2 | 9.65 × 5.85 × 1 | 9.15 × 5.85 | 1 | 3.35 | 0.5 | 5.45 | – | – | 0.13 | 10.9 | – | – | – |
| CER-360B-2 | 20.3 × 5.85 × 1.5 | 9.15 × 5.85 | 1 | 3.95 | 0.5 | 5.45 | – | – | 0.13 | 10.9 | 7.13 | 1.75 | 1.5 |
| CER-780S-2 | 20.7 × 9.9 × 1.15 | 20 × 9.5 | 1.5 | 4.7 | 0.6 | 12.8 | 14.9 | – | 0.15 | 19.9 | – | – | – |
| CER-780S-4 | 20.6 × 9.8 × 1 | 19.8 × 9.4 | 1.5 | 3.8 | 0.6 | 3.8 | 6.35 | 8.89 | 0.13 | 19.4 | – | – | – |
| CER-780S-4-2 | 20.6 × 9.8 × 1 | 19.8 × 9.4 | 1.5 | 3.8 | 0.6 | 3.8 | 6.35 | 8.89 | 0.13 | 19.4 | – | – | – |
| CER-1230S-4 | 32.3 × 10.2 × 1.65 | 31.2 × 9.4 | 1.5 | 4.5 | 0.6 | 11.7 | 12.7 | 13.72 | 0.13 | 16.6 | – | – | – |
| CER-1230B-4 | 41.2 × 10.2 × 1.65 | 31.2 × 9.4 | 1.5 | 4.5 | 0.6 | 11.7 | 12.7 | 13.72 | 0.13 | 16.6 | 17.78 | 1.75 | 3.5 |

CER-780S-4-2 video leads: width 1.0, centred at x = ±12.1, between y = 1.7 and 4.0 at the frame, bend from y = 4.05 to 5.4.

**Leaded.** Foot length is the land table's contact.

| Type | body l × w | `height` | `standoff` | `lead_w` | `lead_p` | `lead_t` | `lead_z` | `lead_in` | `span` |
|---|---|---|---|---|---|---|---|---|---|
| SOIC-8 | 4.9 × 3.9 | 1.75 | 0.15 | 0.42 | 1.27 | 0.2 | 0.8 | 0.5 | 6 |
| SOIC-8-EP | 4.9 × 3.9 | 1.5 | 0.05 | 0.42 | 1.27 | 0.2 | 0.7 | 0.5 | 6 |
| SOT-23-6 | 2.9 × 1.5 | 1.1 | 0.06 | 0.35 | 0.95 | 0.15 | 0.45 | 0.4 | 2.75 |

**Leadless.** Contacts and pad from `SmtPackage`, 0.2 thick; 0.25 on DFN-4.5x4-6 and DFN-7x10-10. Body from z = 0 to the height.
