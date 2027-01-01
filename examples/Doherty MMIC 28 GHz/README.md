# Doherty MMIC, 28 GHz

A two-way Doherty for band n261 (27.5 to 28.35 GHz) on one GaN die: 1.4 W average on 28 V, with matches of lines and stubs on 50 µm silicon carbide. The same die is mounted on a thin board in two ways: **wired to it**, and **face down on bumps** (flip chip).
Every cell was written by the PA Designer's own **Place** button, from `Doherty.cpa`; nothing was drawn by hand.

**What it shows:** a die taken from a specification to a layout, solved as metal, and mounted for test. On the field solver's results the wired die gives **5.9 to 7.3 W saturated**, the flipped one **6.0 to 6.2 W**,
and both 22 to 25 % at 1.4 W. The design asked for a 7.4 W peak; the gain falls by 3 dB long before that, at about 2 W.

**The transistor model is for demonstration only.** Its power density at 28 V is fictitious: up to 4.5 W/mm saturated at the output, over both transistors. It will be updated to a realistic density in the future.

**The design is not optimized.** Its gain and its compression will be improved in the future. Use the example for the method, and your own model for the numbers.

## What is here

| Cell | What it is |
|---|---|
| `Doherty_die` | The die, 3.71 × 3.56 mm: both transistors, splitter, matches, combiner, supply feeds, bond pads and ground pads. Schematic and layout |
| `Doherty_die_brd_eval` | The die on its board, with the wires, the 50 Ω lines, their matching stubs and the supply capacitors |
| `Doherty_die_flip_eval` | The same die face down on its board: a gold stud under every pad, the lines, and ground copper with vias at each ground bump |
| `Doherty_die_brd_eval_em_driveup`, `Doherty_die_flip_eval_em_driveup` | **The results.** The mounted die, its metal and its mount both from EM |
| `Doherty_die_driveup`, `Doherty_die_em_driveup` | The die alone: on circuit models, and on its solved metal |
| `Doherty_die_brd_em`, `Doherty_die_flip_em` | The 3D views that were solved: wires or bumps, pads and the start of each line, around a blank die |
| The others | The blocks |

## To simulate the solved die

`Doherty_die_driveup`, `Doherty_die_brd_eval_driveup` and `Doherty_die_flip_eval_driveup` run at once, on circuit models. The benches with `_em_` in their name read S-parameters from `results/`, which is empty until you solve:

1. Open `Doherty_die` and simulate its two EM setups, `Doherty_die_em_in` and `Doherty_die_em_out` (20 minutes together, 2.5 GB).
2. Open the 3D view of `Doherty_die_brd_em` and simulate its setup `Driven` (half a minute, 4 GB, with EMerge).
3. The same in `Doherty_die_flip_em`, for the die face down (a minute, 6 GB).

One at a time: each uses most of a small computer's memory.

## Results

**Wired:** `Doherty_die_brd_eval_em_driveup`, once solved (about 10 s). Every point converges.

| Frequency | Gain at low drive | At 1.4 W | Gain 3 dB lower at | Saturated |
|---|---|---|---|---|
| 27.50 GHz | 9.0 dB | 23 %, 6.9 dB | 1.8 W | 7.2 W, 44 % |
| 27.71 GHz | 8.9 dB | 24 %, 6.9 dB | 1.9 W | 7.3 W, 45 % |
| 27.93 GHz | 8.7 dB | 24 %, 6.7 dB | 2.0 W | 7.1 W, 43 % |
| 28.14 GHz | 8.4 dB | 25 %, 6.3 dB | 2.1 W | 6.6 W, 40 % |
| 28.35 GHz | 8.1 dB | 25 %, 5.9 dB | 2.2 W | 5.9 W, 36 % |

**Face down:** `Doherty_die_flip_eval_em_driveup`.

| Frequency | Gain at low drive | At 1.4 W | Gain 3 dB lower at | Saturated |
|---|---|---|---|---|
| 27.50 GHz | 8.6 dB | 22 %, 6.2 dB | 1.7 W | 6.2 W, 39 % |
| 27.71 GHz | 8.5 dB | 22 %, 6.1 dB | 1.7 W | 6.2 W, 38 % |
| 27.93 GHz | 8.5 dB | 23 %, 6.2 dB | 1.8 W | 6.2 W, 38 % |
| 28.14 GHz | 8.3 dB | 24 %, 6.1 dB | 2.0 W | 6.1 W, 38 % |
| 28.35 GHz | 8.1 dB | 24 %, 5.8 dB | 2.1 W | 6.0 W, 37 % |

Efficiency is drain efficiency. On probes, `Doherty_die_em_driveup` gives 6.2 to 7.1 W saturated, and the same efficiency at 1.4 W.

- **Bumps reflect less and give no more power.** At an RF pad the VSWR is 1.4 on a bump and 2.7 to 3.0 on a wire, before the board's stub. The stub takes back most of the wire's reflection, and the flipped die then has up to 0.8 dB less gain at 1.4 W.
  What it gains is a simpler match: stubs of 0.3 mm instead of 0.8 mm.
- **Face down, this die would be too hot.** The PA Designer estimates it 136 °C over its board at 1.4 W average: its heat leaves through the bumps alone, and only those beside a transistor help on a die 50 µm thick. These results do not include that heat.
  Treat the flipped one as an example of the method. A real one needs more bumps at the transistors, or a heat path from the back of the die.

- **At saturation the gain is 0 to 1 dB.** Read the saturated power as what the output can do, not as a working point.
- **The board costs 0.2 to 0.5 dB of gain.** Each RF wire reflects at 28 GHz; the stub on the board's line takes the VSWR from 2.7 and 3.0 to about 1.14.
- **A QFN costs much more.** An earlier tuning of this die gave 6.9 W on probes, and 4.1 W with 2.4 dB of gain in a 6 × 6 mm leadless package.
- **The circuit-model bench is off its tuning.** The capacitors are those fitted to the solved metal, so `Doherty_die_driveup` shows 3 to 4 dB of gain, and 6.9 to 7.3 W saturated.

## How it was made

In the PA Designer (Tools ▸ Plugins ▸ Design ▸ PA Designer) open `Doherty.cpa`, and go through its steps:

1. **Target:** 1.4 W average, 27.5 to 28.35 GHz. **Form Factor:** *MMIC*, die technology `mmic-GaN_2LM_50um`.
2. **Model:** `gan48hf_8x250.cmodel` at 28 V.
3. **Die:** both matches *Distributed*, then *Design die*.
   **Floor plan:** pads *Typed*, *Probe pitch* 450 µm so that a board's line fits between two ground bumps, and ground pads along the edges and beside the transistors.
4. **Die EM:** *Run EM*, *Resize from EM*, *Place*, and *Run EM* again (about 20 minutes and 2.5 GB each time), then *Rematch on EM*.
5. **Test mount:** *Die on a board*, board `pcb-2layer_RO4350B_6.6mil`. *Place*, *Run 3D EM* (half a minute, 4 GB), *Match board*, *Place*. Then the same with *Flip chip on a board*, bump *Gold stud 75* (a minute, 6 GB).
   The board's match is kept for the mount chosen last, so run *Match board* again after changing it.

## What to know

- **The die's own EM has air over it.** The splitter and the combiner are solved with the side they stand on, and the two sides are not solved together.
  Face down, the board's ground is also over the die's lines and is not in that solve.
- **The evaluation board's lines are short.** A real board needs longer ones to its connectors; their loss adds to this.
- **28 V, not 48 V.** At 48 V a Doherty this small needs a combiner line of 126 Ω, a very thin line on this die.

`circuitrf check .` and `circuitrf lvs .` report no errors.
