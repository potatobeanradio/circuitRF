# `src/PaDesign` — findings

## A die mounted face down (2026-12-31)

- **A bump costs a tenth of what a wire does at 28 GHz.** On the same die and board an RF pad loses 0.2 dB and reflects a VSWR of 1.4 through a bump, 1.2 dB and 2.8 through a wire.
  Most of the wire's is reflection, which a stub on the board takes back: once both are matched the 28 GHz example gives 5.9 W wired and 6.0 W face down at its worst frequency, and the flipped one has up to 0.8 dB less gain at the average.
- **The blank die of a mount has no parts.** It had a large resistor on each pin, for which LVS found no artwork: five errors over a workspace, in both MMIC examples.
- **The board sets the pitch, not the bump.** A board's copper needs 0.15 mm of gap and of width, so a 50 Ω line between two ground bumps needs them about 0.42 mm from its middle. A die with pads for a 150 µm probe cannot be mounted on one.
- **The line starts at the bump.** Started at the edge of its land, 80 µm in, its pin met neither the bump nor the land, and LVS read every joint as open.
- **Planar EM cannot hold the board over the die**: it has one return plane and no lid. The distance is stated instead: at 208 µm over a 50 µm substrate a 50 Ω line moves 2 % in impedance and 1.5 % in phase, at 208 µm over 100 µm 5 % and 4 %.
- **The heat is the limit.** 50 µm of silicon carbide spreads over a few tenths of a millimetre, so only the bumps beside the transistor count, and the solder on a pillar is most of its resistance.

## A die mounted for test (2026-12-31)

- **Solve the mount around a blank die.** The die's own metal is solved on its own (planar, by section), so the 3D solve holds a die with nothing on it but its pads, one port on each. An 8 mm QFN at 3.5 GHz is 26,000 tetrahedra, 4 GB and 20 s.
- **At 28 GHz the second mesh was the memory.** With elements at metal a quarter of the largest, a 6 mm QFN is 75,000 tetrahedra and passes 9 GB; at 0.31 it is 51,000 and 5.8 GB. The coarser mesh of the pair is then 1.6 times as large.
- **The board's line starts close to the mount.** With 1 mm of line inside the solved cell, the match at 28 GHz wanted less than that and took nearly a half wave more instead: 3 mm of loss, and a VSWR of 1.6 at the band's edges. At 3.5 heights
  of the board it is 1.3 with 0.2 mm.
- **Compare like with like.** With the die's metal solved and the mount not, the page first set the die on its EM beside the mounted die on circuit models, and read the difference between the two dies as the mount's. Both now stand on EM only when the mount does.
- **The models do not stand in for the solve at 28 GHz.** For a QFN they say a VSWR of 3.1 at the die where the field solver says 4.7. A match fitted to the models gave 0.6 W on the solved package.
- **A rematch on EM is a forecast.** The capacitors are cut out of the solve, but a plate that changes size moves the ends of the lines beside it. At 28 GHz it forecast 7.4 W; the metal as rematched gave 6.3 W. The setup files in a die's `em` folder
  draw its blocks by reference, so after a rematch and Place they describe metal nobody solved, and may be refused, until Run EM writes them again.
- **Compression is counted from the lowest drive.** The bench's peak power is the saturated one, with 5 to 10 dB of gain gone; the pages now show the power at 3 dB compression beside it.
- **A netlist run by itself is read in one technology**, the die's. The board's lines and vias are written with their own height and permittivity for such a run only; a placed cell has the board's technology and states nothing.
- **A die on fitted models is placed alone.** The amplifier of level-1 devices and ideal lines that Place writes for other form factors is another design, and its cells stood beside the die's with the same names.

## A Doherty on one die (2026-12-31)

- **The die was matched as if the transistor had no output capacitance.** The circuit design moves each device's `Cds` into its network, so the problem it hands on has devices without one. `PaDie.Whole`
  puts it back for the die, where the capacitance is the transistor's. The single path went from 8.8 to 9.7 W at the worst frequency of its band, on circuit models.
- **Two parts to the same ground are two nets in the drawing.** `Floor.Lay` found the shunt of a row net by its ends; with two shunts ending on ground it took one of them for both and the other stayed open. One way
  up from each row net is found among the parts that are not in the row.
- **The evaluator has to be told the gates' phase.** It turns both devices by what the circuit design's input gives; on a die the peaking gate lags by what its own splitter and delay give. `PaDie.On` takes that from the
  network's transfer and corrects it in three rounds. Without it the evaluator read well below harmonic balance.
- **The splitter is tuned by the power in the gate's own resistance**, with the film resistor in front of it. At 28 GHz a gate's real part is a few tenths of an ohm, negative at some drives: power into the whole
  input counts none of what the resistor takes, and the tuning then starved one path.
- **The phase is scanned by a line at the peaking input match** (`turn`), at every harmonic balance round, and what the scan chose becomes the tuning's goal. `DriveUps` writes it into the netlist; the placed
  schematic has no such line.
- **A drive too small says nothing of the phase, and a sweep whose smallest drive is past the average nothing of the efficiency there.** The first is raised until a phase reaches 70 % of the peak; later ones follow the gain measured near the peak, and not when
  the transistors already give no more. The drive is 1.4 times the largest that any frequency of the band needs for the peak.
- **At 28 GHz the lines that join the blocks are parts of the match.** One of 1 mm is near a quarter wave. Left out of the circuit, the design gave about 5 W on circuit models and did not work on its own metal. Where a side is
  matched with lines, each straight run between blocks is an `MLIN` in the schematic, on the die and in every bench (`DieFloor.Ways`), and tuning alternates with the floor plan: a tuned line moves what stands beside it.
- **A tuning that alternates with a layout starts from lines already shortened.** The first lengths are the circuit design's less what joins them. Started at full length, the lines ran to their limits and the output to 2 W.
- **No gap between lines of one net.** A block kept its parts 20 um apart and joined them with metal the circuit did not have; with the joints at the drains that turned the main transistor's load at 28 GHz from 138 to 12 ohm
  on solved metal. Lines butt, a stub starts at the row's own line, and every piece of 10 um or more between blocks is a line, also where it is wider than long. Of the lengths to a joint's middle and to its edge, the edge is
  the nearer one.
- **Resize from EM** (`DieEmStep.Resize`) fits the circuit to the metal and moves the drawn values the other way. What it compares is what the transistors see, and the power and phase between them: the phase to the die's
  own pin is 15 degrees off for the length of the pad, and compared it bent the lines for nothing. Several sets of lengths give nearly the same network, so the values are held near those drawn (`Hold`); held loosely the
  combiner went from 795 to 1265 um and the other way at a firmer hold.
- **A rematch ends with the best die it simulated, the one it started from among them**, and weighs the output's loss twice: a few capacitors can show the transistors a fair load through a network that takes the power.
- **What was placed includes the lines between the blocks.** Left out of the record, every die of lines read as moved by hand, and a second Place kept the old places.
- **The combiner starts at the drain and the main shunt is a block of its own** where the matches are lines, one on each side of the drain's line; what hangs on a path points away from the other path. Both inside one block left
  half a millimetre between the drain and either.
- **Routes run a nanometre inside what they pass**, so two lines that meet differ by one and the node between them floats: the singular matrix comes from there. `Tracks.Lines` compares to 10 nm.
- **On solved metal the scan line is in series with the peaking input's blocking capacitor.** The input match is then no cell of its own, and a line in front of it moved nothing. Capacitors stay within 0.4 to 2 times what they were;
  free, they ran to 80 pF.
- **A gate resistor under 2.5 ohm is not drawn**, and a gate may then have no resistance at the drive it is matched at. The message names the ohm-mm that is enough.
- **A planar solve of a die peaks at 75 bytes times the square of its unknowns**, measured; the page refuses more than 0.55 of the machine's memory.
- **The feed belongs where the drains meet.** Its line to that node is in the match at 28 GHz, so `Pair` tries three places for it and takes the nearest.

## A single path on one die (2026-12-31)

- **What a value starts from is a formula; what it ends at is circuitRF's model of the part.** `PaDie.Alone` puts a network and its neighbours side by side on S-parameter ports, so one short run gives a step of
  damped least squares. Turns are picked once (a spiral's inductance jumps with them) and the opening is what is tuned.
- **The input is matched to the gate's impedance in harmonic balance**, at half the peak power, on the output just tuned, twice: the small-signal impedance is another one.
- **A result is told as stale by what the process states, not by the technology's name.** Saving a design in a workspace copies the technology there and its `ref` becomes that file, so a key with the name in it called
  every saved design changed.
- **A technology that the form factor fills in is a name for one request.** `Designer` resolves it before the inputs are read; compared as JSON with what the picker delivers later, it also looked like the user's own choice (`FormFactor.Same`).
- **The transistor's outline is not free**: a level 1 device is drawn with the model's unit width where one is picked and 75 µm fingers where none is, and the generator's notes on its strips are shown.

## A design placed in a new folder read "3D EM result is out of date" (2026-12-30)

A `.clay` keeps the generated cells of earlier placings in `PCellSnapshots`, and the key of a 3D solve hashed them; the same design in a new folder has
none. `EmStep.Used` leaves out each one nothing else in the file names. A key is now `new|old`, and `Is` accepts either half, so results kept from
before stay valid.

## A shield over the board (2026-12-30)

- **A cover is drawn by the plugin as artwork and 3D objects, not by the solver's box**: ring and vias are copper of the board's layout, so Check and LVS see them; cover and walls are boxes of the 3D view with `ShieldHeight` in their expressions.
- **The height is in two places, and the view may be edited.** What was placed is kept in the design's state, so of the setting and the view the one that differs from it is the one that was changed (`ShieldStep.Follow`). The height is left out
  of the key that says the drawing is as designed, and is in the one that says the solve is: another height makes every solve under a cover out of date. The boards' joint cell has a view with the height in it once more, so both are compared.
- **A supply line ended inside the board**, on a pad. Under a cover it has to come out: it is run on to the nearest edge with a mitre, and the pin is on the new end, so the cell's ports are what they were.
- **A split into three solves cannot have the shield**: what it adds is the way from the output's lines to the input's. Split under a cover is therefore the package, and both sides of the board in one cell (`Shield.Boards`); what the package's wires
  couple to the boards by way of the cover is left out, and the page says so.
- **The solve's floor is the board's ground** (`ZMin` at 0, metal). Left unnamed, the air box went 47 mm below it and a third of the elements were there, behind the ground plane.

## What a report was simulated on (2026-12-30)

- **The report ran on equations whatever had been solved**, and nothing on it said so. *Simulate on* picks (`Inputs.ReportEm`); `EmStep.Ready` gives the solves a design stands on, checked against its drawings, or what to press for them.
  A report on 3D is refused without them: a fallback to equations would be the old fault again.
- **Order matters when a bench is put on its solves.** `EmBlocks.On` finds a port by the net of the part's pad, so it goes first; the heat probes (`BasebandBench.Heated`), which rename those nets, and the board's temperature go on after it.
- **A run knows what it was made on.** DPD and average runs on 3D are kept as `run15em` and `averageEm`, with the design's key and the solver runs' stamps, beside those on equations. The design's key alone is not enough: a new solve of the same circuit has the same one.
- **"3D EM" alone does not say enough**: the same design is solved with its wires as ribbons for tuning and as drawn at the end, and the two differ. The wires come from the `.cemr` beside each result (`EmSolves.WiresUsed`), never from the panel's
  pick, which may have moved since. A stored run keeps its wires too: one made on the quick solve stays in a report on the final one (`Solves.Quick`), marked with its own wires, instead of being dropped or passed off as final.
- **What cannot come from a solved block is marked where it stands**: a block has no wire or line to heat, so those temperatures use a run on equations made beside the one on 3D; a path is cut out of the board's lines, so its board stays on equations round the solved package.
- **A report's number has to come again when its placed bench is run by itself**, and did not quite: the report swept past the rated drive where the bench stopped at it, so the peak power was another; it took four harmonics where the bench has six; a DPD run
  asked for its power within 0.1 dB where the bench took the default. The bench now holds what the report asks (`Placement.BenchDrives`, `PoutTol=0.1`) and the report runs it as it is, at the band's edges and centre. Both columns of a report on 3D
  therefore have their own bench's harmonics: a bench on 3D stops where the solves do.
- **The placed schematic did not have the wires the cell was written with.** Place carried the feet and drew each loop anew as an arch between them, so a module's loops, straight up off the ball, came out 6.5 % short in the schematic, the layout and the
  3D view, while the plugin simulated the loops: 0.3 points and 0.3 dB of gain apart, and the solves were of other wires than the equations. Every point is carried now (`src/Design/RESOLVED.md`).
- **A plain die was 0.1 mm high in the circuit and 0.106 mm in the drawing**, which has 3 µm of metal on each side. Those 6 µm under every foot were worth up to 0.8 points on a combiner that is made of the wires. `DieTechnology.Pads` is the drawing's height; the
  capacitance to the die's back still takes the body alone.
- **How it was found**: the report's own netlist run by the CLI gave the report to the last digit, and with the placed schematic's wires put in it, the placed bench. Compare the netlists of both before looking at the simulator.
- **What a setup asks for the wires is not always what was solved**: a loop no ribbon can be stays as drawn. `EmSolves.WiresUsed` counts the wires in the run's own `problem.json` and says "As drawn", or how many stayed so.
- **A result is run from the placed schematic** (`PlacedBench.Read`, the host's `schematic` call), not from a netlist the plugin writes beside it, so the two cannot drift and a user's edit is in the report. Two copies had drifted already: a chip's line was solved with
  the metal the circuit gave it, and in the placed cell with its technology's. Searches (Tune, Rematch, Design board) still write their own. The extraction is respelled (`Tidy`) because what adds the probes and cuts finds its lines by their spelling.
  An edit is told by the file times of a cell's `.csch` and `.cnl`, which Place writes together, and by the open tabs with changes. A signal or correction chosen on the page after Place takes the bench's place, unless the bench itself was edited.
- **A bench placed before the final solve goes on reading the quick one**, which has a file of its own. `PlacedBench.Read` compares the names of the S-parameter files with the solves that stand, and refuses with "press Place" where they differ.
  A solve of a changed design has the same file names, and Place writes the 3D cells only while their solve stands, so the design in the placed 3D bench is compared as well: a report once took one with a gate voltage of two designs ago.
- **The placed cells on 3D EM have names of their own** (`..._em`), and what adds probes, ports and cuts finds the amplifier by the names it has on equations. `PlacedBench.AsDesigned` gives them back in the netlist that runs; the names a user reads are the placed ones.
- **Stability is judged only on wires as drawn.** The same amplifier with its package solved with one ribbon an array and then with its wires as drawn: the input loss a path needed went from 0.1 to 2.6 dB on the main and from 0.9 to 12.2 dB on the peaking one, since ribbons read the gate to drain
  coupling about a fifth low from 4 GHz up. On ribbons a pass is therefore shown as "Open", not confirmed, (`EmStep.Solves.Unsteady`); a miss stays a miss.
- **A picture of a part drew its wires as the solver's ribbons** once a setup asked for those, and a wire's name (a heat map, `--focus MD1`) then named nothing, so the whole report failed. `render --filled` draws the wires of the view; `--setup` draws what is solved.
- **The table of solves is read from the files, not from the design's state**: header, `.cemr` and `problem.json`. The largest singular value is found by testing s²I − SᴴS for definiteness, which needs no eigenvalue routine and one Cholesky factor for most frequencies.
- **How often a design was solved and retuned was nowhere.** `emlog` in the state notes each solve that is new, with its worst figures on both, each rematch, and the values before the first solve. *Design board*, *Tune on model* and *Design module* begin without one. An older file has none, and the report says that it is not recorded.

## A 2nd harmonic capacitor in a laminate module (2026-12-30)

- **It was a packaged design's only.** A module's parts are not the die plan's, so the table did nothing there. `ModuleSpec.Gate2f0` puts a MOS capacitor on the die's own ground pad between the die and the gate's land, with a bar via of its own. The gate's row
  moves 0.2 mm away and the die stays, so the combiner is untouched. The peaking's row had no line left between its inductor and its blocking capacitor: each gives half.
- **The loop is not sized to the capacitor; the capacitor is sized to the loop.** A module's loops are as low as the bonder makes them, so C follows from the drawn wires (`BondLoop.Inductance`: Neumann's integral with the plane's image, inner integral in closed form),
  not L from a chosen C. Three 1 mil wires 0.3 mm high are 0.2 nH: 2 pF at 3.5 GHz.
- **Its wires take turns with the gate's own on the pad.** Each is laid between its neighbours' ways as it is between their balls, so none crosses another though the gate's feet stand wider than their balls.
- **It is off by default**: on a 3.5 GHz module, designed again with both on, the line-up's efficiency was 0.6 to 3.5 points lower than without.

## Solid planes, and wires as low as possible (2026-12-29)

- **A module's ground planes were written as strips.** The openings were left out by cutting the plane into rectangles edge to edge: the same copper, but every picture showed horizontal cuts, and a reader takes them for a process
  rule. `Plane.Of` traces the outline and writes one polygon with holes. LVS and Check read the same before and after.
- **The squares on the density slide were the check's own windows**, overlapping, not metal. The drawing shows the metal; the table counts the windows outside the limits.
- **ALAP is a limit, not a height typed once.** `Inputs.Low` names the arrays; `Networks.Physical` gives those the lowest loop as their upper bound too, so the search moves their wire count and span, and a rematch on 3D does not
  raise them. `WireArray.AsLowAsPossible` carries it into the `.wBond`, so the drawings can say it beside the height.
- **A module's cross-sections are cut from its 3D view**, not drawn from the plan (`DieSection`, `DieSectionDrawing`). The layout and the stackup only say where to cut and what each level is called. The cut lies in a straight bond wire
  that has vias under it, so the wire is cut along its length; between two wires it would show none.

## Pinouts are data, but only some can be routed (2026-12-29)

`Pinout.Reach` lists the pins each net's route gets to on the module's floorplan; `Pinout.Check` refuses any other before a cell is made, so nothing is drawn wrong. The limit is in `DohertyModule`, not in the pins: the corners of the
five `Bias` calls, the input line along the lower edge and the output's drop on the right. A net on two pins is refused too, since a route ends on one. For a leadless package the table becomes the `pads` text the packaged design
already reads, and a design that typed that text opens as a typed pinout.

## A two-stage design in one laminate module (2026-12-29)

- **A wire's height counts from the LOWEST ground of the board, not from the plane under it.** A `.wBond` puts z = 0 on the lowest ground-reference conductor (`WBondLayerHeights`). The module wrote its loops over metal 2
  while metal 4 is a ground too, so in 3D every loop lay 156 µm too low and ran through its die, although each foot stood on its pad. `ModuleBoard.Under` adds that height, and each array's `PlaneZNm` keeps the image
  in metal 2: the simulated output, supply power, gain and phase are then the same to every digit. `circuitrf check` now finds such a wire.
- **A loop needs room for the tool as well as for the wire.** `BondLoop.Tall` goes straight up from the die, peaks 0.31 mm over it and lands 0.5 mm outside it; feet stand 0.225 mm apart, so a side has two to five wires instead of
  a row on a 51 µm pitch. Chips are soldered first, then the dies are attached, then the wires bonded.
- **Every pin is found by its net in `ModuleSpec.Pins`** (26 pads round one 8 × 4 mm ground pad). Supply and gate routes run on metal 3 between vias, wide by current, and `ModuleRoute` gives each one's resistance and inductance, which
  the bench puts between the pin and the board's capacitors. All three dies' bar vias stand on the ground pad, and a via opens a ground only where it passes.
- **The body of an `MLIN` is a device to LVS, not copper.** What stands on a line (a wire's foot, a chip's pad) needs a drawn land there on that end's net, or it reads as open.
- **`DohertyModule` writes the whole module as one circuit and one layout** from about thirty values: splitter, driver, interstage, both final dies on bar vias, the combiner and the output match in laminate lines, feeds and
  their capacitors, bias routes on the third metal. The schematic reads the same lines, vias, wires and chips that are drawn, so LVS and every bench see one design. The final stage has a bench of its own, from the
  splitter's input, because its efficiency is compared without the driver's current.
- **Every chip part has its series inductance and resistance from its case**, and the search moves values that can be bought.
- **Search on the efficiency over the signal, not on one tone at the average.** One tone at the average reads the peak of the ripple just after the peaking device turns on, and a search on it puts the turn-on there: 67 % at one
  tone was 56 % over the signal. Quasi-static over the signal's distribution moves with the envelope result.
- **An efficiency search will take the main device into class C** unless its bias is held: it gained a point or two and had 20 dB of gain expansion at low drive. Hold the bias, and score how far the gain moves from 25 dB under the peak up.
- **The slope of output against drive decides whether DPD corrects.** Tuned for efficiency alone, the main saturated before the peaking device took over: 0.33 dB out for each dB in, at the average power. DPD stopped at −46 dBc, and more taps,
  more zones or no traps changed nothing, because the inverse is as steep as the shelf is flat and lifts whatever is remembered with it. An earlier peaking turn-on and more main bias gave a slope of 0.9 for five points of efficiency.
  The report lists a slope under 0.5 as an open item (`ReportStep.Shelf`). Design module counts a slope under 0.9 as a shortfall (`ModuleStep.Short`) and asks 62 % instead of 66 % at the
  average on one tone: 66 % could only be had on the shelf. From the values that could not be corrected it then found a set as good as the hand-tuned one, in three minutes.
- **One symbol is enough for an average.** With no choke in the bench, a module's efficiency over one 36 µs symbol of NR 20 MHz is within 0.1 points of the whole 0.5 ms slot, and a warm-up of 2 or 10 µs gives the same to 0.01, although the
  run warns that its pieces differ by over 1 % at the peaking drain. The envelope reads 0.5 to 1.4 points over the one-tone sweep averaged over the same output powers; the traps, held by the signal's peaks, are 0.4 of that.
- **A supply choke in an envelope bench makes the drain efficiency a guess.** 10 µH with 11 µF behind it rings at 66 µs with next to no loss, and each envelope segment starts from one tone at the average, so its supply current stays that: 57.6 % was
  reported where the signal took 53.3 %. The module's bench feeds through 3 nH and 20 mΩ. The packaged amplifier's bench still has its chokes.
- **A 9 µs piece of the wide signal through the envelope, with a least-squares inverse of it, ranks designs for linearity in half a minute each**; the order was the full DPD run's, and the residual about 3 dB above it.
- **A higher gate resistance on the die is the cheap way to steady the paths**: at 14 Ω·mm in place of 10 the final stage's efficiency over the signal did not change and the peaking path alone went from needing 14 dB of input loss to about 1.
- **A path's stability is judged at the class AB bias.** The same module read unconditionally stable on every path only because the main was biased in class C at the time.
- **The driver's load is the final's input, so it has two states too.** The loadlines show it with the final backed off and at full power (`Loadlines.Of` reads a third die named `driver`).
- **A bench point that does not converge between the two drives of a loadline is no loss**: the drives between only lead from the one to the other.
- **Parts' bodies are kept 0.1 mm apart by the generator** (`Sheet.Shunt`): layout against schematic and the design rules look at copper alone, and passed bodies 0.035 mm apart and one over another.
- **A wire's foot needs copper of its own on the level it lands on** for LVS to join it: a line's pin at its middle is not under the foot (`Land`).

## The solder under the flange (2026-12-28)

- **One temperature stood for three.** The die temperature was also what the board's traces heated up from, and the wire feet were at a fixed 125 °C. The heat sink's temperature now gives the solder's, the flange's, the
  dies', the feet's and the board's (`FlangeThermal`), and the limit is on the solder's hottest point.
- **State where a heat sink temperature is.** It is a flat plane `SinkThick` below the solder. Moving it from 3 to 10 mm adds about 2 °C to the solder at 53 W.
- **A heat sink no wider than the flange reads high**: 5 % of the solder's rise at 3 mm deep, 38 % at 10 mm. The slow terms of the series are solved together with those of a wider block.
- **Checked against circuitRF's 3D thermal solver** on a 19.4 × 8.3 × 1 mm copper flange with 33 W and 20 W in two 0.1 mm silicon carbide dies, 50 µm of solder at 58 W/(m·K), 3 mm of copper under it at 85 °C. Rises, °C, equations then FEM:
  solder 10.3 / 10.6, flange top 34.8 / 35.7, main die 66.0 / 67.0, peaking die 20.7 / 20.0. At 10 mm: solder 12.4 / 12.7. Twice the elements moved the FEM's by under 0.02 °C; the mould, the capacitors, the board and its carrier by 0.1 °C at the
  solder and 0.6 °C at the die.
- **The die's heat is measured at its pads** (`BasebandBench.Heated`): DC and RF in less RF out, at every harmonic. The design's own estimate, with the process's knee, was 73 W where harmonic balance gave 53 W.
- **Automatic die and feet temperatures come from that estimate, to 5 °C.** From the simulated heat they would change the bench they were simulated on, and every run would be stale at once. A parameter an old file lacks takes
  the manifest's default, so that is `typed`, and the form factor sets `heat sink` for a new packaged part.
- **The placed 3D view carries no thermal setup.** Its 386 wires, at the starting mesh, were still in surface meshing after four minutes, where plain blocks for the same parts, without wires, solve in 24 s; and the plain die's passivation names no
  material, which a thermal run refuses. It wants a view without the wires, heat sources on the dies, the solder and die attach as contact resistances, and the underside of the heat sink held.

## Loadlines in the design review (2026-12-28)

- **A load at a harmonic is minus voltage over the channel's current, without Cds**: Cds belongs to what the channel drives.
- **The two drives come from a sweep, not from the drive that gives the average power**: the peaking device is still off at the highest drive where it takes no more than 3 % of its near-full DC, and
  near full is 0.5 dB under the most power. Past that power the drive goes on rising while the output falls.
- **Limits worked out from the points inside a plot's window clip a curve that enters it from the side.** The value where the curve crosses the edge counts too (`ReportStep.Padded`).
- **A host call's reply must not use `id` or `type` for a field of its own**: the session writes its own there, over it.

## Gain, and the resonances of a device in its package (2026-12-27)

- **Where the gain went.** 13.9 dB was left of a main path at average power. The coupling between the gate and drain wires cost 2.3 dB (39 pH between G1 and D1 acts, through gm/Cgs, as
  several ohms in series with a gate that has a few tenths), and the die model much of the rest: its Cgd rose with drain voltage where a real one falls. Check Cgd(Vds) and Cgs(Vgs) of a
  model before believing a gain.
- **K is the same behind any lossless match**, so a resonance only moves the frequency at which the feedback is presented to a load that regenerates. Only loss (gate R, the feed's R)
  raises μ. The two resonances decide where that loss has to work.
- **G2 moves the input resonance**: the gate's capacitance, the G2 wires and the input capacitor in a loop. With 20 to 27 pF against a 24 mm gate, 0.76 nH puts it under the band, where μ in band falls to
  0.3; 0.05 nH puts it at 5.7 GHz with 18 dB available; 0.4 to 0.5 nH with enough gate R holds μ above 1 in band with 23 dB. The tuned design has 0.40 nH and 21 pF.
- **The coupling that decides stability is G1's.** With the wires from the gate lead to the input capacitor uncoupled from the drain's, μ at the board's connectors stayed above 1 from 10 MHz to 6 GHz at
  the same gain; with them coupled it fell to −0.7 at 2.4 and 2.6 GHz, and |S22| reached 1.4. No match undoes it, and gate R alone costs dB for tenths. Uncoupling G2 instead made it worse: its part of the
  feedback opposes G1's. Moving the input capacitor 1 mm toward the gate lead, with G1 0.17 mm and D1 0.33 mm over the leads and 0.85 Ω in a 24 mm gate, gave a least μ of about 0.5, and no gain at either port for
  a 2:1 source or a 3:1 load, at the same 15 dB. `gateLoop` and `drainLoop` are the two heights.
- **Run DPD needs hours, and an action had ten minutes.** The manifest now sets `timeouts.action` to eight; without it the host stops the envelope with a message that reads like a failure to converge.
- **μ below 1 is not oscillation.** It says one port can reflect more than it gets for some passive termination of the other. The loop closes only when that times the first port's own termination reaches 1.
  `TuneStep.Withstands` searches both terminations together and gives the VSWR both ports can see at once; a board with a least μ of −0.14 at 2.96 GHz still stood 6:1 on both. The report states that number beside μ.
- **The board has a longest input and output side**, each from the package's centre (`BoardLimits`, `DohertyBoard.Size`). Where the input is too long in lines, each gate's match becomes one short 50 Ω line between two
  capacitors to ground (`ShuntMatch`). It matches straight from the uneven splitter's own output resistance, so the splitter's output transformers go too. Each line length has its own pair of capacitors and its own
  phase, so the pair of lines is picked for the peaking lag first and board length second.
- **Unconditional stability of each path is a requirement only where it is asked for** (`pathStable`, set by the form factor): on for parts matched partly on the board, off for a module or an MMIC. The report's result slide says which it was, beside the other goals, and a requirement that was not worked out reads "Not checked", never a pass.
- **The reference planes are drawn on the board** by `render --drawing board-planes --plane <line>=<name>`; the plane is the line's end nearer the package opening, or nearer another part with `<line>@<ref>`.
- **A path on the board is a two-port with both its feeds inside** (`PathStability`): the input port at the block after the match, the main's output port after the combiner's, the peaking path's where it joins the main, behind an ideal block because the drain supply is on that node. The other path is cut at the tee, or
  left on the node and off. The splitter stays, ended in 50 Ω, only so that no line floats at DC.
- **μ at the package leads does not show it.** The combiner is a near short to the main path at 2.4 GHz when the peaking device is off. Judge the board, by the worst reflection for the mismatch it will meet.
- **Lowering the output resonance to 1.9 GHz cost 15 points of efficiency and 2 dB of peak power.** D2 grew by moving its capacitor out, and D1, which spans it, grew from 0.86 to 1.08 nH.
- **Left to choose freely, a search on μ alone took a 3.6 pF input capacitor**, a sixth of the gate's own, and lost 1 to 2 dB of gain with it. Tune keeps to 20 to 35 pF for the main and 30 to 50 pF for the peaking device (less for a small gate) and
  weighs gain against μ.
- **The G2 inductance and the output resonance a user typed were not used.** The first was worked out from the match whatever was typed, giving 2 mm loops across a 0.6 mm gap; the second
  stopped at the resonance Optimize would have picked.
- **The designed wire was not the drawn wire**: a three-point loop against the layout's seven-point arch, 10 to 20 % apart in inductance. Both are `BondLoop.Arch` now.
- **Tune laid its drive out for 9 dB of gain.** With 16 dB the top of the sweep was 7 dB past the peak, where harmonic balance spent minutes a point, and the tuning ran out of time. It measures the
  gain with little drive first.
- **Design board swept 3.5 dB past the tuned drive**, which is 6 dB into compression already, and lost its ten minutes to points that did not converge. It stops at 1.05 of a tuned drive and passes over a point
  that fails. Two causes. The die model's gate diode ran
  exponentially to 60 A/mm; linear from 0.06 A/mm it no longer throws the solver off. And 10 Ω in the gate feed: the gate's rectified current dragged the main bias from −3.4 V to −5.1 V, with a fold in the drive-up at
  0.61 of full drive where no solution follows from the one before. At 2 Ω there is none.
- **One wrong peaking phase took five times as long as a right one**, and an `if` in a die model's equation four times: such an equation is walked as a tree at every sample instead of run as a program.
  A softplus written with `min` and `max` gives the same numbers.
- **Tune weighed efficiency alone, and biased the peaking device 0.4 to 1.5 V too far off.** On one design, −6.4 V against −5.4 V was a point of efficiency for 2 dB of gain at the average. It holds a stated gain now
  (`tuneGain`).
- **A sweep point that does not converge failed the whole tuning**, at a phase it would never have chosen. `simulate` takes `partial`, and such a point is passed over.

## Baseband impedance in the design review (2026-12-27)

- **What a die sees round DC is read four ways** (`BasebandBench`): from its pads with the transistors out, the same with them in, voltage over current of two tones at their
  difference frequency, and the same ratio from the DPD's envelope run where one was made. The circuit outside the dies is linear, so the two-tone voltages equal the
  transistors-out impedance matrix times the two-tone currents, to 1e-9 on the placed board.
- **A voltage over a current is only an impedance where the die's own current makes the voltage.** The peaking gate draws under 1 mA round DC at average power and read 9 Ω
  at 25 MHz where the network is 2.7 Ω: the rest came from the other die. The report takes the ratio at the drains only, and leaves such points out there. The drive is not what
  spoils it: the source has nothing at the difference frequency.
- **A probe at the lead is not the die.** The bond wires are between: 39 Ω at 221 MHz at the main gate lead, 53 Ω at 266 MHz at the die.
- **A netlist copied out of its workspace runs on the default board**, with a note a line and no error: 0.2 dB of gain where the amplifier has 12.

## Packaged design with the nonlinear model (2026-12-27)

- **The first 2.54 mm of each output line was counted twice**, once on the product's board and once in the output network: about 130 W where the bare amplifier made 700 W.
  `PackagedPaths.OnProduct` shortens the network's first line by what the product holds, and that length is drawn as wide as the line is.
- **The series and shunt wires of one device couple**, about 0.1 nH, and the output network took them as separate. `OutputPath.WireM` carries the measured mutual.
- **The packaged dies are the composed model when one is chosen**, held at a stated temperature in the benches: self-heating in a CW drive-up at full drive halves the peak
  power, which a modulated signal's short peaks do not do.
- **Level 1 does not find the input of a real device.** Its phase was tens of degrees from the harmonic-balance optimum and it asked for a 7:1 split. Tune on model sizes the
  capacitors in the package for the input resonance, matches both gates and picks the peaking phase and bias in harmonic balance, for a stated split.
- **An input resonance can be damped away.** Added gate resistance that steadies the device flattens the peak of Re Zin at the package. Tune says which resonances it reached.
- **A tuning is keyed on the design**, and on the model's file name, not its path: with the path, the same document in another folder was placed with the level-1 input.
  Place warns when a tuning is out of date.

- **A choke in the gate feed oscillates with the shunt capacitor.** 22 nH against the input match gave |S11| above 1 at 100 to 200 MHz. The feed is a quarter-wave line with a
  capacitor that is resonant in band, then a series resistor. 2 Ω is enough; each ohm costs about 0.2 dB of peak power through the gate current, so 10 Ω is far too much.
- **The feed is part of the input match.** Changing it moved the response by about 60 MHz and cost 2 dB until Design board was run again. The board's trim is keyed on it.
- **The scoreboard graded the evaluator's estimate** after the model had been run on the board: 41 % against 60 %. It takes the board's result now while the design is the one the
  board was trimmed for. That result is simulated once more in fine drive steps: the trials' coarse ones miss the efficiency's peak and read 5 points low.
- **Efficiency at the average power and efficiency over the signal are two numbers**, about 5 points apart here. The report gives both.

- **Board pieces rounded each for itself did not meet.** Runs and miters left 50 nm slivers (four DRC errors) and one open crack. Everything stands on whole micrometres now and
  widths are an even number of them, each corner rounded once (`Board.cs`, `Grid`, `Even`).
- **The gate short capacitor overlapped the damping resistor** by 25 µm. It stands 0.9 mm past the end of the line.

- **The report's wire lengths were the planned ones** (191 mil against 134 mil drawn). The lengths come from the placed layout only, on the wire bond table.
- **Wire groups are named by `PackagedPlacement.WireGroup`** (MG1, PD2). A design placed before has the old names until it is placed again.

Open:

- A bias lead always gets two wires, whatever its current.
- Tune simulates the wires' planned shapes. The drawn ones differ a little: a tall shunt loop is 0.80 nH drawn and 0.92 nH planned.
- The product's 3D view has no ground under the board lines.
- With the board's gate feed, μ at the connectors is 0.97 to 1 from 2.58 to 3.10 GHz.
- Gain at peak power is about half, in dB, of the gain at the average.

## Leads, bond pads and the input match in the package (2026-12-22)

- **The peaking bias wires crossed the die** in a package with three drain leads: the peaking device took D2, the middle one, and its baseband part always stood toward the package's
  middle or a fixed side, never toward the bias lead it feeds. The devices now take the outermost drain leads (`PackagedPlacement.DrainLeads`, which the die plan, the wire simulation and
  Place all ask), each has its own bias lead, and the baseband part stands on that lead's side.
- **The baseband part has two pins, C and V**, joined by `Rjoin` (0): the bias current reaches the drain through it, so any resistance there is in the supply.
- **An input match in the package is sized to its gate wires, not beside them.** The gate is a fraction of an ohm behind a few ohms of capacitive reactance, so the wires must pass resonance
  before a shunt C raises anything: below it the match wants no capacitor at all. Simulate wires sizes their loops to the wanted L and the capacitors follow the L reached.
- **Known limit:** the output search may pick wires no package can hold (0.05 nH series and over 3 nH shunt for a design in a TO-248), and the packaged amplifier then makes almost no power.
  The Designer says so after Design input; it was so before this change.

## Placed drawings, benches and the packaged product (2026-12-22)

- **A placed design could have two sources at its gates with a splitter chosen**: the splitter exists only once the input is designed, and Place did not design it. Place and Run do now.
- **Efficiency against output power drew five fixed frequencies of the band** and never the Frequency slider's.
- **What limits the packaged example is the wires, not the search.** The network asks for shunt inductances several times larger than a short wire to a capacitor beside the die gives, so
  the drain is nearly shorted. Fewer or longer shunt wires, or the capacitor further away, bring it back.
- **Lines on the board are as wide as the lead's land**, which is the lead and its solder allowance.

## DOH-2 — the evaluator library (2026-12-17)

**Which peaking law each of the note's numbers used.** §5.3, §6.3 and §6.6 were computed with the peaking current linear
from turn-on and a DC current of 2/π of it (`ConductionLaw.Linear`). §9.2 and §11.3 used the conduction-angle law
(`ConductionLaw.ClassC`). At the break point the two agree; between it and full drive the class-C device draws less DC, so
an average efficiency differs by a point or so. A gate that reproduces a note value must use that value's law.

**A quarter-wave line at its own frequency has D = 0**, so the textbook node solve (dividing by each path's D) only works
because cos(π/2) is not exactly zero in floating point. `StarNetwork` solves the node voltage, each path's current into the
node and the termination voltage as one linear system instead, which has no such division.

**The swing limit (D-6)** reduces each current to the largest value, at or below what the drive asks for, that keeps its
own drain within its limit given the other currents, damped by half and repeated until nothing moves. It is only entered
when a drain would pass its limit, so a point inside the limits is exactly the linear solve. In §9.2's amplifier it acts at
about half of a 21 × 50 grid, mostly above the break point off centre.

**§6.6's "equal currents, 0.50 Ropt, constant" row is the best of four realisations**: the two phase branches, each with
the peaking line alone or followed by two quarter-wave lines. Taken alone, the first branch with the line alone gives
56 / 41 / 47 % for B3 + B1, B3 + B1 + B7 and low band; the table's 56 / 47 / 48 % takes the best of the four in each
column. The other rows are one realisation each.

**Headroom is flagged against D-5's peak tolerance (1 dB by default)**, not against 0 dB: a lossless design reads a few
hundredths of a dB short of the specified peak at band centre, and a 0 dB flag would mark every point. In §9.2's
amplifier it marks 1805 MHz (−1.5 dB) and 2690 MHz (−2.8 dB).

**The HB cross-check's devices** are SDD current sources gm·softplus(vg/s)·tanh(vd/k). With k = 0.5 V, HB is 2.4 points
below the evaluator at band centre (76.1 % against 78.5 %); with k = 0.05 V it is 0.3 points below. The knee is the
difference. Each HB solve prints the lossless quarter-wave line's DC warning to stderr; it is harmless.

## DOH-4 — target and architecture (2026-12-18)

**The note's §9.2 table was centred at 2.2 GHz.** The midpoint of B3 + B1 + B7 (2247.5 MHz) gives 406 / 560 / 631 / 560 /
406 W; 2.2 GHz gives the table's 443 / 582 / 627 / 529 / 333 W exactly. Reproducing it needs the centre typed.

**The 0.78 dB class-C step (main at P3dB, peaking not compressed) is not reproduced** by current clipping alone: 0.72 dB
holding the peaking device's drive, 0.98 dB holding its current ratio. The other four cases match, so the tool offers only
"neither" and "both at 3 dB".

**The die plan's one-die-per-device table needs dies above 50 mm**, which the note's own text says are not proposed. The
cap is a parameter, default 50 mm; lifting it reproduces 7 / 6 / 6 sizes.

**A `JsonNode` has one parent.** `a["x"] = a["y"] = node` throws when the second assignment re-parents the node; the
plugin's first reply was an error and the panel stayed empty. Give each key its own value.


## DOH-5 — devices, segments and the odd mode (2026-12-18)

**The joint solve is a fixed point on each device's describing-function conductance.** For given h the gate and drain
voltages are one linear solve (gate rows with the source, Cgs and Cgd; drain rows with the network); h then follows the
gate swing it produced, damped by half. The swing limit lowers h by limit/|vd| until the drain is inside it. On §8.8's
deck this reproduces HB's 346 and 187 W to 0.1 W, so the Miller detuning of the input is the whole effect there.

**Two operating states with a resonant input.** With the input conjugately matched at the break point (§8.8 deck, Cgd
0.04 pF/mm), above drive 0.9 the limited iteration settles where the peaking device is off and its gate network, seen
through Cgd, shorts the node: output 0 W while the unlimited solution delivers 390 to 516 W. Not resolved; DOH-11's input
design must check it against HB.

**The odd mode is set by the gate loss.** §7.5's frequencies come out of the half circuit with no input resistance; 0.5 Ω
per 25 mm stops two of its five cases growing, and §7.6's HB onset (between drives 1.2 and 1.3) needs about 0.08 Ω. A gate
bridge is therefore proposed both with the device's Rin and with none.

**A half circuit with no loss is exactly on the axis** when gm is zero; its roots come back with ζ of order 1e-9 of either
sign. `ModeResult.Grows` reads ζ < −1e-6 as growth, so an off device is not reported as oscillating.

**Scaling a row of the determinant by a resistance that may be zero loses the row.** The first odd-mode polynomial
multiplied the gate-pad row by Rin; with Rin = 0 the bridge resistor dropped out of the determinant. The gate is now one
node seen through Rin + (Lg ∥ R/2), multiplied by that branch's denominator.

**One line completes an inverter only for some insides.** Inside + line is a pure inverter at the centre when
Z0² = D·b/(A·c) (A, D real; B = jb, C = jc) is positive; a lone shunt Cds has b = 0 and no line completes it. The
friendly report says so rather than giving 0 %.

## DOH-6 — level-2 laws extracted from HB (2026-12-18)

- **A Y-matrix linear in vd, fitted by least squares over the loads, got worse as loads were added** (−1.5 dB, −6.9° at high drive
  with a 30° load in the set). The laws are now tables: at each gate swing, Id = G21(a, |vd|)·vg + Y22·vd and Ig = G11(a, |vd|)·vg +
  Y12·vd, one column per extraction load, read by the drain swing that load made. The drain-swing dependence carries the load.
- **The peaking device's off-state loading needs its own bench.** While it is off its drain swings far past anything its own drive
  sweeps reach, so Y12/Y22 come from a bench with the gate at bias and the drain driven, as a table against |vd|. Back-off errors
  fell to ~0.1 dB / 0.5° with it.
- **The harmonic terminations must match the benches.** The benches short the gate and drain harmonics; a comparison circuit that
  left the gate harmonics open showed a systematic back-off phase offset.
- **The drain swing a load makes is found by bisection**, not a damped iteration: in the knee the iteration oscillated (12.5° on a
  held-out load). The joint evaluator halves its step whenever a step grows, and warm starts each drive from the one below.
- **Points past the extracted drain swing are NaN, not drawn**: above the table the laws are extrapolation, and on one design the
  joint solve settled there on a wrong branch.

## DOH-6b — the extraction covers the design's swings; level 2 without the swing limit (2026-12-18)

- **An extraction load at the pins is not the load the generator sees.** The design absorbs the drain capacitance in its
  first shunt inductance, so its main sees 2.5·Ropt at the generator at back-off; a bench with 2.5·Ropt at the pins showed
  the generator 0.8 of that at −38°. Level 2 on the default design then asked for drain swings past every sweep (55-58 V
  against 50.7 V) from drive 0.3 at the low band edge. Each load bench now resonates the drain capacitance the drain-driven
  bench measured (`Benches.Sweep(absorbF)`, `Level2Laws.AbsorbedF`); `Level2Laws.AtPins` turns a generator load back into
  the pin load `CurrentInto` takes. A load at twice the back-off load is added, so the table holds the knee.
- **Many "uncovered" points were not past the table at all: the damped fixed point had not settled.** With its step only
  ever shortened it stalled at the knee. Newton on the gate and drain swings, with a halving line search and the damped
  iteration behind it, settles them: frequencies with a dropped point went from 21 of 41 to 11 (all at the low band edge,
  genuinely past the table), and to none with the loads at the generator.
- **10 drives leave the knee between two rows** of the gate-swing table: −0.35 dB at 16 Ω × 0.5 against HB. 14 drives:
  −0.11 dB. The plugin's default is 14.
- **The level-1 swing limit is not applied to level 2.** The laws fall with the drain swing already; on top of them the
  limit picked a wrong branch above drive 0.9.
- **The level-1 → level-2 conversion keeps Ropt at the pins.** Reading it at the generator (`AtPins(ropt)`, generator current
  |vd|/Ropt) moved the input match so the joint solve found the peaking device on at back-off (129 W at drive 0.2, 1805 MHz)
  and dropped drives at the low band edge; at the pins every drive is drawn. Open, not understood.

## DOH-10 — the output network (2026-12-18)

- **The note's §8.7 baseband numbers put the bias lines and the drain feed at the drain**, in parallel with Cds, except the two
  "no shunt wires, baseband network off" rows (761 and 987 MHz), which only come out with the feeds behind the series wires and
  the lead (0.17 nH on the 25 mm main). `Baseband.At` puts the feeds at the lead by default, where they are; with
  `feedsAtLead: false` every shunt-wire row of §8.7's four baseband tables comes back to the digit. At the lead the
  shunt-wire rows read 2 to 7 % lower in frequency (212 → 206 MHz below 1 Ω, 74 → 69 MHz with no 10 nF at 90°).
- **Shunt wires are retuned with the decoupling branch in series with Cshunt**, not Cshunt alone: the 0.96 nH of the 50 pF
  row needs the 10 nF branch's inductive 2.8 Ω at 1.98 GHz; Cshunt alone gives 0.87 nH. `OutputPath.ResonantShuntL` does
  this; the "no baseband network" column is retuned without it (394 MHz, not 389).
- **The search reproduces the note's decks**: the same element order (Cds, shunt wires to Cshunt, series wires and lead,
  bias lines, then lines with Q 150 and inductors with Q 100), the same variable ranges and the same merit. The differential
  evolution updates members within a generation rather than after it; that changed no table by more than the spread of starts.
- **The §8.7 and §8.10 shunt-wire columns are referred to Cds alone** (the decks' ratio), while the panel's shunt-wire value is
  referred to Cds with Cshunt and the baseband network in series (`PathTemplate.ShuntReferenceWithBlock`), the value shown on
  screen as "resonant".
- **An in-process `JsonObject` holding an `int` is read as absent by the temperature host call**: `count = 12` (an int
  `JsonValue`) failed `TryGetValue<double>` and the array was solved as one wire, a runaway; `startC = 150` was refused. Over the
  plugin wire the numbers are parsed and nothing is lost. Callers in process write doubles.
- **The instant evaluator is fundamental-only**, so phase 4 shows the second and third harmonic impedance at each generator from
  the network, and no cost; §8.4's cost needs HB (phase 5).

## DOH-10b — package host call, harmonics rule, wires made physical (2026-12-18)

- **The int-as-absent defect was the host side's**: `TryGetValue<double>` on a `JsonValue` built from an `int` fails, so an
  in-process call read `count = 12` as absent (one wire, a runaway). Every number a host call reads now goes through
  `PluginValueFormat.TryNumber`, which takes any JSON number kind (`temperature`, `lineModel`, `package`).
- **A host call cannot carry a key named `type`**: the plugin frame merges the call into the `host` envelope, whose `type` is
  `host`, so `package` takes the package type as `name` and replies with `name`. The first spelling came back as
  "'host' is no package type".
- **The plugin's copied lead values matched the component** (CER-780S-4 0.341 nH against 0.289/0.85 = 0.340); they are gone, and
  the plugin reads D1 (main) and D2 (peaking) from the `package` call, with `solved` saying where a lead is the estimate alone.
- **The drain-harmonic table prices Cds alone at about 9 points**: 0.35 pF/mm at 80 Ω·mm is 1.4 Ropt at 2f₀. A note on that
  would fire on every design, so phase 4 notes only what the network adds to Cds alone (`DrainHarmonics.CostOverCds`).
- **Make physical sizes each array's loop height to the network's inductance** by a secant on the coupled wBond solve (loop 0.1 to
  2 mm); an array that cannot reach it says which way to go. On the default design the quick start's series value (0.05 nH) and
  the shunt values (0.88/2.12 nH with 6/8 wires to a Cshunt next to the die) are not reachable: the physical row of the ledger
  reads 34.8 % against 48.9 %. That is the finding Make physical exists for, not a defect.

## DOH-11 — the input network (2026-12-18)

- **The break-point collapse was the swing limit, not the input.** Lowering each generator's h until its drain sat at the
  limit is a fixed point with two answers when the peaking gate is resonant with its drain through Cgd; above drive 0.9 it
  landed on the one with the peaking device off (0 W). The level-1 knee is now the describing function of
  gm·max(0, vg(t) − Vt)·tanh((vd(t) − Knee + κ)/κ), κ = min(Knee, 0.5 V) — HB's tanh(vd/0.5 V) exactly for §8.8's devices —
  solved by Newton on the gate and drain phasors (difference Jacobian, halving line search) and continued from the drive
  below; the old limit stays as the fallback when Newton does not settle. The closed-form conduction-angle current is kept
  and only the knee's correction is integrated (512 points), and only once a drain comes within 12 κ of its edge.
- **It also moved the level-1 numbers to HB's.** §8.8, no Cgd: 609.4 W / 76.1 % (HB 609.27 / 76.1; the old limit gave
  615.3 / 76.6). The note's two redesigned inputs: 607.5 W / 77.0 %, AM-AM 2.00 dB, AM-PM 44.3° (HB 603.7 / 77.0 / 1.98 /
  44.3) and 644.1 / 75.9 / 2.02 / 9.96° (HB 649.4 / 75.9 / 2.00 / 10.0); with the old limit they were 531.6 W and 0 W. The
  break-point match: 397.6 W / 47.5 % (HB 399.6 / 47.5). Cost: 10 ms for 50 drives at one frequency when the knee acts.
- **The evaluator's own input search lands near the note's, and HB agrees with it.** Nelder-Mead on six values (each match's
  reactance, the drive, the split, the phase offset, the peaking bias; scales in log) with §8.8's merit: 630.7 W / 76.9 % /
  AM-PM 36° for efficiency (HB on that design 629.5 / 76.8 / 36.3), 631.3 / 75.8 / 9.9° with AM-PM held to 10° (HB 636.9 /
  75.8 / 10.0). Left free on a phase-4 design it drove the gates 20 dB harder to buy a few points, so the search is held to
  10 dB of extra drive (assumed; §8.8 needs 9).
- **Two drives is the back-off efficiency with the peaking current's amplitude and phase free.** For each ratio and phase
  the main current that gives the back-off power follows exactly (P ∝ I²), so only a 2-D scan is needed; capping the
  currents at the design's peak currents cost 1-1.5 points against §8.1's table, swing-limited only reproduces it to 0.5.
- **The gate's second harmonic is a quadrature term of the same describing function.** gm-only level-1 devices, 0.5 V knee,
  the drains shorted: §8.4's gate table to 0.2 points and 0.1 dB, best phase 0°, worst 180° (relative to twice the
  fundamental's phase).
- **An unused node of a nodal circuit makes its matrix singular.** The splitter's six-node circuit leaves one node idle for the
  coupler; a row with no entries gets a 1 on its diagonal.

## DOH-12 — Place and Update Schematic

- `Placement.Cells` writes level-1 cells whose HB matches the evaluator to 0.42 % / 0.25 pt over a band map. Every ideal helper
  part (DC blocks, chokes) must be negligible against the 30 mΩ drain tank or the sub-ohm gate source: a 1 µF block detuned the
  tank (+7 % power), so blocks are a millionth (drain) or a ten-thousandth (gate) of the reactance beside them.
- Parallel dies each with an inductor from VDD to one drain net are a loop of shorts at DC (singular MNA): the feed is a choke
  with 1 mΩ in series, and the harmonic tank's inductor goes to ground through a block.
- A value written into an expression must be parenthesised: `2*pi*f*Lser+Llead/100` was 1.45 Ω in series (−42 % power).
- Placed blocks name their values as VAR rows, so Update Schematic (the `cell` host call) changes values without redrawing.
- DOH-12b: parallel dies joined to one drain net by nothing but WSProbes make the envelope's port impedance matrix singular
  (identical rows); 10 µΩ between each die and its probe fixes it (1 mΩ already moved the HB gate by 0.03 %).
- DOH-12b: NDF cannot passivate a level-1 die inside the amplifier: `PassiveParams` refuses a sub-cell path and a global
  passed through the hierarchy reads as "no device reads it". The stability bench runs without NDF.
- DOH-12b: through the splitter, a lossless quarter-wave transformer from 50 Ω to a sub-ohm gate source resistance is far too
  narrow (45 % power error at the band edge); the placed splitter uses an ideal transformer, assumed.
- DOH-12b: two dies per device on one pair of nets with one wire array across both fail LVS; each die has its own nets and
  arrays, and wedge feet sit 50 µm in from the die edge so they do not overhang the pads.

## DOH-12c — the gates load the splitter

- The 3.7-18.5 % gap between HB and the evaluator through the splitter was the gates' loading: off centre the splitter's
  outputs are neither matched nor isolated, and the gate networks reflect. `DohertyProblem.SourceReflection` (each port
  referred to its source resistance, so the ideal transformers carry it unchanged) and `InputSource.At` (the Thevenin
  source at the intrinsic gates as a matrix) close it to 0.30 %; leaving it out reproduces the old table to the digit.
- The drive law's lag must be applied to each source wave before the coupling mixes them, so `T` acts on
  EMF·feed·lag, not on the Thevenin voltages.
- The map bench sweeps split and phase, which a passive splitter fixes, so it drives the gates from two sources; with a
  splitter the gates' side is its own cell (`{name}_core`) and the amplifier is the splitter plus that cell.
- The packaged product wired into an amplifier delivers about 0 W: the input match was designed to the bare gate, and the
  gate lead, wires and 44 mil board line in front of a sub-ohm gate leave 0.26 V at the die for 1.57 V at the pin.

## DOH-13 — the packaged gate, and the driver

- **The packaged amplifier's ~0 W had three causes, not one.** (1) The input match was made to the bare gate: Design input
  with a package now runs circuitRF's S-parameters of the product with its dies taken out (`PackagedPlacement.PathBench`, a
  port on each pin and pad), reduces them to each device's gate path and drain path (`PackagedPaths`, the pads of a device's
  dies joined, every other port shorted) and matches at the product's input pin through them. (2) The product's dies had no
  Cds: the output design keeps Cds in its network, the bare amplifier's output block carries it, the product carried nothing;
  the die now does. (3) The dies inside the product took no F, so their 30 mΩ harmonic tank sat at the centre and **shorted
  the drain 9 % below it** (0.007 W at 1805 MHz against 25 W at the centre); F now passes through the product.
- **The phase-4 wires are not physical in the shipped 4-lead package**: with the default counts Make physical reaches 0.50
  and 0.37 nH of shunt wire at a 2 mm loop against 1.71 and 4.31 nH wanted, and 0.31/0.23 nH of series wire at 0.1 mm
  against 0.12/0.08 nH. Placed with 0.3 mm loops the drain pad saw j0.23 Ω at 2 GHz (a short). Packaged Place now draws the
  wires at Make physical's loop heights when it has run.
- **A chain per path cannot hold the package's gate-to-drain coupling.** The product's Z between a die's gate pad and drain
  pad is about j0.08 Ω at 2 GHz against the drain pad's own j1.2 Ω; with amperes at the drain that is volts at a 3 V gate.
  HB and the evaluator's packaged model agree at saturation (peak within 3 %) and part by up to 2× in linear gain.

## DOH-13 — the driver stage and a Doherty driver by reference

- **Driver contours at fixed full drive are not a driver's.** With the level-1 current unlimited and a soft knee, the
  efficiency at the rated gate swing keeps rising into the knee as the load goes up (max η near 6× Ropt). The contours are
  read at 1 dB gain compression or the rated swing, whichever comes first (`DriverStage.At`).
- **Match the driver's input with Cgd in.** Matched to Rin and Cgs alone (`Level1.MatchedInput`), the Miller capacitance
  detunes the gate at every load above a few ohms and the "load" contours are the input's mismatch. `MatchInput` matches it
  at full drive into Ropt (`InputMatching.Match`, available power kept).
- **The contours referred to Ropt do not change with the driver's width** (every value is per mm), so one rescale sizes the
  driver exactly (`DriverContours.Scaled`).
- **The Doherty's input at the splitter is |Γ| ≈ 0.65 at peak** on the default design: the peaking gate's Miller
  capacitance moves with its conduction. An L-section designed at the centre leaves the band's ends far from the driver's
  load and the driver limits there. The lineup reads the final stage by delivered power, (1 − |Γin|²)·available, which sets
  its state whatever the source; so the lineup's AM-AM is not the sum of the two stages' transducer-gain AM-AMs.
- **A quantity sent as a bare string ("0 dB") is read as absent** by the plugin's `Inputs.Q`: circuitRF sends quantities
  as `{value}` objects; a hand-driven harness must send a number.
- The placed lineup's driver plane (an IProbe after the absorbing inductance) matched the evaluator's moving load to VSWR
  1.0009 at three drives; the placed interstage is lossless, so the evaluator's 0.5 dB loss must be zero to compare.

## DOH-13 — the lineup on Run, the Chain Budget block, quantity strings

- **The lineup bench must not sweep the driver to its rated gate swing.** That is about 2.7× the Doherty's full drive on
  the default design; HB did not converge there and the simulate call failed the whole run. `PlacedDriver.TopDrive` (the
  most the driver gives at the Doherty's full drive, plus 10 %, over the frequencies where it does not limit) is the
  sweep's top; a limiting band edge reads drive 1 and must not set it.
- **A quantity string is now read or refused** by the plugin's `Inputs.Q` (number, optional SI prefix, one of circuitRF's
  units); the earlier note above, that "0 dB" reads as absent, no longer holds.
- **The Chain Budget block** (`ChainBlock.From`): the lineup's AM-AM at the centre as `Model=Table`, Pdc at the average
  output. The chain's Pout column is the input plus the small-signal gain, as for any stage, not the table at that input.

## DOH-14 — the three-way tapped line

- **A tapped line is not a star**: the first peaking device joins the main's path partway, so `TappedLineNetwork` solves tap
  voltages, path currents, trunk currents and the termination voltage as one system (no division by a quarter-wave D).
- **The main saturates at drive I1·ΣI/(I1 + I2)²** (0.665 for 21 + 39 + 54). Each peaking device on its own conduction law
  cannot follow the ideal current, which kinks when the second turns on; the best average at the centre comes with both
  turning on late (0.900, 0.925) and the swing limit holding the main in between, at 8.2 dB of gain spread. No turn-on pair
  reaches the study's 3 dB.
- A three-way's phases 3 to 5 run on its two-way twin (`Designer.Compute`), said on screen, until they take three devices.

## DOH-15 — linearized efficiency, and what the modulated benches got wrong

- **L2 is the clipping table, not a second model.** A perfect memoryless inverse leaves only clipping at the actual peak, and
  §5.1's table already says what clipping costs in ACLR and EVM; `PeakAllowance.Quality` interpolates it (and extends its
  last step past 1.5 dB, marked "≈" on screen).
- **The supply decoupling was grounded.** The device cell's CTB went from the drain feed to ground with a 10 µH choke in
  series, a loop of about 10 ms; an envelope record is under 1 ms, so the supply current stayed at its first HB value and
  the drain efficiency read 24.6 % where it was 29.8 %. CTB now sits from the feed to VDD: identical in HB, where VDD is AC
  ground, and the die's baseband current flows in the supply in envelope.
- **The 30 mΩ second-harmonic tank is a 6 MHz filter.** At the die's load its bandwidth at F is a few MHz, so a 20 MHz
  carrier's edges saw 11 dB less gain than its centre in CW envelope. The modulated benches (env, dpd) replace it with a 1 Ω
  tank (±0.6 dB over ±8 MHz, HB moved by about 1 %); the placed cell keeps 30 mΩ. A tuner short was flat but its envelope
  supply power disagreed with HB by 15 %. DOH-12b's modulated numbers carried both faults.
- **DPD cost is the warm-up, not the record.** An NR carrier's record is one 0.5 ms slot whatever Record says. With
  Warmup=auto the envelope split into segments warms each up for five of the circuit's slowest time constants (the bias
  choke), and one run did not finish in 15 minutes; Warmup=5e-6 stated with Segments=auto, at 122.88 MS/s, runs no DPD and
  one DPD iteration in 266 s.
- NMSE and AM-AM from the envelope are not trustworthy on this design (NMSE +0.4 dB with ACPR at −100 dBc in a linear run);
  ACLR from the PSD is. The step reads ACLR, EVM and DE only.


## DOH-16 — what building the packaged example found

- **Staged runs took no board (fixed in part b).** Design input's path bench and Run's Packaged bench are `.cnl` files in
  the plugin's staging folder, outside the workspace; `simulate` passed `--workspace`, but a netlist outside a workspace
  binds no technology, so the product's MLIN board lines took the 1.6 mm, εr 4.4 default while the placed cells took the
  workspace's board. On B3 + B1 in CER-780S-4-2 (wires 32/2/40/2) the same netlist read 28.5 / 29.4 / 25.8 / 24.0 / 23.0 W
  staged and 10.0 / 2.3 / 38.5 / 42.8 / 39.8 W in the workspace, 1805 to 2170 MHz. Now `PluginHostServices.Simulate`
  writes the session workspace's default technology into a staged netlist that names none (see `src/Design/RESOLVED.md`).
  Re-made, the packaged example's Design input reads peak 30 W (22 W before), and the Packaged Run's HB at full drive,
  176 / 91 / 12 / 44 / 37 W, is close to the placed drawing's 136 / 91 / 5.9 / 45 / 38 W; what is left is the drawn wires
  against the plugin's own (the drawn product's wires, below).
- **Wires spread to the die's edge.** `PlacePackaged.PerDie` spreads a die's wires over the whole die width; the pad stops
  50 µm short (`DieClay`), so past about 12 wires per 12.6 mm main die the outermost feet land off the pad and LVS reports
  them. Make physical spreads them the same way and does not warn. Spreading over the pad (die width less twice the pad's
  edge inset) in both would fix it.
- **The drawn product's wires are the layout's**, re-seated by `derive`, not the 4-point wires the plugin wrote; HB of the
  drawn bench and of the kept `.cnl` differ (24.75 against 38.5 W at the centre on the case above).

## DOH-16 part b — the MMIC example

- **Build is read and never used.** `Inputs.Build` is parsed from the `build` parameter, but nothing in the plugin reads
  it (`Chain.DefaultOutput`, which would lock segments per build, is not called). n78 / 5 W / 28 V GaN gave identical
  output with Build *MMIC* and *Package and board*. The MMIC example sets the Chain table's four rows absent instead.
- **No die layout without a package.** Place writes layout only for the packaged product (`PlacePackaged`); a design
  with no package is placed as schematics of ideal lines and lumped parts, whatever the Build.

## DOH-16 part b — the module example

- **A leadless package has no D1 lead.** `Networks.Ask` takes the drain leads by name (D1 main, D2 peaking); the leadless
  bodies (`PackageBodies`, from `SmtPackageTable`'s no-lead rows) name their pads 1..n, so naming one gives "no D1 lead"
  and nothing packaged is placed (roles since: see the form factor section below). Mapping a leadless part's pads to the two drains (and gates, and video) is a
  convention the package table does not carry yet. The module example uses the pad's inductance as each path's Lead.
- **The lineup bench is harder to converge than the Doherty's.** B41, 8 W, 28 V GaN with driver: 2 of 100 lineup
  points (vn 0.24 at 2544.5 and 2593 MHz) stop at 100 iterations, ‖F‖ about 2e-3 to 4e-3; the Doherty's own drive-up
  converges everywhere.

## Form factor, leadless packages and laminate modules

- **A form factor sets only what is still at a new design's value.** `FormFactor.Settings` keeps that value beside each family's; the test holds it to the manifest's
  defaults, because a default changed in one place would make every pick overwrite the designer or skip the setting.
- **A leadless package's pads get roles** (`PackageRoles`): one side inputs, the other outputs, planned a quarter turn round so that the planner has one frame. The
  layout is turned back by `derive.turn`, which is measured from how the schematic draws the part: a cell placed without its `arrange` turns differently.
- **A die's layers are not the laminate's.** A die has its own technology, and its bond pad (layer 1) read as laminate metal gave a false "copper that no schematic part owns"
  warning. `PlacementOverlaps` leaves chips out now (`ChipCells.IsChip`).
- **The module laminate's bar vias are rectangles on via layers of their own.** `ViaShape` is round only; a rectangle on a via layer is extruded over the span like any other,
  so the 3D view and the thermal solve have them. Stack, pinout and outline are typical values.
- **The lumped splitter is the Wilkinson at its centre only.** C-L-C sections in place of the lines and one matching section per output; a lag near 0 or 180 degrees needs values out of
  range, so the sections' shares are chosen away from there.
- LVS reports opens on the placed board that are not there: a package lead soldered over the 2 mil gap to its line is not counted as joining them, and a part tapped partway along a
  line stands at the line's end in the schematic.

## Temperatures drawn on the wires and the board, and what the report says of its models

- **The wire and trace temperatures were already solved at places along each length and only the hottest was kept.** Harmonic balance now gives the profiles
  (`WireTempAlong`, `TraceTempAlong`), and `render --heat` paints them, so the report's heat maps need no thermal solve.
- **The report names the temperature model on the slides that use it**, wires and traces separately, so a 3D thermal source can replace either without the text lying.
- **DVR is the DPD bench's model.** With the traps on, a Doherty's gain bends where the peaking device turns on; a low-order polynomial left most of it, and straight pieces
  over amplitude zones follow it. A Data file keeps the model it was saved with.
- **Envelope drain efficiency reads above the efficiency weighted from one tone.** Of about 4 points at one design, 2 were the signal (the output's peak to average ratio is less than
  the input's), 1 was the harmonic count (3 against 6), and the rest was not traced. The report says which is which.
- **A Greek Ω lower-cased is ω**: do not lower-case a label that may hold a unit.

## What steadies a path, and how the report judges it

- **The report's near miss is an input loss.** `TuneStep.InputLoss` finds the least matched pad at the input that makes μ and μ′ reach 1 at every frequency. Under 3 dB is near, and only
  with the whole amplifier unconditionally stable with the peaking device in class AB and in class C (`WholeSlide`). The number is infinite where |S22| reaches 1.
- **It is very sensitive to the output's loss.** The worst frequency is where the output reflects nearly everything. On one design 0.2 dB more output loss took the need from 17 dB to
  2 dB, so read it with the loss model in mind.
- **The gate wires between the input capacitor and the die are the strongest lever.** Loops twice as tall cut the input loss needed to a quarter or less and raised the path's gain. Shorter
  ones made every case worse. Judged only by "μ at least 1 with damping parts", the same wires look as if they do nothing: judge them by the input loss.
- **Taller gate loops need a smaller input capacitor.** With the capacitor kept, the input resonance fell below the band and the gate leads showed 4 to 5 Ω: no pair of capacitors matched that with the lag the
  peaking gate needs, the input went back to quarter-wave lines three times over its limit, and the trim ran ten minutes to say so. Design board now stops at once and names the impedances.
- **A pole's frequency needs a plane and a termination.** At the edge of the cut-out the input resonance read with 50 Ω on the drain can be 200 to 300 MHz below the same one read with the real load. The bench ends its
  ports at the cut-out (`AtLeads`); the source impedances Tune finds are at the outer end of the gate line, 5.7 mm out.
- **Adding inductance in series with a wire group is not a taller loop.** The mutual changes too: a map made that way read K 0.1 where the reshaped wires gave 0.6.
- **The mutual between those wires and the drain's shunt wires matters by picohenries**: 10 pH of the right sign lowered S12 in band by 8 dB, and the other sign left no input pad that was enough.
  Taller loops on both move it the right way.
- **The path figures assume short gate feeds.** A quarter-wave feed cost 1 to 2.5 dB more input loss on the same wires than one of 20 to 30 degrees.
- **A damper's branch is tuned with its board lines.** The two lines that reach its L and C add 1.7 nH. Parts chosen to resonate at the centre without them resonated 0.3 GHz low and cost 2 dB; Design board
  refuses that now, and the match is worked out through the damper as drawn (`DohertyBoard.ThroughDamper`).
- **The board's nets are named by hand, and two pieces can pick one name.** The damper's `em` was also the splitter's: the trim ran against a short and the design came out 6 dB down with no message.
  A test holds the damper's nets apart from the board's. Look for a shared net first when a new board part costs gain that its own model does not explain.
- **A trim that leaves a variable alone may be unable to draw its trials.** The lag took half off one capacitor-matched line, which was already as short as can be drawn, so every trial failed and the peak stayed
  0.2 dB low. One line now takes all of it, undrawable boards cost, and the lag is tried both ways because each way is a different line.
- **A board that simulates can still be shorted.** The simulation reads the schematic. With a short gate feed the supply's copper stood low, and the main line's detour ran into it. The feed now goes up over the detour, and a trim is held to
  the height the feed can clear. Run LVS on the board after a trim; it names such a short, and also reports opens at parts that stand on a line's edge, which are not real.
- **The path stability bench cut the input at the DC block only**, so a gate with a damper had no stability result. It now cuts all that meets the 50 Ω line.
- **An output too long in lines can take two capacitors to ground** (*Output shunt capacitors*), as the input does.
- **Four rounds are not always enough.** Design board pressed again on an unchanged design goes on from its last lines.
- **Damping belongs in one place.** With taller gate loops, a resistor in the main's input line that an L and C carry the band past, and shorter gate feeds, steadied the whole amplifier;
  damping to ground at both gates cost several decibels more.

- **A path's phase needs the Cds the fundamental meets, not its average over the cycle.** At the full swing the average is about 2 pF higher on a 24 mm device, enough to turn a 145° main path into 168°.
  `ChannelCurrent.Capacitance` now takes the charge moved at the fundamental over its voltage. The check was a three-port bench with both channels and the node, which gave harmonic balance's node voltage to 4 % and 0.4°.
- **Rounding each path to its nearest quarter wave can name a combiner that does not exist** (180/180). The two paths are matched together to the types there are, and each path's miss is reported.
- **The two paths are coupled through the bond wires**, so a current worked out from one path's own S-parameters is wrong near full power. The node's currents are read by probes in the tee's arms.
- **The Review step and the report share their runs by the bench's text**, not by a flag: `ReviewStep.Run` keeps each result against the netlist and the write times of the files it reads, so
  neither can show the other's stale numbers, and a report after a review skips those runs. What the page needs to draw is in the document, with the design's key.
- **A design's key must not hash numbers to their last digit.** Two builds of the same code wrote a few netlist values one unit apart in the 16th figure, and a saved result read as another design's.
  `CircuitStep.DesignOf` takes six figures. The same would have met a design opened on another computer.

## A second-harmonic resonator at the gate

- **It pays at or a little above 2f0, and costs below it.** On a 24 mm main device an ideal series L-C at the gate gave about a point of efficiency with the signal and one to three on one tone between 1.0 and 1.25 times
  2f0, and lost at 0.8. The capacitor's size hardly mattered between 5 and 15 pF once its loading at f0 was matched out, so the search moves the resonance first.
- **Judge a trial only after matching it again.** At f0 it adds 4/3 of its capacitance to the gate. Without a new match every trial looks like a loss of gain and the largest capacitor looks worst.
- **A lost drive must not decide between trials.** Each harmonic balance point that does not converge costs the score 2 points, more than one resonator gains on another, so two starts chose 4.6 pF and 9.3 pF. One lost
  drive is now forgiven, more end the trial, and a near-tie keeps the usual capacitor.
- **The gate source has a small dip near 2f0 without a capacitor too.** It is coupled across from the other path, so the dip is named only for a gate that has one.
- **Its wires take room from G2 on the gate pad.** G2 keeps its inductance with fewer wires in lower loops. `FitWires` gives the resonator up to half of the pad first and G2 the rest.
- **A design saved before it has the same keys.** The keys of the package paths and of the tuning name the resonator only where it is on.

## The Doherty on 3D EM blocks

- **Three solves, joined at the edge of the board's opening** (`EmBlocks`): the package with its wires, and the board's input and output sides. The package's wave ports have their reference
  planes there and each half board's lead lines end there. *One solve* is the placed board as it is, with a port on every bond pad (`ports3d: "pads"`).
- **Every part is a port.** A chip's port is the board with its pads open, so the chip goes from its port to ground in the circuit. The product and the board keep their names and instances, so everything the
  Review step reads from the bench on line models it reads from the one on EM.
- **On a packaged two-way design at 2.1 GHz, swept from 0 Hz to 10.9 GHz and meshed at 3 GHz**: package 40,400 tetrahedra, 19 ports, 223 s, 7.6 GB; input side 14,200, 21 ports, 20 s, 2.8 GB; output side
  11,300, 12 ports, 10 s, 1.8 GB. The package meshed at 10.7 GHz needs 110,000 and does not fit in 16 GB with the direct solver; the iterative one had not finished one frequency in three minutes.
- **The package's sweep cannot step as finely as the board's.** The first point above 0 Hz is where EMerge has to find the wave ports' modes, and at 55 MHz it finds none. An eighth of the band's centre works.
- **A result left by a run that was stopped after it is used** when it is newer than the drawings it was made from, so stopping during the circuit simulation does not cost the solves.
- **The drain loops are what a rematch has to move.** With only the board free, a design kept its peak power and lost back-off efficiency. Swapping blocks of the package's Y matrix between the wire model and the solve put the
  loss in the drain block alone: about 2 dB of peak power and 10 points at peak on line-model boards. The loops themselves agreed within 5 % and their coupling differed by 45 to 60 pH, yet the main die's load moved by
  a VSWR of 2 at peak and 3 at back-off, because the match transforms about 3 Ω with a Q above 5.
- **A solved block's loops are resized with three inductors beside it** (`EmBlocks.Resized`): the change of the pair's inverse inductance matrix, between the die's pad, the lead and the shunt capacitor. Some are negative.
  Each has 10 mΩ, or the shorts across the block's own wires make the matrix singular at DC.
- **Matching the die's load to the design's does not find the loops.** It raised efficiency at peak and lost 2 dB at the band's top, since the paths then no longer add in phase. They are searched on the transistor
  model, like the board.
- **The wires are searched alone first.** Moved together with a board that sits where its layout gains a corner, every step was refused and nothing moved.
- **What it gave**, solved again in 3D over 2.11 to 2.17 GHz, against a rematch of the board alone: back-off efficiency 62 to 69 % from 47 to 58 %, peak 56.7 to 57.1 dBm from 56.4 to 56.8, gain at back-off 9.2 to 10.6 dB
  from 7.9 to 8.8. The lead wires went to the lowest loop there is and the main shunt wires from 2.0 to 1.6 mm.
- **The input match's key leaves a rematch's loops out.** Keyed on them, the packaged input read as designed for another package, the board dropped out of Place without a word, and 3D EM said there was no board.
- **Pad capacitance counted twice is small.** Taking each chip's plate off the solve gave 0.1 dB and one to three points at back-off. That was 2 GHz and pads in a flanged package; on thin dies in a leadless one it is not small (next section but one).
- **Half boards need the lines' edges meshed** (`EmPlan.BoardHeight`): at 2.6 mm elements on 0.5 mm lines the S matrix was up to 3.4 % active; at 1.6 times the dielectric's height, 0.7 %.

## A flanged package on 3D, fast and near enough (2026-12-30)

What `EmBlocks.Setup`, `Edges` and `Twice` write, and why. A 50 × 25 mm flanged package with 185 wires, 19 ports, 0 Hz to 10.9 GHz, and its two half boards: about 5 minutes and 9 GB in all.

- **A row of wires is one sheet** (`EmPlan.Wires`), 5 µm passivation is left out, open walls stand 10 mm off. Each is in `src/Design/Em3d/RESOLVED.md` with what it was checked on.
- **Everything is solved on two meshes and taken to elements of no size** (`MeshExtrapolation`). Half boards at 0.5, 0.8, 1.28 and 1.6 mm at metal differ by an rms |ΔS| of 0.0025 to 0.009 at the band's centre, which looks
  converged; on lines of 3 Ω the amplifier's back-off efficiency goes 50, 52, 55, 58 % and the dies' loads move by a VSWR of 1.08 to 1.26. The error is of first order in the element: the pairs 0.5 with 0.8, 0.8 with 1.28 and
  0.8 with 1.6 mm give 46.8, 47.1 and 46.8 %, loads within 1.02. **Judge a mesh by the loads at the dies, never by |ΔS|.**
- **A flanged package has 1.9 and 3.1 mm at metal**, its wires hold the rest fine. 0.8 mm is 105,000 tetrahedra and over 11 GB. Against the iterative solver on 0.8 mm: loads within 1.07, peak power 0.05 dB, efficiency 1.2 points.
- **What a split leaves out is small.** Board and package in one, 40 ports, the same 1.6 mm mesh, three frequencies on the iterative solver: loads at f0 within 1.08 of the three blocks joined, peak power 0.19 dB, efficiency 1.9 points.
- **A joint between two sheet-fed blocks has the open end's capacitance and inductance counted twice, not one length** (`EmBlocks.End`, `Joint`): 0.8h − 0.16h·√(h/w) of line for the first, 0.6h/(1 + w/11h) for the second. One mean length is
  0.1 Ω a joint wrong on a 3 Ω load.
- **Ideal chip capacitors on the board do not survive 3D.** The strip under a chip has its inductance in the solve and the equations had none: gain fell 7 dB and efficiency by 45 points, where the package alone cost 1.3 dB.
- **What a package's solve has that its wires' model has not**, found by swapping branches of the Y matrix one group at a time: the coupling between a device's gate, drain and shunt rows is a quarter to a third stronger and rows from chip
  to chip are 1.2 to 2.6 times as long, pads and paths included. The first costs a decibel, the second next to nothing.
- **A rematch must search wires that can be made.** Its limit for the lowest loop was a rule of thumb; it expected 57.6 dBm and 62 % with a lead wire 40 % shorter, built 55.6 dBm and 50 %. The lowest loops are simulated once first.
- **A rematch steers by the efficiency at the peak and by gain too**, each as the line models gave it. By average efficiency and peak power alone it stopped 1 to 2 dB short of what the same parts and wires can do.
- **A line's move on a solved half board is not an offset in dB.** Three rematches in a row expected 57.6 dBm from other lines and each time the solve gave 56.5. The half board is now its line models with, in parallel, what its solve
  has beside them (`EmBlocks.Modelled`, `Beside`: Y of the solve less Y of the models, held as a file). Where the lines stay it is the solve. For lines up to 10 % other, S of the next solve came out within 0.003 at the band's centre,
  where the models alone were 0.025 and 0.058 off.
- **Chips, wires and the bias trade against each other in a narrow valley**, and step by step the rematch ended in whichever corner was near. `CovarianceSearch` over the same parts, on the same solves, found 0.4 to 0.6 dB and 5 points more.
- **What it finds has to be stable.** The best by power and efficiency alone had μ of 0.88 at 2.01 GHz, just below the band, with the peaking in class C and none in class AB. The search weighs μ of the whole amplifier in both classes.
- **Between 0 Hz and the first point solved, an S-parameter block's spline through magnitude and phase gives out power**: |S11| 1.007 at 10 MHz, μ under 1 up to 40 MHz on every design put on solves. By real and imaginary part
  (`InterpDomain="RI"`, which `EmBlocks.On` writes) it is 1.0000 and up, and in the band nothing moves. Envelope runs live at those frequencies, so they had a wrong bias network as well.

## A leadless package through the whole flow

- **A package with pads had no board at all, and nothing said so.** `OnBoard` draws around the lands' outer ends, which the host's `package` call gave only for a package in a cutout. It now gives `padLands` too, and the
  product stands gates left, as a flanged one does. `DeviceBench` drops the board: with its leads cut off there is nothing for the board's 3D blocks to find.
- **A drain with no bias lead had no supply.** `BoardSpec.DrainFeeds` takes a thin line off the start of that output line to the same bypass and baseband capacitors.
- **The pads beside a lead set its line's width, used or not.** At 1.7 mm pitch the widest line that fits between two devices' leads lies over both neighbours.
- **Millimetres that were small at 2 GHz are not at 3.5 GHz.** 2.54 mm of line on the packaged product and 6 mm before the first step are 60°; a leadless package takes 1 mm and 2 mm. A bond loop there may be 0.6 mm high, not 2.
  Every step of the wire search has to respect that limit, its starting points too.
- **The blocking capacitor beside the die, not before it.** The series wires that reach over it were 1 to 2 nH, 22 to 44 Ω. Beside the die they are 0.6 to 0.8 nH, and a capacitor set back toward the gate still gives a 2 nH shunt wire.
  Sideways wires cross unless the order of their feet turns round once the capacitor is behind the drain pads (`Sideways`).
- **Every C-line-C match turns the phase alike**, within about 30° over all its lines, so a pair of them has almost no freedom in lag. A lag has to come from a piece of line before one of them (`ShuntMatch.Delayed`). `Across` must
  then leave the longer line straight: folded back beside the shorter one it asks for a detour that is taller than there is room for.
- **The linear search does not rank small layouts the way harmonic balance does.** Its first stage takes 0.05 nH series wires as it knows no others, and with the drawn wires its best answers were 38 to 51 %. The same layouts gave
  50 to 57 % on the transistor model once the lines were searched there. `ownLines` takes such a network in.
- **The tuning's own input capacitor can undo the match in the package.** Chosen for steadiness, it took both gates below 0.5 Ω. *Keep input capacitors* holds the typed ones.
- **An unforeseen error names where it came from** (`Program.Said`), since the host shows only the end of the stack.
- **A board drawn for a flange's pitch does not shrink.** At 4.6 mm between the leads two corners of one line fell closer than its width, the supply line lay on the output tee, and the splitter's S-bends were smaller than their miters.
  The step into a gate's line is now left out where it is under a line width (`Port`), the line across to the node goes past it and back, and the supply steps aside where the output widens.
- **A capacitor along a line needs the line cut there.** LVS joins a part to a line only at the line's end, and the circuit had no inductance between a supply's capacitors. `BoardSpec.Tapped` cuts them, for leadless packages only: other
  boards show the same opens and keep them, so that saved designs keep their results.
- **Feet follow the lead, not the die** (`PlacePackaged.OnLead`). The outer wires of a die wider than its pad ended beside it: LVS saw the open, no simulation could.
- **A saved trim was dropped for the 16th digit.** `BoardStep.Key` is text; two of its numbers moved in their last place when the order of a calculation changed, and every saved design's board was "changed". `Same` compares the numbers.
- **Ideal chips on a 3.5 GHz board give a design that cannot be built.** 0.4 nH and 0.07 Ω a chip, put into a board trimmed without them, took 7 dB off the peak: the input match moved and the peaking gate lost its drive. Trimmed with them the board
  is as good as before. `BoardSpec.RealChips`; `Sold` turns the capacitance a match asks for into the part that gives it with its inductance. Anything that looks for `C:` lines in a bench has to know `SRLC:` too (`PathStability`).
- **A choke in a modulated bench falsifies its drain efficiency.** 10 µH and 10 µF ring at 16 kHz, far slower than a record of 0.1 ms: the supply current was wherever the start left it (0.2 to 0.6 A over one record at constant output), so the reported
  efficiency was of nothing. The packaged board's supplies are 3 nH and 5 mΩ now. ACLR was not affected.
- **Draft accuracy has an error of its own at −54 dBc in the adjacent channels** with a 100 MHz carrier at 983 MS/s: any design looks like it stops correcting there. Standard, twice the time, is at −80 dBc.
- **Another peaking gate voltage keeps the tuned input and the trimmed board** (`TuneStep.Kept`). It is a knob on the bench, and the first one to turn when DPD falls short: 0.35 V earlier was worth about 1 dB of ACLR for 1 to 2 points of efficiency.
- **"Too far off to go on from" is relative to what the trim had reached** (`BoardStep.Reached`), not a fixed VSWR: a design may be best at 2.8.
- **Peak power and efficiency do not rank boards for DPD.** The last trim took boards whose gain fell 4 to 5 dB from turn-on to peak at one band edge. `BoardAmAm` adds that fall to the score, and the peak power came out higher as well.
- **The first of several lines at a lead has the lead's width limit, and so does the only one.** With one peaking line the limit was read for a line that did not exist, and the trim widened the real one onto the next pad.
- **A trim is no start once the drawing rules have moved.** From one at VSWR 6.6 the fit stops at once, in a minimum of its own. Design board starts again when what it kept is over 2.5.

## The combiner inside a leadless package, and the average over a signal

- **A quarter wave between two dies is mostly wire.** Main wire, line on a passive die, wire on to the peaking's pad: the wires are part of the line, so they may be 0.6 to 1.1 nH and the die's line short. Asking for short wires was the wrong problem.
- **The joined network has no tee, no main lead and one supply.** `Common` holds everything after the peaking die's pad; `OUT_M` does not exist, and every bench that named it falls back to `OUT_P` (`PackagedPlacement.PathBench`, `PackagedPaths.Network`,
  `PathStability`: a path alone is seen at the one output, beside the other device's Cds).
- **A trim whose penalty for "cannot be drawn" is a wall stands still at it.** The start is often at an edge (two lines as short as their corners). Every damped step went through the wall and cost 100 times what it saved, so the trim ended after four refusals
  with nothing moved and no word. `Walls` gives the shortfall with its sign, and `Stepped` solves again with each wall that was hit as an equation, so the step goes along it. Same design, same start: 50.6 to 54.0 % worst in band.
- **The input is part of the efficiency.** Moved for its S-parameters only, at VSWR 1.6 to 2.5 against the tuned sources, it gave the peaking gate the wrong share. On leadless packages the last trim moves it on the model as well, and takes the gain goal in.
- **The gate feed is in the match.** 75° of 80 Ω into 24 Ω takes a third of a gate's power there; the capacitor match is found for what is left (leadless packages only, so that saved boards of flanged ones keep their numbers).
- **A gate lead with 0.9 nH in front of it asks for a source that no C-line-C match gives.** A DC block of its own, 0.6 pF, takes the reactance out (`BoardSpec.GateBlock`).
- **A wedge foot lies along its wire.** A wire that leaves a drain pad sideways hung 40 µm over the pad's edge with its foot as near the edge as a straight one's (`SideFoot`). Two rows of feet on one capacitor stand 0.4 mm apart (`InFoot`), two wires side by side
  0.17 mm (`ToolTip`).
- **Parts beside a die can leave the exposed pad**, which is narrower than the package's leads suggest and stepped: a capacitor stood half on the board, 0.5 mm lower, and its wire went through the pad's edge. `OffPad` says it with Simulate wires.
- **The average over a signal needs the whole slot.** The envelope run without a predistorter is the DPD bench with `Iterations=0`: it finds the drive, reduces the crest and gives `Idc_A [state, probe]`, the mean current into the device at each baseband probe.
  A 0.5 ms slot of 20 MHz fills the distribution; a few symbols do not. With supplies of 3 nH and 5 mΩ the current settles within the warm-up.
- **Side by side, before and after a correction, is the same run twice.** The band's DPD keeps the middle's run when it was made on the same amplifier, signal and settings (`run15` holds `how`), and each state its own supply currents, channels, crest and peak.
  The uncorrected state is found to 0.1 dB of the power (`AverageStep.At`), as Run average does, so the two agree to the last digit.
- **A long shunt wire that runs back past the die couples into the gate wires.** 2.8 mm beside them gave 0.14 nH of mutual with the gate array, and μ of the main path fell to −4.9 between the board's connectors. The answer is no main shunt wire at all: a small main device's Cds goes into its lines,
  at a point of efficiency at most, and its supply comes through the node. A count of 0 in the wires table says so (`Inputs.Shunts`); a path cut at the tee then needs a choke across the cut (`PathStability`).
- **An output network sized at three drives can hide a dip between them.** Efficiency at the average, two thirds and full drive read 0.67, 0.65, 0.70 while it was 0.50 between the first two, where an 8 dB signal spends most of its power. Four drives, evenly spaced from the average up, cost a third more and gave 4 to 7 points.
- **A leadless package's assembly drawings are turned a quarter** (`render --turn 90`): the product stands gates left on the board, and a person bonding it reads gates at the bottom. Only the sheets turn; places in the layout do not.
- **Series and shunt wires beside each other need the tool's width between their feet**, not the pitch of one array (`PlacePackaged.ShareBeside`). It has to be a distance, not a part of the pitch: more wires on the pad drew the rows together until the tool had 22 µm. A blocking capacitor's ends stay free for the wires that leave it sideways.

## A leadless package on 3D EM blocks

- **Most of what 3D "found" at 3.5 GHz was counted twice**, in the circuit and in the solve. In the order of what each was worth:
  - *A chip's own inductance.* A catalogue value is that of the part on its lands, and the port sheet across the gap has the lands and the gap already (0.46 nH for an 0603). Twice, it took 6 dB off the peak. `EmBlocks.On` takes the strip off (`DohertyBoard.Strip`).
  - *A bond pad's plate to the back of the die*, 0.16 pF for a 0.2 × 0.55 mm pad and 1.5 pF for a gate capacitor's: 0.7 dB and one to two points. Taken off at each pad's port.
  - *A line cell inside the package* (the combiner's) is metal in the solve and must not stand beside it.
  - *Open line ends at a joint* each have their fringe, so the lines that join two blocks are negative by that much.
- **What the line models lacked is in them now**: a shunt chip's far land to its via, 0.17 nH, and the lands' capacitance beside a solved package. A lead still shows 0.4 to 0.45 nH more than its library figure, the way of the return current.
- **Ports are sheets under the ends of the lines**, not wave ports (`ports3d: "sheet"`). Wave ports 0.27 mm apart coupled and the block was active at low frequencies.
- **Ground under the exposed pad needs its field of vias drawn** (`PadVias`); the one via a grounded pin gets gives another source inductance.
- **A rematch finds what costs no solve first**: board chips, gate capacitors in the package, DC blocks, the peaking gate's voltage and factors on the wire loops, all on the solved blocks. Lines last. An offset between line models and the solve, carried over to other lines,
  was two points too hopeful at the band's top.
- **A small output DC block helps only with the combiner in the package.** There it is in series with the one output lead and takes its inductance out. With the combiner on the board each drain lead is inside the combiner, and the same block did harm.
- **A loop at its lowest height wants more wires, and there may be no room**: three wires that run along a 0.2 mm wide drain pad go through each other, and the mesher refuses.
- **A change of a wire count, gate resistance or typed value used to drop the tuned input and the trimmed board**, and Place fell back on the untuned ones without the reason. `InputStep.Near`, `TuneStep.Holds` and `BoardStep.Held` keep them where the network, the package and the dies are the same,
  the load moved by less than a VSWR of 1.15 and the board's start by less than a tenth, and Place says so. A gate capacitor sized to other wires keeps the farads the rematch gave it; a typed value is taken as typed.
- **A saved design opened again was simulated on another design's solve.** Result files keep their names, and only the drawings' key was compared: going back to the last round but one, *Run 3D EM* took the last round's files as its own. The file's run stamp is kept
  beside the key now (`EmStep.Own`).
- **An envelope run cannot step a line of negative length**, and the joints of the blocks were such lines: 101 % off in the signal band by the run's own warning. `EmBlocks.Joint` writes a pi of negative L and C, the same to 0.01 dB in harmonic balance.
- **ILA can run away on a gain curve that sags 2 dB before peak power** where DLA converges. *Learning* is a choice on the Linearized step.
- **Below the first solved frequency the blocks are interpolated from 0 Hz.** In magnitude and phase that was active, |S11| 1.011 with both transistors off; in real and imaginary parts it is passive, and both amplifiers read mu 1.000 or more from 10 MHz up. DPD on
  NR 20 did not change by 0.01 dB, and ILA ran away on both.
- **A deeper class C bias wins the sweep and loses the DPD**: 0.5 V, one point over the signal, and NR 20 corrected to -52 dBc where it had been -62.
- **Few drives at even steps lead a rematch astray.** Seven from 0.15 to 1.6 read the efficiency over the signal 3 to 5 points low (the DC power bends between them, and the signal is mostly below the second), and not by the same amount at each frequency
  or in each design. Fourteen, close at the bottom and wide above, are within 0.03 points of 32 (`BoardStep.Drives`).
- **Two wires from the line to the peaking die drew together on the way and the second ran through the first one's foot**: apart by the wires' spacing at the start, in one row at the end. They land side by side, the first at the pad's outer edge, the next inward
  (`PackageCombiner.Feet`). The solve's own check refused it; LVS and the room check alone did not say so.
- **The cut beside the package costs little.** Package and output board in one piece against the two solves joined 1 mm from the lead, both 0.8 mm at metal and two meshes, 3.5 GHz: loads within a VSWR of 1.04 at the fundamental and 1.5 at the second harmonic, 0.1 dB of
  peak, 0.4 points. Cut half a board height nearer it is 1.06, at 2 mm 1.03, at 4 mm 1.06 again: there the line's circuit model stands for too much of the line.
- **One solve is the default, and has the same recipe**: 0.8 mm at metal, two meshes, extrapolated, and a rematch on the difference between the solve and the line models of the whole (`EmBlocks.ModelledWhole`), where each block had its own before. A run past the memory is asked
  about, never refused outright: *Run Anyway*, *Use Split* or *Cancel*.
- **A leadless package's One solve had no port on any die pad.** `PackageView3d.Seat` looked for the pocket a flanged package stands in, and without one returned before it made the ports. It had never been seen, since *Split* takes them another way.
- **The wire models of a whole solve left out the ports of the line between the dies**, so a rematch would have turned the main die's loop between the wrong two pads. `EmBlocks.Metal` has every part's pads as ports, the line's too.
- **An edit by hand further down than the package's own layout did not make a result old**: the key looked at the board's and the package's files only. It takes in every layout under the view now (`EmStep.Under`), in a second part, so results kept before stay valid.
  An edited view is solved as it stands and named so. Drawings not yet saved are asked about before a solve, since the solver reads files; a missing port is named before anything is solved (`EmBlocks.Missing`).
- **One sheet an array hid how unsteady a path is alone.** With the wires as drawn the peaking die's gate to drain coupling is 20 to 27 % more at 4 GHz and the main gate wires have a quarter to a third less resistance; on one leadless design the loss that makes each path
  unconditional went from 0.1 to 2.6 dB (main) and from 0.9 to 12.2 dB (peaking, class AB). The whole amplifier read the same. Hence *Peaking gate R* (`gateRPeak`, 0 = as the main die's): 6 to 10 Ohm mm on that die alone brings it to 2.2 dB, costs no gain and 0.4 to 0.7 dB of peak, and half a
  volt less of class C gives the peak back. On a path that is unconditional anyway, less of it is free peak power.
- **A wire array's landing is not geometry**: it is left out of a solve's key (`EmStep.Geometry`), or stating it would have made every solved design old.

## A laminate module solved in 3D

- **One solve of the whole module, not blocks** (`ModuleEm.cs`, `ModuleEmStep.cs`). Cut into input and output at the dies, each half solved in 20 to 30 s, and put together the final stage read 0.7 to 0.8 dB more gain and up to
  0.9 points more efficiency than the module in one piece. The parts stand 0.1 mm apart, so what they couple is part of the design.
- **What makes it small enough**: the grounds under the first one and the vias between them are one solid block, open only where a line has the lower ground; nothing under the lowest ground is solved; the metal under a die with
  its bars is a block, and a ground via a square post of the same area. The bias lines run between two grounds, so they stay circuit models from their via on. 49 ports, 43 k elements, 92 s and 7.8 GB for the two meshes.
- **The error is of first order in the element at the metal's edge.** On 0.1 mm of dielectric, elements of 0.40, 0.25, 0.15 and 0.10 mm gave line capacitances of +7.0, +3.5, +1.1 and 0 % and inductances of -3.1, -1.5, -0.5 and
  0 %. Two solves at a ratio of 1.6 extrapolated to zero (the setup's `MeshExtrapolation`) give the loads of the 0.15 mm mesh within a VSWR of 1.02 at f0 and 1.15 at 2f0.
- **A strip of the top metal has to stand a little out of the block under a die.** Wholly inside it, the die had no face to stand on.
- **Every port has one return, straight below.** Vertical sheets from the top metal to the ground under it at the pins, and from a die's pad through the die to the metal it stands on. The device model has the pad's plate
  capacitance to the die's back already, and so has the solve, so the circuit takes it off once; the same for the strip under a chip between the middles of its lands.
- **The final alone uses the line-up's solve**: the port on the trunk of the splitter is its input, and the driver's ports are open. In the line-up that port is open.
- **A ground via that touches the edge a port ends on is no second conductor.** A pad and the post in it both touch the port's edge at the same place, and the port was refused; conductors that touch each other there count as one.
- **A ground level that is not drawn must not be marked as the ground in the solve's technology.** It then becomes a whole sheet, closes the openings under the wide lines, and the final read 6 dB low with nothing refused; the
  port on the splitter's trunk also lost its contact at 0 Hz. A block that stands for the grounds is drawn, and its openings with it.
- **Retuning moves the chips and the gate voltages, on the solve** (`ModuleRematch.cs`): both are outside the solve, so nothing is solved again. Its goal is what the design read on the circuit at the first rematch, kept in the state,
  for the final by itself and for the line-up: efficiency over the signal, peak power and gain, each in units of its limit, and the worst miss counts most (third power; with the fifth the same number of runs ended 0.4 points lower). With the generic goals of *Design module* it gave 5 dB of the
  line-up's gain away for efficiency.
- **The gain at the lowest level is a goal of its own.** Without it the search put the main gate 0.2 to 0.3 V nearer to pinch-off: 0.2 points of efficiency for 10 dB less small-signal gain, and an ACLR after DPD 5 dB worse.
- **Least squares alone stops short.** The parts trade against each other along a narrow curved valley; the steps ended 3 points of efficiency below what a covariance search (`CovarianceSearch`) then found from the same start. The
  order is least squares on the final, the search on the final, least squares on the final and the line-up together: the search needs no derivative and no good start, the last steps settle the driver in a few runs.
- **A generation of trials is one netlist.** Every value that differs is `if(trial==0,…)` and an outermost sweep runs over `trial`; the engine takes the points of an outer sweep side by side, each on its own elaboration. Twelve trials take
  five times one, to the same last digit.
- **The cells on the solved result get the laminate's technology, the solved cell gets the solve's.** Both once had one role, and *Place* stopped at the first cell on the result: its vias name layers the solve's technology has not.
- **A module far from tuned loses a few drive levels in harmonic balance**, and halving the drive step lost more. The search reads up to two lost levels of a sweep between their neighbours.
- **The module as it is drawn has a 3D view to look at and no setup in it** (`"ports3d": "none"`): its pins are under it and its dies hold transistors, so what is solved is the cell beside it.
- **Two solves of one geometry, quick and final** (`FinalEm.cs`). The final has the wire bonds as drawn, in a view of its own beside the placed one (`…_drawn.c3d`), so its result and record have a name of their own. Its
  key is the drawings with `BondWires` taken out of the view: another pick for the quick solve leaves the final valid, another line or wire does not. Whatever reads a solve asks `Solved`, which gives the final where it is valid.
- **What the final has beside the quick one is kept as a network in parallel** (`EmBlocks.Less`, the difference of the admittances), and put across the next quick solve of the package while Rematch tunes. It is good for longer or
  shorter loops only, so the ports and the count and diameter of every wire are its key. At 0 Hz it is nothing, since there both are a short.
- **Of a module, 20 one-mil wires as drawn against one ribbon an array**: 15 % more elements and 14 % more time, no more memory. The wires' inductance is 2 to 4 % lower, the gate to drain mutual inductance the same within 4 %, the
  loads at f0 within a VSWR of 1.11, and a tuned design read up to 0.9 points less efficiency and 0.14 dB more peak power. So a module starts with *As drawn*, and its retuning has to stand on that.
- **A drive sweep in even steps reads the efficiency over a signal low, and not equally low on two circuits.** The DC power is taken straight between drives, and at the bottom of a Doherty it bends: 10 to 13 even drives read 1 to 3 points
  under the placed bench's 32, 0.5 to 0.8 points more on the circuit than on its solve, which moves the goal of a rematch by as much. Fourteen drives, close where the signal is (0.05 to 0.4 by 0.05, then 0.5, 0.6, 0.75, 0.95, 1.25, 1.6), give the same within
  0.01 points. The solved bench runs as many harmonics as the solve has data for; one more is an extrapolation.
- **A solve of the whole module has the driver's places in it when the final is run alone.** Left open they ring, and an envelope run diverges there (a drain voltage of 1e24 V) while harmonic balance is fine. Each has 1 kΩ in the placed schematic now; the place of the
  interstage chip is on the final's input, where that would take 0.2 dB of gain, and stays open.
- **A tip is at most 100 characters**, and one that is longer keeps the whole plugin from loading.
- **Two versions of a design are two whole designs in one document** (`Versions.cs`). The page holds one, in the ordinary parameters and state, so no step had to learn of them; the other's own parameters and state wait in `state.versions.other`.
  The name to place under is one of a version's own parameters: a folder and every cell's prefix follow from it, and *New name* at Place works for either. Parameters are kept as they were sent, text included, so a value comes back as it was typed.
- **A solve's key has the cell names in it**, so a second version under another name would be solved again though its metal is the same. While it is on the page its drawings are read with the name of the version it was made from, and its
  first solves are copied to files of its own name, since the other's next solve writes over them.
- **What marks a version as to be tuned again is a list, setting by setting.** One hash over all of them would call every design out of date when the plugin gets a new setting. File paths count by their names, and values the Designer derives do not count.
- **A report of both is made from the two reports, not from the runs** (`ReportBoth.cs`). Each side's slides are built as for its own report and then set side by side, so no number can differ from it, and a new slide joins in without a rule of its own.
  Two slides pair by title, their items by place and kind, table rows by name. A column both agree on stands once. Three things would have been wrong quietly: the second build writes the same file names as the first, so each side's files are copied
  to names of their own; a Smith chart's reference is chosen from the loads it shows, so two charts are drawn as one only where the references agree; and two drawings are the same only if the cells placed in them are, so what is compared is their content with the version's name taken out.
- **A solve copied to another name takes its record with it.** The result alone gives every number, but how the wires were drawn, the mesh and the solver are in the `.cemr` and `problem.json` beside it: without them the report said the wire type was not recorded and
  held the stability back for a reason that did not exist. A second simulation on a solve already there is named as one in the history, not listed as a solve.
- **A sweep's points that did not converge are left out and counted**, on the slide and in the table's own cell. As NaN they had passed through an average as 0.0 %. The engine has already tried them again from their neighbours, and the report's run with finer steps. No sentence
  says which version to build unless all four numbers are there.
- **What a report lists as fitted is read from the placed cells, never from the page's settings.** *Design board* and *Rematch* move the capacitor at each gate inside the package (`board.x`); the page keeps the value typed. The slide listing the input match printed that one,
  4 pF where the drawing, the bench and every number had 9.2 pF. `EmStep.InputC` reads the cell, and the list of what differs between two versions now has the gate wires and capacitors too.
- **One way to read a value between two drives.** *Run 3D EM* went straight in dB between two efficiencies, the report by output amplitude between two DC powers. At a back-off efficiency peak, with 1.7 dB between points, that is 0.5 points: the same bench read 55.6 and 55.1 %. Both do the second now.
- **A run is kept under the netlist's text, so a version with another name lost its DPD.** `DesignOf` reads the text with the name the version was made from, as the keys of its solves do.
- **A report says what LVS found, and asks circuitRF for it.** The plugin has no reader of layouts, so the host answers `lvs` with the verb's own counts by kind. Without it a design with 11 opens read like one with none.
- **Two slides are merged item by item only where each item can be named.** Where the versions were run at other frequencies, texts without a heading were paired by place, and one version's DPD
  result stood under the other one's frequency. Uneven slides with such a text now stay two slides.
- **Rematch passes a view whose mesh, solver or sweep alone was set by hand** (`EmStep.OnlyMesh`). The mesh at metal decides the memory of a whole solve and has no setting on the page, so a small computer needs that edit. *Run 3D EM* keeps the sum of each view without
  those settings while it is as placed (`em3d.shapes`); anything else that differs refuses as before, a view never seen as placed too. *Place* writes the view again, with its first mesh.
- **An array's row number belongs to one table.** Drawing the gate wires again found a gate row of 2 wires under the least of 3 and wrote the 3 into the drain table at that row: *Tune on model* then worked on an output network with a third less series inductance, put the peaking gate 1.7 V deeper
  and ended 6 points low, with no word of it. `Networks.SetCount` finds the table by the array's name, and a gate row of 2 stays at 2: it carries little.
- **A cell run by itself needs the cells it calls.** The package's metal and the board's own cell were written out of the bench alone to pair their ports. A combiner drawn in the package calls the line cell between the dies, which only the whole bench defines: *Rematch*
  on one solve and *Tune parts* stopped at "Cell not found" for every design joined in the package. `EmBlocks.Uses` puts the definitions of what a text uses before it.

## A flanged design from New to a placed board by its buttons (2026-12-30)

- **The gate voltages come from the model.** The default ones belong to another device: on a model with a lower pinch-off they were class A, 167 mA/mm, and every button after that failed with a message about something else (no input match, no
  convergence). `ModelStep.Bias` sweeps the transfer curve before Extract and Tune (`Benches.Transfer`, `Benches.GateVoltages`). Idle is 1.5 % of the process's peak current and anything within a factor 6 of it is left alone, so a GaAs or a
  positive-gate device is judged by its own current; only voltages still at the default are replaced.
- **Input resonance.** Tune's own first capacitor is resonant 1.12 times above the band. With 24 and 50 mm of gate, harmonic balance did not converge from there; at 1.03 times the centre it did. A form factor's value can follow the band (`FormFactor.Above`).
- **A damper with R and no L or C was no damper.** 0 now means worked out, as sold values, resonant at the centre with the board's lines (`GateDamper.At`).
- **3D benches of an earlier design stay in the folder.** Place writes `_em` cells only while a solve of the present design stands, and deletes nothing. Benches left from before still simulate, with the old gate voltages and results: one gave 4.5 dB too much gain. Place now names them in a warning (`EmStep.Left3d`).
- **The damper's first line was shorter than its neighbour's land.** The land of the gate's 0805 reaches 0.45 mm along the line that starts at it, and the branch to the damper's inductor left 0.1 mm from the start: the land lay on the branch and bridged the line. The schematic's bench cannot see that; with the bridge put into it, one board lost up to 0.3 dB of peak power and 2.8 points. The line is now long enough for the land, 0.1 mm and the branch (`Lead` in `Board.cs`), and the line behind the resistor is shorter by the same.
- **Tune parts** is Rematch's search (`BoardStep.Polish`, `Wide`) on the package's models instead of its solve: `EmBlocks.Apart` puts the metal in a cell of its own, the same circuit, so `Resized` can turn its loops. Design board alone moves lines
  only and never looked at stability; it now reads μ of the whole board in class AB and C at its end.
- **The Scoreboard shows a solve, not the forecast before it.** Rematch leaves its figures in `board.model`, read on solved blocks moved to the new values. They stayed on the page after that design was solved itself, 1 dB of peak power too good on one; `BoardStep.Judge` now takes the solve.
- **Stop throws a button's answer away** in the application, so a long search keeps its best in the plugin and the next press takes it.

## A module's tuning on both models, and its DPD's rate

- **Design module** searches the final stage's chips with `CovarianceSearch` after its least squares. Least squares alone stops in the nearest valley: with the wires' landings in the model a second press changed nothing at all. The lines keep what least squares gave them.
- **Rematch on 3D** sweeps from drive 0.004, small signal, and holds how far the gain falls there (`Reads.Fall`). From 0.05 up (29 dBm of 49) a main gate nearer to pinch-off only shows as efficiency.
- **A line-up with its driver runs its DPD at twelve times the carrier** (`DpdBench.Finer`), the memory in samples doubled with it. At six, the regrowth of two stages one after the other reaches past the DPD's band and folds back as a flat floor, 3 dB of ACPR that
  no memory, zones, iterations or narrower carrier take off, since a narrower carrier's rate goes down with it. circuitRF's own DPD run names it (`DpdMetrics.HeldByRate`).
- **Design module asks half a decibel of one-tone peak over the signal's** (`ModuleStep.PeakOver`). DPD in three iterations does not reach the last tenths, where a decibel of drive gives a fifth of one of output: a line-up with 0.17 dB over its
  signal's peak was corrected to −52 dBc, and with 0.55 dB (its crest held lower) to −55. Each tenth costs about half a point of efficiency.
- **Design module moves the main's and the peaking gate voltage too**, within 0.2 and 0.4 V, and counts a fall of the gain to small signal beyond 3 dB: no chip changes that fall, only the main's gate does.
- **Tried and taken out: DPD learning that starts at the predistorter the power sweep predicts.** On a memoryless amplifier with a little memory added it is 6 dB ahead at the first iteration and equal at the third. On a two-stage module it was worse
  throughout (first iteration −30 against −40 dBc, third −49 against −52), although it drove the crest 0.4 dB higher. Why its first iteration is so far off was not settled.
- **The corners of a bent line are rounded, not its legs** (`Sheet.Path`): lengths are written to 0.1 µm, and a leg rounded by itself could end 0.1 µm short of its bend, which is an open in the layout and an error in LVS.
- **Design module moved the combiner and the output line without asking whether both can be drawn.** Each length was within its own range, and together the combiner line lay on the output capacitor's grounded land: right on equations, 14 dBm on 3D. A step now takes
  the lines as far as `Module.cs` can draw them (its notes on lengths), a line without the dip comes up lower where the capacitor needs it, and Place ends in an error where parts of different nets overlap.
- **Run DPD over the band keeps the frequencies that ran** when one is refused; that one stands in `missed` with its reason (`CircuitStep.DpdBand`).

## A shield cover leaves the band alone and can still make the amplifier unstable

The same 3.5 GHz leadless amplifier solved without a cover and under one at 3, 6 and 10 mm: peak within 0.1 dB, efficiency over the signal within
1.1 points, loads at the dies within VSWR 1.1 in the band. At 3 mm the space's resonance at 5.8 GHz raised S12 by 30 dB, and mu went to 0.70 with
the peaking gate in class C and 0.92 in class AB, from 5.68 to 5.82 GHz; at 6 and 10 mm mu there was 1.03, as without a cover. So a resonance
between the band and the second harmonic is marked *chips have gain* in the table and not left blank.

**The solved file has to have points enough for it.** The fit found the resonance from 21 solves, but it was written every 85 MHz, three times the
resonance's width: class AB read stable. The covered boards are written eight times finer (`Shield.FinerBy`); it costs no solve.
`Shield.Boards` takes its sweep from the covered board, not from the open sides.

**Review cannot see it**: it runs on equations, which know no cover. *Run 3D EM* with a cover ends with the stability of the whole amplifier on the
solves (`ShieldStep.Steady`), says where mu falls below 1, and keeps the sentence beside the solves for the page.

These are from two solves, the package and the boards under the cover, which leave out what the wires couple to the boards. The leadless amplifier in one
solve under 3 mm is 846,000 unknowns and about 16 GB, so that was not compared.

## Each die at its own temperature (2026-12-30)

- **One conduction model a kind of package, all in `src/PaDesign`, none of them a field solve.** Flange and leadless package share `FlangeThermal`'s series: under a leadless package the "flange" is the lead frame, the "solder" the pad's, and the "heat sink" the
  board under it with its plated holes' copper spread evenly, not wider than the pad (`Leadless`, `SinkSpreads`). A module's dies stand on rows of copper bars, which no series of plane layers has: `BarThermal` solves them in finite volumes on the drawing's own edges.
- **A bar's heat needs the heated strip's own size**: a finger's length by the die's active depth, from the model. An even heat over the die reads a tenth low.
- **The temperatures are variables of the bench** (`Tmain`, `Tpeak`, `Tdriver`), handed down to each die beside its self-heating switch, with defaults in every cell between, since a cell opened alone sees no variable of the bench. With all dies equal the text is
  the one of before, byte for byte, so no design placed before has to be placed again.
- **What a die is at does not change what is drawn.** The key of a drawing left the values of L, C, R and Q out and has to leave the temperatures out too (`DieTemperatures.Without`), or *Own heat* on a solved design fell back on equations, where a design
  tuned on 3D makes three times the heat: 327 °C, and the wrong answer looked settled.
- **A tuning is kept when only the temperatures change** (`TuneStep.Holds`), and Place says so. Dropped, the design fell back on its first guess and ran away to 600 °C.
- **The simulated heat is read at the frequency where a die gets the hottest.** The estimate before anything is simulated was up to 21 °C off for a main die.
- **A die past the model's temperature law is a warning, not an error**: an error stops Place and the buttons that would cool the die.
- **A setting an old file lacks takes the manifest's default**, so that is *Typed*, with 0 for the peaking and driver dies: as the main. The form factor sets *Own heat* in a new design.
- The heat is kept, not the temperature, so another heat sink, solder or coin needs no simulation.

## The floor plan of a die (2026-12-31)

- **Everything is laid out on the outlines and pins the part generators report** (`outline`), not on sizes worked out here, so a joint is where the metal is.
- **A net name on drawn metal breaks the rule check.** A part's own metal carries no net, so a named line touching it counts as another net at 0 um. The metal has a `Generated` tag instead
  (`placed:`), which the editor clears on a shape that is reshaped or copied.
- **An LVS error of the placed die is a warning on the page.** As an error it stopped the Place that would have mended it.
- **Shortest lines first.** Routed in the nets' order, a pad on the wrong side took its way round the die and the pads it shut in were the ones refused.
- **A pad read back from the layout is compared with where it was placed**, not with where the plan has it now: a pad follows its block, so it had always moved.

## Planar EM of a die by section (2026-12-31)

- **A section is taken from the placed layout, not from the design**, so what was changed by hand is in it. A line the design drew says its net; one drawn by hand has that of what it
  touches. It is cut at the transistor only.
- **Every capacitor and film resistor is a component port**, so a rematch moves them on the solved metal. `PaDie.Alone` and the drive-up bench take a solve in place of the blocks'
  models (`DieSpec.Solves`), and the tuner is the same one. The list of values the page keeps has to be asked without the solves: with them it is only the capacitors, and a rematch
  would drop every spiral and line back to its default.
- **A solve is told as stale by what was written**: the section's layout, its setup and its blocks' layouts. Placed again with another capacitor it is still used, and the page says
  *solved with other capacitors*, since the lines round it moved a little.
- **Each solve leaves a record beside its setup.** An action that is stopped or fails loses its answer, and with it several minutes of field solve.
- **Memory is asked before every solve, from the dry run's unknowns and the measured peak** (`DieEm.Peak`), not from the dry run's bytes, which are less than half of it. More than 0.6 of
  the computer's memory is refused.
- **The whole die is solved to the third harmonic.** Its mesh follows the highest frequency: 15,167 unknowns to the sixth, 10,425 to the third.
