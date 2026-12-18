# DOH-16 — user page and three examples

**Status: written 2026-12-17, not started.** Series overview: `brief-doh-0-overview.md`. After the rest; each example can be written as
soon as the briefs it shows are done.

Read: `docs/design/doherty-designer.md` §1.1 (who it is for), §11.4, §13 step 10, §14 ("for the build"); the shipped examples and
`examples/examples.json`; the user-doc sources in `docs/user/src`.

## What to build

**R-doh16-1. A user page**: each phase with its plots, the decisions D-1 to D-13 in plain words, and the derivations behind every number
the Explain button shows (§11.4), so a designer can reproduce any of them by hand.

**R-doh16-2. Three examples**, each a workspace under `examples/`, with a README whose numbers the example's own test checks:
- **A packaged device on a board**: the B3 + B1 two-way of §5.3, in a cutout package with shunt wires and baseband network, placed and
  simulated. The first complete example (§14).
- **An MMIC**: a two-way on a die, combining node on the die.
- **A module with its driver**: two devices in one leadless package, with a driver stage.

**R-doh16-3.** Update the note: mark built what is built, and move the numbers the build measured into it.

## Gate

- Each example opens, runs and matches its README, through the GUI and the CLI, with no solver beyond what it states. One test per example checks its headline number.
- No example names a manufacturer, product or kit; the repository's vendor-name check passes on every file.
