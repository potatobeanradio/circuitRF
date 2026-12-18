# DOH-13 — the driver stage, and a Doherty driver by reference

**Status: written 2026-12-17; carried-over packaged-gate item done 2026-12-18; R1 and R2 done 2026-12-18 (gate met); R3, the
lineup on the Run button and the quantity-string fix done 2026-12-18.** Series overview: `brief-doh-0-overview.md`. Needs DOH-12. §15 question 11 (final-stage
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

## Findings (second agent: R1 and R2)

**What was built.** `src/Doherty/Driver.cs`: the driver as a one-device level-1 problem (`DriverStage.Problem`, the load a
`Termination` beyond a shunt L absorbing Cds + Cgd), its contours on a 21 × 21 Γ lattice (`Contours`, marching squares in
`DriverContours.Contour`), the slider load (`Between`), the interstage L-section (`Match`), the Doherty's input reflection
through the splitter (`DohertyInput`, the pointer's formula), the lineup (`Solve`, for a level-1 driver or another design's
grid), the driver's K/μ and its second harmonic into the splitter. `DriverBudget.Compute` takes the gain at the average power.
Plugin: the Driver step gains `drvMm`, the `drvLoad` slider, the `driverDoc` document, the `drvInfo`/`lineup`/`drvChecks`
readouts and a "Driver loads" Smith tab; the efficiency ledger's driver row becomes the lineup's. Place: with a driver and a
splitter, `{name}` is the lineup (driver input, bias, die, WSProbe at its drain, absorbing L, an IProbe at the contours'
plane, interstage, then `{name}_doh` = splitter + core); the final-stage benches drive `{name}_doh`, map/optimizer still
`{name}_core`; a `{name}_lineup` bench reads Zt at the contours' plane.

**Choices taken without the owner (assumed, shown on screen where used):**
- Driver device (§15 q2): level 1 from the final stage's per-mm values, class AB with the gate biased 5 % of the rated swing
  above threshold, knee at least 0.5 V. Drive 1 is the rated gate swing (the swing giving density × mm at Ropt); the
  level-1 current has no limit of its own, so that swing stands for it.
- **Contours at 1 dB gain compression or the rated swing, whichever first** (P1dB, shown in the plot title). At fixed full
  drive the efficiency only rises into the knee as the load goes up (max η at 6× Ropt), which is not a driver's choice.
- **The driver's input is matched at full drive into Ropt with Cgd in.** Matched to Rin and Cgs alone, the Miller
  capacitance detuned the gate at every load above a few ohms and the contours showed the input's mismatch.
- The slider's 0 is max η, 1 is max P, default 0.3 (§8.5: nearer max η).
- **Default size: the 3 dB headroom at the chosen load, not at Ropt**, with the final stage's worst peak gain over the band's
  three frequencies (12.0 dB on the default design; 12.9 dB at the centre). The contours referred to Ropt do not change with
  width, so one rescale is exact. The budget row reads "(phase 4, worst)".
- The interstage is a lossless L-section that presents the chosen load when the Doherty is at full drive at the centre; of
  the up to four L-sections, the one with the lowest worst-band VSWR to the chosen load. The interstage loss is the budget's
  0.5 dB, applied to power only.

**The Doherty's input is far from matched at peak**: |Γin| at the splitter's input is 0.64 to 0.69 at full drive on the
default design (input designed at the break point). The peaking gate's Miller capacitance moves with its conduction. An
L-section designed at the centre then leaves the band's ends at 22.7 − j35.2 Ω (1805 MHz) and 5.5 + j20.7 Ω (2170 MHz) at
peak, where the 20.6 mm driver gives 12 and 11 W against 20 and 22 W needed: **the driver limits the peak at both band
edges** on the default design, and the lineup marks those rows "(limits)" with no gain. At the centre the load moves only
VSWR 1.20 from average to peak. A wider interstage (or the input designed at peak) is for later.

**Default design (B3 + B1, designed input, unpackaged):** driver 20.6 mm; lineup at 1979 MHz 40.5 dB, AM-AM −3.2 dB,
average η 41.4 % against the final stage's 51.3 % (the note's §8.5 range is 3 to 12 points). The driver row's AM-AM is
−0.11 dB; the lineup's AM-AM is not the sum of the stages', because the final's gain is referred to available power and
the driver delivers power (1 − |Γin|² moves with drive). Driver K 0.35-0.42, μ 0.86-0.93: potentially unstable (no
output conductance in the level-1 device); its H2 into the splitter −30 to −34 dBc.

**Gate: met.** `{name}_lineup` at 1979 MHz, run by the CLI's `hb` at three driver drives, the evaluator with the same
20.6 mm driver and the interstage loss set to 0 dB (the placed interstage is lossless):

| Doherty drive | driver drive | Zt evaluator | Zt HB | VSWR | Pout ev / HB | Pdc ev / HB |
|---|---|---|---|---|---|---|
| 0.20 | 0.0694 | 8.082 + j0.076 Ω | 8.081 + j0.079 Ω | 1.0004 | 51.3 / 51.3 W | 158.3 / 158.2 W |
| 0.56 | 0.2023 | 8.841 + j1.383 Ω | 8.837 + j1.383 Ω | 1.0004 | 323.3 / 323.3 W | 642.6 / 642.6 W |
| 1.00 | 0.3655 | 8.749 + j1.694 Ω | 8.747 + j1.686 Ω | 1.0009 | 680.3 / 678.5 W | 1211.0 / 1208.8 W |

Lineup AM-PM 18.0° / 31.5° (evaluator) against 18.2° / 31.3° (HB). With the 0.5 dB loss left in, the evaluator reads
0.5 dB less at the same driver drive, as it should.

**R2.** A Doherty driver is the `driverDoc` document parameter: circuitRF sends its parameters and state, the plugin runs
the same steps on them (heavy, phase 4, input) and keeps the grid in memory keyed on that content; nothing is written to
the outer state. The interstage presents the referred design's own termination and its lineup is read at that termination
(the outer design's moving load does not re-solve a Doherty driver: assumed). On `event {kind:"reference"}` the reply says
"<name> changed: lineup updated." once. The one permanent test (`DriverReferenceTests`, 2.8 s) drives the plugin's answer
twice: the driver row changes, the message comes once, and the reply's state holds nothing of the referred document.
UiSnapshot of the Driver step with the "Driver loads" tab looked at (contours, the three moving loads, the lineup table).

**Not done:** R3 (Chain Budget export); a Run button entry for the lineup bench (the gate ran the bench by hand); the
lineup's HB read back into the plugin.

## Findings (third agent: R3, the lineup bench on Run, quantity strings)

**A quantity sent as a string is read or refused** (`Inputs.Q`): a number with an optional SI prefix and one of circuitRF's
units ("0 dB", "2.4 GHz", "50 Ohm") is read; anything else is an error naming the key. Before, "0 dB" was silently the
default. One permanent test, `QuantityInputTests` (the three cases). circuitRF itself always sends `{value}`, so this
only reaches a hand-driven harness or a `plugin host` caller.

**Lineup on the Run button.** 5 Circuit's bench list gains "Lineup": `{name}_lineup` in HB over the band and the driver's
drive, beside the evaluator's lineup with the same driver and interstage (loss 0 dB: the placed interstage is lossless).
Each row is one frequency at the highest driver drive the evaluator reaches without the driver limiting: output, lineup
η, Zt (HB / evaluator), and over every compared drive the worst Zt VSWR and output difference. **The bench used to sweep
the driver to drive 1** (its rated gate swing), about 2.7 times the Doherty's full drive on the default design; HB did not
converge up there and the whole run failed. It now sweeps to `PlacedDriver.TopDrive`, the most the driver gives at the
Doherty's full drive plus 10 %, over the frequencies where the driver does not limit (where it limits it sits at drive 1
whatever the Doherty needs, and counting those left the sweep at 1), in 20 steps: 0.45 on the default design.

Run once on the default design (B3 + B1, with driver, designed input; 5 frequencies × 20 driver drives to 0.45, Debug
build, about 5 min):

| f | Pout HB / ev | lineup η HB / ev | Zt HB / ev | worst Zt VSWR | worst ΔP |
|---|---|---|---|---|---|
| 1805 MHz | 261 / 261 W | 48.9 / 48.9 % | 23.34 − j35.70 / 23.34 − j35.70 Ω | 1.0012 | 1.05 % |
| 1896 MHz | 603 / 604 W | 59.3 / 59.3 % | 13.22 − j11.19 / 13.22 − j11.18 Ω | 1.0010 | 7.39 % |
| 1988 MHz | 677 / 679 W | 57.1 / 57.1 % | 8.54 + j2.81 / 8.55 + j2.82 Ω | 1.0014 | 4.54 % |
| 2079 MHz | 593 / 591 W | 60.2 / 60.1 % | 6.68 + j12.97 / 6.68 + j12.97 Ω | 1.0012 | 6.01 % |
| 2170 MHz | 122 / 122 W | 45.4 / 45.3 % | 5.16 + j19.91 / 5.16 + j19.91 Ω | 1.0017 | 5.95 % |

The moving load matches everywhere (VSWR ≤ 1.0017). The worst output difference over the sweep, 1 to 7 %, is the
evaluator's lineup read between its own drive points (it is solved on the Doherty's drive and inverted to the driver's;
reading the output in amplitude rather than power took the worst from 11.7 to 7.4 %); at the top drive the outputs agree
to 0.3 %, and the earlier gate's three spot drives to 0.3 %. Not chased further.

**R3, the RF Chain Budget block.** "To Chain Budget" on the Driver step writes `{name}.cchain` and `{name} AM-AM.csv`
into the staging folder and opens the chain: one Amplifier, `Model=Table` from the lineup's AM-AM at the centre (the
driver's available input against the output, dBm, the points the driver reaches), the small-signal gain, `Pdc` the
lineup's DC power at the average output power, NF blank (noiseless), the chain's input power the lineup's at the average
output. Assumed: the centre frequency only (an AM-AM table has no frequency axis), and one DC power. **A panel plugin may
now send `open`** (plugins.md §6.2): the GUI opens the staged chain in the RF Chain Budget window; headless
(`plugin run`) the reply is an error and the file stays staged. On the default design (B3 + B1, with driver, designed
input) `circuitrf chain` reads the exported file: gain 43.69 dB, IP1dB 7.39 dBm, OP1dB 50.07 dBm, DC 214.2 W, input
7.11 dBm. The chain's Pout column is input plus small-signal gain (50.80 dBm), as for every stage; the table's own
output at that input is the 100 W average. Save the chain with its table beside it: the File reference is relative.

## For the next agent

- R3 is the Chain Budget export (`docs/design/chain-budget.md`). The lineup (`Lineup.Total`, per frequency and drive) is
  the block's data.
- (First agent's pointers, done:) Start at R1. `DriverBudget.Compute` (`Target.cs`) takes the gain; the real one is the designed Doherty's
  `Grid.TransducerGainDb` at full drive (Phase4In.Now), and its input power at the average output gives the driver's average.
- A single level-1 device solves in the evaluator as a one-path `StarNetwork` with the load as its `Termination` (Cds + Cgd
  absorbed by a shunt L, as `Level1.FromIdeal` does): contours of power, efficiency and gain on a load grid at full drive.
- The Doherty's input reflection against drive: each gate's `InputDesign.Trajectory` Γ (referred to its source resistance)
  through `Splitter.S` (ports 2 and 3 carry that reference), Γin = S11 + S1o (I − Γ S_oo)⁻¹ Γ So1. The interstage maps it to
  the driver's plane; that path is what goes on the contours.
- Packaged: a gate-drain coupling term in the evaluator (a mutual impedance between each device's input chain and its
  output path) is what the packaged comparison needs to reach ±1 %.
