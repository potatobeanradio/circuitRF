# Doherty, a packaged device on a board

A two-way Doherty for bands 3 and 1 (1805 to 2170 MHz), 100 W average at 8 dB back-off on 48 V GaN, built in a
four-lead cutout package with shunt wires and a baseband network on the video leads. Every cell here was written by the
Doherty Designer's own **Place** button, from `Doherty.cdoherty`; nothing was drawn by hand.

**What it shows:** what the package does to a Doherty the evaluator says reaches about 540 W. Placed in the package, the
same design reaches **about 25 W at the band centre** (24.9 W, 41 % drain efficiency, at 1987.5 MHz), because the wire
inductances the network wants cannot be built in this package.

## How it was made

In the Doherty Designer (a plugin: Tools ▸ Plugins ▸ Design ▸ Doherty Designer), starting from its defaults:

1. **1 Target:** Package `CER-780S-4-2`. Baseband stays *on with shunt wires*.
2. **4 Networks:** wire counts 24, 2, 36, 2 (main series, main shunt, peaking series, peaking shunt), then
   **Make physical, simulate**.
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

Simulate `Doherty_pkg_driveup` (about 20 s). At full drive:

| Frequency | Output | Drain efficiency |
|---|---|---|
| 1805 MHz | 9.1 W | 16 % |
| 1896 MHz | 6.8 W | 15 % |
| 1987.5 MHz | **24.9 W** | **41 %** |
| 2079 MHz | 43.4 W | 56 % |
| 2170 MHz | 40.2 W | 49 % |

The design asked for 57.3 dBm (540 W) peak and 62 % at 8 dB back-off, which the evaluator reaches with the network's
own values.

## What limits it

- **The wires.** Make physical reports what the package can hold against what the network wants: main series 0.29 nH
  against 0.05 nH, peaking series 0.22 against 0.05 nH, peaking shunt 1.19 against 2.12 nH. Only the main shunt array
  (0.88 nH) is met.
- **More series wires do not fit.** 28 or 32 main series wires put the outermost feet off the die's pad, and LVS reports
  them as touching no copper. 24 and 36 are the most that pass.
- **The two shunt wires overheat.** The run reports thermal runaway in the shunt arrays at full drive near the centre.
- **The input.** With the package, the evaluator and HB do not agree at small signal (19 to 53 % apart in output power):
  the coupling between each die's gate and drain inside the package is not in the evaluator.
- **The tool's own Packaged run reads other numbers.** The Designer's Run (bench *Packaged*) and Design input simulate a
  copy of the circuit outside the workspace, where the 44 mil board lines take a default substrate instead of this
  workspace's 20 mil board. The table above is the placed design, on this workspace's board.
- **`Doherty_driveup` gives about 3 W.** The bare amplifier carries the input match designed through the package, without
  the package. Read the packaged bench.

`circuitrf check .` reports no errors; each block warns that it has no analysis, as a block does. `circuitrf lvs Doherty_pkg`
reports no errors and one warning: the flange, which carries no pin.
