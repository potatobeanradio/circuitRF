# DOH-13 — the driver stage, and a Doherty driver by reference

**Status: written 2026-12-17, not started.** Series overview: `brief-doh-0-overview.md`. Needs DOH-12. §15 question 11 (final-stage
gain at P3dB) sets the driver's default size.

Read: `docs/design/doherty-designer.md` §8.5, §8.6; `docs/design/chain-budget.md` (the RF Chain Budget takes the design as one block).

## Why

A final stage's efficiency is not the product's. The driver adds DC power, its gain expansion can cancel part of the final stage's
compression, and it is load-pulled by the Doherty's input as the peaking gate turns on (§8.5).

## What to build

**R-doh13-1.** The five items of §8.5: driver budget (already in DOH-4, now from the real final-stage gain), load choice on the driver's
contours with one slider between maximum efficiency and maximum power, the interstage network with the moving load drawn on the
contours, lineup results with lineup efficiency beside the final stage's, and the driver's stability and harmonics.

**R-doh13-2.** A driver that is itself a Doherty is **another `.cdoherty` document**, referred to through X1 (§8.6). The outer design
reads its results and is told when it changes; nothing is copied.

**R-doh13-3.** Export to the RF Chain Budget as one block.

## Gate

Checked once by hand. **One permanent test**: a change in the referred document reaches the outer design.

- The interstage load path on the driver's contours matches HB of the placed lineup at 3 drive levels.
- Changing the referred driver document updates the outer design's lineup numbers once, with no copy in the outer file.
