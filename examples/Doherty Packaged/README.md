# Doherty, a packaged device on a board

A two-way Doherty for bands 3 and 1 (1805 to 2170 MHz), 100 W average at 8 dB back-off on 48 V GaN, built in a
four-lead cutout package with shunt wires and a baseband network on the video leads. Every cell here was written by the
Doherty Designer's own **Place** button, from `Doherty.cdoherty`; nothing was drawn by hand.

**What it shows:** what the package does to a Doherty the evaluator says reaches about 540 W. Placed in the package, the
same design gives **about 127 W at the band centre** (38 % drain efficiency, 4 dB of gain, at full drive at
1987.5 MHz), because the wire inductances the network wants cannot be built in this package. A band and a package that
do not go together look like this.

## How it was made

In the Doherty Designer (a plugin: Tools ▸ Plugins ▸ Design ▸ Doherty Designer), starting from its defaults:

1. **1 Target:** Package `CER-780S-4-2`. Baseband stays *on with shunt wires*.
2. **Output Assembly:** wire counts 24, 2, 36, 2 (main series, main shunt, peaking series, peaking shunt), then
   **Simulate wires**.
3. **Input:** **Design input**, which matches each gate through the package.
4. **5 Circuit:** **Place**.

The same from the command line:

```
circuitrf plugin run circuitrf.doherty-designer --set package=CER-780S-4-2 --set "wires[1].count=24" --set "wires[2].count=2" --set "wires[3].count=36" --set "wires[4].count=2" --workspace . --save-as Doherty.cdoherty
circuitrf plugin run Doherty.cdoherty --action physical --workspace .
circuitrf plugin run Doherty.cdoherty --action designInput --workspace .
circuitrf plugin run Doherty.cdoherty --place .
```

## What is here

| Cell | What it is |
|---|---|
| `Doherty_pkg` | The packaged product: two dies per device, Cshunt and decoupling capacitors, the package, one wire design of 16 arrays with the Landing of each foot, board lines to its six pins. Schematic, layout and 3D view |
| `Doherty_pkgamp` | The product with its input matches, gate bias, the rest of each output path, the combiner and the splitter |
| `Doherty_pkg_driveup` | **The bench to run.** Harmonic balance over 32 drive levels, to 1.6 of full drive, at 5 frequencies |
| `Doherty`, `Doherty_driveup` and the other benches | The same amplifier without the package (see below) |
| `Doherty_in_*`, `Doherty_out_*`, `Doherty_comb`, `Doherty_split`, `Doherty_bias`, `Doherty_lines_*`, `Doherty_die_*`, `Doherty_dev_*`, `Doherty_pkgin_*`, `Doherty_pkgsplit` | The blocks |

Devices are level 1: each die is an equation-defined current source with its capacitances (no device model file).
Nothing here needs a solver beyond harmonic balance. The 3D view of `Doherty_pkg` has an EMerge setup that is not
needed for any number below.

## Results

Simulate `Doherty_pkg_driveup` (about 40 s). What full drive gives, and the highest output over the drive sweep, which
is at 1.6 of full drive at every frequency:

| Frequency | At full drive | Gain there | Highest output |
|---|---|---|---|
| 1805 MHz | 152 W, 49 % | 4.8 dB | 189 W, 47 % |
| 1896 MHz | 146 W, 51 % | 4.6 dB | 174 W, 35 % |
| 1987.5 MHz | **127 W, 38 %** | 4.0 dB | 144 W, 23 % |
| 2079 MHz | 106 W, 23 % | 3.2 dB | 116 W, 15 % |
| 2170 MHz | 98.9 W, 19 % | 2.9 dB | 113 W, 13 % |

Four of the 160 points do not converge and are gaps in the plots: 2079 MHz at 0.40 of full drive, and 2170 MHz at 0.25, 0.30 and 0.35.
None of them is in the table.

The design asked for 57.3 dBm (540 W) peak and 62 % at 8 dB back-off, which the evaluator reaches with the network's
own values.

## What limits it

- **The wires.** Simulate wires reports what the package can hold against what the network wants: main series 0.52 nH
  against 0.05 nH, peaking series 0.38 against 0.05 nH, main shunt 1.22 against 1.50 nH. Only the peaking shunt array
  (1.08 nH) is met. These include each wire's landing: from its foot on a die or a capacitor, the current goes on down to
  the flange.
- **More series wires do not fit.** 28 or 32 main series wires put the outermost feet off the die's pad, and LVS reports
  them as touching no copper. 24 and 36 are the most that pass.
- **The wires overheat.** The run reports thermal runaway in both shunt arrays of each device, from 0.6 of full drive at
  2170 MHz and from 0.9 at 1805 MHz.
- **The gain is a few dB.** The splitter and the matches through the package leave each gate far from its best, and the
  coupling between each die's gate and drain inside the package is not in the evaluator.
- **Without the package** the same amplifier (`Doherty_driveup`) gives 548 to 656 W and 51 to 58 % at full drive across
  the band.

`circuitrf check .` reports no errors. It warns that each block has no analysis, as a block does, and that the bonding tool has little room
at some wire feet. `circuitrf lvs Doherty/Doherty_pkg`
reports no errors and one warning: the flange, which carries no pin.
