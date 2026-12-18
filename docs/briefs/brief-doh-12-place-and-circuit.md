# DOH-12 — plugin or built-in, then phase 5: the circuit

**Status: Part A done 2026-12-18 (stays a plugin); Part B R1 (unpackaged and packaged, level 1, the packaged product wired into its own amplifier and bench), R2, R3 (platform and the plugin's run buttons; EM from a button not wired), R4, R5 done 2026-12-18 (DOH-12b, DOH-12c); taking a schematic value into the tool and EM from a button not done.** Series overview: `brief-doh-0-overview.md`. Needs DOH-11, and DOH-7's report for the
packaged case. §15 question 2 decides which model the examples run.

Read: `docs/design/doherty-designer.md` §9.1 (the hand-off), §11.2, §11.3, §12, D-8; `docs/design/plugins.md` §6.3 (placement), §7 (host
services); the optimizer (`src/Engine/Optimization`, `src/Ui/Optimization`).

## Part A. The decision

Before any code: measure the three conditions of §12 on what DOH-1 to DOH-11 built. Is dragging the drive or frequency cursor smooth
through the plugin boundary? Is the designer copying values by hand between the tool and the schematic? Have more than half of the plugin
features added been useful only to this tool? Write the answer and the numbers into §12 of the note. If built-in: move the library into
`src/Design` unchanged and replace only the shell, before Part B.

## Part B. The circuit

**R-doh12-1. Place** (§9.1): a cell for each block (main output, peaking output, combiner, splitter and input networks, bias), one for
the amplifier, and the test benches of §9.1. For a packaged product, the cells DOH-7 drew by hand, written by the tool: Package component,
dies on the flange, wire arrays, capacitors, in schematic, layout and 3D.

**R-doh12-2. X7 and Update Schematic** (D-8): change named parameters of a placed cell, giving the value expected there; a different value
found is a conflict, listed with both values, never overwritten. One undo step. Values changed by hand can be read back into the tool.
Keep in step is a switch, off by default.

**R-doh12-3. X5, runs from a button**: HB, envelope, loadpull, optimizer and EM, with progress and cancel, never from an update.

**R-doh12-4. HB maps** over band and drive, and the bias, split and phase map of §8.1, with the evaluator's answer laid over them (D-1).

**R-doh12-5. Optimizer setups** written for the placed circuit, with goals from the scoreboard.

## Gate

Checked once by hand. **Permanent tests, two**: Place then HB matches the evaluator on one design at one frequency; a hand change is listed as a conflict.

- A design placed and simulated with level-1 devices: HB matches the evaluator, as §11.3 requires, at every frequency of the band map.
- A hand change in the schematic, then Update Schematic: listed as a conflict, kept unless accepted; read back on request.
- DOH-7's packaged product written by Place passes `check` and `lvs` with no hand edits.

## Findings

**Part A, the decision: it stays a plugin** (written into the note's §12 with the table). Drag through the whole phase-1-to-4
plugin, frame protocol driven from a script with no host: first update 1977 ms (the heavy phase-2/3 cache), then 41 ms median,
42 ms worst over 30 updates for each of the drive and frequency sliders. DOH-1 measured the process hop at about 1 ms, so the
40 ms is the tool recomputing every step on each update, which a built-in tool pays too (a faster drag is the shell computing
only what the open step and the sliders need; not done). Copying by hand: Place writes 10 cells, 64 named values in 8 blocks,
and Update Schematic replaces copying. Features: 11 added to the platform, 1 (`package`) mainly this tool's. The library
still has no UI and no circuitRF reference.

**R1, Place** (unpackaged, level 1). `Placement.Cells` (`src/Doherty/Place.cs`) writes the cells as netlists, leaves first:
a device cell per device (SDD generator gm·W·softplus(vg)·tanh((vd−edge)/κ), Rin, Cgs, Cgd, Cds, Roff; a 30 mΩ harmonic short
resonant at the cell parameter F with its inductor blocked; the supply through a 10 µH choke with 1 mΩ so parallel dies are not a
loop of shorts at DC), an input block (the match elements), an output block (phase 4's device side as parts: Cds, shunt wires
with their Q resistance, Cshunt and the decoupling, series wires, Cmatch, lead with its C, pad C, bias line; then the path's
lines, a line's Q written as its TLIN loss), the combiner (common chain, then a DC block), a bias block (gate DC block and
choke), the amplifier (one device instance per die, D-9) and the drive-up bench (each gate's source and source resistance, gate
bias supplies, VDD with a probe, the termination; HB in a drive sweep inside a frequency sweep; Pout_W, Pdc_W, Eff). The
plugin's commit answers with those files and the state recording what it wrote (`p12`).

Platform, for any plugin (`plugins.md` §6.3): a staged `.cnl` with no `.csch` is **drawn** at placement by
`NetlistSchematic.Build` (`PlacedNetlist`): a block (one define named as the cell, nothing at the top) gets Pins, a box symbol and
its parameters in the `.ccell`; a circuit has its defined cells drawn as the workspace's instances. A netlist the drawing refuses
is placed alone, as before, and the `.cnl` is kept beside the drawing (an existing window-plugin test relies on that). **`placed`
may carry `state`**, taken into the document by the panel and by `plugin run --place`.

Three lessons from the gate, now in the writer: every block element must be tiny against the drain's 30 mΩ tank (a 1 µF block on
a shunt inductor detuned it and gave +7 %; blocks are now a millionth of the reactance they sit beside), the gate DC block must be
small against a sub-ohm source (a ten-thousandth), and a Q resistance written as `2*pi*f*Lser+Llead/100` lost its parentheses
(1.45 Ω in series, −42 % power) — it is `(…)` now.

**Gate (checked once, harness in the scratchpad):** a phase-4 design (B3 + B1, 48 V, 26 + 26 mm, shunt wires, quick search) with
the Input step's searched input, two dies per device, placed through `PluginPlacement.Place`, the bench's drawn schematic extracted
as Simulate does, HB at 5 frequencies × 10 drives against the evaluator on the same grid:

| f | Peak, HB / evaluator | η at 8 dB, HB / evaluator | worst \|ΔP\| | worst \|Δη\| |
|---|---|---|---|---|
| 1805 MHz | 571.9 / 573.9 W | 64.27 / 64.30 % | 0.42 % | 0.15 pt |
| 1896 MHz | 537.6 / 538.7 W | 65.43 / 65.43 % | 0.29 % | 0.10 pt |
| 1988 MHz | 538.4 / 539.0 W | 65.80 / 65.80 % | 0.17 % | 0.07 pt |
| 2079 MHz | 556.1 / 556.0 W | 65.91 / 65.92 % | 0.12 % | 0.07 pt |
| 2170 MHz | 522.4 / 521.6 W | 65.34 / 65.26 % | 0.28 % | 0.11 pt |

The same design matched as found (no input search): worst 0.22 % and 0.25 pt. **Met** (§11.3). The bench also runs headless as
placed: `circuitrf hb DH_driveup.csch` 50 HB points in 2.2 s. `check` of the bench: 0 errors, 0 warnings; of each block: 0 errors,
the one "no analysis" warning a block has.

**R2, X7 and Update Schematic.** Host call `cell` (`PlacedCellValues`, `plugins.md` §7): `read` returns a cell's VAR rows,
`update` changes those still holding the expected value, returns the rest as conflicts and keeps them, `force` overwrites; one
write after one restore point. In the plugin's 5 Circuit step: Place (commit), Update Schematic, Read back, the conflict table
(Cell, Value, Tool wrote, Schematic, Tool now), Keep schematic's (pins it: written becomes the schematic's value, shown as
pinned), Use tool's, and Keep in step (off by default; on, an update pushes changes when no conflict is open). Gate, through the
plugin process with the real host call (`plugin host`): placed → "Up to date"; Cshunt 100 → 120 pF → "Out of date: 6 values";
`Csh` of the peaking output block edited by hand to 150 pF; Update Schematic → "5 values updated; 1 changed by hand, kept", the row
Doherty_out_peak / Csh / 1E-10 / 150e-12 / 1.2E-10; Read back lists it again; the schematic keeps 150e-12. **Met.**

Found on the way: `plugin host --workspace` never reached the call — `CliEntry` takes every verb's `--workspace` first — so the
call now falls back to `CliEntry.HostWorkspace` (`src/Cli/Plugin.cs`).

**Tests, two** (`tests/Doherty.Tests/PlaceTests.cs`, 0.4 s each): §8.8's deck placed and run by HB matches the evaluator (187.29 W
against 187.20 W, 46.33 % against 46.31 %); a hand change is a conflict, kept, read back, and Use tool's overwrites it. Run: Doherty
.Tests 9/9, Firewall.Tests 83/83 (five host-call refusal sentences allowlisted, as the other host calls' are), Ui.Tests' four plugin
classes 35/35.

**UiSnapshot**, looked at: the 5 Circuit step with one conflict listed (cell name, Keep in step, the placed line with "assumed",
Place / Update Schematic / Read back, the table, Keep schematic's / Use tool's).

**R3, X5 (platform half).** `simulate` made inside an `action` (or by `plugin host`, which a person runs) may now run a
loadpull (`lp`/`lpp`) and an EM setup (`em` on a staged `.cem`/`.c3d`, `setup`, `dryRun`); from an update or a commit both
stay refused (`plugins.md` §7). Progress and Stop are the session's existing host-call progress and cancel. Checked by hand
through `plugin host`: the shipped loadpull example's netlist, 49 load points, answered with its staged `.npy` and cube
list; an EM dry run of a shipped phased-array `.cem` answered with the verb's report (nothing solved). The existing refusal
test (an update's call) still passes. Found on the way: `lp`/`lpp` take an analysis name, so the "first of its kind" check
now applies to `sparam`/`dc` only. Not done: the Doherty plugin's own buttons that stage a loadpull, an envelope run or an
EM setup (the stimulus, the setups and the progress readout).

**Assumed** (on screen where used): the splitter is not placed — each gate has its own source, as the evaluator drives it
(phase 4's splitter outputs are 50 Ω and the gates' source resistances are not; the transformers between them are not designed);
the harmonic short at each drain is ideal at level 1; §15 q2 unanswered, so Place writes level 1 (no nonlinear model placed).

**Not done, and why** (room): R1 for a packaged product (Package component, dies on the flange, wire arrays, capacitors through
`PackagePlacement.Place`, then `check` and `lvs` on DOH-7's product); the other five benches of §9.1; the splitter cell; taking a
schematic value into the tool's design (a kept value is pinned, not mapped back to a design input); "results know their age";
the plugin's run buttons (R3's other half), R4 (HB maps), R5 (optimizer setups).

## Findings, DOH-12b

**Packaged Place** (R1's second half). With a package chosen, the commit adds the packaged product as DOH-7 drew it by hand
(`PackagedPlacement.Cells`, `src/Doherty/PlacePackaged.cs`): a die cell per device (level 1, pads G and D, die edge and back
metal in the die technology), the Cmatch, Cshunt and decoupling capacitors as cells, the Package part, one bond-wire design
with an array per die and path (gate, series, shunt, Cshunt to decoupling, decoupling to the video lead), board lines to the
product's pins, and a `derive` asking circuitRF for the rest. The positions come from DOH-10b's `Networks.Parts` and the
`package` host call; the plugin holds no placement logic. Platform (`plugins.md` §6.3): `derive` runs after the write, in
`PlacedDerivation` (`src/Design/Plugins`), with the functions circuitRF's own commands use: `LayoutFromSchematic.Run` with
`place` (DOH-8b), the wires carried from the package's frame into the layout's and seated on the pads (`PlacedPackage.At`,
`PackageBonds.SeatAt`), `SchematicFromLayout.Run` to update the wire instance, and `C3dHierarchy.NewFromLayout` for the 3D
view. Anything it cannot do is a warning on the placement (GUI Messages, CLI diagnostics); the cell stays written.

Three platform fixes made it pass: `NetlistSchematic` now draws a `wBond` line whose design is inline (`Design=`) with the
design's own symbol pins (the netlist→schematic→netlist round trip of DOH-7's product gives back the identical line); a drawn
block's Pins are named `PIN1…` (an unnamed Pin gives the layout no pin); the drawn box symbol's pins carry the port names (else
`check` finds "symbol pins 1..6 vs layout pins IN_M…").

**Gate 3** (checked once; CER-780S-4-2, B3 + B1, two dies per device, a copy of the shipped package example as workspace):

| Step | Result |
|---|---|
| Commit | 17 cells (10 unpackaged, 3 per device packaged, the product), 2.8 s |
| Placement with derive | 1.7 s; `.csch`, `.cnl`, `.csym`, `.clay`, `.wBond`, `.c3d`; no notes |
| `check Doherty_pkg` | 0 errors, 1 warning (no analysis, as every placed block) |
| `lvs Doherty_pkg --recognize` | 0 errors, 1 warning: one piece of copper with no pin at the package centre (likely the flange; DOH-7 had board ground parts there) |
| 3D view | made from the layout: package, dies, wires (UiSnapshot looked at) |
| `em … .c3d --dry-run` | exit 0, 0.8 s, nothing refused; notes: wedge ends moved in z by up to 809 µm onto the 3D surfaces, and the package bodies' L and C to be set to 0 when solved |

**Met.** Two dies per device first gave 12 LVS errors (both dies on one pair of nets, one array across both): each die now has
its own nets and arrays. Feet first overhung the pads (71 warnings): they sit 50 µm in from the die edge now.

**The splitter placed.** With an Input step splitter, Place writes it as a cell (`{name}_split`: the Wilkinson or coupler, the
delay line, an ideal transformer from each port to the gate's source resistance, its values VAR rows) and the benches drive it
from one source at the splitter's impedance, its available power what gives the main its design EMF. Gate 1 again, same design
and grid, evaluator through `Splitter.Apply`:

| f | Peak, HB / evaluator | η at 8 dB, HB / evaluator | worst \|ΔP\| | worst \|Δη\| |
|---|---|---|---|---|
| 1805 MHz | 696.7 / 676.1 W | 64.48 / 63.89 % | 5.2 % | 0.96 pt |
| 1896 MHz | 609.7 / 603.2 W | 66.00 / 65.30 % | 3.7 % | 1.08 pt |
| 1988 MHz | 539.2 / 540.3 W | 65.78 / 65.79 % | 0.58 % | 0.12 pt |
| 2079 MHz | 577.8 / 578.6 W | 67.83 / 66.53 % | 6.2 % | 1.52 pt |
| 2170 MHz | 637.0 / 635.2 W | 46.36 / 53.19 % | 18.5 % | 6.96 pt |

**Not met away from the centre, and reported rather than tuned.** The evaluator drives each gate with the splitter's transfer
into matched ports; the circuit's gates load the splitter, and off centre their match is not the source resistance, so the
drive moves. With a lossless quarter-wave line in place of each ideal transformer (first try) it was 45 % and 32 points at
the band edges, so the transformer is the narrow part; the ideal one is assumed. The two-drive placement is unchanged and
still meets gate 1: 0.425 % and 0.15 pt worst (DOH-12 recorded 0.42 %; the WSProbes and their 10 µΩ add 0.0002 %).

**The other benches** (§9.1), each a cell around the amplifier: device check (each device's first die through its WSProbe: the
drain voltage, the current and the load at the current generator), map (HB at the centre over drive and the peaking gate bias
±0.4 V, and the peaking phase ±20° with two drives), stability (S-parameters, K and μ; a WSProbe at every die in the
amplifier), modulated (envelope with a 20 MHz NR source; through the splitter only, since one source drives it). All pass
`check` with 0 errors. Run headless on the gate design: device check 50 points; at 1988 MHz full drive the main's generator
sees 9.1 Ω per die; stability K min −0.21 and μ min 0.60 at 1.973 GHz (small-signal, the peaking device off: a reading for
the designer, not a verdict); modulated 99 W average, 32 % over 10 µs. **No NDF**: a level-1 die's SDD is user-written activity
and `PassiveParams` cannot reach into a sub-cell, nor a global through it, so NDF=yes is refused; the WSProbe margins print.
The envelope refused the amplifier first ("singular port impedance matrix"): parallel dies joined by nothing at all give
identical rows; 10 µΩ between each die and its probe fixes it (1 mΩ moved gate 1 by 0.03 %).

**The plugin's run buttons** (R3's tool half). 5 Circuit has Run and a Bench choice (Drive-up, Device check, Map, Stability,
Modulated): the bench of the design as Place would write it now, staged and run through `simulate` from the action, with the
action's progress and Stop; the result table (peak, η at peak and at back-off per frequency; the generator loads; K and μ
minima; the modulated average) is kept in the state as `run12`. Platform: `simulate` runs an envelope from a button
(`env`; refused from an update or a commit, as loadpull is). Each bench checked through the plugin process with the real host
call: 3 to 25 s. **EM from a button not wired**: the 3D view is written into the workspace at placement, and `simulate` reads
staged files only; the platform half (DOH-12) runs a staged `.c3d` dry run.

**Tests**: one case added to `PlaceTests` (the splitter placed, HB against the evaluator through it at one frequency; a broken
splitter cell would be silent). Doherty.Tests' PlaceTests 3/3; Ui.Tests' plugin classes 28/28; Firewall.Tests 83/83.

**UiSnapshot**, looked at: the 5 Circuit step with Run, Bench and a map result table; the packaged product's layout and 3D view.

**Assumed** (on screen where used): the die technology is the shipped GaAs one, the board lines 44 mil (RF) and 20 mil (video),
wires rise 0.3 mm over the higher foot, gate arrays as many wires as the series array, Cshunt to decoupling half the shunt count,
two to the video lead; the drain supply is not on the product's board; each splitter port reaches its gate through an ideal
transformer.

## Findings, DOH-12c

**The splitter gap closed: the gates load the splitter, and the evaluator now includes it.** `DohertyProblem.SourceReflection`
is the drive's source as the gates see it — the reflection matrix at the devices' source planes, each port referred to its
source resistance, coupling included. `Splitter.Apply` sets it from the splitter's outputs (their match and the isolation
between them; the ideal transformers carry power waves unchanged), and both solvers take it through one helper
(`InputSource.At`, `src/Doherty/Level1.cs`): the Thevenin source at the intrinsic gates as a matrix, `T` from each EMF and `Z`
with each chain and Rin, so each gate's drive depends on the other gate's reflection at every drive and frequency. Without
a splitter both matrices are diagonal and every earlier number is unchanged (Doherty.Tests 10/10 with the old values).
`Splitter.Apply(…, loaded: false)` keeps the old matched-port answer.

Gate 1 through the splitter, same design and grid as DOH-12b (B3 + B1, 48 V, 26 + 26 mm, two dies per device, the searched
input, Wilkinson + line), checked once:

| f | Peak, HB / evaluator | η at 8 dB, HB / evaluator | worst \|ΔP\| | worst \|Δη\| | worst \|ΔP\|, gates' loading left out |
|---|---|---|---|---|---|
| 1805 MHz | 696.8 / 694.9 W | 64.48 / 64.49 % | 0.28 % | 0.21 pt | 5.17 % |
| 1896 MHz | 609.9 / 611.4 W | 66.00 / 66.00 % | 0.30 % | 0.08 pt | 3.66 % |
| 1988 MHz | 539.4 / 540.0 W | 65.78 / 65.79 % | 0.17 % | 0.06 pt | 0.57 % |
| 2079 MHz | 577.9 / 578.4 W | 67.84 / 67.86 % | 0.17 % | 0.09 pt | 6.15 % |
| 2170 MHz | 637.2 / 636.2 W | 46.37 / 46.25 % | 0.16 % | 0.10 pt | 18.52 % |

**Met** (§11.3, ±1 %), the cause proved: the right-hand column is DOH-12b's table reproduced by leaving the loading out. Place
keeps the splitter as its default when the Input step designed one. The splitter's design itself (the line fit, the split) is
still made against matched ports; the input search could now include the loading.

**R4, HB maps** (Run, Drive-up or Map; never from an update). Each run reads HB's answer as a `Grid`
(`Grid.FromRuns`, so efficiency at a power, average efficiency, AM-AM and AM-PM are read by the evaluator's own rules, D-1)
and solves the evaluator for the same design on the same grid; table cells are "HB / ev", and two plot tabs lay them over
each other: **HB drive-up** (η against Pout at each band-map frequency) and **HB map** (average η against the peaking bias,
one curve per phase offset, at the design's split). The map bench now sweeps phase (±20°), **split** (0.8 to 1.2 of the
peaking EMF) and peaking bias (±0.4 V) over drive, 750 HB points; it always drives the gates from two sources, so with a
splitter the gates' side is its own cell (`{name}_core`) inside the amplifier. On the phase-4 B3 + B1 design (one die per
device, through the splitter): drive-up worst ΔP 0.21-0.59 % per frequency in 4.8 s; the map in 23.7 s (168 MB), design
point avg η 52.0 / 51.9 %, AM-AM 2.72 / 2.70 dB, AM-PM 30.2 / 30.5°, every one of the 75 points within 0.1 point of average
efficiency and 0.6° of AM-PM.

**R5, optimizer setup.** Place writes `{name}_opt`: two sources at the gates, HB at full drive and at the back-off drive
(the evaluator's, at the centre) over the band's edges and centre; `tune` lines for the peaking gate bias, split and phase
(opt=1: §9.1's first stage) and every L, C, line impedance and length of the output blocks and combiner at ±30 % (tune=1,
offered to the Optimizer for the second stage); goals from the scoreboard — peak power at full drive at least the target
less its tolerance, drain efficiency at the back-off at least the floor; `optimize algorithm=pattern maxevals=60 seed=1`.
Checked headless as placed: `check` 0 errors; `circuitrf opt` with maxevals=12: 13 evaluations in 2.7 s, best cost 3.0e-6
(Peak 501.1 W against 501.2, η 59.7 % against 60 %).

**Packaged product wired in.** `{name}_pkgamp` uses the product: each input and bias block to its gate pin, the rest of each
output path (`{name}_lines_main/peak`, the lines after the device side) from its drain pin to the combiner, the drain
supply through a choke onto the video lead (the drain pin when there is none), and the splitter when there is one;
`{name}_pkg_driveup` is the drive-up bench around it. `check`: product 0 errors (the one "no analysis"), packaged amplifier 0
errors, its bench 0 errors 0 warnings; `lvs Doherty_pkg --recognize`: 0 errors, the same one warning as DOH-12b. **Its HB
gives no power** (about 0 W, 29 W of DC at full drive): the gate swing at the die is 0.26 V for 1.57 V at the product's gate
pin, because the input match was designed to the bare gate and the gate lead, gate wires and the 44 mil board line on the RF
lead are not in it (nor the drain's board line in the output design). Wiring done; the input design to the packaged gate is
not (on screen: "input match to the bare gate (assumed)"). The dies inside the product take no F, so their harmonic short
stays at the centre across a band sweep.

**Tests**: `PlaceTests`' splitter case now runs 5 % below centre (1.9 GHz), where leaving the loading out reads 4.9 % low
(HB 17.939 W, evaluator 17.930 W, unloaded 17.05 W); both cases are held to §11.3's 1 %. Doherty.Tests 10/10, Firewall.Tests 83/83.

**UiSnapshot**, looked at: the 5 Circuit step with the map table (HB / ev), the HB drive-up and HB map tabs.

**Not done** (room): taking a schematic value into the tool (a kept value is still pinned); EM from the plugin's button
(`simulate` reads staged files only); the input design for the packaged gate; Run for the optimizer bench (it runs from
circuitRF's Optimizer or `circuitrf opt`).

## For DOH-13

- Place's cells are `Placement.Cells(PlaceSpec)`; a driver stage is another block before each input block, its values VAR rows.
- The bench drives each gate from its own source; a driver or a splitter in the circuit replaces those sources.
- Packaged Place, the benches, the run buttons, HB maps and the optimizer setup are done (DOH-12b, 12c); taking a schematic
  value into the tool remains.
- The packaged product is wired into `{name}_pkgamp` with its own drive-up bench (DOH-12c); the drain supply is a choke inside
  `{name}_pkgamp` onto the video lead, not on the product's board.
- An EM run from the plugin needs `simulate` to reach a placed cell's 3D view, or the plugin to stage one.
- The gates' loading of the splitter is in the evaluator (`SourceReflection`); a driver stage that drives both gates, or
  one that drives a splitter, sets the same field.
- The packaged amplifier needs an input design to the packaged gate (lead, wires, board line) before its HB means anything.
- The map and optimizer benches drive `{name}_core` from two sources; a driver goes in front of the splitter in `{name}`.
