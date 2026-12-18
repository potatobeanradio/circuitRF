# DOH-14 — three-device architectures

**Status: written 2026-12-17, not started.** Series overview: `brief-doh-0-overview.md`. Needs DOH-12. §15 question 4 decides how far
this goes; until answered, only the three-way tapped line is built.

Read: `docs/design/doherty-designer.md` §6.5 (the architecture catalogue and the study behind it).

## Why

A third device buys about 3 to 6 points of average efficiency at deep back-off, for a quarter more periphery and about 3 dB more AM-AM
(§6.5). The evaluator already takes any N-port (DOH-2), so a new architecture is a description, not a new calculator.

## What to build

**R-doh14-1.** The three-way tapped line as a family: devices, drive laws, network. Every phase 1 to 5 view works on it unchanged.

**R-doh14-2.** The other three-device types of §6.5, one at a time, each only after the previous one passes its gate.

**R-doh14-3.** Compare: a three-way candidate beside the two-way ones on the trade-offs plot.

## Gate

Checked once, numbers in the findings. **No new test**: a family is a description run through the tested evaluator.

- §6.5's three-way results, from the study, in the evaluator and in HB of the placed circuit, to the note's tolerance.
