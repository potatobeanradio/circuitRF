# circuitRF — Bumps, Pillars, Flip-Chip and Stacked Dies

**Status:** agreed (rev 2). Built through FC-6 (§11); §2 says what exists · **Date:** 2026-12-25 ·
**Reads with:** `workspace-and-project-tree.md` R47j (a cell of another technology is a part), [`package-library.md`](package-library.md),
[`wbond.md`](wbond.md), [`lvs.md`](lvs.md) §4.6 and §4.8, [`em-3d.md`](em-3d.md) §6

Numbers marked **[run]** came from running circuitRF for this note. Numbers marked **[calc]** are closed-form arithmetic, not a field solve.

## 1. Recommendation

1. **A bump type is defined in the `.ctech`** of whatever carries the bumps: the die's process, or the package's or board's technology. It is data: shape, size, height, materials.
2. **A bump is a shape on that type's drawing layer.** A placed `BUMP` part draws one, and so does an imported die that already has its bump layer. Both are read the same way.
3. **A placement gets one new choice, *Mount*: Face up or Face down.** Height, lands and connections then follow from the bumps.
4. **The circuit model is optional and comes in steps**: ideal, one bump, the whole joint with its ground return, then EM. A beginner's schematic has no bump in it and still passes LVS.
5. **Every cell is read in its own technology, at any depth.** A joint is found where metal meets metal in height and plan. Layer numbers of two technologies are never compared.
6. **Die stacking uses the same rules.** Most of it exists; §7 lists what is left.

So the answer to "a component, or something in the `.ctech`?" is both: the type is the process's, and the placed bump is a component that names it, as a via already is.

## 2. What exists today

| Need | Today |
|---|---|
| A die of another technology on a board or in a package, at any depth | Yes: drawn, LVS'd and built in 3D with its own stackup |
| Face-down mounting | Yes: **Mount**, in 2D, 3D, LVS and height, at any depth |
| Bumps or pillars | Yes: a shape on a bump type's layer. Joints, height, 3D, thermal and LVS follow |
| Height of a part | Automatic, on its bumps if it has any, or **Stands on** and **Gap**. Shown in Properties |
| Material in the gap (die attach, underfill) | Yes: **Fill** |
| Bumps put on a die's pads | Yes: **Add Bumps…**, in the die or in the layout under it |
| Board lands under a die | Automatic, in copper and mask, on every reader of the layout. **Lands** turns them off |
| Bumps in the schematic | Optional: `BUMP`, one for each net, `N` in parallel, or `BUMPS`, one for each die with its coupling and C |
| Balls under a package | Yes: **Add Bumps…** offers the metals with pins; for a part that stands face up it opens on the bottom one |
| Bump maps | `import bump-map` draws a table's bumps on a die; `convert` writes the table |
| Dies stacked in drawing order (Bring to Front) | Yes, in 3D and, since this note, in LVS |
| Two dies of the **same** technology stacked in a layout of that technology | Yes, with **Stacked die** ticked on each. Without it both are artwork of one die, and `check` and the 3D view warn |
| A stack with no board under it | Yes. It stands at zero |

**Fixed while writing this** (`src/Design/RESOLVED.md`, "Stacked parts" and "Stacked die"):

- A stacked part stood at the height of the highest metal anywhere on the part below. Over bare substrate it floated by the metal's thickness (3 µm), which also breaks the heat path.
- Parts held inside the lower cell were not counted, so a die placed over a module that held a die was built **inside** that die.
- LVS joined a stacked die's underside to the board copper under the whole stack, and read a wire's foot on the upper die as being on the lower one.
- LVS looked for the metal under a part on the layout's topmost metal layer only. It takes every metal that nothing solid covers.

## 3. The bump type

A new list, `Bumps`, in the `.ctech`. Omitted when empty, so an existing file is unchanged.

| Field | Meaning |
|---|---|
| `Name` | "Cu pillar 75" |
| `Shape` | `Pillar` (straight sides, any outline) or `Ball` (a sphere flattened at both ends) |
| `Layer` | The drawing layer whose shapes are bumps of this type. The shape is the bump's plan size |
| `On` | The conductor it is built on, by name. Top metal gives bumps on the face, back metal gives bumps on the back |
| `Diameter` | The size a new one is drawn at. A bump that is drawn has the size of its shape |
| `Height` | Metal to metal **when mounted**, in the technology's units |
| `Material` | The body: copper, gold, solder |
| `CapMaterial`, `CapHeight` | A pillar's solder tip, part of `Height` |
| `BallDiameter` | Optional, for a ball: its size before reflow. `Height` is then computed from the solder volume and the two pads |
| `Land` | Diameter of the land drawn for it, and its mask opening |
| `MaxCurrent` | Optional; a DC run warns above it |

Example of the volume rule: a 100 µm ball between two 80 µm pads settles at 69 µm, 106 µm across its middle **[calc]**. It ignores the die's weight, and `Height` can always be typed instead.

**Built-in types**, offered in any technology and copied into it on first use. Rounded, generic and to be reviewed: copper micro-pillar 25 × 30 µm, copper pillar 75 × 60, solder bump
100 × 70, gold stud 75 × 40, package ball 300 × 220.

**Why not a stackup row?** A stackup row is a band across the whole plane, and a via row must join two conductors of the *same* technology. A bump is neither: it ends on metal of another technology.
Keeping bumps out of the stackup also leaves every existing reader of it alone.

**Why the `.ctech` and not the assembly rules (`.wasm`)?** The same split as for bond pads: the technology says what the bump *is*, and the assembly file says what a house can *do* with it (smallest gap it can underfill, placement
accuracy). Those rules are in §8.1.

## 4. Placing a die face down

### 4.1 For a beginner

1. Drag the die onto the board.
2. In **Properties**, set **Mount** to **Face down**.
3. If the die has no bumps, the row offers **Add Bumps…**: pick a type, press OK. One lands on every pad.

**A pad** is metal with an opening in the passivation over it, or metal with a pin on it: the die's own pin, or the one pin of a placed cell. A `BONDPAD` always is one. `BondPads` finds
them for bumps and for bond wires. A bump with no opening under it anywhere, at either end, goes through the coat and joins, which Add Bumps…, LVS, `check` and the 3D view warn about; one wider than its opening is ordinary.

The die is mirrored, stands on its bumps at the right height, and its lands appear in the board's copper. **New 3D View from Layout**, LVS and Update Layout work with nothing else to set. No layer is ever mapped by hand.

### 4.2 The Properties rows

| Row | Default | For experts |
|---|---|---|
| **Mount** | Face up | Face down |
| **Stands on** | Automatic (exists) | Any stackup layer, for a cavity |
| **Gap** | Automatic: the bumps' height, or 0 | Any length |
| **Fill** | None | A material: underfill under a bumped die, die attach under a face-up one |
| **Lands** | Automatic | None, when the land pattern is drawn by hand |

Rows are always present for such a part, so nothing moves when Mount changes.

### 4.3 Which cell holds the bumps

**Whichever cell they are drawn in.** Normally the die, so each placement of it has them. A die from a kit that must not be edited, or one bumped at assembly, takes its bumps in the *board's* layout, under the die,
with a type from the board's technology and `On` = top copper. **Add Bumps…** asks which when the die can be edited. It gives a bump only to pads without one, in either cell, so a second type can follow the first.

### 4.4 Height

The part comes down until the first bump touches the metal under it. A bump that then does not reach its land is an open joint, and is reported with its distance. This one rule covers unequal bumps, a land on a different layer, and a
capacitor under the die that is taller than the gap.

### 4.5 Lands

Automatic lands belong to the placement and are real copper of the layout that holds it: seen by DRC, planar EM, Gerber and the mask, on whichever side the die is. They move with the die. **Convert to Shapes** makes them editable.
A die with no bumps draws none, so existing designs do not change. In a cavity they are on its floor's metal, with no mask opening.

### 4.6 On the canvas

Face-down dies are drawn see-through and mirrored, bumps on top, with a dashed outline to tell them from face-up ones.
A die or a package is placed with its designator off; one tick in Properties draws it.

## 5. Sub-cells of differing technologies

The case to design for is a chiplet on an interposer, in a package, on a board: four technologies, some face down. The rules:

1. **A bump is described only by the technology of the cell it is drawn in.** Its layer, height and materials are looked up there.
2. **A joint is metal touching metal in one height frame**, in nanometres. Each side is read in its own technology, and in its own resolution.
3. **`Mount` is stored on the placement, in the cell that places it, and composes.** A module mounted face down carries everything in it over, its own face-down dies included, which then face up. `Side` (top or bottom of a board) already composes this
   way; the two are separate, so a die can be face down on the bottom of a board.
4. **What a part stands on includes what the lower cell holds**, at any depth. Fixed in this round for parts on top; bumps, balls and parts on the *underside* must count in the same way.
5. **A bump that lands on nothing in its own cell is a pin of that cell.** That is how a die's bumps become the pins the board sees, one level at a time, and how LVS stays a level-by-level comparison.
6. **Automatic lands take their layers from the technology that receives them**: the board's copper and mask roles, or an interposer's top metal, which has no mask.

A part must be mirrored exactly when it is face down or on the bottom, but not both. Any other combination cannot be manufactured, and `check` will say so. The Mount and Side controls keep it right by themselves.

## 6. The circuit model

### 6.1 How big is it?

| Bump (diameter × height, pitch) | One bump alone | Ground–signal–ground loop |
|---|---|---|
| Cu micro-pillar 25 × 30, 50 µm | 3.7 to 5.7 pH | 5.4 pH |
| Cu pillar 75 × 60, 150 µm | 5.0 to 8.3 pH | 8.4 pH |
| Solder bump 100 × 70, 200 µm | 5.1 to 8.7 pH | 8.9 pH |
| Package ball 300 × 220, 500 µm | 17 to 29 pH | 26 pH |

**[calc]** The range is the two closed forms in `ViaFormulas`. They part company here because a bump is shorter than it is wide, so the model had to be calibrated against 3D solves; they follow. The loop uses the higher form.

**[run] Calibrated 2026-12-25 in two 3D solvers, EMerge and Palace.** A signal strip between two ground strips on the board, each 1.1 bump
diameters wide, three bumps, and the same strips on the die; everything a perfect conductor in air. L and C are what the joint adds to the same
strips run straight through at one height, both lines ending under the bump's centre. EMerge's numbers:

| Bump (diameter × height, pitch), µm | L the joint adds, by height ×0.5, ×1, ×1.5 | at pitch ×0.8, ×1.25 | C it adds at the size itself | Rods by themselves in signal and ground, no coupling |
|---|---|---|---|---|
| 25 × 30, 50 | −1.7, −0.1, +3.1 pH | −0.1, +0.1 pH | 0.9 fF | 8.5 pH |
| 75 × 60, 150 | −5.3, −4.3, −0.2 pH | −4.1, −4.1 pH | 1.8 fF | 12.5 pH |
| 100 × 70, 200 | −6.8, −6.5, −2.7 pH | −6.2, −6.2 pH | 2.1 fF | 13.1 pH |
| 300 × 220, 500 | −20.4, −18.2, −6.1 pH | −15.9, −18.5 pH | 8.7 fF | 42.7 pH |

- **The two solvers agree:** complex VSWR between their S11 at most 1.006, |ΔS| at most 0.003, the added L within 0.15 pH (0.6 pH for the ball).
- **A bump as wide as its line adds less than nothing**: it stands in place of a length of thin strip that has more inductance than it has. With a
  strip 1.5 diameters wide the 75 µm pillar adds +0.4 and +0.1 pH where it added −4.3. So the number belongs to the bump and its line together.
- **Where the line ends decides the number.** Ending both lines at the bump's near edge gives +12, +33, +43 and +108 pH for the same four.
- **Rods by themselves in the signal and both grounds are further from the solves than no bump at all**: VSWR 1.09 to 1.17 at the four sizes, against 1.04 to
  1.05 with nothing (at 3000/diameter-in-µm GHz: 40 GHz for 75 µm). The loop with coupling, 5.4 to 26 pH, is too high as well.
- **One L and one C are the whole joint.** Taken at a quarter of that frequency, they give the solve back at the top of it to VSWR 1.000. The C is
  signal to ground bump, rises with height and falls with pitch, and underfill will multiply it.

- 8 pH is 1.4 Ω at 28 GHz and 3.9 Ω at 77 GHz. A bond wire of 0.5 nH is 88 Ω at 28 GHz.
- **The board under the die usually matters more than the bump.** A 50.4 Ω microstrip on 100 µm GaAs falls to 40.8 Ω with a ground plane 60 µm over it, and to 33.1 Ω at 30 µm **[run, `circuitrf line`]**. No bump model shows this; only EM of the die *with* the
  board does, or a cut-out in the board's ground. The help page must say so near the top.
- **Heat leaves through the bumps.** A 60 µm copper pillar 75 µm across with a 20 µm solder cap is about 100 K/W **[calc, run]**: 10 W through 20 of them is a 50 K rise.

### 6.2 Four levels, each optional

| Level | In the schematic | What it does |
|---|---|---|
| **1 Ideal** | Nothing: the die's pin is on the board's net | LVS accepts it, and notes that the bumps are ideal and about how large they are |
| **2 `BUMP`** | One two-pin part for each net: `Type`, `N` in parallel, `Diameter`, `Height`. An array of bumps is one for each net it touches | Series R(f), and an L only if one is typed: lines drawn to the bump's centre already hold it (§6.1). Sizes come from the type and can be tuned or swept |
| **3 `BUMPS`** | One part per mounted die, two pins per net | R, L and C of the whole joint from its real positions, with coupling and the **ground bumps as the return** (§6.3). Placed by hand, filled by Update Schematic from Layout |
| **4 EM** | `model=em` on the cell | The real geometry |

`BUMPS` is to a flipped die what a wBond is to bond wires: the same dynamic symbol, matrix reduction and way of carrying its geometry. Its inductances are those of short parallel cylinders, which wBond's thin-filament
formulas do not cover, so that part is new.

### 6.3 `BUMPS`

The reference is the bump's centre: both lines end under it. With d the diameter, h the height, p the pitch and w the line's width:

- **L** is the partial-inductance matrix of short round rods at the map's positions, self and mutual, reduced to the nets, less the inductance of the
  line each bump stands in place of. That is subtracted after the reduction, a net's mean over its number of bumps; before it, the matrix can lose
  its positive sign. In pH/µm of diameter:
  `0.167·(h/d)^0.57·exp(−1.08·(w/d − 1.1))·(1 − 0.48·d/p) + 0.10·max(1.1 − w/d, 0)`, p being the nearest bump's.
- **C** is that of line charges at the same positions which add to zero, over the length two bumps face each other:
  `h·(0.75 + 0.19/(p/d − 1)) + 0.42·d·|w/d − 1.1|`, times `Er`. Half is at each end. The kernel is a logarithm; the exact two-cylinder form
  gives a matrix with negative eigenvalues for a dense array.
- **R** is each net's bumps in parallel, with skin effect and the solder cap.

**[run] Against the solves**, at 3000/diameter-in-µm GHz in 100 Ω, the lines included:

| | VSWR between the answers | \|ΔS\| |
|---|---|---|
| `BUMPS` and EMerge, 37 joints | at most 1.011 | at most 0.0056 |
| `BUMPS` and Palace, 22 of them | at most 1.005 | at most 0.0020 |
| No joint at all and EMerge | up to 1.12 | |

**Range:** h/d 0.35 to 1.8, p/d 1.33 to 3.5, w/d 0.6 to 2.0. Outside it a run warns. In it: ground–signal–ground, ground–signal, two signals side by
side, and one case with a ground plane one diameter under the line.

**Not covered.** All solves are single rows of perfect conductors in air. A two-dimensional array and an underfill use the same formulas and have not
been solved. Two neighbouring signals couple by +0.8 pH in the model and −0.3 pH in the solve (75 µm): the lines they stand in place of
couple too, which is not modelled. It is worth |ΔS| 0.0014 at 40 GHz.

The map is in the part's own frame and its nets are the die's pins, so moving or turning the die changes nothing in it. A run compares it with the
saved layout; LVS reads it as a `BUMP` on each net and checks that each pin is on the die's pin of that name.

## 7. Stacked dies

Every stack is a combination of what stands on what, which way it faces, and what is between:

| Stack | How it is made |
|---|---|
| Wire-bonded pyramid | Place both; the front one stands on the back one. **Works today** |
| Overhanging or staggered | The same, offset. **Works today** |
| With a spacer or film | **Gap** works today; **Fill** gives it a material |
| Face to face, on micro-bumps | Upper die: Mount face down. **Works today** |
| Dies on an interposer | Each face down on it; the interposer has bumps of its own on its back metal, joined through its through-vias. **Works today** |
| Package with balls | Balls on the package's bottom metal; the board gets the lands. **Works today** |
| Package on package | The same again, one level up. **Works today** |

**Same technology.** A placement has a **Stacked die** box (`StackedDie` in the `.clay`). A cell of another technology is a part of its own without it, and does not show the box. There is no
"treat as artwork" for one of those: its layer numbers mean other layers, and **Flatten** already asks where each goes. Mounting face down will imply it.

What is missing beyond bumps:

- **A face-down die as the lower one.** What the next die stands on is then its back.
- **Seeing the stack.** Built: Properties shows a part's bottom and top height, and the **Side View** (§7.1) shows a cut through the layout.

### 7.1 The Side View

A strip under the layout, in the layout's own tab, opened and closed the way the Layers list is.

- **What it cuts is the 3D view's elaboration** of the layout as it is in the editor, unsaved edits and wires included, so it cannot disagree with 3D about a height. It is
  read once per change, in the background; moving the cut only slices what was read.
- **It opens on the cut through the most bumps**, then the most wires, then the most parts. The cut is written to the `.clay` (`SideCut`) only once moved.
- **A left–right cut shares its lengths with the plan**, so the two always line up. Any other cut has its own ruler, pan and zoom.
- **Heights are stretched to fill the strip, to 3 times at most**, and the picture says by how much. Without the limit a small tall part in a wide board looks like something else.
- **The cut line is on the layout only while the strip is open.**

## 8. Checks

| Where | What |
|---|---|
| DRC in the die's technology | Bump pitch, size, distance to the die edge, pad around the bump. Existing rule kinds, since a bump is a drawn shape |
| DRC in the board's | Lands and mask, as any copper |
| LVS | A bump on the wrong net, on no metal, or across two nets; swapped or mirrored dies follow from this |
| LVS, a run | A `BUMPS` pin on another pin of its die; a `BUMPS` whose map is not the layout's |
| `check` | A bump that does not reach; parts that overlap in 3D; a die whose bumps are all to one side of its middle; an impossible mirror |

### 8.1 The assembly house's rules

The technology says what a bump is; the `.wasm` says what a house can do with it. Its rule language has three functions of a bump, evaluated by `DrcBumpCheck`
over the joints `InsideParts` found, so they cannot disagree with LVS or 3D about what is joined:

| Function | Measures |
|---|---|
| `bump_pitch(set)` | Middle to middle, to the nearest other bump of the same die in the set. Checked in the die's own layout too, before it is mounted |
| `underfill_gap(set)` | The shortest joined bump under a part that has a Fill. A part with none has no gap to fill |
| `placement_margin(set)` | The least of: a bump's middle to the edge of its land, and its outline to metal of another net at the same height |

A set is `all`, `pillar`, `ball` or a type's name in quotes. A rule names one set, and measures bumps or wires, not both. Metal under solder mask is not
counted, and metal joined to the bump's own land elsewhere is not another net.

## 9. EM and thermal

- **3D:** bumps are solids with their own materials, faceted as the 3D sphere already is; Fill is a dielectric block between the parts. They follow the layout, so a sweep of `Height` or `Diameter` re-meshes by itself.
- **Thermal:** the same solids and materials, on the solver that exists.
- **Planar:** the board solves with the lands, and the die is left out, with a note that points to a 3D view. **Decided: mounted parts are simulated in 3D only.** Both are layered
  media, so a flipped die could be stacked upside down on its board, but its substrate would then be endless in plan, with no edge, no shape to the fill and none to
  the bumps. Its answer would need a 3D solve to be believed, and that is the solve to run.

## 10. Files, command line and agents

- `.ctech`: `Bumps`. `.clay` placements: `StackedDie` (built), `FaceDown`, `GapFill`, `Lands`. All omitted at their defaults.
- **One risk:** an older circuitRF ignores a field it does not know, so it would open a face-down die face up, without a word. Raising the format version only in files that use `FaceDown` makes it refuse instead. Recommended.
- No new verb: `check`, `lvs`, `render`, `em` and `netlist` all see bumps. `explain` lists each part's height, what it stands on and its joints. `import bump-map` reads a table of name, x, y and net, and `convert` writes one.

## 11. Build order

Each step is useful by itself. The requirements and gates are in `docs/briefs/brief-flip-chip.md`.

| Step | Delivers |
|---|---|
| **FC-1** | Built. Stacking finished: *Stacked die*, a stack with no board, *Fill*, heights in Properties |
| **FC-2** | Built. *Mount* face down: 2D, 3D, LVS and height, at any depth; the mirror check; the format-version rule |
| **FC-3** | Built. Bump types, bumps read from the layer, joints, automatic height, bumps in 3D and thermal |
| **FC-4** | Built. `BUMP`, **Add Bumps…**, automatic lands, Update Layout. *The beginner's path is complete here* |
| **FC-5** | Built. 3D calibration, `BUMPS`, bump maps in and out |
| **FC-6** | Built. Balls on packages, `examples/Flip Chip` and the help page `reference/flip-chip.html` |
| **FC-7** | Built. Side View, and the assembly rules in `.wasm`. The planar study was dropped (§9) |

**Acceptance:** one design with four technologies, two of them face down, that passes LVS, fails it when any one bump is moved to the wrong net, and has the right height for every part in 3D. For the model, a ground–signal–ground bump transition solved by two
3D solvers, compared by the VSWR between the answers.

**The example** (`examples/Flip Chip`): a GaAs die on a laminate twice, wire-bonded and flipped, with S21 of both from the circuit and from a 3D solve; and
`Stack`, the acceptance design. `FlipChipExampleTests` moves each of its 18 bumps in turn.

## 12. Decisions

| | Decided |
|---|---|
| 1 | The bump type is in the `.ctech`; a bump is a placed part (§1) |
| 2 | LVS passes with no bump in the schematic, with a note |
| 3 | Lands are drawn automatically for a bumped part, and only for one |
| 4 | Two dies of one technology are told apart by a setting, *Stacked die*, with a warning when two overlap without it |
| 5 | A file with a face-down die is refused by a version that does not know it. Low priority while nothing uses it |
| 6 | The five built-in types and sizes of §3 stand, and can be tuned later |
| 7 | Every step of §11 is to be built; the order is free |
| 8 | The reference of a joint is the bump's centre |
| 9 | `BUMP` is a resistance, with an L only when one is typed. The fitted L and C are `BUMPS`'s |
