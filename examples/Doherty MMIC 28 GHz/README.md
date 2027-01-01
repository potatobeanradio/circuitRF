# Doherty MMIC, 28 GHz

A two-way Doherty for band n261 (27.5 to 28.35 GHz) on one GaN die: 1.4 W average on 28 V, with matches of lines and stubs on 50 µm silicon carbide. The die is mounted on a thin board and wired to it.
Every cell was written by the PA Designer's own **Place** button, from `Doherty.cpa`; nothing was drawn by hand.

**What it shows:** a die taken from a specification to a layout, solved as metal, and mounted for test. On the field solver's results the mounted die gives **6.0 to 7.5 W saturated**,
and 23 to 25 % at 1.4 W. The design asked for a 7.4 W peak; the gain falls by 3 dB long before that, at about 2 W.

**The transistor model is for demonstration only.** Its power density at 28 V is fictitious: up to 4.5 W/mm saturated at the output, over both transistors. It will be updated to a realistic density in the future.

**The design is not optimized.** Its gain and its compression will be improved in the future. Use the example for the method, and your own model for the numbers.

## What is here

| Cell | What it is |
|---|---|
| `Doherty_die` | The die, 3.71 × 3.56 mm: both transistors, splitter, matches, combiner, supply feeds and bond pads. Schematic and layout |
| `Doherty_die_brd_eval` | The die on its board, with the wires, the 50 Ω lines, their matching stubs and the supply capacitors |
| `Doherty_die_brd_eval_em_driveup` | **The result.** The mounted die, its metal and its mount both from EM |
| `Doherty_die_driveup`, `Doherty_die_em_driveup` | The die alone: on circuit models, and on its solved metal |
| `Doherty_die_brd_em` | The 3D view that was solved: wires, pads and the start of each line, around a blank die |
| The others | The blocks |

## To simulate the solved die

`Doherty_die_driveup` and `Doherty_die_brd_eval_driveup` run at once, on circuit models. The benches with `_em_` in their name read S-parameters from `results/`, which is empty until you solve:

1. Open `Doherty_die` and simulate its two EM setups, `Doherty_die_em_in` and `Doherty_die_em_out` (20 minutes together, 2.5 GB).
2. Open the 3D view of `Doherty_die_brd_em` and simulate its setup `Driven` (half a minute, 4 GB, with EMerge).

One at a time: each uses most of a small computer's memory.

## Results

`Doherty_die_brd_eval_em_driveup`, once solved (about 10 s). Every point converges.

| Frequency | Gain at low drive | At 1.4 W | Gain 3 dB lower at | Saturated |
|---|---|---|---|---|
| 27.50 GHz | 9.1 dB | 23 %, 7.0 dB | 1.8 W | 7.3 W, 45 % |
| 27.71 GHz | 9.0 dB | 24 %, 7.0 dB | 1.9 W | 7.5 W, 46 % |
| 27.93 GHz | 8.8 dB | 25 %, 6.8 dB | 2.0 W | 7.2 W, 44 % |
| 28.14 GHz | 8.5 dB | 25 %, 6.4 dB | 2.1 W | 6.7 W, 41 % |
| 28.35 GHz | 8.1 dB | 25 %, 5.9 dB | 2.2 W | 6.0 W, 37 % |

Efficiency is drain efficiency. On probes, `Doherty_die_em_driveup` gives 6.3 to 7.0 W saturated, and the same efficiency at 1.4 W.


- **At saturation the gain is 0 to 1 dB.** Read the saturated power as what the output can do, not as a working point.
- **The board costs 0.2 to 0.5 dB of gain.** Each RF wire reflects at 28 GHz; the stub on the board's line takes the VSWR from 2.8 and 2.9 to about 1.15.
- **A QFN costs much more.** An earlier tuning of this die gave 6.9 W on probes, and 4.1 W with 2.4 dB of gain in a 6 × 6 mm leadless package.
- **The circuit-model bench is off its tuning.** The capacitors are those fitted to the solved metal, so `Doherty_die_driveup` shows 3 to 4 dB of gain, and 6.9 to 7.3 W saturated.

## How it was made

In the PA Designer (Tools ▸ Plugins ▸ Design ▸ PA Designer) open `Doherty.cpa`, and go through its steps:

1. **Target:** 1.4 W average, 27.5 to 28.35 GHz. **Form Factor:** *MMIC*, die technology `mmic-GaN_2LM_50um`.
2. **Model:** `gan48hf_8x250.cmodel` at 28 V.
3. **Die:** both matches *Distributed*, then *Design die*.
4. **Die EM:** *Run EM*, *Resize from EM*, *Place*, and *Run EM* again (about 20 minutes and 2.5 GB each time), then *Rematch on EM*.
5. **Test mount:** *Die on a board*, board `pcb-2layer_RO4350B_6.6mil`. *Place*, *Run 3D EM* (half a minute, 4 GB), *Match board*, *Place*.

## What to know

- **The die's own EM has air over it.** The splitter and the combiner are solved with the side they stand on, and the two sides are not solved together.
- **The evaluation board's lines are short.** A real board needs longer ones to its connectors; their loss adds to this.
- **28 V, not 48 V.** At 48 V a Doherty this small needs a combiner line of 126 Ω, a very thin line on this die.

`circuitrf check .` and `circuitrf lvs .` report no errors.
