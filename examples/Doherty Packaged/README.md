# Doherty, a packaged device on a board

A two-way Doherty for bands 3 and 1 (1805 to 2170 MHz), 100 W average at 8 dB back-off on 48 V GaN, built in a
four-lead cutout package with shunt wires and a baseband network on the video leads. Every cell here was written by the
Doherty Designer's own **Place** button, from `Doherty.cdoherty`; nothing was drawn by hand.

**What it shows:** what the package does to a Doherty the evaluator says reaches about 540 W. Placed in the package, the
same design reaches **at most about 27 W at the band centre** (27.3 W, 29 % drain efficiency, at 0.8 of full drive at
1987.5 MHz), because the wire inductances the network wants cannot be built in this package.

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
| `Doherty_pkg` | The packaged product: two dies per device, Cshunt and decoupling capacitors, the package, one wire design of 16 arrays, board lines to its six pins. Schematic, layout and 3D view |
| `Doherty_pkgamp` | The product with its input matches, gate bias, the rest of each output path, the combiner and the splitter |
| `Doherty_pkg_driveup` | **The bench to run.** Harmonic balance over 10 drive levels at 5 frequencies |
| `Doherty`, `Doherty_driveup` and the other benches | The same amplifier without the package (see below) |
| `Doherty_in_*`, `Doherty_out_*`, `Doherty_comb`, `Doherty_split`, `Doherty_bias`, `Doherty_lines_*`, `Doherty_die_*`, `Doherty_dev_*` | The blocks |

Devices are level 1: each die is an equation-defined current source with its capacitances (no device model file).
Nothing here needs a solver beyond harmonic balance. The 3D view of `Doherty_pkg` has an EMerge setup that is not
needed for any number below.

## Results

Simulate `Doherty_pkg_driveup` (about 20 s). The highest output over the drive sweep, and what full drive gives:

| Frequency | Highest output | Drain efficiency there | At full drive |
|---|---|---|---|
| 1805 MHz | 136 W | 41 % | 136 W, 41 % |
| 1896 MHz | 90.8 W | 36 % | 90.8 W, 36 % |
| 1987.5 MHz | **27.6 W** (0.8 of full drive) | **29 %** | 5.1 W, 4 % |
| 2079 MHz | 45.0 W | 48 % | 45.0 W, 48 % |
| 2170 MHz | 37.7 W | 57 % | 37.7 W, 57 % |

The design asked for 57.3 dBm (540 W) peak and 62 % at 8 dB back-off, which the evaluator reaches with the network's
own values.

## What limits it

- **The wires.** Simulate wires reports what the package can hold against what the network wants: main series 0.29 nH
  against 0.05 nH, peaking series 0.22 against 0.05 nH, peaking shunt 1.19 against 2.12 nH. Only the main shunt array
  (0.88 nH) is met.
- **More series wires do not fit.** 28 or 32 main series wires put the outermost feet off the die's pad, and LVS reports
  them as touching no copper. 24 and 36 are the most that pass.
- **The wires overheat.** The run reports thermal runaway in four wire arrays at 1805 MHz, from half drive.
- **The input.** With the package, the evaluator and HB agree on peak power to within 10 % at four of the five
  frequencies, but by up to twice apart at some drives: the coupling between each die's gate and drain inside the
  package is not in the evaluator.
- **At the band centre the output falls past 0.8 of full drive**, from 28 W to 5 W at full drive.
- **The tool's own Packaged run reads close to, not exactly, these numbers** (176 / 91 / 12 / 44 / 37 W at full drive):
  the Designer simulates its own wires, and the drawn cell carries the wires as the layout seats them.
- **`Doherty_driveup` gives about 9 W.** The bare amplifier carries the input match designed through the package, without
  the package. Read the packaged bench.

`circuitrf check .` reports no errors. It warns that each block has no analysis, as a block does, and that the bonding tool has little room
at some wire feet. `circuitrf lvs Doherty_pkg`
reports no errors and one warning: the flange, which carries no pin.
