# Brief LC — editing a placed line in the Line Calculator, and coax

The Line Calculator can put a line in a schematic, but it cannot take one back out, and its coaxial line has no cross-section,
no field plot and no field solve. Five steps. LC-1 to LC-4 are independent, except that LC-2 needs LC-1's second item.
Models: `docs/design/planar-line-models.md`.

**All five are done (2026-12-23).** "What exists today" describes the state before them.

## What exists today

- **Place Component** builds a new part from the *dimension* boxes (`LineCalcViewModel.PartToPlace`), adds `FieldSolve`, `Etch` and
  `Cutout` when the field solver is chosen, and puts it on the pointer of the last active schematic. The *board* boxes are not carried. When
  they differ from the technology it still places the part, and says that it simulates on the schematic's own board.
- **COAX** is a component (`CoaxialLineModel`, exact TEM). Its dimensions, `Er`, `TanD` and `Sigma` are all its own rows, and no
  technology is read. It has no layout.
- **Place in 3D** already draws a coax: pin, dielectric, shell and a coaxial port at each end (`C3dLines.Coaxial`).
- **Swap Line Type** already rewrites a placed line as another type in one undo step, with its name and wiring kept.

## LC-1 — three defects

1. **The top ground touches the check boxes in the field view.** `LineCrossSectionRenderer` reserves 14 px over the section when a field is
   shown, and a top plane is drawn 14 px thick above the section, so nothing is left. Reserve the plane's thickness as well, at the
   bottom too, and keep it when `FitPadding` shrinks a short pane. Check GSLIN and SLIN in the smallest window, light and dark.
2. **A placed COAX loses its dielectric and metal.** `Er`, `TanD` and `Sigma` are board boxes in the calculator and rows of the part in the
   schematic, and `PartToPlace` reads only the dimension boxes. A line sized for εr 1.5 is placed with εr 2.1. Found by reading the
   code: reproduce it first. Write the three rows, and drop the "schematic's own board" message for a coax.
3. **A coax opens on the board's εr.** `Start` gives every substrate box the technology's number. A cable has no board: open on the
   component's defaults.

## LC-2 — edit a placed line

**R-lc2-1 — The command.** Right-click a line part ▸ **Open in Line Calculator…**. It is there for every part the calculator can place:
the `Parts` table read backwards, held in one place so the two directions cannot differ. One instance at a time.

**R-lc2-2 — The window.** Title `Line Calculator — TL1`, which follows a rename. One window per instance; asking again raises it, as the
Match Designer does. The first button reads **Update TL1** in the space Place Component has. Place as SnP and Place in 3D stay as they are.

**R-lc2-3 — What is loaded.** The dimensions in the units the instance states them in. The board is the one a run would give this instance:
its layer rows, its technology and its own overrides, through the injection the run uses. `FieldSolve` chooses the method, and `Etch` and
`Cutout` fill their boxes. An SLIN opens as centred or offset by its two heights. A length held as an angle opens as a length.
The first answer must equal the part's own model.

**R-lc2-4 — What Update writes.** Only what was changed in the window, as one undo step. Name, position, wiring, label places and
every other row stay.

| In the window | On the instance |
|---|---|
| A dimension, `Etch`, `Cutout`, the method | Written, in the unit the instance had |
| Length, on an instance stated electrically | Written as the angle that gives it, at the instance's own frequency |
| Element changed within its sort (single line, or pair side by side) | Swap Line Type's rewrite, then the values |
| Element changed to anything else | Refused: the pins differ |
| A board value the instance states itself (`Er` on a COAX, an `H` override) | Written |
| **Any other board value** | **Refused** |

**R-lc2-5 — The board refusal.** Board boxes stay editable, since trying another substrate is half of what the window is for. Update is
refused while one differs from the schematic's, naming the boxes, for example "H and εr are not this schematic's board." A **Reset** button
puts them back. Frequency is not part of the board. The same applies to solder mask, roughness and the layer under the line.

**R-lc2-6 — Variables.** A row holding an expression (`W = w50`) loads as its value where that can be resolved. Left alone, it keeps its
expression. Changed, it is refused: "W is w50. Change w50 in the schematic." Writing a number over it would quietly break a sweep.

**R-lc2-7 — When the schematic has moved on.** The instance was deleted or its schematic closed: refused, saying so. A row was changed in
both places: refused, naming it. Undo in the schematic does not close the window.

**Gate.** For every part in `Parts`: load an instance on a technology, and Update with no change leaves the document byte-identical; change one
dimension, and Update then Undo restores it. One test each for the board refusal, an expression row, and an electrical length. Look at the
menu, the title and the refusal.

## LC-3 — a field solver for coax

**It can be added without changing the solver.** The calculator turns the field solver off for coax because every section it builds is a stack
of flat layers. The solver itself takes closed polygons. Tried with a 32-sided pin, and the shell as two half rings, at 1 GHz:

| Line | Field solver | Exact | VSWR |
|---|---:|---:|---:|
| Di 0.91, Do 3.05 mm, εr 2.1 | 50.10 Ω | 50.04 Ω | 1.002 |
| Pin off centre by 25 % of the space around it | 48.67 Ω | 48.61 Ω | 1.002 |
| by 50 % | 44.00 Ω | 43.93 Ω | 1.002 |
| by 75 % | 34.25 Ω | 34.17 Ω | 1.003 |
| Two dielectric layers | 58.95 Ω | 58.87 Ω | 1.002 |
| Round pin, 3 mm square shell | 52.56 Ω | 52.48 Ω (closed form, not exact) | 1.002 |

About 0.15 s each. The solver reads 0.1 to 0.2 % high because it includes the metal's internal inductance, which "exact" leaves out: its lossless values agree within 0.03 %. Conductor
loss is within 1 % of the formula, and |E| within 1 % at three radii.

For a centred pin the formula is already exact, so the solver adds the **picture**. It earns its place on the shapes the formula cannot
do.

**R-lc3-1 — The section.** `LineCrossSection.Coaxial(di, do, offset, …)`. The pin's polygon has the circle's area. The two halves of the shell
must not touch: with a shared face the solve returned **NaN** at 48 sides, and a slit of 0.002 rad between them cured it.

**R-lc3-2 — NaN is a refusal.** The solver returned that NaN as a result, with εeff = 1. It must refuse instead, for every section.

**R-lc3-3 — The drawing.** One scale for both axes: the renderer may stretch height by up to 2.6 times now, which makes an ellipse of a circle.
The shell as one ring, dielectric only inside it, `Di` and `Do` dimensioned, and no field drawn outside the shell.

**R-lc3-4 — Pin offset.** A box in the calculator and an optional `Offset` row on COAX, zero by default. The impedance has an exact
closed form, so the component needs no field solve; the loss rises with it (by 26 % at 50 %). `C3dLines.Coaxial` moves the pin, and its port must be
checked: `C3dPortAnnulus` is concentric, so an offset pin may need another port, or a refusal.

**Gate.** Solver against closed form at offsets of 0 and 50 %, within 0.3 %. Look at the drawing, the field, and the field in dB.

## LC-4 — COAX takes a material

**R-lc4-1 — Rows.** `Dielectric` names a material, and `MaterialLibrary` the `.cmat` it is in, relative to the schematic: the pair a bond-wire
part already uses for its metal. Optional. Without them, `Er` and `TanD` are typed as today.

**R-lc4-2 — Where a name is looked up.** In `MaterialLibrary` when stated, else among the workspace technology's materials. So a cable stays
independent of any technology, and can still use one's materials. A name found in neither is refused; it never falls back to 2.1.

**R-lc4-3 — One source.** Choosing a material replaces the `Er` and `TanD` rows with their values shown beside it, and choosing "Typed" brings back
what was typed. A netlist that states both is refused. So is a material with no εr, a direction-dependent εr, or a μr other than 1.

**R-lc4-4 — One place resolves it.** An injection in `src/Design`, as the board lines have, for a schematic and a hand-written netlist alike. The
netlist a schematic makes carries the numbers, as it does for a board line; a name written in a `.cnl` by hand is looked up when that is read. `Conductor` does the same for `Sigma`, from a metal's σ at 20 °C.

**R-lc4-5 — The calculator** offers the same list beside εr for a coax, and places the name. **Place in 3D** gives the solid that material by
name, instead of making one from the numbers.

**Gate.** A named material and its typed numbers give identical S-parameters, from a schematic and from a `.cnl`. One test for the unknown name.

## LC-5 — what is left on lines

Each stands alone. In the order suggested:

1. **Update Layout does not draw a cut-out.** The schematic simulates an opening that the artwork does not have, so EM of the layout answers for a
   solid plane. This is the one that can mislead.
2. **3D parts land at the origin.** Offer the pointer, as a schematic placement does.
3. **Artwork recognition** writes TLIN for a stripline with copper beside it. GSLIN is that part now.
4. **MBCLIN has no 3D ports.** Its outer strips need a port each to a plane that the other strip may cover.
5. **A pair of coplanar lines with no plane** (CPW's pair) has no component and no entry in the calculator.
6. **BCLIN and MBCLIN have no `FieldSolve` row**, so mask and etch cannot reach them.
7. **Trace temperature over a cut-out** is not reported, since its heat path is the plane that was cut away.

Not proposed: a layout for COAX, and more formula parts. A new shape is better reached through the field solver.

## Decisions

Work goes ahead on the default unless changed.

| Question | Default |
|---|---|
| Board changed in the window, then Update | Refuse, with Reset (R-lc2-5) |
| Dimension that is a variable, changed in the window | Refuse, naming the variable (R-lc2-6) |
| Button text while editing an instance | "Update TL1" rather than "Place Component" |
| Several lines selected | The clicked one only |
| Coax shapes beyond an offset pin (square shell, layered dielectric) | Later: the solver does both, and each needs boxes, a drawing and a component model |
| A direct **Place in 3D** on a schematic part | No: Open in Line Calculator, then Place in 3D |

Order: LC-1, LC-2, LC-3, LC-4, then LC-5 from the top.
