# PA Designer: amplifiers on a die

**Status: built, parts A to G (Findings 8 to 14).** Read
[`brief-pa-designer.md`](brief-pa-designer.md), `docs/design/pa-designer.md`, `docs/design/doherty-designer.md` §7 and §8.5,
`docs/user/src/reference/writing-plugins.md` (views, `derive`), and `src/PaDesign/RESOLVED.md`.

## Why

The form factor *MMIC* gives a schematic of ideal lines and lumped parts. It has no die: no technology, no size, no bond pads, no layout, no
EM, and no way to say that part of the amplifier is off the chip. Nothing says whether the design fits the die it is meant for. The shipped
example is a 28 V GaN amplifier in a workspace whose technology is GaAs, because circuitRF ships no GaN MMIC technology.

## Decisions

- **MM-1. The design holds a list of dies.** Each has a technology, a width and height, an arrangement and bond pads. One is shown and
  offered now. Every block names its die, so that a splitter on a die of another technology is later a second row and not a new file format.
- **MM-2. Each block says where it is**: on the die, in the package, or on the board.
- **MM-3. Not fitting is a message, never a refusal.** Every step still runs, and Place still places; what does not fit is drawn outside the
  die's edge.
- **MM-4. The arrangement belongs to the designer.** The Designer offers a floor plan, the blocks can be moved, and what was changed in the
  placed layout is kept when the design is placed again. Place must stop writing over a die layout.
- **MM-5. Networks are designed on the process's own parts from the start**: its capacitor density, its spirals with their loss and their own
  resonance, its line widths. An ideal inductor is never the answer that is reported.
- **MM-6. Planar EM on the die, 3D EM for wires, bumps, package and board.**
- **MM-7. By section while tuning, the whole die in one solve as an option at the end.** Sections are cut at the transistors only. One network,
  the output combiner above all, is never cut in two (Findings 4).
- **MM-8. Capacitors, resistors and transistors are taken out of the EM** and put back as circuit parts on ports (component ports). Metal is
  always solved with its thickness.
- **MM-9. The placed schematic gives the report's numbers** (PA-6 of the PA Designer's brief), for a die as for everything else.
- **MM-10. Single path before Doherty.** It has no combiner, so it proves the die, the layout and the EM with half the parts.
- **MM-11. The two examples' processes.** 3.5 GHz: 100 µm SiC. 28 GHz: 50 µm SiC, where the solver reaches the third harmonic and a ground via has about a
  quarter of the inductance; its Doherty runs at 28 V (Findings 7). Both thicknesses ship.

## What to build

**R-mm-1. A GaN on SiC technology** shipped with circuitRF: 100 µm SiC, two thick gold metals with an air bridge, MIM capacitor, thin-film
resistor, backside vias, a passivation with pad openings. Two of them, on 100 and on 50 µm of SiC. Generic values, each with its source, none from a real process. It states what the
Designer needs and today's MMIC technology does not: the capacitor's voltage limit, the metal's current limit for each width, the transistor's gate
pitch and the least distance from metal to the die's edge. A process kit's technology is used the same way, and says when one of these is missing.

**R-mm-2. The Die step**, shown for the form factor *MMIC* in place of *Pinout* and *Module*:

| Setting | |
|---|---|
| Technology | Any MMIC technology of the workspace, of a kit, or circuitRF's own |
| Width, height | The die's size; 0 for *as small as it can be* |
| Transistor | The kit's own part, or a model with a generic outline (R-mm-6) |
| Where each block is | A table: input match, splitter, driver, interstage, output match and combiner, drain feeds, gate feeds, decoupling. *Die*, *package* or *board* |
| Output combiner | *Lumped*, *distributed*, *off the die*. The default follows the frequency (R-mm-4) |

**R-mm-3. Does it fit.** From the first numbers on, the step shows the area each block needs, from the outlines the part generators draw and not
from a formula, with room between the blocks and to the edge. One line: *Needs 3.4 × 2.6 mm, die is 3.0 × 2.5. Largest: output combiner.* Below it, what
would help, each with what it costs: move the drain feeds or the output match off the die, a capacitor of more density, narrower inductors where the
current allows. The review and the report carry the same line.

**R-mm-4. Networks of the process's parts.**

- **Lumped Doherty combiner**: the 90° inverter as a π of a spiral and two capacitors, with each device's own output capacitance inside the
  capacitor beside it; then a low-pass match to 50 Ω, a series blocking capacitor and one drain feed at the node.
- **Distributed**: lines, bends and tees on the die; open stubs or capacitors; the same feed as a line of a quarter wave or less.
- **Between them**: a short line loaded by capacitors, for the frequencies where a spiral resonates and a quarter wave does not fit.
- **Default**: the distributed one where a quarter wave is less than a third of the die's longer side, the lumped one where its largest spiral
  stays under half its own resonance at 2f0, else the loaded line. The choice and the numbers behind it are shown.
- **Loss is part of every goal.** The step shows the power lost in the output network next to the efficiency.
- **Current and voltage.** A width is never less than the technology's current limit asks for, dc and RF together; a capacitor over its voltage limit is
  drawn as two in series. Both are said.

**R-mm-5. Floor plan.**

- A **view of the die to scale**: the outline, the pads, and each block as the outline its parts need. RF from left to right, the main path above
  the peaking one, drain supplies along the top and gate supplies along the bottom.
- **Two or three arrangements** to start from, as pictures: *straight*, *folded* (output beside the driver, for a square die) and *mirrored* (peaking
  path above). The sizes follow the parts, so an arrangement stretches; it is not a drawing with fixed places.
- **Blocks can be dragged** and turned. Each has a position in the design (a `quantity` pair, so the layout view's handles move it and Undo
  works). A block that was moved stays; the others make room or say that they overlap.
- **After Place, the layout editor.** Each block is a cell and the die is a cell of blocks, so moving a block there is moving one instance, and a line
  inside a block can be redrawn. **Read from layout** takes the blocks' positions back into the design.
- **Placing again keeps the changes**: a block cell whose layout was edited is updated the way *Update Layout from Schematic* updates one (what is
  drawn stays, what changed size changes), and never written new. *Start the layout over* is the way to drop the edits, and asks.
- An edited block marks its EM result as out of date, and no other block's.
- **LVS runs after every Place and every read-back**, and its errors are on the page. Joining parts pin to pin does not keep a strap off its neighbour
  (Findings 2).

**R-mm-6. Transistor outline.** A kit's transistor brings its own artwork. For a `.cmodel` alone: a generator with the finger count, finger width and
gate pitch, a source via at each end, gate and drain manifolds. It is a place to put metal against, labelled *generic outline*; it
passes the technology's rules and is recognized by LVS.

**R-mm-7. Bond pads.** A table and a picture, as the module's pinout: function (RF in, RF out, a drain or gate supply, ground, not connected), side, position along
it, size, and probe pads (ground, signal, ground) for the RF ones. Ready-made: *all supplies on top and bottom*, *mirrored*. A pad that the
arrangement's routes cannot reach is refused by name, with the sides that can.

**R-mm-8. EM of the die.**

- **Sections**: input match, interstage, output network. Each is its block's cell, with a port at each transistor pin, pad and cut-out part. Solved one after
  the other and kept: a change in one block solves that block again.
- **Uncalibrated ports** at every section's edge. Metal on a die stands too close for a calibrated one (Findings 5). The dry run says so when a port
  would be refused, which it does not do today.
- **Two meshes**: *Quick* (two cells across, no edge mesh, thick metal) while tuning, *Final* with the edge mesh for the numbers to report.
- **Ground vias at high frequency.** The planar solver refuses a via longer than about a twentieth of a wavelength: 46 GHz through 100 µm of SiC. The 28 GHz design is
  on 50 µm for that reason (MM-11). On 100 µm the page says up to where the harmonics are solved. Dividing a via along its length in the solver is a job of its own,
  not part of this brief.
- **Frequencies**: the band, 2f0 and 3f0, and the low end the stability check needs, as three short sweeps and not one long one.
- **Whole die in one solve**: a button of its own at the end. It says the unknowns, memory and time first. Where it does not fit the machine's memory, the
  sections' result stands and the report says so.
- **Rematch on EM** moves the capacitors and gate voltages on the solved result with nothing solved again; a changed spiral or line solves its section again.
- The table compares circuit models, sections and whole die, each load as a VSWR, and the output network's loss.

**R-mm-9. How it is tested.** *Bare die on probes*, *QFN on a board*, *die wired to a board*, and later *flip chip on a board*. Each places one more bench: the die as
a block, its wires or bumps, the package and the evaluation board, through the leadless package's own flow, with 3D EM for everything outside
the die. Supply decoupling that is off the die is placed here. Flip chip comes last and says what it changes: the board faces the
die's lines, and heat leaves through the bumps.

**R-mm-10. Two examples**, both on the technology of R-mm-1, replacing *Doherty MMIC*: a lumped Doherty at 3.5 GHz, 5 W average; and a
distributed one at 28 GHz of lower power, on a GaN model of a shorter gate, at 28 V (Findings 7). Each has its layout, passes the design rules and LVS, and runs from its own files.

**R-mm-11. Docs**: the user page's MMIC part, the limits list, and a paragraph in the model page on what a representative model may be used for.

## Order and gates

| Part | Delivers | Gate |
|---|---|---|
| A | R-mm-1, R-mm-6 | `check` clean; the outline passes the rules and is recognized by LVS |
| B | R-mm-2, R-mm-3, R-mm-4 for one path | A single path at 3.5 GHz on the process's parts: harmonic balance of the placed schematic against the evaluator; the fit line against the placed parts' real outline |
| C | R-mm-5, R-mm-7 | The same placed as a die: rules and LVS clean. A block moved and a line redrawn in the layout editor are still there after a value changes and the design is placed again |
| D | R-mm-8 | Sections against the whole die: loads at every transistor within a VSWR of 1.05 at f0. Rematch on EM reaches the circuit design's power and efficiency, or says what the metal costs |
| E | The Doherty: combiner and splitter in B to D | The 3.5 GHz example, then the 28 GHz one |
| F | R-mm-9: probes, QFN, die on board; R-mm-10, R-mm-11 | A die in a QFN on a board, solved in 3D outside the die |
| G | Flip chip | One example in both mountings |

Eleven Doherty designs and the single-path ones of the other form factors place the same files as before each part.

**Tests**, six at most: the fit line against real outlines; a placed die's cells and pads; an edited block kept through a second Place; a pad out of reach refused
by name; the capacitors cut out of every section; a list with a second die read and written unchanged.

**Memory.** One field solve at a time, watched, at most 9.5 GB on a 16 GB machine.

## Risks

- **The layout is the hard part, not the EM.** Parts change size as the design is tuned. The arrangement stretches along rows; a general router is not
  attempted. If part C's gate fails, blocks are placed apart with rat's nest lines between them and joined by hand.
- **Models outside their range.** Tees and crosses of 40 µm lines on 100 µm of substrate are below the width their formulas were fitted for. Until a
  section is solved, the page says the networks are estimates.
- **Heat.** The die's temperature comes from the transistor's gate pitch and the substrate, for which the leadless package's path is the model.
- **Stability** at low frequency with little decoupling on the die: the review runs with the off-die parts in place, never with ideal supplies.

## Not in this brief

Ground vias divided along their length in the planar solver, Dies of two technologies in one design (the list of MM-1 leaves room), three-way designs, a general router, statistical yield, spirals in 3D EM.

## Findings

**The trial, 2026-12-31.** Parts from circuitRF's own generators on a scratch GaN on SiC technology: 100 µm of SiC, two 3 µm gold metals, 301 pF/mm². Schematics were
drawn from a netlist and laid out by Update Layout from Schematic, with nothing placed by hand. Times are of a 10-core, 16 GB machine.

1. **The automatic layout is a usable start for a block.** A 3.5 GHz combiner of 16 parts (three spirals, four capacitors, 22 Ω main device) came out joined, 12 of 12
   connections, LVS clean, at 1.6 × 1.9 mm. Most of that is empty: it does not pack, so the area of R-mm-3 cannot be read from it.
2. **It can short two nets.** In the 28 GHz combiner one capacitor's ground strap was drawn across the other stub. The update reports it as a warning and LVS as an error, but
   its summary still reads *Joined 8 of 8*. Which arm of a tee points where decides it, so an arrangement must own its orientations.
3. **Capacitors must be cut out of the EM.** Left in, the same 3.5 GHz network has 30,803 unknowns and is refused: a 0.2 µm film under a cell of 274 µm. Cut out:

   | Mesh | Unknowns | Three frequencies | Memory | Load at the main device against *Final*, VSWR at 3.5 GHz | Loss, 3.5 GHz |
   |---|---|---|---|---|---|
   | Flat metal, 2 across | 2,514 | 14 s | 0.6 GB | - | 0.78 dB |
   | *Quick*: thick metal, 2 across | 5,548 | 35 s | 1.6 GB | 1.09 | 1.39 dB |
   | *Final*: thick metal, edge mesh | 11,654 | 211 s | 8.7 GB | 1 | 1.20 dB |
   | Circuit models | | | | - | 0.72 dB |

   Against *Quick*, flat metal is a VSWR of 1.27 away and the circuit models 1.25. **Both show little more than half the loss**, so an efficiency worked out on
   circuit models alone is too high by about half a decibel of output network here. The tee and cross models say themselves that they are outside their range.
4. **Where to cut.** Main device's load against one solve, 3.5 GHz, *Quick*:

   | Cut | Largest VSWR | |
   |---|---|---|
   | At the combining node, inside the output network | 1.12 | as large as the mesh's own error |
   | At the transistor, input match 0.3 mm from the output network | 1.03 | coupling between the two −59 dB or less |

   The two sections took 10 s and 19 s, the one solve of both (9,900 unknowns) 54 s and 3.4 GB. One frequency, one layout, no driver: part D repeats it on a whole design.
   By these figures a two-stage Doherty is 30,000 unknowns or more at *Quick*, at the limit of a 16 GB machine, and past it at *Final*.
5. **A calibrated port was refused** for metal 90 µm from its line (it wants five substrate heights), and the dry run had passed the same setup.
6. **Distributed networks are small and need the EM most.** The 28 GHz combiner has 709 unknowns at *Quick* and 2,241 at *Final*, a few seconds each. The load of the circuit models is a
   VSWR of 3.0 from *Final*, of *Quick* 1.29: at 28 GHz *Final* is quick enough to be used throughout. Above 46 GHz its ground vias are refused, so its second harmonic
   (56 GHz) is not solved; on 50 µm of SiC the dry run accepts up to 84 GHz.
7. **The device at 28 GHz.** 8 × 50 µm, class AB, 100 °C, gate resistance added until K is above 1.05, load-pull at 3 dB compression; representative models, no measured part:

   | Model | Supply | Power | Best efficiency | Small-signal gain | Load as a resistance across the output capacitance |
   |---|---|---|---|---|---|
   | Existing 48 V model of more gain | 48 V | 33.0 dBm | 39 % | 8.5 dB | 238 Ω |
   | Shorter gate | 48 V | 35.0 dBm | 52 % | 12.9 dB | 252 Ω |
   | Shorter gate | 28 V | 32.1 dBm | 54 % | 12.5 dB | 145 Ω |

   48 V works for a single path: at equal power its output network loses 0.43 dB against 0.20 dB (line models), over a narrower band. **For a Doherty of modest power it does not
   fit the lines**: the inverter's impedance is the main device's load, 126 Ω for 0.8 mm at 48 V, and a 10 µm line on 100 µm of SiC is 102 Ω. At 28 V it is 73 Ω, a 38 µm line. A 48 V
   Doherty needs a main device of 1.4 mm or more, about 27 W at the peak. Hence 28 V for that example. The 3.5 GHz one stays open to 48 V, where the higher load is a help.
8. **Part A, 2026-12-31.** `mmic-GaN_2LM_100um` and `mmic-GaN_2LM_50um` ship. No new format field and no second generator: `PartLayouts` sends a placed `.cmodel` to the existing FET
   generator. A cell with the transistor (8 × 50, 16 × 50, 12 × 75, 8 × 250 µm) and every kind of passive passes the rules and LVS. What part B reads, all shown by `explain`:

   | Name | Value |
   |---|---|
   | `MimCapDensity` | 221 pF/mm² (0.3 µm film). The trial above had 301, so its capacitors grow by 36 % |
   | `MimVoltageLimit` | 120 V |
   | `Metal1CurrentLimit`, `Metal2CurrentLimit` | 6000 A/m, 6 mA/µm |
   | `DrainCurrent` | 500 A/m of gate, average at full drive |
   | `GatePitch` | 30 µm |
   | Rule *Metal To Die Edge* | 50 µm from a rectangle on `Die Edge`. Metal wholly outside the rectangle is not reported: the fit line has to say it |

   For the parts that follow:
   - A drain strip lies over its contact, so fingers longer than about 125 µm carry more than its metal allows, and a source strap limits how many short fingers one cell can
     have (16 × 50 µm is just over). The generator says both. Larger devices are several cells side by side, which the floor plan must place and feed.
   - The transistor grounds its own source: the schematic's source goes to ground with no VIAGND. The kits' own transistors may differ.
   - `MLIN` takes the top metal unless told: lines on the die name their metal.
   - Finding 2 goes for opens as well. *Joined N of N* is not proof; LVS is.
   - The octagonal spiral (OSPIRAL) does not join its line on any technology: at its default 2.5 turns its pin is 1 nm off the metal. Mend it before R-mm-4 may choose it; the square one is sound.

9. **Part B, built 2026-12-31.** The page is `DieStep.cs`, the die `src/PaDesign/Die.cs`. A single path, n78 (3.3 to 3.8 GHz), 1.5 W average and 9 W peak at 28 V,
   on 100 µm SiC, level 1 transistor. *Design die* takes about 7 s:

   | | Harmonic balance | Evaluator, same output network |
   |---|---|---|
   | Peak, 3.3 / 3.55 / 3.8 GHz | 9.4 / 9.8 / 10.1 W | 9.8 / 10.1 / 10.2 W |
   | Efficiency near the peak | 57.2 / 57.7 / 58.3 % | 62.2 / 62.1 / 61.8 % |
   | Efficiency at the average | 23.9 / 23.5 / 23.0 % | 24.0 / 23.5 / 23.1 % |

   **Corrected with part E**: these were designed as if the transistor had no output capacitance (Finding 12). With it, and 9 Ω·mm of added gate resistance, without which this gate has no resistance to match:
   9.7 to 9.8 W, 57 to 61 % near the peak, 22.5 to 24.1 % at the average and 0.24 dB of loss, the evaluator within 0.4 W.

   The load is within a VSWR of 1.06 of the one asked for, the output network loses 0.14 to 0.15 dB, and the die needs 2.18 × 1.94 mm. The placed schematic, run by itself, gives
   the same numbers. The gap near the peak is mostly the feed spiral's dc resistance, which the evaluator does not have: with the spiral bypassed at dc the peak rises by 0.7 W and
   the efficiency there by 2 points. The harmonics are not it: shorting them at the drain changes nothing. A feed as wide as its current allows is therefore not wide enough
   for the best efficiency, and part D's tuning should weigh its dc loss.

   The other two kinds, harmonic balance against the evaluator at 3.55 GHz: *distributed* 10.2 / 9.9 W, 60.8 / 60.9 % near the peak, 0.24 dB, 23 mm long; *loaded line*
   10.5 / 10.1 W, 61.9 / 61.9 %, 0.17 dB, 16 mm long. Neither suits a die at this frequency. Their figures leave out the dc loss of the lines: circuitRF's line models are a
   short at dc.

   - **An engine fault came up and is mended**: in harmonic balance a device fed from an ideal supply through a line alone got no supply (`src/Core/RESOLVED.md`).

   What is different from the brief, and what the next parts need:
   - **Automatic asks the output spiral, not the largest.** The drain feed is there to resonate the transistor's capacitance and its own capacitance only adds to that;
     asked about the feed, the rule refused spirals at 3.5 GHz and chose lines that need 11.4 mm.
   - **Four blocks**, each a cell of its own: input match, gate feed, output match, drain feed. A block off the die is an ideal inductor or capacitor for now; its package or
     board parts come with part F. The table takes *Package* and *Board* and treats them alike.
   - **The driver is not on the die.** The page says so when the design has one.
   - **The fit line packs the blocks in columns** and has no room for routing, pads or probe pitch. Part C's floor plan replaces that estimate.
   - **The blocks' own layouts are not joined yet.** Update Layout from Schematic leaves the three-way node of both matches open, and puts no pin on a supply that meets two parts.
     Part C places the parts and draws those nodes itself; until then LVS of `_in` and `_out` reports one open each.
   - The report has no form for a die (it needs a package); the review page carries the fit line. Both come with R-mm-10 and R-mm-11.
   - *Module* is still in the list of steps: a step can be shown by amplifier type, not by form factor.

10. **Part C, built 2026-12-31.** The page is *Floor plan* (`FloorStep.cs`), the plan `src/PaDesign/Floor.cs`. The single path of Finding 9 on a composed FET, placed: LVS and the design
    rules are clean straight, folded, mirrored, with lines as matches, with a block off the die, and with typed pads including a ground pad and an unused one. With one block moved and one
    line redrawn in the layout, a capacitor changed and the design placed again, both edits are there; LVS then names the open and the short the moved block made, and after *Read from
    layout* and Place it is clean again. The die needs 2.55 x 2.25 mm straight, 2.58 x 2.40 folded, 2.55 x 2.45 mirrored.

    What is different from the brief, and what the next parts need:
    - **The fit line is the floor plan's**, with its lines, pads and probe pitch. The column packing of part B is gone; it read 2.18 x 1.94 mm. Where a die does not fit, the other arrangements are
      tried first and shown with their size.
    - **Placing again merges, it does not update.** Kept whole, an edited block lost its joints as soon as a capacitor changed size. What the designer changed stays, shape by shape in a
      block and net by net on the die, and the rest is new.
    - **The lines between blocks and to the pads are not in the circuit.** The schematic joins the blocks with nothing, the pads are in it. The drain's line to its feed is part of the
      match, so part D has to solve the die's own metal as a section too.
    - **No die layout without a model**: a level-1 device has no layout. The blocks get theirs, and Place says why the die has none.
    - **A gate resistor of few ohms is left out.** 0.5 ohm in the film is 1 mm wide and 10 um long, fed at its middle by a 10 um line, and no such resistor. Under 200 um of width the
      page says that there is none.
    - **Lines are drawn straight.** At 3.5 GHz a distributed die is 11 mm long; a line is not folded yet.
    - One metal layer: a line does not cross another. A pad that would need it is refused by name, with the sides where it could be.
    - An edited block does not yet mark an EM result out of date, since there is none before part D.

11. **Part D, built 2026-12-31.** The page is *Die EM* (`DieEmStep.cs`), the sections `src/PaDesign/DieEm.cs`. On the single path of Finding 10:

    | | Unknowns | Memory | Time |
    |---|---|---|---|
    | Input side, 16 frequencies | 4,661 | under 3.6 GB | 3 min |
    | Output side, 16 frequencies | 7,194 | 3.6 GB | 7 min |
    | Whole die, 10 frequencies | 10,425 | 6.7 GB | 9 min |

    - **Gate, loads**: sections against the whole die within a VSWR of 1.009 in the band, 1.016 at 2f0, and 1.44 at the drain at 3f0, where the load is nearly all reactive.
    - **Gate, rematch**: 8.4 W and 18.4 % at average power on the EM, 8.8 W and 19.3 % on circuit models, worst in the band. The difference is the metal's: the output loses
      0.33 dB instead of 0.15. Moving the capacitors does not recover it. The placed bench gives the page's numbers. Both are of the design of Finding 9 before its correction; the comparison of the two stands.
    - **Two sections, not three.** The feeds are solved with the match on their side of the transistor, with the lines between them.
    - **Quick against Final**, output side at 3.55 GHz: a VSWR of 1.014, and 0.30 dB of loss against 0.26.
    - **Final needs more than 16 GB** on this die's output side: 13,382 unknowns, about 12 GB. The page refuses it there and says so. The solver's peak is four matrices, part of it not
      collected in time; that is a job in the solver.
    - The dry run now says when a port would be refused. It found three faults of the local grid and one of the ground vias, all at ports close together; they are in
      `src/Engine/Mom/RESOLVED.md`.
    - Not done: the gate voltage in the rematch. A single path's does not depend on the metal; a Doherty's peaking gate does, so it comes with part E.

12. **Part E, built 2026-12-31.** The same pages, for two transistors: `DieStepTwo.cs` tunes, `Floor.cs` arranges. Two Dohertys on a composed FET, each placed with LVS and the design rules clean.

    | Worst in the band | Circuit models | Solved metal, as designed | Rematched | Resized | Resized and rematched |
    |---|---|---|---|---|---|
    | **28 GHz**, 27.5 to 28.35, 28 V, 50 µm: peak, 7.4 W asked | 7.3 W | 5.8 W | 6.6 W | 6.6 W | 6.9 W |
    | Efficiency near the peak | 40.6 % | 34.4 % | 42.6 % | 40.7 % | 43.4 % |
    | Efficiency at the average, 1.4 W | 23.2 % | 21.1 % | 26.8 % | 22.5 % | 24.2 % |
    | Gain | 7.5 dB | 7.4 dB | 8.2 dB | 7.5 dB | 6.9 dB |
    | **3.5 GHz**, 3.3 to 3.8, lumped, 100 µm: peak | 30.7 W | 23.1 W | 25.1 W | 22.7 W | 24.5 W |
    | Efficiency near the peak | 57.2 % | 45.4 % | 47.4 % | 44.7 % | 45.3 % |
    | Efficiency at the average | 39.2 % | 36.5 % | 34.2 % | 38.0 % | 35.2 % |
    | Gain | 14.3 dB | 11.7 dB | 13.2 dB | 12.9 dB | 13.7 dB |

    The dies are 3.85 x 3.60 mm and 4.53 x 2.69 mm. Quick EM: 5,135 + 1,658 unknowns, 2.5 GB, 19 min; 7,325 + 8,085 unknowns, 5.4 GB, 18 min.

    - **At 28 GHz every 50 µm of metal is a part.** Of two designs that worked on circuit models one did not amplify on its own metal and one gave 2.5 W: the lines between the blocks, then the joints, were not in the circuit. With both in it
      the first solve is within 1 dB. The findings are in `src/PaDesign/RESOLVED.md`.
    - **Resize from EM** is new: lines, spirals and capacitors are moved until the metal does what the circuit did; then the die is placed and solved again. Rematch moves capacitors alone and needs no solve.
    - **At 3.5 GHz the resized metal shows both transistors the design's loads (a VSWR of 1.1 to 1.7) and the peak is still 1 dB short.** The output loses 0.5 dB more, which is the spirals'. The rest is most likely the
      second harmonic, whose loads differ by a VSWR of 10 to 19: no tuning of the die weighs them yet.
    - **Automatic** chooses spirals at 3.5 GHz and lines at 28 GHz. A 3.5 GHz Doherty of lines needs 5.9 x 13 mm or more, since lines are not folded.

    Not done: harmonic loads in the tuning; more than one transistor in a path; a driver on the die; a report for a die; the efficiency ledger, which still shows the level-1 circuit for a die.

13. **Part F, built 2026-12-31.** The page is *Test mount* (`MountStep.cs`), the cells `src/PaDesign/Mount.cs`. The 3D solve holds the wires, the package or the board's ground, and the start of each line, around a blank die
    with a port on every pad; the die's own metal comes from its planar EM. Worst in the band, the die on its EM on both sides:

    | | Saturated | Efficiency near it | At the average | Gain | VSWR in and out, matched | Solve |
    |---|---|---|---|---|---|---|
    | 28 GHz on probes | 6.9 W | 43.7 % | 24.2 % | 6.9 dB | | |
    | 28 GHz on a 6.6 mil board | 6.4 W | 40.9 % | 23.7 % | 6.5 dB | 2.74 to 1.12, 2.96 to 1.15 | 29,850 tetrahedra, 4 GB |
    | 28 GHz in a 6 x 6 mm QFN | 4.1 W | 25.7 % | 19.7 % | 2.4 dB | 4.68 to 1.29, 4.98 to 1.25 | 51,000 to 55,000, 5.8 GB |
    | 3.5 GHz on probes | 23.3 W | 46.4 % | 40.2 % | 13.7 dB | | |
    | 3.5 GHz in an 8 x 8 mm QFN | 21.7 W | 45.7 % | 36.6 % | 12.8 dB | 1.69 to 1.24, 1.67 to 1.24 | 26,061, 3.8 GB |

    - **The gate is met**: a die in a QFN on a board, solved in 3D outside the die, with no LVS or DRC error on the mount or its board.
    - **A QFN does not suit 28 GHz** with a wire of this length and nothing on the die to match it. The 28 GHz example is therefore a die wired to a thin board, and the 3.5 GHz one is in the QFN.
    - **Both examples run from their own files** on circuit models. Their EM setups ship, the solved S-parameters do not. The 28 GHz one was rematched once more after this table, and its metal solved again: 6.3 W on probes and 6.0 W on its board at the worst frequency.
    - **Those powers are saturated.** At 3 dB compression from the lowest drive the mounted dies give 9 to 12 W at 3.5 GHz and about 2 W at 28 GHz, where the gain at saturation is about 0 dB. The pages
      now show both. The powers in Findings 9 to 12 are saturated ones too.
    - **The models' power density is fictitious** for 28 V: about 7 W/mm at 3.5 GHz and up to 4.5 W/mm at 28 GHz at the mounted output. Both READMEs say so; a realistic model is a later update.
    - **The 3.5 GHz design has fingers of 125 µm**, where Finding 12's were longer and its drain strips too narrow: 5 points more at the average, and 1 W less at saturation.

    Not done: flip chip (part G); the compound over the die in the die's own EM; ground pads beside the RF pads are for probes and are not bonded.

14. **Part G, built 2027-01-01.** *Flip chip on a board* is a fourth choice on the *Test mount* page (`src/PaDesign/MountFlip.cs`). The die is placed face down with a bump on every pad; the board's lines start at the
    bumps, and each ground bump has copper and vias of its own. One die cell serves both mountings: the bumps are drawn in the mount.

    - **The die needs other pads than for wires.** The board's copper rules ask for about 0.45 mm from an RF pad to the ground pads beside it, where a probe has 0.15 mm. *Probe pitch* sets it, and a ground pad can stand further in, beside a transistor.
    - **At 28 GHz a bump is nearly nothing.** On the 6.6 mil board an RF joint loses 0.2 dB with a VSWR of 1.4, where the wire loses 1.2 dB with 2.8. The solve is 53 s and 5.7 GB.
    - **Heat is what it costs.** The 28 GHz die, face down on gold studs, is estimated 136 °C over its board at average power; its density is fictitious, but 50 µm of silicon carbide spreads little heat in any case. The page says so.
    - **The board's ground over the die's lines is stated, not solved.** At 208 µm over this die it takes 2 % off a 50 Ω line's impedance.

    - **The gate is met**: the 28 GHz example is in both mountings, one die cell in each, with no LVS or DRC error. Its pads moved and its die was solved again. Worst in the band, all on EM:

    | | Saturated | At 3 dB compression | At the average | Gain | VSWR in and out, matched |
    |---|---|---|---|---|---|
    | On probes | 6.2 W | 1.9 W | 23.4 % | 5.9 dB | |
    | Wired | 5.9 W | 1.8 W | 23.3 % | 5.6 dB | 2.71 to 1.13, 2.96 to 1.14 |
    | Face down, gold studs | 6.0 W | 1.7 W | 22.1 % | 5.6 dB | 1.38 to 1.10, 1.37 to 1.06 |

    - **Once matched, bumps are no better than wires here.** The wire's loss was mostly reflection, which the stub takes back.

    Not done: the board over the die in the die's own EM; the heat's effect on the transistors; a heat path from the back of a die face down; moulding or underfill round the bumps.
