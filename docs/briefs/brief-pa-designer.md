# PA Designer: one plugin for single-path and Doherty amplifiers

**Status: built, parts A to G; what was found is at the end.** It started when the Doherty Designer's 3D EM work (retuning on 3D, wires as drawn, the report's choice of
equations or 3D, the shield cover) was finished and committed: this brief renames and edits the same files.

Read: `docs/design/doherty-designer.md` §1 to §4, §7, §8.5 (the driver stage: already a class AB device with its own load and input
match) and §12; `docs/user/src/reference/writing-plugins.md` (the panel's rules); `src/Doherty/RESOLVED.md`.

## Why

The Doherty Designer takes an amplifier from a specification to a placed, simulated, 3D-solved and linearized circuit, but only a
Doherty. A classic single-path class AB amplifier needs the same device models, load targets, matching, packages, bond wires, laminate,
boards, 3D EM, thermal checks, DPD, stability checks and report, and nothing in circuitRF takes one through that flow.

A second plugin would need the same library, the same steps and every later fix twice. Whether a target needs a Doherty at all is also
often not known at the start: one tool can answer it with both on the same axes.

## Decisions

- **PA-1. One plugin, renamed PA Designer.** The first choice in *Target* is **Amplifier**: *Single path* or *Doherty*.
- **PA-2. What does not apply is absent, not greyed.** A single-path design shows no step, setting, table row, plot, column, message or
  report slide about a peaking device, splitter, combiner or load modulation.
- **PA-3. A single path is not a Doherty with the peaking side switched off.** The number of paths is a property of the design, read by
  every step. No zero-width device, no dummy network, no "main" in the names of a design that has one path.
- **PA-4. A clean rename.** The plugin has not been released, so nothing reads the old id or the old file type.
- **PA-5. A Doherty design is unchanged by all of this.** Same inputs, same numbers, same placed files apart from names.
- **PA-6. The placed schematic gives the report's numbers.** Running it with nothing but circuitRF's own components (bond wires: wBond)
  returns what the plugin and its report say. A correction belongs in the component or in a visible part of the schematic, never in the
  plugin alone. The report names the bench of each result and says what it holds beyond those components, a 3D EM block for example.

## The names

| Now | Becomes |
|---|---|
| Doherty Designer | PA Designer |
| `circuitrf.doherty-designer` | `circuitrf.pa-designer` |
| `.cdoherty`, "Doherty design" | `.cpa`, "PA design" |
| `src/Doherty`, `src/DohertyPlugin`, `tests/Doherty.Tests` | `src/PaDesign`, `src/PaDesignerPlugin`, `tests/PaDesign.Tests`, namespaces to match |
| `docs/user/src/reference/doherty-designer.md` | `docs/user/src/reference/pa-designer.md`, with a section for each amplifier type |
| `docs/design/doherty-designer.md` | Keeps its name and subject; its §1 points to this brief and to a new `docs/design/pa-designer.md` |

`.cpa` is used by nothing in the repository today; check once more before starting, the registered document types included. Types that
describe a Doherty (`TwoWay`, `ThreeWay`, `Splitter`, `PackageCombiner`, the combining node) keep their names. Types that do not
(`DohertyProblem`, `DohertyBoard`, `DohertyJson`) lose the word. Files under `docs/briefs` are a record and are not edited.

The plugin's summary and the user page's keywords keep "Doherty", so a search for it still finds the tool.

## What each step does

| Step | Doherty | Single path |
|---|---|---|
| Target | As now | The same, less the output back-off as a design choice: the signal's peak-to-average ratio gives the average |
| Form Factor, Pinout | As now | The same; packages with one gate and one drain lead become the first choice (R-pa-7) |
| Process, Power Ledger, Die Planner | As now | No class-C step, no split of the periphery; one row per stage |
| Architecture | As now | Replaced by **Load and Class** (R-pa-3) |
| Candidates | As now | The same: compares class, load, periphery, supply |
| Driver | As now | The same, feeding one input match and no splitter |
| Device Effects, Model and Level 2 | As now | One device row |
| Output Matching, Dies and Stability | As now | One chain, from the die to 50 Ω; parallel dies and the odd mode as now |
| Doherty Friendly | As now | Absent |
| Output Assembly | As now | One output network, one shunt network, one bias feed and baseband network |
| Input | As now | One input match, gate stabilisation and bias; no splitter, no phase between paths |
| Module, Circuit, 3D EM, shield | As now | The same steps with one path |
| Load-pull (new, R-pa-13) | Main, peaking, or the whole amplifier at its connector | The path at any of the three planes |
| Review, Linearized, report | As now | Their own list of checks, plots and slides (R-pa-8) |

## What to build

**R-pa-1. The rename**, alone and first, as one mechanical change with no change in behaviour. It covers the projects, the solution, the
Firewall test's lists, the examples' documents and READMEs, `examples.json`, the user pages and their links, and the tools and MCP text
that name the plugin. Existing `.cdoherty` files are changed by a throwaway script (the extension and the `plugin` field); the product
gets no converter.

**R-pa-2. Paths as a property of the design.** One description of the paths (role, label for people, suffix for cell names, device,
bias) that the steps, the placement and the report loop over. A Doherty has *main* and *peaking*, a single path has one, called by its
stage (*final*). It replaces the places that assume two: the paired inputs (`mainVgs`/`peakVgs`, `mainMm`/`peakMm`, `biasMain`/`biasPeak`
and the like), the `[0]`/`[1]` indexing, the `_main`/`_peak` cell names and the text. The evaluator already solves any number of devices
and stays as it is. Count at the time of writing, lines that name the peaking side: `ReportStep` 110, `Networks` 79, `BoardStep` 65,
`Inputs` 30, `InputStep` 29, `Views` 28, `ReviewStep` and `Input` 26 each.

**R-pa-3. Load and Class**, the step that replaces Architecture:

- **Bias**: quiescent current, mA/mm or percent of maximum current, with the conduction angle it gives. Default deep class AB.
- **Load**: one slider from *power* to *efficiency*, on the load-pull contours when the device has a model and on the level-1 device
  before that. The driver stage has this already (`DriverStage.Contours`, `Between`): the same function, not a second one.
- **Compression** at the specified peak, and the periphery that follows.
- **Second harmonic**: the phase of the drain's 2f0 termination, with the loss of efficiency across the band where it is not held
  (`DrainHarmonics`). Third harmonic: shown, not designed.
- **Efficiency against output power**, with the average over the signal marked, and **a Doherty of the same peak power drawn beside it**
  from the ideal two-way family. This is the plot that says whether to change the type.

**R-pa-4. Output network for one path**: from the chosen load to 50 Ω, in the package (shunt wires, capacitors), on the board, on the
laminate or on the die, through the existing segments, locks and search. The goals change: power, efficiency at the peak and over the
signal, and gain, each at its worst in the band. The load at f0 and at 2f0 is judged as a VSWR to its target.

**R-pa-5. Input network for one path**: match, gate resistors and traps, source 2f0, bias. AM-AM and AM-PM are goals here, since no
second path is there to shape them. **Bias sweep**: gain against drive at several quiescent currents, and the third-order products,
from harmonic balance on the placed bench; it is how the bias of a class AB amplifier is chosen.

**R-pa-6. Stability for one path**: the existing checks and probe planes, with the bias states *as set*, *pinched off* and *raised
quiescent* in place of the peaking device's class C, class AB and off. The odd mode between parallel dies stays.

**R-pa-7. Placement**: schematics, benches, layout and 3D view for one path in each form factor (flange package, leadless package,
laminate module, MMIC). A package with four or six leads may still be used with its leads joined on the board; that is a choice and is
labelled. The 3D EM step works as in a Doherty: one solve of the whole
design by default, divided only as a fallback for little memory, quick and final, retuning on the result.

**R-pa-8. Review, scoreboard and report** per type. A single path's slides: target, load and class, load line, output and input
networks, power and efficiency over the band and over drive, load-pull with the load marked, gain and phase against drive, stability,
temperatures, 3D EM, linearized results. Titles and file names say which type of amplifier it is.

**R-pa-9. Elements that depend on a choice (plugin contract, next version).** A panel's layout is fixed in its manifest, and an element
can only be greyed. Add to a step, group, tab, column and widget: `"for": {"<choice parameter>": ["<value>", …]}`, shown only while that
parameter has one of those values. It answers only to a choice marked as the document's type, which is not driven by a reply, so the
rule that controls never shift while someone works still holds. A plugin that does not use it is unchanged. Headless runs and
`plugin run --set` refuse a parameter that does not belong to the design's type, by name.

**R-pa-10. Changing the type** of a design keeps what both types share (target, form factor, process, driver, models, laminate and board
settings, EM settings) and starts the rest from the type's defaults. It says so in one line before it does it, is one step of Undo, and
touches no placed cell until Place.

**R-pa-11. New.** *New* opens on a short choice of type; `plugin run circuitrf.pa-designer --set "amplifier=Single path"` is the same
headless.

**R-pa-12. Docs and one example.** The user page is reordered around the two types. One example, *Class AB Packaged*: one device in a
flange package on a board, with the GaN model that ships. No other new example.

**R-pa-13. Load-pull**, for both amplifier types: a step of its own after *Circuit*, off until **Load-pull** is ticked. It places the
benches, runs them from a button, and adds its slides to the report.

| Setting | Choices | Default |
|---|---|---|
| Device | *Main*, *Peaking*, both; the one path of a single-path design; the driver where there is one | Main |
| Plane | **Die** (the drain pads), **Package** (the output lead, wires and in-package parts included), **Connector** (50 Ω on the board). One or more | Package |
| Grid, for each plane | **Smith**: a grid even in reflection, round a centre. **Impedance**: a rectangle of R and X, Ω, with its steps | Die: Impedance. Package: Impedance. Connector: Smith at 50 Ω |
| Plot, for each plane | **Smith** (its reference impedance shown) or **Impedance** (R across, X up, Ω) | As its grid |
| Bias | *As designed*, or a gate voltage; a peaking device also *class AB* | As designed |
| Frequencies | The band's edges and centre, or a list | Band's centre |
| Compression | 1, 2 or 3 dB, or any value | 3 dB |
| Harmonic loads | *As the design presents them*, 50 Ω, or typed for 2f0 and 3f0 | As the design presents them |
| Source | *The design's input match*, or matched to the device at a stated back-off | The design's |
| Package | Equations or 3D EM, as the design was last solved | As the report |

- **The analyses are circuitRF's**: the pursuit finds the loads for most power (MXP) and most efficiency (MXE) at constant compression
  and samples around them. The plugin writes no search of its own. It draws power, efficiency and gain contours, AM-PM and input
  impedance at each optimum, on a chart whose reference impedance suits the device and is printed on it.
- **The design is drawn on the contours**: the load the finished amplifier presents at that plane, at peak and at back-off, over the
  band, and the loss against MXP and MXE in dB and points. In a Doherty the main's load moves with drive: its path is drawn, since a
  load-pull with one fixed load does not show it. Two impedances are compared as the VSWR between them.
- **Each plane has its own grid and its own plot.** They are a small table on the page, one row a plane: ticked, grid, plot, reference
  impedance or R and X range. The die can be on a Smith chart and the amplifier on an impedance plot, in one report. Grid and plot are
  separate settings, since a Smith grid can be looked at in ohms and the other way round. Changing the plot redraws; only a changed grid is
  a new run. The Data Display draws both already (its loadpull plot's Substrate); what the generated grid lacks for a rectangle in R and
  X is added to circuitRF's grid file or directive, not to the plugin alone. A point with R of 0 or less is left out of a rectangle
  and counted on the page. Ranges are filled in from the pursuit's MXP and MXE and can be typed.
- **What is pulled at each plane.** Die and Package: one device alone, the other one removed and the plane open to the tuner. Connector:
  the whole amplifier, both devices of a Doherty working, which is a map of load mismatch and is titled so. A Doherty's single path has
  no 50 Ω connector of its own.
- **Planes are separate runs.** Between two planes the fundamental can be moved by calculation, but the harmonic loads belong to one
  plane; moved contours are not offered as if they were simulated ones. The page gives the time before it starts, from the number of
  planes, frequencies and devices.
- **Direction and plane are written on each picture**: the load the device sees, looking away from the die, at the drain pads, at the
  package lead's end on the board, or at the connector.
- **One schematic for each**, named for device and plane, placed like the other benches: running it gives the report's contours (PA-6).
  Results also go to a load-pull file, for other tools.
- **Measured data**: a load-pull file already read into the design is drawn over the simulated contours when its stated plane, frequency
  and bias are the same; otherwise the page says which of them differs.

**Not in it**: source-pull contours, harmonic load-pull, load-pull with a modulated signal, active or pulsed set-ups. The placed bench
can be changed to run them.

**R-pa-14. Two tuned versions of one design.** The Doherty Designer keeps a design tuned on equations and the same design tuned on 3D EM side
by side, each complete in a folder of its own (`<name>` and `<name>_3D`), with a **Version** choice on the page. A single path has the same: its tuned
values (chip parts, wire loops, lines, gate voltage) belong to a version, everything else is shared. The load-pull benches (R-pa-13) are
placed for the version in hand. Nothing here is new for a Doherty; it is carried over, not rebuilt.

## Order and gates

Each part leaves the plugin working. A gate is checked once and its numbers are written in this brief's Findings.

| Part | Delivers | Gate |
|---|---|---|
| A | R-pa-1 | The three Doherty examples open, place and simulate; results and placed files equal to before, apart from names |
| B | R-pa-2, R-pa-9 | The same equality again, for a flange package, a leadless package, a module and an MMIC. Nothing new is visible |
| C | R-pa-3 to R-pa-5, R-pa-10, R-pa-11 | A single-path design from target to networks on the evaluator. Ideal class B: 78.5 % at the peak and falling with the square root of power. Then its level-1 answer against harmonic balance on one case |
| D | R-pa-6, R-pa-7 | Placed in each form factor: LVS clean, design checks clean (the bonding tool's room included), harmonic balance against the evaluator as close as a Doherty's |
| E | 3D EM and shield for one path | One flange package and one leadless package, solved and retuned on 3D; numbers with wires as drawn |
| F | R-pa-8, R-pa-12, DPD | The report of both designs read; DPD on both; the example opened from the menu and simulated |
| G | R-pa-13 | On one flange package: MXP and MXE at the die against the level-1 loads; at the package with the harmonics held, the same power as the die plane's run less the loss between them, at a load found by moving the fundamental (VSWR 1.05 or better); at the connector 50 Ω gives the drive-up's numbers. The placed bench repeats the report |

Stop after B if a Doherty's results differ and the cause is not found: nothing is built on a changed baseline.

**Tests.** The existing Doherty tests are the guard for A and B and are renamed, not multiplied. New permanent tests, five at most: a
single path's ideal class B numbers; a placed single-path cell with one path's cells and no other; `for` in the manifest (shown, absent,
refused headless); changing the type and undoing it; a load-pull bench whose plane
and removed device are right. Panels, plots and slides are looked at with `tools/UiSnapshot`, for both types.

**Memory.** One field solve at a time, watched, at most 9.5 GB on a 16 GB machine.

## Risks

- **Doherty leftovers in a single-path design** (a label, a message, an empty column). Checked by searching everything a single-path
  design produces, on screen, in files and in the report, for *Doherty*, *main*, *peaking*, *splitter* and *combiner*. The one allowed
  hit is the comparison curve of R-pa-3.
- **Two code paths that drift.** A step that needs `if (single)` in more than one place takes the path description of R-pa-2 instead.
- **Baseband.** One device carries the whole signal current, so the drain's video impedance matters more than in a Doherty's main:
  the baseband network's targets are set again for one path, not copied.
- **Heat.** At the same average power a class AB die runs hotter. The existing die, wire, solder and trace limits apply and may set the
  periphery; the ledger says which limit did.

## Not in this brief

Push-pull and balanced amplifiers, load-modulated balanced amplifiers, outphasing, envelope tracking, class E and other switched modes,
class F design beyond the 2f0 phase, distributed amplifiers. The type list and R-pa-2 leave room for them.

## Open questions

| # | Question | Until answered |
|---|---|---|
| 1 | Default bias of a new single-path design | The driver stage's class AB value |
| 2 | What sets the periphery first: peak power at a stated compression, or efficiency at average power | Peak power at P3dB, as in a Doherty |
| 3 | Is the name of one path's device *final*, also with no driver | *final* |
| 4 | Do four-lead packages with joined leads belong in the first version | Yes, as a labelled choice; dropped if part D runs long |

## Findings

**A, the rename.** Eleven designs (the three examples, four measured designs and one new design in each form factor) were computed, had
their inputs designed and were placed before and after: 3,176 files, none different but for the names. Existing `.cdoherty` files are renamed
to `.cpa` and their `plugin` field changed; nothing else in them changes.

**B, paths and `for`.** The same eleven designs again, no file different. A parameter or a readout may carry `for` too, and is then left out of the
document and of a headless reply, not only of the panel. One parameter may be placed once for each type.

**C, one path to a designed input.**

| Checked | Result |
|---|---|
| Ideal class B, no knee | 78.5 % at the peak; 55.6, 39.4 and 24.8 % at 3, 6 and 10 dB below it, the square root of the power |
| 48 V GaN at 3 dB compression | most power at Ropt, 10 W/mm and 64 %; most efficiency at 3.35 × Ropt, 4 W/mm and 66 %; between them (0.7) 1.39 × Ropt, 8.2 W/mm and 63 % |
| 30 W average, 8 dB PAPR, 2.11 to 2.17 GHz | 29 mm, 196 W and 60 % at the peak, 24.8 % at average power (an ideal Doherty beside it: 55 %) |
| Harmonic balance against the equations, drive-up | 0.5 to 1.0 % in power at every drive, efficiency within 0.3 points |
| The same with a driver | 0.7 to 0.8 % in power, the driver's load within VSWR 1.01 |
| Bias sweep | quiescent 0.4 to 2.7 A: gain 20.3 to 22.4 dB, third-order products at average power -65 to -29 dBc |

- A single path's driver is often far larger than it needs, so it works over a few steps of its own drive. Interpolating its power between those
  steps read 6 % off, 20 dB below the peak; the square root of the power is interpolated instead, for one path only, so a Doherty's numbers stay.
- A step list laid its rows out as they scrolled into view, which showed again a step hidden for the type. All rows are laid out now.
- A two-tone run's upper third-order product is tagged `(1,-2)`; the user page on simulations said otherwise.
- **Left as it is, being a Doherty's:** its driver's contours are read 1 dB below small-signal gain. With a class AB bias of 5 % the level-1 gain falls
  by that much almost at once, so at Ropt they are read near 3 % of the rated power. A single path reads its own contours at a chosen compression.

**D, stability and placement.** One path placed in each form factor. The eleven Doherty designs again after it: no file different.

| Form | Checked | Result |
|---|---|---|
| Flange package, 30 W average | Board trim, 162 runs | drain VSWR 1.00, gate 2.81 / 1.32 / 1.90; 53.0 dBm of 52.8 asked, 25.3 % at average power |
| Leadless package, 3 W | Board trim, 224 runs | drain 1.01, gate 1.36 / 1.03 / 1.39; 44.4 dBm of 44.0, 33.3 %. The input side of the board is 41 mm long where 25 are asked, which the page says |
| Laminate module, 1 W at 28 V | Design module, 149 s | final stage alone 38.0 to 38.5 dBm, 50 to 60 % at the peak, 15 dB; with its driver 30 dB |
| MMIC | Drive-up, harmonic balance against the equations | peak power equal to the watt, efficiency within 0.3 points, 1.4 to 1.8 % in power at every drive |
| All | LVS, design checks | no error in a board, package or module; what LVS lists is inside the drawn die and chip cells, as for a Doherty. Design checks: 0 errors; the bonding tool's room is clean in the leadless package and the module, and gives 10 warnings in the flange package (12 in a Doherty's) |

- Against the equations the packaged benches agree before the board is trimmed (peak within 1 W, efficiency within 0.5 points) and no longer after it, since the equations
  do not hold the trimmed board. A Doherty's do the same (548 W by harmonic balance beside 62 W).
- **Packages with four or six leads are not taken for one path.** Joining leads on the board needs a junction no board cell draws; a warning names the packages to pick.
- *Tune on model* does not move the load, so it leaves the peak up to 3 dB above the plan on a device the heat made wider; *Design board* moves it.
- The input network of a wide single device is the hard part: its reflection is near 1 and turns fast. The board's search starts from three run lengths and may go to
  2.6 times the limit; the shortest one whose worst VSWR is within a tenth of the best is taken. An input resonance typed above the band and some gate resistance do more than any search.
- The module's output parts start from the load chosen in *Load and Class*, by closed forms, and no longer from fixed values: what it falls short by after tuning went from 318 to 143.
- A 2.5 W average class AB die on a laminate reaches 318 °C, far past its model's data. The page says so; 1 W at 28 V stands at 157 °C.
- Found on the way and mended for a Doherty too: the *Packaged* bench's drive list did not run; a die cell was not told its temperature when a driver had another one; the report failed
  on a package with an air cavity, whose lid it now takes off instead of a mould compound; *Design module* keeps the tuned final stage when the line-up does not simulate.

**G, load-pull.** On a 10 W average flange-packaged design with its board not yet trimmed, at 2140 MHz and 3 dB compression. The whole step, three planes, took 466 s.

| Checked | Result |
|---|---|
| Search against the grid | package: 52.4 dBm and 72.4 % found, 52.4 and 71.7 % at the best grid point; die: 51.9 dBm and 73.5 % found, 51.8 and 72.6 % |
| Die against the level-1 loads | most power 5.1 + j2.5 Ω against 3.6 + j1.4 (VSWR 1.5); most efficiency 3.6 + j8.8 against 5.3 + j6.7 (VSWR 1.8) |
| Die against package | the die's two best loads moved through wires and package lose 0.38 to 0.39 dB. Below compression the package's power is the die's less that loss within 0.05 dB; at 3 dB, at the same supply current, within 0.18 dB at the load of most power and 0.31 dB at that of most efficiency |
| Connector at 50 Ω against the drive-up | 48.5 dBm, 60.0 %, 8.9 dB on both |
| The placed bench | the same load-pull file, digit for digit, at the die and the package; at the connector the same but for steps that did not converge. Doherty, main in its package: the same |

- **The planes compress differently.** Gate and drain wires couple in the package and not at the bare pads, so 3 dB of compression falls in another state. Planes are compared at the same supply current, and the page says so.
- **The pursuit needed a place to start.** From 50 Ω, far outside the contours of a device of a few ohms, it stopped 3 dB short of the most power. It has a new key, `Zstart`, and the plugin gives it the design's own load.
- **The grid is written in the directive**: `Grid="rect(R=0.5:0.5:4.5,X=2:1:11,Also=1.8+j*8.1)"` or `smith(...)`, for any loadpull. `Also` adds single loads; the best ones and the design's are solved, not read between points.
- A search with half the time samples gives the same loads (0.003 dB, 0.04 points) in half the time. Fewer harmonics does not: 3 instead of 5 moved the power by 1.1 dB.
- A device in class C has no small-signal phase, so its AM-PM is left empty.
- Found on the way: a run verb given a bare `.csch` name from its own folder failed. It resolves the name first now.

**E, 3D EM and shield for one path.** Wires as drawn, *Split* into package, input board and output board, up to five harmonics; one solve at a time.

Flange package, 10 W average, 2.11 to 2.17 GHz, worst of the band:

| | η at average power | Peak | Gain at average power | Drain load at f0, 3D against circuit |
|---|---|---|---|---|
| Circuit, before | 25.1 % | 48.8 dBm | 10.5 dB | |
| 3D, first solve | 20.0 % | 49.4 dBm | 5.7 dB | VSWR 1.66 |
| 3D, retuned once and solved again | 18.2 % | 49.6 dBm | 9.0 dB | 1.72 |
| 3D, retuned twice and solved again | 20.2 % | 49.6 dBm | 9.9 dB | 1.55 |

Leadless package, 4 W average, the same band; the last column is the same board under a 6 mm shield:

| | Circuit | 3D, first solve | Promised by the retune | 3D, solved again | Under the shield |
|---|---|---|---|---|---|
| η at average power | 26.8 % | 40.3 % | 26.2 % | 25.9 % | 25.7 % |
| Peak | 44.5 dBm | 42.0 dBm | 45.4 dBm | 45.3 dBm | 45.3 dBm |
| Gain at average power | 14.3 dB | 8.9 dB | 12.9 dB | 12.8 dB | 12.6 dB |

- The leadless design's load was off by a VSWR of 2.46 on the first solve. Its connections are right: the package has 0.26 nH more in 3D than in its models and the board 0.19 nH, beside a load of 6.5 + j18 Ω at the die's pad.
- Its stability had two causes that need two remedies: below 0.4 GHz the resistor behind the gate's feed line (2 Ω, now 10 Ω), in the band the added gate resistance. The message named only the second; it names the feed's when the frequency is far below the band.
- Under the shield the amplifier is stable from 10 MHz to twice the band, in its three bias states. Both boards are then one solve: 58,181 tetrahedra and 8.7 GB for the leadless board, with *Edge refinement* raised from 0.088 to 0.115 to stay under 9.5 GB.
  The flange board, half as large again, needs about 14 GB and was stopped. *Check resonances* worked on both; the flange board's cover adds 3.36 and 4.44 GHz.
- The flange design's second retune promised 20.6 %, 49.2 dBm and 9.1 dB, so what it says before a solve holds within half a point and half a dB. The first promised 21.5 % and gave 18.2, so a retune is a forecast until it is solved, and a second round can be needed.
- What a retune wins on one path is the gain, 4 dB here. The efficiency stays 5 points under the circuit's, because each output line trades one edge of the band for the
  other: 1 % more of the last one gives 0.5 points at 2110 MHz and takes 0.9 at 2170 MHz. A wider match needs another network, not another value.
- One solve of the whole board came to 159,491 tetrahedra and some 20 GB, over the limit of a 16 GB machine; *Split* takes 5.1 GB and 2 minutes. A retune takes 14 to 17 minutes.
- **The mesher gives up on some meshes** ("inconsistent mesh") where drawn wires stand close together, at one *Mesh at* and not at the next: 3 GHz failed and 3.2 went through, and after the retune 3.2 failed and 3.4 went through. The message
  says to change *Mesh at* a little. The other 3D algorithm is no way out: it crashes on such models.
- *Run 3D EM* stopped with an error after a good solve, for a Doherty too: it set two parameters from one value. Mended.

**F, reports, DPD and the example.**

| Checked | Result |
|---|---|
| Report of a single path, flange package, both models | 53 slides, read through. The only "Doherty" in it is the comparison beside *Load and Class*. Title "deep class AB design review"; slides for load and class, load line, networks, power and efficiency over band and drive, load-pull with the design's load marked, stability, temperatures, 3D EM, DPD |
| DPD of the same, 3D EM, 2140 MHz, NR 20 MHz | 40.1 dBm, 25.0 % drain efficiency, ACLR -28.2 to -51.4 dBc, EVM 7.9 to 3.8 %, one iteration, 14 minutes. The efficiency from the one-tone sweep, weighted over the signal, was 24.2 % |
| Load-pull on 3D EM, at the package | most power 51.3 dBm at 38 + j4 Ω, most efficiency 69.8 % at 19 + j27; the design at 18 + j18 is 1.6 dB and 4.4 points short of them |
| Example *Class AB Packaged* | made as the menu makes it: 102 files, design check 0 errors, and its bench gives the README's numbers (25.1 to 28.8 % at 10 W, 47.9 to 48.3 dBm at 3 dB compression) in 24 s |

- **A finished Doherty reports as before.** The leadless Doherty with its combiner inside, on both models: 64 slides, not one line of text different from the report made before this brief. Its DPD run again at the centre, 3500 MHz: 58.4 % and
  -60.5 dBc, the same as then. The eleven Doherty designs were placed once more at the end: no file different; the page has two new readouts for load-pull.
- **A loadline's plot is scaled to the loadline**, and to its IV curves up to the supply with room above. A model that breaks down at high voltage put the axis at 40 A/mm, where a loadline under 1 A/mm is a flat line. The curves still run into breakdown, past the plot's top. A finished Doherty's slide, whose model has no breakdown there, is the same picture as before.
- **The report failed on any copied workspace**, an example's included: the slide of the board's trace temperatures looked for the lines' generated cells on disk, which a copy does not have. Mended in `render --heat`; the picture of a placed board is the same file as before.
- DPD at the *Band* is three runs. On this design, on 3D EM, the first took over half an hour and one at the *Centre* 14 minutes, so *Centre* is the one to press while a design still changes.
- Found reading it, and mended: two board lines were named *Combiner* and *Drain supply, peaking* (in a Doherty the main's bias lines and drain feeds were called the peaking's, and gate damping lines drain leads); a load-pull setting changed
  after tuning made the page ask to tune again.
