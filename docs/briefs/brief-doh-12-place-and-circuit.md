# DOH-12 — plugin or built-in, then phase 5: the circuit

**Status: written 2026-12-17, not started.** Series overview: `brief-doh-0-overview.md`. Needs DOH-11, and DOH-7's report for the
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
