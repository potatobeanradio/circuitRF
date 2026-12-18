# Brief series DOH — the Doherty Designer

**Goal.** A tool that takes a Doherty power amplifier from a specification to a placed, simulated and linearized circuit in
circuitRF, as one design refined at each step. It answers, in order: what architecture, what devices, what networks, and what
efficiency is left once the signal is linearized. It says at every step what was given up and why.

The design is `docs/design/doherty-designer.md` (rev 2). Every brief here implements part of it, and its section numbers are
quoted as §n. Read §1 to §4 of the note before any brief. The note's decisions D-1 to D-13 hold for every brief and are not
repeated in them.

## The briefs

| Brief | Delivers | Note § | Needs |
|---|---|---|---|
| DOH-1 | **Spike.** A plugin with live load lines and a drive slider; the plugin round trip measured | §12 X4 | — |
| DOH-2 | The evaluator library: two-way family, class-C law, combining node, swing limit, both efficiency views. Headless | §5, §6, §9.2, §11 | — |
| DOH-3 | Plugin extensions X1 to X4: a document type, table parameters, a step list, sliders and live drag | §12 | DOH-1 |
| DOH-4 | Phases 1 and 2 in the tool: target, power ledger, die plan, architecture, candidates, scoreboard, ledgers, plots | §3 to §6 | DOH-2, DOH-3 |
| DOH-5 | Phase 3: the chain of segments and locks, the level-1 device with feedback capacitance, parallel dies and the odd mode, the Doherty-friendly report | §7 | DOH-4 |
| DOH-6 | Choosing and scaling a nonlinear model (X8), and level-2 extraction against drive and load | §7.2, §7.3, §8.8 | DOH-5 |
| DOH-7 | **Spike.** Two dies and their in-package capacitors in one cutout package, from schematic to layout, LVS, 3D, EM and wire temperature | §8.7, §8.10 | — |
| DOH-8 | What the package needs for this tool: coupling between leads, the inside and its free area, EM corrections of the lead model | §8.10 | DOH-7 |
| DOH-9 | Trace temperature in circuitRF's microstrip parts, and a host call for wire and trace temperature (X9) | §8.9 | — |
| DOH-10 | Phase 4, output: the in-package arrangements, Cshunt, baseband network, bias lines, combining node, temperature bounds, optimizer, physical segments | §6.6, §8.2 to §8.4, §8.7, §8.9 | DOH-5, DOH-9 |
| DOH-11 | Phase 4, input: bias, split and phase, solved together with the output, and harmonics at the gates | §8.1, §8.4, §8.8 | DOH-10 |
| DOH-12 | **Decision: plugin or built-in.** Then phase 5: Place, Update Schematic (X7), runs from a button (X5), HB maps, optimizer setups | §9.1, §12 | DOH-11 |
| DOH-13 | The driver stage, and a Doherty driver by reference | §8.5, §8.6 | DOH-12 |
| DOH-14 | Three-device architectures | §6.5 | DOH-12 |
| DOH-15 | Phase 6: linearized efficiency, with the DPD analysis | §9.3 | DOH-12 |
| DOH-16 | User page and three examples | §13 step 10 | all |

DOH-7 and DOH-9 depend on nothing in this series and can run at any time before DOH-10. DOH-8's scope is set by what DOH-7 finds.

## Rules for every brief

- **One calculation library, no UI and no circuitRF references** (§12). The plugin, and later perhaps a built-in tool, is a thin
  shell over it. Anything a brief computes is reachable headless through `circuitrf plugin run` and MCP with the same inputs.
- **Numbers in the note are the acceptance values.** A brief's gate reproduces the note's **[checked]** and **[HB]** values that its
  part produces, to the stated tolerance, before anything new is built on it. Where a gate cannot meet a value, stop and report; do not
  move the value.
- **Minimal testing, above all early in the series.** A gate is **checked once**, in a scratch harness or by hand, and its numbers are
  written into the brief's findings. It is not turned into a test suite. Each brief keeps **at most one or two permanent tests**, for what
  would otherwise break in silence, each the smallest case that shows it. The spikes (DOH-1, DOH-7) and the UI briefs add none.
  No timing tests: a speed figure is measured and written down, never asserted.
- **One permanent cross-check**: the evaluator against circuitRF's HB on one small case (§11.3), added in DOH-2 and kept.
- **UI:** every panel, dialog and plot a brief adds is rendered with `tools/UiSnapshot` and looked at before the brief is called done.
- **Reports and notes speak in circuit terms**, with the number and the frequency (§4).
- **No manufacturer, product or process-kit name** anywhere: in code, tests, examples, docs or figures.
- Findings go in the `RESOLVED.md` beside the code, and the note's own text is updated where a brief changes a decision.

## Open questions that block a brief

| Question (§15) | Blocks |
|---|---|
| 2, a device to develop against | DOH-6, DOH-12 |
| 3, the DPD analysis | DOH-15 |
| 4, three-device designs | DOH-14 |
| 5, which internal segments can change | DOH-10 |
| 6, what the linearizer leaves behind | DOH-15 |
| 7, maximum current per mm | DOH-4 (class-C step) |
| 9, die plan | DOH-4 |
| 10, 28 V process values | DOH-4 |
| 11, final-stage gain at P3dB | DOH-13 |
| 12, packages | DOH-8, DOH-10 |
| 13, trace limit | DOH-9 |

A brief whose question is still open starts with the note's assumed value and says so on screen where the value is used.
