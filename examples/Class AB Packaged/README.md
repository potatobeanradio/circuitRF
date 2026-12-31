# Class AB, a packaged device on a board

A single-path class AB amplifier for band 1 (2110 to 2170 MHz), 10 W average at 8 dB peak-to-average on 48 V GaN: two
dies in a two-lead flange package, on a 20 mil RO4350B board. Every cell here was written by the PA Designer's own
**Place** button, from `Amplifier.cpa`; nothing was drawn by hand.

**What it shows:** one device taken from a specification to a tuned board on a transistor model. The board gives
**62 to 68 W at 3 dB compression**, the 63 W (48 dBm) asked for, and 25 to 29 % at 10 W. That is what class AB gives at
8 dB below its peak; *Load and Class* draws an ideal Doherty of the same peak power beside it.

## What is here

| Cell | What it is |
|---|---|
| `Amplifier_pkg` | The packaged device: two 9.5 mm dies, gate and drain capacitors, wires, the package. Schematic, layout and 3D view |
| `Amplifier_board` | The packaged device on its board: input and output lines, gate damping, bias lines, capacitors. Schematic and layout |
| `Amplifier_board_driveup` | **The bench to run.** Harmonic balance over 32 drive levels at 5 frequencies |
| `Amplifier_boardamp` | The board on its supplies |
| `Amplifier_driveup`, `Amplifier_idq`, `Amplifier_im3`, `Amplifier_stab` | The design's own circuit with level-1 devices: drive-up, bias sweep, two tones, stability |
| `Amplifier_board_dpd`, `Amplifier_env` | The linearized benches |
| The others | The blocks |

The transistor is `radar_gan_8x250.cmodel`, the GaN model of the *Pulsed Radar* example, scaled to 19 mm. Its gain at
2.1 GHz is low for a 48 V GaN device; a design on your own model starts from the same document.

## Results

Simulate `Amplifier_board_driveup` (about 20 s). Every point converges.

| Frequency | At 10 W | At 3 dB compression | Gain at 10 W | Phase, 10 to 63 W |
|---|---|---|---|---|
| 2110 MHz | 25.1 % | 62 W, 59 % | 11.6 dB | 7.6° |
| 2125 MHz | 27.2 % | 64 W, 66 % | 11.7 dB | 6.1° |
| 2140 MHz | 28.5 % | 64 W, 69 % | 11.5 dB | 5.3° |
| 2155 MHz | 28.8 % | 66 W, 71 % | 11.1 dB | 3.3° |
| 2170 MHz | 28.3 % | 68 W, 70 % | 10.5 dB | 3.4° |

The Designer's page, which averages over the signal instead of taking one tone at 10 W, says 27.3 % and 10.4 dB at the
worst of the band. The dies stand at 134 °C over a 60 °C heat sink.

The board is unconditionally stable as biased, pinched off and with more quiescent current: μ is 1.005 at least.

## How it was made

In the PA Designer (a plugin: Tools ▸ Plugins ▸ Design ▸ PA Designer):

1. **Target:** *Single path*, 10 W average, 2110 to 2170 MHz.
2. **Form Factor:** package `CER-780S-2`, the board `pcb-2layer_RO4350B_20mil_1oz`.
3. **Model and Level 2:** `radar_gan_8x250.cmodel`; added gate resistance 8 Ω·mm.
4. **Input:** *Design input*, then *Tune on model*.
5. **Circuit:** *Design board*, then *Tune parts*. It was still improving after 55 minutes, and Stop keeps the best so far.
   The page then said the board was not unconditionally stable: μ was -0.66 at 1.65 GHz, just below the band.
6. Added gate resistance 24 Ω·mm and *Tune parts* again, 9 minutes. It took 0.7 dB of gain and 0.3 dB of peak power, and
   the efficiency with the signal went from 25.1 to 27.3 %.
7. **Place.**

To go on from here, from the command line:

```
circuitrf plugin run Amplifier.cpa --action tuneParts --workspace .
circuitrf plugin run Amplifier.cpa --place . --replace
circuitrf hb Amplifier/Amplifier_board_driveup/schematic/Amplifier_board_driveup.csch
```

## What to know

- **Stability made the search fast.** On the board that could oscillate, harmonic balance failed at many drives and each
  round took minutes.
- **The input side is 1.4 mm longer than asked** (37.9 mm of 36.5). The page says so; the board is drawn to it.
- **The Designer says the input was kept from other values:** it was tuned at 8 Ω·mm and the board's parts were tuned at 24.
- **The benches without the board differ from it.** Their level-1 devices and equations do not hold the tuned board.

`circuitrf check .` and `circuitrf lvs .` report no errors. The dies' and chip capacitors' cells carry a waiver: their schematic
is the part's electrical model and their layout its outline. The warnings are the bonding tool's room beside some wires.
