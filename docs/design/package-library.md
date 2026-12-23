# circuitRF — Package Library

**Status:** proposal (rev 2), for review. A prototype of 35 packages in 3D exists. The surface-mount land patterns are built (§4.2); nothing else is · **Date:** 2026-12-17

A library of generic RF packages that a designer places in a schematic, a layout and a 3D view, with every dimension adjustable. It is for designing packaged
products: dies, bond wires and in-package capacitors inside a package, and the package on a board. The Doherty Designer is one user of it (`doherty-designer.md` §8.10).

## 1. Recommendation

1. **A package is an ordinary cell** with a symbol, a schematic (its circuit model), a layout and a 3D view. No new kind of document.
2. **One set of parameters drives all four views**: body, lead, slug and cavity dimensions, declared once in the cell. An instance may override any of them.
3. **A package type is data, not code.** A *family* is code that knows how to draw a kind of package. A *record* holds one type's name, lead table and default
   dimensions. A new package in an existing family is one record.
4. **New ▸ Package… copies a type into the user's workspace** as a cell they own. A later circuitRF release never changes a design already made, and a package can be edited
   beyond its parameters.
5. **No manufacturer is named, and defaults are rounded typical values**, not one maker's drawing. A manufacturer's STEP file stays in the user's own workspace.

## 2. What exists and what is missing

| Need | Today | To build |
|---|---|---|
| Adjustable 3D body | 3D dimensions are expressions, linked to the cell's parameters; an instance overrides them. **Proved by the prototype** (§7) | Family generators in C# |
| Adjustable layout | A cell can name a layout generator and feed it its parameters. Built-in chip footprints (`smt:`) are the pattern: a table, one generator, a resolver | Land patterns: done, as more `smt:` rows (§4.2). The inside layout is still to do |
| Circuit model | A cell's schematic uses its parameters. A cell with a parametric 3D view can be switched to `model=em` | The model of §5, per family |
| Materials | Molding compound, copper, copper-tungsten, copper-molybdenum, alumina, solder, GaN and GaAs ship | A package technology: lead frame, slug, mold, lid, wires |
| Package in a 3D view made from a layout | A placed cell comes in as its layout | It must come in as its **3D view**, with the instance's parameters |
| Finding a package | The Library palette shows built-in parts, kits and cells | New ▸ Package…, a `new package` CLI noun, the same through MCP |

## 3. Families

| Family | Covers | Lead table | Main dimensions |
|---|---|---|---|
| **Overmolded power** | Plastic, exposed copper slug, flat or gull leads, with or without bolt slots | Per side: width and position of each lead, so unequal leads work | Body, slug, lead frame height and thickness, lead length inside the mold, span, gull form |
| **Air-cavity ceramic** | Metal flange, ceramic frame, lid; earless or with bolt slots | Per side | Flange, frame, wall, lid, lead, span, slot |
| **Leadless (QFN, DFN, LGA)** | Molded, exposed pad, pads on two or four sides | Count per side and pitch | Body, pad, exposed pad, frame thickness |
| **Small leaded (SOIC, SOT, TO-263)** | Gull leads, with or without exposed tab | Count per side and pitch | Body, lead form, tab |

**The lead count is part of the type, not a parameter.** It changes the pins, and a placed symbol must keep its pins. Changing it makes a new cell.

**First set**, all 35 prototyped in 3D (§7). Sizes in mm, rounded; pitches keep their exact values:

| Type | Body or flange | Height | Leads | Mount |
|---|---|---|---|---|
| TO-248-4 | 20.6 × 9.9 | 3.8 | 4 of 3.8, pitch 8.89 | Cutout |
| OM-1230-4 | 32.3 × 10.0 | 3.8 | 4 of 11.3, pitch 14.12 | Cutout |
| TO-248-6-2 | 20.6 × 9.9 | 3.8 | 6 of 2.5, pitch 5.85, and 2 bias leads from the package's ends | Cutout |
| TO-248-4-2, OM-1230-4-2 | as the 4-lead types | 3.8 | as the 4-lead types, and the same 2 bias leads | Cutout |
| TO-288-6-2 | 25.4 × 9.8 | 3.0 | 3 in, 3 out of 2.0, pitch 6.7, and 2 video leads | Cutout |
| TO-270WB-16 | 17.5 × 9.0 | 2.6 | 11 in, 5 out, three widths | Cutout |
| TO-270WB-16-gull, TO-270WB-14-gull | 17.5 × 9.0 | 2.6 | gull; 11 in and 5 out, 12 in and 2 out | Surface |
| TO-272WB-16 | 23.6 × 9.0 | 2.6 | as TO-270WB-16 | Cutout, bolted |
| CER-360S-2, CER-360B-2 | 9.65 and 20.3 × 5.85 | 3.35, 3.95 | 2 of 5.45 | Cutout; B bolted |
| CER-780S-2, CER-780S-4 | 20.6 × 9.8 | 4.7, 3.8 | 2 of 12.8; 4 of 3.8, pitch 8.89 | Cutout |
| CER-780S-4-2 | 20.6 × 9.8 | 3.8 | as CER-780S-4, and 2 video leads | Cutout |
| CER-1230S-4, CER-1230B-4 | 32.3 and 41.2 × 10.2 | 4.5 | 4 of 11.7, pitch 13.72 | Cutout; B bolted |
| DFN 2×2-8, 3×4-12, 4×4-8, 4.5×4-6, 6×3-14, 6×5-8, 7×6.5-6, 7×10-10 | as named | 0.85 to 1.25 | pitch 0.5 to 1.7 | Surface |
| QFN 3×3-12, 3×3-16, 4×4-20, 4×4-24, 5×5-20, 6×6-20, 8×8-20 | as named | 0.9 to 2.2 | pitch 0.5 to 1.15 | Surface |
| SOIC-8, SOT-23-6 | standard | standard | standard | Surface |
| SOIC-8-EP | 4.9 × 3.9 | 1.5 | 8, exposed pad | Surface or cutout |

The overmolded bias lead is 2.75 mm wide where it leaves the package's end and steps down to a 1.0 mm strip; its shape is TO-248-6-2's outline drawing, and TO-248-4-2 and OM-1230-4-2 use it too. (A ceramic package's is
a different shape.) A lead frame is drawn as an editable layout for these three and for TO-288-6-2, so a designer can correct the leads' shape inside the mold, and the record is then set from the corrected drawing.

**The input and output leads of TO-248, OM-1230 and TO-288 are wider inside the mold**, which makes room for more bond wires. `lead_wi` is the width inside (equal to `lead_w` for a straight lead) and
`lead_shelf` the length of the wide part. From a designer's recollection of the 4-lead TO-248, 6.35 mm for a 3.8 mm lead: 1.67 times the lead, or half the gap to its neighbour where that is less (12.7 mm on the 1230). The ceramic 780 and
1230 types follow the same proportions. No drawing states any of it. Bias leads have no step.

**Users are told the sizes are approximate**, in a few words where they choose or open a package: every maker builds the power packages slightly differently. DFN, QFN and SOIC are close to standard, apart from the exposed pad.

CER is air-cavity ceramic; S is earless and B has bolt slots. Still needing a drawing that can be trusted: TO-270 with 2 leads, QFN 8×8-24, TO-263-2, TO-248-2.

**Names:** a standard body's name where one exists (TO-248, TO-270, SOIC-8, QFN with size and count), else the size class the industry uses (OM-1230, CER-780: the body length in mils). TO-248 is the overmolded 780 size. A few
wide-body outlines are called TO-270 in common use without being a registered standard; the name is kept because it is how designers know them.

## 4. Two layouts, because a package is used from two sides

- **Inside**: slug, inner lead ends, mold or cavity outline. Dies, capacitors and wires are placed on it. This is the cell's primary layout. It reports the free area for dies,
  so a die or capacitor that does not fit can be refused with a reason.
- **Land pattern**: the board's copper, mask, paste and the slug's opening or via field, computed from the same dimensions with the three land densities the chip footprints already have.

A product is then a cell holding a package, dies and wires. The board places the product and draws the land pattern.

### 4.1 Mounting: on the board, or through it

**Not every package is soldered on top of the board.** The way it is mounted is part of the type:

| Mount | Which | What the board has | Package height |
|---|---|---|---|
| **Surface** | Gull lead, QFN, DFN, SOIC, SOT | Pads for the leads; a pad with a via field under the exposed metal | Seating plane on the copper |
| **Cutout** | Straight leads: overmolded and ceramic | Pads for the leads only, and **a hole through the board** for the body. The slug sits on a carrier or heatsink below | The *leads* are level with the board's copper, so the slug is `lead_z` lower (1.55 mm for most) |
| **Cutout, bolted** | Bolt slots | As above, and the screws go into the heatsink | As above |

What follows from it:

- The **land pattern draws the cutout** on the board outline layer: the body plus a clearance, with corner relief for the router. Copper, ground pour and vias keep away from it. Built: `CutoutLandPattern`, read through `BoardShape`.
- The **3D placement** puts the leads on the copper instead of the seating plane. Built: `PackageBody.SeatMm`.
- **The carrier pocket's depth** = `lead_z` − solder − board and copper thickness. Update Layout reports it. A board thicker than `lead_z` allows is a warning: the slug would not reach the heatsink.
- **RF ground goes through the carrier**, not through vias under the part, so the ground current crosses the gap between the board's edge and the slug. EM of the product must include the carrier, the gap and the cutout.
- Some small packages can be mounted either way (SOIC-8-EP), so there the mount is a choice on the instance.

### 4.2 Land patterns of the surface-mount types (built)

The 20 surface-mount types are footprints in circuitRF, through the same system as the chip case sizes: `smt:QFN-4x4-20@N`. There is no second scheme and no `pkg:` prefix. The same picker, density levels, layer roles, generated
cells and Update Layout serve both. Several pads can be one port: `smt:DFN-6x5-8@N:4/5-8/1-3,9`. `SmtPackageTable` holds one row per type and `PackageLandPattern` computes the lands. Pins count counter-clockwise from pin 1 with the exposed pad last, the numbering the 3D views use for QFN and DFN.

Checked against the one mounting footprint the source documents print (SOIC-8 with exposed pad): the land has the same 1.40 mm length, lies 0.15 to 0.24 mm further out on each side, and is 0.56 mm wide against 0.76.

**Frame thickness of the leadless types.** The pad and the contacts are one sheet. Its thickness is dimension A3 of an outline drawing, 0.20 mm (8 mil) for reference in the
JEDEC outlines (MO-220 for QFN, MO-229 for DFN). It can be changed to 8, 10 or 20 mil: `Flange` on the component, `+20mil` in the reference
(`smt:DFN-6x5-8+20mil@N`), and the land pattern does not change with it. Defaults: DFN 4.5×4-6 is 10 mil; DFN 7×6.5-6, DFN 7×10-10 and QFN 6×6-20 are 20 mil; the others
are 8 mil. The default of QFN 8×8-20 is not confirmed. The 3D body draws the contacts full thickness to the body's edge, with no half etch.

**Bias leads.** The `-2` types' extra leads leave the package's two ends. Bent (the default), each turns to run beside the drain and is 1 mm wide; `Straight` lets it run on
out of the end at its full width. `BiasLeads` on the component, `+straight` in the reference (`smt:TO-248-4-2+straight@N`). The land, the board opening's pins and the 3D
body follow (`PackageLeadBody.End`); the lead's L and C estimate does not.

SOT-23-6 (MO-178, lead 0.08 to 0.22 mm) and SOIC-8 (MS-012, 0.17 to 0.25 mm) are drawn at 0.15 and 0.20 mm. Neither has a flange. The pad of SOIC-8-EP is the lead frame's 0.20 mm.

The 15 cutout types use the same scheme (`smt:TO-248-4@N`), from `PackageBodies`: an opening on the board outline layer and one land per lead. The flange has no land.

Not done: vias and a divided paste opening in the exposed pad, and reading a package name
from a bill of materials.

## 5. Pins and circuit model

Each lead has **two pins**: the inner end, where wires land, and the outer end, where the board connects. The slug is one more pin. This is what lets a wire array and a board line meet at
the right planes.

The model is a short line per lead, from the lead's own width, length and height over the slug or board, with a capacitance to the slug and coupling between neighbours. It follows the
parameters without a solve. Each type carries correction factors found once by 3D EM at its defaults, with the range they hold for. Outside that range the cell says so, and `model=em` solves the real geometry.

**Some internal dimensions are assumptions.** Outline drawings of molded packages do not show the slug's thickness or the lead's length inside the mold, and ceramic ones do not show the wall or lid thickness. Each such parameter is marked *assumed* in the record and
in the parameter editor, because they decide the lead's inductance and capacitance.

### 5.1 The Package component (built)

One schematic component, `Package`, whose type is a parameter. Pins, symbol, lead values and land pattern follow the type.

- **Pins**: the outside pins first, the pad or flange last of them, then the inside pins in the same order with an `i` (`1i`, `G1i`). Only the outside pins are the board's, less a cutout type's flange: Update Layout and LVS read no others.
- **Model**: per pin a series inductance with 1 mΩ (0.1 mΩ for the pad), and a capacitance to the pad split between the lead's ends. The resistance keeps DC solvable when a lead is grounded at both ends. Neighbouring leads on one side couple: a mutual inductance between their inductances and a capacitance between them, split between the two ends. The SPICE deck carries both (`K` lines).
- **Values** are estimated from the type's dimensions. `L` and `C` set every lead, `L[k]` and `C[k]` one; `M[j,k]` and `Cm[j,k]` one pair (lead numbers, either order; 0 removes it). There is no blanket `M`: lower-case `m` is the device multiplier. The mutual of a lead over a plane is the two loops' each lead makes with its image, since the leads are far shorter than their pitch; the capacitance between them is that of short coupled lines. Leads facing each other across the package are not coupled in the model (about 11 fF across a CER-780S-4, 1.4 fF across a TO-248-4, by 3D).
- **Corrections** (`PackageCorrections`): factors on L, C, M and Cm from one 3D solve of the package alone at its defaults, with the frequency they hold to. A type with the same leads (`-2`) shares them. Above it, the component warns once per run. CER-780S-4 and TO-248-4 are solved (to 3 GHz); every other type is the estimate alone, and `reference packages <type>` says which. The raw estimates read low: L by 15 % (CER-780S-4) and 49 % (TO-248-4), C by 17 % and 28 %, M and Cm by about half. The stored 3D values are `testdata/packages/lead-coupling-3d.json`.
- **Inside** (`PackageInside`): the area a die or capacitor may stand on (a ceramic type's window, a molded type's slug or pad) and each lead's inner end. `Room` takes rectangles in the package's frame and gives the area left and every part that does not fit: past the edge, on a lead's end, overlapping another, or with nothing to stand on. `reference packages <type>` lists the area and the lead ends. A layout's placed parts are not yet read into it.
- **3D body**: a layout placed in a 3D view brings its packages' bodies, from the same dimension table (`PackageBodies`) the estimates read. *Shown* ones are drawn and left out of a solve.
- **Bond spots** (`PackageBonds`): the top of each lead inside the body, and of the pad or flange, with a height and an inside pin. They are a property of the placed package and no layer holds them, so DRC, Gerber, the pour and planar EM see nothing. The layout editor snaps a foot to one, LVS joins it to the inside pin, and 3D stands it on the body's own solid. Inside pins are compared only for a package a wire lands on.
- **What is inside** (`PackageInterior`): followed from the inside pins through parts and each wBond array, never through ground, a package, or a net an outside pin is on. Update Layout and LVS both leave those parts out unless the layout already holds them.
- **Parts on the pad** (`InsideParts`): a part placed inside a package stands on the highest solid under it that is not mold or a lid, with its own stackup. Overlapping parts stack in the layout's drawing order. With no package, a cell of another technology stands on the board the same way.
- **Not built**: dimensions as parameters; the inside as a layout document; corrections for the other types.

## 6. For the Doherty Designer

Choosing a package gives the tool: the lead model in place of the 6 Ω and 0.05 nH assumed in its §8.7; the number of leads, so two per side allows main and peaking devices in one package; and the free area, which limits
die length, wire length and capacitor size. Place writes the product cell: package, dies, wire arrays and capacitors, in all four views.

## 7. The prototype

35 records through four family generators (overmolded, ceramic, leadless, small leaded) give 35 cells with parametric 3D views. `check` reports no error, warning or note. Those that have a source drawing were measured in 3D against it: overall
length, width and height agree within 0.05 mm, the rounding of the defaults, except TO-270WB-14-gull, which is 2.6 mm high by choice where its source gives the 2.79 mm maximum. Only these three overall sizes are measured; lead and pad positions were checked by eye, on pictures of every package and the undersides of three.

Two further cells place TO-248-4: one with a wider lead, a thinner body and two dies on its slug, and one **mounted in a board cutout** on a carrier with a pocket, where the cross-section confirms the leads level with the copper.

**Slug thickness.** No molded drawing states it, but the ceramic ones show the flange. In all of them the lead's underside is 0.55 mm above the flange's top: 1.02 and 1.57, 1.14 and 1.70, 1.52 and 2.08, 1.63 and 2.18.
TO-248, OM-1230 and TO-288 all have the lead at 1.57, which is the height of the 1.02 mm flange. So their slug is taken as **1.0 mm**. This is an inference. (For ceramic packages the flange is *not* always the same: 1.02 mm in one 780, 1.14 in another, 1.63 in the 1230.)
The TO-270 and TO-272 slug, 0.5 mm, follows the same rule with less support.

**Lead capacitance of TO-248-4**, to the slug and to a ground plane level with its underside, Palace, quality Accurate, order 2:

| Slug thickness | Lead inside the mold | Width inside | Capacitance per lead |
|---|---|---|---|
| **1.0 mm** | **0.8 mm** | **6.35 mm** | **0.81 pF** |
| 1.0 mm | 0.7 mm | 4.8 mm | 0.64 pF |
| 1.0 mm | 0.7 mm | 3.8 mm, straight | 0.57 pF |
| 1.4 mm | 0.7 mm | 3.8 mm, straight | 0.71 pF |
| 1.0 mm | 1.1 mm | 3.8 mm, straight | 0.70 pF |

Each of them matters, so all should be confirmed. Draft quality is not enough for this: with the first prototype's dimensions it gave 1.04 pF where the refined answer is 0.65 pF.

**Not covered:** inductance, layouts, symbols, the circuit model, lead chamfers, rounded or drafted mold, mold locking features.

## 8. Found on the way

- **DXF footprints made only of `3DFACE` triangles import as empty cells**, with a note. A common footprint source writes them this way. The importer should read them.
- **A DXF with no unit stated is read as millimetres.** The same files are in inches, so they would come in 25.4 times too small. `convert` needs a flag for the source's unit, as Excellon has.
- **Downloaded models can be of the wrong package.** A model must be checked against the outline drawing before its numbers go into a record.

## 9. Build order

| Step | Delivers |
|---|---|
| 1 | Records, family generators for overmolded and ceramic, New ▸ Package… and the CLI noun, package technology. 3D view and symbol. TO-248-4 first |
| 2 | Inside layout, and the land pattern with the board cutout, the mounting height, and the package's 3D view used when a 3D view is made from a layout |
| 3 | Circuit model with EM corrections; `model=em` |
| 4 | Leadless and small leaded families; user records, so a company adds its own packages without a circuitRF release |
| 5 | Doherty Designer: package choice, free area, Place |
| 6 | User page and one example: two dies and wires in TO-248-4, on a board |

## 10. Open questions

1. **TO-248 internals**: is 1.0 mm right for the slug (§7), and how long is the lead inside the mold? 0.8 mm is assumed.
2. **Copied cell or shared library?** §1 proposes a copy in each workspace. A shared library would update every design at once, wanted or not.
3. **First set**: is the list in §3 right, and is anything missing that the first release needs?
4. **Names**: are CER-780S-4 and CER-1230B-4 clear enough to designers?
5. **Cutout clearance**: is 0.15 mm per side a good default?
