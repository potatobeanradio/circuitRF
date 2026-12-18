# DOH-13 — the driver stage, and a Doherty driver by reference

**Status: written 2026-12-17; carried-over packaged-gate item done 2026-12-18, R1-R3 not started.** Series overview: `brief-doh-0-overview.md`. Needs DOH-12. §15 question 11 (final-stage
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

## Findings (first agent: the carried-over packaged gate)

**Design input with a package now matches through the product.** `PackagedPlacement.PathBench` writes the product with its
dies taken out (a 50 Ω port on each pin and on each die's gate and drain pad, the video pins on a choke); Design input runs
it through the `simulate` host call (41 points, band ±10 %, 12 ports) and `PackagedPaths.FromS` reduces it to each device's
gate path (input pin to its dies' gate pads, joined) and drain path (drain pads to output pin), every other port shorted.
`InputDesign.FromOutput(…, package)` puts the drain paths in the network (Cds, then the product) and matches each gate at
the product's input pin (`InputMatching.Match`'s segments). Kept in the state as `p13pkg`, keyed on the design, package,
dies, wires and Make physical's loops. Place writes only the match into the input block (the product holds the rest); the
bare amplifier `{name}` therefore has the packaged match without the package path (said in Place's note). A **Packaged**
bench on 5 Circuit runs `{name}_pkg_driveup` in HB beside the evaluator's packaged model.

**Three defects found on the way, all in the product, all fixed:** the dies had no Cds (the bare amplifier's output block
carries it; the product carried nothing); the dies took no F, so the 30 mΩ harmonic tank stayed at the centre and shorted
the drain 9 % below it (HB 0.007 W at 1805 MHz, 25 W at the centre); and the wires were drawn at 0.3 mm loops whatever
Make physical had found (the drain pad then saw j0.23 Ω at 2 GHz). Packaged Place now passes F and draws Make physical's loops.

At the centre the extracted gate path is B ≈ j21.5 Ω, A ≈ 0.37: 1.2 + j29 Ω at the input pin for the main's gate, and 13 %
of the pin voltage reaches the die unmatched — DOH-12c's 0.26 of 1.57 V.

**Gate (§11.3, ±1 %): not met; reported, not tuned.** B3 + B1, CER-780S-4-2, two dies per device, through the splitter,
wires 32/2/40/2 (main series/shunt, peaking series/shunt; the defaults reach only 0.50 and 0.37 nH of shunt wire against
1.71 and 4.31 nH wanted, so the phase-4 network is not physical in this package):

| f | Peak, HB / ev | η peak, HB / ev | worst \|ΔP\| |
|---|---|---|---|
| 1805 MHz | 31 / 32 W | 43.5 / 42.2 % | 32 % |
| 1896 MHz | 29 / 29 W | 40.3 / 36.5 % | 46 % |
| 1988 MHz | 25 / 25 W | 28.0 / 24.9 % | 53 % |
| 2079 MHz | 22 / 22 W | 10.6 / 13.3 % | 32 % |
| 2170 MHz | 21 / 20 W | 13.0 / 11.2 % | 19 % |

Saturated power agrees to 3 %; the linear gain parts by up to 2× (centre, drive 0.1: 1.3 against 2.8 W). The likely cause is
the coupling between each die's gate and drain inside the package: the product's Z between gate pad and drain pad is about
j0.08 Ω at 2 GHz against the drain pad's own j1.2 Ω, which a chain per path cannot hold (the evaluator's only gate-drain
path is Cgd). The absolute numbers (25 W, not 500) are the unrealisable wires, not the input.

**Not started (room):** R1 (driver budget from the real gain, load choice on contours, interstage with the moving load,
lineup results, driver stability and harmonics), R2 (Doherty driver by reference, its one permanent test), R3 (Chain Budget
export), the gate's lineup HB and the driver step's UiSnapshot.

## For the next agent

- Start at R1. `DriverBudget.Compute` (`Target.cs`) takes the gain; the real one is the designed Doherty's
  `Grid.TransducerGainDb` at full drive (Phase4In.Now), and its input power at the average output gives the driver's average.
- A single level-1 device solves in the evaluator as a one-path `StarNetwork` with the load as its `Termination` (Cds + Cgd
  absorbed by a shunt L, as `Level1.FromIdeal` does): contours of power, efficiency and gain on a load grid at full drive.
- The Doherty's input reflection against drive: each gate's `InputDesign.Trajectory` Γ (referred to its source resistance)
  through `Splitter.S` (ports 2 and 3 carry that reference), Γin = S11 + S1o (I − Γ S_oo)⁻¹ Γ So1. The interstage maps it to
  the driver's plane; that path is what goes on the contours.
- Packaged: a gate-drain coupling term in the evaluator (a mutual impedance between each device's input chain and its
  output path) is what the packaged comparison needs to reach ±1 %.
