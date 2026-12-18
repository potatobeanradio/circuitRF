# Doherty, a module with its driver

A two-way Doherty for band 41 (2496 to 2690 MHz), 8 W average at 8 dB back-off on 28 V GaN, with a class-AB driver
stage in front of the splitter: the lineup of a module for a multi-antenna radio. Every cell here was written by the
Doherty Designer's own **Place** button, from `Doherty.cdoherty`; nothing was drawn by hand.

**What it shows:** the Designer's driver stage and lineup. The design asked for 47 dBm (50 W) peak; driver and Doherty
together reach **63.3 W at the band centre, 51 % efficiency from the one supply** (2593 MHz, the bench's top drive),
and 35 to 38 % at 8 dB below each frequency's peak.

## How it was made

In the Doherty Designer (a plugin: Tools ▸ Plugins ▸ Design ▸ Doherty Designer), starting from its defaults:

1. **1 Target:** Power 8 W; one band, B41, 2496 to 2690 MHz; Stages *with driver*; Build *Module*, no package,
   Baseband *on*. **Process:** 28 V GaN, 28 V. **Die plan:** one product, 8 W.
2. **3 Devices, Chain:** each path's Lead 0.224 nH (one pad of a 7 x 10 mm leadless package), its wires left free.
3. **Input:** **Design input**.
4. **5 Circuit:** **Place**.

The same from the command line, in a workspace made with `circuitrf new workspace .`:

```
circuitrf plugin run circuitrf.doherty-designer --set power=8W --set build=Module --set "stages=with driver" --set "process=28 V GaN" --set vdd=28V --set baseband=on --set "bands=[[\"B41\",\"2496 MHz\",\"2690 MHz\"]]" --set "products=[[\"8 W\",\"8 W\",\"8 dB\",1]]" --set "chain[2].value=0.224" --set "chain[4].value=0.224" --workspace . --save-as Doherty.cdoherty
circuitrf plugin run Doherty.cdoherty --action designInput --workspace .
circuitrf plugin run Doherty.cdoherty --place .
```

## What is here

| Cell | What it is |
|---|---|
| `Doherty_lineup` | **The bench to run.** Driver and Doherty, harmonic balance over 20 drive levels at 5 frequencies |
| `Doherty_driveup` | The Doherty alone, 10 drive levels at 5 frequencies |
| `Doherty` | The lineup: the driver (`Doherty_drv_in`, `Doherty_drv_dev`, `Doherty_drv_out`), the interstage (`Doherty_inter`) and the Doherty (`Doherty_doh`) |
| `Doherty_device`, `Doherty_map`, `Doherty_opt`, `Doherty_stab`, `Doherty_env`, `Doherty_dpd` | The other benches: one device, the load map, the turn-on, stability, a modulated run and DPD |
| `Doherty_in_*`, `Doherty_out_*`, `Doherty_comb`, `Doherty_split`, `Doherty_bias`, `Doherty_dev_*`, `Doherty_core` | The Doherty's blocks |

Devices are level 1: each is an equation-defined current source with its capacitances (no device model file). Nothing
here needs a solver beyond harmonic balance.

## Results

Simulate `Doherty_lineup` (about 80 s). Output and efficiency of the lineup, from the one supply both stages share:

| Frequency | Peak output | Efficiency at peak | At 8 dB below peak | The Doherty alone, at full drive |
|---|---|---|---|---|
| 2496 MHz | 57.7 W | 50 % | 38 % | 45.4 W, 47 % |
| 2544.5 MHz | 60.6 W | 51 % | 37 % | 48.1 W, 48 % |
| 2593 MHz | **63.3 W** | **51 %** | 37 % | 51.8 W, 49 % |
| 2641.5 MHz | 65.4 W | 52 % | 36 % | 56.0 W, 50 % |
| 2690 MHz | 66.7 W | 54 % | 35 % | 60.9 W, 52 % |

The last column is `Doherty_driveup` (about 2 s), whose drain efficiency 8 dB below peak is 52 to 62 %: the driver's
own DC is what the lineup loses at back-off.

## What limits it

- **It is not in a package.** The Designer's packaged placement needs drain leads named D1 and D2, and a leadless
  package's pads are numbered, so naming one refuses ("no D1 lead"). The package is here only as each path's lead
  inductance in the chain. Build *Module* changes nothing by itself.
- **It is a schematic.** With no package Place writes no layout: ideal lines, lumped parts and level-1 devices, so
  `lvs` has nothing to compare.
- **2 of the lineup's 100 points do not converge** (the 16th drive level at 2544.5 and 2593 MHz); those points are
  blank, `circuitrf hb` exits 2 and the run takes about 80 s.
- **The driver is potentially unstable** (K 0.49 to 0.53 across the band, as the Designer reports) and is driven past
  the 4 W its load was chosen for at the top drive (4.9 W into the Doherty).
- **Each gate is fed through an ideal transformer** (assumed), as the Designer says when it places the circuit.

`circuitrf check .` reports no errors; each cell that is not a bench warns that it has no analysis, as such a cell
does. `circuitrf lvs .` compares nothing: no cell has a layout.
