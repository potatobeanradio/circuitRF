# Brief FC — bumps, pillars and face-down dies

**Status (2026-12-25): FC-1 to FC-6 are built. FC-7's Side View is built; its other two items are not started.** The design is `docs/design/flip-chip.md`: read it first. It
holds the reasons, the circuit numbers and the decisions. This brief says what to build, in what order, and how to tell that it works.

## What is missing

circuitRF places a die of any technology on a board or in a package, at any depth, and draws, checks and builds it in 3D. It cannot mount
one face down. Mirroring a die gives a mirror image that still stands face up. Nothing describes a bump, so a flipped die has no height, no
joint in LVS, no path for heat and no circuit model. Wire-bonded stacks work; stacks joined by bumps do not.

## Decided

| Question | Answer |
|---|---|
| LVS with no bump in the schematic | Passes, with a note that says how large the bumps are |
| Board lands under a bumped die | Drawn automatically; can be turned off |
| Same-technology dies | The user ticks **Stacked die**. circuitRF warns about two overlapping dies and never decides for the user |
| Older versions and face-down files | Refuse to open them. Low priority, but cheap: do it in FC-2 |
| Built-in bump types and sizes | As listed in the design's §3; may be tuned later |

## Rules for every step

1. **"Is it a separate part" is asked of the placement**, through `ChipCells.IsChip(inst, …)`, never of the cell.
2. **A new field on a placement has to survive every copy.** Several readers build a `LayoutInstance` field by field, and a field left out is
   lost in silence. `StackedDie` was lost this way in the picture import. Search `MirrorX = ` under `src/Design/Layout`,
   `src/Design/PictureData` and `src/Ui/Layout`, and decide at each one. The ones that matter: `LayoutGeometry.Clone`,
   `LayoutInstanceTransform.ComposeInstances`, `LayoutFlatten` (two), `StreamLayoutImport`, `LayoutPictureData`, `PictureLayoutImport`.
3. **A bump is described only by the technology of the cell it is drawn in.** Heights are compared in nanometres, never in DBU.
4. **One function decides seating and one decides joints.** `InsideParts` seats parts. FC-3's joint finder is read by LVS, 3D, `check`, the
   lands and the circuit part. A second copy of either will disagree with the first.
5. **Omitted at the default.** A file that uses none of this is written byte for byte as before.
6. **UI text is a few words**, controls do not move when a value changes, and every new row, dialog and canvas state is rendered with
   `tools/UiSnapshot` and looked at.
7. **Tests:** one per claim, on small layouts made in the test. EM solves are run by hand, one at a time, and are not tests.

## FC-1 — finish stacking

**Built:** parts stand on what is under them, at any depth and over bare substrate; LVS joins a stacked die to the part under it; **Stacked die**;
a stack with no board; the warning for two overlapping dies drawn as one.

**R-fc1-1 — Fill.** `GapFill` on the placement: a material name, looked up as a body's material is. Properties row **Fill**, default None. In 3D it
is a block over the overlap of the part's outline and what it stands on, from one to the other, minus anything already in the gap. With no gap
it draws nothing, and the row says so.

**R-fc1-2 — Heights.** Properties shows **Height**: the part's bottom and top above the layout's datum, in the layout's unit, read only. `explain`
prints the same two numbers and what the part stands on, from the same function.

*Gate:* a die on a die with a 20 µm gap and a fill conducts heat through it in the thermal problem's solids; the heights in Properties, `explain`
and the 3D solids are equal.

## FC-2 — Mount: face down

**R-fc2-1 — The field.** `FaceDown` on the placement. It composes like `Side`: a part inside a face-down module is turned over with it. The part is
upside down when exactly one of `FaceDown` and `Side == Bottom` holds, counted down the whole path.

**R-fc2-2 — The control.** Properties row **Mount**: Face up / Face down, for any part that can be a chip. Changing it mirrors about the part's own
origin, as `SetSelectedInstancesSide` does, in one undo step. For a cell of the layout's own technology it also sets `StackedDie`, and Undo
restores both.

**R-fc2-3 — Height.** Everything that reads a part's top or bottom must answer for a turned part: `InsidePart.Frames`, `HighestUnder`, `FaceUnder`,
`RestsNm`. A face-down part rests on its highest metal, or on its passivation where that is higher. What the next part stands on is then its back.

**R-fc2-4 — LVS.** The face that meets the layout below is the part's top metal. A back metal that faces up takes a wire or another die.

**R-fc2-5 — Canvas.** Face-down parts are drawn see-through with a dashed outline. Hit testing, snapping and LOD follow.

**R-fc2-6 — The mirror check.** A part must be mirrored exactly when it is upside down. `check` reports any other combination as an error that names
the placement, because it cannot be manufactured.

**R-fc2-7 — The format version.** A `.clay` with a `FaceDown` placement is written as version 2; every other one stays at 1, unchanged. The reader accepts
both. An older version then refuses the file instead of drawing the die face up.

*Gate:* an asymmetric die with four pads on different nets, face down on a board, on the bottom of a board, and inside a module that is itself face
down. Each pad's plan position and height are worked out by hand and compared in 2D, in the 3D solids and in LVS. Swapping two nets fails LVS.

## FC-3 — bump types, joints and 3D

**R-fc3-1 — The type.** `Bumps` in the `.ctech`, with the fields of the design's §3. `TechValidation` covers unknown `Layer`, `On` and materials, a height
or diameter that is not positive, and a cap taller than the bump. The technology editor lists the types beside Bodies.

**R-fc3-2 — The built-in types.** The five of the design's §3. Choosing one in a technology that lacks it copies it in, with a drawing layer when none is
free. A shipped technology file is never changed.

**R-fc3-3 — Reading bumps.** A shape on a type's layer is a bump. One function lists them for a cell at any depth: type, position, plan outline, the
conductor it is built on, and its net.

**R-fc3-4 — Joints and seating.** A bumped part comes down until its first bump touches metal. Each bump then ends in one of four ways: joined; short of
its land, with the distance; over no metal; or touching two nets. **Gap**, when set, overrides the height and the same four answers are given.

**R-fc3-5 — A bump with no partner in its own cell is a pin of that cell**, named for the pad's net, so the level above sees it.

**R-fc3-6 — 3D and thermal.** A pillar is its outline extruded, with its cap as a second solid. A ball is a faceted sphere (`C3dFacetedSphere`) flattened
at both ends. `Height` and diameter can follow a 3D view's variables. A ball given by `BallDiameter` gets its height from the solder volume and
its two pads.

**R-fc3-7 — The bump layer is not metal of the plane.** Planar EM, Gerber copper and copper DRC leave it out. GDSII writes it.

*Gate:* bumps of two heights on one die: the short one is reported open, with the right distance. A 100 µm ball between two 80 µm pads is 69 µm high.
A die on 20 copper pillars has the thermal resistance of the design's §6.1 within the solver's error. LVS fails when any one bump moves to
another net.

## FC-4 — the beginner's path

**R-fc4-1 — Add Bumps….** On the **Mount** row when the die has none, and in the layout menu for a die's own layout. It asks for the type, and for which
cell when the die can be edited. One undo step, one bump on each pad. A pad too small for the type is listed, not shrunk.

**R-fc4-2 — Lands.** Automatic lands belong to the placement and are generated when read, like a placed cell's artwork. They take the receiving
technology's outer copper and its mask opening through `SurfaceRoles`; a technology with no mask gets the metal alone. DRC, planar EM,
Gerber, LVS and rail analysis all see them. Properties row **Lands**: Automatic / None. **Convert to Shapes** makes them ordinary shapes and
sets None.

**R-fc4-3 — `BUMP`.** A two-pin component: `Type`, `N`, `Diameter`, `Height`, `Material`. Series R(f) and L, from the type unless typed. Formulas:
`ViaFormulas`, whose two closed forms differ for a part this short (superseded by FC-5: L is zero unless typed). Its artwork is a bump on its layer.
It takes a symbol, a help entry, a place in the palette, and the netlist and `check` support any part has.

**R-fc4-4 — LVS.** With no `BUMP` in the schematic the bumps join nets and LVS says once per die that they are ideal, and how large they are. With them,
each is matched as a device.

**R-fc4-5 — Update Layout** places a die face down when its nets reach the board through `BUMP`s, and keeps a Mount the user has set.

*Gate:* start from a die and a board. Drag it on, set Face down, Add Bumps, OK. With nothing else set, LVS passes, the 3D view builds, and the Gerber
files hold the lands and their mask openings. Moving the die moves them.

## FC-5 — the model of a whole die

**R-fc5-1 — Calibrate first.** Solve a ground–signal–ground transition in two 3D solvers, for the four sizes of the design's §6.1 and for one height and one pitch
either side. Compare every pair as the complex VSWR between the two answers, with |ΔS| beside it, and `BUMP` against both. Fit a correction only if it
is needed, and record its range. Outside the range the part warns.

*State, 2026-12-25:* done. The reference is the bump's centre. `BUMP` is a resistance with an optional typed L; the fit is in `BUMPS`. The formulas, the range
and what is not covered are in the design's §6.3.

**R-fc5-2 — `BUMPS`.** One part for a mounted die, two pins per net: R, L with coupling, and C, from the real positions, with the ground bumps as the
return. The symbol, the reduction and the way geometry is carried are wBond's (`WBondSymbolProvider`). The inductances are those of short
cylinders, which wBond's formulas do not cover. **Update Schematic from Layout** fills one that is
placed, and a run warns when it no longer matches the layout. It does not place one: that command draws no wires, and a schematic with no bumps is complete.

**R-fc5-3 — Bump maps.** `import bump-map` reads name, x, y and net, and says which columns it took for which. `convert` writes the same table. A name that
matches no pin is listed.

*Gate:* `BUMPS` with one signal and two grounds agrees with the calibration solves over the stated range. A map written and read back is the same map.

## FC-6 — packages, the example, the help

**R-fc6-1 — Balls.** Package types with balls on their bottom metal, using the same bump type and joint finder. The board gets their lands. The FC-2 gate is
repeated with a package on a package.

**R-fc6-2 — The example.** `examples/Flip Chip`: one GaAs die on a board twice, wire-bonded and flipped, S21 of both on one plot, with a 3D view. Another
page holds the acceptance design below.

**R-fc6-3 — The help page.** A page of its own: the three steps first, then the sizes, then stacks. It says near the top that the board's ground under the
die often changes the die's circuits more than the bumps do, and shows a cut-out in that ground.

## FC-7 — later, each on its own

- **Side View:** built. A strip under the layout that cuts it along a line and shows dies, bumps, fill and wires, with separate scales for height and width (design §7.1).
- **Planar spike:** can the planar solver take a flipped die and its board as one layered medium? The result is a written answer, not a user feature.
- **Assembly rules** in the `.wasm`: smallest gap that can be underfilled, placement accuracy, bump pitch by type.

## Order

FC-2 needs nothing from FC-1. FC-3 needs FC-2, and FC-4 needs FC-3. FC-5 and FC-6 need FC-4 and not each other. **Ship FC-2 to FC-4 together**: a face-down
die without bumps, or bumps without lands, leaves a user halfway.

**The main risk is FC-2's composition.** A sign error shows only for a part turned over twice, or on the bottom of a board, so its gate uses an
asymmetric die and numbers worked out by hand. **The second is FC-5:** the two closed forms differ by 1.5 to 1.7 times at these sizes, so the model
may need a fitted correction, and nothing may call it accurate before R-fc5-1 is done.

## Acceptance for the series

One design with four technologies: a chiplet face down on an interposer, in a package, on a board, with a second die face down. It passes LVS, fails when
any one bump is moved to the wrong net, has the right height for every part in 3D, and writes manufacturing files for the board that hold its lands.
Then the **Flip Chip** example, opened by someone who has not seen this brief: the die mounted face down with only the three steps.

## Notes

- Findings go in `src/Design/RESOLVED.md`, `src/Core/RESOLVED.md` or `src/Render/RESOLVED.md`, beside the code they are about.
- Update the design's §2 and §11 as each step lands, so that its "today" stays true.
