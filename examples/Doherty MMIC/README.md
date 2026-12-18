# Doherty, an MMIC

A two-way Doherty for n78 (3300 to 3800 MHz), 5 W average at 8 dB back-off on 28 V GaN, designed as an MMIC: the
access plane is each device's drain metal, so there are no bond wires and no package lead between a device and the
combining node. Every cell here was written by the Doherty Designer's own **Place** button, from `Doherty.cdoherty`;
nothing was drawn by hand.

**What it shows:** the Designer with nothing locked between the devices and the node. The design asked for 45 dBm
(32 W) peak; the placed amplifier reaches **38.8 W at the band centre with 65 % drain efficiency** (3550 MHz, full
drive), and 59 to 63 % at 8 dB below each frequency's peak.

## How it was made

In the Doherty Designer (a plugin: Tools ▸ Plugins ▸ Design ▸ Doherty Designer), starting from its defaults:

1. **1 Target:** Power 5 W; one band, n78, 3300 to 3800 MHz; Build *MMIC*, no package, Baseband *on*.
   **Process:** 28 V GaN, 28 V. **Die plan:** one product, 5 W.
2. **3 Devices, Chain:** every segment *absent* (the wires and the lead of both paths).
3. **Input:** **Design input**.
4. **5 Circuit:** **Place**.

The same from the command line, in a workspace made with `circuitrf new workspace . --tech mmic-GaAs_2LM_100um`:

```
circuitrf plugin run circuitrf.doherty-designer --set power=5W --set build=MMIC --set "process=28 V GaN" --set vdd=28V --set baseband=on --set "bands=[[\"n78\",\"3300 MHz\",\"3800 MHz\"]]" --set "products=[[\"5 W\",\"5 W\",\"8 dB\",1]]" --set "chain[1].state=absent" --set "chain[2].state=absent" --set "chain[3].state=absent" --set "chain[4].state=absent" --workspace . --save-as Doherty.cdoherty
circuitrf plugin run Doherty.cdoherty --action designInput --workspace .
circuitrf plugin run Doherty.cdoherty --place .
```

## What is here

| Cell | What it is |
|---|---|
| `Doherty_driveup` | **The bench to run.** Harmonic balance over 10 drive levels at 5 frequencies |
| `Doherty` | The amplifier: splitter, the two devices with their input and output networks, the combiner |
| `Doherty_device`, `Doherty_map`, `Doherty_opt`, `Doherty_stab`, `Doherty_env`, `Doherty_dpd` | The other benches: one device, the load map, the turn-on, stability, a modulated run and DPD |
| `Doherty_in_*`, `Doherty_out_*`, `Doherty_comb`, `Doherty_split`, `Doherty_bias`, `Doherty_dev_*`, `Doherty_core` | The blocks |

Devices are level 1: each is an equation-defined current source with its capacitances (no device model file). Nothing
here needs a solver beyond harmonic balance.

## Results

Simulate `Doherty_driveup` (about 2 s):

| Frequency | Peak output | Drain efficiency at peak | At 8 dB below peak |
|---|---|---|---|
| 3300 MHz | 27.3 W | 54 % | 60 % |
| 3425 MHz | 35.2 W | 60 % | 61 % |
| 3550 MHz | **38.8 W** | **65 %** | 59 % |
| 3675 MHz | 34.3 W (0.9 of full drive) | 66 % | 63 % |
| 3800 MHz | 27.5 W (0.8 of full drive) | 64 % | 59 % |

The Designer's own estimate is 64.9 % average efficiency at the worst frequency, 3300 MHz.

## What limits it

- **It is a schematic, not a die.** Place writes no die layout for an MMIC: the networks are ideal lines and lumped
  parts, and the combining node is a node of the schematic. Nothing here uses the workspace's GaAs technology, and
  `lvs` finds no layout to compare.
- **Build *MMIC* changes nothing by itself.** The design is the same with any Build; what makes it an MMIC here is the
  chain with every wire and lead absent.
- **The input is an ideal transformer to each gate** (assumed), as the Designer says when it places the circuit.
- **The peak passes the design's 32 W at mid-band** and falls short at the band edges (27 W at 3300 and 3800 MHz).

`circuitrf check .` reports no errors; each cell that is not a bench warns that it has no analysis, as such a cell
does. `circuitrf lvs .` compares nothing: no cell has a layout.
