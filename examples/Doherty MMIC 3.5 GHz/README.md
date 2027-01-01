# Doherty MMIC, 3.5 GHz

A two-way Doherty for band n78 (3.3 to 3.8 GHz) on one GaN die: 5 W average on 28 V, with matches of spiral inductors and capacitors on 100 µm silicon carbide. The die sits in an 8 × 8 mm QFN on an evaluation board.
Every cell was written by the PA Designer's own **Place** button, from `Doherty.cpa`; nothing was drawn by hand.

**What it shows:** a die taken from a specification to a layout, solved as metal, and mounted in a package for test. On the field solver's results the packaged die gives **36 to 42 % at 5 W** and
**22 to 24 W saturated**. The design asked for a 32 W peak, and reaches 29 to 31 W on circuit models: the metal costs the rest.

**The transistor model is for demonstration only.** Its power density at 28 V is fictitious: about 7 W/mm saturated at the output, over both transistors. It will be updated to a realistic density in the future.

**The design is not optimized.** Its gain and its compression will be improved in the future. Use the example for the method, and your own model for the numbers.

## What is here

| Cell | What it is |
|---|---|
| `Doherty_die` | The die, 4.50 × 2.86 mm: both transistors, splitter, matches, combiner, supply feeds and bond pads. Schematic and layout |
| `Doherty_die_qfn` | The die in its package, with the bond wires |
| `Doherty_die_qfn_eval` | The package on its board, with the 50 Ω lines, their matching stubs and the supply capacitors |
| `Doherty_die_qfn_eval_em_driveup` | **The result.** The mounted die, its metal and its mount both from EM |
| `Doherty_die_driveup`, `Doherty_die_em_driveup` | The die alone: on circuit models (**run this one first**), and on its solved metal |
| `Doherty_die_qfn_em` | The 3D view that was solved: package, wires and the start of each line, around a blank die |
| The others | The blocks |

## To simulate the solved die

`Doherty_die_driveup` and `Doherty_die_qfn_eval_driveup` run at once, on circuit models. The benches with `_em_` in their name read S-parameters from `results/`, which is empty until you solve:

1. Open `Doherty_die` and simulate its two EM setups, `Doherty_die_em_in` and `Doherty_die_em_out` (18 minutes together, 5.2 GB).
2. Open the 3D view of `Doherty_die_qfn_em` and simulate its setup `Driven` (half a minute, 4 GB, with EMerge).

One at a time: each uses most of a small computer's memory.

## Results

`Doherty_die_qfn_eval_em_driveup`, once solved (a few seconds). Every point converges.

| Frequency | Gain at low drive | At 5 W | Gain 3 dB lower at | Saturated |
|---|---|---|---|---|
| 3300 MHz | 16.1 dB | 36 %, 14.4 dB | 12.3 W | 21.8 W, 48 % |
| 3425 MHz | 16.3 dB | 39 %, 14.8 dB | 11.5 W | 22.0 W, 47 % |
| 3550 MHz | 16.1 dB | 42 %, 14.8 dB | 8.9 W | 22.5 W, 47 % |
| 3675 MHz | 15.6 dB | 42 %, 14.1 dB | 8.6 W | 23.8 W, 48 % |
| 3800 MHz | 14.7 dB | 39 %, 13.1 dB | 10.7 W | 23.0 W, 47 % |

Efficiency is drain efficiency. On circuit models `Doherty_die_driveup` gives 29.1 to 31.4 W saturated and 40 to 44 % at 5 W. On probes, `Doherty_die_em_driveup` gives 23.3 to 25.1 W saturated and 40 to 42 % at 5 W.

- **The metal costs 0.6 to 1.3 dB of saturated power.** The output loses 0.5 dB more than its circuit models say, in the spirals. The second harmonic's load also moved, and the Designer does not tune it on a die.
- **The package costs little at this frequency**: up to 3.3 W of the saturated power and 4 points at 5 W, most at 3300 MHz. The stubs on the board take the VSWR of each RF side from 1.7 to 1.24.

## How it was made

In the PA Designer (Tools ▸ Plugins ▸ Design ▸ PA Designer) open `Doherty.cpa`, and go through its steps:

1. **Target:** 5 W average, 3300 to 3800 MHz. **Form Factor:** *MMIC*, die technology `mmic-GaN_2LM_100um`.
2. **Model:** `gan48hg_8x250.cmodel` at 28 V, with fingers of 125 µm.
3. **Die:** both matches *Lumped*, then *Design die* (half a minute).
4. **Place**, then **Die EM:** *Run EM* (18 minutes, 5.2 GB), then *Rematch on EM*.
5. **Test mount:** *Leadless package on a board*, board `pcb-2layer_RO4350B_20mil_1oz`. *Place*, *Run 3D EM* (half a minute, 4 GB), *Match board*, *Place*.

## What to know

- **The die's own EM has air over it.** The package's compound is in the 3D EM of the mount, around the wires, but not over the spirals.
- **Shorter fingers paid.** An earlier design with longer ones had drain strips too narrow for their current, and 35 % at 5 W on the solved metal where this one has 40 %.

`circuitrf check .` and `circuitrf lvs .` report no errors.
